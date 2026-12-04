using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;

namespace RobloxManager.App.ViewModels;

public sealed partial class CoreOption : ObservableObject
{
    public CoreOption(int index) => Index = index;

    public int Index { get; }

    public string Label => $"CPU {Index}";

    [ObservableProperty] private bool _isSelected = true;
}

/// <summary>Form used to configure limits (instances, resource manager and profiles share it).</summary>
public sealed partial class LimitEditorViewModel : ObservableObject
{
    public LimitEditorViewModel()
    {
        ulong system = ProcessHelpers.SystemAffinityMask;
        for (int i = 0; i < 64; i++)
        {
            if ((system & (1UL << i)) != 0)
            {
                var core = new CoreOption(i);
                core.PropertyChanged += (_, _) => OnPropertyChanged(nameof(AffinitySummary));
                Cores.Add(core);
            }
        }

        LogicalProcessors = ProcessHelpers.LogicalProcessorCount;
    }

    public ObservableCollection<CoreOption> Cores { get; } = new();

    public int LogicalProcessors { get; }

    public IReadOnlyList<string> MemoryUnits { get; } = new[] { "MB", "GB" };

    [ObservableProperty] private bool _memoryEnabled;
    [ObservableProperty] private double _memoryValue = 4096;
    [ObservableProperty] private string _memoryUnit = "MB";
    [ObservableProperty] private bool _isHardMode = true;
    [ObservableProperty] private bool _jobMemoryEnabled;
    [ObservableProperty] private double _jobMemoryMb = 4096;
    [ObservableProperty] private bool _workingSetEnabled;
    [ObservableProperty] private double _workingSetMb = 750;
    [ObservableProperty] private bool _backgroundLightMode;
    [ObservableProperty] private bool _cpuEnabled;
    [ObservableProperty] private double _cpuPercent = 30;
    [ObservableProperty] private bool _affinityEnabled;
    [ObservableProperty] private bool _includeChildProcesses;
    [ObservableProperty] private string? _validationError;

    public bool IsWarnMode
    {
        get => !IsHardMode;
        set => IsHardMode = !value;
    }

    partial void OnIsHardModeChanged(bool value) => OnPropertyChanged(nameof(IsWarnMode));

    partial void OnCpuPercentChanged(double value) => OnPropertyChanged(nameof(CpuEquivalentText));

    partial void OnAffinityEnabledChanged(bool value) => OnPropertyChanged(nameof(AffinitySummary));

    public string CpuEquivalentText =>
        L.F("{0:0.##} % de toda la CPU ≈ {1:0.##} de {2} procesadores lógicos a plena carga.", CpuPercent, CpuPercent / 100.0 * LogicalProcessors, LogicalProcessors);

    public string AffinitySummary
    {
        get
        {
            if (!AffinityEnabled)
            {
                return L.T("Sin restricción de afinidad.");
            }

            int count = Cores.Count(c => c.IsSelected);
            return L.F("{0} de {1} procesadores lógicos seleccionados.", count, Cores.Count);
        }
    }

    public long MemoryBytes => (long)(MemoryValue * (MemoryUnit == "GB" ? 1024d * 1024 * 1024 : 1024d * 1024));

    [RelayCommand]
    private void SelectAllCores(string? mode)
    {
        for (int i = 0; i < Cores.Count; i++)
        {
            Cores[i].IsSelected = mode switch
            {
                "none" => false,
                "half" => i < Math.Max(1, Cores.Count / 2),
                "even" => i % 2 == 0,
                _ => true,
            };
        }
    }

    public void Reset()
    {
        MemoryEnabled = JobMemoryEnabled = WorkingSetEnabled = CpuEnabled = AffinityEnabled = IncludeChildProcesses = BackgroundLightMode = false;
        IsHardMode = true;
        MemoryUnit = "MB";
        ValidationError = null;
        SelectAllCores("all");
    }

    public void LoadFromState(AppliedLimitState? state)
    {
        Reset();
        if (state is null)
        {
            return;
        }

        if ((state.ProcessMemoryLimitBytes ?? state.WarnMemoryBytes) is { } mem)
        {
            MemoryEnabled = true;
            MemoryUnit = "MB";
            MemoryValue = mem / 1024d / 1024d;
            IsHardMode = state.ProcessMemoryLimitBytes is not null;
        }

        if (state.JobMemoryLimitBytes is { } job)
        {
            JobMemoryEnabled = true;
            JobMemoryMb = job / 1024d / 1024d;
        }

        if (state.WorkingSetMaxBytes is { } ws)
        {
            WorkingSetEnabled = true;
            WorkingSetMb = ws / 1024d / 1024d;
        }

        if (state.CpuRatePercent is { } cpu)
        {
            CpuEnabled = true;
            CpuPercent = cpu;
        }

        if (state.AffinityMask is { } mask)
        {
            AffinityEnabled = true;
            ApplyMask(mask);
        }

        IncludeChildProcesses = state.IncludeChildProcesses;
        BackgroundLightMode = state.BackgroundLightMode;
    }

    public void LoadFromProfile(ResourceProfile profile)
    {
        Reset();
        if (profile.MemoryLimitMb is { } mem)
        {
            MemoryEnabled = true;
            MemoryValue = mem;
            MemoryUnit = "MB";
        }

        IsHardMode = profile.MemoryMode == MemoryLimitMode.Hard;
        if (profile.JobMemoryLimitMb is { } job)
        {
            JobMemoryEnabled = true;
            JobMemoryMb = job;
        }

        if (profile.WorkingSetMaxMb is { } ws)
        {
            WorkingSetEnabled = true;
            WorkingSetMb = ws;
        }

        if (profile.CpuLimitPercent is { } cpu)
        {
            CpuEnabled = true;
            CpuPercent = cpu;
        }

        if (profile.AffinityMask is { } mask)
        {
            AffinityEnabled = true;
            ApplyMask(mask);
        }

        IncludeChildProcesses = profile.IncludeChildProcesses;
        BackgroundLightMode = profile.BackgroundLightMode;
    }

    private void ApplyMask(ulong mask)
    {
        foreach (var core in Cores)
        {
            core.IsSelected = (mask & (1UL << core.Index)) != 0;
        }
    }

    private ulong SelectedMask() => Cores.Where(c => c.IsSelected).Aggregate(0UL, (m, c) => m | (1UL << c.Index));

    /// <summary>Builds and validates a request. Returns null and sets <see cref="ValidationError"/> on invalid input.</summary>
    public ResourceLimitRequest? BuildRequest()
    {
        var request = new ResourceLimitRequest
        {
            ProcessMemoryLimitBytes = MemoryEnabled ? MemoryBytes : null,
            MemoryMode = IsHardMode ? MemoryLimitMode.Hard : MemoryLimitMode.WarnOnly,
            JobMemoryLimitBytes = JobMemoryEnabled ? (long)(JobMemoryMb * 1024 * 1024) : null,
            WorkingSetMaxBytes = WorkingSetEnabled ? (long)(WorkingSetMb * 1024 * 1024) : null,
            CpuRatePercent = CpuEnabled ? CpuPercent : null,
            AffinityMask = AffinityEnabled ? SelectedMask() : null,
            IncludeChildProcesses = IncludeChildProcesses,
            BackgroundLightMode = BackgroundLightMode,
        };

        ValidationError = ResourceLimiter.Validate(request);
        return ValidationError is null ? request : null;
    }

    public bool WriteToProfile(ResourceProfile profile)
    {
        if (BuildRequest() is null)
        {
            return false;
        }

        profile.MemoryLimitMb = MemoryEnabled ? (int)Math.Round(MemoryBytes / 1024d / 1024d) : null;
        profile.MemoryMode = IsHardMode ? MemoryLimitMode.Hard : MemoryLimitMode.WarnOnly;
        profile.JobMemoryLimitMb = JobMemoryEnabled ? (int)Math.Round(JobMemoryMb) : null;
        profile.WorkingSetMaxMb = WorkingSetEnabled ? (int)Math.Round(WorkingSetMb) : null;
        profile.CpuLimitPercent = CpuEnabled ? Math.Round(CpuPercent, 2) : null;
        profile.AffinityMask = AffinityEnabled ? SelectedMask() : null;
        profile.IncludeChildProcesses = IncludeChildProcesses;
        profile.BackgroundLightMode = BackgroundLightMode;
        return true;
    }
}
