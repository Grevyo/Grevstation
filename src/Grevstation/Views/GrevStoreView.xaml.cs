using System.Windows;
using System.Windows.Controls;
using Grevstation.Presentation;
using Grevstation.Sessions;
using Grevstation.Store;

namespace Grevstation.Views;

public partial class GrevStoreView : UserControl
{
    private IReadOnlyList<GrevStorePackageDefinition> _packages = Array.Empty<GrevStorePackageDefinition>();
    private string _filter = "All";
    private SessionUser? _primaryUser;

    public event Action<GrevStorePackageDefinition>? PackageRequested;

    public GrevStoreView()
    {
        InitializeComponent();
    }

    public void SetStore(IReadOnlyList<GrevStorePackageDefinition> packages, SessionUser? primaryUser)
    {
        _packages = packages;
        _primaryUser = primaryUser;
        _filter = "All";
        ContextText.Text = primaryUser?.GrevId is { Length: > 0 } grevId
            ? $"Primary User: {primaryUser.DisplayName} • {grevId}. Profile Apps install only for this GrevID."
            : "A persistent local Primary User is required for Profile App installation.";
        Render();
    }

    public void ShowStatus(string message) => StatusText.Text = message;

    private void Render()
    {
        PackagesPanel.Children.Clear();
        var visible = _packages.Where(MatchesFilter).ToArray();
        EmptyText.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var package in visible)
        {
            var button = new Button
            {
                Style = (Style)FindResource("SharpTileButtonStyle"),
                Width = DefaultThemeMetrics.AppTileWidth,
                Height = DefaultThemeMetrics.AppTileHeight,
                Margin = new Thickness(8),
                Padding = new Thickness(0),
                Tag = package,
                IsEnabled = !package.IsProfileInstall || !string.IsNullOrWhiteSpace(_primaryUser?.GrevId),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                Content = AppArtworkFactory.CreateTile(
                    package.Presentation.DisplayName,
                    package.Presentation.IconAsset,
                    package.Presentation.TileColor)
            };

            ShellTileMotion.Attach(button);
            button.Click += Package_Click;
            PackagesPanel.Children.Add(button);
        }

        StatusText.Text = $"{visible.Length} package{(visible.Length == 1 ? string.Empty : "s")} shown • {_packages.Count} trusted installer package{(_packages.Count == 1 ? string.Empty : "s")} registered in Grev Store.";
    }

    private bool MatchesFilter(GrevStorePackageDefinition package) =>
        _filter == "All" || string.Equals(package.Category.ToString(), _filter, StringComparison.OrdinalIgnoreCase);

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string filter })
        {
            _filter = filter;
            Render();
        }
    }

    private void Package_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: GrevStorePackageDefinition package })
        {
            PackageRequested?.Invoke(package);
        }
    }
}
