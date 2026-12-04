namespace RobloxManager.Core.Models;

public enum MemoryLimitMode
{
    /// <summary>Strict limit via JOB_OBJECT_LIMIT_PROCESS_MEMORY: commits beyond the limit FAIL.</summary>
    Hard = 0,

    /// <summary>No enforcement: the application only warns when Private Bytes approach the value.</summary>
    WarnOnly = 1,
}

/// <summary>What the user wants applied to one instance. Null = "no limit" for that resource.</summary>
public sealed record ResourceLimitRequest
{
    /// <summary>Per-process committed (private) memory limit, bytes.</summary>
    public long? ProcessMemoryLimitBytes { get; init; }

    public MemoryLimitMode MemoryMode { get; init; } = MemoryLimitMode.Hard;

    /// <summary>Aggregate committed memory of every process in the Job, bytes.</summary>
    public long? JobMemoryLimitBytes { get; init; }

    /// <summary>
    /// Hard cap on the Working Set (RAM in use, what Task Manager shows) via SetProcessWorkingSetSizeEx(HARDWS_MAX_ENABLE).
    /// The game keeps running: pages beyond the cap move to the standby list / pagefile. No administrator rights needed.
    /// </summary>
    public long? WorkingSetMaxBytes { get; init; }

    /// <summary>CPU hard cap as % of the whole machine (all logical processors = 100 %). 0.01–100.</summary>
    public double? CpuRatePercent { get; init; }

    /// <summary>Logical processor mask (processor group 0, max 64 processors). Independent of CpuRatePercent.</summary>
    public ulong? AffinityMask { get; init; }

    /// <summary>
    /// Background light mode (like RobloxMultiHub "Max alts"): while the window is NOT in the foreground the instance
    /// runs at Idle priority with Windows efficiency mode (EcoQoS) and its working set is trimmed every 20 s.
    /// </summary>
    public bool BackgroundLightMode { get; init; }

    /// <summary>When false child processes break away silently so the Job only constrains the instance itself.</summary>
    public bool IncludeChildProcesses { get; init; }

    /// <summary>User confirmed applying a hard memory limit below the current Private Bytes.</summary>
    public bool AllowBelowCurrentUsage { get; init; }

    public bool HasHardMemoryLimit => MemoryMode == MemoryLimitMode.Hard && ProcessMemoryLimitBytes is > 0;

    public bool IsEmpty =>
        ProcessMemoryLimitBytes is null && JobMemoryLimitBytes is null && WorkingSetMaxBytes is null &&
        CpuRatePercent is null && AffinityMask is null && !BackgroundLightMode;
}

public sealed record LimitOperationResult(string Operation, bool Success, string Message, int? Win32Error = null);

public sealed class LimitApplyResult
{
    public List<LimitOperationResult> Operations { get; } = new();

    /// <summary>Set when validation needs an explicit user confirmation (e.g. limit below current usage).</summary>
    public string? ConfirmationRequired { get; set; }

    public bool Success => ConfirmationRequired is null && Operations.Count > 0 && Operations.TrueForAll(o => o.Success);

    public bool PartialSuccess => Operations.Exists(o => o.Success) && Operations.Exists(o => !o.Success);

    public LimitApplyResult Add(string operation, bool success, string message, int? win32Error = null)
    {
        Operations.Add(new LimitOperationResult(operation, success, message, win32Error));
        return this;
    }

    public string Summary => ConfirmationRequired ?? string.Join(Environment.NewLine,
        Operations.Select(o => $"{(o.Success ? "✔" : "✖")} {o.Operation}: {o.Message}"));

    public static LimitApplyResult Failure(string operation, string message, int? win32Error = null) =>
        new LimitApplyResult().Add(operation, false, message, win32Error);
}

/// <summary>Limits currently in force for an instance, as read back from Windows.</summary>
public sealed record AppliedLimitState
{
    public required ProcessIdentity Identity { get; init; }
    public long? ProcessMemoryLimitBytes { get; init; }
    public MemoryLimitMode MemoryMode { get; init; }
    public long? WarnMemoryBytes { get; init; }
    public long? JobMemoryLimitBytes { get; init; }
    public long? WorkingSetMaxBytes { get; init; }
    public double? CpuRatePercent { get; init; }
    public ulong? AffinityMask { get; init; }
    public bool BackgroundLightMode { get; init; }
    public bool IncludeChildProcesses { get; init; }
    public long PeakProcessMemoryUsedBytes { get; init; }
    public long PeakJobMemoryUsedBytes { get; init; }
    public DateTime AppliedAtUtc { get; init; }

    /// <summary>True when the values above were read back from the Job object after applying them.</summary>
    public bool VerifiedWithWindows { get; init; }

    public bool HasAnyLimit =>
        ProcessMemoryLimitBytes is not null || WarnMemoryBytes is not null || JobMemoryLimitBytes is not null ||
        WorkingSetMaxBytes is not null || CpuRatePercent is not null || AffinityMask is not null || BackgroundLightMode;
}
