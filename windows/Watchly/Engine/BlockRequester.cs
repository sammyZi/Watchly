using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.PiecePicking;
using MonoTorrent.PieceWriter;
using MonoTorrent.Trackers;
using ReusableTasks;
using Watchly.Core;

namespace Watchly.Engine;

/// <summary>What of MonoTorrent 3.0.2 is internal and needed here. A newer MonoTorrent may name them otherwise: check on an upgrade.</summary>
static class Inside
{
    /// <summary>Sends what is queued for a peer. MonoTorrent does it when that peer speaks, or on its half-second tick.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TryProcessQueue")]
    public static extern void Send(ConnectionManager connections, TorrentManager torrent, PeerId peer);

    /// <summary>How many requests the peer says it takes at once.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_MaxSupportedPendingRequests")]
    public static extern int Accepts(PeerId peer);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ReadAsync")]
    public static extern ReusableTask<bool> Read(DiskManager disk, ITorrentManagerInfo torrent, BlockInfo block, Memory<byte> into);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "PeerConnected")]
    public static extern ref EventHandler<PeerConnectedEventArgs>? PeerConnected(TorrentManager torrent);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AnnounceAsync")]
    static extern ReusableTask Announce(TrackerTier tier, AnnounceRequest request, CancellationToken token);

    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>Not a download stopped or paused.</summary>
    static bool WantsPeers(TorrentManager torrent) =>
        torrent.State is not (TorrentState.Stopped or TorrentState.Stopping or TorrentState.Paused or TorrentState.Error);

    /// <summary>
    /// Asks every tracker and DHT for peers, now. MonoTorrent's own AnnounceAsync does nothing for a tracker asked
    /// before its interval is over — one that failed for want of a network counts as asked — nor while another round
    /// is still out, which dead trackers keep going for a minute; DHT, not within 3 minutes. The Wi-Fi dropped as a
    /// file list was being fetched: back 10 s later, nobody was asked again, and "Reading torrent…" stayed up.
    /// </summary>
    public static void AskAgain(TorrentManager torrent)
    {
        if (!WantsPeers(torrent)) return;
        try
        {
            var trackers = torrent.TrackerManager;
            var factory = trackers.GetType().GetProperty("RequestFactory", Hidden)!.GetValue(trackers)!;
            // "Started" is the one that is sent whenever it is asked for.
            var request = (AnnounceRequest)factory.GetType().GetMethod("CreateAnnounce")!.Invoke(factory, new object[] { TorrentEvent.Started })!;
            foreach (var tier in trackers.Tiers.ToList()) _ = Announce(tier, request, CancellationToken.None);
        }
        catch (Exception e) { Log.Warn("torrent", $"trackers not asked again: {e.GetBaseException().Message}"); }
        AskDhtAgain(torrent);
    }

    /// <summary>DHT alone: a torrent added before DHT is up has asked it already, for nothing.</summary>
    public static void AskDhtAgain(TorrentManager torrent)
    {
        if (!WantsPeers(torrent)) return;
        try
        {
            // A null puts back the default: a timer never started.
            typeof(TorrentManager).GetField("LastDhtAnnounceTimer", Hidden)!.SetValue(torrent, null);
            _ = torrent.DhtAnnounceAsync();
        }
        catch (Exception e) { Log.Warn("torrent", $"DHT not asked again: {e.GetBaseException().Message}"); }
    }
}

/// <summary>
/// Which 16 KB blocks of each unfinished piece are written, so the film can be served block by block. MonoTorrent
/// only knows whole pieces: with a remux's 16 MB pieces the player got nothing until 16 MB of head and 16 MB of
/// index were in — 37 s — where the phone opens on the first 256 KB.
/// </summary>
public sealed class BlockMap
{
    static readonly ConditionalWeakTable<object, BlockMap> maps = new();
    public static BlockMap Of(object torrent) => maps.GetValue(torrent, _ => new BlockMap());

    readonly ConcurrentDictionary<int, bool[]> written = new();

    public void Mark(int piece, int block, int blocks)
    {
        var flags = written.GetOrAdd(piece, _ => new bool[blocks]);
        if (block < flags.Length) Volatile.Write(ref flags[block], true);
    }

    public bool Has(int piece, int block) => written.TryGetValue(piece, out var flags) && block < flags.Length && Volatile.Read(ref flags[block]);
    public int Count(int piece) => written.TryGetValue(piece, out var flags) ? flags.Count(f => f) : 0;
    public IEnumerable<int> Pieces => written.Keys;
    public void Drop(int piece) => written.TryRemove(piece, out _);
    public void Clear() => written.Clear();
}

/// <summary>MonoTorrent's own block cache, noting each block in <see cref="BlockMap"/> once it can be read back.</summary>
sealed class BlockCache : IBlockCache
{
    readonly IBlockCache inner;
    public BlockCache(IBlockCache inner) => this.inner = inner;

    public async ReusableTask WriteAsync(ITorrentManagerInfo torrent, BlockInfo block, Memory<byte> buffer, bool preferSkipCache)
    {
        await inner.WriteAsync(torrent, block, buffer, preferSkipCache);
        if (torrent.TorrentInfo is { } info)
            BlockMap.Of(torrent).Mark(block.PieceIndex, block.StartOffset / BlockRequester.Block, (info.PieceLength + BlockRequester.Block - 1) / BlockRequester.Block);
    }

    public event EventHandler<BlockInfo>? ReadFromCache { add => inner.ReadFromCache += value; remove => inner.ReadFromCache -= value; }
    public event EventHandler<BlockInfo>? ReadThroughCache { add => inner.ReadThroughCache += value; remove => inner.ReadThroughCache -= value; }
    public event EventHandler<BlockInfo>? WrittenToCache { add => inner.WrittenToCache += value; remove => inner.WrittenToCache -= value; }
    public event EventHandler<BlockInfo>? WrittenThroughCache { add => inner.WrittenThroughCache += value; remove => inner.WrittenThroughCache -= value; }
    public long CacheHits => inner.CacheHits;
    public long CacheUsed => inner.CacheUsed;
    public long Capacity => inner.Capacity;
    public CachePolicy Policy => inner.Policy;
    public IPieceWriter Writer => inner.Writer;
    public ReusableTask<bool> ReadAsync(ITorrentManagerInfo torrent, BlockInfo block, Memory<byte> buffer) => inner.ReadAsync(torrent, block, buffer);
    public ReusableTask<bool> ReadFromCacheAsync(ITorrentManagerInfo torrent, BlockInfo block, Memory<byte> buffer) => inner.ReadFromCacheAsync(torrent, block, buffer);
    public ReusableTask SetCapacityAsync(long capacity) => inner.SetCapacityAsync(capacity);
    public ReusableTask SetPolicyAsync(CachePolicy policy) => inner.SetPolicyAsync(policy);
    public ReusableTask SetWriterAsync(IPieceWriter writer) => inner.SetWriterAsync(writer);
    public void Dispose() => inner.Dispose();
}

/// <summary>
/// Asks for a magnet's file list. MonoTorrent's own asked three peers for each part of it and nobody else until one
/// of them hung up, so three that never answer left "Reading torrent…" up: a film with plenty of seeds took 71 s.
/// Here a part not come in <see cref="PatienceMs"/> is asked of whoever else is there, and of everyone again in time.
/// </summary>
sealed class MetadataRequester : IPieceRequester
{
    const int PatienceMs = 1500, AgainMs = 5000, Copies = 3;

    IMessageEnqueuer? enqueuer;
    bool[] got = Array.Empty<bool>();
    /// <summary>Per part, when each peer was last asked for it.</summary>
    Dictionary<IRequester, long>[] asked = Array.Empty<Dictionary<IRequester, long>>();

    public bool InEndgameMode => false;

    public void Initialise(IPieceRequesterData data, IMessageEnqueuer messages, ReadOnlySpan<ReadOnlyBitField> ignorable)
    {
        enqueuer = messages;
        got = new bool[data.SegmentsPerPiece(0)];
        asked = got.Select(_ => new Dictionary<IRequester, long>()).ToArray();
    }

    public void AddRequests(IRequester peer, ReadOnlyBitField available, ReadOnlySpan<ReadOnlyBitField> peers)
    {
        var now = Environment.TickCount64;
        // Eight at once from one peer, as MonoTorrent does: 128 KB.
        var room = 8 - asked.Count(a => a.TryGetValue(peer, out var at) && now - at < AgainMs);
        for (var i = 0; i < got.Length && room > 0; i++)
        {
            if (got[i] || (asked[i].TryGetValue(peer, out var mine) && now - mine < AgainMs)) continue;
            if (asked[i].Values.Count(at => now - at < PatienceMs) >= Copies) continue;
            asked[i][peer] = now;
            room--;
            enqueuer!.EnqueueRequest(peer, new PieceSegment(0, i));
        }
    }

    public void AddRequests(ReadOnlySpan<(IRequester Peer, ReadOnlyBitField Available)> peers)
    {
        foreach (var (peer, available) in peers) AddRequests(peer, available, default);
    }

    public bool ValidatePiece(IRequester peer, PieceSegment part, out bool complete, HashSet<IRequester> involved)
    {
        complete = false;
        if (part.BlockIndex >= got.Length || got[part.BlockIndex] || !asked[part.BlockIndex].ContainsKey(peer)) return false;
        got[part.BlockIndex] = true;
        complete = got.All(g => g);
        // Whole but wrong (the caller checks its hash next, and drops this requester if it is right): from the start again.
        if (complete)
        {
            Array.Clear(got);
            foreach (var a in asked) a.Clear();
        }
        return true;
    }

    public void CancelRequests(IRequester peer, int startIndex, int endIndex)
    {
        foreach (var a in asked) a.Remove(peer);
    }

    public bool IsInteresting(IRequester peer, ReadOnlyBitField bitField) => true;
    public void RequestRejected(IRequester peer, PieceSegment part) { }
    public int CurrentRequestCount() => 0;
}

/// <summary>
/// Which 16 KB block to ask of which peer — the phone's engine rules (core TorrentStream and its libtorrent), for
/// MonoTorrent. Its own picker thinks in whole pieces, keeps one request per block and a request depth that takes
/// many seconds to grow; so a start waited for 32 MB of a remux, a film could stall for 40 s on the last blocks of
/// one piece held by slow peers while 6 MB/s of later pieces came in, and a fast peer was never asked for enough.
///
/// * In order of need: where the player reads, the file's head, its end (the index) and the resume spot, then on
///   from the reader, then the five-minute window. Blocks, not pieces.
/// * While the player waits, a needed block that is late is asked of a faster peer too, and known-slow peers are
///   given later blocks. Once the film runs every peer that gives data is used, whatever its speed.
/// * Each peer has as much asked of it as it sends in a second, found in its first second by growing with every
///   block that lands.
///
/// All of it runs on MonoTorrent's engine thread; other threads only set the volatile fields or post.
/// </summary>
public sealed class BlockRequester : IStreamingPieceRequester
{
    public const int Block = 16 * 1024;
    const long MB = 1024 * 1024;

    // Calibration knobs, the phone's values where it has them.
    const long OpenBytes = 256 * 1024, HeadBytes = 2 * MB, TailBytes = 1 * MB, SpotBefore = 2 * MB, SpotAfter = 6 * MB, AheadBytes = 24 * MB;
    /// <summary>The seconds of film past the reader watched for late blocks, and its bounds.</summary>
    const double NearSeconds = 4;
    const long NearMin = 2 * MB, NearMax = 64 * MB;
    /// <summary>Late: this long asked while the player waits; and while it plays, near the playhead.</summary>
    const int LateMs = 500, LatePlayingMs = 3000;
    /// <summary>Not worth a second copy if it would take this long to come.</summary>
    const double MaxCopySeconds = 1.5;
    /// <summary>A peer that sent nothing for this long has its blocks given to others.</summary>
    const int SilentMs = 8000;
    const int FirstDepth = 8, FirstUrgent = 3, MinDepth = 2, MaxDepth = 500, Copies = 3;
    /// <summary>What is asked of a peer ahead, in seconds of what it sends. Longer than any round trip; more only makes a
    /// block it is asked for now, to save the player waiting, come later.</summary>
    const double QueueSeconds = 1;
    /// <summary>Unfinished pieces looked at per plan. ponytail: a peer holding none of these idles; raise it if a sparse swarm's download does.</summary>
    const int PlanPieces = 2048;

    sealed class Piece
    {
        public readonly bool[] Done;
        public readonly List<Peer>?[] Asked;
        public int Left;
        /// <summary>No block below this one is free (neither here nor asked for).</summary>
        public int From;
        public readonly HashSet<IRequester> Senders = new();
        public Piece(int blocks) => (Done, Asked, Left) = (new bool[blocks], new List<Peer>?[blocks], blocks);
    }

    sealed class Peer
    {
        public readonly IRequester Id;
        public ReadOnlyBitField Has;
        /// <summary>Blocks asked of it (piece * blocks per piece + block), and when.</summary>
        public readonly Dictionary<long, long> Asks = new();
        public readonly int Cap;
        /// <summary>A web server: asked for one run of blocks at a time.</summary>
        public readonly bool Web;
        public double Rate;
        public long Got, HeardAt;
        public int Depth = FirstDepth;
        public bool Growing = true;

        public Peer(IRequester id, ReadOnlyBitField has, int pieceLength)
        {
            (Id, Has, HeardAt) = (id, has, Environment.TickCount64);
            Web = id.PreferredRequestAmount(pieceLength) > 1;
            Cap = Math.Clamp(id is PeerId p ? Inside.Accepts(p) : 250, 1, MaxDepth);
        }

        /// <summary>Seconds until one more block asked now would land. Unmeasured, a middling peer.</summary>
        public double Eta => (Asks.Count + 1) * Block / Math.Max(Rate > 0 ? Rate : 100_000, 4_000);
    }

    /// <summary>Blocks wanted of one piece; <see cref="Full"/> once none of them is free.</summary>
    struct Want
    {
        public int Piece, From, To;
        public bool Urgent, Keep, Full;
    }

    readonly Dictionary<IRequester, Peer> peers = new();
    readonly Dictionary<int, Piece> active = new();
    readonly List<Want> plan = new();
    readonly HashSet<Peer> unsent = new();
    IPieceRequesterData? data;
    TorrentManager? torrent;
    IMessageEnqueuer? enqueuer;
    ReadOnlyBitField[] alreadyHave = Array.Empty<ReadOnlyBitField>();
    BlockMap map = new();
    SynchronizationContext? loop;
    Timer? pulse;
    /// <summary>Blocks in a piece, the last of them often a short one: releases are made with pieces of any length
    /// (203¾ blocks, in one), so where a block lies is always worked out within its piece.</summary>
    int perPiece = 1;
    long planAt, ratesAt;
    bool stale = true;
    double typicalRate;
    int doubled;

    // Set from any thread.
    volatile int fileIndex = -1;
    volatile bool open, alone;
    volatile ITorrentManagerFile? reading;
    volatile int warmFile = -1;
    volatile int[] warmPieces = Array.Empty<int>();
    long reader, wantFrom = -1, wantTo = -1, resumePpm, watchedAt, waitingSince;

    /* ------------------------------------------------------------ what the app says */

    /// <summary>A stream starts on this file: only a window around the playhead is fetched, not the whole of it.</summary>
    /// <param name="resumeRatio">Where a resume will seek to, 0–1 of the file, or 0 when that isn't known.</param>
    public void Watch(int file, double resumeRatio = 0)
    {
        SetWindow(-1, -1);
        open = false;
        Interlocked.Exchange(ref resumePpm, (long)(Math.Clamp(resumeRatio, 0, 0.99) * 1_000_000));
        fileIndex = file;
    }

    /// <summary>The player reads this file, from its first byte.</summary>
    public void ReadFrom(ITorrentManagerFile file)
    {
        Interlocked.Exchange(ref reader, 0);
        Interlocked.Exchange(ref watchedAt, Environment.TickCount64);
        (headLogged, tailLogged, doubled) = (false, false, 0);
        reading = file;
        pulse ??= new Timer(_ => OnLoop(Rush), null, 100, 100);
        OnLoop(() => stale = true);
    }

    /// <summary>The player is gone: whatever else wants this torrent has it to itself.</summary>
    public void StopReading()
    {
        reading = null;
        Interlocked.Exchange(ref waitingSince, 0);
        Interlocked.Exchange(ref pulse, null)?.Dispose();
    }

    /// <summary>Where the player reads now, in the file's bytes: as it goes along, and (<see cref="Seek"/>) where it jumped to.</summary>
    public void ReadOn(long position) => Interlocked.Exchange(ref reader, position);

    public void Seek(long position)
    {
        Interlocked.Exchange(ref reader, position);
        OnLoop(Jump);
    }

    public long Reader => Interlocked.Read(ref reader);

    /// <summary>The player asked for a block that isn't here (or got it).</summary>
    public bool Waits { set => Interlocked.Exchange(ref waitingSince, value ? Environment.TickCount64 : 0); }

    /// <summary>Byte span of the file to keep fetching; set from any thread.</summary>
    public void SetWindow(long from, long to)
    {
        Interlocked.Exchange(ref wantFrom, from);
        Interlocked.Exchange(ref wantTo, to);
    }

    /// <summary>No window at all: the whole file is wanted, or a download shares the torrent.</summary>
    public bool Open { set => open = value; }

    /// <summary>A paused download is being watched: of its other files nothing but the film's subtitles.</summary>
    public bool Alone { set => alone = value; }
    /// <summary>Bigger than any subtitle file: what <see cref="Alone"/> leaves out.</summary>
    const long SubtitleMax = 10 * MB;
    bool LeftOut(ITorrentManagerFile f) => alone && f.Length > SubtitleMax && data!.Files.IndexOf(f) != fileIndex;

    /// <summary>A file that may download at Low (the next episode, or what Play would open): these pieces of it, its header
    /// and index. At any other priority someone wants it whole.</summary>
    public void Warm(int file, int[] pieces)
    {
        warmPieces = pieces;
        warmFile = file;
        OnLoop(() => stale = true);
    }

    /// <summary>The piece the player reads, how many connected peers have it, and how many of those let us download.</summary>
    public (int Piece, int Holding, int Sending) Waiting { get; private set; } = (-1, 0, 0);

    void OnLoop(Action action) => loop?.Post(_ =>
    {
        // Nothing here may take MonoTorrent's thread down with it.
        try { action(); } catch (Exception e) { Log.Error("engine", "requester", e); }
    }, null);

    /* ------------------------------------------------------------ the plan: what is wanted, in order */

    bool Have(int piece)
    {
        foreach (var bits in alreadyHave)
            if (bits[piece]) return true;
        return false;
    }

    bool PlayerWaits(long now)
    {
        if (reading is null) return false;
        // Until libVLC knows the film's length it is still opening.
        if (Interlocked.Read(ref wantTo) <= 0) return true;
        var since = Interlocked.Read(ref waitingSince);
        return since != 0 && now - since > 100;
    }

    void Replan(long now)
    {
        plan.Clear();
        (planAt, stale) = (now, false);
        if (data is null) return;
        foreach (var done in map.Pieces) if (torrent?.Bitfield is { } bits && done < bits.Length && bits[done]) map.Drop(done);

        var file = reading;
        var opening = Interlocked.Read(ref wantTo) <= 0;
        var limited = fileIndex >= 0 && fileIndex < data.Files.Count && !open;
        var at = Reader;
        if (file is not null && file.Length > 0)
        {
            long from = Interlocked.Read(ref wantFrom), to = Interlocked.Read(ref wantTo);
            // The window is five minutes of film: what four seconds of it weigh.
            var near = opening ? NearMin : Math.Clamp((long)((to - from) / 305.0 * NearSeconds), NearMin, NearMax);
            // The first of the head opens it, then it goes straight to the index at the end; the rest of the head after.
            if (opening)
            {
                Bytes(file, at, at + OpenBytes, true, true);
                Bytes(file, file.Length - TailBytes, file.Length, true, true);
            }
            Bytes(file, at, at + near, true, true);
            Bytes(file, 0, HeadBytes, opening, true);
            if (!opening) Bytes(file, file.Length - TailBytes, file.Length, false, true);
            var ppm = Interlocked.Read(ref resumePpm);
            if (ppm > 0)
            {
                var spot = (long)(file.Length * (ppm / 1_000_000.0));
                Bytes(file, spot - SpotBefore, spot + SpotAfter, opening, true);
                if (opening) Bytes(file, spot, spot + AheadBytes, false, true);
            }
            Bytes(file, at, at + AheadBytes, false, true);
            // Opening, the reader is off at the index for a moment: what it comes back to goes on meanwhile.
            if (opening && ppm == 0) Bytes(file, 0, AheadBytes, false, true);
        }
        // The film's own subtitles: small, wanted soon, never before what the picture waits for.
        foreach (var f in data.Files) if (f.Priority >= Priority.Highest && f != file && !LeftOut(f)) Pieces(f.StartPieceIndex, f.EndPieceIndex);
        if (limited)
        {
            var f = data.Files[fileIndex];
            long from = Interlocked.Read(ref wantFrom), to = Interlocked.Read(ref wantTo);
            if (to > 0)
            {
                int first = PieceAt(f, from), last = PieceAt(f, to), now_ = Math.Clamp(PieceAt(f, at), first, last);
                Pieces(now_, last);
                Pieces(first, now_ - 1);
            }
            Pieces(f.EndPieceIndex, f.EndPieceIndex);
            Pieces(f.StartPieceIndex, f.StartPieceIndex);
        }
        else if (file is not null)
        {
            var now_ = PieceAt(file, at);
            Pieces(now_, file.EndPieceIndex);
            Pieces(file.StartPieceIndex, now_ - 1);
        }
        foreach (var f in data.Files.Where(f => f.Priority != Priority.DoNotDownload).OrderByDescending(f => f.Priority))
        {
            if (plan.Count >= PlanPieces) break;
            var index = data.Files.IndexOf(f);
            if ((limited && index == fileIndex) || LeftOut(f)) continue;
            if (index == warmFile && f.Priority == Priority.Low) foreach (var p in warmPieces) Pieces(p, p);
            else Pieces(f.StartPieceIndex, f.EndPieceIndex);
        }
    }

    int PieceAt(ITorrentManagerFile f, long offset) =>
        Math.Clamp(data!.ByteOffsetToPieceIndex(f.OffsetInTorrent + Math.Clamp(offset, 0, Math.Max(0, f.Length - 1))), f.StartPieceIndex, f.EndPieceIndex);

    void Bytes(ITorrentManagerFile f, long from, long to, bool urgent, bool keep)
    {
        (from, to) = (Math.Clamp(from, 0, f.Length), Math.Clamp(to, 0, f.Length));
        if (to <= from) return;
        (from, to) = (f.OffsetInTorrent + from, f.OffsetInTorrent + to - 1);
        long size = data!.PieceLength;
        for (var p = (int)(from / size); p <= to / size; p++)
            if (!Have(p))
                plan.Add(new Want { Piece = p, From = (int)(Math.Max(0, from - p * size) / Block), To = (int)(Math.Min(data.BytesPerPiece(p) - 1, to - p * size) / Block), Urgent = urgent, Keep = keep });
    }

    void Pieces(int from, int to)
    {
        for (var p = Math.Max(0, from); p <= to && plan.Count < PlanPieces; p++)
            if (!Have(p) && !(active.TryGetValue(p, out var piece) && piece.From >= piece.Done.Length))
                plan.Add(new Want { Piece = p, From = 0, To = data!.SegmentsPerPiece(p) - 1 });
    }

    /* ------------------------------------------------------------ asking */

    static bool Sends(Peer p, int piece) =>
        piece < p.Has.Length && p.Has[piece] && (!p.Id.IsChoking || (p.Id.SupportsFastPeer && p.Id.IsAllowedFastPieces.Contains(piece)));

    Piece Started(int index)
    {
        if (active.TryGetValue(index, out var piece)) return piece;
        // Asked for again after failing its check: what was written of it is no longer good.
        map.Drop(index);
        return active[index] = new Piece(data!.SegmentsPerPiece(index));
    }

    void Note(Peer p, int index, Piece piece, int block, long now)
    {
        if (p.Asks.Count == 0) p.HeardAt = Math.Max(p.HeardAt, now);
        (piece.Asked[block] ??= new List<Peer>(1)).Add(p);
        p.Asks[(long)index * perPiece + block] = now;
        p.Id.AmRequestingPiecesCount++;
        while (piece.From < piece.Done.Length && (piece.Done[piece.From] || piece.Asked[piece.From] is not null)) piece.From++;
    }

    void Forget(Peer p, long key)
    {
        if (!p.Asks.Remove(key)) return;
        p.Id.AmRequestingPiecesCount--;
        if (!active.TryGetValue((int)(key / perPiece), out var piece)) return;
        var block = (int)(key % perPiece);
        if (piece.Asked[block] is not { } askers || !askers.Remove(p) || askers.Count > 0) return;
        piece.Asked[block] = null;
        if (piece.Done[block]) return;
        piece.From = Math.Min(piece.From, block);
        stale = true;
    }

    /// <summary>Everything this peer has room for, the most needed first.</summary>
    /// <param name="most">No more than this many at once.</param>
    void Fill(Peer p, long now, int most = int.MaxValue)
    {
        if (enqueuer is null || data is null) return;
        var room = p.Web ? (p.Asks.Count == 0 ? p.Id.PreferredRequestAmount(data.PieceLength) : 0) : Math.Min(most, p.Depth - p.Asks.Count);
        if (room <= 0 || (p.Id.IsChoking && (!p.Id.SupportsFastPeer || p.Id.IsAllowedFastPieces.Count == 0))) return;
        // Only while the player waits: a slow peer's blocks are the ones it would wait on.
        var slow = PlayerWaits(now) && p.Rate > 0 && p.Rate < typicalRate / 4;
        // Not heard from yet, it may be a slow one: a few of the needed blocks, the rest of its room further on.
        var urgent = p.Rate > 0 || p.Got > 0 ? int.MaxValue : FirstUrgent - p.Asks.Count;
        Span<PieceSegment> batch = stackalloc PieceSegment[128];
        var n = 0;
        foreach (ref var w in CollectionsMarshal.AsSpan(plan))
        {
            if (room == 0) break;
            if (w.Full || (w.Urgent && (slow || urgent <= 0)) || !Sends(p, w.Piece)) continue;
            if (!active.ContainsKey(w.Piece) && Have(w.Piece)) { w.Full = true; continue; }
            var piece = Started(w.Piece);
            var b = Math.Max(w.From, piece.From);
            for (; b <= w.To && room > 0 && (!w.Urgent || urgent > 0); b++)
            {
                if (piece.Done[b] || piece.Asked[b] is not null)
                {
                    // A web server takes one unbroken run.
                    if (p.Web && n > 0) { room = 0; break; }
                    continue;
                }
                Note(p, w.Piece, piece, b, now);
                room--;
                if (w.Urgent) urgent--;
                batch[n++] = new PieceSegment(w.Piece, b);
                if (n == batch.Length)
                {
                    enqueuer.EnqueueRequests(p.Id, batch);
                    unsent.Add(p);
                    n = 0;
                    if (p.Web) return;
                }
            }
            if (b > w.To) w.Full = true;
            if (p.Web && n > 0) break;
        }
        if (n == 0) return;
        enqueuer.EnqueueRequests(p.Id, batch[..n]);
        unsent.Add(p);
    }

    void AskToo(Peer p, int index, Piece piece, int block, long now)
    {
        Note(p, index, piece, block, now);
        enqueuer!.EnqueueRequest(p.Id, new PieceSegment(index, block));
        unsent.Add(p);
    }

    void Cancel(Peer p, long key)
    {
        Forget(p, key);
        if (p.Web) return;
        enqueuer!.EnqueueCancellation(p.Id, new PieceSegment((int)(key / perPiece), (int)(key % perPiece)));
        unsent.Add(p);
    }

    /// <summary>Out at once: MonoTorrent would leave these until each peer speaks, or for up to half a second.</summary>
    void SendOut()
    {
        if (torrent?.Engine is { } engine)
            foreach (var p in unsent)
                if (p.Id is PeerId { IsConnected: true } id) Inside.Send(engine.ConnectionManager, torrent, id);
        unsent.Clear();
    }

    /* ------------------------------------------------------------ the player waits */

    bool headLogged, tailLogged;

    /// <summary>Ten times a second while something is watched: the late blocks near the reader, asked of a second peer.</summary>
    void Rush()
    {
        if (data is null || enqueuer is null || reading is not { } file || torrent?.State != TorrentState.Downloading) return;
        StopPexQueues();
        var now = Environment.TickCount64;
        Rates(now);
        if (stale || now - planAt > 250) Replan(now);
        LogStart(file, now);
        var waits = PlayerWaits(now);
        var late = waits ? LateMs : LatePlayingMs;
        var looked = 0;
        // Eight megabytes of urgent blocks is more than a second of any line this has seen.
        foreach (ref var w in CollectionsMarshal.AsSpan(plan))
        {
            if (!w.Urgent) continue;
            if (!active.TryGetValue(w.Piece, out var piece))
            {
                if (!waits || Have(w.Piece)) continue;
                piece = Started(w.Piece);
            }
            for (var b = w.From; b <= w.To && looked < 512; b++)
            {
                if (piece.Done[b]) continue;
                looked++;
                var askers = piece.Asked[b];
                if (askers is null)
                {
                    // Only slow peers have it: better late than not at all.
                    if (waits && Best(w.Piece, null, 0) is { } first) AskToo(first, w.Piece, piece, b, now);
                    continue;
                }
                if (askers.Count >= Copies) continue;
                var key = (long)w.Piece * perPiece + b;
                double newest = 0, soonest = double.MaxValue;
                foreach (var a in askers)
                {
                    newest = Math.Max(newest, a.Asks[key]);
                    if (now - a.HeardAt < LateMs) soonest = Math.Min(soonest, a.Eta);
                }
                if (now - newest < late) continue;
                if (Best(w.Piece, askers, 8) is not { } other || other.Eta > Math.Min(soonest * 0.7, MaxCopySeconds)) continue;
                AskToo(other, w.Piece, piece, b, now);
                doubled++;
            }
        }
        SendOut();
    }

    /// <param name="over">How far past its depth a peer may be asked.</param>
    Peer? Best(int piece, List<Peer>? not, int over)
    {
        Peer? best = null;
        foreach (var p in peers.Values)
        {
            if (p.Web || p.Asks.Count >= Math.Min(p.Cap, (p.Rate > 0 ? p.Depth : FirstUrgent) + over) || !Sends(p, piece) || (not?.Contains(p) ?? false)) continue;
            if (best is null || p.Eta < best.Eta) best = p;
        }
        return best;
    }

    /// <summary>The player jumped. What it needs there goes out now, ahead of what was asked for the old place.</summary>
    void Jump()
    {
        if (data is null || reading is null || peers.Count == 0) return;
        var now = Environment.TickCount64;
        Replan(now);
        var unasked = plan.Any(w => w.Urgent && (active.TryGetValue(w.Piece, out var piece) ? piece.From <= w.To && Enumerable.Range(w.From, w.To - w.From + 1).Any(b => !piece.Done[b] && piece.Asked[b] is null) : !Have(w.Piece)));
        if (unasked)
        {
            var keep = plan.Where(w => w.Keep).Select(w => w.Piece).ToHashSet();
            foreach (var p in peers.Values)
                if (!p.Web)
                    foreach (var key in p.Asks.Keys.Where(k => !keep.Contains((int)(k / perPiece))).ToList()) Cancel(p, key);
            Replan(now);
        }
        FillAll(now);
        SendOut();
    }

    void FillAll(long now)
    {
        // The fastest first, so the most needed blocks are theirs; a quarter second's worth each to begin with, or the
        // very fastest took all of what a seek waits for and sent it over two seconds, the others idle at it.
        var order = peers.Values.OrderByDescending(p => p.Rate).ToList();
        if (PlayerWaits(now)) foreach (var p in order) Fill(p, now, Math.Max(2, (int)(p.Rate / 4 / Block)));
        foreach (var p in order) Fill(p, now);
    }

    void LogStart(ITorrentManagerFile file, long now)
    {
        if (headLogged && tailLogged) return;
        bool In(long from, long to)
        {
            long size = data!.PieceLength, end = file.OffsetInTorrent + to - 1;
            // The last step stands on the last byte, whose block a whole one more may have gone past.
            for (var at = file.OffsetInTorrent + from; ; at = Math.Min(at + Block, end))
            {
                if (!Have((int)(at / size)) && !map.Has((int)(at / size), (int)(at % size / Block))) return false;
                if (at == end) return true;
            }
        }
        var ms = now - Interlocked.Read(ref watchedAt);
        if (!headLogged && In(0, Math.Min(file.Length, 256 * 1024))) { headLogged = true; Log.Stream($"start: first 256 KB in after {ms} ms, {peers.Count} peers"); }
        if (!tailLogged && In(Math.Max(0, file.Length - TailBytes), file.Length)) { tailLogged = true; Log.Stream($"start: the file's end in after {ms} ms ({doubled} late blocks asked twice)"); }
    }

    /* ------------------------------------------------------------ MonoTorrent's side */

    public void Initialise(IPieceRequesterData torrentData, IMessageEnqueuer messages, ReadOnlySpan<ReadOnlyBitField> ignoringBitfields)
    {
        data = torrentData;
        torrent = torrentData as TorrentManager;
        enqueuer = messages;
        alreadyHave = ignoringBitfields.ToArray();
        perPiece = (torrentData.PieceLength + Block - 1) / Block;
        foreach (var p in peers.Values) p.Id.AmRequestingPiecesCount -= p.Asks.Count;
        peers.Clear();
        active.Clear();
        unsent.Clear();
        map = BlockMap.Of(torrentData);
        map.Clear();
        loop = SynchronizationContext.Current;
        stale = true;
    }

    Peer Known(IRequester id, ReadOnlyBitField has)
    {
        if (!peers.TryGetValue(id, out var p)) peers[id] = p = new Peer(id, has, data!.PieceLength);
        p.Has = has;
        return p;
    }

    /// <summary>MonoTorrent's tick, twice a second, with everyone connected.</summary>
    public void AddRequests(ReadOnlySpan<(IRequester Peer, ReadOnlyBitField Available)> connected)
    {
        if (data is null || enqueuer is null) return;
        StopPexQueues();
        var now = Environment.TickCount64;
        foreach (var (id, has) in connected) Known(id, has);
        Rates(now);
        Replan(now);
        FillAll(now);
        Finish(now);
        SendOut();

        // For the log while buffering: who could send the piece the player waits on.
        if (reading is not { } file) return;
        var at = PieceAt(file, Reader);
        Waiting = (at, peers.Values.Count(p => at < p.Has.Length && p.Has[at]), peers.Values.Count(p => Sends(p, at)));
    }

    /// <summary>A block of this peer's landed, or it let us download: more of the same.</summary>
    public void AddRequests(IRequester peer, ReadOnlyBitField available, ReadOnlySpan<ReadOnlyBitField> others)
    {
        if (data is null || enqueuer is null) return;
        var now = Environment.TickCount64;
        if (stale || now - planAt > 250) Replan(now);
        Fill(Known(peer, available), now);
        SendOut();
    }

    void Rates(long now)
    {
        var seconds = (now - ratesAt) / 1000.0;
        if (seconds < 0.24) return;
        ratesAt = now;
        double sum = 0, squares = 0;
        foreach (var p in peers.Values)
        {
            var rate = seconds > 5 ? 0 : p.Got / seconds;
            p.Got = 0;
            if (p.Rate > 0 && rate < p.Rate * 1.15) p.Growing = false;
            p.Rate = rate > p.Rate ? rate : p.Rate * 0.8 + rate * 0.2;
            if (!p.Growing) p.Depth = Math.Clamp((int)(p.Rate * QueueSeconds / Block) + 1, MinDepth, p.Cap);
            if (!p.Web && p.Asks.Count > 0 && now - p.HeardAt > SilentMs)
            {
                foreach (var key in p.Asks.Keys.ToList()) Forget(p, key);
                (p.Growing, p.Depth, p.Rate, p.HeardAt) = (false, MinDepth, 1, now);
            }
            sum += p.Rate;
            squares += p.Rate * p.Rate;
        }
        // What the peers that carry the download give, not the average over dozens that trickle.
        typicalRate = sum > 0 ? squares / sum : 0;
    }

    /// <summary>All that is wanted is asked for: idle peers take the oldest of it too, or its last blocks wait on the slowest.</summary>
    void Finish(long now)
    {
        if (active.Count == 0 || plan.Any(w => !w.Full && active.TryGetValue(w.Piece, out var piece) && piece.From <= w.To)) return;
        foreach (var p in peers.Values.Where(p => !p.Web && p.Rate > 0 && p.Asks.Count == 0).OrderByDescending(p => p.Rate).ToList())
        {
            var room = Math.Max(1, p.Depth / 2);
            foreach (var (index, piece) in active)
            {
                if (room == 0) break;
                if (!Sends(p, index)) continue;
                for (var b = 0; b < piece.Done.Length && room > 0; b++)
                {
                    if (piece.Done[b] || piece.Asked[b] is not { Count: 1 } askers || now - askers[0].Asks[(long)index * perPiece + b] < 5000) continue;
                    AskToo(p, index, piece, b, now);
                    room--;
                }
            }
        }
    }

    public bool ValidatePiece(IRequester peer, PieceSegment segment, out bool pieceComplete, HashSet<IRequester> peersInvolved)
    {
        pieceComplete = false;
        if (data is null) return false;
        var key = (long)segment.PieceIndex * perPiece + segment.BlockIndex;
        if (peers.TryGetValue(peer, out var p))
        {
            p.HeardAt = Environment.TickCount64;
            p.Got += Block;
            if (p.Growing && p.Depth < p.Cap) p.Depth++;
        }
        // Any block still missing is taken, asked of this peer now or not: a cancel often crosses the block on its way.
        if (!active.TryGetValue(segment.PieceIndex, out var piece) || segment.BlockIndex >= piece.Done.Length)
        {
            if (p is not null) Forget(p, key);
            return false;
        }
        var fresh = !piece.Done[segment.BlockIndex];
        piece.Done[segment.BlockIndex] = true;
        if (p is not null) Forget(p, key);
        if (!fresh) return false;
        if (piece.Asked[segment.BlockIndex] is { } others)
        {
            foreach (var other in others.ToArray()) Cancel(other, key);
            SendOut();
        }
        while (piece.From < piece.Done.Length && (piece.Done[piece.From] || piece.Asked[piece.From] is not null)) piece.From++;
        piece.Senders.Add(peer);
        if (--piece.Left == 0)
        {
            pieceComplete = true;
            peersInvolved.UnionWith(piece.Senders);
            active.Remove(segment.PieceIndex);
        }
        return true;
    }

    /// <summary>It stopped sending to us, or left.</summary>
    public void CancelRequests(IRequester peer, int startIndex, int endIndex)
    {
        if (!peers.TryGetValue(peer, out var p)) return;
        foreach (var key in p.Asks.Keys.Where(k => k / perPiece >= startIndex && k / perPiece <= endIndex).ToList()) Forget(p, key);
        peers.Remove(peer);
        unsent.Remove(p);
    }

    public void RequestRejected(IRequester peer, PieceSegment segment)
    {
        if (peers.TryGetValue(peer, out var p)) Forget(p, (long)segment.PieceIndex * perPiece + segment.BlockIndex);
    }

    /// <summary>
    /// Deliberately blind to the window. MonoTorrent decides whether we are interested in a peer when its bitfield or
    /// a Have arrives, and does not ask again when our window moves; a peer judged against an old window stayed
    /// "uninteresting" (so never unchoked us, so was never asked) even once it held the very piece playback waited on.
    /// Interested = has any wanted piece we lack.
    /// </summary>
    public bool IsInteresting(IRequester peer, ReadOnlyBitField bitField)
    {
        StopPexQueues();
        if (data is null) return false;
        foreach (var file in data.Files)
        {
            if (file.Priority == Priority.DoNotDownload) continue;
            for (var i = file.StartPieceIndex; i <= file.EndPieceIndex; i++)
                if (bitField[i] && !Have(i)) return true;
        }
        return false;
    }

    /// <summary>
    /// Every peer that knows peer exchange gets a queue of the peers met since, filled from the PeerConnected event on
    /// several pool threads at once: on a big swarm the queue broke mid-resize, on a thread nothing can catch, and the
    /// app was gone. That queue is only for telling others; what they tell us comes another way. So nobody listens.
    /// </summary>
    void StopPexQueues()
    {
        if (torrent is not null) Inside.PeerConnected(torrent) = null;
    }

    public bool InEndgameMode => false;
    public int CurrentRequestCount() => peers.Values.Sum(p => p.Asks.Count);
    public void SeekToPosition(ITorrentManagerFile file, long position) => Seek(position);
    public void ReadToPosition(ITorrentManagerFile file, long position) => ReadOn(position);
}
