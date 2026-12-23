using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Watchly.Controls;

/// <summary>
/// The line icons of windows/Watchly/Controls/Icon.cs, drawn the same way: 24×24 path data,
/// stroked 2px with round caps. The glyph table is read from that file itself (embedded at build), so
/// the two apps never drift: each line is ("name", "path" + Circle(cx, cy, r) + Speaker + …).
/// </summary>
public sealed class Icon : Control
{
    static readonly Dictionary<string, Geometry> Parsed = Load();

    static Dictionary<string, Geometry> Load()
    {
        var parsed = new Dictionary<string, Geometry>();
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Icon.cs");
        if (stream is null) return parsed;
        var source = new StreamReader(stream).ReadToEnd();
        // A path several icons share, by its name there (Speaker).
        var shared = Regex.Matches(source, @"const string (\w+) = ""([^""]*)""").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        foreach (Match m in Regex.Matches(source, @"^\s*\(""([a-z0-9-]+)"",\s*(.+)\),\s*$", RegexOptions.Multiline))
        {
            var data = string.Concat(Regex.Matches(m.Groups[2].Value, @"""([^""]*)""|Circle\(([\d.]+),\s*([\d.]+),\s*([\d.]+)\)|(\w+)").Select(p =>
                p.Groups[1].Success ? p.Groups[1].Value : p.Groups[5].Success ? shared[p.Groups[5].Value]
                : Circle(D(p.Groups[2].Value), D(p.Groups[3].Value), D(p.Groups[4].Value))));
            try { parsed[m.Groups[1].Value] = Geometry.Parse(data); } catch { }
        }
        return parsed;
    }

    static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);

    static string Circle(double cx, double cy, double r) => string.Create(CultureInfo.InvariantCulture,
        $"M{cx - r},{cy} A{r},{r} 0 1 0 {cx + r},{cy} A{r},{r} 0 1 0 {cx - r},{cy} Z ");

    public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<Icon, string>(nameof(Kind), "x");
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<Icon, double>(nameof(Size), 18);
    public static readonly StyledProperty<IBrush?> ForegroundProperty = Avalonia.Controls.Documents.TextElement.ForegroundProperty.AddOwner<Icon>();
    public static readonly StyledProperty<bool> FilledProperty = AvaloniaProperty.Register<Icon, bool>(nameof(Filled));

    static Icon()
    {
        AffectsRender<Icon>(KindProperty, SizeProperty, ForegroundProperty, FilledProperty);
        AffectsMeasure<Icon>(SizeProperty);
    }

    public string Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public bool Filled { get => GetValue(FilledProperty); set => SetValue(FilledProperty, value); }

    public Icon()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext dc)
    {
        if (!Parsed.TryGetValue(Kind ?? "", out var geometry)) return;
        var brush = Foreground ?? Brushes.Gray;
        var scale = Size / 24.0;
        var pen = new Pen(brush, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (dc.PushTransform(Matrix.CreateScale(scale, scale)))
            dc.DrawGeometry(Filled ? brush : null, pen, geometry);
    }
}
