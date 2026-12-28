using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Watchly.Core;

namespace Watchly.Controls;

/// <summary>windows/Watchly/Controls/StudioLogo.cs: a studio's or network's logo in its own colours, readable on dark.</summary>
public static class StudioLogo
{
    /// <summary>Dark under a logo on a light page too: see <see cref="Tmdb.LogoOnDark"/>.</summary>
    static readonly IBrush Plate = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.FromRgb(0x34, 0x34, 0x3A), 0), new GradientStop(Color.FromRgb(0x1B, 0x1B, 0x1F), 1) },
    };

    /// <summary>The finished pictures. A failure is not kept: the next showing tries again.</summary>
    static readonly ConcurrentDictionary<string, Task<Bitmap?>> made = new();

    static Task<Bitmap?> Load(string url) => made.GetOrAdd(url, _ => Task.Run(async () =>
    {
        if (await Images.Fetch(url) is not { } logo || await Images.Pixels(url, 0) is not var (raw, w, h)) { made.TryRemove(url, out var gone); return null; }
        var pixels = MemoryMarshal.Cast<int, uint>(raw).ToArray();
        // Straight alpha: what LogoOnDark reads. A decoded PNG comes multiplied by it.
        if (logo.AlphaFormat != AlphaFormat.Unpremul)
            for (var i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                var a = p >> 24;
                if (a is 0 or 255) continue;
                uint Straight(int shift) => Math.Min(255, ((p >> shift & 255) * 255 + a / 2) / a) << shift;
                pixels[i] = a << 24 | Straight(16) | Straight(8) | Straight(0);
            }
        Tmdb.LogoOnDark(pixels);
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { return (Bitmap?)new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, pin.AddrOfPinnedObject(), new PixelSize(w, h), new Vector(96, 96), w * 4); }
        finally { pin.Free(); }
    }));

    /// <summary>
    /// The logo, no larger than <paramref name="maxWidth"/> by <paramref name="maxHeight"/>, or the studio's name when there
    /// is none to show. <paramref name="plate"/>: on a dark rounded plate, every one of a size whatever the logo's shape,
    /// half as wide again as the logo may be and twice as tall. Otherwise bare, which reads only over dark art.
    /// </summary>
    public static Control Make(Studio studio, double maxWidth, double maxHeight, bool plate)
    {
        var box = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        // On a light page the title's own logo has this too (Ui.TitleMark): this one is made for dark.
        if (!plate && Watchly.Theme.IsLight) box.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 16, OffsetX = 0, OffsetY = 0, Opacity = 0.7 };
        Avalonia.Automation.AutomationProperties.SetName(box, studio.Name);
        void Name()
        {
            var name = new TextBlock { Text = studio.Name, Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = maxWidth, MaxHeight = Math.Max(maxHeight, 42) };
            box.Children.Add(Words.AsWritten(name));
        }
        void Show(Bitmap? logo)
        {
            if (logo is null) { Name(); return; }
            var image = new Image { Source = logo, Stretch = Stretch.Uniform, MaxWidth = maxWidth, MaxHeight = maxHeight };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            box.Children.Add(image);
        }
        async void Later(Task<Bitmap?> logo)
        {
            try { Show(await logo); }
            catch (Exception e) when (e is not OutOfMemoryException) { Name(); }
        }
        if (studio.Logo is null) Name();
        else if (Load(studio.Logo) is { IsCompletedSuccessfully: true } ready) Show(ready.Result);
        else Later(Load(studio.Logo));
        return plate ? new Border { Width = Math.Round(maxWidth * 1.52), Height = maxHeight * 2, CornerRadius = new CornerRadius(12), Background = Plate, Child = box } : box;
    }
}
