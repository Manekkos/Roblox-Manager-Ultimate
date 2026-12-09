using System.Globalization;
using Microsoft.Data.Sqlite;

namespace RobloxManager.Data;

/// <summary>
/// One copy of the database per day ("backups\data-2026-12-09.db"), keeping the newest few. Uses SQLite's online
/// backup, so it is consistent even while the app keeps writing. The copies hold the same DPAPI-encrypted sessions
/// as data.db and stay in the same per-user folder.
/// </summary>
public static class DatabaseBackup
{
    public const int DefaultKeep = 7;
    private const string Prefix = "data-";
    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>Creates today's copy unless it already exists. Returns its path when one was made, otherwise null.</summary>
    public static string? CreateDailyIfMissing(string databasePath, string backupDirectory, DateTime nowLocal, int keep = DefaultKeep)
    {
        string target = PathFor(backupDirectory, nowLocal);
        if (File.Exists(target) || !File.Exists(databasePath))
        {
            return null;
        }

        CreateCopy(databasePath, target);
        Prune(backupDirectory, keep);
        return target;
    }

    /// <summary>Makes (or replaces) today's copy now.</summary>
    public static string CreateNow(string databasePath, string backupDirectory, DateTime nowLocal, int keep = DefaultKeep)
    {
        string target = PathFor(backupDirectory, nowLocal);
        CreateCopy(databasePath, target);
        Prune(backupDirectory, keep);
        return target;
    }

    /// <summary>Existing copies, newest first.</summary>
    public static IReadOnlyList<(string Path, DateTime Day)> List(string backupDirectory)
    {
        if (!Directory.Exists(backupDirectory))
        {
            return Array.Empty<(string, DateTime)>();
        }

        var list = new List<(string Path, DateTime Day)>();
        foreach (string file in Directory.EnumerateFiles(backupDirectory, Prefix + "*.db"))
        {
            string stamp = Path.GetFileNameWithoutExtension(file)[Prefix.Length..];
            if (DateTime.TryParseExact(stamp, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                list.Add((file, day));
            }
        }

        return list.OrderByDescending(b => b.Day).ToList();
    }

    private static string PathFor(string backupDirectory, DateTime nowLocal) =>
        Path.Combine(backupDirectory, Prefix + nowLocal.ToString(DateFormat, CultureInfo.InvariantCulture) + ".db");

    private static void CreateCopy(string databasePath, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string temp = target + ".tmp";
        File.Delete(temp);
        using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temp, Pooling = false }.ToString()))
        {
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
        }

        File.Move(temp, target, overwrite: true); // a half-written copy never looks like a real one
    }

    /// <summary>Deletes the oldest copies beyond <paramref name="keep"/> (only files named like our copies).</summary>
    private static void Prune(string backupDirectory, int keep)
    {
        foreach (var old in List(backupDirectory).Skip(Math.Max(1, keep)))
        {
            File.Delete(old.Path);
        }
    }
}
