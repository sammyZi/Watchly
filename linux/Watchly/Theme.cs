using Avalonia;
using Avalonia.Media;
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

    public static void SetAccent(int argb) { accent = argb; Paint(); }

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

    static Color AccentColor => accent == 0 ? Color.FromRgb(0xb8, 0x1d, 0x24) : Color.FromRgb((byte)(accent >> 16), (byte)(accent >> 8), (byte)accent);

    /// <summary>The page's colour now, for code that paints with a fixed brush.</summary>
    public static IBrush Brush(string key) => Application.Current!.Resources.TryGetResource(key, null, out var v) && v is IBrush b ? b : Brushes.Transparent;
}
