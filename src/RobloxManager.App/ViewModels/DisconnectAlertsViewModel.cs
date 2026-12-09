using System.Collections.ObjectModel;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using RobloxManager.App.Services;
using RobloxManager.Core.Accounts;
using RobloxManager.Core.Discord;
using RobloxManager.Core.Models;
using RobloxManager.Core.Monitoring;
using RobloxManager.Core.Processes;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.ViewModels;

/// <summary>One alert in Settings → Disconnection alerts.</summary>
public sealed class DisconnectAlertItem
{
    public required long AccountId { get; init; }
    public required string AccountName { get; init; }
    public required string InstanceKey { get; init; }
    public required string Text { get; init; }
    public required string TimeText { get; init; }
    public long? PlaceId { get; init; }
}

/// <summary>
/// Tells the user when one of their accounts drops out of its game (disconnected, frozen or closed by itself), so they
/// can rejoin it. Replaces the old auto-reconnect: nothing happens to the instance unless the user presses "Volver a entrar".
/// Alerts: an in-app notice, the taskbar button flashing, an optional sound and an optional Discord webhook message.
/// </summary>
public sealed partial class DisconnectAlertsViewModel : ObservableObject
{
    private static readonly TimeSpan LogPassInterval = TimeSpan.FromSeconds(5);
    private const int HistorySize = 15;

    private readonly MonitoringService _monitor;
    private readonly InstanceService _instances;
    private readonly AccountLauncher _launcher;
    private readonly AppStore _store;
    private readonly SettingsRepository _settings;
    private readonly ToastService _toasts;
    private readonly TrayService _tray;
    private readonly Dispatcher _dispatcher;
    private readonly ILogger<DisconnectAlertsViewModel> _logger;
    private readonly DisconnectWatcher _watcher = new();
    private readonly DiscordWebhook _webhook = new();
    private readonly Dictionary<string, RobloxLogState?> _logs = new();
    private DateTime _lastLogPass = DateTime.MinValue;
    private DateTime _lastSound = DateTime.MinValue;

    public DisconnectAlertsViewModel(MonitoringService monitor, InstanceService instances, AccountLauncher launcher, AppStore store,
        SettingsRepository settings, ToastService toasts, TrayService tray, Dispatcher dispatcher, ILogger<DisconnectAlertsViewModel> logger)
    {
        _tray = tray;
        _monitor = monitor;
        _instances = instances;
        _launcher = launcher;
        _store = store;
        _settings = settings;
        _toasts = toasts;
        _dispatcher = dispatcher;
        _logger = logger;
        _webhookText = store.Settings.DisconnectWebhookUrl;
    }

    public ObservableCollection<DisconnectAlertItem> History { get; } = new();

    public void Start() => _monitor.SnapshotReady += OnSnapshot;

    public bool IsEnabled
    {
        get => _store.Settings.DisconnectAlertsEnabled;
        set
        {
            if (value == _store.Settings.DisconnectAlertsEnabled)
            {
                return;
            }

            _store.Settings.DisconnectAlertsEnabled = value;
            _settings.Save(_store.Settings);
            OnPropertyChanged();
            if (!value)
            {
                _watcher.Clear();
            }
        }
    }

    public bool PlaySound
    {
        get => _store.Settings.DisconnectAlertSound;
        set
        {
            if (value == _store.Settings.DisconnectAlertSound)
            {
                return;
            }

            _store.Settings.DisconnectAlertSound = value;
            _settings.Save(_store.Settings);
            OnPropertyChanged();
        }
    }

    [ObservableProperty] private string _webhookText;
    [ObservableProperty] private string _webhookStatus = string.Empty;
    [ObservableProperty] private bool _isTesting;

    public bool HasWebhook => DiscordWebhook.IsValidUrl(_store.Settings.DisconnectWebhookUrl);

    /// <summary>Saves the webhook typed in Settings (empty = no Discord messages).</summary>
    [RelayCommand]
    private void SaveWebhook()
    {
        string url = (WebhookText ?? string.Empty).Trim();
        if (url.Length > 0 && !DiscordWebhook.IsValidUrl(url))
        {
            WebhookStatus = L.T("Pega la URL completa del webhook (https://discord.com/api/webhooks/…).");
            return;
        }

        _store.Settings.DisconnectWebhookUrl = url;
        _settings.Save(_store.Settings);
        WebhookText = url;
        OnPropertyChanged(nameof(HasWebhook));
        WebhookStatus = url.Length == 0 ? L.T("Sin webhook: los avisos solo salen en la app.") : L.T("Webhook guardado.");
    }

    [RelayCommand]
    private async Task TestWebhookAsync()
    {
        SaveWebhook();
        if (!HasWebhook)
        {
            return;
        }

        IsTesting = true;
        try
        {
            string? error = await _webhook.SendAsync(_store.Settings.DisconnectWebhookUrl,
                L.T("✅ Prueba de Roblox Manager Ultimate: aquí llegarán los avisos cuando una cuenta se desconecte."));
            WebhookStatus = error is null ? L.T("Mensaje de prueba enviado: míralo en tu canal de Discord.") : error;
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private void ClearHistory() => History.Clear();

    /// <summary>"Volver a entrar": closes what is left of that instance (normal close) and launches the account into the same game.</summary>
    [RelayCommand]
    private async Task RejoinAsync(DisconnectAlertItem? item)
    {
        if (item is null)
        {
            return;
        }

        var account = _store.Accounts.FirstOrDefault(a => a.Id == item.AccountId);
        if (account is null)
        {
            _toasts.Show(L.T("Cuenta no encontrada"), L.T("Esa cuenta ya no está en el gestor."), ToastKind.Warning);
            return;
        }

        if (_store.Instances.FirstOrDefault(i => i.Key == item.InstanceKey) is { } old)
        {
            _instances.RequestClose(old);
            await Task.Delay(3000);
        }

        long? place = item.PlaceId ?? account.DefaultPlaceId ?? _store.Settings.DefaultPlaceId;
        var result = await _launcher.LaunchAsync(account, place is { } p ? new JoinTarget(p) : null);
        _toasts.Show(result.Success ? L.T("Volviendo a entrar") : L.T("No se pudo abrir"), $"{account.Title}: {result.Message}",
            result.Success ? ToastKind.Success : ToastKind.Error, 8);
        if (result.Success)
        {
            History.Remove(item);
        }
    }

    // ---------------- Detection (monitoring thread) ----------------

    private void OnSnapshot(object? sender, MonitoringSnapshot snapshot)
    {
        try
        {
            if (!_store.Settings.DisconnectAlertsEnabled)
            {
                return;
            }

            var now = DateTime.UtcNow;
            bool logPass = now - _lastLogPass >= LogPassInterval;
            if (logPass)
            {
                _lastLogPass = now;
            }

            var alerts = new List<DisconnectAlert>();
            foreach (var metrics in snapshot.Instances)
            {
                var identity = metrics.Process.Identity;
                if (_instances.GetAccountId(identity.Key) is not { } accountId)
                {
                    _watcher.Forget(identity.Key);
                    _logs.Remove(identity.Key);
                    continue;
                }

                RobloxLogState? log = null;
                if (logPass)
                {
                    log = ReadLog(identity);
                }

                alerts.AddRange(_watcher.Observe(identity.Key, accountId, log, metrics.Process.MainWindowHandle != IntPtr.Zero,
                    metrics.Process.Status == InstanceStatus.NotResponding, now));
            }

            foreach (var exited in snapshot.Exited)
            {
                if (_logs.TryGetValue(exited.Key, out var log) && log is not null)
                {
                    TryUpdate(log); // the close request ("Type 35") may have been logged in the last seconds
                }

                _logs.Remove(exited.Key);
                if (_watcher.Exited(exited.Key, _instances.WasClosedByApp(exited.Key), now) is { } alert)
                {
                    alerts.Add(alert);
                }
            }

            foreach (var alert in alerts)
            {
                _dispatcher.BeginInvoke(() => Raise(alert));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error en los avisos de desconexión");
        }
    }

    private RobloxLogState? ReadLog(ProcessIdentity identity)
    {
        if (!_logs.TryGetValue(identity.Key, out var log))
        {
            log = RobloxLogTracker.FindLogForProcess(identity.CreationTimeUtc) is { } path ? new RobloxLogState(path) : null;
            // Keep looking for a while: the client creates its log a few seconds after starting.
            if (log is not null || DateTime.UtcNow - identity.CreationTimeUtc > TimeSpan.FromMinutes(2))
            {
                _logs[identity.Key] = log;
            }
        }

        if (log is not null)
        {
            TryUpdate(log);
        }

        return log;
    }

    private static void TryUpdate(RobloxLogState log)
    {
        try
        {
            RobloxLogTracker.Update(log);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ---------------- Alert (UI thread) ----------------

    private void Raise(DisconnectAlert alert)
    {
        string name = _store.Accounts.FirstOrDefault(a => a.Id == alert.AccountId)?.Title ?? L.T("Cuenta");
        string what = alert.Kind switch
        {
            DisconnectKind.Disconnected => L.T("se ha desconectado de la partida"),
            DisconnectKind.Frozen => L.T("no responde desde hace más de 2 minutos"),
            _ => L.T("Roblox se ha cerrado solo"),
        };
        string detail = string.IsNullOrWhiteSpace(alert.Detail) ? string.Empty : $" ({Shorten(alert.Detail!)})";
        var local = alert.AtUtc.ToLocalTime();

        _logger.LogInformation("Aviso: cuenta {Account} — {Kind}", alert.AccountId, alert.Kind);
        History.Insert(0, new DisconnectAlertItem
        {
            AccountId = alert.AccountId,
            AccountName = name,
            InstanceKey = alert.InstanceKey,
            Text = what + detail,
            TimeText = local.ToString("HH:mm"),
            PlaceId = alert.PlaceId,
        });
        while (History.Count > HistorySize)
        {
            History.RemoveAt(History.Count - 1);
        }

        _toasts.Show($"{name} {what}", L.T("Pulsa «Volver a entrar» en Ajustes → Avisos de desconexión, o «Jugar» en Cuentas."), ToastKind.Error, 30);
        if (_store.Settings.DisconnectAlertSound && DateTime.UtcNow - _lastSound > TimeSpan.FromSeconds(5))
        {
            _lastSound = DateTime.UtcNow; // several accounts dropping together (e.g. a Roblox outage) → one sound
            SystemSounds.Exclamation.Play();
        }

        FlashTaskbar();
        _tray.Notify($"{name} {what}", detail.Length > 0 ? detail.Trim(' ', '(', ')') : L.T("Haz clic para abrir Roblox Manager."), warning: true);

        if (HasWebhook)
        {
            string message = $"⚠️ **{name}** {what}{detail} · {local:HH:mm}";
            string url = _store.Settings.DisconnectWebhookUrl;
            _ = Task.Run(async () =>
            {
                if (await _webhook.SendAsync(url, message) is { } error)
                {
                    _logger.LogWarning("No se pudo enviar el aviso a Discord: {Error}", error);
                }
            });
        }
    }

    private static string Shorten(string text) => text.Length <= 120 ? text : text[..117] + "…";

    /// <summary>Flashes the app's taskbar button until the user opens it (only if the app is not already in front).</summary>
    private static void FlashTaskbar()
    {
        if (Application.Current.MainWindow is not { } window || window.IsActive)
        {
            return;
        }

        var info = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = new WindowInteropHelper(window).Handle,
            dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG,
        };
        FlashWindowEx(ref info);
    }

    private const uint FLASHW_ALL = 3;
    private const uint FLASHW_TIMERNOFG = 12;

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FLASHWINFO info);
}
