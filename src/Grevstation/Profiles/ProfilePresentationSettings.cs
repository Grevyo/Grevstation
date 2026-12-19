using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Grevstation.Storage;

namespace Grevstation.Profiles;

public enum ProfileCardFrame { Role, Clean, Glow, Double }
public enum ProfileAvatarShape { Circle, Rounded, Square }

/// <summary>A pre-made animation that plays on the profile tile (and on the profile page backdrop).</summary>
public enum ProfileTileAnimation
{
    None, Shimmer, Pulse, Heartbeat, Aurora, Drift, Sparkle,
    // The bigger, more dramatic ones.
    Lightning, Glitch, Embers, Rainbow, Rays, Snow, Matrix, NeonEdge, BassThump, Confetti
}

/// <summary>An animated scene used as the profile tile's art instead of a banner or picture.</summary>
public enum ProfileTileScene
{
    None, ForestRun, Football, SkylineFlight, NightSky, Beach, GrevBounce, NeonHighway, RainCity, Warp, Underwater, Racing
}

public sealed record ProfilePresentationSettings(
    int SchemaVersion = 1,
    string BannerKey = ProfileBannerCatalog.DefaultKey,
    string? BannerImageFile = null,
    ProfileCardFrame CardFrame = ProfileCardFrame.Role,
    ProfileAvatarShape AvatarShape = ProfileAvatarShape.Circle,
    bool ShowUsername = true,
    bool ShowLevel = true,
    bool ShowXp = true,
    bool ShowPlaytime = true,
    bool ShowSessions = true,
    bool ShowStatus = true,
    ProfileTileAnimation TileAnimation = ProfileTileAnimation.None,
    ProfileTileScene TileScene = ProfileTileScene.None,
    // What plays behind the profile page. None = the banner or picture art, without a scene.
    ProfileTileScene BackdropScene = ProfileTileScene.None)
{
    public static ProfilePresentationSettings Default { get; } = new();
}

public sealed record ProfileBannerPreset(
    string Key,
    string Name,
    string StartColor,
    string MiddleColor,
    string EndColor);

public static class ProfileBannerCatalog
{
    public const string DefaultKey = "grev";
    public const string CustomKey = "custom";

    public static IReadOnlyList<ProfileBannerPreset> Presets { get; } = new[]
    {
        new ProfileBannerPreset(DefaultKey, "Grev", "#243451", "#171D2B", "#0A0E15"),
        new ProfileBannerPreset("midnight", "Midnight", "#10182A", "#0C1220", "#06090F"),
        new ProfileBannerPreset("ember", "Ember", "#4C2018", "#251513", "#090C12"),
        new ProfileBannerPreset("aurora", "Aurora", "#153D42", "#172A38", "#090C12"),
        new ProfileBannerPreset("violet", "Violet", "#362451", "#21182F", "#090C12"),
        new ProfileBannerPreset("mono", "Mono", "#343A44", "#1D222A", "#090C12")
        ,new ProfileBannerPreset("ocean", "Ocean", "#075985", "#164E63", "#071525")
        ,new ProfileBannerPreset("rose", "Rose", "#831843", "#4A1937", "#170C1C")
        ,new ProfileBannerPreset("forest", "Forest", "#166534", "#163D31", "#091A13")
        ,new ProfileBannerPreset("gold", "Gold", "#854D0E", "#48351B", "#19130C")
    };

    public static string Normalize(string? key)
    {
        if (string.Equals(key, CustomKey, StringComparison.OrdinalIgnoreCase)) return CustomKey;
        return Presets.FirstOrDefault(preset => string.Equals(preset.Key, key, StringComparison.OrdinalIgnoreCase))?.Key
               ?? DefaultKey;
    }

    public static LinearGradientBrush CreateBrush(string? key)
    {
        var normalized = Normalize(key);
        var preset = Presets.FirstOrDefault(item => string.Equals(item.Key, normalized, StringComparison.OrdinalIgnoreCase))
                     ?? Presets[0];
        var brush = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(1, 1)
        };
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(preset.StartColor), 0));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(preset.MiddleColor), 0.48));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(preset.EndColor), 1));
        brush.Freeze();
        return brush;
    }

    public static ImageSource? TryLoadCustomImage(string grevId, ProfilePresentationSettings settings)
    {
        if (!string.Equals(Normalize(settings.BannerKey), CustomKey, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(settings.BannerImageFile))
        {
            return null;
        }

        var fileName = Path.GetFileName(settings.BannerImageFile);
        var path = Path.Combine(new AppPaths().GetProfileRoot(grevId), fileName);
        if (!File.Exists(path)) return null;

        try
        {
            return Grevstation.Presentation.ImageFileLoader.Load(path, 1920);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Single source of truth for turning an avatar shape choice into actual rendering. Shared by
/// every place an avatar is rendered - your own profile, the friend card, and the friend profile
/// view - so "Avatar Shape" in Edit Profile has one consistent visual meaning wherever an avatar
/// is drawn, local or a friend's synced card.
/// </summary>
public static class ProfileAvatarShapeStyle
{
    private static readonly object ImageCacheGate = new();
    private static readonly Dictionary<string, ImageSource> ImageCache = new();
    public static ImageSource? TryLoadDataUrl(string? value)
    {
        if (value?.Length > 1_900_000) return null;
        if (string.IsNullOrWhiteSpace(value) || !value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return null;
        lock (ImageCacheGate) if (ImageCache.TryGetValue(value, out var cached)) return cached;
        var comma = value.IndexOf(',');
        if (comma < 0 || !value[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var bytes = Convert.FromBase64String(value[(comma + 1)..]);
            if (bytes.Length > 1_400_000) return null;
            using var stream = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            lock (ImageCacheGate)
            {
                if (ImageCache.Count >= 16) ImageCache.Remove(ImageCache.Keys.First());
                ImageCache[value] = image;
            }
            return image;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    public static double GetRadius(ProfileAvatarShape shape, double diameter) => shape switch
    {
        ProfileAvatarShape.Circle => diameter / 2,
        ProfileAvatarShape.Rounded => Math.Min(20, diameter / 4),
        _ => 0
    };

    /// <summary>Overload for GrevDadPublicCard.AvatarShape, which travels as a lowercase string over the wire.</summary>
    public static double GetRadius(string? shapeName, double diameter) =>
        GetRadius(Enum.TryParse<ProfileAvatarShape>(shapeName, ignoreCase: true, out var shape) ? shape : ProfileAvatarShape.Circle, diameter);

    /// <summary>
    /// Applies the shape to a Border's own rounded rendering AND clips its content to match.
    /// Border.CornerRadius only rounds the border's own background/stroke - it does not clip
    /// child content, so without an explicit Clip geometry a "Circle" avatar still shows a
    /// square image with only the very corners of the border itself rounded.
    /// </summary>
    public static void Apply(Border border, ProfileAvatarShape shape, double diameter)
    {
        var radius = GetRadius(shape, diameter);
        border.CornerRadius = new CornerRadius(radius);
        border.Clip = new RectangleGeometry(new Rect(0, 0, diameter, diameter), radius, radius);
    }

    public static void Apply(Border border, string? shapeName, double diameter) =>
        Apply(border, Enum.TryParse<ProfileAvatarShape>(shapeName, ignoreCase: true, out var shape) ? shape : ProfileAvatarShape.Circle, diameter);
}

public static class ProfileMediaDataUrl
{
    private static readonly object CacheGate = new();
    /// <summary>grev.dad takes pictures up to 1,400,000 bytes; a little headroom is kept.</summary>
    internal const long MaxSharedGifBytes = 1_350_000;
    private static readonly Dictionary<string, (long Stamp, long Length, string Data)> Cache = new();
    public static string? TryRead(AppPaths paths, string grevId, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        return TryReadFile(Path.Combine(paths.GetProfileRoot(grevId), Path.GetFileName(fileName)));
    }

    /// <summary>Same conversion as <see cref="TryRead"/>, for a caller that already has the full
    /// path rather than a GrevID + file name resolved against GetProfileRoot - e.g. a tile's
    /// picture, which lives under ProfileTileService.GetMediaRoot instead.</summary>
    public static string? TryReadFile(string path)
    {
        var mime = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif", ".webp" => "image/webp", ".bmp" => "image/bmp", _ => null
        };
        if (mime is null) return null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new IOException("The profile image could not be found.");
            lock (CacheGate)
                if (Cache.TryGetValue(path, out var cached) && cached.Stamp == info.LastWriteTimeUtc.Ticks && cached.Length == info.Length)
                    return cached.Data;
            if (info.Length > 15 * 1024 * 1024) throw new IOException("Profile images must be under 15 MB.");
            // An animated GIF small enough for grev.dad (1.4 MB) is shared as it is, so friends see
            // it move. A bigger one falls back to a still picture below.
            if (mime == "image/gif" && info.Length <= MaxSharedGifBytes)
            {
                var gifData = "data:image/gif;base64," + Convert.ToBase64String(File.ReadAllBytes(path));
                lock (CacheGate) Cache[path] = (info.LastWriteTimeUtc.Ticks, info.Length, gifData);
                return gifData;
            }
            for (var width = 960; width >= 120; width /= 2)
            {
                var image = new BitmapImage();
                image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                image.DecodePixelWidth = width; image.UriSource = new Uri(path, UriKind.Absolute);
                image.EndInit(); image.Freeze();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var output = new MemoryStream(); encoder.Save(output);
                if (output.Length <= 400_000)
                {
                    var result = $"data:image/png;base64,{Convert.ToBase64String(output.ToArray())}";
                    lock (CacheGate)
                    {
                        if (Cache.Count >= 16) Cache.Remove(Cache.Keys.First());
                        Cache[path] = (info.LastWriteTimeUtc.Ticks, info.Length, result);
                    }
                    return result;
                }
            }
            throw new IOException("This picture could not be prepared for sharing. Choose another image.");
        }
        catch (NotSupportedException ex) { throw new IOException("This image format cannot be shared. Choose PNG, JPEG or BMP.", ex); }
    }
}

public sealed class ProfilePresentationSettingsService
{
    private const int CurrentSchemaVersion = 2;
    private const long MaxBannerFileBytes = 15 * 1024 * 1024;
    private static readonly HashSet<string> SupportedImageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };

    private readonly AppPaths _paths;
    private readonly JsonSerializerOptions _json = JsonDefaults.IndentedWithStringEnums;

    public ProfilePresentationSettingsService(AppPaths paths)
    {
        _paths = paths;
    }

    public async Task<ProfilePresentationSettings> GetAsync(string grevId, CancellationToken cancellationToken = default)
    {
        var path = GetSettingsFile(grevId);
        if (!File.Exists(path)) return ProfilePresentationSettings.Default;

        try
        {
            await using var stream = File.OpenRead(path);
            var settings = await JsonSerializer.DeserializeAsync<ProfilePresentationSettings>(stream, _json, cancellationToken);
            if (settings is null)
            {
                return RecoverDefaults(path, "Profile presentation settings contained no usable value.");
            }
            if (settings.SchemaVersion > CurrentSchemaVersion)
            {
                throw new InvalidDataException(
                    $"Profile presentation schema {settings.SchemaVersion} is newer than this Grevstation build supports ({CurrentSchemaVersion}).");
            }
            if (settings.SchemaVersion < 1 || !Enum.IsDefined(settings.CardFrame) || !Enum.IsDefined(settings.AvatarShape))
            {
                return RecoverDefaults(path, "Profile presentation settings used an unsupported schema or card option.");
            }

            return settings with
            {
                SchemaVersion = CurrentSchemaVersion,
                BannerKey = ProfileBannerCatalog.Normalize(settings.BannerKey),
                TileAnimation = Enum.IsDefined(settings.TileAnimation) ? settings.TileAnimation : ProfileTileAnimation.None,
                TileScene = Enum.IsDefined(settings.TileScene) ? settings.TileScene : ProfileTileScene.None,
                BackdropScene = Enum.IsDefined(settings.BackdropScene) ? settings.BackdropScene : ProfileTileScene.None
            };
        }
        catch (JsonException ex)
        {
            return RecoverDefaults(path, $"Profile presentation JSON could not be parsed: {ex.Message}");
        }
    }

    public async Task<ProfilePresentationSettings> SaveAsync(
        string grevId,
        string bannerKey,
        string? customBannerSourcePath = null,
        ProfileCardFrame cardFrame = ProfileCardFrame.Role,
        ProfileAvatarShape avatarShape = ProfileAvatarShape.Circle,
        bool showUsername = true,
        bool showLevel = true,
        bool showXp = true,
        bool showPlaytime = true,
        bool showSessions = true,
        bool showStatus = true,
        CancellationToken cancellationToken = default)
    {
        var existing = await GetAsync(grevId, cancellationToken);
        var normalizedBanner = ProfileBannerCatalog.Normalize(bannerKey);
        var previousBannerFile = existing.BannerImageFile;
        string? bannerImageFile = existing.BannerImageFile;

        if (string.Equals(normalizedBanner, ProfileBannerCatalog.CustomKey, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(customBannerSourcePath))
            {
                bannerImageFile = await ImportBannerImageAsync(grevId, customBannerSourcePath, cancellationToken);
            }
            else if (string.IsNullOrWhiteSpace(bannerImageFile) ||
                     !File.Exists(Path.Combine(_paths.GetProfileRoot(grevId), Path.GetFileName(bannerImageFile))))
            {
                throw new InvalidOperationException("Choose a custom profile banner first.");
            }
        }
        else
        {
            bannerImageFile = null;
        }

        var updated = new ProfilePresentationSettings(
            CurrentSchemaVersion,
            normalizedBanner,
            bannerImageFile,
            cardFrame,
            avatarShape,
            showUsername,
            showLevel,
            showXp,
            showPlaytime,
            showSessions,
            showStatus,
            existing.TileAnimation,
            existing.TileScene,
            existing.BackdropScene);
        await WriteSettingsAsync(grevId, updated, cancellationToken);

        if (!string.IsNullOrWhiteSpace(previousBannerFile) &&
            !string.Equals(previousBannerFile, bannerImageFile, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteBannerFile(grevId, previousBannerFile);
        }

        return updated;
    }

    /// <summary>Saves the profile tile's animation, keeping every other appearance choice.</summary>
    public async Task<ProfilePresentationSettings> SaveTileAnimationAsync(
        string grevId,
        ProfileTileAnimation animation,
        CancellationToken cancellationToken = default) =>
        await SaveTileStyleAsync(grevId, animation, (await GetAsync(grevId, cancellationToken)).TileScene, cancellationToken);

    /// <summary>Saves the profile tile's animation and animated scene, keeping everything else.</summary>
    public async Task<ProfilePresentationSettings> SaveTileStyleAsync(
        string grevId,
        ProfileTileAnimation animation,
        ProfileTileScene scene,
        CancellationToken cancellationToken = default) =>
        await SaveTileStyleAsync(grevId, animation, scene, (await GetAsync(grevId, cancellationToken)).BackdropScene, cancellationToken);

    /// <summary>Saves the tile animation, the tile/banner scene and the profile backdrop scene.</summary>
    public async Task<ProfilePresentationSettings> SaveTileStyleAsync(
        string grevId,
        ProfileTileAnimation animation,
        ProfileTileScene scene,
        ProfileTileScene backdropScene,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(animation)) animation = ProfileTileAnimation.None;
        if (!Enum.IsDefined(scene)) scene = ProfileTileScene.None;
        if (!Enum.IsDefined(backdropScene)) backdropScene = ProfileTileScene.None;
        var existing = await GetAsync(grevId, cancellationToken);
        if (existing.TileAnimation == animation && existing.TileScene == scene && existing.BackdropScene == backdropScene) return existing;
        var updated = existing with { SchemaVersion = CurrentSchemaVersion, TileAnimation = animation, TileScene = scene, BackdropScene = backdropScene };
        await WriteSettingsAsync(grevId, updated, cancellationToken);
        return updated;
    }

    private async Task<string> ImportBannerImageAsync(
        string grevId,
        string sourcePath,
        CancellationToken cancellationToken)
    {
        var source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source)) throw new FileNotFoundException("That profile banner no longer exists.", source);

        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (!SupportedImageExtensions.Contains(extension))
        {
            throw new InvalidOperationException("Profile banners must be PNG, JPG, JPEG, BMP or GIF images.");
        }

        var info = new FileInfo(source);
        if (info.Length <= 0 || info.Length > MaxBannerFileBytes)
        {
            throw new InvalidOperationException("Profile banners must be larger than 0 bytes and no more than 15 MB.");
        }

        try
        {
            using var validationStream = File.OpenRead(source);
            var decoder = BitmapDecoder.Create(validationStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) throw new InvalidOperationException("That file does not contain a readable image.");
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException)
        {
            throw new InvalidOperationException("That file is not a readable profile banner.", ex);
        }

        var profileRoot = _paths.GetProfileRoot(grevId);
        Directory.CreateDirectory(profileRoot);
        var fileName = $"banner{extension}";
        var target = Path.Combine(profileRoot, fileName);
        var temporary = Path.Combine(profileRoot, $"banner-upload-{Guid.NewGuid():N}{extension}.tmp");
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await input.CopyToAsync(output, cancellationToken);
                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }

        return fileName;
    }

    private async Task WriteSettingsAsync(
        string grevId,
        ProfilePresentationSettings settings,
        CancellationToken cancellationToken)
    {
        var path = GetSettingsFile(grevId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                             temporary,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             16 * 1024,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, settings, _json, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private ProfilePresentationSettings RecoverDefaults(string path, string reason)
    {
        if (!CorruptDataQuarantine.TryPreserve(_paths, path, "ProfilePresentation", reason, out _))
        {
            throw new InvalidDataException(
                "Grevstation found invalid profile presentation data but could not preserve a recovery copy. The original file was left untouched.");
        }
        return ProfilePresentationSettings.Default;
    }

    private string GetSettingsFile(string grevId) =>
        Path.Combine(_paths.GetProfileRoot(grevId), "presentation.json");

    private void TryDeleteBannerFile(string grevId, string bannerFile)
    {
        try
        {
            var fileName = Path.GetFileName(bannerFile);
            if (!fileName.StartsWith("banner", StringComparison.OrdinalIgnoreCase)) return;
            var path = Path.Combine(_paths.GetProfileRoot(grevId), fileName);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A stale old banner is harmless and must not fail an otherwise successful presentation save.
        }
    }
}
