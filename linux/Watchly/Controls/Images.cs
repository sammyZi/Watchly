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
