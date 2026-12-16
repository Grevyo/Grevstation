using Grevstation.InstallHelper.Contract;

namespace Grevstation.InstallHelper;

/// <summary>Pure request checks, kept separate so the tests can exercise them without a service.</summary>
public static class RequestValidation
{
    public static (ElevatedPackage? Package, string? Error) ValidateInstall(HelperRequest request)
    {
        var package = ElevatedPackageCatalog.Find(request.PackageId);
        if (package is null) return (null, "That package is not one the Grevstation Install Helper runs.");

        var path = request.SourcePath;
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024)
            return (null, "No installer path was given.");
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return (null, "Installers must be on a local drive.");
        if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return (null, "The installer path must be a full local path.");
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return (null, "Only .exe installers are accepted.");

        return (package, null);
    }

    /// <summary>Returns the manifest's SHA-256 when the manifest points at GrevReader's own releases; otherwise null.</summary>
    public static string? ValidateGrevReaderManifest(string? installerUrl, string? sha256)
    {
        if (!Uri.TryCreate(installerUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.StartsWith(ElevatedPackageCatalog.GrevReaderInstallerPathPrefix, StringComparison.OrdinalIgnoreCase))
            return null;

        return sha256 is { Length: 64 } && sha256.All(Uri.IsHexDigit) ? sha256 : null;
    }
}
