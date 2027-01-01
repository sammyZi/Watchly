using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Watchly.Controls;
using Watchly.Core;
using Watchly.Engine;

namespace Watchly.Views;

/// <summary>
/// One title, laid out as the phone shows it held sideways and as the TV does (mobile
/// Detail.kt): the backdrop on the right, the logo, facts and Play down the left, the
/// actions under them, then the episodes of a series and the releases to play.
/// </summary>
public sealed partial class DetailView : UserControl, IDisposable
{
    static readonly string[] Qualities = { "4K", "1080p", "720p", "CAM" };
    /// <summary>Calibration knob, the phone's PLAY_GRACE_MS: the first addon's releases wait this long for better ones.</summary>
    const int PartialMs = 1000;
    const int EpisodePage = 10;
    /// <summary>Past this the list is noise; the best are at the top.</summary>
    const int MaxSources = 60;
    /// <summary>The words' column beside the backdrop, and the lists under it.</summary>
    const double Column = 460, ListWidth = 720;

    readonly MainWindow shell = MainWindow.Shell;
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly StackPanel content = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(32, 72, 32, 40) };
    readonly Border backdrop = new();
    /// <summary>The picture's small copy, there at once, until <see cref="backdrop"/> lands over it.</summary>
    readonly Border firstArt = new();
    /// <summary>Cinematic: the page's own background, a blurred copy of the picture, under the rail too.</summary>
    readonly Border cinema = new() { Opacity = 0, IsHitTestVisible = false };
    readonly bool cinematic;
    /// <summary>Colours from artwork: the page in the picture's tone, over the plain page; no stops is see-through.</summary>
    readonly LinearGradientBrush tint = new() { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
    string? tintUrl;
    int? tone;
    readonly DispatcherTimer searchDelay = new() { Interval = TimeSpan.FromMilliseconds(280) };

    Title title;
    List<Hit>? sources;
    string? sourceKey;
    Episode? picked;
    /// <summary>It was picked here by hand, so ticking it watched leaves it picked.</summary>
    bool chosen;
    int? season;
    bool wholeSeason;
    string? wanted;
    /// <summary>The addon picked to list sources from; null is every addon.</summary>
    string? wantedAddon;
    /// <summary>How the sources are listed: one of <see cref="Hit.Orders"/>. Play goes by the ranking whatever it is.</summary>
    string order = Hit.Orders[0];
    /// <summary>The releases' language; null is any.</summary>
    Lang? lang;
    bool plotOpen;
    bool saving;
    /// <summary>An episode's download button asked before its releases were in: keep the best once they are.</summary>
    string? error;
    string? backdropUrl;
    CancellationTokenSource? searching;
    int searchGen;
    FrameworkElement? sourcesAnchor;
    /// <summary>Rating, cast and what's alike. Without a key or a connection the page is as it was.</summary>
    TmdbTitle? tmdb;
    WatchOrder? inOrder;

    public Title Current => title;

    public DetailView(Title seed)
    {
        title = seed;
        cinematic = shell.Settings.Cinematic && (seed.Wide ?? seed.Poster) is not null;
        if (seed.Kind == "tv")
        {
            picked = title.Episodes.Count > 0 ? UpNext() : GuessEpisode(seed.Imdb, shell.EpisodeProgress(title.Episodes, title.Imdb));
            season = picked.Season;
        }

        // The backdrop stays put while the page scrolls over it.
        var stage = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(30, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(70, GridUnitType.Star) } },
            RowDefinitions = { new RowDefinition { Height = new GridLength(90, GridUnitType.Star) }, new RowDefinition { Height = new GridLength(10, GridUnitType.Star) } },
        };
        var art = Ui.FadedArt(new Grid { Children = { firstArt, backdrop } }, soft: cinematic);
        Grid.SetColumn(art, 1);
        stage.Children.Add(art);

        scroll.Content = content;
        Ui.SmoothWheel(scroll);

        // mobile Ui.kt BackButton: round, dark, over the art.
        var back = Ui.Round("arrow-left", () => shell.CloseLayer(this), "Text", "Tint", 40, 20, "Back");
        ((Icon)back.Content).Foreground = Brushes.White;
        back.Background = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0));
        back.HorizontalAlignment = HorizontalAlignment.Left;
        back.VerticalAlignment = VerticalAlignment.Top;
        back.Margin = new Thickness(20, 16, 0, 0);

        Content = new Grid { Children = { cinema, stage, scroll, back } };
        Theme.Changed += PaintTint;

        searchDelay.Tick += (_, _) => { searchDelay.Stop(); FindReleases(); };
        shell.LibraryChanged += OnLibrary;
        shell.OpeningChanged += RenderSoon;
        Addons.Changed += OnAddons;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && dirty) RenderSoon();
            WarmUp();
        };

        inOrder = WatchOrders.Of(seed.Imdb);
        Follow();
        Render();
        LoadFull();
        NewEpisodes.MarkSeen(title);
        LoadTmdb();
        LoadScores();
        LoadPlot();
        FindReleases();
    }

    async void LoadTmdb()
    {
        tmdb = await Tmdb.Title(title.Imdb, title.Kind, old => { tmdb = old; RenderSoon(); }) ?? tmdb;
        if (tmdb is not null) RenderSoon();
        if (inOrder is null && title.Kind == "movie" && await Tmdb.OrderOf(title.Imdb) is { } order)
        {
            inOrder = order;
            RenderSoon();
        }
    }

    bool closed, dirty, rendering;

    /// <summary>
    /// The page built once for all that arrives together: the full entry, TMDB, stills and releases each built it
    /// again, half a dozen times per opening. Not at all once closed, and behind the player only when it is back.
    /// </summary>
    void RenderSoon()
    {
        dirty = true;
        if (rendering || closed || !IsVisible) return;
        rendering = true;
        Dispatcher.BeginInvoke(() =>
        {
            rendering = false;
            if (closed || !IsVisible) return;
            Follow();
            Render();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Where the series was left at the last look; null before the first.</summary>
    string? leftAt;

    /// <summary>
    /// The page goes on to where the player got to: five episodes later, Play, the season and the sources still
    /// stood at the first. Not when nothing was played since, so an episode picked here stays picked.
    /// </summary>
    void Follow()
    {
        if (title.Kind != "tv" || title.Episodes.Count == 0) return;
        var at = LeftAt();
        var was = leftAt;
        leftAt = at?.Id ?? "";
        if (was is null || at is null || at.Id == was || at.Id == picked?.Id) return;
        GoTo(at);
    }

    void GoTo(Episode ep)
    {
        (picked, chosen, season, hundred, wholeSeason) = (ep, false, ep.Season, null, false);
        FindReleases();
    }

    /// <summary>Where the series was left here. Not a spot that another device has finished since: there, the show moved on.</summary>
    Episode? LeftAt() => History.ContinueEpisode(title, shell.HistoryList.Where(h => !Trackers.Synced.FinishedSince(h)), shell.Links, Marks.Library);

    /// <summary>What Play offers first: where the series was left, else the first episode not watched.</summary>
    Episode UpNext()
    {
        if (LeftAt() is { } at) return at;
        var progress = shell.EpisodeProgress(title.Episodes, title.Imdb);
        return title.Episodes.FirstOrDefault(e => e.Season > 0 && progress.GetValueOrDefault(e.Id) < EpisodeLinks.Watched) ?? title.Episodes[0];
    }

    public void Dispose()
    {
        closed = true;
        shell.LibraryChanged -= OnLibrary;
        shell.OpeningChanged -= RenderSoon;
        Addons.Changed -= OnAddons;
        Theme.Changed -= PaintTint;
        searching?.Cancel();
        searchDelay.Stop();
        WarmUp();
    }

    /// <summary>What Play opens now, and the magnet connected to for it ([TorrentEngine.WarmUp]).</summary>
    Hit? playHit;
    /// <summary>[warmTag]: the episode of it, a pack holding several.</summary>
    string? warmUri, warmTag;
    CancellationTokenSource? warming;
    /// <summary>The one a page last warmed: another page of the same title may be the one on show by the time this lets go.</summary>
    static string? onShow;
    /// <summary>Calibration knobs: the first rows of a search reorder as more land, not each one in turn; and a page also goes as Play is pressed, or is come back to.</summary>
    const int WarmSettleMs = 1000, WarmKeepMs = 30_000;

    /// <summary>Connects to the release Play would open while the page is on show and fetches its start, and lets go of the one before. TorBox may have the file: nothing then.</summary>
    void WarmUp()
    {
        var uri = !closed && IsVisible && !TorBox.On && shell.Settings.WarmUp && playHit is { IsTorrent: true } hit ? hit.Uri : null;
        var (tag, idx) = (PickedTag, playHit?.FileIdx);
        if (uri == warmUri && (uri is null || tag == warmTag)) return;
        warming?.Cancel();
        if (warmUri is { } old && old != uri) _ = LetGo(old, WarmKeepMs);
        if (uri is not null || onShow == warmUri) onShow = uri;
        (warmUri, warmTag) = (uri, tag);
        if (uri is null) return;
        warming = new CancellationTokenSource();
        _ = Connect(uri, warming.Token);

        async Task Connect(string magnet, CancellationToken ct)
        {
            try { await Task.Delay(WarmSettleMs, ct); } catch (OperationCanceledException) { return; }
            if (shell.IsOpening || StreamSession.Current is not null) return;
            // The trackers Play would ask.
            var asked = shell.Settings.AddTrackers ? TitleText.WithTrackers(magnet) : magnet;
            await Task.Run(() => TorrentEngine.Instance.WarmUp(asked, files => Pick.PickEpisodeFile(files, tag, idx), ct));
        }
    }

    async Task LetGo(string magnet, int after)
    {
        if (after > 0)
        {
            // Being opened, it is about to be the stream's; once it is, there is nothing to let go of.
            do await Task.Delay(after); while (shell.IsOpening);
            if (warmUri == magnet || onShow == magnet) return;
        }
        if (TorrentEngine.Started) await Task.Run(() => TorrentEngine.Instance.Cool(magnet));
    }

    /// <summary>TMDB's stills for the season on show, where metahub's are 404s (Jujutsu Kaisen past season 1).</summary>
    /// <summary>By "imdb:season"; one ask each, and a list numbered through the show spans several.</summary>
    readonly Dictionary<string, Dictionary<int, string>> stills = new();

    string? StillOf(Episode ep) => stills.GetValueOrDefault($"{title.Imdb}:{ep.Season}")?.GetValueOrDefault(ep.Number);

    async void LoadStills(string imdb, int season)
    {
        var key = $"{imdb}:{season}";
        if (!stills.TryAdd(key, new())) return;
        var found = await Tmdb.Stills(imdb, season, old => { stills[key] = old; RenderSoon(); });
        if (found.Count == 0) return;
        stills[key] = found;
        RenderSoon();
    }

    async void Tint()
    {
        var url = title.Wide ?? title.Poster;
        if (!(cinematic || shell.Settings.ArtTint) || url is null || url == tintUrl) return;
        tintUrl = url;
        if (!cinematic) tone = await Theme.ArtTone(url);
        PaintTint();
    }

    async void PaintCinema(string url)
    {
        if (await Theme.Cinematic(url) is not { } picture || url != tintUrl) return;
        // Out past the room PushLayer left for the rail.
        cinema.Margin = new Thickness(-Padding.Left, 0, 0, 0);
        cinema.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        cinema.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(320)));
    }

    /// <summary>Level down the page to half-way, then deepening — the phone's, faded in from the plain page.</summary>
    void PaintTint()
    {
        // The wash is the page's colour: another theme, another copy.
        if (cinematic) { if (tintUrl is { } url) PaintCinema(url); return; }
        if (tone is not { } t) return;
        var (top, foot) = Theme.PageTones(t);
        if (tint.GradientStops.Count == 0)
        {
            var bg = (Color)Application.Current.Resources["BgColor"];
            foreach (var at in new[] { 0, 0.5, 1 }) tint.GradientStops.Add(new GradientStop(bg, at));
            // The page's own background, in place of the plain one MainWindow gave it: it runs on
            // under the floating rail, which takes the colour too. Always after PushLayer — the tone is awaited.
            Background = tint;
        }
        var fade = new Duration(TimeSpan.FromMilliseconds(600));
        tint.GradientStops[0].BeginAnimation(GradientStop.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(top, fade));
        tint.GradientStops[1].BeginAnimation(GradientStop.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(top, fade));
        tint.GradientStops[2].BeginAnimation(GradientStop.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(foot, fade));
    }

    void OnLibrary()
    {
        aniOld = true;
        RenderSoon();
    }

    /// <summary>A shelf row carries no episodes or logo, so the full record is always fetched.</summary>
    async void LoadFull()
    {
        if (title.Plot is not null && title.Logo is not null && (title.Kind == "movie" || title.Episodes.Count > 0)) return;
        if (await Meta.LoadTitle(title.Imdb, title.Kind, Took) is { } full) Took(full);
    }

    /// <summary>The full record, in the page: once as it was kept here, when that is over a day old, and again as it is now.</summary>
    void Took(Title full)
    {
        // A score the card had and the full answer lacks stays.
        title = full with { Rating = full.Rating ?? title.Rating };
        NewEpisodes.MarkSeen(title);
        if (title.Kind == "tv" && title.Episodes.Count > 0)
        {
            // Swap the S01E01 guess for the real next episode once Cinemeta answers.
            if (picked is null || string.IsNullOrEmpty(picked.Name))
            {
                var next = UpNext();
                var same = picked is not null && picked.Season == next.Season && picked.Number == next.Number;
                picked = next;
                season = next.Season;
                if (!same) FindReleases();
            }
            else picked = title.Episodes.FirstOrDefault(e => e.Id == picked.Id) ?? picked;
        }
        RenderSoon();
    }

    static Episode GuessEpisode(string imdb, Dictionary<string, double> progress)
    {
        var prefix = imdb + ":";
        var rows = progress
            .Where(p => p.Key.StartsWith(prefix))
            .Select(p => (p.Key, Parts: p.Key[prefix.Length..].Split(':'), Pct: p.Value))
            .Where(r => r.Parts.Length == 2 && int.TryParse(r.Parts[0], out _) && int.TryParse(r.Parts[1], out _))
            .Select(r => (r.Key, Season: int.Parse(r.Parts[0]), Episode: int.Parse(r.Parts[1]), r.Pct))
            .OrderBy(r => r.Season).ThenBy(r => r.Episode)
            .ToList();
        var next = rows.FirstOrDefault(r => r.Pct < EpisodeLinks.Watched);
        if (next.Key is null && rows.Count > 0) next = rows[0];
        return new Episode
        {
            Id = next.Key ?? $"{imdb}:1:1",
            Season = next.Key is null ? 1 : next.Season,
            Number = next.Key is null ? 1 : next.Episode,
        };
    }

    string PickKey => (picked is not null ? $"{picked.Season}:{picked.Number}" : $"movie:{title.Imdb}") + $":{lang?.Code}";
    int? PickedAbsolute => picked is not null ? Meta.AbsoluteNumber(title.Episodes, picked.Season, picked.Number) : null;
    string? PickedTag => picked is not null ? Search.PickTag(picked.Season, picked.Number, PickedAbsolute) : null;
    /// <summary>"S2:E4", as the phone and the TV write an episode.</summary>
    static string Short(Episode ep) => $"S{ep.Season}:E{ep.Number}";

    /// <summary>Nothing found; with a language picked, that is the likely reason, so it says so.</summary>
    string NoneFound()
    {
        if (!Addons.HasStreams) return Addons.NoneYet;
        var what = picked is null ? title.Name : Short(picked);
        return lang is null || SourceRules.HidAll ? SourceRules.NoneFor(what) : $"No {what} in {lang.Name} — change the language and try again";
    }

    /// <summary>The addons are still being asked: nothing found yet is not nothing to be found.</summary>
    bool looking;
    /// <summary>Play was pressed with nothing found: they are asked once more, and this plays what comes.</summary>
    bool again;
    /// <summary>Nothing here to ask for sources: the page says how to add some. Not to a kids profile, which can't.</summary>
    bool bare;

    /// <summary>The first addon that has sources was added, from this page or elsewhere: they are looked for now.</summary>
    void OnAddons() => Dispatcher.BeginInvoke(() =>
    {
        if (!bare || !Addons.HasStreams) return;
        bare = false;
        FindReleases();
        RenderSoon();
    });

    /// <summary>In the place of the sources. Names no addon, and points to none: which one is the viewer's own choice.</summary>
    FrameworkElement NoSourcesCard()
    {
        var body = Ui.Text("Watchly is only a player and comes with no sources. Check the internet for a streaming addon you trust, then add its link here. Only watch what you have the right to watch.", "Meta", "Muted", 13);
        body.TextWrapping = TextWrapping.Wrap;
        body.Margin = new Thickness(0, 4, 0, 12);
        var card = Ui.Card(new StackPanel { Children = { Ui.Text("No sources added yet", "Label", "Text", 15, FontWeights.SemiBold), body, Ui.Action("Add an addon", "puzzle", shell.OpenAddons, primary: true) } }, "Tint", 10, new Thickness(14));
        card.Margin = new Thickness(0, 14, 0, 0);
        return card;
    }

    /// <summary>Releases for the selected episode (or the film), debounced across season flips.</summary>
    void FindReleases(bool debounce = false)
    {
        if (debounce && sourceKey is not null)
        {
            searchDelay.Stop();
            searchDelay.Start();
            return;
        }
        if (closed) return;
        searching?.Cancel();
        var cts = new CancellationTokenSource();
        searching = cts;
        var mine = ++searchGen;
        var key = PickKey;
        error = null;
        looking = true;
        again = false;
        // What the quick addons have, a moment after the first answers (for another to beat it), not when the slowest has.
        List<Hit>? partial = null;
        var done = false;
        void Arrived(List<Hit> sofar) => Dispatcher.BeginInvoke(async () =>
        {
            var first = partial is null;
            partial = sofar;
            if (first) await Task.Delay(PartialMs);
            else if (sourceKey != key) return;
            if (mine == searchGen && !done) Show(partial);
        });
        var job = picked is not null
            ? Search.SearchEpisode(picked.Id, title.Name, picked.Season, lang, title.StremioType, title, Arrived)
            : Search.SearchStreams(title.Name, cts.Token, title.Imdb, progress: Arrived, lang: lang, type: title.StremioType);
        job.ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (mine != searchGen) return;
            done = true;
            looking = false;
            if (t.IsFaulted) error = t.Exception?.GetBaseException().Message;
            Show(t.IsCompletedSuccessfully ? t.Result : new List<Hit>());
            if (!again || closed || !IsVisible) return;
            again = false;
            if (sources is { Count: > 0 }) Start(sources[0], false);
            else shell.Toast(NoneFound(), true);
        }));

        void Show(List<Hit> hits)
        {
            sources = hits;
            sourceKey = key;
            if (wanted is not null && !sources.Any(h => h.Quality == wanted)) wanted = null;
            if (wantedAddon is not null && !sources.Any(h => h.Addon == wantedAddon)) wantedAddon = null;
            RenderSoon();
        }
    }

    // ── Render ──────────────────────────────────────────────────────────────

    static TextBlock Heading(string text, double size = 18)
    {
        var t = Ui.Text(text, "TitleText", "Text", size, FontWeights.Bold);
        t.Margin = new Thickness(0, 0, 0, 12);
        return t;
    }

    void Render()
    {
        dirty = false;
        var offset = scroll.VerticalOffset;
        content.Children.Clear();

        // Genres let it through, its rating doesn't: a kids profile stops here.
        if (KidsMode.On && Tmdb.TooOldForKids(tmdb?.Certificate))
        {
            searching?.Cancel();
            backdrop.Background = firstArt.Background = null;
            cinema.Visibility = Visibility.Hidden;
            content.Children.Add(Ui.Empty("lock", "Not for this profile", $"{title.Name} is rated {tmdb!.Certificate}. Switch to a grown-up's profile to watch it."));
            // What was being made ready for Play is let go of.
            playHit = null;
            WarmUp();
            return;
        }

        var url = title.Wide;
        if (url is not null && url != backdropUrl && ImageUrl.Load(url, 1920) is { } image)
        {
            backdropUrl = url;
            if (ImageUrl.SmallArt(url) is var small && small != url && ImageUrl.Load(small, 640) is { } first)
                firstArt.Background = new ImageBrush(first) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
            backdrop.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
        }
        Tint();

        var progress = shell.EpisodeProgress(title.Episodes, title.Imdb);
        var resume = title.Kind == "movie" ? shell.FilmProgress(title.Imdb) : null;
        var fresh = sourceKey == PickKey;
        var shown = sources?.Where(h => (wanted is null || h.Quality == wanted) && (wantedAddon is null || h.Addon == wantedAddon)).ToList();
        var best = fresh ? shown?.FirstOrDefault() : null;
        playHit = best;
        WarmUp();
        var bestTorrent = fresh ? shown?.FirstOrDefault(h => h.IsTorrent) : null;
        // A film left part-way on Stremio, never here, still says Resume: the release picked starts at that spot.
        var seen = picked is not null ? progress.GetValueOrDefault(picked.Id)
            : resume is { } r ? Math.Min(100, r.Position / r.Duration * 100)
            : Trackers.Synced.PausedAt(title.Imdb, null) ?? 0;
        var canResume = seen >= 1 && seen < EpisodeLinks.Watched;
        var wait = shell.IsOpening || saving;
        // Nothing to play: Play is grey. Never while the addons are being asked, nor with a copy here already.
        bare = !Addons.HasStreams && !KidsMode.On && shown is not { Count: > 0 };
        var none = best is null && (bare || (fresh && sources is not null && !looking));
        var own = none ? OwnCopy() : null;
        none &= own is null;
        var live = (best is not null || own is not null) && !wait;

        var head = new StackPanel { Width = Column, HorizontalAlignment = HorizontalAlignment.Left };
        head.Children.Add(MarkAndStudio());
        var facts = Ui.Facts(title);
        facts.Margin = new Thickness(0, 12, 0, 16);
        head.Children.Add(facts);
        if (scores.Count > 0) head.Children.Add(ScoreRow());
        LoadAniList();
        if (ani is { } entry) head.Children.Add(AniListRow(entry));
        var marks = new StackPanel { Orientation = Orientation.Horizontal };
        if (tmdb?.Certificate is { } certificate) marks.Children.Add(CertificateBadge(certificate));
        if (title.StremioType == "movie" && (seen >= EpisodeLinks.Watched || Trackers.Everywhere.Films.Contains(title.Imdb)))
            marks.Children.Add(WatchedBadge(seen >= EpisodeLinks.Watched ? shell.HistoryList.Where(h => h.Imdb == title.Imdb).Select(h => (long?)h.LastPlayed).Max() : null));
        if (marks.Children.Count > 0) head.Children.Add(marks);

        // The one thing most people want: start the healthiest release — or carry on.
        var label = wait ? saving ? "Starting download…" : "Opening…"
            : best is null && own is null ? none ? "No sources" : "Finding sources…"
            : canResume ? "Resume  ·  " + (picked is null ? "" : Short(picked) + "  ·  ") + (TimeLeft() ?? $"{Math.Round(seen)}%")
            : picked is not null ? $"Play {Short(picked)}" : "Play";
        var play = Ui.Action(label, "play", () =>
        {
            if (best is not null) Start(best, false);
            else if (own is not null) own();
            else if (!none) shell.Toast("Still finding sources…");
            else if (picked is null) shell.Toast(NoneFound(), true);
            else
            {
                // An episode is looked for once more, as on the phone: it may have come out since.
                wanted = wantedAddon = null;
                FindReleases();
                again = true;
                Render();
            }
        }, primary: !none);
        play.IsHitTestVisible = !wait;
        play.Opacity = live ? 1 : 0.6;
        // The Watched tick at Play's right: the film, or every episode of the series that is out.
        var allOut = title.Kind == "tv" ? Marks.OutIn(title, null) : new() { null };
        if (allOut.Count == 0) head.Children.Add(play);
        else
        {
            var titleDone = title.Kind == "tv" ? AllSeen(allOut, progress) : seen >= EpisodeLinks.Watched || Trackers.Everywhere.Films.Contains(title.Imdb);
            var titleTick = Ui.Round("check-circle", () => { if (title.Kind == "tv") AskWatched(titleDone ? $"Unmark all of {title.Name}?" : $"Mark all of {title.Name} watched?", allOut, titleDone); else ToggleWatched(allOut, titleDone); }, titleDone ? "Good" : "Text", "SurfaceAlt", 44, 22,
                titleDone ? (title.Kind == "tv" ? "Unmark the series" : "Unmark") : title.Kind == "tv" ? "Mark the whole series watched" : "Mark watched");
            titleTick.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(titleTick, Dock.Right);
            head.Children.Add(new DockPanel { LastChildFill = true, Children = { titleTick, play } });
        }
        if (bare) head.Children.Add(NoSourcesCard());
        if (canResume)
        {
            var over = Ui.Action("Start over", "rotate-ccw", () => { if (best is not null) Start(best, true); });
            over.Margin = new Thickness(0, 8, 0, 0);
            over.IsEnabled = best is not null && !wait;
            head.Children.Add(over);
        }

        // A film's own progress; a series shows each episode's.
        if (picked is null && seen >= 1 && resume is { } res)
        {
            var line = Ui.Text($"{Format.Clock(res.Position)} of {Format.Clock(res.Duration)}" + (seen >= EpisodeLinks.Watched ? " · finished" : $" · {Format.Left(res.Duration - res.Position)}"), "Meta", "Faint", 12);
            line.Margin = new Thickness(0, 4, 0, 0);
            head.Children.Add(new StackPanel { Margin = new Thickness(0, 10, 0, 0), Children = { Ui.Bar(seen, 3), line } });
        }

        if ((plotHere ?? title.Plot) is { } story)
        {
            var plot = Words.AsWritten(Ui.Text(story, "Body", "Text"));
            plot.Opacity = 0.85;
            if (!plotOpen)
            {
                plot.MaxHeight = 88;
                plot.TextTrimming = TextTrimming.WordEllipsis;
            }
            var plotButton = Ui.Button(plot, () => { plotOpen = !plotOpen; Render(); });
            plotButton.Margin = new Thickness(0, 14, 0, 0);
            head.Children.Add(plotButton);
        }

        if (title.Directors.Count > 0)
        {
            var crew = new TextBlock { FontSize = 13, FontWeight = FontWeights.Medium, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
            crew.Inlines.Add(new System.Windows.Documents.Run((title.Kind == "tv" ? "Creators" : "Director") + ": ") { Foreground = (Brush)FindResource("Faint") });
            var first = true;
            foreach (var name in title.Directors.Take(2))
            {
                if (!first) crew.Inlines.Add(new System.Windows.Documents.Run(", ") { Foreground = (Brush)FindResource("Faint") });
                first = false;
                // A link once TMDB has told us who they are; a kids profile has no actor pages.
                if (!KidsMode.On && tmdb?.Directors.FirstOrDefault(d => Tmdb.SameName(d.Name, name)) is { } person)
                {
                    var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(name)) { Foreground = (Brush)FindResource("Text"), Cursor = System.Windows.Input.Cursors.Hand };
                    link.Click += (_, _) => shell.OpenPerson(person.Id, person.Name);
                    crew.Inlines.Add(link);
                }
                else crew.Inlines.Add(new System.Windows.Documents.Run(name) { Foreground = (Brush)FindResource("Muted") });
            }
            head.Children.Add(crew);
        }

        // However many actions there are, they share the width evenly.
        var later = Saved.InMyList(shell.SavedList, title.Imdb);
        var liked = Saved.OnList(shell.SavedList, title.Imdb, "favorite");
        var actions = new UniformGrid { Rows = 1, Margin = new Thickness(0, 14, 0, 0) };
        actions.Children.Add(Ui.IconAction(later ? "check" : "plus", later ? "In My List" : "My List", () => { shell.ToggleSaved(title, "later"); Render(); }, later, "Good", double.NaN));
        actions.Children.Add(Ui.IconAction("heart", liked ? "Liked" : "Like", () => { shell.ToggleSaved(title, "favorite"); Render(); }, liked, "Accent", double.NaN));
        if (title.Kind != "tv")
            actions.Children.Add(Ui.IconAction("download", "Download", () =>
            {
                if (!(fresh && sources is not null)) shell.Toast("Still finding sources…");
                else if (bestTorrent is null) shell.Toast(sources.Count > 0 ? "Links stream only — there is no torrent here to download." : NoneFound());
                else
                {
                    // The releases to choose from, each with its own download button, not whichever came first.
                    shell.Toast("Pick a release to download");
                    ScrollToSources();
                }
            }, width: double.NaN));
        // In the browser: YouTube's own player is the one way a trailer may be shown, and there is none in here.
        if ((title.Trailer ?? tmdb?.Trailer) is { } trailer)
            actions.Children.Add(Ui.IconAction("film", "Trailer", () => Ui.Open("https://www.youtube.com/watch?v=" + Uri.EscapeDataString(trailer)), width: double.NaN));
        actions.Children.Add(LanguageAction());
        head.Children.Add(actions);

        if (tmdb?.Cast.Count > 0) head.Children.Add(PeopleRow(tmdb.Cast));
        else if (title.Cast.Count > 0) head.Children.Add(CastRow());
        if (title.Awards is not null) head.Children.Add(AwardsCard(title.Awards));
        if (tmdb?.Studios.Count > 0 && !KidsMode.On) head.Children.Add(StudioRow(tmdb.Studios));
        content.Children.Add(head);

        if (inOrder is { } order) content.Children.Add(FranchiseRail(order));
        if (title.Kind == "tv") RenderEpisodes(progress);
        RenderReviews();
        if (tmdb?.Similar.Count > 0 && !KidsMode.On)
            content.Children.Add(new StackPanel { Width = ListWidth, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 26, 0, 0), Children = { Heading("More like this"), OrderUi.Strip(tmdb.Similar.Select(OrderUi.Card)) } });
        RenderSources(fresh, shown, wait);

        Dispatcher.BeginInvoke(() => scroll.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// "40m left" where the film — or the picked episode — was left: the release played last here
    /// (core resumeLabel), else Stremio's spot; null when the time isn't known.
    /// </summary>
    string? TimeLeft()
    {
        (int, int)? ep = picked is null ? null : (picked.Season, picked.Number);
        var local = History.LatestPerTitle(shell.HistoryList.Where(h => h.Imdb == title.Imdb)).FirstOrDefault();
        if (local?.LastFileIndex is int i && local.Ratio is > 0.02 and < 0.95 && local.DurationOf(i) is double of && local.PositionOf(i) is double at
            && (ep is null || Search.ParseEpisode(local.Files?.FirstOrDefault(f => f.Index == i)?.Name) == ep))
            return Format.Left(of - at);
        return Trackers.Synced.Paused.FirstOrDefault(p => p.Imdb == title.Imdb && p.Ep == ep) is { Seconds: double s, Progress: > 0 } paused
            ? Format.Left(s / (paused.Progress / 100) - s)
            : null;
    }

    /// <summary>The Watched tick: on, watched here and on every account; off, taken off this PC's plays and every account.</summary>
    void ToggleWatched((int Season, int Episode)? ep, bool watched) => ToggleWatched(new[] { ep }, watched);

    /// <summary>A season or the whole series: asked first, then said when done.</summary>
    void AskWatched(string question, List<(int Season, int Episode)?> eps, bool watched) =>
        shell.Confirm(question, "Stremio, Nuvio, AniList, Simkl and MDBList too.", watched ? $"Unmark {eps.Count} episodes" : $"Mark {eps.Count} episodes watched", () =>
        {
            ToggleWatched(eps, watched);
            shell.Toast(watched ? $"{eps.Count} episodes unmarked" : $"{eps.Count} episodes marked watched");
        }, "check-circle", destructive: watched);

    /// <summary>Several at once: a season, or the whole series.</summary>
    void ToggleWatched(IReadOnlyCollection<(int Season, int Episode)?> eps, bool watched)
    {
        if (eps.Count == 0) return;
        if (watched) shell.ForgetPlays(title.Imdb, eps.Select(e => ((int, int)?)e).ToList());
        Marks.SetAll(title, eps, !watched);
        if (title.Kind == "tv")
        {
            // Only a tick, no play: the page stays on what was picked here.
            leftAt = LeftAt()?.Id ?? "";
            // The one Play was on is done with: on to the next still to watch.
            if (!watched && !chosen && picked is { } on && eps.Contains((on.Season, on.Number)))
            {
                var progress = shell.EpisodeProgress(title.Episodes, title.Imdb);
                if (title.Episodes.SkipWhile(e => e.Id != on.Id).FirstOrDefault(e => e.Season > 0 && progress.GetValueOrDefault(e.Id) < EpisodeLinks.Watched) is { } next) GoTo(next);
            }
        }
        Render();
    }

    /// <summary>All of <paramref name="eps"/> watched: from <paramref name="progress"/>, by episode id.</summary>
    bool AllSeen(List<(int Season, int Episode)?> eps, Dictionary<string, double> progress) =>
        eps.Count > 0 && eps.All(e => title.Episodes.FirstOrDefault(x => x.Season == e!.Value.Season && x.Number == e.Value.Episode) is { } x && progress.GetValueOrDefault(x.Id) >= EpisodeLinks.Watched);

    /// <summary>The releases' language, from a menu; picking one looks again.</summary>
    Button LanguageAction()
    {
        var menu = new ContextMenu();
        foreach (var l in new Lang?[] { null }.Concat(Lang.All))
        {
            var item = new MenuItem { Header = l?.Name ?? "Any language", IsChecked = l == lang };
            item.Click += (_, _) =>
            {
                lang = l;
                FindReleases();
                Render();
            };
            menu.Items.Add(item);
        }
        Button button = null!;
        button = Ui.IconAction("languages", lang?.Name ?? "Language", () => { menu.PlacementTarget = button; menu.IsOpen = true; }, lang is not null, "Accent", double.NaN);
        button.ContextMenu = menu;
        return button;
    }

    /// <summary>core WatchedBadge: a film seen through, with the day if it was here; an account only says that it was.</summary>
    static FrameworkElement WatchedBadge(long? at)
    {
        var disc = Ui.Brushed(new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Child = Ui.Glyph("check", 13, "Bg") }, "Good");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { disc } };
        var word = Ui.Text("Watched", "Meta", "Good", 13, FontWeights.SemiBold);
        word.Margin = new Thickness(7, 0, 0, 0);
        word.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(word);
        if (at is { } ms)
        {
            var day = Ui.Text($"  ·  {DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime:d MMM yyyy}", "Meta", "Muted", 13);
            day.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(day);
        }
        var badge = Ui.Brushed(new Border { CornerRadius = new CornerRadius(15), Padding = new Thickness(5, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 16), Child = row }, "GoodSoft");
        return badge;
    }

    /// <summary>The film's age rating, as a small outlined mark.</summary>
    static FrameworkElement CertificateBadge(string certificate)
    {
        var badge = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 10, 16), VerticalAlignment = VerticalAlignment.Center, Child = Ui.Text(certificate, "Meta", "Muted", 12, FontWeights.SemiBold) };
        badge.SetResourceReference(Border.BorderBrushProperty, "Muted");
        return badge;
    }

    /// <summary>On a film's page: the franchise it belongs to, every film of it in order, opened at this one.</summary>
    FrameworkElement FranchiseRail(WatchOrder order)
    {
        var seen = WatchOrders.Seen(shell.HistoryList);
        var at = order.Films.IndexOf(title.Imdb);
        var done = order.Films.Count(seen.Contains);
        var name = Ui.Text(order.Name, "TitleText", "Text", 18, FontWeights.Bold);
        var line = Ui.Text(string.Join("  ·  ", new[] { $"Film {at + 1} of {order.Films.Count}", done > 0 ? $"{done} watched" : null }.Where(s => s is not null)), "Meta", "Faint", 12);
        // Beside the name, not docked at the column's far edge: a three-film strip ended a long way short of it.
        var link = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 2, 0, 0), Children = { Ui.Text("Watch order", "Meta"), Ui.Glyph("chevron-right", 16, "Muted") } };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, link } };
        var head = Ui.Button(new StackPanel { Children = { top, line } }, () => shell.OpenOrder(order));
        head.HorizontalAlignment = HorizontalAlignment.Left;
        head.Margin = new Thickness(0, 0, 0, 10);
        var strip = OrderUi.Strip(order.Films.Select((id, i) => (UIElement)OrderUi.Poster(i + 1, id, id == title.Imdb, seen.Contains(id), () =>
        {
            if (id != title.Imdb) shell.OpenTitle(new Title { Imdb = id });
        })));
        strip.Loaded += (_, _) => strip.ScrollToHorizontalOffset(Math.Max(0, at - 1) * 110);
        return new StackPanel { Width = ListWidth, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 26, 0, 0), Children = { head, strip } };
    }

    /// <summary>The cast from TMDB: real photos, who each one plays, and a click through to what else they're in.</summary>
    FrameworkElement PeopleRow(List<CastMember> people)
    {
        var faces = people.Select(person =>
        {
            var face = Ui.Brushed(new Border
            {
                Width = 64,
                Height = 64,
                CornerRadius = new CornerRadius(32),
                Child = Ui.Text(string.Concat(person.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpper(w[0]))), "Label", "Muted", 15, FontWeights.Bold),
            }, "SurfaceAlt");
            ((FrameworkElement)face.Child).HorizontalAlignment = HorizontalAlignment.Center;
            ((FrameworkElement)face.Child).VerticalAlignment = VerticalAlignment.Center;
            var photo = new System.Windows.Shapes.Ellipse { Width = 64, Height = 64 };
            if (ImageUrl.Load(person.Photo, 128) is { } image) photo.Fill = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
            var name = Ui.Text(person.Name, "Meta", "Text", 12, FontWeights.SemiBold);
            name.TextWrapping = TextWrapping.Wrap;
            name.TextAlignment = TextAlignment.Center;
            name.MaxHeight = 34;
            name.Margin = new Thickness(0, 6, 0, 0);
            var column = new StackPanel { Width = 84, Children = { new Grid { Width = 64, Children = { face, photo } }, name } };
            if (person.Role is not null)
            {
                var role = Ui.Text(person.Role, "Meta", "Faint", 11);
                role.TextWrapping = TextWrapping.Wrap;
                role.TextAlignment = TextAlignment.Center;
                role.MaxHeight = 30;
                column.Children.Add(role);
            }
            var button = Ui.Button(column, () => { if (!KidsMode.On) shell.OpenPerson(person.Id, person.Name); }, "Lift");
            button.Margin = new Thickness(0, 0, 10, 0);
            button.VerticalAlignment = VerticalAlignment.Top;
            return (UIElement)button;
        });
        return new StackPanel { Margin = new Thickness(0, 18, 0, 0), Children = { Heading("Cast", 16), OrderUi.Strip(faces) } };
    }

    /// <summary>The cast as faces: a round photo over each name. Initials until the photos arrive.</summary>
    FrameworkElement CastRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var photos = new Dictionary<string, System.Windows.Shapes.Ellipse>();
        foreach (var who in title.Cast.Take(12))
        {
            var face = Ui.Brushed(new Border
            {
                Width = 64,
                Height = 64,
                CornerRadius = new CornerRadius(32),
                Child = Ui.Text((string)new Initials().Convert(who, typeof(string), null!, null!), "Label", "Muted", 15, FontWeights.Bold),
            }, "SurfaceAlt");
            ((FrameworkElement)face.Child).HorizontalAlignment = HorizontalAlignment.Center;
            ((FrameworkElement)face.Child).VerticalAlignment = VerticalAlignment.Center;
            var photo = new System.Windows.Shapes.Ellipse { Width = 64, Height = 64 };
            photos[who] = photo;
            var name = Ui.Text(who, "Meta", "Text", 12);
            name.TextWrapping = TextWrapping.Wrap;
            name.TextAlignment = TextAlignment.Center;
            name.MaxHeight = 34;
            name.Margin = new Thickness(0, 6, 0, 0);
            row.Children.Add(new StackPanel { Width = 72, Margin = new Thickness(0, 0, 14, 0), Children = { new Grid { Width = 64, Children = { face, photo } }, name } });
        }
        Meta.CastPhotos(title.Imdb, title.Cast.Take(12).ToList()).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            foreach (var (who, url) in t.Result)
                if (photos.TryGetValue(who, out var photo) && ImageUrl.Load(url, 128) is { } image)
                    photo.Fill = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
        }), TaskScheduler.Default);

        var rail = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = row };
        Ui.PassWheel(rail);
        Ui.DragScroll(rail);
        return new StackPanel { Margin = new Thickness(0, 18, 0, 0), Children = { Heading("Cast", 16), rail } };
    }

    /// <summary>Awards as a card: a trophy, the headline prize, and the tally as two pills (core awardsOf).</summary>
    static FrameworkElement AwardsCard(string text)
    {
        var wins = System.Text.RegularExpressions.Regex.Match(text, @"(\d+) wins?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var noms = System.Text.RegularExpressions.Regex.Match(text, @"(\d+) nominations?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var headline = text.Split('.').Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d+ (wins?|nominations?)", System.Text.RegularExpressions.RegexOptions.IgnoreCase));

        var gold = Theme.IsLight ? "Warn" : "Imdb"; // yellow on a light page can't be read
        var trophy = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(21),
            Background = new SolidColorBrush(Color.FromArgb(0x29, 0xf5, 0xc5, 0x18)),
            Child = Ui.Glyph("award", 22, gold),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var words = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var top = Ui.Text(headline ?? (wins.Success || noms.Success ? "Awards" : text), "Label", "Text", 15, FontWeights.SemiBold);
        top.TextWrapping = TextWrapping.Wrap;
        words.Children.Add(top);
        if (wins.Success || noms.Success)
        {
            var pills = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            FrameworkElement Pill(string label, Color tint, string brush)
            {
                var b = Ui.Pill(new Border { Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0), Background = new SolidColorBrush(Color.FromArgb(0x24, tint.R, tint.G, tint.B)), Child = Ui.Text(label, "Meta", brush, 12, FontWeights.SemiBold) });
                return b;
            }
            if (wins.Success) pills.Children.Add(Pill($"{wins.Groups[1].Value} {(wins.Groups[1].Value == "1" ? "win" : "wins")}", Color.FromRgb(0xf5, 0xc5, 0x18), gold));
            if (noms.Success) pills.Children.Add(Pill($"{noms.Groups[1].Value} {(noms.Groups[1].Value == "1" ? "nomination" : "nominations")}", Color.FromRgb(0xb3, 0xb3, 0xb3), "Muted"));
            words.Children.Add(pills);
        }
        var dock = new DockPanel();
        DockPanel.SetDock(trophy, Dock.Left);
        dock.Children.Add(trophy);
        dock.Children.Add(words);
        // See-through, so the artwork colour shows under it as under the buttons.
        var card = Ui.Card(dock, "Tint", 10, new Thickness(14));
        card.Margin = new Thickness(0, 18, 0, 0);
        return card;
    }

    /// <summary>Which hundred of a long anime is listed; null follows the picked episode.</summary>
    int? hundred;
    string numberQuery = "";

    /// <summary>
    /// Long-running anime, as the phone lists it: every episode by its number through the show,
    /// a hundred at a time, with a box to jump to a number — TVmaze's stills, Cinemeta's are 404s.
    /// </summary>
    void RenderNumbered(Dictionary<string, double> progress)
    {
        var numbered = Meta.AbsoluteNumbers(title.Episodes);
        var blocks = numbered.Chunk(100).ToList();
        var at = hundred ?? Math.Max(0, numbered.FindIndex(n => n.Episode.Id == picked?.Id) / 100);
        var block = new StackPanel { Margin = new Thickness(0, 26, 0, 0), Width = ListWidth, HorizontalAlignment = HorizontalAlignment.Left };
        block.Children.Add(Heading("Episodes"));

        var chips = new WrapPanel();
        for (var b = 0; b < blocks.Count; b++)
        {
            var captured = b;
            var chip = Ui.Chip($"{blocks[b][0].Number}–{blocks[b][^1].Number}", b == at && numberQuery.Length == 0, () => { hundred = captured; numberQuery = ""; Render(); });
            chip.Margin = new Thickness(0, 0, 8, 8);
            chips.Children.Add(chip);
        }
        block.Children.Add(chips);

        // Rows are refilled in place as a number is typed, so the box keeps its focus.
        var rows = new StackPanel();
        void Fill()
        {
            rows.Children.Clear();
            var shown = numberQuery.Length == 0 ? blocks.ElementAtOrDefault(at) ?? Array.Empty<(Episode, int)>()
                : numbered.Where(n => n.Number.ToString().StartsWith(numberQuery)).Take(100).ToArray();
            foreach (var (ep, n) in shown) rows.Children.Add(EpisodeRow(ep, progress.GetValueOrDefault(ep.Id), n));
            if (shown.Length == 0) rows.Children.Add(Ui.Text($"No episode {numberQuery}", "Meta", "Faint", 13));
        }
        var (box, input, _) = Ui.SearchField("Episode number", 44);
        box.Margin = new Thickness(0, 2, 0, 10);
        input.Text = numberQuery;
        input.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsDigit) || input.Text.Length >= 4;
        input.TextChanged += (_, _) => { numberQuery = new string(input.Text.Where(char.IsDigit).ToArray()); Fill(); };
        block.Children.Add(box);
        Fill();
        block.Children.Add(rows);
        content.Children.Add(block);
    }

    void RenderEpisodes(Dictionary<string, double> progress)
    {
        if (title.NumberedThrough)
        {
            RenderNumbered(progress);
            return;
        }
        var episodes = title.Episodes;
        var seasons = episodes.Count > 0 ? episodes.Select(e => e.Season).Distinct().OrderBy(s => s == 0).ToList() : season is not null ? new List<int> { season.Value } : new();
        if (seasons.Count == 0) return;
        var inSeason = episodes.Where(e => e.Season == season).ToList();
        var showsWhole = wholeSeason || (picked is not null && inSeason.FindIndex(e => e.Id == picked.Id) >= EpisodePage);
        var listed = showsWhole ? inSeason : inSeason.Take(EpisodePage).ToList();

        var block = new StackPanel { Margin = new Thickness(0, 26, 0, 0), Width = ListWidth, HorizontalAlignment = HorizontalAlignment.Left };
        block.Children.Add(Heading("Episodes"));

        if (seasons.Count > 1)
        {
            var chips = new WrapPanel();
            foreach (var s in seasons)
            {
                var captured = s;
                var chip = Ui.Chip(s == 0 ? "Specials" : $"Season {s}", s == season, () => ChooseSeason(captured));
                chip.Margin = new Thickness(0, 0, 8, 8);
                chips.Children.Add(chip);
            }
            block.Children.Add(chips);
        }

        if (season is not null)
        {
            var name = season == 0 ? "specials" : $"season {season}";
            var open = packSeason == season;
            var words = Ui.Text(saving ? "Starting download…" : $"Download {name}", "Meta", open ? "Text" : "Muted", 13, FontWeights.SemiBold);
            words.Margin = new Thickness(8, 0, 6, 0);
            var link = Ui.Button(new StackPanel { Orientation = Orientation.Horizontal, Children = { saving ? Ui.Spinner(16, "Muted") : Ui.Glyph("download", 16, "Muted"), words, Ui.Glyph(open ? "chevron-up" : "chevron-down", 14, "Faint") } }, SaveSeason, "Row");
            link.HorizontalAlignment = HorizontalAlignment.Left;
            link.Padding = new Thickness(4, 6, 6, 6);
            link.Margin = new Thickness(-4, 0, 0, 4);
            link.Tag = 6;
            link.IsEnabled = !shell.IsOpening && !saving;
            // The season's episodes that are out, as one: ticked, watched everywhere; unticked, off everywhere.
            var seasonOut = season > 0 ? Marks.OutIn(title, season) : new();
            if (seasonOut.Count == 0) block.Children.Add(link);
            else
            {
                var seasonDone = AllSeen(seasonOut, progress);
                var said = Ui.Text(seasonDone ? $"Season {season} watched" : $"Mark season {season} watched", "Meta", seasonDone ? "Good" : "Muted", 13, FontWeights.SemiBold);
                said.Margin = new Thickness(8, 0, 6, 0);
                var mark = Ui.Button(new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Glyph("check-circle", 16, seasonDone ? "Good" : "Muted"), said } },
                    () => AskWatched(seasonDone ? $"Unmark season {season}?" : $"Mark season {season} watched?", seasonOut, seasonDone), "Row");
                mark.Padding = new Thickness(4, 6, 6, 6);
                mark.Margin = new Thickness(12, 0, 0, 4);
                mark.Tag = 6;
                block.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { link, mark } });
            }
            if (open) block.Children.Add(PackList(season.Value));
        }

        foreach (var ep in listed) block.Children.Add(EpisodeRow(ep, progress.GetValueOrDefault(ep.Id)));

        if (inSeason.Count > listed.Count || (wholeSeason && inSeason.Count > EpisodePage))
        {
            var less = wholeSeason && inSeason.Count > EpisodePage && inSeason.Count == listed.Count;
            var more = Ui.Action(less ? "Show fewer episodes" : $"Show all {inSeason.Count} episodes", less ? "chevron-up" : "chevron-down", () => { wholeSeason = !less; Render(); });
            more.Margin = new Thickness(0, 8, 0, 0);
            block.Children.Add(more);
        }
        content.Children.Add(block);
    }

    /// <summary>Netflix's episode row (mobile Detail.kt): the still, number and name beside it, the synopsis under both.</summary>
    FrameworkElement EpisodeRow(Episode ep, double seen, int? number = null)
    {
        var done = seen >= EpisodeLinks.Watched;
        var on = picked?.Id == ep.Id;
        var busy = on && sourceKey != PickKey;
        // One not begun yet keeps its picture, name and story to itself.
        var hidden = IsHidden(ep, seen);
        LoadWords(ep.Season);
        var words = episodeWords.GetValueOrDefault(ep.Season)?.GetValueOrDefault(ep.Number);

        var still = new Grid { Width = 132, Height = 74, ClipToBounds = true };
        LoadStills(title.Imdb, ep.Season);
        var backup = StillOf(ep) ?? (title.Wide is { } wide ? ImageUrl.SmallArt(wide) : null);
        still.Children.Add(hidden ? SpoilerArt(ep.Thumbnail ?? backup, ep.Name, backup) : Ui.Art(ep.Thumbnail ?? backup, ep.Name, 132, 74, 6, 264, backup));
        still.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.FromArgb((byte)(busy ? 0x80 : 0x33), 0, 0, 0)) });
        if (busy) still.Children.Add(Ui.Spinner(24, "Accent"));
        else
        {
            var mark = Ui.Glyph("play", 16, "Text");
            mark.Foreground = Brushes.White;
            still.Children.Add(new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = new SolidColorBrush(Color.FromArgb(0x8c, 0, 0, 0)), Child = mark });
        }
        if (seen > 0 && !done)
        {
            var bar = Ui.Bar(seen, 3);
            bar.VerticalAlignment = VerticalAlignment.Bottom;
            bar.Background = new SolidColorBrush(Color.FromArgb(0x40, 0xff, 0xff, 0xff));
            still.Children.Add(bar);
        }
        else if (on && !busy) still.Children.Add(Ui.Brushed(new Border { Height = 3, VerticalAlignment = VerticalAlignment.Bottom }, "Accent"));
        if (done)
            still.Children.Add(Ui.Brushed(new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4), Child = Ui.Glyph("check", 11, "OnAccent") }, "Accent"));

        var name = Ui.Text(hidden ? $"Episode {number ?? ep.Number}" : $"{number ?? ep.Number}. {words?.Name ?? ep.Name}", "Label", "Text", 15, FontWeights.SemiBold);
        if (!hidden) Words.AsWritten(name);
        name.TextWrapping = TextWrapping.Wrap;
        name.MaxHeight = 40;
        var when = Ui.Text(done ? "Watched" : seen > 0 ? $"{Math.Round(seen)}% watched" : ep.Released is { Length: >= 10 } rel ? rel[..10] : "", "Meta", "Faint", 12);
        when.Margin = new Thickness(0, 2, 0, 0);
        var text = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Children = { name, when } };

        var captured = ep;
        var download = Ui.Round("download", () => DownloadEpisode(captured), "Muted", "Transparent", 40, 22, $"Download {Short(ep)}");
        download.Background = Brushes.Transparent;
        download.VerticalAlignment = VerticalAlignment.Center;
        var tick = Ui.Round("check-circle", () => ToggleWatched((captured.Season, captured.Number), done), done ? "Accent" : "Muted", "Transparent", 40, 22,
            done ? $"Unmark {Short(ep)}" : $"Mark {Short(ep)} watched");
        tick.Background = Brushes.Transparent;
        tick.VerticalAlignment = VerticalAlignment.Center;

        var top = new DockPanel();
        DockPanel.SetDock(still, Dock.Left);
        DockPanel.SetDock(download, Dock.Right);
        DockPanel.SetDock(tick, Dock.Right);
        top.Children.Add(still);
        top.Children.Add(download);
        top.Children.Add(tick);
        top.Children.Add(text);
        var body = new StackPanel { Children = { top } };
        if (hidden)
        {
            var show = Ui.Button(Ui.Text("Hidden until you watch it. Tap to show.", "Meta", "Faint", 12), () => { peeked.Add(captured.Id); Render(); });
            show.HorizontalAlignment = HorizontalAlignment.Left;
            show.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(show);
        }
        else if ((words?.Plot ?? ep.Overview) is { } story)
        {
            var overview = Words.AsWritten(Ui.Text(story, "Meta", "Faint", 12));
            overview.TextWrapping = TextWrapping.Wrap;
            overview.MaxHeight = 36;
            overview.TextTrimming = TextTrimming.WordEllipsis;
            overview.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(overview);
        }

        // Picking an episode makes it what Play plays, and lists its releases below.
        var row = Ui.Button(body, () =>
        {
            (picked, chosen) = (captured, true);
            FindReleases(debounce: true);
            Render();
            ScrollToSources();
        }, "Row");
        row.Padding = new Thickness(8, 10, 8, 10);
        row.Margin = new Thickness(-8, 0, -8, 0);
        row.Tag = 8;
        if (on) row.SetResourceReference(BackgroundProperty, "TintLo");
        return row;
    }

    /// <summary>Move down to the torrents — after Render's own scroll restore, once laid out.</summary>
    void ScrollToSources() => Dispatcher.BeginInvoke(() =>
    {
        if (sourcesAnchor is null) return;
        var y = sourcesAnchor.TransformToAncestor(content).Transform(new Point(0, 0)).Y;
        scroll.ScrollToVerticalOffset(Math.Max(0, y - 20));
    }, DispatcherPriority.Loaded);

    void RenderSources(bool fresh, List<Hit>? shown, bool wait)
    {
        sourcesAnchor = null;
        if (bare) return; // the card under Play says it
        var block = new StackPanel { Margin = new Thickness(0, 26, 0, 0), Width = ListWidth, HorizontalAlignment = HorizontalAlignment.Left };
        sourcesAnchor = block;
        block.Children.Add(Heading(picked is null ? "Sources" : $"Sources  ·  {Short(picked)}"));

        var qualities = Qualities.Where(q => sources?.Any(h => h.Quality == q) == true).ToList();
        if (fresh && qualities.Count > 1)
        {
            var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            foreach (var q in qualities.Prepend(null))
            {
                var captured = q;
                var chip = Ui.Chip(q ?? "All", wanted == q, () => { wanted = captured; Render(); });
                chip.Margin = new Thickness(0, 0, 8, 8);
                chips.Children.Add(chip);
            }
            block.Children.Add(chips);
        }
        // Which addon a source came from, to list one addon's alone.
        var addons = sources?.Select(h => h.Addon).Where(a => a.Length > 0).Distinct().ToList() ?? new List<string>();
        if (fresh && addons.Count > 1)
        {
            var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            foreach (var a in addons.Prepend(null))
            {
                var captured = a;
                var chip = Ui.Chip(a ?? "All addons", wantedAddon == a, () => { wantedAddon = captured; Render(); });
                chip.Margin = new Thickness(0, 0, 8, 8);
                chips.Children.Add(chip);
            }
            block.Children.Add(chips);
        }
        if (fresh && shown?.Count > 1)
        {
            var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            foreach (var by in Hit.Orders)
            {
                var chip = Ui.Chip(by, order == by, () => { order = by; Render(); });
                chip.Margin = new Thickness(0, 0, 8, 8);
                chips.Children.Add(chip);
            }
            block.Children.Add(chips);
        }

        FrameworkElement Note(string text, string brush = "Faint")
        {
            var t = Ui.Text(text, "Body", brush);
            t.Margin = new Thickness(0, 0, 0, 8);
            return t;
        }
        FrameworkElement Busy(string text)
        {
            var words = Ui.Text(text, "Body");
            words.Margin = new Thickness(12, 0, 0, 0);
            return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 12), Children = { Ui.Spinner(24), words } };
        }
        if (wait) block.Children.Add(Busy(saving ? "Starting download…" : "Opening…"));
        if (sources is null || !fresh || looking && sources.Count == 0) block.Children.Add(Busy("Asking your addons…"));
        else if (error is not null) block.Children.Add(Note(error, "Danger"));
        else if (sources.Count == 0) block.Children.Add(Note(
            !Addons.HasStreams ? Addons.NoneYet
            : SourceRules.HidAll ? SourceRules.NoneFor(title.Name)
            : lang is not null ? $"Nothing found in {lang.Name}. Change the language and try again."
            : "Nothing found. Try another episode, or add another addon under Settings → Addons."));

        if (fresh && shown is not null)
        {
            // Which of these TorBox has cached: the rows say Instant once it answers.
            var listed = Hit.Ordered(shown, order).Take(MaxSources).ToList();
            _ = TorBox.Check(listed.Where(h => h.IsTorrent).Select(h => h.Id));
            foreach (var hit in listed) block.Children.Add(SourceRow(hit));
        }
        content.Children.Add(block);
    }

    /// <summary>One release (mobile Detail.kt Source): what it is, how big, and how well it will stream — in words.</summary>
    FrameworkElement SourceRow(Hit hit)
    {
        var tone = Ui.HealthTone(hit.Seeders);
        var dock = new DockPanel();
        if (hit.Quality is not null)
        {
            var tag = Ui.Brushed(new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Child = Ui.Text(hit.Quality, "Overline", "Text") }, "Tint");
            DockPanel.SetDock(tag, Dock.Left);
            dock.Children.Add(tag);
        }
        var captured = hit;
        // The download engine is a torrent client; a link is streamed only.
        if (hit.IsTorrent)
        {
            var download = Ui.Round("download", () => Save(captured.Uri), "Muted", "Transparent", 36, 20, "Download this release");
            download.Background = Brushes.Transparent;
            download.Margin = new Thickness(4, 0, 0, 0);
            DockPanel.SetDock(download, Dock.Right);
            dock.Children.Add(download);
        }
        var grade = hit.Direct ? Ui.Text("Direct", "Meta", "Good", 13, FontWeights.Bold)
            : hit.External ? Ui.Text("Browser", "Meta", "Muted", 13, FontWeights.Bold)
            : Ui.Text(tone.Label, "Meta", tone.Fg, 13, FontWeights.Bold);
        grade.VerticalAlignment = VerticalAlignment.Center;
        grade.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(grade, Dock.Right);
        dock.Children.Add(grade);

        var name = Ui.Text(hit.Name, "Label", "Text", 14);
        name.ToolTip = hit.Name;
        // A film's scope is "episode" only by default — it says nothing there.
        var scope = picked is null && hit.Scope == "episode" ? null : hit.Scope switch { "season" => "Season pack", "complete" => "Complete series", _ => "Episode" };
        var meta = Ui.Text(string.Join("  ·  ", new[]
        {
            scope,
            // An episode's release: its own file, as on the phone; the pack's whole size is for the Download season list.
            hit.Size > 0 ? Format.Bytes(picked is not null ? hit.Size : TorrentBytes(hit)) : null,
            hit.IsTorrent ? hit.SwarmText : null,
            hit.Addon.Length > 0 ? hit.Addon : null,
        }.Where(s => s is not null)), "Meta", "Faint", 12);
        meta.Margin = new Thickness(0, 2, 0, 0);
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, meta } };
        if (hit.IsTorrent && TorBox.IsCached(hit.Id)) lines.Children.Add(Ui.Text("Instant · TorBox", "Meta", "Good", 12, FontWeights.SemiBold));
        // Video the graphics card here can't decode (AV1 on an older card): in software it drops frames.
        if (Decoders.Choppy(hit.Release.Length > 0 ? hit.Release : hit.Name) is { } choppy)
            lines.Children.Add(Ui.Text($"Choppy here ({choppy}) — this PC's graphics can't decode it", "Meta", "Danger", 12, FontWeights.SemiBold));
        else if (hit.Needs(title.RuntimeMinutes * 60) is { } needs)
            lines.Children.Add(Ui.Text(needs.Text, "Meta", needs.Far ? "Danger" : "Warn", 12, FontWeights.SemiBold));
        dock.Children.Add(lines);

        // See-through, so the backdrop art shows behind the list.
        var row = Ui.Button(Ui.Card(dock, "TintLo", 8, new Thickness(14, 11, 8, 11)), () => Start(captured, false), "Row");
        row.Tag = 8;
        row.Margin = new Thickness(0, 0, 0, 8);
        return row;
    }

    /// <summary>What other people thought: TMDB's reviews, then the sites with more. Nobody checks what reviewers write: a kids profile gets the links alone.</summary>
    void RenderReviews()
    {
        var links = new WrapPanel();
        foreach (var (label, url) in Meta.ReviewLinks(title))
        {
            var words = Ui.Text(label, "Meta", "Text", 13);
            words.VerticalAlignment = VerticalAlignment.Center;
            var mark = Ui.Glyph("external-link", 13, "Muted");
            mark.Margin = new Thickness(8, 0, 0, 0);
            mark.VerticalAlignment = VerticalAlignment.Center;
            var link = Ui.Button(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { words, mark } }, () => Ui.Open(url), "Solid", url);
            link.Tag = 18; // half the height: round ends, not an oval
            link.Height = 36;
            link.Padding = new Thickness(16, 0, 14, 0);
            link.Margin = new Thickness(0, 0, 8, 8);
            link.SetResourceReference(BackgroundProperty, "TintLo");
            links.Children.Add(link);
        }
        var block = new StackPanel { Margin = new Thickness(0, 26, 0, 0), Width = ListWidth, HorizontalAlignment = HorizontalAlignment.Left, Children = { Heading("Reviews") } };
        if (tmdb?.Reviews.Count > 0 && !KidsMode.On) block.Children.Add(ReviewCards(tmdb.Reviews));
        block.Children.Add(links);
        content.Children.Add(block);
    }

    /// <summary>An addon's size is one file; a pack's torrent is that times its episodes.</summary>
    long TorrentBytes(Hit hit)
    {
        if (!hit.PerFileSize || hit.Scope == "episode" || hit.Size == 0) return hit.Size;
        var claims = Search.SeasonsIn(hit.PackName);
        var n = (claims.Count > 0
            ? title.Episodes.Where(e => claims.Contains(e.Season))
            : hit.Scope == "complete" ? title.Episodes : title.Episodes.Where(e => e.Season == season)).Count();
        return n > 1 ? hit.Size * n : hit.Size;
    }

    void ChooseSeason(int which)
    {
        season = which;
        wholeSeason = false;
        var progress = shell.EpisodeProgress(title.Episodes, title.Imdb);
        var list = title.Episodes.Where(e => e.Season == which).ToList();
        var next = list.FirstOrDefault(e => progress.GetValueOrDefault(e.Id) < EpisodeLinks.Watched) ?? list.FirstOrDefault();
        if (next is not null)
        {
            (picked, chosen) = (next, false);
            FindReleases(debounce: true);
        }
        Render();
    }

    /// <summary>An episode's Download: its releases to pick from, each with its own download button.</summary>
    void DownloadEpisode(Episode ep)
    {
        if (picked?.Id != ep.Id || sourceKey != PickKey)
        {
            (picked, chosen) = (ep, true);
            FindReleases();
        }
        Render();
        shell.Toast("Pick a release to download");
        ScrollToSources();
    }

    async void Start(Hit hit, bool startOver)
    {
        var episodeId = picked?.Id;
        // Another release than the one connected to: that one would only take connections from it.
        warming?.Cancel();
        if (warmUri is { } other && other != hit.Uri) _ = LetGo(other, 0);
        var local = await shell.StreamHit(hit, new OpenOptions
        {
            Auto = PickedTag ?? "best",
            KeepProgress = startOver,
            Imdb = title.Imdb,
            Kind = title.Kind,
            Poster = title.Poster,
            TitleName = title.Name,
        });
        if (episodeId is not null && local is not null) shell.LinkEpisode(episodeId, local);
    }

    void Save(string magnet)
    {
        saving = true;
        Render();
        shell.BeginDownload(new DownloadJob
        {
            Uri = magnet,
            Auto = PickedTag ?? "best",
            Imdb = title.Imdb,
            Kind = title.Kind,
            Poster = title.Poster,
            TitleName = title.Name,
            Title = title.Name,
        });
    }

    /// <summary>The season whose packs are listed under its Download link.</summary>
    int? packSeason;

    /// <summary>
    /// Download season: the season packs to choose from — quality, size and how well each is seeded —
    /// rather than the first one found. The addons list them with the picked episode's streams.
    /// Clicked again, it closes.
    /// </summary>
    void SaveSeason()
    {
        if (season is not int which) return;
        if (packSeason == which)
        {
            packSeason = null;
            Render();
            return;
        }
        packSeason = which;
        Render();
    }

    /// <summary>This season's packs among the picked episode's streams; null until they are in.</summary>
    List<Hit>? PacksOf(int which)
    {
        if (picked?.Season != which || sourceKey != PickKey || sources is null) return null;
        bool IsPack(Hit h)
        {
            if (!h.IsTorrent || h.Scope is not ("season" or "complete")) return false;
            var claims = Search.SeasonsIn(h.PackName);
            return claims.Count == 0 || claims.Contains(which);
        }
        return sources.Where(IsPack).OrderByDescending(h => h.Seeders).ToList();
    }

    /// <summary>The packs for <see cref="packSeason"/>, under its Download link.</summary>
    FrameworkElement PackList(int which)
    {
        var list = new StackPanel { Margin = new Thickness(0, 4, 0, 12) };
        var packs = PacksOf(which);
        if (packs is null)
        {
            var words = Ui.Text($"Finding season {which} packs…", "Body");
            words.Margin = new Thickness(12, 0, 0, 0);
            list.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { Ui.Spinner(22), words } });
            return list;
        }
        if (packs.Count == 0)
        {
            list.Children.Add(Ui.Text(lang is null
                ? $"No pack for season {which} — download its episodes one by one below."
                : $"No season {which} pack in {lang.Name} — change the language and try again, or download its episodes one by one below.", "Body", "Faint"));
            return list;
        }
        foreach (var hit in packs.Take(MaxSources))
        {
            var tone = Ui.HealthTone(hit.Seeders);
            var dock = new DockPanel();
            if (hit.Quality is not null)
            {
                var tag = Ui.Brushed(new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Child = Ui.Text(hit.Quality, "Overline", "Text") }, "Tint");
                DockPanel.SetDock(tag, Dock.Left);
                dock.Children.Add(tag);
            }
            var go = Ui.Glyph("download", 18, "Muted");
            go.Margin = new Thickness(12, 0, 6, 0);
            DockPanel.SetDock(go, Dock.Right);
            dock.Children.Add(go);
            var grade = Ui.Text(tone.Label, "Meta", tone.Fg, 13, FontWeights.Bold);
            grade.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(grade, Dock.Right);
            dock.Children.Add(grade);
            // Under the pack's own name, not the one episode file the addon pointed into it.
            var name = Ui.Text(hit.PackName, "Label", "Text", 14);
            name.ToolTip = hit.PackName;
            var meta = Ui.Text(string.Join("  ·  ", hit.Scope == "complete" ? "Complete series" : "Season pack", Format.Bytes(TorrentBytes(hit)), hit.SwarmText), "Meta", "Faint", 12);
            meta.Margin = new Thickness(0, 2, 0, 0);
            dock.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, meta } });
            var captured = hit;
            var row = Ui.Button(Ui.Card(dock, "Surface", 8, new Thickness(14, 11, 8, 11)), () => DownloadPack(captured, which), "Row", $"Download season {which} from this release");
            row.Tag = 8;
            row.Margin = new Thickness(0, 0, 0, 8);
            list.Children.Add(row);
        }
        return list;
    }

    void DownloadPack(Hit pack, int which)
    {
        packSeason = null;
        shell.BeginDownload(new DownloadJob
        {
            Uri = pack.Uri,
            Season = which,
            Imdb = title.Imdb,
            Kind = title.Kind,
            Poster = title.Poster,
            TitleName = title.Name,
            Title = title.Name,
        });
    }
}
