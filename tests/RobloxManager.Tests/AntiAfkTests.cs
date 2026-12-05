using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;

namespace RobloxManager.Tests;

public sealed class AntiAfkTests
{
    private sealed record Win(string Name, long? AccountId, int StartMinute, bool HasWindow = true);

    [Fact]
    public void Windows_FollowTheAccountsPageOrder_ThenThoseWithoutAccount()
    {
        // Accounts page order: 30, 10, 20.
        var accountOrder = new long[] { 30, 10, 20 };
        var windows = new[]
        {
            new Win("sin cuenta (nueva)", null, 9),
            new Win("cuenta 20", 20, 1),
            new Win("cuenta 10 (segunda)", 10, 5),
            new Win("cuenta borrada", 99, 0),
            new Win("cuenta 30", 30, 7),
            new Win("cuenta 10 (primera)", 10, 2),
            new Win("sin ventana", 30, 0, HasWindow: false),
            new Win("sin cuenta (vieja)", null, 3),
        };

        var order = AntiAfkPlanner.Order(accountOrder, windows, w => w.AccountId,
            w => new DateTime(2026, 12, 5, 12, w.StartMinute, 0), w => w.HasWindow);

        Assert.Equal(new[]
        {
            "cuenta 30", "cuenta 10 (primera)", "cuenta 10 (segunda)", "cuenta 20",
            "cuenta borrada", "sin cuenta (vieja)", "sin cuenta (nueva)",
        }, order.Select(w => w.Name));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 3)]
    [InlineData(50, 10)]
    public void LeftClicks_AreBetweenOneAndTen(int clicks, int expected) =>
        Assert.Equal(expected, AntiAfkInput.ClampClicks(clicks));

    [Theory]
    [InlineData(5, 30)]
    [InlineData(120, 120)]
    [InlineData(5000, 1080)] // never longer than Roblox's 20-minute idle kick
    public void Interval_IsKeptBelowRobloxIdleKick(int seconds, int expected) =>
        Assert.Equal(expected, AntiAfkPlanner.ClampInterval(seconds));

    [Fact]
    public void Defaults_AreOffEveryTwoMinutesWithRightClick()
    {
        var s = new AppSettings();
        Assert.False(s.AntiAfkEnabled);
        Assert.Equal(120, s.AntiAfkIntervalSeconds);
        Assert.Equal(AntiAfkAction.RightClick, s.AntiAfkAction);
        Assert.Equal(3, s.AntiAfkClickCount);
    }
}
