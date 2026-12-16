using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grevstation.Storage;

namespace Grevstation.Updates;

public sealed record GrevstationUpdate(string Version, Uri Installer, Uri Checksum)
{
    /// <summary>Release notes from GitHub, as plain text (Markdown markers stripped).</summary>
    public string Notes { get; init; } = "";
    public DateTimeOffset? PublishedAt { get; init; }
    /// <summary>The installer's SHA-256 when grev.dad gave it; otherwise it is read from Checksum.</summary>
    public string? Sha256 { get; init; }
}

public sealed class GrevstationUpdateService
{
    private static readonly Uri GrevDadFeed = new("https://grev.dad/api/grevstation/latest");
    private static readonly TimeSpan GrevDadTimeout = TimeSpan.FromSeconds(10);
    private static readonly Uri LatestRelease = new("https://api.github.com/repos/Grevyo/Grevstation/releases/latest");
    private readonly AppPaths _paths;
    private readonly HttpClient _http;
    // The installer is ~100 MB; a short timeout would fail on slow connections.
    private readonly HttpClient _download = new() { Timeout = TimeSpan.FromMinutes(30) };

    public GrevstationUpdateService(AppPaths paths) : this(paths, new HttpClientHandler()) { }

    internal GrevstationUpdateService(AppPaths paths, HttpMessageHandler handler)
    {
        _paths = paths;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Grevstation-Updater/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _download.DefaultRequestHeaders.UserAgent.ParseAdd("Grevstation-Updater/1.0");
    }

    /// <summary>Where the last successful check was answered: "grev.dad" or "GitHub".</summary>
    public string? LastSource { get; private set; }

    /// <summary>
    /// The newest release, or null when this PC already has it. grev.dad is asked first, as Grev
    /// Home does; if it is down, slow or gives an answer that can't be used, GitHub is asked
    /// instead, so grev.dad is never needed for Grevstation to stay up to date.
    /// </summary>
    public async Task<GrevstationUpdate?> CheckAsync(CancellationToken token = default)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(GrevDadTimeout);
            var latest = ParseGrevDadFeed(await _http.GetStringAsync(GrevDadFeed, limit.Token));
            LastSource = "grev.dad";
            return NewerThanCurrent(latest);
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
                                   ex is HttpRequestException or OperationCanceledException or IOException or JsonException or InvalidDataException)
        {
            // Fall through to GitHub.
        }

        using var response = await _http.GetAsync(LatestRelease, token);
        if (response.StatusCode != System.Net.HttpStatusCode.NotFound) response.EnsureSuccessStatusCode();
        var release = response.StatusCode == System.Net.HttpStatusCode.NotFound
            ? null
            : ParseGitHubRelease(await response.Content.ReadAsStringAsync(token));
        LastSource = "GitHub";
        return NewerThanCurrent(release);
    }

    private static GrevstationUpdate? NewerThanCurrent(GrevstationUpdate? update) =>
        update is not null && Version.Parse(update.Version) > CurrentVersion ? update : null;

    /// <summary>
    /// Reads https://grev.dad/api/grevstation/latest. Throws when the answer can't be trusted:
    /// the installer must be the official release file of the very version it announces.
    /// </summary>
    internal static GrevstationUpdate ParseGrevDadFeed(string text)
    {
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("installer", out var installer) || installer.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("grev.dad did not return a Grevstation release.");
        var version = ReadVersion(ReadString(root, "version"));
        var sha256 = ReadString(installer, "sha256");
        if (version is null || sha256 is null || !Regex.IsMatch(sha256, @"\A[A-Fa-f0-9]{64}\z") ||
            !Uri.TryCreate(ReadString(installer, "url"), UriKind.Absolute, out var url) || !IsInstallerFor(url, version))
            throw new InvalidDataException("grev.dad returned a Grevstation release that can't be used.");
        return new GrevstationUpdate(version.ToString(3), url, new Uri(url, "GrevstationSetup.sha256.txt"))
        {
            Sha256 = sha256,
            Notes = CleanNotes(ReadString(root, "notes")),
            PublishedAt = ReadDate(root, "published")
        };
    }

    internal static GrevstationUpdate? ParseGitHubRelease(string text)
    {
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        if (ReadVersion(ReadString(root, "tag_name")) is not { } version) return null;
        Uri? installer = null, checksum = null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = ReadString(asset, "name");
            if (!Uri.TryCreate(ReadString(asset, "browser_download_url"), UriKind.Absolute, out var uri) || !IsReleaseAsset(uri)) continue;
            if (string.Equals(name, "GrevstationSetup.exe", StringComparison.OrdinalIgnoreCase)) installer = uri;
            if (string.Equals(name, "GrevstationSetup.sha256.txt", StringComparison.OrdinalIgnoreCase)) checksum = uri;
        }
        if (installer is null || checksum is null) return null;
        return new GrevstationUpdate(version.ToString(3), installer, checksum)
        {
            Notes = CleanNotes(ReadString(root, "body")),
            PublishedAt = ReadDate(root, "published_at")
        };
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? ReadDate(JsonElement element, string name) =>
        DateTimeOffset.TryParse(ReadString(element, name), out var parsed) ? parsed : null;

    private static Version? ReadVersion(string? text) =>
        Version.TryParse(text?.TrimStart('v', 'V'), out var version)
            ? new Version(version.Major, version.Minor, Math.Max(0, version.Build))
            : null;

    /// <summary>Stops a feed announcing a new version while pointing at an older installer.</summary>
    private static bool IsInstallerFor(Uri uri, Version version) => IsReleaseAsset(uri) &&
        uri.AbsolutePath.Equals($"/Grevyo/Grevstation/releases/download/v{version.ToString(3)}/GrevstationSetup.exe", StringComparison.Ordinal);

    public static Version CurrentVersion
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(version.Major, version.Minor, Math.Max(0, version.Build));
        }
    }

    /// <summary>GitHub's generated notes, as short plain text for a TV screen.</summary>
    public static string CleanNotes(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var lines = new List<string>();
        foreach (var raw in markdown.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("**Full Changelog**", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("<!--", StringComparison.Ordinal)) continue;
            line = Regex.Replace(line, @"^#+\s*", "");
            line = Regex.Replace(line, @"^[*-]\s+", "• ");
            line = Regex.Replace(line, @"\*\*(.+?)\*\*", "$1");
            line = Regex.Replace(line, @"\[([^\]]+)\]\([^)]+\)", "$1");
            // "… by @someone in https://github.com/…/pull/12" adds nothing on a TV.
            line = Regex.Replace(line, @"\s+by @\S+ in https://\S+$", "");
            line = Regex.Replace(line, @"\s+in https://github\.com/\S+$", "");
            // Version-bump and docs-only changes mean nothing to a player.
            if (Regex.IsMatch(line, @"^•\s*(Version \d+\.\d+\.\d+|Docs:)", RegexOptions.IgnoreCase)) continue;
            // GitHub's "What's Changed" heading is noise once the list is on screen.
            if (line.Equals("What's Changed", StringComparison.OrdinalIgnoreCase)) continue;
            lines.Add(line);
            if (lines.Count >= 14) break;
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Downloads and verifies the installer ahead of time, so installing later (by the person or
    /// overnight) takes seconds. Returns the verified installer path; repeat calls reuse it.
    /// </summary>
    public async Task<string> PrepareAsync(GrevstationUpdate update, CancellationToken token = default)
    {
        if (!Version.TryParse(update.Version, out _) || !IsReleaseAsset(update.Installer) || !IsReleaseAsset(update.Checksum))
            throw new InvalidDataException("The update does not identify an official Grevstation release.");
        var updateRoot = Path.Combine(_paths.Root, "Updates", update.Version);
        Directory.CreateDirectory(updateRoot);
        var installerPath = Path.Combine(updateRoot, "GrevstationSetup.exe");
        var checksumText = update.Sha256 ?? await _http.GetStringAsync(update.Checksum, token);
        var expected = Regex.Match(checksumText, "[A-Fa-f0-9]{64}").Value;
        if (expected.Length != 64) throw new InvalidDataException("The release checksum was missing or invalid.");
        if (File.Exists(installerPath) && await HashMatchesAsync(installerPath, expected, token)) return installerPath;

        var temporaryPath = installerPath + ".download";
        using (var response = await _download.GetAsync(update.Installer, HttpCompletionOption.ResponseHeadersRead, token))
        {
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(token);
            await using var destination = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            await source.CopyToAsync(destination, token);
        }
        if (!await HashMatchesAsync(temporaryPath, expected, token))
        {
            File.Delete(temporaryPath);
            throw new InvalidDataException("The downloaded installer did not match the release checksum.");
        }
        File.Move(temporaryPath, installerPath, true);
        RemoveOlderDownloads(update.Version);
        return installerPath;
    }

    private static async Task<bool> HashMatchesAsync(string path, string expected, CancellationToken token)
    {
        await using var source = File.OpenRead(path);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(source, token));
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Keeps only the newest prepared installer; each is ~100 MB.</summary>
    public void RemoveOlderDownloads(string? keepVersion)
    {
        var root = Path.Combine(_paths.Root, "Updates");
        if (!Directory.Exists(root)) return;
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (string.Equals(Path.GetFileName(directory), keepVersion, StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public async Task DownloadAndLaunchAsync(GrevstationUpdate update, CancellationToken token = default)
    {
        var prepared = await PrepareAsync(update, token);
        using var process = Process.Start(new ProcessStartInfo(prepared, "--update") { UseShellExecute = true });
        if (process is null) throw new IOException("Windows could not start the installer.");
    }

    public static bool IsReleaseAsset(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(uri.UserInfo)
        && uri.AbsolutePath.StartsWith("/Grevyo/Grevstation/releases/download/", StringComparison.Ordinal)
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);
}
