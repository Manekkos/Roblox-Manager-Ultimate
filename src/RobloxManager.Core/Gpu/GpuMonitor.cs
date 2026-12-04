using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RobloxManager.Core.Models;
using RobloxManager.Core.Native;

namespace RobloxManager.Core.Gpu;

/// <summary>
/// GPU and VRAM monitoring from the Windows GPU performance counters (WDDM 2.x, Windows 10 1709+):
///   \GPU Engine(*)\Utilization Percentage      → per process / per engine utilisation
///   \GPU Process Memory(*)\Dedicated|Shared Usage → per process VRAM
///   \GPU Adapter Memory(*)\Dedicated|Shared Usage → per adapter VRAM
/// DXGI supplies adapter names and total dedicated memory; optional vendor providers add extras.
/// Monitoring only: this class never applies (or pretends to apply) GPU limits.
/// </summary>
public sealed partial class GpuMonitor : IDisposable
{
    private static readonly TimeSpan QueryRebuildInterval = TimeSpan.FromSeconds(30);

    private readonly ILogger _logger;
    private readonly List<IGpuVendorProvider> _vendors;
    private readonly Dictionary<string, DxgiNative.DxgiAdapter> _adapters = new(StringComparer.OrdinalIgnoreCase);
    private SafePdhQueryHandle? _query;
    private IntPtr _engineCounter, _procDedicated, _procShared, _adapterDedicated, _adapterShared;
    private readonly Stopwatch _queryAge = new();
    private bool _primed;
    private string? _unavailableReason;
    private bool _disposed;

    public GpuMonitor(ILogger? logger = null, IEnumerable<IGpuVendorProvider>? vendors = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _vendors = vendors?.ToList() ?? new List<IGpuVendorProvider>();
        try
        {
            foreach (var adapter in DxgiNative.EnumerateHardwareAdapters())
            {
                _adapters[adapter.LuidKey] = adapter;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException)
        {
            _logger.LogWarning(ex, "No se pudieron enumerar adaptadores DXGI");
        }
    }

    public IReadOnlyCollection<string> AdapterNames => _adapters.Values.Select(a => a.Description).ToList();

    public bool VendorAdaptersEnabled { get; set; } = true;

    public GpuSnapshot Sample()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_query is null || _queryAge.Elapsed > QueryRebuildInterval)
        {
            if (!BuildQuery())
            {
                return GpuSnapshot.Unavailable(_unavailableReason ?? L.T("Contadores de GPU no disponibles."));
            }
        }

        if (PdhNative.PdhCollectQueryData(_query!) != 0)
        {
            return GpuSnapshot.Unavailable(L.T("No se pudieron leer los contadores de GPU."));
        }

        if (!_primed)
        {
            // Rate counters need two samples; take the second one immediately after a short wait.
            _primed = true;
            Thread.Sleep(100);
            PdhNative.PdhCollectQueryData(_query!);
        }

        var engines = PdhNative.ReadCounterArray(_engineCounter, asLarge: false);
        var procDedicated = _procDedicated != IntPtr.Zero ? PdhNative.ReadCounterArray(_procDedicated, true) : new();
        var procShared = _procShared != IntPtr.Zero ? PdhNative.ReadCounterArray(_procShared, true) : new();
        var adapterDedicated = _adapterDedicated != IntPtr.Zero ? PdhNative.ReadCounterArray(_adapterDedicated, true) : new();
        var adapterShared = _adapterShared != IntPtr.Zero ? PdhNative.ReadCounterArray(_adapterShared, true) : new();

        return Compose(engines, procDedicated, procShared, adapterDedicated, adapterShared);
    }

    internal GpuSnapshot Compose(
        Dictionary<string, double> engines,
        Dictionary<string, double> procDedicated,
        Dictionary<string, double> procShared,
        Dictionary<string, double> adapterDedicated,
        Dictionary<string, double> adapterShared)
    {
        // engine key (luid|phys|eng) → total utilisation of that engine across processes
        var engineTotals = new Dictionary<string, double>();
        var engineAdapter = new Dictionary<string, string>();
        // pid → engine key → utilisation; pid → engtype → utilisation
        var perPidEngine = new Dictionary<int, Dictionary<string, (double Value, string Type)>>();

        foreach (var (name, value) in engines)
        {
            var m = EngineRegex().Match(name);
            if (!m.Success)
            {
                continue;
            }

            int pid = int.Parse(m.Groups["pid"].Value);
            string luid = m.Groups["luid"].Value;
            string key = $"{luid}|{m.Groups["phys"].Value}|{m.Groups["eng"].Value}";
            string type = string.IsNullOrWhiteSpace(m.Groups["type"].Value) ? L.T("Otro") : m.Groups["type"].Value;

            engineTotals[key] = engineTotals.GetValueOrDefault(key) + value;
            engineAdapter[key] = luid;

            if (!perPidEngine.TryGetValue(pid, out var map))
            {
                perPidEngine[pid] = map = new Dictionary<string, (double, string)>();
            }

            var current = map.GetValueOrDefault(key);
            map[key] = (current.Value + value, type);
        }

        var processes = new Dictionary<int, GpuProcessUsage>();
        foreach (var (pid, map) in perPidEngine)
        {
            var busiest = map.Values.OrderByDescending(v => v.Value).First();
            var byType = map.Values.GroupBy(v => v.Type)
                .ToDictionary(g => g.Key, g => Math.Min(100, g.Max(v => v.Value)));
            processes[pid] = new GpuProcessUsage
            {
                Pid = pid,
                UtilizationPercent = Math.Min(100, busiest.Value),
                EngineType = busiest.Value > 0 ? busiest.Type : null,
                EngineTypeUtilization = byType,
            };
        }

        foreach (var (name, value) in procDedicated.Concat(procShared.Select(kv => new KeyValuePair<string, double>("S|" + kv.Key, kv.Value))))
        {
            bool shared = name.StartsWith("S|", StringComparison.Ordinal);
            var m = ProcessMemoryRegex().Match(shared ? name[2..] : name);
            if (!m.Success)
            {
                continue;
            }

            int pid = int.Parse(m.Groups["pid"].Value);
            var usage = processes.GetValueOrDefault(pid) ?? new GpuProcessUsage { Pid = pid };
            processes[pid] = shared
                ? usage with { SharedBytes = (usage.SharedBytes ?? 0) + (long)value }
                : usage with { DedicatedBytes = (usage.DedicatedBytes ?? 0) + (long)value };
        }

        var vendorReadings = VendorAdaptersEnabled
            ? _vendors.Where(v => v.IsAvailable).SelectMany(v => v.Read().Select(r => (Provider: v.Name, Reading: r))).ToList()
            : new List<(string Provider, VendorGpuReading Reading)>();

        var luids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in adapterDedicated.Keys.Concat(adapterShared.Keys))
        {
            var m = AdapterMemoryRegex().Match(key);
            if (m.Success)
            {
                luids.Add(m.Groups["luid"].Value);
            }
        }

        foreach (var luid in engineAdapter.Values)
        {
            luids.Add(luid);
        }

        var adapters = new List<GpuAdapterSnapshot>();
        foreach (var luid in luids)
        {
            _adapters.TryGetValue(luid, out var dxgi);
            if (dxgi is null && !engineAdapter.ContainsValue(luid))
            {
                continue; // memory-only entry for a software/indirect adapter
            }

            double? util = engineTotals.Where(kv => string.Equals(engineAdapter[kv.Key], luid, StringComparison.OrdinalIgnoreCase))
                .Select(kv => (double?)kv.Value).DefaultIfEmpty(null).Max();

            long? dedicatedUsed = SumByLuid(adapterDedicated, luid);
            long? sharedUsed = SumByLuid(adapterShared, luid);
            string name = dxgi?.Description ?? $"GPU {luid}";
            var vendor = vendorReadings.FirstOrDefault(v => NamesMatch(v.Reading.Name, name));

            adapters.Add(new GpuAdapterSnapshot
            {
                LuidKey = luid,
                Name = name,
                DedicatedTotalBytes = dxgi is { DedicatedVideoMemory: > 0 } ? dxgi.DedicatedVideoMemory : vendor.Reading?.MemoryTotalBytes,
                DedicatedUsedBytes = dedicatedUsed,
                SharedUsedBytes = sharedUsed,
                UtilizationPercent = util is null ? null : Math.Min(100, util.Value),
                TemperatureC = vendor.Reading?.TemperatureC,
                PowerWatts = vendor.Reading?.PowerWatts,
                VendorSource = vendor.Reading is null ? null : vendor.Provider,
            });
        }

        adapters = adapters.OrderByDescending(a => a.DedicatedTotalBytes ?? 0).ToList();
        double? total = engineTotals.Count > 0 ? Math.Min(100, engineTotals.Values.Max()) : null;

        return new GpuSnapshot
        {
            IsAvailable = engines.Count > 0 || adapters.Count > 0,
            UnavailableReason = engines.Count > 0 || adapters.Count > 0 ? null : L.T("Sin datos de GPU (¿WDDM 2.x?)."),
            TotalUtilizationPercent = total,
            TotalDedicatedUsedBytes = adapters.Any(a => a.DedicatedUsedBytes.HasValue) ? adapters.Sum(a => a.DedicatedUsedBytes ?? 0) : null,
            TotalDedicatedBytes = adapters.Any(a => a.DedicatedTotalBytes.HasValue) ? adapters.Sum(a => a.DedicatedTotalBytes ?? 0) : null,
            Adapters = adapters,
            Processes = processes,
        };
    }

    private static long? SumByLuid(Dictionary<string, double> values, string luid)
    {
        long sum = 0;
        bool any = false;
        foreach (var (key, value) in values)
        {
            var m = AdapterMemoryRegex().Match(key);
            if (m.Success && string.Equals(m.Groups["luid"].Value, luid, StringComparison.OrdinalIgnoreCase))
            {
                sum += (long)value;
                any = true;
            }
        }

        return any ? sum : null;
    }

    private static bool NamesMatch(string vendorName, string dxgiName)
    {
        string a = vendorName.Replace("NVIDIA", "", StringComparison.OrdinalIgnoreCase).Trim();
        return dxgiName.Contains(a, StringComparison.OrdinalIgnoreCase) || vendorName.Contains(dxgiName, StringComparison.OrdinalIgnoreCase);
    }

    private bool BuildQuery()
    {
        _query?.Dispose();
        _query = null;
        _primed = false;
        _engineCounter = _procDedicated = _procShared = _adapterDedicated = _adapterShared = IntPtr.Zero;

        uint status = PdhNative.PdhOpenQueryW(null, IntPtr.Zero, out var query);
        if (status != 0)
        {
            query.Dispose();
            _unavailableReason = L.F("PdhOpenQuery falló (0x{0:X8}).", status);
            return false;
        }

        if (PdhNative.PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _engineCounter) != 0)
        {
            query.Dispose();
            _unavailableReason = L.T("Este sistema no expone los contadores \"GPU Engine\" (requiere Windows 10 1709+ y controlador WDDM 2.x).");
            return false;
        }

        // Memory counters are optional (older drivers may miss some).
        PdhNative.PdhAddEnglishCounterW(query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out _procDedicated);
        PdhNative.PdhAddEnglishCounterW(query, @"\GPU Process Memory(*)\Shared Usage", IntPtr.Zero, out _procShared);
        PdhNative.PdhAddEnglishCounterW(query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _adapterDedicated);
        PdhNative.PdhAddEnglishCounterW(query, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out _adapterShared);

        _query = query;
        _queryAge.Restart();
        _unavailableReason = null;
        return true;
    }

    [GeneratedRegex(@"pid_(?<pid>\d+)_luid_(?<luid>0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)_phys_(?<phys>\d+)_eng_(?<eng>\d+)_engtype_(?<type>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex EngineRegex();

    [GeneratedRegex(@"pid_(?<pid>\d+)_luid_(?<luid>0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)_phys_(?<phys>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ProcessMemoryRegex();

    [GeneratedRegex(@"luid_(?<luid>0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)_phys_(?<phys>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex AdapterMemoryRegex();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _query?.Dispose();
        foreach (var vendor in _vendors)
        {
            vendor.Dispose();
        }
    }
}
