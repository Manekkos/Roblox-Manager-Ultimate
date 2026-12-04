using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using RobloxManager.Core.Models;
using RobloxManager.Core.Native;
using RobloxManager.Core.Processes;
using RobloxManager.Core.Security;

namespace RobloxManager.Core.Limits;

/// <summary>
/// Applies real per-instance limits:
///  • Committed memory  → JOB_OBJECT_LIMIT_PROCESS_MEMORY / JOB_OBJECT_LIMIT_JOB_MEMORY (strict).
///  • Working Set max   → JOB_OBJECT_LIMIT_WORKINGSET (NOT strict: Windows trims pages).
///  • CPU %             → JobObjectCpuRateControlInformation with ENABLE | HARD_CAP.
///  • Affinity          → SetProcessAffinityMask (original mask is restored on removal).
/// One Job per instance. A process can never leave a Job, so "remove" means clearing every limit on it.
/// Thread-safe.
/// </summary>
public sealed class ResourceLimiter : IDisposable
{
    public const long MinimumHardMemoryBytes = 32L * 1024 * 1024;
    public const long MinimumWorkingSetMaxBytes = 100L * 1024 * 1024;

    private const uint LimitAccess =
        NativeMethods.PROCESS_SET_QUOTA | NativeMethods.PROCESS_TERMINATE | NativeMethods.PROCESS_SET_INFORMATION |
        NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION;

    private static string OpMemory => L.T("Memoria comprometida (proceso)");
    private static string OpMemoryWarn => L.T("Memoria (solo aviso)");
    private static string OpJobMemory => L.T("Memoria agregada del Job");
    private static string OpWorkingSet => L.T("RAM en uso máxima (Working Set)");
    private static string OpLightMode => L.T("Modo ligero en segundo plano");
    private static readonly nint MinimumWorkingSetCapBytes = 1024 * 1024;
    private static string OpCpu => L.T("CPU (HARD_CAP)");
    private static string OpAffinity => L.T("Afinidad de CPU");
    private static string OpJob => L.T("Job Object");
    private const int ErrorPrivilegeNotHeld = 1314;

    private readonly object _gate = new();
    private readonly Dictionary<ProcessIdentity, Entry> _entries = new();
    private readonly ILogger _logger;
    private bool _disposed;

    public ResourceLimiter(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    public AppliedLimitState? GetState(ProcessIdentity identity)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(identity, out var e) && e.State.HasAnyLimit ? RefreshPeaks(e) : null;
        }
    }

    public bool HasJob(ProcessIdentity identity)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(identity, out var e) && e.Job is not null;
        }
    }

    public IReadOnlyList<ProcessIdentity> ManagedInstances
    {
        get
        {
            lock (_gate)
            {
                return _entries.Keys.ToList();
            }
        }
    }

    /// <summary>Validates a request without touching the process.</summary>
    public static string? Validate(ResourceLimitRequest request)
    {
        if (request.CpuRatePercent is { } cpu && (double.IsNaN(cpu) || cpu < 0.01 || cpu > 100))
        {
            return L.T("El límite de CPU debe estar entre 0,01 % y 100 %.");
        }

        if (request.ProcessMemoryLimitBytes is { } mem && mem < MinimumHardMemoryBytes)
        {
            return L.F("El límite de memoria debe ser de al menos {0} MB.", MinimumHardMemoryBytes / 1024 / 1024);
        }

        if (request.JobMemoryLimitBytes is { } job && job < MinimumHardMemoryBytes)
        {
            return L.F("El límite de memoria del Job debe ser de al menos {0} MB.", MinimumHardMemoryBytes / 1024 / 1024);
        }

        if (request.WorkingSetMaxBytes is { } ws && ws < MinimumWorkingSetMaxBytes)
        {
            return L.F("El Working Set máximo debe ser de al menos {0} MB.", MinimumWorkingSetMaxBytes / 1024 / 1024);
        }

        if (request.AffinityMask is { } mask)
        {
            ulong system = ProcessHelpers.SystemAffinityMask;
            if (mask == 0)
            {
                return L.T("La afinidad debe incluir al menos un procesador lógico.");
            }

            if ((mask & ~system) != 0)
            {
                return L.T("La afinidad incluye procesadores que no existen o no están disponibles.");
            }
        }

        return null;
    }

    public LimitApplyResult Apply(ProcessIdentity identity, ResourceLimitRequest request, long? currentPrivateBytes = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (ProcessGuard.IsProtected(identity, out string reason))
        {
            return LimitApplyResult.Failure(L.T("Validación"), reason);
        }

        if (Validate(request) is { } validationError)
        {
            return LimitApplyResult.Failure(L.T("Validación"), validationError);
        }

        if (request.HasHardMemoryLimit && !request.AllowBelowCurrentUsage && currentPrivateBytes is { } used &&
            request.ProcessMemoryLimitBytes < used)
        {
            return new LimitApplyResult
            {
                ConfirmationRequired =
                    L.F("El límite ({0} MB) es inferior a la memoria comprometida actual ", request.ProcessMemoryLimitBytes / 1024 / 1024) +
                    L.F("({0} MB). Las nuevas asignaciones de Roblox fallarán y el cliente podría cerrarse. ¿Aplicar igualmente?", used / 1024 / 1024),
            };
        }

        lock (_gate)
        {
            SafeProcessHandle process;
            try
            {
                process = ProcessHelpers.OpenVerified(identity, LimitAccess);
            }
            catch (Win32Exception ex)
            {
                return LimitApplyResult.Failure(L.T("Abrir proceso"), ProcessHelpers.DescribeWin32Error(ex.NativeErrorCode), ex.NativeErrorCode);
            }
            catch (InvalidOperationException ex)
            {
                return LimitApplyResult.Failure(L.T("Verificar identidad"), ex.Message);
            }

            using (process)
            {
                var result = new LimitApplyResult();
                if (!_entries.TryGetValue(identity, out var entry))
                {
                    entry = new Entry();
                    _entries[identity] = entry;
                }

                ApplyJobLimits(identity, request, process, entry, result);
                ApplyWorkingSetCap(request, process, entry, result);
                ApplyAffinity(request, process, entry, result);
                ApplyLightMode(request, process, entry, result);

                entry.State = BuildState(identity, request, entry);
                _logger.LogInformation("Límites aplicados a {Identity}: {Summary}", identity, result.Summary.Replace(Environment.NewLine, " | "));
                return result;
            }
        }
    }

    private void ApplyJobLimits(ProcessIdentity identity, ResourceLimitRequest request, SafeProcessHandle process, Entry entry, LimitApplyResult result)
    {
        bool needsJob = request.HasHardMemoryLimit || request.JobMemoryLimitBytes is not null || request.CpuRatePercent is not null;

        if (request.MemoryMode == MemoryLimitMode.WarnOnly && request.ProcessMemoryLimitBytes is { } warn)
        {
            result.Add(OpMemoryWarn, true, L.F("{0} MB — no se impone en Windows; solo se avisará al superarlo.", warn / 1024 / 1024));
        }

        if (entry.Job is null && !needsJob)
        {
            return; // nothing to enforce through a Job and none was created before
        }

        if (entry.Job is null)
        {
            try
            {
                var job = JobObject.Create();
                try
                {
                    job.AssignProcess(process);
                }
                catch
                {
                    job.Dispose();
                    throw;
                }

                entry.Job = job;
                result.Add(OpJob, true, L.T("Instancia asignada a un Job Object dedicado."));
            }
            catch (Win32Exception ex)
            {
                string message = L.T("No se pudo asignar la instancia a un Job: ") + ProcessHelpers.DescribeWin32Error(ex.NativeErrorCode);
                result.Add(OpJob, false, message, ex.NativeErrorCode);
                AddSkipped(request, result, L.T("Omitido: no hay Job Object."));
                return;
            }
        }

        var memorySettings = new JobMemorySettings
        {
            ProcessMemoryLimitBytes = request.HasHardMemoryLimit ? request.ProcessMemoryLimitBytes : null,
            JobMemoryLimitBytes = request.JobMemoryLimitBytes,
            WorkingSetMaxBytes = null, // the working-set cap is applied per process (no admin needed), see ApplyWorkingSetCap
            SilentBreakaway = !request.IncludeChildProcesses,
        };

        try
        {
            entry.Job.SetMemorySettings(memorySettings);
            var snapshot = entry.Job.Query();
            if (request.HasHardMemoryLimit)
            {
                bool ok = snapshot.ProcessMemoryLimitBytes == request.ProcessMemoryLimitBytes;
                result.Add(OpMemory, ok, ok
                    ? L.F("{0} MB aplicados y verificados (límite estricto de memoria privada comprometida).", Mb(request.ProcessMemoryLimitBytes!.Value))
                    : L.T("Windows aceptó la llamada pero el valor leído no coincide."));
            }

            if (request.JobMemoryLimitBytes is { } jobLimit)
            {
                bool ok = snapshot.JobMemoryLimitBytes == jobLimit;
                result.Add(OpJobMemory, ok, ok
                    ? L.F("{0} MB aplicados y verificados", Mb(jobLimit)) + (request.IncludeChildProcesses ? L.T(" (incluye procesos hijos).") : L.T(" (solo la instancia; los hijos se separan del Job)."))
                    : L.T("El valor leído no coincide."));
            }

        }
        catch (Win32Exception ex)
        {
            string message = ProcessHelpers.DescribeWin32Error(ex.NativeErrorCode);
            if (request.HasHardMemoryLimit) result.Add(OpMemory, false, message, ex.NativeErrorCode);
            if (request.JobMemoryLimitBytes is not null) result.Add(OpJobMemory, false, message, ex.NativeErrorCode);
            if (!request.HasHardMemoryLimit && request.JobMemoryLimitBytes is null)
            {
                result.Add(L.T("Quitar límites de memoria"), false, message, ex.NativeErrorCode);
            }
        }

        try
        {
            entry.Job.SetCpuRate(request.CpuRatePercent);
            if (request.CpuRatePercent is { } cpu)
            {
                var snapshot = entry.Job.Query();
                bool ok = snapshot.CpuHardCap && snapshot.CpuRatePercent is { } read && Math.Abs(read - JobObject.ToCpuRate(cpu) / 100.0) < 0.001;
                double cores = cpu / 100.0 * ProcessHelpers.LogicalProcessorCount;
                result.Add(OpCpu, ok, ok
                    ? L.F("{0:0.##} % del total de la CPU (≈ {1:0.##} de {2} procesadores lógicos) aplicado y verificado.", cpu, cores, ProcessHelpers.LogicalProcessorCount)
                    : L.T("El valor leído no coincide."));
            }
        }
        catch (Win32Exception ex)
        {
            if (request.CpuRatePercent is not null)
            {
                result.Add(OpCpu, false, ProcessHelpers.DescribeWin32Error(ex.NativeErrorCode), ex.NativeErrorCode);
            }
        }
    }

    private static void AddSkipped(ResourceLimitRequest request, LimitApplyResult result, string message)
    {
        if (request.HasHardMemoryLimit) result.Add(OpMemory, false, message);
        if (request.JobMemoryLimitBytes is not null) result.Add(OpJobMemory, false, message);
        if (request.CpuRatePercent is not null) result.Add(OpCpu, false, message);
    }

    /// <summary>
    /// Hard Working Set cap (RAM in use — the number Task Manager shows) with SetProcessWorkingSetSizeEx.
    /// Same technique as RobloxMultiHub: the game keeps running; pages over the cap go to standby/pagefile.
    /// </summary>
    private static void ApplyWorkingSetCap(ResourceLimitRequest request, SafeProcessHandle process, Entry entry, LimitApplyResult result)
    {
        if (request.WorkingSetMaxBytes is { } cap)
        {
            if (!NativeMethods.SetProcessWorkingSetSizeEx(process, MinimumWorkingSetCapBytes, (nint)cap,
                    NativeMethods.QUOTA_LIMITS_HARDWS_MAX_ENABLE | NativeMethods.QUOTA_LIMITS_HARDWS_MIN_DISABLE))
            {
                int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                result.Add(OpWorkingSet, false, ProcessHelpers.DescribeWin32Error(error), error);
                return;
            }

            bool verified = NativeMethods.GetProcessWorkingSetSizeEx(process, out _, out nint max, out uint flags) &&
                            (flags & NativeMethods.QUOTA_LIMITS_HARDWS_MAX_ENABLE) != 0 && max == (nint)cap;
            entry.WorkingSetCapBytes = verified ? cap : null;
            result.Add(OpWorkingSet, verified, verified
                ? L.F("{0} MB de RAM en uso como máximo (aplicado y verificado). Roblox sigue funcionando: lo que no cabe pasa al archivo de paginación.", Mb(cap))
                : L.T("Windows aceptó la llamada pero el valor leído no coincide."));
        }
        else if (entry.WorkingSetCapBytes is not null)
        {
            bool ok = NativeMethods.SetProcessWorkingSetSizeEx(process, MinimumWorkingSetCapBytes, unchecked((nint)(8192L * 1024 * 1024)),
                NativeMethods.QUOTA_LIMITS_HARDWS_MAX_DISABLE | NativeMethods.QUOTA_LIMITS_HARDWS_MIN_DISABLE);
            if (ok)
            {
                entry.WorkingSetCapBytes = null;
            }
            else
            {
                int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                result.Add(OpWorkingSet, false, L.T("No se pudo quitar el tope de RAM: ") + ProcessHelpers.DescribeWin32Error(error), error);
            }
        }
    }

    private static void ApplyLightMode(ResourceLimitRequest request, SafeProcessHandle process, Entry entry, LimitApplyResult result)
    {
        if (request.BackgroundLightMode)
        {
            entry.LightMode = true;
            result.Add(OpLightMode, true, L.T("Activo: cuando la ventana no esté en primer plano irá a prioridad baja + modo eficiencia y se liberará su RAM cada 20 s."));
        }
        else if (entry.LightMode)
        {
            entry.LightMode = false;
            SetBackgroundState(process, false);
            entry.InBackgroundState = false;
        }
    }

    /// <summary>Idle priority + EcoQoS on (background) or Normal priority + EcoQoS off (foreground).</summary>
    private static bool SetBackgroundState(SafeProcessHandle process, bool background)
    {
        bool priorityOk = NativeMethods.SetPriorityClass(process, background ? NativeMethods.IDLE_PRIORITY_CLASS : NativeMethods.NORMAL_PRIORITY_CLASS);
        var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
        {
            Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = background ? NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0,
        };
        NativeMethods.SetProcessInformation(process, NativeMethods.ProcessPowerThrottling, ref state,
            (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>());
        return priorityOk;
    }

    /// <summary>
    /// Called by the monitoring loop every tick: instances in light mode are switched between foreground (normal)
    /// and background (idle + EcoQoS + periodic RAM trim) depending on which window has the focus.
    /// </summary>
    public void TickBackgroundMode(int foregroundPid)
    {
        List<(ProcessIdentity Id, Entry Entry)> light;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            light = _entries.Where(kv => kv.Value.LightMode).Select(kv => (kv.Key, kv.Value)).ToList();
        }

        foreach (var (id, entry) in light)
        {
            bool background = id.Pid != foregroundPid;
            bool trim = background && DateTime.UtcNow - entry.LastTrimUtc >= TimeSpan.FromSeconds(20);
            if (background == entry.InBackgroundState && !trim)
            {
                continue;
            }

            try
            {
                using var process = ProcessHelpers.OpenVerified(id, NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_SET_QUOTA);
                if (background != entry.InBackgroundState)
                {
                    SetBackgroundState(process, background);
                    entry.InBackgroundState = background;
                }

                if (trim)
                {
                    NativeMethods.EmptyWorkingSet(process);
                    entry.LastTrimUtc = DateTime.UtcNow;
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                // the instance is closing; Forget() will clean up
            }
        }
    }

    /// <summary>Frees the RAM in use of an instance right now (pages go to standby; nothing is lost).</summary>
    public static OperationResultLite TrimNow(ProcessIdentity identity)
    {
        try
        {
            using var process = ProcessHelpers.OpenVerified(identity, NativeMethods.PROCESS_SET_QUOTA);
            return NativeMethods.EmptyWorkingSet(process)
                ? new OperationResultLite(true, L.T("RAM liberada."))
                : new OperationResultLite(false, ProcessHelpers.DescribeWin32Error(System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return new OperationResultLite(false, ex is Win32Exception w ? ProcessHelpers.DescribeWin32Error(w.NativeErrorCode) : ex.Message);
        }
    }

    public sealed record OperationResultLite(bool Success, string Message);

    private static void ApplyAffinity(ResourceLimitRequest request, SafeProcessHandle process, Entry entry, LimitApplyResult result)
    {
        if (request.AffinityMask is null && entry.OriginalAffinity is null)
        {
            return;
        }

        if (!NativeMethods.GetProcessAffinityMask(process, out nuint current, out _))
        {
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            result.Add(OpAffinity, false, ProcessHelpers.DescribeWin32Error(error), error);
            return;
        }

        ulong target;
        if (request.AffinityMask is { } mask)
        {
            entry.OriginalAffinity ??= current;
            target = mask;
        }
        else
        {
            target = entry.OriginalAffinity!.Value;
        }

        if (!NativeMethods.SetProcessAffinityMask(process, (nuint)target))
        {
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            result.Add(OpAffinity, false, ProcessHelpers.DescribeWin32Error(error), error);
            return;
        }

        bool verified = NativeMethods.GetProcessAffinityMask(process, out nuint after, out _) && after == (nuint)target;
        if (request.AffinityMask is null)
        {
            entry.OriginalAffinity = null;
            result.Add(OpAffinity, verified, verified ? L.T("Afinidad original restaurada.") : L.T("No se pudo verificar la restauración."));
        }
        else
        {
            int count = System.Numerics.BitOperations.PopCount(target);
            result.Add(OpAffinity, verified, verified
                ? L.F("{0} procesador(es) lógico(s): {1}. (La afinidad decide DÓNDE se ejecuta, no CUÁNTO.)", count, DescribeMask(target))
                : L.T("El valor leído no coincide."));
        }
    }

    /// <summary>Clears every limit (memory, CPU, working set) and restores the original affinity.</summary>
    public LimitApplyResult Remove(ProcessIdentity identity)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(identity, out var entry) || (entry.Job is null && entry.OriginalAffinity is null && !entry.State.HasAnyLimit))
            {
                return new LimitApplyResult().Add(L.T("Quitar límites"), true, L.T("La instancia no tenía límites aplicados por esta aplicación."));
            }
        }

        var result = Apply(identity, new ResourceLimitRequest(), null);
        JobLimitsSnapshot? remaining = null;
        lock (_gate)
        {
            if (_entries.TryGetValue(identity, out var entry))
            {
                entry.State = new AppliedLimitState { Identity = identity };
                try
                {
                    remaining = entry.Job?.Query();
                }
                catch (Win32Exception)
                {
                }
            }
        }

        if (result.Operations.Exists(o => !o.Success))
        {
            return result;
        }

        bool stillLimited = remaining is not null &&
            (remaining.ProcessMemoryLimitBytes is not null || remaining.JobMemoryLimitBytes is not null ||
             remaining.WorkingSetMaxBytes is not null || remaining.CpuRatePercent is not null);
        result.Add(L.T("Quitar límites"), !stillLimited, stillLimited
            ? L.T("Windows sigue informando límites en el Job tras quitarlos.")
            : remaining is null
                ? L.T("Límites eliminados.")
                : L.T("Límites eliminados y verificado con Windows: memoria y CPU sin restricción. La instancia sigue en su Job (Windows no permite sacarla), pero sin límites."));
        return result;
    }

    /// <summary>Removes limits from every live managed instance (used at application exit when configured).</summary>
    public void RemoveAll()
    {
        foreach (var identity in ManagedInstances)
        {
            try
            {
                Remove(identity);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No se pudieron quitar los límites de {Identity}", identity);
            }
        }
    }

    /// <summary>Releases the Job handle of an instance that has exited.</summary>
    public void Forget(ProcessIdentity identity)
    {
        lock (_gate)
        {
            if (_entries.Remove(identity, out var entry))
            {
                entry.Job?.Dispose();
            }
        }
    }

    private static AppliedLimitState BuildState(ProcessIdentity identity, ResourceLimitRequest request, Entry entry)
    {
        JobLimitsSnapshot? snapshot = null;
        try
        {
            snapshot = entry.Job?.Query();
        }
        catch (Win32Exception)
        {
        }

        return new AppliedLimitState
        {
            Identity = identity,
            ProcessMemoryLimitBytes = snapshot?.ProcessMemoryLimitBytes,
            MemoryMode = request.MemoryMode,
            WarnMemoryBytes = request.MemoryMode == MemoryLimitMode.WarnOnly ? request.ProcessMemoryLimitBytes : null,
            JobMemoryLimitBytes = snapshot?.JobMemoryLimitBytes,
            WorkingSetMaxBytes = entry.WorkingSetCapBytes,
            BackgroundLightMode = entry.LightMode,
            CpuRatePercent = snapshot?.CpuRatePercent,
            AffinityMask = entry.OriginalAffinity is not null ? request.AffinityMask : null,
            IncludeChildProcesses = request.IncludeChildProcesses,
            PeakProcessMemoryUsedBytes = snapshot?.PeakProcessMemoryUsedBytes ?? 0,
            PeakJobMemoryUsedBytes = snapshot?.PeakJobMemoryUsedBytes ?? 0,
            AppliedAtUtc = DateTime.UtcNow,
            VerifiedWithWindows = snapshot is not null || entry.WorkingSetCapBytes is not null || entry.LightMode,
        };
    }

    private static AppliedLimitState RefreshPeaks(Entry entry)
    {
        if (entry.Job is null)
        {
            return entry.State;
        }

        try
        {
            var snapshot = entry.Job.Query();
            return entry.State with
            {
                PeakProcessMemoryUsedBytes = snapshot.PeakProcessMemoryUsedBytes,
                PeakJobMemoryUsedBytes = snapshot.PeakJobMemoryUsedBytes,
            };
        }
        catch (Win32Exception)
        {
            return entry.State;
        }
    }

    public static string DescribeMask(ulong mask)
    {
        var cpus = Enumerable.Range(0, 64).Where(i => (mask & (1UL << i)) != 0).ToList();
        return cpus.Count == 0 ? L.T("ninguno") : string.Join(", ", cpus.Select(i => $"CPU {i}"));
    }

    private static long Mb(long bytes) => bytes / 1024 / 1024;

    /// <summary>
    /// Disposes Job handles. Limits already set stay in force for the life of each process, because a process
    /// keeps its Job alive; call <see cref="RemoveAll"/> first to lift them.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var entry in _entries.Values)
            {
                entry.Job?.Dispose();
            }

            _entries.Clear();
        }
    }

    private sealed class Entry
    {
        public JobObject? Job { get; set; }
        public ulong? OriginalAffinity { get; set; }
        public long? WorkingSetCapBytes { get; set; }
        public bool LightMode { get; set; }
        public bool InBackgroundState { get; set; }
        public DateTime LastTrimUtc { get; set; }
        public AppliedLimitState State { get; set; } = new() { Identity = default };
    }
}
