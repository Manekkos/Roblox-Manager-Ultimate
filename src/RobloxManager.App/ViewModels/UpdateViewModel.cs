using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using RobloxManager.App.Services;
using RobloxManager.App.Views;
using RobloxManager.Core.Updates;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.ViewModels;

/// <summary>
/// Updates from GitHub Releases. When a newer version is published:
/// 1) "New update available: X.Y.Z — update?" (Update / Not now),
/// 2) "Update" shows what the version adds, with Accept / Reject,
/// 3) "Accept" downloads and verifies the installer, runs it and closes the app; the installer reopens it.
/// A rejected version is not offered again when the app opens; Settings → Updates can still install it.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromHours(6);

    private readonly AppUpdater _updater;
    private readonly AppStore _store;
    private readonly SettingsRepository _settings;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly ILogger<UpdateViewModel> _logger;
    private readonly DispatcherTimer _timer;
    private ReleaseInfo? _latest;
    private bool _dialogOpen;

    public UpdateViewModel(AppUpdater updater, AppStore store, SettingsRepository settings, DialogService dialogs, ToastService toasts,
        ILogger<UpdateViewModel> logger)
    {
        _updater = updater;
        _store = store;
        _settings = settings;
        _dialogs = dialogs;
        _toasts = toasts;
        _logger = logger;
        _timer = new DispatcherTimer { Interval = RecheckInterval };
        _timer.Tick += async (_, _) => await CheckAsync(UpdateCheckReason.Background);
        _statusText = L.T("Aún no se ha comprobado.");
    }

    public string CurrentVersionText => L.F("Versión instalada: {0}", AppUpdater.CurrentVersion.ToString(3));

    /// <summary>A newer version is published (shown as a notice in the sidebar).</summary>
    [ObservableProperty] private bool _updateAvailable;

    [ObservableProperty] private string _availableVersionText = string.Empty;

    [ObservableProperty] private bool _isChecking;

    [ObservableProperty] private string _statusText;

    [ObservableProperty] private string _statusKey = "muted";

    /// <summary>Settings toggle; saved immediately.</summary>
    public bool CheckOnStart
    {
        get => _store.Settings.CheckForUpdates;
        set
        {
            if (value == _store.Settings.CheckForUpdates)
            {
                return;
            }

            _store.Settings.CheckForUpdates = value;
            _settings.Save(_store.Settings);
            OnPropertyChanged();
            if (value)
            {
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        }
    }

    /// <summary>Called once the main window is visible.</summary>
    public async void Start()
    {
        if (!_store.Settings.CheckForUpdates)
        {
            return;
        }

        _timer.Start();
        await Task.Delay(StartupDelay);
        await CheckAsync(UpdateCheckReason.Startup);
    }

    /// <summary>Settings → "Check for updates".</summary>
    [RelayCommand]
    private Task CheckNow() => CheckAsync(UpdateCheckReason.Manual);

    /// <summary>Sidebar notice / Settings button: go straight to what the new version adds.</summary>
    [RelayCommand]
    private void ShowUpdate()
    {
        if (_latest is { } release)
        {
            ShowNotesAndInstall(release);
        }
    }

    private async Task CheckAsync(UpdateCheckReason reason)
    {
        if (IsChecking || _dialogOpen)
        {
            return;
        }

        IsChecking = true;
        StatusKey = "muted";
        StatusText = L.T("Buscando actualizaciones…");
        try
        {
            var release = await _updater.GetLatestAsync();
            var current = AppUpdater.CurrentVersion;
            if (release is null || !AppUpdater.IsNewer(release, current))
            {
                _latest = null;
                UpdateAvailable = false;
                StatusKey = "ok";
                StatusText = L.F("Tienes la última versión ({0}).", current.ToString(3));
                if (reason == UpdateCheckReason.Manual)
                {
                    _toasts.Show(L.T("Sin actualizaciones"), StatusText, ToastKind.Success, 5);
                }

                return;
            }

            _latest = release;
            string version = release.Version.ToString(3);
            UpdateAvailable = true;
            AvailableVersionText = L.F("Nueva versión {0}", version);
            StatusKey = "warn";
            StatusText = L.F("Hay una nueva versión: {0} (tienes la {1}).", version, current.ToString(3));
            _logger.LogInformation("Actualización disponible: {Version} (actual {Current})", version, current.ToString(3));

            bool skipped = string.Equals(_store.Settings.SkippedUpdateVersion, version, StringComparison.Ordinal);
            if (reason == UpdateCheckReason.Manual || (reason == UpdateCheckReason.Startup && !skipped))
            {
                OfferUpdate(release);
            }
        }
        catch (UpdateException ex)
        {
            StatusKey = "error";
            StatusText = L.F("No se pudo comprobar: {0}", ex.Message);
            _logger.LogWarning("Comprobación de actualizaciones fallida: {Message}", ex.Message);
            if (reason == UpdateCheckReason.Manual)
            {
                _toasts.Show(L.T("No se pudo comprobar"), ex.Message, ToastKind.Warning, 8);
            }
        }
        finally
        {
            IsChecking = false;
        }
    }

    /// <summary>Step 1: "there is a new version, do you want to update?"</summary>
    private void OfferUpdate(ReleaseInfo release)
    {
        _dialogOpen = true;
        bool update;
        try
        {
            update = _dialogs.Confirm(L.T("Nueva actualización disponible"),
                L.F("Hay una nueva versión de Roblox Manager Ultimate: {0}.\nTienes la {1}.\n\n¿Quieres actualizar a la nueva versión?",
                    release.Version.ToString(3), AppUpdater.CurrentVersion.ToString(3)),
                L.T("Actualizar"), cancelText: L.T("Ahora no"));
        }
        finally
        {
            _dialogOpen = false;
        }

        if (update)
        {
            ShowNotesAndInstall(release);
        }
    }

    /// <summary>Step 2: what the version adds, Accept / Reject; on Accept the installer runs and the app closes.</summary>
    private void ShowNotesAndInstall(ReleaseInfo release)
    {
        if (_dialogOpen)
        {
            return;
        }

        bool installed = AppUpdater.IsInstalledCopy(AppContext.BaseDirectory);
        var window = new UpdateWindow(release, _updater, installed)
        {
            Owner = Application.Current.MainWindow is { IsLoaded: true } w ? w : null,
        };

        _dialogOpen = true;
        try
        {
            window.ShowDialog();
        }
        finally
        {
            _dialogOpen = false;
        }

        string version = release.Version.ToString(3);
        switch (window.Decision)
        {
            case UpdateDecision.Rejected:
                _store.Settings.SkippedUpdateVersion = version;
                _settings.Save(_store.Settings);
                _logger.LogInformation("Actualización {Version} rechazada", version);
                _toasts.Show(L.T("Actualización rechazada"),
                    L.F("No se te volverá a ofrecer la {0} al abrir la app. Puedes instalarla cuando quieras desde Ajustes → Actualizaciones.", version),
                    ToastKind.Info, 8);
                break;

            case UpdateDecision.Downloaded when window.InstallerPath is { } installer:
                try
                {
                    _updater.StartInstaller(installer, AppContext.BaseDirectory, L.IsEnglish);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    _logger.LogWarning(ex, "No se pudo iniciar el instalador");
                    _toasts.Show(L.T("No se pudo instalar"), L.F("No se pudo iniciar el instalador: {0}", ex.Message), ToastKind.Error, 10);
                    return;
                }

                Application.Current.Shutdown(0); // frees the app's files; the installer reopens the new version
                break;
        }
    }

    private enum UpdateCheckReason
    {
        Startup,
        Background,
        Manual,
    }
}
