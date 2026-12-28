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
        var black = new uint[] { 0xFF000000, 0xFF000000, 0xFFFFFFFF, 0 };
        Tmdb.LogoOnDark(black);
        Eq(string.Join(" ", black.Select(p => p.ToString("X8"))), "FFFFFFFF FFFFFFFF FF000000 00000000", "logo: a black one turned about");
        var red = new uint[] { 0xFFE50914, 0xFF000000 };
        Tmdb.LogoOnDark(red);
        Eq(string.Join(" ", red.Select(p => p.ToString("X8"))), "FFE50914 FFFFFFFF", "logo: its colour kept, the black white");
        var white = new uint[] { 0xFFFFFFFF, 0xFFFFFFFF, 0xFF000000, 0xFFE50914, 0 };
        Tmdb.LogoOnLight(white);
        Eq(string.Join(" ", white.Select(p => p.ToString("X8"))), "FF000000 FF000000 FFFFFFFF FFE50914 00000000", "logo: a white one dark on a light page");
        return failed;
    }
}
