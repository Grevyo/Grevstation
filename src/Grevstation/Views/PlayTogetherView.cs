using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Grevstation.Online;

namespace Grevstation.Views;

/// <summary>Play together: choose a friend, then one clear line about what is happening.</summary>
public sealed class PlayTogetherView : UserControl
{
    private readonly TextBlock _title = new() { FontSize = 36, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { FontSize = 19, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 22) };
    private readonly StackPanel _choices = new();

    public event Action<GrevDadFriend>? FriendChosen;
    public event EventHandler? BackRequested;

    public PlayTogetherView()
    {
        var layout = new StackPanel { Margin = new Thickness(72, 38, 72, 38), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        layout.Children.Add(_title);
        layout.Children.Add(_status);
        layout.Children.Add(_choices);
        Content = new ScrollViewer { Content = layout, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    }

    public void ShowFriends(string gameTitle, IReadOnlyList<GrevDadFriend> friends, string? note = null)
    {
        _title.Text = $"Play {gameTitle} together";
        _status.Text = note ?? (friends.Count == 0
            ? "Add a friend with their friend code in Friends first, then invite them here."
            : "Choose a friend. They need their own copy of this game.");
        _choices.Children.Clear();
        foreach (var friend in friends.OrderBy(friend => friend.Presence.Availability == "offline").ThenBy(friend => friend.DisplayName))
            AddButton($"{friend.DisplayName}  •  {Describe(friend.Presence)}", () => FriendChosen?.Invoke(friend));
        // B goes back; a button is only needed when there is nothing else to land on. It can't say
        // "Back": Grevstation's button style hides those.
        if (friends.Count == 0) AddButton("Done", () => BackRequested?.Invoke(this, EventArgs.Empty));
        FocusFirst();
    }

    /// <summary>A step in progress, or how it ended. The one button leaves the screen.</summary>
    public void ShowStep(string title, string status, string button)
    {
        _title.Text = title;
        _status.Text = status;
        _choices.Children.Clear();
        AddButton(button, () => BackRequested?.Invoke(this, EventArgs.Empty));
        FocusFirst();
    }

    /// <summary>Changes the line of text only, so focus stays where it is.</summary>
    public void ShowStatus(string status) => _status.Text = status;

    private void AddButton(string text, Action action)
    {
        var button = new Button { Content = text, MinWidth = 420, MinHeight = 58, Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) => action();
        _choices.Children.Add(button);
    }

    private void FocusFirst() => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
    {
        if (IsVisible && IsEnabled && _choices.Children.Count > 0) (_choices.Children[0] as Button)?.Focus();
    }));

    private static string Describe(GrevDadPresence presence) => presence.Availability switch
    {
        "offline" => "Offline",
        "busy" => "Busy",
        "away" => "Away",
        _ => presence.ActivityType == "playing" && presence.ActivityText.Length > 0 ? $"Playing {presence.ActivityText}" : "Online"
    };
}
