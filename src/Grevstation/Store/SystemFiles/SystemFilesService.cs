using System.Diagnostics;
using System.IO;
using System.Text;
using Grevstation.Storage;

namespace Grevstation.Store.SystemFiles;

public sealed record SystemFilesReport(IReadOnlyList<string> Copied, IReadOnlyList<SystemFileKind> Available)
{
    public static readonly SystemFilesReport Empty = new([], []);
}

/// <summary>
/// Gathers console system files the player already owns into the shared BIOS folder, and sets
/// each emulator up with them so nobody has to pick a BIOS, install firmware or copy keys by hand:
/// PCSX2 gets its BIOS selected, RPCS3 and Vita3K get firmware installed from Sony's .PUP files,
/// xemu gets its boot ROM, flash and hard disk set, and Cemu and Azahar get their key files.
/// It never downloads system files: it only looks in the BIOS folder, the usual download and
/// emulator folders on this PC, and removable drives.
/// </summary>
public sealed class SystemFilesService
{
    private const int DeepScanDepth = 3;
    private const long MaximumCopyBytes = 16L * 1024 * 1024 * 1024;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly MachineDefaultsService _machineDefaults;

    public SystemFilesService(MachineDefaultsService machineDefaults) => _machineDefaults = machineDefaults;

    /// <summary>Which system files each emulator can use.</summary>
    public static IReadOnlyList<SystemFileKind> KindsFor(string appId) => appId.ToLowerInvariant() switch
    {
        "pcsx2" => [SystemFileKind.PlayStation2Bios],
        "rpcs3" => [SystemFileKind.PlayStation3Firmware],
        "vita3k" => [SystemFileKind.VitaFirmware, SystemFileKind.VitaFontFirmware],
        "xemu" => [SystemFileKind.XboxBootRom, SystemFileKind.XboxFlashRom, SystemFileKind.XboxHardDisk],
        "cemu" => [SystemFileKind.WiiUKeys],
        "azahar" => [SystemFileKind.Nintendo3DSKeys],
        "retroarch" => [SystemFileKind.RetroArchBios],
        _ => []
    };

    /// <summary>The places looked in by a deep scan, besides the BIOS folder itself.</summary>
    public static IEnumerable<string> DeepScanRoots()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] candidates =
        [
            Path.Combine(profile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            documents,
            Path.Combine(documents, "PCSX2", "bios"),
            Path.Combine(appData, "PCSX2", "bios"),
            Path.Combine(appData, "RetroArch", "system"),
            Path.Combine(appData, "xemu", "xemu"),
            Path.Combine(localAppData, "Programs", "RetroArch", "system"),
            @"C:\RetroArch-Win64\system"
        ];
        foreach (var candidate in candidates.Where(Directory.Exists)) yield return candidate;
        foreach (var root in RemovableDriveRoots()) yield return root;
    }

    public static IReadOnlyList<string> RemovableDriveRoots() =>
        SafeDrives().Where(d => d.DriveType == DriveType.Removable).Select(d => d.RootDirectory.FullName).ToArray();

    /// <summary>Copies recognised system files from the given folders (for example a USB stick just plugged in).</summary>
    public async Task<SystemFilesReport> CollectFromAsync(IReadOnlyList<string> roots, CancellationToken cancellationToken = default)
    {
        if (roots.Count == 0) return SystemFilesReport.Empty;
        var biosRoot = await _machineDefaults.GetBiosRootAsync(cancellationToken);
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => Collect(biosRoot, roots, null, cancellationToken), cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static IEnumerable<DriveInfo> SafeDrives()
    {
        try { return DriveInfo.GetDrives().Where(d => d.IsReady).ToArray(); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Copies recognised system files into the BIOS folder. A quick pass looks only in the BIOS
    /// folder; a deep pass also looks in Downloads, Desktop, Documents, old emulator folders and
    /// removable drives. Files already in the BIOS folder are never duplicated.
    /// </summary>
    public async Task<SystemFilesReport> CollectAsync(bool deepScan, IReadOnlyCollection<SystemFileKind>? wanted = null,
        CancellationToken cancellationToken = default)
    {
        var biosRoot = await _machineDefaults.GetBiosRootAsync(cancellationToken);
        Directory.CreateDirectory(biosRoot);
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() => Collect(biosRoot, deepScan ? DeepScanRoots().ToArray() : [], wanted, cancellationToken), cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    internal static SystemFilesReport Collect(string biosRoot, IReadOnlyList<string> extraRoots,
        IReadOnlyCollection<SystemFileKind>? wanted, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(biosRoot);
        var available = new HashSet<SystemFileKind>();
        foreach (var file in Enumerate(biosRoot, 2, cancellationToken))
            if (SystemFileIdentifier.Identify(file) is { } kind) available.Add(kind);

        var copied = new List<string>();
        foreach (var root in extraRoots)
        {
            if (IsSameOrInside(root, biosRoot)) continue;
            foreach (var file in Enumerate(root, DeepScanDepth, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (SystemFileIdentifier.Identify(file) is not { } kind) continue;
                if (wanted is not null && !wanted.Contains(kind)) continue;
                // One firmware or key file is enough; BIOS images can differ by region, so keep each.
                if (kind is not (SystemFileKind.PlayStation2Bios or SystemFileKind.XboxFlashRom or SystemFileKind.RetroArchBios) && available.Contains(kind)) continue;
                var target = Path.Combine(biosRoot, SystemFileIdentifier.TargetFileName(kind, Path.GetFileName(file)));
                try
                {
                    var source = new FileInfo(file);
                    if (source.Length > MaximumCopyBytes) continue;
                    if (File.Exists(target) && new FileInfo(target).Length == source.Length) { available.Add(kind); continue; }
                    if (File.Exists(target) && kind == SystemFileKind.RetroArchBios) { available.Add(kind); continue; } // cores need the exact name
                    if (File.Exists(target)) target = Path.Combine(biosRoot, Path.GetFileNameWithoutExtension(target) + "-" + source.Length + Path.GetExtension(target));
                    if (File.Exists(target)) { available.Add(kind); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target + ".copying", overwrite: true);
                    File.Move(target + ".copying", target);
                    copied.Add(Path.GetFileName(target));
                    available.Add(kind);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A busy or unreadable file is skipped; the next scan tries again.
                }
            }
        }

        return new SystemFilesReport(copied, available.ToArray());
    }

    private static IEnumerable<string> Enumerate(string root, int depth, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = depth,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint | FileAttributes.Offline
        };
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(root, "*", options); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { yield break; }
        using var enumerator = files.GetEnumerator();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string current;
            try
            {
                if (!enumerator.MoveNext()) yield break;
                current = enumerator.Current;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
            yield return current;
        }
    }

    private static bool IsSameOrInside(string path, string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return full.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
               full.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> FindInBios(string biosRoot, SystemFileKind kind) =>
        Directory.Exists(biosRoot)
            ? Enumerate(biosRoot, 2, CancellationToken.None)
                .Where(file => SystemFileIdentifier.Identify(file) == kind)
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : [];

    /// <summary>
    /// Sets an installed emulator up with the system files in the BIOS folder (collecting them
    /// first, deep-scanning when something is still missing). Returns null when the emulator is
    /// ready, or a message saying exactly which file is still needed.
    /// </summary>
    public async Task<string?> PrepareEmulatorAsync(string appId, string binaryRoot, string dataRoot,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var kinds = KindsFor(appId);
        if (kinds.Count == 0) return null;
        var biosRoot = await _machineDefaults.GetBiosRootAsync(cancellationToken);
        if (NeedsFiles(appId, binaryRoot, dataRoot, biosRoot))
        {
            progress?.Report("Looking for your system files…");
            await CollectAsync(deepScan: true, kinds, cancellationToken);
        }

        return appId.ToLowerInvariant() switch
        {
            "pcsx2" => PreparePcsx2(dataRoot, biosRoot),
            "rpcs3" => await PrepareRpcs3Async(binaryRoot, biosRoot, progress, cancellationToken),
            "vita3k" => await PrepareVita3KAsync(binaryRoot, dataRoot, biosRoot, progress, cancellationToken),
            "xemu" => PrepareXemu(binaryRoot, biosRoot),
            "cemu" => CopyKeyFile(biosRoot, SystemFileKind.WiiUKeys, Path.Combine(binaryRoot, "keys.txt")),
            "azahar" => CopyKeyFile(biosRoot, SystemFileKind.Nintendo3DSKeys, Path.Combine(binaryRoot, "user", "sysdata", "aes_keys.txt")),
            _ => null
        };
    }

    private static bool NeedsFiles(string appId, string binaryRoot, string dataRoot, string biosRoot) => appId.ToLowerInvariant() switch
    {
        "pcsx2" => ConfiguredPcsx2Bios(dataRoot, Grevstation.Store.Installers.PCSX2InstallerService.ConfigPath(dataRoot)) is null &&
                   FindInBios(biosRoot, SystemFileKind.PlayStation2Bios).Count == 0,
        "rpcs3" => !Directory.Exists(Path.Combine(binaryRoot, "dev_flash", "vsh")) && FindInBios(biosRoot, SystemFileKind.PlayStation3Firmware).Count == 0,
        "vita3k" => !Directory.Exists(Path.Combine(dataRoot, "vs0")) && FindInBios(biosRoot, SystemFileKind.VitaFirmware).Count == 0,
        "xemu" => !StandaloneEmulatorReadiness.Inspect("xemu", binaryRoot, dataRoot, biosRoot).IsReady &&
                  (FindInBios(biosRoot, SystemFileKind.XboxBootRom).Count == 0 || FindInBios(biosRoot, SystemFileKind.XboxFlashRom).Count == 0 ||
                   FindInBios(biosRoot, SystemFileKind.XboxHardDisk).Count == 0),
        // Keys are optional (only encrypted dumps need them), so never deep-scan just for them.
        _ => false
    };

    // ---- PCSX2: select a BIOS so it boots straight into the game. ----

    internal static string? PreparePcsx2(string dataRoot, string biosRoot)
    {
        var iniPath = Grevstation.Store.Installers.PCSX2InstallerService.ConfigPath(dataRoot);
        DisableShutdownConfirmationOnce(dataRoot, iniPath);
        if (ConfiguredPcsx2Bios(dataRoot, iniPath) is not null) return null; // the player's own working setup stands

        var bioses = FindInBios(biosRoot, SystemFileKind.PlayStation2Bios);
        if (bioses.Count == 0)
            return $"PCSX2 needs a BIOS dumped from a PlayStation 2 you own. Put it in {biosRoot} (or in Downloads, or on a USB stick) and Grevstation sets it up by itself.";

        if (!File.Exists(iniPath)) return null;
        var lines = File.ReadAllLines(iniPath).ToList();
        var current = IniFile.Get(lines, "Filenames", "BIOS");
        var changed = IniFile.Set(lines, "Folders", "Bios", biosRoot);
        if (string.IsNullOrWhiteSpace(current) || !File.Exists(Path.Combine(biosRoot, current)))
            changed |= IniFile.Set(lines, "Filenames", "BIOS", Path.GetFileName(PreferredBios(bioses)));
        if (changed) File.WriteAllLines(iniPath, lines, new UTF8Encoding(false));
        return null;
    }

    /// <summary>
    /// Grevstation closes a PS2 game by asking PCSX2 to quit; PCSX2's "shut down the virtual
    /// machine?" question would sit there until the game is force-closed. Switched off once per
    /// profile (a marker file records it), so a player who turns it back on keeps it.
    /// </summary>
    internal static void DisableShutdownConfirmationOnce(string dataRoot, string iniPath)
    {
        var marker = Path.Combine(dataRoot, "grevstation-confirm-shutdown.applied");
        if (File.Exists(marker) || !File.Exists(iniPath)) return;
        var lines = File.ReadAllLines(iniPath).ToList();
        if (IniFile.Set(lines, "UI", "ConfirmShutdown", "false")) File.WriteAllLines(iniPath, lines, new UTF8Encoding(false));
        File.WriteAllText(marker, "PCSX2 shutdown confirmation switched off by Grevstation.");
    }

    /// <summary>The BIOS PCSX2 is already set to use, if that file really exists (relative folders are inside dataRoot).</summary>
    internal static string? ConfiguredPcsx2Bios(string dataRoot, string iniPath)
    {
        if (!File.Exists(iniPath)) return null;
        var lines = File.ReadAllLines(iniPath).ToList();
        var folder = IniFile.Get(lines, "Folders", "Bios");
        var file = IniFile.Get(lines, "Filenames", "BIOS");
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(file)) return null;
        try
        {
            var path = Path.Combine(Path.IsPathRooted(folder) ? folder : Path.Combine(dataRoot, folder), file);
            return File.Exists(path) ? path : null;
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Prefers a USA (SCPH-xxxx1) or Europe (xxxx2) BIOS, then the newest-looking one.</summary>
    internal static string PreferredBios(IReadOnlyList<string> bioses) =>
        bioses.OrderByDescending(path =>
            {
                var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
                var digits = new string(name.Where(char.IsDigit).ToArray());
                var region = digits.Length >= 5 ? digits[4] : ' ';
                return region switch { '1' => 3, '2' => 2, '0' => 1, _ => 0 };
            })
            .ThenByDescending(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .First();

    // ---- RPCS3: install PS3 firmware from PS3UPDAT.PUP. ----

    private static async Task<string?> PrepareRpcs3Async(string binaryRoot, string biosRoot, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var vsh = Path.Combine(binaryRoot, "dev_flash", "vsh");
        if (Directory.Exists(vsh)) return null;
        var firmware = FindInBios(biosRoot, SystemFileKind.PlayStation3Firmware).FirstOrDefault();
        if (firmware is null)
            return $"RPCS3 needs Sony's PlayStation 3 system software (PS3UPDAT.PUP, free from playstation.com). Put it in {biosRoot} (or in Downloads, or on a USB stick) and Grevstation installs it by itself.";

        var executable = Path.Combine(binaryRoot, "rpcs3.exe");
        if (!File.Exists(executable)) return "RPCS3 is missing its executable. Repair it from Grev Store.";
        progress?.Report("Installing PlayStation 3 system software (a few minutes, one time only)…");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = binaryRoot };
        start.ArgumentList.Add("--installfw");
        start.ArgumentList.Add(firmware);
        using var process = Process.Start(start);
        if (process is null) return "Windows did not start RPCS3 to install the firmware.";

        // RPCS3 shows a "firmware installed" box when done instead of exiting. Wait until the
        // firmware folder exists and has stopped changing, then close RPCS3.
        var stableSeconds = 0;
        var lastCount = -1;
        var deadline = DateTime.UtcNow.AddMinutes(15);
        while (DateTime.UtcNow < deadline && !process.HasExited)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            var count = Directory.Exists(Path.Combine(vsh, "module"))
                ? Directory.EnumerateFiles(Path.Combine(binaryRoot, "dev_flash"), "*", SearchOption.AllDirectories).Count()
                : 0;
            stableSeconds = count > 200 && count == lastCount ? stableSeconds + 1 : 0;
            lastCount = count;
            if (stableSeconds >= 10) break;
        }

        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        return Directory.Exists(Path.Combine(vsh, "module"))
            ? null
            : "RPCS3 could not install the PlayStation 3 firmware from " + Path.GetFileName(firmware) + ". Check it's the official PS3UPDAT.PUP, then try again.";
    }

    // ---- Vita3K: install firmware (and the font package) with --firmware, which installs and quits. ----

    private static async Task<string?> PrepareVita3KAsync(string binaryRoot, string dataRoot, string biosRoot, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (Directory.Exists(Path.Combine(dataRoot, "vs0"))) return null;
        var firmware = FindInBios(biosRoot, SystemFileKind.VitaFirmware).FirstOrDefault();
        if (firmware is null)
            return $"Vita3K needs Sony's PlayStation Vita system software (PSVUPDAT.PUP, free from playstation.com). Put it in {biosRoot} (or in Downloads, or on a USB stick) and Grevstation installs it by itself.";

        var executable = Path.Combine(binaryRoot, "Vita3K.exe");
        if (!File.Exists(executable)) return "Vita3K is missing its executable. Repair it from Grev Store.";
        progress?.Report("Installing PlayStation Vita system software (one time only)…");
        foreach (var package in new[] { firmware }.Concat(FindInBios(biosRoot, SystemFileKind.VitaFontFirmware).Take(1)))
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = binaryRoot };
            start.ArgumentList.Add("--pref-path");
            start.ArgumentList.Add(dataRoot);
            start.ArgumentList.Add("--firmware");
            start.ArgumentList.Add(package);
            using var process = Process.Start(start);
            if (process is null) continue;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            }
        }

        return Directory.Exists(Path.Combine(dataRoot, "vs0"))
            ? null
            : "Vita3K could not install the firmware from " + Path.GetFileName(firmware) + ". Check it's the official PSVUPDAT.PUP, then try again.";
    }

    // ---- xemu: point [sys.files] at the boot ROM, flash ROM and hard disk image. ----

    internal static string? PrepareXemu(string binaryRoot, string biosRoot)
    {
        var configPath = Path.Combine(binaryRoot, "xemu.toml");
        var lines = File.Exists(configPath) ? File.ReadAllLines(configPath).ToList() : [];
        var changed = false;
        foreach (var (key, kind) in new[]
                 {
                     ("bootrom_path", SystemFileKind.XboxBootRom),
                     ("flashrom_path", SystemFileKind.XboxFlashRom),
                     ("hdd_path", SystemFileKind.XboxHardDisk)
                 })
        {
            var existing = TomlFile.Get(lines, "sys.files", key);
            if (!string.IsNullOrWhiteSpace(existing) && File.Exists(existing)) continue;
            var found = FindInBios(biosRoot, kind).FirstOrDefault();
            if (found is null) continue;
            TomlFile.Set(lines, "sys.files", key, found);
            changed = true;
        }

        if (changed) File.WriteAllLines(configPath, lines, new UTF8Encoding(false));
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(TomlFile.Get(lines, "sys.files", "bootrom_path"))) missing.Add("MCPX boot ROM (mcpx_1.0.bin)");
        if (string.IsNullOrWhiteSpace(TomlFile.Get(lines, "sys.files", "flashrom_path"))) missing.Add("flash BIOS (for example Complex_4627.bin)");
        if (string.IsNullOrWhiteSpace(TomlFile.Get(lines, "sys.files", "hdd_path"))) missing.Add("Xbox hard disk image (.qcow2)");
        return missing.Count == 0
            ? null
            : $"xemu still needs your own {string.Join(", ", missing)}. Put them in {biosRoot} (or in Downloads, or on a USB stick) and Grevstation sets them up by itself.";
    }

    private static string? CopyKeyFile(string biosRoot, SystemFileKind kind, string target)
    {
        if (File.Exists(target)) return null;
        var source = FindInBios(biosRoot, kind).FirstOrDefault();
        if (source is null) return null; // Optional: only encrypted dumps need keys.
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target);
        return null;
    }
}

/// <summary>Minimal INI editing that keeps everything it doesn't touch exactly as it was.</summary>
internal static class IniFile
{
    public static string? Get(List<string> lines, string section, string key)
    {
        var (start, end) = Find(lines, section);
        if (start < 0) return null;
        for (var index = start + 1; index < end; index++)
            if (TrySplit(lines[index], out var k, out var v) && k.Equals(key, StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }

    public static bool Set(List<string> lines, string section, string key, string value)
    {
        var (start, end) = Find(lines, section);
        if (start < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add($"[{section}]");
            lines.Add($"{key} = {value}");
            return true;
        }

        for (var index = start + 1; index < end; index++)
        {
            if (!TrySplit(lines[index], out var k, out var v) || !k.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (v == value) return false;
            lines[index] = $"{key} = {value}";
            return true;
        }

        var insertAt = end;
        while (insertAt > start + 1 && lines[insertAt - 1].Trim().Length == 0) insertAt--;
        lines.Insert(insertAt, $"{key} = {value}");
        return true;
    }

    private static (int Start, int End) Find(List<string> lines, string section)
    {
        var start = lines.FindIndex(line => line.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase));
        if (start < 0) return (-1, -1);
        var end = lines.FindIndex(start + 1, line => line.TrimStart().StartsWith('['));
        return (start, end < 0 ? lines.Count : end);
    }

    private static bool TrySplit(string line, out string key, out string value)
    {
        var separator = line.IndexOf('=');
        key = separator > 0 ? line[..separator].Trim() : "";
        value = separator > 0 ? line[(separator + 1)..].Trim() : "";
        return separator > 0 && !line.TrimStart().StartsWith(';') && !line.TrimStart().StartsWith('#');
    }
}

/// <summary>Just enough TOML for xemu.toml: string keys inside [table] headers.</summary>
internal static class TomlFile
{
    public static string? Get(List<string> lines, string table, string key)
    {
        var (start, end) = Find(lines, table);
        if (start < 0) return null;
        for (var index = start + 1; index < end; index++)
        {
            var line = lines[index].Trim();
            if (line.StartsWith('#')) continue;
            var separator = line.IndexOf('=');
            if (separator <= 0 || !line[..separator].Trim().Equals(key, StringComparison.Ordinal)) continue;
            return line[(separator + 1)..].Trim().Trim('\'', '"');
        }

        return null;
    }

    // TOML literal strings (single quotes) keep Windows backslashes as they are.
    public static void Set(List<string> lines, string table, string key, string value) =>
        SetRaw(lines, table, key, $"'{value.Replace("'", "")}'");

    /// <summary>Writes the value as given, for booleans and numbers.</summary>
    public static void SetRaw(List<string> lines, string table, string key, string value)
    {
        var entry = $"{key} = {value}";
        var (start, end) = Find(lines, table);
        if (start < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add($"[{table}]");
            lines.Add(entry);
            return;
        }

        for (var index = start + 1; index < end; index++)
        {
            var line = lines[index].Trim();
            var separator = line.IndexOf('=');
            if (separator > 0 && line[..separator].Trim().Equals(key, StringComparison.Ordinal))
            {
                lines[index] = entry;
                return;
            }
        }

        lines.Insert(start + 1, entry);
    }

    private static (int Start, int End) Find(List<string> lines, string table)
    {
        var start = lines.FindIndex(line => line.Trim().Equals($"[{table}]", StringComparison.Ordinal));
        if (start < 0) return (-1, -1);
        var end = lines.FindIndex(start + 1, line => line.TrimStart().StartsWith('['));
        return (start, end < 0 ? lines.Count : end);
    }
}
