using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MyDBMS.WinForms.Realtime;

/// <summary>
/// Reads real Windows host/process metrics. No synthetic values are used here.
/// CPU percentage is calculated from deltas returned by GetSystemTimes.
/// </summary>
internal sealed class SystemMetricCollector
{
    private NativeFileTime _previousIdle;
    private NativeFileTime _previousKernel;
    private NativeFileTime _previousUser;
    private bool _hasPreviousCpuSample;

    public SystemMetricCollector()
    {
        EnsureWindows();
        PrimeCpuCounters();
    }

    public SystemMetricSample Read(long sampleNumber)
    {
        DateTime timestampUtc = DateTime.UtcNow;
        double cpuLoad = ReadCpuLoadPercent();
        MemoryStatusEx memory = ReadMemoryStatus();

        ulong totalBytes = memory.TotalPhysical;
        ulong availableBytes = memory.AvailablePhysical;
        ulong usedBytes = totalBytes >= availableBytes ? totalBytes - availableBytes : 0;
        double totalMb = ToMegabytes(totalBytes);
        double freeMb = ToMegabytes(availableBytes);
        double usedMb = ToMegabytes(usedBytes);
        double memoryUsage = totalBytes == 0 ? 0 : (usedBytes * 100.0 / totalBytes);

        using Process process = Process.GetCurrentProcess();
        double processMemoryMb = process.WorkingSet64 / (1024.0 * 1024.0);
        int threadCount = process.Threads.Count;

        string quality = cpuLoad >= 85.0 || memoryUsage >= 90.0 ? "WARNING" : "GOOD";
        if (cpuLoad < 0 || cpuLoad > 100 || memoryUsage < 0 || memoryUsage > 100 ||
            double.IsNaN(cpuLoad) || double.IsNaN(memoryUsage))
        {
            quality = "BAD";
        }

        return new SystemMetricSample(
            timestampUtc,
            sampleNumber,
            Math.Clamp(cpuLoad, 0.0, 100.0),
            totalMb,
            usedMb,
            freeMb,
            Math.Clamp(memoryUsage, 0.0, 100.0),
            processMemoryMb,
            threadCount,
            quality);
    }

    private void PrimeCpuCounters()
    {
        if (!GetSystemTimes(out _previousIdle, out _previousKernel, out _previousUser))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows не предоставила системные счётчики CPU (GetSystemTimes).");
        _hasPreviousCpuSample = true;
    }

    private double ReadCpuLoadPercent()
    {
        if (!GetSystemTimes(out NativeFileTime idle, out NativeFileTime kernel, out NativeFileTime user))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось прочитать загрузку процессора.");

        if (!_hasPreviousCpuSample)
        {
            _previousIdle = idle;
            _previousKernel = kernel;
            _previousUser = user;
            _hasPreviousCpuSample = true;
            return 0;
        }

        ulong idleDelta = idle.ToUInt64() - _previousIdle.ToUInt64();
        ulong kernelDelta = kernel.ToUInt64() - _previousKernel.ToUInt64();
        ulong userDelta = user.ToUInt64() - _previousUser.ToUInt64();

        _previousIdle = idle;
        _previousKernel = kernel;
        _previousUser = user;

        ulong totalDelta = kernelDelta + userDelta;
        if (totalDelta == 0) return 0;

        // Kernel time includes idle time, so subtract the idle delta from total CPU time.
        double busy = totalDelta > idleDelta ? totalDelta - idleDelta : 0;
        return Math.Clamp(busy * 100.0 / totalDelta, 0.0, 100.0);
    }

    private static MemoryStatusEx ReadMemoryStatus()
    {
        var status = new MemoryStatusEx
        {
            Length = (uint)Marshal.SizeOf<MemoryStatusEx>()
        };
        if (!GlobalMemoryStatusEx(ref status))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось прочитать состояние оперативной памяти.");
        return status;
    }

    private static double ToMegabytes(ulong bytes) => bytes / (1024.0 * 1024.0);

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Сбор системных метрик работает только в Windows.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;

        public readonly ulong ToUInt64() => ((ulong)HighDateTime << 32) | LowDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out NativeFileTime idleTime,
        out NativeFileTime kernelTime,
        out NativeFileTime userTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}

internal sealed record SystemMetricSample(
    DateTime TimestampUtc,
    long SampleNumber,
    double CpuLoadPercent,
    double RamTotalMb,
    double RamUsedMb,
    double RamFreeMb,
    double RamUsagePercent,
    double ProcessMemoryMb,
    int ThreadCount,
    string Quality)
{
    public Dictionary<string, object?> ToDatabaseValues() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["TimestampUtc"] = TimestampUtc,
        ["SampleNumber"] = SampleNumber,
        ["CpuLoadPercent"] = CpuLoadPercent,
        ["RamTotalMb"] = RamTotalMb,
        ["RamUsedMb"] = RamUsedMb,
        ["RamFreeMb"] = RamFreeMb,
        ["RamUsagePercent"] = RamUsagePercent,
        ["ProcessMemoryMb"] = ProcessMemoryMb,
        ["ThreadCount"] = ThreadCount,
        ["Quality"] = Quality
    };
}
