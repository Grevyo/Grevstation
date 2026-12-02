using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Grevstation.Installer;

public partial class App : Application
{
    private const string RelaunchedArgument = "--relaunched-from-temp";

    protected override void OnStartup(StartupEventArgs e)
    {
        // Builds from before the rename to Grevstation download an update into
        // ...\GrevCo\GrevHome\Updates and start it from there. Windows will not rename a folder
        // that a running program lives in, so setup could never move GrevHome to Grevstation.
        // Copy setup to Temp and start that copy instead, out of the folder's way.
        if (!e.Args.Contains(RelaunchedArgument, StringComparer.OrdinalIgnoreCase) && TryRelaunchFromTemp(e.Args))
        {
            Shutdown(0);
            return;
        }

        try
        {
            Environment.CurrentDirectory = Path.GetTempPath();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        base.OnStartup(e);
    }

    private static bool TryRelaunchFromTemp(string[] args)
    {
        var current = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(current) || !IsInsideLegacyFolder(current)) return false;

        try
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "GrevstationInstaller", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            var copy = Path.Combine(tempRoot, Path.GetFileName(current));
            File.Copy(current, copy, overwrite: true);

            var start = new ProcessStartInfo(copy) { UseShellExecute = false, WorkingDirectory = tempRoot };
            foreach (var argument in args) start.ArgumentList.Add(argument);
            start.ArgumentList.Add(RelaunchedArgument);
            return Process.Start(start) is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false; // Carry on from here; setup then installs into the old folder instead.
        }
    }

    private static bool IsInsideLegacyFolder(string path)
    {
        for (var directory = new DirectoryInfo(Path.GetDirectoryName(path)!); directory?.Parent is not null; directory = directory.Parent)
        {
            if (string.Equals(directory.Name, "GrevHome", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(directory.Parent.Name, "GrevCo", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
