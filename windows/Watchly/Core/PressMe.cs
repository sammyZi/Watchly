namespace Watchly.Core;

/// <summary>
/// Home's "Press me" (core PressMe.kt): a film, series or anime at random, of the genre, rating and years asked for.
/// Held here, not on its page: what was picked last time is still picked the next.
/// </summary>
public static class PressMe
{
    public const string Anime = "anime";
    public static readonly (string Kind, string Label)[] Kinds = { ("movie", "Films"), ("tv", "Series"), (Anime, "Anime") };
    public static readonly (double? Min, string Label)[] Ratings = { (null, "Any rating"), (6, "IMDb 6+"), (7, "IMDb 7+"), (8, "IMDb 8+"), (9, "IMDb 9+") };
    public static readonly (int? Decade, string Label)[] Years = { (null, "Any year"), (2020, "2020s"), (2010, "2010s"), (2000, "2000s"), (1990, "1990s"), (0, "Before 1990") };
    /// <summary>The ones the anime catalogue has too, by the same names.</summary>
    static readonly string[] AnimeGenres = { "Action", "Adventure", "Comedy", "Crime", "Drama", "Family", "Fantasy", "Horror", "Mystery", "Romance", "Sci-Fi", "Thriller" };

    public static string[] GenresOf(string kind) => kind == Anime ? AnimeGenres : Meta.Genres.Where(g => g != Meta.AnimeGenre).ToArray();

    public static string Kind { get; private set; } = "movie";
    public static string? Genre;
    public static double? AtLeast;
    public static int? Decade;
    /// <summary>Every one suggested since the app was opened: skipped, it is not suggested again.</summary>
    static readonly List<string> shown = new();

    public static void Ask(string kind)
    {
        Kind = kind;
        if (!GenresOf(kind).Contains(Genre)) Genre = null;
    }

    /// <summary>One of the page's four buttons: what it is set to, whether that leaves something out, and its list.</summary>
    public sealed record Filter(string Now, bool On, (string Label, Action Pick)[] Options);

    static Filter One<T>(IEnumerable<(T Value, string Label)> of, T now, Action<T> pick, bool canBeOn = true)
    {
        var all = of.ToList();
        var at = all.FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, now));
        return new(all[at].Label, canBeOn && at > 0, all.Select(o => (o.Label, (Action)(() => pick(o.Value)))).ToArray());
    }

    public static Filter[] Filters => new[]
    {
        One(Kinds, Kind, Ask, false),
        One(GenresOf(Kind).Select(g => ((string?)g, g)).Prepend((null, "Any genre")), Genre, g => Genre = g),
        One(Ratings, AtLeast, r => AtLeast = r),
        One(Years, Decade, y => Decade = y),
    };

    /// <summary>Another one, the one before it skipped, or why there is none. What was played here or watched elsewhere is no suggestion.</summary>
    public static async Task<(Title? Found, string? Note)> Press(IEnumerable<HistoryItem> history)
    {
        var there = Trackers.Everywhere;
        var seen = new HashSet<string>(there.Films);
        seen.UnionWith(there.Episodes.Where(e => e.Value.Count > 0).Select(e => e.Key));
        seen.UnionWith(history.Select(h => h.Imdb).OfType<string>());
        List<Title> pool;
        (string, string?) asked;
        // Another kind or genre picked meanwhile: that one is what is wanted now.
        do { asked = (Kind, Genre); pool = await Meta.LoadPool(Kind, Genre); } while (asked != (Kind, Genre));
        var found = Pick(pool.Where(t => !seen.Contains(t.Imdb) && Fits(t, AtLeast, Decade)).ToList(), shown);
        return (found, found is not null ? null : pool.Count == 0 ? "Check the connection and try again." : "Nothing matches the filters");
    }

    public static bool Fits(Title t, double? atLeast, int? decade) =>
        (atLeast is null || (t.Score ?? 0) >= atLeast) &&
        (decade is null || (int.TryParse(t.Year is { Length: >= 4 } y ? y[..4] : null, out var year) && (year < 1990 ? 0 : year / 10 * 10) == decade));

    /// <summary>One at random that is not <paramref name="shown"/> yet, and it is from then on. All of them shown: from the start, but not the last again.</summary>
    public static Title? Pick(List<Title> from, List<string> shown)
    {
        if (from.Count == 0) return null;
        if (from.All(t => shown.Contains(t.Imdb))) shown.RemoveRange(0, shown.Count - 1);
        var others = from.Where(t => !shown.Contains(t.Imdb)).ToList();
        if (others.Count == 0) others = from;
        var one = others[Random.Shared.Next(others.Count)];
        shown.Add(one.Imdb);
        return one;
    }
}
