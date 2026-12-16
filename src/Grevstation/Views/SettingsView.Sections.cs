using System.Windows;
using System.Windows.Controls;

namespace Grevstation.Views;

public enum SettingsPage
{
    Account,
    ControllerShortcuts,
    Audio,
    Display,
    Connections,
    SystemInformation,
    GameScanning,
    ThemeAndMotion,
    Power,
    Updates,
    SystemFiles
}

public partial class SettingsView
{
    /// <summary>
    /// Single source of truth for which settings page a "settings-" dashboard tile opens. This
    /// lives here rather than inside a view switch so a tile can be added to the catalogue and
    /// verified as reachable without constructing WPF. Every catalogue id prefixed "settings-"
    /// must resolve; the regression test enforces that.
    /// </summary>
    public static SettingsPage? ResolveSettingsPage(string tileId) => tileId switch
    {
        "settings-account" => SettingsPage.Account,
        "settings-controller" => SettingsPage.ControllerShortcuts,
        "settings-audio" => SettingsPage.Audio,
        "settings-display" => SettingsPage.Display,
        "settings-connections" => SettingsPage.Connections,
        "settings-system" => SettingsPage.SystemInformation,
        "settings-game-scan" => SettingsPage.GameScanning,
        "settings-theme" => SettingsPage.ThemeAndMotion,
        "settings-power" => SettingsPage.Power,
        "settings-updates" => SettingsPage.Updates,
        "settings-system-files" => SettingsPage.SystemFiles,
        _ => null
    };

    private void AccountSectionButton_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsSection(AccountSection, AccountSectionContent, "Account");

    private void ControllerShortcutsSectionButton_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsSection(
            ControllerShortcutsSection,
            ControllerShortcutsSectionContent,
            "Controller System Shortcuts");

    private void AudioSectionButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsSection(AudioSection, AudioSectionContent, "Audio");
        RefreshAudio();
    }

    private void DisplaySectionButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsSection(DisplaySection, DisplaySectionContent, "Display");
        RefreshDisplay();
    }

    private async void ConnectionsSectionButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsSection(ConnectionsSection, ConnectionsSectionContent, "Connections");
        await RefreshConnectionsAsync();
    }

    private void SystemStatusSectionButton_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsSection(SystemStatusSection, SystemStatusSectionContent, "System Information");

    private void GameScanSectionButton_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsSection(GameScanSection, GameScanSectionContent, "Game Scanning");

    private void ScanDirectory_Click(object sender, RoutedEventArgs e) =>
        ScanDirectoryRequested?.Invoke(this, EventArgs.Empty);

    public void ShowGameScanStatus(string message) => GameScanStatusText.Text = message;

    public event EventHandler? GameAutoAddToggled;

    public void SetGameAutoAdd(bool enabled) =>
        GameAutoAddButton.Content = $"Add new games from Games folders automatically: {(enabled ? "On" : "Off")}";

    private void GameAutoAdd_Click(object sender, RoutedEventArgs e) => GameAutoAddToggled?.Invoke(this, EventArgs.Empty);

    private void ThemeMotionSectionButton_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsSection(ThemeMotionSection, ThemeMotionSectionContent, "Theme & Motion");

    private void PowerSectionButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsSection(PowerSection, PowerSectionContent, "Power");
        RefreshStartWithWindows();
    }

    private void UpdatesSectionButton_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsSection(UpdatesSection, UpdatesSectionContent, "Updates");

    private void SystemFilesSectionButton_Click(object sender, RoutedEventArgs e) => OpenSystemFilesSection();

    public void OpenAudioSection()
    {
        OpenSettingsSection(AudioSection, AudioSectionContent, "Audio");
        RefreshAudio();
    }

    public async void OpenConnectionsSection()
    {
        OpenSettingsSection(ConnectionsSection, ConnectionsSectionContent, "Connections");
        await RefreshConnectionsAsync();
    }

    public void OpenSettingsPage(SettingsPage page)
    {
        switch (page)
        {
            case SettingsPage.Account:
                OpenSettingsSection(AccountSection, AccountSectionContent, "Account");
                break;
            case SettingsPage.ControllerShortcuts:
                OpenSettingsSection(ControllerShortcutsSection, ControllerShortcutsSectionContent, "Controller System Shortcuts");
                break;
            case SettingsPage.Audio:
                OpenAudioSection();
                break;
            case SettingsPage.Display:
                OpenSettingsSection(DisplaySection, DisplaySectionContent, "Display");
                RefreshDisplay();
                break;
            case SettingsPage.Connections:
                OpenConnectionsSection();
                break;
            case SettingsPage.SystemInformation:
                OpenSettingsSection(SystemStatusSection, SystemStatusSectionContent, "System Information");
                break;
            case SettingsPage.GameScanning:
                OpenSettingsSection(GameScanSection, GameScanSectionContent, "Game Scanning");
                break;
            case SettingsPage.ThemeAndMotion:
                OpenSettingsSection(ThemeMotionSection, ThemeMotionSectionContent, "Theme & Motion");
                break;
            case SettingsPage.Power:
                OpenSettingsSection(PowerSection, PowerSectionContent, "Power");
                RefreshStartWithWindows();
                break;
            case SettingsPage.SystemFiles:
                OpenSystemFilesSection();
                break;
            case SettingsPage.Updates:
                OpenSettingsSection(UpdatesSection, UpdatesSectionContent, "Updates");
                break;
        }
    }

    public void ShowSettingsHub()
    {
        SettingsHub.Visibility=Visibility.Visible;
        SettingsDetailHeader.Visibility=Visibility.Collapsed;
        foreach(var section in SettingsSections()) section.Visibility=Visibility.Collapsed;
        ShowSettingsPreview(AccountSectionButton);
        AnimateSettingsSurface(SettingsHub);
        Dispatcher.BeginInvoke(new Action(()=>AccountSectionButton.Focus()));
    }

    public bool TryReturnToSettingsHub()
    {
        if(DisplayNameKeyboardOverlay.IsOpen){DisplayNameKeyboardOverlay.Cancel();return true;}
        if(WifiPasswordKeyboard.IsOpen){WifiPasswordKeyboard.Cancel();return true;}
        if(SettingsHub.Visibility==Visibility.Visible)return false;
        ShowSettingsHub();
        return true;
    }

    private void OpenSettingsSection(StackPanel selected, UIElement content, string title)
    {
        SettingsHub.Visibility=Visibility.Collapsed;
        SettingsDetailHeader.Visibility=Visibility.Visible;
        SettingsDetailTitle.Text=title;
        foreach(var section in SettingsSections()) section.Visibility=section==selected?Visibility.Visible:Visibility.Collapsed;
        content.Visibility=Visibility.Visible;
        AnimateSettingsSurface(selected);
        Dispatcher.BeginInvoke(new Action(()=>FindButtons(content).FirstOrDefault()?.Focus()));
    }

    private IEnumerable<StackPanel> SettingsSections() =>
        [AccountSection,ControllerShortcutsSection,AudioSection,DisplaySection,ConnectionsSection,SystemStatusSection,GameScanSection,ThemeMotionSection,PowerSection,UpdatesSection,SystemFilesSection];

    private static IEnumerable<Button> FindButtons(DependencyObject root)
    {
        for(var index=0;index<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);index++)
        {
            var child=System.Windows.Media.VisualTreeHelper.GetChild(root,index);
            if(child is Button button && button.IsVisible && button.IsEnabled)yield return button;
            foreach(var nested in FindButtons(child))yield return nested;
        }
    }

    private void BackToSettings_Click(object sender,RoutedEventArgs e)=>ShowSettingsHub();
}
