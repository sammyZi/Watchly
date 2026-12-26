using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Jint;
using Jint.Native;
using Jint.Runtime.Interop;

namespace Watchly.Core;

/// <summary>
/// Runs one Nuvio plugin: somebody's JavaScript, alone in an engine of its own that is thrown away after (tv/core
/// PluginRuntime.kt, on Jint rather than QuickJS). It has the language, and what tv/core's plugins/world.js adds through
/// the functions here: the web, HTML parsing and a console. No files, nothing of the app's, no .NET, and no address on
/// the home network.
///
/// After NuvioMobile's and NuvioTV's plugin runtimes (https://github.com/NuvioMedia, GPL-3.0), which plugins are written for.
/// </summary>
static class PluginRuntime
{
    const long Memory = 256L * 1024 * 1024;
    const int BodyMax = 2 * 1024 * 1024, DocsMax = 8, StackBytes = 16 * 1024 * 1024;
    const string Browser = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    const RegexOptions I = RegexOptions.IgnoreCase;

    /// <summary>This many plugins at once, on threads below the window's own.</summary>
    static readonly SemaphoreSlim Turns = new(4);

    static string Resource(string name)
    {
        using var s = new StreamReader(typeof(PluginRuntime).Assembly.GetManifestResourceStream($"plugins/{name}")!);
        return s.ReadToEnd();
    }

    static readonly Lazy<string> World = new(() => Resource("world.js")), Crypto = new(() => Resource("crypto-js.js"));

    /// <summary>
    /// What <paramref name="code"/>'s getStreams answers, as it is; throws what it threw. <paramref name="ct"/> stops it
    /// wherever it is, an endless loop too: how long it may take is the caller's to say.
    /// </summary>
    public static async Task<JsonArray> Streams(string name, string code, int tmdb, (int Season, int Number)? ep, CancellationToken ct)
    {
        await Turns.WaitAsync(ct).ConfigureAwait(false);
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Its timers and slower requests may still be going when it has answered: they stop with it.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = stop.Token;
        new Thread(() =>
        {
            try
            {
                Run(name, code, JsonSerializer.Serialize(new object?[] { tmdb.ToString(), ep is null ? "movie" : "tv", ep?.Season, ep?.Number }), answer, token);
                answer.TrySetException(new InvalidOperationException($"{name} gave no answer"));
            }
            catch (Exception e) { answer.TrySetException(e); }
            finally { Turns.Release(); }
        }, StackBytes) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "plugin" }.Start();
        try { return JsonNode.Parse(await answer.Task.WaitAsync(ct).ConfigureAwait(false)) as JsonArray ?? throw new JsonException($"{name} answered no list"); }
        finally { stop.Cancel(); }
    }

    /// <summary>Asked between a script's steps, and no script can catch what it throws.</summary>
    sealed class Limits(CancellationToken stop) : Constraint
    {
        const long LookEvery = 32L * 1024 * 1024;
        readonly long start = GC.GetTotalMemory(false);
        long looked = GC.GetAllocatedBytesForCurrentThread();

        public override void Reset() { }

        public override void Check()
        {
            stop.ThrowIfCancellationRequested();
            var made = GC.GetAllocatedBytesForCurrentThread();
            if (made - looked < LookEvery) return;
            looked = made;
            // ponytail: .NET doesn't say whose memory is whose, so this is the app's growth since the plugin began; a plugin
            // that runs while the window fills with pictures could be stopped for them. A process of its own if one ever is.
            if (GC.GetTotalMemory(false) - start > Memory && GC.GetTotalMemory(true) - start > Memory) throw new InsufficientMemoryException("Too much memory");
        }
    }

    static void Run(string name, string code, string args, TaskCompletionSource<string> answer, CancellationToken stop)
    {
        using var engine = new Jint.Engine(o =>
        {
            o.Constraint(new Limits(stop));
            o.LimitRecursion(1000);
            o.Constraints.MaxArraySize = 10_000_000;
            o.Constraints.RegexTimeout = TimeSpan.FromSeconds(5);
            o.Json.MaxParseDepth = 500;
        });
        // ponytail: Jint writes JSON by recursion with no floor, so a list nested some 40,000 deep, which only a hostile
        // script makes, overflows the stack and takes the app with it. A process of its own is the cure if one turns up.
        // An engine is one thread's: what finishes elsewhere waits here for its turn.
        var ready = new BlockingCollection<Action>();
        var going = 0;

        void Give(string f, Func<string[], JsValue> act) =>
            engine.SetValue(f, new ClrFunction(engine, f, (_, a) => act(a.Select(v => v.IsUndefined() || v.IsNull() ? "" : v.ToString()).ToArray())));
        void Later(string f, Func<string[], Task<JsValue>> act) => Give(f, a =>
        {
            var promise = engine.Advanced.RegisterPromise();
            going++;
            _ = Task.Run(async () =>
            {
                var got = await act(a).ConfigureAwait(false);
                ready.Add(() => { going--; promise.Resolve(got); });
            }, stop);
            return promise.Promise;
        });

        foreach (var level in new[] { "log", "info", "debug", "warn", "error" })
            Give($"__{level}", a =>
            {
                var said = string.Join(' ', a);
                Log.Info("plugins", $"{name}: {said[..Math.Min(500, said.Length)]}");
                return JsValue.Undefined;
            });
        Give("__answer", a => { answer.TrySetResult(At(a, 0)); return JsValue.Undefined; });
        Give("__fail", a => { answer.TrySetException(new InvalidOperationException(At(a, 0))); return JsValue.Undefined; });
        Later("__plugin_sleep", async a =>
        {
            await Task.Delay(double.TryParse(At(a, 0), System.Globalization.CultureInfo.InvariantCulture, out var ms) ? (int)Math.Clamp(ms, 0, 60_000) : 0, stop).ConfigureAwait(false);
            return JsValue.Undefined;
        });
        Later("__native_fetch", async a => await Fetch(At(a, 0), At(a, 1), At(a, 2), At(a, 3), At(a, 4), At(a, 5) != "false", stop).ConfigureAwait(false));
        Give("__parse_url", a => ParseUrl(At(a, 0)));
        Give("__crypto_utf8_to_hex", a => Convert.ToHexString(Encoding.UTF8.GetBytes(At(a, 0))).ToLowerInvariant());
        Give("__crypto_hex_to_utf8", a => Encoding.UTF8.GetString(Convert.FromHexString(At(a, 0))));
        var html = new Html();
        Give("__cheerio_load", a => html.Load(At(a, 0)));
        Give("__cheerio_select", a => html.Select(At(a, 0), html.Docs.GetValueOrDefault(At(a, 0)), At(a, 1)));
        Give("__cheerio_find", a => html.Select(At(a, 0), html.Found.GetValueOrDefault(At(a, 1)), At(a, 2)));
        Give("__cheerio_text", a => string.Join(" ", At(a, 1).Split(',').Select(id => html.Found.GetValueOrDefault(id)).OfType<IElement>().Select(Html.Text)));
        Give("__cheerio_html", a => (At(a, 1).Length == 0 ? html.Docs.GetValueOrDefault(At(a, 0))?.DocumentElement.OuterHtml : html.Found.GetValueOrDefault(At(a, 1))?.InnerHtml) ?? "");
        Give("__cheerio_inner_html", a => html.Found.GetValueOrDefault(At(a, 1))?.InnerHtml ?? "");
        Give("__cheerio_attr", a => html.Found.GetValueOrDefault(At(a, 1))?.GetAttribute(At(a, 2)) is { Length: > 0 } v ? v : "__UNDEFINED__");
        Give("__cheerio_next", a => html.Beside(At(a, 0), html.Found.GetValueOrDefault(At(a, 1))?.NextElementSibling));
        Give("__cheerio_prev", a => html.Beside(At(a, 0), html.Found.GetValueOrDefault(At(a, 1))?.PreviousElementSibling));

        engine.Execute($"var global = globalThis, window = globalThis, self = globalThis; var SCRAPER_ID = {JsonSerializer.Serialize(name)}, SCRAPER_SETTINGS = {{}}; var console = {{ log: __log, info: __info, debug: __debug, warn: __warn, error: __error }};");
        engine.Execute(World.Value);
        // Large, and most plugins do without it.
        if (code.Contains("crypto") || code.Contains("CryptoJS")) engine.Execute(Crypto.Value);
        engine.Execute($"var module = {{ exports: {{}} }}; var exports = module.exports;\n(function() {{\n{code}\n}})();");
        engine.Execute($$"""
            (async function() {
                try {
                    var getStreams = module.exports.getStreams || globalThis.getStreams;
                    if (!getStreams) throw new Error('No getStreams in this plugin');
                    var args = {{args}}.map(function(a) { return a === null ? undefined : a; });
                    __answer(JSON.stringify((await getStreams.apply(null, args)) || []));
                } catch (e) { __fail(String(e && e.message || e)); }
            })();
            """);
        while (!answer.Task.IsCompleted && going > 0)
        {
            ready.Take(stop)();
            engine.Advanced.ProcessTasks();
        }
    }

    static string At(string[] a, int i) => i < a.Length ? a[i] : "";

    // ── The web ─────────────────────────────────────────────────────────────

    /// <summary>The viewer's own network, or this computer: not a plugin's to reach.</summary>
    internal static bool IsHome(IPAddress a)
    {
        var b = a.GetAddressBytes();
        // An IPv4 address inside an IPv6 one, mapped (::ffff:0:0/96) or NAT64's (64:ff9b::/96), leads where the inner one does.
        if (a.IsIPv4MappedToIPv6 || (b.Length == 16 && b.AsSpan(0, 12).SequenceEqual(Nat64)))
        {
            b = b[12..];
            a = new IPAddress(b);
        }
        if (IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any) || a.IsIPv6LinkLocal || a.IsIPv6SiteLocal) return true;
        // 100.64.0.0/10 is a provider's or a VPN's own network. At home every IPv6 device has a public address: those are told by this computer's own.
        return b.Length == 16
            ? (b[0] & 0xfe) == 0xfc || OwnIPv6().Any(own => SamePrefix(b, own.Address.GetAddressBytes(), own.PrefixLength))
            : b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and < 128);
    }

    static readonly byte[] Nat64 = { 0, 0x64, 0xff, 0x9b, 0, 0, 0, 0, 0, 0, 0, 0 };

    static IEnumerable<UnicastIPAddressInformation> OwnIPv6() => NetworkInterface.GetAllNetworkInterfaces()
        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6);

    /// <summary>Alike for as long as <paramref name="length"/> says, but never by more than 64 bits: a temporary address is listed as a network of one (/128) while its neighbours share those 64.</summary>
    internal static bool SamePrefix(byte[] a, byte[] b, int length)
    {
        var bits = length is > 0 and < 64 ? length : 64;
        for (var i = 0; i < bits; i++)
            if (((a[i / 8] ^ b[i / 8]) & (0x80 >> (i % 8))) != 0) return false;
        return true;
    }

    /// <summary>A link that names the viewer's own network outright, which the player would open for a plugin. One that can't be read counts too.</summary>
    internal static bool LeadsHome(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) return true;
        // Uri has already turned 0x7f.1, 2130706433 and the like into a plain address.
        var host = uri.DnsSafeHost.TrimEnd('.').ToLowerInvariant();
        return host == "localhost" || host.EndsWith(".localhost") || host.EndsWith(".local") || (IPAddress.TryParse(host, out var a) && IsHome(a));
    }

    static HttpClient Client(bool follow) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = follow,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        // A plugin's cookies are its own to send; a shared jar would hand one's to another. A proxy would make the check below look at the proxy.
        UseCookies = false,
        UseProxy = false,
        // At the connection, so a name or a redirect that leads home is stopped too.
        ConnectCallback = async (context, ct) =>
        {
            var to = (await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false)).Where(a => !IsHome(a)).ToArray();
            if (to.Length == 0) throw new IOException("Not an address a plugin may ask");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(to, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    }) { Timeout = TimeSpan.FromSeconds(35) };

    static readonly Lazy<HttpClient> Following = new(() => Client(true)), Staying = new(() => Client(false));

    static async Task<string> Fetch(string url, string method, string headers, string kind, string body, bool follow, CancellationToken stop)
    {
        try
        {
            var given = JsonNode.Parse(headers) as JsonObject ?? new();
            // Accept-Encoding: only what the handler can unpack.
            var sent = given.Where(h => !h.Key.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase)).Select(h => (h.Key, Value: h.Value?.ToString() ?? "")).ToList();
            string? Header(string name) => sent.Where(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).FirstOrDefault();
            var verb = method.ToUpperInvariant();
            using var req = new HttpRequestMessage(new HttpMethod(verb), url);
            var bytes = kind switch { "base64" => Convert.FromBase64String(body), "text" => Encoding.UTF8.GetBytes(body), _ => null };
            if (verb is "POST" or "PUT" or "PATCH" || (bytes is not null && verb == "DELETE"))
            {
                req.Content = new ByteArrayContent(bytes ?? Array.Empty<byte>());
                req.Content.Headers.TryAddWithoutValidation("Content-Type", Header("Content-Type") ?? "application/x-www-form-urlencoded");
            }
            // A content header (Content-Length) is refused here, and is ours to say.
            foreach (var (k, v) in sent) req.Headers.TryAddWithoutValidation(k, v);
            if (Header("User-Agent") is null) req.Headers.TryAddWithoutValidation("User-Agent", Browser);
            using var res = await (follow ? Following : Staying).Value.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
            using var slow = CancellationTokenSource.CreateLinkedTokenSource(stop);
            slow.CancelAfter(TimeSpan.FromSeconds(20)); // the client's own limit ends with the headers
            await using var stream = await res.Content.ReadAsStreamAsync(slow.Token).ConfigureAwait(false);
            var got = new byte[BodyMax];
            var length = await stream.ReadAtLeastAsync(got, BodyMax, throwOnEndOfStream: false, slow.Token).ConfigureAwait(false);
            var charset = Encoding.UTF8;
            try { if (res.Content.Headers.ContentType?.CharSet?.Trim('"') is { Length: > 0 } c) charset = Encoding.GetEncoding(c); } catch (ArgumentException) { }
            var said = new JsonObject();
            foreach (var h in res.Headers.Concat(res.Content.Headers)) said[h.Key.ToLowerInvariant()] = string.Join(", ", h.Value);
            return new JsonObject
            {
                ["ok"] = res.IsSuccessStatusCode, ["status"] = (int)res.StatusCode, ["statusText"] = res.ReasonPhrase ?? "", ["url"] = res.RequestMessage?.RequestUri?.AbsoluteUri ?? url,
                ["body"] = charset.GetString(got, 0, length), ["bodyBase64"] = Convert.ToBase64String(got, 0, length), ["headers"] = said,
            }.ToJsonString();
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            return new JsonObject { ["ok"] = false, ["status"] = 0, ["statusText"] = e.Message, ["url"] = url, ["body"] = "", ["bodyBase64"] = "", ["headers"] = new JsonObject() }.ToJsonString();
        }
    }

    static string ParseUrl(string s)
    {
        // Asked for its "://": on Linux "/path" alone is an address too, a file's.
        var u = s.Contains("://") && Uri.TryCreate(s, UriKind.Absolute, out var at) ? at : null;
        var port = u is null || u.IsDefaultPort ? "" : u.Port.ToString();
        return new JsonObject
        {
            ["protocol"] = u is null ? "" : $"{u.Scheme}:", ["host"] = (u?.Host ?? "") + (port.Length == 0 ? "" : $":{port}"), ["hostname"] = u?.Host ?? "", ["port"] = port,
            ["pathname"] = u?.AbsolutePath is { Length: > 0 } p ? p : "/", ["search"] = u?.Query is { Length: > 1 } q ? q : "", ["hash"] = u?.Fragment is { Length: > 1 } f ? f : "",
        }.ToJsonString();
    }

    // ── HTML ────────────────────────────────────────────────────────────────

    /// <summary>The pages a plugin has open, and the elements it has picked out of them, by the ids its cheerio knows them by.</summary>
    sealed class Html
    {
        public readonly Dictionary<string, IHtmlDocument> Docs = new();
        public readonly Dictionary<string, IElement> Found = new();
        readonly Queue<string> order = new();
        int next;

        /// <summary>What ends a line of text: <c>&lt;td&gt;a&lt;/td&gt;&lt;td&gt;b&lt;/td&gt;</c> reads "a b", as in Nuvio's own parser.</summary>
        static readonly HashSet<string> Blocks = new(("html head body section nav aside header footer p h1 h2 h3 h4 h5 h6 ul ol pre div blockquote hr br address figure figcaption " +
            "form fieldset ins del dl dt dd li table caption thead tfoot tbody tr th td video audio canvas details summary menu article main center").Split(' '));

        public string Load(string html)
        {
            var id = $"d{next++}";
            Docs[id] = new HtmlParser().ParseDocument(html);
            order.Enqueue(id);
            if (order.Count <= DocsMax) return id;
            var old = order.Dequeue();
            Docs.Remove(old);
            foreach (var k in Found.Keys.Where(k => k.StartsWith($"{old}:", StringComparison.Ordinal)).ToList()) Found.Remove(k);
            return id;
        }

        string Keep(string doc, IElement e)
        {
            var id = $"{doc}:{next++}";
            Found[id] = e;
            return id;
        }

        public string Select(string doc, IParentNode? from, string selector)
        {
            // Plugins are written for jsoup's selectors: its :eq(n) counts among siblings, and one can start at a combinator.
            var css = Regex.Replace(selector.Trim(), @":eq\((\d+)\)", m => $":nth-child({int.Parse(m.Groups[1].Value) + 1})");
            css = Regex.Replace(css, @":contains\((?![""'])([^)]*)\)", m => $":contains(\"{m.Groups[1].Value.Replace("\"", "\\\"")}\")");
            if (css.Length > 0 && css[0] is '>' or '+' or '~') css = $":scope {css}";
            try { return JsonSerializer.Serialize((from?.QuerySelectorAll(css) ?? Enumerable.Empty<IElement>()).Select(e => Keep(doc, e))); }
            catch (DomException) { return "[]"; }
        }

        public string Beside(string doc, IElement? e) => e is null ? "__NONE__" : Keep(doc, e);

        public static string Text(IElement e)
        {
            static bool Breaks(INode? n) => n is IElement b && Blocks.Contains(b.LocalName);
            var text = new StringBuilder();
            foreach (var n in e.GetDescendants())
            {
                if (Breaks(n) || Breaks(n.PreviousSibling)) text.Append(' ');
                if (n is IText t && t.ParentElement?.LocalName is not ("script" or "style")) text.Append(t.Data);
            }
            return Regex.Replace(text.ToString(), @"\s+", " ").Trim();
        }
    }
}
