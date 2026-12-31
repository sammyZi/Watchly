using System.Windows;
using System.Windows.Media;

namespace Watchly.Controls;

/// <summary>
/// Line icons. The player's, and those it shares with the pages, are Lucide's own path data —
/// the drawables the phone draws (icons-lucide-android) — and the rest are Feather, which Lucide
/// grew out of. Each is the icon's 24×24 SVG as path data, stroked 2px with round caps, so it
/// scales to any size and takes its colour from <see cref="Foreground"/>.
/// </summary>
public sealed class Icon : FrameworkElement
{
    static Icon()
    {
        foreach (var (name, data) in Glyphs)
        {
            var geometry = Geometry.Parse(data);
            geometry.Freeze();
            Parsed[name] = geometry;
        }
    }

    static readonly Dictionary<string, Geometry> Parsed = new();

    /// <summary>With a point in 7.5 whatever Windows is set to: a Brazilian PC's "7,5" is two numbers here, and Watchly didn't open.</summary>
    static string Circle(double cx, double cy, double r) =>
        FormattableString.Invariant($"M{cx - r},{cy} A{r},{r} 0 1 0 {cx + r},{cy} A{r},{r} 0 1 0 {cx - r},{cy} Z ");

    /// <summary>Lucide's loudspeaker, the same under every volume icon.</summary>
    const string Speaker = "M11,4.702 a0.705,0.705 0 0 0 -1.203,-0.498 L6.413,7.587 A1.4,1.4 0 0 1 5.416,8 H3 a1,1 0 0 0 -1,1 v6 a1,1 0 0 0 1,1 h2.416 a1.4,1.4 0 0 1 0.997,0.413 l3.383,3.384 A0.705,0.705 0 0 0 11,19.298 Z ";

    static readonly (string, string)[] Glyphs =
    {
        ("home", "M3,9 L12,2 L21,9 V20 A2,2 0 0 1 19,22 H5 A2,2 0 0 1 3,20 Z M9,22 V12 H15 V22"),
        ("search", Circle(11, 11, 8) + "M21,21 l-4.34,-4.34"),
        ("image", "M5,3 H19 A2,2 0 0 1 21,5 V19 A2,2 0 0 1 19,21 H5 A2,2 0 0 1 3,19 V5 A2,2 0 0 1 5,3 Z " + Circle(9, 9, 2) + "M21,15 L17.9,11.9 A2,2 0 0 0 15.1,11.9 L6,21"),
        ("refresh-cw", "M3,12 A9,9 0 0 1 18,5.3 L21,8 M21,3 V8 H16 M21,12 A9,9 0 0 1 6,18.7 L3,16 M8,16 H3 V21"),
        ("palette", Circle(12, 12, 10) + Circle(8, 10, 1) + Circle(12, 7.5, 1) + Circle(16, 10, 1)),
        ("key", Circle(7.5, 15.5, 5.5) + "M11.5,11.5 L21,2 M16,7 L19,10"),
        ("dices", "M4,10 H12 A2,2 0 0 1 14,12 V20 A2,2 0 0 1 12,22 H4 A2,2 0 0 1 2,20 V12 A2,2 0 0 1 4,10 Z M17.92,14 l3.5,-3.5 a2.24,2.24 0 0 0 0,-3 l-5,-4.92 a2.24,2.24 0 0 0 -3,0 L10,6 M6,18 h0.01 M10,14 h0.01 M15,6 h0.01 M18,9 h0.01"),
        ("clock", Circle(12, 12, 10) + "M12,6 V12 L16,14"),
        ("download", "M21,15 V19 A2,2 0 0 1 19,21 H5 A2,2 0 0 1 3,19 V15 M7,10 L12,15 L17,10 M12,15 V3"),
        ("upload", "M21,15 V19 A2,2 0 0 1 19,21 H5 A2,2 0 0 1 3,19 V15 M17,8 L12,3 L7,8 M12,3 V15"),
        // Lucide's, as the phone's and the TV's tabs use.
        ("library", "M16,6 L20,20 M12,6 V20 M8,8 V20 M4,4 V20"),
        // A jigsaw piece, for addons (the phone's Lucide puzzle, simplified).
        ("puzzle", "M4,8 H8 A2,2 0 1 1 12,8 H16 V12 A2,2 0 1 1 16,16 V20 H4 Z"),
        ("check-circle", Circle(12, 12, 10) + "M8,12 L11,15 L16,9"),
        ("languages", "M5,8 L11,14 M4,14 L10,8 L12,5 M2,5 H14 M7,2 H8 M22,22 L17,12 L12,22 M14,18 H20"),
        ("settings", "M12.22,2 h-.44 a2,2 0 0 0 -2,2 v.18 a2,2 0 0 1 -1,1.73 l-.43,.25 a2,2 0 0 1 -2,0 l-.15,-.08 a2,2 0 0 0 -2.73,.73 l-.22,.38 a2,2 0 0 0 .73,2.73 l.15,.1 a2,2 0 0 1 1,1.72 v.51 a2,2 0 0 1 -1,1.74 l-.15,.09 a2,2 0 0 0 -.73,2.73 l.22,.38 a2,2 0 0 0 2.73,.73 l.15,-.08 a2,2 0 0 1 2,0 l.43,.25 a2,2 0 0 1 1,1.73 V20 a2,2 0 0 0 2,2 h.44 a2,2 0 0 0 2,-2 v-.18 a2,2 0 0 1 1,-1.73 l.43,-.25 a2,2 0 0 1 2,0 l.15,.08 a2,2 0 0 0 2.73,-.73 l.22,-.39 a2,2 0 0 0 -.73,-2.73 l-.15,-.08 a2,2 0 0 1 -1,-1.74 v-.5 a2,2 0 0 1 1,-1.74 l.15,-.09 a2,2 0 0 0 .73,-2.73 l-.22,-.38 a2,2 0 0 0 -2.73,-.73 l-.15,.08 a2,2 0 0 1 -2,0 l-.43,-.25 a2,2 0 0 1 -1,-1.73 V4 a2,2 0 0 0 -2,-2 Z " + Circle(12, 12, 3)),
        ("sliders","M4,21 V14 M4,10 V3 M12,21 V12 M12,8 V3 M20,21 V16 M20,12 V3 M1,14 H7 M9,8 H15 M17,16 H23"),
        ("play", "M5,5 a2,2 0 0 1 3.008,-1.728 l11.997,6.998 a2,2 0 0 1 0.003,3.458 l-12,7 A2,2 0 0 1 5,19 Z"),
        ("list", "M3,5 h0.01 M3,12 h0.01 M3,19 h0.01 M8,5 h13 M8,12 h13 M8,19 h13"),
        ("pause", "M15,3 H18 A1,1 0 0 1 19,4 V20 A1,1 0 0 1 18,21 H15 A1,1 0 0 1 14,20 V4 A1,1 0 0 1 15,3 Z M6,3 H9 A1,1 0 0 1 10,4 V20 A1,1 0 0 1 9,21 H6 A1,1 0 0 1 5,20 V4 A1,1 0 0 1 6,3 Z"),
        ("gauge", "M12,14 l4,-4 M3.34,19 a10,10 0 1 1 17.32,0"),
        ("captions", "M5,5 H19 A2,2 0 0 1 21,7 V17 A2,2 0 0 1 19,19 H5 A2,2 0 0 1 3,17 V7 A2,2 0 0 1 5,5 Z M7,15 h4 M15,15 h2 M7,11 h2 M13,11 h4"),
        ("ellipsis", Circle(12, 12, 1) + Circle(19, 12, 1) + Circle(5, 12, 1)),
        ("a-arrow-down", "M14,12 l4,4 l4,-4 M18,16 V7 M2,16 l4.039,-9.69 a0.5,0.5 0 0 1 0.923,0 L11,16 M3.304,13 h6.392"),
        ("a-arrow-up", "M14,11 l4,-4 l4,4 M18,16 V7 M2,16 l4.039,-9.69 a0.5,0.5 0 0 1 0.923,0 L11,16 M3.304,13 h6.392"),
        ("x", "M18,6 L6,18 M6,6 L18,18"),
        ("x-circle", Circle(12, 12, 10) + "M15,9 L9,15 M9,9 L15,15"),
        ("star", "M12,2 L15.09,8.26 L22,9.27 L17,14.14 L18.18,21.02 L12,17.77 L5.82,21.02 L7,14.14 L2,9.27 L8.91,8.26 Z"),
        ("chevron-right", "M9,18 L15,12 L9,6"),
        ("chevrons-right", "M6,17 L11,12 L6,7 M13,17 L18,12 L13,7"),
        ("chevron-left", "M15,18 L9,12 L15,6"),
        ("chevron-down", "M6,9 L12,15 L18,9"),
        ("chevron-up", "M18,15 L12,9 L6,15"),
        ("arrow-left", "M19,12 H5 M12,19 L5,12 L12,5"),
        ("bookmark", "M19,21 L12,16 L5,21 V5 A2,2 0 0 1 7,3 H17 A2,2 0 0 1 19,5 Z"),
        ("heart", "M20.84,4.61 A5.5,5.5 0 0 0 13.06,4.61 L12,5.67 L10.94,4.61 A5.5,5.5 0 0 0 3.16,12.39 L4.22,13.45 L12,21.23 L19.78,13.45 L20.84,12.39 A5.5,5.5 0 0 0 20.84,4.61 Z"),
        ("film", "M4.18,2 H19.82 A2.18,2.18 0 0 1 22,4.18 V19.82 A2.18,2.18 0 0 1 19.82,22 H4.18 A2.18,2.18 0 0 1 2,19.82 V4.18 A2.18,2.18 0 0 1 4.18,2 Z M7,2 V22 M17,2 V22 M2,12 H22 M2,7 H7 M2,17 H7 M17,17 H22 M17,7 H22"),
        ("tv", "M4,7 H20 A2,2 0 0 1 22,9 V20 A2,2 0 0 1 20,22 H4 A2,2 0 0 1 2,20 V9 A2,2 0 0 1 4,7 Z M17,2 L12,7 L7,2"),
        ("trash-2", "M3,6 H21 M19,6 V20 A2,2 0 0 1 17,22 H7 A2,2 0 0 1 5,20 V6 M8,6 V4 A2,2 0 0 1 10,2 H14 A2,2 0 0 1 16,4 V6 M10,11 V17 M14,11 V17"),
        ("lock", "M5,11 H19 A2,2 0 0 1 21,13 V20 A2,2 0 0 1 19,22 H5 A2,2 0 0 1 3,20 V13 A2,2 0 0 1 5,11 Z M7,11 V7 A5,5 0 0 1 17,7 V11"),
        ("unlock", "M5,11 H19 A2,2 0 0 1 21,13 V20 A2,2 0 0 1 19,22 H5 A2,2 0 0 1 3,20 V13 A2,2 0 0 1 5,11 Z M7,11 V7 A5,5 0 0 1 16.9,6"),
        ("maximize", "M8,3 H5 A2,2 0 0 0 3,5 V8 M21,8 V5 A2,2 0 0 0 19,3 H16 M16,21 H19 A2,2 0 0 0 21,19 V16 M3,16 V19 A2,2 0 0 0 5,21 H8"),
        ("minimize", "M8,3 V6 A2,2 0 0 1 6,8 H3 M21,8 H18 A2,2 0 0 1 16,6 V3 M16,21 V18 A2,2 0 0 1 18,16 H21 M3,16 H6 A2,2 0 0 1 8,18 V21"),
        ("info", "M12,2 A10,10 0 1 1 11.99,2 Z M12,16 V12 M12,8 H12.01"),
        ("picture-in-picture-2", "M21,9 V6 a2,2 0 0 0 -2,-2 H4 a2,2 0 0 0 -2,2 v10 c0,1.1 0.9,2 2,2 h4 M14,13 H20 A2,2 0 0 1 22,15 V18 A2,2 0 0 1 20,20 H14 A2,2 0 0 1 12,18 V15 A2,2 0 0 1 14,13 Z"),
        ("rotate-ccw", "M3,12 a9,9 0 1 0 9,-9 a9.75,9.75 0 0 0 -6.74,2.74 L3,8 M3,3 v5 h5"),
        ("rotate-cw", "M21,12 a9,9 0 1 1 -9,-9 c2.52,0 4.93,1 6.74,2.74 L21,8 M21,3 v5 h-5"),
        ("skip-back", "M3,20 V4 M17.971,4.285 A2,2 0 0 1 21,6 v12 a2,2 0 0 1 -3.029,1.715 l-9.997,-5.998 a2,2 0 0 1 -0.003,-3.432 Z"),
        ("calendar", "M5,4 H19 A2,2 0 0 1 21,6 V20 A2,2 0 0 1 19,22 H5 A2,2 0 0 1 3,20 V6 A2,2 0 0 1 5,4 Z M8,2 V6 M16,2 V6 M3,10 H21"),
        ("skip-forward","M21,4 v16 M6.029,4.285 A2,2 0 0 0 3,6 v12 a2,2 0 0 0 3.029,1.715 l9.997,-5.998 a2,2 0 0 0 0.003,-3.432 Z"),
        ("users", "M16,21 v-2 a4,4 0 0 0 -4,-4 H6 a4,4 0 0 0 -4,4 v2 M16,3.128 a4,4 0 0 1 0,7.744 M22,21 v-2 a4,4 0 0 0 -3,-3.87 " + Circle(9, 7, 4)),
        ("user", "M19,21 v-2 a4,4 0 0 0 -4,-4 H9 a4,4 0 0 0 -4,4 v2 " + Circle(12, 7, 4)),
        ("user-plus", "M16,21 v-2 a4,4 0 0 0 -4,-4 H6 a4,4 0 0 0 -4,4 v2 M19,8 V14 M22,11 H16 " + Circle(9, 7, 4)),
        ("log-out", "M16,17 l5,-5 l-5,-5 M21,12 H9 M9,21 H5 a2,2 0 0 1 -2,-2 V5 a2,2 0 0 1 2,-2 h4"),
        ("crown", "M11.562,3.266 a0.5,0.5 0 0 1 0.876,0 L15.39,8.87 a1,1 0 0 0 1.516,0.294 L21.183,5.5 a0.5,0.5 0 0 1 0.798,0.519 l-2.834,10.246 a1,1 0 0 1 -0.956,0.734 H5.81 a1,1 0 0 1 -0.957,-0.734 L2.02,6.02 a0.5,0.5 0 0 1 0.798,-0.519 l4.276,3.664 a1,1 0 0 0 1.516,-0.294 Z M5,21 h14"),
        ("message-circle", "M2.992,16.342 a2,2 0 0 1 0.094,1.167 l-1.065,3.29 a1,1 0 0 0 1.236,1.168 l3.413,-0.998 a2,2 0 0 1 1.099,0.092 a10,10 0 1 0 -4.777,-4.719"),
        ("send-horizontal", "M3.714,3.048 a0.498,0.498 0 0 0 -0.683,0.627 l2.843,7.627 a2,2 0 0 1 0,1.396 l-2.842,7.627 a0.498,0.498 0 0 0 0.682,0.627 l18,-8.5 a0.5,0.5 0 0 0 0,-0.904 Z M6,12 h16"),
        ("edit-2", "M17,3 A2.83,2.83 0 1 1 21,7 L7.5,20.5 L2,22 L3.5,16.5 Z"),
        ("globe", Circle(12, 12, 10) + "M12,2 a14.5,14.5 0 0 0 0,20 a14.5,14.5 0 0 0 0,-20 M2,12 H22"),
        ("external-link", "M18,13 V19 A2,2 0 0 1 16,21 H5 A2,2 0 0 1 3,19 V8 A2,2 0 0 1 5,6 H11 M15,3 H21 V9 M10,14 L21,3"),
        ("award", Circle(12, 8, 7) + "M8.21,13.89 L7,23 L12,20 L17,23 L15.79,13.88"),
        ("check", "M20,6 L9,17 L4,12"),
        ("folder", "M22,19 A2,2 0 0 1 20,21 H4 A2,2 0 0 1 2,19 V5 A2,2 0 0 1 4,3 H9 L11,6 H20 A2,2 0 0 1 22,8 Z"),
        ("file", "M13,2 H6 A2,2 0 0 0 4,4 V20 A2,2 0 0 0 6,22 H18 A2,2 0 0 0 20,20 V9 Z M13,2 V9 H20"),
        ("type", "M4,7 V4 H20 V7 M9,20 H15 M12,4 V20"),
        ("plus", "M12,5 V19 M5,12 H19"),
        ("minus", "M5,12 H19"),
        ("moon", "M20.985,12.486 a9,9 0 1 1 -9.473,-9.472 c0.405,-0.022 0.617,0.46 0.402,0.803 a6,6 0 0 0 8.268,8.268 c0.344,-0.215 0.825,-0.004 0.803,0.401"),
        ("sun", Circle(12, 12, 5) + "M12,1 V3 M12,21 V23 M4.22,4.22 L5.64,5.64 M18.36,18.36 L19.78,19.78 M1,12 H3 M21,12 H23 M4.22,19.78 L5.64,18.36 M18.36,5.64 L19.78,4.22"),
        ("volume", Speaker + "M16,9 a5,5 0 0 1 0,6 M19.364,18.364 a9,9 0 0 0 0,-12.728"),
        ("volume-x", Speaker + "M16,9 L22,15 M22,9 L16,15"),
        ("layers", "M12.83,2.18 a2,2 0 0 0 -1.66,0 L2.6,6.08 a1,1 0 0 0 0,1.83 l8.58,3.91 a2,2 0 0 0 1.66,0 l8.58,-3.9 a1,1 0 0 0 0,-1.83 Z M2,12 a1,1 0 0 0 0.58,0.91 l8.6,3.91 a2,2 0 0 0 1.65,0 l8.58,-3.9 A1,1 0 0 0 22,12 M2,17 a1,1 0 0 0 0.58,0.91 l8.6,3.91 a2,2 0 0 0 1.65,0 l8.58,-3.9 A1,1 0 0 0 22,17"),
        ("inbox", "M22,12 H16 L14,15 H10 L8,12 H2 M5.45,5.11 L2,12 V18 A2,2 0 0 0 4,20 H20 A2,2 0 0 0 22,18 V12 L18.55,5.11 A2,2 0 0 0 16.76,4 H7.24 A2,2 0 0 0 5.45,5.11 Z"),
        ("wifi-off", "M1,1 L23,23 M16.72,11.06 A10.94,10.94 0 0 1 19,12.55 M5,12.55 A10.94,10.94 0 0 1 10.17,10.16 M10.71,5.05 A16,16 0 0 1 22.58,9 M1.42,9 A15.91,15.91 0 0 1 6.12,6.12 M8.53,16.11 A6,6 0 0 1 15.48,16.11 M12,20 H12.01"),
        ("server", "M4,2 H20 A2,2 0 0 1 22,4 V8 A2,2 0 0 1 20,10 H4 A2,2 0 0 1 2,8 V4 A2,2 0 0 1 4,2 Z M4,14 H20 A2,2 0 0 1 22,16 V20 A2,2 0 0 1 20,22 H4 A2,2 0 0 1 2,20 V16 A2,2 0 0 1 4,14 Z M6,6 H6.01 M6,18 H6.01"),
        ("hard-drive", "M22,12 H2 M5.45,5.11 L2,12 V18 A2,2 0 0 0 4,20 H20 A2,2 0 0 0 22,18 V12 L18.55,5.11 A2,2 0 0 0 16.76,4 H7.24 A2,2 0 0 0 5.45,5.11 Z M6,16 H6.01 M10,16 H10.01"),
        ("radio", Circle(12, 12, 2) + "M16.24,7.76 A6,6 0 0 1 16.24,16.25 M7.76,16.24 A6,6 0 0 1 7.76,7.75 M19.07,4.93 A10,10 0 0 1 19.07,19.07 M4.93,19.07 A10,10 0 0 1 4.93,4.93"),
        ("fast-forward", "M12,6 a2,2 0 0 1 3.414,-1.414 l6,6 a2,2 0 0 1 0,2.828 l-6,6 A2,2 0 0 1 12,18 Z M2,6 a2,2 0 0 1 3.414,-1.414 l6,6 a2,2 0 0 1 0,2.828 l-6,6 A2,2 0 0 1 2,18 Z"),
        ("link", "M10,13 A5,5 0 0 0 17.54,13.54 L20.54,10.54 A5,5 0 0 0 13.47,3.47 L11.75,5.18 M14,11 A5,5 0 0 0 6.46,10.46 L3.46,13.46 A5,5 0 0 0 10.53,20.53 L12.24,18.82"),
        ("copy", "M10,8 H20 A2,2 0 0 1 22,10 V20 A2,2 0 0 1 20,22 H10 A2,2 0 0 1 8,20 V10 A2,2 0 0 1 10,8 Z M4,16 c-1.1,0 -2,-0.9 -2,-2 V4 c0,-1.1 0.9,-2 2,-2 h10 c1.1,0 2,0.9 2,2"),
        ("monitor","M4,3 H20 A2,2 0 0 1 22,5 V15 A2,2 0 0 1 20,17 H4 A2,2 0 0 1 2,15 V5 A2,2 0 0 1 4,3 Z M8,21 H16 M12,17 V21"),
    };

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(Icon),
        new FrameworkPropertyMetadata("x", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(Icon),
        new FrameworkPropertyMetadata(18.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(Icon),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty FilledProperty = DependencyProperty.Register(
        nameof(Filled), typeof(bool), typeof(Icon),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    /// <summary>Solid, for the saved state of bookmark and heart.</summary>
    public bool Filled { get => (bool)GetValue(FilledProperty); set => SetValue(FilledProperty, value); }

    public Icon()
    {
        SnapsToDevicePixels = true;
        // A glyph is a fixed-size mark: centred in whatever slot it is given.
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        if (!Parsed.TryGetValue(Kind ?? "", out var geometry)) return;
        var scale = Size / 24.0;
        var pen = new Pen(Foreground, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(Filled ? Foreground : null, pen, geometry);
        dc.Pop();
    }
}
