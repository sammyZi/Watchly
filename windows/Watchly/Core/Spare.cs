using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;

namespace Watchly.Core;

/// <summary>
/// The phone's Spare.kt: what a title's page shows, from Watchly's own copy (party/cache.js) when this network won't have
/// the service it comes from. Some providers cut a connection as soon as it names TMDB, others are refused for the many
/// behind their address. The service is always asked first; one that refused is asked for through the copy for a while
/// after (<see cref="Refused"/>), on that network alone.
///
/// Nothing our server does may be felt. When it is down, slow, out of its day's requests or answering nonsense, nothing is
/// asked of it for a while (<see cref="Failed"/>), and everything is as it would be without this.
/// </summary>
sealed class Spare(Func<string> server, Func<string> network, Func<long> now, string slot) : DelegatingHandler
{
    /// <summary>The hosts cache.js knows; its list of paths is the narrower one.</summary>
    static readonly HashSet<string> Details = new(StringComparer.OrdinalIgnoreCase)
    {
        "v3-cinemeta.strem.io", "cinemeta-catalogs.strem.io", "anime-kitsu.strem.fun", "api.themoviedb.org", "api.tmdb.org",
        "api.tiffara.com", "api.tvmaze.com", "en.wikipedia.org",
    };
    static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase)
    {
        "images.metahub.space", "episodes.metahub.space", "image.tmdb.org", "static.tvmaze.com",
        "upload.wikimedia.org", "thumb.wikimedia.org",
    };
    public static bool Knows(string host) => Details.Contains(host) || Pictures.Contains(host);

    /// <summary>Calibration knobs: how long before the service itself, and our server, are tried again.</summary>
    public const long WhileMs = 10 * 60_000L, DayMs = 24 * 3600_000L, AwayMs = 60_000L, OfflineMs = 10_000L;
    public static readonly int[] AwaySteps = { 1, 5, 25, 60 };
    /// <summary>Together inside the 15 s a request gets (<see cref="Net.Send"/>).</summary>
    const int DirectWaitMs = 8_000, CopyWaitMs = 12_000;

    /// <summary><paramref name="Silent"/>: it gave no answer at all, rather than a refusal.</summary>
    public sealed record Refusal(long Until, bool Silent);

    /// <summary>By "network host". Kept on disk, so a restart doesn't wait on a blocked service again.</summary>
    readonly ConcurrentDictionary<string, Refusal> refusing = new(Store.Load(slot, new Dictionary<string, Refusal>()));
    readonly object gate = new();
    long away;
    int failures;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage asked, CancellationToken ct)
    {
        var at = asked.RequestUri!;
        if (asked.Method != HttpMethod.Get || !Knows(at.Host) || server() is not { Length: > 0 } ours) return await base.SendAsync(asked, ct).ConfigureAwait(false);
        var key = $"{network()} {at.Host}";
        var refused = refusing.TryGetValue(key, out var was) && now() < was.Until;
        if (refused && await FromCopy(ours, asked, ct).ConfigureAwait(false) is { } known) return known;

        HttpResponseMessage? answer = null;
        ExceptionDispatchInfo? failure = null;
        // No shorter wait when there is nothing to turn to after it.
        var spare = !refused && now() >= Interlocked.Read(ref away);
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            if (spare) limit.CancelAfter(DirectWaitMs);
            try { answer = await Net.Again(at.Host, () => base.SendAsync(asked, limit.Token)).ConfigureAwait(false); }
            // Scrolled off, or the page left: nothing was refused.
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or IOException) { failure = ExceptionDispatchInfo.Capture(e); }
        }
        if (answer is not null && (int)answer.StatusCode is not (403 or 429 or 451 or 502 or 503))
        {
            if (refusing.TryRemove(key, out _)) Keep();
            return answer;
        }
        if (spare && await FromCopy(ours, asked, ct).ConfigureAwait(false) is { } kept)
        {
            Refused(key, silent: answer is null);
            answer?.Dispose();
            return kept;
        }
        failure?.Throw();
        return answer!;
    }

    /// <summary>Ten minutes; a day when, those over, it still gives no answer at all.</summary>
    void Refused(string key, bool silent)
    {
        lock (gate)
        {
            var had = refusing.GetValueOrDefault(key);
            // The rest of a page's requests, sent before the first of them was refused.
            if (had is not null && now() < had.Until) return;
            refusing[key] = new(now() + (silent && had is { Silent: true } ? DayMs : WhileMs), silent);
        }
        Keep();
    }

    void Keep()
    {
        try { lock (gate) Store.Save(slot, new Dictionary<string, Refusal>(refusing)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The copy's answer, a title or picture there is none of (404) too; null when it has nothing. Read to its end here:
    /// one that breaks off half way is no answer.
    /// </summary>
    async Task<HttpResponseMessage?> FromCopy(string ours, HttpRequestMessage asked, CancellationToken ct)
    {
        if (now() < Interlocked.Read(ref away)) return null;
        var at = asked.RequestUri!;
        // TMDB is kept there under the name the phone knows it by.
        var host = at.Host == "api.themoviedb.org" ? "api.tmdb.org" : at.Host;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CopyWaitMs);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ours}/cache/{host}{at.PathAndQuery}");
            request.Headers.Add("x-watchly-wait", "1");
            foreach (var agent in asked.Headers.UserAgent) request.Headers.UserAgent.Add(agent);
            var res = await base.SendAsync(request, limit.Token).ConfigureAwait(false);
            var body = await res.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            if (!res.Headers.Contains("x-watchly-cache"))
            {
                // Cloudflare's error 1027: the free plan's requests are used up until midnight, UTC.
                Failed(allDay: (int)res.StatusCode >= 400 && System.Text.Encoding.UTF8.GetString(body).Contains("1027"));
                res.Dispose();
                return null;
            }
            lock (gate) failures = 0;
            var good = res.StatusCode == HttpStatusCode.OK && body.Length > 0 && (Pictures.Contains(at.Host) || KeptAnswers.LooksJson(System.Text.Encoding.UTF8.GetString(body)));
            if (!good && res.StatusCode != HttpStatusCode.NotFound) { res.Dispose(); return null; }
            var whole = new ByteArrayContent(body);
            whole.Headers.ContentType = res.Content.Headers.ContentType;
            res.Content = whole;
            res.RequestMessage = asked;
            return res;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Failed(offline: network() == "none" || Unreachable(e));
            return null;
        }
    }

    /// <summary>No name looked up, or no way out: this PC's connection, which says nothing about our server.</summary>
    static bool Unreachable(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData or SocketError.NetworkUnreachable or SocketError.NetworkDown }) return true;
        return false;
    }

    /// <summary>
    /// Left alone for a minute, then five, then twenty-five, then an hour at a time; <paramref name="allDay"/> until its
    /// day starts anew. Being <paramref name="offline"/> passes sooner.
    /// </summary>
    void Failed(bool allDay = false, bool offline = false)
    {
        lock (gate)
        {
            var t = now();
            // The rest of a page's requests, sent before the first of them failed.
            if (t < away) return;
            Interlocked.Exchange(ref away, offline ? t + OfflineMs : allDay ? (t / DayMs + 1) * DayMs : t + AwayMs * AwaySteps[Math.Min(failures++, AwaySteps.Length - 1)]);
        }
    }

    static Tuple<long, string>? lastNetwork;

    /// <summary>
    /// The network this PC is on, as a hash of its gateways and DNS servers: no address is written down.
    /// ponytail: two homes with the same router address and no other DNS are one network; its MAC address would tell them apart.
    /// </summary>
    public static string Network()
    {
        // A page asks for dozens of pictures; a new network is noticed in a few seconds.
        if (lastNetwork is { } last && Environment.TickCount64 - last.Item1 < 5_000) return last.Item2;
        string id;
        try
        {
            var addresses = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties()).SelectMany(p => p.GatewayAddresses.Select(g => g.Address).Concat(p.DnsAddresses))
                .Select(a => a.ToString()).Distinct().Order(StringComparer.Ordinal).ToList();
            id = addresses.Count == 0 ? "none" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join(" ", addresses))))[..16];
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException or IOException) { id = "any"; }
        lastNetwork = new(Environment.TickCount64, id);
        return id;
    }
}

/// <summary>
/// TMDB's answers on this PC, as they came, a file each (the phone's Kv.kept). A title's page opened once is there again at
/// once, and on a network that won't have it.
/// </summary>
static class KeptAnswers
{
    static readonly string Dir = Path.Combine(Paths.LocalRoot, "details");
    const long Most = 100_000_000;
    static readonly TimeSpan Fresh = TimeSpan.FromDays(1), Longest = TimeSpan.FromDays(180);

    static readonly Lazy<Task> Tidied = new(() => Task.Run(() =>
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var file in TooMuch(new DirectoryInfo(Dir).GetFiles().Select(f => (f, f.LastWriteTimeUtc, f.Length)), DateTime.UtcNow))
                try { file.Delete(); } catch { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }));

    /// <summary>Which go: older than six months, by TMDB's terms, or the oldest past <paramref name="most"/> bytes.</summary>
    internal static List<T> TooMuch<T>(IEnumerable<(T File, DateTime At, long Size)> files, DateTime now, long most = Most)
    {
        long total = 0;
        return files.OrderByDescending(f => f.At).Where(f => (total += f.Size) > most || now - f.At > Longest).Select(f => f.File).ToList();
    }

    internal static string PathOf(string key) => Path.Combine(Dir, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key))));

    /// <summary>What was kept, however old, and whether that is less than a day; null when nothing was.</summary>
    public static (string Text, bool Fresh)? Peek(string key)
    {
        _ = Tidied.Value;
        try
        {
            var file = PathOf(key);
            return File.Exists(file) ? (File.ReadAllText(file), DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < Fresh) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>From the file while that is less than a day old, and from an older one when <paramref name="fetch"/> can't get it.</summary>
    public static async Task<string> Get(string key, Func<Task<string>> fetch)
    {
        var had = await Task.Run(() => Peek(key)).ConfigureAwait(false);
        if (had is { Fresh: true } kept) return kept.Text;
        try
        {
            var text = await fetch().ConfigureAwait(false);
            // Some other page in its place is not kept, or it would be the answer for a day.
            if (LooksJson(text)) await Task.Run(() => Put(key, text)).ConfigureAwait(false);
            return text;
        }
        catch (Exception) when (had is not null) { return had.Value.Text; }
    }

    static void Put(string key, string text)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            // A name of its own: two asking for one title at once wrote over each other's half-written file.
            var part = $"{PathOf(key)}.{Guid.NewGuid():N}.part";
            File.WriteAllText(part, text);
            File.Move(part, PathOf(key), true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void Clear()
    {
        try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>By its ends.</summary>
    public static bool LooksJson(string s) => s.AsSpan().Trim() is { Length: > 1 } t && t[0] is '{' or '[' && s.AsSpan().TrimEnd()[^1] is '}' or ']';
}
