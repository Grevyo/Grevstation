namespace Grevstation;

public partial class MainWindow
{
    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);

        // WPF can raise Initialized while InitializeComponent is still unwinding, before the
        // MainWindow constructor has assigned services such as _runtimeSessions. Defer all
        // shell-owned integration wiring until Loaded, when constructor-owned services are ready and
        // the native window is being shown. Every integration has its own one-time guard.
        Loaded += (_, _) => InitializeBackboneIntegrations();
    }

    private void InitializeBackboneIntegrations()
    {
        // Diagnostics are local-only and non-blocking. Capture a machine-health baseline at startup
        // before the later whole-appliance test needs to correlate failures with on-disk state.
        InitializeMachineHealthIntegration();

        // Completed-session history is always local-first and exists whether Grev.dad is linked or not.
        InitializeSessionHistoryIntegration();

        // Profile presentation and the per-profile game library are local-only. Neither changes the
        // permanent GrevID identity or depends on Grev.dad being connected.
        InitializeProfilePresentationIntegration();
        InitializeGameLibraryIntegration();

        // Online identity is a shell foundation, not a page-owned feature. Initialize it only after
        // MainWindow construction has completed so these consumers cannot observe half-built services.
        // _sessionHistory is non-null here: InitializeSessionHistoryIntegration() just set it above.
        _grevDad.Initialize(_sessionHistory!);

        // The permanent shell owns activity-header machine status and overlay controller ownership.
        // Both are additive integrations and are guarded so repeated Loaded notifications are safe.
        InitializeActivityHeader();
        InitializeOverlayControllerOwnership();
    }
}
