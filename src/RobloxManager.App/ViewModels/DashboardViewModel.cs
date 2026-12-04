using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RobloxManager.App.Controls;
using RobloxManager.App.Services;
using RobloxManager.Core.Models;

namespace RobloxManager.App.ViewModels;

public sealed partial class DashboardViewModel : ObservableObject
{
    public DashboardViewModel(AppStore store, MainNavigation navigation)
    {
        Store = store;
        Navigation = navigation;
        store.SnapshotApplied += (_, s) => Update(s);
        store.Accounts.CollectionChanged += (_, _) => AccountCount = store.Accounts.Count;
    }

    public AppStore Store { get; }

    public MainNavigation Navigation { get; }

    public SeriesBuffer CpuSeries { get; } = new(90);

    public SeriesBuffer RamSeries { get; } = new(90);

    public SeriesBuffer GpuSeries { get; } = new(90);

    public SeriesBuffer SystemCpuSeries { get; } = new(90);

    [ObservableProperty] private int _instanceCount;
    [ObservableProperty] private int _accountCount;
    [ObservableProperty] private string _ramText = "0 MB";
    [ObservableProperty] private string _ramDetailText = string.Empty;
    [ObservableProperty] private double _ramOfSystemPercent;
    [ObservableProperty] private string _cpuText = "0 %";
    [ObservableProperty] private string _cpuDetailText = string.Empty;
    [ObservableProperty] private double _cpuValue;
    [ObservableProperty] private string _gpuText = Format.NotAvailable;
    [ObservableProperty] private string _gpuDetailText = string.Empty;
    [ObservableProperty] private double _gpuValue;
    [ObservableProperty] private string _vramText = Format.NotAvailable;
    [ObservableProperty] private string _vramDetailText = string.Empty;
    [ObservableProperty] private double _vramPercent;
    [ObservableProperty] private string _systemText = string.Empty;
    [ObservableProperty] private string _fpsStatusText = string.Empty;
    [ObservableProperty] private bool _fpsAvailable;
    [ObservableProperty] private string _limitedCountText = string.Empty;

    private void Update(MonitoringSnapshot s)
    {
        InstanceCount = s.Instances.Count;
        AccountCount = Store.Accounts.Count;

        long ws = s.TotalWorkingSetBytes;
        long priv = s.TotalPrivateBytes;
        RamText = Format.Size(ws);
        RamDetailText = L.F("En uso (Administrador de tareas) · comprometida {0}", Format.Size(priv));
        RamOfSystemPercent = s.System.TotalPhysicalBytes > 0 ? ws * 100.0 / s.System.TotalPhysicalBytes : 0;
        RamSeries.Push(ws / 1024d / 1024d);

        double cpu = s.TotalCpuPercent;
        CpuValue = Math.Min(100, cpu);
        CpuText = Format.Percent(cpu);
        CpuDetailText = L.F("Del total de {0} procesadores lógicos · Sistema {1}", s.System.LogicalProcessorCount, Format.Percent(s.System.SystemCpuPercent, "0"));
        CpuSeries.Push(cpu);
        SystemCpuSeries.Push(s.System.SystemCpuPercent ?? 0);

        if (s.Gpu.IsAvailable)
        {
            double? robloxGpu = s.Instances.Count == 0 ? 0 : s.Instances.Max(i => i.Gpu?.UtilizationPercent ?? 0);
            GpuValue = robloxGpu ?? 0;
            GpuText = Format.Percent(robloxGpu);
            GpuDetailText = L.F("GPU total del sistema: {0}", Format.Percent(s.Gpu.TotalUtilizationPercent, "0"));
            GpuSeries.Push(robloxGpu ?? 0);

            long dedicated = s.Instances.Sum(i => i.Gpu?.DedicatedBytes ?? 0);
            bool hasVram = s.Instances.Any(i => i.Gpu?.DedicatedBytes is not null) || s.Instances.Count == 0;
            VramText = hasVram ? Format.Size(dedicated) : Format.NotAvailable;
            VramPercent = s.Gpu.TotalDedicatedBytes is > 0 ? dedicated * 100.0 / s.Gpu.TotalDedicatedBytes.Value : 0;
            VramDetailText = s.Gpu.TotalDedicatedBytes is { } total
                ? L.F("de {0} dedicada · Sistema usa {1}", Format.Size(total), Format.Size(s.Gpu.TotalDedicatedUsedBytes))
                : L.T("Memoria dedicada total desconocida");
        }
        else
        {
            GpuText = Format.NotAvailable;
            GpuValue = 0;
            GpuDetailText = s.Gpu.UnavailableReason ?? string.Empty;
            VramText = Format.NotAvailable;
            VramDetailText = s.Gpu.UnavailableReason ?? string.Empty;
            VramPercent = 0;
            GpuSeries.Push(0);
        }

        SystemText = L.F("RAM del sistema: {0} de {1}", Format.Size(s.System.TotalPhysicalBytes - s.System.AvailablePhysicalBytes), Format.Size(s.System.TotalPhysicalBytes));
        FpsAvailable = s.FpsStatus.IsRunning;
        FpsStatusText = s.FpsStatus.Message;
        int limited = s.Instances.Count(i => i.Limits?.HasAnyLimit == true);
        LimitedCountText = s.Instances.Count == 0 ? L.T("Abre Roblox para empezar") : L.F("{0} con límites activos", limited);
    }

    [RelayCommand]
    private void OpenInstances() => Navigation.NavigateTo(Page.Instances);

    [RelayCommand]
    private void OpenResources(InstanceItemViewModel? item) => Navigation.NavigateTo(Page.ResourceManager, item);
}
