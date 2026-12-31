using System.Globalization;

namespace Watchly.Core;

/// <summary>
/// core Inbox: what Watchly told the viewer — new episodes, an update — kept per profile, newest first, for the
/// Notifications tab. <see cref="Note.Imdb"/> is the title a click opens.
/// </summary>
public static class Inbox
{
    public sealed record Note(string Id, string Title, string Text, long At, string? Imdb = null, string? Kind = null);

    const string Key = "inbox";
    const string ReadKey = "inbox-read";
    /// <summary>Older ones go. Calibration knob.</summary>
    const int Max = 60;

    public static event Action? Changed;

    public static List<Note> Items => Store.LoadOwn(Key, new List<Note>());

    /// <summary>Everything up to this was seen on the Notifications tab.</summary>
    public static long ReadAt => Store.LoadOwn(ReadKey, 0L);

    public static int Unseen => Items.Count(n => n.At > ReadAt) + AniList.Unread;

    /// <summary>For the profile <paramref name="owner"/>, in use or not. A note already kept (by its id) isn't added again.</summary>
    public static void Add(string owner, Note note)
    {
        var now = Store.LoadOf(owner, Key, new List<Note>());
        if (now.Any(n => n.Id == note.Id)) return;
        Store.SaveOf(owner, Key, new[] { note }.Concat(now).Take(Max).ToList());
        Changed?.Invoke();
    }

    public static void MarkRead()
    {
        Store.SaveOwn(ReadKey, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Changed?.Invoke();
    }

    public static void Clear()
    {
        Store.SaveOwn(Key, new List<Note>());
        Changed?.Invoke();
    }
}

/// <summary>
/// core NewEpisodes.alerts: for every profile but the kids', its followed series (watched or saved) with episodes out
/// since it was last told. A show met for the first time only sets its baseline, so turning alerts on never floods.
/// </summary>
// ponytail: only while the app runs; the phone checks in the background.
public static class NewEpisodes
{
    const string Alerted = "alerted-counts";
    /// <summary>Each show is one metadata request on a cold cache.</summary>
    const int MaxShows = 25;

    static bool Aired(Episode e, DateTime now) =>
        e.Season > 0 && e.Released is { Length: >= 10 } r && DateTime.TryParseExact(r[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at <= now;

    public static async Task Check()
    {
        foreach (var p in Profiles.Load().Where(p => !p.Kids)) await Check(p.Id);
    }

    /// <summary>The series a profile has watched or saved, newest first.</summary>
    internal static List<string> Followed(string id) =>
        Followed(Store.LoadOf(id, "torrent-history", new List<HistoryItem>()), Store.LoadOf(id, "saved", new List<SavedTitle>()));

    static List<string> Followed(IEnumerable<HistoryItem> history, IEnumerable<SavedTitle> saved) =>
        history.Where(h => h.Kind == "tv").OrderByDescending(h => h.At).Select(h => h.Imdb)
            .Concat(saved.Where(s => s.Kind == "tv").OrderByDescending(s => s.At).Select(s => (string?)s.Imdb))
            .OfType<string>().Where(i => i.StartsWith("tt")).Distinct().Take(MaxShows).ToList();

    /// <summary>Home's own count of what was out when each show's page was last opened; <see cref="Alerted"/> is what a notification told.</summary>
    const string Looked = "aired-counts";

    static int AiredCount(Title t) => t.Episodes.Count(e => Aired(e, DateTime.UtcNow));

    /// <summary>core compare: the shows with more episodes out than <paramref name="known"/> says, and the counts with each show met for the first time added.</summary>
    public static (List<(Title Title, int Count)> Fresh, Dictionary<string, int> Next) Compare(IEnumerable<Title> titles, IReadOnlyDictionary<string, int> known)
    {
        var fresh = new List<(Title, int)>();
        var next = new Dictionary<string, int>(known);
        foreach (var t in titles.Where(t => t.Episodes.Count > 0))
        {
            var aired = AiredCount(t);
            if (!known.TryGetValue(t.Imdb, out var seen)) next[t.Imdb] = aired;
            else if (aired > seen) fresh.Add((t, aired - seen));
        }
        return (fresh, next);
    }

    /// <summary>Home's New Episodes row for the profile in use.</summary>
    public static async Task<List<(Title Title, int Count)>> Fresh(IEnumerable<HistoryItem> history, IEnumerable<SavedTitle> saved)
    {
        var titles = (await Task.WhenAll(Followed(history, saved).Select(id => Meta.LoadTitle(id, "tv")))).OfType<Title>().ToList();
        // Read after the lookups: a page opened meanwhile has set its own.
        var known = Store.LoadOwn(Looked, new Dictionary<string, int>());
        var (fresh, next) = Compare(titles, known);
        if (next.Count != known.Count) Store.SaveOwn(Looked, next);
        return fresh;
    }

    /// <summary>The show's page is open: nothing of it is new any more. A shelf's entry of it has no episodes, and says nothing.</summary>
    public static void MarkSeen(Title t)
    {
        if (t.Kind != "tv" || t.Episodes.Count == 0) return;
        var known = Store.LoadOwn(Looked, new Dictionary<string, int>());
        var aired = AiredCount(t);
        if (known.GetValueOrDefault(t.Imdb, -1) == aired) return;
        known[t.Imdb] = aired;
        Store.SaveOwn(Looked, known);
    }

    static async Task Check(string id)
    {
        var now = DateTime.UtcNow;
        var shows = Followed(id);
        if (shows.Count == 0) return;
        // Deleted while its shows were looked up: nothing is written for it, or its files would be back.
        bool StillThere() => Profiles.Load().Any(p => p.Id == id);
        var known = Store.LoadOf(id, Alerted, new Dictionary<string, int>());
        var next = new Dictionary<string, int>(known);
        foreach (var imdb in shows)
        {
            Title? t;
            try { t = await Meta.LoadTitle(imdb, "tv"); } catch { continue; }
            if (!StillThere()) return;
            if (t is null || t.Episodes.Count == 0) continue;
            var aired = t.Episodes.Where(e => Aired(e, now)).ToList();
            next[imdb] = aired.Count;
            if (!known.TryGetValue(imdb, out var seen) || aired.Count <= seen) continue;
            var latest = aired.OrderBy(e => e.Released![..10]).ThenBy(e => e.Season).ThenBy(e => e.Number).Last();
            var count = aired.Count - seen;
            var name = latest.Name is { Length: > 0 } n && !n.StartsWith("Episode") ? $" · {n}" : "";
            Inbox.Add(id, new Inbox.Note($"ep:{imdb}:{latest.Season}:{latest.Number}", t.Name,
                $"New episode: {(count > 1 ? $"{count} new episodes, the latest is " : "")}S{latest.Season}:E{latest.Number}{name}",
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), imdb, "tv"));
        }
        if (StillThere()) Store.SaveOf(id, Alerted, next);
    }
}
