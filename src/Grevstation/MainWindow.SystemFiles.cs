using System.IO;
using System.Windows.Threading;
using Grevstation.Notifications;
using Grevstation.Store.SystemFiles;

namespace Grevstation;

/// <summary>
/// Picks up BIOS, firmware and key files without anyone asking: once a little after start
/// (Downloads, Desktop, Documents, old emulator folders), and whenever a USB stick or SD card is
/// plugged in. Files are only copied into the BIOS folder here; each emulator applies them at
/// its next launch, so a firmware install never starts in the middle of a game.
/// </summary>
public partial class MainWindow
{
    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private readonly DispatcherTimer _systemFilesDriveTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool _systemFilesReady;
    private int _systemFilesScanActive;

    private void InitializeSystemFilesWatch()
    {
        if (_systemFilesReady) return;
        _systemFilesReady = true;
        _applianceWindowSource?.AddHook(SystemFilesWindowProc);
        _systemFilesDriveTimer.Tick += async (_, _) =>
        {
            _systemFilesDriveTimer.Stop();
            await ScanForSystemFilesAsync(removableOnly: true);
        };
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(45));
            // The full scan (Downloads, Documents, old emulator folders) once a day is plenty:
            // USB sticks are scanned when plugged in, and a launch scans when something is missing.
            var stamp = Path.Combine(_paths.RuntimeData, "system-files-scan.stamp");
            try
            {
                if (File.Exists(stamp) && DateTime.UtcNow - File.GetLastWriteTimeUtc(stamp) < TimeSpan.FromHours(20)) return;
                Directory.CreateDirectory(_paths.RuntimeData);
                File.WriteAllText(stamp, DateTimeOffset.UtcNow.ToString("O"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            await ScanForSystemFilesAsync(removableOnly: false);
        }, DispatcherPriority.ApplicationIdle);
    }

    private IntPtr SystemFilesWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Wait a few seconds after a drive arrives: Windows mounts and indexes it first, and a
        // stick often raises several arrival messages.
        if (message == WmDeviceChange && wParam.ToInt32() == DbtDeviceArrival)
        {
            _systemFilesDriveTimer.Stop();
            _systemFilesDriveTimer.Start();
        }

        return IntPtr.Zero;
    }

    private async Task ScanForSystemFilesAsync(bool removableOnly)
    {
        if (Interlocked.Exchange(ref _systemFilesScanActive, 1) == 1) return;
        try
        {
            var service = new SystemFilesService(_machineDefaults);
            var report = removableOnly
                ? await service.CollectFromAsync(SystemFilesService.RemovableDriveRoots())
                : await service.CollectAsync(deepScan: true);
            if (report.Copied.Count == 0 || _notificationService is null) return;

            var names = string.Join(", ", report.Copied.Take(4)) + (report.Copied.Count > 4 ? $" and {report.Copied.Count - 4} more" : "");
            await _notificationService.PublishAsync(
                NotificationSeverity.Success,
                "System files",
                report.Copied.Count == 1 ? "System file found" : $"{report.Copied.Count} system files found",
                $"Copied {names} into the BIOS folder. Your emulators use them from the next game you start.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Best effort: a launch still prepares the emulator and names anything missing.
        }
        finally
        {
            Volatile.Write(ref _systemFilesScanActive, 0);
        }
    }
}
