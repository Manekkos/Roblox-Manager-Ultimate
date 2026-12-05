using RobloxManager.Core.Processes;
using RobloxManager.Tests.Support;

namespace RobloxManager.Tests;

/// <summary>
/// "Enable now" in Settings: when a running client holds the single-instance lock, the app finds the client, closes it
/// and then takes the lock. The TestHost stands in for Roblox (destructive steps never touch real third-party processes).
/// </summary>
[Collection(ProcessCollection.Name)]
public sealed class MultiInstanceActivationTests
{
    [Fact]
    public void ClosingTheClientThatHoldsTheLock_LetsTheGuardTakeIt()
    {
        string name = "RMU_Test_" + Guid.NewGuid().ToString("N");
        using var host = HostProcess.Start();
        Assert.Equal("OK", host.Send("mutex " + name));

        using var guard = new MultiInstanceGuard(mutexName: name);
        Assert.Equal(MultiInstanceState.BlockedByRunningRoblox, guard.Enable());

        var running = RobloxLauncher.FindRunning(new[] { HostProcess.ExecutableName });
        Assert.Contains(host.Identity, running);

        // Only managed executables can be closed: the same process is refused when it is not in the allowed list.
        Assert.False(RobloxLauncher.ForceTerminate(host.Identity, new[] { "RobloxPlayerBeta.exe" }).Success);
        Assert.True(RobloxLauncher.ForceTerminate(host.Identity, new[] { HostProcess.ExecutableName }).Success);
        Assert.True(host.Process.WaitForExit(5000));

        // The owner died without releasing it: Windows hands the lock over (abandoned) and the guard keeps it.
        Assert.Equal(MultiInstanceState.Active, guard.Enable());
        Assert.DoesNotContain(RobloxLauncher.FindRunning(new[] { HostProcess.ExecutableName }), id => id == host.Identity);
    }

    [Fact]
    public void FindRunning_IgnoresNamesThatAreNotRunning() =>
        Assert.Empty(RobloxLauncher.FindRunning(new[] { "RMU_NoSuchProcess_" + Guid.NewGuid().ToString("N") + ".exe" }));
}
