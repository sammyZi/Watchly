namespace Watchly.Core;

/// <summary>
/// The sidebar's "Press me" (core PressMe.kt): a film, series or anime at random, of the genre, rating and years asked for.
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
    /// <summary>All of these in the one title; none is every genre.</summary>
    public static readonly List<string> Genres = new();
    public static double? AtLeast;
    public static int? Decade;
    /// <summary>Every one suggested since the app was opened: skipped, it is not suggested again.</summary>
    static readonly List<string> shown = new();

    public static void Ask(string kind)
    {
        Kind = kind;
        Genres.RemoveAll(g => !GenresOf(kind).Contains(g));
    }

    /// <summary>One of the page's four buttons: what it is set to, whether that leaves something out, and its list. Many: several can be ticked.</summary>
    public sealed record Filter(string Now, bool On, (string Label, bool Ticked, Action Pick)[] Options, bool Many = false);

    static Filter One<T>(IEnumerable<(T Value, string Label)> of, T now, Action<T> pick, bool canBeOn = true)
    {
        var all = of.ToList();
        var at = all.FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, now));
        return new(all[at].Label, canBeOn && at > 0, all.Select((o, i) => (o.Label, i == at, (Action)(() => pick(o.Value)))).ToArray());
    }

    public static Filter[] Filters => new[]
    {
        One(Kinds, Kind, Ask, false),
        new Filter(Genres.Count == 0 ? "Any genre" : Genres.Count == 1 ? Genres[0] : $"{Genres[0]} +{Genres.Count - 1}", Genres.Count > 0,
            GenresOf(Kind).Select(g => (g, Genres.Contains(g), (Action)(() => { if (!Genres.Remove(g)) Genres.Add(g); }))).Prepend(("Any genre", Genres.Count == 0, Genres.Clear)).ToArray(), true),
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
        var pool = new List<Title>();
        var left = new List<Title>();
        string kind;
        string[] genres;
        // Another kind or genre picked meanwhile: that one is what is wanted now.
        do
        {
            (kind, genres) = (Kind, Genres.ToArray());
            pool.Clear();
            // One with all the genres is in the list of each: the others' are only looked through once the first has no more.
            foreach (var genre in genres.Length == 0 ? new string?[] { null }.AsEnumerable() : genres.OrderBy(_ => Random.Shared.Next()))
            {
                pool.AddRange(await Meta.LoadPool(kind, genre, genres.Length > 1));
                left = pool.Where(t => !seen.Contains(t.Imdb) && Fits(t, AtLeast, Decade) && HasAll(t, genres)).DistinctBy(t => t.Imdb).ToList();
                if (left.Any(t => !shown.Contains(t.Imdb))) break;
            }
        } while (kind != Kind || !genres.SequenceEqual(Genres));
        var found = Pick(left, shown);
        // The genres asked for first: the page names three of what can be six.
        if (found is not null) found = found with { Genres = found.Genres.OrderByDescending(genres.Contains).ToList() };
        return (found, found is not null ? null : pool.Count == 0 ? "Check the connection and try again." : "Nothing matches the filters");
    }

    /// <summary>One genre is its list's own word for it; of several, the title has to name every one.</summary>
    public static bool HasAll(Title t, IReadOnlyCollection<string> genres) => genres.Count < 2 || genres.All(t.Genres.Contains);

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
