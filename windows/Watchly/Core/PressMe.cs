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
    static string? last;

    public static void Ask(string kind)
    {
        Kind = kind;
        if (!GenresOf(kind).Contains(Genre)) Genre = null;
    }

    /// <summary>Another one, or why there is none. What was played here or watched elsewhere is no suggestion.</summary>
    public static async Task<(Title? Found, string? Note)> Press(IEnumerable<HistoryItem> history)
    {
        var there = Trackers.Everywhere;
        var seen = new HashSet<string>(there.Films);
        seen.UnionWith(there.Episodes.Where(e => e.Value.Count > 0).Select(e => e.Key));
        seen.UnionWith(history.Select(h => h.Imdb).OfType<string>());
        var pool = await Meta.LoadPool(Kind, Genre);
        var found = Pick(pool.Where(t => !seen.Contains(t.Imdb) && Fits(t, AtLeast, Decade)).ToList(), last);
        if (found is null) return (null, pool.Count == 0 ? "Check the connection and try again." : "Nothing matches the filters");
        last = found.Imdb;
        return (found, null);
    }

    public static bool Fits(Title t, double? atLeast, int? decade) =>
        (atLeast is null || (t.Score ?? 0) >= atLeast) &&
        (decade is null || (int.TryParse(t.Year is { Length: >= 4 } y ? y[..4] : null, out var year) && (year < 1990 ? 0 : year / 10 * 10) == decade));

    /// <summary>One at random, and not the last again while there is another.</summary>
    public static Title? Pick(List<Title> from, string? last)
    {
        var others = from.Where(t => t.Imdb != last).ToList();
        if (others.Count == 0) others = from;
        return others.Count == 0 ? null : others[Random.Shared.Next(others.Count)];
    }
}
