using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Watchly.Core;

namespace Watchly.Controls;

/// <summary>
/// The equalizer's ten bars, low sounds to high, up louder and down quieter — the phone's (mobile EqualizerPage.kt), in
/// the player and in Settings. Moving one makes the sound shown your own, from where it was.
/// </summary>
public sealed class EqBars : FrameworkElement
{
    /// <summary>Room for the gain over a bar and its band under it; and for the knob at either end.</summary>
    const double Words = 20, Knob = 8;
    static readonly Typeface Face = new(Ui.Sans, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    /// <summary>How far the bars have glided from the last sound to this one, 0–1.</summary>
    static readonly DependencyProperty GlideProperty = DependencyProperty.Register("Glide", typeof(double), typeof(EqBars),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>The words' and rails' colour, and a bar's while the equalizer is on.</summary>
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register("Ink", typeof(Brush), typeof(EqBars),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LitProperty = DependencyProperty.Register("Lit", typeof(Brush), typeof(EqBars),
        new FrameworkPropertyMetadata(Brushes.Red, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The settings as moved, with each step; true once it is let go, to be kept.</summary>
    public event Action<AppSettings, bool>? Changed;

    AppSettings settings;
    double[] from;
    /// <summary>The bar held.</summary>
    int band = -1;

    public EqBars(AppSettings settings)
    {
        this.settings = settings;
        from = Shown();
        Cursor = Cursors.Hand;
        System.Windows.Automation.AutomationProperties.SetName(this, "Equalizer");
    }

    /// <summary>With the equalizer off too: what it would be.</summary>
    static IReadOnlyList<int> Gains(AppSettings s) => (s with { EqualizerOn = true }).EqGains!;

    double[] Shown() => Gains(settings).Select((g, i) => from is null ? g : from[i] + (g - from[i]) * (double)GetValue(GlideProperty)).ToArray();

    public void Show(AppSettings next)
    {
        // Held, it already shows what is being set.
        if (band >= 0) return;
        if (!Gains(next).SequenceEqual(Gains(settings)))
        {
            from = Shown();
            BeginAnimation(GlideProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        }
        settings = next;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        Brush ink = (Brush)GetValue(InkProperty), lit = settings.EqualizerOn ? (Brush)GetValue(LitProperty) : ink;
        var gains = Gains(settings);
        var shown = Shown();
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double step = ActualWidth / gains.Count, top = Words + Knob, bottom = ActualHeight - Words - Knob, middle = (top + bottom) / 2;
        // All of it takes the mouse, not only the thin lines.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        void Faded(double opacity, Action draw) { dc.PushOpacity(opacity); draw(); dc.Pop(); }
        void Word(string text, double x, double y)
        {
            var words = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11, ink, dpi);
            dc.DrawText(words, new Point(x - words.Width / 2, y));
        }
        Pen Line(Brush brush, double thick) => new(brush, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        // The line everything is measured from: above it louder, below it quieter.
        Faded(0.14, () => dc.DrawLine(new Pen(ink, 1), new Point(0, middle), new Point(ActualWidth, middle)));
        for (var i = 0; i < gains.Count; i++)
        {
            double x = step * (i + 0.5), y = middle - shown[i] / Equalizer.Most * (middle - top);
            Faded(0.14, () => dc.DrawLine(Line(ink, 4), new Point(x, top), new Point(x, bottom)));
            Faded(settings.EqualizerOn ? 1 : 0.4, () =>
            {
                Word(gains[i] == 0 ? "0" : gains[i].ToString("+0;−0"), x, 0);
                dc.DrawLine(Line(lit, 4), new Point(x, middle), new Point(x, y));
                dc.DrawEllipse(lit, null, new Point(x, y), 7, 7);
            });
            var hz = Equalizer.Bands[i];
            Faded(0.6, () => Word(hz < 1000 ? $"{hz}" : $"{hz / 1000}k", x, ActualHeight - 15));
        }
    }

    void Follow(MouseEventArgs e)
    {
        double top = Words + Knob, middle = ActualHeight / 2;
        var to = Math.Clamp((int)Math.Round((middle - e.GetPosition(this).Y) / (middle - top) * Equalizer.Most), -Equalizer.Most, Equalizer.Most);
        var own = Gains(settings).ToList();
        if (own[band] == to) return;
        own[band] = to;
        // Under the mouse at once, no glide.
        BeginAnimation(GlideProperty, null);
        settings = settings with { EqualizerOn = true, EqPreset = Equalizer.Own, EqOwn = own };
        InvalidateVisual();
        Changed?.Invoke(settings, false);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        band = Math.Clamp((int)(e.GetPosition(this).X / ActualWidth * Equalizer.Bands.Length), 0, Equalizer.Bands.Length - 1);
        CaptureMouse();
        Follow(e);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (band >= 0) Follow(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <summary>Let go, or the mouse taken from it: what it was moved to is kept.</summary>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (band < 0) return;
        band = -1;
        Changed?.Invoke(settings, true);
    }
}
