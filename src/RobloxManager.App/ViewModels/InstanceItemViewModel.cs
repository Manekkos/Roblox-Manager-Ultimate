using CommunityToolkit.Mvvm.ComponentModel;
using RobloxManager.App.Controls;
using RobloxManager.App.Services;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;

namespace RobloxManager.App.ViewModels;

/// <summary>Live, bindable state of one detected Roblox instance.</summary>
public sealed partial class InstanceItemViewModel : ObservableObject
{
    public InstanceItemViewModel(ProcessIdentity identity)
    {
        Identity = identity;
    }

    public ProcessIdentity Identity { get; }

    public string Key => Identity.Key;

    public int Pid => Identity.Pid;

    public string ExecutablePath => Identity.ExecutablePath;

    public DateTime StartedLocal => Identity.CreationTimeUtc.ToLocalTime();

    public SeriesBuffer CpuSeries { get; } = new(60);

    public SeriesBuffer RamSeries { get; } = new(60);

    public SeriesBuffer GpuSeries { get; } = new(60);

    public SeriesBuffer FpsSeries { get; } = new(60);

    [ObservableProperty] private int _number;
    [ObservableProperty] private long _recordId;
    [ObservableProperty] private string? _label;
    [ObservableProperty] private string _displayName = L.T("Roblox Instance");
    [ObservableProperty] private string? _windowTitle;
    [ObservableProperty] private IntPtr _windowHandle;
    [ObservableProperty] private string _statusKey = "starting";
    [ObservableProperty] private string _statusText = L.T("Iniciando");
    [ObservableProperty] private string _uptimeText = string.Empty;
    [ObservableProperty] private int _threadCount;
    [ObservableProperty] private int _handleCount;

    [ObservableProperty] private long _workingSetBytes;
    [ObservableProperty] private long _privateBytes;
    [ObservableProperty] private long _peakWorkingSetBytes;
    [ObservableProperty] private string _workingSetText = Format.NotAvailable;
    [ObservableProperty] private string _privateText = Format.NotAvailable;
    [ObservableProperty] private double? _cpuPercent;
    [ObservableProperty] private string _cpuText = "…";

    [ObservableProperty] private double? _gpuPercent;
    [ObservableProperty] private string _gpuText = Format.NotAvailable;
    [ObservableProperty] private string _gpuEngineText = Format.NotAvailable;
    [ObservableProperty] private string _dedicatedVramText = Format.NotAvailable;
    [ObservableProperty] private string _sharedVramText = Format.NotAvailable;

    [ObservableProperty] private double? _fps;
    [ObservableProperty] private string _fpsText = Format.NotAvailable;
    [ObservableProperty] private string _fpsAverageText = Format.NotAvailable;
    [ObservableProperty] private string _fpsMinText = Format.NotAvailable;
    [ObservableProperty] private string _fpsMaxText = Format.NotAvailable;
    [ObservableProperty] private string _fpsLowText = Format.NotAvailable;
    [ObservableProperty] private string _frameTimeText = Format.NotAvailable;
    [ObservableProperty] private string _fpsStatusText = string.Empty;

    [ObservableProperty] private bool? _isInJob;
    [ObservableProperty] private AppliedLimitState? _limits;
    [ObservableProperty] private bool _hasLimits;
    [ObservableProperty] private bool _hasMemoryLimit;
    [ObservableProperty] private string _memoryLimitText = L.T("Sin límite");
    [ObservableProperty] private double _memoryLimitUsagePercent;
    [ObservableProperty] private string _memoryLimitUsageText = string.Empty;
    [ObservableProperty] private bool _isMemoryWarning;
    [ObservableProperty] private string _cpuLimitText = L.T("Sin límite");
    [ObservableProperty] private string _affinityText = L.T("Todos los procesadores");
    [ObservableProperty] private string _workingSetLimitText = L.T("Sin límite");
    [ObservableProperty] private string _jobMemoryLimitText = L.T("Sin límite");
    [ObservableProperty] private string _lightModeText = L.T("No");

    [ObservableProperty] private long? _accountId;
    [ObservableProperty] private string _accountName = L.T("Sin cuenta asociada");
    [ObservableProperty] private long? _profileId;
    [ObservableProperty] private string _profileName = L.T("Sin perfil");

    [ObservableProperty] private string? _lastResultText;
    [ObservableProperty] private bool _lastResultOk;

    partial void OnLabelChanged(string? value) => UpdateDisplayName();

    partial void OnNumberChanged(int value) => UpdateDisplayName();

    private void UpdateDisplayName() =>
        DisplayName = string.IsNullOrWhiteSpace(Label) ? L.F("Roblox Instance #{0}", Number) : Label!;

    public void Update(InstanceMetrics metrics, int warnPercent, FpsMonitorStatus fpsStatus)
    {
        var p = metrics.Process;
        WindowTitle = p.WindowTitle;
        WindowHandle = p.MainWindowHandle;
        ThreadCount = p.ThreadCount;
        HandleCount = p.HandleCount;
        UptimeText = Format.Duration(DateTime.UtcNow - Identity.CreationTimeUtc);
        (StatusKey, StatusText) = p.Status switch
        {
            InstanceStatus.Running => ("running", L.T("En ejecución")),
            InstanceStatus.NotResponding => ("notresponding", L.T("No responde")),
            InstanceStatus.Exited => ("muted", L.T("Cerrada")),
            InstanceStatus.Background => ("info", L.T("En segundo plano (bandeja)")),
            _ => ("starting", L.T("Sin ventana / iniciando")),
        };

        WorkingSetBytes = p.WorkingSetBytes;
        PrivateBytes = p.PrivateBytes;
        PeakWorkingSetBytes = p.PeakWorkingSetBytes;
        WorkingSetText = Format.Mb(p.WorkingSetBytes);
        PrivateText = Format.Mb(p.PrivateBytes);
        CpuPercent = p.CpuPercent;
        CpuText = p.CpuPercent is null ? "…" : Format.Percent(p.CpuPercent);
        IsInJob = p.IsInJob;

        CpuSeries.Push(p.CpuPercent ?? 0);
        RamSeries.Push(p.WorkingSetBytes / 1024d / 1024d);

        var gpu = metrics.Gpu;
        GpuPercent = gpu?.UtilizationPercent;
        GpuText = Format.Percent(gpu?.UtilizationPercent);
        GpuEngineText = gpu?.EngineType ?? Format.NotAvailable;
        DedicatedVramText = Format.Mb(gpu?.DedicatedBytes);
        SharedVramText = Format.Mb(gpu?.SharedBytes);
        GpuSeries.Push(gpu?.UtilizationPercent ?? 0);

        var fps = metrics.Fps;
        Fps = fps?.Current;
        FpsText = Format.Number(fps?.Current);
        FpsAverageText = Format.Number(fps?.Average, "0.#");
        FpsMinText = Format.Number(fps?.Minimum);
        FpsMaxText = Format.Number(fps?.Maximum);
        FpsLowText = Format.Number(fps?.OnePercentLow, "0.#");
        FrameTimeText = fps?.AverageFrameTimeMs is { } ft ? $"{ft:0.0} ms" : Format.NotAvailable;
        FpsStatusText = fpsStatus.IsRunning
            ? (fps is null ? L.T("Sin eventos Present aún (¿ventana minimizada o API no compatible?).") : L.F("Medido durante {0} s (ETW).", fps.SecondsMeasured))
            : fpsStatus.Message;
        if (fps is not null)
        {
            FpsSeries.ReplaceAll(fps.History);
        }

        UpdateLimits(metrics.Limits, warnPercent);
    }

    private void UpdateLimits(AppliedLimitState? limits, int warnPercent)
    {
        Limits = limits;
        HasLimits = limits?.HasAnyLimit == true;

        long? memLimit = limits?.ProcessMemoryLimitBytes ?? limits?.WarnMemoryBytes;
        HasMemoryLimit = memLimit is not null || limits?.WorkingSetMaxBytes is not null;
        LightModeText = limits?.BackgroundLightMode == true ? L.T("Activo") : L.T("No");
        if (limits?.WorkingSetMaxBytes is { } wsCap && wsCap > 0)
        {
            // Primary RAM limit: RAM in use (Task Manager number) vs its cap
            double pct = WorkingSetBytes * 100.0 / wsCap;
            MemoryLimitUsagePercent = Math.Clamp(pct, 0, 100);
            MemoryLimitUsageText = L.F("{0} en uso / {1}", Format.Mb(WorkingSetBytes), Format.Mb(wsCap));
            MemoryLimitText = L.F("{0} en uso", Format.Mb(wsCap));
            IsMemoryWarning = false; // at the cap Windows pages out instead of failing: nothing to warn about
        }
        else if (memLimit is { } limit && limit > 0)
        {
            double pct = PrivateBytes * 100.0 / limit;
            MemoryLimitUsagePercent = Math.Clamp(pct, 0, 100);
            MemoryLimitUsageText = $"{Format.Mb(PrivateBytes)} / {Format.Mb(limit)} ({pct:0} %)";
            MemoryLimitText = limits!.ProcessMemoryLimitBytes is not null
                ? L.F("{0} comprometida (estricto)", Format.Mb(limit))
                : L.F("{0} comprometida (aviso)", Format.Mb(limit));
            IsMemoryWarning = pct >= warnPercent;
        }
        else
        {
            MemoryLimitUsagePercent = 0;
            MemoryLimitUsageText = string.Empty;
            MemoryLimitText = L.T("Sin límite");
            IsMemoryWarning = false;
        }

        JobMemoryLimitText = limits?.JobMemoryLimitBytes is { } job ? Format.Mb(job) : L.T("Sin límite");
        WorkingSetLimitText = limits?.WorkingSetMaxBytes is { } ws ? Format.Mb(ws) : L.T("Sin límite");
        CpuLimitText = limits?.CpuRatePercent is { } cpu ? $"{cpu:0.##} % (HARD_CAP)" : L.T("Sin límite");
        AffinityText = limits?.AffinityMask is { } mask ? ResourceLimiter.DescribeMask(mask) : L.T("Todos los procesadores");
    }
}
