using System.Globalization;
using Microsoft.Data.Sqlite;

namespace RobloxManager.Data;

/// <summary>Tiny ADO.NET helpers so repositories stay explicit and dependency-free.</summary>
internal static class SqliteExtensions
{
    public static int Execute(this SqliteConnection connection, string sql, SqliteTransaction? tx = null, params (string Name, object? Value)[] parameters)
    {
        using var cmd = connection.Command(sql, tx, parameters);
        return cmd.ExecuteNonQuery();
    }

    public static object? Scalar(this SqliteConnection connection, string sql, SqliteTransaction? tx = null, params (string Name, object? Value)[] parameters)
    {
        using var cmd = connection.Command(sql, tx, parameters);
        return cmd.ExecuteScalar();
    }

    public static List<T> Query<T>(this SqliteConnection connection, string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var cmd = connection.Command(sql, null, parameters);
        using var reader = cmd.ExecuteReader();
        var list = new List<T>();
        while (reader.Read())
        {
            list.Add(map(reader));
        }

        return list;
    }

    public static SqliteCommand Command(this SqliteConnection connection, string sql, SqliteTransaction? tx, params (string Name, object? Value)[] parameters)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return cmd;
    }

    public static long Ticks(DateTime utc) => utc.ToUniversalTime().Ticks;

    public static DateTime FromTicks(long ticks) => new(ticks, DateTimeKind.Utc);

    public static string? MaskToText(ulong? mask) => mask?.ToString(CultureInfo.InvariantCulture);

    public static ulong? TextToMask(string? text) =>
        ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong v) ? v : null;

    public static string? GetStringOrNull(this SqliteDataReader r, string column)
    {
        int i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    public static long? GetInt64OrNull(this SqliteDataReader r, string column)
    {
        int i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetInt64(i);
    }

    public static int? GetInt32OrNull(this SqliteDataReader r, string column)
    {
        int i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetInt32(i);
    }

    public static double? GetDoubleOrNull(this SqliteDataReader r, string column)
    {
        int i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetDouble(i);
    }

    public static byte[]? GetBytesOrNull(this SqliteDataReader r, string column)
    {
        int i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : (byte[])r.GetValue(i);
    }

    public static DateTime? GetDateOrNull(this SqliteDataReader r, string column) =>
        r.GetInt64OrNull(column) is { } t ? FromTicks(t) : null;

    public static long GetInt64(this SqliteDataReader r, string column) => r.GetInt64(r.GetOrdinal(column));

    public static string GetString(this SqliteDataReader r, string column) => r.GetString(r.GetOrdinal(column));

    public static bool GetBool(this SqliteDataReader r, string column) => r.GetInt64(r.GetOrdinal(column)) != 0;

    public static DateTime GetDate(this SqliteDataReader r, string column) => FromTicks(r.GetInt64(r.GetOrdinal(column)));
}
