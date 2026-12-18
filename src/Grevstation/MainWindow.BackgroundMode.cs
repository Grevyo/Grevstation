using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Grevstation.Online;
using Grevstation.Presentation;
using Forms = System.Windows.Forms;

namespace Grevstation;

/// <summary>
/// "Run in Background": the shell window goes away but the process keeps going, so everything
/// online carries on - presence heartbeats (friends see you online), linked-account upkeep, play
/// invite checks, and playtime for anything already running. A notification-area icon brings it
/// back, as does the Return Home controller shortcut or starting Grevstation again.
/// </summary>
public partial class MainWindow
{
    private Forms.NotifyIcon? _trayIcon;
    private bool _backgroundMode;
    private string? _backgroundNotifiedInviteId;

    /// <summary>True while the shell is tucked away in the notification area.</summary>
    internal bool IsInBackgroundMode => _backgroundMode;

    private void InitializeBackgroundMode()
    {
        // Every way back (tray icon, Return Home shortcut, a second launch, a finished game)
        // ends with the window becoming visible, so that is the one place background mode ends.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _backgroundMode) LeaveBackgroundState();
        };
        Closed += (_, _) =>
        {
            if (_trayIcon is null) return;
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        };
    }

    private void EnterBackgroundMode()
    {
        if (_storeInstallBusy)
        {
            ShowPowerMenuStatus("Grevstation can run in the background once the Store operation finishes.");
            return;
        }

        ClosePowerMenu(returnFocusToHeader: false);
        CancelShortcutRecording(showMessage: false);
        _overlayWindow.Dismiss();
        _backgroundMode = true;
        _backgroundNotifiedInviteId = null;
        PlayUiSound(ShellSound.MenuClose);

        var tray = EnsureTrayIcon();
        tray.Visible = true;
        Hide();
        Mouse.OverrideCursor = null;
        tray.ShowBalloonTip(
            5000,
            "Grevstation is running in the background",
            BackgroundModeDescription(),
            Forms.ToolTipIcon.Info);
        _ = CheckPlayInvitesAsync();
    }

    private string BackgroundModeDescription() =>
        _session.HasSignedInUsers
            ? "You stay online for friends and game invites. Click here, or hold LB + RB + View, to come back."
            : "Click here, or hold LB + RB + View, to come back.";

    /// <summary>Brings the shell back where it was left.</summary>
    private void ReturnFromBackground()
    {
        if (!_backgroundMode && IsVisible) return;
        RestoreWindowWithoutChangingRoute();
    }

    private void LeaveBackgroundState()
    {
        _backgroundMode = false;
        if (_trayIcon is not null) _trayIcon.Visible = false;
        // An invite that arrived while away is offered on screen as soon as it is possible.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => _ = CheckPlayInvitesAsync()));
    }

    /// <summary>Called by the invite check while in the background: a tray notification instead of the prompt.</summary>
    private void NotifyPlayInviteInBackground(GrevDadPlayInvite invite)
    {
        if (!_backgroundMode || _trayIcon is null || invite.Id == _backgroundNotifiedInviteId) return;
        _backgroundNotifiedInviteId = invite.Id;
        PlayUiSound(ShellSound.Notification);
        _trayIcon.ShowBalloonTip(
            15000,
            $"{invite.FriendName} wants to play",
            $"{invite.GameTitle} - click here to open Grevstation and answer.",
            Forms.ToolTipIcon.Info);
    }

    private Forms.NotifyIcon EnsureTrayIcon()
    {
        if (_trayIcon is not null) return _trayIcon;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Grevstation", null, (_, _) => ReturnFromBackground());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Close Grevstation", null, (_, _) => Application.Current.Shutdown());

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = "Grevstation - running in the background",
            ContextMenuStrip = menu,
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) ReturnFromBackground();
        };
        _trayIcon.BalloonTipClicked += (_, _) => ReturnFromBackground();
        return _trayIcon;
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            if (Environment.ProcessPath is { } path &&
                System.Drawing.Icon.ExtractAssociatedIcon(path) is { } icon)
            {
                return icon;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Fall back to the stock icon; the tray entry still works.
        }

        return System.Drawing.SystemIcons.Application;
    }
}
