using System.IO;
using System.Net;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.PiecePicking;
using Watchly.Core;

namespace Watchly.Engine;

/// <summary>
/// The film over HTTP on this machine, for libVLC. MonoTorrent's own hands over whole checked pieces only; this one
/// hands over each 16 KB block as it lands, so a remux in 16 MB pieces opens as fast as any other film.
/// A new request (a seek) ends the one before it and moves the download with it.
/// </summary>
public sealed class FilmServer : IDisposable
{
    readonly HttpListener listener = new();
    readonly TorrentManager manager;
    readonly ITorrentManagerFile file;
    readonly BlockRequester? requester;
    readonly BlockMap blocks;
    readonly string path = $"/{Guid.NewGuid():N}/";
    readonly CancellationTokenSource closed = new();
    readonly object turn = new();
    CancellationTokenSource? serving;

    public string Url { get; }

    /// <param name="port">A free one on the loopback address.</param>
    public FilmServer(TorrentManager manager, ITorrentManagerFile file, BlockRequester? requester, int port)
    {
        (this.manager, this.file, this.requester) = (manager, file, requester);
        blocks = BlockMap.Of(manager);
        // The file's name on the end, as the phone's server does: from a bare ".../<guid>/" libVLC 3.0.23 crashed
        // (strlen of NULL, setting the item's meta) on a release whose MKV carries no title.
        Url = $"http://127.0.0.1:{port}{path}{Uri.EscapeDataString(Path.GetFileName(file.Path))}";
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Accept();
    }

    async Task Accept()
    {
        while (listener.IsListening)
        {
            try { _ = Serve(await listener.GetContextAsync()); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                if (closed.IsCancellationRequested) return;
            }
        }
    }

    /// <summary>"bytes=a-b", "bytes=a-" or "bytes=-n" of <paramref name="length"/>; null when there is no such part.</summary>
    public static (long From, long To)? Range(string? header, long length)
    {
        if (header is null || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return (0, length - 1);
        var parts = header[6..].Split(',')[0].Split('-');
        if (parts.Length != 2) return (0, length - 1);
        long from, to = length - 1;
        if (parts[0].Trim().Length == 0)
        {
            if (!long.TryParse(parts[1], out var last) || last <= 0) return null;
            from = Math.Max(0, length - last);
        }
        else
        {
            if (!long.TryParse(parts[0], out from)) return null;
            if (long.TryParse(parts[1], out var end)) to = Math.Min(end, length - 1);
        }
        return from < 0 || from > to ? null : (from, to);
    }

    async Task Serve(HttpListenerContext context)
    {
        var response = context.Response;
        try
        {
            if (!(context.Request.Url?.AbsolutePath.StartsWith(path) ?? false)) { response.StatusCode = 404; response.Close(); return; }
            var header = context.Request.Headers["Range"];
            response.AddHeader("Accept-Ranges", "bytes");
            if (Range(header, file.Length) is not var (from, to))
            {
                response.StatusCode = 416;
                response.AddHeader("Content-Range", $"bytes */{file.Length}");
                response.Close();
                return;
            }
            response.StatusCode = header is null ? 200 : 206;
            if (header is not null) response.AddHeader("Content-Range", $"bytes {from}-{to}/{file.Length}");
            response.ContentLength64 = to - from + 1;
            if (context.Request.HttpMethod == "HEAD") { response.Close(); return; }

            var mine = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
            CancellationTokenSource? before;
            lock (turn)
            {
                (before, serving) = (serving, mine);
                if (requester is not null)
                {
                    requester.Waits = false;
                    requester.Seek(from);
                }
            }
            before?.Cancel();
            await Send(response.OutputStream, from, to, mine);
            response.Close();
        }
        catch (Exception e)
        {
            // The player hung up, a newer request took over, or the film closed.
            if (e is not (OperationCanceledException or HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException))
                Log.Error("stream", "serving the film", e);
            try { response.Abort(); } catch { }
        }
    }

    /// <summary>Say it to the requester, unless a newer request has the say: one ending after a jump put the place
    /// read back to where it was, and the player waited up to 23 s while the scene it had left went on coming in.</summary>
    void Tell(CancellationTokenSource mine, Action<BlockRequester> what)
    {
        if (requester is null) return;
        lock (turn) if (serving == mine) what(requester);
    }

    async Task Send(Stream output, long from, long to, CancellationTokenSource mine)
    {
        var ct = mine.Token;
        var data = (IPieceRequesterData)manager;
        var buffer = new byte[BlockRequester.Block];
        for (var at = from; at <= to;)
        {
            var offset = file.OffsetInTorrent + at;
            var piece = (int)(offset / data.PieceLength);
            var inPiece = (int)(offset % data.PieceLength);
            var block = inPiece / BlockRequester.Block;
            var start = block * BlockRequester.Block;
            // The block as it was asked for: MonoTorrent's cache only knows it by its exact place and length.
            var length = Math.Min(BlockRequester.Block, data.BytesPerPiece(piece) - start);
            await Landed(piece, block, mine);
            if (!await Inside.Read(manager.Engine!.DiskManager, manager, new BlockInfo(piece, start, length), buffer.AsMemory(0, length)))
                throw new IOException($"piece {piece} could not be read back");
            var skip = inPiece - start;
            var count = (int)Math.Min(length - skip, to - at + 1);
            await output.WriteAsync(buffer.AsMemory(skip, count), ct);
            at += count;
            Tell(mine, r => r.ReadOn(at));
        }
    }

    async Task Landed(int piece, int block, CancellationTokenSource mine)
    {
        if (Has(piece, block)) return;
        Tell(mine, r => r.Waits = true);
        try
        {
            // ponytail: looked at every few milliseconds; a signal per block if this ever shows in a profile.
            while (!Has(piece, block)) await Task.Delay(10, mine.Token);
        }
        finally
        {
            Tell(mine, r => r.Waits = false);
        }
    }

    bool Has(int piece, int block) => (manager.Bitfield is { } have && piece < have.Length && have[piece]) || blocks.Has(piece, block);

    /// <summary>How many bytes are here from this place in the file on, without a gap, up to <paramref name="most"/>.</summary>
    public long InHand(long at, long most)
    {
        long size = ((IPieceRequesterData)manager).PieceLength, from = file.OffsetInTorrent + at, end = Math.Min(from + most, file.OffsetInTorrent + file.Length), pos = from;
        while (pos < end)
        {
            var piece = (int)(pos / size);
            if (manager.Bitfield is { } have && piece < have.Length && have[piece]) pos = (piece + 1) * size;
            else if (blocks.Has(piece, (int)(pos % size / BlockRequester.Block))) pos = Math.Min((pos % size / BlockRequester.Block + 1) * BlockRequester.Block, size) + piece * size;
            else break;
        }
        return Math.Min(pos, end) - from;
    }

    public void Dispose()
    {
        closed.Cancel();
        try { listener.Abort(); } catch { }
        requester?.StopReading();
    }
}
