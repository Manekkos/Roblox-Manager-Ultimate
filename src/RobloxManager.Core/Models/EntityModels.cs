namespace RobloxManager.Core.Models;

/// <summary>
/// A locally registered Roblox account: public profile data plus user metadata. The saved session (if any) is kept
/// DPAPI-encrypted in the database and is never loaded into this object; passwords are never stored.
/// </summary>
public sealed class Account
{
    public long Id { get; set; }
    public long? RobloxUserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? Alias { get; set; }

    /// <summary>Private notes. Encrypted at rest with DPAPI (CurrentUser).</summary>
    public string? Notes { get; set; }

    public string? AvatarUrl { get; set; }
    public string? AvatarCachePath { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? LastVerifiedUtc { get; set; }

    /// <summary>True when a session is saved (the session itself is only read on demand, see AccountRepository.GetSession).</summary>
    public bool HasSession { get; set; }

    public SessionState SessionState { get; set; }

    public DateTime? SessionUpdatedUtc { get; set; }

    /// <summary>Resource profile applied automatically to instances launched with this account.</summary>
    public long? ProfileId { get; set; }

    public long? DefaultPlaceId { get; set; }

    public DateTime? LastLaunchUtc { get; set; }

    /// <summary>Position in the Accounts page (also the order the anti-AFK and "Organizar ventanas" follow).</summary>
    public int SortOrder { get; set; }

    public string Title => string.IsNullOrWhiteSpace(Alias) ? (DisplayName ?? Username) : Alias!;
}

public enum SessionState
{
    None = 0,
    Valid = 1,
    Expired = 2,
}

public sealed class ResourceProfile
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsBuiltIn { get; set; }
    public int? MemoryLimitMb { get; set; }
    public MemoryLimitMode MemoryMode { get; set; } = MemoryLimitMode.Hard;
    public int? JobMemoryLimitMb { get; set; }
    public int? WorkingSetMaxMb { get; set; }
    public double? CpuLimitPercent { get; set; }
    public ulong? AffinityMask { get; set; }
    public bool BackgroundLightMode { get; set; }
    public bool IncludeChildProcesses { get; set; }
    public bool MonitorGpu { get; set; } = true;
    public bool MonitorFps { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }

    public ResourceLimitRequest ToRequest(bool allowBelowCurrentUsage = false) => new()
    {
        ProcessMemoryLimitBytes = MemoryLimitMb is > 0 ? MemoryLimitMb.Value * 1024L * 1024L : null,
        MemoryMode = MemoryMode,
        JobMemoryLimitBytes = JobMemoryLimitMb is > 0 ? JobMemoryLimitMb.Value * 1024L * 1024L : null,
        WorkingSetMaxBytes = WorkingSetMaxMb is > 0 ? WorkingSetMaxMb.Value * 1024L * 1024L : null,
        CpuRatePercent = CpuLimitPercent is > 0 ? CpuLimitPercent : null,
        AffinityMask = AffinityMask is > 0 ? AffinityMask : null,
        IncludeChildProcesses = IncludeChildProcesses,
        BackgroundLightMode = BackgroundLightMode,
        AllowBelowCurrentUsage = allowBelowCurrentUsage,
    };

    public ResourceProfile Clone() => (ResourceProfile)MemberwiseClone();
}

/// <summary>An instance ever seen by the app, keyed by PID + creation time + path.</summary>
public sealed class InstanceRecord
{
    public long Id { get; set; }
    public int Pid { get; set; }
    public long CreationTimeFileTime { get; set; }
    public string ExecutablePath { get; set; } = string.Empty;
    public long? AccountId { get; set; }
    public long? ProfileId { get; set; }
    public string? Label { get; set; }
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
    public DateTime? ExitedUtc { get; set; }

    public ProcessIdentity Identity => new(Pid, CreationTimeFileTime, ExecutablePath);
}

public enum LimitRecordStatus
{
    Applied,
    Partial,
    Failed,
    Removed,
}

public sealed class ResourceLimitRecord
{
    public long Id { get; set; }
    public long InstanceId { get; set; }
    public long? ProfileId { get; set; }
    public long? ProcessMemoryLimitBytes { get; set; }
    public MemoryLimitMode MemoryMode { get; set; }
    public long? JobMemoryLimitBytes { get; set; }
    public long? WorkingSetMaxBytes { get; set; }
    public double? CpuRatePercent { get; set; }
    public ulong? AffinityMask { get; set; }
    public LimitRecordStatus Status { get; set; }
    public string? Details { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class PerformanceSample
{
    public long Id { get; set; }
    public DateTime TimestampUtc { get; set; }
    public long? InstanceId { get; set; }
    public int Pid { get; set; }
    public double WorkingSetMb { get; set; }
    public double PrivateMb { get; set; }
    public double CpuPercent { get; set; }
    public double? GpuPercent { get; set; }
    public double? DedicatedVramMb { get; set; }
    public double? SharedVramMb { get; set; }
    public double? Fps { get; set; }
}

/// <summary>Strongly typed application settings persisted in the Settings table.</summary>
public sealed class AppSettings
{
    public const string DefaultTargetProcess = "RobloxPlayerBeta.exe";

    public int RefreshIntervalMs { get; set; } = 1000;
    public string TargetProcessNames { get; set; } = DefaultTargetProcess;
    public bool AutoApplyDefaultProfile { get; set; }
    public long? DefaultProfileId { get; set; }
    public bool RemoveLimitsOnExit { get; set; } = true;
    public bool HistoryEnabled { get; set; } = true;
    public int HistoryIntervalSeconds { get; set; } = 10;
    public int HistoryRetentionDays { get; set; } = 7;
    public bool GpuMonitoringEnabled { get; set; } = true;
    public bool FpsMonitoringEnabled { get; set; } = true;
    public bool VendorGpuAdaptersEnabled { get; set; } = true;
    public int MemoryWarningPercent { get; set; } = 90;
    public long? DefaultPlaceId { get; set; }
    public bool ConfirmBeforeClosingInstances { get; set; } = true;

    /// <summary>Hold Roblox's singleton mutex so several accounts can play at the same time.</summary>
    public bool MultiInstanceEnabled { get; set; } = true;

    /// <summary>Pause between launches when starting several accounts (Roblox needs time to start each client).</summary>
    public int LaunchDelaySeconds { get; set; } = 8;

    /// <summary>Show "Playing Roblox Manager Ultimate" with the logo in the user's Discord profile.</summary>
    public bool DiscordRichPresenceEnabled { get; set; } = true;

    /// <summary>Include account count, open instances and total hours in the Discord status.</summary>
    public bool DiscordShowStats { get; set; } = true;

    /// <summary>Discord application id (from discord.com/developers). Empty = the id built into this release.</summary>
    public string DiscordApplicationId { get; set; } = string.Empty;

    /// <summary>Look for a new version on GitHub when the app opens (and every few hours while it runs).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Version the user rejected: it is not offered again when the app opens (Settings can still install it).</summary>
    public string SkippedUpdateVersion { get; set; } = string.Empty;

    /// <summary>Anti-AFK: every few minutes each Roblox window gets one click/key press, in the Accounts page order.</summary>
    public bool AntiAfkEnabled { get; set; }

    /// <summary>Pause between anti-AFK rounds (Roblox disconnects after 20 minutes without input).</summary>
    public int AntiAfkIntervalSeconds { get; set; } = 120;

    public RobloxManager.Core.Processes.AntiAfkAction AntiAfkAction { get; set; } = RobloxManager.Core.Processes.AntiAfkAction.RightClick;

    /// <summary>Left clicks per window when the anti-AFK uses left clicks.</summary>
    public int AntiAfkClickCount { get; set; } = RobloxManager.Core.Processes.AntiAfkInput.DefaultClicks;

    /// <summary>Rename each Roblox window to "Roblox · account" so the windows can be told apart in the taskbar and Alt+Tab.</summary>
    public bool ShowAccountInWindowTitle { get; set; }

    /// <summary>Tell the user when an account's instance disconnects, freezes or closes by itself.</summary>
    public bool DisconnectAlertsEnabled { get; set; } = true;

    /// <summary>Closing (X) or minimizing the window leaves the app running in the system tray (anti-AFK and alerts keep working).</summary>
    public bool KeepInTray { get; set; }

    /// <summary>Ctrl+Alt+A / O / R work from any window (also from inside Roblox).</summary>
    public bool GlobalHotkeysEnabled { get; set; } = true;

    /// <summary>Arrange the Roblox windows by themselves a few seconds after a new one opens.</summary>
    public bool AutoArrangeWindows { get; set; }

    /// <summary>Monitor where new Roblox windows open and are arranged (<c>ScreenMonitor.Id</c>). Empty = wherever Roblox opens them.
    /// Belongs to this PC, so it is not part of the synced profile.</summary>
    public string RobloxMonitorId { get; set; } = string.Empty;

    public bool DisconnectAlertSound { get; set; } = true;

    /// <summary>Optional Discord webhook (https://discord.com/api/webhooks/…) that also receives the alerts. Empty = none.</summary>
    public string DisconnectWebhookUrl { get; set; } = string.Empty;

    public IReadOnlyList<string> GetTargetProcessNames() =>
        TargetProcessNames.Split(new[] { ';', ',', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n : n + ".exe")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
