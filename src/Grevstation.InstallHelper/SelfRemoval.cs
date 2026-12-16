using System.Runtime.InteropServices;
using Grevstation.InstallHelper.Contract;

namespace Grevstation.InstallHelper;

/// <summary>
/// Lets Grevstation's unelevated uninstaller remove the helper. Deleting the service only marks
/// it for deletion; the Service Control Manager finishes once this process stops. The running exe
/// and its folder are removed at the next restart.
/// </summary>
internal static partial class SelfRemoval
{
    private const int MoveFileDelayUntilReboot = 0x4;

    public static HelperResponse MarkForRemoval()
    {
        try
        {
            HelperCommandLine.Sc($"delete {InstallHelperContract.ServiceName}");
        }
        catch (InvalidOperationException ex)
        {
            return HelperService.Fail(ex.Message);
        }

        try { if (Directory.Exists(HelperPaths.StagingRoot)) Directory.Delete(HelperPaths.StagingRoot, recursive: true); } catch { }
        foreach (var file in Directory.EnumerateFiles(HelperPaths.InstallRoot))
            MoveFileEx(file, null, MoveFileDelayUntilReboot);
        MoveFileEx(HelperPaths.InstallRoot, null, MoveFileDelayUntilReboot);
        return HelperService.Ok("The Grevstation Install Helper was removed. Its files are deleted at the next restart.");
    }

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string existingFileName, string? newFileName, int flags);
}
