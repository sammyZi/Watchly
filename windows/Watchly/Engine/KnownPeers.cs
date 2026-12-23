using System.IO;
using System.Text.Json;
using Watchly.Core;

namespace Watchly.Engine;

/// <summary>
/// Who gave each torrent its data last time, dialled first when it is opened again: a season is one torrent played
/// for weeks, and each episode waited for trackers and DHT to find the same people anew (31 s, once).
/// </summary>
public static class KnownPeers
{
    /// <summary>Calibration knobs: peers a torrent, torrents, and how long they are worth a dial.</summary>
    const int Most = 60, Torrents = 40;
    static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);

    public sealed record Entry(DateTime At, List<string> Peers);

    static string Saved => Path.Combine(Paths.EngineCache, "peers.json");
    static readonly object Gate = new();

    /// <param name="best">Their addresses, the most useful first. None: what was known stays.</param>
    public static void Put(string hash, IEnumerable<Uri> best)
    {
        var now = best.Select(u => u.ToString()).ToList();
        if (now.Count == 0) return;
        lock (Gate)
        {
            var all = Load();
            // Few this time, closed at once: those from before are still worth a try after them.
            var peers = now.Concat(all.GetValueOrDefault(hash)?.Peers ?? new()).Distinct().Take(Most).ToList();
            all[hash] = new Entry(DateTime.UtcNow, peers);
            var kept = all.Where(e => DateTime.UtcNow - e.Value.At < MaxAge).OrderByDescending(e => e.Value.At).Take(Torrents).ToDictionary(e => e.Key, e => e.Value);
            try
            {
                Directory.CreateDirectory(Paths.EngineCache);
                File.WriteAllText(Saved, JsonSerializer.Serialize(kept));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("torrent", $"peers not saved: {e.Message}"); }
        }
    }

    public static List<Uri> Of(string hash)
    {
        lock (Gate)
            return Load().GetValueOrDefault(hash) is { } e && DateTime.UtcNow - e.At < MaxAge
                ? e.Peers.Select(p => Uri.TryCreate(p, UriKind.Absolute, out var u) ? u : null).OfType<Uri>().ToList() : new();
    }

    public static void Clear()
    {
        lock (Gate) try { File.Delete(Saved); } catch { }
    }

    static Dictionary<string, Entry> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(Saved)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
}
