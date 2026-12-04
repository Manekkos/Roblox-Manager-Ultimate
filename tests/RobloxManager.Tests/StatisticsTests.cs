using System.Diagnostics;
using RobloxManager.Core.Fps;
using RobloxManager.Core.Gpu;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;
using RobloxManager.Core.Monitoring;
using RobloxManager.Core.Processes;
using RobloxManager.Core.Security;
using RobloxManager.Tests.Support;

namespace RobloxManager.Tests;

[Collection(ProcessCollection.Name)]
public sealed class StatisticsTests
{
    [Fact]
    public void SystemInfo_ReturnsPlausibleValues()
    {
        var info = new SystemInfo();
        var first = info.Sample();
        Assert.True(first.TotalPhysicalBytes > 512L * 1024 * 1024);
        Assert.InRange(first.AvailablePhysicalBytes, 1, first.TotalPhysicalBytes);
        Assert.Equal(Environment.ProcessorCount, first.LogicalProcessorCount);
        Assert.Null(first.SystemCpuPercent);

        Thread.Sleep(250);
        Assert.InRange(info.Sample().SystemCpuPercent!.Value, 0, 100);
    }

    [Fact]
    public void GpuMonitor_ReturnsDataOrExplicitReason_NeverThrows()
    {
        using var gpu = new GpuMonitor();
        var snapshot = gpu.Sample();
        if (snapshot.IsAvailable)
        {
            Assert.All(snapshot.Adapters, a => Assert.InRange(a.UtilizationPercent ?? 0, 0, 100));
            Assert.InRange(snapshot.TotalUtilizationPercent ?? 0, 0, 100);
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(snapshot.UnavailableReason));
        }
    }

    [Fact]
    public void GpuMonitor_ComposesPerProcessUsage_LikeTaskManager()
    {
        using var gpu = new GpuMonitor();
        const string luid = "luid_0x00000000_0x0000ABCD";
        var engines = new Dictionary<string, double>
        {
            [$"pid_100_{luid}_phys_0_eng_0_engtype_3D"] = 30,
            [$"pid_100_{luid}_phys_0_eng_1_engtype_Copy"] = 5,
            [$"pid_200_{luid}_phys_0_eng_0_engtype_3D"] = 20,
        };
        var procDedicated = new Dictionary<string, double> { [$"pid_100_{luid}_phys_0"] = 512 * 1024 * 1024 };
        var procShared = new Dictionary<string, double> { [$"pid_100_{luid}_phys_0"] = 64 * 1024 * 1024 };
        var adapterDedicated = new Dictionary<string, double> { [$"{luid}_phys_0"] = 2048d * 1024 * 1024 };

        var snapshot = gpu.Compose(engines, procDedicated, procShared, adapterDedicated, new Dictionary<string, double>());

        var p100 = snapshot.Processes[100];
        Assert.Equal(30, p100.UtilizationPercent);
        Assert.Equal("3D", p100.EngineType);
        Assert.Equal(512L * 1024 * 1024, p100.DedicatedBytes);
        Assert.Equal(64L * 1024 * 1024, p100.SharedBytes);
        Assert.Null(snapshot.Processes[200].DedicatedBytes); // unknown stays unknown (N/D), never 0 invented
        Assert.Equal(50, snapshot.TotalUtilizationPercent); // engine 0 summed across processes
        Assert.Equal(2048L * 1024 * 1024, snapshot.Adapters.Single().DedicatedUsedBytes);
    }

    [Fact]
    public void FrameTracker_ComputesFpsStatistics()
    {
        var tracker = new FpsMonitor.FrameTracker();
        for (int s = 0; s < 5; s++)
        {
            int fps = s == 2 ? 30 : 60;
            for (int f = 0; f < fps; f++)
            {
                tracker.AddPresent(s * 1000 + f * (1000.0 / fps));
            }
        }

        tracker.FinalizeUpTo(4);
        var stats = tracker.ToStats(1)!;
        Assert.Equal(5, stats.SecondsMeasured);
        Assert.Equal(60, stats.Current);
        Assert.Equal(30, stats.Minimum);
        Assert.Equal(60, stats.Maximum);
        Assert.Equal(54, stats.Average);
        Assert.InRange(stats.AverageFrameTimeMs!.Value, 16, 19);
        Assert.InRange(stats.OnePercentLow!.Value, 29, 31);
    }

    [Fact]
    public void FpsMonitor_ReportsStatusHonestly()
    {
        using var fps = new FpsMonitor();
        Assert.Null(fps.GetStats(Environment.ProcessId)); // never invents values
        bool started = fps.Start();
        if (!ElevationHelper.IsElevated)
        {
            Assert.False(started);
            Assert.Equal(FpsMonitorState.RequiresElevation, fps.Status.State);
        }

        fps.Stop();
        Assert.Equal(FpsMonitorState.Disabled, fps.Status.State);
    }

    [Fact]
    public void MonitoringService_SnapshotIncludesInstanceAndAppliedLimits()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        using var gpu = new GpuMonitor();
        using var fps = new FpsMonitor();
        using var monitor = new MonitoringService(limiter, gpu, fps, new[] { HostProcess.ExecutableName });

        var first = monitor.SampleOnce();
        var metrics = Assert.Single(first.Instances, i => i.Process.Identity == host.Identity);
        Assert.Null(metrics.Limits);
        Assert.Contains(host.Identity, first.Added);

        Assert.True(limiter.Apply(host.Identity, new ResourceLimitRequest { CpuRatePercent = 50 }).Success);
        var second = monitor.SampleOnce();
        Assert.Equal(50, second.Instances.Single(i => i.Process.Identity == host.Identity).Limits!.CpuRatePercent);
        Assert.True(second.TotalPrivateBytes > 0);

        host.Kill();
        var third = monitor.SampleOnce();
        Assert.Contains(host.Identity, third.Exited);
        Assert.False(limiter.HasJob(host.Identity)); // job handle released when the instance exits
    }

    [Fact]
    public async Task MonitoringService_BackgroundLoop_RaisesSnapshots()
    {
        using var limiter = new ResourceLimiter();
        using var gpu = new GpuMonitor();
        using var fps = new FpsMonitor();
        using var monitor = new MonitoringService(limiter, gpu, fps, new[] { HostProcess.ExecutableName }) { IntervalMs = 250 };
        int count = 0;
        monitor.SnapshotReady += (_, _) => Interlocked.Increment(ref count);

        monitor.Start();
        await Task.Delay(1500);
        await monitor.StopAsync();

        Assert.InRange(count, 2, 10);
    }
}
