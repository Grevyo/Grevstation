using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Grevstation.Installer;

public partial class MainWindow : Window
{
    private readonly Grid[] _pages;
    private readonly TextBlock[] _steps;
    private readonly DispatcherTimer _controllerTimer;
    private readonly bool _updateMode;
    private int _page;
    private bool _installing;
    private bool _installed;
    private string _gamesPath = @"C:\GrevCo\Grevstation\Games";
    private string _biosPath = @"C:\GrevCo\Grevstation\bios";
    private readonly PadInput _pad = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private RetryMode _retry;
    private Action<string>? _folderPicked;
    private string? _folderPickerPath;

    private enum RetryMode { None, Install, Update }

    private const string DefaultInstallDirectory = @"C:\GrevCo\Grevstation";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{EA4D6CAE-5909-4557-9BC2-0C9B89151999}_is1";

    public MainWindow()
    {
        _updateMode = Environment.GetCommandLineArgs()
            .Skip(1)
            .Any(argument => string.Equals(argument, "--update", StringComparison.OrdinalIgnoreCase));
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "unknown";
        SetupVersionText.Text = $"{(_updateMode ? "UPDATE" : "SETUP")}  ·  {version}";
        _pages = [WelcomePage, IntentPage, ConsolesPage, FoldersPage, ReadyPage, InstallPage];
        _steps = [Step1, Step2, Step3, Step4, Step5];
        _controllerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
        _controllerTimer.Tick += PollController;
        _controllerTimer.Start();
        InstallLocationText.Text = ResolveInstallDirectory();
        Loaded += (_, _) =>
        {
            AnimateHero();
            if (_updateMode)
            {
                _ = RunUpdateAsync();
            }
            else
            {
                NextButton.Focus();
            }
        };
    }

    private async Task RunUpdateAsync()
    {
        ShowPage(5);
        InstallTitle.Text = "Updating Grevstation";
        InstallStatus.Text = "Waiting for Grevstation to close safely";
        try
        {
            await WaitForGrevstationToExitAsync(TimeSpan.FromSeconds(30));
            await RunInstallerAsync(skipRunningAppCheck: true);
            if (!_installed) return;

            var app = Path.Combine(ResolveInstallDirectory(), "Grevstation.exe");
            if (!File.Exists(app))
            {
                throw new FileNotFoundException("The update completed, but Grevstation could not be found.", app);
            }

            Process.Start(new ProcessStartInfo(app) { UseShellExecute = true });
            Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or Win32Exception)
        {
            _installing = false;
            InstallTitle.Text = "Update needs your attention.";
            InstallStatus.Text = ex.Message;
            InstallPercent.Text = "";
            NavigationBar.Visibility = Visibility.Visible;
            BackButton.Visibility = Visibility.Collapsed;
            NextButton.Content = "Try again";
            _retry = RetryMode.Update;
            NextButton.Focus();
        }
    }

    /// <summary>
    /// Process names of the shell. An update from a build made before the rename to Grevstation is
    /// started by GrevHome.exe, so setup must wait for that one to close too.
    /// </summary>
    private static readonly string[] AppProcessNames = ["Grevstation", "GrevHome"];

    private static bool IsAppRunning() =>
        AppProcessNames.Any(name => Process.GetProcessesByName(name).Any(process => !process.HasExited));

    private static async Task WaitForGrevstationToExitAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (IsAppRunning())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new InvalidOperationException("Grevstation did not close in time. Close it completely, then select Try again.");
            }

            await Task.Delay(200);
        }
    }

    private void AnimateHero()
    {
        var pulse = new DoubleAnimation(0.96, 1.04, TimeSpan.FromSeconds(2.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
        HeroScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        HeroScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
        HeroRotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty,
            new DoubleAnimation(-2, 2, TimeSpan.FromSeconds(4.5)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        ((TranslateTransform)AmbientPurple.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-35, 48, TimeSpan.FromSeconds(11)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        ((TranslateTransform)AmbientCyan.RenderTransform).BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(-28, 30, TimeSpan.FromSeconds(9)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
    }

    private void ShowPage(int page)
    {
        _page = Math.Clamp(page, 0, _pages.Length - 1);
        HideNotice();
        foreach (var item in _pages) item.Visibility = Visibility.Collapsed;
        var target = _pages[_page];
        target.Visibility = Visibility.Visible;
        target.Opacity = 0;
        target.RenderTransform = new TranslateTransform(22, 0);
        target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        ((TranslateTransform)target.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(22, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        var activeStep = _page switch { 0 => 0, 1 => 1, 2 => 2, 3 => 3, _ => 4 };
        for (var i = 0; i < _steps.Length; i++)
        {
            _steps[i].Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(i == activeStep ? "#FFFFFF" : i < activeStep ? "#4ACFF3" : "#65718C"));
            _steps[i].FontWeight = i == activeStep ? FontWeights.SemiBold : FontWeights.Normal;
        }

        BackButton.Visibility = _page is > 0 and < 5 ? Visibility.Visible : Visibility.Collapsed;
        NavigationBar.Visibility = _page == 5 && !_installed ? Visibility.Collapsed : Visibility.Visible;
        ControllerHint.Visibility = _page == 5 ? Visibility.Collapsed : Visibility.Visible;
        NextButton.Content = _page switch { 0 => "Get started", 4 => "Install Grevstation", 5 => "Launch Grevstation", _ => "Continue" };
        Dispatcher.InvokeAsync(FocusPageStart, DispatcherPriority.Input);
    }

    private void FocusPageStart()
    {
        var target = _page switch
        {
            1 => (UIElement)PcGamesCheck,
            2 => Ps1Check,
            3 => GamesStandard,
            _ => NextButton
        };
        target.Focus();
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_retry != RetryMode.None)
        {
            var retry = _retry;
            _retry = RetryMode.None;
            if (retry == RetryMode.Update) _ = RunUpdateAsync();
            else ShowPage(4);
            return;
        }
        if (_page == 0) { ShowPage(1); return; }
        if (_page == 1)
        {
            if (PcGamesCheck.IsChecked != true && AppsCheck.IsChecked != true && EmulatorsCheck.IsChecked != true)
            {
                ShowNotice("Choose at least one thing you want Grevstation to handle.");
                return;
            }
            ShowPage(EmulatorsCheck.IsChecked == true ? 2 : 3); return;
        }
        if (_page == 2)
        {
            if (!ConsoleChecks().Any(x => x.IsChecked == true))
            {
                ShowNotice("Choose at least one system, or go back and turn off Emulators.");
                return;
            }
            ShowPage(3); return;
        }
        if (_page == 3)
        {
            if ((GamesExisting.IsChecked == true && !Directory.Exists(_gamesPath)) ||
                (EmulatorsCheck.IsChecked == true && BiosExisting.IsChecked == true && !Directory.Exists(_biosPath)))
            {
                ShowNotice("Choose existing folders for the options you picked, or switch back to the Grevstation standard.");
                return;
            }
            ReadySelectionText.Text = string.Join(" · ", SelectedUsage());
            ShowPage(4); return;
        }
        if (_page == 4) { _ = RunInstallerAsync(); return; }
        if (_page == 5 && _installed)
        {
            var app = Path.Combine(ResolveInstallDirectory(), "Grevstation.exe");
            if (!File.Exists(app))
            {
                ShowNotice($"Grevstation was installed, but Grevstation.exe was not found in {Path.GetDirectoryName(app)}.");
                return;
            }
            Process.Start(new ProcessStartInfo(app) { UseShellExecute = true });
            Close();
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_installing) return;
        if (FolderPicker.Visibility == Visibility.Visible) { CloseFolderPicker(); return; }
        // Leaving a failed install screen cancels its pending retry, so the next Install press
        // really installs instead of only redrawing the page.
        _retry = RetryMode.None;
        if (_page == 3 && EmulatorsCheck.IsChecked != true) ShowPage(1);
        else ShowPage(_page - 1);
    }

    private IEnumerable<string> SelectedUsage()
    {
        if (PcGamesCheck.IsChecked == true) yield return "PC games";
        if (AppsCheck.IsChecked == true) yield return "Apps";
        if (EmulatorsCheck.IsChecked == true) yield return "Emulators";
    }

    private CheckBox[] ConsoleChecks() => [Ps1Check, Ps2Check, Ps3Check, DsCheck, SwitchCheck, ThreeDsCheck, XboxCheck];

    private void FolderChoice_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        BrowseGamesButton.Visibility = GamesExisting.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BrowseBiosButton.Visibility = BiosExisting.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        GamesStandardNotice.Visibility = GamesStandard.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BiosStandardNotice.Visibility = BiosStandard.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (GamesStandard.IsChecked == true) _gamesPath = @"C:\GrevCo\Grevstation\Games";
        if (BiosStandard.IsChecked == true) _biosPath = @"C:\GrevCo\Grevstation\bios";
        GamesPathText.Text = _gamesPath;
        BiosPathText.Text = _biosPath;
    }

    private void BrowseGames_Click(object sender, RoutedEventArgs e) =>
        OpenFolderPicker("Choose your Games folder", _gamesPath, path => { _gamesPath = path; GamesPathText.Text = path; });

    private void BrowseBios_Click(object sender, RoutedEventArgs e) =>
        OpenFolderPicker("Choose your BIOS folder", _biosPath, path => { _biosPath = path; BiosPathText.Text = path; });

    // A controller-first folder browser. The Windows folder dialog cannot be driven by a gamepad,
    // so drives and folders are shown as ordinary focusable buttons instead.
    private void OpenFolderPicker(string title, string startPath, Action<string> picked)
    {
        _folderPicked = picked;
        FolderPickerTitle.Text = title;
        PageHost.IsEnabled = false;
        NavigationBar.IsEnabled = false;
        FolderPicker.Visibility = Visibility.Visible;
        ShowFolder(Directory.Exists(startPath) ? startPath : null);
    }

    private void ShowFolder(string? path)
    {
        _folderPickerPath = path;
        FolderList.Children.Clear();
        FolderPickerPath.Text = path ?? "Choose a drive";
        FolderUseButton.IsEnabled = path is not null;
        FolderUpButton.IsEnabled = path is not null;

        List<(string Label, string Target)> entries;
        try
        {
            entries = path is null
                ? DriveInfo.GetDrives()
                    .Where(drive => drive.IsReady && drive.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network)
                    .Select(drive => (string.IsNullOrWhiteSpace(drive.VolumeLabel)
                        ? drive.Name.TrimEnd('\\')
                        : $"{drive.Name.TrimEnd('\\')}  {drive.VolumeLabel}", drive.RootDirectory.FullName))
                    .ToList()
                : new DirectoryInfo(path).EnumerateDirectories()
                    .Where(directory => (directory.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                    .OrderBy(directory => directory.Name, StringComparer.OrdinalIgnoreCase)
                    .Take(400)
                    .Select(directory => (directory.Name, directory.FullName))
                    .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            entries = [];
            FolderPickerPath.Text = $"{path} – this folder cannot be opened.";
        }

        foreach (var (label, target) in entries)
        {
            var button = new Button
            {
                Content = label,
                Style = (Style)FindResource("QuietButton"),
                Margin = new Thickness(0, 0, 10, 10),
                MinWidth = 160
            };
            button.Click += (_, _) => ShowFolder(target);
            FolderList.Children.Add(button);
        }
        if (path is not null && entries.Count == 0 && FolderPickerPath.Text == path)
        {
            FolderPickerPath.Text = $"{path} – no folders inside. Choose Use this folder or go up a level.";
        }

        FolderListScroll.ScrollToTop();
        Dispatcher.InvokeAsync(ShowFolderFocus, DispatcherPriority.Input);
    }

    private void FolderUp_Click(object sender, RoutedEventArgs e)
    {
        if (_folderPickerPath is null) return;
        ShowFolder(Directory.GetParent(_folderPickerPath)?.FullName);
    }

    private void FolderUse_Click(object sender, RoutedEventArgs e)
    {
        if (_folderPickerPath is { } path && Directory.Exists(path)) _folderPicked?.Invoke(path);
        CloseFolderPicker();
    }

    private void FolderCancel_Click(object sender, RoutedEventArgs e) => CloseFolderPicker();

    private void CloseFolderPicker()
    {
        FolderPicker.Visibility = Visibility.Collapsed;
        PageHost.IsEnabled = true;
        NavigationBar.IsEnabled = true;
        _folderPicked = null;
        FocusPageStart();
    }

    private void ShowNotice(string message)
    {
        NoticeText.Text = message;
        NoticeText.Visibility = Visibility.Visible;
    }

    private void HideNotice()
    {
        NoticeText.Text = string.Empty;
        NoticeText.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Where Grevstation is actually installed. Inno Setup reuses an existing install's folder on
    /// upgrade and records it under the uninstall key, so launching or updating must read it
    /// rather than assume the default.
    /// </summary>
    private static string ResolveInstallDirectory()
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(UninstallKey);
                if (key?.GetValue("InstallLocation") is string location && !string.IsNullOrWhiteSpace(location))
                {
                    return location.TrimEnd('\\');
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
            }
        }
        return DefaultInstallDirectory;
    }

    private const string LegacyFolderName = "GrevHome";
    private const string FolderName = "Grevstation";

    /// <summary>
    /// Builds from before the rename to Grevstation installed (and kept all their data) in
    /// ...\GrevCo\GrevHome. Move that folder to ...\GrevCo\Grevstation, then leave a junction at the
    /// old path so any absolute path saved in a profile, emulator config or game library keeps
    /// resolving. It is a rename on the same drive, so it is instant and all-or-nothing. If it
    /// cannot happen (something has a file open in there), Grevstation is installed into the old
    /// folder instead and keeps working from it. Returns the folder to install into.
    /// </summary>
    private static string PrepareInstallDirectory(string migrationLogPath)
    {
        var current = ResolveInstallDirectory();
        if (string.Equals(current, DefaultInstallDirectory, StringComparison.OrdinalIgnoreCase))
        {
            // No previous install recorded. A hand-made legacy folder may still hold data.
            var legacyDefault = Path.Combine(Path.GetDirectoryName(DefaultInstallDirectory)!, LegacyFolderName);
            if (Directory.Exists(DefaultInstallDirectory) || !Directory.Exists(legacyDefault)) return current;
            current = legacyDefault;
        }

        var currentInfo = new DirectoryInfo(current);
        var parent = currentInfo.Parent;
        if (parent is null ||
            !string.Equals(currentInfo.Name, LegacyFolderName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(parent.Name, "GrevCo", StringComparison.OrdinalIgnoreCase))
        {
            return current; // A custom install location: leave it exactly where the user put it.
        }

        var target = Path.Combine(parent.FullName, FolderName);
        if (currentInfo.Exists && currentInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            // Already migrated; the old path is the compatibility junction.
            return Directory.Exists(target) ? target : current;
        }

        if (!currentInfo.Exists) return target;
        if (Directory.Exists(target))
        {
            LogMigration(migrationLogPath, $"Both {current} and {target} exist; not merging them. Installing into {current}.");
            return current;
        }

        try
        {
            Directory.Move(current, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogMigration(migrationLogPath, $"Could not move {current} to {target}: {ex.Message}. Installing into {current}.");
            return current;
        }

        LogMigration(migrationLogPath, $"Moved {current} to {target}.");
        if (TryCreateJunction(current, target))
        {
            LogMigration(migrationLogPath, $"Left a junction at {current} pointing to {target}.");
        }
        else
        {
            LogMigration(migrationLogPath, $"Could not create a junction at {current}; saved absolute paths may need updating.");
        }
        return target;
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        try
        {
            // Directory junctions need no administrator rights or Developer Mode, unlike symlinks.
            var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "/c", "mklink", "/J", linkPath, targetPath }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return false;
            process.WaitForExit(15000);
            return process.HasExited && process.ExitCode == 0 && Directory.Exists(linkPath);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }

    private static void LogMigration(string logPath, string message)
    {
        try
        {
            File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async Task RunInstallerAsync(bool skipRunningAppCheck = false)
    {
        _installing = true;
        ShowPage(5);
        var progress = 3d;
        var progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        progressTimer.Tick += (_, _) =>
        {
            progress = Math.Min(92, progress + Math.Max(0.15, (94 - progress) / 90));
            InstallProgress.Value = progress;
            InstallPercent.Text = $"{progress:0}%";
            InstallStatus.Text = progress < 25 ? "Preparing the Grevstation engine" : progress < 72 ? "Installing Grevstation and browser components" : "Finishing your setup";
        };
        progressTimer.Start();

        string? tempRoot = null;
        try
        {
            if (!skipRunningAppCheck && IsAppRunning())
            {
                throw new InvalidOperationException("Grevstation is still running. Close it completely, then select Try again.");
            }

            tempRoot = Path.Combine(Path.GetTempPath(), "GrevstationInstaller", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            var enginePath = Path.Combine(tempRoot, "GrevstationSetupEngine.exe");
            var logDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grevstation", "Installer Logs");
            Directory.CreateDirectory(logDirectory);
            var logPath = Path.Combine(logDirectory, $"setup-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            var installDirectory = await Task.Run(() => PrepareInstallDirectory(Path.Combine(logDirectory, "rename-migration.log")));
            await ExtractEngineAsync(enginePath);

            var selectedConsoles = string.Join('|', ConsoleChecks().Where(x => x.IsChecked == true).Select(x => x.Content?.ToString()));
            var start = new ProcessStartInfo(enginePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = tempRoot
            };
            foreach (var argument in new[]
            {
                "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS", $"/LOG={logPath}",
                $"/DIR={installDirectory}",
                $"/UPDATE={(_updateMode ? 1 : 0)}",
                $"/GAMESROOT={_gamesPath}", $"/BIOSROOT={_biosPath}",
                $"/PCGAMES={(PcGamesCheck.IsChecked == true ? 1 : 0)}",
                $"/APPS={(AppsCheck.IsChecked == true ? 1 : 0)}",
                $"/EMULATORS={(EmulatorsCheck.IsChecked == true ? 1 : 0)}",
                $"/CONSOLES={selectedConsoles}"
            }) start.ArgumentList.Add(argument);

            using var process = Process.Start(start) ?? throw new InvalidOperationException("The setup engine could not start.");
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new InvalidOperationException(BuildSetupError(process.ExitCode, logPath));

            var helperNote = _updateMode ? "" : await TryRegisterInstallHelperAsync(ResolveInstallDirectory());

            progressTimer.Stop();
            InstallProgress.Value = 100;
            InstallPercent.Text = "100%";
            InstallTitle.Text = "Your Grevstation is ready.";
            InstallStatus.Text = $"Installed at {ResolveInstallDirectory()}{helperNote}";
            _installed = true;
            _installing = false;
            NavigationBar.Visibility = Visibility.Visible;
            BackButton.Visibility = Visibility.Collapsed;
            NextButton.Content = "Launch Grevstation";
            NextButton.Focus();
        }
        catch (Exception ex)
        {
            progressTimer.Stop();
            _installing = false;
            InstallTitle.Text = "Setup needs your attention.";
            InstallStatus.Text = ex.Message;
            InstallPercent.Text = "";
            NavigationBar.Visibility = Visibility.Visible;
            BackButton.Visibility = _updateMode ? Visibility.Collapsed : Visibility.Visible;
            NextButton.Content = "Try again";
            _retry = _updateMode ? RetryMode.Update : RetryMode.Install;
            NextButton.Focus();
        }
        finally
        {
            if (tempRoot is not null)
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }
    }

    /// <summary>
    /// The single administrator approval Grevstation ever asks for: registers the Grevstation
    /// Install Helper so every later Grev Store install (Steam, GrevReader, runtimes, Plex,
    /// Jellyfin) runs silently with no UAC prompt. Declining is not fatal; the Grev Store asks
    /// again the first time a package needs it.
    /// </summary>
    private async Task<string> TryRegisterInstallHelperAsync(string installDirectory)
    {
        var helper = Path.Combine(installDirectory, "InstallHelper", "GrevstationInstallHelper.exe");
        if (!File.Exists(helper)) return "";
        if (Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\GrevstationInstallHelper") is { } existing)
        {
            existing.Dispose();
            return "";
        }

        InstallStatus.Text = "One last step: approve the Windows administrator prompt once, so Grev Store can install apps silently from now on.";
        try
        {
            using var process = Process.Start(new ProcessStartInfo(helper, "--register")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (process is null) return "";
            await process.WaitForExitAsync();
            return process.ExitCode == 0
                ? "\nGrev Store installs are set up to run silently."
                : "\nGrev Store's silent installs weren't set up; it will ask once when first needed.";
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "\nGrev Store's silent installs weren't set up; it will ask once when first needed.";
        }
    }

    private static string BuildSetupError(int exitCode, string logPath)
    {
        var detail = "";
        try
        {
            detail = File.ReadLines(logPath)
                .Reverse()
                .FirstOrDefault(line => line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                                        line.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                                        line.Contains("mutex", StringComparison.OrdinalIgnoreCase) ||
                                        line.Contains("access is denied", StringComparison.OrdinalIgnoreCase))
                ?.Trim() ?? "";
        }
        catch { }

        if (detail.Length > 220) detail = detail[..220] + "…";
        var message = exitCode switch
        {
            2 => "Setup was cancelled.",
            5 => "Setup completed, but Windows needs to restart.",
            _ => $"The setup engine stopped with code {exitCode}."
        };
        if (!string.IsNullOrWhiteSpace(detail)) message += $" {detail}";
        return $"{message}\nLog saved to: {logPath}";
    }

    private async Task ExtractEngineAsync(string destination)
    {
        await using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("GrevstationSetupEngine.exe")
            ?? throw new InvalidOperationException("The embedded setup engine is missing. Download a complete Grevstation installer.");
        await using var file = File.Create(destination);
        await resource.CopyToAsync(file);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_installing && (_page > 0 || FolderPicker.Visibility == Visibility.Visible)) { Back_Click(sender, e); e.Handled = true; }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_installing)
        {
            InstallStatus.Text = "Please let Grevstation finish installing before closing this window.";
            e.Cancel = true;
        }
        base.OnClosing(e);
    }

    private void PollController(object? sender, EventArgs e)
    {
        // Any connected pad drives the installer: Windows does not always put a single controller
        // in slot 0 (after a reconnect, or with another pad already paired).
        ushort buttons = 0;
        try
        {
            for (uint slot = 0; slot < 4; slot++)
            {
                if (XInputGetState(slot, out var state) != 0) continue;
                buttons |= PadInput.Combine(state.Gamepad.Buttons, state.Gamepad.ThumbLX, state.Gamepad.ThumbLY);
            }
        }
        catch (DllNotFoundException) { _controllerTimer.Stop(); return; }
        catch (EntryPointNotFoundException) { _controllerTimer.Stop(); return; }

        foreach (var action in _pad.Update(buttons, _clock.Elapsed)) HandlePad(action);
    }

    private void HandlePad(PadAction action)
    {
        // Setup is often opened from a browser download and starts behind it. XInput still reaches
        // us, but Windows only gives keyboard focus to the active window, so bring ourselves forward
        // and work from logical focus, which this window keeps whether or not it is active.
        if (!IsActive) Activate();
        var focused = FocusManager.GetFocusedElement(this) as UIElement;
        if (focused is null || !focused.IsVisible || !focused.IsEnabled)
        {
            if (FolderPicker.Visibility == Visibility.Visible) ShowFolderFocus(); else FocusPageStart();
            if (action is not (PadAction.Accept or PadAction.Back or PadAction.Start)) return;
            focused = FocusManager.GetFocusedElement(this) as UIElement;
        }
        else if (!focused.IsKeyboardFocused) Keyboard.Focus(focused);

        switch (action)
        {
            case PadAction.Up: Move(focused, FocusNavigationDirection.Up, FocusNavigationDirection.Previous); break;
            case PadAction.Down: Move(focused, FocusNavigationDirection.Down, FocusNavigationDirection.Next); break;
            case PadAction.Left: Move(focused, FocusNavigationDirection.Left, FocusNavigationDirection.Previous); break;
            case PadAction.Right: Move(focused, FocusNavigationDirection.Right, FocusNavigationDirection.Next); break;
            case PadAction.Accept: Press(focused); break;
            case PadAction.Back:
                if (!_installing && (_page > 0 || FolderPicker.Visibility == Visibility.Visible)) Back_Click(this, new RoutedEventArgs());
                break;
            case PadAction.Start:
                // Start is the controller shortcut for the main action: Continue / Install / Launch,
                // or "Use this folder" inside the folder browser.
                if (FolderPicker.Visibility == Visibility.Visible) { if (FolderUseButton.IsEnabled) FolderUse_Click(this, new RoutedEventArgs()); }
                else if (!_installing && NavigationBar.Visibility == Visibility.Visible && NextButton.IsEnabled) Next_Click(this, new RoutedEventArgs());
                break;
        }
    }

    private void ShowFolderFocus()
    {
        if (FolderList.Children.Count > 0) ((UIElement)FolderList.Children[0]).Focus();
        else if (FolderUseButton.IsEnabled) FolderUseButton.Focus();
        else FolderCancelButton.Focus();
    }

    /// <summary>
    /// Moves to the nearest control in the pressed direction, like a console menu. Where nothing lies
    /// that way (the end of a row, or a jump from the page to the Continue button) it falls back to
    /// the next or previous control in order, so focus can never get stuck.
    /// </summary>
    private void Move(UIElement? from, FocusNavigationDirection direction, FocusNavigationDirection fallback)
    {
        if (from is null) return;
        if (from.MoveFocus(new TraversalRequest(direction)) && !ReferenceEquals(FocusManager.GetFocusedElement(this), from)) return;
        from.MoveFocus(new TraversalRequest(fallback));
    }

    private static void Press(UIElement? element)
    {
        if (element is ToggleButton toggle) toggle.IsChecked = toggle is RadioButton ? true : toggle.IsChecked != true;
        else if (element is Button button && button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState(uint userIndex, out XInputState state);
    [StructLayout(LayoutKind.Sequential)] private struct XInputState { public uint PacketNumber; public XInputGamepad Gamepad; }
    [StructLayout(LayoutKind.Sequential)] private struct XInputGamepad { public ushort Buttons; public byte LeftTrigger, RightTrigger; public short ThumbLX, ThumbLY, ThumbRX, ThumbRY; }
}
