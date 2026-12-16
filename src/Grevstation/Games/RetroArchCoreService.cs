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
    private readonly HttpClient _http;
    private const long MaximumZipBytes = 200L * 1024 * 1024;

    public RetroArchCoreService() : this(Http) { }

    internal RetroArchCoreService(HttpClient http) => _http = http;

    public static Uri CoreUri(string core) => new(BuildbotBase, core + "_libretro.dll.zip");

    /// <summary>
    /// The cores to try for a platform, best first. SwanStation, Beetle PSX and the accurate
    /// Saturn cores refuse to boot without a real BIOS, so when the system folder has none the
    /// cores with a built-in replacement BIOS (PCSX ReARMed, Yabause) go first instead of a black screen.
    /// </summary>
    public static IReadOnlyList<string> PreferredCores(GamePlatform platform, string? systemDirectory)
    {
        var cores = GameLaunchResolver.GetPreferredRetroArchCores(platform);
        var (needsBiosSystem, fallback) = platform switch
        {
            GamePlatform.PlayStation => ("PlayStation", "pcsx_rearmed"),
            GamePlatform.SegaSaturn => ("Saturn", "yabause"),
            _ => ("", "")
        };
        if (needsBiosSystem.Length == 0 || HasBios(systemDirectory, needsBiosSystem)) return cores;
        return [fallback, .. cores.Where(core => core != fallback)];
    }

    private static bool HasBios(string? systemDirectory, string system) =>
        !string.IsNullOrWhiteSpace(systemDirectory) &&
        Store.SystemFiles.SystemFileIdentifier.RetroArchBiosFiles
            .Where(entry => entry.Value.System == system)
            .Any(entry => File.Exists(Path.Combine(systemDirectory, entry.Value.Folder, entry.Key)));

    /// <summary>Reads system_directory from the profile's retroarch.cfg (the shared BIOS folder).</summary>
    public static string? ReadSystemDirectory(string? dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot)) return null;
        var config = Path.Combine(dataRoot, "retroarch.cfg");
        try
        {
            if (!File.Exists(config)) return null;
            foreach (var line in File.ReadLines(config))
            {
                var separator = line.IndexOf('=');
                if (separator <= 0 || line[..separator].Trim() != "system_directory") continue;
                var value = line[(separator + 1)..].Trim().Trim('"');
                return value.Length == 0 || value == "default" ? null : value.Replace("\\\\", "\\");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public static string? FindInstalledCore(string retroArchRoot, GamePlatform platform, string? systemDirectory = null)
    {
        var coresRoot = Path.Combine(retroArchRoot, "cores");
        return PreferredCores(platform, systemDirectory)
            .Select(name => Path.Combine(coresRoot, name + "_libretro.dll"))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Returns the core to use, downloading the preferred one if none is installed yet.</summary>
    public async Task<string?> EnsureCoreAsync(string retroArchRoot, GamePlatform platform, string? systemDirectory = null,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var preferred = PreferredCores(platform, systemDirectory);
        // Without a BIOS an installed BIOS-needing core would only show a black screen, so the
        // loop below fetches the BIOS-free fallback first (keeping the installed core if that fails).
        if (!NeedsBiosFallback(platform, systemDirectory) && FindInstalledCore(retroArchRoot, platform, systemDirectory) is { } installed)
            return installed;
        var coresRoot = Path.Combine(retroArchRoot, "cores");
        Directory.CreateDirectory(coresRoot);
        foreach (var core in preferred)
        {
            if (File.Exists(Path.Combine(coresRoot, core + "_libretro.dll"))) return Path.Combine(coresRoot, core + "_libretro.dll");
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

    /// <summary>
    /// The current build of one core, for playing online. Two consoles only stay in step on the same
    /// build, and cores are rebuilt all the time, so each side moves to the newest one first. The
    /// download is skipped when libretro's index says the installed file is already that build.
    /// </summary>
    public async Task<string> EnsureOnlineCoreAsync(string retroArchRoot, string core,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var coresRoot = Path.Combine(retroArchRoot, "cores");
        Directory.CreateDirectory(coresRoot);
        var target = Path.Combine(coresRoot, core + "_libretro.dll");
        try
        {
            var index = await _http.GetStringAsync(new Uri(BuildbotBase, ".index-extended"), cancellationToken);
            if (File.Exists(target) && FindIndexedChecksum(index, core) is { } newest && newest == ComputeCrc32(target)) return target;
            progress?.Report($"Getting the latest {core} core, so both consoles match…");
            if (await DownloadCoreAsync(core, target, cancellationToken)) return target;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException ||
                                   ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Offline from libretro: the installed build may still match the other console's.
        }
        return File.Exists(target)
            ? target
            : throw new InvalidOperationException($"The {core} core could not be downloaded. Check the internet connection and try again.");
    }

    /// <summary>Index lines read "2026-12-16 c1955588 fceumm_libretro.dll.zip"; the checksum is the DLL's CRC-32.</summary>
    internal static uint? FindIndexedChecksum(string index, string core)
    {
        foreach (var line in index.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 3 && parts[2] == core + "_libretro.dll.zip" &&
                uint.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out var checksum)) return checksum;
        }
        return null;
    }

    internal static uint ComputeCrc32(string path)
    {
        var table = new uint[256];
        for (uint index = 0; index < 256; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[index] = value;
        }
        var crc = uint.MaxValue;
        foreach (var item in File.ReadAllBytes(path)) crc = table[(byte)(crc ^ item)] ^ (crc >> 8);
        return ~crc;
    }

    private static bool NeedsBiosFallback(GamePlatform platform, string? systemDirectory) =>
        platform switch
        {
            GamePlatform.PlayStation => !HasBios(systemDirectory, "PlayStation"),
            GamePlatform.SegaSaturn => !HasBios(systemDirectory, "Saturn"),
            _ => false
        };

    private async Task<bool> DownloadCoreAsync(string core, string target, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(CoreUri(core), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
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
