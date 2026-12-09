using System.Net;
using System.Text.Json;
using RobloxManager.Core.Discord;
using RobloxManager.Core.Processes;

namespace RobloxManager.Tests;

/// <summary>Disconnection alerts: when to warn (once per problem) and the Discord webhook message.</summary>
public sealed class DisconnectAlertTests
{
    private static readonly DateTime T0 = new(2026, 12, 9, 20, 0, 0, DateTimeKind.Utc);

    private static string Line(DateTime t, string text) => $"{t:yyyy-MM-ddTHH:mm:ss.fffZ},1.0,abcd,6 [FLog::Output] {text}";

    private static RobloxLogState InGame()
    {
        var log = new RobloxLogState("x");
        RobloxLogTracker.ParseLine(log, Line(T0, "! Joining game '5ee8b1e3-d8cb-4b29-9eac-f113d18f43a4' place 13764885284 at 1.2.3.4"));
        return log;
    }

    [Fact]
    public void RealDisconnect_WarnsOnceAfterTheGrace_TeleportDoesNot()
    {
        var watcher = new DisconnectWatcher();
        var log = InGame();
        Assert.Empty(watcher.Observe("k", 7, log, hasWindow: true, notResponding: false, T0.AddMinutes(1)));

        // Server teleport: same notice, joins again a second later → never an alert.
        RobloxLogTracker.ParseLine(log, Line(T0.AddMinutes(5), "Disconnection Notification. Reason: 285"));
        RobloxLogTracker.ParseLine(log, Line(T0.AddMinutes(5).AddSeconds(1), "! Joining game 'aaaaaaaa-d8cb-4b29-9eac-f113d18f43a4' place 13764885284 at 1.2.3.5"));
        Assert.Empty(watcher.Observe("k", 7, log, true, false, T0.AddMinutes(7)));

        // Real disconnection: nothing during the 45 s grace, then exactly one alert.
        var cut = T0.AddMinutes(10);
        RobloxLogTracker.ParseLine(log, Line(cut, "Client has been disconnected with reason: Lost connection to the game server, please reconnect (Error Code: 277)"));
        Assert.Empty(watcher.Observe("k", 7, log, true, false, cut.AddSeconds(20)));
        var alert = Assert.Single(watcher.Observe("k", 7, log, true, false, cut.AddSeconds(50)));
        Assert.Equal(DisconnectKind.Disconnected, alert.Kind);
        Assert.Equal(7, alert.AccountId);
        Assert.Equal(13764885284, alert.PlaceId);
        Assert.Contains("277", alert.Detail);
        Assert.Empty(watcher.Observe("k", 7, null, true, false, cut.AddMinutes(5))); // not repeated (log not re-read this tick)

        // Rejoined and dropped again later: a new alert.
        RobloxLogTracker.ParseLine(log, Line(cut.AddMinutes(6), "! Joining game 'bbbbbbbb-d8cb-4b29-9eac-f113d18f43a4' place 13764885284 at 1.2.3.6"));
        RobloxLogTracker.ParseLine(log, Line(cut.AddMinutes(20), "Disconnection Notification. Reason: 279"));
        Assert.Single(watcher.Observe("k", 7, log, true, false, cut.AddMinutes(21)));
    }

    [Fact]
    public void FrozenWindow_WarnsAfterTwoMinutes_OncePerFreeze()
    {
        var watcher = new DisconnectWatcher();
        var log = InGame();
        Assert.Empty(watcher.Observe("k", 1, log, true, notResponding: true, T0));
        Assert.Empty(watcher.Observe("k", 1, log, true, notResponding: true, T0.AddSeconds(100)));
        Assert.Equal(DisconnectKind.Frozen, Assert.Single(watcher.Observe("k", 1, log, true, true, T0.AddSeconds(125))).Kind);
        Assert.Empty(watcher.Observe("k", 1, log, true, true, T0.AddMinutes(10)));

        Assert.Empty(watcher.Observe("k", 1, log, true, false, T0.AddMinutes(11))); // responds again
        Assert.Empty(watcher.Observe("k", 1, log, true, true, T0.AddMinutes(12)));
        Assert.Single(watcher.Observe("k", 1, log, true, true, T0.AddMinutes(14).AddSeconds(1))); // a second freeze
    }

    [Fact]
    public void ClosedByItself_Warns_ButNotWhenTheUserOrTheAppClosedIt()
    {
        var watcher = new DisconnectWatcher();

        watcher.Observe("crash", 1, InGame(), hasWindow: true, notResponding: false, T0);
        var alert = watcher.Exited("crash", closedByApp: false, T0.AddMinutes(1));
        Assert.Equal(DisconnectKind.Crashed, alert!.Kind);
        Assert.Null(watcher.Exited("crash", false, T0.AddMinutes(1))); // reported once

        var userClosed = InGame();
        watcher.Observe("x", 1, userClosed, true, false, T0);
        RobloxLogTracker.ParseLine(userClosed, Line(T0.AddMinutes(1), "DM notification received. Type 35")); // X / Alt+F4
        Assert.Null(watcher.Exited("x", false, T0.AddMinutes(2)));

        watcher.Observe("app", 1, InGame(), true, false, T0);
        Assert.Null(watcher.Exited("app", closedByApp: true, T0.AddMinutes(1)));

        watcher.Observe("tray", 1, InGame(), hasWindow: false, false, T0); // only in the tray: closing it is normal
        Assert.Null(watcher.Exited("tray", false, T0.AddMinutes(1)));

        Assert.Null(watcher.Exited("never-watched", false, T0)); // no account → never watched
    }

    [Fact]
    public void ForgottenInstance_IsNoLongerWatched()
    {
        var watcher = new DisconnectWatcher();
        watcher.Observe("k", 1, InGame(), true, false, T0);
        watcher.Forget("k");
        Assert.Empty(watcher.Watched());
        Assert.Null(watcher.Exited("k", false, T0.AddMinutes(1)));
    }

    [Theory]
    [InlineData("https://discord.com/api/webhooks/1234567890123456789/AbCdEf-GhIjKl_MnOpQrStUvWxYz0123456789", true)]
    [InlineData("https://discordapp.com/api/webhooks/123/abcdefghijklmnopqrstuvwxyz", true)]
    [InlineData("https://canary.discord.com/api/webhooks/123/abcdefghijklmnopqrstuvwxyz", true)]
    [InlineData("http://discord.com/api/webhooks/123/abcdefghijklmnopqrstuvwxyz", false)]          // not https
    [InlineData("https://discord.com.evil.example/api/webhooks/123/abcdefghijklmnopqrstuvwxyz", false)]
    [InlineData("https://evil.example/api/webhooks/123/abcdefghijklmnopqrstuvwxyz", false)]
    [InlineData("https://discord.com/api/channels/123/abcdefghijklmnopqrstuvwxyz", false)]
    [InlineData("https://discord.com/api/webhooks/abc/abcdefghijklmnopqrstuvwxyz", false)]
    [InlineData("https://discord.com:8443/api/webhooks/123/abcdefghijklmnopqrstuvwxyz", false)]
    [InlineData("https://user@discord.com/api/webhooks/123/abcdefghijklmnopqrstuvwxyz", false)]
    [InlineData("", false)]
    public void WebhookUrl_OnlyOfficialDiscordWebhooks(string url, bool valid) => Assert.Equal(valid, DiscordWebhook.IsValidUrl(url));

    [Fact]
    public void WebhookPayload_IsPlainText_WithoutPings()
    {
        using var doc = JsonDocument.Parse(DiscordWebhook.BuildPayload("⚠️ **Alt 3** @everyone " + new string('x', 3000)));
        var root = doc.RootElement;
        Assert.Equal(2000, root.GetProperty("content").GetString()!.Length);
        Assert.Equal("Roblox Manager Ultimate", root.GetProperty("username").GetString());
        Assert.Equal(0, root.GetProperty("allowed_mentions").GetProperty("parse").GetArrayLength());
    }

    private sealed class FakeDiscord(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status);
        }
    }

    [Fact]
    public async Task Webhook_PostsJson_AndReportsErrorsWithoutTheUrl()
    {
        const string url = "https://discord.com/api/webhooks/123/abcdefghijklmnopqrstuvwxyz";
        var ok = new FakeDiscord(HttpStatusCode.NoContent);
        using (var webhook = new DiscordWebhook(ok))
        {
            Assert.Null(await webhook.SendAsync(url, "hola"));
        }

        Assert.Equal(HttpMethod.Post, ok.Request!.Method);
        Assert.Equal(url, ok.Request.RequestUri!.ToString());
        Assert.Equal("application/json", ok.Request.Content!.Headers.ContentType!.MediaType);
        Assert.Contains("\"content\":\"hola\"", ok.Body);

        using var failing = new DiscordWebhook(new FakeDiscord(HttpStatusCode.NotFound));
        string? error = await failing.SendAsync(url, "hola");
        Assert.Contains("404", error);
        Assert.DoesNotContain("webhooks", error);

        var never = new FakeDiscord(HttpStatusCode.NoContent);
        using var invalid = new DiscordWebhook(never);
        Assert.NotNull(await invalid.SendAsync("https://evil.example/x", "hola"));
        Assert.Null(never.Request); // nothing sent to other addresses
    }
}
