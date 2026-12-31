using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Watchly.Core;

// What the players of both desktop apps go by — tv/core PlayerParts.kt, Equalizer.kt, SoundWords.kt, ContentGuide.kt, OtherPlayers.kt.

/// <summary>A ready-made sound; <see cref="Gains"/> in dB, one for each of <see cref="Equalizer.Bands"/>.</summary>
public sealed record EqSound(string Key, string Label, string About, int[] Gains);

public static class Equalizer
{
    /// <summary>The middle of each band in Hz: libVLC's own ten when it is started with <see cref="PlayerExtras.VlcArgs"/>.</summary>
    public static readonly int[] Bands = { 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

    /// <summary>The most a band is raised or lowered, in dB.</summary>
    public const int Most = 12;

    public const string Own = "OWN";

    public static readonly EqSound[] Sounds =
    {
        // Up where speech is made out (1 to 4 kHz), down where it turns muddy.
        new("VOICES", "Clear voices", "Speech comes forward, rumble goes back.", new[] { -4, -3, -2, -2, 0, 3, 4, 3, 1, 0 }),
        new("BASS", "Bass boost", "Deeper and fuller. Best on headphones.", new[] { 6, 6, 4, 1, 0, 0, 0, 0, 0, 0 }),
        new("CINEMA", "Cinema", "Deep bass and bright detail, for big films.", new[] { 4, 3, 1, -1, -1, 0, 2, 2, 3, 2 }),
        new("SOFT", "Less harsh", "Takes the edge off sharp, piercing sound.", new[] { 0, 0, 0, 0, 0, -1, -2, -4, -4, -3 }),
        new("LATE", "Late night", "Less bass through the walls, voices still clear.", new[] { -8, -7, -4, -1, 1, 2, 3, 2, 0, -2 }),
        new(Own, "Your own", "Set each band yourself.", new int[10]),
    };

    /// <summary>
    /// libVLC's preamp for these gains: 12 dB is the sound as it came, and less makes room for a raised band. All of the
    /// largest rise, where the phone takes half: there a limiter holds the peaks, and libVLC has none after its equalizer.
    /// </summary>
    public static float Preamp(IReadOnlyList<int> gains) => 12 - Math.Max(0, gains.Max());
}

/// <summary>What a film holds that some would rather know of first: "Violence", and how much of it (1 mild, 2 moderate, 3 severe).</summary>
public sealed record ContentWarning(string What, int Level)
{
    public string Word => new[] { "Mild", "Moderate", "Severe" }[Level - 1];
}

/// <summary>Viewers' votes on what is in a film or series, from the Free IMDx API (tiffara.com): no key, only the title's IMDb id is sent.</summary>
public static class ContentGuide
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<ContentWarning>> Cache = new();

    static readonly Dictionary<string, string> Kinds = new()
    {
        ["VIOLENCE"] = "Violence", ["SEXUAL_CONTENT"] = "Sex and nudity", ["PROFANITY"] = "Strong language",
        ["ALCOHOL_DRUGS"] = "Alcohol and drugs", ["FRIGHTENING_INTENSE_SCENES"] = "Frightening scenes",
    };
    static readonly string[] Levels = { "none", "mild", "moderate", "severe" };

    /// <summary>Fewer votes than this say little.</summary>
    const int Votes = 5;

    /// <summary>The worst first; empty when nothing is known, or it can't be reached.</summary>
    public static async Task<List<ContentWarning>> Of(string imdb)
    {
        if (!Regex.IsMatch(imdb, @"^tt\d+$")) return new();
        if (Cache.TryGetValue(imdb, out var kept)) return kept;
        try
        {
            using var res = await Net.Send($"https://api.tiffara.com/titles/{imdb}/parentsGuide", quiet: true);
            return res.IsSuccessStatusCode ? Cache[imdb] = Parse(await res.Content.ReadAsStringAsync()) : new();
        }
        catch { return new(); }
    }

    /// <summary>Each kind at the level most voted for; "none" and the barely voted are left out.</summary>
    public static List<ContentWarning> Parse(string json)
    {
        var found = new List<ContentWarning>();
        foreach (var kind in JsonNode.Parse(json)?["parentsGuide"] as JsonArray ?? new())
        {
            if (kind?["category"]?.ToString() is not { } key || !Kinds.TryGetValue(key, out var what)) continue;
            var votes = (kind["severityBreakdowns"] as JsonArray ?? new()).Where(v => v is not null)
                .Select(v => (Level: Array.IndexOf(Levels, v!["severityLevel"]?.ToString()), Count: int.TryParse(v["voteCount"]?.ToString(), out var n) ? n : 0)).ToList();
            if (votes.Sum(v => v.Count) < Votes) continue;
            var top = votes.MaxBy(v => v.Count).Level;
            if (top > 0) found.Add(new ContentWarning(what, top));
        }
        return found.OrderByDescending(w => w.Level).ToList();
    }
}

/// <summary>Subtitles without what is there for those who can't hear: "[door creaks]", "(sighs)", "JOHN:".</summary>
public static class SoundWords
{
    static readonly Regex InBrackets = new(@"\[[^\]]*]|\([^)]*\)|（[^）]*）|【[^】]*】");
    /// <summary>"JOHN:" or "- MAN 2:" at the head of a line; "Note:" and "10:30" are words of the film.</summary>
    static readonly Regex Speaker = new(@"^(\s*-?\s*)\p{Lu}[\p{Lu}\d .'’#-]*\p{Lu}[\p{Lu}\d .'’#-]*:\s*");
    static readonly Regex Nothing = new(@"^[\s\-–—♪♫#*.]*$");
    static readonly Regex Tag = new(@"</?[a-zA-Z][^>]{0,60}>");

    /// <summary>Null when nothing else was in it.</summary>
    public static string? Without(string text)
    {
        var lines = InBrackets.Replace(text, "").Split('\n')
            .Select(l => Regex.Replace(Speaker.Replace(l, "$1"), " {2,}", " ").Trim())
            .Where(l => !Nothing.IsMatch(Tag.Replace(l, "")));
        var left = string.Join("\n", lines);
        return left.Length == 0 ? null : left;
    }

    /// <summary>
    /// A whole SRT or WebVTT file without them; one of another kind comes back as it was. libVLC draws its own words, so
    /// this is done to the file before it gets it: subtitles inside the film can't be reached.
    /// </summary>
    public static string WithoutInFile(string file)
    {
        var blocks = Regex.Split(file.Replace("\r\n", "\n"), @"\n[ \t]*\n");
        if (!blocks.Any(b => b.Contains("-->"))) return file;
        var kept = new List<string>();
        foreach (var block in blocks)
        {
            var lines = block.Split('\n').ToList();
            var time = lines.FindIndex(l => l.Contains("-->"));
            if (time < 0) { kept.Add(block); continue; }
            var words = string.Join("\n", lines.Skip(time + 1));
            // A cue that was nothing else goes, its number and time too.
            if (Without(words) is { } left) kept.Add(string.Join("\n", lines.Take(time + 1).Append(left)));
        }
        return string.Join("\n\n", kept) + "\n";
    }
}

public static class PlayerExtras
{
    /// <summary>A seek's colour by which way it goes: green on, red back.</summary>
    public const string SeekOn = "#22C55E", SeekBack = "#FF4D4D";

    /// <summary>Episodes in a row with nobody touching the player, the one ending included, before it asks whether anyone is there.</summary>
    public const int StillAfter = 3;

    /// <summary>The sound's step against the picture, and how far it goes either way, in ms.</summary>
    public const int AudioStep = 50, AudioMost = 5000;

    /// <summary>How long what a film holds stays up as it starts, once all of it is there.</summary>
    public const int WarningsMs = 5000;

    /// <summary>How many lines' turns one line of it takes to settle, so each is still coming in as the next ones start; and a turn's ms, coming and going.</summary>
    public const int LineTurns = 4, TurnInMs = 170, TurnOutMs = 100;

    /// <summary>
    /// What libVLC reads only as it starts, so another choice of these is another instance of it: the subtitles' look.
    /// And what night mode is, for when <see cref="SoundChain"/> turns it on.
    /// </summary>
    /// <param name="height">The picture's, in pixels: how far up the subtitles go is measured in them.</param>
    public static List<string> VlcArgs(AppSettings s, double height)
    {
        var args = new List<string>
        {
            $"--freetype-rel-fontsize={s.SubRel}",
            $"--freetype-color={(s.SubYellow ? 0xFFFF00 : 0xFFFFFF)}",
            // The box takes the edge's place, as on the phone.
            $"--freetype-background-opacity={(s.SubBox ? 160 : 0)}",
            $"--freetype-outline-opacity={(!s.SubBox && s.SubEdge == "outline" ? 255 : 0)}",
            $"--freetype-shadow-opacity={(!s.SubBox && s.SubEdge == "shadow" ? 200 : 0)}",
            // The bands an octave apart, as Equalizer.Bands says, not libVLC's older uneven ones.
            "--no-equalizer-vlcfreqs",
            // Night mode: a compressor that leaves the loudest where it was and raises the quiet by 12 dB.
            "--compressor-threshold=-16", "--compressor-ratio=4", "--compressor-makeup-gain=12", "--compressor-attack=25", "--compressor-release=200",
        };
        // To the nearest 100 px, or every size of window would be an instance of its own.
        if (s.SubRaise > 0) args.Add($"--sub-margin={Math.Max(3, (int)Math.Round(height / 100)) * s.SubRaise}");
        if (s.SubFont.Length > 0) args.Add($"--freetype-font={(s.SubFont == "serif" ? Serif : s.SubFont)}");
        return args;
    }

    static string Serif => OperatingSystem.IsWindows() ? "Georgia" : OperatingSystem.IsMacOS() ? "Times New Roman" : "Serif";
}

/// <summary>
/// The filters a player's sound goes through, changed while it plays. libVLC 3 can only be asked for the equalizer: a
/// player starts with its own empty "audio-filter", so <c>--audio-filter</c> is never read, and turning the equalizer on
/// or off puts it in the place of anything else. So night mode, alone or after the equalizer, is set on the sound output
/// itself through libvlccore, whose interface has been the same all through libVLC 3.
/// </summary>
public static class SoundChain
{
    static readonly IntPtr core = Load();
    static readonly SetVar? set = Export<SetVar>("var_SetChecked");
    static readonly List? children = Export<List>("vlc_list_children");
    static readonly Release? release = Export<Release>("vlc_list_release");

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SetVar(IntPtr on, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int type, IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr List(IntPtr of);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Release(IntPtr list);

    /// <summary>The one libVLC itself has loaded by now.</summary>
    static IntPtr Load()
    {
        var name = OperatingSystem.IsWindows() ? "libvlccore.dll" : OperatingSystem.IsMacOS()
            ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "libvlc", $"osx-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}", "lib", "libvlccore.dylib"))
            : "libvlccore.so.9";
        if (NativeLibrary.TryLoad(name, out var found)) return found;
        Log.Player($"night mode: no {name}");
        return IntPtr.Zero;
    }

    static T? Export<T>(string name) where T : Delegate =>
        core != IntPtr.Zero && NativeLibrary.TryGetExport(core, name, out var at) ? Marshal.GetDelegateForFunctionPointer<T>(at) : null;

    /// <param name="player">A libVLC player.</param>
    /// <param name="filters">"compressor", "equalizer:compressor", or "" for none.</param>
    /// <returns>False when the player has no sound output yet.</returns>
    public static bool Set(IntPtr player, string filters)
    {
        if (player == IntPtr.Zero || set is null || children is null || release is null) return false;
        const int text = 0x40; // VLC_VAR_STRING
        var value = Marshal.StringToCoTaskMemUTF8(filters);
        var list = children(player);
        try
        {
            var done = false;
            // vlc_list_t: its type, how many, and the objects. Only the sound output has an "audio-filter"; the others refuse it.
            for (int i = 0, n = Marshal.ReadInt32(list, 4); i < n; i++)
                done |= set(Marshal.ReadIntPtr(Marshal.ReadIntPtr(list, 8), i * IntPtr.Size), "audio-filter", text, value) == 0;
            return done;
        }
        finally
        {
            release(list);
            Marshal.FreeCoTaskMem(value);
        }
    }
}

/// <summary>Playing in another app on this computer: VLC, mpv, whatever is there.</summary>
public static class OtherPlayers
{
    /// <summary>The players found here, by name and program.</summary>
    public static List<(string Name, string Path)> Found()
    {
        var found = new List<(string, string)>();
        void Try(string name, params string[] places)
        {
            if (places.FirstOrDefault(File.Exists) is { } path) found.Add((name, path));
        }
        string[] OnPath(string program) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(d => d.Length > 0 && Path.IsPathRooted(d)).Select(d => Path.Combine(d, program)).ToArray();
        if (OperatingSystem.IsWindows())
        {
            var roots = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(Environment.GetFolderPath).ToArray();
            string[] In(string rest) => roots.Select(r => Path.Combine(r, rest)).ToArray();
            Try("VLC", In(@"VideoLAN\VLC\vlc.exe"));
            Try("mpv", OnPath("mpv.exe").Concat(In(@"mpv\mpv.exe")).ToArray());
            Try("MPC-HC", In(@"MPC-HC\mpc-hc64.exe").Concat(In(@"K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe")).ToArray());
            Try("MPC-BE", In(@"MPC-BE\mpc-be64.exe").Concat(In(@"MPC-BE x64\mpc-be64.exe")).ToArray());
            Try("PotPlayer", In(@"DAUM\PotPlayer\PotPlayerMini64.exe"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            Try("VLC", "/Applications/VLC.app/Contents/MacOS/VLC");
            Try("IINA", "/Applications/IINA.app/Contents/MacOS/iina-cli");
            Try("mpv", "/Applications/mpv.app/Contents/MacOS/mpv", "/opt/homebrew/bin/mpv", "/usr/local/bin/mpv");
        }
        else
        {
            foreach (var (name, program) in new[] { ("VLC", "vlc"), ("mpv", "mpv"), ("Celluloid", "celluloid"), ("SMPlayer", "smplayer"), ("Haruna", "haruna"), ("Totem", "totem") })
                Try(name, OnPath(program));
        }
        return found;
    }

    /// <summary>The name for what <see cref="AppSettings.ExternalPlayer"/> holds.</summary>
    public static string NameOf(string path) =>
        Found().FirstOrDefault(p => p.Path == path).Name ?? Path.GetFileNameWithoutExtension(path);

    /// <summary>What to start <paramref name="player"/> with: from where the film was, for those that can be told.</summary>
    public static List<string> Args(string player, string media, double atSeconds)
    {
        var at = Math.Max(0, (long)atSeconds);
        var program = Path.GetFileNameWithoutExtension(player.Replace('\\', '/').Split('/')[^1]).ToLowerInvariant();
        var args = new List<string>();
        if (program == "vlc") { if (at > 0) args.Add($"--start-time={at}"); args.Add(media); }
        else if (program == "mpv") { if (at > 0) args.Add($"--start={at}"); args.Add("--"); args.Add(media); }
        else if (program == "iina-cli") { if (at > 0) args.Add($"--mpv-start={at}"); args.Add(media); }
        else if (program.StartsWith("mpc-")) { args.Add(media); if (at > 0) { args.Add("/start"); args.Add($"{at * 1000}"); } }
        else if (program.StartsWith("potplayer")) { args.Add(media); if (at > 0) args.Add($"/seek={at / 3600:00}:{at / 60 % 60:00}:{at % 60:00}"); }
        else args.Add(media);
        return args;
    }

    /// <summary>
    /// Starts it on <paramref name="media"/>, a file's path or an http address; null when it can't be.
    /// ponytail: where it got to isn't known, so Continue watching keeps the spot from before; mpv alone could be asked.
    /// </summary>
    public static Process? Open(string player, string media, double atSeconds)
    {
        try
        {
            var start = new ProcessStartInfo(player) { UseShellExecute = false };
            foreach (var arg in Args(player, media, atSeconds)) start.ArgumentList.Add(arg);
            return Process.Start(start);
        }
        catch (Exception e)
        {
            Log.Player($"other player: {e.Message}");
            return null;
        }
    }
}
