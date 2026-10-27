using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MonoTorrent.Streaming;

namespace Watchly.Engine;

/// <summary>
/// The TV's rolling cache (tv/core TorrentStream.rollCache, Holes.kt): once a film's data on disk
/// reaches "Storage for one film", what has been watched is freed in place and the torrent carries
/// on holding the rest — the readahead under the playhead included. StreamSession.Roll does it.
/// </summary>
public static class RollingCache
{
    /// <summary>Kept behind the reader, so a seek back a little is still on disk.</summary>
    public const long RewindBytes = 32L * 1024 * 1024;

    /// <summary>Below this much free space a roll happens whatever the cap; Auto keeps it spare.</summary>
    public const long FreeSpaceMargin = 1536L * 1024 * 1024;

    /// <summary>"Storage for one film" choices, in MB; 0 is Auto: the free space, less the margin.</summary>
    public static readonly int[] CapsMb = { 0, 2048, 4096, 8192, 16384 };

    public static string CapLabel(int mb) => mb == 0 ? "Auto" : $"{mb / 1024} GB";

    /// <summary>
    /// Where a roll cuts (Holes.kt rollCut): from the first piece at or before <paramref name="rewind"/>
    /// bytes behind the reader at file byte <paramref name="at"/>. The file bytes to free (piece-aligned
    /// at their end) and the pieces they touch, which the torrent no longer has.
    /// </summary>
    public static (long Cut, int FirstGone, int LastGone) Cut(long fileStart, long at, long rewind, long pieceLength)
    {
        var keepFrom = Math.Max(fileStart, fileStart + at - rewind) / pieceLength;
        var cut = keepFrom * pieceLength - fileStart;
        return cut <= 0 ? (0, 0, -1) : (cut, (int)(fileStart / pieceLength), (int)keepFrom - 1);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ZeroData { public long From, To; }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle handle, uint code, ref ZeroData input, int inSize, IntPtr output, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input, int inSize, IntPtr output, int outSize, out int returned, IntPtr overlapped);

    const uint FsctlSetSparse = 0x900C4, FsctlSetZeroData = 0x980C8;

    /// <summary>
    /// Frees the first <paramref name="length"/> bytes of the file in place, its size unchanged: NTFS
    /// deallocates a zeroed range of a sparse file. 0, else the Win32 error (or the exception's HRESULT).
    /// </summary>
    public static int Free(string path, long length)
    {
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            if (!DeviceIoControl(file, FsctlSetSparse, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero)) return Marshal.GetLastWin32Error();
            var range = new ZeroData { From = 0, To = length };
            return DeviceIoControl(file, FsctlSetZeroData, ref range, Marshal.SizeOf<ZeroData>(), IntPtr.Zero, 0, out _, IntPtr.Zero) ? 0 : Marshal.GetLastWin32Error();
        }
        catch (Exception e)
        {
            return e.HResult;
        }
    }

    /// <summary>
    /// MonoTorrent's own HTTP server over <paramref name="stream"/> — the one CreateHttpStreamAsync
    /// makes, which takes only its own LocalStream. ponytail: its constructor is internal, so this
    /// is reflection pinned to MonoTorrent 3.0.2 (Smoke checks it); our own range server if it moves.
    /// </summary>
    public static IHttpStream Serve(string prefix, Stream stream) =>
        (IHttpStream)Activator.CreateInstance(
            typeof(IHttpStream).Assembly.GetType("MonoTorrent.Streaming.HttpStream", throwOnError: true)!,
            BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { prefix, stream }, null)!;
}

/// <summary>
/// The player's view of the file (MonoTorrent's LocalStream), held still while a roll stops and
/// restarts the torrent: stopped, LocalStream no longer waits for a missing piece — it reads
/// whatever is on disk. A read waiting on a piece is cancelled, and asked again once the roll is done.
/// </summary>
public sealed class RollingStream : Stream
{
    readonly Stream inner;
    readonly SemaphoreSlim gate = new(1, 1);
    CancellationTokenSource? reading;
    TaskCompletionSource? rolling;

    public RollingStream(Stream inner) => this.inner = inner;

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
    {
        while (true)
        {
            if (rolling is { } roll) await roll.Task.WaitAsync(ct);
            await gate.WaitAsync(ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reading = cts;
            try
            {
                if (rolling is not null) continue;
                return await inner.ReadAsync(buffer, offset, count, cts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // A roll cut in: ask again after it.
            }
            finally
            {
                reading = null;
                gate.Release();
            }
        }
    }

    /// <summary>Runs <paramref name="roll"/> with no read in flight, and none starting until it is done.</summary>
    public async Task Hold(Func<Task> roll)
    {
        var done = rolling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            while (!await gate.WaitAsync(100))
            {
                try { reading?.Cancel(); } catch (ObjectDisposedException) { }
            }
            try { await roll(); }
            finally { gate.Release(); }
        }
        finally
        {
            rolling = null;
            done.TrySetResult();
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override long Length => inner.Length;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
