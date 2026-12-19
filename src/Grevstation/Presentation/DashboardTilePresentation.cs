using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Grevstation.Storage;

namespace Grevstation.Presentation;

public sealed record DashboardTileDefinition(string Id, string Name, string Detail, string Color, string IconAsset);
public sealed record DashboardTileOverride(string? DisplayName = null, string? TileColor = null, string? TileMediaFile = null);
public sealed record ResolvedDashboardTile(string Id, string DisplayName, string Detail, string TileColor, string? TileMediaPath, string IconAsset, bool HasOverride);

public static class DashboardTileCatalog
{
    public static IReadOnlyList<DashboardTileDefinition> All { get; } =
    [
        new("your-games", "Your Games", "The games you picked", "#254537", "builtin://dashboard/games"),
        new("all-games", "All Games", "Every game found on this PC", "#2C3F55", "builtin://dashboard/library"),
        new("installed-apps", "Installed Apps", "Apps, emulators and individual games", "#253E59", "builtin://dashboard/apps"),
        new("grev-store", "Grev Store", "Browse supported apps", "#49315A", "builtin://dashboard/store"),
        new("files", "Grev Files", "Browse local files and folders", "#51432A", "builtin://dashboard/files"),
        new("grev-dad", "Grev.dad", "Your account, friends and community", "#21464B", "builtin://dashboard/web"),
        new("web-browser", "Grev Web", "Search Google and browse the web", "#284D43", "builtin://dashboard/web"),
        new("running-apps", "Running Apps", "0 active", "#244B52", "builtin://dashboard/running"),
        new("activity-center", "Activity Center", "Notifications and downloads", "#4A3C59", "builtin://dashboard/activity"),
        new("app-killer", "App Killer", "Manage or force-close a stuck app", "#542F35", "builtin://dashboard/killer"),
        new("settings", "Settings", "Grevstation and controller settings", "#35445A", "builtin://dashboard/settings"),
        new("my-profile", "My Profile", "Playtime, level, profile tile and board", "#2B3A63", "builtin://dashboard/profile"),
        new("users-controllers", "Users & Controllers", "Sign in players and assign controllers", "#1F4750", "builtin://dashboard/players"),
        new("add-game", "Add a Game", "Add one game file to your library", "#3A4A28", "builtin://dashboard/add-game"),
        new("settings-account", "Account", "Profile name and identity", "#20334A", "builtin://dashboard/account"),
        new("settings-controller", "Controller Shortcuts", "Return Home and Overlay", "#2F3153", "builtin://dashboard/controller"),
        new("settings-audio", "Audio", "Volume and output device", "#3D294B", "builtin://dashboard/audio"),
        new("settings-display", "Display", "Resolution and refresh rate", "#193E48", "builtin://dashboard/display"),
        new("settings-connections", "Connections", "Wi-Fi and Bluetooth", "#24412F", "builtin://dashboard/connections"),
        new("settings-system", "System Information", "Machine, storage and controllers", "#3B3525", "builtin://dashboard/system"),
        new("settings-game-scan", "Game Scanning", "Scan a folder and add games automatically", "#2A4740", "builtin://dashboard/scan"),
        new("settings-theme", "Theme & Motion", "Transitions and startup presentation", "#342A52", "builtin://dashboard/theme"),
        new("settings-power", "Power", "Sleep, restart and shut down", "#482629", "builtin://dashboard/power"),
        new("settings-updates", "Updates", "Version, what's new and night installs", "#264A3A", "builtin://dashboard/updates"),
        new("settings-system-files", "BIOS & Firmware", "System files your emulators use", "#4A3A26", "builtin://dashboard/systemfiles"),
        new("admin-console", "Admin Console", "Machine, apps and account administration", "#503D32", "builtin://dashboard/admin")
    ];

    public static DashboardTileDefinition Get(string id) =>
        All.First(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
}

public sealed class DashboardTilePresentationService
{
    private const long MaxAssetBytes = 25L * 1024L * 1024L;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };
    private readonly AppPaths _paths;
    private readonly JsonSerializerOptions _json = JsonDefaults.Indented;

    public DashboardTilePresentationService(AppPaths paths) => _paths = paths;

    public async Task<IReadOnlyDictionary<string, ResolvedDashboardTile>> ResolveAllAsync(string grevId, CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, ResolvedDashboardTile>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in DashboardTileCatalog.All)
        {
            result[definition.Id] = await ResolveAsync(grevId, definition.Id, cancellationToken);
        }
        return result;
    }

    public async Task<ResolvedDashboardTile> ResolveAsync(string grevId, string tileId, CancellationToken cancellationToken = default)
    {
        var definition = DashboardTileCatalog.Get(tileId);
        var value = await ReadAsync(grevId, tileId, cancellationToken);
        var root = GetTileRoot(grevId, tileId);
        var media = string.IsNullOrWhiteSpace(value.TileMediaFile) ? null : Path.Combine(root, Path.GetFileName(value.TileMediaFile));
        if (media is not null && !File.Exists(media)) media = null;
        return new ResolvedDashboardTile(
            definition.Id,
            string.IsNullOrWhiteSpace(value.DisplayName) ? definition.Name : value.DisplayName.Trim(),
            definition.Detail,
            NormalizeColor(value.TileColor) ?? definition.Color,
            media,
            definition.IconAsset,
            !string.IsNullOrWhiteSpace(value.DisplayName) || !string.IsNullOrWhiteSpace(value.TileColor) || media is not null);
    }

    public async Task SaveAsync(string grevId, string tileId, string displayName, string tileColor, CancellationToken cancellationToken = default)
    {
        var current = await ReadAsync(grevId, tileId, cancellationToken);
        var name = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        if (name is { Length: > 100 }) throw new InvalidOperationException("Dashboard tile names must be 100 characters or fewer.");
        await WriteAsync(grevId, tileId, current with { DisplayName = name, TileColor = NormalizeColor(tileColor) }, cancellationToken);
    }

    public async Task SaveMediaAsync(string grevId, string tileId, string sourcePath, CancellationToken cancellationToken = default)
    {
        ValidateImage(sourcePath);
        var root = GetTileRoot(grevId, tileId);
        Directory.CreateDirectory(root);
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        var target = Path.Combine(root, "tile" + extension);
        var temporary = Path.Combine(root, $"tile-{Guid.NewGuid():N}{extension}.tmp");
        try
        {
            File.Copy(sourcePath, temporary, false);
            File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        foreach (var old in Directory.EnumerateFiles(root, "tile.*").Where(path => !string.Equals(path, target, StringComparison.OrdinalIgnoreCase))) File.Delete(old);
        var current = await ReadAsync(grevId, tileId, cancellationToken);
        await WriteAsync(grevId, tileId, current with { TileMediaFile = Path.GetFileName(target) }, cancellationToken);
    }

    public async Task UseExistingMediaAsync(string grevId, string tileId, string sourcePath, CancellationToken cancellationToken = default) =>
        await SaveMediaAsync(grevId, tileId, sourcePath, cancellationToken);

    public IReadOnlyList<string> GetReusableMedia(string grevId)
    {
        var root = GetDashboardRoot(grevId);
        if (!Directory.Exists(root)) return [];
        return Directory.EnumerateFiles(root, "tile.*", SearchOption.AllDirectories)
            .Where(path => Extensions.Contains(Path.GetExtension(path))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task ResetAsync(string grevId, string tileId, CancellationToken cancellationToken = default)
    {
        var root = GetTileRoot(grevId, tileId);
        if (Directory.Exists(root)) await Task.Run(() => Directory.Delete(root, true), cancellationToken);
    }

    private async Task<DashboardTileOverride> ReadAsync(string grevId, string tileId, CancellationToken cancellationToken)
    {
        var path = GetMetadata(grevId, tileId);
        if (!File.Exists(path)) return new();
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<DashboardTileOverride>(stream, _json, cancellationToken) ?? new();
        }
        catch (JsonException) { return new(); }
    }

    private async Task WriteAsync(string grevId, string tileId, DashboardTileOverride value, CancellationToken cancellationToken)
    {
        var path = GetMetadata(grevId, tileId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        try
        {
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, value, _json, cancellationToken);
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private void ValidateImage(string source)
    {
        if (!File.Exists(source)) throw new FileNotFoundException("That dashboard artwork no longer exists.", source);
        if (!Extensions.Contains(Path.GetExtension(source))) throw new InvalidOperationException("Dashboard artwork must be PNG, JPG, JPEG, BMP or GIF.");
        var info = new FileInfo(source);
        if (info.Length <= 0 || info.Length > MaxAssetBytes) throw new InvalidOperationException("Dashboard artwork must be no more than 25 MB.");
        using var stream = File.OpenRead(source);
        if (BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.Count == 0)
            throw new InvalidOperationException("That file is not a readable image.");
    }

    private static string? NormalizeColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var color = value.Trim().ToUpperInvariant();
        if (color.Length is not (7 or 9) || color[0] != '#' || !color[1..].All(Uri.IsHexDigit))
            throw new InvalidOperationException("Tile colour must be #RRGGBB or #AARRGGBB.");
        return color;
    }

    private string GetDashboardRoot(string grevId) => Path.Combine(_paths.GetProfilePresentation(grevId), "Dashboard");
    private string GetTileRoot(string grevId, string tileId) => Path.Combine(GetDashboardRoot(grevId), tileId);
    private string GetMetadata(string grevId, string tileId) => Path.Combine(GetTileRoot(grevId, tileId), "presentation.json");
}
