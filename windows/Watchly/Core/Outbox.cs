using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace Watchly.Core;

/// <summary>
/// core Outbox: what an account hasn't been told yet, per profile and on disk under <paramref name="key"/> — a title
/// taken off My List or unticked with no network was never sent, and the next pull put it back. Sent in order by
/// <paramref name="send"/>, which gets the change and whose it is.
/// </summary>
sealed class Outbox(string key, Func<JsonObject, string, Task> send)
{
    readonly SemaphoreSlim turn = new(1, 1);
    readonly object changing = new();
    int refusals;

    List<string> Rows(string owner) => Store.LoadOf(owner, key, new List<string>());

    void Change(string owner, Func<List<string>, IEnumerable<string>> next)
    {
        lock (changing)
        {
            var rows = Rows(owner);
            var then = next(rows).ToList();
            // Nothing before or after: no file left for a profile that was just deleted.
            if (rows.Count + then.Count > 0) Store.SaveOf(owner, key, then);
        }
    }

    public void Add(string owner, JsonObject row) => Change(owner, rows => rows.Append(row.ToJsonString()));

    public void Clear(string owner) => Change(owner, _ => Array.Empty<string>());

    /// <summary>Throws when the service can't be reached or is busy: the rest waits for the next time.</summary>
    public async Task Flush(string owner)
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            while (Rows(owner).FirstOrDefault() is { } row)
            {
                try { await send((JsonObject)JsonNode.Parse(row)!, owner).ConfigureAwait(false); }
                // A change it can't take must not hold back the others for good: refused, or five times an error of its own.
                catch (HttpRequestException e) when (Refused(e.StatusCode) || ((int?)e.StatusCode >= 500 && ++refusals >= 5))
                {
                    Log.Warn(key, $"dropped a change it refused: {(int)e.StatusCode!}");
                }
                refusals = 0;
                // Cleared meanwhile, by a sign-out: nothing to drop.
                Change(owner, rows => rows.Skip(1));
            }
        }
        finally { turn.Release(); }
    }

    static bool Refused(HttpStatusCode? code) =>
        (int?)code is >= 400 and < 500 && code is not (HttpStatusCode.Unauthorized or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests);
}
