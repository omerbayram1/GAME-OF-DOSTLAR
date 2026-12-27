using System.Runtime.InteropServices;

namespace GameLoopPerformance;

public sealed class WindowsPerformanceMonitor
{
    private ulong? _previousIdle;
    private ulong? _previousKernel;
    private ulong? _previousUser;

    public PerformanceSnapshot Read()
    {
        if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
        {
            throw new InvalidOperationException("Windows sistem CPU sayaçları okunamadı.");
        }

        var idle = ToUInt64(idleTime);
        var kernel = ToUInt64(kernelTime);
        var user = ToUInt64(userTime);
        double? cpuPercent = null;
        if (_previousIdle.HasValue && _previousKernel.HasValue && _previousUser.HasValue)
        {
            var idleDelta = idle - _previousIdle.Value;
            var totalDelta = (kernel - _previousKernel.Value) + (user - _previousUser.Value);
            if (totalDelta > 0)
            {
                cpuPercent = Math.Clamp((double)(totalDelta - idleDelta) / totalDelta * 100, 0, 100);
            }
        }

        _previousIdle = idle;
        _previousKernel = kernel;
        _previousUser = user;

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref memory))
        {
            throw new InvalidOperationException("Windows bellek sayaçları okunamadı.");
        }

        return new PerformanceSnapshot(
            cpuPercent,
            memory.TotalPhysical - memory.AvailablePhysical,
            memory.TotalPhysical);
    }

    private static ulong ToUInt64(System.Runtime.InteropServices.ComTypes.FILETIME value) =>
        ((ulong)(uint)value.dwHighDateTime << 32) | (uint)value.dwLowDateTime;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out System.Runtime.InteropServices.ComTypes.FILETIME idleTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME kernelTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatus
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
}
