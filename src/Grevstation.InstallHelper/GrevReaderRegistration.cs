using System.Security;
using Grevstation.InstallHelper.Contract;
using Microsoft.Win32;

namespace Grevstation.InstallHelper;

/// <summary>
/// Removes GrevReader's Windows "Installed apps" entry and its shortcuts for all users. Every name
/// is fixed here; nothing is taken from the request, and nothing is run.
/// </summary>
internal static class GrevReaderRegistration
{
    private const string UninstallKey =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6B1D0DB5-9418-4DA3-A251-84286237D438}_is1";

    public static HelperResponse Remove()
    {
        try
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                machine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);

            File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "GrevReader.lnk"));
            var menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "GrevCo");
            if (Directory.Exists(menu))
            {
                File.Delete(Path.Combine(menu, "GrevReader.lnk"));
                if (!Directory.EnumerateFileSystemEntries(menu).Any()) Directory.Delete(menu);
            }
            return HelperService.Ok("GrevReader was removed from Windows.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return HelperService.Fail($"GrevReader could not be removed from Windows: {ex.Message}");
        }
    }
}
