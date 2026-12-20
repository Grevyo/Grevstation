using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Markup;
using System.Xml.Linq;
using Grevstation.Input;
using Grevstation.Dashboard;
using Grevstation.Online;
using Grevstation.Presentation;
using Grevstation.Profiles;
using Grevstation.Sessions;
using Grevstation.Storage;
using Grevstation.Views;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Load only the app's styles, never its real startup/lifecycle handler.
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        XNamespace presentation="http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var source=XDocument.Load("src/Grevstation/App.xaml");
        var resources=new XElement(presentation+"ResourceDictionary",
            new XAttribute(XNamespace.Xmlns+"x","http://schemas.microsoft.com/winfx/2006/xaml"),
            source.Root!.Element(presentation+"Application.Resources")!.Nodes());
        app.Resources=(ResourceDictionary)XamlReader.Parse(resources.ToString());
        var sample = new GrevDadFriend("sample", "sample", new string('W', 80), false, DateTimeOffset.UtcNow,
            new GrevDadPresence("online", "", "none", "", null, null),
            new GrevDadPublicCard(Theme:"ocean", Frame:"glow", Bio:"A public biography", StatusMessage:"Ready to play"));
        var sampleCard = FriendsView.CreateFriendCard(sample, new FriendsView(), _ => { });
        Check(sampleCard.Effect is not null, "Glow must render a visible card effect");
        Check(PublicProfileCardStyle.FrameEffect("clean") is null, "Clean frame must not retain a glow");
        Check(ProfileBannerCatalog.Normalize("ocean") == "ocean", "New profile colours must survive settings normalization");
        var ownProfile = new ProfileView();
        ownProfile.SetPresentation(new ProfilePresentationSettings(CardFrame:ProfileCardFrame.Glow));
        Check(((Border)ownProfile.FindName("ProfileHeaderCard")).Effect is not null, "Own full profile must honour glow frame");
        ownProfile.SetPresentation(new ProfilePresentationSettings(CardFrame:ProfileCardFrame.Clean));
        Check(((Border)ownProfile.FindName("ProfileHeaderCard")).BorderThickness == new Thickness(0), "Own full profile must honour clean frame");
        var profilePreview = new FriendProfileView();
        profilePreview.SetFriend(sample, isSelf:true);
        Check(((Button)profilePreview.FindName("MessageButton")).Visibility == Visibility.Collapsed, "Self preview cannot offer messaging");
        Check(((TextBlock)profilePreview.FindName("BioText")).Text == "A public biography", "Public profile must show the shared biography");
        profilePreview.SetFriend(sample with { PublicCard = sample.PublicCard! with { ShowStatus=false } });
        Check(((TextBlock)profilePreview.FindName("StatusText")).Text.Length == 0, "Hidden status must remain hidden in full profile");
        var login=new LoginView();
        // Opened past the right edge of every monitor: on a real desktop the user's mouse pointer
        // would otherwise rest over the window and its real hover events would overwrite the
        // simulated MouseEnter/MouseMove checks below (CI runners have no pointer, so they never fail).
        var window=new Window {Content=login,Width=1280,Height=720,WindowStyle=WindowStyle.None,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual,
            Left=SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth+100,Top=SystemParameters.VirtualScreenTop};
        window.Show();
        var profiles=Enumerable.Range(1,8).Select(i=>new LocalProfile("GTEST"+i,"Player"+i,"Player "+i,DateTimeOffset.UtcNow,AccountRole.Standard)).ToArray();
        login.Refresh(profiles.Take(4).ToArray(),new SessionContext(),[true,false,false,false]);
        window.UpdateLayout();Pump();
        var scroll=(ScrollViewer)login.FindName("ProfilesScroll");
        var createAccount=(Button)login.FindName("CreateAccountButton");
        var manageProfiles=(Button)login.FindName("ManageProfilesButton");
        Check(createAccount.IsVisible,"Who's Playing must always offer Create Account before a session starts");
        Check(!manageProfiles.IsVisible,"Manage Profiles must stay hidden when no Admin profile exists");
        // Start Fresh removes every account straight from Who's Playing, without choosing one first.
        var startFresh=(Button)login.FindName("StartFreshButton");
        Check(startFresh.IsVisible,"Who's Playing must offer Start Fresh while local accounts exist");
        Check(login.MoveProfileFocus(InputAction.Right,createAccount)&&startFresh.IsKeyboardFocused,"The controller must reach Start Fresh from Create New User");Pump();
        Check(login.MoveProfileFocus(InputAction.Left,startFresh)&&createAccount.IsKeyboardFocused,"The controller must return from Start Fresh to Create New User");Pump();
        login.Refresh([],new SessionContext(),[true,false,false,false]);window.UpdateLayout();Pump();
        Check(!startFresh.IsVisible,"Start Fresh must hide when there are no accounts to remove");
        login.Refresh(profiles.Take(4).ToArray(),new SessionContext(),[true,false,false,false]);window.UpdateLayout();Pump();
        Check(scroll.ScrollableWidth<1,"Four profiles must fit without horizontal scrolling at 720p");
        login.Refresh(profiles,new SessionContext(),[true,false,false,false]);
        window.UpdateLayout();Pump();
        Check(scroll.ScrollableWidth>0,"Additional profiles must scroll horizontally");
        var cards=login.ProfileFocusTargets;
        Check(cards.Count==8,"All offscreen profiles must remain controller reachable");
        cards[0].Focus();Pump();
        for(var i=0;i<7;i++){Check(login.MoveProfileFocus(InputAction.Right,cards[i]),"Right navigation must be handled");Pump();}
        Check(scroll.HorizontalOffset>0,"Controller focus must scroll to the offscreen profile");
        Check(login.MoveProfileFocus(InputAction.Right,cards[7]),"Right edge must remain contained");
        var adminProfiles=profiles.Select((profile,index)=>index==0?profile with {Role=AccountRole.Admin}:profile).ToArray();
        login.Refresh(adminProfiles,new SessionContext(),[true,false,false,false]);
        window.UpdateLayout();Pump();
        Check(manageProfiles.IsVisible,"Who's Playing must expose Manage Profiles when an Admin exists");
        createAccount.Focus();Pump();
        Check(login.MoveProfileFocus(InputAction.Right,createAccount) && manageProfiles.IsKeyboardFocused,
            "Controller Right must move from Create New User to Manage Profiles");
        Check(login.MoveProfileFocus(InputAction.Left,manageProfiles) && createAccount.IsKeyboardFocused,
            "Controller Left must return from Manage Profiles to Create New User");
        login.BeginAdminManagementSignIn();Pump();
        Check(login.ProfileFocusTargets.First(button=>button.Tag is LocalProfile {Role:AccountRole.Admin}).IsKeyboardFocused,
            "Manage Profiles must focus an Admin profile for authorization");
        var keyboard=new ControllerQwertyKeyboard();
        keyboard.Open("Password","secret",256,true);
        var value=(TextBlock)keyboard.FindName("ValueText");
        Check(!value.Text.Contains("secret"),"Password text must be masked");
        keyboard.Cancel();Check(keyboard.Value==string.Empty,"Password keyboard must clear on close");

        var dashboard=new DashboardView();
        window.Content=dashboard;
        window.UpdateLayout();Pump();
        // Home is split into short rows stacked top to bottom: Games, Apps, Content, System,
        // Settings, PC & Library. Your Games and All Games are separate tiles, and Account lives
        // only in the Account row.
        string[] RowTags(string panel)=>((Panel)dashboard.FindName(panel)).Children.OfType<Button>().Select(tile=>(string)tile.Tag).ToArray();
        Check(RowTags("GamesCarouselPanel").SequenceEqual(["your-games","all-games","add-game"]),"Home must have Your Games and All Games as separate tiles in a Games row");
        Check(RowTags("AppsCarouselPanel").Contains("installed-apps") && !RowTags("AppsCarouselPanel").Contains("files") && RowTags("ContentCarouselPanel").Contains("files"),"Apps and Content must be separate rows");
        Check(RowTags("AccountCarouselPanel").Contains("settings-account") && !new[]{"SystemCarouselPanel","SettingsCarouselPanel","PcCarouselPanel"}.Any(panel=>RowTags(panel).Contains("settings-account")),"The Account settings tile must sit only in the Account row");
        Check(RowTags("SystemCarouselPanel").Length<=5 && RowTags("SettingsCarouselPanel").Length<=6 && RowTags("PcCarouselPanel").Contains("settings-updates"),"System must be split into short stacked rows");
        var sectionsHost=(StackPanel)dashboard.FindName("SectionsHost");
        Check(sectionsHost.Orientation==Orientation.Vertical,"Home rows must stack vertically so down moves to the next row");
        var systemRowY=((FrameworkElement)dashboard.FindName("SystemSection")).TranslatePoint(new Point(0,0),sectionsHost).Y;
        var settingsRowY=((FrameworkElement)dashboard.FindName("SettingsSection")).TranslatePoint(new Point(0,0),sectionsHost).Y;
        Check(settingsRowY>systemRowY,"The Settings row must sit below the System row");
        // Console-style movement: Right past a row's end goes on into the next row, Left back again,
        // Down keeps the position in the row below, Up from the first row is left to the header.
        var addGameTile=(Button)dashboard.FindName("AddGameButton");
        addGameTile.Focus();Pump();
        Check(dashboard.TryMoveHomeFocus(FocusNavigationDirection.Right) && Keyboard.FocusedElement==dashboard.FindName("InstalledAppsButton"),"Right at the end of a Home row must carry on into the next row");
        Check(dashboard.TryMoveHomeFocus(FocusNavigationDirection.Left) && Keyboard.FocusedElement==addGameTile,"Left at the start of a row must go back to the end of the row above");
        ((Button)dashboard.FindName("AllGamesButton")).Focus();Pump();
        Check(dashboard.TryMoveHomeFocus(FocusNavigationDirection.Down) && Keyboard.FocusedElement==dashboard.FindName("RunningAppsButton"),"Down must keep the same place in the row below");
        ((Button)dashboard.FindName("MyProfileButton")).Focus();Pump();
        Check(!dashboard.TryMoveHomeFocus(FocusNavigationDirection.Up),"Up from the first row must be left to the header");
        var browserButton=(Button)dashboard.FindName("StoreButton");
        var appsCarousel=FindParent<ScrollViewer>(browserButton);
        var narrowWidth=window.Width;window.Width=900;window.UpdateLayout();Pump();
        Check(appsCarousel is not null && appsCarousel.ScrollableWidth>0,"A Home row wider than the screen must scroll horizontally");
        browserButton.Focus();Pump();
        Check(appsCarousel.HorizontalOffset>0,"Controller focus must carry the dashboard carousel indicator to an offscreen tile");
        Check(appsCarousel.OpacityMask is System.Windows.Media.LinearGradientBrush,"Scrollable dashboard rows must fade at their offscreen edges");
        var inactiveTile=(Button)dashboard.FindName("YourGamesButton");
        Check(inactiveTile.BorderThickness.Left==0,"Dashboard tiles must not show an idle grey outline");
        string? previewBackground=null;
        dashboard.BackgroundPreviewRequested+=path=>previewBackground=path;
        var previewPresentation=new Grevstation.Store.ResolvedAppPresentation("Test","#151923",null,"tile.png","hero.png",false);
        var previewActivity=new DashboardAppActivity("test","Test",10,1,DateTimeOffset.UtcNow,true,true,null,previewPresentation,null);
        dashboard.SetDashboardData(new DashboardDataSnapshot(10,1,1,previewActivity,[previewActivity]));
        var continueTile=(Button)dashboard.FindName("ContinueButton");
        continueTile.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseEnterEvent});Pump();
        Check(previewBackground=="hero.png","Dashboard focus must prefer app hero artwork over tile artwork");
        var friend=new GrevDadFriend("1","friend","Friend",true,DateTimeOffset.UtcNow,new GrevDadPresence("online","Online","game","Playing",null,DateTimeOffset.UtcNow));
        dashboard.SetFriends(true,[friend],false);
        var friendsPanel=(Panel)dashboard.FindName("FriendsPanel");
        Check(friendsPanel.Children.Count==2 && friendsPanel.Children[0] is Button allFriends &&
              allFriends.Content is Border && allFriends.Width==285 && allFriends.Height==145,
            "Dashboard friends must begin with All Friends followed by selectable friend cards");
        window.Width=narrowWidth;window.UpdateLayout();Pump();
        var dashboardPowerTile=(Button)dashboard.FindName("SettingsPowerButton");
        dashboardPowerTile.Focus();Pump();
        Check(dashboardPowerTile.IsKeyboardFocused,"Controller focus must reach the settings shortcuts on Home");
        SettingsPage? requestedPage=null;
        dashboard.SettingsPageRequested+=page=>requestedPage=page;
        dashboardPowerTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(requestedPage==SettingsPage.Power,"A dashboard settings shortcut must open its matching dedicated page");

        var settings=new SettingsView();
        window.Width=1920;
        window.Content=settings;
        window.UpdateLayout();Pump();
        var settingsCarousel=(ScrollViewer)settings.FindName("SettingsHubCarousel");
        var powerTile=(Button)settings.FindName("PowerSectionButton");
        var previewTitle=(TextBlock)settings.FindName("SettingsPreviewTitle");
        var previewItems=(ItemsControl)settings.FindName("SettingsPreviewItems");
        Check(settingsCarousel.ActualWidth>=window.ActualWidth-150,"The settings hub must use the same full-width dashboard geometry");
        Check(settingsCarousel.ScrollableWidth>0,"Every settings area must remain a tile in one horizontal hub row");
        powerTile.Focus();Pump();
        Check(settingsCarousel.HorizontalOffset>0,"Settings tile focus must scroll the hub carousel");
        powerTile.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseMoveEvent});Pump();
        Check(previewTitle.Text.Contains("Power") && previewItems.Items.Count==5,"Controller focus must preview every setting inside the highlighted tile");
        powerTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        Check(((FrameworkElement)settings.FindName("PowerSection")).IsVisible,"A settings tile must open its dedicated settings page");
        Check(settings.TryReturnToSettingsHub(),"Back from a settings page must return to the tile hub first");Pump();

        var themeTile=(Button)settings.FindName("ThemeMotionSectionButton");
        // Returning to the hub queues a focus move to the Account tile; let it land before the
        // theme tile takes focus, so the preview under test is the theme tile's.
        Pump();Pump();
        themeTile.Focus();Pump();
        themeTile.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseMoveEvent});Pump();
        Check(previewTitle.Text.Contains("Theme") && previewItems.Items.Count>=7,$"Theme tile must preview every presentation control group (preview showed \"{previewTitle.Text}\" with {previewItems.Items.Count} items, theme tile tag {themeTile.Tag})");
        var audioTile=(Button)settings.FindName("AudioSectionButton");
        audioTile.Focus();Pump();
        audioTile.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseMoveEvent});Pump();
        Check(previewItems.Items.Cast<object>().Any(item=>item?.ToString()=="Interface sounds"),"Audio tile must preview the interface sound settings");
        Check(FindParent<StackPanel>((Button)settings.FindName("UiSoundsButton"))?.Parent is not null &&
              IsInside((Button)settings.FindName("UiSoundsButton"),(FrameworkElement)settings.FindName("AudioSection")),"Interface sound settings must live on the Audio page");
        themeTile.Focus();Pump();
        themeTile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        Check(((FrameworkElement)settings.FindName("ThemeMotionSection")).IsVisible,"Theme & Motion must have a dedicated controller page");
        ShellMotionSettings? changedMotion=null;
        settings.MotionSettingsChanged+=value=>changedMotion=value;
        ((Button)settings.FindName("ScreenTransitionsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(changedMotion?.ScreenTransitionsEnabled==false,"Screen transitions must be switchable from the controller settings page");
        ((Button)settings.FindName("OverlayTransitionsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(changedMotion?.OverlayTransitionsEnabled==false,"Overlay transitions must be switchable by controller");
        ((Button)settings.FindName("ControllerVibrationButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(changedMotion?.ControllerVibrationEnabled==false,"Controller vibration must be independently switchable");
        ((Button)settings.FindName("AnimationSpeedButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(changedMotion?.AnimationSpeed==ShellAnimationSpeed.Fast,"Animation speed must cycle from Normal to Fast");

        var motionRoot=Path.Combine(Path.GetTempPath(),"GrevstationMotionTest-"+Guid.NewGuid().ToString("N"));
        try
        {
            var motionService=new ShellMotionSettingsService(new AppPaths(motionRoot));
            Check(motionService.Load()==new ShellMotionSettings(),"Motion settings must default to enabled");
            var savedMotion=new ShellMotionSettings(
                ScreenTransitionsEnabled:false,
                StartupIntroEnabled:false,
                OverlayTransitionsEnabled:false,
                ReturnHomeTransitionEnabled:false,
                TileFocusAnimationEnabled:false,
                TileHoverEffectsEnabled:false,
                TileRevealAnimationEnabled:false,
                ModalTransitionsEnabled:false,
                AmbientBackgroundEnabled:false,
                ButtonPressFeedbackEnabled:false,
                UiSoundsEnabled:false,
                StartupSoundEnabled:false,
                ControllerVibrationEnabled:false,
                UiSoundVolumePercent:75,
                AnimationSpeed:ShellAnimationSpeed.Fast,
                VibrationStrength:ShellVibrationStrength.High);
            motionService.SaveAsync(savedMotion).GetAwaiter().GetResult();
            Check(motionService.Load()==savedMotion,"Motion settings must survive an application restart");
        }
        finally
        {
            if(Directory.Exists(motionRoot))Directory.Delete(motionRoot,true);
        }

        // Every interface sound must be a valid, short, audible WAV that never clips, and the volume
        // setting must scale it (a silent sound was what made the old ones easy to miss).
        foreach(var sound in Enum.GetValues<ShellSound>().Where(sound=>sound!=ShellSound.Startup))
        {
            var full=ShellFeedbackPlayer.RenderWave(sound,1);
            var quiet=ShellFeedbackPlayer.RenderWave(sound,.25);
            static int Peak(byte[] wave){var peak=0;for(var i=44;i+1<wave.Length;i+=2)peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(wave,i)));return peak;}
            var seconds=(full.Length-44)/2/44100d;
            Check(System.Text.Encoding.ASCII.GetString(full,0,4)=="RIFF" && System.Text.Encoding.ASCII.GetString(full,8,4)=="WAVE" && BitConverter.ToInt32(full,40)==full.Length-44,$"{sound} sound must be a valid WAV file");
            Check(seconds is >0.03 and <2.5,$"{sound} sound must be short ({seconds:0.00}s)");
            Check(Peak(full) is >12000 and <=16400,$"{sound} sound must be clearly audible without clipping (peak {Peak(full)})");
            Check(Math.Abs(Peak(quiet)-Peak(full)/4)<=2,$"{sound} sound must follow the volume setting");
        }

        // The startup sound is the intro's stereo soundtrack: valid, about five seconds, loud but
        // never clipping, following the volume, and with its impact landing where the animation's does.
        {
            var intro=ShellFeedbackPlayer.RenderWave(ShellSound.Startup,1);
            var quietIntro=ShellFeedbackPlayer.RenderWave(ShellSound.Startup,.5);
            static int StereoPeak(byte[] wave,int from,int to){var peak=0;for(var i=44+from*4;i+1<Math.Min(wave.Length,44+to*4);i+=2)peak=Math.Max(peak,Math.Abs((int)BitConverter.ToInt16(wave,i)));return peak;}
            var frames=(intro.Length-44)/4;
            Check(BitConverter.ToInt16(intro,22)==2 && BitConverter.ToInt32(intro,40)==intro.Length-44,"The intro soundtrack must be a valid stereo WAV");
            Check(Math.Abs(frames/44100d-IntroSoundtrack.LengthSeconds)<0.01,$"The intro soundtrack must last {IntroSoundtrack.LengthSeconds}s");
            var introPeak=StereoPeak(intro,0,frames);
            Check(introPeak is >18000 and <=19700,$"The intro must be loud without clipping (peak {introPeak})");
            Check(Math.Abs(StereoPeak(quietIntro,0,frames)-introPeak/2)<=2,"The intro must follow the volume setting");
            var impact=(int)(IntroSoundtrack.ImpactSeconds*44100);
            Check(StereoPeak(intro,impact,impact+4410)>StereoPeak(intro,impact-22050,impact-4410)*1.5,"The intro's impact must hit at the moment the logo bursts in");
            var suckOut=(int)(IntroSoundtrack.SuckOutSeconds*44100);
            Check(StereoPeak(intro,suckOut+1600,impact)<StereoPeak(intro,impact,impact+4410)*0.3,"The beat before the impact must drop to near silence");
            // The announcer is mixed into the soundtrack itself, exactly on its mark, so it can never drift.
            var tone=new double[13230];for(var i=0;i<tone.Length;i++)tone[i]=Math.Sin(2*Math.PI*1000*i/44100d)*.5;
            var voiced=IntroSoundtrack.RenderWave(1,WaveWriter.Stereo(tone,tone,.6,44100));
            // Mixing can lower the whole track's level; match levels on the first five seconds first.
            var levelMatch=(double)StereoPeak(voiced,0,220500)/StereoPeak(intro,0,220500);
            var firstDifference=-1;
            for(var i=44;i+1<voiced.Length;i+=2)if(Math.Abs(BitConverter.ToInt16(voiced,i)-BitConverter.ToInt16(intro,i)*levelMatch)>2000){firstDifference=(i-44)/4;break;}
            Check(Math.Abs(firstDifference/44100d-IntroSoundtrack.VoiceSeconds)<0.01,$"The announcer must start at {IntroSoundtrack.VoiceSeconds}s (started at {firstDifference/44100d:0.000}s)");
        }

        // Controller-first: scroll bars are thin themed rails with no arrow buttons, and never take focus.
        var scroller=new ScrollViewer{Width=200,Height=100,VerticalScrollBarVisibility=ScrollBarVisibility.Visible,Content=new Border{Height=600}};
        var scrollHost=new Window{Content=scroller,Width=240,Height=140,WindowStyle=WindowStyle.None,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth+100,Top=SystemParameters.VirtualScreenTop};
        scrollHost.Show();
        scrollHost.UpdateLayout();
        var scrollBar=FindVisualChildren<System.Windows.Controls.Primitives.ScrollBar>(scroller).First(bar=>bar.Orientation==Orientation.Vertical);
        Check(scrollBar.ActualWidth<=14 && !scrollBar.Focusable,"Scroll bars must be thin and never take controller focus");
        Check(!FindVisualChildren<System.Windows.Controls.Primitives.RepeatButton>(scrollBar).Any(button=>button.Focusable),"Scroll bars must not have focusable arrow buttons");
        Check(FindVisualChildren<System.Windows.Controls.Primitives.Thumb>(scrollBar).Single().ActualHeight>0,"Scroll bars must still show where the page is");
        scrollHost.Close();

        // Every "settings-" tile in the dashboard catalogue must open a real settings page. A tile
        // that exists in the catalogue but resolves to nothing is a dead button on Home.
        foreach(var definition in DashboardTileCatalog.All.Where(item=>item.Id.StartsWith("settings-",StringComparison.Ordinal)))
            Check(SettingsView.ResolveSettingsPage(definition.Id) is not null,$"Dashboard tile '{definition.Id}' must open a settings page");

        // Tile motion must leave tiles fully visible when the reveal setting is off, so turning
        // animation off can never hide a tile rather than merely not animating it.
        var motionTile=new Button{Width=100,Height=60};
        ShellTileMotion.Configure(new ShellMotionSettings(TileRevealAnimationEnabled:false));
        motionTile.Opacity=0;
        ShellTileMotion.PlayReveal([motionTile]);
        Check(Math.Abs(motionTile.Opacity-1)<0.0001,"Tiles must be fully visible when the reveal animation is disabled");

        ShellTileMotion.Configure(new ShellMotionSettings());
        ShellTileMotion.PlayReveal([motionTile]);
        Check(motionTile.RenderTransform is System.Windows.Media.TransformGroup,"The reveal animation must own a tile transform it can animate");

        // With all tile motion off a tile is returned to rest instead of being left mid-transform.
        ShellTileMotion.Configure(new ShellMotionSettings(TileFocusAnimationEnabled:false,TileHoverEffectsEnabled:false));
        ShellTileMotion.Attach(motionTile);
        ShellTileMotion.Settle(motionTile);
        var restScale=((System.Windows.Media.TransformGroup)motionTile.RenderTransform).Children[0] as System.Windows.Media.ScaleTransform;
        Check(restScale is not null && Math.Abs(restScale.ScaleX-1)<0.0001 && motionTile.Effect is null,"Disabling tile motion must leave tiles at rest with no residual effect");
        ShellTileMotion.Configure(new ShellMotionSettings());

        // A tile that already carries its own effect (a profile card's chosen glow frame) must
        // never have that effect replaced by the shared hover glow.
        var framedTile=new Button{Width=100,Height=60};
        var ownEffect=new System.Windows.Media.Effects.DropShadowEffect{Color=System.Windows.Media.Colors.Red};
        framedTile.Effect=ownEffect;
        ShellTileMotion.Attach(framedTile);
        ShellTileMotion.Press(framedTile);
        Check(ReferenceEquals(framedTile.Effect,ownEffect),"Tile hover motion must never replace a tile's own effect");

        // My Games: Your Games shows only the games the player added; All Games shows every game
        // found on the PC with Your Games first and ticked. The action menu adds and removes, and
        // controller focus follows a game when that moves its tile.
        var library=new InstalledLibraryView();
        window.Content=library;
        library.InitializeGameLibraryUi();
        var player=new SessionUser("GFAVSPlayer123","player","Player",AccountKind.Local,AccountRole.Standard);
        Grevstation.Games.GameLibraryEntry LibraryGame(string id)=>new(id,id,Grevstation.Games.GamePlatform.PlayStation2,Path.Combine(Path.GetTempPath(),id+".iso"),DateTimeOffset.UtcNow);
        var gameA=LibraryGame("game-a");var gameB=LibraryGame("game-b");var gameC=LibraryGame("game-c");
        library.SetGames([gameA,gameB,gameC],player);
        library.SetYourGames(new HashSet<string>(["GAME-C"],StringComparer.OrdinalIgnoreCase));
        window.UpdateLayout();Pump();
        var gamesPanel=(WrapPanel)library.FindName("GamesPanel");
        string[] TileOrder()=>gamesPanel.Children.OfType<Button>().Select(tile=>((Grevstation.Games.GameLibraryEntry)tile.Tag).GameId).ToArray();
        bool HasTick(Button tile)=>((Grid)tile.Content).Children.OfType<TextBlock>().Any(text=>text.Text=="✓");
        Check(library.GamesTab==GamesTab.YourGames && TileOrder().SequenceEqual(["game-c"]),"My Games must open on Your Games, showing only the games the player added");
        library.SetYourGames(new HashSet<string>(StringComparer.OrdinalIgnoreCase));Pump();
        Check(TileOrder().Length==0 && ((TextBlock)library.FindName("NoGamesText")).Text.Contains("All Games"),"An empty Your Games must point the player at All Games");
        library.SetYourGames(new HashSet<string>(["GAME-C"],StringComparer.OrdinalIgnoreCase));
        Check(((Button)library.FindName("AllGamesTabButton")).Visibility!=Visibility.Visible,"Your Games and All Games open from Home, not from tabs on one page");
        library.SelectFilter("AllGames");Pump();
        Check(library.GamesTab==GamesTab.AllGames && TileOrder().SequenceEqual(["game-c","game-a","game-b"]),"All Games must list every game, Your Games first, the rest keeping library order");
        var tiles=gamesPanel.Children.OfType<Button>().ToArray();
        Check(HasTick(tiles[0]) && !HasTick(tiles[1]) && !HasTick(tiles[2]),"Only games in Your Games carry the tick on All Games");

        OpenGameMenu(tiles[1]);
        var yourGamesAction=(Button)library.FindName("AppActionYourGamesButton");
        Check(yourGamesAction.Visibility==Visibility.Visible && yourGamesAction.IsEnabled && (string)yourGamesAction.Content=="＋ Add to Your Games","The game action menu must offer Add to Your Games for a game not in it");
        Grevstation.Games.GameLibraryEntry? toggled=null;
        library.YourGamesToggleRequested+=game=>toggled=game;
        yourGamesAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(toggled==gameA,"Add to Your Games in the action menu must ask to add that game");

        // The app adds it and re-renders while the menu is still open; closing the menu must
        // return focus to the game's new tile rather than to the discarded one.
        library.SetYourGames(new HashSet<string>(["game-c","game-a"],StringComparer.OrdinalIgnoreCase));
        Pump();
        Check(TileOrder().SequenceEqual(["game-a","game-c","game-b"]),"Two Your Games keep library order between themselves");
        library.CloseActionMenu();Pump(); // what MainWindow does on Cancel
        Check(Keyboard.FocusedElement is Button{Tag:Grevstation.Games.GameLibraryEntry focusedAfterMenu} && focusedAfterMenu==gameA && gamesPanel.Children.Contains((Button)Keyboard.FocusedElement),
            "Closing the menu must put focus on the added game's new tile");
        OpenGameMenu(gamesPanel.Children.OfType<Button>().First());
        Check((string)yourGamesAction.Content=="－ Remove from Your Games","The game action menu must offer Remove from Your Games for a game in it");
        library.CloseActionMenu();Pump(); // what MainWindow does on Cancel

        // Without the menu: a focused tile that moves keeps controller focus.
        var tileB=gamesPanel.Children.OfType<Button>().Single(tile=>tile.Tag==gameB);
        tileB.Focus();Pump();
        library.SetYourGames(new HashSet<string>(["game-b"],StringComparer.OrdinalIgnoreCase));Pump();
        Check(TileOrder()[0]=="game-b" && Keyboard.FocusedElement is Button{Tag:Grevstation.Games.GameLibraryEntry focusedMoved} && focusedMoved==gameB,
            "Controller focus must follow a game whose tile moves to the front");

        // A library refresh renders twice back to back, as MainWindow does it: Your Games, then
        // games, with no input processed in between. Focus must still land on the same game.
        library.SetYourGames(new HashSet<string>(["game-a"],StringComparer.OrdinalIgnoreCase));
        library.SetGames([gameA,gameB,gameC],player);
        Pump();
        Check(Keyboard.FocusedElement is Button{Tag:Grevstation.Games.GameLibraryEntry focusedRefreshed} && focusedRefreshed==gameB &&
              gamesPanel.Children.Contains((Button)Keyboard.FocusedElement),
            "Controller focus must survive a combined Your Games and library refresh");
        Check(Grevstation.Profiles.FavouriteGameService.LibraryGameIds([new("grevhome:game-a","A"),new("web:halo","Halo"),new("grevhome:","Empty")]).SetEquals(["game-a"]),
            "Only library favourites (grevhome: keys) seed Your Games");

        // My Games and Installed Apps are separate pages: Home's two tiles must not land on a mix.
        var pageTitle=(TextBlock)library.FindName("PageTitleText");
        library.SelectFilter("AllGames");Pump();
        Check(pageTitle.Text=="All Games" && library.GamesTab==GamesTab.AllGames,"Home's All Games tile must open the All Games page");
        library.SelectFilter("YourGames");Pump();
        Check(pageTitle.Text=="Your Games" && library.GamesTab==GamesTab.YourGames && library.Page==LibraryPage.Games &&
              ((FrameworkElement)library.FindName("GamesSection")).Visibility==Visibility.Visible &&
              ((FrameworkElement)library.FindName("AppsPanel")).Visibility==Visibility.Collapsed &&
              ((FrameworkElement)library.FindName("AppFiltersPanel")).Visibility==Visibility.Collapsed,"My Games must show only games and the game filters");
        library.SelectFilter("Emulators");Pump();
        Check(pageTitle.Text=="Installed Apps" && library.Page==LibraryPage.Apps &&
              ((FrameworkElement)library.FindName("GamesSection")).Visibility==Visibility.Collapsed &&
              ((FrameworkElement)library.FindName("GameFiltersPanel")).Visibility==Visibility.Collapsed &&
              gamesPanel.Children.Count==0,"Installed Apps must show only apps");
        Check(((Button)library.FindName("EmulatorsFilterButton")).ReadLocalValue(Control.BorderBrushProperty)!=DependencyProperty.UnsetValue &&
              ((Button)library.FindName("AllFilterButton")).ReadLocalValue(Control.BorderBrushProperty)==DependencyProperty.UnsetValue,
            "Home's filter name must select the matching app filter and mark it");
        Check(library.FindName("GamesFilterButton") is null,"Installed Apps must not offer a Games filter any more");

        // Game filters: name search, platform, favourites/ready, sort and clear.
        library.SelectFilter("Games");
        Grevstation.Games.GameLibraryEntry Game(string id,string name,Grevstation.Games.GamePlatform platform,int day)=>
            new(id,name,platform,Path.Combine(Path.GetTempPath(),id+".iso"),new DateTimeOffset(2026,1,day,0,0,0,TimeSpan.Zero));
        var zelda=Game("z","Zelda",Grevstation.Games.GamePlatform.Nintendo64,1);
        var mario=Game("m","Mario Kart",Grevstation.Games.GamePlatform.Nintendo64,3);
        var gt=Game("g","Gran Turismo",Grevstation.Games.GamePlatform.PlayStation2,2);
        library.SetGames([zelda,mario,gt],player);
        library.SetYourGames(new HashSet<string>(["g"],StringComparer.OrdinalIgnoreCase));
        library.ShowGamesTab(GamesTab.AllGames);Pump();
        string[] Shown()=>gamesPanel.Children.OfType<Button>().Select(tile=>((Grevstation.Games.GameLibraryEntry)tile.Tag).GameId).ToArray();
        var countText=(TextBlock)library.FindName("GamesCountText");
        library.SetGameSearch("KART");Pump();
        Check(Shown().SequenceEqual(["m"]) && countText.Text=="1 of 3 games","Search must match any part of a game's name, any case");
        library.SetGameSearch("");
        var platformButton=(Button)library.FindName("GamePlatformButton");
        platformButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        var firstPlatform=library.GamePlatformFilter;
        Check(firstPlatform is not null && Shown().All(id=>new[]{zelda,mario,gt}.Single(game=>game.GameId==id).Platform==firstPlatform) &&
              ((string)platformButton.Content).StartsWith("Platform: ") && (string)platformButton.Content!="Platform: All","Platform must step to a platform the player has and filter by it");
        platformButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        platformButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        Check(library.GamePlatformFilter is null && Shown().Length==3,"Platform must cycle back to All after the player's last platform");
        ((Button)library.FindName("GameShowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        Check(library.GameShow==GameShowFilter.ReadyToPlay && Shown().Length==0,"Ready to play must hide games whose files are missing");
        ((Button)library.FindName("GameShowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        Check(library.GameShow==GameShowFilter.NotInYourGames && Shown().SequenceEqual(["z","m"]),"Show must narrow All Games to the games not yet in Your Games");
        ((Button)library.FindName("GameShowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(library.GameShow==GameShowFilter.All,"Show must cycle back to all games");
        var sortButton=(Button)library.FindName("GameSortButton");
        sortButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        Check(library.GameSort==GameSortOrder.NameAToZ && Shown().SequenceEqual(["g","m","z"]),"Sort A to Z");
        sortButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        Check(Shown().SequenceEqual(["m","g","z"]),"Sort recently added");
        sortButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        Check(Shown().SequenceEqual(["m","z","g"]),"Sort by platform, then name");
        library.SetGameSearch("zz");
        ((Button)library.FindName("GameClearFiltersButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
        Check(Shown().SequenceEqual(["g","z","m"]) && library.GameSearch=="" && !((Button)library.FindName("GameClearFiltersButton")).IsEnabled,
            "Clear filters must restore every game, Your Games first");

        // Profile tiles: friends appear on tiles the same size as app and game tiles, every
        // pre-made animation renders, and an animated GIF is decoded into its frames.
        var tileRow=new WrapPanel();
        foreach(var animation in Enum.GetValues<Grevstation.Profiles.ProfileTileAnimation>())
        {
            var friendForTile=new Grevstation.Online.GrevDadFriend("u-"+animation,"friend","Friend "+animation,false,DateTimeOffset.UtcNow,
                new Grevstation.Online.GrevDadPresence("online","","playing","Gran Turismo",null,null),
                new Grevstation.Online.GrevDadPublicCard(Animation:Grevstation.Views.ProfileTileAnimator.ToWire(animation)));
            tileRow.Children.Add(FriendsView.CreateFriendCard(friendForTile,tileRow,_=>{}));
        }
        foreach(var scene in Enum.GetValues<Grevstation.Profiles.ProfileTileScene>())
        {
            var sceneFriend=new Grevstation.Online.GrevDadFriend("s-"+scene,"friend","Scene "+scene,false,DateTimeOffset.UtcNow,
                new Grevstation.Online.GrevDadPresence("online","","none","",null,null),
                new Grevstation.Online.GrevDadPublicCard(Scene:Grevstation.Views.ProfileTileScenes.ToWire(scene),Animation:"confetti"));
            tileRow.Children.Add(FriendsView.CreateFriendCard(sceneFriend,tileRow,_=>{}));
            Check((Grevstation.Views.ProfileTileScenes.Create(scene,System.Windows.Media.Colors.White) is null)==(scene==Grevstation.Profiles.ProfileTileScene.None),
                $"Scene {scene} must draw (and None must not)");
        }
        window.Content=tileRow;window.UpdateLayout();Pump();
        Check(tileRow.Children.OfType<Button>().All(tile=>tile.Width==DefaultThemeMetrics.AppTileWidth && tile.Height==DefaultThemeMetrics.AppTileHeight),
            "Friends' profile tiles must be the same size as app and game tiles");
        var unreadTile=tileRow.Children.OfType<Button>().First();
        Grevstation.Views.ProfileTileView.SetUnread(unreadTile,3);
        Check(((Grid)unreadTile.Content).Children.OfType<Border>().Any(badge=>badge.Name==Grevstation.Views.ProfileTileView.UnreadBadgeName && badge.Visibility==Visibility.Visible),
            "Unread messages must show as a badge on the friend's tile");
        var gifEncoder=new System.Windows.Media.Imaging.GifBitmapEncoder();
        foreach(var shade in new byte[]{40,140,240})
        {
            var pixels=Enumerable.Repeat(shade,32*16*4).ToArray();
            gifEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(32,16,96,96,System.Windows.Media.PixelFormats.Bgra32,null,pixels,32*4)));
        }
        using(var gifBytes=new MemoryStream())
        {
            gifEncoder.Save(gifBytes);
            var gif=Grevstation.Views.GifAnimation.Decode(gifBytes.ToArray());
            Check(gif is not null && gif.Frames.Count==3 && gif.Delays.All(delay=>delay>TimeSpan.Zero),"An animated GIF must decode into every frame with a delay");
        }

        // Smooth focus scrolling: the row glides to a focused tile instead of jumping, and ends
        // exactly where WPF would have put it.
        var glideRow=new StackPanel{Orientation=Orientation.Horizontal};
        for(var index=0;index<12;index++)glideRow.Children.Add(new Button{Width=150,Height=80,Content=index.ToString()});
        var glide=new ScrollViewer{HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,CanContentScroll=false,Content=glideRow,Width=600,Height=100};
        window.Content=glide;window.UpdateLayout();Pump();
        ShellSmoothScroll.Register();ShellSmoothScroll.Enabled=true;ShellSmoothScroll.DurationMilliseconds=200;
        try
        {
            ((Button)glideRow.Children[8]).Focus();Pump();
            var early=glide.HorizontalOffset;
            var waited=System.Diagnostics.Stopwatch.StartNew();
            while(waited.ElapsedMilliseconds<600){Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Background);Thread.Sleep(10);}
            Pump();
            Check(early<600-1 && Math.Abs(glide.HorizontalOffset-(9*150-600))<1,$"Focus scrolling must glide to the tile (started {early:0}, ended {glide.HorizontalOffset:0})");
        }
        finally { ShellSmoothScroll.Enabled=false; }

        // Background refreshes rebuild rows: the reveal only replays for new content, and focus stays in the row.
        var revealRow=new StackPanel();
        revealRow.Children.Add(new Button{Content="one"});revealRow.Children.Add(new Button{Content="two"});
        window.Content=revealRow;window.UpdateLayout();Pump();
        ShellTileMotion.PlayRevealIfChanged(revealRow,"one|two");
        var firstReveal=revealRow.Children[0].HasAnimatedProperties;
        revealRow.Children[0].BeginAnimation(UIElement.OpacityProperty,null);revealRow.Children[0].ClearValue(UIElement.OpacityProperty);
        ShellTileMotion.PlayRevealIfChanged(revealRow,"one|two");
        Check(firstReveal && !revealRow.Children[0].HasAnimatedProperties && revealRow.Children[0].Opacity==1,"An unchanged row must not replay its reveal");
        ((Button)revealRow.Children[1]).Focus();
        ShellTileMotion.RebuildKeepingFocus(revealRow,()=>{revealRow.Children.Clear();revealRow.Children.Add(new Button{Content="uno"});revealRow.Children.Add(new Button{Content="dos"});});
        Check(Keyboard.FocusedElement is Button{Content:"dos"},"Rebuilding a row must keep focus on the same position");
        window.Content=library;

        void OpenGameMenu(Button tile)
        {
            tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right){RoutedEvent=UIElement.PreviewMouseRightButtonUpEvent});
            Pump();
        }

        var playersView=new ProfilePlayersView();
        var removeAllButton=(Button)playersView.FindName("RemoveAllAccountsButton");
        var removeAllRequests=0;
        playersView.RemoveAllAccountsRequested+=(_,_)=>removeAllRequests++;
        removeAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        playersView.SetRemoveAllAccountsArmed(true);
        Check(removeAllRequests==1 && ((string)removeAllButton.Content).StartsWith("CONFIRM"),"Remove All Accounts must ask MainWindow and show its armed confirmation");
        playersView.SetRemoveAllAccountsArmed(false);
        Check((string)removeAllButton.Content=="Remove All Accounts","Disarming must restore the normal Remove All Accounts label");

        var guestRoot=Path.Combine(Path.GetTempPath(),"GrevstationBuiltInGuestTest-"+Guid.NewGuid().ToString("N"));
        try
        {
            var profilesService=new ProfileService(new AppPaths(guestRoot));
            var builtInGuest=profilesService.EnsureBuiltInGuestAsync().GetAwaiter().GetResult();
            Check(builtInGuest.IsBuiltInGuest && builtInGuest.Role==AccountRole.Guest && builtInGuest.DisplayName=="Guest","A fixed built-in Guest must exist on a new Grevstation system");
            var firstCreated=profilesService.CreateAsync("Owner",AccountRole.Standard).GetAwaiter().GetResult();
            Check(firstCreated.Role==AccountRole.Admin,"The built-in Guest must not prevent the first real account becoming Admin");
            var guestRenameBlocked=false;
            try { profilesService.UpdateDisplayNameAsync(builtInGuest.GrevId,"Renamed").GetAwaiter().GetResult(); }
            catch(InvalidOperationException) { guestRenameBlocked=true; }
            Check(guestRenameBlocked,"The built-in Guest identity must be immutable");

            // Start fresh: every account goes, including the final Admin and a damaged folder;
            // the built-in Guest and shared folders stay; nothing is destroyed.
            var resetPaths=new AppPaths(guestRoot);
            var secondCreated=profilesService.CreateAsync("Second",AccountRole.Standard).GetAwaiter().GetResult();
            File.WriteAllText(Path.Combine(resetPaths.GetProfileSaves(secondCreated.GrevId),"save.dat"),"progress");
            Directory.CreateDirectory(Path.Combine(resetPaths.Profiles,"GDAMAGEDFolder123"));
            var reset=profilesService.RemoveAllAccountsAsync().GetAwaiter().GetResult();
            Check(reset.RemovedCount==3 && reset.ArchiveFolder is not null,"Remove All Accounts must remove every account folder, the final Admin and damaged folders included");
            var remaining=Directory.EnumerateDirectories(resetPaths.Profiles).Select(Path.GetFileName).ToArray();
            Check(remaining.Contains(ProfileService.BuiltInGuestGrevId) && remaining.Contains("_GuestShared") && remaining.Length==2,
                "Only the built-in Guest and shared folders may remain after Remove All Accounts");
            Check(File.ReadAllText(Path.Combine(reset.ArchiveFolder!,secondCreated.GrevId,"Saves","save.dat"))=="progress" &&
                  Directory.Exists(Path.Combine(reset.ArchiveFolder!,firstCreated.GrevId)) &&
                  reset.ArchiveFolder!.StartsWith(Path.Combine(resetPaths.Data,"DeletedProfiles"),StringComparison.OrdinalIgnoreCase),
                "Removed accounts must be kept, with their saves, in one Data\\DeletedProfiles folder");
            var afterReset=profilesService.GetProfilesAsync().GetAwaiter().GetResult();
            Check(afterReset.Count==1 && afterReset[0].IsBuiltInGuest,"Only the built-in Guest is listed after Remove All Accounts");
            // A grev.dad sync finishing after the reset recreates a removed account's folder with no
            // profile.json. It must not block creating the first Admin, and is swept to the trash.
            var lateWrite=Path.Combine(resetPaths.GetProfilePresentation(secondCreated.GrevId),"Favourites");
            Directory.CreateDirectory(lateWrite);
            File.WriteAllText(Path.Combine(lateWrite,"favourite-games.json"),"{}");
            var freshAdmin=profilesService.CreateAsync("Real",AccountRole.Standard).GetAwaiter().GetResult();
            Check(freshAdmin.Role==AccountRole.Admin,"The first account created after Remove All Accounts must become Admin");
            Check(!Directory.Exists(resetPaths.GetProfileRoot(secondCreated.GrevId)) &&
                  Directory.EnumerateDirectories(Path.Combine(resetPaths.Data,"DeletedProfiles")).Any(dir=>Path.GetFileName(dir).Contains("-leftover-"+secondCreated.GrevId+"-")),
                "A removed account's folder recreated by a late write must be swept into Data\\DeletedProfiles");
            var singleDeleteBlocked=false;
            try { profilesService.DeleteAsync(freshAdmin.GrevId).GetAwaiter().GetResult(); }
            catch(InvalidOperationException) { singleDeleteBlocked=true; }
            Check(singleDeleteBlocked,"A single delete must still protect the final Admin; only a full reset removes it");
            Check(profilesService.RemoveAllAccountsAsync().GetAwaiter().GetResult().RemovedCount==1,"A second reset removes the new Admin");
            var empty=profilesService.RemoveAllAccountsAsync().GetAwaiter().GetResult();
            Check(empty.RemovedCount==0 && empty.ArchiveFolder is null,"Remove All Accounts with no accounts must do nothing");

            // All or nothing: a folder that cannot move (a file held open inside it) must put every
            // account already moved back, so the PC never ends up with no Admin and a blocking folder.
            var keptAdmin=profilesService.CreateAsync("Kept",AccountRole.Standard).GetAwaiter().GetResult();
            var lockedFolder=Path.Combine(resetPaths.Profiles,"GZZZZLocked999");
            Directory.CreateDirectory(lockedFolder);
            var resetFailed=false;
            using(new FileStream(Path.Combine(lockedFolder,"busy.dat"),FileMode.Create,FileAccess.ReadWrite,FileShare.None))
            {
                try { profilesService.RemoveAllAccountsAsync().GetAwaiter().GetResult(); }
                catch(IOException failure) { resetFailed=failure.Message.Contains("No accounts were removed"); }
            }
            var afterFailure=profilesService.GetProfilesAsync().GetAwaiter().GetResult();
            Check(resetFailed && Directory.Exists(lockedFolder) &&
                  afterFailure.Any(profile=>profile.GrevId==keptAdmin.GrevId && profile.Role==AccountRole.Admin),
                "A reset that cannot move every folder must roll back and keep the Admin");
            Check(!Directory.EnumerateDirectories(Path.Combine(resetPaths.Data,"DeletedProfiles")).Any(dir=>Path.GetFileName(dir).Contains("-all-accounts-") && !Directory.EnumerateFileSystemEntries(dir).Any()),
                "A rolled-back reset must not leave an empty archive folder");
        }
        finally
        {
            if(Directory.Exists(guestRoot))Directory.Delete(guestRoot,true);
        }
        // Big libraries: the first screens of tiles appear at once, the rest follow behind input,
        // and cover art is decoded off the UI thread, near the screen only, at tile size.
        var artFile=Path.Combine(Path.GetTempPath(),$"grev-art-{Guid.NewGuid():N}.png");
        try
        {
            var big=new System.Windows.Media.Imaging.WriteableBitmap(1600,800,96,96,System.Windows.Media.PixelFormats.Bgra32,null);
            using(var artStream=File.Create(artFile)){var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(big));encoder.Save(artStream);}
            var bigLibrary=new InstalledLibraryView();
            window.Content=bigLibrary;
            bigLibrary.InitializeGameLibraryUi();
            var manyGames=Enumerable.Range(0,300).Select(i=>new Grevstation.Games.GameLibraryEntry($"big-{i:000}",$"Big {i}",Grevstation.Games.GamePlatform.PlayStation2,Path.Combine(Path.GetTempPath(),$"big-{i}.iso"),DateTimeOffset.UtcNow,TileMediaPath:artFile)).ToList();
            bigLibrary.SelectFilter("Games");
            bigLibrary.ShowGamesTab(GamesTab.AllGames); // a big scanned library is all on All Games
            bigLibrary.SetGames(manyGames,player);
            var bigPanel=(WrapPanel)bigLibrary.FindName("GamesPanel");
            Check(bigPanel.Children.Count==48,$"Opening a big library must build only the first screens at once (built {bigPanel.Children.Count})");
            window.UpdateLayout();Pump();
            Check(bigPanel.Children.Count==300,$"The rest of a big library must follow without being asked (built {bigPanel.Children.Count})");
            Check(bigLibrary.LazyGameArtCount==300,"Every game with art must get a lazily loaded tile");
            var artDeadline=DateTime.UtcNow.AddSeconds(5);
            while(bigLibrary.LoadedGameArtCount==0 && DateTime.UtcNow<artDeadline){Pump();Thread.Sleep(30);}
            var loadedArt=bigLibrary.LoadedGameArtCount;
            Check(loadedArt>0,"Cover art near the screen must load");
            Check(loadedArt<300,$"Cover art far off screen must not be decoded up front (loaded {loadedArt} of 300)");
            var artImage=FindVisualChildren<Image>(bigPanel).First(image=>image.Source is not null);
            Check(((System.Windows.Media.Imaging.BitmapSource)artImage.Source).PixelWidth<=Math.Ceiling(DefaultThemeMetrics.AppTileWidth*Math.Max(1,System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX)),
                "Cover art must be decoded at tile size, not the artwork's full 1600 px");
            Check(AppArtworkFactory.DecodeWidthFor(88)==220,"App icons must decode at 2.5x their layout size");
            var dataIcon="data:image/png;base64,"+Convert.ToBase64String(File.ReadAllBytes(artFile));
            var firstIcon=AppArtworkFactory.LoadImageSource(dataIcon,220);
            Check(firstIcon is not null && ReferenceEquals(firstIcon,AppArtworkFactory.LoadImageSource(dataIcon,220)) && firstIcon.PixelWidth==220,
                "Package icons must be decoded once at display size and reused");
        }
        finally
        {
            if(File.Exists(artFile))try{File.Delete(artFile);}catch(IOException){}
        }
        window.Close();
        Console.WriteLine("Carousel tests passed: profiles, dashboard and settings hubs, tile motion, settings tile reachability, focus scrolling, edge fades, Your Games and All Games, separate My Games and Installed Apps pages, game filters, smooth focus scrolling, quiet row refreshes, account reset, interface sounds, scroll bars, password masking, staged big libraries, lazy cover art and image caching.");
        app.Shutdown();
    }
    private static void Pump()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T:DependencyObject
    {
        for(var index=0;index<System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);index++)
        {
            var child=System.Windows.Media.VisualTreeHelper.GetChild(parent,index);
            if(child is T match)yield return match;
            foreach(var nested in FindVisualChildren<T>(child))yield return nested;
        }
    }
    private static bool IsInside(DependencyObject child,DependencyObject ancestor){for(var current=child;current is not null;current=LogicalTreeHelper.GetParent(current))if(ReferenceEquals(current,ancestor))return true;return false;}
    private static T? FindParent<T>(DependencyObject child) where T:DependencyObject
    {
        DependencyObject? current=child;
        while((current=System.Windows.Media.VisualTreeHelper.GetParent(current)) is not null)
            if(current is T match)return match;
        return null;
    }
}
