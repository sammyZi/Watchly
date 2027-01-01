using System.IO;
using System.Text.RegularExpressions;

namespace Watchly.Core;

public sealed record SavedSub(string Path, string Label);

/// <summary>One torrent in the library. See src/lib/history.ts.</summary>
public sealed record HistoryItem
{
    /// <summary>Magnet / url / local .torrent path — the identity.</summary>
    public string Uri { get; init; } = "";
    public string Title { get; init; } = "";
    /// <summary>Last opened, ms.</summary>
    public long At { get; init; }
    public string? TorrentName { get; init; }
    public List<TorrentFileInfo>? Files { get; init; }
    public int? LastFileIndex { get; init; }
    /// <summary>Resume point and duration per file index, both in seconds.</summary>
    public Dictionary<int, double>? Positions { get; init; }
    public Dictionary<int, double>? Durations { get; init; }
    /// <summary>
    /// Where the player was reading at each file's resume point, 0–1 of its bytes, as Android's byteAts. A film's
    /// bitrate varies: Black Clover left at 11:40 of 23:52 (49%) was reading 62% of the way into the file.
    /// </summary>
    public Dictionary<int, double>? ByteAts { get; init; }
    public Dictionary<int, List<SavedSub>>? Subtitles { get; init; }
    public string? Imdb { get; init; }
    public string? Kind { get; init; }
    public string? Poster { get; init; }
    public string? TitleName { get; init; }
    /// <summary>When each file's spot was last saved, ms: which of a title's releases was played last.</summary>
    public Dictionary<int, long>? Played { get; init; }
    /// <summary>For an addon's debrid link: the manifest link of the addon it came from — see <see cref="Addons.StillServes"/>.</summary>
    public string? Addon { get; init; }
    /// <summary>What a direct link's server wants with every request (a plugin's or an addon's), so it plays from Continue Watching too.</summary>
    public Dictionary<string, string>? Headers { get; init; }
    /// <summary>The release's quality and its addon's <see cref="Hit.Group"/>: what the next episode is chosen to be like.</summary>
    public string? Quality { get; init; }
    public string? Group { get; init; }

    public double? PositionOf(int index) => Positions is not null && Positions.TryGetValue(index, out var v) ? v : null;
    public double? ByteAtOf(int index) => ByteAts is not null && ByteAts.TryGetValue(index, out var v) ? v : null;
    /// <summary>When this file was last played; an entry from before this was kept says when it was opened.</summary>
    public long PlayedAt(int index) => Played is not null && Played.TryGetValue(index, out var t) ? t : At;

    /// <summary>When anything in it was last played.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public long LastPlayed => LastFileIndex is int i ? PlayedAt(i) : At;
    public double? DurationOf(int index) => Durations is not null && Durations.TryGetValue(index, out var v) ? v : null;

    /// <summary>How far into a file the stored resume point is, 0-1.</summary>
    public double ResumeRatio(int index)
    {
        var position = PositionOf(index);
        var duration = DurationOf(index);
        if (position is not > 0 || duration is not > 0) return 0;
        return Math.Clamp(position.Value / duration.Value, 0, 0.99);
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => TitleName ?? TorrentName ?? Title;

    /// <summary>
    /// What this entry is *of*: the title (IMDb id, else the name), so two releases of one film,
    /// or a show's episodes from several torrents, are one title. Same rule as the Kotlin apps.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string TitleKey => Imdb ?? TitleName?.Split(" · ")[0].ToLowerInvariant() ?? Uri;

    /// <summary>0-1 through the last file played.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double Ratio => LastFileIndex is int i && DurationOf(i) is > 0 and var d && PositionOf(i) is double p ? p / d : 0;
}

/// <summary>Watch history: every mutation is read-modify-write under one lock.</summary>
public static class History
{
    const string Key = "torrent-history";
    const int Max = 50;
    static readonly object Gate = new();

    public static event Action<List<HistoryItem>>? Changed;

    public static List<HistoryItem> Load() => Store.LoadOwn(Key, new List<HistoryItem>());

    static List<HistoryItem> Write(List<HistoryItem> items)
    {
        var capped = items.Take(Max).ToList();
        Store.SaveOwn(Key, capped);
        Changed?.Invoke(capped);
        return capped;
    }

    public static bool IsRemote(string? url) => url is not null && Regex.IsMatch(url, "^https?://", RegexOptions.IgnoreCase);

    public static string? RemoteArt(params string?[] urls) => urls.FirstOrDefault(IsRemote);

    public static string? PosterOf(HistoryItem item, IEnumerable<SavedTitle>? saved = null, IEnumerable<HistoryItem>? kin = null) =>
        RemoteArt(
            item.Poster,
            saved?.FirstOrDefault(s => s.Imdb == item.Imdb)?.Poster,
            kin?.FirstOrDefault(h => h.Uri != item.Uri && h.Imdb is not null && h.Imdb == item.Imdb)?.Poster);

    /// <summary>Insert or move-to-top, merging over whatever was already stored.</summary>
    public static List<HistoryItem> Put(HistoryItem item)
    {
        lock (Gate)
        {
            var rest = Load();
            var prev = rest.FirstOrDefault(x => x.Uri == item.Uri);
            var kin = rest.FirstOrDefault(x =>
                x.Uri != item.Uri && RemoteArt(x.Poster) is not null &&
                ((item.Imdb is not null && x.Imdb == item.Imdb) ||
                 (prev?.Imdb is not null && x.Imdb == prev.Imdb) ||
                 (item.TitleName is not null && x.TitleName == item.TitleName)));
            var merged = item with
            {
                TorrentName = item.TorrentName ?? prev?.TorrentName,
                Files = item.Files ?? prev?.Files,
                LastFileIndex = item.LastFileIndex ?? prev?.LastFileIndex,
                Positions = item.Positions ?? prev?.Positions,
                Durations = item.Durations ?? prev?.Durations,
                Played = item.Played ?? prev?.Played,
                ByteAts = item.ByteAts ?? prev?.ByteAts,
                Subtitles = item.Subtitles ?? prev?.Subtitles,
                Poster = RemoteArt(item.Poster, prev?.Poster, kin?.Poster),
                Imdb = item.Imdb ?? prev?.Imdb ?? kin?.Imdb,
                Kind = item.Kind ?? prev?.Kind ?? kin?.Kind,
                TitleName = item.TitleName ?? prev?.TitleName ?? kin?.TitleName,
                Addon = item.Addon ?? prev?.Addon,
                Headers = item.Headers is { Count: > 0 } ? item.Headers : prev?.Headers,
                Quality = item.Quality ?? prev?.Quality,
                Group = item.Group ?? prev?.Group,
            };
            return Write(rest.Where(x => x.Uri != item.Uri).Prepend(merged).ToList());
        }
    }

    public static List<HistoryItem> Patch(string uri, Func<HistoryItem, HistoryItem> change)
    {
        lock (Gate)
        {
            return Write(Load().Select(x => x.Uri == uri ? change(x) : x).ToList());
        }
    }

    /// <param name="byteAt">Where the player was reading, 0–1 of the file; null when unknown, which drops an older one.</param>
    public static List<HistoryItem> SetPosition(string uri, int index, double seconds, double? byteAt = null) =>
        Patch(uri, x => x with
        {
            LastFileIndex = index,
            Positions = new Dictionary<int, double>(x.Positions ?? new()) { [index] = seconds },
            ByteAts = WithByteAt(x.ByteAts, index, byteAt),
            Played = new Dictionary<int, long>(x.Played ?? new()) { [index] = Store.Now },
        });

    static Dictionary<int, double>? WithByteAt(Dictionary<int, double>? all, int index, double? byteAt)
    {
        var next = new Dictionary<int, double>(all ?? new());
        if (byteAt is double b) next[index] = b; else next.Remove(index);
        return next.Count > 0 ? next : null;
    }

    public static List<HistoryItem> SetDuration(string uri, int index, double seconds) =>
        Patch(uri, x => x with { Durations = new Dictionary<int, double>(x.Durations ?? new()) { [index] = seconds } });

    public static List<HistoryItem> SetFileSubs(string uri, int index, List<SavedSub> subs) =>
        Patch(uri, x => x with { Subtitles = new Dictionary<int, List<SavedSub>>(x.Subtitles ?? new()) { [index] = subs } });

    static void WipeSubs(IEnumerable<HistoryItem> items)
    {
        foreach (var path in items.SelectMany(i => i.Subtitles?.Values.SelectMany(s => s) ?? Enumerable.Empty<SavedSub>()).Select(s => s.Path))
        {
            try
            {
                // Only ever our own downloads — never a subtitle that came inside a torrent.
                if (path.StartsWith(Paths.Subtitles, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
            }
            catch { }
        }
    }

    public static List<HistoryItem> Drop(string uri)
    {
        lock (Gate)
        {
            var items = Load();
            WipeSubs(items.Where(x => x.Uri == uri));
            return Write(items.Where(x => x.Uri != uri).ToList());
        }
    }

    /// <summary>
    /// One entry per title, newest first: of a title's entries the one played last, so a second
    /// release opened and closed at once does not hide where the first was left, nor an older one the newest.
    /// </summary>
    public static List<HistoryItem> LatestPerTitle(IEnumerable<HistoryItem> items) =>
        items.OrderByDescending(x => x.LastPlayed).GroupBy(x => x.TitleKey)
            .Select(g => g.FirstOrDefault(x => x.LastFileIndex is int i && x.PositionOf(i) is > 0) ?? g.First())
            .OrderByDescending(x => x.At).ToList();

    /// <summary>
    /// Where the file <paramref name="item"/> calls <paramref name="index"/> is in <paramref name="files"/>, by its name: an
    /// entry out of another device's backup can number them another way (TorBox's, or with the padding files counted).
    /// </summary>
    public static int IndexNow(HistoryItem item, List<TorrentFileInfo> files, int index) =>
        item.Files?.FirstOrDefault(f => f.Index == index)?.Name is { } name && files.FirstOrDefault(f => f.Index == index)?.Name != name
            ? files.FirstOrDefault(f => f.Name == name)?.Index ?? index : index;

    /// <summary><paramref name="item"/> with the torrent's own list of files, and its spots under those numbers.</summary>
    public static HistoryItem WithFiles(HistoryItem item, TorrentMeta meta)
    {
        Dictionary<int, T>? Moved<T>(Dictionary<int, T>? all) => all?.GroupBy(p => IndexNow(item, meta.Files, p.Key)).ToDictionary(g => g.Key, g => g.First().Value);
        return item with
        {
            TorrentName = meta.Name, Files = meta.Files,
            LastFileIndex = item.LastFileIndex is int i ? IndexNow(item, meta.Files, i) : null,
            Positions = Moved(item.Positions), Durations = Moved(item.Durations), ByteAts = Moved(item.ByteAts),
            Subtitles = Moved(item.Subtitles), Played = Moved(item.Played),
        };
    }

    /// <summary>
    /// The episode <paramref name="item"/> was left on, by its last file's name; null for a film, or when nothing says. An addon's
    /// link is often named only "1080p", and its card said no episode: then the one it was played as, by <see cref="EpisodeLinks"/>.
    /// Not for a pack, whose link is from the episode it was opened for.
    /// </summary>
    public static (int Season, int Episode)? LeftOn(HistoryItem item)
    {
        if (item.LastFileIndex is not int i) return null;
        if (Search.ParseEpisode(item.Files?.FirstOrDefault(f => f.Index == i)?.Name ?? item.Title) is { } said) return said;
        if (item.Kind != "tv" || item.Imdb is null || item.Files is { Count: > 1 }) return null;
        // "tt0773262:1:2"
        foreach (var id in EpisodeLinks.Load().Where(l => l.Value == item.Uri && l.Key.StartsWith(item.Imdb + ":")).Select(l => l.Key[(item.Imdb.Length + 1)..].Split(':')))
            if (id.Length == 2 && int.TryParse(id[0], out var season) && int.TryParse(id[1], out var number)) return (season, number);
        return null;
    }

    /// <summary>core resumeStamp: which episode it was left on and what is left of it, "S2:E4  ·  18m left"; anime files named by a running number say "Ep 723". Null when neither is known.</summary>
    public static string? Stamp(HistoryItem item)
    {
        if (item.LastFileIndex is not int i) return null;
        var name = item.Files?.FirstOrDefault(f => f.Index == i)?.Name ?? item.Title;
        var ep = LeftOn(item) is { } at ? $"S{at.Season}:E{at.Episode}" : Search.ParseAbsolute(name) is int n ? $"Ep {n}" : null;
        var left = item.DurationOf(i) is > 0 and var of && item.PositionOf(i) is double p ? Format.Left(of - p) : null;
        var stamp = string.Join("  ·  ", new[] { ep, left }.OfType<string>());
        return stamp.Length > 0 ? stamp : null;
    }

    /// <summary>
    /// core releaseChoices: what a Continue watching card asks between, newest first — the releases its title was played
    /// from, the same release once, and for a series only those of the episode <paramref name="item"/> was left on.
    /// </summary>
    public static List<HistoryItem> ReleaseChoices(IEnumerable<HistoryItem> items, HistoryItem item)
    {
        var ep = LeftOn(item);
        // Only what has a file to go on with: one opened and never played has nothing to resume.
        var all = items.Where(x => x.TitleKey == item.TitleKey && x.LastFileIndex is not null && (ep is null || LeftOn(x) == ep))
            .OrderByDescending(x => x.LastPlayed).DistinctBy(x => x.TorrentName ?? x.Title).ToList();
        return all.Count > 0 ? all : new() { item };
    }

    /// <summary>Which of <paramref name="episodes"/> a file of <paramref name="item"/> is by its name; -1 when it doesn't say.</summary>
    static int IndexIn(List<Episode> episodes, HistoryItem item, int index) =>
        item.Files?.FirstOrDefault(f => f.Index == index) is { } file ? Meta.IndexOfEpisode(episodes, file.Name, file.Path) : -1;

    /// <summary>
    /// Out of a pack, and its name says which episode it is: then an <see cref="EpisodeLinks"/> link to the pack says nothing
    /// of it. The link is from the episode the pack was opened for; four episodes on, that one showed the fifth's progress.
    /// </summary>
    public static bool NamesItself(HistoryItem item, int index, List<Episode>? episodes) =>
        item is { Kind: "tv", Imdb: not null, Files.Count: > 1 }
        && (IndexIn(episodes ?? new(), item, index) >= 0 || Search.ParseEpisode(item.Files!.FirstOrDefault(f => f.Index == index)?.Name) is not null);

    /// <summary>
    /// Where a series was left on this PC (core continueEpisode): the episode played last if it was stopped part-way,
    /// else the one after it. Null when nothing of it was played, or it was the last. One in <paramref name="ticked"/>
    /// (<see cref="Marks"/>) is done with, however little of it was played.
    /// </summary>
    public static Episode? ContinueEpisode(Title show, IEnumerable<HistoryItem> items, Dictionary<string, string> links, StremioLibrary? ticked = null)
    {
        var marked = ticked?.Episodes.GetValueOrDefault(show.Imdb);
        bool Ticked(Episode e) => marked?.Contains((e.Season, e.Number)) == true;
        foreach (var item in items.Where(h => h.Imdb == show.Imdb && h.LastFileIndex is not null).OrderByDescending(h => h.PlayedAt(h.LastFileIndex!.Value)))
        {
            var i = item.LastFileIndex!.Value;
            var at = IndexIn(show.Episodes, item, i);
            if (at < 0) at = show.Episodes.FindIndex(e => links.TryGetValue(e.Id, out var uri) && uri == item.Uri);
            if (at < 0) continue;
            var done = Ticked(show.Episodes[at]) || (item.DurationOf(i) is > 0 and var of && (item.PositionOf(i) ?? 0) / of * 100 >= EpisodeLinks.Watched);
            return done ? show.Episodes.Skip(at + 1).FirstOrDefault(e => e.Season > 0 && !Ticked(e)) : show.Episodes[at];
        }
        return null;
    }

    /// <summary>
    /// Where to start<paramref name="fileName"/> of <paramref name="target"/>: the spot another release
    /// of the title (for a series, the same episode) was left, if one was played after <paramref name="since"/> —
    /// this release's own last play, or -1 when it never was. One spot per title on a device, whichever
    /// release opens it. In seconds, with its duration. By time — releases differ in bytes. Null when
    /// there is none, or it was watched through.
    /// </summary>
    public static (double At, double? Duration)? CarryOver(IEnumerable<HistoryItem> items, HistoryItem target, string fileName, long since = -1)
    {
        // Anime goes by its bare number ("One Piece - 1125"): without it, every such file was
        // "no episode" alike, and 1125 opened where 1124 was left.
        static string? EpisodeOf(string? name) =>
            Search.ParseEpisode(name) is { } at ? $"S{at.Season}E{at.Episode}" : Search.ParseAbsolute(name) is int n ? $"#{n}" : null;
        var ep = EpisodeOf(fileName);
        // A series file that says no episode can't be matched to anything.
        if (ep is null && target.Kind == "tv") return null;
        // Any file of another release that is this one — a pack's episode, not only the last it played.
        var donors = items.Where(x => x.Uri != target.Uri && x.TitleKey == target.TitleKey).SelectMany(d =>
            (d.Files ?? new()).Where(f => (ep is null ? f.Index == d.LastFileIndex : EpisodeOf(f.Name) == ep) && d.PositionOf(f.Index) is > 0)
                .Select(f => (Item: d, Index: f.Index)));
        var best = donors.OrderByDescending(x => x.Item.PlayedAt(x.Index)).FirstOrDefault();
        if (best.Item is null || best.Item.PlayedAt(best.Index) <= since || best.Item.PositionOf(best.Index) is not double position) return null;
        var duration = best.Item.DurationOf(best.Index);
        if (duration is > 0 && position >= duration.Value * 0.95) return null;
        return (position, duration);
    }

    /// <summary>
    /// Where file <paramref name="index"/> of <paramref name="target"/> starts: its own spot, unless another
    /// release of the title was played since — then that one's. Null when nothing here says.
    /// </summary>
    public static double? ResumeAt(IEnumerable<HistoryItem> items, HistoryItem target, int index, string fileName)
    {
        var own = target.ResumeRatio(index) > 0 ? target.PositionOf(index) : null;
        return CarryOver(items, target, fileName, own is null ? -1 : target.PlayedAt(index))?.At ?? own;
    }

    /// <summary>Every entry of one title — each release it was played from.</summary>
    public static List<HistoryItem> DropTitle(string key)
    {
        lock (Gate)
        {
            var items = Load();
            WipeSubs(items.Where(x => x.TitleKey == key));
            return Write(items.Where(x => x.TitleKey != key).ToList());
        }
    }

    public static List<HistoryItem> Clear()
    {
        lock (Gate)
        {
            WipeSubs(Load());
            return Write(new());
        }
    }
}

public sealed record SavedTitle
{
    public string Imdb { get; init; } = "";
    public string Kind { get; init; } = "movie";
    public string Title { get; init; } = "";
    public string? Poster { get; init; }
    public string? Year { get; init; }
    public string? Rating { get; init; }
    /// <summary>favorite | later</summary>
    public string List { get; init; } = "later";
    public long At { get; init; }

    public Title AsTitle() => new() { Imdb = Imdb, Kind = Kind, Name = Title, Poster = Poster, Year = Year, Rating = Rating };
}

/// <summary>Favourites and watch-later, both lists in one array. See src/lib/saved.ts.</summary>
public static class Saved
{
    const string Key = "saved";

    public static event Action<List<SavedTitle>>? Changed;

    public static List<SavedTitle> Load() => Store.LoadOwn(Key, new List<SavedTitle>()).OrderByDescending(s => s.At).ToList();

    public static bool OnList(IEnumerable<SavedTitle> saved, string imdb, string list) => saved.Any(s => s.Imdb == imdb && s.List == list);

    public static List<SavedTitle> InList(IEnumerable<SavedTitle> saved, string list) => saved.Where(s => s.List == list).ToList();

    /// <summary>
    /// core myList: My List wherever it shows — this PC's list, then <paramref name="accounts"/> (Stremio's and Nuvio's
    /// libraries, saved lists too), each title once. A library title has no poster here: Metahub's, by IMDb id.
    /// </summary>
    public static List<Title> MyList(IEnumerable<SavedTitle> saved, IEnumerable<StremioSeen> accounts)
    {
        // A film seen through is done with: it leaves the list (a series stays).
        var watched = WatchedFilms(MainWindow.Shell.HistoryList);
        return InList(saved, "later").Select(s => s.AsTitle())
            .Concat(KidsMode.Only(accounts.Select(s => new Title { Imdb = s.Imdb, Kind = s.Kind, Name = s.Title, Year = s.Year, Poster = $"https://images.metahub.space/poster/medium/{s.Imdb}/img" })))
            .Where(t => !(t.Kind == "movie" && watched.Contains(t.Imdb)))
            .DistinctBy(t => t.Imdb).ToList();
    }

    /// <summary>On My List: this PC's, or a signed-in Stremio or Nuvio library — the tick on a title's page.</summary>
    public static bool InMyList(IEnumerable<SavedTitle> saved, string imdb) =>
        OnList(saved, imdb, "later") || Lists().Any(a => a.Seen.Any(s => s.Imdb == imdb));

    /// <summary>A film's last play reached <see cref="Stremio.WatchedAt"/>.</summary>
    static bool SeenThrough(HistoryItem h) =>
        h.Kind == "movie" && h.LastFileIndex is { } i && h.DurationOf(i) is > 0 and var of && (h.Positions?.GetValueOrDefault(i) ?? 0) / of >= Stremio.WatchedAt;

    /// <summary>core watchedFilms: films seen through here, or marked watched on Stremio or Nuvio, by IMDb id.</summary>
    public static HashSet<string> WatchedFilms(IEnumerable<HistoryItem> history) =>
        history.Where(SeenThrough).Select(h => h.Imdb).OfType<string>().Concat(Trackers.Synced.Films).ToHashSet();

    /// <summary>Any of its files played to WatchedAt: a film's one, or one of a series' episodes.</summary>
    static bool Through(HistoryItem h) =>
        h.Positions?.Any(p => h.DurationOf(p.Key) is > 0 and var of && p.Value / of >= Stremio.WatchedAt) == true;

    /// <summary>core watchedIds: films seen through, and series with an episode seen through, here or on an account.</summary>
    public static HashSet<string> WatchedIds(IEnumerable<HistoryItem> history)
    {
        var accounts = Trackers.Everywhere;
        return history.Where(Through).Select(h => h.Imdb).OfType<string>().Concat(accounts.Films)
            .Concat(accounts.Episodes.Where(e => e.Value.Count > 0).Select(e => e.Key)).ToHashSet();
    }

    /// <summary>
    /// core watchedShelf: the Library's Watched tab, newest first — films seen through, and series with an episode
    /// seen through, here or on an account.
    /// </summary>
    public static List<Title> WatchedShelf(IEnumerable<HistoryItem> history)
    {
        static string Poster(string id) => $"https://images.metahub.space/poster/medium/{id}/img";
        var all = history.ToList();
        var seen = all.Where(Through).Select(h => h.Imdb).OfType<string>().ToHashSet();
        var here = History.LatestPerTitle(all).Where(h => h.Imdb is { } id && seen.Contains(id))
            .Select(h => (At: h.LastPlayed, Title: new Title { Imdb = h.Imdb!, Kind = h.Kind == "tv" ? "tv" : "movie", Name = h.DisplayName.Split(" · ")[0], Poster = h.Poster ?? Poster(h.Imdb!) }));
        var accounts = Trackers.Synced;
        var names = Lists().SelectMany(a => a.Seen).GroupBy(s => s.Imdb).ToDictionary(g => g.Key, g => g.First().Title);
        Title There(string id, string kind) => new() { Imdb = id, Kind = kind, Name = names.GetValueOrDefault(id) ?? "", Poster = Poster(id) };
        var films = accounts.Films.Select(id => (At: accounts.FinishedAt.GetValueOrDefault(id), Title: There(id, "movie")));
        var shows = accounts.Episodes.Where(e => e.Value.Count > 0).Select(e => (At: accounts.FinishedAt.GetValueOrDefault(e.Key), Title: There(e.Key, "tv")));
        return KidsMode.Only(here.Concat(films).Concat(shows).OrderByDescending(x => x.At).Select(x => x.Title).DistinctBy(t => t.Imdb));
    }

    /// <summary>The signed-in accounts whose library is a saved list, by name.</summary>
    public static List<(string Name, List<StremioSeen> Seen)> Lists() =>
        new[] { ("Stremio", Stremio.Connected, Stremio.Library.Seen), ("Nuvio", Nuvio.Connected, Nuvio.Library.Seen) }
            .Where(a => a.Item2).Select(a => (a.Item1, a.Item3)).ToList();

    public static List<SavedTitle> Toggle(Title title, string list)
    {
        var all = Load();
        var without = all.Where(s => !(s.Imdb == title.Imdb && s.List == list)).ToList();
        var next = without.Count == all.Count
            ? without.Prepend(new SavedTitle
            {
                Imdb = title.Imdb, Kind = title.Kind, Title = title.Name, Poster = title.Poster,
                Year = title.Year, Rating = title.Rating, List = list, At = Store.Now,
            }).ToList()
            : without;
        Store.SaveOwn(Key, next);
        Changed?.Invoke(next);
        return next;
    }
}

/// <summary>Each profile's Home: its rows' order and the ones it switched over, by key: off, or on for one that starts off. core arrangeRows / movedRow.</summary>
public static class HomeLayout
{
    const string OrderKey = "homeOrder", HiddenKey = "homeHidden";

    public static List<string> Order => Store.LoadOwn(OrderKey, new List<string>());
    public static HashSet<string> Hidden => Store.LoadOwn(HiddenKey, new List<string>()).ToHashSet();

    /// <summary>Whether Home's row by this key is off, <paramref name="hidden"/> being the ones switched over. core hides.</summary>
    public static bool Hides(HashSet<string> hidden, string key) => hidden.Contains(key) != (key is "networks" or "studios");

    public static void Save(List<string> order, IEnumerable<string> hidden)
    {
        Store.SaveOwn(OrderKey, order);
        Store.SaveOwn(HiddenKey, hidden.ToList());
    }

    /// <summary>
    /// The keys in the saved order. One it doesn't know — a new addon's, or Continue Watching, which wasn't there
    /// while the rows were moved — goes in just after the row it follows in Home's own order, not to the bottom.
    /// </summary>
    public static List<string> Arrange(List<string> keys, List<string> order)
    {
        var have = keys.ToHashSet();
        var output = order.Where(have.Contains).Distinct().ToList();
        for (var i = 0; i < keys.Count; i++)
        {
            if (output.Contains(keys[i])) continue;
            var before = keys.Take(i).LastOrDefault(output.Contains);
            output.Insert(before is null ? 0 : output.IndexOf(before) + 1, keys[i]);
        }
        return output;
    }

    /// <summary><paramref name="key"/> one step up (-1) or down (+1) among <paramref name="keys"/>, as the full order to save.</summary>
    public static List<string> Moved(List<string> keys, string key, int step)
    {
        var at = keys.IndexOf(key);
        var to = at + step;
        if (at < 0 || to < 0 || to >= keys.Count) return keys;
        var next = keys.ToList();
        next.RemoveAt(at);
        next.Insert(to, key);
        return next;
    }
}

/// <summary>A date ahead, yyyy-MM-dd: an episode of a followed series, or a saved film's release (no episode). core Coming.</summary>
public sealed record Coming(Title Title, string Date, Episode? Episode)
{
    public string What => Episode is { } e
        ? $"S{e.Season} E{e.Number}" + (!string.IsNullOrWhiteSpace(e.Name) && !e.Name.StartsWith("Episode") ? $" · {e.Name}" : "")
        : "Film";
}

/// <summary>core Upcoming: followed series' next episodes and saved films not out yet, and the .ics of them.</summary>
public static class Upcoming
{
    public const int Days = 60;
    const int MaxTitles = 40;
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

    public static string Today => DateTime.UtcNow.ToString("yyyy-MM-dd", Inv);

    static string? Day(string? iso) => iso is { Length: >= 10 } ? iso[..10] : null;

    /// <summary>Released by today, or nothing says when.</summary>
    public static bool IsOut(Episode e) => Day(e.Released) is not { } d || string.CompareOrdinal(d, Today) <= 0;

    /// <summary>From <paramref name="today"/> to <paramref name="until"/>, soonest first; specials left out.</summary>
    public static List<Coming> Ahead(IEnumerable<Title> titles, string today, string until) => titles.SelectMany(t =>
            t.Kind == "tv"
                ? t.Episodes.Where(e => e.Season > 0 && Day(e.Released) is { } d && string.CompareOrdinal(d, today) >= 0 && string.CompareOrdinal(d, until) <= 0)
                    .Select(e => new Coming(t, Day(e.Released)!, e))
                : Day(t.Released) is { } d && string.CompareOrdinal(d, today) >= 0 && string.CompareOrdinal(d, until) <= 0
                    ? new[] { new Coming(t, d, null) } : Array.Empty<Coming>())
        .OrderBy(c => c.Date, StringComparer.Ordinal).ThenBy(c => c.Title.Name).ThenBy(c => c.Episode?.Season).ThenBy(c => c.Episode?.Number).ToList();

    /// <summary>The profile's dates between the two days: series watched, latest first, or saved, and saved films. core withDates.</summary>
    public static async Task<List<Coming>> Load(IEnumerable<HistoryItem> history, IReadOnlyCollection<SavedTitle> saved, string from, string until)
    {
        var shows = history.Where(h => h.Kind == "tv").OrderByDescending(h => h.LastPlayed).Select(h => h.Imdb).OfType<string>()
            .Concat(saved.Where(s => s.Kind == "tv").Select(s => s.Imdb));
        var films = saved.Where(s => s.Kind == "movie").Select(s => s.Imdb);
        static IEnumerable<string> Ids(IEnumerable<string> all) => all.Where(i => i.StartsWith("tt")).Distinct().Take(MaxTitles);
        var titles = await Task.WhenAll(Ids(shows).Select(id => Meta.LoadTitle(id, "tv")).Concat(Ids(films).Select(id => Meta.LoadTitle(id, "movie"))));
        return Ahead(titles.OfType<Title>(), from, until);
    }

    /// <summary>Home's row: the next <see cref="Days"/>.</summary>
    public static Task<List<Coming>> Load(IEnumerable<HistoryItem> history, IReadOnlyCollection<SavedTitle> saved) =>
        Load(history, saved, Today, DateTime.UtcNow.AddDays(Days).ToString("yyyy-MM-dd", Inv));

    /// <summary>The yyyy-MM month <paramref name="n"/> after <paramref name="month"/>.</summary>
    public static string MonthAfter(string month, int n) => DateTime.ParseExact(month, "yyyy-MM", Inv).AddMonths(n).ToString("yyyy-MM", Inv);

    /// <summary>A month's page of a calendar: six weeks of days, the first the <paramref name="first"/> on or before the 1st.</summary>
    public static List<string> Page(string month, DayOfWeek first)
    {
        var at = DateTime.ParseExact(month, "yyyy-MM", Inv);
        at = at.AddDays(-(((int)at.DayOfWeek - (int)first + 7) % 7));
        return Enumerable.Range(0, 42).Select(i => at.AddDays(i).ToString("yyyy-MM-dd", Inv)).ToList();
    }

    /// <summary>A yyyy-MM-dd day in <paramref name="pattern"/>, in the PC's language.</summary>
    public static string Written(string date, string pattern) => DateTime.ParseExact(date, "yyyy-MM-dd", Inv).ToString(pattern);

    /// <summary>"Thu 20 Nov"; today and tomorrow by name.</summary>
    public static string Label(string date)
    {
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", Inv, System.Globalization.DateTimeStyles.None, out var d)) return date;
        var today = DateTime.UtcNow.Date;
        return d == today ? "Today" : d == today.AddDays(1) ? "Tomorrow" : d.ToString("ddd d MMM");
    }

    /// <summary>One all-day event each, as core's ics: the same UIDs, so importing again updates rather than doubles.</summary>
    public static string Ics(IEnumerable<Coming> items)
    {
        static string Text(string s) => s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\n", "\\n");
        static string Fold(string line) => string.Join("\r\n ", Enumerable.Range(0, (line.Length + 72) / 73).Select(i => line.Substring(i * 73, Math.Min(73, line.Length - i * 73))));
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", Inv);
        var lines = new List<string> { "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Watchly//Upcoming//EN", "CALSCALE:GREGORIAN", "X-WR-CALNAME:Watchly upcoming" };
        foreach (var c in items)
        {
            var id = c.Episode is { } e ? $"{c.Title.Imdb}-{e.Season}-{e.Number}" : c.Title.Imdb;
            var end = DateTime.ParseExact(c.Date, "yyyy-MM-dd", Inv).AddDays(1).ToString("yyyyMMdd", Inv);
            lines.AddRange(new[]
            {
                "BEGIN:VEVENT", $"UID:{id}@watchly", $"DTSTAMP:{stamp}",
                $"DTSTART;VALUE=DATE:{c.Date.Replace("-", "")}", $"DTEND;VALUE=DATE:{end}",
                "SUMMARY:" + Text(c.Episode is null ? $"{c.Title.Name} (release)" : $"{c.Title.Name} — {c.What}"),
                "TRANSP:TRANSPARENT", "END:VEVENT",
            });
        }
        lines.Add("END:VCALENDAR");
        return string.Join("\r\n", lines.Select(Fold)) + "\r\n";
    }
}

public sealed record AppSettings
{
    public bool AddTrackers { get; init; } = true;
    public bool RemoveFilesAfterStop { get; init; } = true;
    public List<string> Genres { get; init; } = new();
    /// <summary>system | light | dark</summary>
    public string ThemeMode { get; init; } = "system";
    /// <summary>The accent as ARGB in place of the red, as on the phone and TV; 0 keeps the red.</summary>
    public int Accent { get; init; }
    /// <summary>Look for new episodes of followed series, for the Notifications tab — the phone's episode alerts.</summary>
    public bool EpisodeAlerts { get; init; } = true;
    /// <summary>Dark pages in pure black, for OLED screens — the phone's AMOLED black.</summary>
    public bool Amoled { get; init; }
    /// <summary>A title's page in its artwork's colours — the phone's and TV's Colours from artwork.</summary>
    public bool ArtTint { get; init; } = true;
    /// <summary>A title's page over a blurred, darkened copy of its picture, as on the phone; wins over <see cref="ArtTint"/>.</summary>
    public bool Cinematic { get; init; } = true;
    /// <summary>The app's words: a tag from <see cref="I18n.Languages"/>, or "" for Windows' own language.</summary>
    public string Language { get; init; } = "";
    /// <summary>Where finished downloads are kept.</summary>
    public string? DownloadFolder { get; init; }
    /// <summary>0 = unlimited, in KB/s.</summary>
    public int MaxDownloadKbps { get; init; }
    public int MaxUploadKbps { get; init; }
    /// <summary>Keep uploading a finished download until it is removed.</summary>
    public bool SeedAfterDownload { get; init; }
    public int Volume { get; init; } = 100;
    /// <summary>While streaming, fetch the whole file instead of only the next five minutes.</summary>
    public bool StreamWholeFile { get; init; }
    /// <summary>The player's picture mode ("Best fit", "Stretch", "Zoom to fill", …) and speed, kept for the next video.</summary>
    // "Crop" is what this app called Zoom to fill, and what a PC may have saved.
    public string PlayerScale { get => scale; init => scale = value == "Crop" ? "Zoom to fill" : value; }
    readonly string scale = "Best fit";
    public double PlaybackRate { get; init; } = 1;
    /// <summary>Jump past an episode's intro by itself, rather than offer the button.</summary>
    public bool AutoSkipIntro { get; init; }
    /// <summary>Subtitle text: one of <see cref="SubSizes"/>' keys, as on the phone and TV.</summary>
    public string SubSize { get; init; } = "normal";
    public bool SubYellow { get; init; }
    /// <summary>A dark box behind the words, in place of <see cref="SubEdge"/>.</summary>
    public bool SubBox { get; init; }
    /// <summary>How much of a torrent is in hand before it plays, in MB: one of <see cref="Buffers"/>; 1 is as soon as it can.</summary>
    public int BufferMb { get; init; } = 1;
    public static readonly int[] Buffers = { 1, 4, 8, 16 };
    /// <summary>The language Find subtitles looks in: a <see cref="Lang"/> code.</summary>
    public string SubLang { get; init; } = "EN";
    /// <summary>The audio track each video starts on, where it has one in this <see cref="Lang"/> code; "" is the file's own.</summary>
    public string AudioLang { get; init; } = "";
    /// <summary>The subtitles each video turns on, where it has them in this <see cref="Lang"/> code; "" leaves them off.</summary>
    public string DefaultSubLang { get; init; } = "";
    /// <summary>Watch parties at all: off, no party button in the player and invite links are turned away.</summary>
    public bool PartyOn { get; init; } = true;
    /// <summary>What a watch party shows this PC as; blank is the profile's name.</summary>
    public string PartyName { get; init; } = "";
    /// <summary>Leading a party, a guest's pause, play or jump is: ask (Allow / No), allow (at once) or off (ignored).</summary>
    public string PartyAsks { get; init; } = "ask";
    /// <summary>Leading a party, the longest the film is held for someone loading, seconds; 0 never holds it.</summary>
    // A name of its own when saved: under the old one every PC had stored 60 s, the first default — now Don't wait.
    [System.Text.Json.Serialization.JsonPropertyName("PartyHoldSec")]
    public int PartyWaitSec { get; init; }
    /// <summary>As a guest, close a small gap by playing a touch faster or slower; off, only ever jump.</summary>
    public bool PartySmooth { get; init; } = true;
    public bool PartyShowChat { get; init; } = true;
    public bool PartyShowReactions { get; init; } = true;

    // The phone's newer ones, under its names.
    /// <summary>Quiet sounds and voices louder, loud ones as they were: see <see cref="SoundChain"/>.</summary>
    public bool NightMode { get; init; }
    /// <summary>Experimental. <see cref="EqOwn"/> is kept while a ready-made sound is on.</summary>
    public bool EqualizerOn { get; init; }
    /// <summary>One of <see cref="Equalizer.Sounds"/>' keys.</summary>
    public string EqPreset { get; init; } = "VOICES";
    public List<int> EqOwn { get; init; } = new();
    /// <summary>The sound this much later than the picture, in ms; less than 0 is earlier.</summary>
    public int AudioDelayMs { get; init; }
    /// <summary>Like <see cref="DefaultSubLang"/>, for a video without it.</summary>
    public string DefaultSubLang2 { get; init; } = "";
    /// <summary>"[door creaks]" and "JOHN:" left out of the subtitles: see <see cref="SoundWords"/>.</summary>
    public bool HideSounds { get; init; }
    /// <summary>One of <see cref="SubEdges"/>' keys.</summary>
    public string SubEdge { get; init; } = "outline";
    /// <summary>How far up from its usual place, in hundredths of the picture's height: one of <see cref="SubRaises"/>.</summary>
    public int SubRaise { get; init; }
    /// <summary>"" is the player's own, "serif", or an installed font's name.</summary>
    public string SubFont { get; init; } = "";
    /// <summary>After a few episodes with nobody touching the player, ask before going on.</summary>
    public bool StillWatching { get; init; }
    /// <summary>What Play would open starts loading while its title's page is on show: [TorrentEngine.WarmUp].</summary>
    public bool WarmUp { get; init; } = true;
    /// <summary>What the film holds, shown for a moment as it starts: see <see cref="ContentGuide"/>.</summary>
    public bool ContentWarnings { get; init; } = true;
    /// <summary>The app every video opens in, by its program's path; "" is Watchly's own player.</summary>
    public string ExternalPlayer { get; init; } = "";
    /// <summary>Episodes not seen yet: picture blurred, name and story hidden.</summary>
    public bool HideSpoilers { get; init; }
    /// <summary>Of <see cref="SourceRules.Grades"/>, those never offered.</summary>
    public List<string> HiddenGrades { get; init; } = new();
    /// <summary>The biggest file offered, one of <see cref="SourceRules.SizeCaps"/>.</summary>
    public int MaxSourceGb { get; init; }
    /// <summary>What was watched is left out where one browses: <see cref="SourceRules.Unwatched"/>.</summary>
    public bool HideWatched { get; init; }

    /// <summary><paramref name="grade"/> offered again, or no longer.</summary>
    public AppSettings WithGrade(string grade) => this with { HiddenGrades = HiddenGrades.Contains(grade) ? HiddenGrades.Where(g => g != grade).ToList() : HiddenGrades.Append(grade).ToList() };
    /// <summary>Stories, and episodes' names, in the app's language where TMDB has them. A title keeps its own name: sources are found by it.</summary>
    public bool LocalDetails { get; init; } = true;
    /// <summary>Pages take on a little of the accent.</summary>
    public bool TintPages { get; init; }

    public static readonly (string Key, string Label)[] SubEdges = { ("outline", "Outline"), ("shadow", "Shadow"), ("none", "No outline") };
    public static readonly (int Key, string Label)[] SubRaises = { (0, "Bottom"), (6, "A little higher"), (12, "Higher"), (20, "Highest") };

    /// <summary>The bands set by hand, flat until they are; a file edited to anything else is flat too.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<int> EqOwnGains => EqOwn is { } own && own.Count == Equalizer.Bands.Length ? own.Select(g => Math.Clamp(g, -Equalizer.Most, Equalizer.Most)).ToList() : new int[Equalizer.Bands.Length];

    /// <summary>What the player is to be tuned to; null with the equalizer off.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<int>? EqGains => !EqualizerOn ? null : EqPreset == Equalizer.Own ? EqOwnGains : (Equalizer.Sounds.FirstOrDefault(s => s.Key == EqPreset) ?? Equalizer.Sounds[0]).Gains;

    /// <summary>With one of <see cref="Equalizer.Sounds"/> on, or none.</summary>
    public AppSettings WithSound(string? key) => this with { EqualizerOn = key is not null, EqPreset = key ?? EqPreset };

    const string Key = "settings";

    /// <summary>libVLC's freetype-rel-fontsize per size — a fraction of the picture's height, so smaller is bigger.</summary>
    public static readonly (string Key, int Rel)[] SubSizes = { ("small", 20), ("normal", 16), ("large", 12), ("huge", 9) };

    /// <summary>One size up or down from the current, held at the ends.</summary>
    public AppSettings Resized(int step)
    {
        var i = Array.FindIndex(SubSizes, s => s.Key == SubSize);
        return this with { SubSize = SubSizes[Math.Clamp((i < 0 ? 1 : i) + step, 0, SubSizes.Length - 1)].Key };
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public int SubRel => SubSizes.FirstOrDefault(s => s.Key == SubSize, SubSizes[1]).Rel;

    public static AppSettings Load()
    {
        var s = Store.Load(Key, new AppSettings());
        if (s.ThemeMode is not ("system" or "light" or "dark")) s = s with { ThemeMode = "system" };
        return s with { Genres = OwnGenres(s.Genres ?? new()), HiddenGrades = s.HiddenGrades ?? new() };
    }

    /// <summary>Each profile's own. <paramref name="shared"/> is the list from when the PC had one; the first profile keeps it.</summary>
    static List<string> OwnGenres(List<string> shared) => Store.LoadOwn<List<string>?>(GenresKey, null) ?? (Store.OnBareKeys ? shared : new());

    const string GenresKey = "genres";

    /// <summary>The settings as the profile just switched to has them.</summary>
    public AppSettings ForProfile() => this with { Genres = OwnGenres(Store.Load(Key, new AppSettings()).Genres ?? new()) };

    /// <summary>The old shared list stays as it was: only the first profile ever reads it, and only until it saves its own.</summary>
    public void Save()
    {
        Store.SaveOwn(GenresKey, Genres);
        Store.Save(Key, this with { Genres = Store.Load(Key, new AppSettings()).Genres });
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string DownloadDir => string.IsNullOrWhiteSpace(DownloadFolder) ? Paths.DefaultDownloads : DownloadFolder!;
}

/// <summary>Episode id -> the torrent uri it was opened with. See src/lib/watched.ts.</summary>
public static class EpisodeLinks
{
    const string Key = "episodes";
    /// <summary>
    /// Anything past this counts as watched, in percent: the same as Stremio is told, so an episode left
    /// at its end credits — an anime's ending song — gets its tick and Play goes on to the next.
    /// </summary>
    public const double Watched = Stremio.WatchedAt * 100;

    public static Dictionary<string, string> Load() => Store.LoadOwn(Key, new Dictionary<string, string>());

    public static Dictionary<string, string> Link(string id, string uri)
    {
        var links = Load();
        links[id] = uri;
        Store.SaveOwn(Key, links);
        return links;
    }
}

/// <summary>What has been searched for, newest first.</summary>
public static class Searches
{
    const string Key = "searches";
    const int Max = 8;

    public static List<string> Load() => Store.LoadOwn(Key, new List<string>()).Take(Max).ToList();

    public static List<string> Remember(string query)
    {
        var q = query.Trim();
        if (q.Length == 0) return Load();
        var next = Load().Where(old => !old.Equals(q, StringComparison.OrdinalIgnoreCase)).Prepend(q).Take(Max).ToList();
        Store.SaveOwn(Key, next);
        return next;
    }

    public static List<string> Clear()
    {
        Store.RemoveOwn(Key);
        return new();
    }
}

/// <summary>A finished download on disk. See DownloadsScreen's `torrent-downloads`.</summary>
public sealed record SavedDownload
{
    public string Name { get; init; } = "";
    public long Size { get; init; }
    public long At { get; init; }
    public string Path { get; init; } = "";
    public string? Poster { get; init; }
    public string? TitleName { get; init; }
}

public static class SavedDownloads
{
    const string Key = "torrent-downloads";
    static readonly object Gate = new();

    public static event Action? Changed;

    /// <summary>Only rows whose file is still on disk — deleting it in Explorer removes it here too.</summary>
    public static List<SavedDownload> Load() => Store.Load(Key, new List<SavedDownload>()).Where(d => File.Exists(d.Path)).ToList();

    public static void Record(SavedDownload entry)
    {
        lock (Gate)
        {
            // Not Load's: a file on a drive that is unplugged now is back when the drive is.
            var rest = Store.Load(Key, new List<SavedDownload>()).Where(d => d.Path != entry.Path);
            Store.Save(Key, rest.Prepend(entry).ToList());
        }
        Changed?.Invoke();
    }

    public static void Remove(IEnumerable<string> paths)
    {
        var drop = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (Gate)
        {
            foreach (var path in drop)
            {
                try
                {
                    File.Delete(path);
                    var dir = System.IO.Path.GetDirectoryName(path);
                    // Tidy the show's folder once its last episode is gone.
                    while (dir is not null && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()
                           && dir.StartsWith(AppSettings.Load().DownloadDir, StringComparison.OrdinalIgnoreCase)
                           && !dir.TrimEnd('\\').Equals(AppSettings.Load().DownloadDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    {
                        Directory.Delete(dir);
                        dir = System.IO.Path.GetDirectoryName(dir);
                    }
                }
                catch { }
            }
            Store.Save(Key, Store.Load(Key, new List<SavedDownload>()).Where(d => !drop.Contains(d.Path)).ToList());
        }
        Changed?.Invoke();
    }
}

/// <summary>One person's library: history, My List, resume points and searches are theirs. See tv/core Store.kt.</summary>
public sealed record Profile
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Colour { get; init; } = Profiles.Colours[0];
    /// <summary>The person picked (Avatars.Icons) or the path of a picture; anything else, <see cref="Avatars.PersonOf"/> picks a steady person.</summary>
    public string? Icon { get; init; }
    /// <summary>Four digits asked for before it opens — a lock for a shared PC, not a password.</summary>
    public string? Pin { get; init; }
    /// <summary>The owner's own words, there for anyone who meets the PIN.</summary>
    public string? Hint { get; init; }
    /// <summary>Sees only family titles, and can't search torrents or open magnets itself — see <see cref="KidsMode"/>.</summary>
    public bool Kids { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsGuest => Id == Profiles.Guest.Id;
}

/// <summary>The profile list, shared by everyone on this PC — with the settings, not inside a profile.</summary>
public static class Profiles
{
    const string Key = "profiles";

    /// <summary>A fixed set, so profiles are told apart by colour as much as by name.</summary>
    public static readonly string[] Colours = { "#e50914", "#2b8cff", "#f5a623", "#3ecf8e", "#a855f7", "#ff6b6b" };

    public static readonly Profile Guest = new() { Id = "guest", Name = "Guest", Colour = "#5b6472" };

    public const int Most = 6;

    public static List<Profile> Load() => Store.Load(Key, new List<Profile>());

    static List<Profile> Write(List<Profile> next)
    {
        Store.Save(Key, next);
        return next;
    }

    /// <summary>The very first takes the bare keys, so a library from before profiles survives.</summary>
    public static Profile Add(string name, string colour, string icon, bool kids = false)
    {
        var list = Load();
        var profile = new Profile
        {
            Id = list.Count == 0 ? "" : "p" + Store.Now.ToString("x"),
            Name = name.Trim() is { Length: > 0 } n ? n : "Me",
            Colour = colour,
            Icon = icon,
            Kids = kids,
        };
        Write(list.Append(profile).ToList());
        return profile;
    }

    public static Profile? Edit(string id, string name, string colour, string icon, bool kids) =>
        Write(Load().Select(p => p.Id == id ? p with { Name = name.Trim() is { Length: > 0 } n ? n : p.Name, Colour = colour, Icon = icon, Kids = kids } : p).ToList())
            .FirstOrDefault(p => p.Id == id);

    /// <summary>Four digits sets a lock; anything else clears it.</summary>
    public static Profile? SetPin(string id, string pin, string hint = "")
    {
        var clean = new string(pin.Where(char.IsDigit).Take(4).ToArray());
        var set = clean.Length == 4;
        return Write(Load().Select(p => p.Id == id ? p with { Pin = set ? clean : null, Hint = set && hint.Trim() is { Length: > 0 } h ? h : null } : p).ToList()).FirstOrDefault(p => p.Id == id);
    }

    /// <summary>
    /// core guard: whose PIN Guest, a new profile and changing an unlocked one ask for — with a kids profile here, each was
    /// a way out of it. Null, and nothing asked, where there is no kids profile or no grown-up set a PIN.
    /// </summary>
    public static Profile? Guard(IReadOnlyCollection<Profile> all) => all.Any(p => p.Kids) ? all.FirstOrDefault(p => !p.Kids && p.Pin is not null) : null;

    /// <summary>How long the <paramref name="wrong"/>th wrong PIN in a row shuts the box: not at all for four, then 30 seconds, doubling up to 15 minutes. In ms.</summary>
    public static long PinWait(int wrong) => wrong < 5 ? 0 : Math.Min(30_000L << Math.Min(wrong - 5, 5), 900_000L);

    /// <summary>What is left of that wait; never more than the whole of it, or a clock set back would shut the box for days.</summary>
    public static long PinWaitLeft(int wrong, long until, long now) => Math.Clamp(until - now, 0, PinWait(wrong));

    sealed record PinTries(int Wrong, long Until);

    /// <summary>Kept with what the profile owns, so it goes when the profile does.</summary>
    static string TriesKey(string id) => id.Length > 0 ? $"pin-tries@{id}" : "pin-tries";

    /// <summary>Milliseconds until <paramref name="id"/>'s PIN may be tried again.</summary>
    public static long PinWaitLeft(string id)
    {
        var tries = Store.Load(TriesKey(id), new PinTries(0, 0));
        return PinWaitLeft(tries.Wrong, tries.Until, Store.Now);
    }

    /// <summary>Whether <paramref name="pin"/> opens <paramref name="id"/>. Kept on disk, so closing the app is no way round the wait.</summary>
    // ponytail: by the PC's clock, which can be set forward.
    public static bool TryPin(string id, string pin)
    {
        if (PinWaitLeft(id) > 0) return false;
        var right = Load().FirstOrDefault(p => p.Id == id)?.Pin == pin;
        var wrong = right ? 0 : Store.Load(TriesKey(id), new PinTries(0, 0)).Wrong + 1;
        Store.Save(TriesKey(id), new PinTries(wrong, Store.Now + PinWait(wrong)));
        return right;
    }

    public static void Remove(string id)
    {
        Write(Load().Where(p => p.Id != id).ToList());
        Store.WipeProfile(id);
        Stremio.Forget(id);
        Nuvio.Forget(id);
        foreach (var t in Trackers.All) t.Forget(id);
        AniList.Forget(id);
    }
}

public static class Paths
{
    public static readonly string LocalRoot = Store.Folder(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>MonoTorrent's own cache: metadata, fast resume, DHT nodes.</summary>
    public static readonly string EngineCache = System.IO.Path.Combine(LocalRoot, "engine");

    /// <summary>Pieces of whatever is being streamed. Cleared on stop unless the setting says keep.</summary>
    public static readonly string StreamCache = System.IO.Path.Combine(LocalRoot, "stream");

    /// <summary>Subtitles fetched online (subtitle addons, SubDL).</summary>
    public static readonly string Subtitles = System.IO.Path.Combine(LocalRoot, "subtitles");

    public static readonly string DefaultDownloads = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Watchly");

    /// <summary>A name Windows will accept as a folder or file name.</summary>
    public static string Safe(string name)
    {
        var bad = System.IO.Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        return s.Length == 0 ? "Download" : s;
    }
}
