using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Grevstation.Presentation;
using Grevstation.Storage;

namespace Grevstation;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\Grevstation.Shell.Instance";
    private const string ActivationEventName = @"Local\Grevstation.Shell.Activate";

    private readonly AppPaths _paths = new();
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activationEvent;
    private CancellationTokenSource? _activationListenerCancellation;
    private bool _ownsInstanceMutex;
    private bool _fatalCrashObserved;
    private string? _shellMarkerPath;

    public App()
    {
        DispatcherUnhandledException += HandleDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += HandleAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += HandleUnobservedTaskException;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: false, InstanceMutexName);
        try
        {
            // After a crash restart the old process may still be dying; wait for it to let go
            // instead of mistaking it for a running Grevstation and quitting.
            var afterCrash = e.Args.Contains(AfterCrashArgument, StringComparer.OrdinalIgnoreCase);
            _ownsInstanceMutex = _singleInstanceMutex.WaitOne(afterCrash ? TimeSpan.FromSeconds(20) : TimeSpan.Zero, exitContext: false);
        }
        catch (AbandonedMutexException)
        {
            _ownsInstanceMutex = true;
        }

        if (!_ownsInstanceMutex)
        {
            SignalExistingInstance();
            Shutdown(0);
            return;
        }

        _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);
        _activationListenerCancellation = new CancellationTokenSource();

        _paths.EnsureMachineLayout();
        WriteLifecycleLog(
            $"Local data schema startup gate beginning. EffectiveRoot={_paths.Root}; GREVSTATION_ROOT={Environment.GetEnvironmentVariable("GREVSTATION_ROOT") ?? "<unset>"}");
        try
        {
            // The schema gate performs asynchronous file I/O. Running it on a worker context avoids
            // deadlocking the WPF dispatcher before MainWindow exists while still preserving the
            // hard startup gate: the shell is not created until the schema validation succeeds.
            Task.Run(() => new LocalDataSchemaService(_paths).EnsureCurrentAsync())
                .GetAwaiter()
                .GetResult();
            WriteLifecycleLog("Local data schema startup gate completed.");
        }
        catch (Exception ex)
        {
            _fatalCrashObserved = true;
            WriteCrashLog("Local data schema startup gate", ex);
            throw;
        }

        WriteLifecycleLog(
            $"Shell starting. {BuildDiagnosticContext()} EffectiveRoot={_paths.Root}; GREVSTATION_ROOT={Environment.GetEnvironmentVariable("GREVSTATION_ROOT") ?? "<unset>"}");
        RecordShellStart();
        MigrateLegacyStartupEntry();
        ApplyStartupTheme();

        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        StartActivationListener();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_fatalCrashObserved)
        {
            ClearShellMarker();
            WriteLifecycleLog($"Shell clean exit. ExitCode={e.ApplicationExitCode}; {BuildDiagnosticContext()}");
        }
        else
        {
            WriteLifecycleLog($"Shell exit after fatal exception. ExitCode={e.ApplicationExitCode}; {BuildDiagnosticContext()}");
        }

        _activationListenerCancellation?.Cancel();
        try
        {
            _activationEvent?.Set();
        }
        catch (ObjectDisposedException)
        {
        }

        _activationEvent?.Dispose();
        _activationListenerCancellation?.Dispose();

        if (_ownsInstanceMutex)
        {
            try
            {
                _singleInstanceMutex?.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
        }

        _singleInstanceMutex?.Dispose();
        TaskScheduler.UnobservedTaskException -= HandleUnobservedTaskException;
        base.OnExit(e);
    }

    /// <summary>
    /// Applies the machine's saved active theme before MainWindow (or anything else) is
    /// constructed, so nothing ever briefly renders with the fallback "Grev Default" colors
    /// baked into App.xaml and then flips to the real theme. A failure here falls back to the
    /// shipped default rather than blocking startup - a broken/corrupt theme file must never
    /// prevent the shell itself from opening.
    /// </summary>
    private void ApplyStartupTheme()
    {
        try
        {
            var themeService = new ThemeService(_paths);
            var state = Task.Run(() => themeService.LoadAsync()).GetAwaiter().GetResult();
            ThemeApplier.Apply(themeService.ResolveActive(state));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            WriteLifecycleLog($"Could not apply the saved theme; using Grev Default. {ex.Message}");
            ThemeApplier.Apply(ThemeCatalog.Default);
        }
    }

    private void StartActivationListener()
    {
        var activationEvent = _activationEvent;
        var cancellation = _activationListenerCancellation;
        if (activationEvent is null || cancellation is null)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            while (!cancellation.IsCancellationRequested)
            {
                if (!activationEvent.WaitOne(TimeSpan.FromMilliseconds(500)))
                {
                    continue;
                }

                if (cancellation.IsCancellationRequested)
                {
                    return;
                }

                Dispatcher.BeginInvoke(new Action(ActivateExistingShell));
            }
        });
    }

    private void ActivateExistingShell()
    {
        if (MainWindow is not { } window)
        {
            return;
        }

        if (!window.IsVisible)
        {
            window.Show();
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Maximized;
        }

        window.Activate();
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var activationEvent = EventWaitHandle.OpenExisting(ActivationEventName);
            activationEvent.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // The existing process is still in its earliest startup window. A second Grevstation
            // process still exits rather than creating a second shell/runtime owner.
        }
    }

    private void RecordShellStart()
    {
        _shellMarkerPath = Path.Combine(_paths.RuntimeData, "shell-session.marker");
        if (File.Exists(_shellMarkerPath))
        {
            WriteLifecycleLog("Previous Grevstation shell session did not record a clean exit. Runtime recovery will validate persisted app sessions before use.");
        }

        try
        {
            File.WriteAllText(
                _shellMarkerPath,
                $"pid={Environment.ProcessId}{Environment.NewLine}started={DateTimeOffset.Now:O}{Environment.NewLine}root={_paths.Root}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteLifecycleLog($"Could not write shell session marker: {ex.Message}");
        }
    }

    private void ClearShellMarker()
    {
        if (string.IsNullOrWhiteSpace(_shellMarkerPath))
        {
            return;
        }

        try
        {
            File.Delete(_shellMarkerPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteLifecycleLog($"Could not clear shell session marker: {ex.Message}");
        }
    }

    private const string AfterCrashArgument = "--after-crash";
    private int _crashRestartHandled;

    /// <summary>Starts a fresh Grevstation after a fatal error (release builds), unless it keeps crashing.</summary>
    private void TryRestartAfterCrash()
    {
#if DEBUG
        return;
#else
        if (Interlocked.Exchange(ref _crashRestartHandled, 1) == 1) return;
        try
        {
            var historyPath = Path.Combine(_paths.RuntimeData, "crash-restarts.txt");
            var previous = File.Exists(historyPath)
                ? File.ReadAllLines(historyPath)
                    .Select(line => DateTimeOffset.TryParse(line, out var time) ? time : (DateTimeOffset?)null)
                    .Where(time => time is not null).Select(time => time!.Value)
                : [];
            var (restart, history) = SystemServices.CrashRestartPolicy.Decide(previous, DateTimeOffset.UtcNow);
            Directory.CreateDirectory(_paths.RuntimeData);
            File.WriteAllLines(historyPath, history.Select(time => time.ToString("O")));
            if (!restart)
            {
                WriteLifecycleLog($"Not restarting after this crash: {history.Count} crashes in {SystemServices.CrashRestartPolicy.Window.TotalMinutes:0} minutes.");
                return;
            }

            if (Environment.ProcessPath is not { } executable) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(executable, AfterCrashArgument) { UseShellExecute = false });
            WriteLifecycleLog("Restarting Grevstation after a fatal error.");
        }
        catch (Exception ex)
        {
            WriteLifecycleLog($"Could not restart after a fatal error: {ex.Message}");
        }
#endif
    }

    private void HandleDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _fatalCrashObserved = true;
        WriteCrashLog("WPF Dispatcher", e.Exception);
        TryRestartAfterCrash();
    }

    private void HandleAppDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        _fatalCrashObserved = true;
        if (e.ExceptionObject is Exception exception)
        {
            WriteCrashLog("AppDomain", exception);
        }
        else
        {
            WriteCrashLog("AppDomain", new InvalidOperationException($"Unhandled non-Exception object: {e.ExceptionObject}"));
        }

        if (e.IsTerminating) TryRestartAfterCrash();
    }

    private void HandleUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrashLog("Unobserved Task (non-fatal diagnostic)", e.Exception);
    }

    private void WriteCrashLog(string source, Exception exception)
    {
        var entry =
            $"[{DateTimeOffset.Now:O}] {source}{Environment.NewLine}" +
            $"{BuildDiagnosticContext()} EffectiveRoot={_paths.Root}{Environment.NewLine}" +
            $"{exception}{Environment.NewLine}{Environment.NewLine}";
        AppendDiagnosticWithFallback("grevstation-crash.log", entry);
    }

    private void WriteLifecycleLog(string message)
    {
        AppendDiagnosticWithFallback(
            "grevstation-shell.log",
            $"[{DateTimeOffset.Now:O}] {message}{Environment.NewLine}");
    }

    private void AppendDiagnosticWithFallback(string fileName, string entry)
    {
        foreach (var directory in GetDiagnosticDirectories())
        {
            try
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, fileName), entry);
                return;
            }
            catch
            {
                // Keep trying progressively more independent diagnostic locations. Logging must
                // never replace the original exception or prevent Grevstation from shutting down.
            }
        }
    }

    /// <summary>Carries a "start with Windows" choice made under the old Grev Home name across.</summary>
    private void MigrateLegacyStartupEntry()
    {
        try
        {
            if (new Grevstation.Machine.WindowsStartupService().MigrateLegacyEntry())
            {
                WriteLifecycleLog("Replaced the legacy GrevHome startup entry with a Grevstation one.");
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidOperationException)
        {
            WriteLifecycleLog($"Legacy startup entry migration skipped: {ex.Message}");
        }
    }

    private IEnumerable<string> GetDiagnosticDirectories()
    {
        yield return _paths.Logs;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            yield return Path.Combine(localAppData, "Grevstation", "Logs");
        }

        yield return Path.Combine(Path.GetTempPath(), "Grevstation", "Logs");
    }

    private static string BuildDiagnosticContext()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";
        return $"Version={version}; PID={Environment.ProcessId}; Thread={Environment.CurrentManagedThreadId}; " +
               $"OS={RuntimeInformation.OSDescription}; Arch={RuntimeInformation.ProcessArchitecture}; CLR={Environment.Version}; CWD={Environment.CurrentDirectory};";
    }
}
