using System.Net;
using System.Text.Json.Nodes;

namespace Watchly.Core;

/// <summary>A stretch worth skipping. Core's Span.</summary>
public enum Span { Recap, Intro, Credits }

/// <summary>Where an episode's opening titles, "previously on" or end credits sit, in seconds. See the phone's Intro.</summary>
public sealed record Intro(double Start, double End, Span Span = Span.Intro)
{
    /// <summary>Inside it, with a moment's lead so the button is up as an intro starts — never over the last line before the credits.</summary>
    public bool Covers(double at) => at >= Start - (Span == Span.Credits ? 0 : 2) && at < End - 1;

    /// <summary>Nothing after it: credits with no scene behind them, whose skip is the next episode.</summary>
    public bool ToTheEnd(double duration) => duration > 0 && End > duration - 15;

    /// <summary>Its button's words.</summary>
    public string Label => Span switch { Span.Recap => "Skip recap", Span.Credits => "Skip credits", _ => "Skip intro" };

    /// <summary>Its stretch of the player's bar (PlayerParts.kt's tint): apart from each other, and from the played part's red, to colour-blind eyes too.</summary>
    public static string Tint(Span span) => span switch { Span.Recap => "#22B8CF", Span.Credits => "#A970FF", _ => "#FFC93C" };

    /// <summary>Where each is on the bar, as 0–1 ratios. Credits in the first half are a mistake in the data, as in <see cref="At"/>.</summary>
    public static IEnumerable<(Span Span, double From, double To)> OnBar(IEnumerable<Intro> skips, double duration) => duration <= 0 ? [] :
        skips.Where(i => i.Start < duration && (i.Span != Span.Credits || i.Start >= duration / 2)).Select(i => (i.Span, i.Start / duration, Math.Min(1, i.End / duration)));

    /// <summary>What there is a button for at<paramref name="at"/>. Credits running to the end with nothing <paramref name="next"/> have none: they are the end.</summary>
    public static Intro? At(IEnumerable<Intro> skips, double at, double duration, bool next) =>
        skips.FirstOrDefault(i => i.Covers(at) && (i.Span != Span.Credits || (at > duration / 2 && (next || !i.ToTheEnd(duration)))));
}

/// <summary>
/// Community-submitted intro windows by IMDb id, from IntroDB (introdb.app) and TheIntroDB
/// (theintrodb.org), neither needing a key. Each has what the other lacks: of 90 episodes tried
/// they timed 51 and 57, and 72 between them. TheIntroDB also has films, with no season asked for.
/// </summary>
public static class IntroDb
{
    const string Base = "https://api.introdb.app";
    const string TheIntroDb = "https://api.theintrodb.org/v2/media";
    static readonly Dictionary<string, List<Intro>> cache = new();

    static async Task<List<Intro>> Ask(string url, Func<string, Span, Intro?> parse)
    {
        try
        {
            using var res = await Net.Send(url, quiet: true);
            if (!res.IsSuccessStatusCode) return new();
            var json = await res.Content.ReadAsStringAsync();
            return Enum.GetValues<Span>().Select(span => parse(json, span)).OfType<Intro>().ToList();
        }
        catch
        {
            return new();
        }
    }

    /// <summary>The recap, the intro and the credits, whichever are known, in the order they come. Both are asked at once: a recap is often the first thing on.</summary>
    public static async Task<List<Intro>> Find(string imdb, int? season = null, int? episode = null)
    {
        if (!imdb.StartsWith("tt")) return new();
        var key = $"{imdb}:{season}:{episode}";
        lock (cache) if (cache.TryGetValue(key, out var known)) return known;
        var id = Uri.EscapeDataString(imdb);
        var at = season is null ? "" : $"&season={season}&episode={episode}";
        var both = await Task.WhenAll(
            season is null ? Task.FromResult(new List<Intro>()) : Ask($"{Base}/segments?imdb_id={id}{at}", Parse),
            Ask($"{TheIntroDb}?imdb_id={id}{at}", ParseTheIntroDb));
        var found = both.SelectMany(x => x).DistinctBy(x => x.Span).OrderBy(x => x.Start).ToList();
        if (found.Count > 0) lock (cache) cache[key] = found;
        return found;
    }

    /// <summary>
    /// The first <paramref name="span"/> of a TheIntroDB answer. A start of null is the very beginning, which credits can't be;
    /// an end of null is the end of the file, which only credits can be.
    /// </summary>
    public static Intro? ParseTheIntroDb(string json, Span span = Span.Intro)
    {
        var credits = span == Span.Credits;
        JsonNode? seg;
        try { seg = (JsonNode.Parse(json)?[credits ? "credits" : span == Span.Recap ? "recap" : "intro"] as JsonArray)?.FirstOrDefault(); } catch { return null; }
        if (seg is not JsonObject) return null;
        if ((Num(seg["start_ms"]) ?? (credits ? null : 0)) is not { } start || (Num(seg["end_ms"]) ?? (credits ? double.PositiveInfinity : null)) is not { } end) return null;
        return start >= 0 && end > start ? new Intro(start / 1000, end / 1000, span) : null;
    }

    /// <summary>The <paramref name="span"/> segment of a /segments answer, in seconds (start_sec, else start_ms).</summary>
    public static Intro? Parse(string json, Span span = Span.Intro)
    {
        JsonNode? seg;
        try { seg = JsonNode.Parse(json)?[span switch { Span.Credits => "outro", Span.Recap => "recap", _ => "intro" }]; } catch { return null; }
        if (seg is not JsonObject) return null;
        double? Seconds(string name)
        {
            double? v = Num(seg[$"{name}_sec"]) ?? Num(seg[$"{name}_ms"]) / 1000;
            return v is { } d && double.IsFinite(d) ? d : null;
        }
        if (Seconds("start") is not { } start || Seconds("end") is not { } end) return null;
        return start >= 0 && end > start ? new Intro(start, end, span) : null;
    }

    static double? Num(JsonNode? n)
    {
        if (n is null) return null;
        if (n is JsonValue v && v.TryGetValue<double>(out var d)) return d;
        return double.TryParse(n.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : null;
    }
}
