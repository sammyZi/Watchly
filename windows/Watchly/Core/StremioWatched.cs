using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace Watchly.Core;

/// <summary>One of a series' videos: its <see cref="Id"/> in Cinemeta, and the episode it is here, where seasons numbered by year count from 1.</summary>
public sealed record StremioVideo(string Id, int Season, int Episode);

/// <summary>
/// core StremioWatched: which episodes of a series were watched, as a Stremio library item keeps them in
/// <c>state.watched</c>: "tt2934286:1:5:5:eJyTZwAAAEAAIA==" is the last one watched, its place among the series' videos
/// (from 1), and a bit for each video, deflated. Stremio's own apps read and write it, so this follows their
/// stremio-watched-bitfield to the letter.
/// </summary>
public static class StremioWatched
{
    static string? Str(JsonNode? n) => n is JsonValue v ? v.ToString() : null;

    /// <summary>Cinemeta's videos in the order Stremio's bits are in: by season, the specials (0) first, then by episode.</summary>
    public static List<StremioVideo> Videos(JsonArray? videos)
    {
        var all = (videos ?? new()).OfType<JsonObject>()
            .Select(v => (Id: Str(v["id"]), Season: int.TryParse(Str(v["season"]), out var s) ? s : -1, Episode: int.TryParse(Str(v["episode"]), out var e) ? e : -1, Released: Str(v["released"]) ?? ""))
            .Where(v => !string.IsNullOrEmpty(v.Id) && v.Season >= 0 && v.Episode >= 0).DistinctBy(v => v.Id)
            .OrderBy(v => v.Season).ThenBy(v => v.Episode).ThenBy(v => v.Released, StringComparer.Ordinal).ToList();
        var years = all.Select(v => v.Season).Where(s => s > 0).Distinct().ToList();
        var byYear = years.Count > 0 && years.All(y => y >= 1900);
        return all.Select(v => new StremioVideo(v.Id!, byYear && v.Season > 0 ? years.IndexOf(v.Season) + 1 : v.Season, v.Episode)).ToList();
    }

    /// <summary><paramref name="field"/> as one flag a video; null when it can't be read, or is about a video that isn't in <paramref name="videos"/>.</summary>
    static bool[]? Bits(string? field, IReadOnlyList<StremioVideo> videos)
    {
        var bits = new bool[videos.Count];
        if (string.IsNullOrWhiteSpace(field)) return bits;
        var parts = field.Split(':');
        if (parts.Length < 3 || !int.TryParse(parts[^2], out var length)) return null;
        var anchor = string.Join(':', parts[..^2]);
        // How Stremio writes that there are no videos.
        if (anchor == "undefined") return bits;
        var at = videos.ToList().FindIndex(v => v.Id == anchor);
        if (at < 0) return null;
        byte[] bytes;
        try
        {
            using var packed = new ZLibStream(new MemoryStream(Convert.FromBase64String(parts[^1])), CompressionMode.Decompress);
            using var all = new MemoryStream();
            packed.CopyTo(all);
            bytes = all.ToArray();
        }
        catch { return null; }
        // Videos added before the anchor since it was written move every bit along.
        for (var i = 0; i < bits.Length; i++)
        {
            var was = i + length - 1 - at;
            bits[i] = was >= 0 && was / 8 < bytes.Length && (bytes[was / 8] >> was % 8 & 1) == 1;
        }
        return bits;
    }

    /// <summary>The episodes <paramref name="field"/> has as watched; null when <paramref name="videos"/> don't fit it.</summary>
    public static HashSet<(int Season, int Episode)>? Read(string? field, IReadOnlyList<StremioVideo> videos) =>
        Bits(field, videos) is { } bits ? videos.Where((_, i) => bits[i]).Select(v => (v.Season, v.Episode)).ToHashSet() : null;

    /// <summary>
    /// <paramref name="field"/> with <paramref name="eps"/> watched, or not (<paramref name="on"/>), and every other episode
    /// as it was; null when it can't be told: then it is left alone.
    /// </summary>
    public static string? With(string? field, IReadOnlyList<StremioVideo> videos, ISet<(int Season, int Episode)> eps, bool on)
    {
        if (videos.Count == 0 || Bits(field, videos) is not { } bits) return null;
        var bytes = new byte[(bits.Length + 7) / 8];
        for (var i = 0; i < bits.Length; i++)
        {
            if (eps.Contains((videos[i].Season, videos[i].Episode))) bits[i] = on;
            if (bits[i]) bytes[i / 8] |= (byte)(1 << i % 8);
        }
        var last = Math.Max(0, Array.LastIndexOf(bits, true));
        using var @out = new MemoryStream();
        using (var packed = new ZLibStream(@out, CompressionLevel.Optimal, leaveOpen: true)) packed.Write(bytes);
        return $"{videos[last].Id}:{last + 1}:{Convert.ToBase64String(@out.ToArray())}";
    }
}
