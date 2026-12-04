using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using RobloxManager.Core.Models;
using RobloxManager.Core.Native;

namespace RobloxManager.Core.Processes;

public sealed record ScanResult(
    IReadOnlyList<ProcessSample> Samples,
    IReadOnlyList<ProcessIdentity> Added,
    IReadOnlyList<ProcessIdentity> Exited);

/// <summary>
/// Detects target processes (default RobloxPlayerBeta.exe) with a Toolhelp32 snapshot, keeps a
/// SYNCHRONIZE|QUERY_LIMITED handle per instance (so the PID cannot be silently recycled while tracked),
/// and samples memory/CPU/window state. Not thread-safe: call <see cref="Scan"/> from one thread.
/// </summary>
public sealed class ProcessScanner : IDisposable
{
    private const uint TrackAccess = NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.SYNCHRONIZE;

    private readonly ILogger _logger;
    private readonly Dictionary<int, TrackedProcess> _tracked = new();
    private readonly HashSet<int> _reportedOpenFailures = new();
    private HashSet<string> _targets = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _logicalProcessors = ProcessHelpers.LogicalProcessorCount;
    private bool _disposed;

    public ProcessScanner(IEnumerable<string> targetExecutableNames, ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        SetTargets(targetExecutableNames);
    }

    public IReadOnlyCollection<string> Targets => _targets;

    public int TrackedCount => _tracked.Count;

    public void SetTargets(IEnumerable<string> names) =>
        _targets = new HashSet<string>(
            names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
            StringComparer.OrdinalIgnoreCase);

    public ScanResult Scan()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var added = new List<ProcessIdentity>();
        var exited = new List<ProcessIdentity>();
        var entries = EnumerateTargetEntries();
        var seen = new HashSet<int>();

        foreach (var entry in entries)
        {
            seen.Add(entry.Pid);
            if (_tracked.TryGetValue(entry.Pid, out var existing))
            {
                if (!ProcessHelpers.HasExited(existing.Handle))
                {
                    existing.ThreadCount = entry.Threads;
                    continue;
                }

                // PID was recycled or process ended between scans.
                exited.Add(existing.Identity);
                existing.Dispose();
                _tracked.Remove(entry.Pid);
            }

            var tracked = TryTrack(entry);
            if (tracked is not null)
            {
                _tracked[entry.Pid] = tracked;
                added.Add(tracked.Identity);
                _logger.LogInformation("Instancia detectada: {Identity}", tracked.Identity);
            }
        }

        foreach (var pid in _tracked.Keys.ToList())
        {
            var tracked = _tracked[pid];
            if (!seen.Contains(pid) || ProcessHelpers.HasExited(tracked.Handle))
            {
                exited.Add(tracked.Identity);
                tracked.Dispose();
                _tracked.Remove(pid);
                _logger.LogInformation("Instancia cerrada: {Identity}", tracked.Identity);
            }
        }

        var windows = WindowEnumerator.FindMainWindows(_tracked.Keys.ToHashSet());
        var now = DateTime.UtcNow;
        var samples = new List<ProcessSample>(_tracked.Count);
        foreach (var tracked in _tracked.Values)
        {
            samples.Add(Sample(tracked, windows.GetValueOrDefault(tracked.Identity.Pid), now));
        }

        return new ScanResult(samples, added, exited);
    }

    private ProcessSample Sample(TrackedProcess tracked, WindowInfo? window, DateTime now)
    {
        long workingSet = 0, peakWorkingSet = 0, privateBytes = 0;
        if (NativeMethods.GetProcessMemoryInfo(tracked.Handle, out var counters, (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>()))
        {
            workingSet = (long)counters.WorkingSetSize;
            peakWorkingSet = (long)counters.PeakWorkingSetSize;
            privateBytes = (long)counters.PrivateUsage;
        }

        double? cpu = null;
        long timestamp = Stopwatch.GetTimestamp();
        if (ProcessHelpers.TryGetCpuTime(tracked.Handle, out long cpuTime))
        {
            if (tracked.LastCpuTime >= 0)
            {
                double elapsed100ns = (timestamp - tracked.LastTimestamp) * (10_000_000.0 / Stopwatch.Frequency);
                if (elapsed100ns > 0)
                {
                    cpu = Math.Clamp((cpuTime - tracked.LastCpuTime) / (elapsed100ns * _logicalProcessors) * 100.0, 0, 100);
                }
            }

            tracked.LastCpuTime = cpuTime;
            tracked.LastTimestamp = timestamp;
        }

        int handles = NativeMethods.GetProcessHandleCount(tracked.Handle, out uint hc) ? (int)hc : 0;
        bool? inJob = NativeMethods.IsProcessInJob(tracked.Handle, IntPtr.Zero, out bool inJobResult) ? inJobResult : null;

        var status = window is null
            ? (now - tracked.Identity.CreationTimeUtc > TimeSpan.FromMinutes(1) ? InstanceStatus.Background : InstanceStatus.Starting)
            : window.IsHung ? InstanceStatus.NotResponding : InstanceStatus.Running;

        return new ProcessSample
        {
            Identity = tracked.Identity,
            ProcessName = tracked.Name,
            ParentPid = tracked.ParentPid,
            ThreadCount = tracked.ThreadCount,
            HandleCount = handles,
            WorkingSetBytes = workingSet,
            PeakWorkingSetBytes = peakWorkingSet,
            PrivateBytes = privateBytes,
            CpuPercent = cpu,
            MainWindowHandle = window?.Handle ?? IntPtr.Zero,
            WindowTitle = window?.Title,
            Status = status,
            IsInJob = inJob,
            SampledAtUtc = now,
        };
    }

    private TrackedProcess? TryTrack(ToolhelpEntry entry)
    {
        SafeProcessHandle? handle = ProcessHelpers.TryOpen(entry.Pid, TrackAccess, out int error);
        if (handle is null)
        {
            if (_reportedOpenFailures.Add(entry.Pid))
            {
                _logger.LogWarning("No se pudo abrir {Name} (PID {Pid}): {Error}", entry.Name, entry.Pid, ProcessHelpers.DescribeWin32Error(error));
            }

            return null;
        }

        if (!ProcessHelpers.TryGetCreationTime(handle, out long creation) || ProcessHelpers.HasExited(handle))
        {
            handle.Dispose();
            return null;
        }

        string path = ProcessHelpers.TryGetImagePath(handle) ?? string.Empty;
        _reportedOpenFailures.Remove(entry.Pid);
        return new TrackedProcess(new ProcessIdentity(entry.Pid, creation, path), handle, entry.Name, entry.ParentPid)
        {
            ThreadCount = entry.Threads,
        };
    }

    private List<ToolhelpEntry> EnumerateTargetEntries()
    {
        var list = new List<ToolhelpEntry>();
        if (_targets.Count == 0)
        {
            return list;
        }

        using var snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
        if (snapshot.IsInvalid)
        {
            _logger.LogWarning("CreateToolhelp32Snapshot falló: {Error}", Marshal.GetLastWin32Error());
            return list;
        }

        var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
        if (!NativeMethods.Process32First(snapshot, ref entry))
        {
            return list;
        }

        do
        {
            if (entry.th32ProcessID != 0 && _targets.Contains(entry.szExeFile))
            {
                list.Add(new ToolhelpEntry((int)entry.th32ProcessID, (int)entry.th32ParentProcessID, (int)entry.cntThreads, entry.szExeFile));
            }
        }
        while (NativeMethods.Process32Next(snapshot, ref entry));

        return list;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var tracked in _tracked.Values)
        {
            tracked.Dispose();
        }

        _tracked.Clear();
    }

    private readonly record struct ToolhelpEntry(int Pid, int ParentPid, int Threads, string Name);

    private sealed class TrackedProcess : IDisposable
    {
        public TrackedProcess(ProcessIdentity identity, SafeProcessHandle handle, string name, int parentPid)
        {
            Identity = identity;
            Handle = handle;
            Name = name;
            ParentPid = parentPid;
        }

        public ProcessIdentity Identity { get; }
        public SafeProcessHandle Handle { get; }
        public string Name { get; }
        public int ParentPid { get; }
        public int ThreadCount { get; set; }
        public long LastCpuTime { get; set; } = -1;
        public long LastTimestamp { get; set; }

        public void Dispose() => Handle.Dispose();
    }
}
