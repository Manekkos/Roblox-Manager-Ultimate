using RobloxManager.Core.Processes;

namespace RobloxManager.Tests;

/// <summary>Choosing the monitor where the Roblox windows open.</summary>
public sealed class MonitorTests
{
    private static readonly ScreenRect Uhd = new(0, 0, 3840, 2160);
    private static readonly ScreenRect FullHd = new(3840, 0, 1920, 1040);

    [Fact]
    public void Relocate_KeepsSizeAndRelativePosition()
    {
        // Centered stays centered, corners stay in their corner.
        Assert.Equal(new ScreenRect(3840 + 560, 220, 800, 600), RobloxWindowTools.Relocate(new ScreenRect(1520, 780, 800, 600), Uhd, FullHd));
        Assert.Equal(new ScreenRect(3840, 0, 800, 600), RobloxWindowTools.Relocate(new ScreenRect(0, 0, 800, 600), Uhd, FullHd));
        Assert.Equal(new ScreenRect(3840 + 1120, 440, 800, 600), RobloxWindowTools.Relocate(new ScreenRect(3040, 1560, 800, 600), Uhd, FullHd));
    }

    [Theory]
    [InlineData(0, 0, 3000, 2000)] // bigger than the new monitor
    [InlineData(-400, -50, 800, 600)] // partly off-screen
    [InlineData(3700, 2100, 800, 600)]
    [InlineData(0, 0, 3840, 2160)] // fills the old one
    public void Relocate_AlwaysFitsInsideTheNewMonitor(int x, int y, int width, int height)
    {
        var r = RobloxWindowTools.Relocate(new ScreenRect(x, y, width, height), Uhd, FullHd);
        Assert.True(r.X >= FullHd.X && r.Y >= FullHd.Y && r.X + r.Width <= FullHd.X + FullHd.Width && r.Y + r.Height <= FullHd.Y + FullHd.Height, r.ToString());
    }

    [Fact]
    public void Relocate_WorksWithMonitorsToTheLeft_NegativeCoordinates()
    {
        var left = new ScreenRect(-1920, 100, 1920, 1080);
        Assert.Equal(new ScreenRect(-1920 + 560, 100 + 240, 800, 600), RobloxWindowTools.Relocate(new ScreenRect(1520, 780, 800, 600), Uhd, left));
    }

    [Fact]
    public void Find_EmptyOrUnpluggedMonitor_MeansAutomatic()
    {
        var monitors = new[] { new ScreenMonitor("path-a", 1, "A", Uhd, Uhd, true, 60), new ScreenMonitor("path-b", 2, "B", FullHd, FullHd, false, 144) };
        Assert.Null(ScreenMonitors.Find(monitors, ""));
        Assert.Null(ScreenMonitors.Find(monitors, null));
        Assert.Null(ScreenMonitors.Find(monitors, "path-c"));
        Assert.Equal(2, ScreenMonitors.Find(monitors, "PATH-B")!.Number);
    }

    [Theory]
    [InlineData(@"\\.\DISPLAY1", 1)]
    [InlineData(@"\\.\DISPLAY12", 12)]
    [InlineData("WinDisc", int.MaxValue)]
    public void DeviceNumber_ReadsTheTrailingDigits(string device, int expected) => Assert.Equal(expected, ScreenMonitors.DeviceNumber(device));

    [Fact]
    public void All_ListsTheConnectedMonitorsOfThisPc()
    {
        var monitors = ScreenMonitors.All();
        Assert.Equal(Enumerable.Range(1, monitors.Count), monitors.Select(m => m.Number));
        Assert.Equal(monitors.Count, monitors.Select(m => m.Id).Distinct().Count());
        Assert.All(monitors, m => Assert.True(m.Bounds.Width > 0 && m.Bounds.Height > 0 && m.WorkArea.Height <= m.Bounds.Height));
        if (monitors.Count > 0)
        {
            Assert.Single(monitors, m => m.IsPrimary);
        }
    }
}
