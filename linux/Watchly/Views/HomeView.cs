using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>A Continue-watching card: the title as a poster, plus where you stopped.</summary>
public sealed record ResumeTile(Title Title, HistoryItem Item, int Index, double Progress, string? Stamp);

/// <summary>
/// src/screens/HomeScreen.tsx: a hero of what is popular (or what you like),
/// then Continue watching, the saved lists, and genre shelves — chosen in
/// Settings first, inferred from history next, the stock charts last.
/// </summary>
public sealed class HomeView : UserControl, IDisposable
{
    static readonly Shelf[] Fixed =
    {
        new("Trending Movies", "movie", Meta.TrendingShelf),
        new("Popular Series", "tv"),
        new("Anime", "tv", Meta.AnimeGenre),
    };

    static HomeView() => Ui.Templates["ResumeCard"] = o => ResumeCard((ResumeTile)o);

    /// <summary>
    /// Templates.xaml ResumeCard — Continue Watching (mobile Ui.kt LandscapeCard): the art with name,
    /// where you stopped and how far, set white over a dark fade at its foot.
    /// </summary>
    static Button ResumeCard(ResumeTile tile)
    {
        var words = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(8, 0, 8, 6),
            Children = { new TextBlock { Text = tile.Title.Name, Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis } },
        };
        if (tile.Stamp is not null)
            words.Children.Add(new TextBlock { Text = tile.Stamp, Foreground = new SolidColorBrush(Color.Parse("#bfffffff")), FontSize = 11, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
        var bar = Ui.Bar(tile.Progress / 100);
        bar.Background = new SolidColorBrush(Color.Parse("#40ffffff"));
        bar.Margin = new Thickness(0, 5, 0, 0);
        words.Children.Add(bar);
        var fade = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative) };
        fade.GradientStops.Add(new GradientStop(Color.Parse("#00000000"), 0));
        fade.GradientStops.Add(new GradientStop(Color.Parse("#cc000000"), 1));
        var foot = new Border { CornerRadius = new CornerRadius(0, 0, 6, 6), VerticalAlignment = VerticalAlignment.Bottom, Height = 144, Background = fade };
        // History's titles carry no rating, so the poster is Templates.xaml's Art alone.
        var b = Ui.Button(new Grid { Children = { Ui.Poster(tile.Title, PosterHeight), foot, words } }, () => MainWindow.Shell.PlayResume(tile), "Lift", tile.Title.Name);
        b.Width = 160;
        b.Height = PosterHeight;
        b.Margin = new Thickness(0, 0, 16, 0);
        b.VerticalAlignment = VerticalAlignment.Top;
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.VerticalContentAlignment = VerticalAlignment.Stretch;
        return b;
    }

    /// <summary>
    /// A poster on Home's rows, and the gap between rows (mobile Home.kt): 22 from one row's posters
    /// to the next heading, of which each row keeps Ui.LiftRoom itself for the card under the pointer.
    /// </summary>
    /// <summary>A poster, and the whole card with its name and year under it (Templates.xaml RailCard).</summary>
    const double PosterHeight = 240, CardHeight = 284, RowGap = 22 - Ui.LiftRoom;

    readonly MainWindow shell = MainWindow.Shell;
    readonly ScrollViewer scroll;
    readonly StackPanel page = new() { Margin = new Thickness(0, 0, 0, 32) };
    readonly Grid hero = new() { Height = 480 };
    /// <summary>The wordmark: a fade over the hero, a solid bar once the rows scroll under it.</summary>
    // To transparent black: Colors.Transparent is transparent white, and the fade through it reads as a grey band.
    readonly Border header = new()
    {
        VerticalAlignment = VerticalAlignment.Top,
        Padding = new Thickness(24, 14, 24, 14),
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(0x99, 0, 0, 0), 0), new GradientStop(Color.FromArgb(0, 0, 0, 0), 1) },
        },
        IsHitTestVisible = false,
    };
    /// <summary>The page's own colour behind the wordmark, faded in once the rows are under it.</summary>
    readonly Border headerBar = new() { VerticalAlignment = VerticalAlignment.Top, Opacity = 0, IsHitTestVisible = false };
    /// <summary>
    /// Every row, from all three builders (BuildPersonal, LoadSuggested, BuildShelves), in one panel so the
    /// profile's order can mix them: see <see cref="Put"/> and <see cref="Arrange"/>.
    /// </summary>
    readonly StackPanel rows = new();
    /// <summary>Each row's builder, key (the profile's order), name (Edit Home) and place in Home's own order.</summary>
    readonly Dictionary<Control, (string Group, string Key, string Name, int Seq)> rowInfo = new();
    readonly StackPanel editor = new() { Margin = new Thickness(Ui.Gutter, 8, Ui.Gutter, 0), IsVisible = false };
    readonly Dictionary<string, List<Title>> loaded = new();

    const string TasteKey = "home-taste";
    /// <summary>The genres you watch (see Meta.Taste), from last time until this session's is worked out.</summary>
    Dictionary<string, double> taste = Store.LoadOwn(TasteKey, new Dictionary<string, double>());

    /// <summary>A shelf's titles for today — see Recommend. Genre shelves share titles out between them.</summary>
    List<Title> Today(Shelf shelf, List<Title> pool, HashSet<string?> watched) =>
        Recommend.ForToday(pool.Where(t => !suggestedIds.Contains(t.Imdb)).ToList(), shelf.Genre, taste, watched, onePerGenre: shelf.Genre is not null && shelf.Genre != Meta.AnimeGenre);

    /// <summary>What TMDB suggests for this profile's own titles, and the ids of all the rows above the genres, which those don't repeat.</summary>
    ForYou forYou = new(new(), new());
    HashSet<string> suggestedIds = new();

    /// <summary>The viewer's latest titles that suggestions are drawn from, and how many of the best to show.</summary>
    const int ForYouSeeds = 4, ForYouPicks = 15, ChartSize = 15;
    readonly Dictionary<string, (Control Container, ContentControl Body)> shelfControls = new();
    List<Shelf> picks = new();
    int version;

    public HomeView()
    {
        scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page };
        Ui.SmoothWheel(scroll);
        // Rows are built as they come near the screen — see Fill.
        scroll.ScrollChanged += (_, _) =>
        {
            FillVisible();
            Header();
        };
        scroll.SizeChanged += (_, _) => FillVisible();
        Loaded += (_, _) => Dispatcher.UIThread.Post(FillVisible, DispatcherPriority.Loaded);
        // The billboard fills most of the window, as it does a phone held sideways.
        SizeChanged += (_, e) => { if (heroTitles.Count > 0) hero.Height = HeroHeight(e.NewSize.Height); };

        page.Children.Add(hero);
        page.Children.Add(rows);
        Button edit = null!;
        edit = Ui.Button("Edit Home", () =>
        {
            editor.IsVisible = !editor.IsVisible;
            edit.Content = editor.IsVisible ? "Done" : "Edit Home";
            BuildEditor();
            // The list opens under the button, past the window's edge: brought up, or the press looks like it did nothing.
            if (editor.IsVisible) Dispatcher.UIThread.Post(() =>
            {
                if (edit.TranslatePoint(new Point(0, 0), page) is { } at) scroll.Offset = new Vector(0, Math.Max(0, at.Y - 80));
            }, DispatcherPriority.Loaded);
        }, "Pill");
        edit.HorizontalAlignment = HorizontalAlignment.Center;
        edit.Margin = new Thickness(0, RowGap + 10, 0, 0);
        page.Children.Add(edit);
        page.Children.Add(editor);
        header.Child = Ui.Text("WATCHLY", "TitleText", "Accent", 20, FontWeight.Black);
        PaintHeader();
        Watchly.Theme.Changed += PaintHeader;
        headerBar.SetResourceReference(Border.BackgroundProperty, "PageBg");
        // The bar is as tall as the wordmark's strip, whatever that lays out at.
        header.SizeChanged += (_, e) => headerBar.Height = e.NewSize.Height;
        Content = new Grid { Children = { scroll, headerBar, header } };

        foreach (var s in AllShelves())
            if (Meta.PeekCatalog(s.Kind, s.Genre) is { } ready) loaded[s.Key] = KidsMode.Only(ready);
        // A kids profile's rows filtered again once the family list is in.
        KidsMode.Changed += OnKids;
        shell.LibraryChanged += Refresh;
        shell.SettingsChanged += Refresh;
        Net.OnlineChanged += OnOnline;
        // The player checkpoints history every few seconds; a hidden page must not
        // rebuild seven shelves each time. It catches up when it is shown again.
        this.OnShown(() =>
        {
            var on = IsLoaded && IsEffectivelyVisible;
            if (IsEffectivelyVisible && dirty) Refresh();
            renewal.IsEnabled = on;
            if (on) Renew();
        });
        DetachedFromVisualTree += (_, _) => renewal.Stop();
        renewal.Tick += (_, _) => { if ((TopLevel.GetTopLevel(this) as Window)?.WindowState != WindowState.Minimized) Renew(); };
        Refresh();
    }

    readonly DispatcherTimer renewal = new() { Interval = Meta.RenewLook };
    bool renewing;

    /// <summary>The addons' and media servers' rows follow what is new there: as Home comes up, and while it stays up (mobile Home.kt).</summary>
    async void Renew()
    {
        if (renewing) return;
        renewing = true;
        try
        {
            foreach (var shelf in AllShelves().Where(s => s.Genre?.StartsWith(Addons.ShelfPrefix) == true))
            {
                // The day's copy first: a row still on its way is not asked for twice.
                await Meta.LoadCatalog(shelf.Kind, shelf.Genre);
                var titles = KidsMode.Only(await Meta.Renewed(shelf.Kind, shelf.Genre!) ?? new());
                // Runs only while this is on screen.
                if (!renewal.IsEnabled) return;
                if (titles.Count > 0) Follow(shelf, titles);
            }
        }
        finally { renewing = false; }
    }

    void Follow(Shelf shelf, List<Title> titles)
    {
        if (loaded.TryGetValue(shelf.Key, out var had) && had.Select(t => t.Imdb).SequenceEqual(titles.Select(t => t.Imdb))) return;
        if (!shelfControls.TryGetValue(shelf.Key, out var row)) return;
        // Not from under the mouse: the next look does it.
        if (row.Body.IsPointerOver) return;
        loaded[shelf.Key] = titles;
        var watched = shell.HistoryList.Select(h => h.Imdb).Where(i => i is not null).ToHashSet();
        if (row.Body.Content is Grid { Children.Count: > 0 } rail) Ui.Refill(rail, Today(shelf, titles, watched));
        else Fill(shelf, row.Container, row.Body, watched);
    }

    void OnKids() => Dispatcher.UIThread.Post(() =>
    {
        if (!KidsMode.On) return;
        loaded.Clear();
        shelfControls.Clear();
        Refresh();
    });

    void OnOnline() => Dispatcher.UIThread.Post(() => { if (Net.IsOnline) Refresh(); });

    /// <summary>Another profile's Home takes over: left listening, this one went on being rebuilt behind it.</summary>
    public void Dispose()
    {
        Watchly.Theme.Changed -= PaintHeader;
        KidsMode.Changed -= OnKids;
        shell.LibraryChanged -= Refresh;
        shell.SettingsChanged -= Refresh;
        Net.OnlineChanged -= OnOnline;
        heroTimer?.Stop();
        renewal.Stop();
    }

    /// <summary>The wordmark's fade: from black on a dark page, from the page's own colour on a light one (black read as a dirty band).</summary>
    void PaintHeader()
    {
        var c = Watchly.Theme.IsLight && Watchly.Theme.Brush("Bg") is ISolidColorBrush page ? page.Color : Colors.Black;
        header.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(0x99, c.R, c.G, c.B), 0), new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1) },
        };
    }

    bool dirty;
    bool solid;

    void Header()
    {
        var scrolled = scroll.Offset.Y > 240;
        if (scrolled == solid) return;
        solid = scrolled;
        // Solid, it also takes the clicks: a poster scrolled under the bar is out of sight, so out of reach.
        headerBar.IsHitTestVisible = scrolled;
        Motion.Fade(headerBar, scrolled ? 1 : 0);
    }

    static double HeroHeight(double page) => Math.Max(420, page * 0.82);

    static bool InProgress(HistoryItem item) => item.LastFileIndex is int i && item.ResumeRatio(i) < 0.9;

    static string? ResumeStamp(HistoryItem item)
    {
        if (item.LastFileIndex is not int index) return null;
        var file = item.Files?.FirstOrDefault(f => f.Index == index);
        var at = Search.ParseEpisode(file?.Name ?? item.Title);
        var ep = at is null ? Search.ParseAbsolute(file?.Name ?? item.Title) is int n ? $"Ep {n}" : null
            : at.Value.Season == 0 ? $"Sp {at.Value.Episode}" : $"S{at.Value.Season} E{at.Value.Episode}";
        var position = item.PositionOf(index);
        var bits = new[] { ep, position > 0 ? Format.Clock(position.Value) : null }.Where(b => b is not null);
        var stamp = string.Join("  ·  ", bits);
        return stamp.Length > 0 ? stamp : null;
    }

    Title FromHistory(HistoryItem item)
    {
        var book = shell.SavedList.FirstOrDefault(s => s.Imdb == item.Imdb);
        return new Title
        {
            Imdb = item.Imdb ?? item.Uri,
            Kind = item.Kind ?? book?.Kind ?? "movie",
            Name = item.TitleName ?? book?.Title ?? item.Title,
            Poster = History.PosterOf(item, shell.SavedList),
        };
    }

    List<Shelf> Chosen() => shell.Settings.Genres
        .Select(g => new Shelf(g == Meta.AnimeGenre ? "Anime" : g, Meta.KindOfGenre(g), g)).ToList();

    /// <summary>A kids profile's rows: family films and series, and the animation among them.</summary>
    static readonly Shelf[] KidsShelves = { new("Family films", "movie", "Family"), new("Family series", "tv", "Family"), new("Animation", "movie", "Animation") };

    List<Shelf> AllShelves()
    {
        if (KidsMode.On) return KidsShelves.ToList();
        var chosen = Chosen();
        // The viewer's media servers' libraries and addons' own lists lead, as on Stremio's board.
        chosen.AddRange(MediaServers.Shelves());
        chosen.AddRange(Addons.Shelves());
        var taken = chosen.Select(s => s.Key).ToHashSet();
        // A genre's popular list is no suggestion: it's what TMDB's rows replace, with no key or nothing played.
        var rest = forYou.Picks.Count > 0 ? new List<Shelf>() : picks.Where(p => taken.Add(p.Key)).ToList();
        var fixedList = Fixed.Where(s => taken.Add(s.Key)).ToList();

        // Include all genres from Meta.Genres
        var genreShelves = Meta.Genres
            .Select(g => new Shelf(g == Meta.AnimeGenre ? "Anime" : g, Meta.KindOfGenre(g), g))
            .Where(s => taken.Add(s.Key))
            .ToList();

        return chosen.Concat(rest).Concat(fixedList).Concat(genreShelves).ToList();
    }

    async void Refresh()
    {
        if (!IsEffectivelyVisible && heroKey.Length > 0)
        {
            dirty = true;
            return;
        }
        dirty = false;
        var mine = ++version;
        BuildPersonal();
        BuildShelves();
        // Before the taste lookup, not after it: that walks up to thirty titles'
        // records, and every shelf used to sit on a spinner until it finished.
        LoadMissing();
        LoadSuggested(mine);
        LoadUpcoming(mine);

        // What is mid-way leads the taste signal, then the rest, then saved titles.
        var recent = shell.HistoryList;
        var identified = recent.Where(InProgress).Concat(recent.Where(h => !InProgress(h)))
            .Where(h => h.Imdb is not null).Select(h => (h.Imdb!, h.Kind ?? "movie"))
            .Concat(shell.SavedList.Select(s => (s.Imdb, s.Kind)))
            .Take(30).ToList();
        if (identified.Count > 0)
        {
            var genres = await Meta.WatchedGenres(identified, 4);
            if (mine != version) return;
            // Kept for the next build of the shelves; changing rails already on screen would make them jump.
            taste = await Meta.Taste(identified);
            try { Store.SaveOwn(TasteKey, taste); } catch { }
            if (mine != version) return;
            var next = genres.Select((g, i) => new Shelf(i == 0 ? $"Because you watched {g.Genre.ToLowerInvariant()}" : $"More {g.Genre.ToLowerInvariant()}", g.Kind, g.Genre)).ToList();
            if (!next.SequenceEqual(picks))
            {
                picks = next;
                BuildPersonal();
                BuildShelves();
            }
        }

        // The recommended shelves only exist now; fetch theirs too.
        LoadMissing();
    }

    /// <summary>Picked for you, the charts over the viewer's genres, and a row per title — mobile Home.kt. Not for kids, whose rows are the family ones.</summary>
    async void LoadSuggested(int mine)
    {
        if (KidsMode.On)
        {
            forYou = new(new(), new());
            Put("suggested", new());
            return;
        }
        var seeds = shell.HistoryList.OrderByDescending(h => h.LastPlayed).Where(h => h.Imdb is not null).Select(h => (h.Imdb!, h.Kind ?? "movie"))
            .Concat(shell.SavedList.Select(s => (s.Imdb, s.Kind)))
            .Where(s => s.Item1.StartsWith("tt")).DistinctBy(s => s.Item1).Take(ForYouSeeds).ToList();
        var genres = shell.Settings.Genres.ToList();
        var films = Meta.TopOf("movie", genres);
        var series = Meta.TopOf("tv", genres);
        var found = await Tmdb.Suggest(seeds);
        var had = forYou.Picks.Count > 0;
        var charts = new[] { (Kind: "movie", Word: "movies", Titles: await films), (Kind: "tv", Word: "series", Titles: await series) };
        if (mine != version) return;
        forYou = found;

        var known = WatchOrders.Seen(shell.HistoryList);
        known.UnionWith(shell.HistoryList.Select(h => h.Imdb).OfType<string>());
        known.UnionWith(shell.SavedList.Select(s => s.Imdb));
        var ids = new HashSet<string>();
        var made = new List<(string, string, Control)>();
        void Row(string key, string name, string heading, Action? seeAll, Control row) =>
            made.Add((key, name, new StackPanel { Margin = new Thickness(0, RowGap, 0, 0), Children = { Ui.Head(heading, seeAll), row } }));
        ScrollViewer Strip(IEnumerable<Control> items) => OrderUi.Strip(items, Ui.Gutter);

        var chosen = found.Picks.Where(p => !known.Contains(p.Title.Imdb)).Take(ForYouPicks).ToList();
        if (chosen.Count > 0) Row("picks", "Picked for you", "Picked for you", null, Strip(chosen.Select(OrderUi.PickCard)));
        ids.UnionWith(chosen.Select(p => p.Title.Imdb));
        foreach (var (kind, word, titles) in charts)
        {
            var top = titles.Take(ChartSize).ToList();
            if (top.Count == 0) continue;
            var heading = genres.Count == 0 ? $"Top {word} on IMDb" : $"Top IMDb {word} in your genres";
            Row($"chart:{kind}", heading, heading, () => shell.OpenTop(kind), Strip(top.Select((t, i) => OrderUi.Ranked(i + 1, t, this))));
            ids.UnionWith(top.Select(t => t.Imdb));
        }
        // One key for them all: which titles they name changes with every film played.
        foreach (var rail in found.Rails)
        {
            var titles = rail.Titles.Where(t => !known.Contains(t.Imdb)).ToList();
            if (titles.Count < 3) continue;
            Row("because", "Because you watched…", $"Because you watched {rail.Name}", null, Ui.Rail(titles, "RailCard", CardHeight));
            ids.UnionWith(titles.Select(t => t.Imdb));
        }
        Put("suggested", made);
        suggestedIds = ids;
        // The genre rows drop what's now above them, and the ones TMDB's rows replace, once; not on every refresh.
        if (had != found.Picks.Count > 0) BuildShelves();
        else BuildHero(AllShelves(), shell.HistoryList.Select(h => h.Imdb).Where(i => i is not null).ToHashSet());
    }

    readonly HashSet<string> requested = new();

    /// <summary>Fetch every shelf's catalog not already in hand, once each.</summary>
    void LoadMissing()
    {
        foreach (var shelf in AllShelves())
        {
            if (loaded.ContainsKey(shelf.Key) || !requested.Add(shelf.Key)) continue;
            var asked = Meta.LoadCatalog(shelf.Kind, shelf.Genre);
            // Too old to be the row, but there at once: up until the new one is in.
            _ = Meta.OutdatedCatalog(shelf.Kind, shelf.Genre).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                if (!asked.IsCompleted && t.Result is { } old) Got(shelf, KidsMode.Only(old));
            }), TaskScheduler.Default);
            _ = asked.ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                requested.Remove(shelf.Key);
                Got(shelf, KidsMode.Only(t.Result));
            }), TaskScheduler.Default);
        }
    }

    void Got(Shelf shelf, List<Title> titles)
    {
        if (titles.Count == 0) return;
        if (loaded.ContainsKey(shelf.Key))
        {
            // The old one is up. The banner keeps what it shows.
            Follow(shelf, titles);
            return;
        }
        loaded[shelf.Key] = titles;
        var watched = shell.HistoryList.Select(h => h.Imdb).Where(i => i is not null).ToHashSet();
        if (shelfControls.TryGetValue(shelf.Key, out var pair) && pair.Body.Content is Control { Tag: Loading })
            Fill(shelf, pair.Container, pair.Body, watched);
        BuildHero(AllShelves(), watched);
    }

    /// <summary>A row not yet built: what to build once it comes near the screen.</summary>
    readonly Dictionary<ContentControl, Action> waiting = new();

    /// <summary>Marks a shelf still waiting for its catalog, as against one waiting to be seen.</summary>
    const string Loading = "loading";

    /// <summary>
    /// Put a shelf's row in — now if it is on or near the screen, otherwise when it
    /// scrolls close. The page holds twenty-odd shelves, and building them all at
    /// once asked for every one of their posters at startup: some four hundred
    /// images through six download slots, first come first served. The rows the
    /// viewer was looking at — the recommended ones, added last because they wait
    /// on the taste lookup — sat on coloured tiles until everything below them had
    /// landed. A placeholder of the row's own height keeps the page from jumping.
    /// </summary>
    void Fill(Shelf shelf, Control container, ContentControl body, HashSet<string?> watched)
    {
        if (!loaded.TryGetValue(shelf.Key, out var raw)) return;
        void Build()
        {
            waiting.Remove(body);
            body.Content = Ui.Rail(Today(shelf, raw, watched), "RailCard", CardHeight);
        }
        if (NearScreen(container))
        {
            Build();
            return;
        }
        // Not a Loading grid: this shelf has its titles and only waits to be seen. The built row's height, so nothing jumps.
        body.Content = new Grid { Height = CardHeight + Ui.LiftRoom * 2 };
        waiting[body] = Build;
    }

    /// <summary>
    /// Within a screen's height of the visible part of the page. Before the first
    /// layout nothing is near — FillVisible runs as soon as there is one, and
    /// building everything up front was the whole problem.
    /// </summary>
    bool NearScreen(Control element)
    {
        var viewport = scroll.Viewport.Height;
        if (!element.IsLoaded || viewport <= 0 || element.Bounds.Height <= 0) return false;
        if (element.TranslatePoint(new Point(0, 0), scroll) is not { } at) return false;
        var top = at.Y;
        var margin = viewport;
        return top < viewport + margin && top + element.Bounds.Height > -margin;
    }

    void FillVisible()
    {
        foreach (var (body, build) in waiting.ToList())
            if (body.Parent is Control container && NearScreen(container)) build();
    }

    void BuildPersonal()
    {
        var made = new List<(string, string, Control)>();
        // One card per title: its newest started release or episode, while part-watched.
        var resumable = History.LatestPerTitle(shell.HistoryList).Where(h => InProgress(h) && !Trackers.Synced.FinishedSince(h)).Select(item =>
        {
            var index = item.LastFileIndex!.Value;
            var duration = item.DurationOf(index);
            var position = item.PositionOf(index) ?? 0;
            return new ResumeTile(FromHistory(item), item, index, duration > 0 ? position / duration.Value * 100 : 0, ResumeStamp(item));
        }).ToList();
        // Left part-way somewhere this PC never saw — another device, before a reinstall: Stremio kept the spot.
        // With what is being watched on AniList: the episode after the last one marked there, as "Up next".
        resumable.AddRange(KidsMode.Only(Trackers.Everywhere.Paused.Where(p => shell.HistoryList.All(h => h.Imdb != p.Imdb)), p => new Title { Imdb = p.Imdb }).DistinctBy(p => p.Imdb).Take(10).Select(p =>
            new ResumeTile(
                new Title { Imdb = p.Imdb, Kind = p.Kind, Name = p.Title, Year = p.Year, Poster = $"https://images.metahub.space/poster/medium/{p.Imdb}/img" },
                new HistoryItem { Uri = $"stremio:{p.Imdb}", Title = p.Title, Imdb = p.Imdb, Kind = p.Kind },
                0, p.Progress,
                string.Join(" · ", (p.Progress <= 0
                    ? new[] { "Up next", p.Ep is { } n ? $"S{n.Season}:E{n.Episode}" : null }
                    : new[] { p.Ep is { } e ? $"S{e.Season}:E{e.Episode}" : null, $"{(int)p.Progress}%" }).Where(s => s is not null)))));
        if (resumable.Count > 0) made.Add(("resume", "Continue Watching", Section("Continue Watching", () => shell.ShowTab("history"), resumable, "ResumeCard")));

        // Right under what is being watched. Not for kids: it picks from every film there is.
        if (!KidsMode.On) made.Add(("random", "Can't decide?", PressMeView.Card(new Thickness(Ui.Gutter, RowGap, Ui.Gutter, 0))));
        // Search's two rows, for who wants them here too: off until switched on in Edit Home, and their logos not asked for till then.
        if (!KidsMode.On && Tmdb.HasKey)
            foreach (var (key, name) in new[] { ("networks", "Networks"), ("studios", "Studios") })
            {
                var row = new StackPanel { Margin = new Thickness(0, RowGap, 0, 0), Children = { Ui.Head(name, null) } };
                row.Tag = () => { row.Children.Add(OrderUi.Studios(Tmdb.Studios.Where(s => s.Network == (key == "networks")), Ui.Gutter)); };
                made.Add((key, name, row));
            }

        // This PC's list with the Stremio and Nuvio libraries: a title saved in either app, or on the phone, shows here too.
        var later = Saved.MyList(shell.SavedList, Saved.Lists().SelectMany(a => a.Seen));
        if (later.Count > 0) made.Add(("list", "My List", Section("My List", null, later, "RailCard")));

        var favorites = Saved.InList(shell.SavedList, "favorite").Select(s => s.AsTitle()).ToList();
        if (favorites.Count > 0) made.Add(("liked", "Liked", Section("Liked", null, favorites, "RailCard")));
        Put("personal", made);
    }

    static readonly string[] Groups = { "personal", "upcoming", "suggested", "shelves" };

    List<Coming> upcoming = new();

    /// <summary>Upcoming — mobile Home.kt: the followed series' next episodes and saved films not out yet, soonest first.</summary>
    async void LoadUpcoming(int mine)
    {
        var shows = shell.HistoryList.Where(h => h.Kind == "tv").OrderByDescending(h => h.LastPlayed).Select(h => h.Imdb).OfType<string>()
            .Concat(shell.SavedList.Where(s => s.Kind == "tv").Select(s => s.Imdb)).Where(i => i.StartsWith("tt")).ToList();
        var films = shell.SavedList.Where(s => s.Kind == "movie").Select(s => s.Imdb).Where(i => i.StartsWith("tt")).ToList();
        List<Coming> coming;
        try { coming = await Upcoming.Load(shows, films); }
        catch (Exception e) when (e is not OutOfMemoryException) { return; }
        if (mine != version) return;
        upcoming = coming;
        var made = new List<(string, string, Control)>();
        if (coming.Count > 0)
        {
            // Each title once, at its soonest date, under its poster where the year goes.
            var cards = coming.DistinctBy(c => c.Title.Imdb).Select(c => c.Title with { Year = $"{Upcoming.Label(c.Date)}  ·  {c.What}" }).ToList();
            var add = Ui.Button("Add to calendar", SaveCalendar, "Pill");
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Margin = new Thickness(Ui.Gutter, 4, 0, 0);
            made.Add(("upcoming", "Upcoming", new StackPanel { Margin = new Thickness(0, RowGap, 0, 0), Children = { Ui.Head("Upcoming", null), Ui.Rail(cards, "RailCard", CardHeight), add } }));
        }
        Put("upcoming", made);
    }

    /// <summary>The .ics of every date ahead, saved where the viewer says, then opened: the calendar app takes it in.</summary>
    async void SaveCalendar()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "watchly-upcoming.ics",
            DefaultExtension = "ics",
            FileTypeChoices = new[] { new FilePickerFileType("Calendar file") { Patterns = new[] { "*.ics" } } },
        });
        if (file is null) return;
        try
        {
            await using (var stream = await file.OpenWriteAsync())
            await using (var writer = new StreamWriter(stream))
                await writer.WriteAsync(Upcoming.Ics(upcoming));
            // This hands the file to the desktop's calendar, as the shell does on Windows.
            if (file.TryGetLocalPath() is { } path)
                Ui.Launch(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warn("upcoming", $"calendar file: {e.Message}");
        }
    }

    /// <summary>A builder's rows, in place of the ones it put in last time; then the page in the profile's order.</summary>
    void Put(string group, List<(string Key, string Name, Control Row)> made)
    {
        foreach (var old in rowInfo.Where(r => r.Value.Group == group).Select(r => r.Key).ToList()) rowInfo.Remove(old);
        var seq = Array.IndexOf(Groups, group) * 10_000;
        foreach (var (key, name, row) in made) rowInfo[row] = (group, key, name, seq++);
        Arrange();
    }

    /// <summary>Home's own order with the profile's over it: its moves, and the rows it switched off left out.</summary>
    void Arrange()
    {
        var all = rowInfo.OrderBy(r => r.Value.Seq).ToList();
        var order = HomeLayout.Arrange(all.Select(r => r.Value.Key).Distinct().ToList(), HomeLayout.Order);
        var hidden = HomeLayout.Hidden;
        rows.Children.Clear();
        foreach (var key in order)
            foreach (var (row, info) in all.Where(r => r.Value.Key == key))
            {
                var off = HomeLayout.Hides(hidden, key);
                row.IsVisible = !off;
                if (!off && row is StackPanel { Tag: Action fill } filled)
                {
                    filled.Tag = null;
                    fill();
                }
                rows.Children.Add(row);
            }
        if (editor.IsVisible) BuildEditor();
        Dispatcher.UIThread.Post(FillVisible, DispatcherPriority.Loaded);
    }

    /// <summary>Edit Home: each row moved a step up or down, or switched off, where it stands.</summary>
    void BuildEditor()
    {
        editor.Children.Clear();
        if (!editor.IsVisible) return;
        var all = rowInfo.OrderBy(r => r.Value.Seq).ToList();
        var names = all.GroupBy(r => r.Value.Key).ToDictionary(g => g.Key, g => g.First().Value.Name);
        var order = HomeLayout.Arrange(names.Keys.ToList(), HomeLayout.Order);
        var hidden = HomeLayout.Hidden;
        var intro = Ui.Text("Move rows up or down, or hide them. Each profile keeps its own.", "Meta", "Muted");
        intro.Margin = new Thickness(0, 0, 0, 10);
        editor.Children.Add(intro);
        foreach (var key in order)
        {
            var off = HomeLayout.Hides(hidden, key);
            var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3), LastChildFill = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(buttons, Dock.Right);
            buttons.Children.Add(Ui.Round("chevron-up", () => { HomeLayout.Save(HomeLayout.Moved(order, key, -1), hidden); Arrange(); }, size: 32, iconSize: 16, tooltip: "Move up"));
            buttons.Children.Add(new Border { Width = 6 });
            buttons.Children.Add(Ui.Round("chevron-down", () => { HomeLayout.Save(HomeLayout.Moved(order, key, 1), hidden); Arrange(); }, size: 32, iconSize: 16, tooltip: "Move down"));
            buttons.Children.Add(new Border { Width = 6 });
            buttons.Children.Add(Ui.Button(off ? "Show" : "Hide", () =>
            {
                if (!hidden.Remove(key)) hidden.Add(key);
                HomeLayout.Save(order, hidden);
                Arrange();
            }, "Pill"));
            line.Children.Add(buttons);
            line.Children.Add(Ui.Text(names[key], "Label", off ? "Muted" : "Text"));
            editor.Children.Add(line);
        }
        var reset = Ui.Button("Reset to default", () => { HomeLayout.Save(new(), Array.Empty<string>()); Arrange(); }, "Pill");
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Margin = new Thickness(0, 12, 0, 0);
        editor.Children.Add(reset);
    }

    static Control Section(string title, Action? seeAll, System.Collections.IEnumerable items, string template) => new StackPanel
    {
        Margin = new Thickness(0, RowGap, 0, 0),
        // Continue Watching is the poster alone, its name over the art, as on the phone.
        Children = { Ui.Head(title, seeAll), Ui.Rail(items, template, template == "ResumeCard" ? PosterHeight : CardHeight) },
    };

    /// <summary>A row still waiting for its titles: grey posters where they will be.</summary>
    static Control Placeholders()
    {
        // As tall as the row that replaces it, room to rise included, so the page does not shift when it lands.
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, Ui.LiftRoom, 0, Ui.LiftRoom), Height = CardHeight, Tag = Loading };
        for (var i = 0; i < 8; i++)
            row.Children.Add(Ui.Brushed(new Border { Width = 160, Height = PosterHeight, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 16, 0), CornerRadius = new CornerRadius(6) }, "Surface"));
        return row;
    }

    void BuildShelves()
    {
        var watched = shell.HistoryList.Select(h => h.Imdb).Where(i => i is not null).ToHashSet();
        var all = AllShelves();

        var currentKeys = shelfControls.Keys.ToList();
        var newKeys = all.Select(s => s.Key).ToList();

        if (!currentKeys.SequenceEqual(newKeys))
        {
            var made = new List<(string, string, Control)>();
            shelfControls.Clear();
            waiting.Clear();
            foreach (var shelf in all)
            {
                var body = new ContentControl();
                var captured = shelf;
                var head = Ui.Head(shelf.Heading, () => MainWindow.Shell.OpenShelfPage(captured));
                var container = new StackPanel
                {
                    Margin = new Thickness(0, RowGap, 0, 0),
                    Tag = shelf.Genre ?? shelf.Heading,
                    Children = { head, body },
                };

                body.Content = Placeholders();
                made.Add(($"shelf:{shelf.Key}", shelf.Heading, container));
                shelfControls[shelf.Key] = (container, body);
            }
            // On the page before Fill: a row off it is never near the screen, and would wait for good.
            Put("shelves", made);
            foreach (var shelf in all) Fill(shelf, shelfControls[shelf.Key].Container, shelfControls[shelf.Key].Body, watched);
        }
        else
        {
            foreach (var shelf in all)
            {
                // Only a shelf still on its spinner — a built row is a Grid too, and
                // testing for that alone rebuilt every row on each refresh.
                if (shelfControls.TryGetValue(shelf.Key, out var pair) && pair.Body.Content is Control { Tag: Loading })
                    Fill(shelf, pair.Container, pair.Body, watched);
            }
        }

        BuildHero(all, watched);
    }

    // ── Hero ────────────────────────────────────────────────────────────────

    List<Title> heroTitles = new();
    int heroPage;
    DispatcherTimer? heroTimer;
    string heroKey = "";

    void BuildHero(List<Shelf> all, HashSet<string?> watched)
    {
        var chosen = Chosen();
        // What's suggested, then every chosen genre in turn, so one genre doesn't fill the banner.
        var lists = new List<List<Title>> { forYou.Picks.Select(p => p.Title).Where(t => !watched.Contains(t.Imdb)).ToList() };
        lists.AddRange(chosen.Where(s => loaded.ContainsKey(s.Key)).Select(s => Recommend.ForToday(loaded[s.Key], s.Genre, taste, watched, onePerGenre: false)));
        var titles = Meta.Interleave(lists).Take(6).ToList();
        if (titles.Count == 0)
        {
            var heroShelf = picks.FirstOrDefault() ?? Fixed[0];
            var heroFrom = loaded.ContainsKey(heroShelf.Key) ? heroShelf : Fixed[0];
            // Today's picks too, but from the whole pool (not one genre's share), so the banner changes daily.
            titles = Recommend.ForToday(loaded.GetValueOrDefault(heroFrom.Key) ?? new(), heroFrom.Genre, taste, watched, onePerGenre: false).Take(6).ToList();
        }
        var key = string.Join("|", titles.Select(t => t.Imdb)) + Watchly.Theme.IsLight;
        if (key == heroKey) return;
        heroKey = key;
        heroTitles = titles;
        heroPage = 0;

        heroTimer?.Stop();
        if (titles.Count > 1)
        {
            // Moves on by itself, and waits again after every turn by hand (mobile Home.kt Hero).
            heroTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            heroTimer.Tick += (_, _) => { if (IsEffectivelyVisible) ShowHeroPage((heroPage + 1) % heroTitles.Count); };
            heroTimer.Start();
        }
        // Every page's full entry now, not as each comes up: one landing part-way through a turn
        // rebuilt the banner in the middle of its fade.
        foreach (var t in titles) LoadHeroFull(t);
        ShowHeroPage(0);
    }

    /// <summary>The full entries of hero titles: a shelf row carries no logo or runtime.</summary>
    readonly Dictionary<string, Title> heroFull = new();
    readonly HashSet<string> heroAsked = new();

    void LoadHeroFull(Title title)
    {
        if (heroFull.ContainsKey(title.Imdb) || !heroAsked.Add(title.Imdb)) return;
        _ = Meta.LoadTitle(title.Imdb, title.Kind).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            heroAsked.Remove(title.Imdb);
            if (!t.IsCompletedSuccessfully || t.Result is not { } full) return;
            heroFull[full.Imdb] = full;
            if (heroTitles.ElementAtOrDefault(heroPage)?.Imdb == full.Imdb) ShowHeroPage(heroPage);
        }), TaskScheduler.Default);
    }

    /// <summary>The art on show, kept under the next one while the two cross.</summary>
    Grid? heroStage;

    void Turn(int to)
    {
        ShowHeroPage((to + heroTitles.Count) % heroTitles.Count);
        heroTimer?.Stop();
        heroTimer?.Start();
    }

    void ShowHeroPage(int index)
    {
        var leaving = heroStage;
        heroStage = null;
        hero.Children.Clear();
        if (heroTitles.Count == 0)
        {
            hero.Height = 220;
            hero.Children.Add(Ui.Spinner());
            return;
        }
        hero.Height = HeroHeight(Bounds.Height);
        var again = heroPage == index && hero.Tag as string == heroTitles[index].Imdb;
        heroPage = index;
        var title = heroFull.GetValueOrDefault(heroTitles[index].Imdb) ?? heroTitles[index];
        hero.Tag = title.Imdb;
        LoadHeroFull(title);

        // The TV's billboard, as the phone shows it held sideways: the backdrop on the right,
        // faded into the page at its left and foot, and the words down the left beside it.
        var art = new Grid { Cursor = new Cursor(StandardCursorType.Hand) };
        Grid.SetColumn(art, 1);
        if (History.IsRemote(title.Wide))
        {
            var picture = new Border();
            OrderUi.Paint(picture, title.Wide, 1920, top: true);
            art.Children.Add(Ui.FadedArt(picture));
        }
        // Clicking anywhere on the art opens the title, like the phone's full-page Pressable.
        art.PointerReleased += (_, _) => shell.OpenTitle(title);
        var stage = new Grid { ColumnDefinitions = new ColumnDefinitions("28*,72*"), Children = { art } };
        if (!again && leaving is not null)
        {
            // A turn crosses the two pictures; the banner used to drop to the bare page and fade up from it.
            leaving.IsHitTestVisible = false;
            hero.Children.Add(leaving);
            Motion.Fade(leaving, 0, 450, () => hero.Children.Remove(leaving));
        }
        hero.Children.Add(stage);
        heroStage = stage;
        if (!again)
        {
            art.Opacity = 0;
            Motion.Fade(art, 1, 450);
        }

        var mark = Ui.TitleMark(title, 88, 340, 34);
        var facts = Ui.Facts(title);
        facts.Margin = new Thickness(0, 12, 0, 0);
        var words = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = 420,
            Margin = new Thickness(32, 40, 0, 0),
            Children = { mark, facts },
        };
        if (title.Plot is not null)
        {
            var plot = Ui.Text(title.Plot, "Body", "Text");
            plot.Opacity = 0.78;
            plot.MaxHeight = 66;
            plot.TextWrapping = TextWrapping.Wrap;
            plot.TextTrimming = TextTrimming.WordEllipsis;
            plot.Margin = new Thickness(0, 8, 0, 0);
            words.Children.Add(plot);
        }
        var inList = Saved.InMyList(shell.SavedList, title.Imdb);
        var list = Ui.Action(inList ? "In My List" : "My List", inList ? "check" : "plus", () => { shell.ToggleSaved(title, "later"); ShowHeroPage(heroPage); }, width: 132);
        list.Margin = new Thickness(10, 0, 0, 0);
        words.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { Ui.Action("Watch", "play", () => shell.OpenTitle(title), primary: true, width: 132), list },
        });
        hero.Children.Add(words);
        // The words follow the picture in; a rebuild of the page already showing moves nothing.
        if (!again) Motion.Enter(words, 10, 0, 320, 60);

        var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8) };
        for (var i = 0; i < heroTitles.Count; i++)
        {
            var at = i;
            var dot = Ui.Brushed(new Border { Height = 4, Width = i == index ? 16 : 6, CornerRadius = new CornerRadius(2), Margin = new Thickness(3, 0, 3, 0), Cursor = new Cursor(StandardCursorType.Hand) }, i == index ? "Text" : "Faint");
            dot.PointerReleased += (_, e) => { e.Handled = true; Turn(at); };
            dots.Children.Add(dot);
        }
        hero.Children.Add(dots);

        // The phone swipes; a mouse gets arrows, at the foot of the art.
        if (heroTitles.Count > 1)
        {
            var prev = Ui.Round("chevron-left", () => Turn(heroPage - 1), "Text", "Tint", 40, 20);
            var next = Ui.Round("chevron-right", () => Turn(heroPage + 1), "Text", "Tint", 40, 20);
            prev.HorizontalAlignment = next.HorizontalAlignment = HorizontalAlignment.Right;
            prev.VerticalAlignment = next.VerticalAlignment = VerticalAlignment.Bottom;
            prev.Margin = new Thickness(0, 0, 80, 24);
            next.Margin = new Thickness(0, 0, 32, 24);
            hero.Children.Add(prev);
            hero.Children.Add(next);
        }
    }
}
