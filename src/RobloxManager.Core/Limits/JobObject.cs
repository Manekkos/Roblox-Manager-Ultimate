using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RobloxManager.Core.Native;

namespace RobloxManager.Core.Limits;

/// <summary>Values read back from a Job object (what Windows actually enforces).</summary>
public sealed record JobLimitsSnapshot
{
    public long? ProcessMemoryLimitBytes { get; init; }
    public long? JobMemoryLimitBytes { get; init; }
    public long? WorkingSetMinBytes { get; init; }
    public long? WorkingSetMaxBytes { get; init; }
    public double? CpuRatePercent { get; init; }
    public bool CpuHardCap { get; init; }
    public bool SilentBreakaway { get; init; }
    public long PeakProcessMemoryUsedBytes { get; init; }
    public long PeakJobMemoryUsedBytes { get; init; }
    public int ActiveProcesses { get; init; }
}

/// <summary>Configuration written with JobObjectExtendedLimitInformation.</summary>
public sealed record JobMemorySettings
{
    public long? ProcessMemoryLimitBytes { get; init; }
    public long? JobMemoryLimitBytes { get; init; }
    public long? WorkingSetMaxBytes { get; init; }
    public bool SilentBreakaway { get; init; } = true;
}

/// <summary>
/// Safe wrapper over a Windows Job Object. The handle is released on Dispose. KILL_ON_JOB_CLOSE is never
/// used, so closing/disposing never terminates member processes. Throws <see cref="Win32Exception"/> on failure.
/// </summary>
public sealed class JobObject : IDisposable
{
    /// <summary>Minimum working set Windows accepts alongside a maximum (the min cannot be zero).</summary>
    public const long MinimumWorkingSetBytes = 1L * 1024 * 1024;

    private readonly SafeJobHandle _handle;

    private JobObject(SafeJobHandle handle, string? name)
    {
        _handle = handle;
        Name = name;
    }

    public string? Name { get; }

    public bool IsClosed => _handle.IsClosed;

    public static JobObject Create(string? name = null)
    {
        var handle = NativeMethods.CreateJobObject(IntPtr.Zero, name);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }

        return new JobObject(handle, name);
    }

    internal void AssignProcess(SafeProcessHandle process)
    {
        if (!NativeMethods.AssignProcessToJobObject(_handle, process))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public void SetMemorySettings(JobMemorySettings settings)
    {
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        var flags = JobLimitFlags.None;

        if (settings.SilentBreakaway)
        {
            flags |= JobLimitFlags.SilentBreakawayOk;
        }

        if (settings.ProcessMemoryLimitBytes is > 0)
        {
            flags |= JobLimitFlags.ProcessMemory;
            info.ProcessMemoryLimit = (nuint)settings.ProcessMemoryLimitBytes.Value;
        }

        if (settings.JobMemoryLimitBytes is > 0)
        {
            flags |= JobLimitFlags.JobMemory;
            info.JobMemoryLimit = (nuint)settings.JobMemoryLimitBytes.Value;
        }

        if (settings.WorkingSetMaxBytes is > 0)
        {
            flags |= JobLimitFlags.WorkingSet;
            info.BasicLimitInformation.MinimumWorkingSetSize = (nuint)Math.Min(MinimumWorkingSetBytes, settings.WorkingSetMaxBytes.Value);
            info.BasicLimitInformation.MaximumWorkingSetSize = (nuint)settings.WorkingSetMaxBytes.Value;
        }

        info.BasicLimitInformation.LimitFlags = flags;
        if (!NativeMethods.SetInformationJobObject(_handle, JobObjectInfoClass.ExtendedLimitInformation, ref info,
                (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    /// <summary>
    /// Sets a CPU hard cap. <paramref name="percent"/> is a share of ALL logical processors
    /// (Windows CpuRate = percent × 100 cycles per 10,000). Null disables CPU rate control.
    /// </summary>
    public void SetCpuRate(double? percent)
    {
        var info = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION();
        if (percent is > 0)
        {
            info.ControlFlags = JobCpuRateControlFlags.Enable | JobCpuRateControlFlags.HardCap;
            info.Value = ToCpuRate(percent.Value);
        }

        if (!NativeMethods.SetInformationJobObject(_handle, JobObjectInfoClass.CpuRateControlInformation, ref info,
                (uint)Marshal.SizeOf<JOBOBJECT_CPU_RATE_CONTROL_INFORMATION>()))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public static uint ToCpuRate(double percent) => (uint)Math.Clamp(Math.Round(percent * 100.0), 1, 10_000);

    public JobLimitsSnapshot Query()
    {
        if (!NativeMethods.QueryInformationJobObject(_handle, JobObjectInfoClass.ExtendedLimitInformation, out JOBOBJECT_EXTENDED_LIMIT_INFORMATION ext,
                (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(), IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        double? cpu = null;
        bool hardCap = false;
        if (NativeMethods.QueryInformationJobObject(_handle, JobObjectInfoClass.CpuRateControlInformation, out JOBOBJECT_CPU_RATE_CONTROL_INFORMATION rate,
                (uint)Marshal.SizeOf<JOBOBJECT_CPU_RATE_CONTROL_INFORMATION>(), IntPtr.Zero) &&
            rate.ControlFlags.HasFlag(JobCpuRateControlFlags.Enable))
        {
            hardCap = rate.ControlFlags.HasFlag(JobCpuRateControlFlags.HardCap);
            if (!rate.ControlFlags.HasFlag(JobCpuRateControlFlags.WeightBased) && !rate.ControlFlags.HasFlag(JobCpuRateControlFlags.MinMaxRate))
            {
                cpu = rate.Value / 100.0;
            }
        }

        int active = 0;
        if (NativeMethods.QueryInformationJobObject(_handle, JobObjectInfoClass.BasicAccountingInformation, out JOBOBJECT_BASIC_ACCOUNTING_INFORMATION acct,
                (uint)Marshal.SizeOf<JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), IntPtr.Zero))
        {
            active = (int)acct.ActiveProcesses;
        }

        var flags = ext.BasicLimitInformation.LimitFlags;
        return new JobLimitsSnapshot
        {
            ProcessMemoryLimitBytes = flags.HasFlag(JobLimitFlags.ProcessMemory) ? (long)ext.ProcessMemoryLimit : null,
            JobMemoryLimitBytes = flags.HasFlag(JobLimitFlags.JobMemory) ? (long)ext.JobMemoryLimit : null,
            WorkingSetMinBytes = flags.HasFlag(JobLimitFlags.WorkingSet) ? (long)ext.BasicLimitInformation.MinimumWorkingSetSize : null,
            WorkingSetMaxBytes = flags.HasFlag(JobLimitFlags.WorkingSet) ? (long)ext.BasicLimitInformation.MaximumWorkingSetSize : null,
            CpuRatePercent = cpu,
            CpuHardCap = hardCap,
            SilentBreakaway = flags.HasFlag(JobLimitFlags.SilentBreakawayOk),
            PeakProcessMemoryUsedBytes = (long)ext.PeakProcessMemoryUsed,
            PeakJobMemoryUsedBytes = (long)ext.PeakJobMemoryUsed,
            ActiveProcesses = active,
        };
    }

    public void Dispose() => _handle.Dispose();
}
