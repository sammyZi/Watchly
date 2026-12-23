using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Watchly.Controls;
using Watchly.Core;
using Watchly.Engine;

namespace Watchly.Views;

/// <summary>
/// src/screens/SearchScreen.tsx: titles first (posters from Cinemeta), with a
/// Streams switch that asks the viewer's addons for a film by name, or plays a pasted link.
/// </summary>
public sealed class SearchView : UserControl
{
    static readonly string[] BrowseGenres = { Meta.AnimeGenre, "Action", "Comedy", "Drama", "Thriller", "Horror", "Sci-Fi", "Animation" };

    readonly MainWindow shell = MainWindow.Shell;
    readonly TextBox input;
    readonly ContentControl trailing;
    readonly WrapPanel recentRow = new() { Margin = new Thickness(24, 0, 24, 12) };
    readonly WrapPanel chipRow = new() { Margin = new Thickness(24, 0, 24, 12) };
    readonly ContentControl results = new() { Focusable = false };
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };

    List<string> recent = Searches.Load();
    string? kind;
    string? genre;
    /// <summary>The lowest IMDb rating shown; null is any.</summary>
    int? atLeast;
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

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = results };
        results.Margin = new Thickness(24, 0, 24, 32); // see LibraryView: not Padding
        var dock = new DockPanel();
        foreach (var top in new Control[] { box, recentRow, chipRow })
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
        Net.OnlineChanged += () => Dispatcher.UIThread.Post(() => { if (Net.IsOnline && titles is { Count: 0 }) Run(); });
        void Focus() => Dispatcher.UIThread.Post(() => input.Focus(), DispatcherPriority.Input);
        // WPF's IsVisibleChanged fires on first showing too; here the first showing is the attach.
        AttachedToVisualTree += (_, _) => { if (IsVisible) Focus(); };
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && IsVisible) Focus(); };

        BuildTrailing();
        BuildChips();
        Run();
    }

    string Query => (input.Text ?? "").Trim();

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

        chipRow.Children.Clear();
        void Add(Control e) { e.Margin = new Thickness(0, 0, 8, 6); chipRow.Children.Add(e); }
        // A kids profile searches titles only: a release name can't be vetted.
        if (KidsMode.On) torrents = false;
        if (!KidsMode.On) Add(Ui.Chip("Streams", torrents, () =>
        {
            torrents = !torrents;
            hits = null;
            titles = null;
            shownFor = "";
            input.Watermark = torrents ? "A film, or a link to play" : "Films and series";
            BuildChips();
            Run();
        }, "search"));
        if (!torrents)
        {
            Add(Ui.Rule());
            Add(Ui.Chip("Films", kind == "movie", () => { kind = kind == "movie" ? null : "movie"; BuildChips(); Render(); }, "film"));
            Add(Ui.Chip("Series", kind == "tv", () => { kind = kind == "tv" ? null : "tv"; BuildChips(); Render(); }, "tv"));
            Add(Ui.Rule());
            foreach (var min in new[] { 7, 8, 9 })
                Add(Ui.Chip($"IMDb {min}+", atLeast == min, () => { atLeast = atLeast == min ? null : min; BuildChips(); Run(); }));
        }
        // Search results carry no genres, so these belong to browsing only.
        if (!torrents && Query.Length == 0)
        {
            Add(Ui.Rule());
            foreach (var g in BrowseGenres)
                Add(Ui.Chip(g, genre == g, () => { genre = genre == g ? null : g; BuildChips(); Run(); }));
        }
    }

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

        if (q.Length > 0) genre = null;
        // Results for an unrelated search are not an answer to this one.
        if (shownFor.Length > 0 && q.Length > 0 && !q.StartsWith(shownFor) && !shownFor.StartsWith(q))
        {
            titles = null;
            Render();
        }
        shownFor = q;
        SetBusy(true);
        List<Title> mixed;
        if (q.Length == 0 && genre == Meta.AnimeGenre)
        {
            mixed = await (atLeast is null ? Meta.LoadCatalog("tv", Meta.AnimeGenre) : Meta.LoadTop("tv", Meta.AnimeGenre));
        }
        else
        {
            // Going by rating, browse the best of the genre, not only what's popular this week.
            var filmsJob = q.Length > 0 ? Meta.SearchTitles(q, "movie") : atLeast is null ? Meta.LoadCatalog("movie") : Meta.LoadTop("movie", genre);
            var seriesJob = q.Length > 0 ? Meta.SearchTitles(q, "tv") : atLeast is null ? Meta.LoadCatalog("tv") : Meta.LoadTop("tv", genre);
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
                films = films.Where(f => !shows.Contains(f.Imdb)).ToList();
                mixed = new List<Title>();
                for (var i = 0; i < Math.Max(films.Count, series.Count); i++)
                {
                    if (i < films.Count) mixed.Add(films[i]);
                    if (i < series.Count) mixed.Add(series[i]);
                }
                mixed = Meta.UniqueById(mixed.Concat(await addonsJob));
            }
        }
        if (mine != latest) return;
        titles = KidsMode.Only(mixed);
        SetBusy(false);
        Render();
    }

    void SetBusy(bool on)
    {
        busy = on;
        BuildTrailing();
    }

    void Render()
    {
        if (torrents)
        {
            var list = new StackPanel();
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

        var shown = (titles ?? new()).Where(t => (kind is null || t.Kind == kind) && (atLeast is null || (t.Score ?? 0) >= atLeast) && (genre is null || genre == Meta.AnimeGenre || t.Genres.Contains(genre))).ToList();
        var page = new StackPanel();
        if (shown.Count > 0)
        {
            var heading = Ui.Text((Query.Length > 0 ? $"{shown.Count} results" : "Popular right now").ToUpperInvariant(), "Overline");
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
        else if (!busy)
        {
            var note = Ui.Text(titles is null ? "Loading…" : "Nothing matches that.", "Meta", "Faint", 13);
            note.HorizontalAlignment = HorizontalAlignment.Center;
            note.Margin = new Thickness(0, 24, 0, 0);
            page.Children.Add(note);
        }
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
