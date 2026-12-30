using System.Runtime.InteropServices;

internal sealed record GpuInfo(AdapterId Id, string Name, uint VendorId, uint DeviceId,
    double? DedicatedCapacityMiB, double SharedCapacityMiB, double? ThermalWarningC);
internal sealed record GpuSample(GpuInfo Info, AdapterLoad? Load, double? TemperatureC);

internal sealed class WindowsGpu : IDisposable
{
    private const int NoMoreAdapters = unchecked((int)0x887a0002);
    private const uint AdapterPerfData = 62;
    private const uint AdapterPerfCaps = 63;
    private const uint SoftwareAdapter = 2;
    private const double MiB = 1048576d;
    private static readonly Guid FactoryInterface = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private readonly List<(GpuInfo Info, uint Handle)> adapters = [];
    public string? Error { get; private set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint Low; public uint High; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Description
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public Luid AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAdapter { public Luid Luid; public uint Handle; }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryAdapter { public uint Handle, Type; public IntPtr Data; public uint Size; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceData
    {
        public uint PhysicalIndex;
        public ulong MemoryFrequency, MaximumMemoryFrequency, MaximumOverclockFrequency, MemoryBandwidth, PcieBandwidth;
        public uint FanRpm, Power, Temperature;
        public byte PowerStateOverride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceCaps
    {
        public uint PhysicalIndex;
        public ulong MaximumMemoryBandwidth, MaximumPcieBandwidth;
        public uint MaximumFanRpm, MaximumTemperature, WarningTemperature;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter adapter);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTQueryAdapterInfo(ref QueryAdapter query);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTCloseAdapter(in uint handle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumerateAdapter(IntPtr factory, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadDescription(IntPtr adapter, out Description desc);

    public WindowsGpu()
    {
        try { Enumerate(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException)
        {
            Error = $"DXGI adapter inventory unavailable (0x{ex.HResult:X8}).";
        }
    }

    private void Enumerate()
    {
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(in FactoryInterface, out var factory));
        try
        {
            // IDXGIFactory1::EnumAdapters1 and IDXGIAdapter1::GetDesc1, including inherited COM slots.
            var enumerate = Method<EnumerateAdapter>(factory, 12);
            for (uint index = 0; index < 64; index++)
            {
                int result = enumerate(factory, index, out var adapter);
                if (result == NoMoreAdapters) break;
                Marshal.ThrowExceptionForHR(result);
                try
                {
                    if (Method<ReadDescription>(adapter, 10)(adapter, out var desc) != 0 ||
                        (desc.Flags & SoftwareAdapter) != 0) continue;
                    var id = new AdapterId(desc.AdapterLuid.High, desc.AdapterLuid.Low);
                    var open = new OpenAdapter { Luid = desc.AdapterLuid };
                    uint handle = D3DKMTOpenAdapterFromLuid(ref open) == 0 ? open.Handle : 0;
                    var caps = Read<PerformanceCaps>(handle, AdapterPerfCaps);
                    double? threshold = DecodeTemperature(caps?.WarningTemperature);
                    if (caps is { MaximumTemperature: > 0 } limits && limits.WarningTemperature > limits.MaximumTemperature)
                        threshold = null;
                    var dedicatedBytes = desc.DedicatedVideoMemory.ToUInt64();
                    adapters.Add((new GpuInfo(id, desc.Name, desc.VendorId, desc.DeviceId,
                        dedicatedBytes > 0 ? dedicatedBytes / MiB : null,
                        desc.SharedSystemMemory.ToUInt64() / MiB, threshold), handle));
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
    }

    public GpuSample[] Sample(CounterSample counters) => adapters.Select(adapter =>
    {
        var performance = Read<PerformanceData>(adapter.Handle, AdapterPerfData);
        return new GpuSample(adapter.Info, counters.Adapters.GetValueOrDefault(adapter.Info.Id),
            DecodeTemperature(performance?.Temperature));
    }).ToArray();

    internal static double? DecodeTemperature(uint? deciCelsius) =>
        deciCelsius is > 0 and <= 2000 ? deciCelsius.Value / 10d : null;

    internal static bool ValidAbi() => Marshal.SizeOf<Description>() == 312 &&
        Marshal.SizeOf<QueryAdapter>() == 24 && Marshal.SizeOf<PerformanceData>() == 64 &&
        Marshal.OffsetOf<PerformanceData>(nameof(PerformanceData.Temperature)).ToInt32() == 56 &&
        Marshal.SizeOf<PerformanceCaps>() == 40;

    private static T? Read<T>(uint handle, uint type) where T : unmanaged
    {
        if (handle == 0) return null;
        int size = Marshal.SizeOf<T>();
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            // PhysicalAdapterIndex zero selects the first physical device in a linked adapter.
            Marshal.StructureToPtr(default(T), memory, false);
            var query = new QueryAdapter { Handle = handle, Type = type, Data = memory, Size = (uint)size };
            return D3DKMTQueryAdapterInfo(ref query) == 0 ? Marshal.PtrToStructure<T>(memory) : null;
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    private static T Method<T>(IntPtr instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    public void Dispose()
    {
        foreach (var adapter in adapters)
        {
            uint handle = adapter.Handle;
            if (handle != 0) D3DKMTCloseAdapter(in handle);
        }
        adapters.Clear();
    }
}
