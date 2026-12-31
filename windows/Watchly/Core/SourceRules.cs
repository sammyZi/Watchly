using System.Text.RegularExpressions;

namespace Watchly.Core;

/// <summary>
/// Which sources are offered, and which of them the next episode plays (core SourceRules.kt): asked once, in the search
/// itself, so every list, Play button and "next episode" goes by the same.
/// </summary>
public static class SourceRules
{
    /// <summary>One filmed in a cinema, however sharp it says it is; and one that says nothing we know.</summary>
    public const string Camera = "CAM", Other = "Other";
    /// <summary>What Settings can switch off, best first.</summary>
    public static readonly string[] Grades = { "4K", "1080p", "720p", Other, Camera };
    /// <summary>The biggest file offered, GB; 0 is any size.</summary>
    public static readonly int[] SizeCaps = { 0, 2, 5, 10, 20, 40 };
    public static string SizeCapLabel(int gb) => gb == 0 ? "Any size" : $"{gb} GB";

    static readonly Regex Year = new(@"(?<!\d)(?:19|20)\d\d(?!\d)");
    static readonly Regex CameraWord = new(@"(?<![\p{L}\p{N}])(?:h[dq]-?cam(?:-?rip)?|cam-?rip|hd-?t[sc]|telesync|telecine)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase);
    static readonly Regex BareCam = new(@"(?<![\p{L}\p{N}])cam(?![\p{L}\p{N}])", RegexOptions.IgnoreCase);

    /// <summary>"Cam" is a film too: the bare word counts only after the year.</summary>
    static bool IsCamera(string name) => CameraWord.IsMatch(name) || Year.Match(name) is { Success: true } y && BareCam.IsMatch(name[(y.Index + y.Length)..]);

    public static string GradeOf(Hit h) =>
        h.Quality == Camera || IsCamera(h.Name) || IsCamera(h.Release) ? Camera : h.Quality is { } q && Grades.Contains(q) ? q : Other;

    /// <summary>The viewer's own files, on their media server, always show. A size nobody gave, or a whole pack's, says nothing of the file.</summary>
    public static bool Allowed(Hit h, ICollection<string> hidden, int maxGb) =>
        h.Own || !hidden.Contains(GradeOf(h)) && (maxGb <= 0 || !h.PerFileSize || h.Size <= maxGb * 1024L * 1024 * 1024);

    static volatile bool hidAll;

    /// <summary>Nothing for <paramref name="what"/>, and why: "No sources", with every one hidden by the filters, would send the viewer looking for a fault.</summary>
    public static string NoneFor(string what) => hidAll
        ? $"Every source for {what} is hidden by your source filters. Change them in Settings → Streaming."
        : $"No sources found for {what}";
    public static bool HidAll => hidAll;

    /// <summary>What <paramref name="find"/> finds, by the viewer's filters, and for a series the one like <paramref name="last"/> first.</summary>
    internal static async Task<List<Hit>> Offered(Action<List<Hit>>? progress, HistoryItem? last, Func<Action<List<Hit>>?, Task<List<Hit>>> find)
    {
        var s = MainWindow.Shell?.Settings ?? new AppSettings();
        List<Hit> Pass(List<Hit> hits) => LikeLast(hits.Where(h => Allowed(h, s.HiddenGrades, s.MaxSourceGb)).ToList(), last);
        var all = await find(progress is null ? null : hits => progress(Pass(hits))).ConfigureAwait(false);
        var shown = Pass(all);
        hidAll = shown.Count == 0 && all.Count > 0;
        return shown;
    }

    /// <summary>Fewer seeds than this may not keep up: a likeness is no reason to play one.</summary>
    const int Alive = 5;

    static HashSet<string> SpokenIn(string name) => Lang.All.Where(l => l.Match.IsMatch(name)).Select(l => l.Code).ToHashSet();

    /// <summary>
    /// <paramref name="hits"/> with the one most like what the series was last played from put first: that torrent itself,
    /// the addon's own next in line (<c>bingeGroup</c>), else the same quality, language and addon. Otherwise episode 2
    /// opened in 4K, or in another language, after a first in 1080p. The rest keep their order, and all do with nothing alike.
    /// </summary>
    public static List<Hit> LikeLast(List<Hit> hits, HistoryItem? last)
    {
        if (last is null || hits.Count < 2) return hits;
        var id = TitleText.HashOf(last.Uri) ?? last.Uri;
        var was = last.Quality ?? Search.Quality(last.Title);
        var spoken = SpokenIn(last.Title);
        int Likeness(Hit h) => h.Id == id ? 100 : last.Group is not null && h.Group == last.Group ? 50
            : (was is not null && h.Quality == was ? 4 : 0) + (SpokenIn(h.Name).SetEquals(spoken) ? 2 : 0) + (h.Direct && last.Addon is not null && h.AddonUrl == last.Addon ? 1 : 0);
        var best = hits.Where(h => !h.External && (h.Direct || h.Seeders >= Alive)).MaxBy(Likeness);
        return best is null || ReferenceEquals(best, hits[0]) ? hits : hits.Where(h => !ReferenceEquals(h, best)).Prepend(best).ToList();
    }

    /// <summary>
    /// <paramref name="titles"/> without the films seen through and the series begun, with "Hide watched titles" on: for the
    /// pages one browses. Home's own rows always leave them out; Search and the Library never do.
    /// </summary>
    public static List<Title> Unwatched(List<Title> titles)
    {
        if (!MainWindow.Shell.Settings.HideWatched) return titles;
        var seen = Saved.WatchedIds(MainWindow.Shell.HistoryList);
        return titles.Where(t => !seen.Contains(t.Imdb)).ToList();
    }
}
