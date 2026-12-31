namespace Watchly.Core;

/// <summary>What each version brings, shown once after an update (the phone's WhatsNew.kt). Shared by Windows, Linux and Mac.</summary>
public static class WhatsNew
{
    public sealed record Feature(string Icon, string Title, string Text);

    /// <summary>A version with nothing here shows nothing: add its notes when it ships.</summary>
    static readonly Dictionary<string, List<Feature>> Notes = new()
    {
        ["2.6.0"] = new()
        {
            new("server", "Your own media server", "Sign in to Jellyfin, Emby or Plex in Settings and play what's on it."),
            new("search", "Search to look around in", "What's popular now, networks, studios and genres, before you type anything."),
            new("sliders", "Your kind of sources", "Leave out qualities you never want, or files that are too big, in Settings → Streaming."),
            new("skip-forward", "The next episode matches", "It plays in the same quality and language as the one before."),
            new("calendar", "Calendar", "What comes out this month, from the button in your Library."),
            new("volume", "Sound your way", "Night mode for quiet evenings, and an equalizer under Settings → Experimental."),
        },
        ["2.5.1"] = new()
        {
            new("play", "Steadier playback", "Fewer crashes when you leave one film and start another, and a slow torrent no longer takes over from it."),
            new("download", "Downloads carry on", "A download started from the player goes on after a restart, and one that can't be copied is kept to try again."),
            new("link", "Accounts in step", "Changing addons keeps the others on your Stremio account."),
            new("lock", "Safer profiles", "Deleting a profile asks first, and a locked one needs its PIN to be changed."),
            OperatingSystem.IsWindows()
                ? new("monitor", "Mini player", "It can be dragged anywhere, also when Watchly was maximised.")
                : new("languages", "Your language", "The App language setting works, and follows your computer's own language."),
        },
    };

    public static List<Feature> Now => Notes.GetValueOrDefault(Updates.Version) ?? new();

    /// <summary>The version last shown here, or recorded on a fresh install, which has the tour instead.</summary>
    const string Key = "whats-new";

    /// <summary>To be shown now: after an update, until <see cref="Seen"/>.</summary>
    public static bool Due(bool freshInstall)
    {
        if (!freshInstall && Now.Count > 0) return Store.Load<string?>(Key, null) != Updates.Version;
        Seen();
        return false;
    }

    public static void Seen() => Store.Save(Key, Updates.Version);
}
