using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;
using Grevstation.InstallHelper;
using Grevstation.InstallHelper.Contract;

var failures = 0;
void Check(bool condition, string name)
{
    if (condition) return;
    failures++;
    Console.Error.WriteLine("FAIL: " + name);
}

// ---- Catalog: everything the LocalSystem helper will ever run is fixed here. ----
var ids = ElevatedPackageCatalog.All.Select(p => p.Id).ToList();
Check(ids.Count == ids.Distinct(StringComparer.Ordinal).Count(), "Package ids are unique");
foreach (var package in ElevatedPackageCatalog.All)
{
    Check(package.Arguments.Length > 0, $"{package.Id} has silent arguments");
    Check(package.SuccessExitCodes.Contains(0), $"{package.Id} treats exit code 0 as success");
    Check(package.MinimumBytes > 0 && package.MaximumBytes > package.MinimumBytes, $"{package.Id} has a plausible size range");
    Check(!package.Arguments.Any(a => a.Contains("/D=", StringComparison.OrdinalIgnoreCase) || a.Contains("DIR=", StringComparison.OrdinalIgnoreCase)),
        $"{package.Id} never lets an elevated installer write to a chosen folder");
    if (package.Verification == ElevatedVerification.Sha256)
        Check(package.Expected.Length == 64 && package.Expected.All(Uri.IsHexDigit), $"{package.Id} pins a SHA-256");
    if (package.Verification == ElevatedVerification.Publisher)
        Check(package.Expected is "Valve Corp." or "Microsoft Corporation", $"{package.Id} pins a known publisher");
}

Check(ElevatedPackageCatalog.Find(ElevatedPackageCatalog.SteamId)!.Arguments.SequenceEqual(["/S"]), "Steam runs with /S only");
Check(ElevatedPackageCatalog.Find(ElevatedPackageCatalog.VisualCppRuntimeId)!.Arguments.Contains("/quiet"),
    "The C++ runtime installs with /quiet (no progress window)");
Check(ElevatedPackageCatalog.Find("kodi") is null, "Kodi (per-GrevID folder install) is never run elevated");
Check(ElevatedPackageCatalog.Find("discord") is null, "Discord (per-user install) is never run elevated");
Check(ElevatedPackageCatalog.Find("STEAM") is null, "Package ids are case-sensitive");

// ---- Request validation ----
string? Error(string? id, string? path) => RequestValidation.ValidateInstall(new HelperRequest("install", id, path)).Error;
Check(Error("steam", @"C:\Users\Grev\AppData\Local\Temp\Grevstation\SteamSetup.exe") is null, "A local .exe for a catalogued package is accepted");
Check(Error("not-a-package", @"C:\Temp\setup.exe") is not null, "Unknown package rejected");
Check(Error(null, @"C:\Temp\setup.exe") is not null, "Missing package rejected");
Check(Error("steam", null) is not null, "Missing path rejected");
Check(Error("steam", @"\\server\share\SteamSetup.exe") is not null, "UNC path rejected");
Check(Error("steam", @"//server/share/SteamSetup.exe") is not null, "Forward-slash UNC path rejected");
Check(Error("steam", @"SteamSetup.exe") is not null, "Relative path rejected");
Check(Error("steam", @"C:\Temp\SteamSetup.msi") is not null, "Non-exe rejected");
Check(Error("steam", @"C:\Temp\" + new string('a', 1100) + ".exe") is not null, "Overlong path rejected");

// ---- GrevReader manifest trust ----
var goodHash = new string('A', 64);
Check(RequestValidation.ValidateGrevReaderManifest("https://github.com/Grevyo/GrevReader-Releases/releases/download/v1/GrevReaderSetup.exe", goodHash) == goodHash,
    "GrevReader manifest from its own releases accepted");
Check(RequestValidation.ValidateGrevReaderManifest("https://github.com/someone/else/releases/download/v1/x.exe", goodHash) is null, "Other repo rejected");
Check(RequestValidation.ValidateGrevReaderManifest("http://github.com/Grevyo/GrevReader-Releases/releases/download/v1/x.exe", goodHash) is null, "Plain HTTP rejected");
Check(RequestValidation.ValidateGrevReaderManifest("https://github.com/Grevyo/GrevReader-Releases/releases/download/v1/x.exe", "xyz") is null, "Bad hash rejected");

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} Install Helper check(s) failed.");
    return 1;
}

Console.WriteLine("Install Helper tests passed: fixed catalog, silent arguments, no elevated folder choice, request and manifest validation.");

// ---- End to end against the real service (CI only: needs an elevated, disposable machine). ----
if (args.Length == 2 && args[0] == "--e2e")
    return await EndToEndAsync(args[1]);
return 0;

static async Task<int> EndToEndAsync(string helperExe)
{
    static async Task<int> RunAsync(string exe, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false })!;
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    static async Task<HelperResponse> SendAsync(HelperRequest request)
    {
        using (var controller = new ServiceController(InstallHelperContract.ServiceName))
        {
            if (controller.Status == ServiceControllerStatus.Stopped) controller.Start();
            controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        }

        await using var pipe = new NamedPipeClientStream(".", InstallHelperContract.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await pipe.ConnectAsync(timeout.Token);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, leaveOpen: true);
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, InstallHelperJsonContext.Default.HelperRequest));
        var line = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("No response.");
        return JsonSerializer.Deserialize(line, InstallHelperJsonContext.Default.HelperResponse)!;
    }

    var failed = false;
    void Expect(bool condition, string name)
    {
        Console.WriteLine((condition ? "ok   " : "FAIL ") + name);
        failed |= !condition;
    }

    Expect(await RunAsync(helperExe, "--register") == 0, "Helper registers as a service");
    try
    {
        var status = await SendAsync(new HelperRequest(InstallHelperContract.OperationStatus));
        Expect(status.Success && status.HelperVersion == InstallHelperContract.Version.ToString(), "Service answers status with its version");

        // A fake "SteamSetup.exe" must be refused before anything runs.
        var fake = Path.Combine(Path.GetTempPath(), "GrevstationHelperE2E", "SteamSetup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fake)!);
        await File.WriteAllBytesAsync(fake, new byte[1024 * 1024]);
        var refused = await SendAsync(new HelperRequest(InstallHelperContract.OperationInstall, ElevatedPackageCatalog.SteamId, fake));
        Expect(!refused.Success && refused.Message.Contains("expected publisher (Valve Corp.)", StringComparison.Ordinal),
            "An unsigned file posing as SteamSetup.exe is refused: " + refused.Message);

        var unknown = await SendAsync(new HelperRequest(InstallHelperContract.OperationInstall, "cmd", @"C:\Windows\System32\cmd.exe"));
        Expect(!unknown.Success, "A package outside the catalog is refused");

        // GrevReader's registration goes without running anything from its user-writable folder.
        const string grevReaderKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6B1D0DB5-9418-4DA3-A251-84286237D438}_is1";
        using (var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(grevReaderKey)) key.SetValue("DisplayName", "GrevReader");
        var menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "GrevCo");
        Directory.CreateDirectory(menu);
        await File.WriteAllTextAsync(Path.Combine(menu, "GrevReader.lnk"), "test");
        var forgotten = await SendAsync(new HelperRequest(InstallHelperContract.OperationForgetGrevReader));
        using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(grevReaderKey))
            Expect(forgotten.Success && key is null && !Directory.Exists(menu), "GrevReader is removed from Windows without its uninstaller: " + forgotten.Message);
        Expect((await SendAsync(new HelperRequest(InstallHelperContract.OperationForgetGrevReader))).Success, "Removing GrevReader twice is harmless");

        var removed = await SendAsync(new HelperRequest(InstallHelperContract.OperationRemove));
        Expect(removed.Success, "Service removes itself on request");
        await Task.Delay(3000);
        Expect(!ServiceController.GetServices().Any(s => s.ServiceName == InstallHelperContract.ServiceName), "Service is gone after removal");
    }
    finally
    {
        if (ServiceController.GetServices().Any(s => s.ServiceName == InstallHelperContract.ServiceName))
            await RunAsync(helperExe, "--unregister");
    }

    return failed ? 1 : 0;
}
