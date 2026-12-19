using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Grevstation.Apps;
using Grevstation.Storage;

namespace Grevstation.Store.Installers;

/// <summary>
/// Trusted PCSX2 Profile App workflow. Grevstation installs the official Stable Windows x64 Qt
/// portable package into the owning GrevID's replaceable binary root. Grevstation uses PCSX2's
/// native portable.txt relative-path mechanism to redirect DataRoot into persistent GrevID AppData.
/// Update/repair replace binaries only; uninstall removes binaries only and deliberately
/// preserves the GrevID data root.
/// </summary>
public sealed class PCSX2InstallerService : ITrustedPackageInstaller, ITrustedPackageDownloadConsumer
{
    public const string InstallerId = "pcsx2";
    public const string SupportedVersion = "2.8.2";
    public const string SupportedArchiveSha256 = "7DFC829CA1994CC1045AC49F05E39B6CF968B72E6A374C40E05C2A2B4AC200B4";

    private static readonly Uri ArchiveUri = new(
        $"https://github.com/PCSX2/pcsx2/releases/download/v{SupportedVersion}/pcsx2-v{SupportedVersion}-windows-x64-Qt.7z");

    private static readonly HttpClient Http =
        TrustedInstallerSupport.CreateHttpClient("Grevstation/0.13", TimeSpan.FromMinutes(30));

    private readonly AppPaths _paths;
    private readonly InstalledAppService _installedApps;
    private readonly MachineDefaultsService _machineDefaults;
    private readonly VisualCppRuntimePrerequisiteService _visualCppRuntime = new();
    private TrustedPackageDownloadService? _downloadService;

    public PCSX2InstallerService(AppPaths paths, InstalledAppService installedApps, MachineDefaultsService machineDefaults)
    {
        _paths = paths;
        _installedApps = installedApps;
        _machineDefaults = machineDefaults;
    }

    public void ConfigureDownloadService(TrustedPackageDownloadService downloadService)
    {
        _downloadService = downloadService ?? throw new ArgumentNullException(nameof(downloadService));
        _visualCppRuntime.ConfigureDownloadService(downloadService);
    }

    string ITrustedPackageInstaller.InstallerId => InstallerId;

    public async Task<PackageHealthSnapshot> InspectAsync(
        PackageOperationContext context,
        CancellationToken cancellationToken = default)
    {
        var grevId = TrustedInstallerSupport.RequireGrevId(context);
        ValidatePackage(context.Package, grevId);
        cancellationToken.ThrowIfCancellationRequested();

        var binaryRoot = _paths.GetProfileAppRoot(grevId, context.Package.App.AppId);
        var executable = Path.Combine(binaryRoot, "pcsx2-qt.exe");
        if (!Directory.Exists(binaryRoot) || !File.Exists(executable))
        {
            return new PackageHealthSnapshot(
                PackageHealthState.RepairRecommended,
                "The PCSX2 registration exists but its profile-owned executable is missing.",
                SupportedVersion);
        }

        if (!_visualCppRuntime.IsInstalled(out var runtimeVersion))
        {
            return new PackageHealthSnapshot(
                PackageHealthState.RepairRecommended,
                "PCSX2 requires the Microsoft Visual C++ x64 runtime, but Grevstation could not detect it. Repair can install the prerequisite and validate PCSX2 startup.",
                SupportedVersion);
        }

        var dataRoot = _paths.GetProfileAppDataRoot(grevId, context.Package.App.AppId);
        if (!Directory.Exists(dataRoot))
        {
            return new PackageHealthSnapshot(
                PackageHealthState.RepairRecommended,
                "PCSX2 binaries exist but the GrevID-owned data folder is missing. Repair can recreate the folder structure without deleting user data.",
                SupportedVersion);
        }

        if (!PortableDataRedirectMatches(binaryRoot, dataRoot))
        {
            return new PackageHealthSnapshot(
                PackageHealthState.RepairRecommended,
                "PCSX2's portable data redirect is missing or points somewhere other than this GrevID's AppData. Repair can recreate it without deleting profile data.",
                SupportedVersion);
        }

        var runtimeSuffix = string.IsNullOrWhiteSpace(runtimeVersion)
            ? string.Empty
            : $" Visual C++ runtime {runtimeVersion} is present.";
        var biosRoot = await _machineDefaults.GetBiosRootAsync(cancellationToken);
        var hasBiosFiles = Directory.Exists(biosRoot) && Directory.EnumerateFiles(biosRoot, "*", SearchOption.TopDirectoryOnly).Any();
        return new PackageHealthSnapshot(
            PackageHealthState.Healthy,
            hasBiosFiles
                ? $"PCSX2 binaries, portable GrevID data redirect and selected machine BIOS folder are present.{runtimeSuffix}"
                : $"PCSX2 is installed and its portable GrevID data redirect is healthy.{runtimeSuffix} Put a BIOS dumped from a PlayStation 2 you own in {biosRoot}, Downloads or a USB stick and Grevstation selects it by itself.",
            SupportedVersion);
    }

    Task ITrustedPackageInstaller.InstallAsync(
        PackageOperationContext context,
        IProgress<PackageInstallProgress>? progress,
        CancellationToken cancellationToken) =>
        InstallAsync(context.Package, TrustedInstallerSupport.RequireGrevId(context), progress, cancellationToken);

    Task ITrustedPackageInstaller.UpdateAsync(
        PackageOperationContext context,
        IProgress<PackageInstallProgress>? progress,
        CancellationToken cancellationToken) =>
        ReplaceBinaryPackageAsync(context.Package, TrustedInstallerSupport.RequireGrevId(context), "Update", progress, cancellationToken);

    Task ITrustedPackageInstaller.RepairAsync(
        PackageOperationContext context,
        IProgress<PackageInstallProgress>? progress,
        CancellationToken cancellationToken) =>
        ReplaceBinaryPackageAsync(context.Package, TrustedInstallerSupport.RequireGrevId(context), "Repair", progress, cancellationToken);

    Task ITrustedPackageInstaller.UninstallAsync(
        PackageOperationContext context,
        IProgress<PackageInstallProgress>? progress,
        CancellationToken cancellationToken) =>
        UninstallAsync(context.Package, TrustedInstallerSupport.RequireGrevId(context), progress, cancellationToken);

    public async Task InstallAsync(
        GrevStorePackageDefinition package,
        string grevId,
        IProgress<PackageInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ValidatePackage(package, grevId);
        _paths.EnsureProfileLayout(grevId);

        await _visualCppRuntime.EnsureInstalledAsync(progress, cancellationToken, grevId);

        var targetRoot = _paths.GetProfileAppRoot(grevId, package.App.AppId);
        if (Directory.Exists(targetRoot) && Directory.EnumerateFileSystemEntries(targetRoot).Any())
        {
            throw new InvalidOperationException(
                "The PCSX2 app folder already contains files. Grevstation will not overwrite an unverified existing folder during a fresh install.");
        }

        var stagingRoot = CreateStagingRoot();
        var archivePath = Path.Combine(stagingRoot, $"pcsx2-v{SupportedVersion}.7z");
        var extractRoot = Path.Combine(stagingRoot, "extract");
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(extractRoot);

        try
        {
            var extractedRoot = await PrepareVerifiedPackageAsync(archivePath, extractRoot, grevId, progress, cancellationToken);

            progress?.Report(new PackageInstallProgress("Install", "Moving verified PCSX2 files into this GrevID profile…", 90));
            TrustedInstallerSupport.MoveExtractedPackage(extractedRoot, targetRoot, "PCSX2");

            progress?.Report(new PackageInstallProgress("Configure", "Creating the GrevID PCSX2 data/BIOS folder and portable redirect…", 94));
            await ConfigurePortableProfileAsync(targetRoot, grevId, cancellationToken);

            progress?.Report(new PackageInstallProgress("Validate", "Starting PCSX2's configuration self-test before registration…", 96));
            await SmokeTestAsync(targetRoot, cancellationToken);

            progress?.Report(new PackageInstallProgress("Configure", "Applying controller-first PCSX2 defaults…", 98));
            await ConfigureControllerFirstDefaultsAsync(grevId, cancellationToken);
            // The setup wizard (where PCSX2 would offer automatic mapping) is skipped, so a fresh
            // install needs the controller bindings too, not only update and repair.
            await EnsureControllerBindingsAsync(grevId, cancellationToken);
            var biosNote = await new SystemFiles.SystemFilesService(_machineDefaults).PrepareEmulatorAsync(
                "pcsx2", targetRoot, _paths.GetProfileAppDataRoot(grevId, "pcsx2"),
                new Progress<string>(message => progress?.Report(new PackageInstallProgress("BIOS", message, 98))),
                cancellationToken);

            progress?.Report(new PackageInstallProgress("Register", "Registering the validated PCSX2 installation with Grevstation…", 99));
            await _installedApps.RegisterInstalledAsync(
                package.App,
                SupportedVersion,
                grevId,
                cancellationToken);

            progress?.Report(new PackageInstallProgress(
                "Complete",
                biosNote is null
                    ? $"PCSX2 {SupportedVersion} is installed, its BIOS is set up and it passed its startup self-test."
                    : $"PCSX2 {SupportedVersion} is installed and passed its startup self-test. {biosNote}",
                100));
        }
        catch
        {
            // A fresh install is registered only after PCSX2 itself passes its startup/config test.
            // Roll back only package binaries; persistent GrevID AppData remains untouched.
            TrustedInstallerSupport.TryDeleteDirectory(targetRoot);
            throw;
        }
        finally
        {
            TrustedInstallerSupport.TryDeleteDirectory(stagingRoot);
        }
    }

    public async Task UninstallAsync(
        GrevStorePackageDefinition package,
        string grevId,
        IProgress<PackageInstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ValidatePackage(package, grevId);

        progress?.Report(new PackageInstallProgress("Uninstall", "Verifying this GrevID-owned PCSX2 installation…", 10));
        var entries = await _installedApps.GetInstalledForUserAsync(grevId, cancellationToken);
        var installed = entries.FirstOrDefault(entry =>
            string.Equals(entry.Manifest.Definition.AppId, package.App.AppId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Manifest.OwnerGrevId, grevId, StringComparison.OrdinalIgnoreCase));

        if (installed is null)
        {
            throw new InvalidOperationException("PCSX2 is not registered as installed for the current Primary GrevID.");
        }

        var targetRoot = _paths.GetProfileAppRoot(grevId, package.App.AppId);
        if (!TrustedInstallerSupport.PathsEqual(installed.BinaryRoot, targetRoot))
        {
            throw new InvalidOperationException("The registered PCSX2 binary path does not match the current GrevID app root. Nothing was removed.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new PackageInstallProgress(
            "Preserve",
            "Preserving this GrevID's PCSX2 BIOS, configuration, memory cards and other AppData…",
            35));

        progress?.Report(new PackageInstallProgress("Uninstall", "Removing only this GrevID's PCSX2 binaries and portable redirect…", 70));
        if (Directory.Exists(targetRoot))
        {
            await Task.Run(() => Directory.Delete(targetRoot, recursive: true), cancellationToken);
        }

        if (Directory.Exists(targetRoot))
        {
            throw new IOException("PCSX2 binary removal did not complete. GrevID AppData was not deleted.");
        }

        progress?.Report(new PackageInstallProgress(
            "Complete",
            "PCSX2 binaries were removed. This GrevID's BIOS, configuration, memory cards and other PCSX2 AppData were preserved for a future reinstall.",
            100));
    }

    private async Task ReplaceBinaryPackageAsync(
        GrevStorePackageDefinition package,
        string grevId,
        string operation,
        IProgress<PackageInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        ValidatePackage(package, grevId);
        _paths.EnsureProfileLayout(grevId);
        EnsurePersistentDataRoot(grevId);

        await _visualCppRuntime.EnsureInstalledAsync(progress, cancellationToken, grevId);

        var targetRoot = _paths.GetProfileAppRoot(grevId, package.App.AppId);
        var backupRoot = targetRoot + $".grev-backup-{Guid.NewGuid():N}";
        var stagingRoot = CreateStagingRoot();
        var archivePath = Path.Combine(stagingRoot, $"pcsx2-v{SupportedVersion}.7z");
        var extractRoot = Path.Combine(stagingRoot, "extract");
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(extractRoot);

        var oldRootMoved = false;
        try
        {
            progress?.Report(new PackageInstallProgress(
                operation,
                "Keeping GrevID PCSX2 AppData separate while preparing replacement binaries…",
                6));

            var extractedRoot = await PrepareVerifiedPackageAsync(archivePath, extractRoot, grevId, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new PackageInstallProgress(operation, "Swapping the verified PCSX2 binary package…", 90));
            if (Directory.Exists(targetRoot))
            {
                Directory.Move(targetRoot, backupRoot);
                oldRootMoved = true;
            }

            Directory.Move(extractedRoot, targetRoot);
            var configExisted = File.Exists(ConfigPath(_paths.GetProfileAppDataRoot(grevId, "pcsx2")));
            await ConfigurePortableProfileAsync(targetRoot, grevId, cancellationToken);

            progress?.Report(new PackageInstallProgress("Validate", "Starting PCSX2's configuration self-test…", 96));
            await SmokeTestAsync(targetRoot, cancellationToken);
            if (!configExisted)
            {
                await ConfigureControllerFirstDefaultsAsync(grevId, cancellationToken);
            }
            await EnsureControllerBindingsAsync(grevId, cancellationToken);
            await new SystemFiles.SystemFilesService(_machineDefaults).PrepareEmulatorAsync(
                "pcsx2", targetRoot, _paths.GetProfileAppDataRoot(grevId, "pcsx2"), null, cancellationToken);

            await _installedApps.RegisterInstalledAsync(
                package.App,
                SupportedVersion,
                grevId,
                cancellationToken);

            TrustedInstallerSupport.TryDeleteDirectory(backupRoot);
            oldRootMoved = false;
            progress?.Report(new PackageInstallProgress(
                "Complete",
                $"PCSX2 {SupportedVersion} {operation.ToLowerInvariant()} completed and passed its startup self-test. GrevID BIOS/configuration/application data were preserved.",
                100));
        }
        catch
        {
            // Do not commit replacement binaries which cannot actually start. Restore the previous
            // package root whenever one existed; persistent GrevID AppData is never rolled back.
            TrustedInstallerSupport.TryDeleteDirectory(targetRoot);
            if (oldRootMoved && Directory.Exists(backupRoot) && !Directory.Exists(targetRoot))
            {
                Directory.Move(backupRoot, targetRoot);
                oldRootMoved = false;
            }
            throw;
        }
        finally
        {
            TrustedInstallerSupport.TryDeleteDirectory(stagingRoot);
            if (!oldRootMoved)
            {
                TrustedInstallerSupport.TryDeleteDirectory(backupRoot);
            }
        }
    }

    private async Task<string> PrepareVerifiedPackageAsync(
        string archivePath,
        string extractRoot,
        string grevId,
        IProgress<PackageInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new PackageInstallProgress("Download", $"Downloading PCSX2 Stable {SupportedVersion}…", 6));
        await TrustedInstallerSupport.DownloadArchiveAsync(
            Http,
            _downloadService,
            InstallerId,
            $"PCSX2 {SupportedVersion}",
            ArchiveUri,
            $"pcsx2-v{SupportedVersion}.7z",
            grevId,
            archivePath,
            progress,
            progressStart: 6,
            progressEnd: 70,
            "PCSX2",
            cancellationToken);

        progress?.Report(new PackageInstallProgress("Verify", "Verifying the official release SHA-256…", 72));
        await TrustedInstallerSupport.VerifySha256Async(archivePath, SupportedArchiveSha256, "PCSX2", cancellationToken);

        progress?.Report(new PackageInstallProgress("Extract", "Checking archive paths before extraction…", 76));
        await TrustedInstallerSupport.ValidateArchiveEntriesAsync(archivePath, "PCSX2", cancellationToken);

        progress?.Report(new PackageInstallProgress("Extract", "Extracting the complete PCSX2 portable package…", 80));
        await TrustedInstallerSupport.ExtractArchiveAsync(archivePath, extractRoot, "PCSX2", cancellationToken);

        var extractedRoot = FindExtractedPCSX2Root(extractRoot);
        if (!File.Exists(Path.Combine(extractedRoot, "pcsx2-qt.exe")))
        {
            throw new InvalidDataException("The verified PCSX2 archive did not contain pcsx2-qt.exe in the expected package layout.");
        }

        return extractedRoot;
    }

    private void EnsurePersistentDataRoot(string grevId)
    {
        var dataRoot = _paths.GetProfileAppDataRoot(grevId, "pcsx2");
        Directory.CreateDirectory(dataRoot);
    }

    private async Task ConfigurePortableProfileAsync(string binaryRoot, string grevId, CancellationToken cancellationToken)
    {
        EnsurePersistentDataRoot(grevId);

        var dataRoot = _paths.GetProfileAppDataRoot(grevId, "pcsx2");
        var relativeDataRoot = Path.GetRelativePath(binaryRoot, dataRoot);
        if (string.IsNullOrWhiteSpace(relativeDataRoot) || Path.IsPathRooted(relativeDataRoot))
        {
            throw new InvalidOperationException("Grevstation could not create a safe relative PCSX2 portable data path for this GrevID.");
        }

        var resolved = Path.GetFullPath(Path.Combine(binaryRoot, relativeDataRoot));
        if (!TrustedInstallerSupport.PathsEqual(resolved, dataRoot))
        {
            throw new InvalidOperationException("The generated PCSX2 portable data redirect does not resolve to this GrevID's AppData root.");
        }

        Directory.CreateDirectory(binaryRoot);
        File.WriteAllText(
            Path.Combine(binaryRoot, "portable.txt"),
            relativeDataRoot,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    }

    /// <summary>
    /// Where PCSX2 (2.x) keeps its settings: the inis folder inside its data root, which for
    /// Grevstation is the GrevID's AppData\pcsx2 (via portable.txt). Not the data root itself.
    /// </summary>
    internal static string ConfigPath(string dataRoot) => Path.Combine(dataRoot, "inis", "PCSX2.ini");

    /// <summary>
    /// Applies settings only after PCSX2's own -testconfig pass has generated a complete,
    /// version-correct configuration. The key names and repeated-value list format are PCSX2's
    /// native settings contract: Folders/Bios, GameList/RecursivePaths and the UI startup flags.
    /// Existing profiles are not overwritten during update/repair.
    /// </summary>
    private async Task ConfigureControllerFirstDefaultsAsync(string grevId, CancellationToken cancellationToken)
    {
        var dataRoot = _paths.GetProfileAppDataRoot(grevId, "pcsx2");
        var iniPath = ConfigPath(dataRoot);
        if (!File.Exists(iniPath))
        {
            throw new InvalidDataException($"PCSX2 completed its self-test without creating {Path.GetRelativePath(dataRoot, iniPath)}.");
        }

        var biosRoot = await _machineDefaults.GetBiosRootAsync(cancellationToken);
        var gamesRoot = await _machineDefaults.GetGamesRootAsync(cancellationToken);
        Directory.CreateDirectory(biosRoot);
        Directory.CreateDirectory(gamesRoot);

        var lines = (await File.ReadAllLinesAsync(iniPath, cancellationToken)).ToList();
        UpsertIniValue(lines, "Folders", "Bios", biosRoot);
        AddIniListValue(lines, "GameList", "RecursivePaths", gamesRoot);
        UpsertIniValue(lines, "UI", "SetupWizardIncomplete", "false");
        UpsertIniValue(lines, "UI", "StartBigPictureMode", "true");
        UpsertIniValue(lines, "UI", "StartFullscreen", "true");
        await File.WriteAllLinesAsync(iniPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
    }

    // PCSX2's own automatic-mapping output for the first SDL game controller (DualShock 2 bind
    // names from PadDualshock2, SDL setting names from SDLInputSource). Grevstation skips PCSX2's
    // setup wizard, which is where that automatic mapping would otherwise be offered.
    internal static readonly (string Bind, string Source)[] SdlPadBindings =
    [
        ("Up", "SDL-0/DPadUp"), ("Right", "SDL-0/DPadRight"), ("Down", "SDL-0/DPadDown"), ("Left", "SDL-0/DPadLeft"),
        ("Triangle", "SDL-0/FaceNorth"), ("Circle", "SDL-0/FaceEast"), ("Cross", "SDL-0/FaceSouth"), ("Square", "SDL-0/FaceWest"),
        ("Select", "SDL-0/Back"), ("Start", "SDL-0/Start"),
        ("L1", "SDL-0/LeftShoulder"), ("L2", "SDL-0/+LeftTrigger"), ("R1", "SDL-0/RightShoulder"), ("R2", "SDL-0/+RightTrigger"),
        ("L3", "SDL-0/LeftStick"), ("R3", "SDL-0/RightStick"),
        ("LUp", "SDL-0/-LeftY"), ("LRight", "SDL-0/+LeftX"), ("LDown", "SDL-0/+LeftY"), ("LLeft", "SDL-0/-LeftX"),
        ("RUp", "SDL-0/-RightY"), ("RRight", "SDL-0/+RightX"), ("RDown", "SDL-0/+RightY"), ("RLeft", "SDL-0/-RightX"),
        ("LargeMotor", "SDL-0/LargeMotor"), ("SmallMotor", "SDL-0/SmallMotor")
    ];

    /// <summary>
    /// Gives PCSX2's first pad native controller bindings when it has none yet. They are added as
    /// extra bindings next to the keyboard defaults (PCSX2 reads repeated keys as alternatives),
    /// and a pad someone already mapped to any controller is left exactly as it is.
    /// </summary>
    private async Task EnsureControllerBindingsAsync(string grevId, CancellationToken cancellationToken)
    {
        var iniPath = ConfigPath(_paths.GetProfileAppDataRoot(grevId, "pcsx2"));
        if (!File.Exists(iniPath)) return;
        var lines = (await File.ReadAllLinesAsync(iniPath, cancellationToken)).ToList();
        if (!AddSdlPadBindings(lines)) return;
        await File.WriteAllLinesAsync(iniPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
    }

    internal static bool AddSdlPadBindings(List<string> lines)
    {
        var (start, end) = FindIniSection(lines, "Pad1");
        if (start >= 0 && lines.Skip(start + 1).Take(end - start - 1).Any(line =>
                line.Contains("SDL-", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("XInput-", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("DInput-", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        UpsertIniValue(lines, "InputSources", "SDL", "true");
        UpsertIniValue(lines, "Pad1", "Type", "DualShock2");
        (start, end) = FindIniSection(lines, "Pad1");
        var additions = SdlPadBindings.Select(binding => $"{binding.Bind} = {binding.Source}").ToArray();
        lines.InsertRange(end, additions);
        return true;
    }

    internal static void UpsertIniValue(List<string> lines, string section, string key, string value)
    {
        var (start, end) = FindIniSection(lines, section);
        if (start < 0)
        {
            if (lines.Count > 0 && lines[^1].Length > 0) lines.Add(string.Empty);
            lines.Add($"[{section}]");
            lines.Add($"{key}={value}");
            return;
        }

        for (var index = start + 1; index < end; index++)
        {
            var separator = lines[index].IndexOf('=');
            if (separator < 0 || !string.Equals(lines[index][..separator].Trim(), key, StringComparison.OrdinalIgnoreCase)) continue;
            lines[index] = $"{key}={value}";
            return;
        }

        lines.Insert(end, $"{key}={value}");
    }

    internal static void AddIniListValue(List<string> lines, string section, string key, string value)
    {
        var (start, end) = FindIniSection(lines, section);
        if (start < 0)
        {
            if (lines.Count > 0 && lines[^1].Length > 0) lines.Add(string.Empty);
            lines.Add($"[{section}]");
            lines.Add($"{key}={value}");
            return;
        }

        for (var index = start + 1; index < end; index++)
        {
            var separator = lines[index].IndexOf('=');
            if (separator < 0 || !string.Equals(lines[index][..separator].Trim(), key, StringComparison.OrdinalIgnoreCase)) continue;
            if (TrustedInstallerSupport.PathsEqual(lines[index][(separator + 1)..].Trim(), value)) return;
        }

        lines.Insert(end, $"{key}={value}");
    }

    private static (int Start, int End) FindIniSection(IReadOnlyList<string> lines, string section)
    {
        var header = $"[{section}]";
        for (var index = 0; index < lines.Count; index++)
        {
            if (!string.Equals(lines[index].Trim(), header, StringComparison.OrdinalIgnoreCase)) continue;
            var end = index + 1;
            while (end < lines.Count && !lines[end].TrimStart().StartsWith('[')) end++;
            return (index, end);
        }

        return (-1, -1);
    }

    private static bool PortableDataRedirectMatches(string binaryRoot, string dataRoot)
    {
        var portableFile = Path.Combine(binaryRoot, "portable.txt");
        if (!File.Exists(portableFile))
        {
            return false;
        }

        try
        {
            var configured = File.ReadAllText(portableFile).Trim();
            if (string.IsNullOrWhiteSpace(configured))
            {
                return false;
            }

            var resolved = Path.GetFullPath(Path.Combine(binaryRoot, configured));
            return TrustedInstallerSupport.PathsEqual(resolved, dataRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static async Task SmokeTestAsync(
        string binaryRoot,
        CancellationToken cancellationToken)
    {
        var executable = Path.Combine(binaryRoot, "pcsx2-qt.exe");
        if (!File.Exists(executable))
        {
            throw new InvalidDataException("PCSX2 startup validation could not find pcsx2-qt.exe.");
        }

        if (!File.Exists(Path.Combine(binaryRoot, "portable.txt")))
        {
            throw new InvalidDataException("PCSX2 startup validation could not find the Grevstation portable data redirect.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = binaryRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-testconfig");

        Process process;
        try
        {
            process = Process.Start(startInfo)
                      ?? throw new InvalidOperationException("Windows could not start PCSX2 for its startup self-test.");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"PCSX2 could not start during Grevstation's startup self-test: {ex.Message}",
                ex);
        }

        using (process)
        {
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new InvalidOperationException(
                    "PCSX2 did not complete its startup self-test within 30 seconds. Grevstation did not accept the replacement as healthy.");
            }

            var standardOutput = await outputTask;
            var standardError = await errorTask;
            if (process.ExitCode == 0)
            {
                return;
            }

            throw new InvalidOperationException(BuildSmokeTestFailure(process.ExitCode, standardError, standardOutput));
        }
    }

    private static string BuildSmokeTestFailure(int exitCode, string standardError, string standardOutput)
    {
        var unsignedCode = unchecked((uint)exitCode);
        var explanation = unsignedCode switch
        {
            0xC0000135 => "Windows reported a missing DLL. The Microsoft Visual C++ x64 runtime or another required PCSX2 runtime component is unavailable.",
            0xC000007B => "Windows reported an invalid/incompatible executable or DLL architecture.",
            0xC0000142 => "Windows reported that a required DLL could not initialize.",
            _ => $"PCSX2 returned exit code {exitCode} (0x{unsignedCode:X8})."
        };

        var details = string.Join(
            " ",
            new[] { standardError.Trim(), standardOutput.Trim() }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        if (details.Length > 700)
        {
            details = details[..700];
        }

        return string.IsNullOrWhiteSpace(details)
            ? $"PCSX2 startup self-test failed. {explanation}"
            : $"PCSX2 startup self-test failed. {explanation} {details}";
    }

    private static void ValidatePackage(GrevStorePackageDefinition package, string grevId)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (!string.Equals(package.InstallerId, InstallerId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(package.App.AppId, "pcsx2", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The PCSX2 installer can only manage the trusted PCSX2 package.");
        }

        if (!package.IsProfileInstall)
        {
            throw new InvalidOperationException("PCSX2 must be managed as a Profile App.");
        }

        if (string.IsNullOrWhiteSpace(grevId))
        {
            throw new InvalidOperationException("A persistent Primary GrevID is required to manage PCSX2.");
        }
    }

    private static string CreateStagingRoot() => Path.Combine(
        Path.GetTempPath(),
        "Grevstation",
        "Installers",
        "pcsx2",
        Guid.NewGuid().ToString("N"));

    private static string FindExtractedPCSX2Root(string extractRoot)
    {
        if (File.Exists(Path.Combine(extractRoot, "pcsx2-qt.exe")))
        {
            return extractRoot;
        }

        var candidates = Directory
            .EnumerateFiles(extractRoot, "pcsx2-qt.exe", SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return candidates.Length == 1
            ? candidates[0]!
            : throw new InvalidDataException("PCSX2 package layout was not recognised safely.");
    }
}
