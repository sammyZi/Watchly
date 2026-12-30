using System.IO;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Watchly.Controls;
using Watchly.Core;
using Watchly.Views;

namespace Watchly;

/// <summary>
/// `Watchly --smoke` (copied from windows/Watchly/Smoke.cs): the phone's lib tests
/// run against the shared C# ports, then every screen is built and laid out in a
/// hidden-ish window. No torrent is opened. Exit code 0 means everything passed;
/// failures go to watchly-smoke.log in the temp folder.
/// </summary>
static class Smoke
{
    static readonly List<string> Failures = new();

    static void Eq<T>(T actual, T expected, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected)) Failures.Add($"{what}: expected «{expected}», got «{actual}»");
    }

    static void Ok(bool condition, string what)
    {
        if (!condition) Failures.Add(what);
    }

    static Hit H(string id, string name = "n", int seeders = 0, int leechers = 0, long size = 0, string scope = "episode", bool perFile = false, string uri = "m") =>
        new() { Id = id, Name = name, Uri = uri, Seeders = seeders, Leechers = leechers, Size = size, Scope = scope, PerFileSize = perFile };

    static TorrentFileInfo F(int index, string name, long size, bool video = true) => new() { Index = index, Name = name, Path = name, Size = size, IsVideo = video };

    public static int Run()
    {
        var log = Path.Combine(Path.GetTempPath(), "watchly-smoke.log");
        try
        {
            try { _ = Engine.TorrentEngine.Instance; } catch (Exception ex) { Failures.Add($"torrent engine: {ex}"); }
            Logic();
            Failures.AddRange(SourcesCheck.Failures());
            Failures.AddRange(ExtrasCheck.Failures());
            Screens();
        }
        catch (Exception e)
        {
            Failures.Add($"crashed: {e}");
        }
        Engine.Downloads.Instance.Live.Clear();
        File.WriteAllText(log, Failures.Count == 0 ? "ok\n" : string.Join("\n", Failures) + "\n");
        return Failures.Count == 0 ? 0 : 1;
    }

    static void Logic()
    {
        // A title page's warm-up: the start of the file and the index at its end, never outside the file, never a piece twice.
        const long mb = 1024 * 1024;
        Eq(string.Join(",", Engine.TorrentEngine.WarmPieces(10, 109, 400 * mb, 4 * mb, 8 * mb)), "10,11,109", "warm: head and index");
        Eq(string.Join(",", Engine.TorrentEngine.WarmPieces(10, 109, 400 * mb, 4 * mb, 24 * mb)), "10,11,12,13,14,15,109", "warm: stayed on");
        Eq(string.Join(",", Engine.TorrentEngine.WarmPieces(3, 4, 7 * mb, 4 * mb, 24 * mb)), "3,4", "warm: a file smaller than its warm-up");
        // Five episodes of a pack in a row: the page goes on to the sixth, and the first isn't the fifth's progress.
        var fiveRun = Enumerable.Range(1, 8).Select(n => new Episode { Id = $"tt1:1:{n}", Season = 1, Number = n }).ToList();
        var fivePack = new HistoryItem
        {
            Uri = "pack", Imdb = "tt1", Kind = "tv", LastFileIndex = 4,
            Files = fiveRun.Select(e => new TorrentFileInfo { Index = e.Number - 1, Name = $"Show.S01E0{e.Number}.mkv", Path = $"Show.S01E0{e.Number}.mkv", IsVideo = true }).ToList(),
            Positions = Enumerable.Range(0, 5).ToDictionary(n => n, _ => 990.0), Durations = Enumerable.Range(0, 5).ToDictionary(n => n, _ => 1000.0),
        };
        var fiveLinks = new Dictionary<string, string> { ["tt1:1:1"] = "pack" };
        var fiveShow = new Title { Imdb = "tt1", Kind = "tv", Episodes = fiveRun };
        Ok(History.ContinueEpisode(fiveShow, new[] { fivePack }, fiveLinks)?.Id == "tt1:1:6", "continue: five watched, on to the sixth");
        Ok(History.ContinueEpisode(fiveShow, new[] { fivePack with { Positions = new(fivePack.Positions!) { [4] = 300 } } }, fiveLinks)?.Id == "tt1:1:5", "continue: the fifth left part-way");
        Ok(History.ContinueEpisode(fiveShow, Array.Empty<HistoryItem>(), fiveLinks) is null, "continue: nothing played");
        Ok(History.NamesItself(fivePack, 4, fiveRun) && !History.NamesItself(fivePack with { Files = new() { new TorrentFileInfo { Index = 4, Name = "1080p" } } }, 4, fiveRun), "continue: a pack's file goes by its own name");

        // StartKits.Zero: fallocate (F_PUNCHHOLE on a Mac) punches the range, the rest of the file untouched.
        var kit = Path.Combine(Path.GetTempPath(), "watchly-smoke-kit.bin");
        File.WriteAllBytes(kit, Enumerable.Repeat((byte)0xff, 16384).ToArray());
        Ok(Engine.StartKits.Zero(kit, new() { (4096, 8192) }), "start kit: range zeroed");
        var back = File.ReadAllBytes(kit);
        Ok(back.Length == 16384 && back[4095] == 0xff && back[4096] == 0 && back[8191] == 0 && back[8192] == 0xff, "start kit: only that range, size kept");
        File.WriteAllBytes(kit, Enumerable.Repeat((byte)0xff, 16384).ToArray());
        Ok(Engine.StartKits.Zero(kit, new() { (100, 12300), (13000, 13010) }), "start kit: ranges off the blocks zeroed");
        back = File.ReadAllBytes(kit);
        Ok(back.Select((b, i) => (b, i)).All(x => x.b == ((x.i >= 100 && x.i < 12300) || (x.i >= 13000 && x.i < 13010) ? 0 : 0xff)), "start kit: only those bytes");
        File.Delete(kit);
        // What libVLC asks the film server for: the start, on from somewhere, the last bytes, past the end.
        Eq(Engine.FilmServer.Range(null, 100), (0L, 99L), "no range is the whole film");
        Eq(Engine.FilmServer.Range("bytes=40-", 100), (40L, 99L), "on from a place");
        Eq(Engine.FilmServer.Range("bytes=40-49", 100), (40L, 49L), "a part");
        Eq(Engine.FilmServer.Range("bytes=-10", 100), (90L, 99L), "the last bytes");
        Eq(Engine.FilmServer.Range("bytes=100-", 100), null, "past the end");
        const string ftyp = "00000010667479706973" + "6F6D00000200", none = "0000000000000000";
        Eq(Engine.FilmServer.Mp4Index(Convert.FromHexString(ftyp + "000000646D6F6F76" + none), 1000), (116L, 1000L), "an MP4's index first");
        Eq(Engine.FilmServer.Mp4Index(Convert.FromHexString(ftyp + "000002006D646174" + none), 1000), (32L, 528L), "an MP4's index last");
        Eq(Engine.FilmServer.Mp4Index(new byte[64], 1000), null, "no MP4");
        // The seek bar's grey, by bytes, lined up at the playhead (2:01 of 23:52 read at 14.5% of the file).
        var bar = Engine.StreamSession.OnTimeline(new[] { (0.0, 1.0), (0.15, 0.2) }, 0.145, 0.0845);
        Eq(bar[0], (0.0, 1.0), "the whole file still fills the bar");
        Ok(bar[1].From > 0.0845, "a span past the read point draws past the playhead");
        // A pack's other file beside a kept start: all of it goes, or all but a kept piece's share (16-byte pieces).
        Eq(Engine.StartKits.Outside(0, 40, 16, new HashSet<int> { 5 }), null, "a file touching no kept piece is deleted");
        var outside = Engine.StartKits.Outside(40, 40, 16, new HashSet<int> { 2, 4 })!;
        Ok(outside.Count == 1 && outside[0] == (8L, 24L), "only the unkept middle piece is zeroed");

        var sealedKey = Secrets.Protect(System.Text.Encoding.UTF8.GetBytes("subdl_smoke"));
        Ok(!System.Text.Encoding.UTF8.GetString(sealedKey).Contains("subdl_smoke"), "SubDL key stored encrypted");
        Eq(System.Text.Encoding.UTF8.GetString(Secrets.Unprotect(sealedKey)), "subdl_smoke", "SubDL key reads back");

        // LibTest.kt: addon subtitle rows, subtitlesRanked, IntroDB
        var open = AddonSubs.ToSubs(JsonNode.Parse("""
            {"subtitles":[
                {"id":"1","url":"https://subs.example.org/a","lang":"eng","subtitleFileName":"Show.S01E01.720p.BluRay.x264-GROUP.srt","movieReleaseName":"Show.S01E01.720p.BluRay.x264-GROUP","season":1,"episode":1},
                {"id":"2","url":"https://subs.example.org/b","lang":"ger","subtitleFileName":"film_ger.srt","season":0,"episode":0},
                {"id":"3","lang":"eng"}
            ]}
            """));
        Eq(open.Count, 2, "opensubs: rows with a url");
        Eq(open[0].Language, "EN", "opensubs: three letters become the app's code");
        Eq(open[0].Episode, (int?)1, "opensubs: episode");
        Eq(open[1].Language, "DE", "opensubs: ger");
        Eq(open[1].Release, "film_ger", "opensubs: release from the file name");
        Eq(open[1].Season, (int?)null, "opensubs: a film's 0/0 is no episode");
        static Sub Sb(string release, string lang = "EN") => new(release, release, lang, "u/" + release, null, null);
        var ranked = Subtitles.Rank(new[] { Sb("Show.S01E01.1080p.WEB-OTHER"), Sb("Show.S01E01.720p.BluRay.x264-GROUP"), Sb("show.s01e01.720p.bluray.x264-group"), Sb("Show.S01E01.FR", "FR") },
            "en", "Show.S01E01.720p.BluRay.x264-GROUP.mkv");
        Eq(string.Join(",", ranked.Select(r => r.Release)), "Show.S01E01.720p.BluRay.x264-GROUP,Show.S01E01.1080p.WEB-OTHER", "subs: English, one per release, matching release first");
        Eq(string.Join(",", Subtitles.Rank(new[] { Sb("Film.WEB"), Sb("Film.1080p.BluRay", "FR") }, "HI", "Film.1080p.BluRay.mkv").Select(r => r.Language)), "FR,EN", "subs: none in the language, every language");
        Eq(Subtitles.Rank(new[] { Sb("") with { Url = "u/1" }, Sb("") with { Url = "u/2" } }, "EN", "Film.mkv").Count, 2, "subs: nameless ones are each their own");
        var show = new Title { Imdb = "tt1", Year = "2019–2022", Rating = "7.4" };
        Ok(PressMe.Fits(show, null, null) && PressMe.Fits(show, 7, 2010) && !PressMe.Fits(show, 8, null) && !PressMe.Fits(show, null, 2020), "press me: the rating and decade asked for");
        Ok(!PressMe.Fits(new Title(), 6, null) && !PressMe.Fits(new Title(), null, 0) && PressMe.Fits(new Title { Year = "1972" }, null, 0), "press me: unrated, undated, old");
        var shown = new List<string>();
        PressMe.Ask("movie");
        foreach (var g in new[] { "War", "Horror", "Comedy", "Horror" }) PressMe.Filters[1].Options.First(o => o.Label == g).Pick();
        Eq(PressMe.Filters[1].Now, "War +1", "press me: several genres, ticked and unticked");
        PressMe.Ask(PressMe.Anime);
        Eq(PressMe.Filters[1].Now, "Comedy", "press me: a genre anime hasn't is dropped");
        PressMe.Filters[1].Options[0].Pick();
        PressMe.Ask("movie");
        var both = new Title { Genres = new() { "Drama", "Horror", "Comedy" } };
        Ok(PressMe.HasAll(both, new[] { "Horror", "Comedy" }) && !PressMe.HasAll(both, new[] { "Horror", "War" }) && PressMe.HasAll(both, new[] { "War" }), "press me: a title with both genres, not one of them");
        Ok(!PressMe.Filters[1].On, "press me: any genre unticks them all");
        var pair = new List<Title> { show, new() { Imdb = "tt2" } };
        var three = new[] { PressMe.Pick(pair, shown), PressMe.Pick(pair, shown), PressMe.Pick(pair, shown) };
        Ok(three[0] != three[1] && three[1] != three[2], "press me: a skipped one stays away until all were shown");
        Ok(PressMe.Pick(new() { show }, new() { "tt1" }) == show && PressMe.Pick(new(), new()) is null, "press me: the only one, again; nothing from nothing");
        Eq(IntroDb.Parse("""{"intro":{"start_sec":12.5,"end_sec":70}}"""), new Intro(12.5, 70), "introdb: seconds");
        Eq(IntroDb.Parse("""{"intro":{"start_ms":5000,"end_ms":65000}}"""), new Intro(5, 65), "introdb: milliseconds");
        Eq(IntroDb.Parse("""{"intro":{"start_sec":70,"end_sec":12}}"""), null, "introdb: backwards window");
        Eq(IntroDb.Parse("""{"intro":null,"recap":{"start_sec":0,"end_sec":79}}""", Core.Span.Recap), new Intro(0, 79, Core.Span.Recap), "introdb: the recap");
        Ok(new Intro(30, 90).Covers(29) && !new Intro(30, 90).Covers(89.5), "intro: covers with a lead, not the last second");
        Eq(string.Join(" ", Intro.OnBar(new Intro[] { new(0, 250), new(2400, 9000, Core.Span.Credits), new(100, 200, Core.Span.Credits), new(3000, 3100) }, 2500).Select(s => $"{s.Span} {s.From * 100:0}-{s.To * 100:0}")), "Intro 0-10 Credits 96-100", "intro: on the bar, none past the end nor credits in the first half");

        // LibTest.kt: addons
        Eq(Addons.Base("stremio://addon.example.org/abc/manifest.json"), "https://addon.example.org/abc", "addonBase stremio link");
        Eq(Addons.Base("https://addon.example.org/abc/"), "https://addon.example.org/abc", "addonBase trailing slash");
        Eq(Addons.Base("addon.example.org"), "https://addon.example.org", "addonBase bare host");
        Eq(Addons.Base("ftp://addon.example.org"), null, "addonBase other scheme");
        var addon = Addons.ToAddon("https://a.example.org", JsonNode.Parse("""
            {"id":"x","name":"Mine","types":["movie","series"],"idPrefixes":["tt"],
             "resources":["stream",{"name":"subtitles","types":["movie"],"idPrefixes":["tt","kitsu"]}]}
            """));
        Ok(addon is not null && addon.Serves("stream", "series", "tt1:1:2"), "addon serves its type and prefix");
        Ok(addon is not null && !addon.Serves("stream", "series", "kitsu:1"), "addon refuses other prefixes");
        Ok(addon is not null && addon.Serves("subtitles", "movie", "kitsu:1") && !addon.Serves("subtitles", "series", "tt1"), "addon resource's own types and prefixes");
        Ok(addon is not null && !(addon with { On = false }).Serves("stream", "movie", "tt1"), "addon off serves nothing");
        Eq(addon?.Host, "a.example.org", "addon host");
        Eq(addon?.Offers, "streams · subtitles", "addon offers");
        Eq(Addons.ToAddon("https://a.example.org", JsonNode.Parse("""{"name":"Empty","resources":[]}""")), null, "manifest serving nothing is no addon");

        // search.test.ts
        var streams = (JsonArray)JsonNode.Parse("""
            [{"name":"Addon","title":"The.Matrix.1999.2160p.BluRay.x265\n👤 84 💾 51.3 GB","infoHash":"AA0FD381C944A72CABB3E962D5F727C8694D7DD6"},
             {"name":"Mine 1080p","url":"https://media.example.org/films/matrix.mkv","behaviorHints":{"filename":"The.Matrix.1999.mkv","videoSize":1234}},
             {"name":"Proxied","url":"https://media.example.org/p.mkv","behaviorHints":{"proxyHeaders":{"request":{}}}},
             {"name":"Nothing to play","title":"x"}]
            """)!;
        var hits = Search.ToStreamHits(streams, "movie", "Mine");
        // Proxied links play now (with their headers); the Windows copy of this check still says 2.
        Eq(hits.Count, 3, "streams: a torrent and two links, nothing empty");
        Eq(hits[0].Id, "aa0fd381c944a72cabb3e962d5f727c8694d7dd6", "streams: torrent keyed by info hash");
        Ok(hits[0].Uri.StartsWith("magnet:?xt=urn:btih:aa0fd381c944a72cabb3e962d5f727c8694d7dd6&dn=") && hits[0].Uri.Contains("&tr="), "magnet carries hash and trackers");
        Eq(hits[0].Seeders, 84, "streams: seeders from 👤");
        Eq(hits[0].Size, (long)Math.Round(51.3 * 1024 * 1024 * 1024), "streams: size from 💾");
        Ok(!hits[0].Direct && hits[1].Direct, "streams: a url plays directly");
        Eq(hits[1].Name, "The.Matrix.1999.mkv", "streams: the file's own name");
        Eq(hits[1].Size, 1234L, "streams: the file's own size");
        Eq(hits[1].Quality, "1080p", "streams: quality from the label");
        Eq(hits[1].Addon, "Mine", "streams: which addon");
        Eq(Search.LinkHit("https://media.example.org/Film.2020.720p.mp4")?.Name, "Film.2020.720p.mp4", "linkHit names a pasted link");
        Ok(Search.LinkHit("magnet:?xt=urn:btih:aa0fd381c944a72cabb3e962d5f727c8694d7dd6") is { Direct: false }, "linkHit magnet is a torrent");
        Eq(Search.LinkHit("The Matrix"), null, "linkHit words are no link");
        Ok(!Search.IsDirectLink("https://x.example.org/thing.torrent") && Search.IsDirectLink("http://nas.local/a.mkv"), "isDirectLink");
        Eq(string.Join(",", Search.Rank(new[] { H("seed", seeders: 900), H("link", uri: "https://x.example.org/a.mkv") }).Select(h => h.Id)), "link,seed", "rank links first");

        // Every stream shape: fileIdx, sources trackers, proxyHeaders, ytId / externalUrl.
        var shapes = Search.ToStreamHits((JsonArray)JsonNode.Parse("""
            [{"name":"T","title":"Show.S01.1080p","infoHash":"aa0fd381c944a72cabb3e962d5f727c8694d7dd6","fileIdx":3,"sources":["tracker:udp://tr.example.org:80/announce","dht:aa0f"]},
             {"name":"L","url":"https://media.example.org/a.mkv","behaviorHints":{"filename":"A.mkv","proxyHeaders":{"request":{"User-Agent":"UA/1","Referer":"https://media.example.org/"}}}},
             {"name":"Trailer","title":"Trailer","ytId":"abc123"},
             {"name":"Page","title":"On the site","externalUrl":"https://site.example.org/watch"}]
            """)!, "tv", "Mine");
        Eq(shapes.Count, 4, "every stream shape kept");
        Eq(shapes[0].FileIdx, (int?)3, "fileIdx on a torrent");
        Ok(shapes[0].Uri.Contains("&tr=" + Uri.EscapeDataString("udp://tr.example.org:80/announce")), "sources trackers go into the magnet");
        Eq(shapes[1].Headers.GetValueOrDefault("User-Agent"), "UA/1", "proxyHeaders kept for a link");
        Ok(shapes[1].Direct && !shapes[1].External, "a link with headers still plays directly");
        Ok(shapes[2].External && shapes[2].Uri == "https://www.youtube.com/watch?v=abc123" && !shapes[2].IsTorrent, "ytId opens in the browser");
        Ok(shapes[3].External && !shapes[3].Direct, "externalUrl opens in the browser");
        Eq(Search.Rank(shapes).Last().External, true, "other apps' streams last");

        // Catalogues, meta types and kinds.
        var catalogs = Addons.ToAddon("https://c.example.org", JsonNode.Parse("""
            {"name":"Lists","resources":[{"name":"meta","types":["channel"],"idPrefixes":["yt:"]}],"types":["channel"],
             "catalogs":[{"type":"channel","id":"top","name":"Top"},{"type":"movie","id":"g","name":"By genre","extra":[{"name":"genre","isRequired":true}]},
                         {"type":"series","id":"s","name":"Search","extraSupported":["search"]}]}
            """));
        Ok(catalogs is not null && catalogs.Catalogs.Count == 3, "a catalogue-only addon is an addon");
        Eq(catalogs?.MetaTypes("yt:1", "series").FirstOrDefault(), "channel", "meta types by id prefix");
        Ok(catalogs is not null && catalogs.Catalogs[1].Required && catalogs.Catalogs[2].Search, "required and search extras");
        Eq(Addons.KindOfType("tv"), "movie", "live tv plays its own id");
        Eq(Addons.KindOfType("channel"), "tv", "a channel holds videos");
        Eq(Addons.TypeLabel("channel"), "Channels", "type label");
        Ok(catalogs is not null && catalogs.ShelfKey(catalogs.Catalogs[0]).StartsWith("addon:") && !catalogs.ShelfKey(catalogs.Catalogs[0]).Contains("example"), "shelf key keeps the link out");
        var channel = Meta.ToEpisodes((JsonArray)JsonNode.Parse("""[{"id":"yt:v1","title":"First"},{"id":"yt:v2","title":"Second"}]""")!);
        Eq(string.Join(",", channel.Select(e => $"{e.Season}:{e.Number}:{e.Id}")), "1:1:yt:v1,1:2:yt:v2", "a channel's videos numbered in order");
        var own = Meta.ToTitles((JsonArray)JsonNode.Parse("""[{"id":"my:1","type":"other","name":"Mine"}]""")!, "tv", true, true);
        Ok(own.Count == 1 && own[0].Episodes.Single().Id == "my:1" && own[0].StremioType == "other", "a custom type with no videos plays its own id");

        // StremioTest.kt
        Eq(Stremio.ParseLink("""{"result":{"success":true,"code":"34GW","link":"https://link.stremio.com/34GW"}}""").Code, "34GW", "link sign-in code");
        Eq(Stremio.ParseLinkRead("""{"result":null,"error":{"code":101}}"""), null, "link sign-in waiting");
        Eq(Stremio.ParseLinkRead("""{"result":{"authKey":"abc"}}"""), "abc", "link sign-in approved");
        var lib = Stremio.ParseLibrary(((JsonArray)JsonNode.Parse("""
            [{"_id":"tt1","name":"Film","type":"movie","removed":false,"temp":false,"_mtime":"2026-01-02T00:00:00.000Z","state":{"timeOffset":0,"duration":0,"timesWatched":1,"lastWatched":"2026-01-02T00:00:00.000Z"}},
             {"_id":"tt2","name":"Show","type":"series","removed":false,"temp":true,"state":{"timeOffset":600000,"duration":2400000,"video_id":"tt2:3:4","lastWatched":"2026-01-03T00:00:00.000Z"}},
             {"_id":"tt4","name":"Half","type":"movie","removed":false,"temp":false,"state":{"timeOffset":3000000,"duration":6000000,"lastWatched":"2026-01-01T00:00:00.000Z"}}]
            """)!).OfType<JsonObject>());
        Ok(lib.Films.SetEquals(new[] { "tt1" }), "stremio films watched");
        Eq(string.Join(",", lib.Paused.Select(p => p.Imdb)), "tt2,tt4", "stremio paused newest first");
        Eq(lib.PausedSeconds("tt2", (3, 4)), (double?)600, "stremio paused to the second");
        Eq(string.Join(",", lib.Seen.Select(s => s.Imdb)), "tt1,tt4", "stremio library leaves temp out");
        Eq(Stremio.EpOfVideo("kitsu:123:1:5"), ((int, int)?)(1, 5), "episode of an addon's id");
        var fresh = Stremio.LibraryItem(null, "tt1", "Film", "movie", null, now: 0, change: s => s["timeOffset"] = 5000);
        Ok(fresh["temp"]!.GetValue<bool>() && fresh["_mtime"]!.GetValue<string>() == "1970-01-01T00:00:00.000Z" && fresh["state"]!["video_id"] is null, "library item written whole");
        var collection = new[]
        {
            (JsonObject)JsonNode.Parse("""{"transportUrl":"https://own.example.org/cfg/manifest.json","flags":{"protected":true},"manifest":{"id":"c"}}""")!,
            (JsonObject)JsonNode.Parse("""{"transportUrl":"https://a.example.org/cfg/manifest.json","manifest":{"id":"a"}}""")!,
        };
        // The account gets this PC's changes and no more: a removed one goes, a new one is added whole, and one this PC never had stays.
        static Addon Ad(string id) => Addons.ToAddon($"https://{id}.example.org/cfg", JsonNode.Parse("""{"id":"x","name":"X","resources":["stream"],"types":["movie"]}"""))!;
        static string Hosts(IEnumerable<JsonObject> all) => string.Join(" ", all.Select(e => new Uri(e["transportUrl"]!.GetValue<string>()).Host.Split('.')[0]));
        var unsent = Stremio.AddonChanges.None;
        Eq(Hosts(Stremio.Mirrored(collection, new[] { Ad("t") }, unsent)), "own a", "nothing changed here: the account stays as it is");
        var added = Stremio.Mirrored(collection, new[] { Ad("t") }, unsent.With(Array.Empty<Addon>(), new[] { Ad("t") }));
        Eq(Hosts(added), "own a t", "an addon added here joins the account's own");
        Eq(added[2]["transportName"]!.GetValue<string>(), "http", "a new addon is a whole entry");
        Eq(Hosts(Stremio.Mirrored(added, new[] { Ad("t") }, unsent.With(new[] { Ad("a"), Ad("own"), Ad("t") }, new[] { Ad("t") }))), "own t", "an addon removed here goes, a protected one stays");
        Eq(Hosts(Stremio.Mirrored(added, new[] { Ad("t"), Ad("a") }, unsent.With(new[] { Ad("a"), Ad("t") }, new[] { Ad("t"), Ad("a") }))), "own t a", "addons moved here move there");
        Eq(unsent.With(new[] { Ad("a") }, Array.Empty<Addon>()).With(Array.Empty<Addon>(), new[] { Ad("a") }).Removed.Count, 0, "an addon put back is no longer a removal");

        Eq(AniList.SignIn("watchly://anilist#access_token=stranger&expires_in=60"), false, "a sign-in nobody asked for here is refused");

        // Progress is in percent: 5 is barely started, not watched five times over.
        var pilot = new[] { new Episode { Id = "tt1:1:1", Season = 1, Number = 1 } };
        Eq(Meta.SeasonWatched(pilot, 1, new Dictionary<string, double> { ["tt1:1:1"] = 5 }), false, "a season barely started isn't watched");
        Eq(Meta.SeasonWatched(pilot, 1, new Dictionary<string, double> { ["tt1:1:1"] = 95 }), true, "a season watched through is");

        // Half-watched here at 100: a finish on another device since keeps the old spot from going up; a rewatch goes.
        var half = new HistoryItem { Uri = "n", Title = "Show", Imdb = "tt7", Kind = "tv", Files = new() { F(0, "Show.S01E01.mkv", 1) }, LastFileIndex = 0, Positions = new() { [0] = 600 }, Durations = new() { [0] = 1200 }, Played = new() { [0] = 100 } };
        static StremioLibrary Finished(long at) => Nuvio.Parse("[]", $$"""[{"content_id":"tt7","content_type":"series","season":1,"episode":1,"watched_at":{{at}}}]""", "[]");
        Eq(Nuvio.Backlog(new[] { half }, Finished(200)).Progress.Count, 0, "an episode finished elsewhere stays watched");
        Eq(Nuvio.Backlog(new[] { half }, Finished(50)).Progress.Count, 1, "an episode begun again after finishing keeps its new spot");

        // One resume spot per title on this PC, whichever release opens it.
        var older = new HistoryItem { Uri = "a", Title = "Film.720p", Imdb = "tt9", Files = new() { F(0, "Film.720p.mkv", 1) }, LastFileIndex = 0, Positions = new() { [0] = 600 }, Durations = new() { [0] = 6000 }, Played = new() { [0] = 100 } };
        var newer = new HistoryItem { Uri = "b", Title = "Film.1080p", Imdb = "tt9", Files = new() { F(0, "Film.1080p.mkv", 1) }, LastFileIndex = 0, Positions = new() { [0] = 2400 }, Durations = new() { [0] = 6000 }, Played = new() { [0] = 200 } };
        Eq(History.ResumeAt(new[] { older, newer }, older, 0, "Film.720p.mkv"), (double?)2400, "an older release resumes where the title was last left");
        Eq(History.ResumeAt(new[] { older, newer }, newer, 0, "Film.1080p.mkv"), (double?)2400, "the newest release keeps its own spot");
        Eq(History.LatestPerTitle(new[] { older with { At = 999 }, newer }).Single().Uri, "b", "Continue Watching shows the release played last");

        Eq(Search.Quality("Some.Film.2160p.WEB"), "4K", "quality 4K");
        Eq(Search.Quality("Some.Film.720p"), "720p", "quality 720p");
        Eq(Search.Quality("Some.Film.DVDRip"), null, "quality none");
        Eq(Search.Health(500), "fast", "health fast");
        Eq(Search.Health(0), "dead", "health dead");

        Eq(string.Join(",", Search.Rank(new[] { H("leech", leechers: 20), H("seed", seeders: 10) }).Select(h => h.Id)), "seed,leech", "rank seeders over leechers");
        Eq(string.Join(",", Search.Rank(new[] { H("partial", "The Matrix Pack", 100), H("exact", "The Matrix Reloaded", 80) }, "matrix reloaded").Select(h => h.Id)), "exact,partial", "rank full name match");
        Eq(string.Join(",", Search.RankEpisode(new[] { H("all", "Show S01-S05", 99, scope: "complete"), H("ep", "Show S01E02 1080p", 80), H("pack", "Show S01 COMPLETE", 40, scope: "season") }, "", 1).Select(h => h.Id)), "pack,ep,all", "rankEpisode order");

        Eq(Search.EpisodeTag(1, 2), "S01E02", "episodeTag");
        Eq(Search.ScopeOf("Ted Lasso S01E02 1080p WEB-DL"), "episode", "scope episode");
        Eq(Search.ScopeOf("Ted.Lasso.S01E01-E10.1080p"), "season", "scope range season");
        Eq(Search.ScopeOf("Ted.Lasso.S01.COMPLETE.720p.WEBRip"), "season", "scope season");
        Eq(Search.ScopeOf("Ted Lasso Seasons 1-3 COMPLETE 1080p"), "complete", "scope seasons range");
        Eq(Search.ScopeOf("Prison Break [S01-S05] 1080p"), "complete", "scope S01-S05");
        Eq(Search.ScopeOf("Some.Film.2024.1080p.BluRay"), "episode", "scope film");
        Eq(Search.ScopeOf("Show Complete Series S02E05"), "episode", "scope marker wins");

        Eq(Search.ParseEpisode("Ted.Lasso.S01E02.1080p.mkv"), (1, 2), "parseEpisode S01E02");
        Eq(Search.ParseEpisode("Show S1 E2.mkv"), (1, 2), "parseEpisode S1 E2");
        Eq(Search.ParseEpisode("Show 1x02.mkv"), (1, 2), "parseEpisode 1x02");
        Eq(Search.ParseEpisode("Some.Film.2024.1080p.mkv"), null, "parseEpisode film");
        Eq(Search.ParseEpisode("One.Piece.S01E1071.1080p.mkv"), (1, 1071), "parseEpisode 4-digit episode");

        // Anime: running episode numbers, no season.
        Eq(Search.ParseAbsolute("[Group] Jujutsu Kaisen - 29 (1080p) [ABCD1234].mkv"), 29, "parseAbsolute dash");
        Eq(Search.ParseAbsolute("One Piece E1071 1080p"), 1071, "parseAbsolute E1071");
        Eq(Search.ParseAbsolute("Naruto Shippuden Episode 145 [720p]"), 145, "parseAbsolute Episode 145");
        Eq(Search.ParseAbsolute("[Other-group] Show - 05v2 [1080p].mkv"), 5, "parseAbsolute v2");
        Eq(Search.ParseAbsolute("Some Film - 1080p.mkv"), null, "parseAbsolute resolution");
        Eq(Search.ParseAbsolute("Dune - 2021.mkv"), null, "parseAbsolute year");
        Eq(Search.ParseAbsolute("Ted.Lasso.S01E02.mkv"), null, "parseAbsolute leaves SxxEyy");
        Eq(Search.ParseAbsolute("[some group] Jujutsu Kaisen S2 [29] [1080p] [H265 AAC].mp4"), 29, "parseAbsolute bracketed");
        Eq(Search.ParseAbsolute("[group]_One_Piece_588_[720p][C2543B95].mkv"), 588, "parseAbsolute underscores");
        Eq(Search.ParseAbsolute("Show Season 12 [1080p]"), null, "parseAbsolute not a season number");
        Eq(Search.ParseAbsolute("Show 1080p [GROUP]"), null, "parseAbsolute not a resolution");
        Eq(Search.ScopeOf("[some group] Jujutsu Kaisen S2 [29] [1080p]"), "episode", "scope bracketed anime episode");
        Eq(Search.ScopeOf("Jujutsu Kaisen S2 COMPLETE 1080p"), "season", "scope anime season pack");
        Eq(Search.ParseAbsolute("Stranger.Things.S04.COMPLETE.1080p.x265"), null, "parseAbsolute pack");
        Eq(Search.EpisodeSpan("[Group] Show (01-24) [BD 1080p] [Batch]"), (1, 24), "episodeSpan batch");
        Eq(Search.EpisodeSpan("Show Seasons 1-3"), (1, 3), "episodeSpan is only asked without season labels");
        Eq(Search.NamesEpisode("[Group] Jujutsu Kaisen - 29 (1080p)", 2, 5, 29), true, "namesEpisode absolute");
        Eq(Search.NamesEpisode("[Group] Jujutsu Kaisen - 05 (1080p)", 2, 5, 29), false, "namesEpisode not season 1's fifth");
        Eq(Search.NamesEpisode("Jujutsu Kaisen Season 2 - 05", 2, 5, 29), true, "namesEpisode season label");
        Eq(Search.NamesEpisode("[RH] Attack on Titan Season 2 - 05 [1080p]", 1, 5, 5), false, "namesEpisode other season's label");
        Eq(Search.NamesEpisode("[some group] Jujutsu Kaisen S2 [29] [1080p]", 2, 5, 29), true, "namesEpisode season label + running number");
        Eq(Search.NamesEpisode("Jujutsu Kaisen S02E05", 2, 5, 29), true, "namesEpisode SxxEyy");
        Eq(Search.NamesEpisode("Jujutsu Kaisen S2 COMPLETE", 2, 5, 29), null, "namesEpisode pack names none");
        Eq(Search.PickTag(2, 5, 29), "S02E05#29", "pickTag absolute");
        Eq(Search.PickTag(1, 5, 5), "S01E05", "pickTag plain");
        var jjk = new List<Episode>();
        for (var e = 1; e <= 24; e++) jjk.Add(new Episode { Id = $"tt:1:{e}", Season = 1, Number = e });
        for (var e = 1; e <= 23; e++) jjk.Add(new Episode { Id = $"tt:2:{e}", Season = 2, Number = e });
        jjk.Insert(0, new Episode { Id = "tt:0:1", Season = 0, Number = 1 });
        // Shelf ordering. Unknown rating or year goes last — it is unknown, not zero.
        var shelf = new List<Title>
        {
            new() { Imdb = "tt1", Name = "Bravo", Rating = "7.1", Year = "2019" },
            new() { Imdb = "tt2", Name = "Alpha", Rating = null, Year = null },
            new() { Imdb = "tt3", Name = "Charlie", Rating = "8.4", Year = "2024" },
        };
        Eq(string.Join(",", Meta.SortTitles(shelf, "popular").Select(t => t.Name)), "Bravo,Alpha,Charlie", "sortTitles popular keeps order");
        Eq(string.Join(",", Meta.SortTitles(shelf, "rating").Select(t => t.Name)), "Charlie,Bravo,Alpha", "sortTitles by rating");
        Eq(string.Join(",", Meta.SortTitles(shelf, "year").Select(t => t.Name)), "Charlie,Bravo,Alpha", "sortTitles by year");
        Eq(string.Join(",", Meta.SortTitles(shelf, "title").Select(t => t.Name)), "Alpha,Bravo,Charlie", "sortTitles by title");
        Eq(shelf[0].Name, "Bravo", "sortTitles leaves the shelf alone");

        Eq(Meta.AbsoluteNumber(jjk, 2, 5), 29, "absoluteNumber skips specials");
        Eq(Meta.AbsoluteNumber(new[] { new Episode { Season = 21, Number = 892 }, new Episode { Season = 21, Number = 893 } }, 21, 893), 893, "absoluteNumber keeps running numbering");
        Eq(string.Join(",", Meta.AbsoluteNumbers(jjk).Select(n => n.Number)), string.Join(",", jjk.Where(e => e.Season > 0).Select(e => Meta.AbsoluteNumber(jjk, e.Season, e.Number))), "absoluteNumbers matches absoluteNumber");
        Store.UseProfile(Profiles.Guest.Id, true);
        Store.SaveOwn("smoke-guest-only", 5);
        Eq(Store.LoadOwn("smoke-guest-only", 0), 5, "guest keeps things in memory");
        Store.UseProfile("", false);
        Eq(Store.LoadOwn("smoke-guest-only", 0), 0, "guest's things never reach the disk");
        var silo = new List<TorrentFileInfo>
        {
            new() { Index = 0, Path = "Silo S02/Silo.S02E03.1080p.mkv", Name = "Silo.S02E03.1080p.mkv", IsVideo = true },
            new() { Index = 1, Path = "Silo S02/Silo.S02E04.1080p.mkv", Name = "Silo.S02E04.1080p.mkv", IsVideo = true },
            new() { Index = 2, Path = "Silo S02/Silo.S02E03.1080p.srt", Name = "Silo.S02E03.1080p.srt", IsSubtitle = true },
            new() { Index = 3, Path = "Silo S02/Silo.S02E04.1080p.srt", Name = "Silo.S02E04.1080p.srt", IsSubtitle = true },
            new() { Index = 4, Path = "Silo S02/Subs/Silo.S02E04.1080p/2_English.srt", Name = "2_English.srt", IsSubtitle = true },
        };
        Eq(string.Join(",", Pick.SubtitlesFor(silo, 1)), "3,4", "a pack's episode gets only its own subtitles");
        var film = new List<TorrentFileInfo>
        {
            new() { Index = 0, Path = "Film/Film.2024.mkv", Name = "Film.2024.mkv", IsVideo = true },
            new() { Index = 1, Path = "Film/English.srt", Name = "English.srt", IsSubtitle = true },
            new() { Index = 2, Path = "Film/Subs/French.srt", Name = "French.srt", IsSubtitle = true },
        };
        Eq(string.Join(",", Pick.SubtitlesFor(film, 0)), "1,2", "a single film keeps every subtitle");
        Eq(new AppSettings().Resized(1).SubSize, "large", "subtitle size up");
        Eq(new AppSettings { SubSize = "huge" }.Resized(1).SubSize, "huge", "subtitle size stops at huge");
        Eq(new AppSettings { SubSize = "small" }.Resized(-1).SubRel, 20, "subtitle size stops at small");
        Eq(jjk[Meta.IndexOfEpisode(jjk, "[Group] Jujutsu Kaisen - 29 (1080p).mkv", "JJK/[Group] Jujutsu Kaisen - 29 (1080p).mkv")].Id, "tt:2:5", "indexOfEpisode running number");
        Eq(Meta.IndexOfEpisode(jjk, "[Group] Jujutsu Kaisen - 999 (1080p).mkv", "x.mkv"), -1, "indexOfEpisode a number past the end");
        Eq(string.Join(" ", Meta.SortTitles(new List<Title> { new() { Name = "a", Year = "2019–2022" }, new() { Name = "b", Year = "2023–" }, new() { Name = "c", Year = "2021" } }, "year").Select(t => t.Name)), "b c a", "sorted by the year it began");
        var leftAt = new HistoryItem { Imdb = "tt1", At = 100, LastFileIndex = 0, Files = new() { new() { Index = 0, Name = "Show.S01E02.mkv" } } };
        var movedOn = StremioLibrary.Empty with { Episodes = new() { ["tt1"] = new() { (1, 2) } }, Paused = new() { new("tt1", "Show", null, (1, 3), 40, null, 200) } };
        Eq(movedOn.FinishedSince(leftAt), true, "watched on elsewhere, and into the next episode");
        Eq(movedOn.FinishedSince(leftAt with { At = 300 }), false, "played here since");
        Eq(jjk[Meta.IndexOfEpisode(jjk, "Show - 05.mkv", "Show Season 2/Show - 05.mkv")].Id, "tt:2:5", "indexOfEpisode season folder");
        // "S2 - 05" reads as seasons 2 to 5 to SeasonsIn; it's the fifth of season 2.
        Eq(Search.SeasonSaid("[Group] Jujutsu Kaisen S2 - 05 (1080p)"), (int?)2, "seasonSaid S2 - 05");
        Eq(jjk[Meta.IndexOfEpisode(jjk, "[Group] Jujutsu Kaisen S2 - 05 (1080p).mkv", "[Group] Jujutsu Kaisen S2 - 05 (1080p).mkv")].Id, "tt:2:5", "indexOfEpisode S2 - 05");
        Eq(Search.ParseEpisode("[Group] Cyberpunk Edgerunners - S01E02v2 [BD 1080p].mkv"), (1, 2), "parseEpisode S01E02v2");

        Eq(string.Join(",", Search.SeasonsIn("Stranger.Things.S04.COMPLETE.1080p")), "4", "seasonsIn S04");
        Eq(string.Join(",", Search.SeasonsIn("Stranger.Things.Season.5.Complete.2025.720p")), "5", "seasonsIn Season.5");
        Eq(string.Join(",", Search.SeasonsIn("Show S01-S03 COMPLETE")), "1,2,3", "seasonsIn range");
        Eq(string.Join(",", Search.SeasonsIn("Show Seasons 1-3 COMPLETE")), "1,2,3", "seasonsIn spelled range");
        Eq(string.Join(",", Search.SeasonsIn("Show.S04.DDP5.1.Atmos.x265.10bit")), "4", "seasonsIn ignores codecs");
        Eq(string.Join(",", Search.SeasonsIn("Ocean's 8 2018 1080p")), "", "seasonsIn Ocean's 8");

        var merged = Search.Merge(new[] { new[] { H("a", seeders: 5, size: 100), H("b", seeders: 1) }, new[] { H("a", seeders: 900) } });
        Eq(merged.Count, 2, "merge dedupes");
        Eq(merged.First(h => h.Id == "a").Seeders, 900, "merge keeps bigger swarm");
        Eq(merged.First(h => h.Id == "a").Size, 100L, "merge keeps known size");
        var dual = Search.Merge(new[] { new[] { H("c", seeders: 900, size: 15L << 30) }, new[] { H("c", seeders: 20, size: 700L << 20, perFile: true) } });
        Eq(dual[0].PerFileSize, false, "merge flag follows size");

        var pb = Search.RankEpisode(new[]
        {
            H("a", "Prison Break (2005) Season 1-5 S01-S05 1080p BluRay x265 HEVC", 145, scope: Search.ScopeOf("Prison Break (2005) Season 1-5 S01-S05 1080p BluRay x265 HEVC")),
            H("b", "Prison Break 2005 Season 1 Complete 720p AMZN WEB-DL x264 [i_c]", 73, scope: Search.ScopeOf("Prison Break 2005 Season 1 Complete 720p AMZN WEB-DL x264 [i_c]")),
            H("c", "Prison Break 2005 Season 2 Complete 720p AMZN WEB-DL x264 [i_c]", 70, scope: Search.ScopeOf("Prison Break 2005 Season 2 Complete 720p AMZN WEB-DL x264 [i_c]")),
            H("d", "Prison.Break.S01E01.ENG.1080p.HD.WEB", 18, scope: Search.ScopeOf("Prison.Break.S01E01.ENG.1080p.HD.WEB")),
        }, "Prison Break", 1);
        Eq(pb[0].Id, "b", "prison break season 1 pack first");

        // pick.test.ts
        Eq(Pick.PickFile(new[] { F(0, "Movie.1080p.mkv", 8_000_000_000), F(1, "sample.mkv", 40_000_000), F(2, "Movie.nfo", 900, false) }), 0, "pickFile feature");
        var pack = new[] { F(0, "Show.S01E01.1080p.mkv", 2_000_000_000), F(1, "Show.S01E02.1080p.mkv", 1_000_000_000), F(2, "Show.S01E03.1080p.mkv", 3_000_000_000) };
        Eq(Pick.PickFile(pack, "S01E02"), 1, "pickFile tag");
        Eq(Pick.PickFile(new[] { F(0, "Show.1x02.mkv", 5), F(1, "Show.S1E2.mkv", 9) }, "S01E02"), 1, "pickFile no zeros");
        // The addon's file wins over our count through the show, which can be an episode off; a name with the very S/E wins over it.
        var opBatch = new[] { F(0, "[Group] One Piece - 722 (1080p).mkv", 5), F(1, "[Group] One Piece - 723 (1080p).mkv", 5) };
        Eq(Pick.PickEpisodeFile(opBatch, "S21E30#722", 1), (int?)1, "pickEpisodeFile addon's file");
        Eq(Pick.PickEpisodeFile(opBatch, "S21E30#722", null), (int?)0, "pickEpisodeFile no index");
        Eq(Pick.PickEpisodeFile(pack, "S01E02", 0), (int?)1, "pickEpisodeFile exact S/E");
        Eq(Pick.PickFile(pack, "S09E09"), null, "pickFile refuses wrong episode");
        Eq(Pick.PickFile(new[] { F(0, "episode.mkv", 500) }, "S09E09"), 0, "pickFile single video");
        Eq(Pick.PickFile(new[] { F(0, "readme.txt", 10, false) }), null, "pickFile nothing");
        var season = new[] { F(0, "Show.S01E10.mkv", 100), F(1, "Show.S01E02.mkv", 100), F(2, "Show.S01E01.mkv", 100), F(3, "Show.S02E01.mkv", 100), F(4, "sample.mkv", 5) };
        Eq(Pick.NextEpisode(season, 2)?.Name, "Show.S01E02.mkv", "nextEpisode order");
        Eq(Pick.NextEpisode(season, 0)?.Name, "Show.S02E01.mkv", "nextEpisode boundary");
        Eq(Pick.NextEpisode(season, 3), null, "nextEpisode end");
        Eq(string.Join(",", Pick.SeasonFiles(pack, 1)), "0,1,2", "seasonFiles pack");
        Eq(string.Join(",", Pick.SeasonFiles(season, 1)), "2,1,0", "seasonFiles order");
        Eq(string.Join(",", Pick.SeasonFiles(season, 2)), "3", "seasonFiles season 2");
        // Recommend: daily shelves.
        var genresCycle = new[] { "Action", "Adventure", "Sci-Fi", "Drama", "Comedy" };
        var pool = Enumerable.Range(0, 150).Select(i => new Title
        {
            Imdb = $"tt{1000000 + i}", Name = $"Film {i}", Rating = (5 + i % 5).ToString(), Year = (1995 + i % 30).ToString(),
            Genres = new() { genresCycle[i % 5], genresCycle[(i + 1) % 5], genresCycle[(i + 3) % 5] },
        }).ToList();
        var noTaste = new Dictionary<string, double>();
        var noneWatched = new HashSet<string?>();
        var day1 = new DateTime(2026, 9, 16, 9, 0, 0);
        var morning = Recommend.ForToday(pool, "Action", noTaste, noneWatched, true, day1).Select(t => t.Imdb).ToList();
        var evening = Recommend.ForToday(pool, "Action", noTaste, noneWatched, true, day1.AddHours(12)).Select(t => t.Imdb).ToList();
        var tomorrow = Recommend.ForToday(pool, "Action", noTaste, noneWatched, true, day1.AddDays(1)).Select(t => t.Imdb).ToList();
        Ok(morning.SequenceEqual(evening), "recommend stable within a day");
        Ok(!morning.SequenceEqual(tomorrow) && morning.Intersect(tomorrow).Count() < morning.Count, "recommend changes next day");
        Ok(morning.Count > 0 && morning.Count <= Recommend.ShelfSize, "recommend shelf size");
        Ok(Recommend.ForToday(pool, null, noTaste, new HashSet<string?> { pool[0].Imdb }, false, day1).All(t => t.Imdb != pool[0].Imdb), "recommend skips watched");
        Eq(string.Join(",", Recommend.ForToday(pool, Meta.TrendingShelf, noTaste, new HashSet<string?> { pool[1].Imdb }, false, day1).Take(2).Select(t => t.Imdb)), $"{pool[0].Imdb},{pool[2].Imdb}", "recommend keeps trending in its order");
        var perShelf = genresCycle.Select(g => Recommend.ForToday(pool, g, noTaste, noneWatched, true, day1).Select(t => t.Imdb)).ToList();
        Ok(perShelf.SelectMany(x => x).GroupBy(x => x).All(g => g.Count() == 1), "recommend one genre shelf per title a day");

        Ok(Pick.IsUnsafe("Movie.2020.1080p/Codec Installer.exe"), "isUnsafe exe");
        Ok(Pick.IsUnsafe("Movie.mp4.exe"), "isUnsafe double extension");
        Ok(Pick.IsUnsafe("Movie.mp4.lnk"), "isUnsafe shortcut");
        Eq(string.Join("|", Pick.Runnable(new[] { F(0, "a.mkv", 1), F(1, "More films.url", 1), F(2, "codec.exe", 1) })), "codec.exe", "a web link is no program");
        Ok(Pick.IsUnsafe("setup.exe. "), "isUnsafe trailing dot");
        Ok(Pick.IsUnsafe("Show/../../AppData/Roaming/Microsoft/Windows/Start Menu/Programs/Startup/x.mkv"), "isUnsafe path climbs out");
        Ok(Pick.IsUnsafe("C:/Windows/x.mkv"), "isUnsafe drive path");
        Ok(!Pick.IsUnsafe("The.Matrix.1999/The.Matrix.1999.1080p.mkv"), "isUnsafe video ok");
        Ok(!Pick.IsUnsafe("Show S01/Subs/English.srt"), "isUnsafe subtitle ok");
        Ok(!Pick.IsUnsafe("Movie...2019/Movie.mkv"), "isUnsafe dotted folder ok");
        Ok(Pick.IsUnsafe("Movie.2020/Movie.2020.1080p.rar"), "isUnsafe archive");
        Ok(Pick.IsUnsafe("Movie.2020/Bonus.iso"), "isUnsafe disk image");
        Ok(Pick.IsUnsafe("Movie.2020/Watch Online.html"), "isUnsafe web page");
        Ok(Pick.IsUnsafe("README"), "isUnsafe no extension");
        Ok(!Pick.IsUnsafe("Movie.2020/Cover.jpg") && !Pick.IsUnsafe("Movie.2020/Movie.nfo") && !Pick.IsUnsafe("Album/01.flac"), "isUnsafe art, notes, audio ok");
        var batch = new[] { F(0, "Show/[Group] Show - 28 [1080p].mkv", 100), F(1, "Show/[Group] Show - 29 [1080p].mkv", 100), F(2, "Show/[Group] Show - 30 [1080p].mkv", 100) };
        Eq(Pick.PickFile(batch, "S02E05#29"), 1, "pickFile anime running number");
        Eq(Pick.PickFile(batch, "S02E09#33"), null, "pickFile anime missing episode");
        var cour = new[] { F(0, "[Group] Show - 04.mkv", 100), F(1, "[Group] Show - 05.mkv", 100), F(2, "[Group] Show - 06.mkv", 100) };
        Eq(Pick.PickFile(cour, "S02E05#29"), 1, "pickFile unlabelled season pack numbered from 1");
        Eq(Pick.NextEpisode(batch, 1)?.Index, 2, "nextEpisode anime");
        Eq(Pick.NextEpisode(cour, 2), null, "nextEpisode anime end");

        // title.test.ts
        Eq(TitleText.TitleOf("magnet:?xt=urn:btih:ABC123&dn=Big+Buck+Bunny%202008"), "Big Buck Bunny 2008", "titleOf dn");
        Eq(TitleText.TitleOf("magnet:?xt=urn:btih:abcdef0123456789aabb"), "abcdef0123456789", "titleOf hash");
        Eq(TitleText.TitleOf("https://x.org/dl/thing.torrent?key=1"), "thing.torrent", "titleOf url");
        Eq(TitleText.TitleOf("magnet:?xt=urn:btih:ABC&dn=100%"), "100%", "titleOf bad escape");
        Ok(TitleText.HueOf("Spider-Man") != TitleText.HueOf("Spider-Man 2"), "hueOf spreads");
        Eq(TitleText.SearchableName("The.Matrix.1999.1080p.BluRay.x264-GRP"), "The Matrix", "searchableName film");
        Eq(TitleText.SearchableName("Ted Lasso S01E02 1080p WEB-DL"), "Ted Lasso", "searchableName episode");
        Eq(TitleText.SearchableName("Some Show Season 2 Complete"), "Some Show", "searchableName season");
        Eq(TitleText.SearchableName("Dune Part Two (2024) 2160p.mkv"), "Dune Part Two", "searchableName parens");
        Eq(TitleText.SearchableName("[Some Group] Attack On Titan - 01.mkv"), "Attack On Titan - 01", "searchableName tags");
        Eq(TitleText.YearOf("The.Matrix.1999.1080p"), "1999", "yearOf");
        Ok(TitleText.IsSeries("Show Season 2 Complete") && !TitleText.IsSeries("The.Matrix.1999.1080p"), "isSeries");

        // format
        Eq(Format.Clock(75), "1:15", "clock minutes");
        Eq(Format.Clock(3675), "1:01:15", "clock hours");
        Ok(Format.Natural("E2", "E10") < 0, "natural sort numbers");
    }

    static void Screens()
    {
        var window = new MainWindow(null) { Width = 1280, Height = 820 };
        window.Show();
        // Styles and templates only apply in a visual tree, so screens are laid out inside a real window.
        var host = new Window { Width = 1280, Height = 820 };
        host.Show();
        void Layout(Control e, string name)
        {
            try
            {
                if (e is not Window && e.Parent is null) host.Content = e;
                (e as Window ?? host).UpdateLayout();
            }
            catch (Exception ex)
            {
                Failures.Add($"{name} layout: {ex.GetBaseException().Message}");
            }
        }

        // Item templates only build when there is an item, so hand them one each.
        var sample = new Title { Imdb = "tt0133093", Kind = "tv", Name = "The Matrix", Year = "1999", Rating = "8.7", Poster = "https://example.invalid/p.jpg" };
        var item = new HistoryItem { Uri = "magnet:?xt=urn:btih:c39fe3eefbdb62da9c27eb6398ff4a7d2e26e7ab", Title = "The.Matrix.1999", LastFileIndex = 0 };
        foreach (var (key, content) in new (string, object)[] { ("PosterCard", sample), ("RailCard", sample), ("ResumeCard", new ResumeTile(sample, item, 0, 40, "S1 E2  ·  12:00")) })
        {
            try
            {
                if (Ui.Templates.TryGetValue(key, out var template)) Layout(template(content), key);
            }
            catch (Exception ex)
            {
                Failures.Add($"{key}: {ex.GetBaseException().Message}");
            }
        }
        var job = new Engine.DownloadJob { Uri = item.Uri, Title = "Some.Show.S01", FileIndices = new() { 0, 1 } };
        var active = new Engine.ActiveDownload(job) { HasQueue = true };
        active.Queue.Add(new Engine.QueueFile { Index = 0, Name = "Some.Show.S01E01.mkv", Size = 1_000_000, State = "Done" });
        active.Queue.Add(new Engine.QueueFile { Index = 1, Name = "Some.Show.S01E02.mkv", Size = 1_000_000, State = "Downloading", Percent = 42 });
        active.Queue.Add(new Engine.QueueFile { Index = 2, Name = "Some.Show.S01E03.mkv", Size = 1_000_000, State = "Off" });
        Engine.Downloads.Instance.Live.Add(active);

        foreach (var tab in new[] { "home", "search", "addons", "history", "downloads", "settings" })
        {
            try
            {
                window.ShowTab(tab);
                Layout(window, $"tab {tab}");
            }
            catch (Exception ex)
            {
                Failures.Add($"tab {tab}: {ex.GetBaseException().Message}");
            }
        }

        var film = new Title
        {
            Imdb = "tt0133093", Kind = "movie", Name = "The Matrix", Year = "1999", Rating = "8.7",
            Genres = new() { "Action", "Sci-Fi" }, Plot = "A hacker learns the truth.", Cast = new() { "Keanu Reeves", "Carrie-Anne Moss" },
            Directors = new() { "Lana Wachowski" }, Awards = "Won 4 Oscars",
        };
        var show = film with
        {
            Imdb = "tt0000001", Kind = "tv", Name = "Some Show",
            Episodes = Enumerable.Range(1, 14).Select(i => new Episode { Id = $"tt0000001:1:{i}", Season = 1, Number = i, Name = $"Episode {i}" })
                .Append(new Episode { Id = "tt0000001:2:1", Season = 2, Number = 1, Name = "Return" }).ToList(),
        };
        foreach (var (name, make) in new (string, Func<Control>)[]
        {
            ("detail film", () => new DetailView(film)),
            ("detail series", () => new DetailView(show)),
            ("detail long anime", () => new DetailView(show with
            {
                Genres = new() { "Animation" },
                Episodes = Enumerable.Range(1, 230).Select(i => new Episode { Id = $"tt0000001:{1 + i / 100}:{i}", Season = 1 + i / 100, Number = i, Name = $"Episode {i}" }).ToList(),
            })),
            // What TMDB adds: studios, a review and that review open, a trailer.
            ("detail extras", () =>
            {
                var review = new Review("Someone", "8", "Good.", "2020-01-02");
                var view = new DetailView(show);
                const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                typeof(DetailView).GetField("tmdb", own)!.SetValue(view, new TmdbTitle("PG", new(), new(), new(), new() { new Studio(1, "Some Network", "https://example.invalid/l.png", true) }, new() { review }, "abcdefgh"));
                typeof(DetailView).GetField("reading", own)!.SetValue(view, review);
                typeof(DetailView).GetMethod("Render", own, Type.EmptyTypes)!.Invoke(view, null);
                return view;
            }),
            ("profiles", () => new ProfilesView(_ => { }, () => { }, _ => { })),
            ("what's new", () => WhatsNew.Now.Count > 0 ? new WhatsNewView(() => { }) : throw new Exception($"no notes for {Updates.Version}")),
            ("catalog", () => new CatalogView(new Shelf("Trending films", "movie"))),
            ("network", () => new StudioView(Tmdb.Studios.First(s => s.Network))),
            ("studio", () => new StudioView(Tmdb.Studios.First(s => !s.Network))),
            ("files", () => new FilesView(new TorrentMeta("Some.Show.S01.1080p", new() { F(0, "Some.Show.S01E01.mkv", 1_000_000), F(1, "Some.Show.S01E02.mkv", 1_000_000), F(2, "info.nfo", 10, false) }), "stream", _ => { }, _ => { }, () => { }, () => { })),
            ("mode picker", () => new ModePickerView(new TorrentMeta("x", new() { F(0, "a.mkv", 1) }), () => { }, () => { }, () => { })),
            // Finds libVLC itself, as in the app: on a Mac it is not where LibVLCSharp looks.
            ("player", () => new PlayerView(new PlaybackRequest { Title = "missing.mkv", LocalPath = Path.Combine(Path.GetTempPath(), "watchly-smoke-missing.mkv") })),
        })
        {
            try
            {
                var view = make();
                Layout(view, name);
                (view as IDisposable)?.Dispose();
            }
            catch (Exception ex)
            {
                Failures.Add($"{name}: {ex.GetBaseException().Message}");
            }
        }

        // What the player draws over a film, none of it reached by one that is missing.
        using (var player = new PlayerView(new PlaybackRequest { Title = "missing.mkv", LocalPath = Path.Combine(Path.GetTempPath(), "watchly-smoke-missing.mkv") }))
        {
            // Its cards go by its size.
            Layout(player, "player");
            foreach (var (name, make) in player.Panels())
            {
                try { Layout(make(), $"player {name}"); }
                catch (Exception ex) { Failures.Add($"player {name}: {ex.GetBaseException().Message}"); }
            }
        }

        // libVLC turns down all of its options over one it doesn't know.
        try { using var vlc = new LibVLCSharp.Shared.LibVLC(PlayerExtras.VlcArgs(new AppSettings { SubEdge = "shadow", SubRaise = 20, SubFont = "serif", NightMode = true, EqualizerOn = true }, 1080).ToArray()); }
        catch (Exception ex) { Failures.Add($"libVLC with every option on: {ex.GetBaseException().Message}"); }

        // A subtitle file with its sounds taken out keeps its own alphabet: Unicode with a mark at its head, and Latin 1.
        foreach (var (code, mark) in new[] { (System.Text.Encoding.Unicode, "\uFEFF"), (System.Text.Encoding.Latin1, "") })
            Eq(code.GetString(PlayerView.Quieted(code.GetBytes(mark + "1\n00:00:01,000 --> 00:00:02,000\n[door]\n\n2\n00:00:03,000 --> 00:00:04,000\nCafé.\n")) ?? Array.Empty<byte>()),
                mark + "2\n00:00:03,000 --> 00:00:04,000\nCafé.\n", $"sounds hidden in {code.WebName}");

        // The page left open while the last five episodes of season 1 were watched: Play is season 2's first, once back.
        var left = new DetailView(show);
        Layout(left, "detail left open");
        bool Says(string text) => left.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text?.Contains(text) == true);
        void Wait(Func<bool> until)
        {
            for (var i = 0; i < 60 && !until(); i++)
            {
                Thread.Sleep(50);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
            }
        }
        // No addons here: the page says how to add one, and Play and the sources, which would name the episode, don't.
        string At() => typeof(DetailView).GetField("picked", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(left) is Episode e ? $"S{e.Season}:E{e.Number}" : "";
        Ok(Says("No sources added yet") && Says("Add an addon") && Says("No sources") && !Says("Asking your addons"), "title page: how to add sources, as it opens");
        Eq(At(), "S1:E1", "title page: opens on the first episode");
        var five = Enumerable.Range(0, 5).ToList();
        History.Put(new HistoryItem
        {
            Uri = "smoke-pack", Title = "Some.Show.S01", Imdb = show.Imdb, Kind = "tv", LastFileIndex = 4,
            Files = five.Select(i => F(i, $"Some.Show.S01E{10 + i}.mkv", 1_000_000)).ToList(),
            Positions = five.ToDictionary(i => i, _ => 990.0), Durations = five.ToDictionary(i => i, _ => 1000.0), Played = five.ToDictionary(i => i, i => Store.Now + i),
        });
        Wait(() => At() == "S2:E1");
        Eq(At(), "S2:E1", "title page: goes on to where the player got to");
        left.Dispose();
        History.DropTitle(show.Imdb);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        // A new version: this system's own file out of the release's, and the card and the Settings row that offer it.
        var file = OperatingSystem.IsMacOS() ? System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64 ? "Beta-Watchly-intel-mac-v9.0.0-x64.zip" : "Beta-Watchly-mac-v9.0.0-arm64.zip" : "Beta-Watchly-linux-v9.0.0-x86_64.AppImage";
        string Asset(string n) => $$"""{"name":"{{n}}","size":1000000,"digest":"sha256:ab","browser_download_url":"https://github.com/sammyZi/Watchly/releases/download/v9.0.0/{{n}}"}""";
        var release = Updates.Parse($$"""{"tag_name":"v9.0.0","assets":[{{Asset("Watchly-windows-v9.0.0-x64-setup.exe")}},{{Asset(file)}}]}""");
        Ok(release?.Url.EndsWith(file) == true && release.Version == "9.0.0", "update: this system's file");
        Eq(Updates.Parse($$"""{"tag_name":"v9.0.0","assets":[{{Asset("Watchly-windows-v9.0.0-x64-setup.exe")}}]}"""), null, "update: a release without this system's file");
        var foundUpdate = typeof(Updates).GetProperty(nameof(Updates.Found))!;
        foundUpdate.SetValue(null, release);
        ((Action?)typeof(Updates).GetField("Changed", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null))?.Invoke();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Layout(window, "update card");
        int Offers() => window.GetVisualDescendants().OfType<TextBlock>().Count(t => t.IsEffectivelyVisible && t.Text == "Update available");
        Eq(Offers(), 2, "update: the card, and Settings, the tab left open");
        Updates.Skip("9.0.0");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Layout(window, "update skipped");
        Eq(Offers(), 1, "update: put off, only Settings offers it");
        foundUpdate.SetValue(null, null);

        // Nothing on a padded page runs past its right edge: a ScrollViewer's Padding isn't taken off the width its page is given.
        typeof(MainWindow).GetProperty(nameof(MainWindow.Who))!.SetValue(window, new Profile { Name = "Test" });
        Layout(new PressMeView(), "press me: its page");
        Layout(PressMeView.Words(new Title { Imdb = "tt1", Name = "Found", Year = "2019", Rating = "7.4", Plot = "About it.", Genres = new() { "Drama" } }), "press me: what was found");
        foreach (var (name, view) in new (string, Control)[] { ("library", new LibraryView()), ("watch orders", new WatchOrdersView()) })
        {
            view.Width = 932;
            Layout(view, name);
            var scroller = view.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is not null && s.TemplatedParent is null);
            var edge = ((Control)scroller.Content!).GetVisualDescendants().Where(v => v.IsEffectivelyVisible && v is Border or TextBlock)
                .Select(v => v.TranslatePoint(new Point(v.Bounds.Width, 0), scroller)?.X ?? 0).DefaultIfEmpty(double.MaxValue).Max();
            Ok(edge <= scroller.Bounds.Width - 12 + 0.5, $"{name}: runs to {edge:0} in {scroller.Bounds.Width:0}");
        }
        typeof(MainWindow).GetProperty(nameof(MainWindow.Who))!.SetValue(window, null);

        // A row's arrows, faded in and out under the mouse: the button's own transition and Motion's animation collided.
        var arrow = Ui.Round("chevron-left", () => { });
        arrow.Opacity = 0;
        Layout(arrow, "arrow");
        // And one with no transition of its own, as the toast: an older fade ended over the newer.
        var note = new Border { Opacity = 0, Child = new TextBlock { Text = "note" } };
        Layout(note, "note");
        void Caught(object? _, Avalonia.Threading.DispatcherUnhandledExceptionEventArgs e) => Failures.Add($"fading a button: {e.Exception.Message}");
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += Caught;
        for (var i = 0; i <= 40; i++)
        {
            Motion.Fade(arrow, i % 2 == 0 ? 0.92 : 0, 140);
            Motion.Fade(note, i % 2 == 0 ? 0.92 : 0, i % 2 == 0 ? 60 : 300);
            var frame = new Avalonia.Threading.DispatcherFrame();
            // Back again before, as and after the last fade ends; long enough to settle at the end.
            Avalonia.Threading.DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(i == 40 ? 500 : 20 + i * 37 % 280));
            Avalonia.Threading.Dispatcher.UIThread.PushFrame(frame);
        }
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException -= Caught;
        Eq(arrow.Opacity, 0.92, "a button faded in stays in");
        Eq(note.Opacity, 0.92, "anything else faded in stays in");
    }
}
