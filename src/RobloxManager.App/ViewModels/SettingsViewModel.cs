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
    private readonly InstanceService _instances;

    public SettingsViewModel(AppStore store, SettingsRepository repo, PerformanceHistoryRepository history, MonitoringService monitor,
        GpuMonitor gpu, ToastService toasts, DialogService dialogs, AppPaths paths, AppDatabase db, MultiInstanceGuard multiInstance, AppProfileService appProfile,
        DiscordPresenceService discord, InstanceService instances, UpdateViewModel updates, AntiAfkViewModel antiAfk, RobloxWindowsViewModel windows,
        DisconnectAlertsViewModel alerts, HotkeyService hotkeys, BackupService backups, System.Windows.Threading.Dispatcher dispatcher)
    {
        _hotkeys = hotkeys;
        _backups = backups;
        hotkeys.StatusChanged += (_, _) => OnPropertyChanged(nameof(HotkeysStatus));
        backups.Changed += (_, _) => OnPropertyChanged(nameof(BackupInfo));
        Windows = windows;
        Alerts = alerts;
        Updates = updates;
        AntiAfk = antiAfk;
        _instances = instances;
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

    /// <summary>Settings → Updates card.</summary>
    public UpdateViewModel Updates { get; }

    /// <summary>Settings → Antikick card.</summary>
    public AntiAfkViewModel AntiAfk { get; }

    /// <summary>Settings → Windows and startup card.</summary>
    public RobloxWindowsViewModel Windows { get; }

    /// <summary>Settings → Disconnection alerts card.</summary>
    public DisconnectAlertsViewModel Alerts { get; }

    /// <summary>"Abrir la app al iniciar Windows" (HKCU Run entry, applied immediately and not synced to other PCs).</summary>
    public bool StartWithWindows
    {
        get => StartupRegistration.IsEnabled;
        set
        {
            if (value != StartupRegistration.IsEnabled && !StartupRegistration.SetEnabled(value))
            {
                _toasts.Show(L.T("No se pudo cambiar"), L.T("Windows no permitió modificar las apps de inicio."), ToastKind.Error, 6);
            }

            OnPropertyChanged();
        }
    }

    private readonly HotkeyService _hotkeys;
    private readonly BackupService _backups;

    /// <summary>"Atajos de teclado globales" (saved and applied immediately).</summary>
    public bool HotkeysEnabled
    {
        get => Store.Settings.GlobalHotkeysEnabled;
        set
        {
            if (value == Store.Settings.GlobalHotkeysEnabled)
            {
                return;
            }

            Store.Settings.GlobalHotkeysEnabled = value;
            _repo.Save(Store.Settings);
            _hotkeys.Apply();
            OnPropertyChanged();
        }
    }

    public string HotkeysStatus => _hotkeys.Unavailable.Count == 0 ? string.Empty
        : L.F("No disponible (lo usa otro programa): {0}", string.Join(", ", _hotkeys.Unavailable));

    public string BackupInfo => _backups.LastBackupDay is { } day
        ? L.F("Última copia: {0:d} · copias guardadas: {1} (se conservan las de los últimos 7 días).", day, _backups.Count)
        : L.T("Todavía no hay ninguna copia.");

    [RelayCommand]
    private async Task BackupNowAsync()
    {
        string? error = await _backups.BackupNowAsync();
        _toasts.Show(error is null ? L.T("Copia de seguridad creada") : L.T("No se pudo crear la copia"),
            error ?? BackupInfo, error is null ? ToastKind.Success : ToastKind.Error, 6);
    }

    [RelayCommand]
    private void OpenBackups()
    {
        System.IO.Directory.CreateDirectory(_backups.BackupDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_backups.BackupDirectory}\"") { UseShellExecute = true })?.Dispose();
    }

    public string DataFolder => _paths.Root;

    public string DatabaseInfo => L.F("{0} (esquema v{1})", _db.DatabasePath, _db.GetSchemaVersion());

    public string ElevationText => ElevationHelper.IsElevated ? L.T("Ejecutando como administrador") : L.T("Ejecutando como usuario estándar (recomendado)");

    public string HardwareText => L.F("{0} procesadores lógicos · GPU: {1}", ProcessHelpers.LogicalProcessorCount, string.Join(", ", _gpu.AdapterNames.DefaultIfEmpty(Format.NotAvailable)));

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
    [ObservableProperty] private string _discordStatus = L.T("Iniciando…");

    /// <summary>Languages offered in Settings, each written in its own language.</summary>
    public IReadOnlyList<LanguageOption> Languages { get; } = new[]
    {
        new LanguageOption(L.Spanish, "Español"),
        new LanguageOption(L.English, "English"),
    };

    private LanguageOption? _selectedLanguage;

    /// <summary>The language of the interface. Changing it saves the choice and offers to restart the app to apply it.</summary>
    public LanguageOption? SelectedLanguage
    {
        get => _selectedLanguage ??= Languages.FirstOrDefault(l => l.Code == L.Code);
        set
        {
            if (value is null || value.Code == SelectedLanguage?.Code)
            {
                return;
            }

            if (!L.SaveChoice(value.Code))
            {
                _toasts.Show("Idioma / Language", "No se pudo guardar el idioma. / The language could not be saved.", ToastKind.Error, 8);
                OnPropertyChanged();
                return;
            }

            _selectedLanguage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LanguagePending));

            // Shown in both languages: the user may not read the current one.
            if (_dialogs.Confirm("Idioma / Language",
                    "La app se reiniciará para aplicar el idioma.\nThe app will restart to apply the language.\n\n¿Reiniciar ahora? / Restart now?",
                    "Reiniciar / Restart"))
            {
                App.Restart();
            }
        }
    }

    /// <summary>True when a language was chosen but the app has not restarted yet.</summary>
    public bool LanguagePending => SelectedLanguage is { } l && l.Code != L.Code;

    [RelayCommand]
    private void RestartToApplyLanguage() => App.Restart();

    private void UpdateMultiInstanceStatus()
    {
        (MultiInstanceStatusKey, MultiInstanceStatus) = _multiInstance.State switch
        {
            MultiInstanceState.Active => ("ok", L.T("Activa: puedes abrir varias cuentas a la vez.")),
            MultiInstanceState.BlockedByRunningRoblox => ("warn", L.T("Bloqueada: Roblox ya estaba abierto (quizá en la bandeja). Pulsa «Activar ahora» para cerrarlo y activarla.")),
            MultiInstanceState.Failed => ("error", L.T("No se pudo activar (consulta los registros).")),
            _ => ("muted", L.T("Desactivada: Roblox solo permitirá una instancia.")),
        };
    }

    /// <summary>
    /// Takes Roblox's single-instance lock. If a Roblox client already holds it (often one left in the system tray),
    /// asks the user and then closes every Roblox client so the lock is released, and takes it.
    /// Stays on the UI thread: the lock belongs to the thread that takes it.
    /// </summary>
    [RelayCommand]
    private async Task ActivateMultiInstance()
    {
        var state = _multiInstance.Enable();
        if (state == MultiInstanceState.BlockedByRunningRoblox)
        {
            var running = _instances.FindRunningRoblox();
            if (running.Count == 0)
            {
                UpdateMultiInstanceStatus();
                _toasts.Show(L.T("No se pudo activar"),
                    L.T("Roblox no está abierto, pero otro programa retiene su bloqueo de instancia única (¿otro gestor de cuentas?). Ciérralo y vuelve a pulsar «Activar ahora»."),
                    ToastKind.Warning, 12);
                return;
            }

            if (!_dialogs.Confirm(L.T("Cerrar Roblox para activar varias cuentas"),
                    L.Plural(running.Count,
                        "Para abrir varias cuentas a la vez hay que cerrar Roblox del todo, también el que está en la bandeja del sistema.\n\nSe cerrará {0} proceso de Roblox. Si estás jugando, saldrás de la partida.",
                        "Para abrir varias cuentas a la vez hay que cerrar Roblox del todo, también el que está en la bandeja del sistema.\n\nSe cerrarán {0} procesos de Roblox. Si estás jugando, saldrás de esas partidas."),
                    L.T("Cerrar Roblox y activar"), danger: true))
            {
                return;
            }

            int closed = _instances.ForceTerminateAll(running);

            // Windows frees the lock when the last client exits; retry for a few seconds while they finish closing.
            for (int i = 0; i < 25 && state != MultiInstanceState.Active; i++)
            {
                await Task.Delay(400);
                state = _multiInstance.Enable();
                if (state == MultiInstanceState.BlockedByRunningRoblox && i % 5 == 4)
                {
                    _instances.ForceTerminateAll(_instances.FindRunningRoblox()); // a launcher may have started another client
                }
            }

            _instances.RefreshNow();
            UpdateMultiInstanceStatus();
            _toasts.Show(state == MultiInstanceState.Active ? L.T("Varias instancias activas") : L.T("No se pudo activar"),
                state == MultiInstanceState.Active
                    ? L.Plural(closed, "Roblox se cerró ({0} proceso). Ya puedes abrir varias cuentas a la vez.", "Roblox se cerró ({0} procesos). Ya puedes abrir varias cuentas a la vez.")
                    : MultiInstanceStatus,
                state == MultiInstanceState.Active ? ToastKind.Success : ToastKind.Warning, 10);
            return;
        }

        UpdateMultiInstanceStatus();
        _toasts.Show(state == MultiInstanceState.Active ? L.T("Varias instancias activas") : L.T("No se pudo activar"), MultiInstanceStatus,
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
                HistoryCountText = L.F("{0:N0} muestras guardadas", t.Result);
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
                _toasts.Show(L.T("Place ID no válido"), L.T("Debe ser un número positivo."), ToastKind.Warning);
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
            _toasts.Show(L.T("Nombre no válido"), L.T("Indica solo nombres de ejecutable (p. ej. RobloxPlayerBeta.exe), sin rutas."), ToastKind.Warning);
            return;
        }

        _repo.Save(s);
        Store.Settings = s;
        ApplyRuntime(s);
        Load();
        _discord.Refresh();
        _appProfile.MarkDirty();
        _toasts.Show(L.T("Configuración guardada"), L.T("Los cambios se aplicaron inmediatamente."), ToastKind.Success, 3);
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
        if (!_dialogs.Confirm(L.T("Restablecer"), L.T("¿Restablecer todos los valores de configuración a los predeterminados?")))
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
        if (!_dialogs.Confirm(L.T("Borrar historial"), L.T("Se eliminarán todas las muestras de rendimiento guardadas. ¿Continuar?"), L.T("Borrar"), danger: true))
        {
            return;
        }

        int deleted = await Task.Run(() => _history.PurgeOlderThan(DateTime.UtcNow.AddMinutes(1)));
        HistoryCountText = L.T("0 muestras guardadas");
        _toasts.Show(L.T("Historial borrado"), L.F("{0:N0} muestras eliminadas.", deleted), ToastKind.Success, 3);
    }
}

/// <summary>A language the interface can be shown in (<see cref="Name"/> is written in that language).</summary>
public sealed record LanguageOption(string Code, string Name)
{
    public override string ToString() => Name;
}
