namespace Grevstation.Store;

public sealed record StandaloneEmulatorReadinessResult(
    bool IsReady,
    string? StoreMessage = null,
    string? LaunchMessage = null);

/// <summary>Keeps Store health and direct-launch prerequisite decisions identical.</summary>
public static class StandaloneEmulatorReadiness
{
    public static StandaloneEmulatorReadinessResult Inspect(
        string appId, string binaryRoot, string dataRoot, string? biosRoot = null)
    {
        if (appId.Equals("rpcs3", StringComparison.OrdinalIgnoreCase) &&
            !Directory.Exists(Path.Combine(binaryRoot, "dev_flash", "vsh")))
            return new(false,
                "Firmware required: put Sony's PS3UPDAT.PUP in the BIOS folder, Downloads or a USB stick, and Grevstation installs it by itself.",
                "RPCS3 needs Sony's PlayStation 3 system software (PS3UPDAT.PUP). Put it in the BIOS folder, Downloads or a USB stick and Grevstation installs it by itself.");

        if (appId.Equals("vita3k", StringComparison.OrdinalIgnoreCase) &&
            !Directory.Exists(Path.Combine(dataRoot, "vs0")))
            return new(false,
                "Firmware required: put Sony's PSVUPDAT.PUP in the BIOS folder, Downloads or a USB stick, and Grevstation installs it by itself.",
                "Vita3K needs Sony's PlayStation Vita system software (PSVUPDAT.PUP). Put it in the BIOS folder, Downloads or a USB stick and Grevstation installs it by itself.");

        if (appId.Equals("xemu", StringComparison.OrdinalIgnoreCase))
        {
            var configPath = Path.Combine(binaryRoot, "xemu.toml");
            var config = File.Exists(configPath) ? File.ReadAllLines(configPath) : [];
            if (!HasTomlValue(config, "bootrom_path") || !HasTomlValue(config, "flashrom_path") ||
                !HasTomlValue(config, "hdd_path"))
            {
                var location = string.IsNullOrWhiteSpace(biosRoot) ? "the shared BIOS folder" : biosRoot;
                return new(false,
                    $"System files required: put your own MCPX boot ROM, flash BIOS and HDD image in {location} (or Downloads, or a USB stick) and Grevstation sets them up by itself.",
                    "xemu needs your own MCPX boot ROM, flash BIOS and Xbox HDD image. Put them in the BIOS folder, Downloads or a USB stick and Grevstation sets them up by itself.");
            }
        }

        return new(true);
    }

    private static bool HasTomlValue(IEnumerable<string> lines, string key) => lines.Any(line =>
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith('#') || !trimmed.StartsWith(key, StringComparison.OrdinalIgnoreCase)) return false;
        var separator = trimmed.IndexOf('=');
        if (separator < 0) return false;
        return trimmed[(separator + 1)..].Trim().Trim('"', '\'').Length > 0;
    });
}
