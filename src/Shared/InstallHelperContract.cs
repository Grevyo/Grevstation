// Shared between Grevstation and the Grevstation Install Helper service (linked into both
// projects). The helper runs as LocalSystem, so everything it is willing to execute is defined
// here, in code, and never taken from a request: a request names a package id and the path of a
// file the caller already downloaded, nothing else.
using System.Text.Json.Serialization;

namespace Grevstation.InstallHelper.Contract;

public static class InstallHelperContract
{
    public const string ServiceName = "GrevstationInstallHelper";
    public const string ServiceDisplayName = "Grevstation Install Helper";
    public const string PipeName = "Grevstation.InstallHelper.v1";
    public const string ExecutableName = "GrevstationInstallHelper.exe";

    /// <summary>Bump with the helper's csproj Version whenever the catalog or protocol changes.</summary>
    public static readonly Version Version = new(1, 1, 0);

    public const string OperationStatus = "status";
    public const string OperationInstall = "install";
    public const string OperationUpdateHelper = "update-helper";
    public const string OperationRemove = "remove";

    /// <summary>
    /// Removes what GrevReader's setup registered for all users. The helper never runs GrevReader's
    /// uninstaller: it sits in a folder any program can write to. Grevstation deletes the program
    /// folder itself, with the player's own rights.
    /// </summary>
    public const string OperationForgetGrevReader = "forget-grevreader";

    /// <summary>Releases the helper updates itself from. Pinned; never taken from a request.</summary>
    public const string ReleaseDownloadBase = "https://github.com/Grevyo/Grevstation/releases/latest/download/";
}

public enum ElevatedVerification
{
    /// <summary>Valid Authenticode signature whose signer simple name equals Expected exactly.</summary>
    Publisher,
    /// <summary>SHA-256 of the file equals Expected.</summary>
    Sha256,
    /// <summary>SHA-256 equals the value in GrevReader's pinned public release manifest.</summary>
    GrevReaderManifest
}

public sealed record ElevatedPackage(
    string Id,
    string DisplayName,
    ElevatedVerification Verification,
    string Expected,
    string[] Arguments,
    int[] SuccessExitCodes,
    long MinimumBytes,
    long MaximumBytes);

public static class ElevatedPackageCatalog
{
    public const string SteamId = "steam";
    public const string VisualCppRuntimeId = "vcredist-x64";
    public const string GrevReaderId = "grevreader";
    public const string JellyfinId = "jellyfin-media-player";
    public const string PlexHtpcId = "plex-htpc";

    public const string JellyfinSha256 = "ad1e39a997bcaca481e54f026f04bca324aecf7a84d00da1e7c43d1eb5ee7014";
    public const string PlexHtpcSha256 = "393ceb870f9d325025fb964869ca1fbd3ac7247fae9798038ee9f726bd13a001";
    public const string GrevReaderManifestUrl = "https://raw.githubusercontent.com/Grevyo/GrevReader-Releases/main/stable.json";
    public const string GrevReaderInstallerPathPrefix = "/Grevyo/GrevReader-Releases/releases/download/";

    private const long MiB = 1024 * 1024;

    public static IReadOnlyList<ElevatedPackage> All { get; } =
    [
        new(SteamId, "Steam", ElevatedVerification.Publisher, "Valve Corp.",
            ["/S"], [0], 512 * 1024, 64 * MiB),
        // 1638: a newer runtime is already installed. 3010: success, restart requested (never forced).
        new(VisualCppRuntimeId, "Microsoft Visual C++ x64 runtime", ElevatedVerification.Publisher, "Microsoft Corporation",
            ["/install", "/quiet", "/norestart"], [0, 1638, 3010], 1 * MiB, 128 * MiB),
        new(GrevReaderId, "GrevReader", ElevatedVerification.GrevReaderManifest, GrevReaderManifestUrl,
            ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-"], [0], 512 * 1024, 1024 * MiB),
        new(JellyfinId, "Jellyfin Media Player", ElevatedVerification.Sha256, JellyfinSha256,
            ["/S"], [0], 1 * MiB, 1024 * MiB),
        new(PlexHtpcId, "Plex HTPC", ElevatedVerification.Sha256, PlexHtpcSha256,
            ["/S"], [0], 1 * MiB, 1024 * MiB)
    ];

    public static ElevatedPackage? Find(string? id) =>
        All.FirstOrDefault(package => string.Equals(package.Id, id, StringComparison.Ordinal));
}

public sealed record HelperRequest(string Operation, string? PackageId = null, string? SourcePath = null);

public sealed record HelperResponse(bool Success, int ExitCode, string Message, string HelperVersion);

[JsonSerializable(typeof(HelperRequest))]
[JsonSerializable(typeof(HelperResponse))]
public sealed partial class InstallHelperJsonContext : JsonSerializerContext;
