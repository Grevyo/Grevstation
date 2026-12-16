using System.IO;
using System.Windows;
using System.Windows.Controls;
using Grevstation.Storage;
using Grevstation.Store.SystemFiles;

namespace Grevstation.Views;

/// <summary>Settings → BIOS &amp; Firmware: what each emulator has, and a scan the pad can start.</summary>
public partial class SettingsView
{
    private static readonly (string System, SystemFileKind Kind, string Missing, bool Optional)[] SystemFileRows =
    [
        ("PlayStation 2 BIOS (PCSX2)", SystemFileKind.PlayStation2Bios, "Needs a BIOS dumped from a PlayStation 2 you own", false),
        ("PlayStation 3 system software (RPCS3)", SystemFileKind.PlayStation3Firmware, "Needs PS3UPDAT.PUP, free from playstation.com", false),
        ("PS Vita system software (Vita3K)", SystemFileKind.VitaFirmware, "Needs PSVUPDAT.PUP, free from playstation.com", false),
        ("Xbox boot ROM (xemu)", SystemFileKind.XboxBootRom, "Needs your MCPX boot ROM (mcpx_1.0.bin)", false),
        ("Xbox flash BIOS (xemu)", SystemFileKind.XboxFlashRom, "Needs your flash BIOS (for example Complex_4627.bin)", false),
        ("Xbox hard disk (xemu)", SystemFileKind.XboxHardDisk, "Needs your Xbox hard disk image (.qcow2)", false),
        ("Wii U keys (Cemu)", SystemFileKind.WiiUKeys, "Only needed for encrypted Wii U dumps (keys.txt)", true),
        ("3DS keys (Azahar)", SystemFileKind.Nintendo3DSKeys, "Only needed for encrypted 3DS games (aes_keys.txt)", true),
        ("Retro BIOS (RetroArch)", SystemFileKind.RetroArchBios, "Optional: Sega CD needs one; PS1 and Saturn run more accurately with theirs (for example scph5501.bin)", true)
    ];

    private SystemFilesService? _systemFiles;

    private SystemFilesService SystemFiles => _systemFiles ??= new SystemFilesService(new MachineDefaultsService(new AppPaths()));

    private async void OpenSystemFilesSection()
    {
        OpenSettingsSection(SystemFilesSection, SystemFilesSectionContent, "BIOS & Firmware");
        await RefreshSystemFilesAsync();
    }

    private async Task RefreshSystemFilesAsync()
    {
        try
        {
            var biosRoot = await new MachineDefaultsService(new AppPaths()).GetBiosRootAsync();
            SystemFilesFolderText.Text = $"BIOS folder: {biosRoot}";
            var found = await Task.Run(() => SystemFileRows.ToDictionary(row => row.Kind, row => SystemFilesService.FindInBios(biosRoot, row.Kind)));
            var systems = new[]
            {
                ("PS2", new[] { SystemFileKind.PlayStation2Bios }),
                ("PS3", new[] { SystemFileKind.PlayStation3Firmware }),
                ("PS Vita", new[] { SystemFileKind.VitaFirmware }),
                ("Xbox", new[] { SystemFileKind.XboxBootRom, SystemFileKind.XboxFlashRom, SystemFileKind.XboxHardDisk })
            };
            var ready = systems.Count(system => system.Item2.All(kind => found[kind].Count > 0));
            SystemFilesSummaryText.Text = ready == systems.Length
                ? "Every emulator that needs system files has them"
                : $"{ready} of {systems.Length} systems that need console files are ready";
            SystemFilesList.Children.Clear();
            foreach (var row in SystemFileRows)
            {
                var files = found[row.Kind];
                var line = new Grid { Margin = new Thickness(0, 0, 0, 10) };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                line.ColumnDefinitions.Add(new ColumnDefinition());
                var mark = new TextBlock
                {
                    Text = files.Count > 0 ? "✔" : row.Optional ? "–" : "✖",
                    FontSize = 18,
                    Foreground = (System.Windows.Media.Brush)FindResource(files.Count > 0 ? "AccentBrush" : "MutedBrush")
                };
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = row.System, FontSize = 16, FontWeight = FontWeights.SemiBold });
                text.Children.Add(new TextBlock
                {
                    Text = files.Count > 0 ? "Ready: " + string.Join(", ", files.Select(Path.GetFileName)) : row.Missing,
                    Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
                Grid.SetColumn(text, 1);
                line.Children.Add(mark);
                line.Children.Add(text);
                SystemFilesList.Children.Add(line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SystemFilesStatusText.Text = "The BIOS folder could not be read: " + ex.Message;
        }
    }

    private async void SystemFilesScan_Click(object sender, RoutedEventArgs e)
    {
        SystemFilesScanButton.IsEnabled = false;
        SystemFilesStatusText.Text = "Looking in Downloads, Desktop, Documents, old emulator folders and USB drives…";
        try
        {
            var report = await SystemFiles.CollectAsync(deepScan: true);
            SystemFilesStatusText.Text = report.Copied.Count == 0
                ? "Nothing new found. Everything already in the BIOS folder is listed above."
                : $"Found and copied {report.Copied.Count}: {string.Join(", ", report.Copied)}. Emulators use them from the next game you start.";
            await RefreshSystemFilesAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SystemFilesStatusText.Text = "The scan stopped: " + ex.Message;
        }
        finally
        {
            SystemFilesScanButton.IsEnabled = true;
            SystemFilesScanButton.Focus();
        }
    }
}
