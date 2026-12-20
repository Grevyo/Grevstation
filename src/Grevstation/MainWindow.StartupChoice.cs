using System.IO;
using System.Windows;
using System.Windows.Threading;
using Grevstation.Machine;
using Grevstation.Navigation;
using Grevstation.Presentation;

namespace Grevstation;

/// <summary>
/// Asks once, on the first start of an installed Grevstation, whether it should open when Windows
/// starts. The answer is remembered (Data\start-with-windows-asked) and can be changed any time in
/// Settings → Power. First-run machine setup already offers the same choice, so finishing it
/// counts as asked; a PC that already starts Grevstation with Windows isn't asked either.
/// </summary>
public partial class MainWindow
{
    private bool _startupChoiceChecked;

    private bool IsStartupChoicePromptOpen => StartupChoicePromptOverlay.Visibility == Visibility.Visible;

    private string StartupChoiceMarker => Path.Combine(_paths.Data, "start-with-windows-asked");

    private void MarkStartupChoiceAsked()
    {
        try
        {
            Directory.CreateDirectory(_paths.Data);
            File.WriteAllText(StartupChoiceMarker, "Grevstation asked whether to start with Windows.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Called when the startup intro ends (or is skipped).</summary>
    private void MaybeAskStartWithWindows()
    {
        if (_startupChoiceChecked) return;
        _startupChoiceChecked = true;
        var startup = new WindowsStartupService();
        if (!startup.IsAvailable || File.Exists(StartupChoiceMarker)) return;
        // First-run machine setup has its own start-with-Windows choice.
        if (_navigation.Current == Route.FirstRunSetup) return;
        try
        {
            if (startup.IsEnabled())
            {
                MarkStartupChoiceAsked();
                return;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return;
        }

        if (IsUpdatePromptOpen || IsPlayInvitePromptOpen || IsStoreModalOpen || IsPowerMenuOpen || _overlayWindow.IsOpen) return;
        ShellInteractionHost.IsEnabled = false;
        StartupChoicePromptOverlay.Visibility = Visibility.Visible;
        PlayUiSound(ShellSound.Notification);
        Dispatcher.BeginInvoke(new Action(() => StartupChoiceYesButton.Focus()), DispatcherPriority.Input);
    }

    private void AnswerStartupChoice(bool startWithWindows)
    {
        if (!IsStartupChoicePromptOpen) return;
        StartupChoicePromptOverlay.Visibility = Visibility.Collapsed;
        ShellInteractionHost.IsEnabled = true;
        MarkStartupChoiceAsked();
        try
        {
            var startup = new WindowsStartupService();
            if (startup.IsAvailable) startup.SetEnabled(startWithWindows);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            // Settings → Power can try again and shows the reason.
        }
        RestoreFocusAfterUpdatePrompt();
    }

    private void StartupChoiceYes_Click(object sender, RoutedEventArgs e) => AnswerStartupChoice(true);

    private void StartupChoiceNo_Click(object sender, RoutedEventArgs e) => AnswerStartupChoice(false);
}
