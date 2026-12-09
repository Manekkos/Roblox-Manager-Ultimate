namespace RobloxManager.Core.Processes;

public enum DisconnectKind
{
    /// <summary>Roblox logged a disconnection and did not join a game again within <see cref="DisconnectWatcher.DisconnectGrace"/>.</summary>
    Disconnected,

    /// <summary>The window has not responded for <see cref="DisconnectWatcher.FrozenGrace"/>.</summary>
    Frozen,

    /// <summary>The client closed by itself while it had a game window (no close request from the user or the app).</summary>
    Crashed,
}

/// <summary>One alert about one account's Roblox instance.</summary>
public sealed record DisconnectAlert(string InstanceKey, long AccountId, DisconnectKind Kind, string? Detail, DateTime AtUtc, long? PlaceId);

/// <summary>
/// Decides when an account's instance needs the user's attention. It only reads (the Roblox client's own log and the
/// window state); nothing is done to the instance. Each problem is reported once: a new disconnection after the
/// instance joined a game again is a new problem.
/// </summary>
public sealed class DisconnectWatcher
{
    /// <summary>Server teleports log the same disconnect notice but join again within ~1 s.</summary>
    public static readonly TimeSpan DisconnectGrace = TimeSpan.FromSeconds(45);

    public static readonly TimeSpan FrozenGrace = TimeSpan.FromMinutes(2);

    private sealed class Entry
    {
        public long AccountId;
        public RobloxLogState? Log;
        public DateTime? HungSince;
        public bool FrozenReported;
        public DateTime? ReportedDisconnect;
        public bool HadWindow;
    }

    private readonly Dictionary<string, Entry> _entries = new();
    private readonly object _gate = new();

    /// <summary>Instances being watched (for the log reader: which logs to keep reading).</summary>
    public IReadOnlyList<(string Key, RobloxLogState? Log)> Watched()
    {
        lock (_gate)
        {
            return _entries.Select(e => (e.Key, e.Value.Log)).ToList();
        }
    }

    /// <summary>Called on every monitoring tick for an instance that belongs to an account.</summary>
    public IReadOnlyList<DisconnectAlert> Observe(string key, long accountId, RobloxLogState? log, bool hasWindow, bool notResponding, DateTime nowUtc)
    {
        var alerts = new List<DisconnectAlert>();
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var e))
            {
                e = new Entry();
                _entries[key] = e;
            }

            e.AccountId = accountId;
            e.Log = log ?? e.Log;
            e.HadWindow = hasWindow;

            if (notResponding)
            {
                e.HungSince ??= nowUtc;
                if (!e.FrozenReported && nowUtc - e.HungSince >= FrozenGrace)
                {
                    e.FrozenReported = true;
                    alerts.Add(new DisconnectAlert(key, accountId, DisconnectKind.Frozen, null, nowUtc, e.Log?.LastJoin?.PlaceId));
                }
            }
            else
            {
                e.HungSince = null;
                e.FrozenReported = false;
            }

            if (e.Log is { } l && l.IsDisconnected(nowUtc, DisconnectGrace) && e.ReportedDisconnect != l.LastDisconnectUtc)
            {
                e.ReportedDisconnect = l.LastDisconnectUtc;
                alerts.Add(new DisconnectAlert(key, accountId, DisconnectKind.Disconnected, l.LastDisconnectText, nowUtc, l.LastJoin?.PlaceId));
            }
        }

        return alerts;
    }

    /// <summary>
    /// The process ended. Only a client that was showing a game window, was not closed from the app and got no close request
    /// (X / Alt+F4, logged as "Type 35") counts as closed by itself; a client in the tray closing is normal.
    /// </summary>
    public DisconnectAlert? Exited(string key, bool closedByApp, DateTime nowUtc)
    {
        lock (_gate)
        {
            if (!_entries.Remove(key, out var e) || closedByApp || !e.HadWindow || e.Log?.CloseRequestedUtc is not null)
            {
                return null;
            }

            return new DisconnectAlert(key, e.AccountId, DisconnectKind.Crashed, null, nowUtc, e.Log?.LastJoin?.PlaceId);
        }
    }

    /// <summary>The instance is no longer linked to an account (or alerts were turned off).</summary>
    public void Forget(string key)
    {
        lock (_gate)
        {
            _entries.Remove(key);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }
}
