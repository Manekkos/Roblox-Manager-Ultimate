using RobloxManager.Core.Models;

namespace RobloxManager.Core.Limits;

/// <summary>
/// Refuses to touch critical Windows processes, this application itself and anything that lives in the
/// Windows directory. Applied before ANY limit, close or terminate operation.
/// </summary>
public static class ProcessGuard
{
    private static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "Idle", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe",
        "lsass.exe", "lsaiso.exe", "svchost.exe", "dwm.exe", "explorer.exe", "fontdrvhost.exe", "sihost.exe",
        "MsMpEng.exe", "audiodg.exe", "conhost.exe", "ctfmon.exe", "spoolsv.exe", "taskhostw.exe", "RuntimeBroker.exe",
        "SecurityHealthService.exe", "MemCompression", "Secure System", "WUDFHost.exe",
    };

    private static readonly string WindowsDirectory =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    public static bool IsProtected(ProcessIdentity identity, out string reason)
    {
        if (identity.Pid <= 4)
        {
            reason = L.T("Proceso del sistema (PID reservado).");
            return true;
        }

        if (identity.Pid == Environment.ProcessId)
        {
            reason = L.T("No se permite limitar la propia aplicación.");
            return true;
        }

        if (string.IsNullOrWhiteSpace(identity.ExecutablePath))
        {
            reason = L.T("No se pudo verificar la ruta del ejecutable.");
            return true;
        }

        if (CriticalNames.Contains(identity.ExecutableName))
        {
            reason = L.F("{0} es un proceso crítico de Windows.", identity.ExecutableName);
            return true;
        }

        if (identity.ExecutablePath.StartsWith(WindowsDirectory, StringComparison.OrdinalIgnoreCase))
        {
            reason = L.T("El ejecutable está en el directorio de Windows.");
            return true;
        }

        reason = string.Empty;
        return false;
    }
}
