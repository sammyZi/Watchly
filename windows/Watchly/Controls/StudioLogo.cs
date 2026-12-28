using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Watchly.Core;

namespace Watchly.Controls;

/// <summary>A studio's or network's logo in its own colours, readable on dark — core BrowseParts.kt StudioPlate.</summary>
public static class StudioLogo
{
    /// <summary>Dark under a logo on a light page too: see <see cref="Tmdb.LogoOnDark"/>.</summary>
    static readonly Brush Plate = Dark();

    static Brush Dark()
    {
        var brush = new LinearGradientBrush(Color.FromRgb(0x34, 0x34, 0x3A), Color.FromRgb(0x1B, 0x1B, 0x1F), new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    /// <summary>The finished pictures. A failure is not kept: the next showing tries again.</summary>
    static readonly ConcurrentDictionary<string, Task<BitmapSource?>> made = new();

    static Task<BitmapSource?> Load(string url) => made.GetOrAdd(url, _ => Task.Run(async () =>
    {
        var logo = await ImageUrl.Fetch(url);
        if (logo is null) { made.TryRemove(url, out var gone); return null; }
        // Straight alpha: what LogoOnDark reads.
        var straight = new FormatConvertedBitmap(logo, PixelFormats.Bgra32, null, 0);
        int w = straight.PixelWidth, h = straight.PixelHeight;
        var pixels = new uint[w * h];
        straight.CopyPixels(pixels, w * 4, 0);
        Tmdb.LogoOnDark(pixels);
        var done = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        done.Freeze();
        return (BitmapSource?)done;
    }));

    /// <summary>
    /// The logo, no larger than <paramref name="maxWidth"/> by <paramref name="maxHeight"/>, or the studio's name when there
    /// is none to show. <paramref name="plate"/>: on a dark rounded plate, every one of a size whatever the logo's shape,
    /// half as wide again as the logo may be and twice as tall. Otherwise bare, which reads only over dark art.
    /// </summary>
    public static FrameworkElement Make(Studio studio, double maxWidth, double maxHeight, bool plate)
    {
        var box = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        // On a light page the title's own logo has this too (Ui.TitleMark): this one is made for dark.
        if (!plate && Theme.IsLight) box.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 16, ShadowDepth = 0, Opacity = 0.7 };
        System.Windows.Automation.AutomationProperties.SetName(box, studio.Name);
        void Name()
        {
            var name = new TextBlock { Text = studio.Name, Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = maxWidth, MaxHeight = Math.Max(maxHeight, 42) };
            box.Children.Add(Words.AsWritten(name));
        }
        void Show(BitmapSource? logo)
        {
            if (logo is null) { Name(); return; }
            var image = new Image { Source = logo, Stretch = Stretch.Uniform, MaxWidth = maxWidth, MaxHeight = maxHeight };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            box.Children.Add(image);
        }
        async void Later(Task<BitmapSource?> logo)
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
