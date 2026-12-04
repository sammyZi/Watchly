namespace Watchly.Core;

/// <summary>
/// The Watched tick, per profile. Ticking a film or episode counts it watched here as if played through
/// (<see cref="Trackers.Synced"/> has it) and tells every account, as finishing it does. Unticking takes it off
/// every account — Stremio, Nuvio, Simkl, MDBList, AniList; the caller resets this PC's own plays.
/// </summary>
public static class Marks
{
    const string Key = "marked-watched";

    sealed record Saved(List<string> Films, Dictionary<string, List<string>> Episodes);

    public static StremioLibrary Library { get; private set; } = StremioLibrary.Empty;

    public static event Action? Changed;

    /// <summary>On every profile switch, after Store has the profile.</summary>
    public static void Load()
    {
        var s = Store.LoadOwn<Saved?>(Key, null);
        Library = s is null ? StremioLibrary.Empty : StremioLibrary.Empty with
        {
            Films = s.Films.ToHashSet(),
            Episodes = s.Episodes.ToDictionary(p => p.Key, p => p.Value.Select(e => e.Split(':')).Where(e => e.Length == 2)
                .Select(e => (int.Parse(e[0]), int.Parse(e[1]))).ToHashSet()),
        };
        Changed?.Invoke();
    }

    /// <summary><paramref name="l"/> less the one film or episode.</summary>
    public static StremioLibrary Without(StremioLibrary l, string imdb, (int Season, int Episode)? ep) => ep is { } e
        ? l with { Episodes = l.Episodes.ToDictionary(p => p.Key, p => p.Key == imdb ? p.Value.Where(x => x != e).ToHashSet() : p.Value) }
        : l with { Films = l.Films.Where(f => f != imdb).ToHashSet() };

    /// <summary>Ticks <paramref name="title"/> (or its episode) watched everywhere, or takes it off everywhere.</summary>
    public static void Set(Title title, (int Season, int Episode)? ep, bool watched) => SetAll(title, new[] { ep }, watched);

    /// <summary>
    /// Several at once — a season, or the whole series: one save, and AniList told once a season (its progress is a
    /// count: up to the last episode, or back to before the first).
    /// ponytail: one call per episode to Stremio, Nuvio, Simkl and MDBList; batch them if a 1000-episode series matters.
    /// </summary>
    public static void SetAll(Title title, IReadOnlyCollection<(int Season, int Episode)?> eps, bool watched)
    {
        if (eps.Count == 0) return;
        var imdb = title.Imdb;
        var sorted = eps.OrderBy(e => e?.Season ?? 0).ThenBy(e => e?.Episode ?? 0).ToList();
        foreach (var ep in sorted)
        {
            if (!watched) Library = Without(Library, imdb, ep);
            else if (ep is { } e) Library = Library with { Episodes = new(Library.Episodes) { [imdb] = (Library.Episodes.GetValueOrDefault(imdb) ?? new()).Append(e).ToHashSet() } };
            else Library = Library with { Films = Library.Films.Append(imdb).ToHashSet() };
        }
        Store.SaveOwn(Key, new Saved(Library.Films.ToList(),
            Library.Episodes.Where(p => p.Value.Count > 0).ToDictionary(p => p.Key, p => p.Value.Select(x => $"{x.Season}:{x.Episode}").ToList())));
        var perSeason = sorted.GroupBy(e => e?.Season).Select(g => watched ? g.Last() : g.First()).ToList();
        if (watched)
        {
            // What the accounts are told on finishing them, from plays that never happened here.
            var at = new HistoryItem { Title = title.Name, TitleName = title.Name, Imdb = imdb, Kind = title.Kind == "tv" ? "tv" : "movie", Poster = title.Poster, At = Store.Now };
            foreach (var ep in sorted)
            {
                Stremio.Watched(at, ep);
                Nuvio.Watched(at, ep);
                foreach (var tracker in Trackers.All) tracker.Finished(at, ep);
            }
            foreach (var ep in perSeason) AniList.Finished(at, ep);
        }
        else
        {
            foreach (var ep in sorted)
            {
                Stremio.Unwatched(title, ep);
                Nuvio.Unwatched(imdb, ep);
                foreach (var tracker in Trackers.All) tracker.Unwatched(imdb, ep);
            }
            foreach (var ep in perSeason) AniList.Unwatched(imdb, ep);
        }
        Changed?.Invoke();
    }

    /// <summary>A season's (or, with null, every season's) episodes that are out: what its tick marks.</summary>
    public static List<(int Season, int Episode)?> OutIn(Title title, int? season) =>
        title.Episodes.Where(e => e.Season > 0 && (season is null || e.Season == season)
                && (string.IsNullOrEmpty(e.Released) || string.CompareOrdinal(e.Released[..Math.Min(10, e.Released.Length)], DateTime.UtcNow.ToString("yyyy-MM-dd")) <= 0))
            .Select(e => ((int, int)?)(e.Season, e.Number)).ToList();
}
