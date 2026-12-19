using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Grevstation.Online;
using Grevstation.Presentation;
using Grevstation.Profiles;

namespace Grevstation.Views;

public partial class FriendsView : UserControl
{
    private string? _friendCode;
    private IReadOnlySet<string> _bestFriends = new HashSet<string>();
    private readonly Dictionary<string, Button> _friendButtons = new();
    public event EventHandler? BackRequested;
    public event EventHandler? RefreshRequested;
    public event Action<string>? AddFriendCodeRequested;
    public event Action<string>? AcceptRequestRequested;
    public event Action<string>? DeclineRequestRequested;
    public event Action<string>? CancelRequestRequested;
    public event Action<GrevDadFriend>? FriendSelected;

    public FriendsView()
    {
        InitializeComponent();
        FriendCodeKeyboard.Completed += code => AddFriendCodeRequested?.Invoke(code);
    }

    public void SetFriends(string accountName, string? friendCode, IReadOnlyList<GrevDadFriend> friends,
        GrevDadFriendRequestsSnapshot requests, bool offline, GrevDadFriend? self = null, IReadOnlySet<string>? bestFriends = null)
    {
        _bestFriends = bestFriends ?? new HashSet<string>();
        _friendCode = friendCode;
        FriendCodeText.Text = string.IsNullOrWhiteSpace(friendCode) ? "Generating…" : friendCode;
        ContextText.Text = offline ? $"{accountName} • Grev.dad offline • showing cached friends" : $"{accountName} • Grev.dad connected";
        FriendsPanel.Children.Clear();
        _friendButtons.Clear();
        // Best friends first, then whoever is online.
        foreach (var friend in friends.OrderByDescending(item => _bestFriends.Contains(item.UserId)).ThenByDescending(item => item.Presence.Availability != "offline").ThenByDescending(item => item.Presence.UpdatedAtUtc).ThenBy(item => item.DisplayName))
        {
            var button = CreateFriendCard(friend);
            _friendButtons[friend.UserId] = button;
            FriendsPanel.Children.Add(button);
        }
        // Your own preview card always sits last, regardless of sort order, so it reads as "and
        // here's you" rather than competing with real friends for a spot based on name/presence.
        if (self is not null) FriendsPanel.Children.Add(CreateFriendCard(self, isSelf: true));
        EmptyText.Visibility = friends.Count == 0 && self is null ? Visibility.Visible : Visibility.Collapsed;
        RequestsPanel.Children.Clear();
        foreach (var request in requests.Incoming) RequestsPanel.Children.Add(CreateRequestCard(request, true));
        foreach (var request in requests.Outgoing) RequestsPanel.Children.Add(CreateRequestCard(request, false));
        NoRequestsText.Visibility = requests.Incoming.Count + requests.Outgoing.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = string.Empty;
    }

    public Button CreateFriendCard(GrevDadFriend friend, bool isSelf = false) =>
        CreateFriendCard(friend, this, selected => FriendSelected?.Invoke(selected), isSelf, !isSelf && _bestFriends.Contains(friend.UserId));

    /// <summary>The profile tile used in friends lists: the same shape as app and game tiles, on
    /// the player's tile art and animation (see ProfileTileView).</summary>
    public static Button CreateFriendCard(GrevDadFriend friend, FrameworkElement resources, Action<GrevDadFriend> selected, bool isSelf = false, bool isBestFriend = false) =>
        ProfileTileView.Create(friend, resources, selected, isSelf, isBestFriend);

    private Border CreateRequestCard(GrevDadFriendRequest request, bool incoming)
    {
        var actions=new WrapPanel();
        if(incoming){actions.Children.Add(ActionButton("Accept",()=>AcceptRequestRequested?.Invoke(request.Id)));actions.Children.Add(ActionButton("Decline",()=>DeclineRequestRequested?.Invoke(request.Id)));}
        else actions.Children.Add(ActionButton("Cancel",()=>CancelRequestRequested?.Invoke(request.Id)));
        return new Border { Width=285,Margin=new Thickness(8),Padding=new Thickness(15),Background=(Brush)FindResource("SurfaceBrush"),Child=new StackPanel { Children={
            new TextBlock { Text=request.User.DisplayName,FontSize=18,FontWeight=FontWeights.SemiBold },new TextBlock { Text=incoming?"Wants to be friends":"Request sent",Foreground=(Brush)FindResource("MutedBrush"),Margin=new Thickness(0,3,0,8) },actions } } };
    }

    private static Button ActionButton(string label, Action action){var button=new Button{Content=label,Width=105,Height=42,Margin=new Thickness(2)};button.Click+=(_,_)=>action();return button;}
    public void ShowStatus(string message)=>StatusText.Text=message;
    public void SetUnreadMessages(IReadOnlyList<GrevDadConversation> conversations)
    {
        var total = conversations.Sum(item => item.Unread);
        if (total > 0) StatusText.Text = $"{total} unread messages — open a friend's profile to read and reply.";
        foreach (var conversation in conversations)
        {
            if (_friendButtons.TryGetValue(conversation.UserId, out var button)) ProfileTileView.SetUnread(button, conversation.Unread);
        }
    }
    private void OpenFriendCodeKeyboard_Click(object sender,RoutedEventArgs e)=>FriendCodeKeyboard.Open("Enter Friend Code","GREV-",14);
    private void CopyCode_Click(object sender,RoutedEventArgs e){if(string.IsNullOrWhiteSpace(_friendCode)){ShowStatus("Your friend code is not available yet. Refresh after Grev.dad reconnects.");return;}try{Clipboard.SetText(_friendCode);ShowStatus("Friend code copied.");}catch(System.Runtime.InteropServices.ExternalException){ShowStatus("The clipboard is busy. Try again.");}}
    private void Refresh_Click(object sender,RoutedEventArgs e)=>RefreshRequested?.Invoke(this,EventArgs.Empty);
    private void Back_Click(object sender,RoutedEventArgs e)=>BackRequested?.Invoke(this,EventArgs.Empty);
}
