using Microsoft.Data.Sqlite;
using RobloxManager.Core.Models;

namespace RobloxManager.Data.Repositories;

/// <summary>Audit trail of every limit applied/removed (latest row = current intent for an instance).</summary>
public sealed class ResourceLimitRepository(AppDatabase db)
{
    public ResourceLimitRecord Add(ResourceLimitRecord record)
    {
        record.CreatedAtUtc = DateTime.UtcNow;
        using var c = db.Open();
        record.Id = Convert.ToInt64(c.Scalar("""
            INSERT INTO ResourceLimits (InstanceId, ProfileId, ProcessMemoryLimitBytes, MemoryMode, JobMemoryLimitBytes, WorkingSetMaxBytes,
                CpuRatePercent, AffinityMask, Status, Details, CreatedAtUtc)
            VALUES ($inst, $prof, $mem, $mode, $job, $ws, $cpu, $aff, $status, $details, $created);
            SELECT last_insert_rowid();
            """, null,
            ("$inst", record.InstanceId), ("$prof", record.ProfileId), ("$mem", record.ProcessMemoryLimitBytes), ("$mode", (int)record.MemoryMode),
            ("$job", record.JobMemoryLimitBytes), ("$ws", record.WorkingSetMaxBytes), ("$cpu", record.CpuRatePercent),
            ("$aff", SqliteExtensions.MaskToText(record.AffinityMask)), ("$status", (int)record.Status), ("$details", record.Details),
            ("$created", SqliteExtensions.Ticks(record.CreatedAtUtc))));
        return record;
    }

    public ResourceLimitRecord? GetLatest(long instanceId)
    {
        using var c = db.Open();
        return c.Query("SELECT * FROM ResourceLimits WHERE InstanceId=$i ORDER BY Id DESC LIMIT 1", Map, ("$i", instanceId)).FirstOrDefault();
    }

    public List<ResourceLimitRecord> GetHistory(long instanceId, int max = 50)
    {
        using var c = db.Open();
        return c.Query("SELECT * FROM ResourceLimits WHERE InstanceId=$i ORDER BY Id DESC LIMIT $max", Map, ("$i", instanceId), ("$max", max));
    }

    private static ResourceLimitRecord Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt64("Id"),
        InstanceId = r.GetInt64("InstanceId"),
        ProfileId = r.GetInt64OrNull("ProfileId"),
        ProcessMemoryLimitBytes = r.GetInt64OrNull("ProcessMemoryLimitBytes"),
        MemoryMode = (MemoryLimitMode)r.GetInt64("MemoryMode"),
        JobMemoryLimitBytes = r.GetInt64OrNull("JobMemoryLimitBytes"),
        WorkingSetMaxBytes = r.GetInt64OrNull("WorkingSetMaxBytes"),
        CpuRatePercent = r.GetDoubleOrNull("CpuRatePercent"),
        AffinityMask = SqliteExtensions.TextToMask(r.GetStringOrNull("AffinityMask")),
        Status = (LimitRecordStatus)r.GetInt64("Status"),
        Details = r.GetStringOrNull("Details"),
        CreatedAtUtc = r.GetDate("CreatedAtUtc"),
    };
}
