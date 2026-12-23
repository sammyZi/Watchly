using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Watchly.Core;

namespace Watchly.Controls;

/// <summary>
/// windows/Watchly/Controls/Converters.cs ImageUrl: web pictures fetched and decoded off the UI thread,
/// kept on disk (LocalRoot/images) and the last few hundred in memory, so a card scrolled back into view
/// doesn't fetch its poster again.
/// </summary>
public static class Images
{
    static readonly Dictionary<string, Task<Bitmap?>> Recent = new();
    static readonly Queue<string> Order = new();
    const int Max = 300;
    static readonly string DiskCache = Path.Combine(Paths.LocalRoot, "images");
    static readonly SemaphoreSlim Fetching = new(6);

    public static Task<Bitmap?> Fetch(string? url, int width = 0)
    {
        if (!History.IsRemote(url)) return Task.FromResult<Bitmap?>(null);
        var key = $"{width}|{url}";
        lock (Recent)
        {
            if (Recent.TryGetValue(key, out var hit)) return hit;
            var task = Task.Run(async () => await Decode(url!, width) ?? await Retry(url!, width));
            Recent[key] = task;
            Order.Enqueue(key);
            while (Order.Count > Max) Recent.Remove(Order.Dequeue());
            // A failure is not kept: the next showing tries again.
            task.ContinueWith(t => { if (t.Result is null) lock (Recent) Recent.Remove(key); }, TaskScheduler.Default);
            return task;
        }
    }

    static async Task<Bitmap?> Retry(string url, int width)
    {
        await Task.Delay(5000);
        return await Decode(url, width);
    }

    static async Task<Bitmap?> Decode(string url, int width)
    {
        var file = Path.Combine(DiskCache, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(url))));
        try
        {
            byte[] bytes;
            if (File.Exists(file)) bytes = await File.ReadAllBytesAsync(file);
            else
            {
                await Fetching.WaitAsync();
                try { bytes = await Net.Http.GetByteArrayAsync(url); }
                finally { Fetching.Release(); }
                Directory.CreateDirectory(DiskCache);
                var part = $"{file}.{Guid.NewGuid():N}.part";
                await File.WriteAllBytesAsync(part, bytes);
                File.Move(part, file, true);
            }
            using var stream = new MemoryStream(bytes);
            return width > 0 ? Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.MediumQuality) : new Bitmap(stream);
        }
        catch
        {
            try { File.Delete(file); } catch { }
            return null;
        }
    }

    /// <summary>The same picture at a third of the width: enough for a card, and there sooner.</summary>
    public static string? SmallArt(string? url) => url?.Replace("metahub.space/background/medium/", "metahub.space/background/small/");

    /// <summary>A picture's pixels as 0xAARRGGBB, from a copy <paramref name="width"/> wide; null if it won't load.</summary>
    public static async Task<(int[] Pixels, int Width, int Height)?> Pixels(string? url, int width)
    {
        if (await Fetch(url, width) is not { } bitmap) return null;
        var size = bitmap.PixelSize;
        var pixels = new int[size.Width * size.Height];
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { bitmap.CopyPixels(new PixelRect(size), pin.AddrOfPinnedObject(), pixels.Length * 4, size.Width * 4); }
        catch { return null; }
        finally { pin.Free(); }
        // Bgra8888 reads as 0xAARRGGBB already; Rgba8888 has red and blue the other way round.
        if (bitmap.Format == Avalonia.Platform.PixelFormats.Rgba8888)
            for (var i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                pixels[i] = (int)(((uint)p & 0xFF00FF00) | ((uint)p >> 16 & 0xFF) | ((uint)p & 0xFF) << 16);
            }
        return (pixels, size.Width, size.Height);
    }

    /// <summary>An Image that fills in when the picture lands; nothing shows if it never does.</summary>
    public static Image View(string? url, int width = 0, Stretch stretch = Stretch.UniformToFill)
    {
        var image = new Image { Stretch = stretch };
        Into(image, url, width);
        return image;
    }

    public static void Into(Image image, string? url, int width = 0, Action<bool>? done = null)
    {
        var task = Fetch(url, width);
        if (task.IsCompletedSuccessfully)
        {
            image.Source = task.Result;
            done?.Invoke(task.Result is not null);
            return;
        }
        task.ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            var b = t.IsCompletedSuccessfully ? t.Result : null;
            if (b is not null) image.Source = b;
            done?.Invoke(b is not null);
        }), TaskScheduler.Default);
    }
}
