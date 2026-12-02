using Grevstation.Storage;

var previousOverride = Environment.GetEnvironmentVariable("GREVSTATION_ROOT");
var previousLegacyOverride = Environment.GetEnvironmentVariable(AppPaths.LegacyRootEnvironmentVariable);
var testRoot = Path.Combine(Path.GetTempPath(), "Grevstation-InstallLayout-" + Guid.NewGuid().ToString("N"));
try
{
    Environment.SetEnvironmentVariable("GREVSTATION_ROOT", null);
    Environment.SetEnvironmentVariable(AppPaths.LegacyRootEnvironmentVariable, null);

    // Rename from Grev Home: an old GrevHome folder is used only while no Grevstation folder exists.
    var renameRoot = Path.Combine(Path.GetTempPath(), "GrevstationRename-" + Guid.NewGuid().ToString("N"));
    var standard = Path.Combine(renameRoot, "Grevstation");
    var legacy = Path.Combine(renameRoot, "GrevHome");
    Check(PathsEqual(AppPaths.ResolveDefaultRoot(standard, legacy), standard),
        "With neither folder present, the Grevstation folder must be used.");
    Directory.CreateDirectory(legacy);
    Check(PathsEqual(AppPaths.ResolveDefaultRoot(standard, legacy), legacy),
        "An unmoved GrevHome folder must keep being used so nobody's data appears to vanish.");
    Directory.CreateDirectory(standard);
    Check(PathsEqual(AppPaths.ResolveDefaultRoot(standard, legacy), standard),
        "Once the Grevstation folder exists it must win over a GrevHome folder.");

    Environment.SetEnvironmentVariable(AppPaths.LegacyRootEnvironmentVariable, legacy);
    Check(PathsEqual(new AppPaths().Root, legacy), "The old GREV_HOME_ROOT override must still be honoured.");
    Environment.SetEnvironmentVariable("GREVSTATION_ROOT", standard);
    Check(PathsEqual(new AppPaths().Root, standard), "GREVSTATION_ROOT must win over GREV_HOME_ROOT.");
    Environment.SetEnvironmentVariable("GREVSTATION_ROOT", null);
    Environment.SetEnvironmentVariable(AppPaths.LegacyRootEnvironmentVariable, null);

    // Data written by Grev Home carries a "GrevHome" schema marker; it must be adopted, not quarantined.
    var markerPaths = new AppPaths(standard);
    var schema = new LocalDataSchemaService(markerPaths);
    Directory.CreateDirectory(Path.GetDirectoryName(schema.StateFile)!);
    var firstInitialized = DateTimeOffset.UtcNow.AddDays(-30);
    await File.WriteAllTextAsync(schema.StateFile, System.Text.Json.JsonSerializer.Serialize(
        new LocalDataSchemaState(LocalDataSchemaService.CurrentSchemaVersion, LocalDataSchemaService.LegacyProductName, firstInitialized, firstInitialized),
        new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
    var adopted = await schema.EnsureCurrentAsync();
    // A quarantined marker would be replaced by a fresh one with a new first-initialised time.
    Check(adopted.Product == "Grevstation" && adopted.FirstInitializedAtUtc == firstInitialized,
        "A Grev Home schema marker must be adopted as Grevstation (not quarantined) with its history kept.");
    Directory.Delete(renameRoot, recursive: true);

    var paths = new AppPaths();
    Check(PathsEqual(paths.Root, @"C:\GrevCo\Grevstation"),
        $"Default Grevstation root must be C:\\GrevCo\\Grevstation, but was {paths.Root}");

    var defaults = new MachineDefaultsService(paths);
    Check(PathsEqual(defaults.DefaultGamesRoot, @"C:\GrevCo\Grevstation\Games"),
        "Default Games folder must stay under C:\\GrevCo\\Grevstation.");
    Check(PathsEqual(defaults.DefaultBiosRoot, @"C:\GrevCo\Grevstation\Bios"),
        "Default BIOS folder must stay under C:\\GrevCo\\Grevstation.");

    var preferenceRoot = Path.Combine(Path.GetTempPath(), "GrevstationInstallerPreferences-" + Guid.NewGuid().ToString("N"));
    var preferencePaths = new AppPaths(preferenceRoot);
    Directory.CreateDirectory(preferencePaths.Data);
    await File.WriteAllTextAsync(
        Path.Combine(preferencePaths.Data, "installer-first-run.ini"),
        "[Setup]\nGamesRoot=D:\\Games\nBiosRoot=D:\\BIOS\nEmulatorSetup=True\nConsoles=Nintendo - Nintendo DS|Microsoft - Original Xbox\n");
    var preferences = InstallerFirstRunPreferences.Load(preferencePaths, @"C:\fallback-games", @"C:\fallback-bios");
    Check(PathsEqual(preferences.GamesRoot, @"D:\Games") && PathsEqual(preferences.BiosRoot, @"D:\BIOS"),
        "Installer folder choices must reach first-run setup.");
    Check(preferences.EmulatorSetup && preferences.Consoles.Count == 2,
        "Installer emulator and console choices must reach first-run setup.");
    Directory.Delete(preferenceRoot, recursive: true);

    var alternateDriveRoot = AppPaths.GetStandardRootForDrive(@"D:\");
    Check(PathsEqual(alternateDriveRoot, @"D:\GrevCo\Grevstation"),
        "Drive choices must use <drive>:\\GrevCo\\Grevstation, never <drive>:\\Grevstation.");

    // Multiple Games locations are machine-wide library roots, with the primary first. This uses a
    // temporary custom AppPaths root so the test never touches the runner's real C:\GrevCo tree.
    var testPaths = new AppPaths(testRoot);
    testPaths.EnsureMachineLayout();
    var testDefaults = new MachineDefaultsService(testPaths);
    var primaryGames = Path.Combine(testRoot, "Libraries", "Primary");
    var extraOne = Path.Combine(testRoot, "Libraries", "Arcade");
    var extraTwo = Path.Combine(testRoot, "Libraries", "Retro");
    var bios = Path.Combine(testRoot, "Firmware");

    await testDefaults.SaveAsync(primaryGames, bios, [extraOne, extraTwo, extraOne]);
    var saved = await testDefaults.GetAsync();
    Check(saved.SetupCompleted, "Saving machine library locations must complete first-run setup.");
    Check(saved.AdditionalGamesRoots?.Count == 2, "Additional Games roots must be persisted and de-duplicated.");

    var roots = await testDefaults.GetGamesRootsAsync();
    Check(roots.Count == 3, "GetGamesRootsAsync must return primary plus every additional Games location.");
    Check(PathsEqual(roots[0], primaryGames), "The primary Games root must remain first.");
    Check(roots.Skip(1).Any(path => PathsEqual(path, extraOne)) && roots.Skip(1).Any(path => PathsEqual(path, extraTwo)),
        "Every configured additional Games location must round-trip through machine defaults.");

    Console.WriteLine("Install layout tests passed: Grev-owned defaults, installer choices and multiple Games roots are handled correctly.");
}
finally
{
    Environment.SetEnvironmentVariable("GREVSTATION_ROOT", previousOverride);
    Environment.SetEnvironmentVariable(AppPaths.LegacyRootEnvironmentVariable, previousLegacyOverride);
    try { if (Directory.Exists(testRoot)) Directory.Delete(testRoot, recursive: true); } catch { }
}

static bool PathsEqual(string left, string right) =>
    string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
        StringComparison.OrdinalIgnoreCase);

static void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
