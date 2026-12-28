using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace Watchly;

/// <summary>
/// windows/Watchly/Theme: the same two palettes (Dark.xaml, Light.xaml), the AMOLED black and the
/// picked accent, as app resources every control reads with DynamicResource / SetResourceReference.
/// "system" follows the desktop's light or dark preference as Avalonia reports it.
/// </summary>
public static class Theme
{
    static readonly Dictionary<string, string> Dark = new()
    {
        ["Control"] = "#222222", ["Bg"] = "#0a0a0a", ["Surface"] = "#181818", ["SurfaceAlt"] = "#262626", ["Line"] = "#333333",
        ["Text"] = "#ffffff", ["Muted"] = "#b3b3b3", ["Faint"] = "#7a7a7a", ["Accent"] = "#b81d24", ["AccentSoft"] = "#2a0d0f",
        ["OnAccent"] = "#ffffff", ["Danger"] = "#ff5a4e", ["DangerSoft"] = "#2c1412", ["Good"] = "#46d369", ["GoodSoft"] = "#10281a",
        ["Warn"] = "#ffb340", ["WarnSoft"] = "#2b2011", ["Imdb"] = "#f5c518", ["Tint"] = "#1fffffff", ["TintHi"] = "#38ffffff",
        ["TintLo"] = "#14ffffff", ["Stroke"] = "#12ffffff", ["Scrim"] = "#8c000000",
    };

    static readonly Dictionary<string, string> Light = new()
    {
        ["Control"] = "#ffffff", ["Bg"] = "#f6f2ee", ["Surface"] = "#ffffff", ["SurfaceAlt"] = "#eae4de", ["Line"] = "#ddd5ce",
        ["Text"] = "#141414", ["Muted"] = "#575757", ["Faint"] = "#8a8a8a", ["Accent"] = "#b81d24", ["AccentSoft"] = "#fbe9ea",
        ["OnAccent"] = "#ffffff", ["Danger"] = "#d32f2f", ["DangerSoft"] = "#fdecea", ["Good"] = "#1e8e3e", ["GoodSoft"] = "#e6f4ea",
        ["Warn"] = "#b26a00", ["WarnSoft"] = "#fff4e0", ["Imdb"] = "#f5c518", ["Tint"] = "#1f141414", ["TintHi"] = "#38141414",
        ["TintLo"] = "#14141414", ["Stroke"] = "#14141414", ["Scrim"] = "#8c000000",
    };

    static string mode = "dark";
    static bool amoled;
    static int accent;

    public static bool IsLight { get; private set; }
    public static bool Amoled => amoled;
    public static event Action? Changed;

    public static void Apply(string next)
    {
        mode = next;
        var app = Application.Current!;
        IsLight = mode == "light" || (mode == "system" && app.PlatformSettings?.GetColorValues().ThemeVariant == Avalonia.Platform.PlatformThemeVariant.Light);
        app.RequestedThemeVariant = IsLight ? ThemeVariant.Light : ThemeVariant.Dark;
        Paint();
        Changed?.Invoke();
    }

    public static void SetAmoled(bool on) { amoled = on; Paint(); }

    public static void SetAccent(int argb)
    {
        accent = argb;
        Paint();
        // The pages took the new colour too, and what is painted by hand follows them.
        if (tinted) Changed?.Invoke();
    }

    static bool tinted;

    /// <summary>Pages, cards and lines with a little of the accent in them — core Theme.kt's Ink.tinted.</summary>
    public static void SetTint(bool on)
    {
        if (tinted == on) return;
        tinted = on;
        Paint();
        Changed?.Invoke();
    }

    static void Paint()
    {
        var res = Application.Current!.Resources;
        foreach (var (key, hex) in IsLight ? Light : Dark) res[key] = new SolidColorBrush(Color.Parse(hex));
        if (amoled && !IsLight)
        {
            res["Bg"] = new SolidColorBrush(Colors.Black);
            res["Surface"] = new SolidColorBrush(Color.FromRgb(0x0a, 0x0a, 0x0a));
            res["SurfaceAlt"] = new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x16));
            res["Line"] = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x24));
        }
        var a = AccentColor;
        // In core's amounts; pure black pages stay black, their cards take it.
        if (tinted)
            foreach (var (key, much) in new[] { ("Bg", 0.06), ("Surface", 0.10), ("SurfaceAlt", 0.14), ("Line", 0.18) })
                if ((key != "Bg" || !amoled || IsLight) && res[key] is ISolidColorBrush { Color: var c })
                    res[key] = new SolidColorBrush(Color.FromRgb((byte)(c.R + (a.R - c.R) * much), (byte)(c.G + (a.G - c.G) * much), (byte)(c.B + (a.B - c.B) * much)));
        if (accent != 0)
        {
            res["Accent"] = new SolidColorBrush(a);
            res["AccentSoft"] = new SolidColorBrush(Color.FromArgb(IsLight ? (byte)0x22 : (byte)0x33, a.R, a.G, a.B));
            res["OnAccent"] = new SolidColorBrush(0.299 * a.R + 0.587 * a.G + 0.114 * a.B > 170 ? Colors.Black : Colors.White);
        }
        // Fluent's own controls (switches, sliders, selections) in Watchly's accent, not the OS blue.
        var fluent = res["Accent"] is ISolidColorBrush accentBrush ? accentBrush.Color : a;
        foreach (var k in new[] { "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3" })
            res[k] = fluent;
        res["PageBg"] = res["Bg"];
        res["AccentGlow"] = res["Accent"];
    }

    /// <summary>
    /// "Cinematic" (mobile Detail.kt's blurredBackdrop and CinematicBackdrop): a tiny copy of the picture, blurred and
    /// washed with the page's colour so the words over it read; stretched to the window it is soft. One small bitmap,
    /// not a live blur, which would be drawn again with every scroll. Null if the picture won't load.
    /// </summary>
    public static Task<Bitmap?> Cinematic(string url)
    {
        var page = Brush("Bg") is ISolidColorBrush b ? b.Color : Colors.Black;
        // Light pages keep dark words: a heavier wash than dark pages need.
        var (top, mid, foot) = IsLight ? (0.55, 0.68, 0.8) : (0.34, 0.48, 0.64);
        return Task.Run(async () =>
        {
            if ((await Controls.Images.Pixels(Controls.Images.SmallArt(url), 128) ?? await Controls.Images.Pixels(url, 128)) is not var (px, w, h)) return null;
            Blur(px, w, h, Math.Max(Math.Min(w, h) / 12, 2));
            for (var y = 0; y < h; y++)
            {
                var at = (double)y / Math.Max(1, h - 1);
                var wash = at < 0.55 ? top + (mid - top) * at / 0.55 : mid + (foot - mid) * (at - 0.55) / 0.45;
                for (var x = y * w; x < (y + 1) * w; x++)
                {
                    var by = Math.Max(wash, WashFor(px[x], page));
                    int Mix(int shift, byte over) => (int)((px[x] >> shift & 255) * (1 - by) + over * by);
                    px[x] = Mix(16, page.R) << 16 | Mix(8, page.G) << 8 | Mix(0, page.B);
                }
            }
            return Picture(px, w, h);
        });
    }

    /// <summary>The player's loading screen: the picture out of focus, a small copy blurred once.</summary>
    public static Task<Bitmap?> Soft(string url) => Task.Run(async () =>
    {
        if (await Controls.Images.Pixels(url, 480) is not var (px, w, h)) return null;
        Blur(px, w, h, 2);
        return Picture(px, w, h);
    });

    static Bitmap? Picture(int[] px, int w, int h)
    {
        for (var i = 0; i < px.Length; i++) px[i] |= unchecked((int)0xFF000000);
        var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { return new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque, pin.AddrOfPinnedObject(), new PixelSize(w, h), new Avalonia.Vector(96, 96), w * 4); }
        finally { pin.Free(); }
    }

    /// <summary>
    /// Calibration knobs: how bright a dark page's backdrop may get, and from where it is eased to that. The grey words
    /// and the rail (Faint, 122) need it: a white picture washed like any other was a grey they vanished in.
    /// </summary>
    const double Brightest = 56, EaseFrom = 32;

    /// <summary>How much of the page's colour a blurred pixel takes to stay under <see cref="Brightest"/>; none on a light page, whose wash is heavy.</summary>
    static double WashFor(int p, Color page)
    {
        static double Luma(int r, int g, int b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;
        double l = Luma(p >> 16 & 255, p >> 8 & 255, p & 255), under = Luma(page.R, page.G, page.B);
        if (under > 127 || l <= EaseFrom) return 0;
        // Eased, not cut: the picture's own light and shade still show in what is brought down.
        const double room = Brightest - EaseFrom;
        var to = EaseFrom + room * (1 - Math.Exp(-(l - EaseFrom) / (2 * room)));
        return (l - to) / (l - under);
    }

    /// <summary>In place: three box passes each way come out close to a gaussian.</summary>
    static void Blur(int[] px, int w, int h, int radius)
    {
        var scratch = new int[px.Length];
        for (var i = 0; i < 3; i++)
        {
            Blur(px, scratch, w, h, radius, true);
            Blur(scratch, px, w, h, radius, false);
        }
    }

    /// <summary>One running-sum box blur along every row (or column), the edges held.</summary>
    static void Blur(int[] from, int[] to, int w, int h, int r, bool across)
    {
        int length = across ? w : h, step = across ? 1 : w, n = 2 * r + 1;
        for (var line = 0; line < (across ? h : w); line++)
        {
            var start = across ? line * w : line;
            int red = 0, green = 0, blue = 0;
            void Add(int i, int sign)
            {
                var p = from[start + Math.Clamp(i, 0, length - 1) * step];
                red += sign * (p >> 16 & 255);
                green += sign * (p >> 8 & 255);
                blue += sign * (p & 255);
            }
            for (var i = -r; i <= r; i++) Add(i, 1);
            for (var i = 0; i < length; i++)
            {
                to[start + i * step] = red / n << 16 | green / n << 8 | blue / n;
                Add(i + r + 1, 1);
                Add(i - r, -1);
            }
        }
    }

    static Color AccentColor => accent == 0 ? Color.FromRgb(0xb8, 0x1d, 0x24) : Color.FromRgb((byte)(accent >> 16), (byte)(accent >> 8), (byte)accent);

    /// <summary>The page's colour now, for code that paints with a fixed brush.</summary>
    public static IBrush Brush(string key) => Application.Current!.Resources.TryGetResource(key, null, out var v) && v is IBrush b ? b : Brushes.Transparent;
}
