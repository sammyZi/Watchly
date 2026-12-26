using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Watchly.Core;

/// <summary>MediaServersTest.kt and PluginsTest.kt, for both desktop apps' <c>--smoke</c>: no server and no repository needed.</summary>
static class SourcesCheck
{
    public static List<string> Failures()
    {
        var failed = new List<string>();
        void Eq<T>(T actual, T expected, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(actual, expected)) failed.Add($"{what}: expected «{expected}», got «{actual}»");
        }
        static JsonObject J(string s) => (JsonObject)JsonNode.Parse(s)!;
        static MediaServer Server(ServerKind kind) => new(kind, "id", "Home", new() { "http://10.0.0.2:8096" }, "me", "u", "se cret", new() { new("lib", "Films", false) });

        // ── Media servers ──
        Eq(string.Join(" ", MediaServers.Addresses("192.168.1.5:8096/web/index.html")), "https://192.168.1.5:8096 http://192.168.1.5:8096", "server: both ways when it didn't say");
        Eq(string.Join(" ", MediaServers.Addresses("http://nas/emby/?x#y")), "http://nas/emby", "server: as typed");
        Eq(MediaServers.Addresses("ftp://nas").Count + MediaServers.Addresses("http://a:b@nas").Count + MediaServers.Addresses(" ").Count, 0, "server: not an address");
        var film = new Title { Imdb = "tt1", Name = "Film", Year = "2012" };
        Eq((MediaServers.IsTitle("tt1", "Other", 0, "tt1", film), MediaServers.IsTitle("tt2", "Film", 2012, "tt1", film)), (true, false), "server: by its id");
        Eq((MediaServers.IsTitle(null, "film", 2012, "tt1", film), MediaServers.IsTitle(null, "Film (2012)", 2012, "tt1", film)), (true, true), "server: by name and year");
        Eq((MediaServers.IsTitle(null, "Film", 2011, "tt1", film), MediaServers.IsTitle(null, "Film", 0, "tt1", film)), (false, false), "server: another year's");
        var jelly = Server(ServerKind.Jellyfin);
        var versions = MediaServers.JellyHits(jelly, J("""
            {"Id":"i","Name":"Film","MediaSources":[
              {"Id":"a","Path":"D:\\Films\\Film.4K.mkv","Size":90,"MediaStreams":[{"Type":"Audio"},{"Type":"Video","Width":3840,"Height":1600}]},
              {"Id":"b","Name":"Film - 1080p"},{"Name":"no id"}]}
            """), "movie");
        Eq(string.Join("|", versions.Select(h => $"{h.Name} {h.Quality} {h.Size} {h.Direct}")), "Film.4K.mkv 4K 90 True|Film - 1080p 1080p 0 True", "server: one stream to each version");
        Eq(versions[0].Uri, "http://10.0.0.2:8096/Videos/i/stream?static=true&mediaSourceId=a", "server: no token in what is kept");
        Eq(MediaServers.SignedPath(jelly, versions[0].Uri[jelly.Url.Length..]), "/Videos/i/stream?static=true&mediaSourceId=a&ApiKey=se%20cret", "server: signed to play");
        Eq(MediaServers.Unsigned("GET /a?x=1&ApiKey=se%20cret HTTP and /b?X-Plex-Token=abc&y=2"), "GET /a?x=1&ApiKey=… HTTP and /b?X-Plex-Token=…&y=2", "server: no token in the log");
        Eq(MediaServers.PlexImdb(J("""{"Guid":[{"id":"tmdb://5"},{"id":"imdb://tt1"}]}""")), "tt1", "plex: id");
        Eq(MediaServers.PlexImdb(J("""{"guid":"com.plexapp.agents.imdb://tt2?lang=en"}""")), "tt2", "plex: older id");
        Eq(MediaServers.PlexImdb(J("""{"guid":"plex://movie/5d"}""")), null, "plex: no id");
        var plex = Server(ServerKind.Plex);
        var parts = MediaServers.PlexHits(plex, J("""
            {"title":"Film","Media":[{"width":1280,"height":534,"Part":[{"key":"/library/parts/9/1/file.mkv","file":"D:\\Films\\Film.mkv","size":70}]},
                {"Part":[{"key":"/a"},{"key":"/b"}]}]}
            """), "movie");
        Eq(string.Join("|", parts.Select(h => $"{h.Name} {h.Quality} {h.Size}")), "Film.mkv 720p 70", "plex: a film in two files is left out");
        Eq(MediaServers.SignedPath(plex, parts[0].Uri[plex.Url.Length..]), "/library/parts/9/1/file.mkv?X-Plex-Token=se%20cret", "plex: signed to play");
        var nas = MediaServers.ParsePlexServers(JsonNode.Parse("""
            [{"name":"NAS","provides":"server","clientIdentifier":"m1","accessToken":"t","connections":[
                {"uri":"https://relay.plex.direct:443","relay":true,"local":false},
                {"uri":"http://1.2.3.4:32400","local":false,"address":"1.2.3.4","port":32400},
                {"uri":"https://5-6-7-8.plex.direct:32400","local":false},
                {"uri":"https://192-168-1-9.plex.direct:32400","local":true,"address":"192.168.1.9","port":32400}]},
             {"name":"A phone","provides":"player","clientIdentifier":"p","accessToken":"t","connections":[]}]
            """), "me");
        Eq(string.Join(" ", nas.SelectMany(s => s.Urls)), "https://192-168-1-9.plex.direct:32400 http://192.168.1.9:32400 https://5-6-7-8.plex.direct:32400 https://relay.plex.direct:443", "plex: home first, relay last, nothing plain outside");
        var kept = JsonSerializer.Serialize(new List<MediaServer> { plex with { On = false } }, Store.Json);
        Eq(JsonSerializer.Serialize(JsonSerializer.Deserialize<List<MediaServer>>(kept, Store.Json), Store.Json), kept, "server: kept as it was");
        Eq(plex.ShelfKey(plex.Libraries[0]).StartsWith(Addons.ShelfPrefix), true, "server: a home row's key");
        Eq((Search.VideoId("tt1"), Search.VideoId("tt1:2:3"), Search.VideoId("kitsu:1:2")), (("tt1", null), ("tt1", (2, 3)), null), "ids");

        // ── Plugins ──
        Eq(Plugins.ManifestLink("host/x/"), "https://host/x/manifest.json", "plugins: a bare link");
        Eq(Plugins.ManifestLink("https://host/x/manifest.json?k=1"), "https://host/x/manifest.json?k=1", "plugins: a link with a key");
        Eq(Plugins.ManifestLink("file:///etc/x"), null, "plugins: another scheme");
        var repo = Plugins.ToRepo("https://host/x/manifest.json", """
            {"name":"Mine","version":"1.2","scrapers":[
                {"id":"a","name":"A","filename":"providers/a.js","supportedTypes":["movie"]},
                {"id":"b","name":"B","filename":"https://other/b.js"},
                {"id":"off","filename":"c.js","enabled":false},
                {"id":"ios","filename":"d.js","supportedPlatforms":["ios"]},
                {"id":"not","filename":"e.js","disabledPlatforms":["Android"]}]}
            """);
        Eq(string.Join(" ", repo?.Plugins.Select(p => $"{p.Link} {string.Join('+', p.Types)}") ?? new[] { "" }), "https://host/x/providers/a.js movie https://other/b.js movie+tv", "plugins: a repository");
        Eq((Plugins.ToRepo("https://host/manifest.json", """{"name":"An addon","resources":["stream"]}"""), Plugins.ToRepo("https://host/manifest.json", "<html>")), (null, null), "plugins: not a repository");
        var hash = new string('a', 40);
        var hits = Search.ToStreamHits(Plugins.ToStreams((JsonArray)JsonNode.Parse("""
            [{"name":"Src","title":"Film 2020","url":"https://cdn/x.mp4","quality":"1080p","size":"1.5 GB","headers":{"Referer":"https://src/","Range":"bytes=0-"}},
             {"title":"Magnet 720p","url":"magnet:?xt=urn:btih:HASH&tr=udp%3A%2F%2Ft%3A1","seeders":12},
             {"title":"Nothing to play"}]
            """.Replace("HASH", hash))!), "movie", "Src");
        Eq(hits.Count, 2, "plugins: a link and a magnet");
        Eq((hits[0].Direct, hits[0].Quality, hits[0].Size, string.Join(",", hits[0].Headers)), (true, "1080p", (long)(1.5 * 1024 * 1024 * 1024), "[Referer, https://src/]"), "plugins: a link, its headers but not its range");
        Eq((hits[1].Id, hits[1].Seeders, hits[1].Uri.Contains("udp%3A%2F%2Ft%3A1")), (hash, 12, true), "plugins: a magnet and its tracker");

        string Run(string code, (int, int)? ep = null, int ms = 20_000)
        {
            using var stop = new CancellationTokenSource(ms);
            try { return PluginRuntime.Streams("test", code, 603, ep, stop.Token).GetAwaiter().GetResult().ToJsonString(); }
            catch (OperationCanceledException) { return "stopped"; }
            catch (Exception e) { return e.Message; }
        }
        // What plugins lean on: arguments, async, timers, cheerio, crypto-js, URL and text encoding.
        Eq(Run("""
            const cheerio = require('cheerio');
            const CryptoJS = require('crypto-js');
            async function getStreams(id, type, season, episode) {
                await new Promise(done => setTimeout(done, 20));
                setTimeout(() => {}, 60000); // one left running must not hold the answer up
                const page = cheerio.load('<ul><li class="s" data-u="/1">One</li><li class="s" data-u="/2">Two</li></ul>');
                const out = [];
                page('.s').each((i, el) => out.push([page(el).text(), new URL(page(el).attr('data-u'), 'https://host/a').href]));
                out.push(CryptoJS.MD5('x').toString(), [id, type, season, episode].join(), new TextDecoder().decode(new TextEncoder().encode('é')) === 'é',
                    page('li:contains("Two")').attr('data-u'), page('ul').find('> li:eq(0)').text(), page('ul').text(), page('[').length);
                return out;
            }
            module.exports = { getStreams };
            """, (2, 3)), """[["One","https://host/1"],["Two","https://host/2"],"9dd4e461268c8034f5c8564e155c67a6","603,tv,2,3",true,"/2","One","One Two",0]""", "plugin: runs");
        Eq(Run("module.exports.getStreams = async () => { throw new Error('nope') }"), "nope", "plugin: its own error");
        Eq(Run("var x = 1"), "No getStreams in this plugin", "plugin: not one");
        Eq(Run("module.exports.getStreams = () => new Promise(() => {})"), "test gave no answer", "plugin: a promise nobody keeps");
        Eq(Run("while (true) {}", ms: 300), "stopped", "plugin: an endless loop");
        Eq(Run("module.exports.getStreams = async () => { while (true) try { for (;;); } catch (e) {} }", ms: 300), "stopped", "plugin: one that won't be told");
        Eq(Run("const f = () => f() + 1; f()").Contains("recursion"), true, "plugin: endless recursion");

        // The home network is out of reach, by address and by asking.
        foreach (var a in new[] { "127.0.0.1", "10.0.0.1", "192.168.1.1", "172.16.0.1", "169.254.1.1", "0.0.0.0", "::1", "fd00::1", "fe80::1", "::ffff:192.168.1.1", "100.64.0.1", "100.127.255.1", "64:ff9b::192.168.1.1", "::ffff:100.64.0.1" })
            Eq(PluginRuntime.IsHome(IPAddress.Parse(a)), true, $"home address {a}");
        foreach (var a in new[] { "1.1.1.1", "172.32.0.1", "2606:4700::1111", "100.63.0.1", "100.128.0.1", "64:ff9b::1.1.1.1", "::ffff:1.1.1.1" }) Eq(PluginRuntime.IsHome(IPAddress.Parse(a)), false, $"address {a}");
        bool Near(string a, string b, int length) => PluginRuntime.SamePrefix(IPAddress.Parse(a).GetAddressBytes(), IPAddress.Parse(b).GetAddressBytes(), length);
        Eq((Near("2001:db8:1:2::9", "2001:db8:1:2:a::1", 64), Near("2001:db8:1:2::9", "2001:db8:1:2:a::1", 128), Near("2001:db8:1:3::9", "2001:db8:1:2::1", 64), Near("2001:db8:1:3::9", "2001:db8:1:2::1", 60)), (true, true, false, true), "own IPv6 network");
        foreach (var l in new[] { "http://localhost:1/a", "http://LOCALHOST./a", "http://nas.local/a", "http://192.168.1.2:8096/a", "http://0x7f.1/a", "http://2130706433/a", "http://[::1]/a", "http://[::ffff:10.0.0.1]/a", "not a link" })
            Eq(PluginRuntime.LeadsHome(l), true, $"link home {l}");
        foreach (var l in new[] { "https://cdn.example/a", "https://1.1.1.1/a", "https://local.example/a", "magnet:?xt=urn:btih:" + hash }) Eq(PluginRuntime.LeadsHome(l), false, $"link {l}");
        Eq(Plugins.ToStreams((JsonArray)JsonNode.Parse("""[{"url":"http://192.168.1.1/x.mp4"},{"url":{"url":"http://nas.local/x.mp4"}},{"url":"https://cdn/x.mp4"}]""")!).Count, 1, "plugins: a stream on the home network is left out");
        using var home = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        home.Start();
        Eq(Run($"module.exports.getStreams = async () => [(await fetch('http://localhost:{((IPEndPoint)home.LocalEndpoint).Port}/')).status]"), "[0]", "plugin: asks this computer");
        Eq(home.Pending(), false, "plugin: not even connected");
        return failed;
    }
}
