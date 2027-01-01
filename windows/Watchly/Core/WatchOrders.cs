using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Watchly.Core;

/// <summary>
/// A franchise — tv/core WatchOrders.kt. <see cref="Films"/> is release order; <see cref="Story"/>, when not
/// empty, the order events happen in. <see cref="FromTmdb"/>: not from the list, so its page has to credit TMDB.
/// </summary>
public sealed record WatchOrder(string Id, string Name, List<string> Films, List<string> Story, bool More, bool FromTmdb = false)
{
    /// <summary>Its films', once <see cref="WatchOrders.Tag"/> has them.</summary>
    public List<string> Genres { get; init; } = new();

    public static string Poster(string imdb) => $"https://images.metahub.space/poster/medium/{imdb}/img";
    public string Art => $"https://images.metahub.space/background/medium/{Films[0]}/img";
    /// <summary>For its card.</summary>
    public string SmallArt => $"https://images.metahub.space/background/small/{Films[0]}/img";

    /// <summary>"spider man", "spiderman" and "Spider-Man" are one name: only letters and digits count.</summary>
    public bool Matches(string query)
    {
        static string Squash(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return Squash(Name).Contains(Squash(query));
    }
}

/// <summary>The hand-kept list in tv/core's watch-orders.json, the file the phone and TV read.</summary>
public static class WatchOrders
{
    const string GenresKey = "order-genres";
    /// <summary>Cinemeta often gives one film a single genre: The Dark Knight's first is only Crime.</summary>
    const int FilmsAsked = 2;
    const int AtOnce = 8;

    static List<WatchOrder>? all;

    public static List<WatchOrder> All => all ??= Read();

    static List<WatchOrder> Read()
    {
        using var stream = typeof(WatchOrders).Assembly.GetManifestResourceStream("watch-orders.json")!;
        using var reader = new StreamReader(stream);
        var kept = Store.Load(GenresKey, new Dictionary<string, List<string>>());
        return JsonNode.Parse(reader.ReadToEnd())!["orders"]!.AsArray().Select(o => new WatchOrder(
            (string)o!["id"]!, (string)o["name"]!, Strings(o["films"]), Strings(o["story"]), o["more"]?.GetValue<bool>() ?? false)
            { Genres = kept.GetValueOrDefault((string)o["id"]!) ?? new() }).ToList();
    }

    /// <summary>Each franchise's genres, from its first films. Asked for once and kept: a film's genres don't change. True if any came.</summary>
    public static async Task<bool> Tag()
    {
        var kept = All.Where(o => o.Genres.Count > 0).ToDictionary(o => o.Id, o => o.Genres);
        var came = false;
        foreach (var batch in All.Where(o => o.Genres.Count == 0).Chunk(AtOnce))
        {
            var found = await Task.WhenAll(batch.Select(async o =>
            {
                var genres = await Task.WhenAll(o.Films.Take(FilmsAsked).Select(Meta.GenresOf));
                return (o.Id, Genres: genres.SelectMany(g => g).Distinct().ToList());
            }));
            foreach (var (id, genres) in found.Where(f => f.Genres.Count > 0))
            {
                kept[id] = genres;
                came = true;
            }
            try { Store.Save(GenresKey, kept); } catch { }
        }
        if (came) all = All.Select(o => o with { Genres = kept.GetValueOrDefault(o.Id) ?? new() }).ToList();
        return came;
    }

    /// <summary>
    /// Franchises for one viewer (core rankOrders): those begun and not finished, then the genres taking turns, so
    /// one with many franchises can't crowd out the others, then the rest. Those all seen go last.
    /// </summary>
    public static List<WatchOrder> Rank(IReadOnlyList<string> genres, HashSet<string>? seen = null, HashSet<string>? begun = null)
    {
        var open = All.Where(o => seen is null || !o.Films.All(seen.Contains)).ToList();
        var going = open.Where(o => begun is not null && o.Films.Any(begun.Contains));
        var lists = genres.Select(g => open.Where(o => o.Genres.Contains(g)).ToList()).ToList();
        var chosen = Enumerable.Range(0, lists.Count == 0 ? 0 : lists.Max(l => l.Count)).SelectMany(i => lists.Where(l => i < l.Count).Select(l => l[i]));
        return going.Concat(chosen).Concat(open).Concat(All).Distinct().ToList();
    }

    /// <summary>The row on Home: only what fits the viewer; everything when nothing does, or the genres haven't come yet.</summary>
    public static List<WatchOrder> ForHome(IReadOnlyList<string> genres, HashSet<string> seen, HashSet<string> begun, int size = 12)
    {
        var ranked = Rank(genres, seen, begun);
        var fits = ranked.Where(o => !o.Films.All(seen.Contains) && (o.Genres.Any(genres.Contains) || o.Films.Any(begun.Contains))).ToList();
        return (genres.Count == 0 || All.All(o => o.Genres.Count == 0) || fits.Count == 0 ? ranked : fits).Take(size).ToList();
    }

    static List<string> Strings(JsonNode? list) => list is JsonArray a ? a.Select(s => (string)s!).ToList() : new();

    /// <summary>The first order a film belongs to, for the link on its page.</summary>
    public static WatchOrder? Of(string imdb) => All.FirstOrDefault(o => o.Films.Contains(imdb));

    /// <summary>Films seen through: played here past the mark, or marked on a connected account.</summary>
    public static HashSet<string> Seen(IEnumerable<HistoryItem> history)
    {
        var seen = new HashSet<string>(Trackers.Everywhere.Films);
        foreach (var h in history)
            if (h.Imdb is { } id && h.Ratio >= Stremio.WatchedAt) seen.Add(id);
        return seen;
    }

    /// <summary>What suggestions leave out: the films seen, everything played here, and a series watched on an account, which is only ever its episodes there.</summary>
    public static HashSet<string?> Known(IReadOnlyCollection<HistoryItem> history) =>
        Seen(history).Concat(history.Select(h => h.Imdb).OfType<string>())
            .Concat(Trackers.Everywhere.Episodes.Where(e => e.Value.Count > 0).Select(e => e.Key)).ToHashSet<string?>();

    /// <summary>"3 films", then how far along, or that more are coming.</summary>
    public static string Line(WatchOrder order, HashSet<string> seen)
    {
        var done = order.Films.Count(seen.Contains);
        return string.Join("  ·  ", new[] { $"{order.Films.Count} films", done > 0 ? $"{done} watched" : null, order.More ? "more coming" : null }.Where(s => s is not null));
    }

    /// <summary>"19h 12m": what the order adds up to.</summary>
    public static string? TotalRuntime(IEnumerable<Title> titles)
    {
        var minutes = titles.Sum(t => Regex.Match(t.Runtime ?? "", @"(\d+)\s*min") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0);
        return minutes > 0 ? $"{minutes / 60}h {minutes % 60}m" : null;
    }
}

public sealed record CastMember(int Id, string Name, string? Role, string? Photo);

/// <summary>A title known by TMDB's id: its IMDb id, which the app goes by, is asked for only when it's opened.</summary>
public sealed record TmdbCard(int Id, string Kind, string Title, string? Poster, string? Year);

/// <summary>
/// <see cref="Directors"/>: who made it, for their pages — a film's director, a series' creators.
/// <see cref="Trailer"/>: a YouTube video id, for a title Cinemeta has none for.
/// </summary>
public sealed record TmdbTitle(string? Certificate, List<CastMember> Cast, List<TmdbCard> Similar, List<CastMember> Directors, List<Studio> Studios, List<Review> Reviews, string? Trailer);

public sealed record TmdbPerson(string Name, string? Photo, string? KnownFor, string? About, List<TmdbCard> Credits);

/// <summary>A suggestion, and the viewer's title it mostly came from.</summary>
public sealed record ForYouPick(Title Title, string Because);

public sealed record ForYouRail(string Name, List<Title> Titles);

/// <summary>The best suggestions of all, then a row for each of the viewer's titles.</summary>
public sealed record ForYou(List<ForYouPick> Picks, List<ForYouRail> Rails);

/// <summary>
/// Ratings, cast, what's alike and any film's collection — tv/core WatchOrders.kt and TmdbTitle.kt. With no
/// key in the build, or no answer, every call is null and the page is as it was.
/// </summary>
public static partial class Tmdb
{
    const string Api = "https://api.themoviedb.org/3";
    const string Images = "https://image.tmdb.org/t/p";
    const long KeepMs = 7L * 24 * 60 * 60 * 1000;

    /// <summary>Above these a kids profile stops. A title with no rating at all goes by the genre rule, as before.</summary>
    static readonly HashSet<string> KidsCertificates = new() { "G", "PG", "TV-Y", "TV-Y7", "TV-Y7-FV", "TV-G", "TV-PG" };

    /// <summary>Talk shows and news: an actor's every guest spot, and nothing anyone is looking for.</summary>
    static readonly HashSet<int> NotShows = new() { 10767, 10763 };

    static readonly string Key = typeof(Tmdb).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "TmdbKey")?.Value ?? "";

    /// <summary>
    /// A season's episode stills by episode number — core's Tmdb.stills: where metahub's are 404s
    /// (Jujutsu Kaisen past season 1). Empty without a key or a connection.
    /// </summary>
    public static async Task<Dictionary<int, string>> Stills(string imdb, int season, Action<Dictionary<int, string>>? old = null) => Key.Length == 0 ? new() : await Soon(async get =>
    {
        var found = new Dictionary<int, string>();
        if (await IdOf(imdb, "tv", get) is not { } id) return found;
        foreach (var e in Rows((await get($"/tv/{id}/season/{season}"))["episodes"]))
            if (Image("w300", Str(e["still_path"])) is { } still) found[Int(e["episode_number"])] = still;
        return found;
    }, old) ?? new();

    /// <summary>
    /// A series' episodes, and whatever else <paramref name="meta"/> lacks, where Cinemeta has none — core's Tmdb.fillSeries.
    /// As it was without a key, or when TMDB doesn't know it; throws when TMDB can't be reached.
    /// </summary>
    public static async Task FillSeries(JsonObject meta, string imdb)
    {
        if (await IdOf(imdb, "tv") is not { } id) return;
        var show = await Get($"/tv/{id}");
        var seasons = new List<JsonNode>();
        // TMDB adds at most twenty to one answer.
        foreach (var some in Rows(show["seasons"]).Select(s => $"season/{Int(s["season_number"])}").Chunk(20))
        {
            var got = await Get($"/tv/{id}?append_to_response={string.Join(",", some)}");
            seasons.AddRange(some.Select(s => got[s]).OfType<JsonNode>());
        }
        FillSeries(meta, imdb, show, seasons);
    }

    /// <summary>
    /// TMDB's answers written into <paramref name="meta"/> as Cinemeta would have sent them, for <see cref="Meta.ToTitles"/> to read: the
    /// episodes, under the ids addons know them by, and what else isn't there already. No rating: the pages' is IMDb's.
    /// </summary>
    internal static void FillSeries(JsonObject meta, string imdb, JsonNode show, IEnumerable<JsonNode> seasons)
    {
        var episodes = seasons.SelectMany(s => Rows(s["episodes"])).ToList();
        void Fill(string name, JsonNode? value) { if (value is not null && meta[name] is null) meta[name] = value; }
        Fill("name", Str(show["name"]));
        Fill("description", Str(show["overview"]));
        Fill("poster", Image("w500", Str(show["poster_path"])));
        Fill("background", Image("w1280", Str(show["backdrop_path"])));
        Fill("releaseInfo", Str(show["first_air_date"])?.Split('-')[0]);
        Fill("genres", new JsonArray(Rows(show["genres"]).Select(g => (JsonNode?)Str(g["name"])).Where(g => g is not null).ToArray()));
        Fill("runtime", episodes.Select(e => Int(e["runtime"])).FirstOrDefault(m => m > 0) is > 0 and var minutes ? $"{minutes} min" : null);
        meta["videos"] = new JsonArray(episodes.Select(e =>
        {
            int season = Int(e["season_number"]), number = Int(e["episode_number"]);
            return (JsonNode?)new JsonObject
            {
                ["id"] = $"{imdb}:{season}:{number}", ["season"] = season, ["episode"] = number, ["name"] = Str(e["name"]), ["overview"] = Str(e["overview"]),
                ["thumbnail"] = Image("w300", Str(e["still_path"])), ["released"] = Str(e["air_date"]) is { } day ? $"{day}T00:00:00.000Z" : null,
            };
        }).ToArray());
    }

    public static bool TooOldForKids(string? certificate) => certificate is not null && !KidsCertificates.Contains(certificate);

    /// <summary>From this PC while less than a day old (<see cref="KeptAnswers"/>), but the week's trends, which <see cref="Meta"/> keeps. Throws on any failure, so that no answer is never kept as an answer of none.</summary>
    static async Task<JsonNode> Get(string path)
    {
        async Task<string> Ask()
        {
            using var res = await Net.Send($"{Api}{path}{(path.Contains('?') ? '&' : '?')}api_key={Key}", quiet: true).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            return await res.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
        return JsonNode.Parse(await (path.StartsWith("/trending/") ? Ask() : KeptAnswers.Get("tmdb:" + path, Ask)))!;
    }

    /// <summary>
    /// What <paramref name="load"/> makes of TMDB's answers; null when they can't be had. For a page, <paramref name="old"/>
    /// gets it first as made of the answers kept here, however old, when any is due to be asked for again.
    /// </summary>
    internal static async Task<T?> Soon<T>(Func<Func<string, Task<JsonNode>>, Task<T?>> load, Action<T>? old) where T : class
    {
        if (old is not null)
        {
            var late = false;
            T? had = null;
            try
            {
                had = await load(async path =>
                {
                    var kept = await Task.Run(() => KeptAnswers.Peek("tmdb:" + path)) ?? throw new KeyNotFoundException();
                    late |= !kept.Fresh;
                    return JsonNode.Parse(kept.Text)!;
                });
            }
            catch (Exception e) when (e is KeyNotFoundException or System.Text.Json.JsonException or InvalidOperationException) { }
            if (had is not null && !late) return had;
            if (had is not null) old(had);
        }
        try { return await load(Get); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s : null;
    static int Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
    static bool Flag(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    static double Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;
    static IEnumerable<JsonNode> Rows(JsonNode? n) => n is JsonArray a ? a.Where(x => x is not null)! : Array.Empty<JsonNode>();
    static string? Image(string size, string? path) => path is null ? null : $"{Images}/{size}{path}";

    static TmdbCard? CardOf(JsonNode o, string kind)
    {
        var poster = Image("w342", Str(o["poster_path"]));
        var name = Str(o["title"]) ?? Str(o["name"]);
        if (poster is null || name is null) return null;
        var date = Str(o["release_date"]) ?? Str(o["first_air_date"]);
        return new TmdbCard(Int(o["id"]), kind, name, poster, date?[..Math.Min(4, date.Length)]);
    }

    /// <summary>The US rating: the one set every title has.</summary>
    static string? CertificateOf(JsonNode o, string kind)
    {
        if (kind == "tv")
            return Str(Rows(o["content_ratings"]?["results"]).FirstOrDefault(r => Str(r["iso_3166_1"]) == "US")?["rating"]);
        var us = Rows(o["release_dates"]?["results"]).FirstOrDefault(r => Str(r["iso_3166_1"]) == "US");
        return Rows(us?["release_dates"]).Select(d => Str(d["certification"])).FirstOrDefault(c => c is not null);
    }

    internal static TmdbTitle ParseTitle(JsonNode o, string kind) => new(
        CertificateOf(o, kind),
        Rows(o["credits"]?["cast"]).Take(14).Select(c => new CastMember(Int(c["id"]), Str(c["name"]) ?? "", Str(c["character"]), Image("w185", Str(c["profile_path"])))).ToList(),
        Rows(o["recommendations"]?["results"]).Where(r => !Flag(r["adult"])).Select(r => CardOf(r, kind)).OfType<TmdbCard>().Take(15).ToList(),
        Rows(o["credits"]?["crew"]).Where(c => Str(c["job"]) == "Director").Concat(Rows(o["created_by"]))
            .Select(c => new CastMember(Int(c["id"]), Str(c["name"]) ?? "", null, null)).DistinctBy(c => c.Id).ToList(),
        StudiosOf(o, kind), ReviewsOf(o), TrailerOf(o));

    /// <summary>"Jonathan Demme" and "jonathan demme" are one name: only letters and digits count.</summary>
    public static bool SameName(string a, string b)
    {
        static string Squash(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return Squash(a).Length > 0 && Squash(a) == Squash(b);
    }

    /// <summary>TMDB's own number for a title, which plugins know it by; null when it has none. Throws when it can't be asked.</summary>
    public static async Task<int?> IdOf(string imdb, string kind, Func<string, Task<JsonNode>>? get = null) => Key.Length == 0 ? null
        : Rows((await (get ?? Get)($"/find/{imdb}?external_source=imdb_id"))[kind == "tv" ? "tv_results" : "movie_results"]).Select(r => (int?)Int(r["id"])).FirstOrDefault();

    /// <summary>A title's rating, cast and recommendations. <paramref name="old"/>: see <see cref="Soon"/>.</summary>
    public static async Task<TmdbTitle?> Title(string imdb, string kind, Action<TmdbTitle>? old = null) => Key.Length == 0 || !imdb.StartsWith("tt") ? null : await Soon(async get =>
    {
        if (await IdOf(imdb, kind, get) is not { } id) return null;
        return ParseTitle(await get(kind == "tv" ? $"/tv/{id}?append_to_response=credits,content_ratings,recommendations,reviews,videos" : $"/movie/{id}?append_to_response=credits,release_dates,recommendations,reviews,videos"), kind == "tv" ? "tv" : "movie");
    }, old);

    /// <summary>What they're in, best known first, each title once.</summary>
    public static async Task<TmdbPerson?> Person(int id, Action<TmdbPerson>? old = null) => Key.Length == 0 ? null : await Soon(async get =>
    {
        var o = await get($"/person/{id}?append_to_response=combined_credits");
        // What they acted in, and what they directed or created: a director's page is the second.
        var credits = Rows(o["combined_credits"]?["cast"]).Concat(Rows(o["combined_credits"]?["crew"]).Where(c => Str(c["job"]) is "Director" or "Creator"))
            .Where(c => !Flag(c["adult"]) && Str(c["media_type"]) is "movie" or "tv" && !Rows(c["genre_ids"]).Any(g => NotShows.Contains(Int(g))))
            .OrderByDescending(c => Num(c["popularity"]))
            .Select(c => CardOf(c, Str(c["media_type"])!)).OfType<TmdbCard>()
            .DistinctBy(c => (c.Kind, c.Id))
            .Take(60).ToList();
        return new TmdbPerson(Str(o["name"]) ?? "", Image("w342", Str(o["profile_path"])), Str(o["known_for_department"]), Str(o["biography"]), credits);
    }, old);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Kind, int Id), string> Imdbs = new();

    /// <summary>What the app knows a card by; null if TMDB has none for it, and it can't be opened.</summary>
    public static async Task<string?> ImdbOf(TmdbCard card)
    {
        if (Imdbs.TryGetValue((card.Kind, card.Id), out var kept)) return kept;
        try
        {
            var imdb = Str((await Get($"/{card.Kind}/{card.Id}/external_ids"))["imdb_id"]);
            if (imdb is not null) Imdbs[(card.Kind, card.Id)] = imdb;
            return imdb;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// What's trending on TMDB this week, most wanted first, by IMDb id (one without is left out); empty with no key
    /// (core Tmdb.trending). No rating: the cards' badge is IMDb's, and TMDB's score is not that.
    /// </summary>
    public static async Task<List<Title>> Trending(string kind)
    {
        if (Key.Length == 0) return new();
        var type = kind == "tv" ? "tv" : "movie";
        var found = await Task.WhenAll(Rows((await Get($"/trending/{type}/week"))["results"]).Where(o => !Flag(o["adult"])).Select(async o =>
            CardOf(o, type) is { } card && await ImdbOf(card) is { } imdb
                ? new Title { Imdb = imdb, Kind = kind, Name = card.Title, Year = card.Year, Poster = card.Poster, Plot = Str(o["overview"]), Backdrop = Image("w1280", Str(o["backdrop_path"])) }
                : null));
        return found.OfType<Title>().ToList();
    }

    const int Picks = 20, PerRail = 10, SmallestRail = 4;
    const double SuggestFrom = 6;
    const long KeepForYouMs = 24 * 60 * 60 * 1000;

    /// <summary>Below 6 on IMDb, a suggestion isn't one. A title with no rating yet is new, not bad, and stays.</summary>
    static bool WorthSuggesting(Title title) => (title.Score ?? SuggestFrom) >= SuggestFrom;

    /// <summary>
    /// core planForYou. Each seed is one of the viewer's titles, newest first, with what TMDB suggests for it. A card
    /// suggested by several leads, however far down each had it; a newer title counts for more. What the picks took,
    /// the rows don't repeat, so every row is something new.
    /// </summary>
    static (List<(TmdbCard Card, string Because)> Picks, List<(string Name, List<TmdbCard> Cards)> Rails) Plan(List<(string Name, List<TmdbCard> Cards)> seeds)
    {
        var score = new Dictionary<TmdbCard, double>();
        var votes = new Dictionary<TmdbCard, int>();
        var because = new Dictionary<TmdbCard, (string Name, double Part)>();
        for (var s = 0; s < seeds.Count; s++)
        {
            var (name, cards) = seeds[s];
            for (var rank = 0; rank < cards.Count; rank++)
            {
                var card = cards[rank];
                var part = (1.0 - (double)rank / cards.Count) / (1.0 + s * 0.25);
                score[card] = score.GetValueOrDefault(card) + part;
                votes[card] = votes.GetValueOrDefault(card) + 1;
                if (part > (because.TryGetValue(card, out var best) ? best.Part : 0)) because[card] = (name, part);
            }
        }
        var picks = score.Keys.OrderByDescending(c => votes[c]).ThenByDescending(c => score[c]).Take(Picks).Select(c => (c, because[c].Name)).ToList();
        var used = picks.Select(p => p.c).ToHashSet();
        var rails = new List<(string, List<TmdbCard>)>();
        foreach (var (name, cards) in seeds)
        {
            var fresh = cards.Where(c => !used.Contains(c)).Take(PerRail).ToList();
            if (fresh.Count < SmallestRail) continue;
            used.UnionWith(fresh);
            rails.Add((name, fresh));
        }
        return (picks, rails);
    }

    sealed record KeptForYou(long At, ForYou Value);
    static (string Slot, KeptForYou Kept)? suggested;

    /// <summary>What to watch next, from TMDB's recommendations for the viewer's own titles. Kept a day, for that set of titles.</summary>
    public static async Task<ForYou> Suggest(List<(string Imdb, string Kind)> seeds)
    {
        var none = new ForYou(new(), new());
        if (Key.Length == 0 || seeds.Count == 0) return none;
        var slot = "foryou-" + string.Join("-", seeds.Select(s => s.Imdb));
        // Home asks at every change to the library: from memory, and the file read and written off the window's thread.
        if (suggested is { } last && last.Slot == slot && Store.Now - last.Kept.At < KeepForYouMs) return last.Kept.Value;
        if (await Task.Run(() => Store.Load<KeptForYou?>(slot, null)) is { } kept && Store.Now - kept.At < KeepForYouMs)
        {
            suggested = (slot, kept);
            return kept.Value;
        }
        try
        {
            var asked = await Task.WhenAll(seeds.Select(async s => ((await Meta.LoadTitle(s.Imdb, s.Kind))?.Name ?? "", (await Title(s.Imdb, s.Kind))?.Similar ?? new())));
            var plan = Plan(asked.Where(a => a.Item1.Length > 0 && a.Item2.Count > 0).ToList());
            var found = new System.Collections.Concurrent.ConcurrentDictionary<TmdbCard, Title>();
            using var gate = new SemaphoreSlim(8);
            await Task.WhenAll(plan.Picks.Select(p => p.Card).Concat(plan.Rails.SelectMany(r => r.Cards)).Distinct().Select(async card =>
            {
                await gate.WaitAsync();
                try
                {
                    if (await ImdbOf(card) is not { } imdb) return;
                    var title = await Meta.LoadTitle(imdb, card.Kind) ?? new Title { Imdb = imdb, Kind = card.Kind, Name = card.Title, Year = card.Year, Poster = card.Poster };
                    // Without its episodes: a card has no use for them, and a page asks for them itself. A few long series made megabytes.
                    if (WorthSuggesting(title)) found[card] = title with { Episodes = new() };
                }
                finally { gate.Release(); }
            }));
            var you = new ForYou(
                plan.Picks.Where(p => found.ContainsKey(p.Card)).Select(p => new ForYouPick(found[p.Card], p.Because)).ToList(),
                plan.Rails.Select(r => new ForYouRail(r.Name, r.Cards.Where(found.ContainsKey).Select(c => found[c]).ToList())).ToList());
            if (you.Picks.Count > 0)
            {
                var keep = new KeptForYou(Store.Now, you);
                suggested = (slot, keep);
                // One per set of titles, and the set changes with every film watched: the ones before it go.
                await Task.Run(() => { Store.RemovePrefix("foryou-"); Store.Save(slot, keep); });
            }
            return you;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException or IOException)
        {
            return none;
        }
    }

    sealed record Kept(long At, string? Id, string? Name, List<string>? Films, bool More);

    /// <summary>
    /// The collection a film belongs to, for what the list doesn't have. Release order only, and films only: TMDB
    /// has no collections of series. A few small calls the first time, then a week from what was kept, none included.
    /// </summary>
    public static async Task<WatchOrder?> OrderOf(string imdb)
    {
        if (Key.Length == 0 || !imdb.StartsWith("tt")) return null;
        var slot = $"tmdb-order-{imdb}";
        if (Store.Load<Kept?>(slot, null) is { } kept && Store.Now - kept.At < KeepMs)
            return kept.Id is null ? null : new WatchOrder(kept.Id, kept.Name!, kept.Films!, new(), kept.More, true);
        try
        {
            var order = await Fetch(imdb);
            Store.Save(slot, new Kept(Store.Now, order?.Id, order?.Name, order?.Films, order?.More ?? false));
            return order;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    static async Task<WatchOrder?> Fetch(string imdb)
    {
        if (Rows((await Get($"/find/{imdb}?external_source=imdb_id"))["movie_results"]).FirstOrDefault() is not { } film) return null;
        if ((await Get($"/movie/{Int(film["id"])}"))["belongs_to_collection"] is not { } owner) return null;
        var collection = Int(owner["id"]);
        var set = await Get($"/collection/{collection}");
        var today = Upcoming.Today;
        var parts = Rows(set["parts"]).ToList();
        var outNow = parts.Where(p => Str(p["release_date"]) is { } d && string.CompareOrdinal(d, today) <= 0).OrderBy(p => Str(p["release_date"]), StringComparer.Ordinal).ToList();
        var films = (await Task.WhenAll(outNow.Select(async p => Str((await Get($"/movie/{Int(p["id"])}/external_ids"))["imdb_id"])))).OfType<string>().ToList();
        if (films.Count < 2 || !films.Contains(imdb)) return null;
        var name = Str(set["name"]) ?? "";
        return new WatchOrder($"tmdb-{collection}", name.EndsWith(" Collection") ? name[..^" Collection".Length] : name, films, new(), outNow.Count < parts.Count, true);
    }
}
