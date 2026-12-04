using System.Runtime.InteropServices;
using RobloxManager.Core.Models;
using RobloxManager.Core.Native;

namespace RobloxManager.Core.Processes;

/// <summary>Machine-wide RAM and CPU readings (GlobalMemoryStatusEx / GetSystemTimes).</summary>
public sealed class SystemInfo
{
    private long _lastIdle = -1, _lastKernel, _lastUser;

    public SystemMetrics Sample()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        long total = 0, available = 0;
        if (NativeMethods.GlobalMemoryStatusEx(ref mem))
        {
            total = (long)mem.ullTotalPhys;
            available = (long)mem.ullAvailPhys;
        }

        double? cpu = null;
        if (NativeMethods.GetSystemTimes(out long idle, out long kernel, out long user))
        {
            if (_lastIdle >= 0)
            {
                long idleDelta = idle - _lastIdle;
                long totalDelta = (kernel - _lastKernel) + (user - _lastUser); // kernel time includes idle
                if (totalDelta > 0)
                {
                    cpu = Math.Clamp((totalDelta - idleDelta) * 100.0 / totalDelta, 0, 100);
                }
            }

            _lastIdle = idle;
            _lastKernel = kernel;
            _lastUser = user;
        }

        return new SystemMetrics
        {
            TotalPhysicalBytes = total,
            AvailablePhysicalBytes = available,
            SystemCpuPercent = cpu,
            LogicalProcessorCount = ProcessHelpers.LogicalProcessorCount,
        };
    }
}
