using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RobloxManager.App.Services;
using RobloxManager.Core.Gpu;
using RobloxManager.Core.Monitoring;
using RobloxManager.Core.Processes;
using RobloxManager.Core.Security;
using RobloxManager.Data;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsRepository _repo;
    private readonly PerformanceHistoryRepository _history;
    private readonly MonitoringService _monitor;
    private readonly GpuMonitor _gpu;
    private readonly ToastService _toasts;
    private readonly DialogService _dialogs;
    private readonly AppPaths _paths;
    private readonly AppDatabase _db;

    private readonly MultiInstanceGuard _multiInstance;
    private readonly AppProfileService _appProfile;
    private readonly DiscordPresenceService _discord;

    public SettingsViewModel(AppStore store, SettingsRepository repo, PerformanceHistoryRepository history, MonitoringService monitor,
        GpuMonitor gpu, ToastService toasts, DialogService dialogs, AppPaths paths, AppDatabase db, MultiInstanceGuard multiInstance, AppProfileService appProfile,
        DiscordPresenceService discord, System.Windows.Threading.Dispatcher dispatcher)
    {
        _multiInstance = multiInstance;
        _appProfile = appProfile;
        _discord = discord;
        discord.StatusChanged += s => dispatcher.BeginInvoke(() => DiscordStatus = s);
        Store = store;
        _repo = repo;
        _history = history;
        _monitor = monitor;
        _gpu = gpu;
        _toasts = toasts;
        _dialogs = dialogs;
        _paths = paths;
        _db = db;
    }

    public AppStore Store { get; }

    public string DataFolder => _paths.Root;

    public string DatabaseInfo => $"{_db.DatabasePath} (esquema v{_db.GetSchemaVersion()})";

    public string ElevationText => ElevationHelper.IsElevated ? "Ejecutando como administrador" : "Ejecutando como usuario estándar (recomendado)";

    public string HardwareText => $"{ProcessHelpers.LogicalProcessorCount} procesadores lógicos · GPU: {string.Join(", ", _gpu.AdapterNames.DefaultIfEmpty("N/D"))}";

    [ObservableProperty] private int _refreshIntervalMs;
    [ObservableProperty] private string _targetProcessNames = string.Empty;
    [ObservableProperty] private bool _removeLimitsOnExit;
    [ObservableProperty] private bool _historyEnabled;
    [ObservableProperty] private int _historyIntervalSeconds;
    [ObservableProperty] private int _historyRetentionDays;
    [ObservableProperty] private bool _gpuMonitoringEnabled;
    [ObservableProperty] private bool _fpsMonitoringEnabled;
    [ObservableProperty] private bool _vendorGpuAdaptersEnabled;
    [ObservableProperty] private int _memoryWarningPercent;
    [ObservableProperty] private string _defaultPlaceIdText = string.Empty;
    [ObservableProperty] private bool _confirmBeforeClosingInstances;
    [ObservableProperty] private string _historyCountText = string.Empty;
    [ObservableProperty] private bool _multiInstanceEnabled;
    [ObservableProperty] private int _launchDelaySeconds;
    [ObservableProperty] private string _multiInstanceStatus = string.Empty;
    [ObservableProperty] private string _multiInstanceStatusKey = "muted";
    [ObservableProperty] private bool _discordEnabled;
    [ObservableProperty] private bool _discordShowStats;
    [ObservableProperty] private string _discordApplicationId = string.Empty;
    [ObservableProperty] private string _discordStatus = "Iniciando…";

    private void UpdateMultiInstanceStatus()
    {
        (MultiInstanceStatusKey, MultiInstanceStatus) = _multiInstance.State switch
        {
            MultiInstanceState.Active => ("ok", "Activa: puedes abrir varias cuentas a la vez."),
            MultiInstanceState.BlockedByRunningRoblox => ("warn", "Bloqueada: Roblox ya estaba abierto (quizá en la bandeja). Ciérralo del todo y pulsa «Activar ahora»."),
            MultiInstanceState.Failed => ("error", "No se pudo activar (consulta los registros)."),
            _ => ("muted", "Desactivada: Roblox solo permitirá una instancia."),
        };
    }

    [RelayCommand]
    private void ActivateMultiInstance()
    {
        var state = _multiInstance.Enable();
        UpdateMultiInstanceStatus();
        _toasts.Show(state == MultiInstanceState.Active ? "Varias instancias activas" : "No se pudo activar", MultiInstanceStatus,
            state == MultiInstanceState.Active ? ToastKind.Success : ToastKind.Warning, 8);
    }

    public void Load()
    {
        var s = Store.Settings;
        MultiInstanceEnabled = s.MultiInstanceEnabled;
        LaunchDelaySeconds = s.LaunchDelaySeconds;
        DiscordEnabled = s.DiscordRichPresenceEnabled;
        DiscordShowStats = s.DiscordShowStats;
        DiscordApplicationId = s.DiscordApplicationId;
        UpdateMultiInstanceStatus();
        RefreshIntervalMs = s.RefreshIntervalMs;
        TargetProcessNames = s.TargetProcessNames;
        RemoveLimitsOnExit = s.RemoveLimitsOnExit;
        HistoryEnabled = s.HistoryEnabled;
        HistoryIntervalSeconds = s.HistoryIntervalSeconds;
        HistoryRetentionDays = s.HistoryRetentionDays;
        GpuMonitoringEnabled = s.GpuMonitoringEnabled;
        FpsMonitoringEnabled = s.FpsMonitoringEnabled;
        VendorGpuAdaptersEnabled = s.VendorGpuAdaptersEnabled;
        MemoryWarningPercent = s.MemoryWarningPercent;
        DefaultPlaceIdText = s.DefaultPlaceId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        ConfirmBeforeClosingInstances = s.ConfirmBeforeClosingInstances;
        Task.Run(() => _history.Count()).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully)
            {
                HistoryCountText = $"{t.Result:N0} muestras guardadas";
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    [RelayCommand]
    private void Save()
    {
        long? placeId = null;
        if (!string.IsNullOrWhiteSpace(DefaultPlaceIdText))
        {
            if (!long.TryParse(DefaultPlaceIdText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
            {
                _toasts.Show("Place ID no válido", "Debe ser un número positivo.", ToastKind.Warning);
                return;
            }

            placeId = id;
        }

        var s = Store.Settings.Clone();
        s.RefreshIntervalMs = RefreshIntervalMs;
        s.TargetProcessNames = TargetProcessNames;
        s.RemoveLimitsOnExit = RemoveLimitsOnExit;
        s.HistoryEnabled = HistoryEnabled;
        s.HistoryIntervalSeconds = HistoryIntervalSeconds;
        s.HistoryRetentionDays = HistoryRetentionDays;
        s.GpuMonitoringEnabled = GpuMonitoringEnabled;
        s.FpsMonitoringEnabled = FpsMonitoringEnabled;
        s.VendorGpuAdaptersEnabled = VendorGpuAdaptersEnabled;
        s.MemoryWarningPercent = MemoryWarningPercent;
        s.DefaultPlaceId = placeId;
        s.ConfirmBeforeClosingInstances = ConfirmBeforeClosingInstances;
        s.MultiInstanceEnabled = MultiInstanceEnabled;
        s.LaunchDelaySeconds = Math.Clamp(LaunchDelaySeconds, 2, 60);
        s.DiscordRichPresenceEnabled = DiscordEnabled;
        s.DiscordShowStats = DiscordShowStats;
        s.DiscordApplicationId = new string((DiscordApplicationId ?? string.Empty).Where(char.IsDigit).ToArray());
        if (MultiInstanceEnabled && !_multiInstance.IsActive)
        {
            _multiInstance.Enable();
        }
        else if (!MultiInstanceEnabled && _multiInstance.IsActive)
        {
            _multiInstance.Disable();
        }

        if (s.GetTargetProcessNames().Any(n => n.Contains('\\') || n.Contains('/')))
        {
            _toasts.Show("Nombre no válido", "Indica solo nombres de ejecutable (p. ej. RobloxPlayerBeta.exe), sin rutas.", ToastKind.Warning);
            return;
        }

        _repo.Save(s);
        Store.Settings = s;
        ApplyRuntime(s);
        Load();
        _discord.Refresh();
        _appProfile.MarkDirty();
        _toasts.Show("Configuración guardada", "Los cambios se aplicaron inmediatamente.", ToastKind.Success, 3);
    }

    public void ApplyRuntime(RobloxManager.Core.Models.AppSettings s)
    {
        _monitor.IntervalMs = s.RefreshIntervalMs;
        _monitor.GpuEnabled = s.GpuMonitoringEnabled;
        _gpu.VendorAdaptersEnabled = s.VendorGpuAdaptersEnabled;
        _monitor.SetTargets(s.GetTargetProcessNames());
        if (s.FpsMonitoringEnabled && ElevationHelper.IsElevated)
        {
            Task.Run(_monitor.Fps.Start);
        }
        else if (!s.FpsMonitoringEnabled)
        {
            Task.Run(_monitor.Fps.Stop);
        }
    }

    [RelayCommand]
    private void Reset()
    {
        if (!_dialogs.Confirm("Restablecer", "¿Restablecer todos los valores de configuración a los predeterminados?"))
        {
            return;
        }

        var defaults = new RobloxManager.Core.Models.AppSettings
        {
            DefaultProfileId = Store.Settings.DefaultProfileId,
        };
        _repo.Save(defaults);
        Store.Settings = defaults;
        ApplyRuntime(defaults);
        Load();
        _appProfile.MarkDirty();
    }

    [RelayCommand]
    private void OpenDataFolder() => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.Root}\"") { UseShellExecute = true })?.Dispose();

    [RelayCommand]
    private void OpenLogs() => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.LogsDirectory}\"") { UseShellExecute = true })?.Dispose();

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        if (!_dialogs.Confirm("Borrar historial", "Se eliminarán todas las muestras de rendimiento guardadas. ¿Continuar?", "Borrar", danger: true))
        {
            return;
        }

        int deleted = await Task.Run(() => _history.PurgeOlderThan(DateTime.UtcNow.AddMinutes(1)));
        HistoryCountText = "0 muestras guardadas";
        _toasts.Show("Historial borrado", $"{deleted:N0} muestras eliminadas.", ToastKind.Success, 3);
    }
}
