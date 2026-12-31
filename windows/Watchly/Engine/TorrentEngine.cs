using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using MonoTorrent;
using MonoTorrent.BEncoding;
using MonoTorrent.Client;
using MonoTorrent.PiecePicking;
using Watchly.Core;

namespace Watchly.Engine;

/// <summary>Swarm numbers for one torrent, the same shape the phone's native module reports.</summary>
public sealed record Progress(double Percent, double Speed, double UploadSpeed, int Seeds, int Peers, string State, bool Paused);

/// <summary>
/// The one MonoTorrent client for the whole app — streaming and downloads share
/// it, so a download already running can be watched without a second swarm.
///
/// Every torrent, watched or downloaded, has our own <see cref="BlockRequester"/> deciding what is fetched.
/// </summary>
public sealed class TorrentEngine
{
    static readonly string MetaDir = Path.Combine(Paths.EngineCache, "torrents");
    /// <summary>
    /// Made the first time something streams or downloads: making it binds the peer port, maps it on the
    /// router and starts DHT. As a plain static it was also made by closing the app — just to stop it again,
    /// network and all, for a session that never streamed.
    /// </summary>
    static readonly Lazy<TorrentEngine> made = new(() => new TorrentEngine());
    public static TorrentEngine Instance => made.Value;
    /// <summary>Made yet: what shutting down, or new speed limits, can leave alone if not.</summary>
    public static bool Started => made.IsValueCreated;

    readonly ClientEngine engine;

    /// <summary>
    /// The phone's start-up sweep: everything in the stream cache but the kept starts goes, and with it the fast-resume
    /// files of torrents no longer here. Only a clean close removed a stream's files, so a crash, a kill, an update's
    /// restart or a shutdown past its 3 s left gigabytes behind for good — the folder had to be emptied by hand — and
    /// their fast-resume still claimed pieces gone from the disk. A queued download's resume file stays, and its folder
    /// here too when it was started from the player (<see cref="DownloadJob.InCache"/>).
    /// </summary>
    static void SweepStreamCache()
    {
        StartKits.Prune();
        var jobs = Store.Load("torrent-active-download", new List<DownloadJob>());
        var kept = StartKits.Hashes();
        kept.UnionWith(jobs.Select(j => j.InCache).OfType<string>());
        // "Delete files after stopping" is off: what was watched stays, to watch again. Turned on again, the next launch clears it.
        if (!AppSettings.Load().RemoveFilesAfterStop && Directory.Exists(Paths.StreamCache))
            kept.UnionWith(Directory.EnumerateFileSystemEntries(Paths.StreamCache).Select(e => Path.GetFileName(e).ToLowerInvariant()));
        long freed = 0;
        var gone = 0;
        if (Directory.Exists(Paths.StreamCache))
            foreach (var entry in Directory.EnumerateFileSystemEntries(Paths.StreamCache))
            {
                var name = Path.GetFileName(entry).ToLowerInvariant();
                if (name == "starts.json" || kept.Contains(name)) continue;
                try
                {
                    if (Directory.Exists(entry))
                    {
                        freed += new DirectoryInfo(entry).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
                        Directory.Delete(entry, true);
                    }
                    else
                    {
                        freed += new FileInfo(entry).Length;
                        File.Delete(entry);
                    }
                    gone++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Log.Warn("stream", $"sweep: {name} stays ({e.Message})");
                }
            }

        var resumes = Path.Combine(Paths.EngineCache, "fastresume");
        var downloading = jobs.Select(j => TitleText.HashOf(j.Uri)?.ToLowerInvariant()).OfType<string>().ToHashSet();
        var stale = 0;
        if (Directory.Exists(resumes))
            foreach (var file in Directory.EnumerateFiles(resumes, "*.fresume"))
            {
                var hash = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                if (kept.Contains(hash) || downloading.Contains(hash)) continue;
                try { File.Delete(file); stale++; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        if (gone > 0 || stale > 0) Log.Stream($"sweep: {gone} left behind in the stream cache, {Format.Bytes(freed)} freed; {stale} stale fast-resume file(s)");
    }

    /// <summary>The DHT cache is read when the first torrent starts; adding one waits for it (briefly).</summary>
    readonly Task dhtSeeded;

    async Task DhtReady()
    {
        KeepDhtAlive();
        try { await dhtSeeded.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
    }

    TorrentEngine()
    {
        Directory.CreateDirectory(Paths.EngineCache);
        Directory.CreateDirectory(MetaDir);
        // Before any torrent is added: nothing of the stream cache's is in use yet.
        SweepStreamCache();
        var settings = new EngineSettingsBuilder
        {
            CacheDirectory = Paths.EngineCache,
            AllowPortForwarding = true,
            // Off: it broadcasts the hash of every torrent you watch to the whole local network
            // (office, hostel, café Wi-Fi), where anyone listening can see what it is.
            AllowLocalPeerDiscovery = false,
            AutoSaveLoadDhtCache = true,
            AutoSaveLoadFastResume = true,
            AutoSaveLoadMagnetLinkMetadata = true,
            FastResumeMode = FastResumeMode.BestEffort,
            // 128 MB RAM piece buffer for high-throughput streaming
            DiskCacheBytes = 128 * 1024 * 1024,
            UsePartialFiles = true,
            MaximumConnections = 600,
            MaximumHalfOpenConnections = Dials,
            // Two tries of a dial. Most addresses a tracker gives never answer, and each held its place for 6 s.
            ConnectionTimeout = TimeSpan.FromSeconds(4),
        };
        // One known port, so a router rule can forward it (random each launch otherwise).
        var port = PeerPort();
        settings.ListenEndPoints = new Dictionary<string, IPEndPoint>
        {
            ["ipv4"] = new(IPAddress.Any, port),
            ["ipv6"] = new(IPAddress.IPv6Any, port),
        };
        settings.DhtEndPoint = new IPEndPoint(IPAddress.Any, port);
        var app = AppSettings.Load();
        if (app.MaxDownloadKbps > 0) settings.MaximumDownloadRate = app.MaxDownloadKbps * 1024;
        if (app.MaxUploadKbps > 0) settings.MaximumUploadRate = app.MaxUploadKbps * 1024;
        dhtSeeded = Task.Run(SeedDhtNodes);
        engine = new ClientEngine(settings.ToSettings(), Factories.Default
            .WithTrackerCreator("udp", uri => new MonoTorrent.Trackers.Tracker(Udp(uri, AddressFamily.InterNetwork), Udp(uri, AddressFamily.InterNetworkV6)))
            .WithBlockCacheCreator((writer, capacity, policy, buffer) => new BlockCache(Factories.Default.CreateBlockCache(writer, capacity, policy, buffer)))
            // Three copies of a block at most: what MonoTorrent asks for to fetch a magnet's file list, and nothing else.
            .WithPieceRequesterCreator(s => s.MaximumDuplicateRequests == 3 ? new MetadataRequester() : Factories.Default.CreatePieceRequester(s)));
        // Kept starts unplayed too long, or past their cap, go — the fast-resume files beside them too.
        StartKits.ResumeFile = hex => { try { return engine.Settings.GetFastResumePath(InfoHashes.FromV1(InfoHash.FromHex(hex))); } catch { return null; } };
        _ = Task.Run(StartKits.Prune);
        HookDht();
        WatchNetwork();
        Log.Info("engine", $"ClientEngine initialized (DiskCache: 128MB, MaxConn: 600, HalfOpen: {Dials})");
    }

    /// <summary>
    /// Calibration knob: a tracker that hasn't answered is asked again after this. MonoTorrent waited 15 s, for the
    /// hello and again for the question: one lost packet, and its peers came 15-30 s into a start.
    /// </summary>
    static MonoTorrent.Connections.Tracker.UdpTrackerConnection Udp(Uri uri, AddressFamily family) => new(uri, family) { RetryDelay = TimeSpan.FromSeconds(3) };

    /// <summary>Calibration knobs: peers dialled at once, and that many more for the ones a file list's arrival dropped.</summary>
    const int Dials = 200, DialsAgain = 100;

    /// <summary>
    /// MonoTorrent closes every connection of a magnet when its file list is in, and puts those peers first in line to
    /// be dialled again — behind the dials already out, most to addresses that never answer: the film's first bytes
    /// came 6-12 s later. Room for them at once, until the old dials are over.
    /// </summary>
    async Task DialAgain()
    {
        try
        {
            await Change(s => s.MaximumHalfOpenConnections = Dials + DialsAgain);
            await Task.Delay(engine.Settings.ConnectionTimeout);
            await Change(s => s.MaximumHalfOpenConnections = Dials);
        }
        catch (Exception e) { Log.Warn("engine", $"dials: {e.Message}"); }
    }

    readonly SemaphoreSlim changing = new(1, 1);

    /// <summary>One setting changed, the rest as they are: two changes at once would each put back what the other changed.</summary>
    async Task Change(Action<EngineSettingsBuilder> to)
    {
        await changing.WaitAsync();
        try
        {
            var next = new EngineSettingsBuilder(engine.Settings);
            to(next);
            await engine.UpdateSettingsAsync(next.ToSettings());
        }
        finally { changing.Release(); }
    }

    /* ------------------------------------------------------------ network switches */

    /// <summary>Peers each torrent was connected to lately, and when last seen: handed back after a network switch.</summary>
    readonly Dictionary<TorrentManager, Dictionary<Uri, (PeerInfo Info, DateTime Seen)>> lately = new();
    string? networkSeen;
    CancellationTokenSource? networkSettle;

    /// <summary>
    /// Wi-Fi to Ethernet or a hotspot mid-film: every peer was talking to the old address and drops at once, and
    /// MonoTorrent dials each again straight away — on no network, so every dial fails, and a peer whose dial
    /// failed is forgotten for good. The film was left on what the trackers gave at their next announce, minutes
    /// on. The phone's fix, as MonoTorrent allows: once the new network answers, the peers of the last two
    /// minutes are handed back, the router mapping is made again, and trackers and DHT are asked for more.
    /// </summary>
    void WatchNetwork()
    {
        networkSeen = NetworkSignature();
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (_, _) =>
        {
            // A switch is a burst of these: act once it settles.
            var settle = new CancellationTokenSource();
            Interlocked.Exchange(ref networkSettle, settle)?.Cancel();
            _ = Task.Delay(1500, settle.Token).ContinueWith(t => { if (!t.IsCanceled) _ = OnNetworkChanged(); }, TaskScheduler.Default);
        };
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(5000);
                try { await NotePeers(); } catch { }
            }
        });
    }

    /// <summary>This machine's addresses on the networks that are up: a new one is a switch.</summary>
    static string NetworkSignature()
    {
        try
        {
            return string.Join(",", System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                    && n.NetworkInterfaceType is not System.Net.NetworkInformation.NetworkInterfaceType.Loopback and not System.Net.NetworkInformation.NetworkInterfaceType.Tunnel)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => a.Address))
                .Where(a => !a.IsIPv6LinkLocal)
                .Select(a => a.ToString())
                .OrderBy(a => a, StringComparer.Ordinal));
        }
        catch { return ""; }
    }

    async Task NotePeers()
    {
        var now = DateTime.UtcNow;
        var managers = engine.Torrents.ToList();
        foreach (var manager in managers)
        {
            var peers = await manager.GetPeersAsync();
            lock (lately)
            {
                if (!lately.TryGetValue(manager, out var known)) lately[manager] = known = new();
                foreach (var p in peers) known[p.Uri] = (new PeerInfo(p.Uri, p.PeerID, p.IsSeeder), now);
                // ponytail: two minutes back; a switch is over in seconds.
                foreach (var old in known.Where(k => now - k.Value.Seen > TimeSpan.FromMinutes(2)).Select(k => k.Key).ToList()) known.Remove(old);
            }
        }
        lock (lately)
            foreach (var gone in lately.Keys.Except(managers).ToList()) lately.Remove(gone);
    }

    async Task OnNetworkChanged()
    {
        var now = NetworkSignature();
        if (now == networkSeen) return;
        networkSeen = now;
        dhtRestarts = 0;
        // Offline: nothing to ask until a network comes.
        if (now.Length == 0 || engine.Torrents.Count == 0) return;
        Log.Torrent("network changed — mapping the port again, waiting for the new network to answer");
        try
        {
            if (engine.Settings.AllowPortForwarding)
            {
                await Change(s => s.AllowPortForwarding = false);
                await Change(s => s.AllowPortForwarding = true);
            }
        }
        catch (Exception e) { Log.Warn("torrent", $"port mapping after a switch failed: {e.Message}"); }

        // Asked before its DNS is up, every tracker fails and backs off (the phone sat on one peer for 25 s).
        // Calibration knob: 6 s, then ask anyway, as the phone does for a network that never says it works.
        var works = false;
        for (var i = 0; i < 6 && !works; i++)
        {
            try { works = (await Dns.GetHostAddressesAsync("tracker.opentrackr.org")).Length > 0; } catch { }
            if (!works) await Task.Delay(1000);
        }
        if (NetworkSignature() != now) return; // switched again meanwhile: that one asks
        Log.Torrent(works ? "new network works — handing peers back, asking for more" : "no word the network works — asking anyway");
        await AskForPeers(handBack: true);
        // Again shortly, for a tracker whose name still didn't resolve the first time.
        await Task.Delay(8000);
        if (NetworkSignature() == now) await AskForPeers(handBack: false);
    }

    async Task AskForPeers(bool handBack)
    {
        foreach (var manager in engine.Torrents.ToList())
        {
            if (handBack)
            {
                List<PeerInfo> peers;
                lock (lately) peers = lately.TryGetValue(manager, out var known) ? known.Values.Select(v => v.Info).ToList() : new();
                // A private torrent takes peers from its tracker only: it throws.
                try { if (peers.Count > 0) Log.Torrent($"'{manager.Name}': {await manager.AddPeersAsync(peers)} of {peers.Count} peers handed back"); } catch { }
            }
            Inside.AskAgain(manager);
        }
    }

    /// <summary>
    /// A torrent asks DHT for peers as it starts, before DHT has joined the network, and then not
    /// again for a long while: ask again for every torrent the moment DHT is ready. Every state is
    /// logged, so a DHT that never comes up says so. Again after a restart: MonoTorrent replaces
    /// engine.Dht then, and the old one's events stop.
    /// </summary>
    void HookDht()
    {
        var dht = engine.Dht;
        dht.StateChanged += (_, _) =>
        {
            Log.Torrent($"DHT {dht.State} with {dht.NodeCount} nodes");
            if (dht.State != MonoTorrent.Dht.DhtState.Ready) return;
            foreach (var manager in engine.Torrents.ToList())
                Inside.AskDhtAgain(manager);
        };
    }

    int watchingDht;
    /// <summary>Restarts spent since the network last changed or came back: each may be what it was waiting for.</summary>
    volatile int dhtRestarts;

    /// <summary>
    /// DHT finds most of a thin swarm's peers — one release had 4 seeders on its trackers.
    /// Once in a session MonoTorrent's never came up (no UDP socket on the peer port, no "DHT ready"),
    /// and every torrent made do with tracker peers: 60 s and no file list. While torrents run, a DHT
    /// not ready after 15 s is restarted — a fresh listener and engine, from the saved nodes — three
    /// times at most on one network, and none while there is no network. Calibration knob: 15 s is long past
    /// the usual second it takes to come up.
    /// </summary>
    void KeepDhtAlive()
    {
        if (engine.Settings.DhtEndPoint is not { } endpoint || Interlocked.Exchange(ref watchingDht, 1) == 1) return;
        Net.OnlineChanged += () => { if (Net.IsOnline) dhtRestarts = 0; };
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(15));
                if (engine.Dht.State == MonoTorrent.Dht.DhtState.Ready || engine.Torrents.Count == 0 || !Net.IsOnline || NetworkSignature().Length == 0) continue;
                // Left without its endpoint by a restart that failed half way, it is put back whatever was spent.
                if (dhtRestarts >= 3 && engine.Settings.DhtEndPoint is not null) continue;
                dhtRestarts++;
                Log.Warn("torrent", $"DHT {engine.Dht.State} with {engine.Dht.NodeCount} nodes after 15 s — restarting it ({dhtRestarts}/3)");
                try
                {
                    // Off and on again: MonoTorrent builds a new listener and engine only when the endpoint changes.
                    await Change(s => s.DhtEndPoint = null);
                    await Change(s => s.DhtEndPoint = endpoint);
                    HookDht();
                }
                catch (Exception e)
                {
                    Log.Warn("torrent", $"DHT restart failed: {e.Message}");
                }
            }
        });
    }

    /// <summary>
    /// DHT finds peers without trackers — often most of a torrent's swarm. MonoTorrent joins it
    /// only through router.bittorrent.com, which doesn't answer on some networks (measured here:
    /// no reply; DHT stayed at 0 nodes, so every torrent got tracker peers only). It also starts
    /// from the nodes it saved last time, so when that cache is empty this writes bootstrap
    /// servers into it — compact node entries: a 20-byte id (any), IPv4 address, port.
    ///
    /// MonoTorrent 3.0.2 saves its nodes as a bencoded list of those entries but loads only the
    /// raw entries, so its own save never loads (measured: reloaded, 0 nodes) — every launch after
    /// a good one started with DHT dead. The save is flattened back here, bootstrap servers added.
    /// </summary>
    static async Task SeedDhtNodes()
    {
        const int Compact = 26;
        var cache = Path.Combine(Paths.EngineCache, "dht_nodes.cache");
        try
        {
            var entries = new List<byte>();
            if (File.Exists(cache))
            {
                var bytes = await File.ReadAllBytesAsync(cache);
                if (bytes.Length > 0 && bytes[0] == 'l')
                {
                    try
                    {
                        foreach (var node in BEncodedValue.Decode<BEncodedList>(bytes).OfType<BEncodedString>())
                            if (node.Span.Length == Compact) entries.AddRange(node.Span.ToArray());
                    }
                    catch { }
                }
                else if (bytes.Length % Compact == 0) entries.AddRange(bytes);
            }
            var saved = entries.Count / Compact;
            (string Host, int Port)[] routers =
            {
                ("dht.transmissionbt.com", 6881), ("dht.libtorrent.org", 25401), ("router.bittorrent.com", 6881),
                ("router.utorrent.com", 6881), ("dht.aelitis.com", 6881), ("router.bitcomet.com", 6881),
            };
            var lookups = await Task.WhenAll(routers.Select(async r =>
            {
                try { return (r.Port, Addresses: await Dns.GetHostAddressesAsync(r.Host)); }
                catch { return (r.Port, Addresses: Array.Empty<IPAddress>()); }
            }));
            foreach (var (port, addresses) in lookups)
            {
                foreach (var address in addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Take(4))
                {
                    entries.AddRange(System.Security.Cryptography.RandomNumberGenerator.GetBytes(20));
                    entries.AddRange(address.GetAddressBytes());
                    entries.Add((byte)(port >> 8));
                    entries.Add((byte)port);
                }
            }
            if (entries.Count == 0) return;
            await File.WriteAllBytesAsync(cache, entries.ToArray());
            Log.Torrent($"DHT: {saved} saved nodes + {entries.Count / Compact - saved} bootstrap nodes");
        }
        catch (Exception e)
        {
            Log.Warn("engine", $"DHT bootstrap seed failed: {e.Message}");
        }
    }

    /// <summary>The port forwarded on the router for incoming peers (TCP and UDP).</summary>
    // ponytail: fixed constant; add a Settings field if someone needs a different port.
    const int ForwardedPort = 51413;

    /// <summary>
    /// <see cref="ForwardedPort"/>, unless something else holds it (another torrent client, or
    /// a second Watchly) — then any free port, so the engine still starts, just unforwarded.
    /// </summary>
    static int PeerPort()
    {
        try
        {
            var tcp = new TcpListener(IPAddress.Any, ForwardedPort);
            tcp.Start();
            tcp.Stop();
            using var udp = new UdpClient(ForwardedPort);
            return ForwardedPort;
        }
        catch (SocketException)
        {
            Log.Warn("engine", $"port {ForwardedPort} is in use; incoming peers can't reach this session");
            return 0;
        }
    }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async Task ApplyLimits(AppSettings app)
    {
        await Change(s => (s.MaximumDownloadRate, s.MaximumUploadRate) = (app.MaxDownloadKbps * 1024, app.MaxUploadKbps * 1024));
    }

    static string Hex(InfoHashes hashes) => hashes.V1OrV2.ToHex().ToLowerInvariant();

    /// <summary>
    /// Torrents being stopped and removed, by hash. Closing the player removes its
    /// torrent in the background; playing or downloading the same one again in
    /// those seconds must not pick up the dying manager (it ends Stopped, then
    /// unregistered, and the new stream or download sits at "Starting…" forever).
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task> leaving = new();

    /// <summary>Completes once no removal of this torrent is still in flight.</summary>
    public Task Settled(string hashHex) => Task.WhenAll(leaving.GetValueOrDefault(hashHex, Task.CompletedTask), pausing.GetValueOrDefault(hashHex, Task.CompletedTask));

    public TorrentManager? Find(string hashHex) => leaving.ContainsKey(hashHex)
        ? null
        : engine.Torrents.FirstOrDefault(m => Hex(m.InfoHashes) == hashHex);

    /// <summary>
    /// Resolve a magnet, .torrent URL or local .torrent into its file list.
    /// Metadata already seen is read back from disk — no swarm needed twice.
    /// </summary>
    public async Task<(Torrent Torrent, TorrentMeta Meta)> Inspect(string uri, TimeSpan timeout, CancellationToken ct = default)
    {
        Torrent torrent;
        if (uri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            var link = MagnetLink.Parse(TitleText.WithTrackers(uri));
            var hex = Hex(link.InfoHashes);
            var cached = Path.Combine(MetaDir, hex + ".torrent");
            if (!File.Exists(cached) && leaving.ContainsKey(hex))
            {
                Log.Torrent($"inspect {hex}: waiting for the last copy to close");
                await Settled(hex);
            }
            var running = Find(hex);
            if (running is { HasMetadata: true })
            {
                torrent = running.Torrent!;
            }
            else if (File.Exists(cached) && Torrent.TryLoad(cached, out var fromDisk))
            {
                torrent = fromDisk;
            }
            else
            {
                var sw = Stopwatch.StartNew();
                Log.Torrent($"inspect {hex}: fetching metadata");
                try
                {
                    torrent = await FetchMetadata(link, hex, cached, uri).WaitAsync(timeout, ct);
                    Log.Torrent($"inspect {hex}: metadata in {sw.ElapsedMilliseconds}ms");
                }
                catch (Exception e) when (e is TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
                {
                    Log.Warn("torrent", $"inspect {hex}: no metadata after {sw.ElapsedMilliseconds}ms");
                    throw new TimeoutException("No peers answered with this torrent's file list. Try a release with more seeders.");
                }
            }
        }
        else if (uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            // Cached by address too: the hash is only known once the file is fetched.
            var byUrl = Path.Combine(MetaDir, "url-" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(uri))) + ".torrent");
            if (File.Exists(byUrl) && Torrent.TryLoad(byUrl, out var fromDisk))
            {
                torrent = fromDisk;
            }
            else
            {
                var bytes = await Net.Http.GetByteArrayAsync(uri, ct);
                torrent = Torrent.Load(bytes);
                await File.WriteAllBytesAsync(Path.Combine(MetaDir, Hex(torrent.InfoHashes) + ".torrent"), bytes, CancellationToken.None);
                await File.WriteAllBytesAsync(byUrl, bytes, CancellationToken.None);
            }
        }
        else
        {
            var path = uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? new Uri(uri).LocalPath : uri;
            torrent = await Torrent.LoadAsync(path);
        }
        return (torrent, MetaOf(torrent));
    }

    /// <summary>
    /// File-list fetches in flight, by hash — everyone asking for the same magnet
    /// waits on the one fetch (a second registration of a torrent is refused:
    /// "A manager for this torrent has already been registered").
    /// </summary>
    readonly Dictionary<string, Task<Torrent>> fetching = new();

    Task<Torrent>? Fetching(string hex)
    {
        lock (fetching) return fetching.GetValueOrDefault(hex);
    }

    /// <summary>
    /// Magnets fetched for their file list and not yet taken by a stream or a
    /// download, by hash. They stay connected so playing right after starts on
    /// peers already found; one nobody takes is dropped after a few minutes.
    /// </summary>
    readonly HashSet<string> probes = new();

    /// <summary>Probes whose files on disk are the warm-up's alone ([WarmUp]): deleted with them. Locked with them too.</summary>
    readonly HashSet<string> warmed = new();

    /// <summary>Take over a fetched magnet's manager. True if there was one to take.</summary>
    public bool Claim(string hex) => Claim(hex, out _);

    /// <param name="ours">Its files are only what the warm-up fetched, for the taker to delete or go on from.</param>
    bool Claim(string hex, out bool ours)
    {
        lock (probes)
        {
            ours = warmed.Remove(hex);
            return probes.Remove(hex);
        }
    }

    bool IsProbe(string hex)
    {
        lock (probes) return probes.Contains(hex);
    }

    static TorrentSettings StreamSettings() => new TorrentSettingsBuilder
    {
        CreateContainingDirectory = false,
        // The dials out count towards it.
        MaximumConnections = 350,
        AllowDht = true,
        // Peers tell each other about peers. It crashed the app once: see BlockRequester.StopPexQueues.
        AllowPeerExchange = true,
    }.ToSettings();

    /// <summary>
    /// Why not engine.DownloadMetadataAsync: it puts every tracker of the magnet in
    /// one tier, which MonoTorrent tries a tracker at a time — a few dead ones ate
    /// the whole timeout (a film with ~800 seeders: 12 s, then 60 s and
    /// nothing). It also throws its peers away, so the stream had to find them all
    /// again. Adding the magnet itself with each tracker in its own tier announces
    /// to all of them at once (2–8 s for the same torrent) and keeps the peers.
    /// </summary>
    Task<Torrent> FetchMetadata(MagnetLink link, string hex, string cachePath, string sourceUri)
    {
        lock (fetching)
        {
            if (fetching.TryGetValue(hex, out var running)) return running;
            var task = Fetch();
            fetching[hex] = task;
            // Added before this can run, so a fetch that fails at once is still cleared.
            _ = task.ContinueWith(_ =>
            {
                lock (fetching) if (fetching.GetValueOrDefault(hex) == task) fetching.Remove(hex);
            }, TaskScheduler.Default);
            return task;
        }

        async Task<Torrent> Fetch()
        {
            TorrentManager manager;
            await DhtReady();
            await registering.WaitAsync();
            try
            {
                if (Find(hex) is { } running)
                {
                    manager = running;
                }
                else
                {
                    var dir = Path.Combine(Paths.StreamCache, hex);
                    Directory.CreateDirectory(dir);
                    // Bare: the magnet's trackers are added below, one tier each.
                    manager = await engine.AddStreamingAsync(new MagnetLink(link.InfoHashes, link.Name, null, null, link.Size), dir, StreamSettings());
                    await AttachWindow(manager);
                    lock (probes) probes.Add(hex);
                }
            }
            finally
            {
                registering.Release();
            }

            if (IsProbe(hex))
            {
                await AddTrackersAsync(manager, sourceUri);
                if (manager.State is TorrentState.Stopped) await manager.StartAsync();
            }

            // Callers give up on their own timeouts; the shared fetch stops at the longest of them.
            var clock = Stopwatch.StartNew();
            for (var tick = 0; !manager.HasMetadata; tick++)
            {
                // MonoTorrent, while it has no file list, sends a peer what is queued for it only when that peer says
                // something: whatever was asked again of a quiet one was never sent.
                if (tick % 5 == 0)
                    foreach (var peer in await manager.GetPeersAsync()) Inside.Send(engine.ConnectionManager, manager, peer);
                if (clock.Elapsed > TimeSpan.FromSeconds(90) || !engine.Torrents.Contains(manager))
                {
                    if (Claim(hex)) await Remove(manager, false);
                    throw new OperationCanceledException();
                }
                await Task.Delay(100);
            }
            Log.Torrent($"file list for '{manager.Torrent!.Name}' in {clock.ElapsedMilliseconds} ms from {manager.OpenConnections} peers");
            _ = DialAgain();

            if (IsProbe(hex))
            {
                // A streaming manager starts on every file once it knows them; nothing is wanted until someone picks.
                foreach (var file in manager.Files) await manager.SetFilePriorityAsync(file, Priority.DoNotDownload);
                _ = DropIfUnclaimed(hex, manager);
            }
            try
            {
                if (File.Exists(manager.MetadataPath)) File.Copy(manager.MetadataPath, cachePath, true);
            }
            catch { }
            return manager.Torrent;
        }
    }

    async Task DropIfUnclaimed(string hex, TorrentManager manager)
    {
        await Task.Delay(TimeSpan.FromMinutes(3));
        // Let go of and fetched again since, the hash is another's by now.
        if (!handed.ContainsKey(hex) && Find(hex) == manager && Claim(hex, out var ours)) await Remove(manager, ours);
    }

    /// <summary>
    /// What Play would open, connected to while its title's page is on show (mobile TorrentStream.warm): its file list
    /// and its peers took 4-14 s after Play. Then the film's first megabytes and its index, and more of its start once
    /// the page was stayed on. Let go with [Cool] unless it was played.
    /// </summary>
    /// <param name="pick">Which of its files Play would open.</param>
    public async Task WarmUp(string uri, Func<IReadOnlyList<TorrentFileInfo>, int?> pick, CancellationToken ct)
    {
        var shown = Stopwatch.StartNew();
        // A start kept from the last play opens from disk.
        if (TitleText.HashOf(uri)?.ToLowerInvariant() is not { } hex || StartKits.Hashes().Contains(hex)) return;
        try
        {
            await Settled(hex);
            // Files here already are a film watched and kept ("Delete files after stopping" off): not ours to add to or delete.
            var dir = Path.Combine(Paths.StreamCache, hex);
            bool ours;
            lock (probes) ours = warmed.Contains(hex);
            ours |= !Directory.Exists(dir) || !Directory.EnumerateFileSystemEntries(dir).Any();
            var (torrent, meta) = await Inspect(uri, TimeSpan.FromSeconds(60), ct);
            if (!ct.IsCancellationRequested && Hex(torrent.InfoHashes) == hex) await Probe(torrent, hex, uri);
            if (Find(hex) is not { } ready) return;
            Log.Torrent($"warm: {hex} ready, {ready.OpenConnections} peers so far");
            if (!ours || pick(meta.Files) is not int index || index >= ready.Files.Count || WindowOf(ready) is not { } window) return;
            var file = ready.Files[index];
            // Said to be the warm-up's before anything of it is on disk, so that whoever lets go of it deletes it.
            lock (probes)
            {
                // Played, or taken by a download, meanwhile: theirs.
                if (ct.IsCancellationRequested || !probes.Contains(hex)) return;
                warmed.Add(hex);
            }
            await StreamSession.CreateSparseWhenDownloading(ready, file);
            if (ct.IsCancellationRequested || !IsProbe(hex)) return;
            // Another episode of the pack was picked: the one before is wanted no more.
            foreach (var f in ready.Files.Where(f => f != file && f.Priority == Priority.Low)) await ready.SetFilePriorityAsync(f, Priority.DoNotDownload);
            window.Warm(index, WarmPieces(file, torrent.PieceLength, WarmHead));
            await ready.SetFilePriorityAsync(file, Priority.Low);
            Log.Torrent($"warm: {hex} fetches the start of '{file.Path}'");
            var left = WarmStayedMs - (int)shown.ElapsedMilliseconds;
            if (left > 0) await Task.Delay(left, ct);
            if (ct.IsCancellationRequested || !IsProbe(hex)) return;
            window.Warm(index, WarmPieces(file, torrent.PieceLength, WarmStayedHead));
            Log.Torrent($"warm: {hex} still on show, more of its start");
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException) { }
        catch (Exception e) { Log.Warn("torrent", $"warm: {e.Message}"); }
    }

    /// <summary>Calibration knobs, the phone's: how much of a film's start is fetched at once, how much once its page was on show this long.</summary>
    const long WarmHead = 8L * 1024 * 1024, WarmStayedHead = 24L * 1024 * 1024;
    const int WarmStayedMs = 5000;

    /// <summary>The pieces of a file's first <paramref name="head"/> bytes, and of the index at its end.</summary>
    internal static int[] WarmPieces(ITorrentManagerFile f, long pieceLen, long head) =>
        WarmPieces(f.StartPieceIndex, f.EndPieceIndex, f.Length, pieceLen, head);

    internal static int[] WarmPieces(int first, int last, long length, long pieceLen, long head)
    {
        int Count(long bytes) => (int)Math.Min((bytes + pieceLen - 1) / pieceLen, last - first + 1);
        var tail = Count(Math.Clamp(length / 200, 2L * 1024 * 1024, 16L * 1024 * 1024));
        return Enumerable.Range(first, Count(head)).Concat(Enumerable.Range(last - tail + 1, tail)).Distinct().ToArray();
    }

    /// <summary>Lets go of what [WarmUp] made ready, its files deleted, unless a stream or a download took it.</summary>
    public async Task Cool(string uri)
    {
        // Its file list still on the way, a download may be waiting for it too: that fetch ends by itself.
        if (TitleText.HashOf(uri)?.ToLowerInvariant() is { } hex && !handed.ContainsKey(hex) && Find(hex) is { HasMetadata: true } manager && Claim(hex, out var ours)) await Remove(manager, ours);
    }

    /// <summary>A torrent whose file list was on disk already, running and wanting nothing, as a magnet just fetched is.</summary>
    async Task Probe(Torrent torrent, string hex, string sourceUri)
    {
        TorrentManager manager;
        await DhtReady();
        await registering.WaitAsync();
        try
        {
            if (leaving.ContainsKey(hex) || Find(hex) is not null) return;
            var dir = Path.Combine(Paths.StreamCache, hex);
            Directory.CreateDirectory(dir);
            // Ours to take before it can be found: found and not, a stream would think it a download's.
            lock (probes) probes.Add(hex);
            try
            {
                manager = await engine.AddStreamingAsync(torrent, dir, StreamSettings());
                await AttachWindow(manager);
                foreach (var file in manager.Files) await manager.SetFilePriorityAsync(file, Priority.DoNotDownload);
                await manager.StartAsync();
            }
            catch
            {
                Claim(hex);
                throw;
            }
        }
        finally
        {
            registering.Release();
        }
        await AddTrackersAsync(manager, sourceUri);
        _ = DropIfUnclaimed(hex, manager);
    }

    /// <summary>One registration at a time: two callers could otherwise both find no manager and both add one.</summary>
    readonly SemaphoreSlim registering = new(1, 1);

    /// <summary>
    /// File lists saved from every torrent opened (streamed, downloaded or just looked at),
    /// so opening one again skips asking the swarm. Kept until cleared in Settings.
    /// </summary>
    static IEnumerable<FileInfo> SavedFileLists() => new[] { MetaDir, Path.Combine(Paths.EngineCache, "metadata") }
        .Where(Directory.Exists)
        .SelectMany(dir => new DirectoryInfo(dir).EnumerateFiles("*.torrent"));

    public static (int Torrents, long Bytes) SavedFileListsSize()
    {
        var files = SavedFileLists().ToList();
        return (files.Count(f => !f.Name.StartsWith("url-") && f.DirectoryName == MetaDir), files.Sum(f => f.Length));
    }

    /// <summary>Forget saved file lists. Torrents open now keep working; the next open asks the swarm again.</summary>
    public static int ClearSavedFileLists()
    {
        var cleared = 0;
        foreach (var file in SavedFileLists())
        {
            try { file.Delete(); cleared++; } catch { }
        }
        KnownPeers.Clear();
        return cleared;
    }

    public static TorrentMeta MetaOf(Torrent torrent) => new(
        torrent.Name,
        torrent.Files.Select((f, i) => new TorrentFileInfo
        {
            Index = i,
            Path = f.Path.Replace('\\', '/'),
            Name = Path.GetFileName(f.Path),
            Size = f.Length,
            IsVideo = Pick.IsVideoName(f.Path),
            IsSubtitle = Pick.IsSubtitleName(f.Path),
        }).ToList());

    /// <summary>Add (or reuse) a manager for <paramref name="torrent"/>, saving into <paramref name="saveDir"/>.</summary>
    public async Task<TorrentManager> Manager(Torrent torrent, string saveDir, string? sourceUri = null)
    {
        var hex = Hex(torrent.InfoHashes);
        await Settled(hex);
        // A file-list fetch for this torrent still holds its registration.
        if (Fetching(hex) is { } fetch) try { await fetch; } catch { }

        // A fetched magnet saving somewhere else (a download, not the stream cache)
        // can't be moved while it runs; start that one afresh.
        if (Find(hex) is { } probe && IsProbe(hex) && !SamePath(probe.SavePath, saveDir) && Claim(hex, out var ours))
            await Remove(probe, ours || handed.TryGetValue(hex, out var left) && left.DeleteFiles);

        TorrentManager manager;
        await DhtReady();
        await registering.WaitAsync();
        try
        {
            if (Find(hex) is { } existing)
            {
                manager = existing;
                Claim(hex);
            }
            else
            {
                Directory.CreateDirectory(saveDir);
                manager = await engine.AddStreamingAsync(torrent, saveDir, StreamSettings());
                await AttachWindow(manager);
            }
        }
        finally
        {
            registering.Release();
        }
        await AddTrackersAsync(manager, sourceUri);
        return manager;
    }

    /// <summary>Each manager's picker, put in while it is still stopped (the only time MonoTorrent allows it).</summary>
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<TorrentManager, BlockRequester> windows = new();

    async Task AttachWindow(TorrentManager manager)
    {
        var window = new BlockRequester();
        await manager.ChangePickerAsync(window);
        windows.AddOrUpdate(manager, window);
    }

    public BlockRequester? WindowOf(TorrentManager manager) => windows.TryGetValue(manager, out var w) ? w : null;

    internal static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    public async Task AddTrackersAsync(TorrentManager manager, string? sourceUri = null)
    {
        var urls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(sourceUri) && sourceUri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            if (MagnetLink.TryParse(sourceUri, out var magnet))
            {
                foreach (var tr in magnet.AnnounceUrls) urls.Add(tr);
            }
        }
        foreach (var t in TitleText.Trackers) urls.Add(t);

        int added = 0;
        foreach (var url in urls)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                try { await manager.TrackerManager.AddTrackerAsync(uri); added++; } catch { }
            }
        }
        Log.Torrent($"attached {added} trackers to '{manager.Name}'");
        try { _ = manager.TrackerManager.AnnounceAsync(CancellationToken.None); } catch { }
        try { _ = manager.DhtAnnounceAsync(); } catch { }
        var known = KnownPeers.Of(Hex(manager.InfoHashes));
        // A private torrent takes peers from its tracker only: it throws.
        try { if (known.Count > 0) Log.Torrent($"{await manager.AddPeersAsync(known.Select(u => new PeerInfo(u)))} of {known.Count} peers from last time"); } catch { }
    }

    /// <summary>Its peers' addresses kept for next time, those that gave the most first. One that dialled us has none to dial back.</summary>
    static async Task Remember(TorrentManager manager)
    {
        try
        {
            var peers = await manager.GetPeersAsync();
            KnownPeers.Put(Hex(manager.InfoHashes), peers.Where(p => p.ConnectionDirection == Direction.Outgoing).OrderByDescending(p => p.Monitor.DataBytesReceived).Select(p => p.Uri));
        }
        catch (Exception e) { Log.Warn("torrent", $"peers not kept: {e.Message}"); }
    }

    sealed class Left(bool deleteFiles) { public readonly bool DeleteFiles = deleteFiles; }
    /// <summary>
    /// Streams handed over (<see cref="HandOver"/>): the last one's wait is the one that counts, and only that closes
    /// it — the title page letting go of what it warmed would lose the episode's kept start and leave its files.
    /// </summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Left> handed = new();
    /// <summary>Calibration knobs: how long a season waits, connected, for its next episode; and how much of it may lie on disk before it is closed instead, which frees it.</summary>
    const int HandOverSeconds = 15;
    const long HandOverMost = 6L * 1024 * 1024 * 1024;

    /// <summary>
    /// Left for another episode, most often one of the same torrent: it stays running for that to take, its peers
    /// connected and sending. Removed and added again, each Next began with 4-12 peers and 6-14 s to the picture.
    /// Nobody takes it: it closes as it would have.
    /// </summary>
    /// <returns>False, nothing done: it is to be closed now.</returns>
    public bool HandOver(TorrentManager manager, bool deleteFiles, StartKeep? keep)
    {
        var hex = Hex(manager.InfoHashes);
        if (manager.Torrent is not { } torrent || torrent.Files.Count < 2 || manager.State is not (TorrentState.Downloading or TorrentState.Seeding)
            || !SamePath(manager.SavePath, Path.Combine(Paths.StreamCache, hex))
            || manager.Bitfield.TrueCount * (long)torrent.PieceLength > HandOverMost) return false;
        var mine = new Left(deleteFiles);
        handed[hex] = mine;
        lock (probes) probes.Add(hex);
        Log.Torrent($"{hex} stays up for the next episode, {manager.OpenConnections} peers");
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(HandOverSeconds));
            if (handed.TryRemove(new KeyValuePair<string, Left>(hex, mine)) && Find(hex) == manager && Claim(hex)) await Remove(manager, deleteFiles, keep);
        });
        return true;
    }

    /// <param name="keep">Its start is kept rather than its files deleted ([StartKits]), where it can be.</param>
    public Task Remove(TorrentManager manager, bool deleteFiles, StartKeep? keep = null)
    {
        var hex = Hex(manager.InfoHashes);
        var task = RemoveCore(manager, deleteFiles, keep);
        leaving[hex] = task;
        _ = task.ContinueWith(_ => leaving.TryRemove(new KeyValuePair<string, Task>(hex, task)), TaskScheduler.Default);
        return task;
    }

    /// <summary>A paused download was watched, and the player is gone: paused as it was, and all of it wanted again once it goes on.</summary>
    internal Task PauseAgain(TorrentManager manager) => pausing[Hex(manager.InfoHashes)] = PauseCore(manager);

    /// <summary>Those, for the next to play from one to wait for (<see cref="Settled"/>). Not among the leaving: it is still the download's.</summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task> pausing = new();

    async Task PauseCore(TorrentManager manager)
    {
        try
        {
            await manager.PauseAsync();
            // MonoTorrent pauses one that downloads; still starting, or checking its files, it would have gone on.
            if (manager.State is not (TorrentState.Paused or TorrentState.Stopped or TorrentState.Error)) await manager.StopAsync(TimeSpan.FromSeconds(1));
        }
        catch (Exception e) { Log.Warn("torrent", $"not paused again: {e.Message}"); }
        if (WindowOf(manager) is { } window) (window.Open, window.Alone) = (true, false);
    }

    /// <summary>Calibration knob: how long the trackers get to hear that this PC has left. The next episode of the same pack waits for it.</summary>
    const double GoodbyeSeconds = 1;

    async Task RemoveCore(TorrentManager manager, bool deleteFiles, StartKeep? keep)
    {
        await Remember(manager);
        try
        {
            if (manager.State is not (TorrentState.Stopped or TorrentState.Error)) await manager.StopAsync(TimeSpan.FromSeconds(GoodbyeSeconds));
        }
        catch { }
        if (keep is not null && await KeepStart(manager, keep)) return;
        try
        {
            await engine.RemoveAsync(manager, deleteFiles ? RemoveMode.CacheDataAndDownloadedData : RemoveMode.CacheDataOnly);
        }
        catch (Exception e)
        {
            Log.Warn("engine", $"remove failed: {e.Message}");
        }
    }

    /// <summary>
    /// The stopped torrent out of the engine with its files and cache kept; its file zeroed but for the start
    /// [StartKits.Plan] picks, and its fast-resume rewritten to own only what is left, so the next play adds it
    /// back holding those pieces without hashing the file. False, with nothing changed, where it can't.
    /// </summary>
    async Task<bool> KeepStart(TorrentManager manager, StartKeep keep)
    {
        if (manager.Torrent is not { } torrent || manager.Bitfield is not { } have || keep.FileIndex >= manager.Files.Count) return false;
        var hex = Hex(manager.InfoHashes);
        var file = manager.Files[keep.FileIndex];
        // The next episode's pieces on disk — its warmed head and index, or those a kept start carried in.
        var spare = new HashSet<int>();
        if (keep.Next is int n && n < manager.Files.Count)
            for (var p = manager.Files[n].StartPieceIndex; p <= manager.Files[n].EndPieceIndex; p++)
                if (have[p]) spare.Add(p);
        var (cuts, kept) = StartKits.Plan(file.OffsetInTorrent, file.Length, torrent.PieceLength, torrent.PieceCount, keep.Ratio, keep.BytesPerSecond, i => have[i], spare, keep.KeepFile);
        if (kept.Count == 0) return false;
        var path = File.Exists(file.DownloadIncompleteFullPath) ? file.DownloadIncompleteFullPath : file.FullPath;
        if (!File.Exists(path)) return false;
        try
        {
            await engine.RemoveAsync(manager, RemoveMode.KeepAllData);
        }
        catch (Exception e)
        {
            Log.Warn("start", $"not kept: {e.Message}");
            return false;
        }
        var resume = engine.Settings.GetFastResumePath(manager.InfoHashes);
        try
        {
            // The resume first: were the zeroing to stop part-way, it already claims only what will be left.
            var bits = new BitField(torrent.PieceCount);
            foreach (var p in kept) bits[p] = true;
            Directory.CreateDirectory(Path.GetDirectoryName(resume)!);
            await File.WriteAllBytesAsync(resume, new FastResume(manager.InfoHashes, bits, new BitField(torrent.PieceCount)).Encode());
            if (!StartKits.Zero(path, cuts)) throw new IOException("the rest of the file could not be zeroed");
            // The pack's other files — episodes reached with Next, whole beside it — go, bar what shares a kept piece.
            var keptSet = kept.ToHashSet();
            long freed = 0;
            for (var i = 0; i < manager.Files.Count; i++)
            {
                if (i == keep.FileIndex || (keep.Subs?.Contains(i) ?? false)) continue;
                var g = manager.Files[i];
                var gp = File.Exists(g.DownloadIncompleteFullPath) ? g.DownloadIncompleteFullPath : g.FullPath;
                if (!File.Exists(gp)) continue;
                try
                {
                    var len = new FileInfo(gp).Length;
                    if (StartKits.Outside(g.OffsetInTorrent, g.Length, torrent.PieceLength, keptSet) is { } outside) StartKits.Zero(gp, outside);
                    else
                    {
                        File.Delete(gp);
                        freed += len;
                    }
                }
                catch (Exception e) { Log.Warn("start", $"{g.Path} left: {e.Message}"); }
            }
            if (freed > 0) Log.Stream($"start: freed {Format.Bytes(freed)} of the pack's other files");
            var bytes = kept.Count * (long)torrent.PieceLength;
            StartKits.Put(hex, bytes);
            Log.Stream($"start: kept {kept.Count} piece(s), {Format.Bytes(bytes)}, at {keep.Ratio:P0} of '{file.Path}'");
            return true;
        }
        catch (Exception e)
        {
            // Out of the engine already: its files go now, as the removal would have taken them.
            Log.Warn("start", $"not kept: {e.Message}");
            try { File.Delete(resume); } catch { }
            try { Directory.Delete(manager.SavePath, true); } catch { }
            return true;
        }
    }

    public static Progress ProgressOf(TorrentManager m, int? fileIndex = null)
    {
        var percent = fileIndex is int i && i >= 0 && i < m.Files.Count
            ? m.Files[i].BitField.PercentComplete
            : m.PartialProgress;
        var paused = m.State is TorrentState.Paused or TorrentState.Stopped;
        return new Progress(
            percent,
            paused ? 0 : m.Monitor.DownloadRate, // the monitor keeps its last reading while paused
            paused ? 0 : m.Monitor.UploadRate,
            m.Peers.Seeds,
            m.Peers.Leechs,
            m.State.ToString(),
            paused);
    }

    public async Task Shutdown()
    {
        try
        {
            // Fast-resume data is written per torrent as it stops; jobs re-add themselves next launch.
            await engine.StopAllAsync(TimeSpan.FromSeconds(3));
        }
        catch { }
        engine.Dispose();
        // The app closed on a title's page: with "Delete files after stopping" off, the next launch would keep these as watched.
        lock (probes)
            foreach (var hex in warmed)
                try { Directory.Delete(Path.Combine(Paths.StreamCache, hex), true); } catch { }
    }
}

/// <summary>
/// One file being watched. <see cref="FilmServer"/> serves it on this machine, and VLC reads that like any
/// network stream — seeking moves the download with it.
/// </summary>
public sealed class StreamSession : IAsyncDisposable
{
    public TorrentManager Manager { get; }
    public int FileIndex { get; }
    public string Url { get; }
    public TorrentMeta Meta { get; }
    /// <summary>Owned by a download — leaving the player must not stop it. A download
    /// started for the torrent being watched takes the manager over and sets this,
    /// which also lifts the streaming window: a download wants every piece.</summary>
    public bool Borrowed
    {
        get => borrowed;
        set
        {
            borrowed = value;
            Fetch();
        }
    }

    /// <summary>That download is paused: only what the player needs is fetched, and it is paused again once the player closes.</summary>
    public bool Held
    {
        get => held;
        set
        {
            held = value;
            Fetch();
        }
    }

    void Fetch()
    {
        if (window is not null) (window.Open, window.Alone) = ((borrowed && !held) || wholeFile, borrowed && held);
    }
    bool borrowed, held, wholeFile;

    /// <summary>The viewer's choice in the player: the whole file, or only the next five minutes.</summary>
    public bool WholeFile
    {
        get => wholeFile;
        set
        {
            wholeFile = value;
            Fetch();
        }
    }
    readonly BlockRequester? window;

    /// <summary>The one stream open right now, if any.</summary>
    public static StreamSession? Current { get; private set; }
    readonly FilmServer server;
    bool deleteFiles;
    /// <summary>A stopped download's unfinished copy of the watched file, deleted once the player lets go of it.</summary>
    string? leftover;

    /// <summary>
    /// The download sharing this torrent has gone (finished or stopped): the stream owns it
    /// again and removes it when the player closes. Files are deleted then only if they are
    /// in the stream cache — a download folder holds what the download already saved. The cache's go
    /// whatever the setting says once the downloads folder has the film (<paramref name="copied"/>).
    /// </summary>
    public void TakeBack(bool dropWatchedFile, bool copied)
    {
        var inCache = Path.GetFullPath(Manager.SavePath)
            .StartsWith(Path.GetFullPath(Paths.StreamCache), StringComparison.OrdinalIgnoreCase);
        if (!inCache)
        {
            deleteFiles = false;
            if (dropWatchedFile) leftover = Manager.Files[FileIndex].DownloadIncompleteFullPath;
        }
        else if (copied) deleteFiles = true;
        Borrowed = false;
    }

    StreamSession(TorrentManager manager, TorrentMeta meta, int fileIndex, FilmServer server, bool borrowed, bool held, bool deleteFiles, BlockRequester? window)
    {
        this.held = held;
        Manager = manager;
        Meta = meta;
        FileIndex = fileIndex;
        this.server = server;
        Url = server.Url;
        this.window = window;
        Borrowed = borrowed;
        this.deleteFiles = deleteFiles;
    }

    /// <param name="resuming">Starting part-way: the player seeks, and can't until it has read the index at the file's end.</param>
    /// <param name="resumeRatio">How far through the film that is, 0–1, when its length is known: fetched before the player seeks there.</param>
    public static async Task<StreamSession> Start(Torrent torrent, int fileIndex, bool deleteFilesAfter, string? sourceUri = null, CancellationToken ct = default, bool resuming = false, double resumeRatio = 0)
    {
        var engine = TorrentEngine.Instance;
        if (Pick.IsUnsafe(torrent.Files[fileIndex].Path))
            throw new InvalidOperationException("That file isn't a video, so it isn't downloaded — torrents are a common way malware spreads.");
        var hex = torrent.InfoHashes.V1OrV2.ToHex().ToLowerInvariant();
        await engine.Settled(hex);
        // Running because the file list was just fetched is ours to take; running for a download is borrowed.
        var borrowed = engine.Find(hex) is not null && !engine.Claim(hex);
        var manager = await engine.Manager(torrent, Path.Combine(Paths.StreamCache, hex), sourceUri);
        var meta = TorrentEngine.MetaOf(torrent);
        var file = manager.Files[fileIndex];
        // This video's own subtitles only — a season pack has one per episode, and attaching them all
        // filled the list with every other episode's. Tiny, so at Highest they are there in seconds.
        var subs = Pick.SubtitlesFor(meta.Files, fileIndex).Where(i => meta.Files[i].Size < 10_000_000).ToHashSet();

        if (!borrowed)
        {
            // This file first: handed over from the last episode, a moment with nothing wanted would lose the peers' turn to send.
            foreach (var i in Enumerable.Range(0, manager.Files.Count).OrderBy(i => i != fileIndex))
                await manager.SetFilePriorityAsync(manager.Files[i], i == fileIndex ? Priority.Normal : subs.Contains(i) ? Priority.Highest : Priority.DoNotDownload);
        }
        else
        {
            if (file.Priority == Priority.DoNotDownload)
                await manager.SetFilePriorityAsync(file, Priority.Normal);
            foreach (var i in subs.Where(i => manager.Files[i].Priority != Priority.Highest))
                await manager.SetFilePriorityAsync(manager.Files[i], Priority.Highest);
        }

        // Our own torrent, or a paused download's: fetch only the window around the playhead, never the whole film.
        // (Its picker was put in when it was added — MonoTorrent only swaps pickers while stopped.)
        var held = borrowed && Downloads.Instance.IsPaused(manager);
        var window = engine.WindowOf(manager);
        window?.Watch(fileIndex, resuming ? resumeRatio : 0);
        if (window is not null) (window.Open, window.Alone) = (borrowed && !held, held);
        window?.ReadFrom(file);
        if (manager.State is TorrentState.Stopped or TorrentState.Paused or TorrentState.Error) await manager.StartAsync();
        if (!borrowed) _ = CreateSparseWhenDownloading(manager, file);
        FilmServer server;
        try
        {
            ct.ThrowIfCancellationRequested();
            server = new FilmServer(manager, file, window, TorrentEngine.FreePort());
        }
        catch when (!borrowed || held)
        {
            // Left (or failed) before a session existed to own the torrent: nothing
            // else would ever remove it, and it would download its window until exit.
            window?.StopReading();
            await (held ? engine.PauseAgain(manager) : engine.Remove(manager, deleteFilesAfter));
            throw;
        }
        Log.Stream($"Streaming HTTP ready at {server.Url} for '{file.Path}'");
        return Current = new StreamSession(manager, meta, fileIndex, server, borrowed, held, deleteFilesAfter, window) { startRatio = resumeRatio };
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle handle, uint code, IntPtr inBuffer, int inSize, IntPtr outBuffer, int outSize, out int returned, IntPtr overlapped);

    /// <summary>
    /// MonoTorrent creates a file on its first write by preallocating the whole length (38 GB for
    /// a remux, just to watch it) and, when two cache flushes race there, fails with "access
    /// denied" and loses those blocks. Made here first, sparse, it only ever opens an existing file.
    /// </summary>
    /// <summary>
    /// Not before the start: a file already on disk makes MonoTorrent hash every piece of it
    /// before connecting to anyone (a new stream sat at "Hashing", 0 peers). Once it is
    /// downloading that check is past, and no piece has had time to arrive yet.
    /// </summary>
    internal static async Task CreateSparseWhenDownloading(TorrentManager manager, ITorrentManagerFile file)
    {
        var clock = Stopwatch.StartNew();
        while (manager.State is TorrentState.Starting or TorrentState.Hashing or TorrentState.Metadata or TorrentState.Stopped)
        {
            if (clock.Elapsed > TimeSpan.FromMinutes(2)) return;
            await Task.Delay(50);
        }
        // Wanting nothing yet, as a warmed one, it may count as seeding.
        if (manager.State is TorrentState.Downloading or TorrentState.Seeding) CreateSparse(file);
    }

    static void CreateSparse(ITorrentManagerFile file)
    {
        if (File.Exists(file.FullPath)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file.FullPath)!);
            using var stream = new FileStream(file.FullPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            // Linux files are sparse already: SetLength alone allocates nothing.
            if (OperatingSystem.IsWindows()) DeviceIoControl(stream.SafeFileHandle, 0x900C4 /* FSCTL_SET_SPARSE */, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            stream.SetLength(file.Length);
        }
        catch (Exception e)
        {
            Log.Warn("stream", $"couldn't pre-create '{file.Path}': {e.Message}");
        }
    }

    public Progress Progress => TorrentEngine.ProgressOf(Manager, FileIndex);

    /// <summary>
    /// What a buffering stream waits on, for the log: the piece the player reads (counted within the
    /// file), its size, the next few pieces (# have, . missing), and how many peers could send it.
    /// </summary>
    public string Waiting()
    {
        if (window is null || Manager.Bitfield is not { } have || Manager.Torrent is not { } torrent) return "";
        var (at, holding, sending) = window.Waiting;
        var file = Manager.Files[FileIndex];
        if (at < file.StartPieceIndex || at > file.EndPieceIndex) return $"reading piece {at}, outside this file";
        var next = string.Concat(Enumerable.Range(at, Math.Min(8, file.EndPieceIndex - at + 1)).Select(i => have[i] ? '#' : '.'));
        var part = have[at] ? "" : $", {BlockMap.Of(Manager).Count(at) * (long)BlockRequester.Block * 100 / torrent.PieceLength}% of it here";
        return $"waiting on piece {at - file.StartPieceIndex}/{file.EndPieceIndex - file.StartPieceIndex} ({Format.Bytes(torrent.PieceLength)}{part}) next {next} · {holding} peers have it, {sending} sending · {Format.Bytes(InHand)} in hand";
    }

    /// <summary>The watched file's pieces: finished, and all.</summary>
    public (int Have, int Total) Pieces()
    {
        var file = Manager.Files[FileIndex];
        var total = file.EndPieceIndex - file.StartPieceIndex + 1;
        if (Manager.Bitfield is not { } have) return (0, total);
        var count = 0;
        for (var i = file.StartPieceIndex; i <= file.EndPieceIndex; i++) if (have[i]) count++;
        return (count, total);
    }

    /// <summary>The watched file's finished pieces, merged into spans of 0–1 along the file.</summary>
    public List<(double From, double To)> Downloaded()
    {
        var file = Manager.Files[FileIndex];
        var spans = new List<(double, double)>();
        if (Manager.Bitfield is not { } have) return spans;
        double count = file.EndPieceIndex - file.StartPieceIndex + 1;
        int? start = null;
        for (var i = file.StartPieceIndex; i <= file.EndPieceIndex + 1; i++)
        {
            var done = i <= file.EndPieceIndex && have[i];
            if (done && start is null) start = i;
            else if (!done && start is int s)
            {
                spans.Add(((s - file.StartPieceIndex) / count, (i - file.StartPieceIndex) / count));
                start = null;
            }
        }
        // And what is in hand past the reader of a piece not finished yet: 16 MB of a remux is a while.
        if (window is not null && file.Length > 0 && InHand is > 0 and var here) spans.Add((window.Reader / (double)file.Length, (window.Reader + here) / (double)file.Length));
        return spans;
    }

    /// <summary>Bytes of film here past the point the player has read to, without a gap; looked at up to 256 MB on.</summary>
    public long InHand => server.InHand(window?.Reader ?? 0, 256L * 1024 * 1024);

    double startRatio;
    /// <summary>Calibration knob: what the picture takes past the film's opening, before its bitrate is known; some seconds of it.</summary>
    const long FirstFilm = 2 * 1024 * 1024;

    /// <summary>
    /// How far along the start is, 0-1, by what is here of all that it takes: the film's opening, then film to play.
    /// </summary>
    /// <param name="film">How much of the film in hand it is to have is there, once the player knows the film; null before.</param>
    public double StartShare(double? film)
    {
        var (here, need) = server.Opening();
        if (film is double share) return (need + FirstFilm * share) / (need + FirstFilm);
        var from = Math.Max(server.FilmFrom, (long)(startRatio * Manager.Files[FileIndex].Length));
        return (here + server.Here(from, from + FirstFilm)) / (double)(need + FirstFilm);
    }

    /// <summary>Where in the file the player has read to, in bytes.</summary>
    public long ReadTo => window?.Reader ?? 0;

    /// <summary>[InHand] and what the player has read since it was at <paramref name="from"/>: paused, it goes on taking in all that comes.</summary>
    public long InHandFrom(long from) => InHand + (ReadTo is var to && to > from && to - from < 256L * 1024 * 1024 ? to - from : 0);

    /// <summary>
    /// <see cref="Downloaded"/>'s spans, by bytes, put on the running-time bar: bytes before where the player reads
    /// ([readAt]) go on the time before the playhead ([playAt]), those after on the time after. A file's bitrate varies —
    /// an anime's opening was a seventh of the bytes in a twelfth of the time — so by bytes alone the grey ran ahead
    /// of the playhead while the piece it was waiting on was still missing.
    /// ponytail: linear either side of the playhead; a span far off is placed only roughly.
    /// </summary>
    public static List<(double From, double To)> OnTimeline(IEnumerable<(double From, double To)> spans, double readAt, double playAt)
    {
        double Map(double b) => b <= readAt
            ? (readAt <= 0 ? playAt : b / readAt * playAt)
            : playAt + (b - readAt) / (1 - readAt) * (1 - playAt);
        return spans.Select(s => (Map(s.From), Map(s.To))).ToList();
    }

    /// <summary>Where in the watched file the player is reading, 0–1 of its bytes; null when it can't say.</summary>
    public double? ReadingAt()
    {
        if (window is null) return null;
        return Math.Clamp(window.Reader / (double)Math.Max(1, Manager.Files[FileIndex].Length), 0, 1);
    }

    /// <summary>
    /// <see cref="ReadingAt"/>, when it is the playhead's: at a start or a seek the player reads the header and the index
    /// at the end first, far from it. ponytail: taken within a quarter of the file of the time's share
    /// (<paramref name="timeRatio"/>); a film whose bitrate swings further than that falls back to time.
    /// </summary>
    public double? ReadingAtPlayhead(double timeRatio) => ReadingAt() is double r && Math.Abs(r - timeRatio) < 0.25 ? r : null;

    const double WindowSeconds = 5 * 60, BehindSeconds = 5;

    /// <summary>
    /// Watching, not downloading: the next five minutes past the playhead keep downloading,
    /// continuously, the window moving with playback and jumping with a seek — and nothing
    /// else of the film is fetched. Playback never waits for the five minutes. Called on
    /// the player's tick; before libVLC knows the length only what it reads is fetched.
    /// </summary>
    public Task KeepBuffer(double positionSeconds, double durationSeconds)
    {
        if (durationSeconds > 0 && positionSeconds > 0) (lastPosition, lastDuration, lastReading) = (positionSeconds, durationSeconds, ReadingAtPlayhead(positionSeconds / durationSeconds));
        if (window is null || durationSeconds <= 0) return Task.CompletedTask;
        var bytesPerSecond = Manager.Files[FileIndex].Length / durationSeconds;
        var from = (long)((positionSeconds - BehindSeconds) * bytesPerSecond);
        window.SetWindow(from, from + (long)((WindowSeconds + BehindSeconds) * bytesPerSecond));
        return Task.CompletedTask;
    }

    /// <summary>This video's own subtitle files from the torrent (Pick.SubtitlesFor) that have finished downloading.</summary>
    public IEnumerable<string> ReadySubtitles() => Pick.SubtitlesFor(Meta.Files, FileIndex)
        .Where(i => Manager.Files[i].Priority != Priority.DoNotDownload && Manager.Files[i].BitField.AllTrue)
        .Select(i => Manager.Files[i].DownloadCompleteFullPath)
        .Where(File.Exists);

    /// <summary>Where the player last said it was, and how long the film is: what a kept start is kept around.</summary>
    double lastPosition, lastDuration;
    /// <summary>Where in the file the player was reading then, 0–1 of its bytes: where the kept start goes. By time it was
    /// off: an episode left at 49% of its running time was reading 62% in, and the resume waited 20 s on a piece not kept.</summary>
    double? lastReading;

    /// <summary>The next episode of a pack in this torrent (Pick.NextEpisode), or null.</summary>
    int? NextIndex => Pick.NextEpisode(Meta.Files, FileIndex)?.Index is int n && n >= 0 && n < Manager.Files.Count ? n : null;
    bool warmed;

    /// <summary>
    /// The next episode's header and index fetched behind this one (mobile TorrentStream.prefetch), as it nears its end,
    /// and kept with its start when it closes: each Next opened a cold file, 8-13 s before the picture.
    /// </summary>
    public async Task WarmNext()
    {
        if (warmed || Borrowed || window is null || NextIndex is not int next || Manager.Torrent is not { } torrent) return;
        warmed = true;
        var f = Manager.Files[next];
        var pieces = TorrentEngine.WarmPieces(f, torrent.PieceLength, 8L * 1024 * 1024);
        window.Warm(next, pieces);
        try { await Manager.SetFilePriorityAsync(f, Priority.Low); } catch (Exception e) { Log.Warn("stream", $"warm: {e.Message}"); return; }
        Log.Stream($"warm: next file's first {pieces.Length} piece(s) ('{f.Path}')");
    }

    /// <summary>Closing for another episode, which may be in this torrent too: see <see cref="TorrentEngine.HandOver"/>.</summary>
    public bool GoesOn { private get; set; }

    public async ValueTask DisposeAsync()
    {
        if (Current == this) Current = null;
        server.Dispose();
        if (!Borrowed)
        {
            // Part-way through a film in the stream cache (not a download's folder): its start stays for next time.
            // Watched, only the next episode's head stays, if it came.
            var ratio = lastDuration > 0 ? lastPosition / lastDuration : 0;
            var next = NextIndex;
            var subs = Pick.SubtitlesFor(Meta.Files, FileIndex).ToArray();
            var bps = lastDuration > 0 ? Manager.Files[FileIndex].Length / lastDuration : 0;
            var keep = !deleteFiles ? null
                : ratio > 0 && ratio < StartKits.Watched ? new StartKeep(FileIndex, lastReading ?? ratio, bps, next, subs)
                : next is int n && Manager.Files[n].BitField.TrueCount > 0 ? new StartKeep(FileIndex, ratio, bps, next, subs, KeepFile: false)
                : null;
            // Nothing more of this episode is fetched. Before it is handed over: the next one sets its own.
            window?.Watch(FileIndex);
            if (!GoesOn || !TorrentEngine.Instance.HandOver(Manager, deleteFiles, keep)) await TorrentEngine.Instance.Remove(Manager, deleteFiles, keep);
        }
        else if (Held) await TorrentEngine.Instance.PauseAgain(Manager);
        if (leftover is not null) try { File.Delete(leftover); } catch { }
    }
}

/// <summary>
/// What of a closing stream to keep: its file, how far through it was left, and its bytes per second of running time;
/// the next episode's file, whose pieces on disk stay too, and this one's subtitles. <paramref name="KeepFile"/> false:
/// watched, nothing of its own file stays.
/// </summary>
public sealed record StartKeep(int FileIndex, double Ratio, double BytesPerSecond, int? Next = null, int[]? Subs = null, bool KeepFile = true);
