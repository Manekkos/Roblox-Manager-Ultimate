using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace RobloxManager.Core.Updates;

/// <summary>A published release of the app on GitHub, with the installer to download.</summary>
public sealed record ReleaseInfo(
    Version Version,
    string Tag,
    string Name,
    string Notes,
    string AssetName,
    Uri AssetUrl,
    long AssetSize,
    string? Sha256,
    Uri PageUrl);

/// <summary>
/// Updates from the app's GitHub Releases: reads the latest published release (drafts and pre-releases are never
/// offered), downloads its installer only from this repository's release downloads, checks the size and the SHA-256
/// that GitHub publishes for the file, and runs it. Nothing is installed without the user accepting it first.
/// </summary>
public sealed partial class AppUpdater : IDisposable
{
    public const string Owner = "Manekkos";
    public const string Repository = "Roblox-Manager-Ultimate";
    public const string LatestReleaseApi = $"https://api.github.com/repos/{Owner}/{Repository}/releases/latest";
    public const string ReleasesPage = $"https://github.com/{Owner}/{Repository}/releases/latest";

    /// <summary>Installer downloads are only accepted from this repository's releases.</summary>
    public const string AllowedDownloadPrefix = $"https://github.com/{Owner}/{Repository}/releases/download/";

    private const long MaxInstallerBytes = 300L * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly ILogger _logger;

    public AppUpdater(ILogger? logger = null, HttpMessageHandler? handler = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromMinutes(10);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RobloxManagerUltimate-Updater", "1.0"));
    }

    /// <summary>Version of the running app (three parts, e.g. 1.4.8).</summary>
    public static Version CurrentVersion { get; } = Normalize(
        typeof(AppUpdater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>The latest published release, or null if the repository has none. Throws <see cref="UpdateException"/>.</summary>
    public async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

        HttpResponseMessage response;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new UpdateException(L.T("No se pudo conectar con GitHub. Comprueba tu conexión a Internet."), ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null; // no release published yet
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)429)
            {
                throw new UpdateException(L.T("GitHub ha limitado las consultas por ahora. Vuelve a intentarlo dentro de un rato."));
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException(L.F("GitHub respondió con un error ({0}).", (int)response.StatusCode));
            }

            string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseRelease(json);
        }
    }

    /// <summary>
    /// Reads a GitHub "release" JSON. Returns null for drafts, pre-releases, unreadable versions or releases without a
    /// valid installer from this repository.
    /// </summary>
    public static ReleaseInfo? ParseRelease(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (GetBool(root, "draft") || GetBool(root, "prerelease"))
            {
                return null;
            }

            string tag = GetString(root, "tag_name") ?? string.Empty;
            if (ParseVersion(tag) is not { } version)
            {
                return null;
            }

            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var asset in assets.EnumerateArray())
            {
                string name = GetString(asset, "name") ?? string.Empty;
                string url = GetString(asset, "browser_download_url") ?? string.Empty;
                if (!InstallerName().IsMatch(name)
                    || !url.StartsWith(AllowedDownloadPrefix, StringComparison.Ordinal)
                    || !Uri.TryCreate(url, UriKind.Absolute, out var assetUri)
                    || assetUri.Scheme != Uri.UriSchemeHttps)
                {
                    continue;
                }

                long size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0;
                if (size <= 0 || size > MaxInstallerBytes)
                {
                    continue;
                }

                string? digest = GetString(asset, "digest");
                string? sha256 = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                                 && digest.Length == 7 + 64 && digest[7..].All(Uri.IsHexDigit)
                    ? digest[7..].ToLowerInvariant()
                    : null;

                string page = GetString(root, "html_url") is { } html && html.StartsWith($"https://github.com/{Owner}/{Repository}/", StringComparison.Ordinal)
                    ? html
                    : ReleasesPage;

                return new ReleaseInfo(version, tag, GetString(root, "name") ?? tag, GetString(root, "body") ?? string.Empty,
                    name, assetUri, size, sha256, new Uri(page));
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"v1.4.8" → 1.4.8. Anything after '-' or '+' is ignored. Null if it is not a version.</summary>
    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        string text = tag.Trim().TrimStart('v', 'V');
        int cut = text.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0)
        {
            text = text[..cut];
        }

        return Version.TryParse(text, out var v) || (int.TryParse(text, out int major) && (v = new Version(major, 0)) is not null)
            ? Normalize(v!)
            : null;
    }

    public static bool IsNewer(ReleaseInfo release, Version current) => release.Version > Normalize(current);

    private static Version Normalize(Version v) => new(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

    /// <summary>
    /// The part of the release notes in the user's language, as plain text. Notes written with a "Español" and an
    /// "English" heading are split; anything else is shown whole. Markdown marks are removed.
    /// </summary>
    public static string NotesForLanguage(string markdown, bool english)
    {
        var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        int es = Array.FindIndex(lines, l => IsHeading(l) && (l.Contains("Español", StringComparison.OrdinalIgnoreCase) || l.Contains("Espanol", StringComparison.OrdinalIgnoreCase)));
        int en = Array.FindIndex(lines, l => IsHeading(l) && l.Contains("English", StringComparison.OrdinalIgnoreCase));

        IEnumerable<string> selected = lines;
        if (es >= 0 && en >= 0)
        {
            int start = english ? en : es;
            int other = english ? es : en;
            int end = other > start ? other : lines.Length;
            selected = lines[(start + 1)..end];
        }

        var text = new StringBuilder();
        foreach (string raw in selected)
        {
            string line = raw.TrimEnd();
            if (line.Trim() is "---" or "***" or "___")
            {
                continue;
            }

            line = RegionalIndicators().Replace(line, string.Empty); // flag emojis do not render in WPF
            line = MarkdownLink().Replace(line, "$1");
            line = line.Replace("**", string.Empty).Replace("__", string.Empty).Replace("`", string.Empty);
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith('#'))
            {
                line = trimmed.TrimStart('#').Trim();
            }
            else if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                line = new string(' ', (line.Length - trimmed.Length) / 2 * 3) + "•  " + trimmed[2..].Trim();
            }

            text.AppendLine(line);
        }

        string result = MultipleBlankLines().Replace(text.ToString(), "\n\n").Trim();
        return result.Length == 0 ? L.T("Esta versión no incluye notas.") : result;
    }

    private static bool IsHeading(string line) => line.TrimStart().StartsWith('#');

    /// <summary>Downloads the installer to a temporary folder and verifies it. Returns the file path.</summary>
    public async Task<string> DownloadAsync(ReleaseInfo release, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!release.AssetUrl.AbsoluteUri.StartsWith(AllowedDownloadPrefix, StringComparison.Ordinal) || !InstallerName().IsMatch(release.AssetName))
        {
            throw new UpdateException(L.T("La descarga no procede del repositorio oficial de la app."));
        }

        string folder = Path.Combine(Path.GetTempPath(), "RobloxManagerUltimate-Update");
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, release.AssetName);
        string partial = target + ".partial";

        try
        {
            using var response = await _http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateException(L.F("GitHub respondió con un error ({0}).", (int)response.StatusCode));
            }

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long received = 0;
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    received += read;
                    if (received > release.AssetSize)
                    {
                        throw new UpdateException(L.T("El archivo descargado no coincide con el publicado."));
                    }

                    sha.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    progress?.Report((double)received / release.AssetSize);
                }
            }

            if (received != release.AssetSize)
            {
                throw new UpdateException(L.T("La descarga se cortó antes de terminar. Vuelve a intentarlo."));
            }

            string hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            if (release.Sha256 is { } expected && hash != expected)
            {
                throw new UpdateException(L.T("El archivo descargado no coincide con el publicado."));
            }

            if (!StartsWithMz(partial))
            {
                throw new UpdateException(L.T("El archivo descargado no es un instalador válido."));
            }

            File.Move(partial, target, overwrite: true);
            _logger.LogInformation("Actualización {Version} descargada ({Bytes} bytes, SHA-256 {Hash}, verificado con GitHub: {Verified})",
                release.Version, received, hash, release.Sha256 is not null);
            return target;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                   || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new UpdateException(L.F("No se pudo descargar la actualización: {0}", ex.Message), ex);
        }
        finally
        {
            TryDelete(partial);
        }
    }

    /// <summary>
    /// True when the app was installed with the installer (an uninstaller sits next to it). A portable copy is not
    /// updated in place: the user downloads the new ZIP from the release page.
    /// </summary>
    public static bool IsInstalledCopy(string appFolder) => File.Exists(Path.Combine(appFolder, "unins000.exe"));

    /// <summary>Installer arguments: silent with progress, same install scope, the app's language, reopen the app.</summary>
    public static string InstallerArguments(string appFolder, bool english)
    {
        string localPrograms = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        bool perUser = Path.GetFullPath(appFolder).StartsWith(Path.GetFullPath(localPrograms), StringComparison.OrdinalIgnoreCase);
        return string.Join(' ',
            "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS",
            perUser ? "/CURRENTUSER" : "/ALLUSERS",
            english ? "/LANG=english" : "/LANG=spanish",
            "/RELAUNCH=1");
    }

    /// <summary>Starts the downloaded installer. The caller then closes the app so its files can be replaced.</summary>
    public void StartInstaller(string installerPath, string appFolder, bool english)
    {
        string args = InstallerArguments(appFolder, english);
        _logger.LogInformation("Iniciando el instalador de la actualización: {Path} {Args}", installerPath, args);
        using var _ = Process.Start(new ProcessStartInfo(installerPath, args) { UseShellExecute = true });
    }

    private static bool StartsWithMz(string path)
    {
        using var f = File.OpenRead(path);
        return f.ReadByte() == 'M' && f.ReadByte() == 'Z';
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool GetBool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    [GeneratedRegex(@"^RobloxManagerUltimate-Setup-[0-9][0-9A-Za-z.\-]*\.exe$")]
    private static partial Regex InstallerName();

    [GeneratedRegex(@"\uD83C[\uDDE6-\uDDFF]")]
    private static partial Regex RegionalIndicators();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultipleBlankLines();

    public void Dispose() => _http.Dispose();
}

/// <summary>An update step failed; the message is meant for the user.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);
