using System.Net.Http;
using System.Text.Json.Nodes;

namespace Watchly.Core;

/// <summary>
/// tv/core DailyCount.kt on a PC: once a day the app says its name and version to the project's own server
/// (party/count.js), which adds one to a total. No id goes with it, and nothing about what is watched.
/// Off in Settings → Privacy policy.
/// </summary>
public static class DailyCount
{
    /// <summary>The day last counted, as 2026-12-24. Blank: used before there was a count, so not a new device.</summary>
    const string LastKey = "count-last";
    const string OffKey = "count-off";

    static int sending;

    public static bool On
    {
        get => !Store.Load(OffKey, false);
        set => Store.Save(OffKey, !value);
    }

    /// <summary>This PC had Watchly before it first counted: called when changed terms are accepted.</summary>
    public static void NotNew()
    {
        if (Store.Load<string?>(LastKey, null) is null) Store.Save(LastKey, "");
    }

    /// <summary>Each time the window comes to the front, after the terms: it can stay open for weeks.</summary>
    public static void Send()
    {
#if !DEBUG
        // ponytail: the Mac app isn't counted: the privacy policy and party/count.js don't name it yet. Add it to both first.
        if (!On || !Party.Enabled || OperatingSystem.IsMacOS()) return;
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var body = Body(OperatingSystem.IsWindows() ? "windows" : "linux", Updates.Version, Store.Load<string?>(LastKey, null), today);
        if (body is null || Interlocked.Exchange(ref sending, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
                using var res = await Net.Http.PostAsync(Party.Server + "/ping", content, limit.Token).ConfigureAwait(false);
                res.EnsureSuccessStatusCode();
                Store.Save(LastKey, today);
            }
            // Not counted (offline, server down): the next time the window is used tries again.
            catch (Exception e)
            {
                Log.Warn("count", e.Message);
            }
            finally
            {
                Interlocked.Exchange(ref sending, 0);
            }
        });
#endif
    }

    /// <summary>Null when <paramref name="today"/> is already counted.</summary>
    public static JsonObject? Body(string app, string version, string? last, string today) => last == today ? null : new JsonObject
    {
        ["app"] = app,
        ["v"] = version,
        ["month"] = last is not { Length: >= 7 } || last[..7] != today[..7],
        ["first"] = last is null,
    };
}
