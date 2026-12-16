using Grevstation.InstallHelper.Contract;

namespace Grevstation.InstallHelper;

/// <summary>
/// The helper lives under Program Files so only administrators can replace the binary that the
/// LocalSystem service runs. Installers are staged under the same protected folder, never under a
/// user-writable path, so nothing can swap a verified installer or plant a DLL beside it.
/// </summary>
internal static class HelperPaths
{
    public static string InstallRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        InstallHelperContract.ServiceDisplayName);

    public static string Executable { get; } = Path.Combine(InstallRoot, InstallHelperContract.ExecutableName);
    public static string PreviousExecutable { get; } = Executable + ".old";
    public static string PendingUpdate { get; } = Executable + ".update";
    public static string StagingRoot { get; } = Path.Combine(InstallRoot, "Staging");
}
