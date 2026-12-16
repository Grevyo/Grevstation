using System.Diagnostics;
using System.Text.RegularExpressions;
using Grevstation.InstallHelper.Contract;

namespace Grevstation.InstallHelper;

/// <summary>
/// Replaces the helper with the one attached to Grevstation's latest GitHub release, so a helper
/// approved once never needs another administrator prompt when it changes. The source is pinned
/// (same trust as Grevstation's own updater), the download lands in the protected folder, and it
/// must match the release's published SHA-256 and carry a higher version than the running helper.
/// </summary>
internal static partial class SelfUpdater
{
    private const long MinimumBytes = 1024 * 1024;
    private const long MaximumBytes = 256L * 1024 * 1024;

    public static async Task<(HelperResponse Response, bool Replaced)> UpdateAsync(CancellationToken cancellationToken)
    {
        if (!string.Equals(Environment.ProcessPath, HelperPaths.Executable, StringComparison.OrdinalIgnoreCase))
            return (HelperService.Fail("Only the registered helper can update itself."), false);

        using var http = PackageRunner.CreateHttpClient();
        try
        {
            var checksumText = await http.GetStringAsync(
                InstallHelperContract.ReleaseDownloadBase + "GrevstationInstallHelper.sha256.txt", cancellationToken);
            var match = Sha256Pattern().Match(checksumText);
            if (!match.Success) return (HelperService.Fail("The release's helper checksum could not be read."), false);

            using (var response = await http.GetAsync(
                       InstallHelperContract.ReleaseDownloadBase + InstallHelperContract.ExecutableName,
                       HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is > MaximumBytes)
                    return (HelperService.Fail("The release's helper is not a plausible size."), false);
                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var output = new FileStream(HelperPaths.PendingUpdate, FileMode.Create, FileAccess.Write, FileShare.None);
                await input.CopyToAsync(output, cancellationToken);
                if (output.Length is < MinimumBytes or > MaximumBytes)
                    return (HelperService.Fail("The release's helper is not a plausible size."), false);
            }

            if (!string.Equals(await PackageRunner.HashAsync(HelperPaths.PendingUpdate, cancellationToken), match.Value, StringComparison.OrdinalIgnoreCase))
                return (HelperService.Fail("The release's helper did not match its published SHA-256."), false);

            var info = FileVersionInfo.GetVersionInfo(HelperPaths.PendingUpdate);
            var offered = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
            if (offered <= InstallHelperContract.Version)
                return (HelperService.Ok($"The helper is already current ({InstallHelperContract.Version})."), false);

            // A running exe can be renamed but not overwritten.
            File.Move(HelperPaths.Executable, HelperPaths.PreviousExecutable, overwrite: true);
            try
            {
                File.Move(HelperPaths.PendingUpdate, HelperPaths.Executable);
            }
            catch
            {
                File.Move(HelperPaths.PreviousExecutable, HelperPaths.Executable);
                throw;
            }

            return (HelperService.Ok($"Updated the helper to {offered}. It restarts on the next request."), true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            return (HelperService.Fail($"The helper could not update itself: {ex.Message}"), false);
        }
        finally
        {
            try { File.Delete(HelperPaths.PendingUpdate); } catch { }
        }
    }

    [GeneratedRegex("[0-9A-Fa-f]{64}")]
    private static partial Regex Sha256Pattern();
}
