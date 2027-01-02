using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace Watchly.Core;

/// <summary>PlayerExtrasTest.kt, EqualizerTest.kt, PinTest.kt and TmdbTitleTest.kt, for both desktop apps' <c>--smoke</c>.</summary>
static class ExtrasCheck
{
    public static List<string> Failures()
    {
        var failed = new List<string>();
        void Eq<T>(T actual, T expected, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(actual, expected)) failed.Add($"{what}: expected «{expected}», got «{actual}»");
        }
        static JsonNode J(string s) => JsonNode.Parse(s)!;

        // ── Skips ──
        var toEnd = IntroDb.ParseTheIntroDb("""{"credits":[{"start_ms":2400000,"end_ms":null}]}""", Span.Credits)!;
        Eq(toEnd, new Intro(2400, double.PositiveInfinity, Span.Credits), "credits: to the end of the file");
        Eq(IntroDb.ParseTheIntroDb("""{"credits":[{"start_ms":null,"end_ms":5000}]}""", Span.Credits), null, "credits: can't begin the film");
        Eq(IntroDb.ParseTheIntroDb("""{"intro":[{"start_ms":5000,"end_ms":null}]}"""), null, "intro: with no end is none");
        Eq(IntroDb.ParseTheIntroDb("""{"recap":[{"start_ms":null,"end_ms":65000}]}""", Span.Recap), new Intro(0, 65, Span.Recap), "recap: from the very beginning");
        var before = IntroDb.Parse("""{"outro":{"start_sec":2400,"end_sec":2500}}""", Span.Credits)!;
        Eq((Intro.At(new[] { toEnd }, 2410, 2600, true), Intro.At(new[] { toEnd }, 2410, 2600, false)), (toEnd, null), "credits: skipped only where something follows");
        Eq(Intro.At(new[] { before }, 2410, 2600, false), before, "credits: a scene after them");
        Eq((Intro.At(new[] { before }, 2399, 2600, true), Intro.At(new[] { before }, 2410, 6000, true)), (null, null), "credits: not over the last line, nor in the first half");
        var intro = new Intro(60, 90);
        Eq(Intro.At(new[] { intro, before }, 58.5, 2600, false), intro, "intro: with a lead");

        // ── Home ──
        var switched = new HashSet<string> { "networks", "resume" };
        Eq(string.Join(",", new[] { "networks", "studios", "resume", "list" }.Where(k => HomeLayout.Hides(switched, k))), "studios,resume", "home: networks and studios start off, and one switch turns a row over");

        // ── Sound ──
        foreach (var s in Equalizer.Sounds) Eq(s.Gains.Length == Equalizer.Bands.Length && s.Gains.All(g => Math.Abs(g) <= Equalizer.Most), true, $"equalizer: {s.Label}");
        Eq((Equalizer.Preamp(Equalizer.Sounds[1].Gains), Equalizer.Preamp(new int[10])), (6f, 12f), "equalizer: only a rise needs room");
        Eq(new AppSettings { EqPreset = "BASS" }.EqGains, null, "equalizer: off is left alone");
        Eq(string.Join(",", new AppSettings { EqPreset = Equalizer.Own, EqualizerOn = true, EqOwn = new() { 1, -2, 0, 0, 0, 0, 0, 0, 0, 99 } }.EqGains!), "1,-2,0,0,0,0,0,0,0,12", "equalizer: your own, within reach");
        Eq(string.Join(",", new AppSettings { EqPreset = Equalizer.Own, EqualizerOn = true, EqOwn = new() { 1 } }.EqGains!), "0,0,0,0,0,0,0,0,0,0", "equalizer: not ten, flat");
        Eq(PlayerExtras.VlcArgs(new AppSettings { SubRaise = 6 }, 1080).Contains("--sub-margin=66"), true, "subtitles: raised");

        // ── Words ──
        Eq(SoundWords.Without("[door creaks]\nJOHN: Come in."), "Come in.", "sounds: left out");
        Eq(SoundWords.Without("- MAN 2: Who is it?\n- (sighs) Me."), "- Who is it?\n- Me.", "sounds: two speakers");
        Eq((SoundWords.Without("[tense music\ncontinues]"), SoundWords.Without("♪ ♪"), SoundWords.Without("<i>[music]</i>")), (null, null, null), "sounds: nothing else in it");
        Eq(SoundWords.Without("It's 10:30.\nNote: run."), "It's 10:30.\nNote: run.", "sounds: words of the film stay");
        Eq(SoundWords.WithoutInFile("1\r\n00:00:01,000 --> 00:00:02,000\r\n[thunder]\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\nJOHN: Run!\r\n"),
            "2\n00:00:03,000 --> 00:00:04,000\nRun!\n", "sounds: out of a file, the empty cue with them");
        Eq(SoundWords.WithoutInFile("[Script Info]\nDialogue: x"), "[Script Info]\nDialogue: x", "sounds: another kind of file as it was");

        var guide = ContentGuide.Parse("""
            {"parentsGuide":[
             {"category":"SEXUAL_CONTENT","severityBreakdowns":[{"severityLevel":"none","voteCount":90},{"severityLevel":"mild","voteCount":20}]},
             {"category":"PROFANITY","severityBreakdowns":[{"severityLevel":"mild","voteCount":30},{"severityLevel":"moderate","voteCount":9}]},
             {"category":"VIOLENCE","severityBreakdowns":[{"severityLevel":"moderate","voteCount":3},{"severityLevel":"severe","voteCount":80}]},
             {"category":"ALCOHOL_DRUGS","severityBreakdowns":[{"severityLevel":"severe","voteCount":2}]},
             {"category":"NEW_ONE","severityBreakdowns":[{"severityLevel":"severe","voteCount":200}]}]}
            """);
        Eq(string.Join(" ", guide.Select(w => $"{w.What}/{w.Word}")), "Violence/Severe Strong language/Mild", "content guide: by votes, the worst first");
        Eq(ContentGuide.Parse("{}").Count, 0, "content guide: none");

        // ── Another player ──
        Eq(string.Join(" ", OtherPlayers.Args(@"C:\VLC\vlc.exe", "http://x/f", 61.9)), "--start-time=61 http://x/f", "other player: vlc");
        Eq(string.Join(" ", OtherPlayers.Args("/usr/bin/mpv", "/f.mkv", 0)), "-- /f.mkv", "other player: mpv from the start");
        Eq(string.Join(" ", OtherPlayers.Args(@"C:\P\PotPlayerMini64.exe", "f", 3725)), "f /seek=01:02:05", "other player: PotPlayer");
        Eq(string.Join(" ", OtherPlayers.Args("/usr/bin/any", "f", 9)), "f", "other player: one not known");

        // ── PIN ──
        Eq(string.Join(" ", Enumerable.Range(1, 11).Select(i => Profiles.PinWait(i) / 1000)), "0 0 0 0 30 60 120 240 480 900 900", "pin: each wait longer");
        Eq((Profiles.PinWaitLeft(5, 100_000, 80_000), Profiles.PinWaitLeft(5, 100_000, 100_001), Profiles.PinWaitLeft(5, 86_400_000, 0)), (20_000L, 0L, 30_000L), "pin: the wait runs out and never grows");

        // ── TMDB ──
        var title = Tmdb.ParseTitle(J("""
            {"production_companies":[{"id":3,"name":"Pixar","logo_path":"/p.png"},{"id":3,"name":"Pixar","logo_path":"/p.png"}],
             "reviews":{"results":[{"author":"Ann","author_details":{"rating":8.0},"content":"**Good** <em>film</em>, [see](https://x.example.org/a).","created_at":"2024-05-06T07:08:09Z"},{"author":"Bo","content":" "}]},
             "videos":{"results":[{"site":"YouTube","type":"Teaser","key":"tease"},{"site":"YouTube","type":"Trailer","key":"fan"},{"site":"YouTube","type":"Trailer","official":true,"key":"real"}]}}
            """), "movie");
        Eq(title.Studios.Count == 1 ? title.Studios[0] : null, new Studio(3, "Pixar", "https://image.tmdb.org/t/p/w500/p.png", false), "tmdb: studios, once each");
        Eq(title.Reviews.Count == 1 ? title.Reviews[0] : null, new Review("Ann", "8", "Good film, see.", "2024-05-06"), "tmdb: a review without its marks");
        Eq(title.Trailer, "real", "tmdb: the official trailer");
        Eq(Tmdb.ParseTitle(J("""{"networks":[{"id":49,"name":"HBO"}],"production_companies":[{"id":1,"name":"X"}]}"""), "tv").Studios.Single(), new Studio(49, "HBO", null, true), "tmdb: a series by its network");
        Eq(Tmdb.StudioQuery(new(49, "HBO", null, true), "tv", 2, Meta.AnimeGenre, 0, 7),
            "/discover/tv?with_networks=49&sort_by=popularity.desc&include_adult=false&page=2&with_genres=16&with_original_language=ja&first_air_date.lte=1989-12-31&vote_average.gte=7&vote_count.gte=50", "studio: narrowed");
        var words = Tmdb.ParseEpisodeWords(J("""{"episodes":[{"episode_number":5,"name":"Folge 5","overview":"Es geht weiter."},{"episode_number":4,"name":"Der lange Abschied"}]}"""));
        Eq((words[5], words[4]), (new EpisodeWords(null, "Es geht weiter."), new EpisodeWords("Der lange Abschied", null)), "episodes: untranslated names left out");
        var bare = new JsonObject { ["imdb_id"] = "tt0386950" };
        var known = new JsonObject { ["imdb_id"] = "tt0386950", ["name"] = "Air Crash Investigation" };
        foreach (var m in new[] { bare, known })
            Tmdb.FillSeries(m, "tt0386950", J("""{"name":"Mayday","poster_path":"/p.jpg","first_air_date":"2003-09-03","genres":[{"id":99,"name":"Documentary"}]}"""),
                new[] { J("""{"episodes":[{"season_number":1,"episode_number":2,"name":"Flying on Empty","still_path":"/s.jpg","air_date":"2003-09-10","runtime":45}]}""") });
        var series = Meta.ToTitles(new JsonArray(bare), "tv", true).Single();
        Eq((series.Name, series.Year, series.Runtime, series.Genres.Single(), series.Rating), ("Mayday", "2003", "45 min", "Documentary", null), "series from TMDB: what it is");
        Eq(series.Episodes.Single(), new Episode { Id = "tt0386950:1:2", Season = 1, Number = 2, Name = "Flying on Empty", Thumbnail = "https://image.tmdb.org/t/p/w300/s.jpg", Released = "2003-09-10T00:00:00.000Z" }, "series from TMDB: its episodes");
        Eq(Meta.ToTitles(new JsonArray(known), "tv", true).Single().Name, "Air Crash Investigation", "series from TMDB: what Cinemeta said stays");
        string Numbered(string ids) => string.Join(" ", Meta.ToEpisodes(new JsonArray(ids.Split(' ').Select(id => (JsonNode)new JsonObject
            { ["id"] = id, ["season"] = int.Parse(id.Split(':')[1]), ["episode"] = int.Parse(id.Split(':')[2]) }).ToArray())).Select(e => $"{e.Season}x{e.Number}={e.Id}"));
        Eq(Numbered("tt1:2006:1 tt1:2004:2 tt1:2004:1 tt1:0:1"), "0x1=tt1:0:1 1x1=tt1:1:1 1x2=tt1:1:2 2x1=tt1:2:1", "seasons: numbered by year, counted from 1");
        Eq(Numbered("tt1:3:1 tt1:1:1"), "1x1=tt1:1:1 3x1=tt1:3:1", "seasons: others as they are");
        Eq(Numbered("chan:2004:1"), "2004x1=chan:2004:1", "seasons: an addon's own ids as they are");

        // ── Jumps in a .ts ──
        // 2000 packets a millisecond apart, each tenth with the clock, which goes round to 0 on the way.
        foreach (var size in new[] { 188, 192 })
        {
            var b = new byte[2000 * size];
            for (var i = 0; i < 2000; i++)
            {
                var (p, at90) = (i * size + size - 188, ((1L << 33) - 90_000 + i * 90L) % (1L << 33));
                (b[p], b[p + 1], b[p + 2], b[p + 3]) = (0x47, 0x10, 0x11, (byte)(i % 10 == 0 ? 0x30 : 0x10));
                if (i % 10 != 0) continue;
                (b[p + 4], b[p + 5], b[p + 6], b[p + 7], b[p + 8], b[p + 9], b[p + 10]) =
                    (7, 0x10, (byte)(at90 >> 25), (byte)(at90 >> 17), (byte)(at90 >> 9), (byte)(at90 >> 1), (byte)(at90 << 7));
            }
            Eq((TsJumps.Stamp(b), TsJumps.Stamp(b[77..], last: true, 0x1011)), ((0x1011, (1L << 33) - 90_000), (0x1011, 990 * 90L)), $"ts: the clock at both ends, {size} bytes a packet");
        }
        Eq((TsJumps.Needed("http://127.0.0.1:1/a/00061.m2ts"), TsJumps.Needed("http://127.0.0.1:1/a/film.mkv"), TsJumps.Needed(@"C:\a.ts")), (true, false, false), "ts: which files");
        var asked = new List<float>();
        var jumps = new TsJumps(asked.Add) { Length = 1_000_000 };
        // Resumed at 400 s: told once its clock runs, and put right when it lands far off.
        jumps.Opened(400_000);
        Eq((jumps.Time(0), asked.Count, jumps.Time(200), asked.Single()), (false, 0, false, 0.4f), "ts: no jump before its clock runs");
        jumps.Buffered(100);
        jumps.Position(0.4f);
        Eq((jumps.Time(500_000), asked.Last()), (false, 0.32f), "ts: a jump that missed is put right");
        jumps.Buffered(100);
        jumps.Position(0.32f);
        Eq((jumps.Time(430_000), asked.Count), (true, 2), "ts: but once");
        jumps.Seek(440_000);
        Eq(asked.Last() is > 0.32f and < 0.34f, true, "ts: a skip is measured from the spot playing");
        Eq(new TsJumps(asked.Add).Time(5), true, "ts: any other file is left alone");

        var black = new uint[] { 0xFF000000, 0xFF000000, 0xFFFFFFFF, 0 };
        Tmdb.LogoOnDark(black);
        Eq(string.Join(" ", black.Select(p => p.ToString("X8"))), "FFFFFFFF FFFFFFFF FF000000 00000000", "logo: a black one turned about");
        var red = new uint[] { 0xFFE50914, 0xFF000000 };
        Tmdb.LogoOnDark(red);
        Eq(string.Join(" ", red.Select(p => p.ToString("X8"))), "FFE50914 FFFFFFFF", "logo: its colour kept, the black white");
        var white = new uint[] { 0xFFFFFFFF, 0xFFFFFFFF, 0xFF000000, 0xFFE50914, 0 };
        Tmdb.LogoOnLight(white);
        Eq(string.Join(" ", white.Select(p => p.ToString("X8"))), "FF000000 FF000000 FFFFFFFF FFE50914 00000000", "logo: a white one dark on a light page");

        // ── Our server, for a service this network won't have (SpareTest.kt) ──
        var net = new FakeNet();
        var clock = 20_000 * Spare.DayMs;
        var (service, server, network) = (200, 200, "home");
        Exception? broken = null;
        net.Answer = ours =>
        {
            if (ours && broken is not null) throw broken;
            var code = ours ? server : service;
            if (code == 0) throw new HttpRequestException("no answer");
            var res = new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(ours ? "[\"ours\"]" : "service") };
            if (ours) res.Headers.Add("x-watchly-cache", "1");
            return res;
        };
        const string kept = "smoke-refusing", film = "https://api.themoviedb.org/3/movie/11?api_key=k";
        Store.Remove(kept);
        HttpClient Client() => new(new Spare(() => "https://ours.example", () => network, () => clock, kept) { InnerHandler = net });
        var client = Client();
        string Get(string url = film)
        {
            net.Asked.Clear();
            string got;
            // Off the window's thread, which this waits on.
            try { got = Task.Run(async () => { using var res = await client.GetAsync(url); return $"{(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}"; }).GetAwaiter().GetResult(); }
            catch (HttpRequestException) { got = "none"; }
            return $"{got}: {string.Join(" ", net.Asked)}";
        }
        const string direct = "200 service: api.themoviedb.org/3/movie/11?api_key=k";
        const string both = "200 [\"ours\"]: api.themoviedb.org/3/movie/11?api_key=k ours.example/cache/api.tmdb.org/3/movie/11?api_key=k", spareOnly = "200 [\"ours\"]: ours.example/cache/api.tmdb.org/3/movie/11?api_key=k";
        Eq(Get(), direct, "spare: a service that answers is asked alone");
        service = 404;
        Eq(Get().StartsWith("404 service"), true, "spare: missing is not refused");
        service = 0;
        Eq((Get(), Get()), (both, spareOnly), "spare: blocked, our server; and then it alone");
        network = "elsewhere";
        Eq(Get(), both, "spare: on that network only");
        network = "home";
        clock += Spare.WhileMs - 1;
        client = Client();
        Eq(Get(), spareOnly, "spare: ten minutes, over a restart");
        clock += 1;
        Eq(Get(), both, "spare: then the service again");
        clock += Spare.DayMs - 1;
        Eq(Get(), spareOnly, "spare: still silent, a day");
        clock += 1;
        service = 200;
        Eq((Get(), Get()), (direct, direct), "spare: back, and forgotten");
        service = 429;
        Eq(Get(), both, "spare: too many requests");
        clock += Spare.WhileMs;
        Eq(Get(), both, "spare: too many again");
        clock += Spare.WhileMs;
        Eq(Get(), both, "spare: a refusal is never a day");
        clock += Spare.WhileMs;
        broken = new InvalidOperationException("anything at all");
        Eq(Get().StartsWith("429 service"), true, "spare: ours broken, the service's own answer");
        broken = null;
        Eq(Get(), "429 service: api.themoviedb.org/3/movie/11?api_key=k", "spare: ours left alone a while");
        clock += Spare.AwayMs;
        service = server = 0;
        Eq(Get().StartsWith("none"), true, "spare: neither, the service's own failure");
        Eq(Get("https://other.example/x"), "none: other.example/x", "spare: another host is left alone");
        Store.Remove(kept);

        // ── Pages from what is kept on this PC ──
        (string? First, string? Then, int Asked) Page(Func<Task<string>> fetch, int daysOld)
        {
            var (asked, passes, first) = (0, 0, (string?)null);
            return Task.Run(async () =>
            {
                var text = await KeptAnswers.Get("tmdb:/smoke", () => { asked++; return fetch(); });
                File.SetLastWriteTimeUtc(KeptAnswers.PathOf("tmdb:/smoke"), DateTime.UtcNow.AddDays(-daysOld));
                // The second time round is the one that asks TMDB.
                var then = await Tmdb.Soon(async get => ++passes == 1 ? (await get("/smoke"))["is"]!.ToString() : "new", old => first = old);
                return (first, then, asked);
            }).GetAwaiter().GetResult();
        }
        Directory.CreateDirectory(Path.GetDirectoryName(KeptAnswers.PathOf(""))!);
        File.Delete(KeptAnswers.PathOf("tmdb:/smoke"));
        Eq(Page(() => Task.FromResult("""{"is":"kept"}"""), 0), (null, "kept", 1), "kept: the answer of the day is the page");
        Eq(Page(() => throw new HttpRequestException(), 2), ("kept", "new", 0), "kept: not asked for again within the day; older, up at once and then the new one");
        Eq(Page(() => throw new HttpRequestException(), 2), ("kept", "new", 1), "kept: an old answer when there is no new one");
        File.Delete(KeptAnswers.PathOf("tmdb:/smoke"));

        var today = DateTime.UtcNow;
        Eq(string.Join(" ", KeptAnswers.TooMuch(new[] { ("old", today.AddDays(-181), 1L), ("b", today.AddDays(-2), 60L), ("a", today.AddDays(-1), 60L), ("c", today.AddDays(-3), 60L) }, today, 150)), "c old", "kept: so much, and so long");

        // ── Whose PIN a kids profile's ways out ask for ──
        Profile open = new() { Id = "a" }, locked = new() { Id = "b", Pin = "1234" }, kid = new() { Id = "c", Kids = true, Pin = "1111" };
        Eq((Profiles.Guard(new[] { kid, open, locked })?.Id, Profiles.Guard(new[] { open, locked }), Profiles.Guard(new[] { open, kid })), ("b", null, null), "guard: a grown-up's PIN, and only with a kids profile");

        // ── What Play offers on a series ──
        var show = new Title { Imdb = "tt1", Kind = "tv", Episodes = Enumerable.Range(1, 5).Select(n => new Episode { Id = $"tt1:1:{n}", Season = 1, Number = n }).ToList() };
        var third = new HistoryItem { Uri = "x", Imdb = "tt1", Kind = "tv", LastFileIndex = 0, Files = new() { new() { Index = 0, Name = "Show.S01E03.mkv", Path = "Show.S01E03.mkv", IsVideo = true } }, Positions = new() { [0] = 300 }, Durations = new() { [0] = 1000 } };
        string? Offered(params (int, int)[] ticked) => History.ContinueEpisode(show, new[] { third }, new(), StremioLibrary.Empty with { Episodes = new() { ["tt1"] = ticked.ToHashSet() } })?.Id;
        Eq((Offered(), Offered((1, 3)), Offered((1, 3), (1, 4)), Offered((1, 1))), ("tt1:1:3", "tt1:1:4", "tt1:1:5", "tt1:1:3"), "play: where it was left, and past what was ticked there");
        Eq((Upcoming.IsOut(new Episode { Released = "2001-01-01" }), Upcoming.IsOut(new Episode { Released = "2999-01-01" }), Upcoming.IsOut(new Episode())), (true, false, true), "next: not an episode still to come out");

        // ── Source filters, and the next episode like the last ──
        Hit H(string name, int seeds = 50, double gb = 0, string? group = null, bool own = false) =>
            new() { Id = name, Name = name, Uri = "magnet:?xt=urn:btih:x", Seeders = seeds, Size = (long)(gb * 1024 * 1024 * 1024), Quality = Search.Quality(name), PerFileSize = true, Group = group, Own = own };
        HistoryItem Before(string name, string? group = null) => new() { Uri = "magnet:?xt=urn:btih:gone", Title = name, Group = group };
        foreach (var n in new[] { "Film.2024.1080p.HDCAM.x264", "Film 2024 CAMRip", "Film.2024.CAM", "Film.2024.720p.HDTS", "Film.2024.TELESYNC.1080p" }) Eq(SourceRules.GradeOf(H(n)), "CAM", n);
        foreach (var n in new[] { "Cam.2018.1080p.WEB", "Camera.Obscura.2017.1080p" }) Eq(SourceRules.GradeOf(H(n)), "1080p", n);
        List<string> no4K = new() { "4K" }, none = new();
        Eq((SourceRules.Allowed(H("F.2160p"), no4K, 0), SourceRules.Allowed(H("F.1080p", gb: 11), none, 10), SourceRules.Allowed(H("F.1080p", gb: 9), none, 10), SourceRules.Allowed(H("F.1080p"), none, 2),
            SourceRules.Allowed(H("F.2160p", gb: 60, own: true), no4K, 10)), (false, false, true, true, true), "filters: grade, size, unknown size, own file");
        var second = new List<Hit> { H("Show.S01E02.2160p", 900), H("Show.S01E02.1080p.Hindi"), H("Show.S01E02.1080p"), H("Show.S01E02.720p", group: "g"), H("Show.S01E02.1080p.French", 1) };
        string First(string name, string? group = null) => SourceRules.LikeLast(second, Before(name, group))[0].Name;
        Eq((First("Show.S01E01.1080p"), First("Show.S01E01.1080p.Hindi"), First("Show.S01E01.2160p", "g"), First("Show.S01E01.1080p.French") == second[4].Name),
            ("Show.S01E02.1080p", "Show.S01E02.1080p.Hindi", "Show.S01E02.720p", false), "next episode: like the last, and never one with no seeds");
        Addon Set(string at) => Addons.ToAddon(at, J("""{"id":"e","name":"E","resources":["stream"],"types":["movie"],"behaviorHints":{"configurable":true}}"""))!;
        var addonsNow = new List<Addon> { Set("https://e.example/one") };
        Eq((addonsNow[0].SetupPage, Addons.Replaces(addonsNow, Set("https://e.example/two"), "https://e.example/one"), Addons.Replaces(addonsNow, Set("https://e.example/two"), null)),
            ("https://e.example/one/configure", "https://e.example/one", null), "addon: set up again in its own place");

        // ── Changes an account hasn't heard of ──
        var heard = new List<string>();
        HttpRequestException? trouble = null;
        var box = new Outbox("smoke-queue", (row, _) =>
        {
            if (trouble is not null) throw trouble;
            heard.Add(row["n"]!.ToString());
            return Task.CompletedTask;
        });
        bool Sent() { try { box.Flush("smoke").GetAwaiter().GetResult(); return true; } catch (HttpRequestException) { return false; } }
        box.Clear("smoke");
        foreach (var n in new[] { 1, 2, 3 }) box.Add("smoke", new JsonObject { ["n"] = n });
        trouble = new HttpRequestException("no network");
        Eq((Sent(), Store.LoadOf("smoke", "smoke-queue", new List<string>()).Count), (false, 3), "queue: kept, on disk, while there is no network");
        trouble = null;
        Eq((Sent(), string.Join(",", heard)), (true, "1,2,3"), "queue: sent in order");
        box.Add("smoke", new JsonObject { ["n"] = 4 });
        trouble = new HttpRequestException("no", null, HttpStatusCode.BadRequest);
        Eq((Sent(), Store.LoadOf("smoke", "smoke-queue", new List<string>()).Count), (true, 0), "queue: a final no is dropped");
        Store.Remove("smoke-queue@smoke");

        // ── A file that can't be read ──
        var half = Path.Combine(Store.Root, "smoke-broken.json");
        Directory.CreateDirectory(Store.Root);
        File.WriteAllText(half, "{ half");
        Eq(Store.Load("smoke-broken", 7), 7, "store: unreadable, as if absent");
        Store.Save("smoke-broken", 8);
        Eq((Store.Load("smoke-broken", 7), File.Exists(half + ".bad") ? File.ReadAllText(half + ".bad") : null), (8, "{ half"), "store: a copy kept before it is written over");
        Store.Remove("smoke-broken");
        Eq(File.Exists(half + ".bad"), false, "store: removed with its copy");

        // ── The calendar, and what is new ──
        var october = Upcoming.Page("2026-10", DayOfWeek.Monday);
        Eq((october.Count, october[0], october[3], Upcoming.Page("2026-10", DayOfWeek.Sunday)[0], Upcoming.Page("2026-06", DayOfWeek.Monday)[0]), (42, "2026-09-28", "2026-10-01", "2026-09-27", "2026-06-01"), "calendar: a month's page starts on the week's first day, on or before the 1st");
        Eq((Upcoming.MonthAfter("2026-12", 1), Upcoming.MonthAfter("2026-01", 11)), ("2027-01", "2026-12"), "calendar: months run over the year's end");
        Title Airing(string id, int episodes) => new() { Imdb = id, Kind = "tv", Name = id, Episodes = Enumerable.Range(1, episodes).Select(n => new Episode { Id = $"{id}:1:{n}", Season = 1, Number = n, Released = n == episodes ? "2999-01-01" : "2001-01-01" }).ToList() };
        var (news, counts) = NewEpisodes.Compare(new[] { Airing("tt1", 6), Airing("tt2", 4), Airing("tt3", 3) }, new Dictionary<string, int> { ["tt1"] = 3, ["tt2"] = 3 });
        Eq((string.Join(",", news.Select(n => $"{n.Title.Imdb}+{n.Count}")), counts["tt1"], counts["tt3"]), ("tt1+2", 3, 2), "new episodes: those out since the last look, a show met for the first time is only counted");

        // ── Releases ──
        Hit Release(string id, long size, int seeders, string scope = "episode") => new() { Id = id, Name = id, Uri = "magnet:" + id, Size = size, Seeders = seeders, Scope = scope };
        var ranked = new[] { Release("a", 5, 9), Release("b", 9, 2), Release("c", 1, 30) };
        Eq(string.Join(" ", Hit.Orders.Select(o => string.Concat(Hit.Ordered(ranked, o).Select(h => h.Id)))), "abc bac cab cab", "sources: best, biggest, smallest, most seeders");
        Eq((Release("a", 45_000_000_000, 1).Needs(7200), Release("a", 90_000_000_000, 1).Needs(7200), Release("a", 30_000_000_000, 1).Needs(7200), Release("a", 90_000_000_000, 1, "season").Needs(7200), Release("a", 1, 1).Needs(0)),
            (("Needs 50 Mb/s", false), ("Needs 100 Mb/s", true), null, null, null), "sources: heavier than most connections, never a pack");

        TorrentFileInfo Video(int index, string name) => new() { Index = index, Name = name, Path = name, Size = 1000, IsVideo = true };
        var pack = new List<TorrentFileInfo> { Video(0, "Show S01E01.mkv"), Video(1, "Show S01E02.mkv"), Video(2, "Show S01E03.mkv") };
        Eq((Pick.NextEpisode(pack, 1, -1)?.Index, Pick.NextEpisode(pack, 0, -1)?.Index, Pick.NextEpisode(pack, 1)?.Index), (0, null, 2), "previous: the one before, none before the first");

        HistoryItem Played(string uri, string release, int file, long at) => new() { Uri = uri, Title = release, TorrentName = release, Imdb = "tt1", Kind = "tv", At = at, Files = pack, LastFileIndex = file, Positions = new() { [file] = 600 }, Durations = new() { [file] = 1680 } };
        var latest = Played("m:1", "One", 1, 30);
        var choices = History.ReleaseChoices(new[] { Played("m:2", "Two", 1, 20), latest, Played("m:3", "Three", 2, 10), Played("m:4", "One", 1, 5) }, latest);
        Eq(string.Join(",", choices.Select(c => c.Uri)), "m:1,m:2", "releases: the same episode's, newest first, one of each");
        Eq(History.Stamp(latest), "S1:E2  ·  18m left", "continue watching: the episode, and what is left");
        var linked = latest with { Uri = "https://d.example/check", Title = "1080p", Files = new() { Video(1, "1080p") } };
        EpisodeLinks.Link("tt1:1:2", linked.Uri);
        Eq((History.Stamp(linked), History.LeftOn(linked with { Kind = "movie" })), ("S1:E2  ·  18m left", null), "continue watching: a link that names no episode is the one it was played as");
        // The same torrent with a padding file counted before the second episode.
        var renumbered = new TorrentMeta("One", new() { Video(0, "Show S01E01.mkv"), Video(2, "Show S01E02.mkv"), Video(4, "Show S01E03.mkv") });
        var moved = History.WithFiles(latest, renumbered);
        Eq((History.IndexNow(latest, renumbered.Files, 1), moved.LastFileIndex, moved.PositionOf(2), moved.PositionOf(1)), (2, 2, 600, null), "history: another device's numbering is put right by the files' names");

        // ── What other sites say ──
        Eq(string.Join(",", SiteRatings.Parse("""{"ratings":[{"source":"imdb","value":8.1},{"source":"letterboxd","value":4.2},{"source":"tomatoes","value":93},{"source":"metacritic","value":null}]}""").Select(r => $"{r.Site} {r.Score}")), "Rotten Tomatoes 93%,Letterboxd 4.2", "scores: each site's own way, those with one");
        var airing = AniList.InfoOf(J("""{"siteUrl":"https://anilist.co/anime/1","averageScore":86,"status":"RELEASING","episodes":12,"studios":{"nodes":[{"name":"Studio"}]},"nextAiringEpisode":{"episode":5,"airingAt":1000000},"mediaListEntry":{"progress":4,"status":"CURRENT"}}"""), 1);
        Eq((airing.Facts(1_000_000_000 - 3 * 86_400_000L), airing.OnList), ("86%  ·  Studio  ·  Episode 5 in 3d", "On your list · 4 of 12 watched"), "anilist: the score, studio, next episode and the viewer's list");
        Eq((AniList.InfoOf(J("""{"averageScore":null,"studios":null,"nextAiringEpisode":null,"mediaListEntry":null,"status":"FINISHED","episodes":12}"""), 7) is var over ? (over.Url, over.Facts(0), over.OnList) : default), ("https://anilist.co/anime/7", "12 episodes", null), "anilist: with most of it missing");

        // ── Settings, here and on the phone ──
        Eq(System.Text.Json.JsonSerializer.Deserialize<AppSettings>("""{"playerScale":"Crop"}""", Store.Json)!.PlayerScale, "Zoom to fill", "picture mode: Crop, as it was saved before");
        var look = PlayerExtras.VlcArgs(new AppSettings { SubYellow = true, SubBox = true, SubEdge = "outline" }, 1080);
        Eq((look.Contains("--freetype-color=16776960"), look.Contains("--freetype-background-opacity=160"), look.Contains("--freetype-outline-opacity=0")), (true, true, true), "subtitles: yellow, on a box that takes the outline's place");
        var mine = new AppSettings { BufferMb = 8, SubYellow = true, SubBox = true, DefaultSubLang = "FR", NightMode = true, ExternalPlayer = "C:\\player.exe", EqOwn = new() { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 } };
        var sent = Backup.ToPhone(mine);
        Eq((sent["prepareMb"]?.ToString(), sent["subColor"]?.ToString(), sent["subBackground"]?.ToString(), sent["subLang"]?.ToString(), sent.ContainsKey("externalPlayer")), ("8", "yellow", "true", "FR", false), "backup: settings under the phone's names, and no program of this PC");
        var got = Backup.FromPhone(sent, new AppSettings { ExternalPlayer = "mine" });
        Eq((got.BufferMb, got.SubYellow, got.SubBox, got.DefaultSubLang, got.NightMode, got.ExternalPlayer, string.Join(",", got.EqOwn)), (8, true, true, "FR", true, "mine", "1,2,3,4,5,6,7,8,9,10"), "backup: the phone's settings, over this PC's");
        Eq(Backup.FromPhone(J("""{"prepareMb":"lots","nightMode":true,"unheardOf":1}""").AsObject(), mine) is var kept2 && kept2.BufferMb == 8 && kept2.NightMode, true, "backup: a setting that can't be read is left as it is");

        // ── Episodes watched on Stremio (StremioTest.kt) ──
        static List<StremioVideo> Videos(string id, params string[] eps) => StremioWatched.Videos(new JsonArray(eps.Select(e => (JsonNode)new JsonObject
            { ["id"] = $"{id}:{e}", ["season"] = int.Parse(e.Split(':')[0]), ["episode"] = int.Parse(e.Split(':')[1]) }).ToArray()));
        static string Said(IEnumerable<(int S, int E)>? eps) => eps is null ? "unknown" : string.Join(" ", eps.OrderBy(e => e).Select(e => $"{e.S}:{e.E}"));
        var nine = Videos("tt2934286", Enumerable.Range(1, 9).Select(i => $"1:{i}").ToArray());
        const string five = "tt2934286:1:5:5:eJyTZwAAAEAAIA==";
        Eq(Said(StremioWatched.Read(five, nine)), "1:1 1:2 1:3 1:4 1:5", "stremio watched: as its own apps write it");
        var three = Videos("tt7767422", Enumerable.Range(0, 24).Select(i => $"{3 - i / 8}:{i % 8 + 1}").ToArray());
        Eq(StremioWatched.Read("tt7767422:3:8:24:eJz7//8/AAX9Av4=", three)?.Count, 24, "stremio watched: three seasons");
        var seven = StremioWatched.With(five, nine, new HashSet<(int, int)> { (1, 7) }, true)!;
        Eq((seven.StartsWith("tt2934286:1:7:7:"), Said(StremioWatched.Read(seven, nine))), (true, "1:1 1:2 1:3 1:4 1:5 1:7"), "stremio watched: one more ticked");
        Eq(Said(StremioWatched.Read(StremioWatched.With(five, nine, new HashSet<(int, int)> { (1, 2) }, false), nine)), "1:1 1:3 1:4 1:5", "stremio watched: one unticked");
        var older = Videos("tt1", "0:1", "1:1", "1:2", "1:3");
        var newer = Videos("tt1", "1:1", "1:2", "1:3", "0:1", "0:2", "0:3");
        Eq(Said(StremioWatched.Read(StremioWatched.With(null, older, new HashSet<(int, int)> { (1, 1), (1, 2) }, true), newer)), "1:1 1:2", "stremio watched: specials come first, and two were added");
        Eq(StremioWatched.With(null, Videos("tt2", "2004:1", "2005:1", "0:1"), new HashSet<(int, int)> { (2, 1) }, true)?.StartsWith("tt2:2005:1:3:"), true, "stremio watched: seasons by year keep Cinemeta's ids");
        Eq((Said(StremioWatched.Read("tt9:1:1:1:eJyTZwAAAEAAIA==", nine)), StremioWatched.With("tt2934286:1:5:5:nonsense", nine, new HashSet<(int, int)> { (1, 1) }, true)), ("unknown", null), "stremio watched: unreadable is left alone");
        var late = Stremio.WithChange((JsonObject)J("""{"_id":"tt1","type":"series","state":{"lastWatched":"2026-11-05T12:30:00.000Z","video_id":"tt1:1:3","timeOffset":9}}"""),
            (JsonObject)J("""{"id":"tt1","name":"Show","type":"series","at":1793880000000,"eps":["1:1","1:2"],"on":true,"state":{"timeOffset":0,"video_id":"tt1:1:2"}}"""),
            1793880000000 + 3600_000, older)["state"]!;
        Eq(($"{late["timeOffset"]}", $"{late["video_id"]}", Said(StremioWatched.Read($"{late["watched"]}", older))), ("9", "tt1:1:3", "1:1 1:2"), "stremio watched: ticked late, and episode 3 begun elsewhere since");
        // The PC stopped early in episode 1; the phone went on with the show to episode 3.
        var stopped = new HistoryItem { Uri = "a", Title = "Show", Imdb = "tt1", Kind = "tv", At = 100, LastFileIndex = 0, Files = new() { new() { Index = 0, Name = "Show.S01E01.mkv" } }, Positions = new() { [0] = 175 }, Durations = new() { [0] = 3982 } };
        var phone = (StremioLibrary.Empty with { Paused = new() { new("tt1", "Show", null, (1, 3), 40, null, 200), new("tt2", "Other", null, (1, 1), 40, null, 50) } })
            .WithEpisodes(new() { ["tt1"] = new() { (1, 1), (1, 2) } });
        string Cards(HistoryItem h) => string.Join(",", phone.GoneOnWith(phone.Paused, new[] { h }).Select(p => p.Imdb));
        Eq((phone.FinishedSince(stopped), Cards(stopped), Cards(stopped with { At = 300 })), (true, "tt1,tt2", "tt2"), "a series gone on with elsewhere keeps its card");
        Eq(Said(Stremio.WatchedHere(new[] { stopped with { Positions = new() { [0] = 3900 } } }).GetValueOrDefault("tt1")), "1:1", "episodes watched on this PC");

        // ── A network that went and came back ──
        try { Eq(Task.Run(AskedAgain).GetAwaiter().GetResult(), (1, 2, true), "network back: MonoTorrent's own ask is dropped, ours reaches the tracker and DHT"); }
        catch (Exception e) { failed.Add($"network back: {e.GetBaseException().Message}"); }
        return failed;
    }

    /// <summary>A tracker of our own, on this machine: how often it was asked after MonoTorrent's ask, then after ours, and whether DHT was.</summary>
    static async Task<(int Theirs, int Ours, bool Dht)> AskedAgain()
    {
        var asked = 0;
        var port = Engine.TorrentEngine.FreePort();
        using var tracker = new System.Net.HttpListener();
        tracker.Prefixes.Add($"http://127.0.0.1:{port}/");
        tracker.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var call = await tracker.GetContextAsync();
                Interlocked.Increment(ref asked);
                call.Response.Close("d8:intervali1800e5:peers0:e"u8.ToArray(), false);
            }
        });
        async Task<int> Asks(int until)
        {
            for (var i = 0; i < 50 && Volatile.Read(ref asked) < until; i++) await Task.Delay(100);
            return Volatile.Read(ref asked);
        }
        var dir = Path.Combine(Path.GetTempPath(), $"watchly-asks-{port}");
        var here = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0);
        using var engine = new MonoTorrent.Client.ClientEngine(new MonoTorrent.Client.EngineSettingsBuilder
        {
            CacheDirectory = dir, AllowPortForwarding = false, AllowLocalPeerDiscovery = false, DhtEndPoint = here, ListenEndPoints = new() { ["ipv4"] = here },
        }.ToSettings());
        try
        {
            var torrent = await engine.AddAsync(MonoTorrent.MagnetLink.Parse($"magnet:?xt=urn:btih:{new string('a', 40)}&tr=http%3A%2F%2F127.0.0.1%3A{port}%2Fannounce"), dir);
            await torrent.StartAsync();
            await Asks(1);
            // Its answer is in by now, and DHT was asked as the torrent started.
            await Task.Delay(1000);
            await torrent.DhtAnnounceAsync();
            var dht = torrent.LastDhtAnnounce;
            await torrent.TrackerManager.AnnounceAsync(CancellationToken.None);
            await Task.Delay(500);
            var theirs = Volatile.Read(ref asked);
            Engine.Inside.AskAgain(torrent);
            var ours = await Asks(2);
            for (var i = 0; i < 20 && torrent.LastDhtAnnounce == dht; i++) await Task.Delay(100);
            var again = torrent.LastDhtAnnounce != dht;
            await engine.StopAllAsync();
            return (theirs, ours, again);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    sealed class FakeNet : HttpMessageHandler
    {
        public readonly List<string> Asked = new();
        public Func<bool, HttpResponseMessage> Answer = _ => throw new HttpRequestException();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.Host + request.RequestUri.PathAndQuery);
            return Task.FromResult(Answer(request.RequestUri.Host == "ours.example"));
        }
    }
}
