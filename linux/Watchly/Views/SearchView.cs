using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Watchly.Controls;
using Watchly.Core;
using Watchly.Engine;

namespace Watchly.Views;

/// <summary>
/// src/screens/SearchScreen.tsx: titles first (posters from Cinemeta), with a
/// Streams switch that asks the viewer's addons for a film by name, or plays a pasted link.
/// With nothing asked yet it is somewhere to look around (mobile Pages.kt SearchScreen).
/// </summary>
public sealed class SearchView : UserControl, IDisposable
{
    static readonly (string? Value, string Label)[] Kinds = { (null, "Films & series"), ("movie", "Films only"), ("tv", "Series only") };
    static readonly string[] KidsGenres = { "Animation", "Family", "Adventure", "Fantasy" };

    /// <summary>A film or series each genre's tile is a scene of (core BrowseParts.kt).</summary>
    static readonly Dictionary<string, string> GenreArt = new()
    {
        [Meta.AnimeGenre] = "tt9335498", ["Action"] = "tt2911666", ["Adventure"] = "tt0082971", ["Animation"] = "tt4633694", ["Comedy"] = "tt2278388",
        ["Crime"] = "tt0068646", ["Documentary"] = "tt7775622", ["Drama"] = "tt0111161", ["Family"] = "tt0099785", ["Fantasy"] = "tt0241527",
        ["History"] = "tt15398776", ["Horror"] = "tt1396484", ["Mystery"] = "tt8946378", ["Romance"] = "tt3783958", ["Sci-Fi"] = "tt0816692",
        ["Sport"] = "tt0075148", ["Thriller"] = "tt0114369", ["War"] = "tt8579674", ["Western"] = "tt1853728",
    };

    readonly MainWindow shell = MainWindow.Shell;
    readonly TextBox input;
    readonly ContentControl trailing;
    readonly WrapPanel recentRow = new() { Margin = new Thickness(24, 0, 24, 6) };
    readonly ContentControl filterRow = new() { Focusable = false, Margin = new Thickness(0, 0, 0, 14) };
    readonly ScrollViewer scroll;
    readonly ContentControl results = new() { Focusable = false };
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };

    /// <summary>The page to look around in, kept once made: back on it, its pictures are there.</summary>
    Control? around;
    /// <summary>Its first row, there once its titles are.</summary>
    readonly ContentControl popular = new() { Focusable = false };

    List<string> recent = Searches.Load();
    string? kind;
    string? genre;
    int? decade;
    /// <summary>The lowest IMDb rating shown; null is any.</summary>
    double? atLeast;
    bool torrents;
    bool busy;
    List<Title>? titles;
    List<Hit>? hits;
    int latest;
    string shownFor = "";

    public SearchView()
    {
        var (root, _, body) = Ui.Screen("Search");
        var (box, field, trail) = Ui.SearchField("Films and series");
        input = field;
        trailing = trail;
        box.Margin = new Thickness(24, 4, 24, 12);

        // No margin at the sides: the rows to look through run to the window's edge.
        scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = results };
        results.Margin = new Thickness(0, 0, 0, 32); // see LibraryView: not Padding
        Ui.SmoothWheel(scroll);
        var dock = new DockPanel();
        foreach (var top in new Control[] { box, recentRow, filterRow })
        {
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
        }
        dock.Children.Add(scroll);
        body.Content = dock;
        Content = root;

        input.TextChanged += (_, _) =>
        {
            BuildTrailing();
            BuildChips();
            debounce.Stop();
            debounce.Interval = TimeSpan.FromMilliseconds(Query.Length > 0 ? 400 : 1);
            debounce.Start();
        };
        input.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) { recent = Searches.Remember(input.Text ?? ""); BuildChips(); debounce.Stop(); Run(); }
        }, RoutingStrategies.Tunnel);
        debounce.Tick += (_, _) => { debounce.Stop(); Run(); };
        Net.OnlineChanged += OnOnline;
        KidsMode.Changed += OnKids;
        void Focus() => Dispatcher.UIThread.Post(() => input.Focus(), DispatcherPriority.Input);
        // WPF's IsVisibleChanged fires on first showing too; here the first showing is the attach.
        AttachedToVisualTree += (_, _) => { if (IsVisible) Focus(); };
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && IsVisible) Focus(); };

        BuildTrailing();
        BuildChips();
        Run();
    }

    void OnOnline() => Dispatcher.UIThread.Post(() =>
    {
        if (!Net.IsOnline) return;
        if (titles is { Count: 0 }) Run();
        if (around is not null && popular.Content is null) LoadPopular();
    });

    /// <summary>A kids profile's titles held to the family list once it is in.</summary>
    void OnKids() => Dispatcher.UIThread.Post(() =>
    {
        if (!KidsMode.On) return;
        Run();
        if (around is not null) LoadPopular();
    });

    /// <summary>Another profile's page takes over: this one went on searching behind it.</summary>
    public void Dispose()
    {
        Net.OnlineChanged -= OnOnline;
        KidsMode.Changed -= OnKids;
        debounce.Stop();
    }

    string Query => (input.Text ?? "").Trim();

    bool Filtered => !torrents && (kind is not null || genre is not null || decade is not null || atLeast is not null);

    /// <summary>Nothing asked yet: the page is somewhere to look around.</summary>
    bool Blank => !torrents && Query.Length == 0 && !Filtered;

    /// <summary>A filter changed: what it leaves is read from its top.</summary>
    void Narrow(Action change)
    {
        change();
        scroll.ScrollToHome();
        BuildChips();
        Run();
    }

    void BuildTrailing()
    {
        if (busy) trailing.Content = Ui.Spinner(18);
        else if (!string.IsNullOrEmpty(input.Text)) trailing.Content = Ui.Button(Ui.Glyph("x", 16, "Faint"), () => { input.Clear(); input.Focus(); });
        else trailing.Content = null;
    }

    void BuildChips()
    {
        recentRow.Children.Clear();
        // Only while browsing: once something is typed the box itself is the history.
        if (Query.Length == 0 && recent.Count > 0 && !torrents)
        {
            var clock = Ui.Glyph("clock", 13, "Faint");
            clock.Margin = new Thickness(0, 0, 8, 0);
            recentRow.Children.Add(clock);
            foreach (var q in recent)
            {
                var chip = Ui.Chip(q, false, () => { input.Text = q; input.CaretIndex = q.Length; });
                chip.Margin = new Thickness(0, 0, 8, 6);
                recentRow.Children.Add(chip);
            }
            var clear = Ui.Button(Ui.Glyph("x", 13, "Faint"), () => { recent = Searches.Clear(); BuildChips(); }, tooltip: "Clear recent searches");
            clear.VerticalAlignment = VerticalAlignment.Center;
            recentRow.Children.Add(clear);
        }

        var chips = new List<Control>();
        // A kids profile searches titles only: a release name can't be vetted.
        if (KidsMode.On) torrents = false;
        else chips.Add(Ui.Chip("Streams", torrents, () => Narrow(() =>
        {
            torrents = !torrents;
            hits = null;
            titles = null;
            shownFor = "";
            input.Watermark = torrents ? "A film, or a link to play" : "Films and series";
        }), "search"));
        if (!torrents)
        {
            if (!KidsMode.On) chips.Add(Ui.Rule());
            chips.Add(Filters.Pick(Kinds, kind, k => Narrow(() => kind = k)));
            // Search results carry no genres, so this belongs to browsing only.
            if (Query.Length == 0)
                chips.Add(Filters.Pick(Genres.Select(g => ((string?)g, g)).Prepend((null, "Any genre")).ToList(), genre, g => Narrow(() => genre = g)));
            chips.Add(Filters.Pick(PressMe.Years, decade, d => Narrow(() => decade = d)));
            chips.Add(Filters.Pick(PressMe.Ratings, atLeast, r => Narrow(() => atLeast = r)));
        }
        filterRow.Content = Filters.Row(chips, Filtered ? () => Narrow(() => { kind = genre = null; decade = null; atLeast = null; }) : null);
    }

    static string[] Genres => KidsMode.On ? KidsGenres : Meta.Genres;

    /// <summary>What is popular, whose it is, and a scene for each genre.</summary>
    Control Around()
    {
        // As tall as the row will be, or the page jumps when it lands.
        popular.MinHeight = 330;
        var page = new StackPanel { Children = { popular } };
        void Tiles(string heading, double column, IEnumerable<(Control Tile, string Name, Action Open)> tiles)
        {
            var grid = new ColumnWrap { MinColumn = column, FillRow = true, Margin = new Thickness(Ui.Gutter, Ui.LiftRoom, Ui.Gutter - 14, 0) };
            foreach (var (tile, name, open) in tiles)
            {
                var button = Ui.Button(tile, open, "Lift");
                Avalonia.Automation.AutomationProperties.SetName(button, name);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Margin = new Thickness(0, 0, 14, 14);
                grid.Children.Add(button);
            }
            var head = Ui.Head(heading, null);
            head.Margin = new Thickness(Ui.Gutter, 14, Ui.Gutter, 4);
            page.Children.Add(head);
            page.Children.Add(grid);
        }
        // TMDB knows whose is whose, so not without it. Nor for kids: a studio's list can't be held to the family one.
        if (!KidsMode.On && Tmdb.HasKey)
            foreach (var networks in new[] { true, false })
                Tiles(networks ? "Networks" : "Studios", 200, Tmdb.Studios.Where(s => s.Network == networks).Select(s =>
                {
                    var plate = StudioLogo.Make(s, 116, 50, true);
                    plate.Width = double.NaN;
                    return (plate, s.Name, (Action)(() => shell.OpenStudio(s)));
                }));
        Tiles("Genres", 230, Genres.Select(g => (Scene(g), g, (Action)(() => Narrow(() => genre = g)))));
        LoadPopular();
        return page;
    }

    async void LoadPopular()
    {
        var lists = await Task.WhenAll(Meta.LoadCatalog("movie", Meta.TrendingShelf), Meta.LoadCatalog("tv", Meta.TrendingShelf));
        var now = SourceRules.Unwatched(KidsMode.Only(Meta.Interleave(lists))).Take(20).ToList();
        popular.MinHeight = 0;
        popular.Content = now.Count == 0 ? null : new StackPanel { Children = { Ui.Head("Popular right now", null), Ui.Rail(now, "RailCard", 284) } };
    }

    /// <summary>A genre's tile: a scene of it, darkened to its foot so its name reads (core BrowseParts.kt GenreTile).</summary>
    static Control Scene(string genre)
    {
        var name = OrderUi.White(genre, "TitleText", 16, FontWeight.Bold);
        name.VerticalAlignment = VerticalAlignment.Bottom;
        name.Margin = new Thickness(12, 0, 12, 9);
        var art = Layer(Bare);
        OrderUi.Paint(art, $"https://images.metahub.space/background/small/{GenreArt.GetValueOrDefault(genre)}/img", 480);
        return new Grid { Height = 128, Children = { art, Layer(Shade), name } };
        static Border Layer(IBrush brush) => new() { CornerRadius = new CornerRadius(12), Background = brush };
    }

    static readonly IBrush Bare = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x24));
    static readonly IBrush Shade = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF), 0), new GradientStop(Color.FromArgb(0x33, 0x20, 0x20, 0x24), 0.45), new GradientStop(Color.FromArgb(0xE0, 0x20, 0x20, 0x24), 1) },
    };

    async void Run()
    {
        var q = Query;
        var mine = ++latest;
        if (torrents && !KidsMode.On)
        {
            if (q.Length == 0)
            {
                hits = null;
                SetBusy(false);
                Render();
                return;
            }
            shownFor = q;
            SetBusy(true);
            // Show streams as each addon answers; the spinner in the box stays until the last one has.
            void Arrived(List<Hit> sofar) => Dispatcher.UIThread.Post(() =>
            {
                if (mine != latest) return;
                hits = sofar;
                Render();
            });
            var found = await Search.SearchStreams(q, progress: Arrived).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : new List<Hit>());
            if (mine != latest) return;
            hits = found;
            SetBusy(false);
            Render();
            return;
        }

        if (q.Length > 0 && genre is not null)
        {
            genre = null;
            BuildChips();
        }
        if (Blank)
        {
            titles = null;
            shownFor = "";
            SetBusy(false);
            Render();
            return;
        }
        // Results for an unrelated search are not an answer to this one, nor is a genre's list to anything but it.
        if (q.Length == 0 || shownFor.Length == 0 || !q.StartsWith(shownFor) && !shownFor.StartsWith(q)) titles = null;
        shownFor = q;
        SetBusy(true);
        if (titles is null) Render();
        List<Title> mixed;
        if (q.Length == 0 && genre == Meta.AnimeGenre)
        {
            mixed = await (atLeast is null ? Meta.LoadCatalog("tv", Meta.AnimeGenre) : Meta.LoadTop("tv", Meta.AnimeGenre));
        }
        else
        {
            // Going by rating, browse the best of the genre, not only what's popular this week.
            var filmsJob = q.Length > 0 ? Meta.SearchTitles(q, "movie") : atLeast is null ? Meta.LoadCatalog("movie", genre) : Meta.LoadTop("movie", genre);
            var seriesJob = q.Length > 0 ? Meta.SearchTitles(q, "tv") : atLeast is null ? Meta.LoadCatalog("tv", genre) : Meta.LoadTop("tv", genre);
            // And every addon catalogue that searches, as Stremio asks them all.
            var addonsJob = q.Length > 0 && !KidsMode.On ? Meta.SearchAddons(q) : Task.FromResult(new List<Title>());
            var popularJob = q.Length > 0 ? Task.WhenAll(Meta.PopularIds("movie"), Meta.PopularIds("tv")) : null;
            var films = await filmsJob;
            var series = await seriesJob;
            if (popularJob is not null)
            {
                // A search: most wanted first, films and series together (Meta.RankSearch).
                var popular = await popularJob;
                mixed = Meta.RankSearch(q, films, series, await addonsJob, popular[0], popular[1]);
            }
            else
            {
                // Browsing: interleaved, so looking for a show doesn't mean scrolling past thirty films.
                // Cinemeta's film lists carry some series too (Cyberpunk: Edgerunners): those go from the films,
                // or the film's copy came first, was the one kept, and opened with no seasons.
                var shows = series.Select(s => s.Imdb).ToHashSet();
                mixed = Meta.Interleave(new[] { series, films.Where(f => !shows.Contains(f.Imdb)).ToList() });
            }
        }
        if (mine != latest) return;
        mixed = KidsMode.Only(mixed);
        if (q.Length == 0) mixed = SourceRules.Unwatched(mixed);
        // A search's answers carry no IMDb score (a catalogue's do): with a rating asked for, each one's is looked up,
        // or "IMDb 7+" found nothing at all.
        if (atLeast is not null)
        {
            mixed = (await Task.WhenAll(mixed.Select(Rated))).ToList();
            if (mine != latest) return;
        }
        titles = mixed;
        SetBusy(false);
        Render();
    }

    static async Task<Title> Rated(Title t) =>
        t.Rating is null && t.Imdb.StartsWith("tt") && await Meta.RatingOf(t.Imdb, t.Kind) is { } score ? t with { Rating = score } : t;

    void SetBusy(bool on)
    {
        busy = on;
        BuildTrailing();
    }

    void Render()
    {
        if (torrents)
        {
            var list = new StackPanel { Margin = new Thickness(24, 0, 24, 0) };
            if (hits is { Count: > 0 })
            {
                list.Children.Add(Ui.Text($"{hits.Count} STREAMS", "Overline", "Faint"));
                Ui.Fill(list, hits, hit => list.Children.Add(HitRow(hit)));
            }
            else if (!busy)
            {
                var note = Ui.Text(hits is null
                    ? "Ask your addons for a film by name, or paste a link to play it as it is — a video on your own media server, or a magnet. You can also drop a .torrent file or a magnet link anywhere on this window."
                    : !Addons.HasStreams && Search.LinkHit(Query) is null ? "No addons to ask yet. Add one under Settings → Addons, or paste a link."
                    : "No streams for that.", "Meta", "Faint", 13);
                note.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
                note.Margin = new Thickness(0, 24, 0, 0);
                list.Children.Add(note);
            }
            results.Content = list;
            return;
        }

        if (Blank)
        {
            results.Content = around ??= Around();
            return;
        }

        var shown = (titles ?? new()).Where(t => (kind is null || t.Kind == kind) && PressMe.Fits(t, atLeast, decade)).ToList();
        var page = new StackPanel { Margin = new Thickness(24, 0, 24, 0) };
        if (shown.Count > 0)
        {
            var heading = Ui.Text(genre ?? "Top results", "TitleText", "Text", 18, FontWeight.Bold);
            heading.Margin = new Thickness(0, 0, 0, 12);
            page.Children.Add(heading);
            var grid = Ui.Grid(shown);
            // A query that led somewhere is the one worth keeping.
            grid.AddHandler(PointerReleasedEvent, (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Left && Query.Length > 0) recent = Searches.Remember(Query);
            }, RoutingStrategies.Tunnel, true);
            page.Children.Add(grid);
        }
        else if (titles is null) page.Children.Add(new Border { Child = Ui.Spinner(28), Margin = new Thickness(0, 48, 0, 0) });
        else page.Children.Add(titles.Count > 0 ? Ui.Empty("search", "Nothing matches the filters", "Try a lower rating, or another genre.")
            : Query.Length > 0 ? Ui.Empty("search", $"Nothing found for “{Query}”", "")
            : Net.IsOnline ? Ui.Empty("search", "Nothing here", "") : Ui.Empty("wifi-off", "Could not load this page", "Check the connection and try again."));
        results.Content = page;
    }

    Control HitRow(Hit hit)
    {
        var tone = Ui.HealthTone(hit.Seeders);
        var meta = string.Join("  ·  ", new[] { hit.Size > 0 ? Format.Bytes(hit.Size) : null, hit.Quality, hit.Direct ? "Direct" : hit.External ? "Opens in the browser" : hit.SwarmText, hit.Addon.Length > 0 ? hit.Addon : null }.Where(s => s is not null));
        var name = Ui.Text(hit.Name, "Label", "Text", 13);
        ToolTip.SetTip(name, hit.Name);
        var sub = Ui.Text(meta, "Meta", "Faint");
        sub.Margin = new Thickness(0, 3, 0, 0);
        var body = new StackPanel { Children = { name, sub }, VerticalAlignment = VerticalAlignment.Center };

        var copy = Ui.Round("copy", async () =>
        {
            // The clipboard can be unreachable for a moment; say so rather than let the exception reach the whole window.
            try
            {
                await TopLevel.GetTopLevel(this)!.Clipboard!.SetTextAsync(hit.Uri);
                shell.Toast(hit.Direct ? "Link copied" : "Magnet link copied");
            }
            catch
            {
                shell.Toast("Couldn't reach the clipboard — try again", true);
            }
        }, "Accent", "SurfaceAlt", 32, 15, hit.Direct ? "Copy link" : "Copy magnet link");
        copy.Margin = new Thickness(0, 0, 8, 0);
        var dot = Ui.Brushed(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 4, 0) }, hit.Direct ? "Good" : tone.Fg);

        var dock = new DockPanel { Margin = new Thickness(0, 12, 0, 12) };
        DockPanel.SetDock(dot, Dock.Right);
        dock.Children.Add(dot);
        // The download engine is a torrent client; a link is streamed only.
        if (hit.IsTorrent)
        {
            var download = Ui.Round("download", () =>
            {
                if (Query.Length > 0) recent = Searches.Remember(Query);
                shell.BeginDownload(new DownloadJob { Uri = hit.Uri, Auto = "best", Title = hit.Name, TitleName = TitleText.SearchableName(hit.Name) });
            }, "Accent", "SurfaceAlt", 32, 15, "Download");
            DockPanel.SetDock(download, Dock.Right);
            dock.Children.Add(download);
        }
        DockPanel.SetDock(copy, Dock.Right);
        dock.Children.Add(copy);
        dock.Children.Add(body);

        var line = new Border { Child = dock, BorderThickness = new Thickness(0, 0, 0, 1) };
        line.SetResourceReference(Border.BorderBrushProperty, "Line");
        var row = Ui.Button(line, () =>
        {
            if (Query.Length > 0) recent = Searches.Remember(Query);
            // A torrent goes straight to its file list — someone who tapped a release wants to see what is in it.
            _ = shell.StreamHit(hit, new OpenOptions { TitleName = TitleText.SearchableName(hit.Name) });
        }, "Row");
        // The wash under the pointer reaches a little past the words, into the page's own padding.
        row.Padding = new Thickness(10, 0, 10, 0);
        row.Margin = new Thickness(-10, 0, -10, 0);
        row.CornerRadius = new CornerRadius(8);
        return row;
    }
}
