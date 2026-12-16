using System.IO;
using System.IO.Compression;
using System.Net.Http;

namespace Grevstation.Games;

/// <summary>
/// Installs the RetroArch core a game needs the first time it is played, so no one has to open
/// RetroArch's Core Downloader. Cores come from libretro's official buildbot over HTTPS (the same
/// source RetroArch's own Core Downloader uses), and only the expected core DLL is extracted.
/// </summary>
public sealed class RetroArchCoreService
{
    private static readonly Uri BuildbotBase = new("https://buildbot.libretro.com/nightly/windows/x86_64/latest/");
    private static readonly HttpClient Http = CreateHttpClient();
    private const long MaximumZipBytes = 200L * 1024 * 1024;

    public static Uri CoreUri(string core) => new(BuildbotBase, core + "_libretro.dll.zip");

    public static string? FindInstalledCore(string retroArchRoot, GamePlatform platform)
    {
        var coresRoot = Path.Combine(retroArchRoot, "cores");
        return GameLaunchResolver.GetPreferredRetroArchCores(platform)
            .Select(name => Path.Combine(coresRoot, name + "_libretro.dll"))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Returns the core to use, downloading the preferred one if none is installed yet.</summary>
    public async Task<string?> EnsureCoreAsync(string retroArchRoot, GamePlatform platform,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (FindInstalledCore(retroArchRoot, platform) is { } installed) return installed;
        var coresRoot = Path.Combine(retroArchRoot, "cores");
        Directory.CreateDirectory(coresRoot);
        foreach (var core in GameLaunchResolver.GetPreferredRetroArchCores(platform))
        {
            progress?.Report($"Downloading the {GameLibraryService.GetPlatformDisplayName(platform)} core ({core}) for RetroArch…");
            try
            {
                var target = Path.Combine(coresRoot, core + "_libretro.dll");
                if (await DownloadCoreAsync(core, target, cancellationToken)) return target;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
            {
                // Try the next core in the preference list (some are retired from the buildbot).
            }
        }

        return null;
    }

    private static async Task<bool> DownloadCoreAsync(string core, string target, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(CoreUri(core), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode) return false;
        if (response.Content.Headers.ContentLength is > MaximumZipBytes) return false;
        var temporaryZip = target + ".zip.download";
        try
        {
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var output = new FileStream(temporaryZip, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await input.CopyToAsync(output, cancellationToken);
                if (output.Length > MaximumZipBytes) return false;
            }

            using var archive = ZipFile.OpenRead(temporaryZip);
            var expected = core + "_libretro.dll";
            var entry = archive.Entries.FirstOrDefault(e => string.Equals(e.FullName, expected, StringComparison.OrdinalIgnoreCase));
            if (entry is null || entry.Length is 0 or > MaximumZipBytes * 2) return false;
            var temporaryDll = target + ".download";
            entry.ExtractToFile(temporaryDll, overwrite: true);
            if (!LooksLikeWindowsDll(temporaryDll))
            {
                File.Delete(temporaryDll);
                return false;
            }

            File.Move(temporaryDll, target, overwrite: true);
            return true;
        }
        finally
        {
            try { File.Delete(temporaryZip); } catch (IOException) { }
        }
    }

    private static bool LooksLikeWindowsDll(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[2];
        return stream.ReadAtLeast(header, 2, throwOnEndOfStream: false) == 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Grevstation-RetroArchCores/1.0");
        return client;
    }
}
