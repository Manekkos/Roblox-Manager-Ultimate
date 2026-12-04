namespace RobloxManager.Core.Gpu;

/// <summary>Extra per-adapter data from a vendor library (temperature, power…).</summary>
public sealed record VendorGpuReading
{
    public required string Name { get; init; }
    public double? TemperatureC { get; init; }
    public double? PowerWatts { get; init; }
    public double? UtilizationPercent { get; init; }
    public long? MemoryUsedBytes { get; init; }
    public long? MemoryTotalBytes { get; init; }
}

/// <summary>
/// Optional vendor adapter. Implementations load the vendor's own runtime library if present
/// (NVIDIA NVML ships with the driver; an AMD ADLX adapter can be added the same way) and must
/// return an empty list — never invented values — when the library or the GPU is not available.
/// </summary>
public interface IGpuVendorProvider : IDisposable
{
    string Name { get; }

    bool IsAvailable { get; }

    IReadOnlyList<VendorGpuReading> Read();
}
