using System.Runtime.InteropServices;
using AxiomPackagePriority;

static class NvapiCurveTests
{
    sealed class Fake
    {
        public readonly uint[] Freq = new uint[128], Volt = new uint[128];
        public readonly int[] Delta = new int[128];
        public readonly byte[] Advertised = new byte[32];
        public readonly Dictionary<int, int> Stubborn = [];
        public readonly HashSet<int> PinZero = [];
        public readonly List<int[]> Writes = [];
        public readonly List<string> Faults = [];
        public byte[] StatusAsked = [], ControlAsked = [];
        public int InfoRet, StatusRet, ControlRet, SetRet, FailAfterSet, StatusFailAfterSet;
        public bool FillAll;
        int failing, statusFailing;

        static bool Bit(byte[] b, int point) => (b[4 + point / 8] & (1 << (point % 8))) != 0;

        bool Versioned(byte[] b, int size, string what)
        {
            if (b.Length == size && BitConverter.ToUInt32(b, 0) == (0x10000u | (uint)size)) return true;
            Faults.Add($"{what}: {b.Length} bytes, version 0x{BitConverter.ToUInt32(b, 0):X8}");
            return false;
        }

        int Info(byte[] b)
        {
            if (!Versioned(b, 0x182C, "info")) return -9;
            if (b.Skip(4).Take(32).Any(x => x != 0xFF)) Faults.Add("info request mask not all set");
            if (InfoRet == 0) Advertised.CopyTo(b, 4);
            return InfoRet;
        }

        int Status(byte[] b)
        {
            if (!Versioned(b, 0x1C28, "status")) return -9;
            StatusAsked = b[4..36];
            if (Enumerable.Range(128, 128).Any(p => Bit(b, p))) return -9;
            if (statusFailing > 0)
            {
                statusFailing--;
                return -1;
            }
            if (StatusRet != 0) return StatusRet;
            for (int p = 0; p < 128; p++)
                if (FillAll || Bit(b, p))
                {
                    BitConverter.TryWriteBytes(b.AsSpan(0x48 + p * 0x1C), Freq[p]);
                    BitConverter.TryWriteBytes(b.AsSpan(0x48 + p * 0x1C + 4), Volt[p]);
                }
            return 0;
        }

        int Control(byte[] b)
        {
            if (!Versioned(b, 0x2420, "control")) return -9;
            ControlAsked = b[4..36];
            if (failing > 0)
            {
                failing--;
                return -1;
            }
            if (ControlRet != 0) return ControlRet;
            for (int p = 0; p < 128; p++) BitConverter.TryWriteBytes(b.AsSpan(0x44 + p * 0x24 + 0x14), Delta[p]);
            return 0;
        }

        int Set(byte[] b)
        {
            if (!Versioned(b, 0x2420, "set")) return -9;
            var named = Enumerable.Range(0, 256).Where(p => Bit(b, p)).ToArray();
            Writes.Add(named);
            (failing, FailAfterSet, statusFailing, StatusFailAfterSet) = (FailAfterSet, 0, StatusFailAfterSet, 0);
            if (SetRet != 0) return SetRet;
            foreach (int p in named)
            {
                if (p >= 128) Faults.Add($"set names point {p}");
                else if (Stubborn.TryGetValue(p, out int skip) && skip > 0) Stubborn[p] = skip - 1;
                else Delta[p] = PinZero.Contains(p) ? 0 : BitConverter.ToInt32(b, 0x44 + p * 0x24 + 0x14);
            }
            return 0;
        }

        public CurveControl Curve(int scale = 1, int min = -1000000, int max = 1000000) =>
            new(new CurveControl.Startup(new CurveControl.Driver(Info, Status, Control, Set, () => (min, max, "test"), r => $"(fake {r})", scale), ""));
    }

    static Fake Sample()
    {
        var f = new Fake();
        for (int p = 0; p < 40; p++)
            if (p != 20)
            {
                f.Volt[p] = (uint)(450000 + p * 15000);
                f.Freq[p] = (uint)(p < 12 ? 180000 : 180000 + (p - 11) * 98000);
            }
        for (int p = 40; p < 44; p++) (f.Volt[p], f.Freq[p], f.Delta[p]) = (600000, 405000, 7000);
        foreach (int p in Enumerable.Range(0, 44).Concat([129, 130, 131])) f.Advertised[p / 8] |= (byte)(1 << (p % 8));
        return f;
    }

    static int[] Offsets<T>(params string[] fields) => fields.Select(f => (int)Marshal.OffsetOf<T>(f)).ToArray();

    static byte[] Pstates(bool p0Editable)
    {
        var b = new byte[7416];
        int[][] words = [[8, 2], [12, 2], [20, 0], [28, 0], [36, p0Editable ? 1 : 0], [44, -1000000], [48, 1500000], [72, 4], [80, 1], [88, -2000000], [92, 6000000], [476, 8], [484, 0], [492, 1], [500, -300000], [504, 2000000]];
        foreach (var word in words) BitConverter.TryWriteBytes(b.AsSpan(word[0]), word[1]);
        return b;
    }

    public static void Run(Action<bool, string> check)
    {
        Offline(check);
        RealCard(check);
    }

    public static void Offline(Action<bool, string> check)
    {
        check(Marshal.SizeOf<CurveControl.NvArchInfo>() == 16 && Marshal.OffsetOf<CurveControl.NvArchInfo>("Architecture") == 4 && CurveControl.ArchInfoV2 == 0x00020010,
            "layout: NvAPI arch info 16 bytes, architecture at 4, version word 0x00020010 = 16 | 2 << 16 (Green Curve gpu_core.h:180, 299-307, 326)");
        check(Marshal.SizeOf<CurveControl.NvmlPciInfo>() == 68 && Offsets<CurveControl.NvmlPciInfo>("Domain", "Bus", "Device", "PciDeviceId", "PciSubSystemId", "BusId").SequenceEqual([16, 20, 24, 28, 32, 36]),
            "layout: NVML PCI info 68 bytes; domain, bus, device, device id, subsystem id, bus id at 16, 20, 24, 28, 32, 36 (gpu_core.h:620-638)");
        check(Marshal.SizeOf<CurveControl.NvmlClockOffset>() == 24 && Offsets<CurveControl.NvmlClockOffset>("Type", "Pstate", "ClockOffsetMHz", "MinClockOffsetMHz", "MaxClockOffsetMHz").SequenceEqual([4, 8, 12, 16, 20]) && CurveControl.ClockOffsetV1 == 0x01000018,
            "layout: NVML clock offset 24 bytes; type, pstate, offset, min, max at 4, 8, 12, 16, 20; version word 0x01000018 = 24 | 1 << 24 (gpu_core.h:179, 186-195, 327-328)");
        check((CurveControl.StatusSize, CurveControl.StatusMask, CurveControl.StatusEntries, CurveControl.StatusStride, CurveControl.InfoSize, CurveControl.InfoMask) == (0x1C28, 0x04, 0x48, 0x1C, 0x182C, 0x04) &&
            (CurveControl.ControlSize, CurveControl.ControlMask, CurveControl.ControlEntries, CurveControl.ControlStride, CurveControl.ControlDelta) == (0x2420, 0x04, 0x44, 0x24, 0x14) &&
            0x48 + 127 * 0x1C + 4 <= 0x1C28 && 0x04 + 32 <= 0x182C && 0x44 + 127 * 0x24 + 4 <= 0x2420,
            "layout: VF status 0x1C28 bytes, mask at 0x04, entries at 0x48 every 0x1C; info 0x182C, mask at 0x04; control 0x2420, mask at 0x04, entries at 0x44 every 0x24, delta at +0x14; version 1 each; bounds hold (vf_backends.cpp:53-61, 113-115)");
        check((CurveControl.Pstates20Size, CurveControl.NumPstates, CurveControl.NumClocks, CurveControl.MaxPstates, CurveControl.MaxClocks, CurveControl.PstateList, CurveControl.PstateSize, CurveControl.PstateClocks, CurveControl.ClockSize, CurveControl.ClockFlags, CurveControl.ClockDelta) == (7416, 8, 12, 16, 8, 20, 456, 8, 44, 8, 12),
            "layout: Pstates20 7416 bytes; pstate and clock counts at 8 and 12, at most 16 and 8; pstates at 20 every 456, clocks at +8 every 44, editable bit at +8, delta value/min/max at +12/+16/+20 (gpu_core.h:182-183, 219-285, 316-325)");
        check((CurveControl.Initialize, CurveControl.EnumPhysicalGpus, CurveControl.ErrorMessage, CurveControl.PciIdentifiers, CurveControl.BusId, CurveControl.BusSlotId, CurveControl.ArchInfo) == (0x0150E828u, 0xE5AC921Fu, 0x6C2D048Cu, 0x2DDFB66Eu, 0x1BE0B8E5u, 0x2A0A350Fu, 0xD8265D24u) &&
            (CurveControl.VfStatus, CurveControl.VfInfo, CurveControl.VfControl, CurveControl.VfSetControl, CurveControl.Pstates20) == (0x21537AD4u, 0x507B4B59u, 0x23F1B133u, 0x0733E009u, 0x6FF81213u),
            "ids: Initialize 0150E828, EnumPhysicalGPUs E5AC921F, GetErrorMessage 6C2D048C, GetPCIIdentifiers 2DDFB66E, GetBusId 1BE0B8E5, GetBusSlotId 2A0A350F, GetArchInfo D8265D24 (gpu_core.h:41-49); VF status 21537AD4, info 507B4B59, control 23F1B133, set 0733E009 (vf_backends.cpp:57); Pstates20 6FF81213 (gpu_backend.cpp:473)");
        check((CurveControl.Points, CurveControl.MaskBytes, CurveControl.MaxAdapters, CurveControl.MaxGpuHandles, CurveControl.Missing, CurveControl.PlaceholderKHz, CurveControl.FallbackKHz, CurveControl.BudgetMs) == (128, 32, 8, 64, -999998, 500000, 1000000, 14000) &&
            (CurveControl.Pascal, CurveControl.Turing, CurveControl.Ampere, CurveControl.Lovelace, CurveControl.Blackwell) == (0x130u, 0x160u, 0x170u, 0x190u, 0x1B0u),
            "constants: 128 points, 32-byte mask, 8 adapters, 64 handles, -999998 missing entry point, 500 MHz placeholder, +/-1000000 kHz fallback range, 14000 ms fallback budget, architectures 130/160/170/190/1B0 (gpu_core.h:40, 55, 64, 291-296; app_shared.h:617; gpu_backend.cpp:164; main_vf_info_cache.cpp:26; vf_offset_range_policy.h:77; apply_correction_budget_policy.h:36-44; service_request_deadline_policy.h:67)");
        check(CurveControl.Scale(0x130) == 2 && new uint[] { 0x160, 0x170, 0x190, 0x1B0, 0, 0x1C0 }.All(x => CurveControl.Scale(x) == 1),
            "units per architecture: Pascal 2 driver units per kHz; Turing, Ampere, Lovelace, Blackwell and the future fallback 1 (vf_backends.cpp:60, 70, 80, 90, 100, 110, 117-131)");
        check(CurveControl.Located(1, 0) && CurveControl.Located(0, 3) && CurveControl.Located(255, 31) && !CurveControl.Located(0, 0) && !CurveControl.Located(256, 0) && !CurveControl.Located(1, 32),
            "PCI location from NvAPI bus and slot: bus <= 255, slot <= 31, and not 0000:00:00.0 (gpu_backend.cpp:189-196, gpu_adapter_identity.h:13-20)");

        var f = Sample();
        f.Delta[12] = 15000;
        f.Delta[39] = -30000;
        var read = f.Curve().Read(out string? readError);
        check(readError == null && read?.Count == 39 && read[0] == new VfPoint(450000, 180000, 0) && read[12] == new VfPoint(630000, 278000, 15000) && read[19] == new VfPoint(735000, 964000, 0) &&
            read[20] == new VfPoint(765000, 1160000, 0) && read[38] == new VfPoint(1035000, 2924000, -30000) && f.Faults.Count == 0,
            $"read: {read?.Count} points of the graphics domain in index order (voltage uV, frequency kHz, offset kHz); gap at 20 skipped, foreign domain from 40 (voltage drop) cut (gpu_backend.cpp:302-320, vf_curve_units.h:72-104, vf_control_offsets_decode.h:20-38) {string.Join("; ", f.Faults)}");
        check(f.StatusAsked.Take(16).SequenceEqual(f.Advertised.Take(16)) && f.StatusAsked.Skip(16).All(b => b == 0) && f.ControlAsked.SequenceEqual(f.Advertised),
            "masks: status names the advertised points 0..127 only (the fake refuses 129..131 like the CMP 40HX), control gets the full advertised mask (vf_point_mask_policy.h:64-81, gpu_backend.cpp:271-284, gpu_backend_curve_write.h:37-44)");

        var pascal = Sample();
        for (int p = 0; p < 128; p++) pascal.Freq[p] *= 2;
        pascal.Delta[12] = 30001;
        var halved = pascal.Curve(2).Read(out _);
        check(halved?.Count == 39 && halved[12] == new VfPoint(630000, 278000, 15000) && pascal.Curve(2).WriteOffsets(halved.Select((p, k) => k == 13 ? -7000 : p.OffsetKHz).ToArray()) == null &&
            pascal.Delta[13] == -14000 && pascal.Delta[12] == 30000 && pascal.Writes.Count == 1 && pascal.Writes[0].SequenceEqual([12, 13]),
            "units: Pascal (2 driver units per kHz): frequencies halved, 30001 units read as 15000 kHz, 15000 and -7000 kHz written as 30000 and -14000 units (vf_backends.cpp:100, vf_curve_units.h:29-31, 61-68, 101)");

        var noInfo = Sample();
        noInfo.InfoRet = -104;
        check(noInfo.Curve().Read(out _)?.Count == 39 && noInfo.ControlAsked.Take(16).All(b => b == 0xFF) && noInfo.ControlAsked.Skip(16).All(b => b == 0),
            "info refused: the default mask of points 0..127 is used for status and control (main_vf_info_cache.cpp:21-22, 39-43)");

        var broken = Sample();
        broken.StatusRet = -5;
        var nothing = broken.Curve().Read(out string? brokenError);
        check(nothing == null && brokenError == "VF status read (GetStatus) returned -5 (fake -5)" && broken.Curve().WriteOffsets(new int[39]) == brokenError && broken.Curve().ResetCurve() == brokenError && broken.Writes.Count == 0,
            $"status refused: ReadCurve null, writes and reset refused before any SetControl: {brokenError}");
        var noControl = Sample();
        noControl.ControlRet = -5;
        var noOffsets = noControl.Curve().Read(out string? controlError);
        check(noOffsets == null && controlError == "VF control read (GetControl) returned -5 (fake -5)" && noControl.Curve().WriteOffsets(new int[39]) == controlError && noControl.Curve().ResetCurve() == controlError && noControl.Writes.Count == 0,
            $"control refused: ReadCurve null, writes and reset refused before any SetControl (gpu_backend.cpp:418-431): {controlError}");

        var w = Sample();
        var curve = w.Curve();
        var offsets = curve.ReadCurve()!.Select(p => p.OffsetKHz).ToArray();
        offsets[5] = 30000;
        offsets[25] = -15000;
        offsets[38] = 60000;
        string? written = curve.WriteOffsets(offsets);
        check(written == null && w.Writes.Count == 1 && w.Writes[0].SequenceEqual([5, 26, 39]) && w.Delta[5] == 30000 && w.Delta[26] == -15000 && w.Delta[39] == 60000 && w.Delta.Count(x => x != 0) == 7 && w.Faults.Count == 0,
            $"write: one SetControl batch naming exactly the 3 changed points ({string.Join(", ", w.Writes.FirstOrDefault() ?? [])}), deltas at Green Curve's offsets, readback converged (gpu_backend_curve_write.h:117-183) {written}");
        check(curve.WriteOffsets(offsets) == null && w.Writes.Count == 1, "write: offsets already on the card cause no SetControl (gpu_backend_curve_write.h:136-139, 146)");

        var floor = Sample();
        floor.PinZero.UnionWith(Enumerable.Range(0, 12));
        var floorCurve = floor.Curve();
        string? raised = floorCurve.WriteOffsets(Enumerable.Repeat(50000, 39).ToArray());
        check(raised == null && floor.Writes.Count == 1 && floor.Delta[0] == 0 && floor.Delta[12] == 50000,
            $"placeholder: positive offsets the driver pins at 0 on points below 500 MHz are accepted without retry ({floor.Writes.Count} SetControl) (gpu_backend_curve_write.h:182-206, vf_offset_range_policy.h:127-130) {raised}");
        string? lowered = floorCurve.WriteOffsets(Enumerable.Repeat(-50000, 39).ToArray());
        check(lowered == "12 VF point(s) did not take the offset; point 0: wrote -50000 kHz, read back 0 kHz", $"placeholder rule covers positive targets only: {lowered}");
        var stuck = Sample();
        stuck.PinZero.Add(30);
        string? high = stuck.Curve().WriteOffsets(Enumerable.Repeat(50000, 39).ToArray());
        check(high == "1 VF point(s) did not take the offset; point 30: wrote 50000 kHz, read back 0 kHz", $"a 2 GHz point pinned at 0 is no placeholder: {high}");

        var slowOffsets = new int[39];
        slowOffsets[25] = 45000;
        slowOffsets[30] = 15000;
        var slow = Sample();
        slow.Stubborn[26] = 2;
        string? fallback = slow.Curve().WriteOffsets(slowOffsets);
        check(fallback == null && slow.Writes.Count == 3 && slow.Writes[0].SequenceEqual([26, 31]) && slow.Writes[1].SequenceEqual([26]) && slow.Writes[2].SequenceEqual([26]) && slow.Delta[26] == 45000 && slow.Delta[31] == 15000,
            $"fallback: two batch passes, then one per-point write for the point they left unchanged ({string.Join(" | ", slow.Writes.Select(x => string.Join(",", x)))}) (gpu_backend_curve_write.h:117-221, 237-278; gpu_backend.cpp:432-467) {fallback}");
        var never = Sample();
        never.Stubborn[26] = 99;
        string? unconverged = never.Curve().WriteOffsets(slowOffsets);
        check(unconverged == "1 VF point(s) did not take the offset; point 26: wrote 45000 kHz, read back 0 kHz" && never.Writes.Count == 3, $"never converges: reported after passes and fallback: {unconverged}");
        var late = Sample();
        late.Stubborn[26] = 2;
        string? budget = late.Curve().Write(slowOffsets, 1);
        check(budget == "the 14000 ms VF write budget ran out before point 26" && late.Writes.Count == 2, $"budget: a deadline already passed skips the per-point fallback (apply_correction_budget_policy.h:57-63, gpu_backend_curve_write.h:241-247): {budget}");
        var reset = Sample();
        reset.Delta[3] = 25000;
        reset.Delta[26] = -10000;
        reset.Stubborn[3] = 2;
        string? zeroed = reset.Curve().ResetCurve();
        check(zeroed == null && reset.Delta.Take(40).All(x => x == 0) && reset.Delta[41] == 7000 && reset.Writes.Count == 3,
            $"reset: every populated graphics point back to 0, the foreign domain untouched, the fallback has no deadline (gpu_backend_reset_baseline.cpp:17-27, 110; main_gpu_rollback.h:40-46; apply_correction_budget_policy.h:57-63) {zeroed}");
        var refused = Sample();
        refused.SetRet = -5;
        string? setError = refused.Curve().WriteOffsets(slowOffsets);
        check(setError == "VF control write (SetControl) returned -5 (fake -5)" && refused.Writes.Count == 3, $"SetControl refused: the first error is returned after the per-point attempts: {setError}");
        var dim = Sample();
        dim.Stubborn[26] = 1;
        dim.StatusFailAfterSet = 1;
        string? dimError = dim.Curve().WriteOffsets(slowOffsets);
        check(dimError == "VF status read (GetStatus) returned -1 (fake -1)" && dim.Writes.Count == 2 && dim.Writes[1].SequenceEqual([26]) && dim.Delta[26] == 45000,
            $"a curve read that fails right after a batch write fails the batch; the per-point write still runs (gpu_backend_curve_write.h:178, 223, 237-278): {dimError}");
        var flaky = Sample();
        flaky.FailAfterSet = 5;
        string? retried = flaky.Curve().WriteOffsets(slowOffsets);
        var dead = Sample();
        dead.FailAfterSet = 6;
        string? gaveUp = dead.Curve().WriteOffsets(slowOffsets);
        check(retried == null && flaky.Writes.Count == 1 && gaveUp == "VF control read (GetControl) returned -1 (fake -1)" && dead.Writes.Count == 3,
            $"readback after a write: up to 6 GetControl attempts; 5 failures still converge, 6 fail the batch and the error stays after the per-point writes (gpu_backend_curve_write.h:165-176, 223): {retried ?? "null"} | {gaveUp}");

        var masked = Sample();
        masked.FillAll = true;
        masked.Advertised[30 / 8] &= unchecked((byte)~(1 << (30 % 8)));
        var maskedOffsets = new int[39];
        maskedOffsets[29] = 15000;
        string? blocked = masked.Curve().WriteOffsets(maskedOffsets);
        maskedOffsets[29] = 0;
        maskedOffsets[0] = 15000;
        check(blocked == "VF point 30 is not in the driver's VF mask, so its offset of 0 kHz cannot change" && masked.Writes.Count == 0 && masked.Curve().WriteOffsets(maskedOffsets) == null && masked.Writes.Count == 1 && !masked.Writes[0].Contains(30),
            $"mask: a change on a populated point the driver does not advertise is refused before any write; other points write (gpu_backend_curve_write.h:65-69, gpu_backend.cpp:434-438): {blocked}");

        var bounds = Sample();
        var boundsCurve = bounds.Curve();
        var edge = new int[39];
        (edge[0], edge[1]) = (1000000, -1000000);
        var over = new int[39];
        over[0] = 1000001;
        var under = new int[39];
        under[38] = -1000001;
        var results = new[] { boundsCurve.WriteOffsets(over), boundsCurve.WriteOffsets(under), boundsCurve.WriteOffsets(new int[38]), boundsCurve.WriteOffsets(new int[40]) };
        check(results.SequenceEqual(["offset 1000001 kHz for curve point 0 is outside -1000000..1000000 kHz", "offset -1000001 kHz for curve point 38 is outside -1000000..1000000 kHz", "38 offsets given for 39 VF points", "40 offsets given for 39 VF points"]) &&
            bounds.Writes.Count == 0 && boundsCurve.WriteOffsets(edge) == null && bounds.Writes.Count == 1 && bounds.Delta[0] == 1000000 && bounds.Delta[1] == -1000000,
            $"range and count: outside the range or the wrong count is refused before any write, the range ends are accepted (vf_offset_range_policy.h:122-125, vf_offset_range_runtime.h:30-47): {string.Join(" | ", results)}");
        check(CurveControl.Validate([0, 5, -5], 3, -5, 5) == null && CurveControl.Validate([], 0, -5, 5) == null && CurveControl.Validate([0, 6], 2, -5, 5) != null && CurveControl.Validate([-6, 0], 2, -5, 5) != null &&
            CurveControl.Validate([0], 2, -5, 5) != null && CurveControl.Validate([0, 0, 0], 2, -5, 5) != null, "validate: in-range offsets of the right count pass; one past either end or a wrong count fails");
        var wide = Sample();
        var wideOffsets = new int[39];
        wideOffsets[3] = int.MaxValue;
        string? unit = wide.Curve(2, int.MinValue + 1, int.MaxValue).WriteOffsets(wideOffsets);
        check(unit == $"offset {int.MaxValue} kHz for VF point 3 exceeds the driver unit range" && wide.Writes.Count == 0, $"driver units: an offset whose driver value overflows is refused (vf_curve_units.h:61-68, gpu_backend_curve_write.h:130-135): {unit}");
        var single = new Fake();
        (single.Volt[7], single.Freq[7], single.Advertised[0]) = (900000, 2000000, 0xFF);
        string? one = single.Curve().WriteOffsets([12000]);
        check(one == null && single.Writes.Count == 1 && single.Writes[0].SequenceEqual([7]) && single.Delta[7] == 12000, $"one writable point: no batch pass, one per-point write (gpu_backend_curve_write.h:108-114, 237-278) {one}");
        var lone = new Fake();
        (lone.Volt[7], lone.Freq[7], lone.Advertised[0]) = (900000, 2000000, 0xFF);
        lone.Stubborn[7] = 99;
        string? loneError = lone.Curve().WriteOffsets([12000]);
        check(loneError == "1 VF point(s) did not take the offset; point 7: wrote 12000 kHz, read back 0 kHz" && lone.Writes.Count == 1, $"one writable point that does not take the offset: a single per-point write, no batch retries: {loneError}");
        var blind = new Fake();
        (blind.Volt[7], blind.Freq[7], blind.Advertised[0], blind.StatusFailAfterSet) = (900000, 2000000, 0xFF, 1);
        string? blindError = blind.Curve().WriteOffsets([12000]);
        check(blindError == "VF status read (GetStatus) returned -1 (fake -1)" && blind.Delta[7] == 12000, $"a curve read that fails after a converged write fails the write (gpu_backend_curve_write.h:280-283): {blindError}");
        var gFreq = new uint[128];
        var gVolt = new uint[128];
        for (int p = 0; p < 6; p++) (gFreq[p], gVolt[p]) = (1000u + (uint)p, 600000u + (uint)p * 1000);
        (gFreq[2], gVolt[2], gFreq[6], gVolt[6]) = (1500, 0, 900, 500000);
        check(CurveControl.GraphicsEnd(gFreq, gVolt) == 6 && CurveControl.GraphicsEnd(new uint[128], new uint[128]) == 128,
            "graphics domain: a point without voltage is skipped, the first voltage drop ends the run, an empty table runs to 128 (vf_curve_units.h:72-82)");

        CurveControl.Nvml Nvml(int status, uint version, uint pstate, int min, int max, int global = -3, int globalMin = 0, int globalMax = 0) => new(7,
            (IntPtr h, ref CurveControl.NvmlClockOffset o) =>
            {
                bool asked = h == 7 && o.Version == 0x01000018 && o.Type == 0 && o.Pstate == 0;
                (o.Version, o.Pstate, o.MinClockOffsetMHz, o.MaxClockOffsetMHz) = (version, pstate, min, max);
                return asked ? status : -2;
            },
            (IntPtr h, out int value) =>
            {
                value = 0;
                return global;
            },
            (IntPtr h, out int lo, out int hi) =>
            {
                (lo, hi) = (globalMin, globalMax);
                return global;
            });
        check(CurveControl.NvmlRange(Nvml(0, 0x01000018, 0, -1000, 1000)) == (-1000000, 1000000, "NVML P0 graphics offset range") &&
            CurveControl.NvmlRange(Nvml(0, 0x02000018, 0, -1000, 1000, 0, -500, 500)) == (-500000, 500000, "NVML global graphics offset range") &&
            CurveControl.NvmlRange(Nvml(0, 0x01000018, 8, -1000, 1000, 0, -500, 500)) == (-500000, 500000, "NVML global graphics offset range") &&
            CurveControl.NvmlRange(Nvml(0, 0x01000018, 0, 5, -5, 0, -500, 500)) == null && CurveControl.NvmlRange(Nvml(3, 0x01000018, 0, -1000, 1000)) == null &&
            CurveControl.NvmlRange(Nvml(0, 0x01000018, 0, -3000000, 1000)) == null && CurveControl.NvmlRange(null) == null,
            "range from NVML: P0 graphics MHz x 1000; a P0 answer with the wrong version or pstate falls back to the global surface; a valid P0 answer with min > max gives no range; failures, overflow and no NVML give none (nvml_exact_clock_control.h:25-51, nvml_clock_observation.h:15-25, main_runtime_nvml.cpp:121-140, vf_offset_range_runtime.h:30-38)");
        var versions = new List<uint>();
        var fromP0 = CurveControl.Pstates20Range(b =>
        {
            versions.Add(BitConverter.ToUInt32(b, 0));
            if (b.Length != 7416 || versions.Count == 1) return -9;
            Pstates(true).AsSpan(4).CopyTo(b.AsSpan(4));
            return 0;
        });
        var fromAny = CurveControl.Pstates20Range(b =>
        {
            Pstates(false).AsSpan(4).CopyTo(b.AsSpan(4));
            return 0;
        });
        check(fromP0 == (-1000000, 1500000, "Pstates20 P0 graphics range") && versions.SequenceEqual([0x00031CF8u, 0x00021CF8u]) && fromAny == (-300000, 2000000, "Pstates20 graphics range") && CurveControl.Pstates20Range(_ => -1) == null,
            $"range from Pstates20: version 3 then 2; the editable P0 graphics range, the memory domain ignored; without an editable P0 entry any editable graphics range (gpu_backend.cpp:471-530, gpu_core.h:287-288): {fromP0}, {fromAny}");

        var a = new CurveControl.Adapter(true, 0x1A2B10DE, 0x205E1458, true, 1, 0);
        var b2 = a with { Bus = 2 };
        var at2 = new CurveControl.Identity(0x1A2B10DE, 0x205E1458, 0, 2, 0, true, 0);
        var noLocation = a with { Located = false };
        check(CurveControl.Select([a, b2], at2, out _) == 1 && CurveControl.Select([a], at2, out _) == -1 && CurveControl.Select([a, b2 with { Bus = 3 }], at2, out _) == -1 &&
            CurveControl.Select([noLocation, noLocation], at2, out _) == -1 && CurveControl.Select([noLocation, a with { DeviceId = 0x3C4D10DE, Located = false }], at2, out _) == 0 &&
            CurveControl.Select([noLocation, a with { PciValid = false, DeviceId = 0, SubsystemId = 0 }], at2, out _) == -1 && CurveControl.Select([a], null, out _) == 0 && CurveControl.Select([a, b2], null, out _) == -1 &&
            CurveControl.Select([a with { PciValid = false }], at2, out _) == 0,
            "selection: twins told apart by PCI bus; a location mismatch or two matches fail; without a location only a unique model matches; no NVML identity works for one GPU only (main_runtime_nvml_selection.h:7-112, gpu_adapter_identity.h:13-20)");
        check(CurveControl.Select([b2 with { SubsystemId = 0x11111111 }], at2, out _) == -1 && CurveControl.Select([b2 with { SubsystemId = 0 }], at2, out _) == 0 && CurveControl.Select([b2], at2 with { Function = 1 }, out _) == -1 &&
            CurveControl.Select([b2], at2 with { Function = 1, HaveFunction = false }, out _) == 0 && CurveControl.Select([b2], at2 with { Domain = 1 }, out _) == -1 && CurveControl.Select([b2 with { DeviceId = 0x10DE1A2B }], at2, out _) == 0,
            "selection: a subsystem mismatch fails unless one side is 0; function 1 fails, an unparsed function is ignored; domain must be 0; the vendor word may sit on either side (main_runtime_nvml_selection.h:28-35)");
        check(CurveControl.DeviceIdsMatch(0x1A2B10DE, 0x1A2B) && CurveControl.DeviceIdsMatch(0x10DE1A2B, 0x1A2B10DE) && !CurveControl.DeviceIdsMatch(0x1A2B10DE, 0x1A2A10DE) && !CurveControl.DeviceIdsMatch(0, 0x1A2B) &&
            !CurveControl.DeviceIdsMatch(0x10DE, 0x1A2B10DE) && CurveControl.DeviceIdsMatch(0x10DE, 0x10DE), "device ids: bare and packed in either word compare equal; vendor-only and zero never match a device (gpu_selection_policy.h:12-43)");
        bool parsed = CurveControl.ParseBdf("00000000:01:00.0", out uint d0, out uint b0, out uint s0, out uint f0) & CurveControl.ParseBdf(" 0000:2B:1F.7\r\n", out uint d1, out uint b1, out uint s1, out uint f1);
        check(parsed && (d0, b0, s0, f0, d1, b1, s1, f1) == (0u, 1u, 0u, 0u, 0u, 0x2Bu, 0x1Fu, 7u) &&
            new[] { "0000:01:20.0", "0000:01:00.8", "000000000:01:00.0", "0000:01:00", "10000:01:00.0", "", "0000:01:00.0x", "0000:100:00.0" }.All(t => !CurveControl.ParseBdf(t, out _, out _, out _, out _)),
            "bus id text: domain:bus:device.function in hex with up to 8 digits each, domain <= FFFF, bus <= FF, device <= 1F, function <= 7, surrounding blanks allowed (gpu_selection_policy.h:310-347)");

        string missingPath = Path.Combine(AppContext.BaseDirectory, "aptest_missing", "nvapi64.dll");
        var missing = CurveControl.Open(missingPath);
        var offline = new CurveControl(missing);
        check(!File.Exists(missingPath) && missing.Driver == null && missing.Error == $"{missingPath} could not be loaded" && offline.ReadCurve() == null && offline.WriteOffsets([0]) == missing.Error && offline.ResetCurve() == missing.Error,
            $"unavailable: a missing NvAPI image gives no driver and an error, without an exception: {missing.Error}");
        string kernel = Path.Combine(Environment.SystemDirectory, "kernel32.dll");
        var noExport = CurveControl.Open(kernel);
        check(noExport.Driver == null && noExport.Error == $"{kernel} does not export nvapi_QueryInterface", $"unavailable: a DLL without nvapi_QueryInterface gives no driver: {noExport.Error}");
    }

    public static void RealCard(Action<bool, string> check)
    {
        var live = new CurveControl().Read(out string? liveError);
        if (live == null || live.Count == 0) check(false, $"real card (read-only): ReadCurve gave {(live == null ? "nothing" : "0 points")}; elevated {Environment.IsPrivilegedProcess}; error: {liveError}");
        else
        {
            static string Show(VfPoint p) => $"{p.MicroVolts / 1000.0:F1} mV {p.FrequencyKHz / 1000.0:F1} MHz offset {p.OffsetKHz} kHz";
            bool monotonic = live.Zip(live.Skip(1)).All(x => x.Second.MicroVolts >= x.First.MicroVolts && x.Second.FrequencyKHz >= x.First.FrequencyKHz);
            bool plausible = live.All(p => p.MicroVolts is >= 450000 and <= 1250000 && p.FrequencyKHz is > 0 and <= 3500000);
            check(monotonic && plausible, $"real card (read-only): {live.Count} VF points; first {Show(live[0])}, middle (#{live.Count / 2}) {Show(live[live.Count / 2])}, last {Show(live[^1])}; " +
                $"voltage {live.Min(p => p.MicroVolts)}..{live.Max(p => p.MicroVolts)} uV, frequency {live.Min(p => p.FrequencyKHz)}..{live.Max(p => p.FrequencyKHz)} kHz; monotonic {monotonic}, within 0.45-1.25 V and 0-3.5 GHz {plausible}");
        }
    }
}
