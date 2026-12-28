using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Watchly;

/// <summary>Light / dark / follow Windows — src/theme.ts's ThemeProvider.</summary>
public static class Theme
{
    static string mode = "system";
    static bool listening;

    public static bool IsLight { get; private set; }

    public static event Action? Changed;

    static bool SystemLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch
        {
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>
    /// The title bar in the app's colours: black in dark, white in light. Windows
    /// 11 takes an exact caption colour; Windows 10 only has the dark switch.
    /// </summary>
    public static void TitleBar(Window window)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dark = IsLight ? 0 : 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        var page = (Color)Application.Current.Resources["BgColor"];
        var caption = IsLight ? page.B << 16 | page.G << 8 | page.R : 0; // COLORREF, 0x00BBGGRR
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int)); // DWMWA_CAPTION_COLOR
        var text = IsLight ? 0x001A1412 : 0x00FAF5F3;
        DwmSetWindowAttribute(hwnd, 36, ref text, sizeof(int));    // DWMWA_TEXT_COLOR
    }

    public static void Apply(string next)
    {
        mode = next;
        if (!listening)
        {
            listening = true;
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category == UserPreferenceCategory.General && mode == "system")
                    Application.Current?.Dispatcher.BeginInvoke(() => Apply("system"));
            };
        }
        // Before the return below: a launch in dark stops there, App.xaml having loaded Dark already.
        Application.Current.Resources["PageBg"] ??= PageBrush((Color)Application.Current.Resources["BgColor"]);
        var light =mode == "light" || (mode == "system" && SystemLight());
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        if (dictionaries.Count > 0 && IsLight == light && dictionaries[0].Source is not null)
        {
            PaintAccent();
            return;
        }
        IsLight = light;
        var palette = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Theme/{(light ? "Light" : "Dark")}.xaml") };
        if (dictionaries.Count == 0) dictionaries.Add(palette);
        else dictionaries[0] = palette;
        Application.Current.Resources["PageBg"] = PageBrush((Color)palette["BgColor"]);
        PaintAccent();
        Changed?.Invoke();
    }

    static bool amoled;

    /// <summary>Dark pages in pure black, for OLED screens — core Theme.kt's BLACK palette. The light theme is unchanged.</summary>
    public static void SetAmoled(bool on)
    {
        amoled = on;
        PaintAccent();
    }

    static bool tinted;

    /// <summary>Pages, cards and lines with a little of the accent in them — core Theme.kt's Ink.tinted.</summary>
    public static void SetTint(bool on)
    {
        if (tinted == on) return;
        tinted = on;
        PaintAccent();
        Changed?.Invoke();
    }

    /// <summary>
    /// core's BLACK: the page black, cards only just above it, to be told apart. No grain, which would grey it. And the
    /// tint, in core's amounts; pure black pages stay black, their cards take it.
    /// </summary>
    static void PaintPages()
    {
        var res = Application.Current.Resources;
        var pure = amoled && !IsLight;
        if (!pure && !tinted)
        {
            if (!painted) return;
            painted = false;
            foreach (var k in new[] { "BgColor", "Bg", "Surface", "SurfaceAlt", "Line" }) res.Remove(k);
            res["PageBg"] = PageBrush((Color)res["BgColor"]);
            return;
        }
        // From the palette itself: asked of the app, it would be what was painted over it last time.
        var palette = res.MergedDictionaries[0];
        Color Page(string key, byte black, double accent)
        {
            var c = pure ? Color.FromRgb(black, black, black) : ((SolidColorBrush)palette[key]).Color;
            return tinted ? Lerp(c, AccentColor, accent) : c;
        }
        var bg = pure ? Colors.Black : Page("Bg", 0, 0.06);
        res["BgColor"] = bg;
        res["Bg"] = Frozen(bg);
        res["Surface"] = Frozen(Page("Surface", 0x0a, 0.10));
        res["SurfaceAlt"] = Frozen(Page("SurfaceAlt", 0x16, 0.14));
        res["Line"] = Frozen(Page("Line", 0x24, 0.18));
        res["PageBg"] = pure ? Frozen(bg) : PageBrush(bg);
        painted = true;
    }

    /// <summary>The overrides above are in: taking them out puts the palette's own page back.</summary>
    static bool painted;

    static int accent;

    /// <summary>The accent picked in Settings (ARGB; 0 is the phone's red), painted over the palette's own red.</summary>
    public static void SetAccent(int argb)
    {
        accent = argb;
        PaintAccent();
        // The pages took the new colour too, and what is painted by hand follows them.
        if (tinted) Changed?.Invoke();
    }

    static Color AccentColor => accent == 0 ? Color.FromRgb(0xb8, 0x1d, 0x24) : Color.FromRgb((byte)(accent >> 16), (byte)(accent >> 8), (byte)accent);

    /// <summary>
    /// Accent, its soft tint and the text on it as app-level brushes, which win over the palette's; with the
    /// red, none, so the palette's own hand-picked ones stand. Every use is a DynamicResource: it all repaints.
    /// </summary>
    static void PaintAccent()
    {
        PaintPages();
        var res = Application.Current.Resources;
        res["AccentGlow"] = AccentGlow();
        if (accent == 0)
        {
            res.Remove("Accent");
            res.Remove("AccentSoft");
            res.Remove("OnAccent");
            return;
        }
        var c = AccentColor;
        res["Accent"] = Frozen(c);
        res["AccentSoft"] = Frozen(IsLight ? Lerp(Colors.White, c, 0.1) : Lerp((Color)res["BgColor"], c, 0.17));
        // Dark on a pale accent (white), as core's Ink.onAccent.
        static double Lin(byte v) => v / 255.0 <= 0.04045 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
        var luminance = 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        res["OnAccent"] = Frozen(luminance > 0.5 ? Color.FromRgb(0x14, 0x14, 0x14) : Colors.White);
    }

    public static bool Amoled => amoled;

    /// <summary>core Theme.kt's toneOf: a picture's vivid hue, not its muddy average. Pixels as 0xAARRGGBB.</summary>
    public static int? ToneOf(int[] pixels)
    {
        if (pixels.Length == 0) return null;
        const int buckets = 12;
        var weight = new double[buckets];
        var sum = new double[buckets, 3];
        var grey = new double[3];
        foreach (var p in pixels)
        {
            double r = (p >> 16 & 255) / 255.0, g = (p >> 8 & 255) / 255.0, b = (p & 255) / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            grey[0] += r; grey[1] += g; grey[2] += b;
            var s = max == 0 ? 0 : (max - min) / max;
            if (s < 0.2 || max < 0.15) continue;
            var hue = Hue(r, g, b);
            var k = Math.Clamp((int)(hue / (360.0 / buckets)), 0, buckets - 1);
            var w = s * max;
            weight[k] += w;
            sum[k, 0] += r * w; sum[k, 1] += g * w; sum[k, 2] += b * w;
        }
        var best = 0;
        for (var i = 1; i < buckets; i++) if (weight[i] > weight[best]) best = i;
        var vivid = weight[best] >= pixels.Length * 0.1 * 0.3;
        int Channel(int c) => Math.Clamp((int)Math.Round((vivid ? sum[best, c] / weight[best] : grey[c] / pixels.Length) * 255), 0, 255);
        return unchecked((int)0xFF000000) | Channel(0) << 16 | Channel(1) << 8 | Channel(2);
    }

    static double Hue(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        var h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return h < 0 ? h + 360 : h;
    }

    static Color Hsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    /// <summary>core Theme.kt's pageTones: a title page's top and foot in its artwork's tone, for the theme in use.</summary>
    public static (Color Top, Color Foot) PageTones(int tone)
    {
        double r = (tone >> 16 & 255) / 255.0, g = (tone >> 8 & 255) / 255.0, b = (tone & 255) / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        var h = Hue(r, g, b);
        var s = Math.Min(max == 0 ? 0 : d / max, 0.65);
        return !IsLight
            ? (Hsv(h, s * 0.9, 0.25), Hsv(h, s * 0.85, amoled ? 0.11 : 0.16))
            : (Hsv(h, s * 0.32, 0.94), Hsv(h, s * 0.12, 0.985));
    }

    /// <summary>The tone of the picture at <paramref name="url"/>, from a 40px copy; null if it won't load.</summary>
    public static async Task<int?> ArtTone(string url)
    {
        if (await Controls.ImageUrl.Fetch(url, 40) is not { } bitmap) return null;
        var bgra = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var pixels = new int[bgra.PixelWidth * bgra.PixelHeight];
        bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
        return ToneOf(pixels);
    }

    /// <summary>
    /// "Cinematic" (mobile Detail.kt's blurredBackdrop and CinematicBackdrop): a tiny copy of the picture, blurred and
    /// washed with the page's colour so the words over it read; stretched to the window it is soft. One small bitmap,
    /// not a live blur, which would be drawn again with every scroll. Null if the picture won't load.
    /// </summary>
    public static async Task<BitmapSource?> Cinematic(string url)
    {
        if ((await Controls.ImageUrl.Fetch(Controls.ImageUrl.SmallArt(url), 128) ?? await Controls.ImageUrl.Fetch(url, 128)) is not { } bitmap) return null;
        var bgra = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var px = new int[w * h];
        bgra.CopyPixels(px, w * 4, 0);
        var scratch = new int[px.Length];
        var radius = Math.Max(Math.Min(w, h) / 12, 2);
        // Three box passes each way come out close to a gaussian.
        for (var i = 0; i < 3; i++)
        {
            Blur(px, scratch, w, h, radius, true);
            Blur(scratch, px, w, h, radius, false);
        }
        var page = (Color)Application.Current.Resources["BgColor"];
        // Light pages keep dark words: a heavier wash than dark pages need.
        var (top, mid, foot) = IsLight ? (0.55, 0.68, 0.8) : (0.34, 0.48, 0.64);
        for (var y = 0; y < h; y++)
        {
            var at = (double)y / Math.Max(1, h - 1);
            var wash = at < 0.55 ? top + (mid - top) * at / 0.55 : mid + (foot - mid) * (at - 0.55) / 0.45;
            for (var x = y * w; x < (y + 1) * w; x++)
            {
                var by = Math.Max(wash, WashFor(px[x], page));
                int Mix(int shift, byte over) => (int)((px[x] >> shift & 255) * (1 - by) + over * by);
                px[x] = unchecked((int)0xFF000000) | Mix(16, page.R) << 16 | Mix(8, page.G) << 8 | Mix(0, page.B);
            }
        }
        var made = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        made.Freeze();
        return made;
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

    static SolidColorBrush Frozen(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    static Color Lerp(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>core Theme.kt's accentGlow light: the hue turned 25° warmer, a little paler, at full brightness (orange in the red).</summary>
    static Color Warmer(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        var h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        h = ((h + 25) % 360 + 360) % 360;
        var s = max == 0 ? 0 : d / max * 0.75;
        double x = s * (1 - Math.Abs(h / 60 % 2 - 1)), m = 1 - s;
        var (r1, g1, b1) = h < 60 ? (s, x, 0.0) : h < 120 ? (x, s, 0.0) : h < 180 ? (0.0, s, x) : h < 240 ? (0.0, x, s) : h < 300 ? (x, 0.0, s) : (s, 0.0, x);
        return Color.FromRgb((byte)((r1 + m) * 255), (byte)((g1 + m) * 255), (byte)((b1 + m) * 255));
    }

    /// <summary>
    /// The primary button's grainy red glow — core's Modifier.glow(accentGlow(), 0.85f, 1.1f) on the
    /// phone and TV: a deep base, the red, and a warm light rising from below the right-hand end,
    /// with film grain over it. The same in light and dark, like the accent.
    /// </summary>
    public static Brush AccentGlow()
    {
        var accent = AccentColor;
        var deep = Lerp(accent, Colors.Black, 0.45);
        var warm = Lerp(accent, Warmer(accent), 0.6);
        var all = new RectangleGeometry(new Rect(0, 0, 1, 1));
        // A circle 0.95 of the button's width across, on a button about three times as wide as tall.
        var glow = new RadialGradientBrush(new GradientStopCollection { new(warm, 0), new(accent, 0.5), new(deep, 1) })
        {
            Center = new Point(0.85, 1.1), GradientOrigin = new Point(0.85, 1.1), RadiusX = 0.95, RadiusY = 2.9,
        };
        var layers = new DrawingGroup();
        layers.Children.Add(new GeometryDrawing(new SolidColorBrush(deep), null, all));
        layers.Children.Add(new GeometryDrawing(glow, null, all));
        layers.Children.Add(new ImageDrawing(Grain(), new Rect(0, 0, 1, 1)));
        var brush = new DrawingBrush(layers) { Stretch = Stretch.Fill };
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// The page: its colour with core Theme.kt's film grain already in it, one opaque tile, so whatever
    /// lies on the page or covers it (a layer, the rail, the header) is the same surface. Under half the
    /// phone's strength: across a whole monitor the same noise read as static.
    /// </summary>
    static Brush PageBrush(Color page)
    {
        const int w = 256, h = 256;
        var px = new byte[w * h * 4];
        var random = new Random(7);
        for (var i = 0; i < px.Length; i += 4)
        {
            var noise = random.Next(2) * 255;
            var a = random.Next(23) / 255.0 * 0.45;
            px[i] = (byte)(page.B + (noise - page.B) * a);
            px[i + 1] = (byte)(page.G + (noise - page.G) * a);
            px[i + 2] = (byte)(page.R + (noise - page.R) * a);
            px[i + 3] = 255;
        }
        var tile = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        tile.Freeze();
        var brush = new ImageBrush(tile) { TileMode = TileMode.Tile, Stretch = Stretch.None, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, w, h) };
        brush.Freeze();
        return brush;
    }

    /// <summary>Fine black-and-white noise, at most 22/255 opaque — about a button's size, so barely stretched.</summary>
    static BitmapSource Grain()
    {
        const int w = 256, h = 80;
        var px = new byte[w * h * 4];
        var random = new Random(7);
        for (var i = 0; i < px.Length; i += 4)
        {
            var v = (byte)(random.Next(2) * 255);
            px[i] = px[i + 1] = px[i + 2] = v;
            px[i + 3] = (byte)random.Next(23);
        }
        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
