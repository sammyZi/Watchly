using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Watchly.Core;

/// <summary>Who made a film, or the <see cref="Network"/> a series is on: each has a page of what else is theirs.</summary>
public sealed record Studio(int Id, string Name, string? Logo, bool Network);

/// <summary>A viewer's review; <see cref="Score"/> is theirs out of ten, "8", when they gave one.</summary>
public sealed record Review(string Author, string? Score, string Text, string? On);

/// <summary>An episode's name and story in the app's language, null where TMDB has none in it.</summary>
public sealed record EpisodeWords(string? Name, string? Plot);

/// <summary>Studios and networks, reviews, and stories in the app's language — tv/core TmdbTitle.kt.</summary>
public static partial class Tmdb
{
    static Studio Known(int id, string name, string logo, bool network) => new(id, name, Image("w500", $"/{logo}.png"), network);

    /// <summary>TMDB can be asked: it knows whose is whose, so there are no studios without it.</summary>
    public static bool HasKey => Key.Length > 0;

    /// <summary>The best known, to browse from without a title of theirs open. TMDB's numbers for them.</summary>
    public static readonly Studio[] Studios =
    {
        Known(213, "Netflix", "wwemzKWzjKYJFfCeiB57q3r4Bcm", true), Known(49, "HBO", "tuomPhY2UtuPTqqFnKMVHvSb724", true),
        Known(2739, "Disney+", "1edZOYAfoyZyZ3rklNSiUpXX30Q", true), Known(1024, "Prime Video", "w7HfLNm9CWwRmAMU58udl2L7We7", true),
        Known(2552, "Apple TV", "bngHRFi794mnMq34gfVcm9nDxN1", true), Known(453, "Hulu", "pqUTCleNUiTLAVlelGxUgWn1ELh", true),
        Known(174, "AMC", "pmvRmATOCaDykE6JrVoeYxlFHw3", true), Known(4, "BBC One", "uJjcCg3O4DMEjM0xtno9OWFciRP", true),
        Known(420, "Marvel Studios", "mIkZDuulwMPzESbzF9lg3rD8CcO", false), Known(3, "Pixar", "1TjvGVDMYsj6JBxOAkUHpPEwLf7", false),
        Known(41077, "A24", "1ZXsGaFPgrgS6ZZGS37AqD5uU12", false), Known(10342, "Studio Ghibli", "uFuxPEZRUcBTEiYIxjHJq62Vr77", false),
        Known(174, "Warner Bros. Pictures", "zhD3hhtKB5qyv7ZeL4uLpNxgMVU", false), Known(33, "Universal Pictures", "8lvHyhjr8oUKOOy2dKXoALWKdp0", false),
        Known(2, "Walt Disney Pictures", "wdrCwmRnLFJhEoH8GSfymY85KHT", false), Known(1, "Lucasfilm Ltd.", "tlVSws0RvvtPBwViUyOFAO0vcQS", false),
    };

    /// <summary>TMDB's numbers for the app's genres, films' and series': it has none for sport, and fewer for series.</summary>
    static readonly (string Name, int Id)[] FilmGenres =
    {
        (Meta.AnimeGenre, 16), ("Action", 28), ("Adventure", 12), ("Animation", 16), ("Comedy", 35), ("Crime", 80), ("Documentary", 99), ("Drama", 18), ("Family", 10751),
        ("Fantasy", 14), ("History", 36), ("Horror", 27), ("Mystery", 9648), ("Romance", 10749), ("Sci-Fi", 878), ("Thriller", 53), ("War", 10752), ("Western", 37),
    };
    static readonly (string Name, int Id)[] SeriesGenres =
    {
        (Meta.AnimeGenre, 16), ("Action", 10759), ("Adventure", 10759), ("Animation", 16), ("Comedy", 35), ("Crime", 80), ("Documentary", 99), ("Drama", 18), ("Family", 10751),
        ("Fantasy", 10765), ("Mystery", 9648), ("Sci-Fi", 10765), ("War", 10768), ("Western", 37),
    };

    /// <summary>The genres a studio's or network's page can be narrowed to.</summary>
    public static List<string> StudioGenres(string kind) => (kind == "tv" ? SeriesGenres : FilmGenres).Select(g => g.Name).ToList();

    /// <summary>
    /// What to ask TMDB for a page of <paramref name="studio"/>'s, best known first; <paramref name="genre"/> one of
    /// <see cref="StudioGenres"/>, <paramref name="decade"/> its first year (0 is everything before 1990),
    /// <paramref name="atLeast"/> of its own score.
    /// </summary>
    public static string StudioQuery(Studio studio, string kind, int page, string? genre = null, int? decade = null, int? atLeast = null)
    {
        var tv = kind == "tv";
        var date = tv ? "first_air_date" : "primary_release_date";
        var q = new StringBuilder($"/discover/{(tv ? "tv" : "movie")}?{(studio.Network ? "with_networks" : "with_companies")}={studio.Id}&sort_by=popularity.desc&include_adult=false&page={page}");
        foreach (var g in (tv ? SeriesGenres : FilmGenres).Where(g => g.Name == genre)) q.Append($"&with_genres={g.Id}");
        if (genre == Meta.AnimeGenre) q.Append("&with_original_language=ja");
        if (decade is { } from) q.Append(from == 0 ? $"&{date}.lte=1989-12-31" : $"&{date}.gte={from}-01-01&{date}.lte={from + 9}-12-31");
        // A ten from three voters is no ten.
        if (atLeast is { } least) q.Append($"&vote_average.gte={least}&vote_count.gte=50");
        return q.ToString();
    }

    /// <summary>A page (from 1) of what <paramref name="studio"/> made, or its network shows. Throws when TMDB can't be reached.</summary>
    public static async Task<List<TmdbCard>> MadeBy(Studio studio, string kind, int page, string? genre = null, int? decade = null, int? atLeast = null) =>
        Key.Length == 0 ? new() : ParseCards(await Get(StudioQuery(studio, kind, page, genre, decade, atLeast)), kind);

    internal static List<TmdbCard> ParseCards(JsonNode o, string kind) =>
        Rows(o["results"]).Where(r => !Flag(r["adult"])).Select(r => CardOf(r, kind)).OfType<TmdbCard>().ToList();

    /// <summary>A series by its network: its production companies are names nobody looks for.</summary>
    static List<Studio> StudiosOf(JsonNode o, string kind) =>
        Rows(o[kind == "tv" ? "networks" : "production_companies"]).Where(s => Str(s["name"]) is not null)
            .Select(s => new Studio(Int(s["id"]), Str(s["name"])!, Image("w500", Str(s["logo_path"])), kind == "tv")).DistinctBy(s => s.Id).Take(6).ToList();

    static List<Review> ReviewsOf(JsonNode o) => Rows(o["reviews"]?["results"]).Select(r =>
    {
        var score = Num(r["author_details"]?["rating"]);
        return new Review(Str(r["author"]) ?? "Someone", score > 0 ? score.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : null,
            PlainReview(Str(r["content"]) ?? ""), Str(r["created_at"]) is { Length: >= 10 } at ? at[..10] : null);
    }).Where(r => r.Text.Length > 0).ToList();

    /// <summary>A YouTube video id: the official trailer, else any, else a teaser.</summary>
    static string? TrailerOf(JsonNode o)
    {
        var videos = Rows(o["videos"]?["results"]).Where(v => Str(v["site"]) == "YouTube").ToList();
        var trailers = videos.Where(v => Str(v["type"]) == "Trailer").ToList();
        return Str((trailers.FirstOrDefault(v => Flag(v["official"])) ?? trailers.FirstOrDefault() ?? videos.FirstOrDefault(v => Str(v["type"]) == "Teaser"))?["key"]);
    }

    /// <summary>A review without the marks it was written with: "**bold**", "&lt;em&gt;", "[a link](https://…)".</summary>
    static string PlainReview(string text)
    {
        text = Regex.Replace(text, "<[^>]{1,200}>", "");
        text = Regex.Replace(text, @"\[([^\]]+)]\(\S+?\)", "$1");
        text = Regex.Replace(text, @"\*\*|__", "").Replace("\r", "");
        return Regex.Replace(text, "\n{3,}", "\n\n").Trim();
    }

    // ── In the app's language ──

    /// <summary>What is asked of TMDB for the app's language; null in English, which is what everything comes in.</summary>
    static string? WordsIn() => I18n.Language switch { "en" => null, "pt" => "pt-BR", "zh" => "zh-CN", var tag => tag };

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Plots = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Dictionary<int, EpisodeWords>> SeasonWords = new();

    /// <summary>A title's story in the app's language; null in English, or when TMDB has none in it.</summary>
    public static async Task<string?> Plot(string imdb, string kind)
    {
        if (WordsIn() is not { } lang || !imdb.StartsWith("tt")) return null;
        if (Plots.TryGetValue($"{imdb}:{lang}", out var kept)) return kept;
        try
        {
            if (await IdOf(imdb, kind) is not { } id || Str((await Get($"/{(kind == "tv" ? "tv" : "movie")}/{id}?language={lang}"))["overview"]) is not { } plot) return null;
            return Plots[$"{imdb}:{lang}"] = plot;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>A season's episodes in the app's language, by number. Empty in English.</summary>
    public static async Task<Dictionary<int, EpisodeWords>> WordsOf(string imdb, int season)
    {
        if (WordsIn() is not { } lang || !imdb.StartsWith("tt")) return new();
        var slot = $"{imdb}:{season}:{lang}";
        if (SeasonWords.TryGetValue(slot, out var kept)) return kept;
        try
        {
            if (await IdOf(imdb, "tv") is not { } id) return new();
            return SeasonWords[slot] = ParseEpisodeWords(await Get($"/tv/{id}/season/{season}?language={lang}"));
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException) { return new(); }
    }

    internal static Dictionary<int, EpisodeWords> ParseEpisodeWords(JsonNode o)
    {
        var words = new Dictionary<int, EpisodeWords>();
        foreach (var e in Rows(o["episodes"]))
        {
            var n = Int(e["episode_number"]);
            // Untranslated, it is named "Folge 5" or "第5話": the English name says more.
            var name = Str(e["name"]);
            if (name is not null && Regex.Matches(name, @"\d+") is { Count: 1 } only && only[0].Value == n.ToString() && name.Count(char.IsLetter) <= 8) name = null;
            words[n] = new EpisodeWords(name, Str(e["overview"]));
        }
        return words;
    }

    // ── Logos ──

    /// <summary>
    /// A studio's logo, as ARGB <paramref name="pixels"/> (not premultiplied), made to read on a dark plate: its colours stay
    /// its own, the dim ones lifted, and the black goes white. One with no colour, drawn mostly in black, is turned about
    /// whole, so what is white in it still shows.
    /// </summary>
    public static void LogoOnDark(uint[] pixels)
    {
        int solid = 0, colour = 0, dark = 0;
        foreach (var p in pixels)
        {
            if (p >> 24 < 128) continue;
            solid++;
            if (Coloured(p)) colour++;
            else if (Most(p) < 128) dark++;
        }
        var hasColour = colour > solid / 20;
        var turned = !hasColour && dark > (solid - colour) / 2;
        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            var alpha = p & 0xFF000000;
            if (alpha == 0) continue;
            if (Coloured(p))
            {
                var top = (uint)Most(p);
                uint Up(int shift) => (p >> shift & 255) * Math.Max(top, 210) / top << shift;
                pixels[i] = alpha | Up(16) | Up(8) | Up(0);
            }
            else if (turned) pixels[i] = p ^ 0xFFFFFF;
            else if (hasColour && Most(p) < 128) pixels[i] = alpha | 0xFFFFFF;
        }
    }

    /// <summary>The same bare on a light page: what has no colour is turned about when most of it is white; colours stay.</summary>
    public static void LogoOnLight(uint[] pixels)
    {
        int white = 0, dark = 0;
        foreach (var p in pixels)
            if (p >> 24 >= 128 && !Coloured(p)) { if (Most(p) < 128) dark++; else white++; }
        if (white <= dark) return;
        for (var i = 0; i < pixels.Length; i++)
            if (pixels[i] >> 24 != 0 && !Coloured(pixels[i])) pixels[i] ^= 0xFFFFFF;
    }

    static int Most(uint p) => Math.Max(Math.Max((int)(p >> 16 & 255), (int)(p >> 8 & 255)), (int)(p & 255));
    static int Least(uint p) => Math.Min(Math.Min((int)(p >> 16 & 255), (int)(p >> 8 & 255)), (int)(p & 255));
    static bool Coloured(uint p) => Most(p) is var top && top >= 60 && top - Least(p) >= top * 0.3f;
}
