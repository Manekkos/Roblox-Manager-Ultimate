using System.Diagnostics;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;
using RobloxManager.Tests.Support;

namespace RobloxManager.Tests;

/// <summary>Real Job Object limits applied to (and only to) our own TestHost helper process.</summary>
[Collection(ProcessCollection.Name)]
public sealed class ResourceLimitTests
{
    private const long Mb = 1024 * 1024;

    private static long PrivateBytesOf(HostProcess host)
    {
        host.Process.Refresh();
        return host.Process.PrivateMemorySize64;
    }

    [Fact]
    public void HardMemoryLimit_BlocksCommitsAboveLimit_AndCanBeRemoved()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        long limit = PrivateBytesOf(host) + 150 * Mb;

        var result = limiter.Apply(host.Identity, new ResourceLimitRequest { ProcessMemoryLimitBytes = limit }, PrivateBytesOf(host));
        Assert.True(result.Success, result.Summary);

        var state = limiter.GetState(host.Identity);
        Assert.NotNull(state);
        Assert.Equal(limit, state!.ProcessMemoryLimitBytes);
        Assert.True(state.VerifiedWithWindows);

        string reply = host.Send("alloc 400");
        Assert.StartsWith("FAIL", reply);
        int reached = int.Parse(reply.Split(' ')[1]);
        Assert.InRange(reached, 0, 150);
        Assert.False(host.Process.HasExited, "La app no debe cerrar el proceso: solo fallan sus asignaciones.");
        Assert.Equal("OK", host.Send("free"));

        var removed = limiter.Remove(host.Identity);
        Assert.True(removed.Success, removed.Summary);
        Assert.Null(limiter.GetState(host.Identity));
        Assert.Equal("OK 400", host.Send("alloc 400"));
    }

    [Fact]
    public void LimitCanBeModified_InPlace()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        long baseline = PrivateBytesOf(host);

        Assert.True(limiter.Apply(host.Identity, new ResourceLimitRequest { ProcessMemoryLimitBytes = baseline + 64 * Mb }).Success);
        Assert.StartsWith("FAIL", host.Send("alloc 200"));
        host.Send("free");

        Assert.True(limiter.Apply(host.Identity, new ResourceLimitRequest { ProcessMemoryLimitBytes = baseline + 400 * Mb }).Success);
        Assert.Equal("OK 200", host.Send("alloc 200"));
        Assert.Equal(baseline + 400 * Mb, limiter.GetState(host.Identity)!.ProcessMemoryLimitBytes);
    }

    [Fact]
    public void JobMemoryLimit_IsAppliedAndReadBack()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        long jobLimit = PrivateBytesOf(host) + 100 * Mb;

        var result = limiter.Apply(host.Identity, new ResourceLimitRequest { JobMemoryLimitBytes = jobLimit });
        Assert.True(result.Success, result.Summary);
        Assert.Equal(jobLimit, limiter.GetState(host.Identity)!.JobMemoryLimitBytes);
        Assert.StartsWith("FAIL", host.Send("alloc 300"));
    }

    [Fact]
    public void LimitBelowCurrentUsage_RequiresConfirmation()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        host.Send("alloc 120");
        long used = PrivateBytesOf(host);

        var request = new ResourceLimitRequest { ProcessMemoryLimitBytes = used - 64 * Mb };
        var result = limiter.Apply(host.Identity, request, used);
        Assert.NotNull(result.ConfirmationRequired);
        Assert.False(result.Success);
        Assert.Null(limiter.GetState(host.Identity)); // nothing applied yet

        var confirmed = limiter.Apply(host.Identity, request with { AllowBelowCurrentUsage = true }, used);
        Assert.True(confirmed.Success, confirmed.Summary);
        Assert.StartsWith("FAIL", host.Send("alloc 16"));
        Assert.False(host.Process.HasExited);
    }

    [Fact]
    public void WarnOnlyMode_DoesNotEnforceAnything()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        long warn = PrivateBytesOf(host) + 32 * Mb;

        var result = limiter.Apply(host.Identity, new ResourceLimitRequest { ProcessMemoryLimitBytes = warn, MemoryMode = MemoryLimitMode.WarnOnly });
        Assert.True(result.Success, result.Summary);
        var state = limiter.GetState(host.Identity)!;
        Assert.Null(state.ProcessMemoryLimitBytes);
        Assert.Equal(warn, state.WarnMemoryBytes);
        Assert.Equal("OK 200", host.Send("alloc 200"));
        Assert.False(limiter.HasJob(host.Identity));
    }

    [Fact]
    public void WorkingSetLimit_IsReportedAsNonStrict()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();

        // RobloxMultiHub-style cap: RAM in use is held under the cap, the process keeps running and can still allocate.
        var result = limiter.Apply(host.Identity, new ResourceLimitRequest { WorkingSetMaxBytes = 150 * Mb });
        Assert.True(result.Success, result.Summary); // works WITHOUT administrator rights
        Assert.Equal(150 * Mb, limiter.GetState(host.Identity)!.WorkingSetMaxBytes);

        Assert.Equal("OK 400", host.Send("alloc 400")); // nothing fails: pages beyond the cap go to standby/pagefile
        host.Process.Refresh();
        Assert.True(host.Process.WorkingSet64 <= 150 * Mb + 16 * Mb, $"Working Set {host.Process.WorkingSet64 / Mb} MB supera el tope");
        Assert.True(host.Process.PrivateMemorySize64 > 400 * Mb); // committed memory is untouched
        Assert.False(host.Process.HasExited);

        Assert.True(limiter.Remove(host.Identity).Success);
        Assert.Null(limiter.GetState(host.Identity));
        host.Send("free");
        Assert.Equal("OK 320", host.Send("alloc 320"));
        host.Process.Refresh();
        Assert.True(host.Process.WorkingSet64 > 200 * Mb, "Tras quitar el tope la RAM en uso debe poder crecer");
    }

    [Fact]
    public void BackgroundLightMode_SwitchesPriorityWithFocus()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        Assert.True(limiter.Apply(host.Identity, new ResourceLimitRequest { BackgroundLightMode = true }).Success);

        limiter.TickBackgroundMode(foregroundPid: 0); // another window has the focus
        Assert.Equal("OK Idle", host.Send("priority"));

        limiter.TickBackgroundMode(foregroundPid: host.Pid); // the instance gets the focus
        Assert.Equal("OK Normal", host.Send("priority"));

        limiter.TickBackgroundMode(foregroundPid: 0);
        Assert.True(limiter.Remove(host.Identity).Success);
        Assert.Equal("OK Normal", host.Send("priority")); // removing restores normal priority
    }

    [Fact]
    public async Task Optimizer_FindsMinimalRamThatHolds_AndRestoresSettings()
    {
        using var host = HostProcess.Start();
        Assert.Equal("OK", host.Send("hot 300")); // a "game" that actively uses ~300 MB

        var progress = new List<string>();
        var result = await new MemoryOptimizer().RunAsync(host.Identity, new Progress<OptimizerProgress>(p => progress.Add(p.Message)), CancellationToken.None);

        Assert.True(result.Success, result.Message + " | " + string.Join(" | ", result.Log));
        Assert.InRange(result.ActiveSetMb, 280, 450);
        Assert.InRange(result.RecommendedRamMb, 300, 800);
        Assert.InRange(result.RecommendedCpuPercent, 2, 100);
        Assert.True(result.InstancesThatFit >= 1);
        Assert.False(host.Process.HasExited);

        // the probe must leave the instance as it found it: no hard cap and no tiny soft maximum
        // (re-applying Windows' ~1.4 MB default maximum collapsed a real Roblox client to 5 MB)
        host.Process.Refresh();
        Assert.True((long)host.Process.MaxWorkingSet >= 1024L * 1024 * 1024, $"Máximo del Working Set tras la prueba: {(long)host.Process.MaxWorkingSet / 1024} KB");
        await Task.Delay(1500);
        host.Process.Refresh();
        Assert.True(host.Process.WorkingSet64 > 250 * Mb);

        var profile = result.ToProfile("Óptimo");
        Assert.Equal(result.RecommendedRamMb, profile.WorkingSetMaxMb);
        Assert.True(profile.BackgroundLightMode);
        Assert.Null(profile.MemoryLimitMb); // never a strict commit limit
    }

    [Fact]
    public void CpuHardCap_RestrictsCpuTime_AndCanBeRemoved()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        int logical = ProcessHelpers.LogicalProcessorCount;
        int threads = Math.Min(logical, 8);
        const double capPercent = 5;

        var result = limiter.Apply(host.Identity, new ResourceLimitRequest { CpuRatePercent = capPercent });
        Assert.True(result.Success, result.Summary);
        Assert.Equal(capPercent, limiter.GetState(host.Identity)!.CpuRatePercent);

        var limited = Burn(host, threads, 3000);
        double limitedShare = limited.CpuMs / (limited.WallMs * logical) * 100;
        Assert.True(limitedShare <= capPercent * 1.6 + 0.5, $"Uso con límite {limitedShare:0.00} % (cap {capPercent} %)");

        Assert.True(limiter.Remove(host.Identity).Success);
        var free = Burn(host, threads, 2000);
        double freeShare = free.CpuMs / (free.WallMs * logical) * 100;
        Assert.True(freeShare > limitedShare * 2, $"Sin límite {freeShare:0.00} % vs con límite {limitedShare:0.00} %");
    }

    private static (double CpuMs, double WallMs) Burn(HostProcess host, int threads, int ms)
    {
        var parts = host.Send($"burn {threads} {ms}", 120).Split(' ');
        return (double.Parse(parts[1]), double.Parse(parts[2]));
    }

    [Fact]
    public void Affinity_IsAppliedAndOriginalRestored()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        ulong original = ulong.Parse(host.Send("affinity").Split(' ')[1]);

        var result = limiter.Apply(host.Identity, new ResourceLimitRequest { AffinityMask = 0b1 });
        Assert.True(result.Success, result.Summary);
        Assert.Equal("OK 1", host.Send("affinity"));
        Assert.Null(limiter.GetState(host.Identity)!.CpuRatePercent); // affinity is not a CPU % limit

        Assert.True(limiter.Remove(host.Identity).Success);
        Assert.Equal($"OK {original}", host.Send("affinity"));
    }

    [Fact]
    public void CombinedLimits_AllVerified()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        var request = new ResourceLimitRequest
        {
            ProcessMemoryLimitBytes = PrivateBytesOf(host) + 256 * Mb,
            CpuRatePercent = 30,
            AffinityMask = ProcessHelpers.SystemAffinityMask & 0b11,
        };

        var result = limiter.Apply(host.Identity, request, PrivateBytesOf(host));
        Assert.True(result.Success, result.Summary);
        Assert.Equal(4, result.Operations.Count); // Job + memory + CPU + affinity
    }
}
