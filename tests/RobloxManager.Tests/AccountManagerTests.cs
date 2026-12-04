using System.Net;
using System.Text;
using RobloxManager.Core.Accounts;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;
using RobloxManager.Core.Security;
using RobloxManager.Data;
using RobloxManager.Data.Repositories;

namespace RobloxManager.Tests;

public sealed class AccountManagerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rmu-acc-" + Guid.NewGuid().ToString("N"));

    public AccountManagerTests() => Directory.CreateDirectory(_dir);

    /// <summary>Fake roblox.com: first ticket request → 403 + CSRF; second (with CSRF) → ticket + rotated cookie.</summary>
    private sealed class FakeRoblox : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        public bool SessionValid { get; set; } = true;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            string cookie = request.Headers.TryGetValues("Cookie", out var c) ? c.Single() : string.Empty;
            if (!SessionValid || !cookie.StartsWith(".ROBLOSECURITY=", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            if (request.RequestUri!.Host == "users.roblox.com")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"id\":156,\"name\":\"builderman\",\"displayName\":\"Builder\"}", Encoding.UTF8, "application/json"),
                });
            }

            if (!request.Headers.Contains("x-csrf-token"))
            {
                var forbidden = new HttpResponseMessage(HttpStatusCode.Forbidden);
                forbidden.Headers.Add("x-csrf-token", "csrf123");
                return Task.FromResult(forbidden);
            }

            var ok = new HttpResponseMessage(HttpStatusCode.OK);
            ok.Headers.Add("rbx-authentication-ticket", "TICKET-ABC");
            ok.Headers.Add("Set-Cookie", ".ROBLOSECURITY=rotated-session; domain=.roblox.com; path=/; secure; HttpOnly");
            return Task.FromResult(ok);
        }
    }

    [Fact]
    public async Task Ticket_UsesCsrfHandshake_AndCapturesRotatedSession()
    {
        var fake = new FakeRoblox();
        using var client = new RobloxSessionClient(handler: fake);

        var result = await client.GetAuthenticationTicketAsync("original-session");

        Assert.True(result.Success);
        Assert.Equal("TICKET-ABC", result.Ticket);
        Assert.Equal("rotated-session", result.RotatedSession);
        Assert.Equal(2, fake.Requests.Count);
        Assert.Equal("csrf123", fake.Requests[1].Headers.GetValues("x-csrf-token").Single());
        Assert.All(fake.Requests, r => Assert.Equal("auth.roblox.com", r.RequestUri!.Host));
        Assert.All(fake.Requests, r => Assert.Equal("https", r.RequestUri!.Scheme));
    }

    [Fact]
    public async Task ExpiredSession_IsReportedAsInvalid()
    {
        using var client = new RobloxSessionClient(handler: new FakeRoblox { SessionValid = false });
        var ticket = await client.GetAuthenticationTicketAsync("old");
        Assert.False(ticket.Success);
        Assert.True(ticket.SessionInvalid);
        Assert.Null(await client.GetAuthenticatedUserAsync("old"));
    }

    [Fact]
    public async Task AuthenticatedUser_IsResolved()
    {
        using var client = new RobloxSessionClient(handler: new FakeRoblox());
        var user = await client.GetAuthenticatedUserAsync("s");
        Assert.Equal(new SessionUser(156, "builderman", "Builder"), user);
    }

    [Fact]
    public async Task MalformedSession_IsRejectedBeforeSending()
    {
        var fake = new FakeRoblox();
        using var client = new RobloxSessionClient(handler: fake);
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetAuthenticatedUserAsync("a; other=1"));
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public void LaunchUri_ContainsTicketAndEncodedPlaceLauncher()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000);
        string uri = RobloxLaunchUri.BuildPlay("TICKET", new JoinTarget(920587237), now, 123456789012);

        Assert.StartsWith("roblox-player:1+launchmode:play+gameinfo:TICKET+launchtime:1700000000000+placelauncherurl:", uri);
        Assert.Contains(Uri.EscapeDataString("request=RequestGame&browserTrackerId=123456789012&placeId=920587237"), uri);
        Assert.DoesNotContain(" ", uri);

        string job = RobloxLaunchUri.BuildPlay("T", new JoinTarget(1, JoinKind.Server, ServerJobId: "abc-def"), now, 1);
        Assert.Contains(Uri.EscapeDataString("request=RequestGameJob"), job);
        Assert.Contains(Uri.EscapeDataString("gameId=abc-def"), job);

        string vip = RobloxLaunchUri.BuildPlay("T", new JoinTarget(1, JoinKind.PrivateServer, PrivateLinkCode: "XYZ"), now, 1);
        Assert.Contains(Uri.EscapeDataString("request=RequestPrivateGame"), vip);

        Assert.StartsWith("roblox-player:1+launchmode:app+gameinfo:T+", RobloxLaunchUri.BuildApp("T", now, 1));
    }

    [Theory]
    [InlineData("920587237", 920587237L, JoinKind.Place)]
    [InlineData("https://www.roblox.com/games/920587237/Adopt-Me", 920587237L, JoinKind.Place)]
    [InlineData("https://www.roblox.com/games/189707/Natural-Disaster-Survival?privateServerLinkCode=ABC123", 189707L, JoinKind.PrivateServer)]
    public void TargetParser_AcceptsIdsAndLinks(string text, long place, JoinKind kind)
    {
        var target = RobloxLaunchUri.TryParseTarget(text);
        Assert.NotNull(target);
        Assert.Equal(place, target!.PlaceId);
        Assert.Equal(kind, target.Kind);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("https://evil.example.com/games/123")]
    [InlineData("-5")]
    [InlineData("")]
    public void TargetParser_RejectsGarbage(string text) => Assert.Null(RobloxLaunchUri.TryParseTarget(text));

    [Fact]
    public void TargetParser_JobIdSelectsServer()
    {
        var t = RobloxLaunchUri.TryParseTarget("123", "5ee8b1e3-d8cb-4b29-9eac-f113d18f43a4");
        Assert.Equal(JoinKind.Server, t!.Kind);
        Assert.Equal(JoinKind.Place, RobloxLaunchUri.TryParseTarget("123", "not-a-guid")!.Kind);
    }

    [Fact]
    public void Session_IsStoredEncrypted_AndOnlyDecryptedOnDemand()
    {
        var db = new AppDatabase(Path.Combine(_dir, "data.db"));
        db.MigrateOrRecover(out _);
        var repo = new AccountRepository(db, new ProtectedDataService());
        var account = repo.Insert(new Account { Username = "builderman", RobloxUserId = 156 });
        const string session = "_|WARNING:-DO-NOT-SHARE-THIS.--Sharing-this-will-allow-someone-to-log-in-as-you|_FAKE0123456789";

        repo.SetSession(account.Id, session);
        var loaded = repo.GetById(account.Id)!;
        Assert.True(loaded.HasSession);
        Assert.Equal(SessionState.Valid, loaded.SessionState);
        Assert.Equal(session, repo.GetSession(account.Id));

        using (var c = db.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT SessionProtected FROM Accounts WHERE Id = " + account.Id;
            var blob = (byte[])cmd.ExecuteScalar()!;
            Assert.DoesNotContain("DO-NOT-SHARE", Encoding.UTF8.GetString(blob));
            Assert.DoesNotContain("DO-NOT-SHARE", Encoding.Unicode.GetString(blob));
        }

        // notes and sessions use different DPAPI entropy: a session blob cannot be read as a note
        Assert.Null(new ProtectedDataService().Unprotect(new ProtectedDataService().ProtectSession(session)));

        repo.SetSessionState(account.Id, SessionState.Expired);
        Assert.Equal(SessionState.Expired, repo.GetById(account.Id)!.SessionState);
        repo.ClearSession(account.Id);
        Assert.False(repo.GetById(account.Id)!.HasSession);
        Assert.Null(repo.GetSession(account.Id));
        Assert.Equal(156, repo.GetByRobloxUserId(156)!.RobloxUserId);
        AppDatabase.ClearPools();
    }

    [Theory]
    [InlineData("\"C:\\Users\\x\\AppData\\Local\\Roblox\\Versions\\v1\\RobloxPlayerBeta.exe\" %1", "C:\\Users\\x\\AppData\\Local\\Roblox\\Versions\\v1\\RobloxPlayerBeta.exe")]
    [InlineData("C:\\Roblox\\RobloxPlayerLauncher.exe %1", "C:\\Roblox\\RobloxPlayerLauncher.exe")]
    [InlineData("\"unterminated", null)]
    public void ProtocolCommand_IsParsed(string command, string? expected) =>
        Assert.Equal(expected, ProtocolLauncher.ParseExecutable(command));

    [Fact]
    public void MultiInstanceGuard_HoldsAndReleasesMutex_AndDetectsForeignOwner()
    {
        string name = "RMU_Test_" + Guid.NewGuid().ToString("N");
        using (var guard = new MultiInstanceGuard(mutexName: name))
        {
            Assert.Equal(MultiInstanceState.Active, guard.Enable());
            Assert.True(Mutex.TryOpenExisting(name, out var opened));
            opened!.Dispose();
            guard.Disable();
            Assert.Equal(MultiInstanceState.Disabled, guard.State);
        }

        // Another "Roblox" owns it on a different thread → blocked, not stolen.
        using var ownerReady = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            using var m = new Mutex(true, name);
            ownerReady.Set();
            release.Wait();
            m.ReleaseMutex();
        });
        owner.Start();
        ownerReady.Wait();
        using (var guard = new MultiInstanceGuard(mutexName: name))
        {
            Assert.Equal(MultiInstanceState.BlockedByRunningRoblox, guard.Enable());
        }

        release.Set();
        owner.Join();
    }

    public void Dispose()
    {
        AppDatabase.ClearPools();
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }
}
