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
}

public sealed class GrevstationUpdateService
{
    private static readonly Uri LatestRelease = new("https://api.github.com/repos/Grevyo/Grevstation/releases/latest");
    private readonly AppPaths _paths;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };
    // The installer is ~100 MB; a short timeout would fail on slow connections.
    private readonly HttpClient _download = new() { Timeout = TimeSpan.FromMinutes(30) };

    public GrevstationUpdateService(AppPaths paths)
    {
        _paths = paths;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Grevstation-Updater/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _download.DefaultRequestHeaders.UserAgent.ParseAdd("Grevstation-Updater/1.0");
    }

    public async Task<GrevstationUpdate?> CheckAsync(CancellationToken token = default)
    {
        using var response = await _http.GetAsync(LatestRelease, token);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        if (document.RootElement.GetProperty("draft").GetBoolean() || document.RootElement.GetProperty("prerelease").GetBoolean()) return null;
        var tag = document.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v', 'V');
        if (!Version.TryParse(tag, out var available)) return null;
        available = new Version(available.Major, available.Minor, Math.Max(0, available.Build), Math.Max(0, available.Revision));
        var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
        if (available <= current) return null;
        Uri? installer = null, checksum = null;
        foreach (var asset in document.RootElement.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString();
            var url = asset.GetProperty("browser_download_url").GetString();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsReleaseAsset(uri)) continue;
            if (string.Equals(name, "GrevstationSetup.exe", StringComparison.OrdinalIgnoreCase)) installer = uri;
            if (string.Equals(name, "GrevstationSetup.sha256.txt", StringComparison.OrdinalIgnoreCase)) checksum = uri;
        }
        if (installer is null || checksum is null) return null;
        var notes = document.RootElement.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String
            ? CleanNotes(body.GetString())
            : "";
        DateTimeOffset? published = document.RootElement.TryGetProperty("published_at", out var date) &&
                                    date.ValueKind == JsonValueKind.String &&
                                    DateTimeOffset.TryParse(date.GetString(), out var parsed)
            ? parsed
            : null;
        return new GrevstationUpdate(available.ToString(), installer, checksum) { Notes = notes, PublishedAt = published };
    }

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
        var checksumText = await _http.GetStringAsync(update.Checksum, token);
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
