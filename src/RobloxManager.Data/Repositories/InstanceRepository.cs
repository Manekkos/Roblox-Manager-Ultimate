using Microsoft.Data.Sqlite;
using RobloxManager.Core.Models;

namespace RobloxManager.Data.Repositories;

public sealed class InstanceRepository(AppDatabase db)
{
    /// <summary>Returns the record for an identity, creating it on first sight.</summary>
    public InstanceRecord GetOrCreate(ProcessIdentity identity)
    {
        using var c = db.Open();
        var now = SqliteExtensions.Ticks(DateTime.UtcNow);
        c.Execute("""
            INSERT INTO Instances (Pid, CreationTimeFileTime, ExecutablePath, FirstSeenUtc, LastSeenUtc)
            VALUES ($pid, $ct, $path, $now, $now)
            ON CONFLICT (Pid, CreationTimeFileTime, ExecutablePath) DO UPDATE SET LastSeenUtc = $now
            """, null, ("$pid", identity.Pid), ("$ct", identity.CreationTimeFileTime), ("$path", identity.ExecutablePath), ("$now", now));
        return c.Query("SELECT * FROM Instances WHERE Pid=$pid AND CreationTimeFileTime=$ct AND ExecutablePath=$path", Map,
            ("$pid", identity.Pid), ("$ct", identity.CreationTimeFileTime), ("$path", identity.ExecutablePath)).Single();
    }

    public void MarkExited(ProcessIdentity identity)
    {
        using var c = db.Open();
        c.Execute("UPDATE Instances SET ExitedUtc=$now, LastSeenUtc=$now WHERE Pid=$pid AND CreationTimeFileTime=$ct AND ExecutablePath=$path",
            null, ("$now", SqliteExtensions.Ticks(DateTime.UtcNow)), ("$pid", identity.Pid), ("$ct", identity.CreationTimeFileTime), ("$path", identity.ExecutablePath));
    }

    public void SetAccount(long instanceId, long? accountId)
    {
        using var c = db.Open();
        c.Execute("UPDATE Instances SET AccountId=$a WHERE Id=$id", null, ("$a", accountId), ("$id", instanceId));
    }

    public void SetProfile(long instanceId, long? profileId)
    {
        using var c = db.Open();
        c.Execute("UPDATE Instances SET ProfileId=$p WHERE Id=$id", null, ("$p", profileId), ("$id", instanceId));
    }

    public void SetLabel(long instanceId, string? label)
    {
        using var c = db.Open();
        c.Execute("UPDATE Instances SET Label=$l WHERE Id=$id", null, ("$l", string.IsNullOrWhiteSpace(label) ? null : label.Trim()), ("$id", instanceId));
    }

    public List<InstanceRecord> GetByAccount(long accountId, bool activeOnly)
    {
        using var c = db.Open();
        return c.Query($"SELECT * FROM Instances WHERE AccountId=$a {(activeOnly ? "AND ExitedUtc IS NULL" : "")} ORDER BY FirstSeenUtc DESC", Map, ("$a", accountId));
    }

    /// <summary>Marks every instance still flagged as running as exited (used at startup: the previous session ended).</summary>
    public int CloseStale(IEnumerable<ProcessIdentity> alive)
    {
        var keep = alive.Select(a => a.Key).ToHashSet();
        using var c = db.Open();
        var open = c.Query("SELECT * FROM Instances WHERE ExitedUtc IS NULL", Map);
        int count = 0;
        foreach (var record in open.Where(r => !keep.Contains(r.Identity.Key)))
        {
            c.Execute("UPDATE Instances SET ExitedUtc=LastSeenUtc WHERE Id=$id", null, ("$id", record.Id));
            count++;
        }

        return count;
    }

    private static InstanceRecord Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt64("Id"),
        Pid = (int)r.GetInt64("Pid"),
        CreationTimeFileTime = r.GetInt64("CreationTimeFileTime"),
        ExecutablePath = r.GetString("ExecutablePath"),
        AccountId = r.GetInt64OrNull("AccountId"),
        ProfileId = r.GetInt64OrNull("ProfileId"),
        Label = r.GetStringOrNull("Label"),
        FirstSeenUtc = r.GetDate("FirstSeenUtc"),
        LastSeenUtc = r.GetDate("LastSeenUtc"),
        ExitedUtc = r.GetDateOrNull("ExitedUtc"),
    };
}
