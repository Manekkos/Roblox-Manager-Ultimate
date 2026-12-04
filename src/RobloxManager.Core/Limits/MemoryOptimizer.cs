using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RobloxManager.Core.Models;
using RobloxManager.Core.Native;
using RobloxManager.Core.Processes;

namespace RobloxManager.Core.Limits;

public sealed record OptimizerProgress(int Percent, string Message);

public sealed record OptimizerResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;

    /// <summary>RAM the instance actually touches (re-faulted after a full trim).</summary>
    public int ActiveSetMb { get; init; }

    /// <summary>Lowest Working Set cap that held without page-fault thrashing or freezes.</summary>
    public int RecommendedRamMb { get; init; }

    public double AverageCpuPercent { get; init; }
    public double PeakCpuPercent { get; init; }

    /// <summary>CPU hard cap that leaves headroom over the measured peak (% of the whole machine).</summary>
    public double RecommendedCpuPercent { get; init; }

    public int InstancesThatFit { get; init; }
    public IReadOnlyList<string> Log { get; init; } = Array.Empty<string>();

    public ResourceProfile ToProfile(string name) => new()
    {
        Name = name,
        Description = L.F("Calculado el {0:dd/MM/yyyy HH:mm}: {1} MB de RAM en uso, CPU {2:0.#} %, modo ligero en segundo plano.", DateTime.Now, RecommendedRamMb, RecommendedCpuPercent),
        WorkingSetMaxMb = RecommendedRamMb,
        CpuLimitPercent = RecommendedCpuPercent,
        BackgroundLightMode = true,
        MemoryMode = MemoryLimitMode.WarnOnly,
        MonitorGpu = true,
        MonitorFps = true,
    };
}

/// <summary>
/// Finds the minimum RAM (Working Set) cap an instance can run with without breaking — the same idea as
/// RobloxMultiHub's cap probe, but per instance and much faster:
///  1. trim the working set and watch how much the instance pulls back in (its active set) for 20 s;
///  2. cap at active set + margin and watch page faults (process + system hard faults) and responsiveness;
///  3. if it thrashes or freezes, raise the cap and re-check. The previous cap is restored at the end.
/// Nothing inside Roblox is touched; only standard Windows memory controls are used.
/// </summary>
public sealed class MemoryOptimizer
{
    private const int MeasureSeconds = 20;
    private const int SettleSeconds = 8;
    private const int ValidateSeconds = 25;
    private const int StepUpMb = 150;
    private const int MaxAttempts = 4;
    private const int MinimumRamMb = 250;

    public async Task<OptimizerResult> RunAsync(ProcessIdentity identity, IProgress<OptimizerProgress>? progress, CancellationToken ct)
    {
        var log = new List<string>();
        void Report(int pct, string msg)
        {
            log.Add($"{DateTime.Now:HH:mm:ss} {msg}");
            progress?.Report(new OptimizerProgress(pct, msg));
        }

        if (ProcessGuard.IsProtected(identity, out string reason))
        {
            return new OptimizerResult { Message = reason };
        }

        SafeProcessHandle process;
        try
        {
            process = ProcessHelpers.OpenVerified(identity, NativeMethods.PROCESS_SET_QUOTA | NativeMethods.SYNCHRONIZE);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new OptimizerResult { Message = L.T("No se pudo abrir la instancia: ") + ex.Message };
        }

        using (process)
        using (var hardFaults = new HardFaultCounter())
        {
            NativeMethods.GetProcessWorkingSetSizeEx(process, out nint oldMin, out nint oldMax, out uint oldFlags);
            try
            {
                // ---- 1. active set ----
                Report(2, L.T("Liberando la RAM de la instancia para medir lo que realmente necesita…"));
                RemoveCap(process);
                NativeMethods.EmptyWorkingSet(process);
                var samples = new List<Sample>();
                for (int s = 0; s < MeasureSeconds; s++)
                {
                    await Task.Delay(1000, ct);
                    EnsureAlive(process);
                    samples.Add(Sample.Take(process, hardFaults));
                    Report(2 + (s + 1) * 30 / MeasureSeconds, L.F("Midiendo: {0} MB en uso tras {1} s…", Mb(samples[^1].WorkingSet), s + 1));
                }

                var tail = samples.Skip(MeasureSeconds / 2).ToList();
                long activeSet = tail.Max(x => x.WorkingSet);
                double baseFaults = Rate(tail, x => x.PageFaults);
                double baseHard = tail.Average(x => x.HardFaultsPerSec);
                var cpu = CpuStats(samples);
                Report(33, L.F("Conjunto activo ≈ {0} MB · fallos base {1:0}/s · CPU media {2:0.0} %, pico {3:0.0} %", Mb(activeSet), baseFaults, cpu.Avg, cpu.Peak));

                // ---- 2. validate candidate caps ----
                int candidate = Math.Max(MinimumRamMb, RoundUp50((int)(Mb(activeSet) * 1.10) + 50));
                for (int attempt = 1; attempt <= MaxAttempts; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    int basePct = 33 + (attempt - 1) * 15;
                    Report(basePct, L.F("Probando {0} MB (intento {1}/{2})…", candidate, attempt, MaxAttempts));
                    SetCap(process, candidate);
                    await Task.Delay(SettleSeconds * 1000, ct);

                    var check = new List<Sample>();
                    bool hung = false;
                    for (int s = 0; s < ValidateSeconds; s++)
                    {
                        await Task.Delay(1000, ct);
                        EnsureAlive(process);
                        check.Add(Sample.Take(process, hardFaults));
                        hung |= IsHung(identity.Pid);
                        if (s % 5 == 4)
                        {
                            Report(basePct + (s + 1) * 14 / ValidateSeconds, L.F("Probando {0} MB: {1} MB en uso, fallos {2:0}/s", candidate, Mb(check[^1].WorkingSet), Rate(check, x => x.PageFaults)));
                        }
                    }

                    double faults = Rate(check, x => x.PageFaults);
                    double hard = check.Average(x => x.HardFaultsPerSec);
                    bool thrashing = faults > Math.Max(baseFaults * 3, baseFaults + 400);
                    bool diskThrash = hard > Math.Max(15, baseHard * 3);
                    if (!thrashing && !diskThrash && !hung)
                    {
                        var memory = SystemMemory();
                        long perInstance = (candidate + 100L) * 1024 * 1024;
                        int fit = (int)Math.Max(1, (memory.Total - 4L * 1024 * 1024 * 1024) / perInstance);
                        double cpuCap = Math.Clamp(Math.Ceiling(Math.Max(cpu.Peak * 1.5, cpu.Avg * 3) * 2) / 2, 2, 100);
                        Report(100, L.F("Listo: {0} MB aguantan sin problemas (fallos {1:0}/s, disco {2:0}/s).", candidate, faults, hard));
                        return new OptimizerResult
                        {
                            Success = true,
                            Message = L.F("Configuración mínima estable: {0} MB de RAM en uso por instancia.", candidate),
                            ActiveSetMb = (int)Mb(activeSet),
                            RecommendedRamMb = candidate,
                            AverageCpuPercent = cpu.Avg,
                            PeakCpuPercent = cpu.Peak,
                            RecommendedCpuPercent = cpuCap,
                            InstancesThatFit = fit,
                            Log = log,
                        };
                    }

                    string why = hung ? L.T("la ventana dejó de responder") : thrashing ? L.F("demasiados fallos de página ({0:0}/s)", faults) : L.F("lectura de disco alta ({0:0}/s)", hard);
                    Report(basePct + 14, L.F("{0} MB es poco: {1}. Subiendo {2} MB.", candidate, why, StepUpMb));
                    candidate += StepUpMb;
                }

                return new OptimizerResult
                {
                    Message = L.F("No se encontró un tope estable hasta {0} MB. La instancia necesita más RAM o estaba cargando un mapa; repite la prueba con el juego en reposo.", candidate - StepUpMb),
                    ActiveSetMb = (int)Mb(activeSet),
                    AverageCpuPercent = cpu.Avg,
                    PeakCpuPercent = cpu.Peak,
                    Log = log,
                };
            }
            catch (OperationCanceledException)
            {
                return new OptimizerResult { Message = L.T("Prueba cancelada."), Log = log };
            }
            catch (InvalidOperationException ex)
            {
                return new OptimizerResult { Message = ex.Message, Log = log };
            }
            finally
            {
                // put the previous working-set settings back; the user decides whether to apply the result
                if (!ProcessHelpers.HasExited(process))
                {
                    if ((oldFlags & NativeMethods.QUOTA_LIMITS_HARDWS_MAX_ENABLE) != 0)
                    {
                        // it had a hard cap before (e.g. a profile): put exactly that cap back
                        NativeMethods.SetProcessWorkingSetSizeEx(process, oldMin, oldMax,
                            NativeMethods.QUOTA_LIMITS_HARDWS_MAX_ENABLE | NativeMethods.QUOTA_LIMITS_HARDWS_MIN_DISABLE);
                    }
                    else
                    {
                        // No cap before. Do NOT write back the old soft min/max: Windows' defaults are tiny (~1.4 MB) and
                        // re-applying them makes the memory manager trim the whole working set at once.
                        RemoveCap(process);
                    }
                }
            }
        }
    }

    private static void SetCap(SafeProcessHandle process, int mb) =>
        NativeMethods.SetProcessWorkingSetSizeEx(process, 1024 * 1024, (nint)(mb * 1024L * 1024),
            NativeMethods.QUOTA_LIMITS_HARDWS_MAX_ENABLE | NativeMethods.QUOTA_LIMITS_HARDWS_MIN_DISABLE);

    private static void RemoveCap(SafeProcessHandle process) =>
        NativeMethods.SetProcessWorkingSetSizeEx(process, 1024 * 1024, unchecked((nint)(8192L * 1024 * 1024)),
            NativeMethods.QUOTA_LIMITS_HARDWS_MAX_DISABLE | NativeMethods.QUOTA_LIMITS_HARDWS_MIN_DISABLE);

    private static void EnsureAlive(SafeProcessHandle process)
    {
        if (ProcessHelpers.HasExited(process))
        {
            throw new InvalidOperationException(L.T("La instancia se cerró durante la prueba."));
        }
    }

    private static bool IsHung(int pid)
    {
        var windows = WindowEnumerator.FindMainWindows(new HashSet<int> { pid });
        return windows.TryGetValue(pid, out var w) && w.IsHung;
    }

    private static double Rate(IReadOnlyList<Sample> samples, Func<Sample, long> counter)
    {
        if (samples.Count < 2)
        {
            return 0;
        }

        double seconds = (samples[^1].Timestamp - samples[0].Timestamp) / (double)Stopwatch.Frequency;
        return seconds <= 0 ? 0 : Math.Max(0, counter(samples[^1]) - counter(samples[0])) / seconds;
    }

    private static (double Avg, double Peak) CpuStats(IReadOnlyList<Sample> samples)
    {
        int logical = ProcessHelpers.LogicalProcessorCount;
        var rates = new List<double>();
        for (int i = 1; i < samples.Count; i++)
        {
            double elapsed100ns = (samples[i].Timestamp - samples[i - 1].Timestamp) * (10_000_000.0 / Stopwatch.Frequency);
            if (elapsed100ns > 0)
            {
                rates.Add(Math.Clamp((samples[i].CpuTime - samples[i - 1].CpuTime) / (elapsed100ns * logical) * 100.0, 0, 100));
            }
        }

        return rates.Count == 0 ? (0, 0) : (rates.Average(), rates.Max());
    }

    private static (long Total, long Available) SystemMemory()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return NativeMethods.GlobalMemoryStatusEx(ref mem) ? ((long)mem.ullTotalPhys, (long)mem.ullAvailPhys) : (0, 0);
    }

    private static long Mb(long bytes) => bytes / 1024 / 1024;

    private static int RoundUp50(int mb) => (mb + 49) / 50 * 50;

    private readonly record struct Sample(long Timestamp, long WorkingSet, long PageFaults, long CpuTime, double HardFaultsPerSec)
    {
        public static Sample Take(SafeProcessHandle process, HardFaultCounter hardFaults)
        {
            NativeMethods.GetProcessMemoryInfo(process, out var counters, (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>());
            ProcessHelpers.TryGetCpuTime(process, out long cpu);
            return new Sample(Stopwatch.GetTimestamp(), (long)counters.WorkingSetSize, counters.PageFaultCount, cpu, hardFaults.Read());
        }
    }

    /// <summary>System-wide hard page faults (\Memory\Pages Input/sec): pages read back from disk.</summary>
    private sealed class HardFaultCounter : IDisposable
    {
        private readonly SafePdhQueryHandle? _query;
        private readonly IntPtr _counter;

        public HardFaultCounter()
        {
            if (PdhNative.PdhOpenQueryW(null, IntPtr.Zero, out var query) == 0 &&
                PdhNative.PdhAddEnglishCounterW(query, @"\Memory\Pages Input/sec", IntPtr.Zero, out _counter) == 0)
            {
                _query = query;
                PdhNative.PdhCollectQueryData(query);
            }
            else
            {
                query.Dispose();
            }
        }

        public double Read()
        {
            if (_query is null || PdhNative.PdhCollectQueryData(_query) != 0)
            {
                return 0;
            }

            return PdhNative.ReadSingle(_counter);
        }

        public void Dispose() => _query?.Dispose();
    }
}
