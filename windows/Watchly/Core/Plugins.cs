using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Watchly.Core;

/// <summary>One source in a repository: a script that finds streams. <see cref="Id"/> is its own across every repository.</summary>
public sealed record Plugin(string Id, string Name, string About, string Version, string Link, List<string> Types);

/// <summary>A Nuvio plugin repository, added by its manifest link. Watchly ships none.</summary>
public sealed record PluginRepo(string Url, string Manifest, string Name, string Version, List<Plugin> Plugins)
{
    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : "?";
}

/// <summary>
/// The viewer's plugin repositories, in their order, and which of their plugins are on (tv/core Plugins.kt). Their
/// scripts are kept as files and run by <see cref="PluginRuntime"/>; streams they find join the addons' own. On this device only.
/// </summary>
public static class Plugins
{
    const string Key = "plugins";
    /// <summary>Scripts go stale with the sites they read: fetched again this often, as Nuvio does.</summary>
    const long StaleMs = 6 * 60 * 60 * 1000L;
    /// <summary>Longer than an addon has: a plugin asks several pages in turn.</summary>
    const int RunMs = 45_000;

    static readonly string Dir = Path.Combine(Store.Root, "plugins");
    static readonly HashSet<string> SeriesTypes = new() { "tv", "series", "show", "other" };
    static readonly object Gate = new();
    static List<PluginRepo>? list;
    static HashSet<string> off = new();
    static long fetchedAt;

    sealed record KeptRepo(string Url, string Manifest);
    sealed record Kept(long At, List<string> Off, List<KeptRepo> Repos);

    public static List<PluginRepo> List
    {
        get
        {
            lock (Gate)
            {
                if (list is not null) return list;
                var kept = Store.Load(Key, new Kept(0, new(), new()));
                (off, fetchedAt) = ((kept.Off ?? new()).ToHashSet(), kept.At);
                return list = (kept.Repos ?? new()).Select(r => ToRepo(r.Url, r.Manifest)).OfType<PluginRepo>().ToList();
            }
        }
    }

    public static bool IsOn(string id)
    {
        lock (Gate)
        {
            _ = List; // reads what is off
            return !off.Contains(id);
        }
    }

    public static bool Any => List.Any(r => r.Plugins.Any(p => IsOn(p.Id)));

    static void Change(Func<List<PluginRepo>, List<PluginRepo>>? edit = null, Func<HashSet<string>, IEnumerable<string>>? editOff = null)
    {
        lock (Gate)
        {
            var now = List;
            if (edit is not null) list = now = edit(now);
            if (editOff is not null) off = editOff(off).ToHashSet();
            Store.Save(Key, new Kept(fetchedAt, off.ToList(), now.Select(r => new KeptRepo(r.Url, r.Manifest)).ToList()));
        }
        Addons.Moved();
    }

    /// <summary>"host/x", "https://host/x/manifest.json?k=1" → the manifest's own link; null for any other scheme.</summary>
    internal static string? ManifestLink(string raw)
    {
        var s = raw.Trim().Split('#')[0];
        var at = s.IndexOf('?');
        return Addons.Base(at < 0 ? s : s[..at]) is { } root ? $"{root}/manifest.json{(at < 0 ? "" : s[at..])}" : null;
    }

    /// <summary>
    /// A manifest as a repository; null when it isn't one. Plugins switched off in it, or not for Android, are left out:
    /// they are written for Nuvio's phone app, whose world this one copies.
    /// </summary>
    internal static PluginRepo? ToRepo(string url, string manifest)
    {
        JsonNode? m;
        try { m = JsonNode.Parse(manifest); } catch (JsonException) { return null; }
        if (m.Str("name") is not { } name) return null;
        var root = url.Split('?')[0];
        if (root.EndsWith("/manifest.json", StringComparison.Ordinal)) root = root[..^"/manifest.json".Length];
        static bool Android(string s) => s.Equals("android", StringComparison.OrdinalIgnoreCase);
        var plugins = new List<Plugin>();
        foreach (var p in m.Rows("scrapers"))
        {
            if (p.Str("id") is not { } id || p.Str("filename") is not { } file || !p.Flag("enabled", true)) continue;
            var on = p.Strings("supportedPlatforms");
            if ((on.Count > 0 && !on.Any(Android)) || p.Strings("disabledPlatforms").Any(Android)) continue;
            var types = p.Strings("supportedTypes").Select(t => t.ToLowerInvariant()).ToList();
            plugins.Add(new($"{url}|{id}", p.Str("name") ?? id, p.Str("description") ?? "", p.Str("version") ?? "",
                Regex.IsMatch(file, "^https?://", RegexOptions.IgnoreCase) ? file : $"{root}/{file.TrimStart('/')}", types.Count > 0 ? types : new() { "movie", "tv" }));
        }
        return plugins.Count == 0 ? null : new(url, manifest, name, m.Str("version") ?? "", plugins);
    }

    /// <summary>What a plugin answers, put as an addon's streams are, for <see cref="Search.ToStreamHits"/> to read: one parser for both.</summary>
    internal static JsonArray ToStreams(JsonArray answer)
    {
        var streams = new JsonArray();
        foreach (var r in answer.OfType<JsonObject>())
        {
            // Some give { url: { url: … } }.
            var url = r["url"] is JsonObject inner ? inner.Str("url") : r.Str("url");
            var hash = r.Str("infoHash") ?? (url is not null && url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? TitleText.HashOf(url) : null);
            if (url is null && hash is null) continue;
            // The player would ask the home network for a plugin that may not itself.
            if (url is not null && PluginRuntime.LeadsHome(url)) continue;
            var numbers = new[] { r.Num("seeders") is > 0 and var n ? $"👤 {n}" : null, r.Str("size") is { } size ? $"💾 {size}" : null }.OfType<string>();
            var s = new JsonObject
            {
                ["name"] = string.Join(" ", new[] { r.Str("name"), r.Str("quality") }.OfType<string>()),
                ["title"] = $"{(r.Str("title") ?? r.Str("name") ?? "Stream").Replace('\n', ' ')}\n{string.Join(" ", numbers)}",
                ["sources"] = new JsonArray(Regex.Matches(url ?? "", @"[?&]tr=([^&]+)").Select(t => (JsonNode)$"tracker:{Uri.UnescapeDataString(t.Groups[1].Value)}").ToArray()),
            };
            if (hash is not null) s["infoHash"] = hash;
            if (url is not null) s["url"] = url;
            if (r["headers"] is JsonObject given)
            {
                var headers = new JsonObject();
                foreach (var (k, _) in given)
                    if (!k.Equals("Range", StringComparison.OrdinalIgnoreCase) && given.Str(k) is { } v) headers[k] = v;
                if (headers.Count > 0) s["behaviorHints"] = new JsonObject { ["proxyHeaders"] = new JsonObject { ["request"] = headers } };
            }
            streams.Add(s);
        }
        return streams;
    }

    static string FileOf(Plugin p) => Path.Combine(Dir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(p.Id))).ToLowerInvariant() + ".js");

    /// <summary>
    /// Fetches a repository and its scripts and keeps it; one already here is brought up to date in place.
    /// An <see cref="InvalidOperationException"/>'s message is the viewer's to read.
    /// </summary>
    public static async Task<PluginRepo> Add(string raw)
    {
        var url = ManifestLink(raw) ?? throw new InvalidOperationException("That isn't a repository link");
        var host = new Uri(url).Host;
        string body;
        try
        {
            using var res = await Net.Send(url, default, true).ConfigureAwait(false);
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound) throw new InvalidOperationException("No repository at that link — check it");
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"{host} answered {(int)res.StatusCode}");
            body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { throw new InvalidOperationException($"Couldn't reach {host}"); }
        var repo = ToRepo(url, body) ?? throw new InvalidOperationException("Not a plugin repository");
        var got = await Task.WhenAll(repo.Plugins.Select(async p =>
        {
            try
            {
                using var res = await Net.Send(p.Link, default, true).ConfigureAwait(false);
                if (!res.IsSuccessStatusCode) return false;
                Directory.CreateDirectory(Dir);
                Store.WriteBytes(FileOf(p), await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
                return true;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { return false; }
        })).ConfigureAwait(false);
        if (!got.Any(ok => ok) && !repo.Plugins.Any(p => File.Exists(FileOf(p)))) throw new InvalidOperationException("Couldn't fetch that repository's plugins");
        foreach (var old in List.Find(r => r.Url == url)?.Plugins ?? new())
            if (repo.Plugins.All(p => p.Id != old.Id)) File.Delete(FileOf(old));
        Change(l => l.Any(r => r.Url == url) ? l.Select(r => r.Url == url ? repo : r).ToList() : l.Append(repo).ToList());
        return repo;
    }

    /// <summary>Every repository again, when it is time; one that can't be reached stays as it was.</summary>
    public static async Task RefreshIfStale()
    {
        if (List.Count == 0 || Store.Now - fetchedAt < StaleMs) return;
        var answered = false;
        foreach (var r in List)
        {
            try { await Add(r.Url).ConfigureAwait(false); answered = true; }
            catch (Exception e) when (e is InvalidOperationException or IOException) { Log.Warn("plugins", $"{r.Name}: {e.Message}"); }
        }
        if (!answered) return;
        fetchedAt = Store.Now;
        Change();
    }

    public static void Remove(string url)
    {
        if (List.Find(r => r.Url == url) is not { } repo) return;
        foreach (var p in repo.Plugins) try { File.Delete(FileOf(p)); } catch (IOException) { }
        Change(l => l.Where(r => r.Url != url).ToList(), o => o.Except(repo.Plugins.Select(p => p.Id)));
    }

    public static void Toggle(string id) => Change(editOff: o => o.Contains(id) ? o.Where(x => x != id) : o.Append(id));

    /// <summary>What to ask for a film ("tt0133093") or an episode ("tt0944947:1:2"): each plugin that is on and finds that kind.</summary>
    public static List<Source> Sources(string id)
    {
        if (Search.VideoId(id) is not { } at) return new();
        var kind = at.Episode is null ? "movie" : "tv";
        return List.SelectMany(r => r.Plugins.Select(p => (r.Url, Plugin: p))).Where(x => IsOn(x.Plugin.Id) && x.Plugin.Types.Any(t => at.Episode is null ? t == "movie" : SeriesTypes.Contains(t))).Select(x =>
            new Source(x.Plugin.Name, async ct =>
            {
                // Plugins know titles by TMDB's number.
                var tmdb = await Tmdb.IdOf(at.Imdb, kind).ConfigureAwait(false) ?? throw new InvalidOperationException("no TMDB id");
                var code = await File.ReadAllTextAsync(FileOf(x.Plugin), ct).ConfigureAwait(false);
                return Search.ToStreamHits(ToStreams(await PluginRuntime.Streams(x.Plugin.Name, code, tmdb, at.Episode, ct).ConfigureAwait(false)), kind, x.Plugin.Name, x.Url);
            }, RunMs)).ToList();
    }
}
