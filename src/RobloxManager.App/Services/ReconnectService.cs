using System.Collections.Concurrent;
using System.IO;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using RobloxManager.Core.Accounts;
using RobloxManager.Core.Models;
using RobloxManager.Core.Monitoring;
using RobloxManager.Core.Processes;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.Services;

/// <summary>
/// Auto-reconnect for accounts that opt in. Uses the Roblox client's own log (read-only):
///  • disconnected  = "Disconnection Notification"/"Client has been disconnected" with no new "Joining game" within 45 s
///    (server teleports log the same notice but re-join within ~1 s, so they are ignored);
///  • crashed       = the process ended without a window-close request ("Type 35") and was not closed from this app;
///  • frozen        = "Not responding" for more than 2 minutes.
/// The instance is then closed normally (forced only if it does not close) and the account is relaunched into the same
/// place. Rate-limited: at most one attempt every 90 s and 6 per hour per account.
/// </summary>
public sealed class ReconnectService(
    MonitoringService monitor,
    InstanceService instances,
    AccountRepository accounts,
    AccountLauncher launcher,
    AppStore store,
    ToastService toasts,
    Dispatcher dispatcher,
    ILogger<ReconnectService> logger)
{
    private static readonly TimeSpan DisconnectGrace = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan HungGrace = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(90);
    private const int MaxPerHour = 6;

    private readonly ConcurrentDictionary<string, Tracked> _tracked = new();
    private readonly ConcurrentDictionary<long, List<DateTime>> _attempts = new();
    private Dictionary<long, Account> _accounts = new();
    private DateTime _accountsLoaded = DateTime.MinValue;
    private DateTime _lastLogPass = DateTime.MinValue;

    private sealed class Tracked
    {
        public required ProcessIdentity Identity { get; init; }
        public long AccountId { get; set; }
        public RobloxLogState? Log { get; set; }
        public DateTime? HungSince { get; set; }
        public bool Handling { get; set; }
    }

    public void Start() => monitor.SnapshotReady += OnSnapshot;

    private void OnSnapshot(object? sender, MonitoringSnapshot snapshot)
    {
        try
        {
            var now = DateTime.UtcNow;
            if (now - _accountsLoaded > TimeSpan.FromSeconds(15))
            {
                _accounts = accounts.GetAll().ToDictionary(a => a.Id);
                _accountsLoaded = now;
            }

            bool logPass = now - _lastLogPass >= TimeSpan.FromSeconds(5);
            if (logPass)
            {
                _lastLogPass = now;
            }

            foreach (var metrics in snapshot.Instances)
            {
                var id = metrics.Process.Identity;
                long? accountId = instances.GetAccountId(id.Key);
                if (accountId is not { } aid || !_accounts.TryGetValue(aid, out var account) || !account.AutoReconnect || !account.HasSession)
                {
                    _tracked.TryRemove(id.Key, out _);
                    continue;
                }

                var t = _tracked.GetOrAdd(id.Key, _ => new Tracked { Identity = id, AccountId = aid });
                t.AccountId = aid;
                t.HungSince = metrics.Process.Status == InstanceStatus.NotResponding ? t.HungSince ?? now : null;

                if (logPass)
                {
                    UpdateLog(t);
                }

                if (t.Handling)
                {
                    continue;
                }

                if (t.Log?.IsDisconnected(now, DisconnectGrace) == true)
                {
                    Trigger(t, account, $"desconectada ({t.Log.LastDisconnectText})", closeFirst: true);
                }
                else if (t.HungSince is { } hung && now - hung >= HungGrace)
                {
                    Trigger(t, account, L.T("sin responder más de 2 minutos"), closeFirst: true);
                }
            }

            foreach (var exited in snapshot.Exited)
            {
                if (!_tracked.TryRemove(exited.Key, out var t) || t.Handling || instances.WasClosedByApp(exited.Key))
                {
                    continue;
                }

                UpdateLog(t);
                if (t.Log?.CloseRequestedUtc is not null)
                {
                    continue; // the user closed the window: respect it
                }

                if (_accounts.TryGetValue(t.AccountId, out var account) && account.AutoReconnect)
                {
                    Trigger(t, account, L.T("Roblox se cerró inesperadamente"), closeFirst: false);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Error en auto-reconexión");
        }
    }

    private static void UpdateLog(Tracked t)
    {
        try
        {
            if (t.Log is null && RobloxLogTracker.FindLogForProcess(t.Identity.CreationTimeUtc) is { } path)
            {
                t.Log = new RobloxLogState(path);
            }

            if (t.Log is not null)
            {
                RobloxLogTracker.Update(t.Log);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private bool AllowAttempt(long accountId)
    {
        var list = _attempts.GetOrAdd(accountId, _ => new List<DateTime>());
        lock (list)
        {
            var now = DateTime.UtcNow;
            list.RemoveAll(t => now - t > TimeSpan.FromHours(1));
            if (list.Count >= MaxPerHour || (list.Count > 0 && now - list[^1] < MinInterval))
            {
                return false;
            }

            list.Add(now);
            return true;
        }
    }

    private void Trigger(Tracked t, Account account, string reason, bool closeFirst)
    {
        if (!AllowAttempt(account.Id))
        {
            logger.LogInformation("Auto-reconexión de {Account} pospuesta (límite de intentos)", account.Id);
            return;
        }

        t.Handling = true;
        long? place = t.Log?.LastJoin?.PlaceId ?? account.DefaultPlaceId ?? store.Settings.DefaultPlaceId;
        logger.LogInformation("Auto-reconexión de la cuenta {Account}: {Reason}", account.Id, reason);
        toasts.Show(L.T("Auto-reconexión"), L.F("{0}: {1}. Volviendo a entrar…", account.Title, reason), ToastKind.Warning, 8);

        _ = Task.Run(async () =>
        {
            try
            {
                if (closeFirst)
                {
                    instances.MarkClosedByApp(t.Identity.Key);
                    var window = WindowEnumerator.FindMainWindows(new HashSet<int> { t.Identity.Pid }).GetValueOrDefault(t.Identity.Pid);
                    var targets = store.Settings.GetTargetProcessNames().ToList();
                    RobloxLauncher.RequestClose(t.Identity, window?.Handle ?? IntPtr.Zero, targets);
                    for (int i = 0; i < 15 && ProcessHelpers.TryGetIdentity(t.Identity.Pid) == t.Identity; i++)
                    {
                        await Task.Delay(1000);
                    }

                    if (ProcessHelpers.TryGetIdentity(t.Identity.Pid) == t.Identity)
                    {
                        RobloxLauncher.ForceTerminate(t.Identity, targets); // stuck disconnected client: the user opted in
                    }

                    await Task.Delay(3000);
                }

                var target = place is { } p ? new JoinTarget(p) : null;
                var result = await dispatcher.InvokeAsync(() => launcher.LaunchAsync(account, target)).Task.Unwrap();
                toasts.Show(result.Success ? L.T("Reconectada") : L.T("No se pudo reconectar"), $"{account.Title}: {result.Message}",
                    result.Success ? ToastKind.Success : ToastKind.Error, 8);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Fallo al reconectar {Account}", account.Id);
            }
            finally
            {
                _tracked.TryRemove(t.Identity.Key, out _);
            }
        });
    }

    /// <summary>Reads the place and server (JobId) an instance is currently in, from its Roblox log.</summary>
    public static JoinInfo? ReadCurrentServer(ProcessIdentity identity)
    {
        try
        {
            if (RobloxLogTracker.FindLogForProcess(identity.CreationTimeUtc) is not { } path)
            {
                return null;
            }

            var state = new RobloxLogState(path);
            RobloxLogTracker.Update(state);
            return state.LastJoin;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
