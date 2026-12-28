using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Watchly.Core;

namespace Watchly.Controls;

/// <summary>
/// windows/Watchly/Controls/EqBars.cs: the equalizer's ten bars, low sounds to high, up louder and down quieter — the
/// phone's (mobile EqualizerPage.kt), in the player and in Settings. Moving one makes the sound shown your own, from
/// where it was.
/// </summary>
public sealed class EqBars : Control, ICustomHitTest
{
    /// <summary>Room for the gain over a bar and its band under it; and for the knob at either end.</summary>
    const double Words = 20, Knob = 8;
    static readonly Typeface Face = new(Ui.Sans, FontStyle.Normal, FontWeight.SemiBold);

    /// <summary>The words' and rails' colour, and a bar's while the equalizer is on.</summary>
    public static readonly StyledProperty<IBrush> InkProperty = AvaloniaProperty.Register<EqBars, IBrush>("Ink", Brushes.White);
    public static readonly StyledProperty<IBrush> LitProperty = AvaloniaProperty.Register<EqBars, IBrush>("Lit", Brushes.Red);

    static EqBars() => AffectsRender<EqBars>(InkProperty, LitProperty);

    /// <summary>The settings as moved, with each step; true once it is let go, to be kept.</summary>
    public event Action<AppSettings, bool>? Changed;

    AppSettings settings;
    double[]? from;
    /// <summary>How far the bars have glided from the last sound to this one, 0–1; and which glide it is.</summary>
    double glided = 1;
    int turn;
    /// <summary>The bar held.</summary>
    int band = -1;

    /// <summary>The mouse has it: it isn't redrawn under it.</summary>
    public bool Held => band >= 0;

    public EqBars(AppSettings settings)
    {
        this.settings = settings;
        Cursor = new Cursor(StandardCursorType.Hand);
        Avalonia.Automation.AutomationProperties.SetName(this, "Equalizer");
    }

    /// <summary>With the equalizer off too: what it would be.</summary>
    static IReadOnlyList<int> Gains(AppSettings s) => (s with { EqualizerOn = true }).EqGains!;

    double[] Shown() => Gains(settings).Select((g, i) => from is null ? g : from[i] + (g - from[i]) * glided).ToArray();

    public void Show(AppSettings next)
    {
        // Held, it already shows what is being set.
        if (Held) return;
        if (!Gains(next).SequenceEqual(Gains(settings)))
        {
            from = Shown();
            glided = 0;
            var mine = ++turn;
            Views.PlayerView.Glide(200, k => { if (mine != turn) return; glided = k; InvalidateVisual(); });
        }
        settings = next;
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        IBrush ink = GetValue(InkProperty), lit = settings.EqualizerOn ? GetValue(LitProperty) : ink;
        var gains = Gains(settings);
        var shown = Shown();
        double step = Bounds.Width / gains.Count, top = Words + Knob, bottom = Bounds.Height - Words - Knob, middle = (top + bottom) / 2;
        void Faded(double opacity, Action draw) { using (dc.PushOpacity(opacity)) draw(); }
        void Word(string text, double x, double y)
        {
            var words = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11, ink);
            dc.DrawText(words, new Point(x - words.Width / 2, y));
        }
        Pen Line(IBrush brush, double thick) => new(brush, thick, lineCap: PenLineCap.Round);
        // The line everything is measured from: above it louder, below it quieter.
        Faded(0.14, () => dc.DrawLine(new Pen(ink, 1), new Point(0, middle), new Point(Bounds.Width, middle)));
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
            Faded(0.6, () => Word(hz < 1000 ? $"{hz}" : $"{hz / 1000}k", x, Bounds.Height - 15));
        }
    }

    // All of it takes the mouse, not only the thin lines.
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    void Follow(PointerEventArgs e)
    {
        double top = Words + Knob, middle = Bounds.Height / 2;
        var to = Math.Clamp((int)Math.Round((middle - e.GetPosition(this).Y) / (middle - top) * Equalizer.Most), -Equalizer.Most, Equalizer.Most);
        var own = Gains(settings).ToList();
        if (own[band] == to) return;
        own[band] = to;
        // Under the mouse at once, no glide.
        turn++;
        glided = 1;
        settings = settings with { EqualizerOn = true, EqPreset = Equalizer.Own, EqOwn = own };
        InvalidateVisual();
        Changed?.Invoke(settings, false);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        band = Math.Clamp((int)(e.GetPosition(this).X / Bounds.Width * Equalizer.Bands.Length), 0, Equalizer.Bands.Length - 1);
        e.Pointer.Capture(this);
        Follow(e);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (Held) Follow(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        LetGo();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    /// <summary>The mouse taken from it: what it was moved to is kept too.</summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => LetGo();

    void LetGo()
    {
        if (!Held) return;
        band = -1;
        Changed?.Invoke(settings, true);
    }
}
