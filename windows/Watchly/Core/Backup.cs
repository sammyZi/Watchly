using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Watchly.Core;

/// <summary>
/// core Backup: the profile's history, resume points, lists, Watched ticks, searches, Home rows, stats and notifications,
/// the settings and the addons, as one file. The phone's and TV's own file: {"app": "watchly", "data": {key: JSON as text}},
/// so one from any of them opens on the others. What only this app has goes beside it, under keys the others pass over.
/// </summary>
public static class Backup
{
    /// <summary>Per profile; the settings are the PC's. A file from before one of these was added leaves what is here.</summary>
    static readonly string[] ProfileKeys = { "torrent-history", "saved", "marked-watched", "searches", "episodes", "genres", "homeOrder", "homeHidden", "watch-log", "aired-counts", "inbox", "alerted-counts" };
    const string Settings = "settings", PcSettings = "pc-settings", WatchLog = "watch-log";

    /// <summary>The settings the phone keeps by another name, and this app's name for them. The rest are the same, or only one side's.</summary>
    static readonly (string Phone, string Here)[] Names =
    {
        ("prepareMb", "bufferMb"), ("subLang", "defaultSubLang"), ("subLang2", "defaultSubLang2"), ("partyHoldSec", "PartyHoldSec"),
        ("equalizer", "equalizerOn"), ("askStillWatching", "stillWatching"), ("subBackground", "subBox"), ("subColor", "subYellow"),
    };

    /// <summary>What each side leaves alone in the other's: a program or a folder of that device, and what the profile keeps itself.</summary>
    static readonly string[] Apart = { "externalPlayer", "downloadFolder", "genres", "addons" };

    public static string Export()
    {
        var data = new JsonObject();
        foreach (var k in ProfileKeys)
            if (Store.LoadOwn<JsonNode?>(k, null) is { } v) data[k] = (k == WatchLog ? Titled(v, "name", "n", "kind", "k") : v).ToJsonString(Store.Json);
        var settings = Store.Load(Settings, new AppSettings());
        data[PcSettings] = JsonSerializer.Serialize(settings, Store.Json);
        var phone = ToPhone(settings);
        phone["addons"] = new JsonArray(Addons.List.Select(a => (JsonNode)new JsonObject { ["url"] = a.Url, ["on"] = a.On, ["manifest"] = a.Manifest }).ToArray());
        data[Settings] = phone.ToJsonString();
        return new JsonObject { ["app"] = "watchly", ["version"] = 1, ["at"] = Store.Now, ["data"] = data }.ToJsonString();
    }

    /// <summary>Replaces what is stored, key by key, into the profile in use. Only known keys: a picked file is untrusted. Returns how many came back.</summary>
    public static int Restore(string text)
    {
        JsonObject? file;
        try { file = JsonNode.Parse(text) as JsonObject; } catch { file = null; }
        if (file?["app"]?.ToString() != "watchly" || file["data"] is not JsonObject data) throw new InvalidDataException("That file is not a Watchly backup");
        // As text from every app now; this one's older files have the thing itself.
        JsonNode? Read(string key)
        {
            try { return data[key] is JsonValue v ? JsonNode.Parse(v.GetValue<string>()) : data[key]?.DeepClone(); }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
        }
        var count = 0;
        foreach (var k in ProfileKeys)
        {
            if (Read(k) is not { } v || v is JsonValue) continue;
            Store.SaveOwn(k, k == WatchLog ? Titled(v, "n", "name", "k", "kind") : v);
            count++;
        }
        var older = file["from"]?.ToString() == "windows";
        if (Read(older ? Settings : PcSettings) is JsonObject own)
        {
            // The other player is a program this PC starts: never one a file names.
            var player = Store.Load(Settings, new AppSettings()).ExternalPlayer;
            Store.Save(Settings, own);
            Store.Save(Settings, Store.Load(Settings, new AppSettings()) with { ExternalPlayer = player });
            count++;
        }
        else if (Read(Settings) is JsonObject phone)
        {
            Store.Save(Settings, FromPhone(phone, Store.Load(Settings, new AppSettings())));
            count++;
        }
        if (Read(Settings)?["addons"] is JsonArray addons)
            Addons.Merge(addons.OfType<JsonObject>().Select(a =>
            {
                try { return Addons.Base(a["url"]!.ToString()) is { } url ? Addons.ToAddon(url, JsonNode.Parse(a["manifest"]!.ToString()), a["on"]?.GetValue<bool>() ?? true) : null; }
                catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException) { return null; }
            }).OfType<Addon>());
        if (count == 0) throw new InvalidDataException("That backup is empty");
        return count;
    }

    /// <summary>The watch log with its titles' two fields under the other side's names.</summary>
    static JsonNode Titled(JsonNode log, string name, string nameThere, string kind, string kindThere)
    {
        if (log["titles"] is not JsonObject titles) return log;
        foreach (var t in titles.Select(p => p.Value).OfType<JsonObject>())
            foreach (var (from, to) in new[] { (name, nameThere), (kind, kindThere) })
                if (t[from]?.ToString() is { } value) { t.Remove(from); t[to] = value; }
        return log;
    }

    internal static JsonObject ToPhone(AppSettings s)
    {
        var o = JsonSerializer.SerializeToNode(s, Store.Json)!.AsObject();
        foreach (var k in Apart) o.Remove(k);
        foreach (var (phone, here) in Names)
        {
            var v = o[here];
            o.Remove(here);
            o[phone] = v;
        }
        o["subColor"] = s.SubYellow ? "yellow" : "white";
        o["eqOwn"] = string.Join(",", s.EqOwn);
        // A font installed on this PC is not on a phone.
        if (s.SubFont != "serif") o["subFont"] = "";
        return o;
    }

    /// <summary><paramref name="now"/> with the phone's settings over it, one by one: what this app doesn't have, or can't make out, stays as it is.</summary>
    internal static AppSettings FromPhone(JsonObject phone, AppSettings now)
    {
        var known = JsonSerializer.SerializeToNode(new AppSettings(), Store.Json)!.AsObject();
        foreach (var (key, value) in phone.ToList())
        {
            var name = Names.FirstOrDefault(n => n.Phone == key).Here ?? key;
            if (value is null || Apart.Contains(key) || !known.ContainsKey(name)) continue;
            JsonNode v = key switch
            {
                "subColor" => value.ToString() == "yellow",
                "eqOwn" => new JsonArray(value.ToString().Split(',').Select(g => (JsonNode)(int.TryParse(g, out var n) ? n : 0)).ToArray()),
                // The phone's own font is a file on it.
                "subFont" => value.ToString() == "serif" ? "serif" : "",
                _ => value.DeepClone(),
            };
            var next = JsonSerializer.SerializeToNode(now, Store.Json)!.AsObject();
            next[name] = v;
            try { now = next.Deserialize<AppSettings>(Store.Json) ?? now; }
            catch (JsonException) { }
        }
        return now;
    }
}
