using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Watchly.Core;

/// <summary>
/// Moving about in a .ts or .m2ts (broadcasts, and the films on a Blu-ray). Nothing in such a file says how long it runs,
/// and over http libVLC says 0 and takes no jump to a time: a skip did nothing. The clock stamped into the stream is read
/// at both ends instead, and jumps go by how far into the file they are. The phone and TV do the same (TsLength.kt, VlcView.kt).
/// </summary>
sealed class TsJumps(Action<float> setPosition)
{
    /// <summary>A jump that lands further off than this is put right, once: each may wait for a piece to download.</summary>
    const long MissMs = 15_000;

    /// <summary>In ms; 0 for any other file, or one that can't be told: then libVLC is left to it.</summary>
    public long Length { get; set; }

    /// <summary>The last time heard and how far into the file that was, kept when it is opened again.</summary>
    long atMs;
    double atSpot, heardSpot;
    /// <summary>Where it is to be, until it is there; <see cref="asked"/> once libVLC was told.</summary>
    long goal;
    bool asked;
    /// <summary>Where the last jump was meant to land, until checked against the first time heard there.</summary>
    long meant;
    bool corrected;

    /// <summary>Opened, to play from <paramref name="ms"/>: libVLC begins such a file at its beginning whatever it is asked.</summary>
    public void Opened(long ms) => (goal, asked, meant, corrected) = (Length > 0 ? ms : 0, false, 0, false);

    public void Seek(long ms)
    {
        corrected = false;
        if (goal > 0 && !asked) goal = Math.Max(1, ms);
        else Jump(ms);
    }

    public void Position(float spot) => heardSpot = spot;

    public void Buffered(float percent)
    {
        // There: the times from here on are the new spot's.
        if (asked && percent >= 100) (asked, meant, goal) = (false, goal, 0);
    }

    /// <summary>A time libVLC gave: false while it is still on its way somewhere, when that time is no use.</summary>
    public bool Time(long ms)
    {
        if (Length <= 0) return true;
        if (goal > 0)
        {
            // Only now: told before its clock has begun, libVLC counts the time from where it lands.
            if (!asked && ms > 0) Jump(goal);
            return false;
        }
        (atMs, atSpot) = (ms, heardSpot);
        var to = meant;
        meant = 0;
        if (to <= 0 || corrected || Math.Abs(ms - to) <= MissMs) return true;
        corrected = true;
        Jump(to);
        return false;
    }

    void Jump(long ms)
    {
        // 0 is "not jumping".
        (goal, asked) = (Math.Max(1, ms), true);
        setPosition(Spot(ms, atMs, atSpot, Length));
    }

    /// <summary>
    /// Where in the file, 0 to 1, <paramref name="ms"/> is. Measured from the spot playing now, not from the start: a film's
    /// quiet and busy parts take different room, and a skip of 10 seconds landed minutes away.
    /// </summary>
    internal static float Spot(long ms, long atMs, double atSpot, long length)
    {
        var spot = atMs < 1 || atMs >= length || atSpot is <= 0 or >= 1 ? (double)ms / length
            : ms < atMs ? atSpot * ms / atMs
            : atSpot + (1 - atSpot) * (ms - atMs) / (length - atMs);
        return (float)Math.Clamp(spot, 0, 0.999);
    }

    public static bool Needed(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
        && System.IO.Path.GetExtension(u.AbsolutePath).ToLowerInvariant() is ".ts" or ".m2ts" or ".mts" or ".m2t";

    /// <summary>Stamps are a tenth of a second apart at most: 2MB at a disc's full speed. Of the end, less is asked for first, as it may have to be downloaded.</summary>
    const int Head = 2 * 1024 * 1024;
    static readonly int[] Tails = { 256 * 1024, Head };

    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>The running time of the file at <paramref name="url"/> in ms, or 0 if it can't be told (a live channel has no end to read).</summary>
    public static async Task<long> LengthOf(string url, IReadOnlyDictionary<string, string>? headers)
    {
        long size = 0;
        async Task<byte[]> Part(long from, long to)
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, url);
            foreach (var (k, v) in headers ?? new Dictionary<string, string>()) ask.Headers.TryAddWithoutValidation(k, v);
            ask.Headers.Range = new RangeHeaderValue(from, to);
            // Headers first: a channel that ignores the range would never finish.
            using var answer = await Client.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (answer.StatusCode != HttpStatusCode.PartialContent) return Array.Empty<byte>();
            size = answer.Content.Headers.ContentRange?.Length ?? 0;
            using var limit = new CancellationTokenSource(Client.Timeout);
            return await answer.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
        }
        try
        {
            if (Stamp(await Part(0, Head - 1).ConfigureAwait(false)) is not { } first || size <= Head) return 0;
            foreach (var tail in Tails)
                if (Stamp(await Part(size - tail, size - 1).ConfigureAwait(false), last: true, first.Pid) is { } end)
                    // 33 bits, at 90 a millisecond, and it goes round to 0.
                    return ((end.Clock - first.Clock) & ((1L << 33) - 1)) / 90;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.IO.IOException)
        {
            Log.Warn("player", $"no length for {url}: {e.Message}");
        }
        return 0;
    }

    /// <summary>The first clock stamp in <paramref name="b"/>, or the last; only <paramref name="pid"/>'s own if given, as each programme in a broadcast has its own clock.</summary>
    internal static (int Pid, long Clock)? Stamp(byte[] b, bool last = false, int? pid = null)
    {
        // A disc puts 4 bytes before each packet of 188. The cut can fall anywhere, so find where packets begin.
        foreach (var size in new[] { 188, 192 })
        {
            if (b.Length < size * 9) return null;
            var start = Enumerable.Range(0, size).FirstOrDefault(o => Enumerable.Range(0, 8).All(i => b[o + i * size] == 0x47), -1);
            if (start < 0) continue;
            var count = (b.Length - 188 - start) / size + 1;
            for (var n = 0; n < count; n++)
            {
                var p = start + (last ? count - 1 - n : n) * size;
                if (b[p] != 0x47 || (b[p + 3] & 0x20) == 0 || b[p + 4] < 7 || (b[p + 5] & 0x10) == 0) continue;
                var of = (b[p + 1] & 0x1f) << 8 | b[p + 2];
                if (pid is not null && of != pid) continue;
                return (of, (long)b[p + 6] << 25 | (long)b[p + 7] << 17 | (long)b[p + 8] << 9 | (long)b[p + 9] << 1 | (long)b[p + 10] >> 7);
            }
        }
        return null;
    }
}
