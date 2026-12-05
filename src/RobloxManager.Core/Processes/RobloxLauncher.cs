using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;
using RobloxManager.Core.Native;

namespace RobloxManager.Core.Processes;

public sealed record OperationResult(bool Success, string Message)
{
    public static OperationResult Ok(string message) => new(true, message);
    public static OperationResult Fail(string message) => new(false, message);
}

/// <summary>
/// Opens and closes Roblox using only official, documented mechanisms:
///  • Launch: the documented "roblox://placeId=…" deep link (create.roblox.com/docs/production/promotion/deeplinking)
///    (the client signs in with whatever account is logged in to the official client/website).
///  • Login: the official roblox.com login page in the user's default browser.
///  • Close: WM_SYSCOMMAND/SC_CLOSE to the game window (same as clicking X). Force-terminate only after explicit confirmation
///    and only for a verified, still-matching target instance.
/// Nothing here bypasses the client's single-instance or concurrency rules.
/// </summary>
public static class RobloxLauncher
{
    public const string OfficialLoginUrl = "https://www.roblox.com/login";
    public const string OfficialHomeUrl = "https://www.roblox.com/home";

    public static bool IsRobloxProtocolRegistered()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey("roblox");
            return key?.GetValue("URL Protocol") is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static OperationResult LaunchExperience(long? placeId)
    {
        if (placeId is null or <= 0)
        {
            return OpenUrl(OfficialHomeUrl, L.T("Se abrió roblox.com en el navegador. Elige una experiencia y pulsa Jugar."));
        }

        if (!IsRobloxProtocolRegistered())
        {
            return OperationResult.Fail(L.T("El protocolo roblox:// no está registrado. Instala Roblox desde roblox.com/download."));
        }

        var (ok, error) = ProtocolLauncher.Open($"roblox://placeId={placeId.Value}");
        return ok
            ? OperationResult.Ok(L.F("Se pidió al cliente oficial de Roblox abrir la experiencia {0}.", placeId.Value))
            : OperationResult.Fail(L.F("No se pudo abrir Roblox: {0}", error));
    }

    public static OperationResult OpenOfficialLogin() =>
        OpenUrl(OfficialLoginUrl, L.T("Inicio de sesión oficial de Roblox abierto en tu navegador."));

    public static OperationResult OpenUrl(string url, string successMessage)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return OperationResult.Ok(successMessage);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return OperationResult.Fail(L.F("No se pudo abrir {0}: {1}", url, ex.Message));
        }
    }

    /// <summary>Graceful close: posts WM_CLOSE to the instance window (Roblox may ask for confirmation).</summary>
    public static OperationResult RequestClose(ProcessIdentity identity, IntPtr window, IReadOnlyCollection<string> allowedExecutables)
    {
        if (!IsAllowedTarget(identity, allowedExecutables, out string reason))
        {
            return OperationResult.Fail(reason);
        }

        if (ProcessHelpers.TryGetIdentity(identity.Pid) is not { } live || live != identity)
        {
            return OperationResult.Fail(L.T("La instancia ya no existe o el PID pertenece a otro proceso."));
        }

        if (window == IntPtr.Zero || !NativeMethods.IsWindow(window))
        {
            return OperationResult.Fail(L.T("La instancia no tiene ventana; usa \"Forzar cierre\" si está bloqueada."));
        }

        NativeMethods.GetWindowThreadProcessId(window, out uint windowPid);
        if (windowPid != identity.Pid)
        {
            return OperationResult.Fail(L.T("La ventana ya no pertenece a esta instancia."));
        }

        // SC_CLOSE is exactly what Windows sends when the user clicks X / presses Alt+F4 (Roblox ignores a bare WM_CLOSE).
        return NativeMethods.PostMessage(window, NativeMethods.WM_SYSCOMMAND, (IntPtr)NativeMethods.SC_CLOSE, IntPtr.Zero)
            ? OperationResult.Ok(L.T("Cierre solicitado (igual que pulsar la X). Roblox puede quedarse en la bandeja del sistema."))
            : OperationResult.Fail(L.T("Windows rechazó el mensaje de cierre."));
    }

    /// <summary>TerminateProcess on a verified target. The caller MUST have obtained explicit user confirmation.</summary>
    public static OperationResult ForceTerminate(ProcessIdentity identity, IReadOnlyCollection<string> allowedExecutables)
    {
        if (!IsAllowedTarget(identity, allowedExecutables, out string reason))
        {
            return OperationResult.Fail(reason);
        }

        try
        {
            using var handle = ProcessHelpers.OpenVerified(identity, NativeMethods.PROCESS_TERMINATE);
            return NativeMethods.TerminateProcess(handle, 1)
                ? OperationResult.Ok(L.T("Instancia finalizada."))
                : OperationResult.Fail(ProcessHelpers.DescribeWin32Error(System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
        }
        catch (Win32Exception ex)
        {
            return OperationResult.Fail(ProcessHelpers.DescribeWin32Error(ex.NativeErrorCode));
        }
        catch (InvalidOperationException ex)
        {
            return OperationResult.Fail(ex.Message);
        }
    }

    /// <summary>Running processes whose executable file name is one of <paramref name="executables"/>.</summary>
    public static List<ProcessIdentity> FindRunning(IEnumerable<string> executables)
    {
        var found = new List<ProcessIdentity>();
        foreach (string exe in executables.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                using (process)
                {
                    if (ProcessHelpers.TryGetIdentity(process.Id) is { } identity
                        && string.Equals(identity.ExecutableName, exe, StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(identity);
                    }
                }
            }
        }

        return found;
    }

    private static bool IsAllowedTarget(ProcessIdentity identity, IReadOnlyCollection<string> allowed, out string reason)
    {
        if (ProcessGuard.IsProtected(identity, out reason))
        {
            return false;
        }

        if (!allowed.Contains(identity.ExecutableName, StringComparer.OrdinalIgnoreCase))
        {
            reason = L.F("{0} no es un ejecutable gestionado por la aplicación.", identity.ExecutableName);
            return false;
        }

        return true;
    }
}
