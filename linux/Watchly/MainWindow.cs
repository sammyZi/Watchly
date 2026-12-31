using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MonoTorrent;
using Watchly.Controls;
using Watchly.Core;
using Watchly.Engine;
using Watchly.Views;
using Glyph = Watchly.Controls.Icon;

namespace Watchly;

public sealed record OpenOptions
{
    public string? Auto { get; init; }
    public bool KeepProgress { get; init; }
    public string? Imdb { get; init; }
    public string? Kind { get; init; }
    public string? Poster { get; init; }
    public string? TitleName { get; init; }
    public int? Season { get; init; }
    public string? Name { get; init; }
    public int? FileIdx { get; init; }
    public Dictionary<string, string>? Headers { get; init; }
    public string? AddonUrl { get; init; }
    /// <summary>The release's, for <see cref="HistoryItem.Quality"/> and <see cref="HistoryItem.Group"/>.</summary>
    public string? Quality { get; init; }
    public string? Group { get; init; }
    public string? FileName { get; init; }
}

/// <summary>Everything the player needs for one file — a torrent file or one already on disk.</summary>
public sealed record PlaybackRequest
{
    public required string Title { get; init; }
    public string? MetaTitle { get; init; }
    public string? Imdb { get; init; }
    public string? Kind { get; init; }
    public double ResumeAt { get; init; }
    public Torrent? Torrent { get; init; }
    public int FileIndex { get; init; } = -1;
    public string? HistoryUri { get; init; }
    public List<SavedSub> SavedSubs { get; init; } = new();
    public string? LocalPath { get; init; }
    public string? Remote { get; init; }
    public string? Link { get; init; }
    public Dictionary<string, string>? Headers { get; init; }
    public (string Name, Func<Task> Go)? Next { get; init; }
    /// <summary>Plays the episode before this one, where the same torrent holds it.</summary>
    public Func<Task>? Previous { get; init; }
    public Func<Title, Episode, Task>? GoEpisode { get; init; }
    public Func<CancellationToken, Task<List<Hit>>>? Streams { get; init; }
    public Func<Hit, Task>? ChangeStream { get; init; }
}

/// <summary>
/// The shell — windows/Watchly/MainWindow.xaml.cs for Linux: the floating tab rail, the pages over the
/// tabs, toasts and the confirm box, and the flow from a picked release to a playing file or a download.
/// The flow is the Windows app's line for line; only the drawing is Avalonia's.
/// </summary>
public sealed class MainWindow : Window
{
    public static MainWindow Shell { get; private set; } = null!;

    public AppSettings Settings { get; private set; } = AppSettings.Load();
    public List<HistoryItem> HistoryList { get; private set; } = History.Load();
    public List<SavedTitle> SavedList { get; private set; } = Saved.Load();
    public Dictionary<string, string> Links { get; private set; } = EpisodeLinks.Load();

    public event Action? LibraryChanged;
    public event Action? SettingsChanged;
    public event Action? OpeningChanged;

    static readonly (string Key, string Label, string Icon)[] TabList =
    {
        ("home", "Home", "home"),
        ("search", "Search", "search"),
        ("addons", "Addons", "puzzle"),
        ("history", "Library", "library"),
        ("downloads", "Downloads", "download"),
        ("notifications", "Inbox", "inbox"),
        ("settings", "Settings", "settings"),
    };

    readonly Grid Root = new();
    readonly Grid Tabs = new();
    readonly Grid Layers = new();
    readonly Border TabDock = new() { Width = 76, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent };
    readonly Button ProfileButton;
    readonly StackPanel TabButtons = new() { Width = 76 };
    ContentControl PlayerHost = NewPlayerHost();
    static ContentControl NewPlayerHost() => new() { Focusable = false, Background = Brushes.Black, ZIndex = 100, IsVisible = false };
    readonly Border BusyCard;
    readonly TextBlock BusyText;
    readonly Border Offline;
    readonly Border ToastBar;
    readonly Glyph ToastIcon = new() { Kind = "info", Size = 20, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
    readonly TextBlock ToastText = new() { FontSize = 15, FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap };
    readonly Grid ConfirmLayer;
    readonly Border ConfirmCard;
    readonly Border ConfirmBadge = new() { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), Margin = new Thickness(0, 0, 0, 16) };
    readonly Glyph ConfirmIcon = new() { Kind = "trash-2", Size = 20 };
    readonly TextBlock ConfirmTitle = new() { FontSize = 17, FontWeight = FontWeight.Medium, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock ConfirmMessage;
    readonly Button ConfirmOk;

    readonly Border notificationsDot = new() { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(22, 10, 0, 0), IsHitTestVisible = false, IsVisible = false };
    readonly DispatcherTimer episodeCheck = new() { Interval = TimeSpan.FromHours(12) };

    public void RefreshNotificationsBadge() => notificationsDot.IsVisible = Inbox.Unseen > 0;

    async Task CheckNotifications()
    {
        if (Who is null) return;
        var who = Who;
        if (Settings.EpisodeAlerts)
        {
            var before = Inbox.Items.Count;
            try { await NewEpisodes.Check(); } catch (Exception ex) { Log.Warn("inbox", $"episode check failed: {ex.Message}"); }
            if (Who == who && Inbox.Items.Count > before && Inbox.Items.FirstOrDefault() is { } latest) Toast($"{latest.Title} — {latest.Text}");
        }
        await AniList.CountUnread();
        RefreshNotificationsBadge();
    }

    readonly Dictionary<string, Control> tabViews = new();
    readonly Dictionary<string, (TextBlock Label, Glyph Icon, Border Tick, Border Plate)> tabParts = new();
    string tab = "home";

    public Profile? Who { get; private set; }
    string? waitingToOpen;
    ProfilesView? picker;

    public MainWindow(string? openOnStart)
    {
        Shell = this;
        Title = "Watchly";
        Width = 1280;
        Height = 840;
        MinWidth = 760;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowState = WindowState.Maximized;
        try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Watchly/Assets/app.ico"))); } catch { }
        this.SetResourceReference(BackgroundProperty, "PageBg");
        this.SetResourceReference(ForegroundProperty, "Text");
        FontFamily = Ui.Sans;
        DragDrop.SetAllowDrop(this, true);

        ProfileButton = Ui.Button(new Border(), ShowProfiles, "Lift");
        ProfileButton.VerticalAlignment = VerticalAlignment.Top;
        ProfileButton.HorizontalAlignment = HorizontalAlignment.Center;
        ProfileButton.Margin = new Thickness(0, 14, 0, 0);
        // Smaller in a window too short for all of it, clear of the face above.
        TabDock.Child = new Grid { Children = { ProfileButton, new Viewbox { StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(0, 66, 0, 20), Child = TabButtons } } };

        BusyText = Ui.Text("Reading torrent…", "Label");
        BusyText.Margin = new Thickness(12, 0, 16, 0);
        BusyText.VerticalAlignment = VerticalAlignment.Center;
        var cancel = Ui.Button(Ui.Text("Cancel", "Label", "Accent", 13, FontWeight.SemiBold), StopOpening);
        BusyCard = Ui.Card(new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Spinner(18), BusyText, cancel } }, "SurfaceAlt", 10, new Thickness(16, 10));
        BusyCard.IsVisible = false;
        BusyCard.VerticalAlignment = VerticalAlignment.Bottom;
        BusyCard.HorizontalAlignment = HorizontalAlignment.Center;
        BusyCard.Margin = new Thickness(0, 0, 0, 32);
        BusyCard.ZIndex = 120;

        Offline = Ui.Brushed(new Border
        {
            IsVisible = false, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 56, 0, 0),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 8), IsHitTestVisible = false, ZIndex = 120,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Glyph("wifi-off", 14, "Muted"), WithMargin(Ui.Text("You're offline — showing what was saved", "Label", "Text", 13), new Thickness(8, 0, 0, 0)) } },
        }, "SurfaceAlt");

        ToastText.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var toastDock = new DockPanel();
        DockPanel.SetDock(ToastIcon, Dock.Left);
        toastDock.Children.Add(ToastIcon);
        toastDock.Children.Add(ToastText);
        ToastBar = Ui.Brushed(new Border
        {
            IsVisible = false, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24, 0, 24, 40),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12), MaxWidth = 520, IsHitTestVisible = false, ZIndex = 300, Child = toastDock,
        }, "SurfaceAlt");

        ConfirmTitle.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        ConfirmMessage = Ui.Text("", "Body");
        ConfirmMessage.TextAlignment = TextAlignment.Center;
        ConfirmMessage.Margin = new Thickness(0, 8, 0, 0);
        ConfirmBadge.Child = ConfirmIcon;
        var cancelButton = Ui.Button("Cancel", TurnDown, "Pill");
        cancelButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        ConfirmOk = Ui.Button("Confirm", () => { var action = confirmAction; CloseConfirm(); action?.Invoke(); }, "PillDanger");
        ConfirmOk.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(ConfirmOk, 2);
        ConfirmCard = Ui.Brushed(new Border
        {
            Width = 360, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(24),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            BoxShadow = BoxShadows.Parse("0 8 24 0 #400b1020"),
            Child = new StackPanel
            {
                Children =
                {
                    ConfirmBadge, ConfirmTitle, ConfirmMessage,
                    new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), Margin = new Thickness(0, 24, 0, 0), Children = { cancelButton, ConfirmOk } },
                },
            },
        }, "Surface");
        ConfirmCard.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        ConfirmCard.PointerPressed += (_, e) => e.Handled = true;
        ConfirmLayer = new Grid { IsVisible = false, ZIndex = 200, Children = { ConfirmCard } };
        ConfirmLayer.SetResourceReference(Panel.BackgroundProperty, "Scrim");
        ConfirmLayer.PointerPressed += (_, _) => TurnDown();

        Root.Children.Add(Tabs);
        Root.Children.Add(Layers);
        Root.Children.Add(TabDock);
        Root.Children.Add(PlayerHost);
        Root.Children.Add(BusyCard);
        Root.Children.Add(Offline);
        Root.Children.Add(ToastBar);
        Root.Children.Add(ConfirmLayer);
        Content = Root;

        BuildTabBar();
        waitingToOpen = openOnStart;
        Party.Me = () => Settings.PartyName.Trim() is { Length: > 0 } name ? name : Who?.Name ?? "Someone";
        Party.Changed += () => Dispatcher.UIThread.Post(FollowParty);
        Party.Reopen = m => Dispatcher.UIThread.Post(() =>
        {
            if (PlayerHost.IsVisible) return;
            torrentMode = "stream";
            _ = OpenUri(m.Uri, new OpenOptions { Auto = "best", FileName = m.File, Imdb = m.Imdb, Kind = m.Kind, Poster = m.Poster, TitleName = m.Title });
        });
        AniList.Seen = () => Dispatcher.UIThread.Invoke(SeenThrough);
        var agreed = !AgreementView.Needed;
        if (agreed) Begin();

        History.Changed += items => Dispatcher.UIThread.Post(() => { HistoryList = items; LibraryMoved(); });
        Saved.Changed += items => Dispatcher.UIThread.Post(() => { SavedList = items; LibraryMoved(); });
        Stremio.Changed += LibraryMoved;
        Nuvio.Changed += LibraryMoved;
        foreach (var tracker in Trackers.All) tracker.Changed += LibraryMoved;
        AniList.Changed += LibraryMoved;
        Marks.Changed += LibraryMoved;
        Activated += (_, _) => Trackers.Refresh();
        Activated += (_, _) => { if (agreement is null) DailyCount.Send(); };
        Updates.Changed += () => Dispatcher.UIThread.Post(ShowUpdate);
        if (agreed) Updates.Check();
        Root.Children.Add(update);
        if (!agreed)
        {
            agreement = new AgreementView(() =>
            {
                Root.Children.Remove(agreement!);
                agreement = null;
                Begin();
                Updates.Check();
                DailyCount.Send();
            });
            agreement.ZIndex = 400;
            Root.Children.Add(agreement);
        }
        Addons.Changed += LibraryMoved;
        _ = Task.Run(Plugins.RefreshIfStale);
        TorBox.Changed += LibraryMoved;
        Net.OnlineChanged += () => Dispatcher.UIThread.Post(() => Offline.IsVisible = !Net.IsOnline);
        Downloads.Instance.Failed += message => Dispatcher.UIThread.Post(() => Toast(message, true));

        Opened += (_, _) => Downloads.Instance.Restore();
        AddHandler(KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Space's release: a tap pauses, and a hold's 2× ends.
        AddHandler(KeyUpEvent, (_, e) => Playing?.HandleKeyUp(e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsXButton1Pressed) { GoBack(); e.Handled = true; }
        };
        AddHandler(DragDrop.DropEvent, OnDropSource);
    }

    static T WithMargin<T>(T c, Thickness m) where T : Control { c.Margin = m; return c; }

    // ── Profiles ────────────────────────────────────────────────────────────

    AgreementView? agreement;
    bool freshInstall = WelcomeView.Needed;

    void Begin()
    {
        if (Store.Load<string?>(LastProfileKey, null) is { } last && Profiles.Load().FirstOrDefault(p => p.Id == last && p.Pin is null) is { } again)
            Enter(again);
        else
            ShowProfiles();
    }

    public void ShowProfiles()
    {
        if (picker is not null) Root.Children.Remove(picker);
        picker = new ProfilesView(Enter, Who is null ? null : ClosePicker, removed =>
        {
            if (Who?.Id == removed.Id)
            {
                Who = null;
                ShowProfiles();
            }
        });
        picker.ZIndex = 50;
        Root.Children.Add(picker);
    }

    void ClosePicker()
    {
        if (picker is null) return;
        Root.Children.Remove(picker);
        picker = null;
    }

    const string LastProfileKey = "last-profile";

    void Enter(Profile profile)
    {
        var same = Who is not null && Who.Id == profile.Id && !profile.IsGuest;
        Who = profile;
        if (profile.IsGuest) Store.Remove(LastProfileKey);
        else Store.Save(LastProfileKey, profile.Id);
        ClosePicker();
        ProfileButton.Content = ProfilesView.Avatar(profile, 40);
        ToolTip.SetTip(ProfileButton, $"{profile.Name} — switch profile");
        if (same) return;
        // What the last profile was still opening isn't this one's.
        StopOpening();
        playTurn++;
        LookUp();
        credited.Clear();
        stremioMarked.Clear();
        Store.UseProfile(profile.Id, profile.IsGuest);
        Settings = Settings.ForProfile();
        HistoryList = History.Load();
        SavedList = Saved.Load();
        Links = EpisodeLinks.Load();
        Marks.Load();
        Stremio.Load(profile.Id, profile.IsGuest);
        Nuvio.Load(profile.Id, profile.IsGuest);
        foreach (var tracker in Trackers.All) tracker.Load(profile.Id, profile.IsGuest);
        AniList.Load(profile.Id, profile.IsGuest);
        KidsMode.Use(profile);
        ResetPages();
        _ = BackfillPosters();
        RefreshNotificationsBadge();
        _ = CheckNotifications();
        // After an update, unless a link opened Watchly: then at the next launch.
        if (WhatsNew.Due(freshInstall) && waitingToOpen is null) ShowWhatsNew();
        if (freshInstall && !profile.IsGuest)
        {
            freshInstall = false;
            WelcomeView? welcome = null;
            welcome = new WelcomeView(() =>
            {
                Root.Children.Remove(welcome!);
                LibraryChanged?.Invoke();
            });
            welcome.ZIndex = 60;
            Root.Children.Add(welcome);
        }
        if (waitingToOpen is { } source)
        {
            waitingToOpen = null;
            OpenIncoming(source);
        }
    }

    /// <summary>Pages built for another profile, or before kids mode changed: every one again from Home.</summary>
    void ResetPages()
    {
        foreach (var page in Layers.Children.OfType<Control>().ToList()) CloseLayer(page);
        foreach (var view in tabViews.Values) (view as IDisposable)?.Dispose();
        tabViews.Clear();
        Tabs.Children.Clear();
        ShowTab("home");
        LibraryChanged?.Invoke();
    }

    public async Task ConnectStremio()
    {
        StremioCode?.Cancel();
        var cts = StremioCode = new CancellationTokenSource();
        try
        {
            var code = await Stremio.Start();
            StremioPending = code;
            ShowTab("settings");
            SettingsChanged?.Invoke();
            Ui.Open(code.Link);
            var ok = await Stremio.Await(code, cts.Token);
            Toast(ok ? $"Signed in to Stremio{(Stremio.Email is { } email ? $" as {email}" : "")}" : "That code ran out — sign in again for a new one.", !ok);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Toast(e.Message, true);
        }
        finally
        {
            if (StremioCode == cts)
            {
                StremioCode = null;
                StremioPending = null;
                SettingsChanged?.Invoke();
            }
        }
    }

    public CancellationTokenSource? StremioCode { get; private set; }
    public Stremio.DeviceCode? StremioPending { get; private set; }

    public void ProfileEdited(Profile? next)
    {
        if (next is null || Who?.Id != next.Id) return;
        var kidsChanged = Who.Kids != next.Kids;
        Who = next;
        if (kidsChanged)
        {
            KidsMode.Use(next);
            ResetPages();
        }
        ProfileButton.Content = ProfilesView.Avatar(next, 40);
        ToolTip.SetTip(ProfileButton, $"{next.Name} — switch profile");
    }

    // ── Tabs ────────────────────────────────────────────────────────────────

    Button? joinTab;
    Border? actionRule;
    Button? addonsTab;
    JoinCodeView? joinCode;
    string? marked;

    void BuildTabBar()
    {
        notificationsDot.SetResourceReference(Border.BackgroundProperty, "Accent");
        Inbox.Changed += () => Dispatcher.UIThread.Post(RefreshNotificationsBadge);
        episodeCheck.Tick += (_, _) => _ = CheckNotifications();
        episodeCheck.Start();
        foreach (var (key, label, icon) in TabList)
        {
            var glyph = new Glyph { Kind = icon, Size = 22, HorizontalAlignment = HorizontalAlignment.Center };
            var text = new TextBlock { Text = label, FontSize = 11, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            var tick = new Border { Width = 3, Height = 22, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false };
            tick.SetResourceReference(Border.BackgroundProperty, "Accent");
            var plate = new Border { CornerRadius = new CornerRadius(12), Opacity = 0, IsHitTestVisible = false };
            plate.SetResourceReference(Border.BackgroundProperty, "TintLo");
            var inner = new Grid { Children = { plate, tick, new StackPanel { Children = { glyph, text }, VerticalAlignment = VerticalAlignment.Center } } };
            if (key == "notifications") inner.Children.Add(notificationsDot);
            var button = Ui.Button(inner, () =>
            {
                foreach (var page in Layers.Children.OfType<Control>().ToList()) CloseLayer(page);
                ShowTab(key);
            }, "Row", key == "notifications" ? "Notifications" : label);
            button.Height = 58;
            // Every tab as wide as the dock, so the icons line up whatever their label's width.
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(7, 1, 7, 1);
            button.CornerRadius = new CornerRadius(12);
            TabButtons.Children.Add(button);
            tabParts[key] = (text, glyph, tick, plate);
            if (key == "addons") addonsTab = button;
        }

        // Under the tabs, apart from them: actions, not places.
        actionRule = new Border { Height = 1, Margin = new Thickness(18, 10, 18, 10) };
        actionRule.SetResourceReference(Border.BackgroundProperty, "Stroke");
        TabButtons.Children.Add(actionRule);
        randomTab = RailAction("Press me", "dices", "A random film, series or anime, by genre and rating.", OpenRandom);
        joinTab = RailAction("Join party", "users", "Join a watch party with its code", ShowJoinCode);
    }

    Button RailAction(string label, string icon, string tip, Action onClick)
    {
        var glyph = new Glyph { Kind = icon, Size = 22, HorizontalAlignment = HorizontalAlignment.Center };
        glyph.SetResourceReference(Glyph.ForegroundProperty, "Accent");
        var text = new TextBlock { Text = label, FontSize = 11, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeight.SemiBold };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var button = Ui.Button(new StackPanel { Children = { glyph, text }, VerticalAlignment = VerticalAlignment.Center }, onClick, "Row", tip);
        button.Height = 58;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.Margin = new Thickness(7, 1, 7, 1);
        button.CornerRadius = new CornerRadius(12);
        TabButtons.Children.Add(button);
        return button;
    }

    Button? randomTab;
    public void ShowJoinCode()
    {
        if (Party.Room is { } now) { Toast(now.Leader ? "You're leading a party — end it from Watch party in the player." : "You're in a party — leave it from Watch party in the player."); return; }
        if (joinCode is not null) return;
        joinCode = new JoinCodeView(Who, CloseJoinCode) { ZIndex = 90 };
        Root.Children.Add(joinCode);
        Motion.Enter(joinCode, 0, 0, Motion.Fast);
    }

    void CloseJoinCode()
    {
        if (joinCode is null) return;
        Root.Children.Remove(joinCode);
        joinCode = null;
    }

    /// <summary>Neither for a kids profile: one picks from every film there is. Joining only while a party can be joined from here.</summary>
    void ShowActions()
    {
        if (actionRule is not null) actionRule.IsVisible = !KidsMode.On;
        if (randomTab is not null) randomTab.IsVisible = !KidsMode.On;
        if (joinTab is not null) joinTab.IsVisible = Settings.PartyOn && !KidsMode.On && Party.Enabled;
    }

    /// <summary>Room on a page's left for the floating rail (76 wide, 8 either side).</summary>
    static readonly Thickness RailRoom = new(92, 0, 0, 0);

    public void ShowTab(string key)
    {
        var arriving = key != tab || !tabViews.ContainsKey(key);
        tab = key;
        if (!tabViews.TryGetValue(key, out var view))
        {
            view = key switch
            {
                "home" => new HomeView(),
                "search" => new SearchView(),
                "addons" => new AddonsView(),
                "history" => new LibraryView(),
                "downloads" => new DownloadsView(),
                "notifications" => new NotificationsView(),
                _ => new SettingsView(),
            };
            tabViews[key] = view;
            if (view is TemplatedControl inset) inset.Padding = RailRoom;
            Tabs.Children.Add(view);
        }
        if (addonsTab is not null) addonsTab.IsVisible = !KidsMode.On;
        ShowActions();
        foreach (var (k, v) in tabViews) v.IsVisible = k == key;
        if (arriving) Motion.Enter(view, 12, 0, 220);
        foreach (var (k, parts) in tabParts)
        {
            var on = k == key;
            parts.Label.SetResourceReference(TextBlock.ForegroundProperty, on ? "Text" : "Faint");
            parts.Label.FontWeight = on ? FontWeight.Bold : FontWeight.Medium;
            parts.Icon.SetResourceReference(Glyph.ForegroundProperty, on ? "Text" : "Faint");
            if (marked == key) continue;
            Motion.Fade(parts.Tick, on ? 1 : 0, on ? Motion.Normal : 100);
            Motion.Fade(parts.Plate, on ? 1 : 0, on ? Motion.Fast : 100);
        }
        marked = key;
    }

    public string CurrentTab => tab;

    int libraryPending;

    /// <summary>
    /// The pages drawn once for all the accounts that answer together, on any thread: a start, or coming back to the
    /// window, has up to six of them, and each built the whole of Home again.
    /// </summary>
    void LibraryMoved()
    {
        if (Interlocked.Exchange(ref libraryPending, 1) == 1) return;
        Dispatcher.UIThread.Post(async () =>
        {
            await Task.Delay(LibraryMs);
            Interlocked.Exchange(ref libraryPending, 0);
            LibraryChanged?.Invoke();
        });
    }

    /// <summary>Calibration knob: how long a change to the library waits for the ones that come with it.</summary>
    const int LibraryMs = 120;

    // ── Layers over the tabs ────────────────────────────────────────────────

    /// <summary>
    /// A page asked for that has to be looked up first. Whatever is opened or closed meanwhile takes its turn: the
    /// answer came seconds later and opened over what the viewer had gone on to.
    /// </summary>
    public int LookUp() => ++LookedUp;
    public int LookedUp { get; private set; }


    void PushLayer(Control page)
    {
        LookUp();
        page.SetResourceReference(page is TemplatedControl ? TemplatedControl.BackgroundProperty : Panel.BackgroundProperty, "PageBg");
        if (page is TemplatedControl inset) inset.Padding = RailRoom;
        Layers.Children.Add(page);
        ShowTopLayerOnly();
        Motion.Enter(page, 16);
    }

    public void CloseLayer(Control page)
    {
        LookUp();
        Layers.Children.Remove(page);
        (page as IDisposable)?.Dispose();
        ShowTopLayerOnly();
        var under = Layers.Children.Count > 0 ? Layers.Children[^1] : tabViews.GetValueOrDefault(tab);
        if (under is not null) Motion.Enter(under, 0, 0, Motion.Fast);
    }

    void ShowTopLayerOnly()
    {
        var count = Layers.Children.Count;
        for (var i = 0; i < count; i++) Layers.Children[i].IsVisible = i == count - 1;
        if (PlayerHost.Content is null || !PlayerHost.IsVisible) Tabs.IsVisible = count == 0;
    }

    /// <summary>What is about to play, as its title page has it — for up-next and saved art — or null: the page on top can be another title's.</summary>
    Title? DetailOf(string uri) => HistoryList.FirstOrDefault(h => h.Uri == uri)?.Imdb is { } imdb
        && Layers.Children.OfType<DetailView>().LastOrDefault()?.Current is { } open && open.Imdb == imdb ? open : null;

    public void OpenShelfPage(Shelf shelf) => PushLayer(new CatalogView(shelf));

    /// <summary>A Continue Watching card: a Stremio one has no release yet, so its title opens.</summary>
    public void PlayResume(ResumeTile tile)
    {
        if (tile.Item.Uri.StartsWith("stremio:")) { OpenTitle(tile.Title); return; }
        // Played from more than one release: ask which, each going on where it was left.
        var releases = History.ReleaseChoices(HistoryList, tile.Item);
        if (releases.Count > 1) PushLayer(new ReleasesView(tile.Title.Name, releases));
        else PlayFile(tile.Item, tile.Index);
    }

    public void OpenCalendar() => PushLayer(new CalendarView());

    /// <summary>Home with its rows open for moving, from Settings.</summary>
    public void EditHome()
    {
        ShowTab("home");
        ((HomeView)tabViews["home"]).Edit(true);
    }

    public void OpenTitle(Title title) => PushLayer(new DetailView(title));
    public void OpenOrders() => PushLayer(new WatchOrdersView());
    public void OpenTop(string kind) => PushLayer(new TopView(kind));
    /// <summary>The Addons tab's page over a title with nothing to ask, so going back returns to it.</summary>
    public void OpenAddons() => PushLayer(new AddonsView(over: true));
    /// <summary>From the sidebar, which is there over that page too: one of it.</summary>
    public void OpenRandom() { if (Layers.Children.OfType<Control>().LastOrDefault() is not PressMeView) PushLayer(new PressMeView()); }
    public void OpenOrder(WatchOrder order) => PushLayer(new WatchOrderView(order));
    public void OpenPerson(int id, string name) => PushLayer(new PersonView(id, name));
    /// <summary>Not for kids: a studio's list can't be held to the family one.</summary>
    public void OpenStudio(Studio studio) { if (!KidsMode.On) PushLayer(new StudioView(studio)); }

    public void GoBack()
    {
        if (ConfirmLayer.IsVisible) { CloseConfirm(); return; }
        if (joinCode is not null) { CloseJoinCode(); return; }
        if (Playing is { } player) { player.RequestExit(); return; }
        if (Layers.Children.Count > 0) CloseLayer(Layers.Children[^1]);
    }

    /// <summary>The player on screen: one that has been left stays in place, hidden, until libVLC lets go, and took the keys until then.</summary>
    PlayerView? Playing => PlayerHost.IsVisible ? PlayerHost.Content as PlayerView : null;

    WhatsNewView? whatsNew;

    /// <summary>What this version brings: after an update, and from Settings.</summary>
    public void ShowWhatsNew()
    {
        if (whatsNew is not null) return;
        var view = whatsNew = new WhatsNewView(CloseWhatsNew);
        view.ZIndex = 60;
        Root.Children.Add(view);
    }

    void CloseWhatsNew()
    {
        if (whatsNew is null) return;
        Root.Children.Remove(whatsNew);
        whatsNew = null;
        WhatsNew.Seen();
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (picker is not null && e.Key == Key.Escape && ConfirmLayer.IsVisible)
        {
            TurnDown();
            e.Handled = true;
            return;
        }
        if (picker is not null || agreement is not null) return;
        if (Playing is { } player)
        {
            player.HandleKey(e);
            return;
        }
        if (whatsNew is not null)
        {
            if (e.Key == Key.Escape) { CloseWhatsNew(); e.Handled = true; }
            return;
        }
        if (e.Key == Key.Escape || (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt) || e.Key == Key.BrowserBack)
        {
            if (FocusManager?.GetFocusedElement() is TextBox && e.Key == Key.Left) return;
            GoBack();
            e.Handled = true;
        }
    }

    // ── Library state ───────────────────────────────────────────────────────

    public void ChangeSettings(AppSettings next)
    {
        var themeChanged = next.ThemeMode != Settings.ThemeMode;
        if (next.Accent != Settings.Accent) Watchly.Theme.SetAccent(next.Accent);
        if (next.Amoled != Settings.Amoled) Watchly.Theme.SetAmoled(next.Amoled);
        Watchly.Theme.SetTint(next.TintPages);
        var languageChanged = (next.Language ?? "") != (Settings.Language ?? "");
        var limitsChanged = next.MaxDownloadKbps != Settings.MaxDownloadKbps || next.MaxUploadKbps != Settings.MaxUploadKbps;
        Settings = next;
        next.Save();
        if (themeChanged) Watchly.Theme.Apply(next.ThemeMode);
        if (languageChanged)
        {
            I18n.Use(next.Language ?? "");
            Words.Again(this);
        }
        if (limitsChanged && TorrentEngine.Started) _ = TorrentEngine.Instance.ApplyLimits(next);
        ShowActions();
        SettingsChanged?.Invoke();
    }

    public void ToggleSaved(Title title, string list)
    {
        var adding = list == "later" ? !Saved.InMyList(SavedList, title.Imdb) : !Saved.OnList(SavedList, title.Imdb, list);
        if (adding || Saved.OnList(SavedList, title.Imdb, list)) SavedList = Saved.Toggle(title, list);
        if (list == "later")
        {
            Stremio.SetInLibrary(title, adding);
            Nuvio.SetInLibrary(title, adding);
        }
    }

    /// <summary>
    /// How far through each episode you are, by episode id. <paramref name="show"/> owns <paramref name="episodes"/>: what the
    /// accounts and the Watched tick have, by season and number, goes under that episode's own id, whatever its addon calls it.
    /// </summary>
    public Dictionary<string, double> EpisodeProgress(List<Episode>? episodes = null, string? show = null)
    {
        string IdOf(string imdb, int s, int e) =>
            (imdb == show ? episodes?.FirstOrDefault(x => x.Season == s && x.Number == e)?.Id : null) ?? $"{imdb}:{s}:{e}";
        var @out = new Dictionary<string, double>();
        var when = new Dictionary<string, long>();
        void Record(string id, double? position, double? duration, long at = 0)
        {
            if (duration is not > 0 || position is not > 0) return;
            if (when.TryGetValue(id, out var seen) && seen > at) return;
            when[id] = at;
            @out[id] = Math.Min(100, position.Value / duration.Value * 100);
        }
        foreach (var (id, uri) in Links)
        {
            var entry = HistoryList.FirstOrDefault(h => h.Uri == uri);
            if (entry?.LastFileIndex is not int index || History.NamesItself(entry, index, episodes)) continue;
            Record(id, entry.PositionOf(index), entry.DurationOf(index), entry.PlayedAt(index));
        }
        foreach (var entry in HistoryList.Where(h => h.Kind == "tv" && h.Imdb is not null))
        {
            foreach (var file in entry.Files ?? new())
            {
                var i = episodes is { Count: > 0 } && episodes[0].Id.StartsWith(entry.Imdb + ":") ? Meta.IndexOfEpisode(episodes, file.Name, file.Path) : -1;
                if (i >= 0)
                {
                    Record(episodes![i].Id, entry.PositionOf(file.Index), entry.DurationOf(file.Index), entry.PlayedAt(file.Index));
                    continue;
                }
                var at = Search.ParseEpisode(file.Name);
                if (at is null) continue;
                Record($"{entry.Imdb}:{at.Value.Season}:{at.Value.Episode}", entry.PositionOf(file.Index), entry.DurationOf(file.Index), entry.PlayedAt(file.Index));
            }
        }
        // Watched on an account, or ticked here, beats a part-play here (core episodeProgress takes the furthest):
        // else ticking an episode left half-way never showed.
        var stremio = Trackers.Everywhere;
        foreach (var (imdb, eps) in stremio.Episodes)
            foreach (var (s, e) in eps)
            {
                var id = IdOf(imdb, s, e);
                @out[id] = 100;
                when[id] = long.MaxValue;
            }
        foreach (var p in stremio.Paused)
            if (p.Ep is { } ep && p.Progress > 0) Record(IdOf(p.Imdb, ep.Season, ep.Episode), p.Progress, 100);
        return @out;
    }

    public (double Position, double Duration)? FilmProgress(string imdb)
    {
        foreach (var entry in HistoryList.OrderByDescending(h => h.LastPlayed))
        {
            if (entry.Imdb != imdb || entry.LastFileIndex is not int index) continue;
            if (entry.DurationOf(index) is double duration && duration > 0) return (entry.PositionOf(index) ?? 0, duration);
        }
        return null;
    }

    readonly HashSet<string> triedArt = new();

    async Task BackfillPosters()
    {
        foreach (var h in HistoryList.ToList())
        {
            if (History.IsRemote(h.Poster)) continue;
            var book = SavedList.FirstOrDefault(s => (h.Imdb is not null && s.Imdb == h.Imdb) || (h.TitleName is not null && s.Title == h.TitleName));
            if (book?.Poster is null) continue;
            History.Patch(h.Uri, x => x with { Poster = book.Poster, Imdb = x.Imdb ?? book.Imdb, Kind = x.Kind ?? book.Kind, TitleName = x.TitleName ?? book.Title });
        }
        foreach (var target in HistoryList.Where(h => !History.IsRemote(h.Poster) && triedArt.Add(h.Uri)).Take(12).ToList())
        {
            var found = target.Imdb is not null
                ? await Meta.LoadTitle(target.Imdb, target.Kind ?? "movie")
                : await Meta.ResolveTitle(target.TorrentName ?? target.Title);
            if (found?.Poster is null) continue;
            History.Patch(target.Uri, x => x with { Imdb = found.Imdb, Kind = found.Kind, Poster = found.Poster, TitleName = found.Name });
        }
    }

    // ── Opening a torrent ───────────────────────────────────────────────────

    CancellationTokenSource? opening;
    string? torrentMode = "stream";

    public bool IsOpening => opening is not null;

    void SetOpening(CancellationTokenSource? cts, string text = "Reading torrent…")
    {
        opening = cts;
        BusyText.Text = text;
        var show = cts is not null;
        if (show && !BusyCard.IsVisible) Motion.Enter(BusyCard, 12, 0, Motion.Fast);
        BusyCard.IsVisible = show;
        OpeningChanged?.Invoke();
    }

    void StopOpening()
    {
        if (opening is null) return;
        opening.Cancel();
        SetOpening(null);
    }

    public void Reveal()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void Incoming(string source)
    {
        Reveal();
        if (Who is null) waitingToOpen = source;
        else OpenIncoming(source);
    }

    void OpenIncoming(string source)
    {
        if (AniList.IsSignIn(source))
        {
            if (AniList.SignIn(source)) Toast("Signing in to AniList…");
            else Toast("That code ran out — sign in again for a new one.", true);
            return;
        }
        if (KidsMode.On) { Toast("A kids profile can't open torrents or addons from other apps.", true); return; }
        if (source.StartsWith("watchly://party", StringComparison.OrdinalIgnoreCase))
        {
            if (!Party.Enabled) { Toast("This build of Watchly has no watch party.", true); return; }
            if (!Settings.PartyOn) { Toast("Watch party is turned off — turn it on in Settings → Watch party.", true); return; }
            if (Party.ParseInvite(source) is not { } invite) { Toast("That watch party link is incomplete.", true); return; }
            // The film on screen would hide what this asks. Left first: leaving it leaves its party. A link to that very party changes nothing.
            if (invite.Id != Party.Room?.Id) Playing?.RequestExit();
            Party.Join(source);
            Toast("Joining the watch party…");
            return;
        }
        Playing?.RequestExit();
        if (source.StartsWith("stremio://", StringComparison.OrdinalIgnoreCase))
        {
            Confirm("Add this addon?", $"{AddonHost(source) ?? "This addon"}. Only add addons you trust: it chooses what you are offered to play.",
                "Add", () => _ = InstallAddon(source), "puzzle", destructive: false);
            return;
        }
        torrentMode = null;
        _ = OpenUri(source, new OpenOptions());
    }

    Room? followed;
    bool joinedFollowed;
    string? openedFile;
    JoinPartyView? joinView;

    void FollowParty()
    {
        ShowRejoin();
        var r = Party.Room;
        if (ReferenceEquals(r, followed)) return;
        if (followed is { } old)
        {
            old.State -= OnPartyState;
            old.Ended -= OnPartyEnded;
            old.Changed -= OnFollowedChanged;
        }
        followed = r is { Leader: false } ? r : null;
        joinedFollowed = followed?.Accepted == true;
        openedFile = null;
        CloseJoin();
        if (followed is null) return;
        followed.State += OnPartyState;
        followed.Ended += OnPartyEnded;
        followed.Changed += OnFollowedChanged;
        if (joinedFollowed) return;
        joinView = new JoinPartyView(followed, JoinNow, JoinOwn, () => Party.Leave()) { ZIndex = 150 };
        Root.Children.Add(joinView);
    }

    void CloseJoin()
    {
        if (joinView is null) return;
        Root.Children.Remove(joinView);
        joinView = null;
    }

    void JoinNow()
    {
        if (followed is not { LastState: { } s } r) return;
        joinedFollowed = true;
        r.Accepted = true;
        CloseJoin();
        OpenParty(s);
    }

    async void JoinOwn()
    {
        if (followed is not { LastState: { Media.Imdb: { } imdb } s } r) return;
        joinedFollowed = true;
        r.OwnSource = true;
        r.Accepted = true;
        CloseJoin();
        if (await Meta.LoadTitle(imdb, s.Media.Kind ?? "movie") is { } title) OpenTitle(title);
    }

    void OnPartyEnded() => Dispatcher.UIThread.Post(() =>
    {
        if (followed?.Accepted == true) Party.Leave(ended: true);
    });

    void OnFollowedChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (followed is not { Over: true, Accepted: true } || openedFile is not null) return;
        Party.Leave(ended: true);
        Party.Forget();
        Toast("That watch party has closed.");
    });

    Border? rejoinBar;

    void ShowRejoin()
    {
        if (rejoinBar is not null) Root.Children.Remove(rejoinBar);
        rejoinBar = null;
        if (Party.Last is not { } last || Party.Room is not null || !Settings.PartyOn) return;
        var title = last.Leader ? "You ended your watch party" : last.Ended ? "The watch party has ended" : "You left the watch party";
        var hint = last.Leader ? "Reopen it — everyone's link still works" : "Rejoin to watch together again";
        TextBlock Words(string t, double size, byte alpha, FontWeight weight) => new() { Text = t, FontSize = size, FontWeight = weight, Foreground = new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)) };
        var go = Ui.Button(new Border
        {
            CornerRadius = new CornerRadius(17), Padding = new Thickness(16, 8, 16, 8), Background = new SolidColorBrush(Color.FromRgb(0xe5, 0x09, 0x14)),
            Child = Words(last.Leader ? "Reopen" : "Rejoin", 13, 255, FontWeight.Bold),
        }, Party.Rejoin, "Bare", last.Leader ? "Reopen the party" : "Rejoin the party");
        var forget = Ui.Button(new Border { Padding = new Thickness(10, 8, 6, 8), Child = Words("✕", 14, 0xb0, FontWeight.Normal) }, Party.Forget, "Bare", "Dismiss");
        var row = new DockPanel();
        DockPanel.SetDock(forget, Dock.Right);
        DockPanel.SetDock(go, Dock.Right);
        row.Children.Add(forget);
        row.Children.Add(go);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), Children = { Words(title, 14, 255, FontWeight.SemiBold), Words(hint, 12, 0xa6, FontWeight.Normal) } });
        rejoinBar = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 8, 8, 8), MinWidth = 420,
            Background = new SolidColorBrush(Color.FromArgb(0xf2, 0x1a, 0x1a, 0x1e)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 28),
            BoxShadow = BoxShadows.Parse("0 4 20 0 #80000000"), ZIndex = 160,
            Child = row,
        };
        Root.Children.Add(rejoinBar);
    }

    void OnPartyState(PartyState s) => Dispatcher.UIThread.Post(() =>
    {
        if (followed is not { } r) return;
        if (!joinedFollowed)
        {
            joinView?.Update(s);
            return;
        }
        if (r.OwnSource || s.Media.File == openedFile) return;
        OpenParty(r.LastState ?? s);
    });

    void OpenParty(PartyState s)
    {
        openedFile = s.Media.File;
        torrentMode = "stream";
        _ = OpenUri(s.Media.Uri, new OpenOptions { Auto = "best", FileName = s.Media.File, Imdb = s.Media.Imdb, Kind = s.Media.Kind, Poster = s.Media.Poster, TitleName = s.Media.Title, KeepProgress = true });
    }

    static string? AddonHost(string link)
    {
        var s = link.Trim();
        if (s.StartsWith("stremio://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s["stremio://".Length..];
        return Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : null;
    }

    async Task InstallAddon(string link)
    {
        try
        {
            var added = await Addons.Add(link);
            Toast($"Added {added.Name} — see the Addons tab");
        }
        catch (Exception e)
        {
            Toast(e.Message, true);
            if (e is NeedsSetup needs) Ui.Open(needs.Page);
        }
    }

    void OnDropSource(object? sender, DragEventArgs e)
    {
        if (agreement is not null) return;
#pragma warning disable CS0618
        var source = e.Data.GetFiles()?.Select(f => f.Path.LocalPath).FirstOrDefault(p => p.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            ?? e.Data.GetText();
#pragma warning restore CS0618
        if (source is not null && TitleText.IsTorrentSource(source.Trim())) OpenIncoming(source.Trim());
    }

    public Task<string?> StreamUri(string uri, OpenOptions opts)
    {
        torrentMode = "stream";
        return OpenUri(uri, opts);
    }

    public Task<string?> StreamHit(Hit hit, OpenOptions opts)
    {
        if (!hit.External) return StreamUri(hit.Uri, opts with { Name = hit.Name, Quality = hit.Quality, Group = hit.Group, FileIdx = hit.FileIdx, Headers = hit.Headers, AddonUrl = hit.Direct && hit.AddonUrl.Length > 0 ? hit.AddonUrl : null });
        Ui.Open(hit.Uri);
        return Task.FromResult<string?>(null);
    }

    public async Task<string?> OpenUri(string uri, OpenOptions opts)
    {
        var ok = await Open(new HistoryItem
        {
            Uri = uri,
            Title = opts.Name ?? TitleText.TitleOf(uri),
            At = Store.Now,
            Imdb = opts.Imdb,
            Kind = opts.Kind,
            Poster = opts.Poster,
            TitleName = opts.TitleName,
            Addon = opts.AddonUrl,
            Headers = opts.Headers,
            Quality = opts.Quality,
            Group = opts.Group,
        }, null, opts);
        return ok ? uri : null;
    }

    async Task<bool> Open(HistoryItem next, int? fileIndex, OpenOptions opts)
    {
        opening?.Cancel();
        playTurn++;
        HistoryList = History.Put(next with { At = Store.Now });
        var fresh = HistoryList.First(h => h.Uri == next.Uri);
        if (Search.IsDirectLink(fresh.Uri))
        {
            if (Search.LinkHash(fresh.Uri) is { } hash && !Addons.StillServes(fresh.Uri, fresh.Addon))
            {
                var name = fresh.TorrentName ?? fresh.Title;
                Toast("The addon behind that link was removed — streaming the same release from peers.");
                return await Open(new HistoryItem
                {
                    Uri = Search.MagnetOf(hash, name),
                    Title = name,
                    At = Store.Now,
                    Imdb = fresh.Imdb,
                    Kind = fresh.Kind,
                    Poster = fresh.Poster,
                    TitleName = fresh.TitleName,
                }, null, opts with
                {
                    Auto = Search.ParseEpisode(name) is { } at ? Search.EpisodeTag(at.Season, at.Episode) : "best",
                    FileName = name,
                    Headers = null,
                    AddonUrl = null,
                });
            }
            await PlayLink(fresh, opts.KeepProgress);
            return true;
        }

        var cts = new CancellationTokenSource();
        SetOpening(cts);
        Torrent torrent;
        TorrentMeta meta;
        try
        {
            var uri = Settings.AddTrackers ? TitleText.WithTrackers(fresh.Uri) : fresh.Uri;
            (torrent, meta) = await TorrentEngine.Instance.Inspect(uri, TimeSpan.FromSeconds(60), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception e)
        {
            if (opening == cts) Toast(e.GetBaseException().Message, true);
            return false;
        }
        finally
        {
            if (opening == cts) SetOpening(null);
        }
        if (cts.IsCancellationRequested) return false;

        HistoryList = History.Patch(fresh.Uri, x => History.WithFiles(x, meta));

        if (fileIndex is int index)
        {
            await Play(fresh.Uri, torrent, meta, History.IndexNow(fresh, meta.Files, index), opts.KeepProgress);
            return true;
        }

        if (opts.Auto is not null)
        {
            var indices = opts.Season is not null ? Pick.SeasonFiles(meta.Files, opts.Season) : null;
            var named = opts.FileName is { } wanted ? meta.Files.FirstOrDefault(x => x.IsVideo && x.Name == wanted) : null;
            var chosen = indices is { Count: > 0 } ? indices[0] : named is not null ? named.Index : Pick.PickEpisodeFile(meta.Files, opts.Auto == "best" ? null : opts.Auto, opts.FileIdx);
            if (chosen is int pick)
            {
                await Play(fresh.Uri, torrent, meta, pick, opts.KeepProgress);
                return true;
            }
        }

        var item = HistoryList.First(h => h.Uri == fresh.Uri);
        if (torrentMode is null)
        {
            ModePickerView? modes = null;
            modes = new ModePickerView(meta,
                stream: () => { CloseLayer(modes!); torrentMode = "stream"; ShowFiles(item, torrent, meta, "stream"); },
                download: () => { CloseLayer(modes!); torrentMode = "download"; ShowFiles(item, torrent, meta, "download"); },
                cancel: () => { CloseLayer(modes!); torrentMode = "stream"; });
            PushLayer(modes);
        }
        else
        {
            ShowFiles(item, torrent, meta, torrentMode);
        }
        return true;
    }

    void ShowFiles(HistoryItem item, Torrent torrent, TorrentMeta meta, string mode)
    {
        FilesView? view = null;
        DownloadJob Job(List<int> indices) => new()
        {
            Uri = item.Uri,
            FileIndices = indices,
            QueueIndices = indices,
            Title = meta.Name,
            TitleName = item.TitleName,
            Poster = item.Poster,
            Imdb = item.Imdb,
            Kind = item.Kind,
        };
        view = new FilesView(meta, mode,
            play: file =>
            {
                if (mode == "download") { CloseLayer(view!); BeginDownload(Job(new() { file.Index })); return; }
                CloseLayer(view!);
                _ = Play(item.Uri, torrent, meta, file.Index, false);
            },
            download: file => { CloseLayer(view!); BeginDownload(Job(new() { file.Index })); },
            downloadAll: () =>
            {
                var indices = Pick.SeasonFiles(meta.Files);
                if (indices.Count == 0) return;
                CloseLayer(view!);
                BeginDownload(Job(indices));
            },
            back: () => { CloseLayer(view!); torrentMode = "stream"; });
        PushLayer(view);
    }

    // ── Playing ─────────────────────────────────────────────────────────────

    public void PlayFile(HistoryItem target, int index)
    {
        var book = SavedList.FirstOrDefault(s => s.Imdb is not null && s.Imdb == target.Imdb);
        var kin = HistoryList.FirstOrDefault(h => h.Uri != target.Uri && h.Imdb == target.Imdb && h.Poster is not null);
        torrentMode = "stream";
        _ = Open(target with
        {
            Poster = History.RemoteArt(target.Poster, kin?.Poster, book?.Poster),
            Imdb = target.Imdb ?? book?.Imdb,
            Kind = target.Kind ?? book?.Kind,
            TitleName = target.TitleName ?? book?.Title,
        }, index, new OpenOptions());
    }

    public async void OpenItem(HistoryItem target)
    {
        var mine = LookUp();
        var found = target.Imdb is not null
            ? await Meta.LoadTitle(target.Imdb, target.Kind ?? "movie") ?? await Meta.ResolveTitle(target.TorrentName ?? target.Title)
            : await Meta.ResolveTitle(target.TorrentName ?? target.Title);
        if (mine != LookedUp) return;
        if (found is not null)
        {
            OpenTitle(found);
            if (target.Imdb != found.Imdb || target.Poster is null)
                History.Patch(target.Uri, x => x with { Imdb = found.Imdb, Kind = found.Kind, Poster = found.Poster ?? x.Poster, TitleName = found.Name });
            return;
        }
        torrentMode = "stream";
        _ = Open(target, target.LastFileIndex, new OpenOptions { Auto = "best" });
    }

    /// <summary><paramref name="torbox"/> false goes straight to the swarm: TorBox already failed this file.</summary>
    async Task Play(string uri, Torrent torrent, TorrentMeta meta, int index, bool startOver, bool torbox = true)
    {
        var turn = ++playTurn;
        StopOpening();
        var detail = DetailOf(uri);
        string? remote = null;
        if (torbox && TorBox.On && TorBox.HashOf(uri) is not null)
        {
            Toast("Checking TorBox…");
            try { remote = await TorBox.Link(uri, meta.Files[index].Path, meta.Files[index].Size); }
            catch (Exception e) { Toast($"TorBox: {e.Message.TrimEnd('.')} — streaming from peers instead.", true); }
            // Something else was started while TorBox was asked: it isn't cut off by this.
            if (turn != playTurn) return;
        }
        var stored = HistoryList.FirstOrDefault(h => h.Uri == uri) ?? new HistoryItem { Uri = uri, Title = meta.Name };
        var file = meta.Files[index];
        var resumeAt = startOver ? 0 : ResumeSpot(stored with { Imdb = detail?.Imdb ?? stored.Imdb, TitleName = stored.TitleName ?? detail?.Name }, index, file.Name, detail);
        var hooks = ChangeHooks(stored, detail, file.Name);
        var request = new PlaybackRequest
        {
            Title = file.Name,
            MetaTitle = detail?.Name ?? stored.TitleName,
            Imdb = detail?.Imdb ?? stored.Imdb,
            Kind = detail?.Kind ?? stored.Kind,
            ResumeAt = resumeAt,
            Torrent = torrent,
            FileIndex = index,
            HistoryUri = uri,
            SavedSubs = stored.Subtitles?.GetValueOrDefault(index) ?? new(),
            Next = UpNext(stored, torrent, meta, index, detail),
            Previous = Pick.NextEpisode(meta.Files, index, -1) is { } before ? () => PlaySibling(uri, torrent, meta, before.Index) : null,
            GoEpisode = (show, ep) => GoTo(show, ep, stored, torrent, meta),
            Streams = hooks.Streams,
            ChangeStream = hooks.Change,
            Remote = remote,
        };
        var player = OpenPlayer(request);
        player.TorBoxFailed += (seconds, why) =>
        {
            if (seconds > 0) SavePosition(uri, index, seconds);
            Toast(why, true);
            _ = Play(uri, torrent, meta, index, false, torbox: false);
        };
    }

    async Task PlayLink(HistoryItem target, bool startOver)
    {
        // A media server's gets its token here, and nowhere it is kept. Plex is looked for first, which can take a moment.
        var turn = playTurn;
        var link = await MediaServers.Signed(target.Uri);
        if (turn != playTurn) return;
        var detail = DetailOf(target.Uri);
        var name = target.TorrentName ?? target.Title;
        var file = new TorrentFileInfo { Index = 0, Name = name, Path = name, IsVideo = true };
        HistoryList = History.Patch(target.Uri, x => x with { TorrentName = name, LastFileIndex = 0, Files = new() { file } });
        var stored = HistoryList.FirstOrDefault(h => h.Uri == target.Uri) ?? target;
        var resumeAt = startOver ? 0 : ResumeSpot(stored with { Imdb = detail?.Imdb ?? stored.Imdb, TitleName = stored.TitleName ?? detail?.Name }, 0, name, detail);
        var linkHooks = ChangeHooks(stored, detail, name);
        OpenPlayer(new PlaybackRequest
        {
            Title = name,
            MetaTitle = detail?.Name ?? stored.TitleName,
            Imdb = detail?.Imdb ?? stored.Imdb,
            Kind = detail?.Kind ?? stored.Kind,
            ResumeAt = resumeAt,
            FileIndex = 0,
            HistoryUri = target.Uri,
            SavedSubs = stored.Subtitles?.GetValueOrDefault(0) ?? new(),
            Next = UpNext(stored, null, new TorrentMeta(name, new() { file }), 0, detail),
            GoEpisode = FindEpisode,
            Streams = linkHooks.Streams,
            ChangeStream = linkHooks.Change,
            Link = link,
            Headers = target.Headers,
        });
    }

    (Func<CancellationToken, Task<List<Hit>>>? Streams, Func<Hit, Task>? Change) ChangeHooks(HistoryItem stored, Title? detail, string fileName)
    {
        var imdb = detail?.Imdb ?? stored.Imdb;
        if (string.IsNullOrEmpty(imdb)) return (null, null);
        var kind = detail?.Kind ?? stored.Kind ?? (Search.ParseEpisode(fileName) is not null ? "tv" : "movie");
        Task<Title?>? looked = null;
        Task<Title?> TitleOf() => detail is not null ? Task.FromResult<Title?>(detail) : looked ??= Meta.LoadTitle(imdb, kind);
        return (
            async ct => await TitleOf() is { } t ? await StreamsOf(t, fileName, ct) : new List<Hit>(),
            async hit =>
            {
                if (await TitleOf() is { } t) await StreamHit(hit, ChangeOptions(t, fileName));
            });
    }

    const long SpotSlackMs = 30_000;

    double ResumeSpot(HistoryItem target, int index, string fileName, Title? detail)
    {
        if (History.ResumeAt(HistoryList, target, index, fileName) is not double here) return FromStremio(target.Imdb, detail, fileName);
        var there = target.Imdb is { } imdb && EpisodeOf(detail, fileName, out var ep) ? Trackers.Synced.Paused.FirstOrDefault(p => p.Imdb == imdb && p.Ep == ep) : null;
        return there is { Seconds: double seconds } && there.LeftAt > target.PlayedAt(index) + SpotSlackMs ? seconds : here;
    }

    static bool EpisodeOf(Title? detail, string fileName, out (int, int)? ep)
    {
        ep = null;
        if (detail is null || detail.Kind == "movie") return detail is not null;
        var i = Meta.IndexOfEpisode(detail.Episodes, fileName, fileName);
        ep = i >= 0 ? (detail.Episodes[i].Season, detail.Episodes[i].Number) : Search.ParseEpisode(fileName);
        return ep is not null;
    }

    static double FromStremio(string? imdb, Title? detail, string fileName)
    {
        if (imdb is null || !EpisodeOf(detail, fileName, out var ep)) return 0;
        if (Trackers.Synced.PausedSeconds(imdb, ep) is double seconds) return seconds;
        return Trackers.Synced.PausedAt(imdb, ep) is double percent ? (detail?.RuntimeMinutes ?? 0) * 60 * percent / 100 : 0;
    }

    /// <summary>Another episode of the torrent playing: from where it was left, or from the top once watched through (mobile playSibling).</summary>
    Task PlaySibling(string uri, Torrent torrent, TorrentMeta meta, int index) =>
        Play(uri, torrent, meta, index, HistoryList.FirstOrDefault(h => h.Uri == uri)?.ResumeRatio(index) * 100 >= EpisodeLinks.Watched);

    (string Name, Func<Task> Go)? UpNext(HistoryItem stored, Torrent? torrent, TorrentMeta meta, int index, Title? detail)
    {
        if (torrent is not null && Pick.NextEpisode(meta.Files, index) is { } following)
            return (following.Name, () => PlaySibling(stored.Uri, torrent, meta, following.Index));
        if (detail is not { Kind: "tv" }) return null;
        var list = detail.Episodes;
        var i = Meta.IndexOfEpisode(list, meta.Files[index].Name, meta.Files[index].Path);
        if (i < 0 || i + 1 >= list.Count) return null;
        var next = list[i + 1];
        // Not out yet: there is nothing to find, and the button said there was.
        if (!Upcoming.IsOut(next)) return null;
        return ($"{Search.EpisodeTag(next.Season, next.Number)} · {next.Name}", () => FindEpisode(detail, next));
    }

    static Episode? EpisodeIn(Title detail, string fileName) =>
        EpisodeOf(detail, fileName, out var ep) && ep is { } at ? detail.Episodes.FirstOrDefault(e => e.Season == at.Item1 && e.Number == at.Item2) : null;

    static Task<List<Hit>> StreamsOf(Title detail, string fileName, CancellationToken ct) => EpisodeIn(detail, fileName) is { } ep
        ? Search.SearchEpisode(ep.Id, detail.Name, ep.Season, null, detail.StremioType, detail)
        : Search.SearchStreams(detail.Name, ct, detail.Imdb, type: detail.StremioType);

    static OpenOptions ChangeOptions(Title detail, string fileName) => new()
    {
        Auto = EpisodeIn(detail, fileName) is { } ep ? Search.PickTag(ep.Season, ep.Number, Meta.AbsoluteNumber(detail.Episodes, ep.Season, ep.Number)) : "best",
        Imdb = detail.Imdb,
        Kind = detail.Kind,
        Poster = detail.Poster,
        TitleName = detail.Name,
    };

    async Task FindEpisode(Title show, Episode ep)
    {
        var tag = Search.EpisodeTag(ep.Season, ep.Number);
        var turn = playTurn;
        var hits = await Search.SearchEpisode(ep.Id, show.Name, ep.Season, type: show.StremioType, title: show);
        if (turn != playTurn) return;
        if (hits.Count == 0)
        {
            Toast(SourceRules.NoneFor(tag), true);
            return;
        }
        var local = await StreamHit(hits[0], new OpenOptions
        {
            Auto = Search.PickTag(ep.Season, ep.Number, Meta.AbsoluteNumber(show.Episodes, ep.Season, ep.Number)),
            KeepProgress = true,
            Imdb = show.Imdb,
            Kind = show.Kind,
            Poster = show.Poster,
            TitleName = show.Name,
        });
        if (local is not null) Links = EpisodeLinks.Link(ep.Id, local);
    }

    Task GoTo(Title show, Episode ep, HistoryItem stored, Torrent? torrent, TorrentMeta meta)
    {
        var at = show.Episodes.FindIndex(e => e.Id == ep.Id);
        if (torrent is null || meta.Files.Where(f => f.IsVideo && Meta.IndexOfEpisode(show.Episodes, f.Name, f.Path) == at).MaxBy(f => f.Size) is not { } file)
            return FindEpisode(show, ep);
        return Play(stored.Uri, torrent, meta, file.Index, true);
    }

    public void PlayLocal(string path, string title) =>
        OpenPlayer(new PlaybackRequest { Title = title, LocalPath = path });

    public bool PlayerOpen => PlayerHost.IsVisible;

    /// <summary>Goes up with everything started: what was still being looked up for an earlier one gives way.</summary>
    int playTurn;

    PlayerView OpenPlayer(PlaybackRequest request)
    {
        playTurn++;
        LookUp();
        StopOpening();
        if (PlayerHost.Content is PlayerView old) Retire(old);
        PlayerHost.IsVisible = true;
        var player = new PlayerView(request);
        player.Exited += async () =>
        {
            PauseOnStremio(request);
            if (PlayerHost.Content == player) PlayerHost.IsVisible = false;
            Layers.IsVisible = true;
            TabDock.IsVisible = true;
            ShowTopLayerOnly();
            LibraryChanged?.Invoke();
            await player.Closed;
            if (PlayerHost.Content == player) PlayerHost.Content = null;
        };
        Tabs.IsVisible = Layers.IsVisible = TabDock.IsVisible = false;
        PlayerHost.Content = player;
        return player;
    }

    /// <summary>
    /// The next film gets a host of its own while the last one closes: the last one's video window stays, hidden, until
    /// libVLC has let go of it, as on the way out. Replaced at once, it was taken away while still drawn into.
    /// </summary>
    async void Retire(PlayerView old)
    {
        var host = PlayerHost;
        PlayerHost = NewPlayerHost();
        Root.Children.Add(PlayerHost);
        var closed = old.Shutdown();
        host.IsVisible = false;
        await closed;
        host.Content = null;
        Root.Children.Remove(host);
    }

    public void AfterRestore()
    {
        Settings = AppSettings.Load().ForProfile();
        HistoryList = History.Load();
        SavedList = Saved.Load();
        Links = EpisodeLinks.Load();
        Marks.Load();
        Watchly.Theme.Apply(Settings.ThemeMode);
        Watchly.Theme.SetAmoled(Settings.Amoled);
        Watchly.Theme.SetAccent(Settings.Accent);
        Watchly.Theme.SetTint(Settings.TintPages);
        LibraryChanged?.Invoke();
        SettingsChanged?.Invoke();
        RefreshNotificationsBadge();
    }

    public void SavePosition(string uri, int index, double seconds, double? byteAt = null)
    {
        var key = $"{uri}#{index}";
        // Its spot was forgotten — unticked, removed, cleared: played from there, it counts and is sent again.
        if (HistoryList.FirstOrDefault(h => h.Uri == uri)?.PositionOf(index) is null)
        {
            credited.Remove(key);
            stremioMarked.Remove(key);
        }
        HistoryList = History.SetPosition(uri, index, seconds, byteAt);
        var item = HistoryList.FirstOrDefault(h => h.Uri == uri);
        if (item is not null && credited.TryGetValue(key, out var was) && seconds - was is > 0 and <= 30) WatchLog.Add(item, seconds - was, HistoryList);
        credited[key] = seconds;
        var of = item?.DurationOf(index);
        if (item is null || of is not > 0 || seconds / of.Value < Stremio.WatchedAt || !stremioMarked.Add(key)) return;
        if (EpisodeOf(item, index) is var (ok, ep) && ok)
        {
            Stremio.Watched(item, ep);
            Nuvio.Watched(item, ep);
            foreach (var tracker in Trackers.All) tracker.Finished(item, ep);
            AniList.Finished(item, ep);
            if (ep is null && item.Imdb is { } film && Saved.InMyList(SavedList, film))
                ToggleSaved(new Title { Imdb = film, Kind = "movie", Name = item.Title, Poster = item.Poster }, "later");
        }
    }

    readonly Dictionary<string, double> credited = new();
    readonly HashSet<string> stremioMarked = new();

    (bool Ok, (int, int)? Ep) EpisodeOf(HistoryItem item, int index)
    {
        if (item.Kind == "movie") return (true, null);
        var name = item.Files?.FirstOrDefault(f => f.Index == index)?.Name;
        if (Search.ParseEpisode(name) is { } ep) return (true, ep);
        return PlayedAs(item, index) is { } played ? (true, played) : (false, null);
    }

    public void ForgetPlays(string imdb, IReadOnlyCollection<(int, int)?> eps)
    {
        foreach (var item in HistoryList.Where(h => h.Imdb == imdb && h.Positions is { Count: > 0 }).ToList())
        {
            var keep = item.Positions!.Where(p => !eps.Contains(null) && EpisodeOf(item, p.Key) is var (ok, e) && !(ok && eps.Contains(e))).ToDictionary(p => p.Key, p => p.Value);
            if (keep.Count != item.Positions!.Count) HistoryList = History.Patch(item.Uri, x => x with { Positions = keep });
        }
    }

    List<(HistoryItem, (int, int)?)> SeenThrough() =>
        HistoryList.SelectMany(item => (item.Positions ?? new()).Where(p => item.DurationOf(p.Key) is > 0 and var of && p.Value / of >= Stremio.WatchedAt)
            .Select(p => EpisodeOf(item, p.Key)).Where(e => e.Ok).Select(e => (item, e.Ep)))
            .Concat(Marks.Library.Films.Select(f => (new HistoryItem { Imdb = f, Kind = "movie" }, ((int, int)?)null)))
            .Concat(Marks.Library.Episodes.SelectMany(p => p.Value.Select(e => (new HistoryItem { Imdb = p.Key, Kind = "tv" }, ((int, int)?)e))))
            .ToList();

    public (int, int)? PlayedAs(HistoryItem item, int index)
    {
        if ((item.Files?.Count ?? 0) > 1 && item.LastFileIndex != index) return null;
        var id = Links.FirstOrDefault(l => l.Value == item.Uri).Key;
        var parts = id?.Split(':');
        return parts is { Length: >= 3 } && int.TryParse(parts[^2], out var s) && int.TryParse(parts[^1], out var e) ? (s, e) : null;
    }

    void PauseOnStremio(PlaybackRequest request)
    {
        if (request.HistoryUri is not { } uri || HistoryList.FirstOrDefault(h => h.Uri == uri) is not { } item) return;
        var index = request.FileIndex;
        var of = item.DurationOf(index);
        if (of is not > 0 || item.PositionOf(index) is not double at) return;
        var r = at / of.Value;
        if (r < 0.02 || r >= Stremio.WatchedAt) return;
        if (EpisodeOf(item, index) is var (ok, ep) && ok)
        {
            Stremio.Pause(item, ep, at, of.Value);
            Nuvio.Pause(item, ep, at, of.Value);
        }
    }

    public void SaveDuration(string uri, int index, double seconds) => HistoryList = History.SetDuration(uri, index, seconds);
    public void SaveSubs(string uri, int index, List<SavedSub> subs) => HistoryList = History.SetFileSubs(uri, index, subs);
    public void LinkEpisode(string id, string uri) => Links = EpisodeLinks.Link(id, uri);

    // ── Downloads ───────────────────────────────────────────────────────────

    public void BeginDownload(DownloadJob job)
    {
        foreach (var page in Layers.Children.OfType<Control>().ToList()) CloseLayer(page);
        ShowTab("downloads");
        if (Downloads.Instance.IsLive(job.Uri)) Toast("Added to the download already running");
        Downloads.Instance.Start(job);
    }

    public void DownloadFile(HistoryItem target, int index) => BeginDownload(new DownloadJob
    {
        Uri = target.Uri,
        FileIndices = new() { index },
        Title = target.Title,
        TitleName = target.TitleName,
        Poster = target.Poster,
        Imdb = target.Imdb,
        Kind = target.Kind,
    });

    public void DownloadSeason(HistoryItem target, List<int>? indices)
    {
        var list = indices is { Count: > 0 } ? indices : Pick.SeasonFiles(target.Files ?? new());
        if (list.Count == 0) return;
        BeginDownload(new DownloadJob
        {
            Uri = target.Uri,
            FileIndices = list,
            QueueIndices = list,
            Title = target.Title,
            TitleName = target.TitleName,
            Poster = target.Poster,
            Imdb = target.Imdb,
            Kind = target.Kind,
        });
    }

    // ── A new version ───────────────────────────────────────────────────────

    /// <summary>The floating card at the top while a new version waits, as on Windows; under the player.</summary>
    readonly ContentControl update = new() { Focusable = false, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0), ZIndex = 70 };

    /// <summary>The new AppImage or Mac app comes down in the browser: there is no installer here to hand over to, as on Windows.</summary>
    public void DownloadUpdate(AppRelease r)
    {
        Ui.Open(r.Url);
        Updates.Skip(r.Version); // the card goes; Settings still offers it
        Toast("Downloading in your browser. Then open the new file in place of this one.");
    }

    void ShowUpdate()
    {
        Grid.SetColumnSpan(update, 2);
        update.Content = null;
        if (Updates.Found is not { } r || Updates.Hidden) return;
        var words = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.Text("Update available", "Label", "Text", 15, FontWeight.SemiBold),
                Ui.Text($"Version {r.Version}  ·  {Format.Bytes(r.Size)}", "Meta", "Faint", 13),
            },
        };
        var later = Ui.Round("x", () => Updates.Skip(r.Version), "Muted", "Tint", 36, 18, "Not now");
        later.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(28, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { Ui.Action("Download", "download", () => DownloadUpdate(r), primary: true), later },
        };
        var card = Ui.Card(new DockPanel { Children = { words, buttons } }, "Surface", 14, new Thickness(16, 10, 12, 10));
        card.BoxShadow = BoxShadows.Parse("0 4 20 0 #59000000");
        update.Content = card;
    }

    // ── Feedback ────────────────────────────────────────────────────────────

    DispatcherTimer? toastTimer;
    int toastTurn;

    public void Toast(string message, bool bad = false)
    {
        var mine = ++toastTurn;
        ToastText.Text = message;
        ToastIcon.SetResourceReference(Glyph.ForegroundProperty, bad ? "Danger" : "Accent");
        if (!ToastBar.IsVisible) Motion.Enter(ToastBar, 14, 0, Motion.Fast);
        else Motion.Fade(ToastBar, 1, 80);
        ToastBar.IsVisible = true;
        toastTimer?.Stop();
        var timer = toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(bad ? 5 : 3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Motion.Fade(ToastBar, 0, Motion.Fast, () => { if (mine == toastTurn) { ToastBar.IsVisible = false; ToastBar.Opacity = 1; } });
        };
        timer.Start();
    }

    Action? confirmAction;
    Action? confirmCancel;

    public void Confirm(string title, string? message, string confirmLabel, Action onConfirm, string icon = "trash-2", bool destructive = true, Action? onCancel = null)
    {
        confirmCancel = onCancel;
        ConfirmTitle.Text = title;
        ConfirmMessage.Text = message ?? "";
        ConfirmMessage.IsVisible = !string.IsNullOrEmpty(message);
        ConfirmOk.Content = confirmLabel;
        ConfirmOk.Classes.Set("PillDanger", destructive);
        ConfirmOk.Classes.Set("PillAccent", !destructive);
        ConfirmIcon.Kind = icon;
        ConfirmIcon.SetResourceReference(Glyph.ForegroundProperty, destructive ? "Danger" : "Accent");
        ConfirmBadge.SetResourceReference(Border.BackgroundProperty, destructive ? "DangerSoft" : "AccentSoft");
        confirmAction = onConfirm;
        if (!ConfirmLayer.IsVisible)
        {
            Motion.Enter(ConfirmLayer, 0, 0, Motion.Fast);
            Motion.Pop(ConfirmCard);
        }
        ConfirmLayer.IsVisible = true;
    }

    void CloseConfirm()
    {
        ConfirmLayer.IsVisible = false;
        confirmAction = null;
        confirmCancel = null;
    }

    void TurnDown()
    {
        var cancel = confirmCancel;
        CloseConfirm();
        cancel?.Invoke();
    }

    public void AskClearHistory() => Confirm(
        "Clear watch history?",
        $"{HistoryList.Count} item(s) and their resume points will be deleted.",
        "Clear all",
        () => HistoryList = History.Clear());

    public void AskRemove(HistoryItem item)
    {
        var releases = HistoryList.Count(h => h.TitleKey == item.TitleKey);
        Confirm(
            "Remove from history?",
            releases > 1 ? $"{item.DisplayName} — and the {releases} releases it was played from" : item.TorrentName ?? item.Title,
            "Remove",
            () => HistoryList = History.DropTitle(item.TitleKey));
    }

    // ── Shutdown ────────────────────────────────────────────────────────────

    bool shuttingDown;

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (shuttingDown) return;
        e.Cancel = true;
        shuttingDown = true;
        Hide();
        App.LetGo();
        async Task Cleanup()
        {
            if (PlayerHost.Content is PlayerView player) await player.Shutdown();
            await Downloads.Instance.StopAll();
            if (TorrentEngine.Started) await TorrentEngine.Instance.Shutdown();
        }
        try { await Cleanup().WaitAsync(TimeSpan.FromSeconds(8)); } catch { }
        Close();
    }
}
