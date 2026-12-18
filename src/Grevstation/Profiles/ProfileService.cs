using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Grevstation.Storage;

namespace Grevstation.Profiles;

/// <summary>How many accounts a reset removed and where their folders went (null when there were none).</summary>
public sealed record AccountResetResult(int RemovedCount, string? ArchiveFolder);

public sealed class ProfileService
{
    public const string BuiltInGuestGrevId = "GREVSTATION_GUEST";
    public const string BuiltInGuestUsername = "__grevhome_builtin_guest__";
    public const int MaxUsernameLength = 50;
    public const int MaxDisplayNameLength = 50;
    // Matches grev.dad's profile bio (src/profile-identity.ts); the bio is shared with the website.
    public const int MaxBioLength = 800;
    public const int MaxStatusMessageLength = 60;
    public const int MaxGrevIdLength = 58;
    public const long MaxAvatarFileBytes = 10 * 1024 * 1024;

    private static readonly HashSet<string> SupportedAvatarExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp" };

    private const string GrevIdAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int GrevIdPrefixLength = 4;
    private const int GrevIdSuffixLength = 3;
    private const int MaxGrevIdAttempts = 64;

    private readonly AppPaths _paths;
    private readonly JsonSerializerOptions _jsonOptions = JsonDefaults.Indented;

    public ProfileService(AppPaths paths)
    {
        _paths = paths;
    }


    // One gate per data root also protects username uniqueness and last-admin checks.
    // Internal methods never reacquire it; reads may perform legacy metadata upgrades.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Gates =
        new(StringComparer.OrdinalIgnoreCase);

    private async Task<T> SerializedAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        var gate = Gates.GetOrAdd(Path.GetFullPath(_paths.Root), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try { return await operation(); }
        finally { gate.Release(); }
    }

    public Task<LocalProfile> EnsureBuiltInGuestAsync(CancellationToken cancellationToken = default) =>
        SerializedAsync(() => EnsureBuiltInGuestCoreAsync(cancellationToken), cancellationToken);
    public Task<IReadOnlyList<LocalProfile>> GetProfilesAsync(CancellationToken cancellationToken = default) =>
        SerializedAsync(() => GetProfilesCoreAsync(cancellationToken), cancellationToken);
    public Task<LocalProfile> CreateAsync(string username, AccountRole role, CancellationToken cancellationToken = default) =>
        SerializedAsync(() => CreateCoreAsync(username, role, cancellationToken), cancellationToken);
    public Task<LocalProfile> UpdateDisplayNameAsync(string grevId, string displayName, CancellationToken cancellationToken = default) =>
        SerializedAsync(() => UpdateDisplayNameCoreAsync(grevId, displayName, cancellationToken), cancellationToken);
    public Task<LocalProfile> UpdateAvatarAsync(string grevId, string avatarKey, CancellationToken cancellationToken = default) =>
        SerializedAsync(() => UpdateAvatarCoreAsync(grevId, avatarKey, cancellationToken), cancellationToken);
    public Task<LocalProfile> UpdateRoleAsync(string grevId, AccountRole role, CancellationToken cancellationToken = default) =>
        SerializedAsync(() => UpdateRoleCoreAsync(grevId, role, cancellationToken), cancellationToken);
    public Task<LocalProfile> UpdateProfileAsync(string grevId, string displayName, string avatarKey,
        AccountRole? newRole, string? customAvatarSourcePath = null, string? bio = null,
        string? statusMessage = null, CancellationToken cancellationToken = default) =>
        SerializedAsync(() => UpdateProfileCoreAsync(grevId, displayName, avatarKey, newRole,
            customAvatarSourcePath, bio, statusMessage, cancellationToken), cancellationToken);

    public Task<LocalProfile> SetControllerPasswordAsync(string grevId, string password, CancellationToken cancellationToken = default) =>
        SerializedAsync(() => SetControllerPasswordCoreAsync(grevId, password, cancellationToken), cancellationToken);
    public Task<LocalProfile> ClearControllerPasswordAsync(string grevId, CancellationToken cancellationToken = default) =>
        SerializedAsync(() => ClearControllerPasswordCoreAsync(grevId, cancellationToken), cancellationToken);
    public Task<string> DeleteAsync(string grevId, CancellationToken cancellationToken = default) =>
        SerializedAsync(() => DeleteCoreAsync(grevId, cancellationToken), cancellationToken);

    /// <summary>Start fresh: every local account except the built-in Guest is moved to one
    /// Data\DeletedProfiles folder, so the next account created becomes the first Admin. Unlike a
    /// single delete this deliberately includes the final Admin and folders whose metadata can no
    /// longer be read. Nothing is destroyed; the folder is returned so it can be recovered.</summary>
    public Task<AccountResetResult> RemoveAllAccountsAsync(CancellationToken cancellationToken = default) =>
        SerializedAsync(() => RemoveAllAccountsCoreAsync(cancellationToken), cancellationToken);

    public bool VerifyControllerPassword(LocalProfile profile, string password)
    {
        if (!profile.HasControllerPassword) return true;
        try
        {
            var salt = Convert.FromBase64String(profile.PasswordSalt!);
            var expected = Convert.FromBase64String(profile.PasswordHash!);
            var actual = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(password, salt,
                profile.PasswordIterations, System.Security.Cryptography.HashAlgorithmName.SHA256, expected.Length);
            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }

    private async Task<LocalProfile> SetControllerPasswordCoreAsync(string grevId, string password, CancellationToken cancellationToken)
    {
        if (password.Length is < 4 or > 64) throw new InvalidOperationException("Controller passwords must be 4 to 64 characters.");
        var profile = await GetRequiredProfileAsync(grevId, cancellationToken);
        if (profile.IsBuiltInGuest) throw new InvalidOperationException("The built-in Guest does not use a password.");
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        const int iterations = 210_000;
        var hash = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations,
            System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
        var updated = profile with { PasswordSalt = Convert.ToBase64String(salt), PasswordHash = Convert.ToBase64String(hash), PasswordIterations = iterations };
        await WriteMetadataAsync(updated, cancellationToken);
        return updated;
    }

    private async Task<LocalProfile> ClearControllerPasswordCoreAsync(string grevId, CancellationToken cancellationToken)
    {
        var profile = await GetRequiredProfileAsync(grevId, cancellationToken);
        var updated = profile with { PasswordSalt = null, PasswordHash = null, PasswordIterations = 0 };
        await WriteMetadataAsync(updated, cancellationToken);
        return updated;
    }

    private async Task<string> DeleteCoreAsync(string grevId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var profiles = await GetProfilesCoreAsync(cancellationToken);
        var profile = profiles.FirstOrDefault(candidate =>
            string.Equals(candidate.GrevId, grevId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("That profile no longer exists.");
        if (profile.IsBuiltInGuest)
            throw new InvalidOperationException("The built-in Guest profile cannot be deleted.");
        if (profile.Role == AccountRole.Admin &&
            profiles.Count(candidate => !candidate.IsBuiltInGuest && candidate.Role == AccountRole.Admin) <= 1)
            throw new InvalidOperationException("The final Admin profile cannot be deleted.");

        var source = _paths.GetProfileRoot(profile.GrevId);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException("The profile folder could not be found.");
        var trashRoot = Path.Combine(_paths.Data, "DeletedProfiles");
        Directory.CreateDirectory(trashRoot);
        var destination = Path.Combine(trashRoot,
            $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{profile.GrevId}-{Guid.NewGuid():N}");
        cancellationToken.ThrowIfCancellationRequested();
        Directory.Move(source, destination);
        return destination;
    }

    private Task<AccountResetResult> RemoveAllAccountsCoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _paths.EnsureMachineLayout();
        var accountFolders = Directory.EnumerateDirectories(_paths.Profiles)
            .Where(directory =>
            {
                var name = Path.GetFileName(directory);
                return !name.StartsWith('_') && !string.Equals(name, BuiltInGuestGrevId, StringComparison.OrdinalIgnoreCase);
            })
            .ToArray();
        var archive = Path.Combine(_paths.Data, "DeletedProfiles",
            $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-all-accounts-{Guid.NewGuid():N}");
        if (accountFolders.Length == 0) return Task.FromResult(new AccountResetResult(0, null));

        Directory.CreateDirectory(archive);
        var moved = new List<(string From, string To)>();
        foreach (var folder in accountFolders)
        {
            var destination = Path.Combine(archive, Path.GetFileName(folder));
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.Move(folder, destination);
                moved.Add((folder, destination));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // All or nothing: a half-done reset could remove the only Admin while leaving a
                // damaged folder that blocks creating a new one. Put every moved account back.
                var notRestored = RollBackMoves(moved);
                TryDeleteEmptyDirectory(archive);
                if (ex is OperationCanceledException && notRestored.Count == 0) throw;
                var restored = notRestored.Count == 0
                    ? "No accounts were removed."
                    : $"{notRestored.Count} account(s) could not be put back and are in {archive}: {string.Join(", ", notRestored)}.";
                throw new IOException(
                    $"{Path.GetFileName(folder)} could not be moved ({ex.Message}). {restored} Close anything using it and try again.", ex);
            }
        }

        return Task.FromResult(new AccountResetResult(moved.Count, archive));
    }

    /// <summary>Moves archived accounts back, newest first. Returns the GrevIDs it could not restore.</summary>
    private static List<string> RollBackMoves(List<(string From, string To)> moved)
    {
        var notRestored = new List<string>();
        for (var index = moved.Count - 1; index >= 0; index--)
        {
            var (from, to) = moved[index];
            try
            {
                if (Directory.Exists(from))
                {
                    // Something recreated the folder meanwhile; keep both rather than overwrite.
                    notRestored.Add(Path.GetFileName(from));
                    continue;
                }
                Directory.Move(to, from);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notRestored.Add(Path.GetFileName(from));
            }
        }
        return notRestored;
    }

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An empty leftover archive folder is harmless.
        }
    }

    /// <summary>
    /// A background writer (a grev.dad sync finishing late, say) can recreate the folder of an
    /// account that was deleted or reset, with no profile.json. Such a folder is not an account,
    /// but it would make the identity health check refuse to create accounts, including the first
    /// Admin after a reset. Folders without metadata whose GrevID was deliberately removed (it is in
    /// Data\DeletedProfiles) are moved there too; any other damaged folder is left for the check.
    /// </summary>
    private void SweepRemovedAccountLeftovers()
    {
        var trashRoot = Path.Combine(_paths.Data, "DeletedProfiles");
        if (!Directory.Exists(trashRoot)) return;
        string[]? archives = null;
        foreach (var directory in Directory.EnumerateDirectories(_paths.Profiles).ToArray())
        {
            var grevId = Path.GetFileName(directory);
            if (grevId.StartsWith('_') || string.Equals(grevId, BuiltInGuestGrevId, StringComparison.OrdinalIgnoreCase) ||
                File.Exists(Path.Combine(directory, "profile.json")))
                continue;
            archives ??= Directory.EnumerateDirectories(trashRoot).ToArray();
            var wasRemoved = archives.Any(archive =>
                Path.GetFileName(archive).Contains($"-{grevId}-", StringComparison.OrdinalIgnoreCase) || // single delete
                Directory.Exists(Path.Combine(archive, grevId)));                                       // Remove All Accounts
            if (!wasRemoved) continue;
            try
            {
                Directory.Move(directory, Path.Combine(trashRoot, $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-leftover-{grevId}-{Guid.NewGuid():N}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still being written to; the health check reports it and the next attempt sweeps it.
            }
        }
    }

    private async Task<LocalProfile> EnsureBuiltInGuestCoreAsync(CancellationToken cancellationToken = default)
    {
        var existing = await GetProfilesCoreAsync(cancellationToken);
        var guest = existing.FirstOrDefault(profile => string.Equals(profile.GrevId, BuiltInGuestGrevId, StringComparison.OrdinalIgnoreCase));
        var reservedUsername = BuiltInGuestUsername;
        var suffix = 0;
        while (existing.Any(profile => profile.GrevId != BuiltInGuestGrevId &&
                   string.Equals(profile.Username, reservedUsername, StringComparison.OrdinalIgnoreCase)))
            reservedUsername = BuiltInGuestUsername + (++suffix).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (guest is not null)
        {
            var repaired = guest with
            {
                GrevId = BuiltInGuestGrevId,
                Username = reservedUsername,
                DisplayName = "Guest",
                Role = AccountRole.Guest,
                Bio = string.Empty,
                StatusMessage = string.Empty,
                IsBuiltInGuest = true,
                PasswordSalt = null,
                PasswordHash = null,
                PasswordIterations = 0
            };
            if (repaired != guest) await WriteMetadataAsync(repaired, cancellationToken);
            return repaired;
        }

        var profile = new LocalProfile(
            BuiltInGuestGrevId,
            reservedUsername,
            "Guest",
            DateTimeOffset.UtcNow,
            AccountRole.Guest,
            IsBuiltInGuest: true);
        _paths.EnsureProfileLayout(profile.GrevId);
        await WriteMetadataAsync(profile, cancellationToken);
        return profile;
    }

    private async Task<IReadOnlyList<LocalProfile>> GetProfilesCoreAsync(CancellationToken cancellationToken = default)
    {
        _paths.EnsureMachineLayout();
        var profiles = new List<LocalProfile>();

        foreach (var directory in Directory.EnumerateDirectories(_paths.Profiles))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var folderName = Path.GetFileName(directory);
            if (folderName.StartsWith('_')) continue;

            var metadataPath = Path.Combine(directory, "profile.json");
            if (!File.Exists(metadataPath)) continue;

            try
            {
                await using var stream = File.OpenRead(metadataPath);
                var profile = await JsonSerializer.DeserializeAsync<LocalProfile>(stream, _jsonOptions, cancellationToken);
                if (profile is null || !string.Equals(folderName, profile.GrevId, StringComparison.OrdinalIgnoreCase))
                {
                    PreserveDamagedProfileMetadata(
                        metadataPath,
                        "Profile metadata is empty or its GrevID does not match the owning profile folder.");
                    continue;
                }

                var needsUpgrade = false;
                if (string.IsNullOrWhiteSpace(profile.Username) && string.IsNullOrWhiteSpace(profile.DisplayName))
                {
                    PreserveDamagedProfileMetadata(
                        metadataPath,
                        "Profile metadata contains neither a Username nor a DisplayName.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(profile.Username))
                {
                    profile = profile with { Username = profile.DisplayName };
                    needsUpgrade = true;
                }

                if (string.IsNullOrWhiteSpace(profile.DisplayName))
                {
                    profile = profile with { DisplayName = profile.Username };
                    needsUpgrade = true;
                }

                try
                {
                    _ = ValidateUsername(profile.Username);
                    _ = ValidateDisplayName(profile.DisplayName);
                }
                catch (InvalidOperationException ex)
                {
                    PreserveDamagedProfileMetadata(
                        metadataPath,
                        $"Profile identity failed validation: {ex.Message}");
                    continue;
                }

                if (profile.Bio is null)
                {
                    profile = profile with { Bio = string.Empty };
                    needsUpgrade = true;
                }

                if (profile.StatusMessage is null)
                {
                    profile = profile with { StatusMessage = string.Empty };
                    needsUpgrade = true;
                }

                var avatarKey = ProfileAvatarCatalog.Normalize(profile.AvatarKey);
                if (avatarKey == ProfileAvatarCatalog.CustomKey && string.IsNullOrWhiteSpace(profile.AvatarImageFile))
                {
                    avatarKey = ProfileAvatarCatalog.DefaultKey;
                }

                if (!string.Equals(avatarKey, profile.AvatarKey, StringComparison.OrdinalIgnoreCase))
                {
                    profile = profile with
                    {
                        AvatarKey = avatarKey,
                        AvatarImageFile = avatarKey == ProfileAvatarCatalog.CustomKey ? profile.AvatarImageFile : null
                    };
                    needsUpgrade = true;
                }

                if (needsUpgrade) await WriteMetadataAsync(profile, cancellationToken);

                profiles.Add(profile);
                _paths.EnsureProfileLayout(profile.GrevId);
            }
            catch (JsonException ex)
            {
                PreserveDamagedProfileMetadata(
                    metadataPath,
                    $"Profile JSON could not be parsed: {ex.Message}");
            }
            catch (ArgumentException)
            {
                // Invalid or legacy profile-folder identities are ignored rather than trusted as paths.
            }
            catch (IOException)
            {
                // One unreadable/locked profile must not take down every other local account at Login.
            }
            catch (UnauthorizedAccessException)
            {
                // Treat an inaccessible profile as unavailable rather than crashing the Grevstation shell.
            }
        }

        return profiles
            .OrderBy(profile => profile.IsBuiltInGuest)
            .ThenBy(profile => profile.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(profile => profile.Username, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private async Task<LocalProfile> CreateCoreAsync(string username, AccountRole role, CancellationToken cancellationToken = default)
    {
        username = ValidateUsername(username);
        if (username.StartsWith(BuiltInGuestUsername, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("That username is reserved for the built-in Guest.");
        var existing = await GetProfilesCoreAsync(cancellationToken);
        EnsureProfileIdentitySetHealthy(existing);

        if (existing.Any(profile => string.Equals(profile.Username, username, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"A local account with username '{username}' already exists.");
        }

        if (existing.All(profile => profile.IsBuiltInGuest)) role = AccountRole.Admin;

        var grevId = CreateUniqueGrevId(username, existing);
        var profile = new LocalProfile(grevId, username, username, DateTimeOffset.UtcNow, role, ProfileAvatarCatalog.DefaultKey);
        var profileRoot = _paths.GetProfileRoot(profile.GrevId);

        try
        {
            _paths.EnsureProfileLayout(profile.GrevId);
            await WriteMetadataAsync(profile, cancellationToken);
            return profile;
        }
        catch
        {
            TryDeleteDirectory(profileRoot);
            throw;
        }
    }

    private async Task<LocalProfile> UpdateDisplayNameCoreAsync(string grevId, string displayName, CancellationToken cancellationToken = default)
    {
        displayName = ValidateDisplayName(displayName);
        var profile = await GetRequiredProfileAsync(grevId, cancellationToken);
        if (profile.IsBuiltInGuest) throw new InvalidOperationException("The built-in Guest name is fixed. Only its profile picture can be changed.");
        var updated = profile with { DisplayName = displayName };
        await WriteMetadataAsync(updated, cancellationToken);
        return updated;
    }

    private async Task<LocalProfile> UpdateAvatarCoreAsync(string grevId, string avatarKey, CancellationToken cancellationToken = default)
    {
        var profile = await GetRequiredProfileAsync(grevId, cancellationToken);
        var normalized = ProfileAvatarCatalog.Normalize(avatarKey);
        if (normalized == ProfileAvatarCatalog.CustomKey && string.IsNullOrWhiteSpace(profile.AvatarImageFile))
        {
            throw new InvalidOperationException("Choose a custom profile photo first.");
        }

        var updated = profile with
        {
            AvatarKey = normalized,
            AvatarImageFile = normalized == ProfileAvatarCatalog.CustomKey ? profile.AvatarImageFile : null
        };
        await WriteMetadataAsync(updated, cancellationToken);
        return updated;
    }

    private async Task<LocalProfile> UpdateRoleCoreAsync(string grevId, AccountRole role, CancellationToken cancellationToken = default)
    {
        var profiles = await GetProfilesCoreAsync(cancellationToken);
        EnsureProfileIdentitySetHealthy(profiles);
        var profile = profiles.FirstOrDefault(candidate => string.Equals(candidate.GrevId, grevId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("That local account does not exist.");
        if (profile.IsBuiltInGuest) throw new InvalidOperationException("The built-in Guest role is fixed.");
        EnsureRoleChangeIsSafe(profile, role, profiles);
        var updated = profile with { Role = role };
        await WriteMetadataAsync(updated, cancellationToken);
        return updated;
    }

    private async Task<LocalProfile> UpdateProfileCoreAsync(
        string grevId,
        string displayName,
        string avatarKey,
        AccountRole? newRole,
        string? customAvatarSourcePath = null,
        string? bio = null,
        string? statusMessage = null,
        CancellationToken cancellationToken = default)
    {
        displayName = ValidateDisplayName(displayName);
        var profiles = await GetProfilesCoreAsync(cancellationToken);
        var profile = profiles.FirstOrDefault(candidate => string.Equals(candidate.GrevId, grevId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("That local account does not exist.");

        if (profile.IsBuiltInGuest)
        {
            displayName = profile.DisplayName;
            newRole = AccountRole.Guest;
            bio = profile.Bio;
            statusMessage = profile.StatusMessage;
        }

        var normalizedBio = bio is null ? profile.Bio : ValidateBio(bio);
        var normalizedStatusMessage = statusMessage is null ? profile.StatusMessage : ValidateStatusMessage(statusMessage);
        var role = newRole ?? profile.Role;
        if (role != profile.Role)
        {
            EnsureProfileIdentitySetHealthy(profiles);
        }
        EnsureRoleChangeIsSafe(profile, role, profiles);

        var normalizedAvatar = ProfileAvatarCatalog.Normalize(avatarKey);
        var avatarImageFile = profile.AvatarImageFile;
        var previousAvatarFile = profile.AvatarImageFile;

        if (normalizedAvatar == ProfileAvatarCatalog.CustomKey)
        {
            if (!string.IsNullOrWhiteSpace(customAvatarSourcePath))
            {
                avatarImageFile = ImportAvatarImage(profile.GrevId, customAvatarSourcePath);
            }
            else if (string.IsNullOrWhiteSpace(avatarImageFile) ||
                     !File.Exists(Path.Combine(_paths.GetProfileRoot(profile.GrevId), Path.GetFileName(avatarImageFile))))
            {
                throw new InvalidOperationException("Choose a custom profile photo first.");
            }
        }
        else
        {
            avatarImageFile = null;
        }

        var updated = profile with
        {
            DisplayName = displayName,
            Bio = normalizedBio,
            StatusMessage = normalizedStatusMessage,
            AvatarKey = normalizedAvatar,
            AvatarImageFile = avatarImageFile,
            Role = role
        };
        await WriteMetadataAsync(updated, cancellationToken);

        if (!string.IsNullOrWhiteSpace(previousAvatarFile) &&
            !string.Equals(previousAvatarFile, avatarImageFile, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteAvatarFile(profile.GrevId, previousAvatarFile);
        }

        return updated;
    }

    private string ImportAvatarImage(string grevId, string sourcePath)
    {
        var source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source)) throw new FileNotFoundException("That profile photo no longer exists.", source);

        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (!SupportedAvatarExtensions.Contains(extension))
        {
            throw new InvalidOperationException("Profile photos must be PNG, JPG, JPEG or BMP images.");
        }

        var info = new FileInfo(source);
        if (info.Length <= 0 || info.Length > MaxAvatarFileBytes)
        {
            throw new InvalidOperationException("Profile photos must be larger than 0 bytes and no more than 10 MB.");
        }

        try
        {
            using var validationStream = File.OpenRead(source);
            var decoder = BitmapDecoder.Create(validationStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) throw new InvalidOperationException("That file does not contain a readable image.");
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException)
        {
            throw new InvalidOperationException("That file is not a readable profile image.", ex);
        }

        var profileRoot = _paths.GetProfileRoot(grevId);
        Directory.CreateDirectory(profileRoot);
        var fileName = $"avatar{extension}";
        var target = Path.Combine(profileRoot, fileName);
        var temporary = Path.Combine(profileRoot, $"avatar-upload-{Guid.NewGuid():N}{extension}.tmp");
        try
        {
            File.Copy(source, temporary, overwrite: false);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }

        return fileName;
    }

    private void TryDeleteAvatarFile(string grevId, string avatarImageFile)
    {
        try
        {
            var fileName = Path.GetFileName(avatarImageFile);
            if (fileName.StartsWith("avatar", StringComparison.OrdinalIgnoreCase))
            {
                var path = Path.Combine(_paths.GetProfileRoot(grevId), fileName);
                if (File.Exists(path)) File.Delete(path);
            }
        }
        catch
        {
            // A stale old avatar is harmless; never fail a successful profile update because cleanup failed.
        }
    }

    private static void EnsureRoleChangeIsSafe(LocalProfile profile, AccountRole role, IReadOnlyCollection<LocalProfile> profiles)
    {
        if (profile.Role == AccountRole.Admin && role != AccountRole.Admin &&
            profiles.Count(candidate => candidate.Role == AccountRole.Admin) <= 1)
        {
            throw new InvalidOperationException("Grevstation must always have at least one Admin account.");
        }
    }

    private void EnsureProfileIdentitySetHealthy(IReadOnlyCollection<LocalProfile> readableProfiles)
    {
        SweepRemovedAccountLeftovers();
        var persistentDirectories = Directory.EnumerateDirectories(_paths.Profiles)
            .Where(directory => !Path.GetFileName(directory).StartsWith('_'))
            .ToArray();

        if (persistentDirectories.Length != readableProfiles.Count)
        {
            throw new InvalidOperationException(
                "One or more persistent profile folders have missing or unreadable identity metadata. Recover or repair those profiles before creating accounts or changing machine roles.");
        }

        if (readableProfiles.GroupBy(profile => profile.GrevId, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1) ||
            readableProfiles.GroupBy(profile => profile.Username, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
        {
            throw new InvalidOperationException(
                "Duplicate local GrevID or Username identity data was detected. Resolve the profile integrity problem before creating accounts or changing machine roles.");
        }
    }

    private async Task<LocalProfile> GetRequiredProfileAsync(string grevId, CancellationToken cancellationToken)
    {
        var profiles = await GetProfilesCoreAsync(cancellationToken);
        return profiles.FirstOrDefault(candidate => string.Equals(candidate.GrevId, grevId, StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException("That local account does not exist.");
    }

    private string CreateUniqueGrevId(string username, IReadOnlyCollection<LocalProfile> existing)
    {
        var usernamePart = CreateFilesystemSafeUsernamePart(username);
        for (var attempt = 0; attempt < MaxGrevIdAttempts; attempt++)
        {
            var grevId = $"G{CreateRandomToken(GrevIdPrefixLength)}{usernamePart}{CreateRandomToken(GrevIdSuffixLength)}";
            var alreadyKnown = existing.Any(profile => string.Equals(profile.GrevId, grevId, StringComparison.OrdinalIgnoreCase));
            if (!alreadyKnown && !Directory.Exists(_paths.GetProfileRoot(grevId))) return grevId;
        }

        throw new IOException("Grevstation could not generate a unique GrevID. Try creating the account again.");
    }

    private static string CreateFilesystemSafeUsernamePart(string username)
    {
        var builder = new StringBuilder(MaxUsernameLength);
        var previousWasSeparator = false;
        foreach (var character in username)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(character);
                previousWasSeparator = false;
            }
            else if (char.IsWhiteSpace(character) || character is '-' or '_')
            {
                if (builder.Length > 0 && !previousWasSeparator)
                {
                    builder.Append('_');
                    previousWasSeparator = true;
                }
            }
        }

        var safeName = builder.ToString().Trim('_');
        return string.IsNullOrEmpty(safeName) ? "User" : safeName;
    }

    private static string CreateRandomToken(int length)
    {
        Span<char> token = stackalloc char[length];
        for (var index = 0; index < token.Length; index++)
        {
            token[index] = GrevIdAlphabet[RandomNumberGenerator.GetInt32(GrevIdAlphabet.Length)];
        }
        return new string(token);
    }

    private async Task WriteMetadataAsync(LocalProfile profile, CancellationToken cancellationToken)
    {
        var metadataPath = _paths.GetProfileMetadata(profile.GrevId);
        var temporaryPath = metadataPath + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             16 * 1024,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, profile, _jsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, metadataPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private void PreserveDamagedProfileMetadata(string metadataPath, string reason)
    {
        CorruptDataQuarantine.TryPreserve(
            _paths,
            metadataPath,
            "ProfileMetadata",
            reason,
            out _);
    }

    private static string ValidateUsername(string username)
    {
        username = username.Trim();
        if (string.IsNullOrWhiteSpace(username)) throw new InvalidOperationException("Enter a username.");
        if (username.Length > MaxUsernameLength) throw new InvalidOperationException($"Usernames must be {MaxUsernameLength} characters or fewer.");
        if (username.Any(char.IsControl)) throw new InvalidOperationException("Usernames cannot contain control characters.");
        return username;
    }

    private static string ValidateDisplayName(string displayName)
    {
        displayName = displayName.Trim();
        if (string.IsNullOrWhiteSpace(displayName)) throw new InvalidOperationException("Enter a display name.");
        if (displayName.Length > MaxDisplayNameLength) throw new InvalidOperationException($"Display names must be {MaxDisplayNameLength} characters or fewer.");
        if (displayName.Any(char.IsControl)) throw new InvalidOperationException("Display names cannot contain control characters.");
        return displayName;
    }

    private static string ValidateBio(string bio)
    {
        bio = bio.Trim();
        if (bio.Length > MaxBioLength) throw new InvalidOperationException($"Profile bios must be {MaxBioLength} characters or fewer.");
        // Line breaks are allowed: bios written on grev.dad often have paragraphs.
        bio = bio.Replace("\r\n", "\n");
        if (bio.Any(character => char.IsControl(character) && character != '\n')) throw new InvalidOperationException("Profile bios cannot contain control characters.");
        return bio;
    }

    private static string ValidateStatusMessage(string statusMessage)
    {
        statusMessage = statusMessage.Trim();
        if (statusMessage.Length > MaxStatusMessageLength)
        {
            throw new InvalidOperationException($"Profile status messages must be {MaxStatusMessageLength} characters or fewer.");
        }
        if (statusMessage.Any(char.IsControl))
        {
            throw new InvalidOperationException("Profile status messages cannot contain control characters.");
        }
        return statusMessage;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort rollback. Leaving recoverable data is safer than masking the original failure.
        }
    }
}
