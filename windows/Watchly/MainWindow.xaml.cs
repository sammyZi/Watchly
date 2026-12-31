using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MonoTorrent;
using Watchly.Controls;
using Watchly.Core;
using Watchly.Engine;
using Watchly.Views;

namespace Watchly;

/// <summary>Commands any card anywhere can raise; the window handles them.</summary>
public static class Cmd
{
    public static readonly RoutedUICommand OpenTitle = new("Open title", nameof(OpenTitle), typeof(Cmd));
    public static readonly RoutedUICommand OpenShelf = new("Open shelf", nameof(OpenShelf), typeof(Cmd));
    public static readonly RoutedUICommand PlayResume = new("Continue watching", nameof(PlayResume), typeof(Cmd));
}

public sealed record OpenOptions
{
    /// <summary>Pick the file without asking: an SxxEyy tag, or "best" for the feature.</summary>
    public string? Auto { get; init; }
    /// <summary>Ignore the stored resume point.</summary>
    public bool KeepProgress { get; init; }
    public string? Imdb { get; init; }
    public string? Kind { get; init; }
    public string? Poster { get; init; }
    public string? TitleName { get; init; }
    public int? Season { get; init; }
    /// <summary>The stream's own name, when it knows one better than its link does.</summary>
    public string? Name { get; init; }
    /// <summary>The file the addon meant, for when the names can't pick one.</summary>
    public int? FileIdx { get; init; }
    /// <summary>What a link's server wants with every request (an addon's proxyHeaders).</summary>
    public Dictionary<string, string>? Headers { get; init; }
    /// <summary>The manifest link of the addon a debrid link came from, kept so Resume knows when it's gone.</summary>
    public string? AddonUrl { get; init; }
    /// <summary>The release's, for <see cref="HistoryItem.Quality"/> and <see cref="HistoryItem.Group"/>.</summary>
    public string? Quality { get; init; }
    public string? Group { get; init; }
    /// <summary>The file to play by its exact name, before any tag decides.</summary>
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
    /// <summary>TorBox's HTTPS link for this file; the torrent is the fallback when it fails.</summary>
    public string? Remote { get; init; }
    /// <summary>A link that plays as it is — an addon's debrid stream, a file on the viewer's own server.</summary>
    public string? Link { get; init; }
    /// <summary>What <see cref="Link"/>'s server wants with every request.</summary>
    public Dictionary<string, string>? Headers { get; init; }
    public (string Name, Func<Task> Go)? Next { get; init; }
    /// <summary>Plays the episode before this one, where the same torrent holds it.</summary>
    public Func<Task>? Previous { get; init; }
    /// <summary>Plays another episode of the show, picked from the player's list.</summary>
    public Func<Title, Episode, Task>? GoEpisode { get; init; }
    /// <summary>Change stream: the title's releases, found as its page finds them (this episode's, for a series).</summary>
    public Func<CancellationToken, Task<List<Hit>>>? Streams { get; init; }
    /// <summary>Play one of those instead, from the spot this one leaves (one spot per title: ResumeSpot).</summary>
    public Func<Hit, Task>? ChangeStream { get; init; }
}

/// <summary>
/// The shell — what src/App.tsx's ShellApp is on the phone: tabs, the pages over
/// them, and the flow from a picked release to a playing file or a download.
/// </summary>
public partial class MainWindow : Window
{
    public static MainWindow Shell { get; private set; } = null!;

    public AppSettings Settings { get; private set; } = AppSettings.Load();
    public List<HistoryItem> HistoryList { get; private set; } = History.Load();
    public List<SavedTitle> SavedList { get; private set; } = Saved.Load();
    public Dictionary<string, string> Links { get; private set; } = EpisodeLinks.Load();

    /// <summary>History, saved lists or episode links changed. Raised on the UI thread.</summary>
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
        // "Notifications" is wider than a tab and was cut off: the tab says Inbox, like its icon; the tooltip and page say the rest.
        ("notifications", "Inbox", "inbox"),
        ("settings", "Settings", "settings"),
    };

    /// <summary>The dot on the Notifications tab while something there is unseen.</summary>
    readonly Border notificationsDot = new() { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(22, 10, 0, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly System.Windows.Threading.DispatcherTimer episodeCheck = new() { Interval = TimeSpan.FromHours(12) };

    public void RefreshNotificationsBadge() => notificationsDot.Visibility = Inbox.Unseen > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>New episodes of followed series into the Notifications tab, and AniList's unread count for its dot.</summary>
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

    readonly Dictionary<string, FrameworkElement> tabViews = new();
    readonly Dictionary<string, (TextBlock Label, Icon Icon, Border Tick, Border Plate)> tabParts = new();
    string tab = "home";

    /// <summary>Who is watching. Null until someone is picked at launch.</summary>
    public Profile? Who { get; private set; }
    /// <summary>A torrent handed in at launch, opened once a profile is picked.</summary>
    string? waitingToOpen;
    ProfilesView? picker;

    public MainWindow(string? openOnStart)
    {
        Shell = this;
        InitializeComponent();
        BuildTabBar();
        waitingToOpen = openOnStart;
        // A watch party shows this PC by Settings' party name, else the profile's.
        Party.Me = () => Settings.PartyName.Trim() is { Length: > 0 } name ? name : Who?.Name ?? "Someone";
        Party.Changed += FollowParty;
        // A leader's Reopen puts its film back on, unless one is playing already.
        Party.Reopen = m =>
        {
            if (PlayerHost.Visibility == Visibility.Visible) return;
            torrentMode = "stream";
            _ = OpenUri(m.Uri, new OpenOptions { Auto = "best", FileName = m.File, Imdb = m.Imdb, Kind = m.Kind, Poster = m.Poster, TitleName = m.Title });
        };
        // Before Begin: entering the profile loads AniList, which asks this for what was watched before signing in.
        AniList.Seen = () => Dispatcher.Invoke(SeenThrough);
        // Nothing starts, and nothing is asked of any service, until the terms are accepted.
        var agreed = !AgreementView.Needed;
        if (agreed) Begin();

        History.Changed += items => Dispatcher.BeginInvoke(() => { HistoryList = items; LibraryMoved(); });
        Saved.Changed += items => Dispatcher.BeginInvoke(() => { SavedList = items; LibraryMoved(); });
        Stremio.Changed += LibraryMoved;
        Nuvio.Changed += LibraryMoved;
        foreach (var tracker in Trackers.All) tracker.Changed += LibraryMoved;
        AniList.Changed += LibraryMoved;
        Marks.Changed += LibraryMoved;
        Activated += (_, _) => Trackers.Refresh();
        Activated += (_, _) => { if (agreement is null) DailyCount.Send(); };
        Updates.Changed += () => Dispatcher.BeginInvoke(ShowUpdate);
        if (agreed) Updates.Check();
        Root.Children.Add(update);
        // Over everything, for everyone, and again whenever the words change.
        if (!agreed)
        {
            agreement = new AgreementView(() =>
            {
                Root.Children.Remove(agreement);
                agreement = null;
                Begin();
                Updates.Check();
                DailyCount.Send();
            });
            Grid.SetColumnSpan(agreement, 2);
            Root.Children.Add(agreement);
        }
        if (openOnStart is null) Splash();
        // New addons, media servers and plugins bring new home rows, and new answers for every page.
        Addons.Changed += LibraryMoved;
        _ = Task.Run(Plugins.RefreshIfStale);
        // The Instant tag on a release, once TorBox has answered which it has cached.
        TorBox.Changed += LibraryMoved;
        Net.OnlineChanged += () => Dispatcher.BeginInvoke(() => Offline.Visibility = Net.IsOnline ? Visibility.Collapsed : Visibility.Visible);
        Downloads.Instance.Failed += message => Dispatcher.BeginInvoke(() => Toast(message, true));

        Loaded += (_, _) =>
        {
            Downloads.Instance.Restore();
        };
        SourceInitialized += (_, _) => Theme.TitleBar(this);
        Theme.Changed += () => Theme.TitleBar(this);
        Drop += OnDropSource;
        PreviewKeyDown += OnKey;
        // Space's release: a tap pauses, and a hold's 2× ends.
        PreviewKeyUp += (_, e) => Playing?.HandleKeyUp(e);
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.XButton1) { GoBack(); e.Handled = true; }
        };
    }

    // ── Profiles ────────────────────────────────────────────────────────────

    /// <summary>
    /// Who's watching, over everything — at every launch, as on the TV, since whoever sits
    /// down at a shared PC is not necessarily whoever got up. Back only once someone is in.
    /// </summary>
    /// <summary>The accept screen, while it is up: the keys and a dropped file wait for it.</summary>
    AgreementView? agreement;

    /// <summary>Nobody has used Watchly on this PC yet: the first profile in gets the tour (<see cref="WelcomeView"/>).</summary>
    bool freshInstall = WelcomeView.Needed;

    /// <summary>
    /// A PC is mostly one person's: straight back into whoever was last in. Who's watching only when
    /// there was nobody, it was the guest, or that profile is locked with a PIN.
    /// </summary>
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
            // The profile in use is gone: someone has to be picked before going on.
            if (Who?.Id == removed.Id)
            {
                Who = null;
                ShowProfiles();
            }
        });
        Grid.SetColumnSpan(picker, 2);
        Panel.SetZIndex(picker, 50);
        Root.Children.Add(picker);
    }

    void ClosePicker()
    {
        if (picker is null) return;
        Root.Children.Remove(picker);
        picker = null;
    }

    void OnProfileButton(object sender, RoutedEventArgs e) => ShowProfiles();

    const string LastProfileKey = "last-profile";

    /// <summary>Everything read from here on is this profile's: the library, lists, searches.</summary>
    void Enter(Profile profile)
    {
        var same = Who is not null && Who.Id == profile.Id && !profile.IsGuest;
        Who = profile;
        if (profile.IsGuest) Store.Remove(LastProfileKey);
        else Store.Save(LastProfileKey, profile.Id);
        ClosePicker();
        ProfileButton.Content = ProfilesView.Avatar(profile, 40);
        ProfileButton.ToolTip = $"{profile.Name} — switch profile";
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
        // Pages built for the last profile read its library; start again from Home.
        // ponytail: Library, Downloads, Settings and Notifications stay subscribed to the shell's events, but do nothing unseen; unhook them if it ever shows.
        foreach (var page in Layers.Children.OfType<FrameworkElement>().ToList()) CloseLayer(page);
        foreach (var view in tabViews.Values) (view as IDisposable)?.Dispose();
        tabViews.Clear();
        Tabs.Children.Clear();
        ShowTab("home");
        LibraryChanged?.Invoke();
        _ = BackfillPosters();
        RefreshNotificationsBadge();
        _ = CheckNotifications();
        // The tour, once, on a fresh install — after the profile, so its genres belong to someone.
        // After an update, unless a link opened Watchly: then at the next launch.
        if (WhatsNew.Due(freshInstall) && waitingToOpen is null) ShowWhatsNew();
        if (freshInstall && !profile.IsGuest)
        {
            freshInstall = false;
            WelcomeView? welcome = null;
            welcome = new WelcomeView(() =>
            {
                Root.Children.Remove(welcome);
                LibraryChanged?.Invoke();
            });
            Grid.SetColumnSpan(welcome, 2);
            Root.Children.Add(welcome);
        }
        if (waitingToOpen is { } source)
        {
            waitingToOpen = null;
            OpenIncoming(source);
        }
    }

    /// <summary>
    /// Stremio's link page opens in the browser with the code filled in; this waits for the approval.
    /// Settings shows the code and its QR meanwhile, for approving on a phone. No password ever comes here.
    /// </summary>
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
    /// <summary>The code being waited on, for Settings to show; null when nothing is.</summary>
    public Stremio.DeviceCode? StremioPending { get; private set; }

    /// <summary>The profile in use was edited — its PIN in Settings, or its name, face or colour: the header shows it at once.</summary>
    public void ProfileEdited(Profile? next)
    {
        if (next is null || Who?.Id != next.Id) return;
        var kidsChanged = Who.Kids != next.Kids;
        Who = next;
        if (kidsChanged)
        {
            // Kids switched on or off for the profile in use: every page again, filtered or not.
            KidsMode.Use(next);
            foreach (var page in Layers.Children.OfType<FrameworkElement>().ToList()) CloseLayer(page);
            foreach (var view in tabViews.Values) (view as IDisposable)?.Dispose();
            tabViews.Clear();
            Tabs.Children.Clear();
            ShowTab("home");
            LibraryChanged?.Invoke();
        }
        ProfileButton.Content = ProfilesView.Avatar(next, 40);
        ProfileButton.ToolTip = $"{next.Name} — switch profile";
    }

    // ── Tabs ────────────────────────────────────────────────────────────────

    void BuildTabBar()
    {
        notificationsDot.SetResourceReference(Border.BackgroundProperty, "Accent");
        Inbox.Changed += () => Dispatcher.BeginInvoke(RefreshNotificationsBadge);
        episodeCheck.Tick += (_, _) => _ = CheckNotifications();
        episodeCheck.Start();
        foreach (var (key, label, icon) in TabList)
        {
            var glyph = new Icon { Kind = icon, Size = 22, HorizontalAlignment = HorizontalAlignment.Center };
            var text = new TextBlock { Text = label, FontSize = 11, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            // The tab you are on: a plate behind it and the red tick at its edge. Both are always
            // there and only fade or grow (see ShowTab), so changing tab moves nothing else.
            var tick = new Border { Width = 3, Height = 22, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false };
            tick.SetResourceReference(Border.BackgroundProperty, "Accent");
            var plate = new Border { CornerRadius = new CornerRadius(12), Opacity = 0, IsHitTestVisible = false };
            plate.SetResourceReference(Border.BackgroundProperty, "TintLo");
            var button = new Button
            {
                // Row: the same plate, fainter, under the pointer.
                Style = (Style)FindResource("Row"),
                Height = 58,
                Margin = new Thickness(7, 1, 7, 1),
                Tag = 12,
                Content = key == "notifications"
                    ? new Grid { Children = { plate, tick, new StackPanel { Children = { glyph, text }, VerticalAlignment = VerticalAlignment.Center }, notificationsDot } }
                    : new Grid { Children = { plate, tick, new StackPanel { Children = { glyph, text }, VerticalAlignment = VerticalAlignment.Center } } },
                ToolTip = key == "notifications" ? "Notifications" : label,
            };
            // A tab is a fresh start, as on the phone: whatever pages were open over it close.
            button.Click += (_, _) =>
            {
                foreach (var page in Layers.Children.OfType<FrameworkElement>().ToList()) CloseLayer(page);
                ShowTab(key);
            };
            TabButtons.Children.Add(button);
            tabParts[key] = (text, glyph, tick, plate);
            if (key == "addons") addonsTab = button;
        }

        // Under the tabs, apart from them: actions, not places.
        actionRule = new Border { Height = 1, Margin = new Thickness(18, 10, 18, 10) };
        actionRule.SetResourceReference(Border.BackgroundProperty, "Stroke");
        TabButtons.Children.Add(actionRule);
        randomTab = RailAction("Press me", "dices", "A random film, series or anime, by genre and rating.", OpenRandom);
        // Joining by code, not three pages into Settings.
        joinTab = RailAction("Join party", "users", "Join a watch party with its code", ShowJoinCode);
    }

    Button RailAction(string label, string icon, string tip, Action onClick)
    {
        var glyph = new Icon { Kind = icon, Size = 22, HorizontalAlignment = HorizontalAlignment.Center };
        glyph.SetResourceReference(Controls.Icon.ForegroundProperty, "Accent");
        var text = new TextBlock { Text = label, FontSize = 11, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.SemiBold };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var button = new Button
        {
            Style = (Style)FindResource("Row"),
            Height = 58,
            Margin = new Thickness(7, 1, 7, 1),
            Tag = 12,
            Content = new StackPanel { Children = { glyph, text }, VerticalAlignment = VerticalAlignment.Center },
            ToolTip = tip,
        };
        button.Click += (_, _) => onClick();
        TabButtons.Children.Add(button);
        return button;
    }

    Button? randomTab;
    Button? joinTab;
    Border? actionRule;
    JoinCodeView? joinCode;

    /// <summary>The code dialog, over everything; once a code takes, the invite's own screen follows.</summary>
    public void ShowJoinCode()
    {
        if (Party.Room is { } now) { Toast(now.Leader ? "You're leading a party — end it from Watch party in the player." : "You're in a party — leave it from Watch party in the player."); return; }
        if (joinCode is not null) return;
        joinCode = new JoinCodeView(Who, CloseJoinCode);
        Grid.SetColumnSpan(joinCode, 2);
        Panel.SetZIndex(joinCode, 90);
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
        var shown = KidsMode.On ? Visibility.Collapsed : Visibility.Visible;
        if (actionRule is not null) actionRule.Visibility = shown;
        if (randomTab is not null) randomTab.Visibility = shown;
        if (joinTab is not null) joinTab.Visibility = Settings.PartyOn ? shown : Visibility.Collapsed;
    }

    Button? addonsTab;
    /// <summary>The tab the rail marks, so the marks move only when it changes.</summary>
    string? marked;

    public void ShowTab(string key)
    {
        // Arriving somewhere new: the page rises into place. The tab already on screen is left alone.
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
            if (view is Control inset) inset.Padding = RailRoom;
            Tabs.Children.Add(view);
        }
        // A kids profile has no say in where streams come from.
        if (addonsTab is not null) addonsTab.Visibility = KidsMode.On ? Visibility.Collapsed : Visibility.Visible;
        ShowActions();
        foreach (var (k, v) in tabViews) v.Visibility = k == key ? Visibility.Visible : Visibility.Collapsed;
        if (arriving) Motion.Enter(view, 12, 0, 220);
        foreach (var (k, parts) in tabParts)
        {
            var on = k == key;
            parts.Label.SetResourceReference(TextBlock.ForegroundProperty, on ? "Text" : "Faint");
            parts.Label.FontWeight = on ? FontWeights.Bold : FontWeights.Medium;
            parts.Icon.SetResourceReference(Controls.Icon.ForegroundProperty, on ? "Text" : "Faint");
            if (marked == key) continue;
            // The tick shrinks out of the tab left and grows into the one chosen; the plate fades with it.
            Motion.Fade(parts.Tick, on ? 1 : 0, on ? Motion.Normal : 100);
            Motion.ScaleY(parts.Tick, on ? 1 : 0.2, on ? Motion.Normal : 100);
            Motion.Fade(parts.Plate, on ? 1 : 0, on ? Motion.Fast : 100);
        }
        marked = key;
    }

    int libraryPending;

    /// <summary>
    /// The pages drawn once for all the accounts that answer together, on any thread: a start, or coming back to the
    /// window, has up to six of them, and each built the whole of Home again.
    /// </summary>
    void LibraryMoved()
    {
        if (Interlocked.Exchange(ref libraryPending, 1) == 1) return;
        Dispatcher.BeginInvoke(async () =>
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

    /// <summary>Room on a page's left for the floating rail (76 wide, 8 either side), its colour running on under it.</summary>
    static readonly Thickness RailRoom = new(92, 0, 0, 0);

    void PushLayer(FrameworkElement page)
    {
        LookUp();
        page.SetResourceReference(BackgroundProperty, "PageBg");
        if (page is Control inset) inset.Padding = RailRoom;
        Layers.Children.Add(page);
        ShowTopLayerOnly();
        // Going deeper: the page comes up over where you were. It is opaque and the one below is
        // hidden at once, so there is one page on screen throughout and nothing to show through.
        Motion.Enter(page, 16);
    }

    public void CloseLayer(FrameworkElement page)
    {
        LookUp();
        Layers.Children.Remove(page);
        (page as IDisposable)?.Dispose();
        ShowTopLayerOnly();
        // Back: what was underneath is where it was left (layout and scroll kept), so it only fades up.
        var under = Layers.Children.Count > 0 ? (FrameworkElement)Layers.Children[^1] : tabViews.GetValueOrDefault(tab);
        if (under is not null) Motion.Enter(under, 0, 0, Motion.Fast);
    }

    /// <summary>
    /// Pages are opaque, so only the top one needs drawing. The home tab and every
    /// page below used to render underneath it (25 shelves of posters behind a title
    /// page). Hidden, not collapsed: they keep their layout and scroll position.
    /// </summary>
    void ShowTopLayerOnly()
    {
        var count = Layers.Children.Count;
        for (var i = 0; i < count; i++) Layers.Children[i].Visibility = i == count - 1 ? Visibility.Visible : Visibility.Hidden;
        if (PlayerHost.Content is null || PlayerHost.Visibility != Visibility.Visible)
            Tabs.Visibility = count > 0 ? Visibility.Hidden : Visibility.Visible;
    }

    /// <summary>What is about to play, as its title page has it — for up-next and saved art — or null: the page on top can be another title's.</summary>
    Title? DetailOf(string uri) => HistoryList.FirstOrDefault(h => h.Uri == uri)?.Imdb is { } imdb
        && Layers.Children.OfType<DetailView>().LastOrDefault()?.Current is { } open && open.Imdb == imdb ? open : null;

    void OnOpenTitle(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Parameter is Title title) OpenTitle(title);
    }

    void OnOpenShelf(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Parameter is Shelf shelf) OpenShelfPage(shelf);
    }

    public void OpenShelfPage(Shelf shelf) => PushLayer(new CatalogView(shelf));

    void OnPlayResume(object sender, ExecutedRoutedEventArgs e)
    {
        // A Stremio card has no release yet: the title opens, and the one picked starts at Stremio's spot.
        if (e.Parameter is not ResumeTile tile) return;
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
    public void OpenRandom() { if (Layers.Children.OfType<UIElement>().LastOrDefault() is not PressMeView) PushLayer(new PressMeView()); }
    public void OpenOrder(WatchOrder order) => PushLayer(new WatchOrderView(order));
    public void OpenPerson(int id, string name) => PushLayer(new PersonView(id, name));
    /// <summary>Not for kids: a studio's list can't be held to the family one.</summary>
    public void OpenStudio(Studio studio) { if (!KidsMode.On) PushLayer(new StudioView(studio)); }

    public void GoBack()
    {
        if (ConfirmLayer.Visibility == Visibility.Visible) { CloseConfirm(); return; }
        if (joinCode is not null) { CloseJoinCode(); return; }
        if (Playing is { } player) { player.RequestExit(); return; }
        if (Layers.Children.Count > 0) CloseLayer((FrameworkElement)Layers.Children[^1]);
    }

    /// <summary>The player on screen: one that has been left stays in place, hidden, until libVLC lets go, and took the keys until then.</summary>
    PlayerView? Playing => PlayerHost.Visibility == Visibility.Visible ? PlayerHost.Content as PlayerView : null;

    WhatsNewView? whatsNew;

    /// <summary>What this version brings: after an update, and from Settings.</summary>
    public void ShowWhatsNew()
    {
        if (whatsNew is not null) return;
        var view = whatsNew = new WhatsNewView(CloseWhatsNew);
        Grid.SetColumnSpan(view, 2);
        Root.Children.Add(view);
    }

    void CloseWhatsNew()
    {
        if (whatsNew is null) return;
        Root.Children.Remove(whatsNew);
        whatsNew = null;
        WhatsNew.Seen();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        // Who's watching takes its own keys: Escape steps back through it, once a question over it is closed.
        if (picker is not null && e.Key == Key.Escape && ConfirmLayer.Visibility == Visibility.Visible)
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
        if (e.Key == Key.Escape || (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) || e.Key == Key.BrowserBack)
        {
            if (Keyboard.FocusedElement is TextBox && e.Key == Key.Left) return;
            GoBack();
            e.Handled = true;
        }
    }

    // ── Launch ──────────────────────────────────────────────────────────────

    /// <summary>The floating card at the top while a new version waits, and for as long as it downloads.</summary>
    readonly ContentControl update = new() { Focusable = false, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };

    public void DownloadUpdate(AppRelease r) => _ = Updates.Download(r, m => Toast(m, true), () => Application.Current.Shutdown());

    void ShowUpdate()
    {
        Grid.SetColumnSpan(update, 2);
        update.Content = null;
        if (Updates.Found is not { } r || (Updates.Hidden && Updates.Progress is null)) return;
        var downloading = Updates.Progress is { } p;
        var words = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                Ui.Text(downloading ? "Downloading update" : "Update available", "Label", "Text", 15, FontWeights.SemiBold),
                Ui.Text(downloading ? $"Version {r.Version}  ·  {Math.Round((Updates.Progress ?? 0) * 100)}%" : $"Version {r.Version}  ·  {Format.Bytes(r.Size)}", "Meta", "Faint", 13),
            },
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(28, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (downloading) buttons.Children.Add(Ui.Action("Cancel", "x", Updates.Cancel));
        else
        {
            buttons.Children.Add(Ui.Action("Update", "download", () => DownloadUpdate(r), primary: true));
            var later = Ui.Round("x", () => Updates.Skip(r.Version), "Muted", "Tint", 36, 18, "Not now");
            later.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(later);
        }
        var card = Ui.Card(new DockPanel { Children = { words, buttons } }, "Surface", 14, new Thickness(16, 10, 12, 10));
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.35 };
        update.Content = card;
    }

    /// <summary>
    /// core Splash: the name, flat on black, each letter rising from behind an unseen line and leaving
    /// through the top of it, on the phone's timing, while the app loads underneath.
    /// </summary>
    void Splash()
    {
        const double height = 64;
        var letters = new StackPanel { Orientation = Orientation.Horizontal, ClipToBounds = true, Height = height, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var screen = new Grid { Background = Brushes.Black, Children = { letters } };
        Grid.SetColumnSpan(screen, 2);
        static KeyTime At(double ms) => KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms));
        var rise = new KeySpline(0.16, 1, 0.3, 1);
        var exit = new KeySpline(0.7, 0, 0.84, 0);
        var red = new SolidColorBrush(Color.FromRgb(0xe5, 0x09, 0x14));
        var i = 0;
        foreach (var letter in "WATCHLY")
        {
            var move = new TranslateTransform(0, height);
            letters.Children.Add(new TextBlock { Text = letter.ToString(), Foreground = red, FontSize = 50, FontWeight = FontWeights.Black, Margin = new Thickness(2, 0, 2, 0), RenderTransform = move, VerticalAlignment = VerticalAlignment.Center });
            var path = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
            path.KeyFrames.Add(new DiscreteDoubleKeyFrame(height, At(i * 55)));
            path.KeyFrames.Add(new SplineDoubleKeyFrame(0, At(i * 55 + 700), rise));
            path.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, At(1050 + i * 25)));
            path.KeyFrames.Add(new SplineDoubleKeyFrame(-height, At(1050 + i * 25 + 360), exit));
            move.BeginAnimation(TranslateTransform.YProperty, path);
            i++;
        }
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromMilliseconds(1250) };
        fade.Completed += (_, _) => Root.Children.Remove(screen);
        Root.Children.Add(screen);
        screen.BeginAnimation(OpacityProperty, fade);
    }

    // ── Library state ───────────────────────────────────────────────────────

    public void ChangeSettings(AppSettings next)
    {
        var themeChanged = next.ThemeMode != Settings.ThemeMode;
        if (next.Accent != Settings.Accent) Theme.SetAccent(next.Accent);
        if (next.Amoled != Settings.Amoled) Theme.SetAmoled(next.Amoled);
        Theme.SetTint(next.TintPages);
        var languageChanged = (next.Language ?? "") != (Settings.Language ?? "");
        var limitsChanged = next.MaxDownloadKbps != Settings.MaxDownloadKbps || next.MaxUploadKbps != Settings.MaxUploadKbps;
        Settings = next;
        next.Save();
        if (themeChanged) Theme.Apply(next.ThemeMode);
        if (languageChanged)
        {
            Core.I18n.Use(next.Language ?? "");
            Controls.Words.Again(this);
        }
        // Not made yet, it reads the saved limits when it is: nothing to start the network for now.
        if (limitsChanged && TorrentEngine.Started) _ = TorrentEngine.Instance.ApplyLimits(next);
        // Watch party turned on or off: the rail's Join with it.
        ShowActions();
        SettingsChanged?.Invoke();
    }

    public void ToggleSaved(Title title, string list)
    {
        // My List is also the Stremio and Nuvio libraries: a title only there is on the list, and the tick takes it off.
        var adding = list == "later" ? !Saved.InMyList(SavedList, title.Imdb) : !Saved.OnList(SavedList, title.Imdb, list);
        if (adding || Saved.OnList(SavedList, title.Imdb, list)) SavedList = Saved.Toggle(title, list);
        // My List is the Stremio library, when an account is signed in.
        if (list == "later")
        {
            Stremio.SetInLibrary(title, adding);
            Nuvio.SetInLibrary(title, adding);
        }
    }

    /// <summary>
    /// How far through each episode you are, by Cinemeta episode id — the join of
    /// episode -> torrent uri -> the history entry the player writes to, plus
    /// whatever "S01E02" in stored file names says — or, given the show's episodes,
    /// an anime file's running number ("- 29"). <paramref name="show"/> owns <paramref name="episodes"/>: what the accounts
    /// and the Watched tick have, by season and number, goes under that episode's own id, whatever its addon calls it.
    /// </summary>
    public Dictionary<string, double> EpisodeProgress(List<Episode>? episodes = null, string? show = null)
    {
        string IdOf(string imdb, int s, int e) =>
            (imdb == show ? episodes?.FirstOrDefault(x => x.Season == s && x.Number == e)?.Id : null) ?? $"{imdb}:{s}:{e}";
        // One spot per episode on this PC: of every release it was played from, the one played last.
        // Stremio's (when 0) only fills in what nothing here has played.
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
        // What Stremio has counts too: after a reinstall, this PC's own history is empty. Watched there, or ticked here,
        // beats a part-play here (core episodeProgress takes the furthest): else ticking an episode left half-way never showed.
        var stremio = Trackers.Everywhere;
        foreach (var (imdb, eps) in stremio.Episodes)
            foreach (var (s, e) in eps)
            {
                var id = IdOf(imdb, s, e);
                @out[id] = 100;
                when[id] = long.MaxValue;
            }
        // Not AniList's up next (no progress): that episode hasn't been started.
        foreach (var p in stremio.Paused)
            if (p.Ep is { } ep && p.Progress > 0) Record(IdOf(p.Imdb, ep.Season, ep.Episode), p.Progress, 100);
        return @out;
    }

    /// <summary>Where a film was left, by IMDb id.</summary>
    public (double Position, double Duration)? FilmProgress(string imdb)
    {
        // The release played last: the same spot Play resumes from, whichever release it picks.
        foreach (var entry in HistoryList.OrderByDescending(h => h.LastPlayed))
        {
            if (entry.Imdb != imdb || entry.LastFileIndex is not int index) continue;
            if (entry.DurationOf(index) is double duration && duration > 0) return (entry.PositionOf(index) ?? 0, duration);
        }
        return null;
    }

    readonly HashSet<string> triedArt = new();

    /// <summary>Real artwork for library rows nothing has identified yet — looked up once per torrent.</summary>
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
    /// <summary>stream | download | null (ask) — null only for a torrent arriving from outside.</summary>
    string? torrentMode = "stream";

    public bool IsOpening => opening is not null;

    void SetOpening(CancellationTokenSource? cts, string text = "Reading torrent…")
    {
        opening = cts;
        BusyText.Text = text;
        var show = cts is not null;
        if (show && BusyCard.Visibility != Visibility.Visible) Motion.Enter(BusyCard, 12, 0, Motion.Fast);
        BusyCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        OpeningChanged?.Invoke();
    }

    void OnCancelOpen(object sender, RoutedEventArgs e) => StopOpening();

    void StopOpening()
    {
        if (opening is null) return;
        opening.Cancel();
        SetOpening(null);
    }

    /// <summary>To the front, unminimised: Watchly opened again while it was open.</summary>
    public void Reveal()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>A link handed over by another Watchly the browser started (see App): opened once someone is in.</summary>
    public void Incoming(string source)
    {
        Reveal();
        if (Who is null) waitingToOpen = source;
        else OpenIncoming(source);
    }

    /// <summary>A magnet or .torrent from outside — the command line or a drop — or an addon site's stremio:// Install link.</summary>
    void OpenIncoming(string source)
    {
        // AniList's sign-in coming back: not something to open.
        if (AniList.IsSignIn(source))
        {
            if (AniList.SignIn(source)) Toast("Signing in to AniList…");
            else Toast("That code ran out — sign in again for a new one.", true);
            return;
        }
        // A magnet is anything at all: a kids profile plays only what it can browse to.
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
            // Asked first: any web page can send one of these links, and an addon decides what the app is offered to play.
            Confirm("Add this addon?", $"{AddonHost(source) ?? "This addon"}. Only add addons you trust: it chooses what you are offered to play.",
                "Add", () => _ = InstallAddon(source), "puzzle", destructive: false);
            return;
        }
        torrentMode = null;
        _ = OpenUri(source, new OpenOptions());
    }

    /// <summary>The party being followed, and whether the viewer has said yes to it yet.</summary>
    Room? followed;
    bool joinedFollowed;
    string? openedFile;

    /// <summary>
    /// A guest opens whatever the leader plays — once the viewer has said yes, having seen what it is (any
    /// page can hand over a party link) — and again when the leader moves on to the next episode or film.
    /// </summary>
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
        // Rejoining: said yes once already, so straight back in, no preview.
        joinedFollowed = followed?.Accepted == true;
        openedFile = null;
        CloseJoin();
        if (followed is null) return;
        followed.State += OnPartyState;
        followed.Ended += OnPartyEnded;
        followed.Changed += OnFollowedChanged;
        if (joinedFollowed) return;
        // Its own screen at once, saying it's connecting, rather than nothing until the host answers.
        joinView = new Views.JoinPartyView(followed, JoinNow, JoinOwn, () => Party.Leave());
        Grid.SetColumnSpan(joinView, 2);
        Panel.SetZIndex(joinView, 150);
        Root.Children.Add(joinView);
    }

    Views.JoinPartyView? joinView;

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

    /// <summary>
    /// "Pick my own source": in, but on a release of the guest's choosing — the film's page, its sources there to
    /// pick from. The leader's torrent may be slow here, or too big; any copy of the same film keeps in step.
    /// </summary>
    async void JoinOwn()
    {
        if (followed is not { LastState: { Media.Imdb: { } imdb } s } r) return;
        joinedFollowed = true;
        r.OwnSource = true;
        r.Accepted = true;
        CloseJoin();
        if (await Meta.LoadTitle(imdb, s.Media.Kind ?? "movie") is { } title) OpenTitle(title);
    }

    // Still at the join screen: it says "closed" itself, and Close leaves.
    void OnPartyEnded()
    {
        if (followed?.Accepted == true) Party.Leave(ended: true);
    }

    /// <summary>Rejoined a party that has long closed: nothing to wait for.</summary>
    void OnFollowedChanged()
    {
        if (followed is not { Over: true, Accepted: true } || openedFile is not null) return;
        Party.Leave(ended: true);
        Party.Forget();
        Toast("That watch party has closed.");
    }

    Border? rejoinBar;

    /// <summary>
    /// After a party is left — Back out of the film, Leave, or its leader ending it — a card at the foot of the
    /// window with the way back in, until taken or dismissed. The phone's and TV's Rejoin.
    /// </summary>
    void ShowRejoin()
    {
        if (rejoinBar is not null) Root.Children.Remove(rejoinBar);
        rejoinBar = null;
        if (Party.Last is not { } last || Party.Room is not null || !Settings.PartyOn) return;
        var title = last.Leader ? "You ended your watch party" : last.Ended ? "The watch party has ended" : "You left the watch party";
        var hint = last.Leader ? "Reopen it — everyone's link still works" : "Rejoin to watch together again";
        TextBlock Words(string t, double size, byte alpha, FontWeight weight) => new() { Text = t, FontSize = size, FontWeight = weight, Foreground = new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)) };
        var go = Controls.Ui.Button(new Border
        {
            CornerRadius = new CornerRadius(17), Padding = new Thickness(16, 8, 16, 8), Background = new SolidColorBrush(Color.FromRgb(0xe5, 0x09, 0x14)),
            Child = Words(last.Leader ? "Reopen" : "Rejoin", 13, 255, FontWeights.Bold),
        }, Party.Rejoin, "Bare", last.Leader ? "Reopen the party" : "Rejoin the party");
        var forget = Controls.Ui.Button(new Border { Padding = new Thickness(10, 8, 6, 8), Child = Words("✕", 14, 0xb0, FontWeights.Normal) }, Party.Forget, "Bare", "Dismiss");
        var row = new DockPanel();
        DockPanel.SetDock(forget, Dock.Right);
        DockPanel.SetDock(go, Dock.Right);
        row.Children.Add(forget);
        row.Children.Add(go);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), Children = { Words(title, 14, 255, FontWeights.SemiBold), Words(hint, 12, 0xa6, FontWeights.Normal) } });
        rejoinBar = new Border
        {
            CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 8, 8, 8), MinWidth = 420,
            Background = new SolidColorBrush(Color.FromArgb(0xf2, 0x1a, 0x1a, 0x1e)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 28),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Opacity = 0.5 },
            Child = row,
        };
        Grid.SetColumnSpan(rejoinBar, 2);
        Panel.SetZIndex(rejoinBar, 160);
        Root.Children.Add(rejoinBar);
    }

    void OnPartyState(PartyState s)
    {
        if (followed is not { } r) return;
        if (!joinedFollowed)
        {
            // Not yet said yes: the join screen shows what it is, live.
            joinView?.Update(s);
            return;
        }
        // A guest on a copy of their own picks it on the film's page, not here.
        if (r.OwnSource || s.Media.File == openedFile) return;
        OpenParty(r.LastState ?? s);
    }

    void OpenParty(PartyState s)
    {
        openedFile = s.Media.File;
        // A party streams, always: null here asked "Stream or Download?" as a magnet from outside does.
        torrentMode = "stream";
        // Auto: the file by the leader's name, with no list to pick from (a name is only read when Auto is set).
        _ = OpenUri(s.Media.Uri, new OpenOptions { Auto = "best", FileName = s.Media.File, Imdb = s.Media.Imdb, Kind = s.Media.Kind, Poster = s.Media.Poster, TitleName = s.Media.Title, KeepProgress = true });
    }

    /// <summary>Which site an addon link is for: not the path, which can carry the viewer's keys.</summary>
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

    void OnDropSource(object sender, DragEventArgs e)
    {
        if (agreement is not null) return;
        var source = e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && files[0].EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)
            ? files[0]
            : e.Data.GetData(DataFormats.UnicodeText) as string;
        if (source is not null && TitleText.IsTorrentSource(source.Trim())) OpenIncoming(source.Trim());
    }

    /// <summary>Stream a release: straight into the feature when <see cref="OpenOptions.Auto"/> says which file.</summary>
    public Task<string?> StreamUri(string uri, OpenOptions opts)
    {
        torrentMode = "stream";
        return OpenUri(uri, opts);
    }

    /// <summary>A stream an addon offered: a YouTube video or a page goes to the browser; the rest is streamed.</summary>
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
            // A debrid link from an addon since removed — the addon re-added without its debrid key — only
            // asks that service again ("no active subscription"): the same release (the hash in the link) from
            // peers instead. Its spot carries over, as between any two releases of a title.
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

        // Remember the whole torrent, not just the file that got opened.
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
            // The file the addon meant, by the torrent's own numbering, unless a name says the very episode asked for.
            var chosen = indices is { Count: > 0 } ? indices[0] : named is not null ? named.Index : Pick.PickEpisodeFile(meta.Files, opts.Auto == "best" ? null : opts.Auto, opts.FileIdx);
            if (chosen is int pick)
            {
                await Play(fresh.Uri, torrent, meta, pick, opts.KeepProgress);
                return true;
            }
        }

        // Nothing decided which file: let the viewer choose.
        var item = HistoryList.First(h => h.Uri == fresh.Uri);
        if (torrentMode is null)
        {
            ModePickerView? picker = null;
            picker = new ModePickerView(meta,
                stream: () => { CloseLayer(picker!); torrentMode = "stream"; ShowFiles(item, torrent, meta, "stream"); },
                download: () => { CloseLayer(picker!); torrentMode = "download"; ShowFiles(item, torrent, meta, "download"); },
                cancel: () => { CloseLayer(picker!); torrentMode = "stream"; });
            PushLayer(picker);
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

    /// <summary>A file from a history row: carry on where it was.</summary>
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

    /// <summary>A library row goes to its title page; a torrent nothing identifies plays what it last played.</summary>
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
        // A cached release streams from TorBox; not cached, or any TorBox error, and Watchly's own engine as ever.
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
        // One spot per title on this PC, whichever release is opened: the one played last decides.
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

    /// <summary>
    /// A link that plays as it is — an addon's debrid stream, a file on the viewer's own server: one
    /// file, no torrent, kept as a one-file entry so Continue Watching and resume points work as ever.
    /// </summary>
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

    /// <summary>
    /// Change stream's two halves for what is about to play: by the title page open, or — played from Continue
    /// Watching or a library, with no page open — the title looked up by the IMDb id the entry kept, once asked.
    /// Neither, and there is nothing to search with: no button.
    /// </summary>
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

    /// <summary>
    /// Nothing here has played this title — a reinstall, another device — but Stremio kept where it was
    /// paused: the very second, or its percent of the runtime Cinemeta gives when that's all there is.
    /// </summary>
    /// <summary>
    /// Within this of each other, this PC's spot and Stremio's are both this PC's own stop: it saves one and
    /// sends the other as it leaves. Calibration knob: two devices' clocks can differ by a few seconds too.
    /// </summary>
    const long SpotSlackMs = 30_000;

    /// <summary>
    /// Where to start: this PC's spot, unless another device left the same film or episode later — Stremio
    /// has that one. Started here and watched on to the hour on the TV, this PC went back to where it had
    /// stopped, its own spot always winning. Never played here at all: Stremio's, as before.
    /// </summary>
    double ResumeSpot(HistoryItem target, int index, string fileName, Title? detail)
    {
        if (History.ResumeAt(HistoryList, target, index, fileName) is not double here) return FromStremio(target.Imdb, detail, fileName);
        var there = target.Imdb is { } imdb && EpisodeOf(detail, fileName, out var ep) ? Trackers.Synced.Paused.FirstOrDefault(p => p.Imdb == imdb && p.Ep == ep) : null;
        return there is { Seconds: double seconds } && there.LeftAt > target.PlayedAt(index) + SpotSlackMs ? seconds : here;
    }

    /// <summary>The episode [fileName] is, for a series; null for a film. False when a series' file says no episode.</summary>
    static bool EpisodeOf(Title? detail, string fileName, out (int, int)? ep)
    {
        ep = null;
        if (detail is null || detail.Kind == "movie") return detail is not null;
        // By the series' episode list first: "Show S2 - 05" or "One Piece - 723" names no S/E of its own.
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

    /// <summary>
    /// The episode after this one: inside this torrent first (instant), else the
    /// next episode of the title page it came from, found by asking the addons. A link (no torrent) is one file.
    /// </summary>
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

    /// <summary>The episode of [detail] that [fileName] is, from its episode list; null for a film, or a file it can't place.</summary>
    static Episode? EpisodeIn(Title detail, string fileName) =>
        EpisodeOf(detail, fileName, out var ep) && ep is { } at ? detail.Episodes.FirstOrDefault(e => e.Season == at.Item1 && e.Number == at.Item2) : null;

    /// <summary>Every release of what is playing, as the title's page asks for them: the episode's for a series, the film's otherwise.</summary>
    static Task<List<Hit>> StreamsOf(Title detail, string fileName, CancellationToken ct) => EpisodeIn(detail, fileName) is { } ep
        ? Search.SearchEpisode(ep.Id, detail.Name, ep.Season, null, detail.StremioType, detail)
        : Search.SearchStreams(detail.Name, ct, detail.Imdb, type: detail.StremioType);

    /// <summary>How a release picked from Change stream opens: the same episode out of a pack, the title's own details, the spot kept.</summary>
    static OpenOptions ChangeOptions(Title detail, string fileName) => new()
    {
        Auto = EpisodeIn(detail, fileName) is { } ep ? Search.PickTag(ep.Season, ep.Number, Meta.AbsoluteNumber(detail.Episodes, ep.Season, ep.Number)) : "best",
        Imdb = detail.Imdb,
        Kind = detail.Kind,
        Poster = detail.Poster,
        TitleName = detail.Name,
    };

    /// <summary>An episode of this show, by asking the addons.</summary>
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

    /// <summary>An episode picked in the player: from this torrent if it holds it (the largest file, as a pack's extras can carry its number), else found online.</summary>
    Task GoTo(Title show, Episode ep, HistoryItem stored, Torrent? torrent, TorrentMeta meta)
    {
        var at = show.Episodes.FindIndex(e => e.Id == ep.Id);
        if (torrent is null || meta.Files.Where(f => f.IsVideo && Meta.IndexOfEpisode(show.Episodes, f.Name, f.Path) == at).MaxBy(f => f.Size) is not { } file)
            return FindEpisode(show, ep);
        return Play(stored.Uri, torrent, meta, file.Index, true);
    }

    public void PlayLocal(string path, string title) =>
        OpenPlayer(new PlaybackRequest { Title = title, LocalPath = path });

    /// <summary>Goes up with everything started: what was still being looked up for an earlier one gives way.</summary>
    int playTurn;

    PlayerView OpenPlayer(PlaybackRequest request)
    {
        playTurn++;
        LookUp();
        StopOpening();
        if (PlayerHost.Content is PlayerView old) Retire(old);
        PlayerHost.Visibility = Visibility.Visible;
        var player = new PlayerView(request);
        player.Exited += async () =>
        {
            PauseOnStremio(request);
            if (PlayerHost.Content == player) PlayerHost.Visibility = Visibility.Collapsed;
            Layers.Visibility = Visibility.Visible;
            TabDock.Visibility = Visibility.Visible;
            ShowTopLayerOnly();
            LibraryChanged?.Invoke();
            // Hidden now, removed once libVLC has let go: destroying the video
            // window while it still draws into it can block this thread.
            await player.Closed;
            if (PlayerHost.Content == player) PlayerHost.Content = null;
        };
        // The video surface is its own window; nothing underneath needs drawing. Hidden, not
        // collapsed: the pages keep their layout, so coming back doesn't lay out every shelf again.
        Tabs.Visibility = Layers.Visibility = TabDock.Visibility = Visibility.Hidden;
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
        PlayerHost = new ContentControl { Focusable = false, Background = System.Windows.Media.Brushes.Black };
        Grid.SetColumnSpan(PlayerHost, 2);
        Panel.SetZIndex(PlayerHost, 100);
        Root.Children.Add(PlayerHost);
        var closed = old.Shutdown();
        host.Visibility = Visibility.Collapsed;
        await closed;
        host.Content = null;
        Root.Children.Remove(host);
    }

    /// <summary>A backup was restored: read everything again, and repaint for its settings.</summary>
    public void AfterRestore()
    {
        Settings = AppSettings.Load().ForProfile();
        HistoryList = History.Load();
        SavedList = Saved.Load();
        Links = EpisodeLinks.Load();
        Marks.Load();
        Theme.Apply(Settings.ThemeMode);
        Theme.SetAmoled(Settings.Amoled);
        Theme.SetAccent(Settings.Accent);
        Theme.SetTint(Settings.TintPages);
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
        // Your stats: what was played since this file's last save, as core Watch credits it. A jump is no watching.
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
            // A film seen through comes off My List, here and on the accounts; the Library's Watched tab has it now.
            if (ep is null && item.Imdb is { } film && Saved.InMyList(SavedList, film))
                ToggleSaved(new Title { Imdb = film, Kind = "movie", Name = item.Title, Poster = item.Poster }, "later");
        }
    }

    /// <summary>Each file's spot at its last save this session, for crediting what was watched since (<see cref="WatchLog"/>).</summary>
    readonly Dictionary<string, double> credited = new();

    /// <summary>Files already sent to Stremio as watched this session, so a film goes up once however often its spot is saved.</summary>
    readonly HashSet<string> stremioMarked = new();

    /// <summary>
    /// The episode a file is: by its S/E, else — a release of one file, such as an addon's link named "1080p",
    /// or the file last played from it — the episode it was played as (<see cref="Links"/>).
    /// (true, null) for a film; (false, _) for one that can't say.
    /// </summary>
    (bool Ok, (int, int)? Ep) EpisodeOf(HistoryItem item, int index)
    {
        if (item.Kind == "movie") return (true, null);
        var name = item.Files?.FirstOrDefault(f => f.Index == index)?.Name;
        if (Search.ParseEpisode(name) is { } ep) return (true, ep);
        return PlayedAs(item, index) is { } played ? (true, played) : (false, null);
    }

    /// <summary>Every file played to <see cref="Stremio.WatchedAt"/>, as the film or episode it is: what <see cref="SavePosition"/> would have sent.</summary>
    /// <summary>The Watched tick taken off: this PC's own plays of the film (or episode) go back to the start.</summary>
    public void ForgetPlays(string imdb, IReadOnlyCollection<(int, int)?> eps)
    {
        foreach (var item in HistoryList.Where(h => h.Imdb == imdb && h.Positions is { Count: > 0 }).ToList())
        {
            var keep = item.Positions!.Where(p => !eps.Contains(null) && EpisodeOf(item, p.Key) is var (ok, e) && !(ok && eps.Contains(e))).ToDictionary(p => p.Key, p => p.Value);
            if (keep.Count != item.Positions!.Count) HistoryList = History.Patch(item.Uri, x => x with { Positions = keep });
        }
    }

    /// <summary>Played through here, or ticked with the Watched button: what AniList's catch-up sends.</summary>
    List<(HistoryItem, (int, int)?)> SeenThrough() =>
        HistoryList.SelectMany(item => (item.Positions ?? new()).Where(p => item.DurationOf(p.Key) is > 0 and var of && p.Value / of >= Stremio.WatchedAt)
            .Select(p => EpisodeOf(item, p.Key)).Where(e => e.Ok).Select(e => (item, e.Ep)))
            .Concat(Marks.Library.Films.Select(f => (new HistoryItem { Imdb = f, Kind = "movie" }, ((int, int)?)null)))
            .Concat(Marks.Library.Episodes.SelectMany(p => p.Value.Select(e => (new HistoryItem { Imdb = p.Key, Kind = "tv" }, ((int, int)?)e))))
            .ToList();

    /// <summary>The episode <paramref name="index"/> of this release was played as, from the episode page: one file, or the last one played.</summary>
    public (int, int)? PlayedAs(HistoryItem item, int index)
    {
        if ((item.Files?.Count ?? 0) > 1 && item.LastFileIndex != index) return null;
        var id = Links.FirstOrDefault(l => l.Value == item.Uri).Key;
        var parts = id?.Split(':');
        return parts is { Length: >= 3 } && int.TryParse(parts[^2], out var s) && int.TryParse(parts[^1], out var e) ? (s, e) : null;
    }

    /// <summary>Closed part-way: Stremio keeps the spot, for a reinstall or another device. Finished went as watched instead.</summary>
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
        foreach (var page in Layers.Children.OfType<FrameworkElement>().ToList()) CloseLayer(page);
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

    // ── Feedback ────────────────────────────────────────────────────────────

    DispatcherTimer? toastTimer;
    /// <summary>Which toast is up: one fading out must not take down the one that replaced it.</summary>
    int toastTurn;

    public void Toast(string message, bool bad = false)
    {
        var mine = ++toastTurn;
        ToastText.Text = message;
        ToastIcon.SetResourceReference(Controls.Icon.ForegroundProperty, bad ? "Danger" : "Accent");
        // Up from the foot the first time; a second message while one is showing swaps the words in place.
        if (ToastBar.Visibility != Visibility.Visible) Motion.Enter(ToastBar, 14, 0, Motion.Fast);
        else Motion.Fade(ToastBar, 1, 80);
        ToastBar.Visibility = Visibility.Visible;
        toastTimer?.Stop();
        var timer = toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(bad ? 5 : 3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Motion.Fade(ToastBar, 0, Motion.Fast, () => { if (mine == toastTurn) ToastBar.Visibility = Visibility.Collapsed; });
        };
        timer.Start();
    }

    Action? confirmAction;
    /// <summary>Run when the box is turned down — Cancel or a click beside it — not when it is said yes to.</summary>
    Action? confirmCancel;

    public void Confirm(string title, string? message, string confirmLabel, Action onConfirm, string icon = "trash-2", bool destructive = true, Action? onCancel = null)
    {
        confirmCancel = onCancel;
        ConfirmTitle.Text = title;
        ConfirmMessage.Text = message ?? "";
        ConfirmMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        ConfirmOk.Content = confirmLabel;
        ConfirmOk.Style = (Style)FindResource(destructive ? "PillDanger" : "PillAccent");
        ConfirmIcon.Kind = icon;
        ConfirmIcon.SetResourceReference(Controls.Icon.ForegroundProperty, destructive ? "Danger" : "Accent");
        ConfirmBadge.SetResourceReference(Border.BackgroundProperty, destructive ? "DangerSoft" : "AccentSoft");
        confirmAction = onConfirm;
        if (ConfirmLayer.Visibility != Visibility.Visible)
        {
            Motion.Enter(ConfirmLayer, 0, 0, Motion.Fast);
            Motion.Pop(ConfirmCard);
        }
        ConfirmLayer.Visibility = Visibility.Visible;
    }

    void CloseConfirm()
    {
        ConfirmLayer.Visibility = Visibility.Collapsed;
        confirmAction = null;
        confirmCancel = null;
    }

    void OnConfirmOk(object sender, RoutedEventArgs e)
    {
        var action = confirmAction;
        CloseConfirm();
        action?.Invoke();
    }

    void TurnDown()
    {
        var cancel = confirmCancel;
        CloseConfirm();
        cancel?.Invoke();
    }

    void OnConfirmCancel(object sender, RoutedEventArgs e) => TurnDown();
    void OnConfirmBackdrop(object sender, MouseButtonEventArgs e) => TurnDown();
    void OnSwallow(object sender, MouseButtonEventArgs e) => e.Handled = true;

    public void AskClearHistory() => Confirm(
        "Clear watch history?",
        $"{HistoryList.Count} item(s) and their resume points will be deleted.",
        "Clear all",
        () => HistoryList = History.Clear());

    /// <summary>A library row is a title: removing it takes every release it was played from.</summary>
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

    protected override async void OnClosing(CancelEventArgs e)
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
        // Out of sight already; fast-resume data is saved within this, but a tracker that
        // never answers must not keep the process alive in the background for long.
        try { await Cleanup().WaitAsync(TimeSpan.FromSeconds(8)); } catch { }
        Application.Current.Shutdown();
    }
}
