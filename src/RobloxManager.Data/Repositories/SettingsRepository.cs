using System.Globalization;
using System.Reflection;
using RobloxManager.Core.Models;

namespace RobloxManager.Data.Repositories;

/// <summary>
/// Key/value persistence of <see cref="AppSettings"/>. Unknown keys are ignored and malformed values fall back
/// to defaults, so a corrupted row can never prevent the app from starting.
/// </summary>
public sealed class SettingsRepository(AppDatabase db)
{
    private static readonly PropertyInfo[] Properties = typeof(AppSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite)
        .ToArray();

    public AppSettings Load()
    {
        var settings = new AppSettings();
        Dictionary<string, string?> values;
        using (var c = db.Open())
        {
            values = c.Query("SELECT Key, Value FROM Settings", r => (Key: r.GetString(0), Value: r.IsDBNull(1) ? null : r.GetString(1)))
                .ToDictionary(x => x.Key, x => x.Value);
        }

        foreach (var prop in Properties)
        {
            if (values.TryGetValue(prop.Name, out var raw) && TryConvert(raw, prop.PropertyType, out object? value))
            {
                prop.SetValue(settings, value);
            }
        }

        Sanitize(settings);
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Sanitize(settings);
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var prop in Properties)
        {
            object? value = prop.GetValue(settings);
            c.Execute("INSERT INTO Settings (Key, Value) VALUES ($k, $v) ON CONFLICT(Key) DO UPDATE SET Value = $v", tx,
                ("$k", prop.Name), ("$v", value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture)));
        }

        tx.Commit();
    }

    public string? GetRaw(string key)
    {
        using var c = db.Open();
        return c.Scalar("SELECT Value FROM Settings WHERE Key = $k", null, ("$k", key)) as string;
    }

    public void SetRaw(string key, string? value)
    {
        using var c = db.Open();
        c.Execute("INSERT INTO Settings (Key, Value) VALUES ($k, $v) ON CONFLICT(Key) DO UPDATE SET Value = $v", null, ("$k", key), ("$v", value));
    }

    private static void Sanitize(AppSettings s)
    {
        s.RefreshIntervalMs = Math.Clamp(s.RefreshIntervalMs, 250, 10_000);
        s.HistoryIntervalSeconds = Math.Clamp(s.HistoryIntervalSeconds, 2, 3600);
        s.HistoryRetentionDays = Math.Clamp(s.HistoryRetentionDays, 1, 365);
        s.MemoryWarningPercent = Math.Clamp(s.MemoryWarningPercent, 50, 100);
        s.AntiAfkIntervalSeconds = RobloxManager.Core.Processes.AntiAfkPlanner.ClampInterval(s.AntiAfkIntervalSeconds);
        s.AntiAfkClickCount = RobloxManager.Core.Processes.AntiAfkInput.ClampClicks(s.AntiAfkClickCount);
        if (string.IsNullOrWhiteSpace(s.TargetProcessNames))
        {
            s.TargetProcessNames = AppSettings.DefaultTargetProcess;
        }
    }

    private static bool TryConvert(string? raw, Type type, out object? value)
    {
        value = null;
        var underlying = Nullable.GetUnderlyingType(type);
        if (raw is null)
        {
            return underlying is not null || !type.IsValueType;
        }

        var target = underlying ?? type;
        try
        {
            if (target == typeof(string)) value = raw;
            else if (target == typeof(bool)) value = bool.Parse(raw);
            else if (target == typeof(int)) value = int.Parse(raw, CultureInfo.InvariantCulture);
            else if (target == typeof(long)) value = long.Parse(raw, CultureInfo.InvariantCulture);
            else if (target == typeof(double)) value = double.Parse(raw, CultureInfo.InvariantCulture);
            else if (target.IsEnum) value = Enum.Parse(target, raw);
            else return false;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
