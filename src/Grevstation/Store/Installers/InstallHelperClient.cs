using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using Grevstation.InstallHelper.Contract;
using Microsoft.Win32;

namespace Grevstation.Store.Installers;

/// <summary>
/// Runs Grev Store installers that need administrator rights through the Grevstation Install
/// Helper service, so no Windows UAC prompt (which a controller cannot answer) appears. The helper
/// is approved once, by Grevstation setup or the first time it is needed, and after that every
/// catalogued install is silent. See docs/INSTALL_HELPER.md.
/// </summary>
public static class InstallHelperClient
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static string BundledHelperPath => Path.Combine(AppContext.BaseDirectory, "InstallHelper", InstallHelperContract.ExecutableName);

    public static bool IsRegistered
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + InstallHelperContract.ServiceName);
            return key is not null;
        }
    }

    /// <summary>
    /// Verifies and runs <paramref name="installerPath"/> as the catalogued package
    /// <paramref name="packageId"/> with the helper's fixed silent arguments.
    /// </summary>
    public static async Task<HelperResponse> RunInstallerAsync(
        string packageId,
        string installerPath,
        IProgress<PackageInstallProgress>? progress,
        int percent,
        CancellationToken cancellationToken)
    {
        if (ElevatedPackageCatalog.Find(packageId) is null)
            throw new InvalidOperationException($"{packageId} is not a package the Grevstation Install Helper runs.");

        await Gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureReadyAsync(progress, percent, cancellationToken);
            return await SendAsync(
                new HelperRequest(InstallHelperContract.OperationInstall, packageId, Path.GetFullPath(installerPath)),
                TimeSpan.FromMinutes(35),
                cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Removes GrevReader's all-users registration, which needs administrator rights.</summary>
    public static async Task<HelperResponse> ForgetGrevReaderAsync(
        IProgress<PackageInstallProgress>? progress, int percent, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureReadyAsync(progress, percent, cancellationToken);
            return await SendAsync(new HelperRequest(InstallHelperContract.OperationForgetGrevReader), TimeSpan.FromMinutes(1), cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task EnsureReadyAsync(IProgress<PackageInstallProgress>? progress, int percent, CancellationToken cancellationToken)
    {
        if (!IsRegistered)
        {
            await RegisterWithApprovalAsync(progress, percent, cancellationToken);
        }

        var status = await TryStatusAsync(cancellationToken);
        if (status is not null && IsCurrent(status)) return;

        if (status is not null)
        {
            progress?.Report(new PackageInstallProgress("Prepare", "Updating the Grevstation Install Helper…", percent));
            await SendAsync(new HelperRequest(InstallHelperContract.OperationUpdateHelper), TimeSpan.FromMinutes(5), cancellationToken);
            status = await TryStatusAsync(cancellationToken);
            if (status is not null && IsCurrent(status)) return;
        }

        // Missing, broken or too old to update itself: re-register this build's bundled helper.
        await RegisterWithApprovalAsync(progress, percent, cancellationToken);
        status = await TryStatusAsync(cancellationToken)
                 ?? throw new InvalidOperationException("The Grevstation Install Helper did not start. Restart the PC and try again.");
        if (!IsCurrent(status))
            throw new InvalidOperationException("The Grevstation Install Helper is out of date and could not be updated.");
    }

    private static bool IsCurrent(HelperResponse status) =>
        Version.TryParse(status.HelperVersion, out var version) && version >= InstallHelperContract.Version;

    private static async Task<HelperResponse?> TryStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await SendAsync(new HelperRequest(InstallHelperContract.OperationStatus), TimeSpan.FromSeconds(30), cancellationToken);
        }
        catch (Exception ex) when (ex is System.TimeoutException or System.ServiceProcess.TimeoutException or IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The one administrator approval: registers the helper bundled with this Grevstation build.
    /// Normally setup does this at install time; this covers machines that installed or updated
    /// silently before the helper existed.
    /// </summary>
    private static async Task RegisterWithApprovalAsync(IProgress<PackageInstallProgress>? progress, int percent, CancellationToken cancellationToken)
    {
        if (!File.Exists(BundledHelperPath))
            throw new InvalidOperationException("This Grevstation install is missing its Install Helper. Repair or reinstall Grevstation.");

        progress?.Report(new PackageInstallProgress("Prepare",
            "One-time setup: approve the Windows administrator prompt once. After this, Grev Store installs never ask again.",
            percent));
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(BundledHelperPath, "--register")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            }) ?? throw new InvalidOperationException("Windows did not start the Grevstation Install Helper setup.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException(
                "The one-time administrator approval was declined, so nothing was installed. Try again and choose Yes.", ex);
        }

        using (process)
        {
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"The Grevstation Install Helper could not be set up (code {process.ExitCode}).");
        }
    }

    private static async Task<HelperResponse> SendAsync(HelperRequest request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        await StartServiceAsync(cancellationToken);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        // Impersonation lets the helper open the installer as this user, so it can never be used
        // to read a file this user couldn't.
        await using var pipe = new NamedPipeClientStream(".", InstallHelperContract.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation);
        try
        {
            await pipe.ConnectAsync((int)TimeSpan.FromSeconds(20).TotalMilliseconds, linked.Token);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, leaveOpen: true);
            await writer.WriteLineAsync(JsonSerializer.Serialize(request, InstallHelperJsonContext.Default.HelperRequest).AsMemory(), linked.Token);
            var line = await reader.ReadLineAsync(linked.Token)
                       ?? throw new IOException("The Grevstation Install Helper closed the connection.");
            return JsonSerializer.Deserialize(line, InstallHelperJsonContext.Default.HelperResponse)
                   ?? throw new IOException("The Grevstation Install Helper sent an empty response.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new System.TimeoutException("The Grevstation Install Helper did not respond in time.");
        }
    }

    private static Task StartServiceAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        using var controller = new ServiceController(InstallHelperContract.ServiceName);
        controller.Refresh();
        if (controller.Status is ServiceControllerStatus.Running) return;
        if (controller.Status is ServiceControllerStatus.Stopped)
        {
            try { controller.Start(); }
            catch (InvalidOperationException) { /* started by a concurrent caller */ }
        }

        controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
    }, cancellationToken);

    /// <summary>
    /// Starts an installer unelevated, and only when Windows says it needs administrator rights
    /// (ERROR_ELEVATION_REQUIRED) hands it to the helper. Returns the installer's exit code.
    /// </summary>
    public static async Task<int> RunUnelevatedOrViaHelperAsync(
        string packageId,
        string displayName,
        string installerPath,
        IEnumerable<string> arguments,
        IProgress<PackageInstallProgress>? progress,
        int percent,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo { FileName = installerPath, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Windows did not start the {displayName} installer.");
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 740)
        {
            if (ElevatedPackageCatalog.Find(packageId) is null)
                throw new InvalidOperationException(
                    $"{displayName}'s installer needs administrator rights, which Grevstation does not grant to this package.", ex);

            var response = await RunInstallerAsync(packageId, installerPath, progress, percent, cancellationToken);
            if (!response.Success && response.ExitCode < 0) throw new InvalidOperationException(response.Message);
            return response.ExitCode;
        }
    }
}
