using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using Grevstation.InstallHelper.Contract;

namespace Grevstation.InstallHelper;

internal static class HelperCommandLine
{
    // Default service rights, plus SERVICE_START (RP) for interactive users so an unelevated
    // Grevstation can start this demand-start service. Users still cannot stop, reconfigure or
    // delete it.
    private const string ServiceSddl =
        "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)";

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            return args[0] switch
            {
                "--register" => Register(),
                "--unregister" => Unregister(),
                "--remove-request" => await RequestRemovalAsync(),
                "--version" => PrintVersion(),
                _ => Usage()
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int PrintVersion()
    {
        Console.WriteLine(InstallHelperContract.Version);
        return 0;
    }

    private static int Usage()
    {
        Console.Error.WriteLine("Usage: GrevstationInstallHelper --register | --unregister | --remove-request | --version");
        return 2;
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static int Register()
    {
        if (!IsElevated())
        {
            Console.Error.WriteLine("--register must run as administrator.");
            return 5;
        }

        var source = Environment.ProcessPath ?? throw new InvalidOperationException("Could not resolve the helper's own path.");
        Directory.CreateDirectory(HelperPaths.InstallRoot);
        var exists = ServiceExists();
        if (exists) StopService();

        if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(HelperPaths.Executable), StringComparison.OrdinalIgnoreCase))
        {
            // The running service's exe may still be locked for a moment after stopping.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Copy(source, HelperPaths.Executable, overwrite: true);
                    break;
                }
                catch (IOException) when (attempt < 20)
                {
                    Thread.Sleep(250);
                }
            }
        }

        var binPath = $"\"\\\"{HelperPaths.Executable}\\\"\"";
        if (exists)
            Sc($"config {InstallHelperContract.ServiceName} binPath= {binPath} start= demand obj= LocalSystem");
        else
            Sc($"create {InstallHelperContract.ServiceName} binPath= {binPath} start= demand obj= LocalSystem DisplayName= \"{InstallHelperContract.ServiceDisplayName}\"");

        Sc($"description {InstallHelperContract.ServiceName} \"Installs Grevstation's trusted Grev Store packages silently, so no administrator prompt needs a mouse or keyboard. Runs only the packages built into it.\"");
        Sc($"sdset {InstallHelperContract.ServiceName} {ServiceSddl}");
        Console.WriteLine($"Registered {InstallHelperContract.ServiceDisplayName} {InstallHelperContract.Version}.");
        return 0;
    }

    private static int Unregister()
    {
        if (!IsElevated())
        {
            Console.Error.WriteLine("--unregister must run as administrator.");
            return 5;
        }

        if (ServiceExists())
        {
            StopService();
            Sc($"delete {InstallHelperContract.ServiceName}");
        }

        try { Directory.Delete(HelperPaths.InstallRoot, recursive: true); } catch { }
        return 0;
    }

    /// <summary>Asks the running service to remove itself. Used by Grevstation's unelevated uninstaller.</summary>
    private static async Task<int> RequestRemovalAsync()
    {
        if (!ServiceExists()) return 0;
        using (var controller = new ServiceController(InstallHelperContract.ServiceName))
        {
            if (controller.Status == ServiceControllerStatus.Stopped)
            {
                controller.Start();
                controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
        }

        await using var pipe = new NamedPipeClientStream(".", InstallHelperContract.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await pipe.ConnectAsync(timeout.Token);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, leaveOpen: true);
        await writer.WriteLineAsync(JsonSerializer.Serialize(
            new HelperRequest(InstallHelperContract.OperationRemove), InstallHelperJsonContext.Default.HelperRequest));
        var line = await reader.ReadLineAsync(timeout.Token);
        var response = line is null ? null : JsonSerializer.Deserialize(line, InstallHelperJsonContext.Default.HelperResponse);
        return response?.Success == true ? 0 : 1;
    }

    internal static bool ServiceExists() =>
        ServiceController.GetServices().Any(service =>
            string.Equals(service.ServiceName, InstallHelperContract.ServiceName, StringComparison.OrdinalIgnoreCase));

    private static void StopService()
    {
        using var controller = new ServiceController(InstallHelperContract.ServiceName);
        if (controller.Status is ServiceControllerStatus.Stopped) return;
        try
        {
            controller.Stop();
            controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
        }
        catch (InvalidOperationException)
        {
            // Already stopping or stopped.
        }
    }

    internal static void Sc(string arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start sc.exe.");
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"sc.exe {arguments.Split(' ')[0]} failed ({process.ExitCode}): {output.Trim()}");
    }
}
