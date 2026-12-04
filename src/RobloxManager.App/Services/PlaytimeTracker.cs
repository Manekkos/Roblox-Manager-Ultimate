using Microsoft.Extensions.Logging;
using RobloxManager.Core.Models;
using RobloxManager.Core.Monitoring;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.Services;

/// <summary>
/// Steam-style playtime. Every monitoring tick, each account with an instance that is in a game (has a window:
/// Running or Not responding) earns the elapsed time — once per account even if several instances are open.
/// Tray-only processes do not count. Saved to the database every minute and when the app closes.
/// Only time while this app is open can be measured.
/// </summary>
public sealed class PlaytimeTracker(MonitoringService monitor, InstanceService instances, PlaytimeRepository repository, ILogger<PlaytimeTracker> logger) : IDisposable
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxTickGap = TimeSpan.FromSeconds(10); // sleep/hibernate gaps are not playtime

    private readonly object _gate = new();
    private readonly Dictionary<long, double> _pending = new();
    private DateTime _lastTick = DateTime.UtcNow;
    private DateTime _lastFlush = DateTime.UtcNow;

    /// <summary>Raised (on a worker thread) after unsaved seconds change or a flush; UI refreshes from it.</summary>
    public event Action? Changed;

    public void Start() => monitor.SnapshotReady += OnSnapshot;

    /// <summary>Seconds counted but not yet written to the database, per account (so the UI is live).</summary>
    public IReadOnlyDictionary<long, long> PendingSeconds()
    {
        lock (_gate)
        {
            return _pending.ToDictionary(kv => kv.Key, kv => (long)kv.Value);
        }
    }

    private void OnSnapshot(object? sender, MonitoringSnapshot snapshot)
    {
        var now = DateTime.UtcNow;
        var elapsed = now - _lastTick;
        _lastTick = now;
        if (elapsed <= TimeSpan.Zero || elapsed > MaxTickGap)
        {
            return;
        }

        var playing = snapshot.Instances
            .Where(i => i.Process.Status is InstanceStatus.Running or InstanceStatus.NotResponding)
            .Select(i => instances.GetAccountId(i.Process.Identity.Key))
            .OfType<long>()
            .ToHashSet();

        if (playing.Count > 0)
        {
            lock (_gate)
            {
                foreach (long accountId in playing)
                {
                    _pending[accountId] = _pending.GetValueOrDefault(accountId) + elapsed.TotalSeconds;
                }
            }

            Changed?.Invoke();
        }

        if (now - _lastFlush >= FlushInterval)
        {
            Flush();
        }
    }

    public void Flush()
    {
        Dictionary<long, long> toSave;
        lock (_gate)
        {
            _lastFlush = DateTime.UtcNow;
            toSave = _pending.Where(kv => kv.Value >= 1).ToDictionary(kv => kv.Key, kv => (long)kv.Value);
            foreach (var (id, seconds) in toSave)
            {
                _pending[id] -= seconds; // keep the fractional remainder
            }
        }

        try
        {
            repository.Add(toSave, DateTime.Now);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo guardar el tiempo jugado");
            lock (_gate)
            {
                foreach (var (id, seconds) in toSave)
                {
                    _pending[id] = _pending.GetValueOrDefault(id) + seconds; // retry next flush
                }
            }
        }

        Changed?.Invoke();
    }

    public void Dispose()
    {
        monitor.SnapshotReady -= OnSnapshot;
        Flush();
    }
}
