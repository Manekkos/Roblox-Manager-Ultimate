using Microsoft.Data.Sqlite;
using RobloxManager.Core.Models;

namespace RobloxManager.Data.Repositories;

public sealed class ProfileRepository(AppDatabase db)
{
    public List<ResourceProfile> GetAll()
    {
        using var c = db.Open();
        return c.Query("SELECT * FROM Profiles ORDER BY IsBuiltIn DESC, Id", Map);
    }

    public ResourceProfile? GetById(long id)
    {
        using var c = db.Open();
        return c.Query("SELECT * FROM Profiles WHERE Id = $id", Map, ("$id", id)).FirstOrDefault();
    }

    public bool NameExists(string name, long? exceptId = null)
    {
        using var c = db.Open();
        return Convert.ToInt64(c.Scalar("SELECT COUNT(*) FROM Profiles WHERE Name = $n COLLATE NOCASE AND Id <> $id", null,
            ("$n", name.Trim()), ("$id", exceptId ?? -1))) > 0;
    }

    public ResourceProfile Insert(ResourceProfile p)
    {
        p.CreatedAtUtc = p.UpdatedAtUtc = DateTime.UtcNow;
        using var c = db.Open();
        p.Id = Convert.ToInt64(c.Scalar("""
            INSERT INTO Profiles (Name, Description, IsBuiltIn, MemoryLimitMb, MemoryMode, JobMemoryLimitMb, WorkingSetMaxMb, CpuLimitPercent,
                AffinityMask, IncludeChildProcesses, BackgroundLightMode, MonitorGpu, MonitorFps, CreatedAtUtc, UpdatedAtUtc)
            VALUES ($name, $desc, $builtin, $mem, $mode, $job, $ws, $cpu, $aff, $children, $light, $gpu, $fps, $created, $updated);
            SELECT last_insert_rowid();
            """, null, Params(p)));
        return p;
    }

    public void Update(ResourceProfile p)
    {
        p.UpdatedAtUtc = DateTime.UtcNow;
        using var c = db.Open();
        c.Execute("""
            UPDATE Profiles SET Name=$name, Description=$desc, MemoryLimitMb=$mem, MemoryMode=$mode, JobMemoryLimitMb=$job, WorkingSetMaxMb=$ws,
                CpuLimitPercent=$cpu, AffinityMask=$aff, IncludeChildProcesses=$children, BackgroundLightMode=$light, MonitorGpu=$gpu, MonitorFps=$fps, UpdatedAtUtc=$updated
            WHERE Id = $id
            """, null, Params(p).Append(("$id", (object?)p.Id)).ToArray());
    }

    /// <summary>Deletes a user profile. Built-in profiles cannot be deleted (they can be edited).</summary>
    public bool Delete(long id)
    {
        using var c = db.Open();
        return c.Execute("DELETE FROM Profiles WHERE Id = $id AND IsBuiltIn = 0", null, ("$id", id)) > 0;
    }

    public ResourceProfile Duplicate(long id)
    {
        var source = GetById(id) ?? throw new InvalidOperationException("Perfil no encontrado.");
        var copy = source.Clone();
        copy.Id = 0;
        copy.IsBuiltIn = false;
        string baseName = $"{source.Name} (copia)";
        copy.Name = baseName;
        for (int i = 2; NameExists(copy.Name); i++)
        {
            copy.Name = $"{baseName} {i}";
        }

        return Insert(copy);
    }

    private static (string, object?)[] Params(ResourceProfile p) => new (string, object?)[]
    {
        ("$name", p.Name.Trim()),
        ("$desc", p.Description),
        ("$builtin", p.IsBuiltIn ? 1 : 0),
        ("$mem", p.MemoryLimitMb),
        ("$mode", (int)p.MemoryMode),
        ("$job", p.JobMemoryLimitMb),
        ("$ws", p.WorkingSetMaxMb),
        ("$cpu", p.CpuLimitPercent),
        ("$aff", SqliteExtensions.MaskToText(p.AffinityMask)),
        ("$children", p.IncludeChildProcesses ? 1 : 0),
        ("$light", p.BackgroundLightMode ? 1 : 0),
        ("$gpu", p.MonitorGpu ? 1 : 0),
        ("$fps", p.MonitorFps ? 1 : 0),
        ("$created", SqliteExtensions.Ticks(p.CreatedAtUtc)),
        ("$updated", SqliteExtensions.Ticks(p.UpdatedAtUtc)),
    };

    private static ResourceProfile Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt64("Id"),
        Name = r.GetString("Name"),
        Description = r.GetStringOrNull("Description"),
        IsBuiltIn = r.GetBool("IsBuiltIn"),
        MemoryLimitMb = r.GetInt32OrNull("MemoryLimitMb"),
        MemoryMode = (MemoryLimitMode)r.GetInt64("MemoryMode"),
        JobMemoryLimitMb = r.GetInt32OrNull("JobMemoryLimitMb"),
        WorkingSetMaxMb = r.GetInt32OrNull("WorkingSetMaxMb"),
        CpuLimitPercent = r.GetDoubleOrNull("CpuLimitPercent"),
        AffinityMask = SqliteExtensions.TextToMask(r.GetStringOrNull("AffinityMask")),
        IncludeChildProcesses = r.GetBool("IncludeChildProcesses"),
        BackgroundLightMode = r.GetBool("BackgroundLightMode"),
        MonitorGpu = r.GetBool("MonitorGpu"),
        MonitorFps = r.GetBool("MonitorFps"),
        CreatedAtUtc = r.GetDate("CreatedAtUtc"),
        UpdatedAtUtc = r.GetDate("UpdatedAtUtc"),
    };
}
