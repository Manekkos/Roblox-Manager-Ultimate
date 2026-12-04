using RobloxManager.Core.Models;

namespace RobloxManager.Data.Repositories;

public sealed class PerformanceHistoryRepository(AppDatabase db)
{
    public void AddRange(IReadOnlyCollection<PerformanceSample> samples)
    {
        if (samples.Count == 0)
        {
            return;
        }

        using var c = db.Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.Command("""
            INSERT INTO PerformanceHistory (TimestampUtc, InstanceId, Pid, WorkingSetMb, PrivateMb, CpuPercent, GpuPercent, DedicatedVramMb, SharedVramMb, Fps)
            VALUES ($t, $i, $pid, $ws, $priv, $cpu, $gpu, $ded, $sh, $fps)
            """, tx);
        var p = new[] { "$t", "$i", "$pid", "$ws", "$priv", "$cpu", "$gpu", "$ded", "$sh", "$fps" }
            .Select(n => cmd.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter { ParameterName = n, Value = DBNull.Value })).ToArray();
        foreach (var s in samples)
        {
            p[0].Value = SqliteExtensions.Ticks(s.TimestampUtc);
            p[1].Value = (object?)s.InstanceId ?? DBNull.Value;
            p[2].Value = s.Pid;
            p[3].Value = s.WorkingSetMb;
            p[4].Value = s.PrivateMb;
            p[5].Value = s.CpuPercent;
            p[6].Value = (object?)s.GpuPercent ?? DBNull.Value;
            p[7].Value = (object?)s.DedicatedVramMb ?? DBNull.Value;
            p[8].Value = (object?)s.SharedVramMb ?? DBNull.Value;
            p[9].Value = (object?)s.Fps ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public List<PerformanceSample> GetForInstance(long instanceId, DateTime sinceUtc)
    {
        using var c = db.Open();
        return c.Query("SELECT * FROM PerformanceHistory WHERE InstanceId=$i AND TimestampUtc >= $s ORDER BY TimestampUtc", r => new PerformanceSample
        {
            Id = r.GetInt64("Id"),
            TimestampUtc = r.GetDate("TimestampUtc"),
            InstanceId = r.GetInt64OrNull("InstanceId"),
            Pid = (int)r.GetInt64("Pid"),
            WorkingSetMb = r.GetDouble(r.GetOrdinal("WorkingSetMb")),
            PrivateMb = r.GetDouble(r.GetOrdinal("PrivateMb")),
            CpuPercent = r.GetDouble(r.GetOrdinal("CpuPercent")),
            GpuPercent = r.GetDoubleOrNull("GpuPercent"),
            DedicatedVramMb = r.GetDoubleOrNull("DedicatedVramMb"),
            SharedVramMb = r.GetDoubleOrNull("SharedVramMb"),
            Fps = r.GetDoubleOrNull("Fps"),
        }, ("$i", instanceId), ("$s", SqliteExtensions.Ticks(sinceUtc)));
    }

    public long Count()
    {
        using var c = db.Open();
        return Convert.ToInt64(c.Scalar("SELECT COUNT(*) FROM PerformanceHistory"));
    }

    public int PurgeOlderThan(DateTime cutoffUtc)
    {
        using var c = db.Open();
        return c.Execute("DELETE FROM PerformanceHistory WHERE TimestampUtc < $c", null, ("$c", SqliteExtensions.Ticks(cutoffUtc)));
    }
}
