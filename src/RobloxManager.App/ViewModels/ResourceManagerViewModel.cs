using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RobloxManager.App.Services;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;
using RobloxManager.Core.Monitoring;
using RobloxManager.Core.Security;

namespace RobloxManager.App.ViewModels;

public sealed record GpuAdapterRow(string Name, string Utilization, string DedicatedUsed, string DedicatedTotal, string Shared, string Extra);

public sealed record LimitHistoryRow(string When, string Status, string Details);

public sealed partial class ResourceManagerViewModel : ObservableObject
{
    private readonly LimitWorkflow _workflow;
    private readonly InstanceService _service;
    private readonly MonitoringService _monitor;
    private readonly ToastService _toasts;
    private readonly DialogService _dialogs;

    private readonly RobloxManager.Data.Repositories.ProfileRepository _profiles;
    private readonly AppProfileService _appProfile;

    public ResourceManagerViewModel(AppStore store, LimitWorkflow workflow, InstanceService service, MonitoringService monitor,
        ToastService toasts, DialogService dialogs, RobloxManager.Data.Repositories.ProfileRepository profiles, AppProfileService appProfile)
    {
        Store = store;
        _workflow = workflow;
        _service = service;
        _monitor = monitor;
        _toasts = toasts;
        _dialogs = dialogs;
        _profiles = profiles;
        _appProfile = appProfile;
        store.SnapshotApplied += (_, s) => OnSnapshot(s);
        store.Instances.CollectionChanged += (_, _) =>
        {
            if (SelectedInstance is null || !store.Instances.Contains(SelectedInstance))
            {
                SelectedInstance = store.Instances.FirstOrDefault();
            }
        };
    }

    public AppStore Store { get; }

    public LimitEditorViewModel Editor { get; } = new();

    public ObservableCollection<GpuAdapterRow> Adapters { get; } = new();

    public ObservableCollection<LimitHistoryRow> History { get; } = new();

    public bool IsElevated { get; } = ElevationHelper.IsElevated;

    [ObservableProperty] private InstanceItemViewModel? _selectedInstance;
    [ObservableProperty] private ResourceProfile? _selectedProfile;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _gpuStatusText = string.Empty;
    [ObservableProperty] private string _fpsStatusText = string.Empty;
    [ObservableProperty] private bool _fpsRunning;
    [ObservableProperty] private bool _fpsNeedsElevation;
    [ObservableProperty] private string? _resultText;
    [ObservableProperty] private bool _resultOk;

    partial void OnSelectedInstanceChanged(InstanceItemViewModel? value)
    {
        SelectedProfile = null;
        Editor.LoadFromState(value?.Limits);
        ResultText = value?.LastResultText;
        ResultOk = value?.LastResultOk ?? false;
        LoadHistory();
    }

    partial void OnSelectedProfileChanged(ResourceProfile? value)
    {
        if (value is not null)
        {
            Editor.LoadFromProfile(value);
        }
    }

    private void OnSnapshot(MonitoringSnapshot s)
    {
        SelectedInstance ??= Store.Instances.FirstOrDefault();
        GpuStatusText = s.Gpu.IsAvailable
            ? L.F("Fuente: contadores de rendimiento de Windows (GPU Engine / GPU Process Memory) + DXGI. GPU total: {0}", Format.Percent(s.Gpu.TotalUtilizationPercent, "0"))
            : s.Gpu.UnavailableReason ?? L.T("GPU no disponible.");
        FpsStatusText = s.FpsStatus.Message;
        FpsRunning = s.FpsStatus.IsRunning;
        FpsNeedsElevation = s.FpsStatus.State == FpsMonitorState.RequiresElevation;

        var rows = s.Gpu.Adapters.Select(a => new GpuAdapterRow(
            a.Name,
            Format.Percent(a.UtilizationPercent, "0"),
            Format.Size(a.DedicatedUsedBytes),
            Format.Size(a.DedicatedTotalBytes),
            Format.Size(a.SharedUsedBytes),
            a.VendorSource is null ? string.Empty
                : string.Format(L.Culture, "{0}: {1} · {2}", a.VendorSource, (a.TemperatureC is { } t ? $"{t:0} °C" : Format.NotAvailable), (a.PowerWatts is { } p ? $"{p:0} W" : Format.NotAvailable)))).ToList();

        if (rows.Count != Adapters.Count || !rows.SequenceEqual(Adapters))
        {
            Adapters.Clear();
            foreach (var row in rows)
            {
                Adapters.Add(row);
            }
        }
    }

    private void LoadHistory()
    {
        History.Clear();
        if (SelectedInstance is null)
        {
            return;
        }

        foreach (var record in _service.GetLimitHistory(SelectedInstance))
        {
            History.Add(new LimitHistoryRow(record.CreatedAtUtc.ToLocalTime().ToString(L.T("dd/MM HH:mm:ss")), record.Status switch
            {
                LimitRecordStatus.Applied => L.T("Aplicado"),
                LimitRecordStatus.Partial => L.T("Parcial"),
                LimitRecordStatus.Failed => L.T("Fallido"),
                _ => L.T("Eliminado"),
            }, record.Details ?? string.Empty));
        }
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (SelectedInstance is not { } item)
        {
            return;
        }

        var request = Editor.BuildRequest();
        if (request is null)
        {
            _toasts.Show(L.T("Revisa los valores"), Editor.ValidationError ?? L.T("Valores no válidos."), ToastKind.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _workflow.ApplyAsync(item, request, SelectedProfile?.Id);
            if (result is not null)
            {
                ResultText = result.Summary;
                ResultOk = result.Success;
            }

            LoadHistory();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (SelectedInstance is not { } item)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _workflow.RemoveAsync(item);
            ResultText = result.Summary;
            ResultOk = result.Success;
            Editor.Reset();
            SelectedProfile = null;
            LoadHistory();
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------------- Minimal configuration optimizer ----------------

    private CancellationTokenSource? _optimizerCts;

    [ObservableProperty] private bool _isOptimizing;
    [ObservableProperty] private int _optimizerPercent;
    [ObservableProperty] private string? _optimizerStatus;
    [ObservableProperty] private OptimizerResult? _optimizerResult;
    [ObservableProperty] private string? _optimizerSummary;

    [RelayCommand]
    private async Task StartOptimizerAsync()
    {
        if (SelectedInstance is not { } item || IsOptimizing)
        {
            return;
        }

        IsOptimizing = true;
        OptimizerResult = null;
        OptimizerSummary = null;
        OptimizerPercent = 0;
        OptimizerStatus = L.T("Preparando…");
        _optimizerCts = new CancellationTokenSource();
        var progress = new Progress<OptimizerProgress>(p =>
        {
            OptimizerPercent = p.Percent;
            OptimizerStatus = p.Message;
        });

        try
        {
            var identity = item.Identity;
            var token = _optimizerCts.Token;
            var result = await Task.Run(() => new MemoryOptimizer().RunAsync(identity, progress, token));
            OptimizerResult = result.Success ? result : null;
            OptimizerStatus = result.Message;
            OptimizerSummary = result.Success
                ? L.F("RAM mínima estable: {0} MB por instancia (usa activamente ≈{1} MB).\n", result.RecommendedRamMb, result.ActiveSetMb) +
                  L.F("CPU medida: media {0:0.0} %, pico {1:0.0} % → tope recomendado {2:0.#} % + modo ligero en segundo plano.\n", result.AverageCpuPercent, result.PeakCpuPercent, result.RecommendedCpuPercent) +
                  L.F("Con esa configuración tu PC puede tener ≈{0} instancias a la vez (reservando 4 GB para Windows).", result.InstancesThatFit)
                : null;
            _toasts.Show(result.Success ? L.T("Configuración mínima calculada") : L.T("No se pudo calcular"), result.Message,
                result.Success ? ToastKind.Success : ToastKind.Warning, 10);
        }
        finally
        {
            IsOptimizing = false;
            _optimizerCts.Dispose();
            _optimizerCts = null;
        }
    }

    [RelayCommand]
    private void CancelOptimizer() => _optimizerCts?.Cancel();

    private ResourceLimitRequest? OptimizedRequest() => OptimizerResult?.ToProfile("tmp").ToRequest();

    [RelayCommand]
    private async Task ApplyOptimizedAsync()
    {
        if (SelectedInstance is not { } item || OptimizedRequest() is not { } request)
        {
            return;
        }

        var result = await _workflow.ApplyAsync(item, request, null);
        if (result is not null)
        {
            ResultText = result.Summary;
            ResultOk = result.Success;
            Editor.LoadFromState(item.Limits);
            LoadHistory();
        }
    }

    [RelayCommand]
    private async Task SaveOptimizedProfileAsync()
    {
        if (OptimizerResult is not { } optimized)
        {
            return;
        }

        string spanishName = L.N("Óptimo (calculado)");
        string name = L.T(spanishName);
        var profile = optimized.ToProfile(name);
        var names = L.Variants(spanishName); // the profile may have been created while the app was in the other language
        var existing = _profiles.GetAll().FirstOrDefault(p => names.Contains(p.Name, StringComparer.OrdinalIgnoreCase));
        if (existing is not null)
        {
            profile.Id = existing.Id;
            profile.CreatedAtUtc = existing.CreatedAtUtc;
            _profiles.Update(profile);
        }
        else
        {
            profile = _profiles.Insert(profile);
        }

        Store.ReplaceProfiles(_profiles.GetAll());
        _appProfile.MarkDirty();
        int applied = 0;
        foreach (var instance in Store.Instances.ToList())
        {
            var r = await _workflow.ApplyAsync(instance, profile.ToRequest(), profile.Id);
            if (r?.Success == true)
            {
                applied++;
            }
        }

        _toasts.Show(L.T("Perfil «Óptimo (calculado)» guardado"), L.F("Aplicado a {0} de {1} instancias. Asígnalo a tus cuentas en Accounts para que se aplique al pulsar Jugar.", applied, Store.Instances.Count),
            ToastKind.Success, 10);
    }

    [RelayCommand]
    private void TrimNow()
    {
        if (SelectedInstance is not { } item)
        {
            return;
        }

        var r = ResourceLimiter.TrimNow(item.Identity);
        _toasts.Show(r.Success ? L.T("RAM liberada") : L.T("No se pudo liberar"), r.Success ? L.F("{0}: las páginas pasan a memoria en espera; Roblox recarga solo lo que use.", item.DisplayName) : r.Message,
            r.Success ? ToastKind.Success : ToastKind.Warning, 5);
    }

    [RelayCommand]
    private async Task ToggleFpsAsync()
    {
        if (_monitor.Fps.Status.IsRunning)
        {
            await Task.Run(_monitor.Fps.Stop);
        }
        else
        {
            bool ok = await Task.Run(_monitor.Fps.Start);
            if (!ok)
            {
                _toasts.Show(L.T("FPS no disponible"), _monitor.Fps.Status.Message, ToastKind.Warning, 8);
            }
        }

        FpsRunning = _monitor.Fps.Status.IsRunning;
        FpsStatusText = _monitor.Fps.Status.Message;
    }

    [RelayCommand]
    private void RestartElevated()
    {
        if (!_dialogs.Confirm(L.T("Reiniciar como administrador"),
                L.T("La medición de FPS mediante ETW requiere privilegios de administrador. Se abrirá una nueva ventana elevada (UAC) y esta se cerrará. Los límites aplicados se gestionarán según tu configuración de salida."),
                L.T("Reiniciar")))
        {
            return;
        }

        if (ElevationHelper.TryRestartElevated("--elevated"))
        {
            System.Windows.Application.Current.Shutdown();
        }
        else
        {
            _toasts.Show(L.T("Cancelado"), L.T("No se concedió la elevación."), ToastKind.Info);
        }
    }
}
