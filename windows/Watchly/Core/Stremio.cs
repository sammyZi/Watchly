using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Watchly.Core;

/// <summary>Where the viewer stopped, on any device: <see cref="Progress"/> is 0–100, <see cref="Seconds"/> the spot itself when known. <see cref="Ep"/> is null for a film.</summary>
public sealed record StremioPaused(string Imdb, string Title, string? Year, (int Season, int Episode)? Ep, double Progress, double? Seconds = null, long LeftAt = 0)
{
    public string Kind => Ep is null ? "movie" : "tv";
}

/// <summary>A title in the viewer's Stremio library: <see cref="Last"/> is "S01E05" for a show, <see cref="At"/> an ISO time, newest sorting first.</summary>
public sealed record StremioSeen(string Imdb, string Title, string? Year, string Kind, string At, string? Last);

/// <summary>What Stremio knows: films watched through, episodes, what was left part-way, and the library itself (newest first).</summary>
public sealed record StremioLibrary(
    HashSet<string> Films,
    Dictionary<string, HashSet<(int Season, int Episode)>> Episodes,
    List<StremioPaused> Paused,
    List<StremioSeen> Seen)
{
    public static readonly StremioLibrary Empty = new(new(), new(), new(), new());

    /// <summary>When each title was last played through, on any device, and not left part-way since.</summary>
    public Dictionary<string, long> FinishedAt { get; init; } = new();

    /// <summary>Played here, then finished on another device: this PC's own spot is out of date. A play here since keeps it.</summary>
    public bool FinishedSince(HistoryItem item)
    {
        if (item.Imdb is not { } imdb) return false;
        if (FinishedAt.TryGetValue(imdb, out var at) && at > item.LastPlayed) return true;
        // A series moved on there: the episode left here is watched there, and another is left part-way since — which
        // (Nuvio) takes the show's finish time away, so the check above misses it (core finishedSince).
        if (History.LeftOn(item) is not { } ep) return false;
        return (Episodes.GetValueOrDefault(imdb)?.Contains(ep) ?? false) && Paused.Any(p => p.Imdb == imdb && p.Ep != ep && p.LeftAt > item.LastPlayed);
    }

    /// <summary>With <paramref name="more"/> watched, title by title.</summary>
    public StremioLibrary WithEpisodes(Dictionary<string, HashSet<(int Season, int Episode)>> more)
    {
        var all = new Dictionary<string, HashSet<(int Season, int Episode)>>(Episodes);
        foreach (var (id, eps) in more) all[id] = eps.Union(all.GetValueOrDefault(id) ?? new()).ToHashSet();
        return this with { Episodes = all };
    }

    /// <summary>
    /// core goneOnWith: what is left part-way on other devices and not on this PC, for Continue Watching — titles never
    /// played here, and those gone on with there since: a series on to its next episode had no card here at all.
    /// </summary>
    public IEnumerable<StremioPaused> GoneOnWith(IEnumerable<StremioPaused> paused, IEnumerable<HistoryItem> items)
    {
        var here = History.LatestPerTitle(items);
        return paused.Where(p => here.All(h => h.Imdb != p.Imdb || (FinishedSince(h) && p.LeftAt > h.LastPlayed))).DistinctBy(p => p.Imdb);
    }

    public double? PausedAt(string imdb, (int, int)? ep) => Paused.FirstOrDefault(p => p.Imdb == imdb && p.Ep == ep)?.Progress;

    public double? PausedSeconds(string imdb, (int, int)? ep) => Paused.FirstOrDefault(p => p.Imdb == imdb && p.Ep == ep)?.Seconds;

    /// <summary>Stremio's titles that <paramref name="items"/> never played — a reinstall, another device — paused ones first.</summary>
    public List<StremioSeen> NotIn(IEnumerable<HistoryItem> items)
    {
        var here = items.Select(i => i.Imdb).Where(i => i is not null).ToHashSet();
        var left = Paused.Select(p => new StremioSeen(p.Imdb, p.Title, p.Year, p.Kind, "", p.Ep is { } e ? $"S{e.Season:00}E{e.Episode:00}" : null));
        return left.Concat(Seen).Where(s => !here.Contains(s.Imdb)).DistinctBy(s => s.Imdb).ToList();
    }
}

/// <summary>
/// The viewer's Stremio account (tv/core Stremio.kt): sign in by a code approved on link.stremio.com
/// (no password here), then the library, where films were left and what was finished come and go both
/// ways, and the account's addons come across. The key is per profile, encrypted with DPAPI like the
/// SubDL key; the guest's stays in memory.
/// </summary>
public static class Stremio
{
    const string Api = "https://api.strem.io/api";
    const string LinkApi = "https://link.stremio.com/api";
    /// <summary>How far in counts as watched.</summary>
    public const double WatchedAt = 0.8;
    /// <summary>Per profile: My List titles already put in the account's library, so one removed there stays removed.</summary>
    const string ListSentKey = "stremio-list-sent";

    /// <summary>Signed in or out, or the library moved. Raised on whichever thread did it.</summary>
    public static event Action? Changed;

    public static bool Connected => key is not null;
    /// <summary>The account's email, for "Signed in as".</summary>
    public static string? Email { get; private set; }
    public static StremioLibrary Library { get; private set; } = StremioLibrary.Empty;

    /// <summary>What the viewer is shown to sign in: <see cref="Code"/>, and its page <see cref="Link"/> on link.stremio.com.</summary>
    public sealed record DeviceCode(string Code, string Link, int ExpiresIn, int Interval);

    static string profile = "";
    static bool guest;
    static string? key;

    static string FileOf(string id) => Path.Combine(Store.Root, $"stremio_{(id.Length > 0 ? id : "owner")}.bin");

    // ── Parsing (StremioTest.kt) ────────────────────────────────────────────

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static long Long(JsonNode? n) =>
        n is JsonValue && double.TryParse(n.ToJsonString().Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (long)d : 0;

    static bool Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>Stremio's link sign-in: a short code, and its page on link.stremio.com where a signed-in viewer approves it.</summary>
    public static DeviceCode ParseLink(string json)
    {
        var o = JsonNode.Parse(json);
        var r = o?["result"] ?? o;
        var code = Str(r?["code"]) ?? throw new InvalidOperationException("Stremio sent no code");
        // ponytail: ten minutes is a guess at the code's life; the poll stops there and the viewer asks again.
        return new(code, Str(r?["link"]) ?? $"https://link.stremio.com/{code}", 600, 3);
    }

    /// <summary>The account's key once the code is approved; null while it waits (Stremio answers an error until then).</summary>
    public static string? ParseLinkRead(string json)
    {
        try { return Str(JsonNode.Parse(json)?["result"]?["authKey"]); }
        catch { return null; }
    }

    /// <summary>"tt0944947:1:2" → S1E2; null for a film's id or one that names no episode.</summary>
    public static (int Season, int Episode)? EpOfVideo(string? videoId)
    {
        var parts = videoId?.Split(':');
        if (parts is null || parts.Length < 3) return null;
        return int.TryParse(parts[^2], out var s) && int.TryParse(parts[^1], out var e) ? (s, e) : null;
    }

    internal static string IsoNow(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>Stremio's times, with or without the milliseconds; null for anything else.</summary>
    public static long? IsoMs(string? s) =>
        s is not null && DateTimeOffset.TryParseExact(s, new[] { "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'" }, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
            ? t.ToUnixTimeMilliseconds() : null;

    /// <summary>
    /// datastoreGet's library items. Watched through is <c>timesWatched</c> or <c>flaggedWatched</c>; part-way is a
    /// <c>timeOffset</c> short of <see cref="WatchedAt"/>; the library is what is neither <c>removed</c> nor only <c>temp</c>.
    /// Of a series this has the episode last played; the others are in its <c>watched</c> (<see cref="StremioWatched"/>), which <see cref="Pull"/> adds.
    /// </summary>
    public static StremioLibrary ParseLibrary(IEnumerable<JsonObject> items)
    {
        var films = new HashSet<string>();
        var episodes = new Dictionary<string, HashSet<(int, int)>>();
        var paused = new List<(string At, StremioPaused P)>();
        var seen = new List<StremioSeen>();
        var finished = new Dictionary<string, long>();
        foreach (var it in items)
        {
            if (Str(it["_id"]) is not { } id) continue;
            var kind = Addons.KindOfType(Str(it["type"]) ?? "movie");
            var state = it["state"] as JsonObject ?? new JsonObject();
            var name = Str(it["name"]) ?? "";
            var at = Str(state["lastWatched"]) ?? Str(it["_mtime"]) ?? "";
            var through = Long(state["timesWatched"]) > 0 || Long(state["flaggedWatched"]) > 0;
            var ep = kind == "tv" ? EpOfVideo(Str(state["video_id"])) : null;
            if (through && kind == "movie") films.Add(id);
            var offset = Long(state["timeOffset"]);
            var duration = Long(state["duration"]);
            var part = duration > 0 ? (double)offset / duration : 0;
            if (through && ep is { } done && part == 0)
            {
                if (!episodes.TryGetValue(id, out var set)) episodes[id] = set = new();
                set.Add(done);
            }
            if (through && part == 0 && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, out var when)) finished[id] = when.ToUnixTimeMilliseconds();
            if (offset > 0 && part >= 0.02 && part < WatchedAt && (kind == "movie" || ep is not null))
                paused.Add((at, new StremioPaused(id, name, null, ep, part * 100, offset / 1000.0, DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, out var left) ? left.ToUnixTimeMilliseconds() : 0)));
            if (!Bool(it["removed"]) && !Bool(it["temp"]))
                seen.Add(new(id, name, null, kind, at, ep is { } e ? $"S{e.Season:00}E{e.Episode:00}" : null));
        }
        return new(films, episodes,
            paused.OrderByDescending(p => p.At, StringComparer.Ordinal).Select(p => p.P).ToList(),
            seen.OrderByDescending(s => s.At, StringComparer.Ordinal).ToList()) { FinishedAt = finished };
    }

    /// <summary>
    /// A library item as Stremio's own apps read it: <paramref name="old"/> as stored with <paramref name="change"/> made
    /// to its state, or a new one with every field present and typed — an item missing one could break the viewer's
    /// library there. A new item is <c>temp</c> (in Continue Watching only) unless <paramref name="inLibrary"/> says otherwise.
    /// </summary>
    public static JsonObject LibraryItem(JsonObject? old, string id, string name, string type, string? poster, bool? inLibrary = null, long? now = null, Action<JsonObject>? change = null)
    {
        var stamp = IsoNow(now ?? Store.Now);
        var o = old?.DeepClone() as JsonObject ?? new JsonObject
        {
            ["_id"] = id, ["name"] = name, ["type"] = type, ["poster"] = poster, ["posterShape"] = "poster",
            ["removed"] = false, ["temp"] = true, ["_ctime"] = stamp,
            ["behaviorHints"] = new JsonObject { ["defaultVideoId"] = null, ["featuredVideoId"] = null, ["hasScheduledVideos"] = false },
        };
        if (o["state"] is not JsonObject state)
        {
            state = new JsonObject();
            o["state"] = state;
        }
        foreach (var k in new[] { "timeWatched", "timeOffset", "overallTimeWatched", "timesWatched", "flaggedWatched", "duration" })
            if (!state.ContainsKey(k)) state[k] = 0;
        foreach (var k in new[] { "lastWatched", "video_id", "watched" })
            if (!state.ContainsKey(k)) state[k] = null;
        if (!state.ContainsKey("noNotif")) state["noNotif"] = false;
        change?.Invoke(state);
        o["_mtime"] = stamp;
        if (inLibrary is bool on)
        {
            o["removed"] = !on;
            o["temp"] = false;
        }
        return o;
    }

    /// <summary>How long a change can have waited to be sent and still be the last word: clocks differ from device to device.</summary>
    const long LateMs = 5 * 60_000;

    /// <summary>
    /// The library item <paramref name="old"/> with one change made here (<paramref name="row"/>, as <see cref="Update"/>
    /// queues it). One that waited for the network leaves the state alone if the title was watched since, on another device;
    /// not its episodes' own ticks, which say nothing of each other. Those need the series' <paramref name="videos"/>.
    /// </summary>
    public static JsonObject WithChange(JsonObject? old, JsonObject row, long now, List<StremioVideo>? videos = null)
    {
        var at = Long(row["at"]);
        var since = now - at > LateMs && (IsoMs(Str(old?["state"]?["lastWatched"])) ?? 0) > at;
        return LibraryItem(old, Str(row["id"])!, Str(row["name"]) ?? "", Str(row["type"])!, Str(row["poster"]), row["inLibrary"] is { } on ? Bool(on) : null, now, s =>
        {
            if (videos is not null && StremioWatched.With(Str(s["watched"]), videos, EpsIn(row), Bool(row["on"])) is { } watched) s["watched"] = watched;
            if (since || (row["only"] is JsonArray only && only.All(v => Str(v) != Str(s["video_id"])))) return;
            foreach (var (k, v) in row["state"] as JsonObject ?? new()) s[k] = v?.DeepClone();
            if (Bool(row["played"])) s["timesWatched"] = Long(s["timesWatched"]) + 1;
        });
    }

    /// <summary>The episodes a queued change (<see cref="WithChange"/>) ticks or unticks.</summary>
    static HashSet<(int Season, int Episode)> EpsIn(JsonObject row) =>
        (row["eps"] as JsonArray ?? new()).Select(e => EpOfVideo($"tt:{Str(e)}")).OfType<(int Season, int Episode)>().ToHashSet();

    static JsonArray EpsOf(IEnumerable<(int Season, int Episode)> eps) => new(eps.Select(e => (JsonNode)$"{e.Season}:{e.Episode}").ToArray());

    /// <summary>core localWatched, its episodes: what this PC has watched through, by each file's season and number.</summary>
    public static Dictionary<string, HashSet<(int Season, int Episode)>> WatchedHere(IEnumerable<HistoryItem> items)
    {
        var @out = new Dictionary<string, HashSet<(int, int)>>();
        foreach (var item in items.Where(h => h.Kind == "tv" && h.Imdb is not null))
            foreach (var file in item.Files ?? new())
            {
                if (item.PositionOf(file.Index) is not double at || item.DurationOf(file.Index) is not double of || of <= 0 || at / of < WatchedAt) continue;
                if ((Search.ParseEpisode(file.Name) ?? (file.Index == item.LastFileIndex ? History.LeftOn(item) : null)) is not { } ep) continue;
                if (!@out.TryGetValue(item.Imdb!, out var eps)) @out[item.Imdb!] = eps = new();
                eps.Add(ep);
            }
        return @out;
    }

    static string TypeOf(string? kind) => kind == "movie" ? "movie" : "series";

    /// <summary>
    /// What this PC played that Stremio hasn't heard of — from before signing in, or while offline: per title its
    /// latest play, past <see cref="WatchedAt"/> as watched, else its paused spot. Stremio's own item wins when it was
    /// watched since; the play's own time goes up as lastWatched, so the next open doesn't send it again.
    /// A play with no id (a pasted link) or episode can't be placed.
    /// </summary>
    public static List<JsonObject> Backlog(IEnumerable<HistoryItem> items, IReadOnlyDictionary<string, JsonObject> remote)
    {
        var @out = new List<JsonObject>();
        foreach (var item in History.LatestPerTitle(items))
        {
            if (item.Imdb is not { } id || item.LastFileIndex is not int i || item.PositionOf(i) is not double at || item.DurationOf(i) is not double of || of <= 0) continue;
            var r = at / of;
            if (r < 0.02) continue;
            var old = remote.GetValueOrDefault(id);
            if ((IsoMs(Str(old?["state"]?["lastWatched"])) ?? 0) >= item.At) continue;
            var film = item.Kind == "movie";
            (int Season, int Episode)? ep = null;
            if (!film)
            {
                if (item.Files?.FirstOrDefault(f => f.Index == i)?.Name is not { } file || Search.ParseEpisode(file) is not { } e) continue;
                ep = e;
            }
            @out.Add(LibraryItem(old, id, item.DisplayName.Split(" · ")[0], film ? "movie" : "series", History.IsRemote(item.Poster) ? item.Poster : null, now: item.At, change: s =>
            {
                s["lastWatched"] = IsoNow(item.At);
                if (ep is { } x) s["video_id"] = $"{id}:{x.Season}:{x.Episode}";
                if (r >= WatchedAt)
                {
                    s["timesWatched"] = Long(s["timesWatched"]) + 1;
                    s["flaggedWatched"] = 1;
                    s["timeOffset"] = 0;
                }
                else
                {
                    s["timeOffset"] = (long)(at * 1000);
                    s["duration"] = (long)(of * 1000);
                }
            }));
        }
        return @out;
    }

    /// <summary>Stremio's own addons Watchly has its own of, so never brings across (nor takes away).</summary>
    static readonly HashSet<string> StremioOwn = new() { "com.linvo.cinemeta", "org.stremio.local" };

    /// <summary>
    /// An entry of the account's collection that is Stremio's business, not Watchly's: protected, one Watchly has
    /// its own of, or on the viewer's own machine. Never imported here, and never removed from there.
    /// </summary>
    public static bool StremioKeeps(JsonObject entry) =>
        Bool(entry["flags"]?["protected"]) ||
        (Str(entry["manifest"]?["id"]) is { } id && StremioOwn.Contains(id)) ||
        Regex.IsMatch(Str(entry["transportUrl"]) ?? "", @"^https?://(127\.0\.0\.1|localhost)", RegexOptions.IgnoreCase);

    /// <summary>One of Watchly's addons as an entry in a Stremio account's collection.</summary>
    public static JsonObject Descriptor(Addon a) => new()
    {
        ["transportUrl"] = $"{a.Url}/manifest.json",
        ["transportName"] = "http",
        ["manifest"] = JsonNode.Parse(a.Manifest),
        ["flags"] = new JsonObject { ["official"] = false, ["protected"] = false },
    };

    /// <summary>
    /// What was added, removed or moved here that the account hasn't been told of yet. By <see cref="Mark"/>, not by
    /// link: this is kept in plain text, and an addon's link can carry a debrid key.
    /// </summary>
    public sealed record AddonChanges(List<string> Added, List<string> Removed, bool Moved)
    {
        public static readonly AddonChanges None = new(new(), new(), false);

        /// <summary>These, and what turned <paramref name="before"/> into <paramref name="now"/>.</summary>
        public AddonChanges With(IEnumerable<Addon> before, IEnumerable<Addon> now)
        {
            var (was, are) = (before.Select(a => Mark(a.Url)).ToList(), now.Select(a => Mark(a.Url)).ToList());
            return new(Added.Union(are.Except(was)).Intersect(are).ToList(), Removed.Union(was.Except(are)).Except(are).ToList(),
                Moved || !was.Intersect(are).SequenceEqual(are.Intersect(was)));
        }
    }

    public static string Mark(string url) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16];

    /// <summary>
    /// The account's collection with this PC's <paramref name="changes"/>: only what was removed here goes, only what was
    /// added here comes, at the end; every other entry stays where and as Stremio sent it — one this PC never had was
    /// added elsewhere, and is not ours to take. Moved here, the addons both have take <paramref name="mine"/>'s order
    /// in the places they already held.
    /// </summary>
    public static List<JsonObject> Mirrored(IReadOnlyList<JsonObject> collection, IReadOnlyList<Addon> mine, AddonChanges changes)
    {
        static string? Url(JsonObject e) => Addons.Base(Str(e["transportUrl"]) ?? "");
        var left = collection.Where(e => StremioKeeps(e) || Url(e) is not { } u || !changes.Removed.Contains(Mark(u))).ToList();
        var had = left.Select(Url).ToHashSet();
        if (changes.Moved)
        {
            int At(JsonObject e) => StremioKeeps(e) ? -1 : mine.ToList().FindIndex(a => a.Url == Url(e));
            var ours = new Queue<JsonObject>(left.Where(e => At(e) >= 0).OrderBy(At));
            left = left.Select(e => At(e) >= 0 ? ours.Dequeue() : e).ToList();
        }
        return left.Concat(mine.Where(a => !had.Contains(a.Url) && changes.Added.Contains(Mark(a.Url))).Select(Descriptor)).ToList();
    }

    /// <summary>
    /// <paramref name="up"/> with My List added to the account's library: each title saved here that isn't in it —
    /// absent, removed, or only seen once (temp) — goes in, unless it was sent before (<paramref name="sent"/>):
    /// one taken out there on purpose stays out. Nothing is ever removed this way.
    /// </summary>
    public static Dictionary<string, JsonObject> WithMyList(IReadOnlyDictionary<string, JsonObject> up, IReadOnlyDictionary<string, JsonObject> remote, IEnumerable<SavedTitle> saved, ISet<string> sent)
    {
        var @out = up.ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var s in saved)
        {
            if (s.List != "later" || sent.Contains(s.Imdb)) continue;
            var now = @out.GetValueOrDefault(s.Imdb) ?? remote.GetValueOrDefault(s.Imdb);
            if (now is not null && !Bool(now["removed"]) && !Bool(now["temp"])) continue;
            @out[s.Imdb] = LibraryItem(now, s.Imdb, s.Title, TypeOf(s.Kind), s.Poster, inLibrary: true);
        }
        return @out;
    }

    // ── The account ─────────────────────────────────────────────────────────

    /// <summary>On every profile switch, like History.Load.</summary>
    public static void Load(string id, bool isGuest)
    {
        profile = id;
        guest = isGuest;
        var stored = isGuest ? null : Read(id);
        key = stored?.Key;
        Email = stored?.Email;
        Library = StremioLibrary.Empty;
        Changed?.Invoke();
        _ = Pull();
        // Addons changed while offline, or just before the app closed.
        SendAddons();
    }

    public static void Forget(string id)
    {
        try { File.Delete(FileOf(id)); } catch { }
    }

    static (string Key, string? Email)? Read(string id)
    {
        try
        {
            if (!File.Exists(FileOf(id))) return null;
            var o = JsonNode.Parse(Encoding.UTF8.GetString(Secrets.Unprotect(File.ReadAllBytes(FileOf(id)))));
            return Str(o?["authKey"]) is { } k ? (k, Str(o?["email"])) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Memory only for the guest watching; <paramref name="owner"/>'s own file otherwise, and live if it is the one watching.</summary>
    static void Save(string? next, string? email, string owner)
    {
        if (!(guest && owner == profile))
        {
            try
            {
                if (next is null) File.Delete(FileOf(owner));
                else
                {
                    Store.WriteBytes(FileOf(owner), Secrets.Protect(Encoding.UTF8.GetBytes(new JsonObject { ["authKey"] = next, ["email"] = email }.ToJsonString())));
                }
            }
            catch (Exception e)
            {
                Log.Warn("stremio", $"Could not store the sign-in: {e.Message}");
            }
        }
        if (next is null)
        {
            // The next account signed in to is not the one these were for, and hasn't got My List yet.
            Queue.Clear(owner);
            Store.SaveOf(owner, ListSentKey, new List<string>());
            lock (ToldGate) Store.SaveOf(owner, ToldKey, new Dictionary<string, List<string>>());
        }
        if (owner != profile) return;
        key = next;
        Email = email;
        if (next is null)
        {
            Library = StremioLibrary.Empty;
            // The next account signed in to was never this one's to take addons from.
            Store.RemoveOwn(ChangesKey);
        }
        Changed?.Invoke();
    }

    /// <summary>One call to Stremio's API; a session it no longer knows signs this profile out.</summary>
    static async Task<JsonNode> Call(string method, JsonObject body, string owner)
    {
        var k = (owner == profile ? key : Read(owner)?.Key) ?? throw new InvalidOperationException("Not signed in to Stremio");
        body["authKey"] = k;
        var o = await Net.PostJson($"{Api}/{method}", body).ConfigureAwait(false) ?? throw new InvalidOperationException("Stremio sent nothing");
        if (o["error"] is JsonObject e)
        {
            if (Long(e["code"]) == 1) Save(null, null, owner);
            throw new HttpRequestException(Str(e["message"]) ?? "Stremio said no", null, System.Net.HttpStatusCode.BadRequest);
        }
        return o;
    }

    /// <summary>One library item read, changed and written back (<see cref="WithChange"/>), one at a time: two reads before either write lost one.</summary>
    static readonly Outbox Queue = new("stremio-queue", async (row, owner) =>
    {
        var got = await Call("datastoreGet", new JsonObject { ["collection"] = "libraryItem", ["ids"] = new JsonArray(Str(row["id"])), ["all"] = false }, owner).ConfigureAwait(false);
        // An answer with no list is not "nothing there": the item would be written over with a new one.
        var old = (got["result"] as JsonArray ?? throw new IOException("Stremio sent no library")).OfType<JsonObject>().FirstOrDefault();
        var (id, eps, on) = (Str(row["id"])!, EpsIn(row), Bool(row["on"]));
        // Cinemeta not answering doesn't hold the change back: what was watched goes up at the next pull (SendEpisodes).
        var videos = eps.Count == 0 ? null : await VideosOf(id, Str(old?["state"]?["watched"]), eps).ConfigureAwait(false);
        await Call("datastorePut", new JsonObject { ["collection"] = "libraryItem", ["changes"] = new JsonArray(WithChange(old, row, Store.Now, videos)) }, owner).ConfigureAwait(false);
        if (eps.Count > 0 && (videos is { Count: > 0 } || !on)) Tell(owner, new() { [id] = eps }, on);
    });

    /// <summary>The series' videos, for <paramref name="field"/>'s bits and <paramref name="eps"/>; null when they can't be had.</summary>
    static async Task<List<StremioVideo>?> VideosOf(string id, string? field, HashSet<(int Season, int Episode)>? eps = null)
    {
        try
        {
            return await Meta.StremioVideos(id, all => StremioWatched.Read(field, all) is not null && (eps is null || eps.IsSubsetOf(all.Select(v => (v.Season, v.Episode))))).ConfigureAwait(false);
        }
        catch { return null; }
    }

    /// <summary>Per profile: the episodes watched here that the account was told of, so one unticked on another device isn't ticked again.</summary>
    const string ToldKey = "stremio-told";
    static readonly object ToldGate = new();

    static Dictionary<string, HashSet<(int Season, int Episode)>> Told(string owner) => Store.LoadOf(owner, ToldKey, new Dictionary<string, List<string>>())
        .ToDictionary(p => p.Key, p => (p.Value ?? new()).Select(e => EpOfVideo($"tt:{e}")).OfType<(int Season, int Episode)>().ToHashSet());

    static void Tell(string owner, Dictionary<string, HashSet<(int Season, int Episode)>> eps, bool on = true)
    {
        lock (ToldGate)
        {
            var all = Told(owner);
            foreach (var (id, e) in eps) all[id] = (on ? (all.GetValueOrDefault(id) ?? new()).Union(e) : (all.GetValueOrDefault(id) ?? new()).Except(e)).ToHashSet();
            Store.SaveOf(owner, ToldKey, all.ToDictionary(p => p.Key, p => p.Value.Select(e => $"{e.Season}:{e.Episode}").ToList()));
        }
    }

    /// <summary>Each series' <c>watched</c> as last read, and the episodes in it: most are the same at the next pull.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Field, HashSet<(int Season, int Episode)> Eps)> ReadBefore = new();

    static List<(string Id, string Field)> FieldsOf(Dictionary<string, JsonObject> items) =>
        items.Where(p => p.Key.StartsWith("tt") && Str(p.Value["type"]) == "series" && !string.IsNullOrWhiteSpace(Str(p.Value["state"]?["watched"])))
            .Select(p => (p.Key, Str(p.Value["state"]!["watched"])!)).ToList();

    /// <summary>The episodes watched of each series among <paramref name="items"/>: what is known already, or (<paramref name="ask"/>) with its list of videos asked for.</summary>
    static async Task<Dictionary<string, HashSet<(int Season, int Episode)>>> EpisodesIn(Dictionary<string, JsonObject> items, bool ask)
    {
        // A few at a time: a big library is hundreds of series.
        using var turn = new SemaphoreSlim(4);
        var read = await Task.WhenAll(FieldsOf(items).Select(async s =>
        {
            if (ReadBefore.TryGetValue(s.Id, out var had) && had.Field == s.Field) return (s.Id, Eps: (HashSet<(int Season, int Episode)>?)had.Eps);
            if (!ask) return (s.Id, Eps: null);
            await turn.WaitAsync().ConfigureAwait(false);
            try
            {
                var eps = await VideosOf(s.Id, s.Field).ConfigureAwait(false) is { } videos ? StremioWatched.Read(s.Field, videos) : null;
                if (eps is not null) ReadBefore[s.Id] = (s.Field, eps);
                return (s.Id, Eps: eps);
            }
            finally { turn.Release(); }
        })).ConfigureAwait(false);
        return read.Where(r => r.Eps is not null).ToDictionary(r => r.Id, r => r.Eps!);
    }

    /// <summary>
    /// Every episode watched here that the account was never told of: it was only sent the last one, so a series gone on
    /// with on another device had its earlier episodes unwatched there. Only of series in the account already, and through
    /// the <see cref="Queue"/>, so none of these writes undoes another change. <paramref name="there"/> is what the account has.
    /// </summary>
    static async Task SendEpisodes(string owner, Dictionary<string, JsonObject> items, Dictionary<string, HashSet<(int Season, int Episode)>> there)
    {
        var before = Told(owner);
        var here = (StremioLibrary.Empty with { Episodes = WatchedHere(History.Load()) }).WithEpisodes(Marks.Library.Episodes).Episodes;
        if (owner != profile) return;
        var (known, sent, shows) = (new Dictionary<string, HashSet<(int Season, int Episode)>>(), 0, 0);
        foreach (var (id, eps) in here)
        {
            if (!items.TryGetValue(id, out var item) || Str(item["type"]) != "series") continue;
            var fresh = eps.Except(before.GetValueOrDefault(id) ?? new()).ToHashSet();
            var has = there.GetValueOrDefault(id) ?? new();
            if (fresh.Overlaps(has)) known[id] = fresh.Intersect(has).ToHashSet();
            var missing = fresh.Except(has).ToHashSet();
            if (missing.Count == 0) continue;
            // Not one whose list of videos can't be had, or hasn't got them: its item would be written again, for nothing, at every pull.
            var field = Str(item["state"]?["watched"]);
            if (await VideosOf(id, field, missing).ConfigureAwait(false) is not { } videos || StremioWatched.Read(field, videos) is null || !videos.Any(v => missing.Contains((v.Season, v.Episode)))) continue;
            Queue.Add(owner, new JsonObject { ["id"] = id, ["name"] = "", ["type"] = "series", ["at"] = Store.Now, ["eps"] = EpsOf(missing), ["on"] = true });
            (sent, shows) = (sent + missing.Count, shows + 1);
        }
        if (known.Count > 0) Tell(owner, known);
        if (sent == 0) return;
        await Queue.Flush(owner).ConfigureAwait(false);
        Log.Info("stremio", $"sent {sent} episodes watched here, of {shows} series");
    }

    // Back online: what couldn't be sent goes.
    static Stremio() => Net.OnlineChanged += () => { if (Net.IsOnline) Flush(); };

    static void Flush()
    {
        if (key is null) return;
        var owner = profile;
        _ = Task.Run(async () =>
        {
            try { await Queue.Flush(owner); }
            catch (Exception e) { Log.Warn("stremio", $"waiting to be sent: {e.Message}"); }
        });
    }

    static HashSet<string> ListSent() => Store.LoadOwn(ListSentKey, new List<string>()).ToHashSet();

    /// <summary>
    /// The viewer's library and paused playbacks — and, up the other way, whatever this PC played that the account
    /// hasn't got (<see cref="Backlog"/>) and My List from before signing in, in one write. Every open and every
    /// sign-in, so plays from before signing in, or offline, need no remembering. Off the network, it all stays as it was.
    /// </summary>
    public static async Task Pull()
    {
        if (key is not { } account) return;
        var owner = profile;
        try
        {
            // First, or what comes back undoes what was changed here with no network.
            await Queue.Flush(owner).ConfigureAwait(false);
            var got = await Call("datastoreGet", new JsonObject { ["collection"] = "libraryItem", ["ids"] = new JsonArray(), ["all"] = true }, owner).ConfigureAwait(false);
            var theirs = new Dictionary<string, JsonObject>();
            foreach (var o in (got["result"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                if (Str(o["_id"]) is { } id) theirs[id] = o;
            var played = Backlog(History.Load(), theirs).ToDictionary(o => Str(o["_id"])!, o => o);
            // My List from before signing in goes into the library once; after that, toggles go up as they happen.
            var listed = Saved.InList(Saved.Load(), "later");
            var up = WithMyList(played, theirs, listed, ListSent());
            if (owner != profile) return;
            if (up.Count > 0)
            {
                await Call("datastorePut", new JsonObject { ["collection"] = "libraryItem", ["changes"] = new JsonArray(up.Values.Select(v => (JsonNode)v.DeepClone()).ToArray()) }, owner).ConfigureAwait(false);
                Log.Info("stremio", $"sent {up.Count}: {played.Count} from this PC's history, the rest from My List");
            }
            // Signed out meanwhile: the next account hasn't got them.
            if (owner != profile || key != account) return;
            Store.SaveOwn(ListSentKey, ListSent().Union(listed.Select(s => s.Imdb)).ToList());
            foreach (var (id, o) in up) theirs[id] = o;
            Library = ParseLibrary(theirs.Values).WithEpisodes(await EpisodesIn(theirs, ask: false).ConfigureAwait(false));
            Changed?.Invoke();
            // The series not read before, as their lists of videos come.
            var all = await EpisodesIn(theirs, ask: true).ConfigureAwait(false);
            if (owner != profile || key != account) return;
            var more = all.Any(p => !p.Value.IsSubsetOf(Library.Episodes.GetValueOrDefault(p.Key) ?? new()));
            if (more)
            {
                Library = Library.WithEpisodes(all);
                Changed?.Invoke();
            }
            Log.Info("stremio", $"watched there: {all.Values.Sum(e => e.Count)} episodes of {all.Count} series; {FieldsOf(theirs).Count - all.Count} series couldn't be read");
            await SendEpisodes(owner, theirs, all).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Log.Warn("stremio", $"pull: {e.Message}");
        }
    }

    public static async Task<DeviceCode> Start()
    {
        using var res = await Net.Send($"{LinkApi}/create?type=Create", default, true).ConfigureAwait(false);
        return ParseLink(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
    }

    /// <summary>
    /// Polls until approved (true), or the code runs out (false); <paramref name="ct"/> cancels. Approved, the
    /// account's library is pulled and its addons come across.
    /// </summary>
    public static async Task<bool> Await(DeviceCode code, CancellationToken ct)
    {
        var owner = profile;
        var deadline = Store.Now + code.ExpiresIn * 1000L;
        while (Store.Now < deadline)
        {
            await Task.Delay(code.Interval * 1000, ct).ConfigureAwait(false);
            string? authKey;
            try
            {
                using var res = await Net.Send($"{LinkApi}/read?type=Read&code={Uri.EscapeDataString(code.Code)}", ct, true).ConfigureAwait(false);
                authKey = ParseLinkRead(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                continue;
            }
            if (authKey is null) continue;
            string? email = null;
            try { email = Str((await Net.PostJson($"{Api}/getUser", new JsonObject { ["type"] = "GetUser", ["authKey"] = authKey }, ct).ConfigureAwait(false))?["result"]?["email"]); }
            catch { }
            Save(authKey, email, owner);
            if (owner == profile)
            {
                await Pull().ConfigureAwait(false);
                // Both ways: signing in leaves the account and this PC with everything either had.
                try
                {
                    await ImportAddons().ConfigureAwait(false);
                    await PushAddons().ConfigureAwait(false);
                }
                catch (Exception e) { Log.Warn("stremio", $"import addons: {e.Message}"); }
            }
            return true;
        }
        return false;
    }

    static async Task<List<JsonObject>> Collection(string owner)
    {
        var got = await Call("addonCollectionGet", new JsonObject { ["type"] = "AddonCollectionGet", ["update"] = true }, owner).ConfigureAwait(false);
        return (got["result"]?["addons"] as JsonArray ?? throw new IOException("Stremio sent no addons")).OfType<JsonObject>().ToList();
    }

    /// <summary>
    /// The account's installed addons, added here (one already here is left be) — less what <see cref="StremioKeeps"/>.
    /// How many came across.
    /// </summary>
    public static async Task<int> ImportAddons()
    {
        var addons = new List<Addon>();
        foreach (var a in (await Collection(profile).ConfigureAwait(false)).Where(e => !StremioKeeps(e)))
            if (a["manifest"] is JsonObject manifest && Addons.Base(Str(a["transportUrl"]) ?? "") is { } url && Addons.ToAddon(url, manifest) is { } addon)
                addons.Add(addon);
        return Addons.Merge(addons);
    }

    /// <summary>
    /// Every addon of this PC's into the account, in this PC's order (<see cref="Mirrored"/>) — the button, and signing
    /// in. How many of this PC's addons the account now has.
    /// </summary>
    public static async Task<int> PushAddons()
    {
        var mine = Addons.List;
        await Push(profile, Changes() with { Added = mine.Select(a => Mark(a.Url)).ToList(), Moved = true }).ConfigureAwait(false);
        return mine.Count;
    }

    /// <summary>The account's collection read, <paramref name="changes"/> made to it, and written back if that changed anything. Unread, it is never written.</summary>
    static async Task Push(string owner, AddonChanges changes)
    {
        var all = await Collection(owner).ConfigureAwait(false);
        var next = Mirrored(all, Addons.List, changes);
        if (!next.Select(e => Str(e["transportUrl"])).SequenceEqual(all.Select(e => Str(e["transportUrl"]))))
        {
            await Call("addonCollectionSet", new JsonObject { ["type"] = "AddonCollectionSet", ["addons"] = new JsonArray(next.Select(e => (JsonNode)e.DeepClone()).ToArray()) }, owner).ConfigureAwait(false);
            Log.Info("stremio", $"account addons now {next.Count}, were {all.Count}");
        }
        if (owner != profile) return;
        // Told; what changed while this was being sent waits for the next.
        lock (ChangesGate)
        {
            var now = Changes();
            Store.SaveOwn(ChangesKey, new AddonChanges(now.Added.Except(changes.Added).ToList(), now.Removed.Except(changes.Removed).ToList(), now.Moved && !changes.Moved));
        }
    }

    /// <summary>Per profile: the <see cref="AddonChanges"/> the account hasn't been told of yet.</summary>
    const string ChangesKey = "stremio-addon-changes";
    static readonly object ChangesGate = new();
    static AddonChanges Changes() => Store.LoadOwn(ChangesKey, AddonChanges.None);

    static CancellationTokenSource? addonsCts;

    /// <summary>
    /// This PC's list changed — added, removed, moved: the account gets that change, and only that, a moment later, so
    /// a burst of changes (an import) is one write. Remembered until it has been told, so one made offline still arrives.
    /// </summary>
    public static void AddonsChanged(IReadOnlyList<Addon> before, IReadOnlyList<Addon> now)
    {
        if (key is null) return;
        lock (ChangesGate) Store.SaveOwn(ChangesKey, Changes().With(before, now));
        SendAddons();
    }

    static void SendAddons()
    {
        if (key is null || Changes() is { Added.Count: 0, Removed.Count: 0, Moved: false }) return;
        var owner = profile;
        addonsCts?.Cancel();
        var cts = addonsCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500, cts.Token);
                // Switched meanwhile: that profile's changes wait for it.
                if (owner == profile) await Push(owner, Changes());
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                Log.Warn("stremio", $"addons: {e.Message}");
            }
        });
    }

    public static void Disconnect()
    {
        var gone = key;
        if (gone is null) return;
        Save(null, null, profile);
        _ = Task.Run(async () => { try { await Net.PostJson($"{Api}/logout", new JsonObject { ["type"] = "Logout", ["authKey"] = gone }); } catch { } });
    }

    /// <summary>
    /// One library item changed (<see cref="WithChange"/>), in the background so Stremio being down never troubles
    /// playback: <paramref name="state"/> put into its state, only while its last played is one of
    /// <paramref name="only"/>, if given, and <paramref name="played"/> once more. What can't be sent waits in the <see cref="Queue"/>.
    /// </summary>
    static void Update(string id, string name, string type, string? poster, bool? inLibrary = null, JsonObject? state = null, IEnumerable<string>? only = null, bool played = false, IEnumerable<(int Season, int Episode)?>? eps = null)
    {
        if (key is null) return;
        Queue.Add(profile, new JsonObject
        {
            ["id"] = id, ["name"] = name, ["type"] = type, ["poster"] = poster, ["inLibrary"] = inLibrary, ["state"] = state,
            ["only"] = only is null ? null : new JsonArray(only.Select(v => (JsonNode)v).ToArray()), ["played"] = played, ["at"] = Store.Now,
            ["eps"] = EpsOf((eps ?? Array.Empty<(int Season, int Episode)?>()).OfType<(int Season, int Episode)>()), ["on"] = played,
        });
        Flush();
    }

    static string? PosterOf(HistoryItem at) => History.IsRemote(at.Poster) ? at.Poster : null;

    /// <summary>A film or an episode finished: watched once more, and no longer part-way.</summary>
    public static void Watched(HistoryItem at, (int Season, int Episode)? ep) => WatchedAll(at, new[] { ep });

    /// <summary>
    /// Several at once (a season, a whole series): one write, with the last of them as the one last played.
    /// A write each was a thousand calls for One Piece.
    /// </summary>
    public static void WatchedAll(HistoryItem at, IReadOnlyList<(int Season, int Episode)?> eps)
    {
        if (at.Imdb is not { } imdb || key is null || eps.Count == 0) return;
        var l = Library;
        var episodes = new Dictionary<string, HashSet<(int, int)>>(l.Episodes);
        var some = eps.OfType<(int Season, int Episode)>().Select(e => ((int, int))e).ToList();
        if (some.Count > 0) episodes[imdb] = (l.Episodes.GetValueOrDefault(imdb) ?? new()).Concat(some).ToHashSet();
        Library = l with
        {
            Films = eps.Contains(null) ? l.Films.Append(imdb).ToHashSet() : l.Films,
            Episodes = episodes,
            Paused = l.Paused.Where(p => !(p.Imdb == imdb && eps.Contains(p.Ep))).ToList(),
        };
        Changed?.Invoke();
        var state = new JsonObject { ["flaggedWatched"] = 1, ["timeOffset"] = 0, ["lastWatched"] = IsoNow(Store.Now) };
        if (eps[^1] is { } e) state["video_id"] = $"{imdb}:{e.Season}:{e.Episode}";
        Update(imdb, at.DisplayName.Split(" · ")[0], TypeOf(at.Kind), PosterOf(at), state: state, played: true, eps: eps);
    }

    /// <summary>Unticked here: not watched on Stremio either. A series' last play goes too when it was one of them.</summary>
    public static void Unwatched(Title title, (int Season, int Episode)? ep) => UnwatchedAll(title, new[] { ep });

    /// <summary>Several at once: one write, as <see cref="WatchedAll"/>.</summary>
    public static void UnwatchedAll(Title title, IReadOnlyList<(int Season, int Episode)?> eps)
    {
        var imdb = title.Imdb;
        if (key is null || eps.Count == 0) return;
        foreach (var ep in eps) Library = Marks.Without(Library, imdb, ep);
        Changed?.Invoke();
        var film = eps.Contains(null);
        Update(imdb, title.Name, TypeOf(film ? "movie" : "tv"), History.IsRemote(title.Poster) ? title.Poster : null,
            state: new JsonObject { ["timesWatched"] = 0, ["flaggedWatched"] = 0, ["timeOffset"] = 0 },
            only: film ? null : eps.OfType<(int Season, int Episode)>().Select(e => $"{imdb}:{e.Season}:{e.Episode}"), eps: eps);
    }

    /// <summary>Left part-way: Stremio keeps the spot, and Continue Watching on any device picks it up.</summary>
    public static void Pause(HistoryItem at, (int Season, int Episode)? ep, double seconds, double duration)
    {
        if (at.Imdb is not { } imdb || key is null || duration <= 0) return;
        var title = at.DisplayName.Split(" · ")[0];
        Library = Library with { Paused = Library.Paused.Where(p => !(p.Imdb == imdb && p.Ep == ep)).Prepend(new StremioPaused(imdb, title, null, ep, seconds / duration * 100, seconds, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())).ToList() };
        Changed?.Invoke();
        var state = new JsonObject { ["timeOffset"] = (long)(seconds * 1000), ["duration"] = (long)(duration * 1000), ["lastWatched"] = IsoNow(Store.Now) };
        if (ep is { } e) state["video_id"] = $"{imdb}:{e.Season}:{e.Episode}";
        Update(imdb, title, TypeOf(at.Kind), PosterOf(at), state: state);
    }

    /// <summary>My List here is the library there: added or taken out together.</summary>
    public static void SetInLibrary(Title title, bool on)
    {
        if (!Connected) return;
        // Here at once, as My List shows it, not at the next pull.
        var seen = Library.Seen.Where(s => s.Imdb != title.Imdb).ToList();
        if (on) seen.Insert(0, new StremioSeen(title.Imdb, title.Name, title.Year, title.Kind, DateTime.UtcNow.ToString("o"), null));
        Library = Library with { Seen = seen };
        Changed?.Invoke();
        // It has been sent, as a pull marks it: taken out on another device, it stays out.
        if (on) Store.SaveOwn(ListSentKey, ListSent().Append(title.Imdb).ToList());
        Update(title.Imdb, title.Name, title.StremioType, title.Poster, inLibrary: on);
    }
}
