using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Watchly.Core;

public enum ServerKind { Jellyfin, Emby, Plex }

/// <summary>A film or series library on a server: a row on Home, its newest first.</summary>
public sealed record ServerLibrary(string Id, string Name, bool Series);

/// <summary>
/// The viewer's own Jellyfin, Emby or Plex (tv/core MediaServers.kt). <see cref="Urls"/> are the addresses it answers
/// at, home first: Plex lists several, the others have the one typed. What is played is kept under the first of them and
/// without the <see cref="Token"/>, which only <see cref="MediaServers.Signed"/> adds: History goes into backups.
/// </summary>
public sealed record MediaServer(ServerKind Kind, string Id, string Name, List<string> Urls, string User, string UserId, string Token, List<ServerLibrary> Libraries, bool On = true)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Url => Urls[0];

    [System.Text.Json.Serialization.JsonIgnore]
    public string Domain => Kind switch { ServerKind.Jellyfin => "jellyfin.org", ServerKind.Emby => "emby.media", _ => "plex.tv" };

    /// <summary>The home row's key for one of its libraries, among the addons' (<see cref="Addons.ShelfPrefix"/>).</summary>
    public string ShelfKey(ServerLibrary l) =>
        Addons.ShelfPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"server|{Id}|{l.Id}")))[..12].ToLowerInvariant();
}

/// <summary>Signed in to on Plex's own page: <see cref="Page"/> to open, then <see cref="MediaServers.AwaitPlex"/>.</summary>
public sealed record PlexPin(long Id, string Page, DateTime Expires);

/// <summary>JSON as servers write it: a missing or odd field is null or 0, never a throw.</summary>
static class JsonRead
{
    public static string? Str(this JsonNode? n, string key) =>
        (n as JsonObject)?[key] is JsonValue v && v.GetValueKind() is JsonValueKind.String or JsonValueKind.Number && (n as JsonObject)![key]!.ToString().Trim() is { Length: > 0 } s ? s : null;
    public static long Num(this JsonNode? n, string key, long otherwise = 0) =>
        double.TryParse(n.Str(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (long)d : otherwise;
    public static bool Flag(this JsonNode? n, string key, bool otherwise = false) =>
        (n as JsonObject)?[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : otherwise;
    public static IEnumerable<JsonObject> Rows(this JsonNode? n, string key) => ((n as JsonObject)?[key] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
    public static List<string> Strings(this JsonNode? n, string key) =>
        ((n as JsonObject)?[key] as JsonArray)?.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList() ?? new();
}

/// <summary>
/// The viewer's own media servers: what they hold plays from them, among a title's other sources, and each
/// library is a row on Home. Kept encrypted (<see cref="Secrets"/>), on this device only.
/// </summary>
public static class MediaServers
{
    const string Key = "media-servers", DeviceKey = "media-server-device";
    const string PlexTv = "https://plex.tv/api/v2";
    /// <summary>An address is asked again after this long: a laptop leaves home, and Plex is reached another way.</summary>
    const long ReachMs = 60_000;
    const int ProbeMs = 5_000, AskMs = 15_000, ShelfSize = 60;
    const RegexOptions I = RegexOptions.IgnoreCase;

    static readonly object Gate = new();
    static List<MediaServer>? list;
    static readonly ConcurrentDictionary<string, (long At, string Url)> reached = new();

    public static List<MediaServer> List
    {
        get
        {
            lock (Gate) return list ??= Load();
        }
    }

    public static bool Any => List.Any(s => s.On);

    static List<MediaServer> Load()
    {
        try { return JsonSerializer.Deserialize<List<MediaServer>>(Secrets.Get(Key) ?? "[]", Store.Json)?.Where(s => s.Urls.Count > 0).ToList() ?? new(); }
        catch (JsonException) { return new(); }
    }

    static void Change(Func<List<MediaServer>, List<MediaServer>> edit)
    {
        lock (Gate)
        {
            list = edit(List);
            Secrets.Put(Key, list.Count > 0 ? JsonSerializer.Serialize(list, Store.Json) : null);
        }
        Addons.Moved();
    }

    static void Keep(MediaServer s)
    {
        reached.TryRemove(s.Id, out _);
        Change(l => l.Any(x => x.Id == s.Id) ? l.Select(x => x.Id == s.Id ? s : x).ToList() : l.Append(s).ToList());
    }

    public static void Toggle(string id) => Change(l => l.Select(s => s.Id == id ? s with { On = !s.On } : s).ToList());

    public static void Remove(string id) => Change(l => l.Where(s => s.Id != id).ToList());

    /// <summary>What the servers know this device by: a random one, made once.</summary>
    static readonly Lazy<string> Device = new(() =>
    {
        if (Store.Load(DeviceKey, "") is { Length: > 0 } kept) return kept;
        var made = Guid.NewGuid().ToString();
        Store.Save(DeviceKey, made);
        return made;
    });

    // ── What was typed, and what the servers answer ─────────────────────────

    /// <summary>"192.168.1.5:8096/web/index.html" → the addresses to try: as typed, or https then http when it didn't say.</summary>
    internal static List<string> Addresses(string raw)
    {
        var s = raw.Trim();
        if (s.Length == 0) return new();
        return (s.Contains("://") ? new[] { s } : new[] { $"https://{s}", $"http://{s}" })
            .Select(u => u.Split('#')[0].Split('?')[0].TrimEnd('/'))
            .Select(u => Regex.Replace(u, "(/web)?(/index\\.html)?$", "").TrimEnd('/'))
            .Where(u => Regex.IsMatch(u, "^https?://", I) && Uri.TryCreate(u, UriKind.Absolute, out var at) && at.Host.Length > 0 && at.UserInfo.Length == 0).ToList();
    }

    /// <summary>Is this the title asked for? By its IMDb id; one the server has none for, by its exact name, or its folder's "Name (2012)", and year.</summary>
    internal static bool IsTitle(string? imdbHere, string? nameHere, long yearHere, string imdb, Title title)
    {
        if (imdbHere is not null) return imdbHere == imdb;
        var folder = $" ({yearHere})";
        var name = nameHere?.EndsWith(folder, StringComparison.Ordinal) == true ? nameHere[..^folder.Length] : nameHere;
        return string.Equals(name, title.Name, StringComparison.OrdinalIgnoreCase) && yearHere > 0 && title.Year?.Length >= 4 && title.Year[..4] == yearHere.ToString(CultureInfo.InvariantCulture);
    }

    static string? JellyImdb(JsonObject o) =>
        o["ProviderIds"] is JsonObject ids ? ids.Select(p => p.Key).Where(k => k.Equals("imdb", StringComparison.OrdinalIgnoreCase)).Select(k => ids.Str(k)).FirstOrDefault() : null;

    /// <summary>"imdb://tt0133093", or the older agents' "com.plexapp.agents.imdb://tt0133093?lang=en".</summary>
    internal static string? PlexImdb(JsonObject o) =>
        o.Rows("Guid").Select(g => g.Str("id")).Append(o.Str("guid")).OfType<string>()
            .Select(g => Regex.Match(g, @"imdb://(tt\d+)")).Where(m => m.Success).Select(m => m.Groups[1].Value).FirstOrDefault();

    static string? FileName(string? path) => path?.Split('/', '\\')[^1] is { } name && name.Trim().Length > 0 ? name : null;

    /// <summary>By width too: a wide film's 1080p is 800 lines high.</summary>
    static string? QualityOf(long width, long height) =>
        width >= 3200 || height >= 1600 ? "4K" : width >= 1800 || height >= 1000 ? "1080p" : width >= 1200 || height >= 700 ? "720p" : null;

    static Hit ServerHit(MediaServer s, string link, string name, long size, string? quality, string kind) =>
        new() { Id = link, Name = name, Uri = link, Size = size, Quality = quality ?? Search.Quality(name), Kind = kind, Scope = Search.ScopeOf(name), PerFileSize = true, Addon = s.Name, Own = true };

    /// <summary>A Jellyfin or Emby film or episode as its files: one to each version the server keeps.</summary>
    internal static List<Hit> JellyHits(MediaServer s, JsonObject item, string kind) => item.Rows("MediaSources").Where(m => m.Str("Id") is not null).Select(m =>
    {
        var video = m.Rows("MediaStreams").FirstOrDefault(v => v.Str("Type") == "Video");
        return ServerHit(s, $"{s.Url}/Videos/{Enc(item.Str("Id")!)}/stream?static=true&mediaSourceId={Enc(m.Str("Id")!)}",
            FileName(m.Str("Path")) ?? m.Str("Name") ?? item.Str("Name") ?? s.Name, m.Num("Size"),
            video is null ? null : QualityOf(video.Num("Width"), video.Num("Height")), kind);
    }).ToList();

    /// <summary>The same for Plex. A film cut in two files is left out: it would play half.</summary>
    internal static List<Hit> PlexHits(MediaServer s, JsonObject item, string kind) => item.Rows("Media")
        .Select(m => (Media: m, Parts: m.Rows("Part").ToList()))
        .Where(m => m.Parts.Count == 1 && m.Parts[0].Str("key")?.StartsWith('/') == true)
        .Select(m => ServerHit(s, s.Url + m.Parts[0].Str("key"), FileName(m.Parts[0].Str("file")) ?? item.Str("title") ?? s.Name,
            m.Parts[0].Num("size"), QualityOf(m.Media.Num("width"), m.Media.Num("height")), kind)).ToList();

    /// <summary>plex.tv's list of what an account can use: the servers, home addresses first and Plex's slow relay last.</summary>
    internal static List<MediaServer> ParsePlexServers(JsonNode? json, string user)
    {
        var found = new List<MediaServer>();
        foreach (var r in (json as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            if (r.Str("provides")?.Split(',').Contains("server") != true || r.Str("clientIdentifier") is not { } id || r.Str("accessToken") is not { } token) continue;
            var urls = r.Rows("connections").OrderBy(c => c.Flag("relay") ? 2 : c.Flag("local") ? 0 : 1).SelectMany(c =>
            {
                var local = c.Flag("local") && !c.Flag("relay");
                var uri = c.Str("uri")?.TrimEnd('/');
                // Many routers won't look up *.plex.direct for a home address, so the plain one is tried too. Never outside home: it isn't encrypted.
                var plain = local && c.Str("address") is { } a && c.Num("port") > 0 ? $"http://{(a.Contains(':') ? $"[{a}]" : a)}:{c.Num("port")}" : null;
                return new[] { uri is not null && (local || uri.StartsWith("https://", StringComparison.Ordinal)) ? uri : null, plain }.OfType<string>();
            }).Distinct().ToList();
            if (urls.Count > 0) found.Add(new(ServerKind.Plex, id, r.Str("name") ?? "Plex", urls, user, "", token, new()));
        }
        return found;
    }

    // ── Requests ────────────────────────────────────────────────────────────

    static string Enc(string s) => Uri.EscapeDataString(s);

    static Dictionary<string, string> JellyHeaders(ServerKind kind, string? token) => new()
    {
        [kind == ServerKind.Emby ? "X-Emby-Authorization" : "Authorization"] =
            $"MediaBrowser Client=\"Watchly\", Device=\"Computer\", DeviceId=\"{Device.Value}\", Version=\"2\"" + (token is null ? "" : $", Token=\"{token}\""),
    };

    static Dictionary<string, string> PlexHeaders(string? token)
    {
        var h = new Dictionary<string, string>
        {
            ["X-Plex-Product"] = "Watchly", ["X-Plex-Version"] = "2", ["X-Plex-Client-Identifier"] = Device.Value,
            ["X-Plex-Platform"] = "Desktop", ["X-Plex-Device"] = "Computer",
        };
        if (token is not null) h["X-Plex-Token"] = token;
        return h;
    }

    static async Task<JsonNode> Ask(HttpMethod method, string url, Dictionary<string, string> headers, JsonNode? body = null, int ms = AskMs, CancellationToken ct = default)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(ms);
        using var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        req.Headers.Accept.ParseAdd("application/json");
        foreach (var (k, v) in headers) req.Headers.TryAddWithoutValidation(k, v);
        using var res = await Net.Http.SendAsync(req, timer.Token).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{new Uri(url).Host} answered {(int)res.StatusCode}", null, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(timer.Token).ConfigureAwait(false)) ?? new JsonObject();
    }

    static async Task<JsonNode> Ask(MediaServer s, string path)
    {
        var plex = s.Kind == ServerKind.Plex;
        var o = await Ask(HttpMethod.Get, await Reach(s).ConfigureAwait(false) + path, plex ? PlexHeaders(s.Token) : JellyHeaders(s.Kind, s.Token)).ConfigureAwait(false);
        return plex ? o["MediaContainer"] ?? new JsonObject() : o;
    }

    /// <summary>
    /// The address <paramref name="s"/> answers at now. Plex's are asked without the token who they are first: away from
    /// home the same 192.168 address can be somebody else's machine.
    /// </summary>
    static async Task<string> Reach(MediaServer s)
    {
        if (s.Kind != ServerKind.Plex) return s.Url;
        if (reached.TryGetValue(s.Id, out var kept) && Environment.TickCount64 - kept.At < ReachMs) return kept.Url;
        // The first, in their order, that is this server. All asked at once.
        using var stop = new CancellationTokenSource();
        var asked = s.Urls.Select(async u =>
        {
            try { return (await Ask(HttpMethod.Get, $"{u}/identity", PlexHeaders(null), ms: ProbeMs, ct: stop.Token).ConfigureAwait(false))["MediaContainer"].Str("machineIdentifier") == s.Id; }
            catch { return false; }
        }).ToList();
        for (var i = 0; i < asked.Count; i++)
        {
            if (!await asked[i].ConfigureAwait(false)) continue;
            stop.Cancel();
            await Task.WhenAll(asked).ConfigureAwait(false);
            reached[s.Id] = (Environment.TickCount64, s.Urls[i]);
            return s.Urls[i];
        }
        throw new HttpRequestException($"{s.Name} can't be reached");
    }

    /// <summary><paramref name="link"/> as the player opens it: a server's own gets the address that answers now, and its token. Any other is left be.</summary>
    public static async Task<string> Signed(string link)
    {
        if (List.FirstOrDefault(s => link.StartsWith(s.Url + "/", StringComparison.Ordinal)) is not { } s) return link;
        try { return await Reach(s).ConfigureAwait(false) + SignedPath(s, link[s.Url.Length..]); }
        catch (HttpRequestException) { return link; }
    }

    internal static string SignedPath(MediaServer s, string path) =>
        $"{path}{(path.Contains('?') ? '&' : '?')}{s.Kind switch { ServerKind.Plex => "X-Plex-Token", ServerKind.Jellyfin => "ApiKey", _ => "api_key" }}={Enc(s.Token)}";

    /// <summary><paramref name="text"/> for the log: any server's token in it blanked. libVLC's own lines carry the link it opened.</summary>
    public static string Unsigned(string text) => Regex.Replace(text, @"(?<=(X-Plex-Token|ApiKey|api_key)=)[^&\s'""]+", "…", I);

    // ── Sign in ─────────────────────────────────────────────────────────────

    /// <summary>Jellyfin or Emby, whichever answers at <paramref name="address"/>. An <see cref="InvalidOperationException"/>'s message is the viewer's to read.</summary>
    public static async Task<MediaServer> SignIn(string address, string user, string password)
    {
        var urls = Addresses(address);
        if (urls.Count == 0) throw new InvalidOperationException("Enter your server's address");
        if (user.Trim().Length == 0) throw new InvalidOperationException("Enter your username");
        string? url = null;
        JsonNode? info = null;
        foreach (var u in urls)
        {
            try { info = await Ask(HttpMethod.Get, $"{u}/System/Info/Public", new()).ConfigureAwait(false); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException) { continue; }
            if (info.Str("Id") is null) continue;
            url = u;
            break;
        }
        if (url is null) throw new InvalidOperationException("No Jellyfin or Emby server answered there");
        var kind = info.Str("ProductName")?.Contains("Jellyfin", StringComparison.OrdinalIgnoreCase) == true ? ServerKind.Jellyfin : ServerKind.Emby;
        JsonNode got;
        try
        {
            got = await Ask(HttpMethod.Post, $"{url}/Users/AuthenticateByName", JellyHeaders(kind, null), new JsonObject { ["Username"] = user.Trim(), ["Pw"] = password }).ConfigureAwait(false);
        }
        catch (HttpRequestException e) when (e.StatusCode is { } code)
        {
            throw new InvalidOperationException((int)code is 401 or 403 ? "Wrong username or password" : $"The server answered {(int)code}");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { throw new InvalidOperationException("Couldn't reach the server"); }
        if (got["User"].Str("Id") is not { } userId || got.Str("AccessToken") is not { } token) throw new InvalidOperationException("Couldn't sign in to that server");
        var s = new MediaServer(kind, info.Str("Id")!, info.Str("ServerName") ?? kind.ToString(), new() { url }, got["User"].Str("Name") ?? "", userId, token, new());
        s = s with { Libraries = await Libraries(s).ConfigureAwait(false) };
        Keep(s);
        return s;
    }

    public static async Task<PlexPin> StartPlex()
    {
        var o = await Ask(HttpMethod.Post, $"{PlexTv}/pins?strong=true", PlexHeaders(null)).ConfigureAwait(false);
        var page = $"https://app.plex.tv/auth#?clientID={Enc(Device.Value)}&code={Enc(o.Str("code") ?? throw new JsonException("no code"))}&context%5Bdevice%5D%5Bproduct%5D=Watchly";
        return new(o.Num("id"), page, DateTime.UtcNow.AddSeconds(o.Num("expiresIn", 900)));
    }

    /// <summary>Waits for the viewer to allow it on Plex's page, then adds every server of theirs that answers. Messages as <see cref="SignIn"/>'s.</summary>
    public static async Task<List<MediaServer>> AwaitPlex(PlexPin pin, CancellationToken ct)
    {
        string? account = null;
        while (account is null)
        {
            if (DateTime.UtcNow > pin.Expires) throw new InvalidOperationException("That took too long — try again");
            await Task.Delay(2_000, ct).ConfigureAwait(false);
            // One missed answer is no refusal.
            try { account = (await Ask(HttpMethod.Get, $"{PlexTv}/pins/{pin.Id}", PlexHeaders(null), ct: ct).ConfigureAwait(false)).Str("authToken"); }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException) { }
        }
        JsonNode? user = null;
        try { user = await Ask(HttpMethod.Get, $"{PlexTv}/user", PlexHeaders(account), ct: ct).ConfigureAwait(false); } catch (HttpRequestException) { }
        var found = ParsePlexServers(await Ask(HttpMethod.Get, "https://clients.plex.tv/api/v2/resources?includeHttps=1&includeRelay=1", PlexHeaders(account), ct: ct).ConfigureAwait(false),
            user.Str("username") ?? user.Str("title") ?? "");
        if (found.Count == 0) throw new InvalidOperationException("That Plex account has no servers");
        var added = (await Task.WhenAll(found.Select(async s =>
        {
            try { return s with { Libraries = await Libraries(s).ConfigureAwait(false) }; }
            catch { return null; }
        })).ConfigureAwait(false)).OfType<MediaServer>().ToList();
        ct.ThrowIfCancellationRequested();
        if (added.Count == 0) throw new InvalidOperationException("Your Plex server isn't answering — is it on?");
        added.ForEach(Keep);
        return added;
    }

    // ── Library ─────────────────────────────────────────────────────────────

    static async Task<List<ServerLibrary>> Libraries(MediaServer s)
    {
        if (s.Kind == ServerKind.Plex)
            return (await Ask(s, "/library/sections").ConfigureAwait(false)).Rows("Directory").Where(d => d.Str("type") is "movie" or "show" && d.Str("key") is not null)
                .Select(d => new ServerLibrary(d.Str("key")!, d.Str("title") ?? "", d.Str("type") == "show")).ToList();
        return (await Ask(s, s.Kind == ServerKind.Emby ? $"/Users/{Enc(s.UserId)}/Views" : $"/UserViews?userId={Enc(s.UserId)}").ConfigureAwait(false)).Rows("Items")
            .Where(v => v.Str("CollectionType") is "movies" or "tvshows" && v.Str("Id") is not null)
            .Select(v => new ServerLibrary(v.Str("Id")!, v.Str("Name") ?? "", v.Str("CollectionType") == "tvshows")).ToList();
    }

    static async Task<List<JsonObject>> JellyItems(MediaServer s, string query) =>
        (await Ask(s, s.Kind == ServerKind.Emby ? $"/Users/{Enc(s.UserId)}/Items?{query}" : $"/Items?userId={Enc(s.UserId)}&{query}").ConfigureAwait(false)).Rows("Items").ToList();

    /// <summary>Home rows, as <see cref="Addons.Shelves"/> gives them.</summary>
    public static List<Shelf> Shelves() => List.Where(s => s.On)
        .SelectMany(s => s.Libraries.Select(l => new Shelf($"{l.Name} · {s.Name}", l.Series ? "tv" : "movie", s.ShelfKey(l)))).ToList();

    /// <summary>The server and library behind a home row's key.</summary>
    public static (MediaServer Server, ServerLibrary Library)? Shelf(string key)
    {
        foreach (var s in List)
            foreach (var l in s.Libraries)
                if (s.ShelfKey(l) == key) return (s, l);
        return null;
    }

    /// <summary>A library's newest. Those with no IMDb id are left out: there is no page to open for them.</summary>
    public static async Task<List<Title>> Newest(MediaServer s, ServerLibrary l)
    {
        var kind = l.Series ? "tv" : "movie";
        Title? Of(string? imdb, string? name, long year) => imdb is null || name is null ? null
            : new Title { Imdb = imdb, Kind = kind, Name = name, Year = year > 0 ? year.ToString(CultureInfo.InvariantCulture) : null, Poster = $"https://images.metahub.space/poster/medium/{imdb}/img" };
        var titles = s.Kind == ServerKind.Plex
            ? (await Ask(s, $"/library/sections/{Enc(l.Id)}/all?type={(l.Series ? 2 : 1)}&includeGuids=1&sort=addedAt:desc&X-Plex-Container-Start=0&X-Plex-Container-Size={ShelfSize}").ConfigureAwait(false))
                .Rows("Metadata").Select(o => Of(PlexImdb(o), o.Str("title"), o.Num("year")))
            : (await JellyItems(s, $"ParentId={Enc(l.Id)}&Recursive=true&IncludeItemTypes={(l.Series ? "Series" : "Movie")}&SortBy=DateCreated&SortOrder=Descending&Fields=ProviderIds,ProductionYear&Limit={ShelfSize}").ConfigureAwait(false))
                .Select(o => Of(JellyImdb(o), o.Str("Name"), o.Num("ProductionYear")));
        return titles.OfType<Title>().DistinctBy(t => t.Imdb).ToList();
    }

    /// <summary>Where to look for a film ("tt0133093") or an episode ("tt0944947:1:2"): each server that is on.</summary>
    public static List<Source> Sources(string id) => Search.VideoId(id) is not { } at ? new()
        : List.Where(s => s.On).Select(s => new Source(s.Name, _ => Find(s, at.Imdb, at.Episode))).ToList();

    static async Task<List<Hit>> Find(MediaServer s, string imdb, (int Season, int Number)? ep)
    {
        var kind = ep is null ? "movie" : "tv";
        if (await Meta.LoadTitle(imdb, kind).ConfigureAwait(false) is not { } title) return new();
        var hits = new List<Hit>();
        if (s.Kind == ServerKind.Plex)
        {
            foreach (var l in s.Libraries.Where(l => l.Series == ep is not null))
            {
                var found = (await Ask(s, $"/library/sections/{Enc(l.Id)}/all?type={(l.Series ? 2 : 1)}&includeGuids=1&title={Enc(title.Name)}").ConfigureAwait(false))
                    .Rows("Metadata").Where(o => IsTitle(PlexImdb(o), o.Str("title"), o.Num("year"), imdb, title));
                foreach (var item in found)
                {
                    if (ep is not { } e) { hits.AddRange(PlexHits(s, item, kind)); continue; }
                    foreach (var leaf in (await Ask(s, $"/library/metadata/{Enc(item.Str("ratingKey") ?? "")}/allLeaves").ConfigureAwait(false)).Rows("Metadata")
                        .Where(o => o.Num("parentIndex", -1) == e.Season && o.Num("index", -1) == e.Number))
                        hits.AddRange(PlexHits(s, leaf, kind));
                }
            }
            return hits;
        }
        async Task<List<JsonObject>> By(string query) =>
            (await JellyItems(s, $"{query}&Recursive=true&IncludeItemTypes={(ep is null ? "Movie" : "Series")}&Fields=ProviderIds,ProductionYear,MediaSources&Limit=50").ConfigureAwait(false))
                .Where(o => o.Str("Id") is not null && IsTitle(JellyImdb(o), o.Str("Name"), o.Num("ProductionYear"), imdb, title)).ToList();
        // Emby finds by the id itself; Jellyfin only by name.
        var listed = s.Kind == ServerKind.Emby ? await By($"AnyProviderIdEquals=imdb.{imdb}").ConfigureAwait(false) : new();
        if (listed.Count == 0) listed = await By($"SearchTerm={Enc(title.Name)}").ConfigureAwait(false);
        if (ep is { } wanted)
        {
            var episodes = new List<JsonObject>();
            foreach (var show in listed)
                episodes.AddRange((await Ask(s, $"/Shows/{Enc(show.Str("Id")!)}/Episodes?userId={Enc(s.UserId)}&season={wanted.Season}&Fields=MediaSources").ConfigureAwait(false)).Rows("Items").Where(e =>
                {
                    var first = e.Num("IndexNumber", -1);
                    // One file can hold two episodes: "S01E01-E02".
                    return e.Str("Id") is not null && e.Num("ParentIndexNumber", -1) == wanted.Season && wanted.Number >= first && wanted.Number <= Math.Max(first, e.Num("IndexNumberEnd", first));
                }));
            listed = episodes;
        }
        foreach (var item in listed)
            // In a list Emby gives one version of each; asked for by itself, an item has them all.
            hits.AddRange(JellyHits(s, s.Kind == ServerKind.Emby && await Ask(s, $"/Users/{Enc(s.UserId)}/Items/{Enc(item.Str("Id")!)}").ConfigureAwait(false) is JsonObject whole ? whole : item, kind));
        return hits;
    }
}
