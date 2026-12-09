using Microsoft.Win32;

namespace RobloxManager.App.Services;

/// <summary>
/// "Abrir con Windows": a value in HKCU\…\CurrentVersion\Run (per user, no administrator), the same place Windows'
/// own "Startup apps" page lists and can turn off. Kept out of the synced settings on purpose: it belongs to this PC.
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "RobloxManagerUltimate";

    /// <summary>Argument used by the startup entry: the app opens minimized to the taskbar.</summary>
    public const string MinimizedArgument = "--minimized";

    private static string Command => $"\"{Environment.ProcessPath}\" {MinimizedArgument}";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string value && value.Length > 0;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
            {
                return false;
            }
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                key.SetValue(ValueName, Command, RegistryValueKind.String);
            }
            else if (key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    /// <summary>If the entry exists but points to an older location (e.g. a moved portable copy), points it to this exe.</summary>
    /// <summary>The program path inside a Run value: "\"C:\...\app.exe\" --minimized" → C:\...\app.exe.</summary>
    internal static string RegisteredExe(string value)
    {
        value = value.Trim();
        if (value.StartsWith('"'))
        {
            int end = value.IndexOf('"', 1);
            return end > 1 ? value[1..end] : value.Trim('"');
        }

        int space = value.IndexOf(" --", StringComparison.Ordinal);
        return space > 0 ? value[..space] : value;
    }

    public static void RefreshPathIfEnabled()
    {
        try
        {
            // A developer test copy (RMU_DATA_DIR) never takes over the user's start-up entry.
            if (Environment.GetEnvironmentVariable("RMU_DATA_DIR") is { Length: > 0 })
            {
                return;
            }

            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is string value && value.Length > 0 && !string.Equals(value, Command, StringComparison.OrdinalIgnoreCase)
                && !System.IO.File.Exists(RegisteredExe(value)))
            {
                // Only when the registered program is gone (the app was moved): another copy that is opened once
                // (a portable ZIP, a second install) must not replace the one the user chose.
                key.SetValue(ValueName, Command, RegistryValueKind.String);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
        }
    }
}
