using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Watchly.Core;

public sealed record Episode
{
    /// <summary>Cinemeta's own "tt10986410:1:2".</summary>
    public string Id { get; init; } = "";
    public int Season { get; init; }
    public int Number { get; init; }
    public string Name { get; init; } = "";
    public string? Overview { get; init; }
    public string? Thumbnail { get; init; }
    public string? Released { get; init; }
}

/// <summary>A browsable title. See src/lib/meta.ts.</summary>
public sealed record Title
{
    public string Imdb { get; init; } = "";
    /// <summary>movie | tv</summary>
    public string Kind { get; init; } = "movie";
    public string Name { get; init; } = "";
    public string? Year { get; init; }
    public string? Rating { get; init; }
    public List<string> Genres { get; init; } = new();
    public string? Poster { get; init; }
    public string? Plot { get; init; }
    public List<string> Cast { get; init; } = new();
    public List<string> Directors { get; init; } = new();
    public string? Awards { get; init; }
    public string? Backdrop { get; init; }
    /// <summary>The title's logo, set over its art in place of the name when there is one.</summary>
    public string? Logo { get; init; }
    public string? Runtime { get; init; }
    /// <summary>A YouTube video id.</summary>
    public string? Trailer { get; init; }
    /// <summary>Cinemeta's release date, an ISO timestamp: a film's comes to Upcoming.</summary>
    public string? Released { get; init; }
    public List<Episode> Episodes { get; init; } = new();
    /// <summary>Its Stremio type — "movie", "series", "channel", "tv" or an addon's own — which addons are asked by. Null is the kind's.</summary>
    public string? Type { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string StremioType => Type ?? (Kind == "movie" ? "movie" : "series");

    /// <summary>A landscape picture: MetaHub carries a background for nearly every IMDb id; an addon's own ids, their poster.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Wide => Backdrop ?? (Imdb.StartsWith("tt") ? $"https://images.metahub.space/background/medium/{Imdb}/img" : Poster);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAnime => Genres.Any(g => g is Meta.AnimeGenre or "Animation");

    /// <summary>The film's length, or an episode's; 0 when it isn't said.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int RuntimeMinutes => Regex.Match(Runtime ?? "", @"(\d+)\s*min", RegexOptions.IgnoreCase) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) ? n : 0;

    /// <summary>Long-running anime, listed by each episode's number through the show rather than by season.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NumberedThrough => IsAnime && Episodes.Count(e => e.Season > 0) > 100;

    /// <summary>The IMDb rating as a number; null when it has none yet.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double? Score => double.TryParse(Rating, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
}

public sealed record Shelf(string Heading, string Kind, string? Genre = null)
{
    public string Key => $"{Kind}:{Genre}";
}

/// <summary>Title metadata from Stremio's public Cinemeta service — no API key needed.</summary>
public static class Meta
{
    const string Base = "https://v3-cinemeta.strem.io/meta";
    const string Catalog = "https://cinemeta-catalogs.strem.io/top/catalog";
    const string SearchUrl = "https://v3-cinemeta.strem.io/catalog";
    const string Anime = "https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-trending.json";
    const string AnimeTop = "https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-rating";
    const string AnimePopular = "https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-popular";
    /// <summary>300 of the most popular: past that a genre has nothing left rated high enough to rank.</summary>
    const int TopPages = 6;
    const int TopSize = 60;

    public const string AnimeGenre = "Anime";
    /// <summary>As a genre (core TRENDING_SHELF): TMDB's trending this week, not Cinemeta's all-time popular; that list stands in with no TMDB.</summary>
    public const string TrendingShelf = "trending";

    public static readonly string[] Genres =
    {
        AnimeGenre, "Action", "Adventure", "Animation", "Comedy", "Crime", "Documentary", "Drama", "Family",
        "Fantasy", "History", "Horror", "Mystery", "Romance", "Sci-Fi", "Sport", "Thriller", "War", "Western",
    };

    public static string KindOfGenre(string genre) => genre == AnimeGenre ? "tv" : "movie";

    /// <summary>
    /// Every episode of the season that is out today has been watched through (core seasonWatched): the tick on a
    /// season in a list. One not out yet doesn't hold it back, and a season with nothing out has none.
    /// <paramref name="seen"/> is in percent.
    /// </summary>
    public static bool SeasonWatched(IEnumerable<Episode> episodes, int season, IReadOnlyDictionary<string, double> seen)
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var out_ = episodes.Where(e => e.Season == season && (string.IsNullOrWhiteSpace(e.Released) || string.CompareOrdinal(e.Released.Length > 10 ? e.Released[..10] : e.Released, today) <= 0)).ToList();
        return out_.Count > 0 && out_.All(e => seen.GetValueOrDefault(e.Id) >= EpisodeLinks.Watched);
    }

    /// <summary>When each was asked for: an app left open for days kept its first day's answers.</summary>
    static readonly ConcurrentDictionary<string, (long At, Task<object?> Task)> Cache = new();
    static readonly TimeSpan Ttl = TimeSpan.FromDays(1);
    const string StorePrefix = "meta4-";
    /// <summary>TMDB's terms: nothing of theirs is kept longer than six months.</summary>
    static readonly Task OldGone = Task.Run(() => Store.RemovePrefix("meta", days: 180));

    sealed record Stored<T>(long At, T Value);

    /// <summary>Memory cache over a disk cache over the network; a stale copy beats an error.</summary>
    static async Task<T> Remember<T>(string key, Func<Task<T>> fetcher, TimeSpan? keep = null)
    {
        var storeKey = StorePrefix + key;
        var stored = Store.Load<Stored<T>?>(storeKey, null);
        if (stored is not null && Store.Now - stored.At < (keep ?? Ttl).TotalMilliseconds) return stored.Value;
        try
        {
            var value = await fetcher();
            try { Store.Save(storeKey, new Stored<T>(Store.Now, value)); } catch { }
            return value;
        }
        catch when (stored is not null)
        {
            return stored.Value;
        }
    }

    /// <summary>What <see cref="Remember"/> has once it is too old to be the answer by itself; default when it is not, or there is none.</summary>
    static T? Outdated<T>(string key) => Store.Load<Stored<T>?>(StorePrefix + key, null) is { } stored && Store.Now - stored.At >= Ttl.TotalMilliseconds ? stored.Value : default;

    static Task<T> Once<T>(string key, Func<Task<T>> make, T onError)
    {
        if (Cache.TryGetValue(key, out var had) && Store.Now - had.At >= Ttl.TotalMilliseconds) Cache.TryRemove(new(key, had));
        return Cache.GetOrAdd(key, _ => (Store.Now, Wrap())).Task.ContinueWith(t => t.Result is T v ? v : onError, TaskScheduler.Default);

        async Task<object?> Wrap()
        {
            // Off the caller's thread, the window's: a chart alone is megabytes of JSON to read, and froze it.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            try
            {
                return await make();
            }
            catch
            {
                // A miss must not be cached as permanent — a dropped connection deserves another go.
                Cache.TryRemove(key, out _);
                return onError;
            }
        }
    }

    public static void ClearCache()
    {
        Cache.Clear();
        Settled.Clear();
        Store.RemovePrefix("meta");
        KeptAnswers.Clear();
    }

    /// <summary>src/lib/meta.ts — how a shelf can be ordered; "Popular" is the order it arrived in.</summary>
    public static readonly (string Key, string Label)[] Sorts =
    {
        ("popular", "Popular"), ("rating", "Top rated"), ("year", "Newest"), ("title", "A–Z"),
    };

    /// <summary>
    /// Order a shelf. A title missing the field being sorted on goes last rather than counting
    /// as zero — unrated is unknown, not bad — and those keep the catalogue's own order.
    /// </summary>
    public static List<Title> SortTitles(IReadOnlyList<Title> titles, string sort)
    {
        static double? Number(string? value) =>
            double.TryParse(value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
        // "2019–2022", "2023–": by the year it began.
        Func<Title, double?> by = sort == "rating" ? t => Number(t.Rating) : t => Number(t.Year is { Length: > 4 } y ? y[..4] : t.Year);
        return sort switch
        {
            "title" => titles.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            "rating" or "year" => titles.OrderBy(t => by(t) is null).ThenByDescending(by).ToList(),
            _ => titles.ToList(),
        };
    }

    public static List<Title> UniqueById(IEnumerable<Title> titles)
    {
        var seen = new HashSet<string>();
        return titles.Where(t => !string.IsNullOrEmpty(t.Imdb) && seen.Add(t.Imdb)).ToList();
    }

    /// <summary>
    /// A title's full entry: from the viewer's meta addons first, in their order and by the types they
    /// list for the id, so an addon's own ids ("kitsu:…", a channel's) open too; Cinemeta for an IMDb id
    /// none of them knows.
    /// </summary>
    public static Task<Title?> LoadTitle(string imdb, string kind) =>
        // "title2": what was kept under "title" may be a stub film for a series (see FromAddons).
        Once<Title?>($"title2-{kind}-{imdb}", () => Remember($"title2-{kind}-{imdb}", async () =>
        {
            if (await FromAddons(imdb, kind) is { } mine) return mine;
            if (!imdb.StartsWith("tt")) return null;
            using var res = await Net.Send($"{Base}/{(kind == "tv" ? "series" : "movie")}/{imdb}.json");
            // Busy or broken is not "no such title", which is kept a day: thrown, it is asked again next time.
            if ((int)res.StatusCode is 429 or >= 500) throw new System.Net.Http.HttpRequestException($"Cinemeta returned {(int)res.StatusCode}");
            if (!res.IsSuccessStatusCode) return null;
            var body = JsonNode.Parse(await res.Content.ReadAsStringAsync());
            var meta = body?["meta"] as JsonObject ?? new JsonObject();
            meta["imdb_id"] = imdb;
            // Cinemeta lists some series it has nothing for (Air Crash Investigation is "{}"): the page had no episodes to choose.
            if (kind == "tv" && ToEpisodes(meta["videos"] as JsonArray).Count == 0)
            {
                try { await Tmdb.FillSeries(meta, imdb); }
                // With nothing from Cinemeta either it is thrown on, and asked again next time.
                catch (Exception e) when (meta["name"] is not null && e is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException)
                {
                    Log.Warn("meta", $"no episodes for {imdb}: {e.Message}");
                }
            }
            if (meta["name"] is null) return null;
            var title = ToTitles(new JsonArray(meta.DeepClone()), kind, true).FirstOrDefault();
            return title is { NumberedThrough: true } ? await WithStills(title) : title;
        }), null);

    /// <summary>The same for a page: what was kept, too old as it is, goes to <paramref name="old"/> while it is asked for again.</summary>
    public static async Task<Title?> LoadTitle(string imdb, string kind, Action<Title> old)
    {
        var asked = LoadTitle(imdb, kind);
        if (!asked.IsCompleted && await Task.Run(() => Outdated<Title?>($"title2-{kind}-{imdb}")) is { } kept && !asked.IsCompleted) old(kept);
        return await asked;
    }

    /// <summary>A row as it was kept, too old for <see cref="LoadCatalog"/> to answer with; null when it isn't.</summary>
    public static async Task<List<Title>?> OutdatedCatalog(string kind, string? genre) =>
        await Task.Run(() => Outdated<List<Title>>($"pool-shelf-{kind}-{genre}")) is { Count: > 0 } kept ? UniqueById(kept) : null;

    /// <summary>Just a film's genres, for <see cref="WatchOrders.Tag"/>: no addons asked, and nothing built or kept but the names.</summary>
    public static async Task<List<string>> GenresOf(string imdb)
    {
        try
        {
            using var res = await Net.Send($"{Base}/movie/{imdb}.json");
            var meta = JsonNode.Parse(await res.Content.ReadAsStringAsync())?["meta"];
            return ((meta?["genre"] ?? meta?["genres"]) as JsonArray)?.Select(g => S(g)).OfType<string>().ToList() ?? new();
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return new();
        }
    }

    /// <summary>A page of cards asks for all of its scores together: a few at a time.</summary>
    static readonly SemaphoreSlim Rating = new(4);

    /// <summary>Just a title's IMDb score, for a card or a filter whose list came without one (core Meta.ratingOf). Null when IMDb has none.</summary>
    public static Task<string?> RatingOf(string imdb, string kind) => Once<string?>($"rating-{imdb}", () => Remember<string?>($"rating-{imdb}", async () =>
    {
        await Rating.WaitAsync();
        try
        {
            using var res = await Net.Send($"{Base}/{(kind == "tv" ? "series" : "movie")}/{imdb}.json", quiet: true);
            // Busy or broken is not "no score": thrown, it is asked again next time.
            if ((int)res.StatusCode is 429 or >= 500) throw new System.Net.Http.HttpRequestException($"Cinemeta returned {(int)res.StatusCode}");
            return res.IsSuccessStatusCode ? S(JsonNode.Parse(await res.Content.ReadAsStringAsync())?["meta"]?["imdbRating"]) : null;
        }
        finally { Rating.Release(); }
    }), null);

    static async Task<Title?> FromAddons(string id, string kind)
    {
        var first = kind == "tv" ? "series" : "movie";
        foreach (var a in Addons.List)
            foreach (var type in a.MetaTypes(id, first))
            {
                JsonObject? meta;
                try { meta = (await a.Get("meta", type, id))?["meta"] as JsonObject; }
                catch { continue; }
                if (meta is null) continue;
                // Kept under the id it was asked by: History, My List and the page all know it so.
                meta["imdb_id"] = id;
                var real = S(meta["type"]) ?? type;
                if (ToTitles(new JsonArray(meta.DeepClone()), Addons.KindOfType(real), true, true, real).FirstOrDefault() is not { } t) continue;
                // A series asked for comes back only as a series with its episodes: an addon that wouldn't answer it
                // as one, asked again as a film, gave a stub film of the same id, and the page had no seasons.
                var series = t.Kind == "tv";
                if ((kind == "tv" && !series) || (series && t.Episodes.Count == 0)) continue;
                return t;
            }
        return null;
    }

    /// <summary>Every addon catalogue that takes a search, at once; one failing is normal.</summary>
    public static async Task<List<Title>> SearchAddons(string query)
    {
        var jobs = Addons.Searchable().Select(async x =>
        {
            try
            {
                var body = await Net.Json($"{x.Addon.Url}/catalog/{x.Catalog.Type}/{Uri.EscapeDataString(x.Catalog.Id)}/search={Uri.EscapeDataString(query)}.json", default, true);
                return body?["metas"] is JsonArray metas ? ToTitles(metas, Addons.KindOfType(x.Catalog.Type), anyId: true, type: x.Catalog.Type) : new List<Title>();
            }
            catch
            {
                return new List<Title>();
            }
        });
        return (await Task.WhenAll(jobs)).SelectMany(t => t).ToList();
    }

    /// <summary>
    /// Long anime: Cinemeta's episode stills are mostly 404s, TVmaze has nearly every one.
    /// TVmaze counts seasons by year and recaps as episodes, so they pair up by air date
    /// (a day either way: Cinemeta's is UTC, TVmaze's local) — 1165 of One Piece's 1179.
    /// </summary>
    static async Task<Title> WithStills(Title t)
    {
        try
        {
            if ((await Net.Json($"https://api.tvmaze.com/lookup/shows?imdb={t.Imdb}", quiet: true))?["id"] is not JsonValue id) return t;
            var byDay = ((await Net.Json($"https://api.tvmaze.com/shows/{id}/episodes", quiet: true)) as JsonArray ?? new JsonArray())
                .Where(o => S(o?["airdate"]) is not null && S(o?["image"]?["medium"]) is not null)
                .GroupBy(o => S(o!["airdate"])!, o => S(o!["image"]!["medium"])!)
                .ToDictionary(g => g.Key, g => new Queue<string>(g));
            string? Take(DateTime day) =>
                byDay.TryGetValue(day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), out var q) && q.Count > 0 ? q.Dequeue() : null;
            var episodes = new List<Episode>();
            foreach (var e in t.Episodes)
            {
                var aired = e.Season > 0 && e.Released is { Length: >= 10 } r &&
                            DateTime.TryParseExact(r[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
                    ? d : (DateTime?)null;
                var still = aired is { } a ? Take(a) ?? Take(a.AddDays(1)) ?? Take(a.AddDays(-1)) : null;
                episodes.Add(still is null ? e : e with { Thumbnail = still });
            }
            return t with { Episodes = episodes };
        }
        catch
        {
            return t;
        }
    }

    /// <summary>
    /// Every regular episode's number through the show, in one pass — <see cref="AbsoluteNumber"/>
    /// for the lot, for the episode list of a show a thousand episodes long.
    /// </summary>
    public static List<(Episode Episode, int Number)> AbsoluteNumbers(IEnumerable<Episode> episodes)
    {
        var last = 0;
        var @out = new List<(Episode, int)>();
        foreach (var season in episodes.Where(e => e.Season > 0 && e.Number > 0).GroupBy(e => e.Season).OrderBy(g => g.Key))
        {
            var list = season.ToList();
            var offset = list.Min(e => e.Number) > last ? 0 : last;
            last = Math.Max(last, offset + list.Max(e => e.Number));
            @out.AddRange(list.Select(e => (e, offset + e.Number)));
        }
        return @out;
    }

    /// <summary>
    /// Cast photos by name, from Wikipedia (Cinemeta has names only). One request for the
    /// whole cast. A name that isn't clearly a performer's page (a disambiguation, or another
    /// person with that name) gets no photo, and keeps its initials.
    /// </summary>
    public static Task<Dictionary<string, string>> CastPhotos(string imdb, IReadOnlyList<string> names) =>
        Once($"cast-{imdb}", () => Remember($"cast-{imdb}", async () =>
        {
            var photos = new Dictionary<string, string>();
            if (names.Count == 0) return photos;
            var titles = Uri.EscapeDataString(string.Join("|", names.Take(50)));
            var body = await Net.Json($"https://en.wikipedia.org/w/api.php?action=query&format=json&redirects=1&prop=pageimages|description&pithumbsize=200&titles={titles}", quiet: true);
            var query = body?["query"];
            Dictionary<string, string> Map(string key) => (query?[key] as JsonArray)?
                .Where(n => S(n?["from"]) is not null && S(n?["to"]) is not null)
                .GroupBy(n => S(n!["from"])!).ToDictionary(g => g.Key, g => S(g.First()!["to"])!) ?? new();
            var normalized = Map("normalized");
            var redirects = Map("redirects");
            var pages = (query?["pages"] as JsonObject)?.Select(p => p.Value).Where(p => S(p?["title"]) is not null)
                .GroupBy(p => S(p!["title"])!).ToDictionary(g => g.Key, g => g.First()!) ?? new();
            foreach (var name in names)
            {
                var title = normalized.GetValueOrDefault(name, name);
                title = redirects.GetValueOrDefault(title, title);
                if (pages.GetValueOrDefault(title) is not { } page) continue;
                if (!Regex.IsMatch(S(page["description"]) ?? "", @"\b(actor|actress|comedian|performer|voice|entertainer|singer|rapper|model|filmmaker|director|presenter|personality|wrestler)\b", RegexOptions.IgnoreCase)) continue;
                if (S(page["thumbnail"]?["source"]) is { } url) photos[name] = url;
            }
            return photos;
        }), new Dictionary<string, string>());

    static readonly ConcurrentDictionary<string, List<Title>> Settled = new();

    public static List<Title>? PeekCatalog(string kind, string? genre) =>
        Settled.TryGetValue($"shelf-{kind}-{genre}", out var v) ? v : null;

    /// <summary>A <paramref name="genre"/> starting <see cref="Addons.ShelfPrefix"/> is one of the viewer's addons' catalogues or media servers' libraries, by <see cref="Addons.Shelves"/>' key.</summary>
    public static Task<List<Title>> LoadCatalog(string kind, string? genre = null)
    {
        var key = $"shelf-{kind}-{genre}";
        if (genre?.StartsWith(Addons.ShelfPrefix) == true)
            return Once(key, async () =>
            {
                var titles = await Remember("pool-" + key, () => AddonShelf(genre));
                Settled[key] = titles;
                return titles;
            }, new List<Title>());
        if (genre == TrendingShelf) return Trending(kind, key);
        var type = kind == "tv" ? "series" : "movie";
        // Cinemeta pages by 50: top/genre=Action&skip=50.json, or top/skip=50.json without a genre.
        string Page(int skip)
        {
            var extras = new[] { genre is null ? null : "genre=" + Uri.EscapeDataString(genre), skip > 0 ? $"skip={skip}" : null }.Where(e => e is not null);
            var extra = string.Join("&", extras);
            return $"{Catalog}/{type}/top{(extra.Length > 0 ? "/" + extra : "")}.json";
        }
        return Once(key, async () =>
        {
            // Three pages (150 titles) so the day's picks have something to rotate through.
            var all = await Remember("pool-" + key, async () =>
            {
                var pages = genre == AnimeGenre ? new[] { Anime } : new[] { Page(0), Page(50), Page(100) };
                var bodies = await Task.WhenAll(pages.Select(async page => { try { return await Net.Json(page); } catch { return null; } }));
                var titles = bodies.SelectMany(b => b?["metas"] is JsonArray metas ? ToTitles(metas, kind) : new List<Title>()).ToList();
                if (titles.Count == 0) throw new InvalidOperationException("empty shelf");
                return titles;
            });
            var titles = UniqueById(all);
            if (titles.Count == 0) throw new InvalidOperationException("empty shelf");
            Settled[key] = titles;
            return titles;
        }, new List<Title>());
    }

    static async Task<List<Title>> AddonShelf(string genre)
    {
        if (MediaServers.Shelf(genre) is var (server, library)) return await MediaServers.Newest(server, library);
        var (addon, list) = Addons.Shelf(genre) ?? throw new InvalidOperationException("addon gone");
        var body = await Net.Json($"{addon.Url}/catalog/{list.Type}/{Uri.EscapeDataString(list.Id)}.json", default, true);
        var found = body?["metas"] is JsonArray metas ? ToTitles(metas, Addons.KindOfType(list.Type), anyId: true, type: list.Type) : new List<Title>();
        if (found.Count == 0) throw new InvalidOperationException("empty shelf");
        return found;
    }

    /// <summary>An addon's list can be of what came out in the last hour: kept a day, it looked as if it never changed.</summary>
    static readonly TimeSpan RenewAfter = TimeSpan.FromMinutes(20);

    /// <summary>How often Home, while it is on screen, looks whether an addon's row is old enough to be asked for again.</summary>
    public static readonly TimeSpan RenewLook = TimeSpan.FromMinutes(5);

    /// <summary>
    /// An addon's or a media server's row as it is now, asked for again once it is 20 minutes old; as it was if that fails,
    /// and null when there is nothing. <see cref="LoadCatalog"/> still answers with the day's copy, so a row is up at once
    /// and this then puts right what changed.
    /// </summary>
    public static Task<List<Title>?> Renewed(string kind, string genre) => Task.Run(async () =>
    {
        var key = $"shelf-{kind}-{genre}";
        try
        {
            var titles = await Remember("pool-" + key, () => AddonShelf(genre), RenewAfter);
            // What was loaded before answers from memory for as long as the app runs.
            Cache.TryRemove(key, out _);
            return Settled[key] = titles;
        }
        catch { return PeekCatalog(kind, genre); }
    });

    static async Task<List<Title>> Trending(string kind, string key)
    {
        var titles = await Once(key, async () =>
        {
            var found = await Remember("pool-" + key, async () =>
                UniqueById(await Tmdb.Trending(kind)) is { Count: > 0 } week ? week : throw new InvalidOperationException("no trending"));
            Settled[key] = found;
            return found;
        }, new List<Title>());
        return titles.Count > 0 ? titles : await LoadCatalog(kind);
    }

    /// <summary>One from each list in turn, each title once: no list crowds out the others.</summary>
    public static List<Title> Interleave(IReadOnlyList<List<Title>> lists)
    {
        var turns = new List<Title>();
        for (var i = 0; i < (lists.Count == 0 ? 0 : lists.Max(l => l.Count)); i++)
            foreach (var list in lists)
                if (i < list.Count) turns.Add(list[i]);
        return UniqueById(turns);
    }

    /// <summary>A chart over several genres: each gets its share of the places, then they rank by rating together.</summary>
    public static List<Title> MixTop(IReadOnlyList<List<Title>> lists, int size) =>
        Interleave(lists).Take(size).OrderByDescending(t => t.Score).ToList();

    public static List<Title>? PeekTop(string kind, string? genre) => PeekCatalog(kind, "top:" + genre);

    /// <summary>
    /// IMDb's best of a genre (core Meta.topRated). Cinemeta has no list by rating (its imdbRating catalogue is new
    /// releases), so this reads well down the popular list and ranks that: being popular rules out a 9.8 from forty votes.
    /// </summary>
    public static Task<List<Title>> LoadTop(string kind, string? genre = null)
    {
        var key = $"shelf-{kind}-top:{genre}";
        var type = kind == "tv" ? "series" : "movie";
        var named = genre == AnimeGenre ? "Animation" : genre;
        var pages = genre == AnimeGenre && kind == "tv"
            ? Enumerable.Range(0, 5).Select(i => $"{AnimeTop}/skip={i * 20}.json")
            : Enumerable.Range(0, TopPages).Select(i => $"{Catalog}/{type}/top/{(named is null ? "" : $"genre={Uri.EscapeDataString(named)}&")}skip={i * 50}.json");
        return Once(key, async () =>
        {
            var titles = await Remember("pool-" + key, async () =>
            {
                var bodies = await Task.WhenAll(pages.Select(async page => { try { return await Net.Json(page, default, true); } catch { return null; } }));
                var found = UniqueById(bodies.SelectMany(b => b?["metas"] is JsonArray metas ? ToTitles(metas, kind) : new List<Title>()))
                    .Where(t => t.Score is not null).OrderByDescending(t => t.Score).Take(TopSize).ToList();
                if (found.Count == 0) throw new InvalidOperationException("no top list");
                return found;
            });
            Settled[key] = titles;
            return titles;
        }, new List<Title>());
    }

    /// <summary>What <see cref="PressMe"/> picks from (core Meta.pool): a few hundred of the most popular of a kind and genre, whatever they are rated. Deep looks twice as far down: few have several genres at once. Kept while the app runs.</summary>
    public static async Task<List<Title>> LoadPool(string kind, string? genre, bool deep = false)
    {
        var key = $"press-{kind}-{genre}-{deep}";
        if (Settled.TryGetValue(key, out var kept)) return kept;
        var named = genre is null ? "" : $"genre={Uri.EscapeDataString(genre)}&";
        var pages = kind == PressMe.Anime
            ? Enumerable.Range(0, 10).Select(i => $"{AnimePopular}/{named}skip={i * 20}.json")
            : Enumerable.Range(0, deep ? 2 * TopPages : TopPages).Select(i => $"{Catalog}/{(kind == "tv" ? "series" : "movie")}/top/{named}skip={i * 50}.json");
        var bodies = await Task.WhenAll(pages.Select(async page => { try { return await Net.Json(page, default, true); } catch { return null; } }));
        var titles = UniqueById(bodies.SelectMany(b => b?["metas"] is JsonArray metas ? ToTitles(metas, kind == PressMe.Anime ? "tv" : kind) : new List<Title>()));
        if (titles.Count > 0) Settled[key] = titles;
        return titles;
    }

    /// <summary>The chart for several genres at once; none is all of them.</summary>
    public static async Task<List<Title>> TopOf(string kind, IReadOnlyList<string> genres) =>
        genres.Count == 0 ? await LoadTop(kind) : MixTop(await Task.WhenAll(genres.Select(g => LoadTop(kind, g))), TopSize);

    /// <summary>How far down Cinemeta's popular lists <see cref="PopularIds"/> reads: 50 to a page.</summary>
    public const int PopularPages = 4;

    /// <summary>
    /// Cinemeta's most popular films or series, most popular first, as IMDb ids (tv/core Meta.popularIds): what
    /// search ranks by, so one wanted by everyone outranks one that only shares its name. Kept a day; a page that
    /// fails just leaves its titles out.
    /// </summary>
    public static Task<List<string>> PopularIds(string kind)
    {
        var key = $"popular-ids-{kind}";
        var type = kind == "tv" ? "series" : "movie";
        return Once(key, () => Remember(key, async () =>
        {
            var bodies = await Task.WhenAll(Enumerable.Range(0, PopularPages).Select(async page =>
            {
                try { return await Net.Json($"{Catalog}/{type}/top/skip={page * 50}.json", default, true); }
                catch { return null; }
            }));
            var ids = bodies.SelectMany(b => (b?["metas"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                .Select(m => (m["imdb_id"] ?? m["id"])?.GetValue<string>()).Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).Distinct().ToList();
            if (ids.Count == 0) throw new InvalidOperationException("no popular titles");
            return ids;
        }), new List<string>());
    }

    static string Bare(string s)
    {
        var n = System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", " ").Trim();
        return n.StartsWith("the ") ? n[4..] : n;
    }

    /// <summary>
    /// Search results, most wanted first (tv/core rankSearch). Each list comes in Cinemeta's own order, roughly by
    /// popularity, but a film's place and a series' place say nothing about each other. So each title scores its
    /// place in its own list (an addon's after Cinemeta's); less for being on Cinemeta's popular lists, by how high —
    /// the strongest pull, and the same for a film and a series; and less for naming what was typed, most for the
    /// whole name, a little more when the name doesn't hold it at all. Lowest first; ties keep films and series
    /// alternating. Calibration knobs, all of them.
    /// </summary>
    public static List<Title> RankSearch(string query, IReadOnlyList<Title> films, IReadOnlyList<Title> series, IReadOnlyList<Title> addons, IReadOnlyList<string> popularFilms, IReadOnlyList<string> popularSeries)
    {
        var q = Bare(query);
        var popular = new Dictionary<string, int>();
        for (var i = 0; i < popularFilms.Count; i++) popular.TryAdd(popularFilms[i], i);
        for (var i = 0; i < popularSeries.Count; i++) popular[popularSeries[i]] = popular.TryGetValue(popularSeries[i], out var at) ? Math.Min(at, i) : i;
        double reach = PopularPages * 50;
        double Score(Title t, int place)
        {
            var name = Bare(t.Name);
            var match = q.Length == 0 ? 0
                : name == q ? -3
                : name.StartsWith(q) ? -1
                : $" {name} ".Contains($" {q} ") ? 0
                : name.Contains(q) ? 0.5
                : 1.5;
            var pull = popular.TryGetValue(t.Imdb, out var p) ? -10 * (1 - p / reach) : 0;
            return place + match + pull;
        }
        // Films and series alternate, then the addons: the order ties fall back to.
        var order = new List<(Title T, int Place)>();
        for (var i = 0; i < Math.Max(films.Count, series.Count); i++)
        {
            if (i < films.Count) order.Add((films[i], i));
            if (i < series.Count) order.Add((series[i], i));
        }
        for (var i = 0; i < addons.Count; i++) order.Add((addons[i], i + 3));
        return order.DistinctBy(x => x.T.Imdb)
            .Select((x, at) => (x.T, Score: Score(x.T, x.Place), At: at))
            .OrderBy(x => x.Score).ThenBy(x => x.At)
            .Select(x => x.T).ToList();
    }

    public static Task<List<Title>> SearchTitles(string query, string kind)
    {
        var type = kind == "tv" ? "series" : "movie";
        return Once($"find-{kind}-{query.ToLowerInvariant()}", async () =>
        {
            var body = await Net.Json($"{SearchUrl}/{type}/top/search={Uri.EscapeDataString(query)}.json");
            return body?["metas"] is JsonArray metas ? ToTitles(metas, kind) : new List<Title>();
        }, new List<Title>());
    }

    /// <summary>What a set of watched titles is mostly made of, most-watched first.</summary>
    public static List<(string Genre, string Kind)> TopGenres(IEnumerable<Title> titles, int limit = 3)
    {
        var tally = new List<(string Genre, int Seen, int Films)>();
        foreach (var title in titles)
        {
            foreach (var genre in title.Genres)
            {
                var i = tally.FindIndex(x => x.Genre == genre);
                if (i < 0) tally.Add((genre, 1, title.Kind == "movie" ? 1 : 0));
                else tally[i] = (genre, tally[i].Seen + 1, tally[i].Films + (title.Kind == "movie" ? 1 : 0));
            }
        }
        return tally.OrderByDescending(x => x.Seen).Take(limit)
            .Select(x => (x.Genre, x.Films * 2 >= x.Seen ? "movie" : "tv")).ToList();
    }

    /// <summary>Genre → 0..1: how much of what you watch is that genre, the most-watched at 1.</summary>
    public static async Task<Dictionary<string, double>> Taste(IEnumerable<(string Imdb, string Kind)> seen)
    {
        var titles = await Task.WhenAll(seen.Select(s => LoadTitle(s.Imdb, s.Kind)));
        var counts = titles.Where(t => t is not null).SelectMany(t => t!.Genres).GroupBy(g => g).ToDictionary(g => g.Key, g => (double)g.Count());
        var most = counts.Count > 0 ? counts.Values.Max() : 1;
        return counts.ToDictionary(kv => kv.Key, kv => kv.Value / most);
    }

    public static async Task<List<(string Genre, string Kind)>> WatchedGenres(IEnumerable<(string Imdb, string Kind)> seen, int limit = 3)
    {
        var titles = await Task.WhenAll(seen.Select(s => LoadTitle(s.Imdb, s.Kind)));
        return TopGenres(titles.Where(t => t is not null)!, limit);
    }

    static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", " ").Trim();

    /// <summary>The candidate that is actually the thing asked for, or nothing.</summary>
    public static Title? BestMatch(IEnumerable<Title> titles, string query, string? year)
    {
        var want = Norm(query);
        if (want.Length == 0) return null;
        var words = want.Split(' ');
        (Title Title, int Score)? best = null;
        foreach (var title in titles)
        {
            var got = Norm(title.Name);
            int score;
            if (got == want) score = 100;
            else if (got.StartsWith(want)) score = 60;
            else if (words.All(w => got.Split(' ').Contains(w))) score = 45;
            else continue;
            if (year is not null && title.Kind == "movie" && title.Year is { Length: >= 4 })
                score += title.Year[..4] == year ? 25 : -30;
            if (best is null || score > best.Value.Score) best = (title, score);
        }
        return best is { Score: >= 45 } ? best.Value.Title : null;
    }

    /// <summary>What a torrent actually is, from its name alone. Null rather than a guess.</summary>
    public static async Task<Title?> ResolveTitle(string releaseName)
    {
        var query = TitleText.SearchableName(releaseName);
        if (query.Length < 2) return null;
        var year = TitleText.YearOf(releaseName);
        var kind = TitleText.IsSeries(releaseName) ? "tv" : "movie";
        var likely = SearchTitles(query, kind);
        var other = SearchTitles(query, kind == "tv" ? "movie" : "tv");
        return BestMatch(await likely, query, year) ?? BestMatch(await other, query, year);
    }

    static string? S(JsonNode? n)
    {
        if (n is null) return null;
        var s = n is JsonValue v && v.TryGetValue<string>(out var str) ? str : n.ToString();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    /// <summary>
    /// Two shapes in the wild: trailerStreams on newer records, trailers (with clips mixed in) on older ones.
    /// Only what looks like a video's id: it goes into a web address, and an addon may say anything.
    /// </summary>
    static string? TrailerOf(JsonNode m)
    {
        var id = S(m["trailer"])
            ?? (m["trailerStreams"] as JsonArray)?.Select(t => S(t?["ytId"])).FirstOrDefault(t => t is not null)
            ?? S((m["trailers"] as JsonArray)?.FirstOrDefault(t => S(t?["type"]) == "Trailer")?["source"]);
        return id is not null && Regex.IsMatch(id, @"^[\w-]{6,20}$") ? id : null;
    }

    /// <summary>
    /// Rows without art are unusable on a shelf. One row per id. Episodes only from /meta.
    /// Cinemeta's own lists keep IMDb ids only; an addon's (<paramref name="anyId"/>) are whatever it uses.
    /// </summary>
    public static List<Title> ToTitles(JsonArray metas, string kind, bool withEpisodes = false, bool anyId = false, string? type = null)
    {
        var seen = new HashSet<string>();
        var @out = new List<Title>();
        foreach (var m in metas)
        {
            if (m is null || (S(m["poster"]) is null && !withEpisodes)) continue;
            var id = S(m["imdb_id"]) ?? S(m["id"]) ?? "";
            if (id.Length == 0 || (!anyId && !Regex.IsMatch(id, @"^tt\d+$")) || !seen.Add(id)) continue;
            var genres = (m["genre"] ?? m["genres"]) as JsonArray;
            var stremioType = S(m["type"]) ?? type ?? (kind == "movie" ? "movie" : "series");
            var name = S(m["name"]) ?? "";
            var episodes = withEpisodes ? ToEpisodes(m["videos"] as JsonArray) : new();
            // A type of an addon's own with no videos plays its own id, as one "episode".
            if (withEpisodes && episodes.Count == 0 && kind == "tv" && stremioType != "series")
                episodes.Add(new Episode { Id = id, Season = 1, Number = 1, Name = name });
            @out.Add(new Title
            {
                Imdb = id,
                Kind = kind,
                Type = stremioType,
                Name = name,
                Year = S(m["year"]) ?? S(m["releaseInfo"]) ?? (S(m["released"]) is { Length: >= 4 } r ? r[..4] : null),
                Rating = S(m["imdbRating"]),
                Genres = genres?.Select(g => S(g) ?? "").Where(g => g.Length > 0).ToList() ?? new(),
                Poster = S(m["poster"]),
                Plot = S(m["description"]),
                Cast = (m["cast"] as JsonArray)?.Select(c => S(c) ?? "").Where(c => c.Length > 0).ToList() ?? new(),
                Directors = (m["director"] as JsonArray)?.Select(c => S(c) ?? "").Where(c => c.Length > 0).ToList() ?? new(),
                Awards = S(m["awards"]),
                Backdrop = S(m["background"]),
                Logo = S(m["logo"]),
                Runtime = S(m["runtime"]),
                Trailer = TrailerOf(m),
                Released = S(m["released"]),
                Episodes = episodes,
            });
        }
        return @out;
    }

    /// <summary>
    /// The episode's number counted straight through the show, the way anime is
    /// released: Jujutsu Kaisen S2E5 is "- 29". Specials (and an "episode 0" inside a season)
    /// don't count. A season whose numbers already carry on past the last one's (S21 starting
    /// at 892) is taken as is.
    /// A season starting over at 1 carries on from the highest number reached before it, not
    /// from how many entries came before: the metadata of a thousand-episode show lists an
    /// episode twice here and skips one there, and counting entries put every later episode
    /// one off ("1001" fetched 1002).
    /// </summary>
    public static int? AbsoluteNumber(IEnumerable<Episode> episodes, int season, int number)
    {
        if (season <= 0 || number <= 0) return null;
        var regular = episodes.Where(e => e.Season > 0 && e.Season <= season && e.Number > 0).ToList();
        if (!regular.Any(e => e.Season == season)) return null;
        var last = 0;
        foreach (var inSeason in regular.GroupBy(e => e.Season).OrderBy(g => g.Key))
        {
            var offset = inSeason.Min(e => e.Number) > last ? 0 : last;
            if (inSeason.Key == season) return offset + number;
            last = Math.Max(last, offset + inSeason.Max(e => e.Number));
        }
        return null;
    }

    /// <summary>
    /// Which episode of <paramref name="list"/> a file is: by SxxEyy; else "- 05" in a
    /// folder labelled with one season is that season's fifth; else the running number.
    /// </summary>
    public static int IndexOfEpisode(List<Episode> list, string fileName, string path)
    {
        int i;
        if (Search.ParseEpisode(fileName) is { } at && (i = list.FindIndex(e => e.Season == at.Season && e.Number == at.Episode)) >= 0) return i;
        if ((Search.ParseAbsolute(fileName) ?? Search.ParseEpisode(fileName)?.Episode) is not int n) return -1;
        // "Show S2 - 05" — or "- 05" in a "Show Season 2" folder — is the fifth of season 2 ("S2 - 05" alone reads as seasons 2 to 5).
        var folder = path.Length > fileName.Length && path.EndsWith(fileName) ? path[..^fileName.Length] : path;
        if ((Search.SeasonSaid(fileName) ?? Search.SeasonSaid(folder)) is int season && (i = list.FindIndex(e => e.Season == season && e.Number == n)) >= 0) return i;
        // One pass: numbered episode by episode, a show of a thousand took a million steps per file.
        return AbsoluteNumbers(list).FirstOrDefault(e => e.Number == n).Episode is { } run ? list.IndexOf(run) : -1;
    }

    /// <summary>
    /// Broadcast order. Season 0 (specials) keeps its own group. A channel's videos carry no
    /// numbers: they become one season, numbered in the addon's own order.
    /// </summary>
    public static List<Episode> ToEpisodes(JsonArray? videos)
    {
        if (videos is null) return new();
        if (!videos.Any(v => v is not null && int.TryParse(S(v["season"]), out var s) && s >= 0 && int.TryParse(S(v["episode"]), out _)))
            return videos.Where(v => S(v?["id"]) is not null).Select((v, i) => new Episode
            {
                Id = S(v!["id"])!,
                Season = 1,
                Number = i + 1,
                Name = S(v["title"]) ?? S(v["name"]) ?? $"Video {i + 1}",
                Overview = S(v["overview"]) ?? S(v["description"]),
                Thumbnail = S(v["thumbnail"]),
                Released = S(v["released"]),
            }).ToList();
        var @out = new List<Episode>();
        foreach (var v in videos)
        {
            if (v is null || !int.TryParse(S(v["season"]), out var season) || !int.TryParse(S(v["episode"]), out var episode)) continue;
            @out.Add(new Episode
            {
                Id = S(v["id"]) ?? $"{season}:{episode}",
                Season = season,
                Number = episode,
                Name = S(v["name"]) ?? $"Episode {episode}",
                Overview = S(v["overview"]) ?? S(v["description"]),
                Thumbnail = S(v["thumbnail"]),
                Released = S(v["released"]),
            });
        }
        return SeasonsFromOne(@out.OrderBy(e => e.Season).ThenBy(e => e.Number).ToList());
    }

    /// <summary>
    /// A series' videos in Stremio's order, for <see cref="StremioWatched"/>: Cinemeta's own, not a page's. A copy up to a
    /// week old does while it <paramref name="fits"/>; else it is asked for again, an hour apart. Throws when it can't be had.
    /// </summary>
    public static async Task<List<StremioVideo>> StremioVideos(string imdb, Func<List<StremioVideo>, bool> fits)
    {
        Task<List<StremioVideo>> Within(TimeSpan keep) => Remember($"videos-{imdb}", async () =>
        {
            using var res = await Net.Send($"{Base}/series/{imdb}.json", default, true).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            return StremioWatched.Videos(JsonNode.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false))?["meta"]?["videos"] as JsonArray);
        }, keep);
        var had = await Within(7 * Ttl).ConfigureAwait(false);
        return fits(had) ? had : await Within(TimeSpan.FromHours(1)).ConfigureAwait(false);
    }

    /// <summary>
    /// Cinemeta numbers some shows' seasons by year (Megastructures' 2004, MythBusters' 2003), where releases and addons
    /// count from 1: no source was ever found for them. An addon's own ids are its own to number.
    /// </summary>
    static List<Episode> SeasonsFromOne(List<Episode> episodes)
    {
        var years = episodes.Select(e => e.Season).Where(s => s > 0).Distinct().ToList();
        if (years.Count == 0 || years.Any(y => y < 1900) || !episodes.All(e => System.Text.RegularExpressions.Regex.IsMatch(e.Id, @"^tt\d+:\d+:\d+$"))) return episodes;
        return episodes.Select(e =>
        {
            if (e.Season == 0) return e;
            var n = years.IndexOf(e.Season) + 1;
            return e with { Season = n, Id = $"{e.Id[..e.Id.IndexOf(':')]}:{n}:{e.Number}" };
        }).ToList();
    }

    public static List<(string Label, string Url)> ReviewLinks(Title title)
    {
        var q = Uri.EscapeDataString($"{title.Name} {title.Year}".Trim());
        return new()
        {
            ("IMDb", $"https://www.imdb.com/title/{title.Imdb}/reviews"),
            ("Rotten Tomatoes", $"https://www.rottentomatoes.com/search?search={q}"),
            ("Metacritic", $"https://www.metacritic.com/search/{q}/"),
            ("Letterboxd", $"https://letterboxd.com/search/{q}/"),
        };
    }
}
