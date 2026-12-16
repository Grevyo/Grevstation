using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using Grevstation.InstallHelper.Contract;

namespace Grevstation.InstallHelper;

/// <summary>
/// Demand-start LocalSystem service. Serves one request at a time over a named pipe and stops
/// itself after a few idle minutes, so it is not resident while Grevstation is just being used.
/// </summary>
internal sealed class HelperService : ServiceBase
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(3);
    private const int MaxRequestCharacters = 4096;

    private readonly CancellationTokenSource _stopping = new();
    private Task? _loop;

    public HelperService()
    {
        ServiceName = InstallHelperContract.ServiceName;
        CanStop = true;
        CanShutdown = true;
    }

    protected override void OnStart(string[] args)
    {
        // A finished self-update leaves the previous binary behind; it is no longer running now.
        try { File.Delete(HelperPaths.PreviousExecutable); } catch { }
        try { if (Directory.Exists(HelperPaths.StagingRoot)) Directory.Delete(HelperPaths.StagingRoot, recursive: true); } catch { }
        _loop = Task.Run(() => ServeAsync(_stopping.Token));
    }

    protected override void OnStop() => Shutdown();
    protected override void OnShutdown() => Shutdown();

    private void Shutdown()
    {
        _stopping.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(20)); } catch { }
    }

    private async Task ServeAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            var stopAfterResponse = false;
            await using var pipe = CreatePipe();
            using (var idle = CancellationTokenSource.CreateLinkedTokenSource(stopping))
            {
                idle.CancelAfter(IdleTimeout);
                try
                {
                    await pipe.WaitForConnectionAsync(idle.Token);
                }
                catch (OperationCanceledException)
                {
                    if (!stopping.IsCancellationRequested) RequestStop();
                    return;
                }
            }

            try
            {
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var line = await ReadBoundedLineAsync(reader, stopping);
                HelperResponse response;
                if (line is null)
                {
                    response = Fail("Empty request.");
                }
                else
                {
                    HelperRequest? request = null;
                    try { request = JsonSerializer.Deserialize(line, InstallHelperJsonContext.Default.HelperRequest); }
                    catch (JsonException) { }
                    (response, stopAfterResponse) = request is null
                        ? (Fail("Malformed request."), false)
                        : await HandleAsync(pipe, request, stopping);
                }

                await writer.WriteLineAsync(JsonSerializer.Serialize(response, InstallHelperJsonContext.Default.HelperResponse));
                try { pipe.WaitForPipeDrain(); } catch (IOException) { }
            }
            catch (IOException)
            {
                // Client went away; serve the next one.
            }

            if (stopAfterResponse)
            {
                RequestStop();
                return;
            }
        }
    }

    private static async Task<(HelperResponse Response, bool StopAfter)> HandleAsync(
        NamedPipeServerStream pipe, HelperRequest request, CancellationToken stopping)
    {
        switch (request.Operation)
        {
            case InstallHelperContract.OperationStatus:
                return (Ok("Ready."), false);

            case InstallHelperContract.OperationInstall:
                return (await PackageRunner.RunAsync(pipe, request, stopping), false);

            case InstallHelperContract.OperationUpdateHelper:
                var updated = await SelfUpdater.UpdateAsync(stopping);
                // Stop so the Service Control Manager starts the new binary on the next request.
                return (updated.Response, updated.Replaced);

            case InstallHelperContract.OperationForgetGrevReader:
                return (GrevReaderRegistration.Remove(), false);

            case InstallHelperContract.OperationRemove:
                return (SelfRemoval.MarkForRemoval(), true);

            default:
                return (Fail("Unknown operation."), false);
        }
    }

    private void RequestStop()
    {
        // ServiceBase.Stop must not run on the thread OnStop waits for.
        _ = Task.Run(() => { try { Stop(); } catch { } });
    }

    private static async Task<string?> ReadBoundedLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var buffer = new char[1];
        var builder = new System.Text.StringBuilder();
        while (builder.Length <= MaxRequestCharacters)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), timeout.Token);
            if (read == 0) return builder.Length == 0 ? null : builder.ToString();
            if (buffer[0] == '\n') return builder.ToString().TrimEnd('\r');
            builder.Append(buffer[0]);
        }

        return null;
    }

    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            InstallHelperContract.PipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            0,
            0,
            security);
    }

    internal static HelperResponse Ok(string message, int exitCode = 0) =>
        new(true, exitCode, message, InstallHelperContract.Version.ToString());

    internal static HelperResponse Fail(string message, int exitCode = -1) =>
        new(false, exitCode, message, InstallHelperContract.Version.ToString());
}
