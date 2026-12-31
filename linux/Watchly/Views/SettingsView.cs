using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>windows/Watchly/Views/SettingsView.cs: src/screens/SettingsScreen.tsx, plus what a desktop download client needs.</summary>
public sealed partial class SettingsView : UserControl, IDisposable
{
    readonly MainWindow shell = MainWindow.Shell;
    readonly StackPanel page = new() { Margin = new Thickness(24, 8, 24, 32) };

    static readonly (int Kbps, string Label)[] Limits = { (0, "Unlimited"), (1024, "1 MB/s"), (5 * 1024, "5 MB/s"), (10 * 1024, "10 MB/s") };

    public SettingsView()
    {
        var (root, _, body) = Ui.Screen("Settings");
        scroller = new ScrollViewer { VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = page };
        body.Content = scroller;
        Content = root;
        var (box, input, _) = Ui.SearchField("Search settings", 44, 10);
        box.Margin = new Thickness(0, 0, 0, 14);
        searchBox = box;
        search = input;
        search.TextChanged += (_, _) => RenderList();
        // Hidden, it is drawn when it is shown: the volume alone, turned in the player, drew it at every step.
        shell.SettingsChanged += OnSettings;
        shell.LibraryChanged += OnLibrary;
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && IsVisible) Render(); };
        this.OnShown(() => { if (dirty) OnSettings(); });
        Updates.Changed += OnUpdate;
        Render();
    }

    /// <summary>Something changed while the player or another page was over this one.</summary>
    bool dirty;

    void OnSettings()
    {
        if (IsEffectivelyVisible) Render(); else dirty = true;
    }

    // Not while something is being typed here: a sync landing mid-word drew the page again under the viewer.
    void OnLibrary() { if (!Typing) OnSettings(); }

    void OnUpdate() => Avalonia.Threading.Dispatcher.UIThread.Post(OnLibrary);

    public void Dispose()
    {
        shell.SettingsChanged -= OnSettings;
        shell.LibraryChanged -= OnLibrary;
        Updates.Changed -= OnUpdate;
    }

    readonly ScrollViewer scroller;
    readonly Border searchBox;
    readonly TextBox search;
    /// <summary>The cards side by side, as many as the window has room for.</summary>
    readonly ColumnWrap list = new() { MinColumn = 440 };
    /// <summary>The page open, by its title; null is the list of them.</summary>
    string? current;

    AppSettings S => shell.Settings;

    void Set(AppSettings next) => shell.ChangeSettings(next);

    void Go(string? to)
    {
        current = to;
        Render();
        scroller.Offset = default;
    }

    /// <summary>One line of the settings list; Words are what else it answers to in the search.</summary>
    sealed record Entry(string Icon, string Title, string Hint, string Words, Action Open, string Tint = "Text")
    {
        public bool Matches(string query) => new[] { Title, Hint, Words }.Any(s => s.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    List<List<Entry>> Entries()
    {
        var groups = new List<List<Entry>>();
        if (Updates.Found is { } r)
            groups.Add(new() { new("download", "Update available", $"Version {r.Version}  ·  {Format.Bytes(r.Size)}", "new version upgrade", () => shell.DownloadUpdate(r), "Accent") });
        groups.Add(new()
        {
            new("user", "Account", "Profile, PIN, Stremio and Nuvio", "lock sign in login hint", () => Go("Account")),
            new("users", "Switch profile", "Change to a different profile", "", shell.ShowProfiles),
        });
        groups.Add(new()
        {
            new("palette", "Appearance", "Language, theme, accent colour and home screen genres", "light dark language accent colour amoled stories in your language hide spoilers watched titles tint the pages edit home screen rows", () => Go("Appearance")),
            new("award", "Your stats", "Hours watched, favourites and streaks", "statistics year recap hours", () => Go("Your stats")),
        });
        groups.Add(new()
        {
            new("radio", "Streaming", "Trackers and how the cache works", "magnet storage buffer before playing source quality largest size filter cam 4k 1080p", () => Go("Streaming")),
            new("play", "Playback", "Skip intros, default audio and subtitles", "player audio subtitles language track play in another app vlc mpv are you still watching? content warnings age rating night mode loud quiet second subtitle language size yellow box style outline shadow position subtitle font hide sound descriptions", () => Go("Playback")),
            // ponytail: shown whether or not this build has the relay; the page says when it hasn't.
            new("users", "Watch party", "Join one, and how yours runs", "together friends group sync invite", () => Go("Watch party")),
            new("download", "Downloads", "Folder, speed limits and seeding", "upload", () => Go("Downloads")),
        });
        // A kids profile has no say in where streams come from.
        if (!KidsMode.On) groups.Add(SourceEntries());
        groups.Add(new()
        {
            new("link", "Integrations", "Simkl, MDBList and AniList", "tracking watched sync anime anilist", () => Go("Integrations")),
            new("key", "Services", "SubDL and TorBox keys", "subtitles api", () => Go("Services")),
        });
        groups.Add(new()
        {
            new("hard-drive", "Storage", "Backup, cache, history and saved torrent info", "clear delete backup restore export import", () => Go("Storage")),
            new("refresh-cw", "Check for updates", $"You have version {Updates.Version}", "new version upgrade", () => _ = Updates.CheckNow(m => shell.Toast(m))),
            new("globe", "Watchly website", "Downloads for every device, and how Watchly works", "site download homepage", () => Ui.Open(Updates.Website)),
        });
        groups.Add(new()
        {
            new("info", "Legal notice", "Watchly is a media player only", "disclaimer copyright dmca", () => Go("Legal notice")),
            new("lock", "Privacy policy", "What stays here and what is sent", "data", () => Go("Privacy policy")),
            new("file", "Terms and conditions", "The rules for using Watchly", "agreement licence", () => Go("Terms and conditions")),
        });
        groups.Add(new() { new("sliders", "Experimental", "New things to try, starting with an equalizer", "equalizer sound bass voices", () => Go("Experimental")) });
        if (WhatsNew.Now.Count > 0) groups.Add(new() { new("award", "What's new", $"New in version {Updates.Version}", "update changelog release notes features", shell.ShowWhatsNew) });
        return groups;
    }

    /// <summary>The settings as cards of rows; searching runs them together into one card of what matches.</summary>
    void RenderList()
    {
        list.Children.Clear();
        var query = (search.Text ?? "").Trim();
        var groups = Entries();
        var shown = query.Length == 0 ? groups : new List<List<Entry>> { groups.SelectMany(g => g).Where(e => e.Matches(query)).ToList() }.Where(g => g.Count > 0).ToList();
        if (shown.Count == 0) list.Children.Add(Ui.Text("No settings match", "Meta", "Faint", 13));
        foreach (var group in shown)
        {
            var rows = new StackPanel();
            foreach (var e in group) rows.Children.Add(EntryRow(e));
            var card = Ui.Card(rows, "Surface", 18, new Thickness(0, 4, 0, 4));
            card.Margin = new Thickness(0, 0, 12, 12);
            list.Children.Add(card);
        }
    }

    static Control EntryRow(Entry e)
    {
        var icon = Ui.Brushed(new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), Child = Ui.Glyph(e.Icon, 18, e.Tint) }, "Tint");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Children = { Ui.Text(e.Title, "Label", "Text", 15, FontWeight.SemiBold), Ui.Text(e.Hint, "Meta", "Faint", 13) } };
        // A chevron at the far end: the line opens something, it is not a label.
        var go = Ui.Glyph("chevron-right", 16, "Faint");
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(go, Dock.Right);
        var row = new DockPanel { Margin = new Thickness(8, 7, 8, 7), Children = { icon, go, words } };
        var b = Ui.Button(row, e.Open, "Row");
        // Inset from the card's edge and rounded, so the wash under the pointer stays inside the card's corners.
        b.Margin = new Thickness(6, 2, 6, 2);
        b.CornerRadius = new CornerRadius(12);
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        return b;
    }

    void Render()
    {
        dirty = false;
        page.Children.Clear();
        if (current is null)
        {
            page.Children.Add(searchBox);
            page.Children.Add(list);
            RenderList();
            var version = Ui.Text($"Version {Updates.Version}", "Meta", "Faint", 12);
            version.Margin = new Thickness(4, 4, 0, 0);
            page.Children.Add(version);
            var credit = Ui.Text("This product uses the TMDB API but is not endorsed or certified by TMDB.", "Meta", "Faint", 11);
            credit.Margin = new Thickness(4, 2, 0, 0);
            page.Children.Add(credit);
            return;
        }
        var back = Ui.Round("arrow-left", () => Go(null), "Text", "Tint", 40, 20, "Back");
        var heading = Ui.Text(current, "TitleText", "Text", 22, FontWeight.Bold);
        heading.Margin = new Thickness(12, 0, 0, 0);
        heading.VerticalAlignment = VerticalAlignment.Center;
        page.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16), Children = { back, heading } });

        switch (current)
        {
            case "Account":
                if (shell.Who is { } me) page.Children.Add(ProfileGroup(me));
                var accounts = Ui.Text("Accounts", "TitleText", "Text", 18, FontWeight.Bold);
                accounts.Margin = new Thickness(0, 0, 0, 12);
                page.Children.Add(accounts);
                page.Children.Add(StremioGroup());
                page.Children.Add(NuvioGroup());
                break;
            case "Appearance": Appearance(); break;
            case "Your stats": page.Children.Add(StatsView.Build(shell)); break;
            case "Streaming":
                page.Children.Add(Note("How storage works here",
                    "A stream keeps the pieces you watch in a cache and clears it when you stop, unless you turn that off under Storage. " +
                    "Downloads go to your downloads folder, resume where they left off after a restart, and play in VLC's engine — every format and audio track is supported."));
                var grades = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
                foreach (var g in SourceRules.Grades) grades.Children.Add(Choice(g, !S.HiddenGrades.Contains(g), () => Set(S.WithGrade(g))));
                page.Children.Add(Group("Sources", new StackPanel
                {
                    Children =
                    {
                        Row("Source quality", "Switch off what you never want to be offered. CAM is a film recorded in a cinema; Other doesn't say what it is."), grades,
                        ChoiceRow("Largest source", "Bigger files are left out. One whose size isn't known still shows, and so do your own media server's files.",
                            SourceRules.SizeCaps.Select(gb => ($"{gb}", SourceRules.SizeCapLabel(gb))).ToArray(), $"{S.MaxSourceGb}", v => Set(S with { MaxSourceGb = int.Parse(v) })),
                    },
                }));
                page.Children.Add(Group("Startup speed", new StackPanel
                {
                    Children =
                    {
                        Row("Add public trackers", "Bare magnet links resolve much faster than over DHT alone",
                            Toggle(S.AddTrackers, v => Set(S with { AddTrackers = v }))),
                        ChoiceRow("Buffer before playing", "Larger starts slower but is steadier on a weak swarm.",
                            AppSettings.Buffers.Select(mb => ($"{mb}", $"{mb} MB")).ToArray(), $"{S.BufferMb}", v => Set(S with { BufferMb = int.Parse(v) })),
                    },
                }));
                break;
            case "Playback": PlaybackPage(); break;
            case "Experimental": ExperimentalPage(); break;
            case "Watch party": PartyPage(); break;
            case "Downloads": DownloadsPage(); break;
            case "Media servers": MediaServersPage(); break;
            case "Plugins": PluginsPage(); break;
            case "Integrations": Integrations(); break;
            case "Services":
                page.Children.Add(SubdlGroup());
                page.Children.Add(TorBoxGroup());
                break;
            case "Storage": StoragePage(); break;
            case "Legal notice": page.Children.Add(AgreementView.Sections(Legal.Notice)); break;
            case "Privacy policy":
                page.Children.Add(Row("Count this device", "On days you open Watchly, it adds one to a total of devices in each country. No ID is sent, and nothing about what you watch.", Toggle(DailyCount.On, v => DailyCount.On = v)));
                page.Children.Add(AgreementView.Sections(Legal.Privacy));
                break;
            case "Terms and conditions": page.Children.Add(AgreementView.Sections(Legal.Terms)); break;
        }
    }

    /// <summary>The chip that asks for a program or a font of one's own: no path or font is called this.</summary>
    const string Own = "?";

    void PlaybackPage()
    {
        // The one picked by hand isn't among those found.
        var players = OtherPlayers.Found().Select(p => (p.Path, p.Name)).ToList();
        if (S.ExternalPlayer.Length > 0 && players.All(p => p.Path != S.ExternalPlayer)) players.Add((S.ExternalPlayer, OtherPlayers.NameOf(S.ExternalPlayer)));
        page.Children.Add(Group("Playback", new StackPanel
        {
            Children =
            {
                ChoiceRow("Play in another app", "Every film and episode opens in the player you pick, streamed through Watchly. It can't say where you stopped, so that isn't kept. Watch parties stay in Watchly.",
                    players.Prepend((Path: "", Name: "Watchly's own player")).Append((Own, "Another program")).ToArray(), S.ExternalPlayer,
                    v => { if (v == Own) PickPlayer(); else Set(S with { ExternalPlayer = v }); }, v => v is not ("" or Own)),
                Row("Faster start", "While a title's page is open, the video Play would open starts loading, so it begins almost at once.",
                    Toggle(S.WarmUp, v => Set(S with { WarmUp = v }))),
                Row("Are you still watching?", "After three episodes in a row with nobody touching the player, it asks before going on.",
                    Toggle(S.StillWatching, v => Set(S with { StillWatching = v }))),
                Row("Content warnings", "As a film or episode starts: its age rating, and how much violence, language and the like viewers say it has.",
                    Toggle(S.ContentWarnings, v => Set(S with { ContentWarnings = v }))),
                Row("Skip intros automatically", "Where an episode's intro is known, jump past it instead of showing the Skip intro button. Once per episode — seek back to watch it.",
                    Toggle(S.AutoSkipIntro, v => Set(S with { AutoSkipIntro = v }))),
                Row(S.NightMode ? "Night mode on" : "Night mode off", "Voices and quiet sounds louder, loud scenes held back.",
                    Toggle(S.NightMode, v => Set(S with { NightMode = v }))),
            },
        }));

        var langs = Lang.All.Select(l => (l.Code, l.Name));
        var languages = new StackPanel
        {
            Children =
            {
                ChoiceRow("Default audio", "Each video starts on its track in this language, where it has one.",
                    new[] { ("", "File's default") }.Concat(langs).ToArray(), S.AudioLang, v => Set(S with { AudioLang = v })),
                ChoiceRow("Default subtitles", "Each video turns on its subtitles in this language, where it has them.",
                    new[] { ("", "Off") }.Concat(langs).ToArray(), S.DefaultSubLang, v => Set(S with { DefaultSubLang = v })),
            },
        };
        // Only once there is a first for it to stand in for.
        if (S.DefaultSubLang.Length > 0)
            languages.Children.Add(ChoiceRow("Second subtitle language", S.DefaultSubLang2.Length == 0 ? "If missing: off" : $"If missing: {langs.FirstOrDefault(l => l.Code == S.DefaultSubLang2).Name}",
                new[] { ("", "Off") }.Concat(langs).ToArray(), S.DefaultSubLang2, v => Set(S with { DefaultSubLang2 = v })));
        page.Children.Add(Group("Languages", languages));

        var ownFont = S.SubFont is not ("" or "serif");
        var subtitles = new StackPanel
        {
            Children =
            {
                ChoiceRow("Size", null, AppSettings.SubSizes.Select(z => (z.Key, PlayerView.SizeName(z.Key))).ToArray(), S.SubSize, v => Set(S with { SubSize = v })),
                Row("Yellow", null, Toggle(S.SubYellow, v => Set(S with { SubYellow = v }))),
                Row("Box behind", null, Toggle(S.SubBox, v => Set(S with { SubBox = v }))),
                ChoiceRow("Subtitle style", null, AppSettings.SubEdges, S.SubEdge, v => Set(S with { SubEdge = v, SubBox = false })),
                ChoiceRow("Subtitle position", "How far up the picture the words sit.",
                    AppSettings.SubRaises.Select(r => (r.Key.ToString(), r.Label)).ToArray(), S.SubRaise.ToString(), v => Set(S with { SubRaise = int.Parse(v) })),
                ChoiceRow("Subtitle font", null, new[] { ("", "Standard"), ("serif", "Serif"), ownFont ? (S.SubFont, S.SubFont) : (Own, "Your own font") }, S.SubFont, v =>
                {
                    pickingFont = v is not ("" or "serif") && !pickingFont;
                    if (v is "" or "serif") Set(S with { SubFont = v });
                    else Render();
                }, v => ownFont && v == S.SubFont),
            },
        };
        if (pickingFont) subtitles.Children.Add(FontList());
        subtitles.Children.Add(Row("Hide sound descriptions", "Leaves out what is there for those who can't hear, such as [door creaks] and who is speaking. In subtitle files only, not in subtitles inside the film.",
            Toggle(S.HideSounds, v => Set(S with { HideSounds = v }))));
        page.Children.Add(Group("Subtitles", subtitles));
    }

    async void PickPlayer()
    {
        string? program;
        if (OperatingSystem.IsMacOS())
        {
            // A Mac app is a folder, which Avalonia's dialogs won't hand over: the Mac's own list of apps, then the program inside.
            var app = await Ask("/usr/bin/osascript", "-e", "POSIX path of (choose application as alias)");
            if (app.Length == 0) return;
            // IINA takes a film by a second program beside its own, the one Found knows.
            program = OtherPlayers.Found().Select(p => p.Path).FirstOrDefault(p => p.StartsWith(app))
                ?? Path.Combine(app, "Contents/MacOS", await Ask("/usr/bin/defaults", "read", Path.Combine(app, "Contents/Info"), "CFBundleExecutable"));
            if (!File.Exists(program)) { shell.Toast($"Couldn't open {app}", true); return; }
        }
        else
        {
            if (Storage is not { } storage) return;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Play in another app" });
            program = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }
        if (program is not null) Set(S with { ExternalPlayer = program });
    }

    /// <summary>What one of the Mac's own tools answers; "" when it won't, as when its dialog is cancelled.</summary>
    static async Task<string> Ask(string tool, params string[] args)
    {
        try
        {
            using var ask = Process.Start(new ProcessStartInfo(tool, args) { RedirectStandardOutput = true })!;
            return (await ask.StandardOutput.ReadToEndAsync()).Trim();
        }
        catch (Exception e)
        {
            Log.Warn("app", $"{tool}: {e.Message}");
            return "";
        }
    }

    /// <summary>The list of fonts is open, and what is typed over it: both kept across the page being drawn again.</summary>
    bool pickingFont;
    string fontQuery = "";

    /// <summary>The fonts on this computer, hundreds on some: narrowed by typing, in a box that scrolls on its own.</summary>
    Control FontList()
    {
        // A dot in front is a Mac's own, kept from the lists of fonts.
        var fonts = FontManager.Current.SystemFonts.Select(f => f.Name).Where(f => !f.StartsWith('.')).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var scroll = Ui.Scroll(new WrapPanel());
        scroll.MaxHeight = 264;
        scroll.Margin = new Thickness(0, 12, 0, 0);
        void Show()
        {
            // A new panel each time: the last one may still be filling.
            var chips = new WrapPanel();
            scroll.Content = chips;
            Ui.Fill(chips, fonts.Where(f => f.Contains(fontQuery.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList(), f => chips.Children.Add(Choice(f, f == S.SubFont, () =>
            {
                pickingFont = false;
                Set(S with { SubFont = f });
            }, named: true)));
        }
        var (box, input, _) = Ui.SearchField("Search", 44, 10);
        input.Text = fontQuery;
        input.TextChanged += (_, _) => { fontQuery = input.Text ?? ""; Show(); };
        Show();
        return new StackPanel { Margin = new Thickness(0, 0, 0, 12), Children = { box, scroll } };
    }

    /// <summary>Joining a party by its link, and how one led from here runs — the phone's and TV's settings.</summary>
    void PartyPage()
    {
        if (!Party.Enabled)
        {
            page.Children.Add(Note("Not in this build", "This copy of Watchly was built without the watch party relay."));
            return;
        }
        page.Children.Add(Note("How it works",
            "Start one with Watch party in the player, and send the link it copies. Everyone streams the film on their own device — phone, TV or PC; " +
            "only play, pause and the spot are shared, encrypted, with no account."));
        page.Children.Add(Group("Watch party",
            Row("Watch parties", "Off, the player has no party button and invite links are turned away. Turning it off leaves any party you're in.",
                Toggle(S.PartyOn, v =>
                {
                    Set(S with { PartyOn = v });
                    if (!v)
                    {
                        Party.Leave();
                        Party.Forget();
                    }
                }))));
        if (!S.PartyOn) return;

        var link = Field("Party code, like K7Q2-M9XD");
        void JoinNow()
        {
            if (Party.Join(link.Text ?? "") is null) shell.Toast("That isn't a party code — it's 8 letters and numbers, like K7Q2-M9XD.", true);
            else shell.Toast("Joining the watch party…");
        }
        OnEnter(link, JoinNow);
        var join = Pill("Join", JoinNow, primary: true);
        join.Margin = new Thickness(10, 0, 0, 10);
        if (!KidsMode.On) page.Children.Add(Group("Join a party", Party.Room is { } now
            ? Row(now.Leader ? "You're leading a party" : "You're in a party", "Leave it from Watch party in the player.")
            : new StackPanel { Children = { Row("Join with a code", "The 8-character code the leader shares (an older invite link works too). Watchly shows what it would play and asks before it starts."), new StackPanel { Orientation = Orientation.Horizontal, Children = { Input("link", link), join } } } }));

        var name = Field(shell.Who?.Name ?? "Your name");
        name.Text = S.PartyName;
        name.MaxLength = 24;
        void SaveName() { if ((name.Text ?? "").Trim() != S.PartyName) Set(S with { PartyName = (name.Text ?? "").Trim() }); }
        name.LostFocus += (_, _) => SaveName();
        OnEnter(name, SaveName);
        page.Children.Add(Group("Your name", new StackPanel { Children = { Row("What the others see", $"Left blank, it is the profile's name{(shell.Who is { } who ? $", {who.Name}" : "")}."), Input("user", name) } }));

        page.Children.Add(Group("When you lead",
            new StackPanel
            {
                Children =
                {
                    ChoiceRow("Guests' requests", "When a guest asks to pause, play or jump.",
                        new[] { ("ask", "Ask me"), ("allow", "Allow at once"), ("off", "Ignore") }, S.PartyAsks, v => Set(S with { PartyAsks = v })),
                    ChoiceRow("Wait for slow connections", "The film pauses for anyone whose stream stops to load, for this long at most.",
                        new[] { ("0", "Don't wait"), ("30", "30 s"), ("60", "1 min"), ("120", "2 min") }, S.PartyWaitSec.ToString(), v => Set(S with { PartyWaitSec = int.Parse(v) })),
                },
            }));

        page.Children.Add(Group("When you watch",
            new StackPanel
            {
                Children =
                {
                    Row("Smooth catch-up", "A small gap to the leader closes by playing up to 8% faster or slower. Off, the player jumps instead.",
                        Toggle(S.PartySmooth, v => Set(S with { PartySmooth = v }))),
                    Row("Chat messages on the picture", "A new message shows over the film for a moment while the party panel is shut.",
                        Toggle(S.PartyShowChat, v => Set(S with { PartyShowChat = v }))),
                    Row("Reactions on the picture", "Reactions float up over the film.",
                        Toggle(S.PartyShowReactions, v => Set(S with { PartyShowReactions = v }))),
                },
            }));
    }

    /// <summary>Waiting on a tracking account's approval: the code, and how to stop waiting.</summary>
    readonly Dictionary<Tracker, (TrackerCode Code, CancellationTokenSource Stop)> connecting = new();

    void Integrations()
    {
        var hint = Ui.Text("What you finish here is marked watched on your accounts, and what they have watched shows here. You sign in on each service's own page, so your password never comes to Watchly.", "Meta", "Faint", 13);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 0, 0, 12);
        page.Children.Add(hint);
        foreach (var t in Trackers.All) page.Children.Add(TrackerRow(t));
        page.Children.Add(AniListRow());
    }

    /// <summary>A service's logo by its domain, from Google's favicon service, as the phone's and the TV's.</summary>
    internal static Border Logo(string domain, double size, double radius, int px) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(radius), ClipToBounds = true,
        Child = Images.View($"https://www.google.com/s2/favicons?sz={px}&domain={domain}", px, Stretch.Uniform),
    };

    /// <summary>AniList, for anime: Connect opens AniList's own page, which hands the sign-in back to Watchly by a watchly://anilist link.</summary>
    Control AniListRow()
    {
        var logo = Logo(AniList.Site, 38, 10, 64);
        logo.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(logo, Dock.Left);
        Control? action = !AniList.Available ? null
            : AniList.Connected ? Ui.Action("Disconnect", "x", () => { AniList.Disconnect(); Render(); })
            : Ui.Action("Connect", "link", () => { Ui.Open(AniList.StartSignIn()); shell.Toast("Approve Watchly on AniList's page — it brings you back here."); }, primary: true);
        var row = Row(AniList.Name, !AniList.Available ? "Not set up in this build" : AniList.Connected ? (AniList.User is { } u ? $"Connected as {u}" : "Connected") : "Anime only · not connected", action);
        return new DockPanel { Children = { logo, row } };
    }

    async void Connect(Tracker t)
    {
        using var stop = new CancellationTokenSource();
        try
        {
            var code = await t.Start();
            connecting[t] = (code, stop);
            Render();
            Ui.Open(code.Link);
            if (!await t.Await(code, stop.Token)) shell.Toast("That didn't go through — connect again for a new code", true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or TrackerRefused or System.Text.Json.JsonException)
        {
            shell.Toast($"Couldn't reach {t.Name}", true);
        }
        finally
        {
            connecting.Remove(t);
            Render();
        }
    }

    /// <summary>A tracking account: its logo, and Connect, which opens its own page with the code filled in.</summary>
    Control TrackerRow(Tracker t)
    {
        var waiting = connecting.TryGetValue(t, out var pending);
        var logo = Logo(t.Site, 38, 10, 64);
        logo.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(logo, Dock.Left);
        Control? action = !t.Available ? null
            : t.Connected ? Ui.Action("Disconnect", "x", t.Disconnect)
            : waiting ? Ui.Action("Cancel", "x", () => pending.Stop.Cancel())
            : Ui.Action("Connect", "link", () => Connect(t), primary: true);
        var row = Row(t.Name, !t.Available ? "Not set up in this build" : t.Connected ? "Connected" : waiting ? "Waiting for your approval…" : "Not connected", action);
        var box = new StackPanel { Children = { new DockPanel { Children = { logo, row } } } };
        if (waiting)
        {
            var open = Ui.Button(Ui.Text("Open the page again", "Label", "Accent", 13, FontWeight.SemiBold), () => Ui.Open(pending.Code.Link));
            open.HorizontalAlignment = HorizontalAlignment.Left;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0), Children = { Ui.Text(pending.Code.UserCode, "TitleText", "Text", 28, FontWeight.Bold), open } };
            box.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 12), Children = { Qr(pending.Code.Link), words } });
        }
        return box;
    }

    void Appearance()
    {
        // Every language at once, each in its own words: on a wide window the whole list fits, nothing to scroll.
        page.Children.Add(Group("App language", new StackPanel
        {
            Children =
            {
                ChoiceRow("App language", "Watchly's words in your language.",
                    new[] { ("", "Device language") }.Concat(I18n.Languages.Select(l => (l.Tag, l.Name))).ToArray(),
                    S.Language ?? "", v => Set(S with { Language = v })),
                Row("Stories in your language", "What a film or episode is about, and episodes' names, where TMDB has them translated.", Toggle(S.LocalDetails, v => Set(S with { LocalDetails = v }))),
            },
        }));

        page.Children.Add(Group("Appearance", new StackPanel
        {
            Children =
            {
                ChoiceRow("Theme", "Match the system, or lock light or dark",
                    new[] { ("system", "System"), ("light", "Light"), ("dark", "Dark") }, S.ThemeMode, v => Set(S with { ThemeMode = v })),
                Row("AMOLED black", "Pure black pages in the dark theme, for OLED screens", Toggle(S.Amoled, v => Set(S with { Amoled = v }))),
                ChoiceRow("Title page", S.Cinematic ? "A soft, blurred copy of the title's picture behind the page." : S.ArtTint ? "The page takes on the colours of its picture." : "The theme's own background.",
                    new[] { ("cinematic", "Cinematic"), ("tint", "Colours from artwork"), ("plain", "Plain") }, S.Cinematic ? "cinematic" : S.ArtTint ? "tint" : "plain",
                    v => Set(v == "cinematic" ? S with { Cinematic = true } : S with { Cinematic = false, ArtTint = v == "tint" })),
                Row("Hide spoilers", "Episodes you haven't begun keep their picture blurred, and their name and story hidden.", Toggle(S.HideSpoilers, v => Set(S with { HideSpoilers = v }))),
                Row("Hide watched titles", "Films you've seen and series you've started are left out as you browse. Search and your Library still show them.", Toggle(S.HideWatched, v => Set(S with { HideWatched = v }))),
                Divider(),
                AccentPicker(),
                Row("Tint the pages", "Backgrounds and cards take on a little of the accent colour too.", Toggle(S.TintPages, v => Set(S with { TintPages = v }))),
                Divider(),
                Row("Home screen rows", "Move rows up or down, or hide them. Each profile keeps its own.", Ui.Button("Edit Home", shell.EditHome, "Pill")),
            },
        }));

        var genres = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var g in Meta.Genres)
        {
            var on = S.Genres.Contains(g);
            var chip = Ui.Chip(g, on, () => Set(S with { Genres = on ? S.Genres.Where(x => x != g).ToList() : S.Genres.Append(g).ToList() }), style: "ChoiceChip");
            chip.Margin = new Thickness(0, 0, 8, 8);
            genres.Children.Add(chip);
        }
        page.Children.Add(Group("Your genres", new StackPanel
        {
            Children =
            {
                Row("Favourite genres", S.Genres.Count > 0 ? $"{S.Genres.Count} chosen — these lead the home page" : "Pick a few and the home page opens with them"),
                genres,
            },
        }));
    }

    void DownloadsPage()
    {
        var folder = Ui.Button(Ui.Text("Change", "Label", "Accent", 13, FontWeight.SemiBold), PickDownloadFolder);
        var openFolder = Ui.Button(Ui.Text("Open", "Label", "Muted", 13), () =>
        {
            Directory.CreateDirectory(S.DownloadDir);
            try { Ui.Launch(S.DownloadDir); } catch (Exception e) { shell.Toast($"Couldn't open the folder: {e.Message}", true); }
        });
        openFolder.Margin = new Thickness(0, 0, 16, 0);
        page.Children.Add(Group("Downloads", new StackPanel
        {
            Children =
            {
                Row("Download folder", S.DownloadDir, new StackPanel { Orientation = Orientation.Horizontal, Children = { openFolder, folder } }),
                Divider(),
                ChoiceRow("Download speed limit", "Leave room for everything else on the connection",
                    Limits.Select(l => (l.Kbps.ToString(), l.Label)).ToArray(), S.MaxDownloadKbps.ToString(), v => Set(S with { MaxDownloadKbps = int.Parse(v) })),
                Divider(),
                ChoiceRow("Upload speed limit", "What the swarm gets back while you download",
                    Limits.Select(l => (l.Kbps.ToString(), l.Label)).ToArray(), S.MaxUploadKbps.ToString(), v => Set(S with { MaxUploadKbps = int.Parse(v) })),
                Divider(),
                Row("Keep seeding when done", "Share a finished download until you stop it on the Downloads tab",
                    Toggle(S.SeedAfterDownload, v => Set(S with { SeedAfterDownload = v }))),
            },
        }));
    }

    IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    async void PickDownloadFolder()
    {
        if (Storage is not { } storage) return;
        var start = Directory.Exists(S.DownloadDir) ? await storage.TryGetFolderFromPathAsync(S.DownloadDir) : null;
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Where should downloads go?", SuggestedStartLocation = start });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) Set(S with { DownloadFolder = path });
    }

    static readonly FilePickerFileType BackupFile = new("Watchly backup") { Patterns = new[] { "*.json" } };

    /// <summary>The phone's Backup: the library as one file, and back again.</summary>
    Control BackupGroup()
    {
        var save = Ui.Button(Ui.Text("Back up", "Label", "Accent", 13, FontWeight.SemiBold), async () =>
        {
            if (Storage is not { } storage) return;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = $"watchly-backup-{DateTime.Now:yyyy-MM-dd}.json", DefaultExtension = "json", FileTypeChoices = new[] { BackupFile },
            });
            if (file is null) return;
            try
            {
                await using var stream = await file.OpenWriteAsync();
                if (stream.CanSeek) stream.SetLength(0);
                await using var writer = new StreamWriter(stream);
                await writer.WriteAsync(Backup.Export());
                shell.Toast("Backup saved");
            }
            catch (Exception ex) { shell.Toast($"Couldn't write the backup: {ex.Message}", true); }
        });
        var restore = Ui.Button(Ui.Text("Restore", "Label", "Accent", 13, FontWeight.SemiBold), async () =>
        {
            if (Storage is not { } storage) return;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Restore a backup", FileTypeFilter = new[] { BackupFile, FilePickerFileTypes.All } });
            if (files.Count == 0) return;
            try
            {
                // A backup is kilobytes; anything far larger is not one.
                if ((await files[0].GetBasicPropertiesAsync()).Size > 8UL << 20) throw new InvalidDataException("That file is not a Watchly backup");
                await using var stream = await files[0].OpenReadAsync();
                var parts = Backup.Restore(await new StreamReader(stream).ReadToEndAsync());
                shell.AfterRestore();
                shell.Toast($"Restored {parts} parts of the library");
            }
            catch (Exception ex) { shell.Toast(ex.Message, true); }
        });
        restore.Margin = new Thickness(16, 0, 0, 0);
        return Group("Backup", Row("Your library",
            "History, resume points, lists, searches, stats, settings and addons as one file. It holds your addon links: keep it to yourself. Downloads are not in it — they are files on this PC.",
            new StackPanel { Orientation = Orientation.Horizontal, Children = { save, restore } }));
    }

    void StoragePage()
    {
        page.Children.Add(BackupGroup());
        var clear = Ui.Button(Row("Clear watch history", shell.HistoryList.Count > 0 ? $"{shell.HistoryList.Count} item(s) stored" : "Nothing stored",
            Ui.Glyph("chevron-right", 18, "Faint"), danger: shell.HistoryList.Count > 0), shell.AskClearHistory, "Row");
        clear.IsEnabled = shell.HistoryList.Count > 0;
        var clearMeta = Ui.Button(Row("Clear artwork and title cache", "Posters, plots and shelves load fresh next time",
            Ui.Glyph("chevron-right", 18, "Faint")), () =>
        {
            Meta.ClearCache();
            shell.Toast("Title cache cleared");
        }, "Row");
        var (savedTorrents, savedBytes) = Engine.TorrentEngine.SavedFileListsSize();
        var clearTorrents = Ui.Button(Row("Clear saved torrent info",
            savedTorrents > 0
                ? $"{savedTorrents} torrent file list{(savedTorrents == 1 ? "" : "s")} saved ({Format.Bytes(savedBytes)}) — they open without waiting on the swarm"
                : "Nothing saved — torrents you open are remembered here so they open faster next time",
            Ui.Glyph("chevron-right", 18, "Faint")), () => shell.Confirm(
                "Clear saved torrent info?",
                "Torrents will need to fetch their file lists from the swarm again the next time you open them. Watch history and downloads stay.",
                "Clear",
                () =>
                {
                    var cleared = Engine.TorrentEngine.ClearSavedFileLists();
                    shell.Toast(cleared > 0 ? "Saved torrent info cleared" : "Nothing to clear");
                    Render();
                },
                "trash-2"), "Row");
        clearTorrents.IsEnabled = savedTorrents > 0;
        // Each is a line that does something: the wash under the pointer, reaching a little past the words.
        foreach (var line in new[] { clear, clearMeta, clearTorrents })
        {
            line.Padding = new Thickness(10, 0, 10, 0);
            line.Margin = new Thickness(-10, 0, -10, 0);
            line.CornerRadius = new CornerRadius(8);
        }
        page.Children.Add(Group("Storage", new StackPanel
        {
            Children =
            {
                Row("Delete files after stopping", "Keep the cache small; turn off to re-watch without re-downloading",
                    Toggle(S.RemoveFilesAfterStop, v => Set(S with { RemoveFilesAfterStop = v }))),
                Divider(),
                clearTorrents,
                Divider(),
                clearMeta,
                Divider(),
                clear,
            },
        }));

        var footer = Ui.Text("Watchly · movies and series, ready when you are. You are responsible for what you watch and download.", "Meta", "Faint", 12);
        footer.TextWrapping = TextWrapping.Wrap;
        footer.TextAlignment = TextAlignment.Center;
        footer.Margin = new Thickness(0, 8, 0, 0);
        page.Children.Add(footer);
    }

    /// <summary>
    /// Sign in opens Stremio's link page with the code filled in; while it waits, the code is here with its
    /// QR, to approve on a phone instead, a copy button, and Open in browser to get back to the page.
    /// </summary>
    Control StremioGroup()
    {
        var box = new StackPanel();
        if (Stremio.Connected)
        {
            var import = Pill("Import addons", async () =>
            {
                shell.Toast("Bringing your addons…");
                try
                {
                    var n = await Stremio.ImportAddons();
                    shell.Toast(n == 0 ? "Every addon is here already" : $"Added {n} addon{(n == 1 ? "" : "s")} — see the Addons tab");
                }
                catch (Exception e)
                {
                    shell.Toast(e.Message, true);
                }
            });
            // The other way: the account's list made this PC's, for every device that signs in after.
            var send = Pill("Send my addons to Stremio", async () =>
            {
                shell.Toast("Sending your addons…");
                try
                {
                    var n = await Stremio.PushAddons();
                    shell.Toast($"Your Stremio account now has this PC's {n} addon{(n == 1 ? "" : "s")}");
                }
                catch (Exception e)
                {
                    shell.Toast(e.Message, true);
                }
            });
            box.Children.Add(Actions(import, send, Pill("Sign out", () => { Stremio.Disconnect(); Render(); })));
        }
        else if (shell.StremioPending is { } code)
        {
            box.Children.Add(Ui.Text($"Sign in and approve on the page that opened — or scan this with your phone, or open {code.Link.Replace("https://", "")} on another device.", "Meta", "Faint", 12));
            var copy = Ui.Button(Ui.Glyph("copy", 18, "Muted"), async () =>
            {
                try
                {
                    if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) throw new InvalidOperationException();
                    await clipboard.SetTextAsync(code.Code);
                    shell.Toast("Code copied");
                }
                catch (Exception)
                {
                    shell.Toast("Couldn't reach the clipboard — try again", true);
                }
            }, tooltip: "Copy the code");
            copy.Margin = new Thickness(10, 0, 0, 0);
            var open = Ui.Button(Ui.Text("Open in browser", "Label", "Accent", 13, FontWeight.SemiBold), () => Ui.Open(code.Link));
            var cancel = Ui.Button(Ui.Text("Cancel", "Label", "Muted", 13), () => shell.StremioCode?.Cancel());
            cancel.Margin = new Thickness(16, 0, 0, 0);
            var words = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(20, 0, 0, 0),
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Text(code.Code, "TitleText", "Text", 28, FontWeight.Bold), copy } },
                    new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Children = { open, cancel } },
                },
            };
            box.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Children = { Qr(code.Link), words } });
        }
        else box.Children.Add(Actions(Pill("Sign in to Stremio", () => _ = shell.ConnectStremio(), primary: true)));
        var hint = Stremio.Connected
            ? "Your Stremio library and where you stopped are here, My List is your library there, and what you finish is marked watched. Addons you add or remove here change on your account too."
            : shell.Who?.IsGuest == true
                ? "Your Stremio library, Continue Watching and addons here. As Guest it's forgotten when the app closes."
                : "Your Stremio library, Continue Watching and addons here, kept in step both ways. You sign in on Stremio's own page — your password never comes to Watchly.";
        var status = Stremio.Connected ? Stremio.Email is { } email ? $"Signed in as {email}" : "Signed in"
            : shell.StremioPending is not null ? "Waiting for your approval…" : "Not signed in";
        return AccountCard("stremio.com", "Stremio", Stremio.Connected, status, hint, box);
    }

    /// <summary>
    /// The Account page's card for one service: its logo, its name and who is signed in under it, a line on what it
    /// brings, then its controls — as the phone's account cards show them.
    /// </summary>
    static Control AccountCard(string domain, string name, bool connected, string status, string hint, Control body)
    {
        var logo = Logo(domain, 44, 11, 128);
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) };
        dot.SetResourceReference(Avalonia.Controls.Shapes.Shape.FillProperty, connected ? "Good" : "Faint");
        var titles = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
            Children =
            {
                Ui.Text(name, "Label", "Text", 17, FontWeight.Bold),
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0), Children = { dot, Ui.Text(status, "Meta", connected ? "Text" : "Faint", 13) } },
            },
        };
        var note = Ui.Text(hint, "Meta", "Faint", 13);
        note.TextWrapping = TextWrapping.Wrap;
        note.LineHeight = 19;
        note.MaxWidth = 720;
        note.HorizontalAlignment = HorizontalAlignment.Left;
        note.Margin = new Thickness(0, 14, 0, 16);
        var card = Ui.Card(new StackPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { logo, titles } }, note, body } }, "Surface", 14, new Thickness(22, 20, 22, 22));
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    /// <summary>A button of the Account page: the red one for the main action, the grey one for the rest.</summary>
    static Button Pill(string label, Action onClick, bool primary = false)
    {
        var b = Ui.Button(label, onClick, primary ? "PillAccent" : "Pill");
        b.Margin = new Thickness(0, 0, 10, 10);
        return b;
    }

    static WrapPanel Actions(params Control[] buttons)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, -10) };
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    /// <summary>A text box of the Account page: its icon, then the field, on the raised colour.</summary>
    static Border Input(string icon, Control field)
    {
        var glyph = Ui.Glyph(icon, 16, "Faint");
        glyph.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(glyph, Dock.Left);
        var card = Ui.Card(new DockPanel { Children = { glyph, field } }, "SurfaceAlt", 8, new Thickness(14, 10, 14, 10));
        card.Width = 340;
        card.HorizontalAlignment = HorizontalAlignment.Left;
        card.Margin = new Thickness(0, 0, 0, 10);
        return card;
    }

    /// <summary>The app's borderless text box (the WPF "Field" style); a password field hides what is typed.</summary>
    static TextBox Field(string hint, double size = 15, bool secret = false)
    {
        var box = new TextBox { Watermark = hint, FontSize = size };
        box.Classes.Add("Field");
        if (secret) box.PasswordChar = '•';
        return box;
    }

    /// <summary>Enter in a box, caught before the box itself sees it.</summary>
    static void OnEnter(TextBox box, Action act) => box.AddHandler(KeyDownEvent, (_, e) =>
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        act();
    }, RoutingStrategies.Tunnel);

    /// <summary>The account's Nuvio profiles while asking which one this PC watches as; null otherwise.</summary>
    List<NuvioProfile>? nuvioChoices;
    bool nuvioBusy;

    /// <summary>
    /// Nuvio by email and password — it has no link code — sent only to Nuvio. An account with several profiles is
    /// asked which; signed in, its addons come across, and its library and where films were left.
    /// </summary>
    Control NuvioGroup()
    {
        var box = new StackPanel();
        var guestWord = shell.Who?.IsGuest == true ? " As Guest it's forgotten when the app closes." : "";
        // Also straight after signing in, when nothing is saved until a profile is picked: asking only once connected,
        // an account with two profiles was shown the empty sign-in form again and could never get in.
        if (nuvioChoices is { } choices && (Nuvio.Connected || Nuvio.Choosing))
        {
            var ask = Ui.Text("Which Nuvio profile is this?", "Label", "Text", 15, FontWeight.SemiBold);
            ask.Margin = new Thickness(0, 0, 0, 10);
            box.Children.Add(ask);
            var chips = new WrapPanel();
            foreach (var p in choices)
            {
                var chip = Ui.Chip(p.Name, p.Name == Nuvio.ProfileName, () =>
                {
                    Nuvio.Choose(p);
                    nuvioChoices = null;
                    shell.Toast($"Watching as {p.Name} on Nuvio");
                    Render();
                }, style: "ChoiceChip");
                chip.Margin = new Thickness(0, 0, 8, 8);
                chips.Children.Add(chip);
            }
            box.Children.Add(chips);
        }
        else if (Nuvio.Connected)
        {
            var import = Pill("Import addons", async () =>
            {
                shell.Toast("Bringing your addons…");
                try
                {
                    var n = await Nuvio.ImportAddons();
                    shell.Toast(n == 0 ? "Every addon is here already" : $"Added {n} addon{(n == 1 ? "" : "s")} — see the Addons tab");
                }
                catch (Exception e)
                {
                    shell.Toast(e.Message, true);
                }
            });
            var change = Pill("Change Nuvio profile", async () =>
            {
                try
                {
                    var all = await Nuvio.Profiles();
                    if (all.Count > 1) { nuvioChoices = all; Render(); }
                    else shell.Toast("This Nuvio account has one profile");
                }
                catch (Exception e)
                {
                    shell.Toast(e.Message, true);
                }
            });
            box.Children.Add(Actions(import, change, Pill("Sign out", () => { Nuvio.Disconnect(); Render(); })));
        }
        else
        {
            var email = Field("Email");
            email.Text = nuvioEmail;
            var password = Field("Password", secret: true);
            password.Text = nuvioPassword;
            // Kept as typed, so the page drawn again (a sync landing) doesn't empty the boxes.
            email.TextChanged += (_, _) => nuvioEmail = email.Text ?? "";
            password.TextChanged += (_, _) => nuvioPassword = password.Text ?? "";
            async void SignIn()
            {
                // Each step in the log (never the email or password): a failed sign-in left nothing there to go on.
                if (nuvioBusy) { Log.Info("nuvio", "sign-in pressed while one is still under way"); return; }
                if (!nuvioEmail.Contains('@') || nuvioPassword.Length == 0)
                {
                    Log.Info("nuvio", $"sign-in pressed without an email ({nuvioEmail.Contains('@')}) or a password ({nuvioPassword.Length > 0})");
                    shell.Toast("Enter your Nuvio email and password", true);
                    return;
                }
                Log.Info("nuvio", $"sign-in: sending (profile {(shell.Who?.IsGuest == true ? "guest" : "named")})");
                nuvioBusy = true;
                Render();
                try
                {
                    var all = await Nuvio.SignIn(nuvioEmail, nuvioPassword);
                    nuvioPassword = "";
                    Log.Info("nuvio", $"sign-in: signed in, {all.Count} profile(s)");
                    if (all.Count > 1) nuvioChoices = all;
                    else shell.Toast($"Signed in to Nuvio{(Nuvio.Email is { } e ? $" as {e}" : "")}");
                }
                catch (Exception e)
                {
                    Log.Warn("nuvio", $"sign-in failed: {e.GetType().Name}: {e.Message}{(e.InnerException is { } inner ? $" ({inner.Message})" : "")}");
                    shell.Toast(e.Message, true);
                }
                finally
                {
                    nuvioBusy = false;
                    Render();
                }
            }
            OnEnter(email, () => password.Focus());
            OnEnter(password, SignIn);
            box.Children.Add(Input("user", email));
            box.Children.Add(Input("lock", password));
            var go = Pill(nuvioBusy ? "Signing in…" : "Sign in to Nuvio", SignIn, primary: true);
            go.Margin = new Thickness(0, 6, 0, 0);
            go.HorizontalAlignment = HorizontalAlignment.Left;
            box.Children.Add(go);
        }
        var status = !Nuvio.Connected ? "Not signed in"
            : string.Join(" · ", new[] { Nuvio.ProfileName, Nuvio.Email }.Where(s => s is not null)) is { Length: > 0 } who ? who : "Signed in";
        var hint = Nuvio.Connected
            ? "Where you stopped on Nuvio is in Continue Watching, My List is your Nuvio library, and what you finish is marked watched."
            : "Your Nuvio library, Continue Watching and addons here, kept in step both ways. Your password goes only to Nuvio." + guestWord;
        return AccountCard("nuvio.tv", "Nuvio", Nuvio.Connected, status, hint, box);
    }

    /// <summary>What is typed into Nuvio's sign-in, kept across the page being drawn again.</summary>
    string nuvioEmail = "";
    string nuvioPassword = "";

    /// <summary>A link as a QR code, black on white whatever the theme, so any phone camera reads it.</summary>
    static Control Qr(string link)
    {
        using var generator = new QRCoder.QRCodeGenerator();
        using var data = generator.CreateQrCode(link, QRCoder.QRCodeGenerator.ECCLevel.M);
        var png = new QRCoder.PngByteQRCode(data).GetGraphic(8);
        var picture = new Image { Source = new Bitmap(new MemoryStream(png)), Width = 150, Height = 150 };
        // Square modules stay square: smoothing blurs the edges a camera looks for.
        RenderOptions.SetBitmapInterpolationMode(picture, BitmapInterpolationMode.None);
        return new Border { Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(6), Child = picture };
    }

    /// <summary>A key's box, Save, and Remove once one is saved — SubDL's and TorBox's.</summary>
    (TextBox Box, StackPanel Controls) KeyControls(bool saved, Action<string> save, Action remove)
    {
        var box = Field("", 14, secret: true);
        box.Width = 260;
        void Save() => save(box.Text ?? "");
        OnEnter(box, Save);
        var saveButton = Ui.Button(Ui.Text("Save", "Label", "Accent", 13, FontWeight.SemiBold), Save);
        saveButton.Margin = new Thickness(14, 0, 0, 0);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Card(box, "SurfaceAlt", 6, new Thickness(10, 6, 10, 6)), saveButton } };
        if (saved)
        {
            var removeButton = Ui.Button(Ui.Text("Remove", "Label", "Muted", 13), remove);
            removeButton.Margin = new Thickness(16, 0, 0, 0);
            controls.Children.Add(removeButton);
        }
        return (box, controls);
    }

    /// <summary>A TorBox key: cached releases play from its servers, anything else from the swarm as before.</summary>
    Control TorBoxGroup()
    {
        var saved = TorBox.On;
        var (_, controls) = KeyControls(saved, key =>
        {
            if (key.Trim().Length == 0) { shell.Toast("Paste your TorBox key first", true); return; }
            TorBox.SetKey(key);
            shell.Toast("TorBox key saved");
            Render();
        }, () =>
        {
            TorBox.SetKey("");
            shell.Toast("TorBox key removed");
            Render();
        });
        var panel = new StackPanel();
        if (saved)
        {
            // The account it opens, or why it doesn't.
            var account = Ui.Text("Checking the key…", "Meta", "Muted", 12);
            account.Margin = new Thickness(0, 0, 0, 10);
            panel.Children.Add(account);
            _ = TorBox.Account().ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                account.Text = t.IsCompletedSuccessfully ? t.Result : $"Not working: {t.Exception?.GetBaseException().Message}";
                account.SetResourceReference(TextBlock.ForegroundProperty, t.IsCompletedSuccessfully ? "Muted" : "Danger");
            }));
        }
        panel.Children.Add(Row(saved ? "API key saved" : "TorBox API key",
            saved ? "Releases TorBox has cached say Instant and play from its servers — no peers to wait for. Anything else streams from the swarm as before."
                  : "With a torbox.app API key, releases TorBox has cached play from its servers instead of from peers. Stored encrypted for this account on this PC."));
        panel.Children.Add(controls);
        var get = Ui.Button(Ui.Text("Find your key at torbox.app", "Meta", "Accent", 12), () => Ui.Open("https://torbox.app/settings"));
        get.HorizontalAlignment = HorizontalAlignment.Left;
        get.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(get);
        return Group("TorBox", panel);
    }

    /// <summary>The phone's and TV's SubDL key: the viewer's own, encrypted on this PC (Secrets).</summary>
    Control SubdlGroup()
    {
        var saved = Secrets.Subdl.Length > 0;
        var (_, controls) = KeyControls(saved, key =>
        {
            if (key.Trim().Length == 0) { shell.Toast("Paste your SubDL key first", true); return; }
            Secrets.SetSubdl(key);
            shell.Toast("SubDL key saved");
            Render();
        }, () =>
        {
            Secrets.SetSubdl("");
            shell.Toast("SubDL key removed");
            Render();
        });
        var get = Ui.Button(Ui.Text("Get a free key at subdl.com", "Meta", "Accent", 12), () => Ui.Open("https://subdl.com/panel/api"));
        get.HorizontalAlignment = HorizontalAlignment.Left;
        get.Margin = new Thickness(0, 10, 0, 0);
        return Group("Subtitles", new StackPanel
        {
            Children =
            {
                Row("SubDL key",
                    saved ? "Saved, encrypted on this PC — Find subtitles searches SubDL too. Enter another to replace it."
                          : "A free key from subdl.com adds its subtitles to Find subtitles. It stays encrypted on this PC.",
                    controls),
                get,
            },
        });
    }

    /// <summary>The TV's Profile and Profile PIN sections: who is watching, switch, and a lock.</summary>
    Control ProfileGroup(Profile me)
    {
        var face = ProfilesView.Avatar(me, 40);
        face.Margin = new Thickness(0, 0, 14, 0);
        var who = Row($"Watching as {me.Name}",
            me.IsGuest ? "Guest keeps nothing — history and My List go when the app closes." : "Library, My List and resume points belong to this profile.",
            Ui.Button(Ui.Text("Switch", "Label", "Accent", 13, FontWeight.SemiBold), shell.ShowProfiles));
        DockPanel.SetDock(face, Dock.Left);
        var rows = new StackPanel { Children = { new DockPanel { Children = { face, who } } } };
        if (!me.IsGuest)
        {
            rows.Children.Add(Divider());
            rows.Children.Add(Row("Profile PIN",
                me.Pin is not null ? "Asked for before this profile opens. Remove it to unlock." : "Four digits, asked for before this profile opens. A lock for a shared PC — not a password."));
            rows.Children.Add(PinForm(me));
        }
        var heading = Ui.Text("Profile", "TitleText", "Text", 18, FontWeight.Bold);
        heading.Margin = new Thickness(0, 0, 0, 12);
        var card = Ui.Card(rows, "Surface", 14, new Thickness(22, 8, 22, 8));
        return new StackPanel { Margin = new Thickness(0, 0, 0, 28), Children = { heading, card } };
    }

    /// <summary>
    /// The PIN and its hint. A lock that anyone at the PC could lift is no lock: changing or removing it asks for the PIN
    /// there is now, and wrong ones count as on the way in, or this would be the box to guess at.
    /// </summary>
    Control PinForm(Profile me)
    {
        var locked = me.Pin is not null;
        var form = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        void Label(string text)
        {
            var label = Ui.Text(text, "Meta", "Faint", 13);
            label.Margin = new Thickness(0, 0, 0, 6);
            form.Children.Add(label);
        }
        void Boxed(Control field, double width)
        {
            field.Width = width;
            var card = Ui.Card(field, "SurfaceAlt", 8, new Thickness(12, 6, 12, 6));
            card.HorizontalAlignment = HorizontalAlignment.Left;
            card.Margin = new Thickness(0, 0, 0, 14);
            form.Children.Add(card);
        }
        TextBox Digits()
        {
            var box = ProfilesView.PinBox();
            box.FontSize = 18;
            Boxed(box, 90);
            return box;
        }

        TextBox? old = null;
        Action? look = null;
        if (locked)
        {
            Label("Current PIN");
            old = Digits();
            var wait = Ui.Text("", "Meta", "Danger", 13);
            wait.Margin = new Thickness(0, -6, 0, 14);
            look = ProfilesView.PinWait(wait, me.Id, words =>
            {
                wait.Text = words ?? "";
                wait.IsVisible = words is not null;
            });
            form.Children.Add(wait);
            Label("New PIN");
        }
        var pin = Digits();
        Label("Hint (optional)");
        var hint = Field("Everyone can see it");
        hint.Text = me.Hint ?? "";
        hint.MaxLength = 60;
        Boxed(hint, 420);

        // One try a press.
        bool Unlocked()
        {
            if (old is null) return true;
            if (Profiles.PinWaitLeft(me.Id) > 0) return false; // The line under the box says so.
            if (Profiles.TryPin(me.Id, old.Text ?? "")) return true;
            old.Text = "";
            look?.Invoke();
            shell.Toast("That's not the PIN", true);
            return false;
        }
        void Change()
        {
            string next = pin.Text ?? "", words = hint.Text ?? "";
            if (old is not null && old.Text is not { Length: 4 }) shell.Toast("Enter the current PIN first", true);
            else if (next.Length != 4) shell.Toast("Enter four digits for the new PIN", true);
            else if (words.Contains(next)) shell.Toast("The hint can't contain the PIN", true);
            else if (Unlocked())
            {
                shell.ProfileEdited(Profiles.SetPin(me.Id, next, words));
                shell.Toast($"PIN set for {me.Name}");
                Render();
            }
        }
        OnEnter(hint, Change);
        var buttons = Actions(Pill(locked ? "Change PIN" : "Set PIN", Change, primary: true));
        if (old is not null) buttons.Children.Add(Pill("Remove PIN", () =>
        {
            if (old.Text is not { Length: 4 }) shell.Toast("Enter the current PIN to remove it", true);
            else if (Unlocked())
            {
                shell.ProfileEdited(Profiles.SetPin(me.Id, ""));
                shell.Toast("PIN removed");
                Render();
            }
        }));
        form.Children.Add(buttons);
        return form;
    }

    /// <summary>Keyboard focus in one of this page's boxes.</summary>
    bool Typing => IsKeyboardFocusWithin && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;

    static Control Group(string title, Control content)
    {
        var heading = Ui.Text(title, "TitleText", "Text", 18, FontWeight.Bold);
        heading.Margin = new Thickness(0, 0, 0, 4);
        return new StackPanel { Margin = new Thickness(0, 0, 0, 28), Children = { heading, content } };
    }

    static Control Note(string title, string text)
    {
        var body = Ui.Text(text, "Meta", "Faint", 13);
        body.TextWrapping = TextWrapping.Wrap;
        body.LineHeight = 19;
        body.Margin = new Thickness(0, 6, 0, 0);
        var card = Ui.Card(new StackPanel { Children = { Ui.Text(title, "Label", "Text", 15, FontWeight.SemiBold), body } }, "Surface", 10, new Thickness(16, 14, 16, 14));
        card.Margin = new Thickness(0, 0, 0, 28);
        return card;
    }

    static Control Row(string title, string? subtitle, Control? trailing = null, bool danger = false)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Text(title, "Label", danger ? "Danger" : "Text", 15, FontWeight.SemiBold) } };
        if (subtitle is not null)
        {
            var sub = Ui.Text(subtitle, "Meta", "Faint", 13);
            sub.TextWrapping = TextWrapping.Wrap;
            sub.Margin = new Thickness(0, 3, 0, 0);
            text.Children.Add(sub);
        }
        var dock = new DockPanel { Margin = new Thickness(0, 12, 0, 12) };
        if (trailing is { } t)
        {
            t.VerticalAlignment = VerticalAlignment.Center;
            t.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(t, Dock.Right);
            dock.Children.Add(t);
        }
        dock.Children.Add(text);
        // On a wide window a switch at the far edge is a long way from its words.
        return new Grid { ColumnDefinitions = { new ColumnDefinition { MaxWidth = 760 } }, Children = { dock } };
    }

    /// <summary>The phone's and TV's accents (core Theme.kt's ACCENTS), as ARGB; 0 is the red.</summary>
    static readonly (string Name, int Argb)[] Accents =
    {
        ("White", unchecked((int)0xFFF5F5F5)), ("Crimson", 0), ("Ocean", unchecked((int)0xFF1E88E5)), ("Violet", unchecked((int)0xFF9C3FB8)),
        ("Emerald", unchecked((int)0xFF43A047)), ("Amber", unchecked((int)0xFFFF8F00)), ("Rose", unchecked((int)0xFFE8336B)),
    };

    /// <summary>Kept across the rebuild every saved setting makes of this page.</summary>
    static bool editingAccent;

    /// <summary>Custom, then the presets, as swatches; Custom opens a box for a #RRGGBB colour.</summary>
    Control AccentPicker()
    {
        var current = S.Accent;
        var custom = Accents.All(a => a.Argb != current);
        static Color ColorOf(int argb) => argb == 0 ? Color.FromRgb(0xb8, 0x1d, 0x24) : Color.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        var muted = Watchly.Theme.Brush("Muted") is ISolidColorBrush m ? m.Color : Colors.Gray;
        var swatches = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (name, argb) in new[] { ("Custom", custom ? current : unchecked((int)0xFFF77FA8)) }.Concat(Accents))
        {
            var on = name == "Custom" ? custom : argb == current;
            var c = ColorOf(argb);
            var light = 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B > 180;
            var dot = new Border
            {
                Width = 48, Height = 48, CornerRadius = new CornerRadius(24), Background = new SolidColorBrush(c),
                BorderThickness = new Thickness(1), BorderBrush = Watchly.Theme.Brush("Line"),
                Child = on || name == "Custom" ? new Icon { Kind = on ? "check" : "palette", Size = 20, Foreground = light ? new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)) : Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null,
            };
            var ring = new Border
            {
                Width = 58, Height = 58, CornerRadius = new CornerRadius(29), BorderThickness = new Thickness(2), Padding = new Thickness(3),
                BorderBrush = on ? new SolidColorBrush(light ? muted : c) : Brushes.Transparent, Child = dot,
            };
            var label = Ui.Text(name, "Meta", on ? "Text" : "Muted", 12, on ? FontWeight.Bold : FontWeight.Medium);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new Thickness(0, 6, 0, 0);
            var tile = Ui.Button(new StackPanel { Width = 76, Children = { ring, label } }, () =>
            {
                editingAccent = name == "Custom" && (!editingAccent || !on);
                Set(S with { Accent = argb });
            });
            tile.Margin = new Thickness(0, 0, 8, 8);
            swatches.Children.Add(tile);
        }
        var box = new StackPanel { Children = { Row("Accent colour", "The colour of buttons, highlights and progress bars, in place of the red"), swatches } };
        if (editingAccent)
        {
            var hex = Field("#RRGGBB", 16);
            hex.Width = 160;
            hex.HorizontalAlignment = HorizontalAlignment.Left;
            hex.Text = $"#{current & 0xFFFFFF:X6}";
            ToolTip.SetTip(hex, "A colour as #RRGGBB, then Enter");
            // Only a colour not taken from here yet: Enter draws the page again, and this box, taken away, loses the keyboard too.
            void Apply()
            {
                var text = (hex.Text ?? "").Trim().TrimStart('#');
                if (text.Length != 6 || !int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out var rgb)) return;
                var picked = unchecked((int)0xFF000000) | rgb;
                if (picked == current) return;
                current = picked;
                Set(S with { Accent = picked });
            }
            OnEnter(hex, Apply);
            hex.LostFocus += (_, _) => Apply();
            box.Children.Add(new StackPanel { Margin = new Thickness(0, 4, 0, 8), Children = { Ui.Text("Your own colour, as #RRGGBB", "Meta", "Faint", 13), hex } });
        }
        return box;
    }

    /// <param name="named">The values whose label is a program's or a font's name, which isn't translated.</param>
    static Control ChoiceRow(string title, string? subtitle, (string Value, string Label)[] choices, string current, Action<string> pick, Func<string, bool>? named = null)
    {
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var (value, label) in choices) chips.Children.Add(Choice(label, value == current, () => pick(value), named?.Invoke(value) == true));
        return new StackPanel { Children = { Row(title, subtitle), chips } };
    }

    static Control Choice(string label, bool on, Action pick, bool named = false)
    {
        var chip = Ui.Chip(label, on, pick, style: "ChoiceChip");
        chip.Margin = new Thickness(0, 0, 8, 8);
        if (named) Words.AsWritten(((StackPanel)chip.Content!).Children.OfType<TextBlock>().First());
        return chip;
    }

    static ToggleSwitch Toggle(bool value, Action<bool> change)
    {
        var box = new ToggleSwitch { IsChecked = value };
        // Saving a setting rebuilds this page, switch included. Wait for the knob to finish sliding
        // first, or the new switch replaces it mid-way and the change is a jump.
        box.Click += async (_, _) =>
        {
            var on = box.IsChecked == true;
            box.IsHitTestVisible = false;
            await Task.Delay(180);
            change(on);
            box.IsHitTestVisible = true;
        };
        return box;
    }

    static Control Divider() => Ui.Brushed(new Border { Height = 1 }, "Line");
}
