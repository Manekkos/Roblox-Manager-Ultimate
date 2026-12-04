using Microsoft.Data.Sqlite;

namespace RobloxManager.Data;

/// <summary>
/// SQLite database (file created automatically). Schema versions are tracked with PRAGMA user_version and
/// applied in order inside a transaction by <see cref="Migrate"/>.
/// </summary>
public sealed class AppDatabase
{
    private readonly string _connectionString;

    public AppDatabase(string databasePath)
    {
        DatabasePath = databasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();
    }

    public string DatabasePath { get; }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        cmd.ExecuteNonQuery();
        return connection;
    }

    public int GetSchemaVersion()
    {
        using var connection = Open();
        return Convert.ToInt32(connection.Scalar("PRAGMA user_version;"));
    }

    /// <summary>
    /// Migrates the database. If the file exists but was not created by this application (unknown schema with
    /// user_version 0, or a newer schema than this build knows), it is moved aside to a timestamped backup —
    /// never deleted — and a fresh database is created.
    /// </summary>
    public int MigrateOrRecover(out string? backupPath)
    {
        backupPath = null;
        if (File.Exists(DatabasePath))
        {
            int latest = Migrations.All.Max(m => m.Version);
            int? existing = TryReadVersion();
            if (existing > latest)
            {
                // Written by a NEWER version of the app: it holds the user's real data. Never move or reset it.
                throw new DatabaseFromNewerVersionException(existing.Value, latest, DatabasePath);
            }

            if (!IsCompatible())
            {
                backupPath = BackupAndReset();
            }
        }

        return Migrate();
    }

    private int? TryReadVersion()
    {
        try
        {
            using var connection = Open();
            return Convert.ToInt32(connection.Scalar("PRAGMA user_version;"));
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private bool IsCompatible()
    {
        try
        {
            using var connection = Open();
            int version = Convert.ToInt32(connection.Scalar("PRAGMA user_version;"));
            if (version > 0)
            {
                return true;
            }

            long userTables = Convert.ToInt64(connection.Scalar(
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';"));
            return userTables == 0;
        }
        catch (SqliteException)
        {
            return false; // corrupted or not a SQLite file
        }
    }

    private string BackupAndReset()
    {
        ClearPools();
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string backup = Path.Combine(Path.GetDirectoryName(DatabasePath)!, $"{Path.GetFileNameWithoutExtension(DatabasePath)}.backup-{stamp}.db");
        File.Move(DatabasePath, backup);
        foreach (string suffix in new[] { "-wal", "-shm" })
        {
            string side = DatabasePath + suffix;
            if (File.Exists(side))
            {
                File.Move(side, backup + suffix);
            }
        }

        return backup;
    }

    public int Migrate()
    {
        using var connection = Open();
        connection.Execute("PRAGMA journal_mode = WAL;");
        int current = Convert.ToInt32(connection.Scalar("PRAGMA user_version;"));

        foreach (var migration in Migrations.All.Where(m => m.Version > current).OrderBy(m => m.Version))
        {
            using var tx = connection.BeginTransaction();
            connection.Execute(migration.Sql, tx);
            connection.Execute($"PRAGMA user_version = {migration.Version};", tx);
            tx.Commit();
            current = migration.Version;
        }

        return current;
    }

    /// <summary>Releases pooled connections (lets tests delete the database file).</summary>
    public static void ClearPools() => SqliteConnection.ClearAllPools();
}

/// <summary>The database was created by a newer version of the app; this (older) build must not touch it.</summary>
public sealed class DatabaseFromNewerVersionException(int databaseVersion, int supportedVersion, string path)
    : InvalidOperationException(L.F("La base de datos ({0}) es de una versión más nueva de Roblox Manager Ultimate (esquema v{1}; esta versión entiende hasta v{2}).", path, databaseVersion, supportedVersion))
{
    public int DatabaseVersion { get; } = databaseVersion;
    public int SupportedVersion { get; } = supportedVersion;
}
