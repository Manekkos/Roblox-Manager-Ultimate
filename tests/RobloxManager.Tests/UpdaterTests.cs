using System.Net;
using System.Security.Cryptography;
using System.Text;
using RobloxManager.Core.Updates;

namespace RobloxManager.Tests;

public sealed class UpdaterTests
{
    private const string Download = AppUpdater.AllowedDownloadPrefix + "v1.5.0/RobloxManagerUltimate-Setup-1.5.0.exe";

    private static string ReleaseJson(string tag = "v1.5.0", bool draft = false, bool prerelease = false, string url = Download,
        string name = "RobloxManagerUltimate-Setup-1.5.0.exe", long size = 1234, string? digest = null, string body = "Notas") =>
        $$"""
        {
          "tag_name": "{{tag}}", "name": "Roblox Manager Ultimate {{tag}}", "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}}, "html_url": "https://github.com/Manekkos/Roblox-Manager-Ultimate/releases/tag/{{tag}}",
          "body": {{System.Text.Json.JsonSerializer.Serialize(body)}},
          "assets": [
            { "name": "RobloxManagerUltimate-1.5.0-win-x64-portable.zip", "size": 999,
              "browser_download_url": "{{AppUpdater.AllowedDownloadPrefix}}v1.5.0/RobloxManagerUltimate-1.5.0-win-x64-portable.zip" },
            { "name": "{{name}}", "size": {{size}}, {{(digest is null ? "" : $"\"digest\": \"{digest}\",")}}
              "browser_download_url": "{{url}}" }
          ]
        }
        """;

    [Theory]
    [InlineData("v1.4.8", "1.4.8")]
    [InlineData("1.5", "1.5.0")]
    [InlineData("V2", "2.0.0")]
    [InlineData("v1.4.8-beta", "1.4.8")]
    [InlineData("v1.4.8+abc", "1.4.8")]
    [InlineData("latest", null)]
    [InlineData("", null)]
    public void ParseVersion_ReadsTags(string tag, string? expected) =>
        Assert.Equal(expected, AppUpdater.ParseVersion(tag)?.ToString(3));

    [Fact]
    public void ParseRelease_PicksTheInstaller_WithItsChecksum()
    {
        string sha = new string('a', 64);
        var release = AppUpdater.ParseRelease(ReleaseJson(digest: "sha256:" + sha.ToUpperInvariant()));
        Assert.NotNull(release);
        Assert.Equal(new Version(1, 5, 0), release.Version);
        Assert.Equal("RobloxManagerUltimate-Setup-1.5.0.exe", release.AssetName);
        Assert.Equal(Download, release.AssetUrl.AbsoluteUri);
        Assert.Equal(1234, release.AssetSize);
        Assert.Equal(sha, release.Sha256);
        Assert.True(AppUpdater.IsNewer(release, new Version(1, 4, 8)));
        Assert.False(AppUpdater.IsNewer(release, new Version(1, 5, 0, 0)));
        Assert.False(AppUpdater.IsNewer(release, new Version(1, 6, 0)));
    }

    [Theory]
    [InlineData(true, false, Download, "RobloxManagerUltimate-Setup-1.5.0.exe", 1234)] // draft
    [InlineData(false, true, Download, "RobloxManagerUltimate-Setup-1.5.0.exe", 1234)] // pre-release
    [InlineData(false, false, "https://evil.example.com/RobloxManagerUltimate-Setup-1.5.0.exe", "RobloxManagerUltimate-Setup-1.5.0.exe", 1234)]
    [InlineData(false, false, "https://github.com/someone-else/Roblox-Manager-Ultimate/releases/download/v1.5.0/RobloxManagerUltimate-Setup-1.5.0.exe", "RobloxManagerUltimate-Setup-1.5.0.exe", 1234)]
    [InlineData(false, false, Download, "Setup.exe", 1234)] // not our installer name
    [InlineData(false, false, Download, "RobloxManagerUltimate-Setup-1.5.0.exe", 0)] // empty file
    public void ParseRelease_RejectsReleasesThatMustNotBeInstalled(bool draft, bool prerelease, string url, string name, long size) =>
        Assert.Null(AppUpdater.ParseRelease(ReleaseJson(draft: draft, prerelease: prerelease, url: url, name: name, size: size)));

    [Fact]
    public void ParseRelease_IgnoresMalformedData()
    {
        Assert.Null(AppUpdater.ParseRelease("not json"));
        Assert.Null(AppUpdater.ParseRelease(ReleaseJson(tag: "nightly")));
        Assert.Null(AppUpdater.ParseRelease(ReleaseJson(digest: "sha256:xyz"))?.Sha256);
    }

    [Fact]
    public void Notes_AreShownInTheAppLanguage_WithoutMarkdown()
    {
        const string body = "## 🇪🇸 Español\n\n### Novedades\n- **App en inglés.** Elige el idioma en [Ajustes](https://x).\n\n---\n\n## 🇬🇧 English\n\n### What's new\n- **English app.**\n";
        string es = AppUpdater.NotesForLanguage(body, english: false);
        string en = AppUpdater.NotesForLanguage(body, english: true);

        Assert.Equal("Novedades\n•  App en inglés. Elige el idioma en Ajustes.", es.Replace("\r\n", "\n"));
        Assert.Equal("What's new\n•  English app.", en.Replace("\r\n", "\n"));
        Assert.Equal("Solo notas", AppUpdater.NotesForLanguage("Solo notas", english: true)); // one language: shown whole
        Assert.False(string.IsNullOrWhiteSpace(AppUpdater.NotesForLanguage("", english: false)));
    }

    [Fact]
    public void InstallerArguments_KeepTheInstallScope_AndReopenTheApp()
    {
        string perUser = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Roblox Manager Ultimate");
        string allUsers = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Roblox Manager Ultimate");

        string a = AppUpdater.InstallerArguments(perUser, english: false);
        Assert.Contains("/SILENT", a);
        Assert.Contains("/CURRENTUSER", a);
        Assert.Contains("/LANG=spanish", a);
        Assert.Contains("/RELAUNCH=1", a);

        string b = AppUpdater.InstallerArguments(allUsers, english: true);
        Assert.Contains("/ALLUSERS", b);
        Assert.Contains("/LANG=english", b);
    }

    [Fact]
    public void IsInstalledCopy_NeedsTheUninstaller()
    {
        string dir = Directory.CreateTempSubdirectory("rmu-upd-").FullName;
        try
        {
            Assert.False(AppUpdater.IsInstalledCopy(dir));
            File.WriteAllText(Path.Combine(dir, "unins000.exe"), "x");
            Assert.True(AppUpdater.IsInstalledCopy(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Download_ChecksSizeAndSha256()
    {
        byte[] file = Encoding.ASCII.GetBytes("MZ" + new string('x', 5000));
        string sha = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();

        using (var updater = new AppUpdater(handler: new FixedHandler(file)))
        {
            var good = AppUpdater.ParseRelease(ReleaseJson(size: file.Length, digest: "sha256:" + sha))!;
            var reports = new List<double>();
            string path = await updater.DownloadAsync(good, new SyncProgress(reports));
            try
            {
                Assert.Equal(file, await File.ReadAllBytesAsync(path));
                Assert.Equal(1.0, reports[^1], 3);
            }
            finally
            {
                File.Delete(path);
            }

            var wrongHash = AppUpdater.ParseRelease(ReleaseJson(size: file.Length, digest: "sha256:" + new string('0', 64)))!;
            await Assert.ThrowsAsync<UpdateException>(() => updater.DownloadAsync(wrongHash));

            var wrongSize = AppUpdater.ParseRelease(ReleaseJson(size: file.Length + 10))!;
            await Assert.ThrowsAsync<UpdateException>(() => updater.DownloadAsync(wrongSize));

            var tooSmall = AppUpdater.ParseRelease(ReleaseJson(size: file.Length - 10))!;
            await Assert.ThrowsAsync<UpdateException>(() => updater.DownloadAsync(tooSmall));
        }

        byte[] notExe = Encoding.ASCII.GetBytes("<html>not an installer</html>");
        using (var updater = new AppUpdater(handler: new FixedHandler(notExe)))
        {
            var release = AppUpdater.ParseRelease(ReleaseJson(size: notExe.Length))!;
            await Assert.ThrowsAsync<UpdateException>(() => updater.DownloadAsync(release));
        }
    }

    [Fact]
    public async Task GetLatest_HandlesNoReleaseAndRateLimit()
    {
        using (var updater = new AppUpdater(handler: new FixedHandler(Array.Empty<byte>(), HttpStatusCode.NotFound)))
        {
            Assert.Null(await updater.GetLatestAsync());
        }

        using (var updater = new AppUpdater(handler: new FixedHandler(Array.Empty<byte>(), HttpStatusCode.Forbidden)))
        {
            await Assert.ThrowsAsync<UpdateException>(() => updater.GetLatestAsync());
        }

        using (var updater = new AppUpdater(handler: new FixedHandler(Encoding.UTF8.GetBytes(ReleaseJson()))))
        {
            Assert.Equal(new Version(1, 5, 0), (await updater.GetLatestAsync())!.Version);
        }
    }

    private sealed class FixedHandler(byte[] content, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Contains("RobloxManagerUltimate-Updater", request.Headers.UserAgent.ToString());
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(content) });
        }
    }

    private sealed class SyncProgress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }
}
