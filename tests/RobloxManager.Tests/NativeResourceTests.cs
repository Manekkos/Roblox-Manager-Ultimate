using System.Diagnostics;
using RobloxManager.Core.Gpu;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;
using RobloxManager.Tests.Support;

namespace RobloxManager.Tests;

[Collection(ProcessCollection.Name)]
public sealed class NativeResourceTests
{
    private static int HandleCount()
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        return p.HandleCount;
    }

    [Fact]
    public void JobObject_Dispose_ClosesHandle()
    {
        var job = JobObject.Create();
        Assert.False(job.IsClosed);
        job.Dispose();
        Assert.True(job.IsClosed);
        job.Dispose(); // idempotent
    }

    [Fact]
    public void JobObjects_CreateDispose_DoesNotLeakHandles()
    {
        for (int i = 0; i < 50; i++)
        {
            JobObject.Create().Dispose(); // warm-up
        }

        int before = HandleCount();
        for (int i = 0; i < 2000; i++)
        {
            using var job = JobObject.Create();
            job.SetCpuRate(50);
            job.Query();
        }

        Assert.InRange(HandleCount() - before, -100, 50);
    }

    [Fact]
    public void Scanner_RepeatedScans_DoNotLeakHandles()
    {
        using var host = HostProcess.Start();
        using var scanner = new ProcessScanner(new[] { HostProcess.ExecutableName });
        for (int i = 0; i < 20; i++)
        {
            scanner.Scan();
        }

        int before = HandleCount();
        for (int i = 0; i < 300; i++)
        {
            scanner.Scan();
        }

        Assert.InRange(HandleCount() - before, -100, 30);
        Assert.Equal(1, scanner.TrackedCount);
    }

    [Fact]
    public void GpuMonitor_RepeatedSamples_DoNotLeakHandles()
    {
        using var gpu = new GpuMonitor();
        for (int i = 0; i < 5; i++)
        {
            gpu.Sample();
        }

        int before = HandleCount();
        for (int i = 0; i < 100; i++)
        {
            gpu.Sample();
        }

        Assert.InRange(HandleCount() - before, -200, 60);
    }

    [Fact]
    public void Limiter_ForgetAndDispose_ReleaseJobHandles()
    {
        using var host = HostProcess.Start();
        var limiter = new ResourceLimiter();
        Assert.True(limiter.Apply(host.Identity, new ResourceLimitRequest { CpuRatePercent = 40 }).Success);
        Assert.True(limiter.HasJob(host.Identity));

        limiter.Forget(host.Identity);
        Assert.False(limiter.HasJob(host.Identity));

        Assert.True(limiter.Apply(host.Identity, new ResourceLimitRequest { CpuRatePercent = 40 }).Success); // nested job
        limiter.Dispose();
        Assert.Throws<ObjectDisposedException>(() => limiter.Apply(host.Identity, new ResourceLimitRequest()));
        Assert.False(host.Process.HasExited); // closing job handles never kills the process
    }
}
