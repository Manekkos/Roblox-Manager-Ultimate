using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RobloxManager.Core.Models;
using RobloxManager.Core.Security;

namespace RobloxManager.Core.Fps;

/// <summary>
/// Measures FPS from OUTSIDE the game, the same way PresentMon does: a real-time ETW session receives the
/// Present events the graphics runtime emits (Microsoft-Windows-DXGI Present_Start = 42, and
/// Microsoft-Windows-D3D9 Present_Start = 1). Nothing is injected, hooked or loaded into Roblox.
/// Limitations: creating a kernel-wide ETW session requires administrator rights (or membership in
/// "Performance Log Users"); Vulkan/OpenGL presents are not covered by these providers. ETW buffers are
/// flushed about once per second, so the displayed value lags ~2 s behind.
/// </summary>
public sealed class FpsMonitor : IDisposable
{
    public const string SessionName = "RobloxManagerUltimate-FPS";

    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private const int DxgiPresentStart = 42;
    private const int DxgiPresentMpoStart = 55;
    private const int D3D9PresentStart = 1;
    private const uint DXGI_PRESENT_TEST = 0x1;
    private const int HistorySeconds = 60;

    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly Dictionary<int, FrameTracker> _trackers = new();
    private HashSet<int> _trackedPids = new();
    private TraceEventSession? _session;
    private Task? _processingTask;
    private readonly Stopwatch _clock = new();
    private volatile FpsMonitorStatus _status = new(FpsMonitorState.Disabled, L.T("Medición de FPS desactivada."));

    public FpsMonitor(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    public FpsMonitorStatus Status => _status;

    public bool Start()
    {
        lock (_gate)
        {
            if (_session is not null)
            {
                return true;
            }

            if (!ElevationHelper.IsElevated)
            {
                _status = new FpsMonitorStatus(FpsMonitorState.RequiresElevation,
                    L.T("La medición de FPS usa ETW (como PresentMon) y requiere ejecutar la aplicación como administrador."));
                return false;
            }

            try
            {
                _status = new FpsMonitorStatus(FpsMonitorState.Starting, L.T("Iniciando sesión ETW…"));
                var session = new TraceEventSession(SessionName, TraceEventSessionOptions.Create)
                {
                    StopOnDispose = true,
                    BufferSizeMB = 16,
                };

                session.EnableProvider(DxgiProvider, TraceEventLevel.Verbose, ulong.MaxValue);
                session.EnableProvider(D3D9Provider, TraceEventLevel.Verbose, ulong.MaxValue);
                session.Source.AllEvents += OnEvent;

                _session = session;
                _clock.Restart();
                _processingTask = Task.Factory.StartNew(() =>
                {
                    try
                    {
                        session.Source.Process();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "La sesión ETW de FPS terminó con error");
                        _status = new FpsMonitorStatus(FpsMonitorState.Failed, L.T("La sesión ETW se detuvo: ") + ex.Message);
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                _status = new FpsMonitorStatus(FpsMonitorState.Running, L.T("Midiendo FPS mediante eventos Present de ETW."));
                _logger.LogInformation("Monitor de FPS iniciado");
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                _session?.Dispose();
                _session = null;
                _status = new FpsMonitorStatus(FpsMonitorState.RequiresElevation,
                    L.T("La medición de FPS usa ETW (como PresentMon) y requiere ejecutar la aplicación como administrador."));
                return false;
            }
            catch (Exception ex)
            {
                _session?.Dispose();
                _session = null;
                _logger.LogWarning(ex, "No se pudo iniciar la sesión ETW de FPS");
                _status = new FpsMonitorStatus(FpsMonitorState.Failed, L.T("No se pudo iniciar la sesión ETW: ") + ex.Message);
                return false;
            }
        }
    }

    public void Stop()
    {
        TraceEventSession? session;
        Task? task;
        lock (_gate)
        {
            session = _session;
            task = _processingTask;
            _session = null;
            _processingTask = null;
            _trackers.Clear();
        }

        if (session is not null)
        {
            try
            {
                session.Source.AllEvents -= OnEvent;
                session.Dispose();
                task?.Wait(TimeSpan.FromSeconds(3));
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error deteniendo la sesión ETW");
            }
        }

        _status = new FpsMonitorStatus(FpsMonitorState.Disabled, L.T("Medición de FPS desactivada."));
    }

    public void SetTrackedProcesses(IEnumerable<int> pids)
    {
        var set = pids.ToHashSet();
        lock (_gate)
        {
            _trackedPids = set;
            foreach (int pid in _trackers.Keys.Where(p => !set.Contains(p)).ToList())
            {
                _trackers.Remove(pid);
            }
        }
    }

    public FpsStats? GetStats(int pid)
    {
        if (!_status.IsRunning)
        {
            return null;
        }

        lock (_gate)
        {
            if (!_trackers.TryGetValue(pid, out var tracker))
            {
                return null;
            }

            tracker.FinalizeUpTo(CurrentSecond() - 2);
            return tracker.ToStats(pid);
        }
    }

    private long CurrentSecond() => (long)(_clock.Elapsed.TotalMilliseconds / 1000.0);

    private void OnEvent(TraceEvent e)
    {
        bool isPresent =
            (e.ProviderGuid == DxgiProvider && ((int)e.ID == DxgiPresentStart || (int)e.ID == DxgiPresentMpoStart)) ||
            (e.ProviderGuid == D3D9Provider && (int)e.ID == D3D9PresentStart);
        if (!isPresent)
        {
            return;
        }

        int pid = e.ProcessID;
        if (e.ProviderGuid == DxgiProvider && e.EventDataLength >= e.PointerSize + 4)
        {
            // Payload: pIDXGISwapChain (pointer), Flags (UINT32), SyncInterval (INT32). Skip occlusion tests.
            byte[] data = e.EventData();
            uint flags = BitConverter.ToUInt32(data, e.PointerSize);
            if ((flags & DXGI_PRESENT_TEST) != 0)
            {
                return;
            }
        }

        double timestampMs = e.TimeStampRelativeMSec;
        lock (_gate)
        {
            if (!_trackedPids.Contains(pid))
            {
                return;
            }

            if (!_trackers.TryGetValue(pid, out var tracker))
            {
                _trackers[pid] = tracker = new FrameTracker();
            }

            tracker.AddPresent(timestampMs);
        }
    }

    public void Dispose() => Stop();

    /// <summary>Per-process frame accounting in 1-second buckets of ETW time.</summary>
    internal sealed class FrameTracker
    {
        private readonly Dictionary<long, int> _buckets = new();
        private readonly LinkedList<double> _history = new();
        private readonly Queue<double> _recentFrameTimes = new();
        private double _lastPresentMs = -1;
        private long _lastFinalized = -1;

        public void AddPresent(double timestampMs)
        {
            long second = (long)(timestampMs / 1000.0);
            _buckets[second] = _buckets.GetValueOrDefault(second) + 1;
            if (_lastPresentMs >= 0 && timestampMs > _lastPresentMs)
            {
                _recentFrameTimes.Enqueue(timestampMs - _lastPresentMs);
                while (_recentFrameTimes.Count > 10_000)
                {
                    _recentFrameTimes.Dequeue();
                }
            }

            _lastPresentMs = timestampMs;
        }

        public void FinalizeUpTo(long second)
        {
            if (_lastFinalized < 0)
            {
                if (_buckets.Count == 0)
                {
                    return;
                }

                _lastFinalized = _buckets.Keys.Min() - 1;
            }

            for (long s = _lastFinalized + 1; s <= second; s++)
            {
                int frames = _buckets.Remove(s, out int count) ? count : 0;
                _history.AddLast(frames);
                while (_history.Count > HistorySeconds)
                {
                    _history.RemoveFirst();
                }

                _lastFinalized = s;
            }
        }

        public FpsStats? ToStats(int pid)
        {
            if (_history.Count == 0)
            {
                return null;
            }

            var history = _history.ToList();
            double? onePercentLow = null;
            double? avgFrameTime = null;
            if (_recentFrameTimes.Count >= 20)
            {
                var sorted = _recentFrameTimes.OrderByDescending(t => t).ToList();
                int take = Math.Max(1, sorted.Count / 100);
                double worst = sorted.Take(take).Average();
                onePercentLow = worst > 0 ? 1000.0 / worst : null;
                avgFrameTime = _recentFrameTimes.Average();
            }

            return new FpsStats
            {
                Pid = pid,
                Current = history[^1],
                Average = history.Average(),
                Minimum = history.Min(),
                Maximum = history.Max(),
                OnePercentLow = onePercentLow,
                AverageFrameTimeMs = avgFrameTime,
                SecondsMeasured = history.Count,
                History = history,
            };
        }
    }
}
