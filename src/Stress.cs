using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AxiomPackagePriority;

sealed class GpuStress : IStressTest
{
    public const int Threads = 1 << 20;
    const int Ring = 3;

    const string Shader = """
        RWStructuredBuffer<uint> o : register(u0);
        [numthreads(256, 1, 1)]
        void main(uint3 t : SV_DispatchThreadID)
        {
            uint x = t.x * 2654435761u + 1013904223u;
            float4 v = asfloat((uint4(x, x * 3u, x * 5u, x * 7u) >> 9) | 0x3F800000u) * 0.8f - 0.7f;
            [loop] for (uint i = 0; i < 16384; i++)
            {
                float4 w = 3.9f * v;
                v = mad(-w, v, w);
                x = (x ^ asuint(v.x) ^ asuint(v.y) ^ asuint(v.z) ^ asuint(v.w)) * 1664525u + 1013904223u;
                x ^= x >> 15;
            }
            o[t.x] = x;
        }
        """;

    public string Adapter { get; private set; } = "";
    internal Action<int[]>? Reference { get; init; }
    internal int Held { get; private set; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11_BUFFER_DESC
    {
        public uint ByteWidth, Usage, BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch, DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DXGI_ADAPTER_DESC
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint AdapterLuidLowPart;
        public int AdapterLuidHighPart;
    }

    delegate uint Release(IntPtr self);
    delegate int EnumAdapters(IntPtr self, uint index, out IntPtr adapter);
    delegate int GetDesc(IntPtr self, out DXGI_ADAPTER_DESC desc);
    delegate int CreateBuffer(IntPtr self, ref D3D11_BUFFER_DESC desc, IntPtr data, out IntPtr buffer);
    delegate int CreateUnorderedAccessView(IntPtr self, IntPtr resource, IntPtr desc, out IntPtr view);
    delegate int CreateComputeShader(IntPtr self, IntPtr code, nint length, IntPtr linkage, out IntPtr shader);
    delegate int GetDeviceRemovedReason(IntPtr self);
    delegate IntPtr GetBuffer(IntPtr self);
    delegate void CSSetUnorderedAccessViews(IntPtr self, uint start, uint count, ref IntPtr views, IntPtr counts);
    delegate void CSSetShader(IntPtr self, IntPtr shader, IntPtr instances, uint count);
    delegate void Dispatch(IntPtr self, uint x, uint y, uint z);
    delegate void CopyResource(IntPtr self, IntPtr destination, IntPtr source);
    delegate int Map(IntPtr self, IntPtr resource, uint subresource, int type, uint flags, out D3D11_MAPPED_SUBRESOURCE mapped);
    delegate void Unmap(IntPtr self, IntPtr resource, uint subresource);
    delegate void Call(IntPtr self);

    static T Slot<T>(IntPtr self, int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), slot * IntPtr.Size));

    void Free(IntPtr self)
    {
        if (self != IntPtr.Zero && Slot<Release>(self, 2)(self) != 0) Held++;
    }

    public StressResult Run(TimeSpan duration, CancellationToken token)
    {
        (Held, Adapter) = (0, "");
        IntPtr factory = 0, device = 0, context = 0, code = 0, log = 0, shader = 0, output = 0, view = 0;
        var adapters = new List<IntPtr>();
        var staging = new IntPtr[Ring];
        long errors = 0;
        double rate = 0;
        string? failure = null;

        void Check(int hr, string call)
        {
            if (hr >= 0) return;
            int reason = device == 0 ? 0 : Slot<GetDeviceRemovedReason>(device, 39)(device);
            throw new ExternalException($"{call} failed 0x{hr:X8}" + (reason < 0 ? $", device removed reason 0x{reason:X8}" : ""), hr);
        }

        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            Check(CreateDXGIFactory1(ref iid, out factory), "CreateDXGIFactory1");
            var names = new List<string>();
            for (uint i = 0; Slot<EnumAdapters>(factory, 7)(factory, i, out IntPtr adapter) == 0; i++)
            {
                adapters.Add(adapter);
                Check(Slot<GetDesc>(adapter, 8)(adapter, out var info), "IDXGIAdapter::GetDesc");
                names.Add(info.Description);
            }
            int pick = names.FindIndex(n => n.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
            Adapter = pick >= 0 ? names[pick] : names.FirstOrDefault() ?? "";
            Check(D3D11CreateDevice(pick >= 0 ? adapters[pick] : 0, pick >= 0 ? 0 : 1, 0, 0, [0xb000], 1, 7, out device, out _, out context), "D3D11CreateDevice");
            byte[] source = Encoding.ASCII.GetBytes(Shader);
            int compiled = D3DCompile(source, source.Length, null, 0, 0, "main", "cs_5_0", 0, 0, out code, out log);
            if (compiled < 0)
                throw new ExternalException($"D3DCompile failed 0x{compiled:X8}" + (log == 0 ? "" : ": " + Marshal.PtrToStringAnsi(Slot<GetBuffer>(log, 3)(log), (int)Slot<GetBuffer>(log, 4)(log)).TrimEnd('\0', '\r', '\n')), compiled);
            Check(Slot<CreateComputeShader>(device, 18)(device, Slot<GetBuffer>(code, 3)(code), Slot<GetBuffer>(code, 4)(code), 0, out shader), "CreateComputeShader");
            var desc = new D3D11_BUFFER_DESC { ByteWidth = Threads * 4, BindFlags = 0x80, MiscFlags = 0x40, StructureByteStride = 4 };
            Check(Slot<CreateBuffer>(device, 3)(device, ref desc, 0, out output), "CreateBuffer");
            desc = new D3D11_BUFFER_DESC { ByteWidth = Threads * 4, Usage = 3, CPUAccessFlags = 0x20000 };
            for (int i = 0; i < Ring; i++) Check(Slot<CreateBuffer>(device, 3)(device, ref desc, 0, out staging[i]), "CreateBuffer");
            Check(Slot<CreateUnorderedAccessView>(device, 8)(device, output, 0, out view), "CreateUnorderedAccessView");
            Slot<CSSetShader>(context, 69)(context, shader, 0, 0);
            Slot<CSSetUnorderedAccessViews>(context, 68)(context, 0, 1, ref view, 0);
            var dispatch = Slot<Dispatch>(context, 41);
            var copy = Slot<CopyResource>(context, 47);
            var flush = Slot<Call>(context, 111);
            var map = Slot<Map>(context, 14);
            var unmap = Slot<Unmap>(context, 15);
            var removed = Slot<GetDeviceRemovedReason>(device, 39);
            var reference = new int[Threads];
            var result = new int[Threads];
            long sent = 0, done = 0;
            double first = 0;
            var clock = Stopwatch.StartNew();
            while (true)
            {
                if (!token.IsCancellationRequested && clock.Elapsed < duration && sent - done < Ring)
                {
                    dispatch(context, Threads / 256, 1, 1);
                    copy(context, staging[sent++ % Ring], output);
                    flush(context);
                    continue;
                }
                if (done == sent) break;
                IntPtr target = staging[done % Ring];
                Check(map(context, target, 0, 1, 0, out var mapped), "Map");
                Marshal.Copy(mapped.pData, done == 0 ? reference : result, 0, Threads);
                unmap(context, target, 0);
                Check(removed(device), "GetDeviceRemovedReason");
                if (done++ == 0)
                {
                    Reference?.Invoke(reference);
                    first = clock.Elapsed.TotalSeconds;
                    continue;
                }
                if (!result.AsSpan().SequenceEqual(reference))
                    for (int i = 0; i < Threads; i++)
                        if (result[i] != reference[i]) errors++;
                rate = (done - 1) / (clock.Elapsed.TotalSeconds - first);
            }
            if (token.IsCancellationRequested) failure = "cancelled";
        }
        catch (Exception e)
        {
            failure = e.Message;
        }
        finally
        {
            foreach (IntPtr buffer in staging) Free(buffer);
            Free(view);
            Free(output);
            Free(shader);
            Free(log);
            Free(code);
            if (context != 0)
            {
                Slot<Call>(context, 110)(context);
                Slot<Call>(context, 111)(context);
            }
            Free(context);
            Free(device);
            adapters.ForEach(Free);
            Free(factory);
        }
        return new StressResult(failure == null, errors, rate, failure);
    }

    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int[] levels, uint count, uint sdk, out IntPtr device, out int level, out IntPtr context);

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    static extern int D3DCompile(byte[] source, nint size, string? name, IntPtr defines, IntPtr include, string entry, string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);
}
