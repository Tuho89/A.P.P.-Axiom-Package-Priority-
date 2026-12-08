using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace AxiomPackagePriority;

static class SessionStore
{
    const uint Magic = 0x4E535041;
    const int Version = 1, Keep = 5, HashBytes = 32, GpuColumns = 24, MemoryColumns = 9, ProgramColumns = 7, Columns = 6 + GpuColumns + MemoryColumns + ProgramColumns;
    const string Extension = ".apsession", Stamp = "yyyyMMdd-HHmmss";
    static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    public static string Save(Session session, string folder, IReadOnlyList<DateTime>? ends = null)
    {
        string dir = Path.Combine(folder, Safe(session.Program));
        string path = Path.Combine(dir, session.Start.ToString(Stamp, CultureInfo.InvariantCulture) + Extension);
        var names = session.Rows.SelectMany(r => new[] { r.Gpu?.Name, r.Program?.Name }).OfType<string>().Distinct().ToList();
        var index = names.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => (long)x.i);
        var low = new long[Columns];
        var high = new long[Columns];
        var seen = new bool[Columns];
        foreach (var row in session.Rows)
        {
            var values = Values(row, index);
            for (int c = 0; c < Columns; c++)
                if (values[c] is long v)
                {
                    (low[c], high[c]) = seen[c] ? (Math.Min(low[c], v), Math.Max(high[c], v)) : (v, v);
                    seen[c] = true;
                }
        }
        using var body = new MemoryStream();
        using (var w = new BinaryWriter(body, Encoding.UTF8, true))
        {
            w.Write(Magic);
            w.Write(Version);
            w.Write(session.Program);
            Write(w, session.Start);
            Write(w, session.End);
            w.Write(session.Cycle);
            w.Write(session.CpuStart);
            w.Write(session.GpuCandidate);
            w.Write((int)session.Mode);
            w.Write(names.Count);
            names.ForEach(w.Write);
            w.Write(session.Events.Count);
            foreach (var e in session.Events)
            {
                w.Write(e.Second);
                w.Write(e.Text);
            }
            w.Write(session.Rows.Count);
            var widths = new int[Columns];
            for (int c = 0; c < Columns; c++)
            {
                widths[c] = (71 - BitOperations.LeadingZeroCount((ulong)(high[c] - low[c]))) / 8;
                w.Write(low[c]);
                w.Write((byte)widths[c]);
            }
            foreach (var row in session.Rows)
            {
                var values = Values(row, index);
                for (int c = 0; c < Columns; c++)
                {
                    ulong offset = values[c] is long v ? (ulong)(v - low[c]) : 0;
                    for (int b = 0; b < widths[c]; b++) w.Write((byte)(offset >> 8 * b));
                }
            }
        }
        body.Write(SHA256.HashData(body.GetBuffer().AsSpan(0, (int)body.Length)));
        Directory.CreateDirectory(dir);
        string temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            body.WriteTo(stream);
            stream.Flush(true);
        }
        File.Move(temp, path, true);
        foreach (string old in List(folder, session.Program).Skip(Keep).Where(old => !(ends ?? []).Any(end => Holds(old, end)))) File.Delete(old);
        return path;
    }

    public static (DateTime Start, DateTime End)? Times(string path)
    {
        try
        {
            using var r = new BinaryReader(File.OpenRead(path));
            if (r.ReadUInt32() != Magic || r.ReadInt32() != Version) return null;
            r.ReadString();
            return (Time(r), Time(r));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    public static string?[] Cycles(string folder, string program, IReadOnlyList<DateTime> ends)
    {
        var sessions = List(folder, program);
        return [.. Enumerable.Range(0, Learning.Cycles).Select(k => k < ends.Count ? sessions.FirstOrDefault(path => Holds(path, ends[k])) : k == ends.Count ? sessions.FirstOrDefault() : null)];
    }

    static bool Holds(string path, DateTime end) => end != default && Times(path) is { } t && t.Start <= end && end <= t.End;

    public static Session Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        try
        {
            using var r = new BinaryReader(new MemoryStream(bytes));
            if (r.ReadUInt32() != Magic) throw new InvalidDataException($"{path} is not a session file");
            int version = r.ReadInt32();
            if (version != Version) throw new InvalidDataException($"{path} has unknown version {version}");
            int body = bytes.Length - HashBytes;
            if (body < 8 || !SHA256.HashData(bytes.AsSpan(0, body)).AsSpan().SequenceEqual(bytes.AsSpan(body))) throw new InvalidDataException($"{path} is corrupt: checksum mismatch");
            string program = r.ReadString();
            DateTime start = Time(r), end = Time(r);
            int cycle = r.ReadInt32(), cpuStart = r.ReadInt32(), gpuCandidate = r.ReadInt32();
            var mode = (GpuMode)r.ReadInt32();
            var names = Enumerable.Range(0, r.ReadInt32()).Select(_ => r.ReadString()).ToList();
            var events = Enumerable.Range(0, r.ReadInt32()).Select(_ => new SessionEvent(r.ReadInt64(), r.ReadString())).ToArray();
            var rows = new SessionRow[r.ReadInt32()];
            var columns = Enumerable.Range(0, Columns).Select(_ => (Low: r.ReadInt64(), Width: r.ReadByte())).ToArray();
            var values = new long[Columns];
            for (int i = 0; i < rows.Length; i++)
            {
                for (int c = 0; c < Columns; c++)
                {
                    ulong offset = 0;
                    for (int b = 0; b < columns[c].Width; b++) offset |= (ulong)r.ReadByte() << 8 * b;
                    values[c] = columns[c].Low + (long)offset;
                }
                rows[i] = Row(values, names);
            }
            return new Session(program, start, end, cycle, cpuStart, gpuCandidate, mode, rows, events);
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException($"{path} is corrupt: {e.Message}", e);
        }
    }

    public static IReadOnlyList<string> List(string folder, string program)
    {
        string dir = Path.Combine(folder, Safe(program));
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*" + Extension)
            .Select(f => (f, ok: DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time), time))
            .Where(s => s.ok).OrderByDescending(s => s.time).Select(s => s.f).ToList();
    }

    public static string Safe(string program)
    {
        string safe = string.Concat(program.Select(c => Invalid.Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        return safe.Length == 0 ? "_" : safe;
    }

    static void Write(BinaryWriter w, DateTime time)
    {
        w.Write(time.Ticks);
        w.Write((byte)time.Kind);
    }

    static DateTime Time(BinaryReader r) => new(r.ReadInt64(), (DateTimeKind)r.ReadByte());

    static long? Bits(double? value) => value is double v ? BitConverter.SingleToInt32Bits((float)v) : null;

    static long?[] Values(SessionRow r, Dictionary<string, long> names)
    {
        var (g, m, p) = (r.Gpu, r.Memory, r.Program);
        return
        [
            (g == null ? 0 : 1) | (m == null ? 0 : 2) | (p == null ? 0 : 4), r.Second, Bits(r.Fps), Bits(r.CpuBusy), r.CpuThreads, r.LiveCores,
            g == null ? null : names[g.Name], g?.GraphicsMHz, g?.MemoryMHz, g?.MaxGraphicsMHz, g?.MaxMemoryMHz,
            Bits(g?.PowerW), Bits(g?.PowerLimitW), Bits(g?.PowerMinW), Bits(g?.PowerMaxW), Bits(g?.PowerDefaultW),
            g?.TemperatureC, g?.LoadPercent, g?.MemoryLoadPercent, (long?)g?.Reasons, g?.VramUsedMB, g?.VramTotalMB, g?.FanPercent, g?.PState,
            g?.CoreOffsetMHz, g?.MemoryOffsetMHz, g?.CoreOffsetMinMHz, g?.CoreOffsetMaxMHz, g?.MemoryOffsetMinMHz, g?.MemoryOffsetMaxMHz,
            m?.TotalMB, m?.AvailableMB, m?.FreeMB, m?.StandbyMB, m?.ModifiedMB, m?.CommitMB, m?.CommitLimitMB, Bits(m?.PageReadsPerSec), Bits(m?.PageFaultsPerSec),
            p?.Pid, p == null ? null : names[p.Name], p?.WorkingSetMB, p?.PrivateMB, Bits(p?.PageFaultsPerSec), Bits(p?.ReadMBPerSec), Bits(p?.WriteMBPerSec),
        ];
    }

    static SessionRow Row(long[] v, List<string> names)
    {
        int k = 0;
        long L() => v[k++];
        int I() => (int)v[k++];
        double D() => BitConverter.Int32BitsToSingle((int)v[k++]);
        long flags = L(), second = L();
        double fps = D(), busy = D();
        int threads = I(), cores = I();
        GpuReading? gpu = null;
        if ((flags & 1) == 0) k += GpuColumns;
        else gpu = new(names[I()], I(), I(), I(), I(), D(), D(), D(), D(), D(), I(), I(), I(), (ulong)L(), L(), L(), I(), I(), I(), I(), I(), I(), I(), I());
        MemoryReading? memory = null;
        if ((flags & 2) == 0) k += MemoryColumns;
        else memory = new(L(), L(), L(), L(), L(), L(), L(), D(), D());
        ProcessMemory? program = (flags & 4) == 0 ? null : new(I(), names[I()], L(), L(), D(), D(), D());
        return new SessionRow(second, fps, gpu, busy, threads, cores, memory, program);
    }
}
