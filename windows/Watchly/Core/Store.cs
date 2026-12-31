using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Watchly.Core;

/// <summary>
/// The phone's AsyncStorage, as one JSON file per key under %APPDATA%\Watchly.
/// Small documents only — history, lists, settings — so plain synchronous file
/// IO is fast enough, and writes go through a temp file so a crash mid-write
/// never leaves half a document behind.
/// </summary>
public static class Store
{
    public static readonly string Root = Folder(Environment.SpecialFolder.ApplicationData);

    /// <summary>Watchly's folder in one of the system's. WATCHLY_DATA puts them all elsewhere: --smoke is run that way, away from a real library.</summary>
    public static string Folder(Environment.SpecialFolder of) =>
        Environment.GetEnvironmentVariable("WATCHLY_DATA") is { Length: > 0 } elsewhere ? Path.Combine(elsewhere, of.ToString()) : Path.Combine(Environment.GetFolderPath(of), "Watchly");

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    static readonly object Gate = new();

    static string PathOf(string key)
    {
        var safe = string.Concat(key.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_'));
        return Path.Combine(Root, safe + ".json");
    }

    /// <summary>Files there, but which could not be read: the next save keeps a copy of one beside it before it writes over it.</summary>
    static readonly HashSet<string> Unread = new();

    public static T Load<T>(string key, T fallback)
    {
        lock (Gate)
        {
            var path = PathOf(key);
            for (var tries = 0; ; tries++)
            {
                try
                {
                    if (!File.Exists(path)) return fallback;
                    var value = JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? fallback;
                    Unread.Remove(path);
                    return value;
                }
                // Held by a backup program or a virus scanner, as in Replace: read as absent, a library was then written over.
                catch (Exception e) when (tries < 5 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
                catch (Exception e)
                {
                    // Treated as absent, same as the phone.
                    if (Unread.Add(path)) Log.Warn("store", $"could not read {Path.GetFileName(path)}: {e.Message}");
                    return fallback;
                }
            }
        }
    }

    public static void Save<T>(string key, T value)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Root);
            var path = PathOf(key);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
            if (Unread.Contains(path) && File.Exists(path)) File.Copy(path, path + ".bad", true);
            Replace(tmp, path);
            Unread.Remove(path);
        }
    }

    /// <summary>
    /// A backup program or a virus scanner may have the old file open for a moment, and the move is then refused: it cost a
    /// film's position and showed an error over it. Tried again for up to a quarter of a second.
    /// </summary>
    static void Replace(string tmp, string path)
    {
        for (var tries = 0; ; tries++)
        {
            try { File.Move(tmp, path, true); return; }
            catch (Exception e) when (tries < 5 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    /// <summary>A file of its own kind (the encrypted ones), whole or not at all: a crash mid-write lost every addon.</summary>
    public static void WriteBytes(string path, byte[] bytes)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Root);
            File.WriteAllBytes(path + ".tmp", bytes);
            Replace(path + ".tmp", path);
        }
    }

    public static void Remove(string key)
    {
        lock (Gate)
        {
            try { File.Delete(PathOf(key)); File.Delete(PathOf(key) + ".bad"); } catch { }
        }
    }

    /// <summary>Every stored key starting with <paramref name="prefix"/> (file-name form), or only those not written for <paramref name="days"/>.</summary>
    public static void RemovePrefix(string prefix, int days = 0)
    {
        lock (Gate)
        {
            if (!Directory.Exists(Root)) return;
            var safe = Path.GetFileNameWithoutExtension(PathOf(prefix));
            foreach (var file in Directory.GetFiles(Root, safe + "*.json"))
            {
                try { if (days == 0 || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(days)) File.Delete(file); } catch { }
            }
        }
    }

    // ── Per profile ─────────────────────────────────────────────────────────
    // What a viewer accumulates — history, lists, searches — is namespaced by profile, as the
    // phone's and TV's Kv is; the first profile keeps the bare keys, so a library from before
    // profiles is still there. The guest writes to memory only and is forgotten on exit.

    static string profile = "";
    static bool guest;
    static readonly Dictionary<string, string> Memory = new();

    public static void UseProfile(string id, bool isGuest)
    {
        lock (Gate)
        {
            profile = id;
            guest = isGuest;
            if (isGuest) Memory.Clear();
        }
    }

    static string Own(string key) => profile.Length > 0 ? $"{key}@{profile}" : key;

    /// <summary>The first profile, which has what was here before profiles.</summary>
    public static bool OnBareKeys => profile.Length == 0;

    public static T LoadOwn<T>(string key, T fallback)
    {
        if (!guest) return Load(Own(key), fallback);
        lock (Gate)
        {
            try { return Memory.TryGetValue(Own(key), out var json) ? JsonSerializer.Deserialize<T>(json, Json) ?? fallback : fallback; }
            catch { return fallback; }
        }
    }

    public static void SaveOwn<T>(string key, T value)
    {
        if (!guest)
        {
            Save(Own(key), value);
            return;
        }
        lock (Gate) Memory[Own(key)] = JsonSerializer.Serialize(value, Json);
    }

    public static void RemoveOwn(string key)
    {
        if (!guest)
        {
            Remove(Own(key));
            return;
        }
        lock (Gate) Memory.Remove(Own(key));
    }

    /// <summary><see cref="LoadOwn"/> for the profile <paramref name="id"/>, in use or not. A guest who has left kept nothing.</summary>
    public static T LoadOf<T>(string id, string key, T fallback)
    {
        lock (Gate) return id == profile ? LoadOwn(key, fallback) : id == Profiles.Guest.Id ? fallback : Load(id.Length > 0 ? $"{key}@{id}" : key, fallback);
    }

    public static void SaveOf<T>(string id, string key, T value)
    {
        lock (Gate)
        {
            if (id == profile) SaveOwn(key, value);
            else if (id != Profiles.Guest.Id) Save(id.Length > 0 ? $"{key}@{id}" : key, value);
        }
    }

    /// <summary>
    /// Every key kept with <see cref="SaveOwn"/>. The first profile's are bare, side by side with the whole app's
    /// (settings, profiles, downloads, caches), so wiping it goes by name: a new per-profile key belongs here too.
    /// </summary>
    static readonly string[] OwnKeys =
    {
        "torrent-history", "saved", "searches", "episodes", "genres", "marked-watched", "watch-log",
        "homeOrder", "homeHidden", "home-taste", "inbox", "inbox-read", "alerted-counts", "aired-counts",
        "stremio-list-sent", "stremio-addon-changes", "stremio-later", "stremio-queue", "nuvio-queue",
        "simkl-queue", "simkl-library", "simkl-activities", "mdblist-queue", "mdblist-library", "mdblist-activities",
        "anilist-queue", "anilist-library", "anilist-caught-up", "pin-tries",
    };

    /// <summary>Everything a deleted profile kept ("key@id", which is "key_id" on disk).</summary>
    public static void WipeProfile(string id)
    {
        lock (Gate)
        {
            if (!Directory.Exists(Root)) return;
            if (id.Length == 0)
            {
                foreach (var key in OwnKeys) Remove(key);
                // Said to be none, not absent: absent, the first profile takes the settings' list from before profiles.
                Save("genres", new List<string>());
                return;
            }
            foreach (var file in Directory.GetFiles(Root, $"*_{id}.json*"))
            {
                try { File.Delete(file); } catch { }
            }
        }
    }

    public static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
