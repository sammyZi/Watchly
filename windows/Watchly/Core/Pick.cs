using System.Text.RegularExpressions;

namespace Watchly.Core;

/// <summary>One file inside a torrent — what the engine reports and history stores.</summary>
public sealed record TorrentFileInfo
{
    public int Index { get; init; }
    /// <summary>Full path inside the torrent, folders included.</summary>
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public long Size { get; init; }
    public bool IsVideo { get; init; }
    public bool IsSubtitle { get; init; }
}

public sealed record TorrentMeta(string Name, List<TorrentFileInfo> Files);

/// <summary>src/lib/pick.ts — which file a viewer meant to open.</summary>
public static class Pick
{
    static readonly Regex Junk = new(@"\b(sample|trailer|extras?|featurette|behind[. _-]?the[. _-]?scenes)\b", RegexOptions.IgnoreCase);

    static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".webm", ".ts", ".m2ts", ".mpg", ".mpeg", ".flv", ".ogv", ".3gp", ".vob", ".divx", ".rmvb" };

    static readonly HashSet<string> SubExt = new(StringComparer.OrdinalIgnoreCase)
        { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx", ".smi" };

    public static bool IsVideoName(string name) => VideoExt.Contains(System.IO.Path.GetExtension(name));
    public static bool IsSubtitleName(string name) => SubExt.Contains(System.IO.Path.GetExtension(name));

    /// <summary>
    /// Everything that may reach the disk from a torrent: video, audio, subtitles, cover art,
    /// release notes. An allow list, not a block list — torrents are a common way malware
    /// travels, and not only as programs ("codec.exe", "Play.lnk"): archives and disk images
    /// carry them past a filter (.zip, .rar, .iso, .vhd), web pages and macro documents run
    /// code when opened (.html, .svg, .docm). Nothing a viewer wants is any of those.
    /// </summary>
    static readonly HashSet<string> AllowedExt = new(StringComparer.OrdinalIgnoreCase)
    {
        // video
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".webm", ".ts", ".m2ts", ".mts", ".mpg", ".mpeg", ".flv", ".ogv", ".3gp", ".vob", ".divx", ".rmvb",
        // audio
        ".mka", ".mp3", ".flac", ".m4a", ".aac", ".ac3", ".eac3", ".dts", ".ogg", ".opus", ".wav",
        // subtitles
        ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx", ".smi", ".sup",
        // art and notes
        ".jpg", ".jpeg", ".png", ".webp", ".nfo", ".txt",
    };

    /// <summary>
    /// A file that must not reach the disk: any type outside <see cref="AllowedExt"/>, or a path
    /// that climbs out of the download folder ("../../Startup/x") or names a drive.
    /// </summary>
    public static bool IsUnsafe(string path)
    {
        var p = path.Replace('\\', '/');
        if (p.StartsWith('/') || p.Contains(':') || p.Split('/').Any(part => part.Trim() == "..")) return true;
        // Windows drops trailing dots and spaces, so "setup.exe. " is still an .exe.
        return !AllowedExt.Contains(System.IO.Path.GetExtension(p.TrimEnd(' ', '.')));
    }

    /// <summary>
    /// core RUNNABLE: programs, scripts, installers and shortcuts. Never written (<see cref="IsUnsafe"/> keeps everything
    /// but media off the disk), but a film beside one is usually fake ("install this codec"): worth saying.
    /// A web link (.url) is none: it is a site's advert, and good releases carry them.
    /// </summary>
    static readonly HashSet<string> RunnableExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".scr", ".com", ".pif", ".bat", ".cmd", ".msi", ".msp", ".lnk", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta",
        ".ps1", ".psm1", ".jar", ".cpl", ".reg", ".dll", ".apk", ".xapk", ".apks", ".aab", ".app", ".dmg", ".pkg", ".sh", ".run", ".bin", ".deb",
    };

    /// <summary>The paths in <paramref name="files"/> that are programs or scripts.</summary>
    public static List<string> Runnable(IEnumerable<TorrentFileInfo> files) =>
        files.Select(f => f.Path).Where(p => RunnableExt.Contains(System.IO.Path.GetExtension(p.TrimEnd(' ', '.')))).ToList();

    /// <summary>core runnableWarning: what to tell the viewer about a release carrying programs; null when it carries none.</summary>
    public static string? RunnableWarning(List<string> runnable)
    {
        if (runnable.Count == 0) return null;
        var names = string.Join(", ", runnable.Take(2).Select(p => p.TrimEnd(' ', '.').Replace('\\', '/').Split('/')[^1])) + (runnable.Count > 2 ? $" and {runnable.Count - 2} more" : "");
        return $"This release also holds a program ({names}). Releases like that are usually fake or carry malware — Watchly never downloads it, but consider another release.";
    }

    static TorrentFileInfo Biggest(IEnumerable<TorrentFileInfo> files) => files.Aggregate((a, b) => b.Size > a.Size ? b : a);

    /// <summary>
    /// The episode matching <paramref name="tag"/> ("S02E05", or "S02E05#29" with the
    /// number counted through the show — <see cref="Search.PickTag"/>), else the
    /// biggest video. Null when there is no video, or a pack holds no such episode.
    /// </summary>
    public static int? PickFile(IEnumerable<TorrentFileInfo> files, string? tag = null)
    {
        var videos = files.Where(f => f.IsVideo && !Junk.IsMatch(f.Name)).ToList();
        if (videos.Count == 0) return null;
        if (!string.IsNullOrEmpty(tag))
        {
            var m = Regex.Match(tag, @"^s(\d+)e(\d+)(?:#(\d+))?$", RegexOptions.IgnoreCase);
            var match = new List<TorrentFileInfo>();
            if (m.Success)
            {
                var season = int.Parse(m.Groups[1].Value);
                var episode = int.Parse(m.Groups[2].Value);
                int? absolute = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : null;
                match = videos.Where(f => Search.NamesEpisode(f.Name, season, episode, absolute, ParentDir(f.Path, f.Name)) == true).ToList();
                // A pack of one season numbered from 1 with no season label anywhere: "- 05" is the fifth.
                if (match.Count == 0 && videos.All(f => Search.SeasonsIn(f.Path).Count == 0))
                    match = videos.Where(f => Search.ParseAbsolute(f.Name) == episode).ToList();
            }
            if (match.Count > 0) return Biggest(match).Index;
            if (videos.Count > 1) return null;
        }
        return Biggest(videos).Index;
    }

    /// <summary>
    /// Which file of an addon's torrent to play. <paramref name="fileIdx"/> is the file the addon itself searched
    /// out, and wins — but for a name that says the very S/E of <paramref name="tag"/>. Our count through the show
    /// (anime, "One Piece - 723") comes from Cinemeta's seasons and can be an episode off the addon's: by it, the
    /// next episode opened the one just watched, at the spot it was left.
    /// </summary>
    public static int? PickEpisodeFile(IReadOnlyList<TorrentFileInfo> files, string? tag, int? fileIdx)
    {
        var byName = PickFile(files, tag);
        if (fileIdx is not int f || !files.Any(x => x.Index == f && x.IsVideo)) return byName;
        if (byName is int n && tag is not null && Regex.Match(tag, @"^s(\d+)e(\d+)", RegexOptions.IgnoreCase) is { Success: true } m
            && files.FirstOrDefault(x => x.Index == n) is { } file && Search.ParseEpisode(file.Name) is { } at
            && at.Season == int.Parse(m.Groups[1].Value) && at.Episode == int.Parse(m.Groups[2].Value)) return n;
        return f;
    }

    /// <summary>Where a file sits in the show: SxxEyy, else its running number (in its folder's season, if labelled).</summary>
    static (int Season, int Episode)? EpisodeKey(TorrentFileInfo f)
    {
        if ((Search.ParseEpisode(f.Name) ?? Search.ParseEpisode(f.Path)) is { } at) return at;
        return Search.ParseAbsolute(f.Name) is int n ? (Search.SeasonsIn(f.Path).FirstOrDefault(), n) : null;
    }

    /// <summary>The episode that follows the one playing, inside the same torrent; the one before it, with <paramref name="step"/> -1.</summary>
    public static TorrentFileInfo? NextEpisode(IEnumerable<TorrentFileInfo> files, int index, int step = 1)
    {
        var list = files.ToList();
        var playing = list.FirstOrDefault(f => f.Index == index);
        if (playing is null || EpisodeKey(playing) is not { } here) return null;
        // One file per episode, the largest: a pack's extras can carry its numbers. Chernobyl's 28 MB
        // "Elements of Chernobyl Episode 1" sat between the episodes, so Next opened episode 1 again.
        var ordered = list
            .Where(f => f.IsVideo && !Junk.IsMatch(f.Name))
            .Select(f => (File: f, At: EpisodeKey(f)))
            .Where(e => e.At is not null)
            .GroupBy(e => e.At!.Value).Select(g => g.MaxBy(e => e.File.Size))
            .OrderBy(e => e.At!.Value.Season).ThenBy(e => e.At!.Value.Episode)
            .ToList();
        var at = ordered.FindIndex(e => e.At == here);
        return at < 0 ? null : ordered.ElementAtOrDefault(at + step).File;
    }

    public static string ParentDir(string? path, string? name)
    {
        var p = (string.IsNullOrEmpty(path) ? name ?? "" : path).Replace('\\', '/');
        var i = p.LastIndexOf('/');
        return i > 0 ? p[..i] : "";
    }

    public static string FolderName(string dir) => dir.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? dir;

    public static int FileOrder(TorrentFileInfo a, TorrentFileInfo b)
    {
        var ea = EpisodeKey(a);
        var eb = EpisodeKey(b);
        if (ea is not null && eb is not null)
        {
            var byEp = ea.Value.Season != eb.Value.Season ? ea.Value.Season.CompareTo(eb.Value.Season) : ea.Value.Episode.CompareTo(eb.Value.Episode);
            if (byEp != 0) return byEp;
        }
        var n = Format.Natural(a.Name, b.Name);
        return n != 0 ? n : Format.Natural(a.Path, b.Path);
    }

    static string CommonPrefix(List<string> dirs)
    {
        if (dirs.Count < 2) return "";
        var parts = dirs[0].Split('/');
        var n = parts.Length;
        foreach (var dir in dirs.Skip(1))
        {
            var p = dir.Split('/');
            var i = 0;
            while (i < n && i < p.Length && parts[i] == p[i]) i++;
            n = i;
        }
        return n > 0 ? string.Join('/', parts.Take(n)) : "";
    }

    static string DisplayFolder(string dir, string prefix)
    {
        if (dir.Length == 0) return "";
        var rest = prefix.Length > 0 && (dir == prefix || dir.StartsWith(prefix + "/"))
            ? dir[prefix.Length..].TrimStart('/')
            : dir;
        return rest.Length > 0 ? rest : FolderName(dir);
    }

    public sealed record Group(string Folder, string Dir, List<TorrentFileInfo> Files);

    /// <summary>Group files by their full parent path, folders and episodes in natural order.</summary>
    public static List<Group> GroupByFolder(IEnumerable<TorrentFileInfo> files)
    {
        var groups = new Dictionary<string, List<TorrentFileInfo>>();
        var order = new List<string>();
        foreach (var file in files)
        {
            var dir = ParentDir(file.Path, file.Name);
            if (!groups.TryGetValue(dir, out var list))
            {
                groups[dir] = list = new();
                order.Add(dir);
            }
            list.Add(file);
        }
        List<TorrentFileInfo> Sorted(List<TorrentFileInfo> l) { var c = l.ToList(); c.Sort(FileOrder); return c; }
        if (groups.Count <= 1)
        {
            var dir = order.FirstOrDefault() ?? "";
            return new() { new Group("", dir, Sorted(groups.GetValueOrDefault(dir) ?? files.ToList())) };
        }
        var prefix = CommonPrefix(order.Where(d => d.Length > 0).ToList());
        return order.OrderBy(d => d, Comparer<string>.Create(Format.Natural))
            .Select(dir => new Group(DisplayFolder(dir, prefix), dir, Sorted(groups[dir])))
            .ToList();
    }

    /// <summary>Video files that belong to one season — or every video when the pack does not label seasons.</summary>
    public static List<int> SeasonFiles(IEnumerable<TorrentFileInfo> files, int? season = null)
    {
        var videos = files.Where(f => f.IsVideo && !Junk.IsMatch(f.Name)).ToList();
        if (videos.Count == 0) return new();
        if (season is null) return videos.Select(f => f.Index).ToList();
        var hit = videos.Where(f =>
        {
            var at = Search.ParseEpisode(f.Name) ?? Search.ParseEpisode(f.Path);
            if (at?.Season == season) return true;
            return Search.SeasonsIn($"{f.Path} {f.Name}").Contains(season.Value);
        }).ToList();
        var chosen = (hit.Count > 0 ? hit : videos).ToList();
        chosen.Sort(FileOrder);
        return chosen.Select(f => f.Index).ToList();
    }

    /// <summary>
    /// The subtitle files that go with one video — core TorrentStream's rule, as the phone and TV
    /// play: beside it (or in a folder under it) named after it, "Show.S02E04.mkv" → "Show.S02E04.en.srt";
    /// in a folder named after it ("Subs/Show.S02E04/English.srt"); or the same SxxEyy. A season
    /// pack carries one per episode, and every one of them used to be attached to each episode.
    /// A torrent with a single video keeps all its subtitles: they can only be that video's.
    /// </summary>
    public static List<int> SubtitlesFor(IReadOnlyList<TorrentFileInfo> files, int videoIndex)
    {
        var subs = files.Where(f => f.IsSubtitle && f.Index != videoIndex && !IsUnsafe(f.Path)).ToList();
        if (files.Count(f => f.IsVideo && !Junk.IsMatch(f.Name)) <= 1) return subs.Select(f => f.Index).ToList();
        static string Dir(string path) => path.Replace('\\', '/') is var p && p.LastIndexOf('/') is var i and >= 0 ? p[..i] : "";
        var video = files[videoIndex];
        var dir = Dir(video.Path);
        var stem = System.IO.Path.GetFileNameWithoutExtension(video.Name).ToLowerInvariant();
        var episode = Search.ParseEpisode(video.Name);
        return subs.Where(f =>
        {
            var subDir = Dir(f.Path);
            var name = System.IO.Path.GetFileNameWithoutExtension(f.Name).ToLowerInvariant();
            var near = subDir == dir || (dir.Length > 0 && subDir.StartsWith(dir + "/"));
            return (near && (name == stem || name.StartsWith(stem + ".")))
                || subDir.ToLowerInvariant().EndsWith("/" + stem) || subDir.Equals(stem, StringComparison.OrdinalIgnoreCase)
                || (episode is not null && (Search.ParseEpisode(f.Name) ?? Search.ParseEpisode(f.Path)) == episode);
        }).Select(f => f.Index).ToList();
    }
}
