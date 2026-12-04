using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RobloxManager.Core.Fps;
using RobloxManager.Core.Gpu;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;

namespace RobloxManager.Core.Monitoring;

/// <summary>
/// Background sampling loop (never on the UI thread). Each tick: scan processes, sample system,
/// GPU and FPS, attach limit state, then raise <see cref="SnapshotReady"/> (on a worker thread).
/// </summary>
public sealed class MonitoringService : IDisposable
{
    private readonly ILogger _logger;
    private readonly ProcessScanner _scanner;
    private readonly SystemInfo _system = new();
    private readonly GpuMonitor _gpu;
    private readonly FpsMonitor _fps;
    private readonly ResourceLimiter _limiter;
    private readonly object _scanGate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile int _intervalMs = 1000;
    private volatile bool _gpuEnabled = true;
    private bool _disposed;

    public MonitoringService(ResourceLimiter limiter, GpuMonitor gpu, FpsMonitor fps, IEnumerable<string> targets, ILogger? logger = null)
    {
        _limiter = limiter;
        _gpu = gpu;
        _fps = fps;
        _logger = logger ?? NullLogger.Instance;
        _scanner = new ProcessScanner(targets, _logger);
    }

    public event EventHandler<MonitoringSnapshot>? SnapshotReady;

    public MonitoringSnapshot? Latest { get; private set; }

    public FpsMonitor Fps => _fps;

    public int IntervalMs
    {
        get => _intervalMs;
        set => _intervalMs = Math.Clamp(value, 250, 10_000);
    }

    public bool GpuEnabled
    {
        get => _gpuEnabled;
        set => _gpuEnabled = value;
    }

    public void SetTargets(IEnumerable<string> targets)
    {
        lock (_scanGate)
        {
            _scanner.SetTargets(targets);
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loop is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            try
            {
                var snapshot = SampleOnce();
                Latest = snapshot;
                SnapshotReady?.Invoke(this, snapshot);
            }
            catch (Exception ex)
            {
                // A failed tick must never kill the loop.
                _logger.LogError(ex, "Error en el ciclo de monitorización");
            }

            var delay = TimeSpan.FromMilliseconds(_intervalMs) - (DateTime.UtcNow - started);
            try
            {
                await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(50), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Takes one complete sample synchronously (also used by tests).</summary>
    public MonitoringSnapshot SampleOnce()
    {
        ScanResult scan;
        lock (_scanGate)
        {
            scan = _scanner.Scan();
        }

        foreach (var exited in scan.Exited)
        {
            _limiter.Forget(exited);
        }

        _fps.SetTrackedProcesses(scan.Samples.Select(s => s.Identity.Pid));
        _limiter.TickBackgroundMode(WindowEnumerator.ForegroundProcessId());

        GpuSnapshot gpu;
        if (!_gpuEnabled)
        {
            gpu = GpuSnapshot.Unavailable(L.T("Monitorización de GPU desactivada en Settings."));
        }
        else
        {
            try
            {
                gpu = _gpu.Sample();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Lectura de GPU fallida");
                gpu = GpuSnapshot.Unavailable(L.T("Error leyendo contadores de GPU: ") + ex.Message);
            }
        }

        var instances = scan.Samples.Select(sample => new InstanceMetrics
        {
            Process = sample,
            Gpu = gpu.Processes.GetValueOrDefault(sample.Identity.Pid),
            Fps = _fps.GetStats(sample.Identity.Pid),
            Limits = _limiter.GetState(sample.Identity),
        }).OrderBy(i => i.Process.Identity.CreationTimeFileTime).ToList();

        return new MonitoringSnapshot
        {
            TimestampUtc = DateTime.UtcNow,
            Instances = instances,
            System = _system.Sample(),
            Gpu = gpu,
            FpsStatus = _fps.Status,
            Added = scan.Added,
            Exited = scan.Exited,
        };
    }

    public async Task StopAsync()
    {
        if (_cts is null)
        {
            return;
        }

        _cts.Cancel();
        try
        {
            if (_loop is not null)
            {
                await _loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
        }

        _cts.Dispose();
        _cts = null;
        _loop = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopAsync().GetAwaiter().GetResult();
        lock (_scanGate)
        {
            _scanner.Dispose();
        }
    }
}
