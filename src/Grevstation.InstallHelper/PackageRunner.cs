using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Grevstation.InstallHelper.Contract;
using Grevstation.Store.Installers;
using Microsoft.Win32.SafeHandles;

namespace Grevstation.InstallHelper;

/// <summary>
/// Runs one catalogued installer. The caller's file is opened while impersonating the caller (so
/// the helper can never be used to read a file the caller couldn't), copied into the protected
/// staging folder, verified there, and only then executed with the catalog's fixed arguments.
/// </summary>
internal static class PackageRunner
{
    private static readonly TimeSpan InstallerTimeout = TimeSpan.FromMinutes(30);
    private static readonly HttpClient Http = CreateHttpClient();

    public static async Task<HelperResponse> RunAsync(
        NamedPipeServerStream pipe, HelperRequest request, CancellationToken cancellationToken)
    {
        var validation = RequestValidation.ValidateInstall(request);
        if (validation.Error is not null) return HelperService.Fail(validation.Error);
        var package = validation.Package!;

        var staging = Path.Combine(HelperPaths.StagingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var staged = Path.Combine(staging, package.Id + "-setup.exe");
            var copyError = await CopyAsClientAsync(pipe, request.SourcePath!, staged, package, cancellationToken);
            if (copyError is not null) return HelperService.Fail(copyError);

            var verifyError = await VerifyAsync(package, staged, cancellationToken);
            if (verifyError is not null) return HelperService.Fail(verifyError);

            var start = new ProcessStartInfo(staged)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = staging
            };
            foreach (var argument in package.Arguments) start.ArgumentList.Add(argument);

            using var process = Process.Start(start);
            if (process is null) return HelperService.Fail($"Windows did not start the {package.DisplayName} installer.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(InstallerTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return HelperService.Fail($"The {package.DisplayName} installer did not finish within {InstallerTimeout.TotalMinutes:0} minutes and was stopped.");
            }

            return package.SuccessExitCodes.Contains(process.ExitCode)
                ? HelperService.Ok($"{package.DisplayName} installed silently.", process.ExitCode)
                : HelperService.Fail($"The {package.DisplayName} installer exited with code {process.ExitCode}.", process.ExitCode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        {
            return HelperService.Fail($"{package.DisplayName} could not be installed: {ex.Message}");
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); } catch { }
        }
    }

    private static async Task<string?> CopyAsClientAsync(
        NamedPipeServerStream pipe, string sourcePath, string destination, ElevatedPackage package, CancellationToken cancellationToken)
    {
        SafeFileHandle? handle = null;
        Exception? openError = null;
        try
        {
            pipe.RunAsClient(() =>
            {
                try { handle = File.OpenHandle(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read); }
                catch (Exception ex) { openError = ex; }
            });
        }
        catch (Exception ex)
        {
            openError = ex;
        }

        if (handle is null)
            return $"The downloaded {package.DisplayName} installer could not be opened as the signed-in user ({openError?.GetType().Name}).";

        await using var source = new FileStream(handle, FileAccess.Read);
        if (source.Length < package.MinimumBytes || source.Length > package.MaximumBytes)
            return $"The downloaded {package.DisplayName} installer is not a plausible size. Nothing was run.";

        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await source.CopyToAsync(output, cancellationToken);
        return null;
    }

    private static async Task<string?> VerifyAsync(ElevatedPackage package, string staged, CancellationToken cancellationToken)
    {
        switch (package.Verification)
        {
            case ElevatedVerification.Publisher:
                try
                {
                    await InstallerSignatureVerifier.VerifyAsync(staged, package.Expected, cancellationToken);
                    return null;
                }
                catch (InvalidDataException)
                {
                    return $"The {package.DisplayName} installer is not signed by the expected publisher ({package.Expected}). Nothing was run.";
                }

            case ElevatedVerification.Sha256:
                return string.Equals(await HashAsync(staged, cancellationToken), package.Expected, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : $"The {package.DisplayName} installer did not match its pinned SHA-256. Nothing was run.";

            case ElevatedVerification.GrevReaderManifest:
                var expected = await FetchGrevReaderHashAsync(cancellationToken);
                if (expected is null) return "GrevReader's release manifest failed trusted-source validation. Nothing was run.";
                return string.Equals(await HashAsync(staged, cancellationToken), expected, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : "The GrevReader installer did not match its release manifest's SHA-256. Nothing was run.";

            default:
                return "Unknown verification.";
        }
    }

    /// <summary>The helper fetches the manifest itself; a hash supplied by the caller is never trusted.</summary>
    private static async Task<string?> FetchGrevReaderHashAsync(CancellationToken cancellationToken)
    {
        var json = await Http.GetStringAsync(ElevatedPackageCatalog.GrevReaderManifestUrl, cancellationToken);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        string? Read(string name) =>
            root.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.String } value
                ? value.GetString()
                : null;
        return RequestValidation.ValidateGrevReaderManifest(Read("installerUrl"), Read("sha256"));
    }

    internal static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    internal static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"GrevstationInstallHelper/{InstallHelperContract.Version}");
        return client;
    }
}
