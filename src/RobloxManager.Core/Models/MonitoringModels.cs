namespace RobloxManager.Core.Models;

public enum InstanceStatus
{
    /// <summary>Process exists but has no visible top-level window yet.</summary>
    Starting,
    Running,

    /// <summary>No window for more than a minute (e.g. Roblox resident in the system tray).</summary>
    Background,
    NotResponding,
    Exited,
}

/// <summary>One sample of a tracked process taken by <see cref="Processes.ProcessScanner"/>.</summary>
public sealed record ProcessSample
{
    public required ProcessIdentity Identity { get; init; }
    public required string ProcessName { get; init; }
    public int ParentPid { get; init; }
    public int ThreadCount { get; init; }
    public int HandleCount { get; init; }

    /// <summary>Working Set: memory currently resident in physical RAM (shared + private pages).</summary>
    public long WorkingSetBytes { get; init; }

    public long PeakWorkingSetBytes { get; init; }

    /// <summary>Private Bytes: private committed memory (commit charge) — what a Job memory limit restricts.</summary>
    public long PrivateBytes { get; init; }

    /// <summary>CPU usage as a percentage of the WHOLE machine (all logical processors = 100 %). Null on the first sample.</summary>
    public double? CpuPercent { get; init; }

    public IntPtr MainWindowHandle { get; init; }
    public string? WindowTitle { get; init; }
    public InstanceStatus Status { get; init; }
    public bool? IsInJob { get; init; }
    public DateTime SampledAtUtc { get; init; }
}

public sealed record SystemMetrics
{
    public long TotalPhysicalBytes { get; init; }
    public long AvailablePhysicalBytes { get; init; }
    public double? SystemCpuPercent { get; init; }
    public int LogicalProcessorCount { get; init; }
}

public sealed record GpuProcessUsage
{
    public int Pid { get; init; }

    /// <summary>Same method as Task Manager: busiest engine for this process.</summary>
    public double? UtilizationPercent { get; init; }

    public string? EngineType { get; init; }
    public long? DedicatedBytes { get; init; }
    public long? SharedBytes { get; init; }
    public IReadOnlyDictionary<string, double> EngineTypeUtilization { get; init; } = new Dictionary<string, double>();
}

public sealed record GpuAdapterSnapshot
{
    public required string LuidKey { get; init; }
    public string Name { get; init; } = "GPU";
    public long? DedicatedTotalBytes { get; init; }
    public long? DedicatedUsedBytes { get; init; }
    public long? SharedUsedBytes { get; init; }
    public double? UtilizationPercent { get; init; }
    public double? TemperatureC { get; init; }
    public double? PowerWatts { get; init; }
    public string? VendorSource { get; init; }
}

public sealed record GpuSnapshot
{
    public bool IsAvailable { get; init; }
    public string? UnavailableReason { get; init; }
    public double? TotalUtilizationPercent { get; init; }
    public long? TotalDedicatedUsedBytes { get; init; }
    public long? TotalDedicatedBytes { get; init; }
    public IReadOnlyList<GpuAdapterSnapshot> Adapters { get; init; } = Array.Empty<GpuAdapterSnapshot>();
    public IReadOnlyDictionary<int, GpuProcessUsage> Processes { get; init; } = new Dictionary<int, GpuProcessUsage>();

    public static GpuSnapshot Unavailable(string reason) => new() { IsAvailable = false, UnavailableReason = reason };
}

public sealed record FpsStats
{
    public int Pid { get; init; }
    public double? Current { get; init; }
    public double? Average { get; init; }
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public double? OnePercentLow { get; init; }
    public double? AverageFrameTimeMs { get; init; }
    public int SecondsMeasured { get; init; }
    public IReadOnlyList<double> History { get; init; } = Array.Empty<double>();
}

public enum FpsMonitorState
{
    Disabled,
    Starting,
    Running,
    RequiresElevation,
    Failed,
}

public sealed record FpsMonitorStatus(FpsMonitorState State, string Message)
{
    public bool IsRunning => State == FpsMonitorState.Running;
}

public sealed record InstanceMetrics
{
    public required ProcessSample Process { get; init; }
    public GpuProcessUsage? Gpu { get; init; }
    public FpsStats? Fps { get; init; }
    public AppliedLimitState? Limits { get; init; }
}

public sealed record MonitoringSnapshot
{
    public DateTime TimestampUtc { get; init; }
    public IReadOnlyList<InstanceMetrics> Instances { get; init; } = Array.Empty<InstanceMetrics>();
    public required SystemMetrics System { get; init; }
    public required GpuSnapshot Gpu { get; init; }
    public required FpsMonitorStatus FpsStatus { get; init; }
    public IReadOnlyList<ProcessIdentity> Added { get; init; } = Array.Empty<ProcessIdentity>();
    public IReadOnlyList<ProcessIdentity> Exited { get; init; } = Array.Empty<ProcessIdentity>();

    public long TotalWorkingSetBytes => Instances.Sum(i => i.Process.WorkingSetBytes);
    public long TotalPrivateBytes => Instances.Sum(i => i.Process.PrivateBytes);
    public double TotalCpuPercent => Instances.Sum(i => i.Process.CpuPercent ?? 0);
}
