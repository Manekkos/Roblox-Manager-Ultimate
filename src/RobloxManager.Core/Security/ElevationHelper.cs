using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace RobloxManager.Core.Security;

/// <summary>The app runs "asInvoker". Elevation is only requested on demand (ETW FPS measurement).</summary>
public static class ElevationHelper
{
    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Starts a new elevated copy (UAC prompt). Returns false if the user cancelled.</summary>
    public static bool TryRestartElevated(string arguments = "")
    {
        string? exe = Environment.ProcessPath;
        if (exe is null)
        {
            return false;
        }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED
        {
            return false;
        }
    }
}
