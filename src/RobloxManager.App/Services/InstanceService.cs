using System.Collections.Concurrent;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using RobloxManager.App.ViewModels;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;
using RobloxManager.Core.Monitoring;
using RobloxManager.Core.Processes;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.Services;

/// <summary>
/// Glue between monitoring, limits and persistence. Heavy work (Win32 calls, SQLite) runs on worker threads;
/// only the final state update is marshalled to the UI dispatcher.
/// </summary>
public sealed class InstanceService : IDisposable
{
    private readonly MonitoringService _monitor;
    private readonly ResourceLimiter _limiter;
    private readonly InstanceRepository _instances;
    private readonly ResourceLimitRepository _limits;
    private readonly ProfileRepository _profiles;
    private readonly PerformanceHistoryRepository _history;
    private readonly AppStore _store;
    private readonly ToastService _toasts;
    private readonly Dispatcher _dispatcher;
    private readonly ILogger<InstanceService> _logger;
    private readonly ConcurrentDictionary<string, InstanceRecord> _records = new();
    private readonly ConcurrentDictionary<string, bool> _memoryWarned = new();
    private DateTime _lastHistory = DateTime.MinValue;
    private DateTime _lastPurge = DateTime.MinValue;
    private readonly ConcurrentQueue<PendingLaunch> _pendingLaunches = new();
    private int _uiUpdatePending;

    private sealed record PendingLaunch(long AccountId, long? ProfileId, DateTime RequestedUtc);

    /// <summary>
    /// Records that the app just launched Roblox for an account. The next new instance detected within 90 s is
    /// associated with that account and gets the account's resource profile.
    /// </summary>
    public void RegisterPendingLaunch(long accountId, long? profileId) =>
        _pendingLaunches.Enqueue(new PendingLaunch(accountId, profileId, DateTime.UtcNow));

    private PendingLaunch? TakePendingLaunch()
    {
        while (_pendingLaunches.TryDequeue(out var pending))
        {
            if (DateTime.UtcNow - pending.RequestedUtc <= TimeSpan.FromSeconds(90))
            {
                return pending;
            }
        }

        return null;
    }
    private bool _staleClosed;

    public InstanceService(
        MonitoringService monitor, ResourceLimiter limiter, InstanceRepository instances, ResourceLimitRepository limits,
        ProfileRepository profiles, PerformanceHistoryRepository history, AppStore store, ToastService toasts,
        Dispatcher dispatcher, ILogger<InstanceService> logger)
    {
        _monitor = monitor;
        _limiter = limiter;
        _instances = instances;
        _limits = limits;
        _profiles = profiles;
        _history = history;
        _store = store;
        _toasts = toasts;
        _dispatcher = dispatcher;
        _logger = logger;
    }

    public void Start()
    {
        _monitor.SnapshotReady += OnSnapshot;
        _monitor.Start();
    }

    private void OnSnapshot(object? sender, MonitoringSnapshot snapshot)
    {
        var settings = _store.Settings;
        try
        {
            if (!_staleClosed)
            {
                _staleClosed = true;
                int stale = _instances.CloseStale(snapshot.Instances.Select(i => i.Process.Identity));
                if (stale > 0)
                {
                    _logger.LogInformation("{Count} instancias de la sesión anterior marcadas como cerradas", stale);
                }
            }

            foreach (var exited in snapshot.Exited)
            {
                _records.TryRemove(exited.Key, out _);
                _memoryWarned.TryRemove(exited.Key, out _);
                _instances.MarkExited(exited);
            }

            foreach (var metrics in snapshot.Instances)
            {
                var identity = metrics.Process.Identity;
                if (!_records.ContainsKey(identity.Key))
                {
                    _records[identity.Key] = _instances.GetOrCreate(identity);
                }
            }

            foreach (var added in snapshot.Added)
            {
                var pending = TakePendingLaunch();
                if (pending is not null && _records.TryGetValue(added.Key, out var record))
                {
                    _instances.SetAccount(record.Id, pending.AccountId);
                    record.AccountId = pending.AccountId;
                }

                _toasts.Show(L.T("Nueva instancia detectada"), (pending is null ? L.F("Roblox PID {0}", added.Pid) : L.F("Roblox PID {0} (lanzada desde la app)", added.Pid)), ToastKind.Info, 4);
                if (pending?.ProfileId is { } accountProfile)
                {
                    AutoApplyProfile(added, accountProfile, snapshot);
                }
                else if (settings.AutoApplyDefaultProfile && settings.DefaultProfileId is { } profileId)
                {
                    AutoApplyProfile(added, profileId, snapshot);
                }
            }

            CheckMemoryWarnings(snapshot, settings.MemoryWarningPercent);
            RecordHistory(snapshot, settings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error procesando la instantánea de monitorización");
        }

        // Coalesce UI updates: never queue more than one pending update on the dispatcher.
        if (Interlocked.Exchange(ref _uiUpdatePending, 1) == 1)
        {
            return;
        }

        var records = new Dictionary<string, InstanceRecord>(_records);
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _uiUpdatePending, 0);
            _store.ApplySnapshot(_monitor.Latest ?? snapshot, records);
        });
    }

    private void AutoApplyProfile(ProcessIdentity identity, long profileId, MonitoringSnapshot snapshot)
    {
        var profile = _profiles.GetById(profileId);
        if (profile is null)
        {
            return;
        }

        long? privateBytes = snapshot.Instances.FirstOrDefault(i => i.Process.Identity == identity)?.Process.PrivateBytes;
        var request = profile.ToRequest();
        if (request.IsEmpty)
        {
            SetProfileRecord(identity, profileId);
            return;
        }

        var result = _limiter.Apply(identity, request, privateBytes);
        if (result.ConfirmationRequired is not null)
        {
            _toasts.Show(L.T("Perfil no aplicado"), L.F("«{0}»: el límite de memoria es menor que el uso actual. Aplícalo manualmente.", profile.Name), ToastKind.Warning, 8);
            return;
        }

        SetProfileRecord(identity, profileId);
        Persist(identity, request, profileId, result);
        _toasts.Show(result.Success ? L.T("Perfil aplicado automáticamente") : L.T("Perfil aplicado parcialmente"),
            L.F("«{0}» → PID {1}", profile.Name, identity.Pid), result.Success ? ToastKind.Success : ToastKind.Warning);
    }

    private void SetProfileRecord(ProcessIdentity identity, long? profileId)
    {
        if (_records.TryGetValue(identity.Key, out var record))
        {
            _instances.SetProfile(record.Id, profileId);
            record.ProfileId = profileId;
        }
    }

    private void CheckMemoryWarnings(MonitoringSnapshot snapshot, int warnPercent)
    {
        foreach (var m in snapshot.Instances)
        {
            long? limit = m.Limits?.ProcessMemoryLimitBytes ?? m.Limits?.WarnMemoryBytes;
            if (limit is not { } l || l <= 0)
            {
                continue;
            }

            double pct = m.Process.PrivateBytes * 100.0 / l;
            string key = m.Process.Identity.Key;
            if (pct >= warnPercent)
            {
                if (_memoryWarned.TryAdd(key, true))
                {
                    bool hard = m.Limits!.ProcessMemoryLimitBytes is not null;
                    _toasts.Show(L.T("Memoria cerca del límite"),
                        L.F("PID {0}: {1:0} % de {2} MB", m.Process.Identity.Pid, pct, l / 1024 / 1024) +
                        (hard ? L.T(". Al alcanzarlo, las asignaciones de Roblox fallarán.") : L.T(" (solo aviso, no se impone).")),
                        ToastKind.Warning, 10);
                }
            }
            else if (pct < warnPercent - 5)
            {
                _memoryWarned.TryRemove(key, out _);
            }
        }
    }

    private void RecordHistory(MonitoringSnapshot snapshot, AppSettings settings)
    {
        var now = DateTime.UtcNow;
        if (!settings.HistoryEnabled || (now - _lastHistory).TotalSeconds < settings.HistoryIntervalSeconds)
        {
            return;
        }

        _lastHistory = now;
        var samples = snapshot.Instances.Select(m => new PerformanceSample
        {
            TimestampUtc = now,
            InstanceId = _records.TryGetValue(m.Process.Identity.Key, out var r) ? r.Id : null,
            Pid = m.Process.Identity.Pid,
            WorkingSetMb = m.Process.WorkingSetBytes / 1024d / 1024d,
            PrivateMb = m.Process.PrivateBytes / 1024d / 1024d,
            CpuPercent = m.Process.CpuPercent ?? 0,
            GpuPercent = m.Gpu?.UtilizationPercent,
            DedicatedVramMb = m.Gpu?.DedicatedBytes / 1024d / 1024d,
            SharedVramMb = m.Gpu?.SharedBytes / 1024d / 1024d,
            Fps = m.Fps?.Current,
        }).ToList();
        _history.AddRange(samples);

        if ((now - _lastPurge).TotalHours >= 1)
        {
            _lastPurge = now;
            int purged = _history.PurgeOlderThan(now.AddDays(-settings.HistoryRetentionDays));
            if (purged > 0)
            {
                _logger.LogInformation("Historial: {Count} muestras antiguas eliminadas", purged);
            }
        }
    }

    // ---------------- Commands used by view models ----------------

    public async Task<LimitApplyResult> ApplyLimitsAsync(InstanceItemViewModel item, ResourceLimitRequest request, long? profileId)
    {
        var identity = item.Identity;
        long privateBytes = item.PrivateBytes;
        var result = await Task.Run(() => _limiter.Apply(identity, request, privateBytes));
        if (result.ConfirmationRequired is null)
        {
            await Task.Run(() =>
            {
                Persist(identity, request, profileId, result);
                SetProfileRecord(identity, profileId);
            });
            item.ProfileId = profileId;
            item.LastResultOk = result.Success;
            item.LastResultText = result.Summary;
            RefreshNow();
        }

        return result;
    }

    public async Task<LimitApplyResult> RemoveLimitsAsync(InstanceItemViewModel item)
    {
        var identity = item.Identity;
        var result = await Task.Run(() => _limiter.Remove(identity));
        await Task.Run(() =>
        {
            if (_records.TryGetValue(identity.Key, out var record))
            {
                _limits.Add(new ResourceLimitRecord
                {
                    InstanceId = record.Id,
                    Status = result.Success ? LimitRecordStatus.Removed : LimitRecordStatus.Failed,
                    Details = result.Summary,
                });
            }

            SetProfileRecord(identity, null);
        });
        item.ProfileId = null;
        item.LastResultOk = result.Success;
        item.LastResultText = result.Summary;
        RefreshNow();
        return result;
    }

    public async Task AssignAccountAsync(InstanceItemViewModel item, long? accountId)
    {
        var key = item.Key;
        await Task.Run(() =>
        {
            if (_records.TryGetValue(key, out var record))
            {
                _instances.SetAccount(record.Id, accountId);
                record.AccountId = accountId;
            }
        });
        item.AccountId = accountId;
        RefreshNow();
    }

    public async Task SetLabelAsync(InstanceItemViewModel item, string? label)
    {
        var key = item.Key;
        await Task.Run(() =>
        {
            if (_records.TryGetValue(key, out var record))
            {
                _instances.SetLabel(record.Id, label);
                record.Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
            }
        });
        item.Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
    }

    public List<ResourceLimitRecord> GetLimitHistory(InstanceItemViewModel item) =>
        _records.TryGetValue(item.Key, out var record) ? _limits.GetHistory(record.Id, 20) : new List<ResourceLimitRecord>();

    public OperationResult RequestClose(InstanceItemViewModel item)
    {
        MarkClosedByApp(item.Key); // a close from the app must never trigger auto-reconnect
        return RobloxLauncher.RequestClose(item.Identity, item.WindowHandle, _store.Settings.GetTargetProcessNames().ToList());
    }

    public OperationResult ForceTerminate(InstanceItemViewModel item)
    {
        MarkClosedByApp(item.Key);
        return RobloxLauncher.ForceTerminate(item.Identity, _store.Settings.GetTargetProcessNames().ToList());
    }

    /// <summary>Roblox clients and launchers running now (one of them holds Roblox's single-instance lock).</summary>
    public List<ProcessIdentity> FindRunningRoblox() => RobloxLauncher.FindRunning(RobloxExecutables());

    /// <summary>Force-closes the given Roblox processes (verified, managed executables only). The caller MUST have
    /// obtained explicit user confirmation. Returns how many were closed.</summary>
    public int ForceTerminateAll(IEnumerable<ProcessIdentity> processes)
    {
        var allowed = RobloxExecutables();
        int closed = 0;
        foreach (var identity in processes)
        {
            MarkClosedByApp(identity.Key); // never auto-reconnect these
            if (RobloxLauncher.ForceTerminate(identity, allowed).Success)
            {
                closed++;
            }
        }

        return closed;
    }

    private List<string> RobloxExecutables() =>
        _store.Settings.GetTargetProcessNames().Append("RobloxPlayerLauncher.exe").Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private readonly ConcurrentDictionary<string, DateTime> _closedByApp = new();

    public void MarkClosedByApp(string key) => _closedByApp[key] = DateTime.UtcNow;

    public bool WasClosedByApp(string key) => _closedByApp.ContainsKey(key);

    /// <summary>Account associated with a live instance (thread-safe).</summary>
    public long? GetAccountId(string key) => _records.TryGetValue(key, out var record) ? record.AccountId : null;

    /// <summary>Requests an immediate refresh so the UI reflects a change without waiting for the next tick.</summary>
    public void RefreshNow()
    {
        Task.Run(() =>
        {
            try
            {
                var snapshot = _monitor.SampleOnce();
                var records = new Dictionary<string, InstanceRecord>(_records);
                _dispatcher.BeginInvoke(() => _store.ApplySnapshot(snapshot, records));
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Refresco inmediato fallido");
            }
        });
    }

    private void Persist(ProcessIdentity identity, ResourceLimitRequest request, long? profileId, LimitApplyResult result)
    {
        if (!_records.TryGetValue(identity.Key, out var record))
        {
            record = _instances.GetOrCreate(identity);
            _records[identity.Key] = record;
        }

        _limits.Add(new ResourceLimitRecord
        {
            InstanceId = record.Id,
            ProfileId = profileId,
            ProcessMemoryLimitBytes = request.ProcessMemoryLimitBytes,
            MemoryMode = request.MemoryMode,
            JobMemoryLimitBytes = request.JobMemoryLimitBytes,
            WorkingSetMaxBytes = request.WorkingSetMaxBytes,
            CpuRatePercent = request.CpuRatePercent,
            AffinityMask = request.AffinityMask,
            Status = result.Success ? LimitRecordStatus.Applied : result.PartialSuccess ? LimitRecordStatus.Partial : LimitRecordStatus.Failed,
            Details = result.Summary,
        });
    }

    public void Shutdown()
    {
        _monitor.SnapshotReady -= OnSnapshot;
        if (_store.Settings.RemoveLimitsOnExit)
        {
            _limiter.RemoveAll();
            _logger.LogInformation("Límites eliminados al salir (configuración RemoveLimitsOnExit)");
        }
    }

    public void Dispose() => _monitor.SnapshotReady -= OnSnapshot;
}
