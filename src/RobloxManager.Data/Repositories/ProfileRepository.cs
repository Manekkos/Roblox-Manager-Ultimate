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
        var source = GetById(id) ?? throw new InvalidOperationException(L.T("Perfil no encontrado."));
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

    /// <summary>Names and descriptions the migrations seed for built-in profiles (listed so they get translated).</summary>
    internal static readonly string[] BuiltInTexts =
    {
        L.N("Low Resources"), L.N("Balanced"), L.N("Performance"), L.N("Custom"), L.N("Mínimo (AFK)"),
        L.N("Límite estricto de 2 GB de memoria comprometida y 15 % de la CPU total. Ideal para cuentas en segundo plano."),
        L.N("Límite estricto de 3 GB y 35 % de la CPU total."),
        L.N("Sin límites: solo monitorización completa."),
        L.N("Perfil libre para tus propios valores."),
        L.N("Máximo 1 GB de RAM en uso y 15 % de CPU; en segundo plano, prioridad baja y modo eficiencia. Para cuentas que no estás mirando."),
        L.N("Máximo 2 GB de RAM en uso y 35 % de CPU. Para jugar con varias cuentas a la vez."),
        L.N("Lo mínimo para cuentas AFK: 750 MB de RAM en uso, 10 % de CPU y modo ligero. Usa «Calcular configuración mínima» para ajustarlo a tu PC."),
        L.N("Tope de RAM en uso y 15 % de CPU. Para cuentas en segundo plano."),
    };

    private static (string, object?)[] Params(ResourceProfile p) => new (string, object?)[]
    {
        // Built-in profiles are stored with their Spanish source texts and shown translated (see Map).
        ("$name", p.IsBuiltIn ? L.Source(p.Name.Trim()) : p.Name.Trim()),
        ("$desc", p.IsBuiltIn && p.Description is { } d ? L.Source(d) : p.Description),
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

    private static ResourceProfile Map(SqliteDataReader r)
    {
        bool builtIn = r.GetBool("IsBuiltIn");
        string name = r.GetString("Name");
        string? description = r.GetStringOrNull("Description");
        return MapRest(r, builtIn ? L.T(name) : name, builtIn && description is not null ? L.T(description) : description, builtIn);
    }

    private static ResourceProfile MapRest(SqliteDataReader r, string name, string? description, bool builtIn) => new()
    {
        Id = r.GetInt64("Id"),
        Name = name,
        Description = description,
        IsBuiltIn = builtIn,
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
