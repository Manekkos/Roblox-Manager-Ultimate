using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using RobloxManager.Core.Models;
using RobloxManager.Core.Native;

namespace RobloxManager.Core.Processes;

/// <summary>Low-level helpers shared by the scanner, the limiter and the launcher.</summary>
public static class ProcessHelpers
{
    /// <summary>Opens a process handle; returns null (never throws) when the process is gone or access is denied.</summary>
    internal static SafeProcessHandle? TryOpen(int pid, uint access, out int win32Error)
    {
        var handle = NativeMethods.OpenProcess(access, false, pid);
        if (handle.IsInvalid)
        {
            win32Error = Marshal.GetLastWin32Error();
            handle.Dispose();
            return null;
        }

        win32Error = 0;
        return handle;
    }

    internal static bool TryGetCreationTime(SafeProcessHandle handle, out long creationFileTime)
    {
        if (NativeMethods.GetProcessTimes(handle, out creationFileTime, out _, out _, out _))
        {
            return true;
        }

        creationFileTime = 0;
        return false;
    }

    internal static bool TryGetCpuTime(SafeProcessHandle handle, out long totalCpu100ns)
    {
        if (NativeMethods.GetProcessTimes(handle, out _, out _, out long kernel, out long user))
        {
            totalCpu100ns = kernel + user;
            return true;
        }

        totalCpu100ns = 0;
        return false;
    }

    internal static string? TryGetImagePath(SafeProcessHandle handle)
    {
        var sb = new StringBuilder(1024);
        int size = sb.Capacity;
        return NativeMethods.QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString(0, size) : null;
    }

    internal static bool HasExited(SafeProcessHandle handle) =>
        NativeMethods.WaitForSingleObject(handle, 0) == NativeMethods.WAIT_OBJECT_0;

    /// <summary>Reads the identity of a live process. Requires only PROCESS_QUERY_LIMITED_INFORMATION.</summary>
    public static ProcessIdentity? TryGetIdentity(int pid)
    {
        using var handle = TryOpen(pid, NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, out _);
        if (handle is null || !TryGetCreationTime(handle, out long creation))
        {
            return null;
        }

        return new ProcessIdentity(pid, creation, TryGetImagePath(handle) ?? string.Empty);
    }

    /// <summary>
    /// Opens the process with <paramref name="access"/> and verifies it is still the SAME process
    /// (creation time + path). Protects against acting on a recycled PID.
    /// </summary>
    internal static SafeProcessHandle OpenVerified(ProcessIdentity identity, uint access)
    {
        var handle = TryOpen(identity.Pid, access | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, out int error);
        if (handle is null)
        {
            throw new Win32Exception(error);
        }

        try
        {
            if (!TryGetCreationTime(handle, out long creation) || creation != identity.CreationTimeFileTime)
            {
                throw new InvalidOperationException(L.T("El PID pertenece ahora a otro proceso (la instancia original terminó)."));
            }

            string? path = TryGetImagePath(handle);
            if (!string.IsNullOrEmpty(identity.ExecutablePath) && path is not null &&
                !string.Equals(path, identity.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(L.T("La ruta del ejecutable no coincide con la instancia registrada."));
            }

            if (HasExited(handle))
            {
                throw new InvalidOperationException(L.T("La instancia ya ha terminado."));
            }

            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static int LogicalProcessorCount
    {
        get
        {
            uint count = NativeMethods.GetActiveProcessorCount(NativeMethods.ALL_PROCESSOR_GROUPS);
            return count > 0 ? (int)count : Environment.ProcessorCount;
        }
    }

    /// <summary>Affinity mask of processor group 0 available to this process (what SetProcessAffinityMask accepts).</summary>
    public static ulong SystemAffinityMask
    {
        get
        {
            using var self = TryOpen(Environment.ProcessId, NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, out _);
            if (self is not null && NativeMethods.GetProcessAffinityMask(self, out _, out nuint system))
            {
                return system;
            }

            int n = Math.Min(Environment.ProcessorCount, 64);
            return n == 64 ? ulong.MaxValue : (1UL << n) - 1;
        }
    }

    /// <summary>Human readable Spanish explanation of common Win32 errors.</summary>
    public static string DescribeWin32Error(int error) => error switch
    {
        NativeMethods.ERROR_ACCESS_DENIED =>
            L.T("Acceso denegado (5). El proceso puede estar protegido, pertenecer a otro usuario/nivel de integridad, ") +
            L.T("o estar en un Job que no admite anidamiento. Ejecutar como administrador puede ayudar si el proceso está elevado."),
        NativeMethods.ERROR_INVALID_PARAMETER =>
            L.T("Parámetro no válido (87). Windows rechazó el valor (p. ej. límite fuera de rango o afinidad fuera de los procesadores disponibles)."),
        NativeMethods.ERROR_NOT_SUPPORTED => L.T("Operación no soportada por esta versión de Windows (50)."),
        NativeMethods.ERROR_INVALID_HANDLE => L.T("Handle no válido (6): la instancia probablemente terminó."),
        NativeMethods.ERROR_NOT_ENOUGH_QUOTA => L.T("Cuota insuficiente (1816)."),
        1314 => L.T("Falta un privilegio de Windows (1314): esta operación requiere ejecutar como administrador."),
        _ => $"{new Win32Exception(error).Message} ({error})",
    };
}
