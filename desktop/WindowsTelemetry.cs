using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

internal sealed record HardwareSample(long Qpc, DateTimeOffset Utc, double Interval, double ReadSeconds,
    double? Cpu, double? Ram, double? RamAvailable, double? Commit, double? CollectorCpu,
    double CollectorMiB, CounterSample Counters, GpuSample[] Gpus);

[SupportedOSPlatform("windows")]
internal sealed class WindowsTelemetry : IDisposable
{
    private const double MiB = 1048576d;
    private readonly Process self = Process.GetCurrentProcess();
    private readonly Counters counters = new();
    private readonly WindowsGpu gpu = new();
    private (long Idle, long Kernel, long User)? lastCpu = ReadCpu();
    private TimeSpan lastCollectorCpu;
    private long previousTick = Stopwatch.GetTimestamp();

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Size, Load;
        public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache,
            KernelTotal, KernelPaged, KernelNonPaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool K32GetPerformanceInfo(ref PerformanceInformation info, uint size);

    public WindowsTelemetry() => lastCollectorCpu = self.TotalProcessorTime;
    public string? GpuError => gpu.Error;

    public HardwareSample Sample()
    {
        long start = Stopwatch.GetTimestamp();
        var utc = DateTimeOffset.UtcNow;
        var cpu = ReadCpu();
        double? cpuPercent = null;
        if (cpu is { } current && lastCpu is { } prior)
        {
            long total = current.Kernel - prior.Kernel + current.User - prior.User;
            if (total > 0)
                cpuPercent = Math.Clamp(100d * (total - (current.Idle - prior.Idle)) / total, 0, 100);
        }
        lastCpu = cpu;
        var memory = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
        bool memoryAvailable = GlobalMemoryStatusEx(ref memory) && memory.Available <= memory.Total && memory.Total > 0;
        var performance = new PerformanceInformation { Size = (uint)Marshal.SizeOf<PerformanceInformation>() };
        bool commitAvailable = K32GetPerformanceInfo(ref performance, performance.Size) && performance.CommitLimit > 0;
        var extra = counters.Read();
        var adapters = gpu.Sample(extra);
        self.Refresh();
        var collectorCpu = self.TotalProcessorTime;
        double interval = (start - previousTick) / (double)Stopwatch.Frequency;
        double? overhead = interval > 0 ? Math.Max(0,
            (collectorCpu - lastCollectorCpu).TotalSeconds / interval / Environment.ProcessorCount * 100) : null;
        previousTick = start;
        lastCollectorCpu = collectorCpu;
        long end = Stopwatch.GetTimestamp();
        long midpoint = start + (end - start) / 2;
        return new(midpoint, utc.AddSeconds((midpoint - start) / (double)Stopwatch.Frequency),
            interval, (end - start) / (double)Stopwatch.Frequency, cpuPercent,
            memoryAvailable ? 100d * (memory.Total - memory.Available) / memory.Total : null,
            memoryAvailable ? memory.Available / MiB : null,
            commitAvailable ? 100d * performance.CommitTotal / performance.CommitLimit : null,
            overhead, self.WorkingSet64 / MiB, extra, adapters);
    }

    private static (long Idle, long Kernel, long User)? ReadCpu() =>
        GetSystemTimes(out long idle, out long kernel, out long user) ? (idle, kernel, user) : null;

    public static string TopMemory()
    {
        var entries = new List<(string Name, long Bytes)>();
        foreach (var proc in Process.GetProcesses())
        {
            using (proc)
            {
                try { entries.Add((proc.ProcessName, proc.PrivateMemorySize64)); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return string.Join(Environment.NewLine, entries.OrderByDescending(row => row.Bytes).Take(5)
            .Select(row => $"{row.Name}: {row.Bytes / MiB:F0} MiB private bytes"));
    }

    public void Dispose()
    {
        gpu.Dispose();
        counters.Dispose();
        self.Dispose();
    }
}
