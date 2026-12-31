using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Watchly.Controls;
using Watchly.Core;
using Watchly.Engine;

namespace Watchly.Views;

/// <summary>
/// What the player draws over the picture: the phone's player (mobile Player.kt), piece for piece — its sizes,
/// colours, icons and fades. Only what a desktop needs is added: volume where the phone has brightness, full
/// screen, tooltips, and a hover on the bar.
/// </summary>
public sealed partial class PlayerView
{
    // ── Colours: the phone's dark ones (core Ink), whatever the app's theme — they lie over a film ──

    static SolidColorBrush Frozen(Color color) { var b = new SolidColorBrush(color); b.Freeze(); return b; }
    static Brush White(byte alpha = 255) => Frozen(Color.FromArgb(alpha, 255, 255, 255));
    static Brush Black(byte alpha) => Frozen(Color.FromArgb(alpha, 0, 0, 0));
    // The phone's and the TV's red: the played part, what is on, what is selected.
    static readonly Brush Red = Frozen(Color.FromRgb(0xe5, 0x09, 0x14));
    static readonly Brush Imdb = Frozen(Color.FromRgb(0xf5, 0xc5, 0x18));
    static readonly Brush Green = Frozen(Color.FromRgb(0x46, 0xd3, 0x69));
    static readonly Brush Amber = Frozen(Color.FromRgb(0xff, 0xb3, 0x40));
    static readonly Brush Danger = Frozen(Color.FromRgb(0xff, 0x5a, 0x4e));
    static readonly Brush Muted = Frozen(Color.FromRgb(0xb3, 0xb3, 0xb3));
    static readonly Brush Faint = Frozen(Color.FromRgb(0x7a, 0x7a, 0x7a));
    /// <summary>How far the top row stands down from the edge. Calibration knob.</summary>
    const double BarDrop = 14;
    /// <summary>All but clear: a wholly clear overlay would let the mouse through to the video window.</summary>
    static readonly Brush AllButClear = Frozen(Color.FromArgb(1, 0, 0, 0));

    static readonly Brush TopShade = Gradient(new Point(0, 0), new Point(0, 1), (0xbf, 0), (0, 1));
    static readonly Brush BottomShade = Gradient(new Point(0, 0), new Point(0, 1), (0, 0), (0xe0, 1));
    /// <summary>Under the loading screen's and the pause card's text: dark on the left, the picture showing on the right.</summary>
    static readonly Brush Veil = Gradient(new Point(0, 0), new Point(1, 0), (0xeb, 0), (0x99, 0.7), (0x73, 1));
    static readonly Brush PauseVeil = Gradient(new Point(0, 0), new Point(1, 0), (0xe0, 0), (0x8c, 0.6), (0x4d, 1));

    static Brush Gradient(Point from, Point to, params (byte Alpha, double At)[] stops)
    {
        var b = new LinearGradientBrush { StartPoint = from, EndPoint = to };
        foreach (var (alpha, at) in stops) b.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 0, 0, 0), at));
        b.Freeze();
        return b;
    }

    // ── Pieces ──────────────────────────────────────────────────────────────

    static Icon WIcon(string kind, double size, Brush? brush = null) => new() { Kind = kind, Size = size, Foreground = brush ?? Brushes.White };

    static TextBlock WText(string text, double size, Brush? brush = null, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = brush ?? Brushes.White,
        FontWeight = weight ?? FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis,
        // The phone's: Poppins' own lines are half as tall again as its letters.
        LineHeight = Math.Round(size * 1.36),
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
    };

    /// <summary>Calibration knobs: how fast a name too long for its row slides, in pixels a second, and how long it rests at either end.</summary>
    const double SlideSpeed = 40, SlideRest = 1.5;

    /// <summary>A line that slides to its end and back when it is too long for its place: two tracks often differ only in how their names end.</summary>
    static FrameworkElement Sliding(TextBlock text)
    {
        var slide = new TranslateTransform();
        text.TextTrimming = TextTrimming.None;
        text.RenderTransform = slide;
        // A canvas lets the line be as long as it is; a panel would cut it to the row before it could slide.
        var box = new Canvas { Height = text.LineHeight, ClipToBounds = true, Children = { text } };
        void Run()
        {
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var over = text.DesiredSize.Width - box.ActualWidth;
            if (over < 1 || box.ActualWidth <= 0) { slide.BeginAnimation(TranslateTransform.XProperty, null); return; }
            var end = SlideRest + over / SlideSpeed;
            var move = new DoubleAnimationUsingKeyFrames { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            foreach (var (at, x) in new[] { (0, 0), (SlideRest, 0), (end, -over), (end + SlideRest, -over) })
                move.KeyFrames.Add(new LinearDoubleKeyFrame(x, TimeSpan.FromSeconds(at)));
            // Over a film: half the frames are plenty for a slow line of text.
            Timeline.SetDesiredFrameRate(move, 30);
            slide.BeginAnimation(TranslateTransform.XProperty, move);
        }
        box.SizeChanged += (_, _) => Run();
        box.Unloaded += (_, _) => slide.BeginAnimation(TranslateTransform.XProperty, null);
        return box;
    }

    /// <summary>Text over at most <paramref name="lines"/> lines, cut with an ellipsis after them.</summary>
    static TextBlock Lines(TextBlock t, double lineHeight, int lines)
    {
        t.TextWrapping = TextWrapping.Wrap;
        t.LineHeight = lineHeight;
        t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        t.MaxHeight = lineHeight * lines;
        return t;
    }

    static T At<T>(T e, double left = 0, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement
    {
        e.Margin = new Thickness(left, top, right, bottom);
        return e;
    }

    static T Place<T>(T e, HorizontalAlignment x, VerticalAlignment y) where T : FrameworkElement
    {
        e.HorizontalAlignment = x;
        e.VerticalAlignment = y;
        return e;
    }

    static FrameworkElement Pad(FrameworkElement e, double left, double right)
    {
        Detach(e);
        e.VerticalAlignment = VerticalAlignment.Center;
        return At(e, left, 0, right);
    }

    static StackPanel Across(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) row.Children.Add(c);
        return row;
    }

    /// <summary>A line with <paramref name="end"/> at its right and the rest given to <paramref name="fill"/>.</summary>
    static DockPanel Ends(UIElement fill, UIElement end)
    {
        var dock = new DockPanel();
        DockPanel.SetDock(end, Dock.Right);
        dock.Children.Add(end);
        dock.Children.Add(fill);
        return dock;
    }

    static StackPanel Rows(IEnumerable<FrameworkElement> rows)
    {
        var list = new StackPanel();
        foreach (var r in rows) list.Children.Add(r);
        return list;
    }

    static void Detach(FrameworkElement? e)
    {
        if (e is null) return;
        if (e.Parent is Panel p) p.Children.Remove(e);
        else if (e.Parent is Decorator d) d.Child = null;
        else if (e.Parent is ContentControl cc) cc.Content = null;
    }

    /// <summary>A piece kept across redraws, taken out of the last drawing for this one.</summary>
    static T Take<T>(T e) where T : FrameworkElement { Detach(e); return e; }

    /// <summary>The phone's Tap: it gives a little while pressed. Named for a screen reader as well as the pointer.</summary>
    Button Tap(UIElement content, Action onClick, string? name = null, double radius = 8, Thickness pad = default, Brush? back = null, bool give = true)
    {
        var b = Controls.Ui.Button(content, () => { onClick(); Bump(); }, "Bare", name);
        if (name is not null) AutomationProperties.SetName(b, name);
        b.Tag = radius;
        b.Padding = pad;
        if (back is not null) b.Background = back;
        if (!give) return b;
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        b.VerticalContentAlignment = VerticalAlignment.Center;
        b.VerticalAlignment = VerticalAlignment.Center;
        var scale = new ScaleTransform();
        b.RenderTransform = scale;
        b.RenderTransformOrigin = new Point(0.5, 0.5);
        void To(double size)
        {
            var move = new DoubleAnimation(size, TimeSpan.FromMilliseconds(90));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, move);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, move);
        }
        b.PreviewMouseLeftButtonDown += (_, _) => To(0.9);
        b.PreviewMouseLeftButtonUp += (_, _) => To(1);
        b.MouseLeave += (_, _) => To(1);
        return b;
    }

    /// <summary>The phone's RoundIcon: a half-black disc, the icon half its size.</summary>
    Button RoundIcon(string icon, double size, Action onClick, string name)
    {
        var b = Tap(WIcon(icon, size / 2), onClick, name, size / 2, back: Black(0x80));
        b.Width = b.Height = size;
        return b;
    }

    /// <summary>A bar button: the icon alone, a small red dot when on; the name is the tooltip.</summary>
    Button BarButton(string icon, string name, bool on, Action onClick, double pad = 12, double dot = 6, Brush? ink = null, string? count = null)
    {
        var mark = new Grid { Children = { WIcon(icon, 22, ink) } };
        if (on) mark.Children.Add(At(Place(new Ellipse { Width = dot, Height = dot, Fill = Red }, HorizontalAlignment.Right, VerticalAlignment.Top), 0, -3, -4));
        UIElement content = count is null ? mark : Across(mark, Pad(WText(count, 15, null, FontWeights.Bold), 6, 0));
        return Tap(content, onClick, name, 99, new Thickness(pad));
    }

    /// <summary>The phone's Spinner: a red arc round a faint ring, turning only while it is on screen.</summary>
    static FrameworkElement Spin(double size = 56, Brush? ink = null)
    {
        var stroke = Math.Max(2, size / 14);
        double r = (size - stroke) / 2, c = size / 2;
        var turn = new RotateTransform(0, c, c);
        var arc = new Path
        {
            Data = new PathGeometry(new[] { new PathFigure(new Point(c, c - r), new[] { new ArcSegment(new Point(c + r, c), new Size(r, r), 0, false, SweepDirection.Clockwise, true) }, false) }),
            Stroke = ink ?? Red, StrokeThickness = stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = turn,
        };
        var g = new Grid
        {
            Width = size, Height = size, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children = { new Ellipse { Stroke = White(0x1f), StrokeThickness = stroke }, arc },
        };
        g.Loaded += (_, _) => turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
        g.Unloaded += (_, _) => turn.BeginAnimation(RotateTransform.AngleProperty, null);
        return g;
    }

    /// <summary>The phone's ProgressLine: square ends, the film's red over a quarter white.</summary>
    static FrameworkElement ProgressLine(double share, double height = 3)
    {
        share = Math.Clamp(share, 0, 1);
        var g = new Grid { Height = height, Background = White(0x40) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
        g.Children.Add(new Border { Background = Red });
        return g;
    }

    /// <summary>The title's own logo, or its name set large when it has none.</summary>
    FrameworkElement TitleMark(double maxHeight, double maxWidth)
    {
        if (logo is not null) return new Image { Source = logo, MaxHeight = maxHeight, MaxWidth = maxWidth, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        return Lines(WText(ShownTitle, 28, null, FontWeights.Bold), 34, 2);
    }

    /// <summary>The episode playing, in the show's own list.</summary>
    Episode? PlayingEpisode => PlayingEp is { } at ? titleMeta?.Episodes.FirstOrDefault(e => e.Season == at.Season && e.Number == at.Episode) : null;

    /// <summary>"S1:E2  Like a Boy", as on the phone and the TV; the pause card puts the name in quotes.</summary>
    string? EpisodeTitle(bool quoted = false) => EpisodeLine is not { } line ? null
        : PlayingEpisode is { Name.Length: > 0 } ep ? $"{line}  {(quoted ? $"“{ep.Name}”" : ep.Name)}" : line;

    // ── Coming and going ────────────────────────────────────────────────────

    /// <summary>When each piece that fades in came up: every redraw makes it anew, and carries its entrance on rather than starting it again.</summary>
    readonly Dictionary<string, DateTime> cameUp = new();
    readonly HashSet<string> drawn = new();

    /// <summary>Faded in over <paramref name="ms"/>, <paramref name="wait"/> after it was first drawn, sliding in from (dx, dy).</summary>
    T Appear<T>(T e, string key, int ms, double dx = 0, double dy = 0, int wait = 0) where T : FrameworkElement
    {
        drawn.Add(key);
        if (!cameUp.TryGetValue(key, out var since)) cameUp[key] = since = DateTime.UtcNow;
        var gone = (DateTime.UtcNow - since).TotalMilliseconds - wait;
        if (gone >= ms) return e;
        var from = Math.Max(0, gone) / ms;
        DoubleAnimation Go(double start, double end) => new(start, end, TimeSpan.FromMilliseconds(ms * (1 - from)))
        {
            BeginTime = TimeSpan.FromMilliseconds(Math.Max(0, -gone)),
            EasingFunction = dx == 0 && dy == 0 ? null : new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        // Its own value until the animation begins.
        e.Opacity = from;
        e.BeginAnimation(OpacityProperty, Go(from, 1));
        if (dx == 0 && dy == 0) return e;
        var slide = new TranslateTransform(dx * (1 - from), dy * (1 - from));
        e.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.XProperty, Go(slide.X, 0));
        slide.BeginAnimation(TranslateTransform.YProperty, Go(slide.Y, 0));
        return e;
    }

    /// <summary>A whole screen of the player — the controls, the loading screen — kept after its last drawing so it can fade away.</summary>
    sealed class Layer
    {
        public Grid? Root;
        public bool Leaving;

        public Grid Fresh()
        {
            Leaving = false;
            return Root = new Grid();
        }
    }

    readonly Layer controlsLayer = new(), loadingLayer = new();

    void FadeAway(Layer layer, int ms)
    {
        if (layer.Root is not { } root) return;
        // Every redraw clears the screen: put back until it is gone.
        chrome.Children.Add(root);
        if (layer.Leaving) return;
        layer.Leaving = true;
        root.IsHitTestVisible = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(ms));
        fade.Completed += (_, _) =>
        {
            if (layer.Root != root) return;
            chrome.Children.Remove(root);
            layer.Root = null;
        };
        root.BeginAnimation(OpacityProperty, fade);
    }

    // ── The numbers, updated in place ───────────────────────────────────────

    static TextBlock Live(double size, Brush ink, FontWeight? weight = null)
    {
        var t = WText("", size, ink, weight ?? FontWeights.Medium);
        t.VerticalAlignment = VerticalAlignment.Center;
        return t;
    }

    readonly TextBlock clockText = Live(13, Brushes.White, FontWeights.SemiBold);
    readonly TextBlock lengthText = Live(13, Brushes.White, FontWeights.SemiBold);
    readonly TextBlock liveSpeed = Live(13, Brushes.White);
    readonly TextBlock livePeers = Live(13, Brushes.White);
    readonly TextBlock liveMeta = Live(13, Brushes.White);
    readonly TextBlock liveStage = Live(14, Muted);
    readonly TextBlock liveLine = Live(13, Muted);
    readonly TextBlock livePlay = Live(14, Brushes.Black, FontWeights.Bold);
    readonly TextBlock liveVolume = Live(11, Brushes.White);
    readonly TextBlock livePauseEnds = Live(13, Faint);
    readonly Ellipse liveDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    readonly Border playFill = new() { CornerRadius = new CornerRadius(19), Background = Black(0x24), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
    readonly VolumeRail volume = new();
    readonly Ring ring = new();
    readonly SeekBar seek = new();
    /// <summary>The episode in the top bar, worked out when the controls are drawn: the time beside it changes, it doesn't.</summary>
    string? barEpisode;

    void UpdateLive()
    {
        if (disposed) return;
        UpdateClock();
        var peers = 0;
        if (stats is { } p)
        {
            peers = p.Seeds + p.Peers;
            liveSpeed.Text = Format.Speed(p.Speed);
            livePeers.Text = peers.ToString();
            liveMeta.Text = $"{Format.Speed(p.Speed)}  ·  {peers} peers";
        }
        if (Preparing)
        {
            // No swarm to report on for a file on disk, a link or TorBox.
            var plain = request.LocalPath is not null || request.Link is not null || request.Remote is not null;
            liveStage.Text = request.Remote is not null ? "Starting playback  ·  from TorBox"
                : plain ? "Starting playback"
                : !started ? StageLabel(stats)
                : peers > 0 ? $"Starting playback  ·  {liveMeta.Text}"
                : session?.InHand > 0 ? "Starting playback" : "Finding peers";
            liveDot.Fill = plain || peers > 0 ? Green : Faint;
        }
        ring.Percent = StartShare();
        var left = Math.Max(0, (int)Math.Ceiling((duration - current) / 1000.0));
        livePlay.Text = $"Play  {left}s";
        playFill.Width = NextPlayWidth * Math.Clamp(1 - left / (double)UpNextSeconds, 0, 1);
        liveVolume.Text = $"{shell.Settings.Volume}%";
        volume.Level = userMuted ? 0 : shell.Settings.Volume;
        var ends = DateTime.Now.AddMilliseconds(Math.Max(0, duration - current) / rate);
        // Full screen hides Windows' own clock, so the time goes on the line there.
        liveLine.Text = string.Join("  ·  ", new[] { barEpisode, duration > 0 ? $"Ends at {ends:t}" : null, fullscreen ? $"Now {DateTime.Now:t}" : null }.Where(t => t is not null));
        livePauseEnds.Text = $"Ends at {ends:t} if you resume now";
    }

    void UpdateClock()
    {
        clockText.Text = Format.Clock(current / 1000.0);
        // Time left, as Netflix shows it — the number people actually want.
        lengthText.Text = duration > 0 ? $"-{Format.Clock(Math.Max(0, duration - current) / 1000.0)}" : "--:--";
        seek.Value = duration > 0 ? (double)current / duration : 0;
        seek.Duration = duration;
    }

    double startShare;

    /// <summary>
    /// How far along the start is, 0 to 100: the film opening, then the film in hand the picture is held for
    /// (<see cref="FilmInHand"/>, or the longest it is held), by their bytes (<see cref="StreamSession.StartShare"/>).
    /// A link or a file has only libVLC's filling. Never back — what it takes goes up when the index turns out big, or
    /// the film slows — and 100 only once the picture is up.
    /// </summary>
    double StartShare()
    {
        if (!Preparing) return 100;
        if (!started) return startShare;
        var held = heldSince is { } since ? (DateTime.UtcNow - since).TotalSeconds / HoldSeconds : 0;
        var now = session is { } s ? s.StartShare(duration > 0 ? Math.Clamp(Math.Max(held, FilmInHand()), 0, 1) : null)
            : Math.Clamp(bufferPct / 100, 0, 1);
        return startShare = Math.Max(startShare, Math.Min(99, now * 100));
    }

    static string StageLabel(Progress? p) => p?.State switch
    {
        "Metadata" => "Reading torrent",
        "Hashing" or "Starting" => "Checking files",
        "Downloading" => "Buffering",
        _ => "Finding peers",
    };

    // ── Drawing ─────────────────────────────────────────────────────────────

    void Render()
    {
        if (disposed) return;
        lastSignature = Signature();
        overlay.Cursor = !showUi && started && player.IsPlaying ? Cursors.None : null;
        Dispatcher.BeginInvoke(UpdateLive, DispatcherPriority.Render);
        chrome.Children.Clear();
        drawn.Clear();
        Draw();
        foreach (var gone in cameUp.Keys.Where(k => !drawn.Contains(k)).ToList()) cameUp.Remove(gone);
    }

    void Draw()
    {
        warnings.Clear = !showUi && !Preparing && !PauseCard && !buffering && !stalled && !showInfo && !SheetOpen && !pip && !askStill && outside is null && hud is null;
        if (askStill || outside is not null)
        {
            overlay.Background = Brushes.Black;
            controlsLayer.Root = loadingLayer.Root = null;
            chrome.Children.Add(outside is { } there ? PlayingElsewhere(there.App) : StillWatching(ShownTitle, PlayNext, RequestExit));
            RenderFailure();
            return;
        }
        if (Preparing)
        {
            overlay.Background = Brushes.Black;
            controlsLayer.Root = null;
            DrawLoading();
            RenderFailure();
            return;
        }

        overlay.Background = AllButClear;

        // Only a wait of a full second is worth a spinner: a torrent stream flickers "buffering".
        if ((buffering || stalled) && SafeState != VLCState.Paused)
        {
            var box = Place(new StackPanel { IsHitTestVisible = false, Children = { Spin(pip ? 32 : 56) } }, HorizontalAlignment.Center, VerticalAlignment.Center);
            // With the controls up their pill already says it, and the spinner turns round the pause button.
            if (!pip && !showUi && stats is not null) box.Children.Add(At(Place(Take(liveMeta), HorizontalAlignment.Center, VerticalAlignment.Center), 0, 12));
            chrome.Children.Add(Appear(box, "waiting", 300, wait: 1000));
        }

        if (pip)
        {
            controlsLayer.Root = loadingLayer.Root = null;
            DrawMini();
            return;
        }

        if (PauseCard) chrome.Children.Add(PauseCardView());
        if (showUi && !locked) DrawControls();
        else FadeAway(controlsLayer, 300);
        if (showUi && locked) chrome.Children.Add(Appear(At(Place(RoundIcon("lock", 48, () => Lock(false), "Unlock controls"), HorizontalAlignment.Left, VerticalAlignment.Top), 12, 12), "lock", 200));

        // Stays up with the controls hidden, like VLC's statistics window; clicks go through it.
        if (showInfo)
        {
            var clear = showUi && !locked;
            chrome.Children.Add(At(Take(infoPanel.Value), clear ? 64 : 16, clear ? 64 + BarDrop : 16, 16, clear ? 120 : 16));
        }

        if (SkipIntroVisible) chrome.Children.Add(SkipIntroButton());
        if (UpNextVisible) chrome.Children.Add(UpNextCard());

        if (picking) chrome.Children.Add(TracksPanel());
        if (more) chrome.Children.Add(MoreSheet());
        if (speedOpen) chrome.Children.Add(SpeedSheet());
        if (pictureOpen) chrome.Children.Add(PictureSheet());
        if (episodesOpen && series is not null) chrome.Children.Add(EpisodesPanel());
        if (sourcesOpen) chrome.Children.Add(SourcesPanel());
        if (searchingSubs) chrome.Children.Add(SearchSheet());
        if (langOpen) chrome.Children.Add(LangSheet());
        if (chaptersOpen) chrome.Children.Add(ChaptersSheet());
        if (equalizerOpen) chrome.Children.Add(EqualizerCard());
        if (styleOpen) chrome.Children.Add(StyleSheet());
        if (fontsOpen) chrome.Children.Add(FontsSheet());
        if (playersOpen) chrome.Children.Add(PlayersSheet());
        // The party's panel; with no party, the one offering to start one — unless the party was just left, then it shuts.
        if (partyOpen && Party.Room is not null) { partyWasRoom = true; chrome.Children.Add(PartyPanel()); }
        else if (partyOpen && !partyWasRoom) chrome.Children.Add(StartPartyPanel());
        else { partyOpen = false; partyWasRoom = false; party.PanelOpen = false; }

        if (hud is not null) chrome.Children.Add(HudPill());
        PartyCards();
        // The loading screen goes over all of it, its ring full, as the film comes up beneath.
        FadeAway(loadingLayer, 500);
        RenderFailure();
    }

    /// <summary>A mini window: only what it needs, on hover — close, back to full, play or pause.</summary>
    void DrawMini()
    {
        if (!showUi) return;
        chrome.Children.Add(new Border { Background = Black(0x60), Tag = "dim" });
        chrome.Children.Add(At(Place(RoundIcon("maximize", 32, TogglePip, "Back to the full player (P)"), HorizontalAlignment.Left, VerticalAlignment.Top), 8, 8));
        chrome.Children.Add(At(Place(RoundIcon("x", 32, RequestExit, "Close"), HorizontalAlignment.Right, VerticalAlignment.Top), 0, 8, 8));
        chrome.Children.Add(Place(RoundIcon(player.IsPlaying ? "pause" : "play", 48, TogglePlay, "Play / pause (Space)"), HorizontalAlignment.Center, VerticalAlignment.Center));
    }

    // ── The loading screen ──────────────────────────────────────────────────

    FrameworkElement? loadingArt;
    string? loadingStill;

    /// <summary>
    /// The show's backdrop, the episode's own still over it once that is known, both blurred. Kept across redraws and
    /// cached as a picture: a live blur was worked out again with every step of the ring.
    /// </summary>
    FrameworkElement LoadingArt()
    {
        var still = PlayingEpisode?.Thumbnail;
        if (loadingArt is not null && still == loadingStill) return Take(loadingArt);
        loadingStill = still;
        // Past the edges: a blur fades out at its own border.
        var art = new Grid { Margin = new Thickness(-24), Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 10 } };
        foreach (var url in new[] { BackdropUrl, still })
            if (ImageUrl.Load(url, 1280) is { } image) art.Children.Add(new Border { Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill } });
        return loadingArt = new Grid { ClipToBounds = true, CacheMode = new BitmapCache(), Children = { art } };
    }

    string? BackdropUrl => request.Imdb is { Length: > 0 } imdb ? $"https://images.metahub.space/background/medium/{imdb}/img" : null;

    /// <summary>Before the first frame: the title's backdrop, its logo, and a ring that fills — the phone's and the TV's loading screen.</summary>
    void DrawLoading()
    {
        var layer = loadingLayer.Fresh();
        chrome.Children.Add(layer);
        layer.Children.Add(new Border { Background = Brushes.Black });
        layer.Children.Add(LoadingArt());
        layer.Children.Add(new Border { Background = Veil });

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { TitleMark(76, 380) } };
        if (EpisodeTitle() is { } episode) body.Children.Add(At(WText(episode, 18, null, FontWeights.SemiBold), 0, 10));
        body.Children.Add(At(Across(Take(liveDot), At(Take(liveStage), 10)), 0, 18));

        layer.Children.Add(At(Place(Ends(body, At(Take(ring), 12)), HorizontalAlignment.Stretch, VerticalAlignment.Center), 32, 0, 24));
        layer.Children.Add(At(Place(RoundIcon("arrow-left", 40, RequestExit, "Back"), HorizontalAlignment.Left, VerticalAlignment.Top), 12, 8));
    }

    // ── The controls ────────────────────────────────────────────────────────

    void DrawControls()
    {
        var layer = Appear(controlsLayer.Fresh(), "controls", 200);
        chrome.Children.Add(layer);
        layer.Children.Add(new Border { Background = Black(0x4d), Tag = "dim" });
        layer.Children.Add(new Border { Height = 120 + BarDrop, VerticalAlignment = VerticalAlignment.Top, Background = TopShade, IsHitTestVisible = false });
        layer.Children.Add(new Border { Height = 190, VerticalAlignment = VerticalAlignment.Bottom, Background = BottomShade, IsHitTestVisible = false });
        var transport = Transport();
        if (SheetOpen) transport.Visibility = Visibility.Hidden; // an open sheet lies over it, and it showed through
        layer.Children.Add(At(new Grid { Children = { VolumeColumn(), transport, TopBar(), BottomBar() } }, 12, 6, 12, 6));
        UpdateClock();
    }

    /// <summary>Back, the title over its episode and when it ends; at the right how fast it comes in, the party, another stream, the lock.</summary>
    FrameworkElement TopBar()
    {
        var right = Across();
        right.VerticalAlignment = VerticalAlignment.Center;
        if (session is not null && stats is not null)
        {
            // Never narrower: it changes every second and must not shove the title around.
            liveSpeed.MinWidth = 58;
            right.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(14), Background = White(0x1f), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = Across(WIcon("download", 13, Muted), At(Take(liveSpeed), 4), At(WIcon("users", 13, Muted), 10), At(Take(livePeers), 4)),
            });
        }
        if (Party.Enabled && shell.Settings.PartyOn && !KidsMode.On)
            right.Children.Add(Party.Room is { } r
                ? BarButton("users", PartyLabel, r.Unread > 0, OpenParty, 9, 8, Red, Math.Max(r.People, r.Members.Count).ToString())
                : BarButton("users", PartyLabel, false, OpenParty, 9));
        // Another release of what is playing, from where it is; not a guest's, who follows the leader's.
        if (request.ChangeStream is not null && !party.Guest) right.Children.Add(BarButton("layers", "Change stream", false, OpenSources, 9));
        right.Children.Add(BarButton("lock", "Lock", false, () => Lock(true), 9));

        barEpisode = EpisodeTitle();
        var back = RoundIcon("arrow-left", 40, RequestExit, "Back (Esc)");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), Children = { WText(ShownTitle, 18, null, FontWeights.Bold), Take(liveLine) } };
        var bar = Ends(words, right);
        DockPanel.SetDock(back, Dock.Left);
        bar.Children.Insert(0, back);
        bar.VerticalAlignment = VerticalAlignment.Top;
        // Clear of the screen's edge, which it stood right against in full screen.
        return At(bar, 0, BarDrop);
    }

    /// <summary>Where the phone has brightness: volume, dragged along or clicked, to 150%. The speaker mutes.</summary>
    FrameworkElement VolumeColumn() => At(Place(new StackPanel
    {
        Children =
        {
            Tap(WIcon(userMuted ? "volume-x" : "volume", 18), ToggleMute, userMuted ? "Unmute (M)" : "Mute (M)", 99, new Thickness(4)),
            At(Take(volume), 0, 4, 0, 8),
            Place(Take(liveVolume), HorizontalAlignment.Center, VerticalAlignment.Center),
        },
    }, HorizontalAlignment.Left, VerticalAlignment.Center), 6);

    FrameworkElement Transport() => Place(Across(
        RoundIcon("rotate-ccw", 52, () => Skip(-SkipSeconds), "Back 10 seconds (←)"),
        At(RoundIcon(player.IsPlaying ? "pause" : "play", 72, TogglePlay, "Play / pause (Space)"), 44, 0, 44),
        RoundIcon("rotate-cw", 52, () => Skip(SkipSeconds), "Forward 10 seconds (→)")), HorizontalAlignment.Center, VerticalAlignment.Center);

    /// <summary>The time, the bar and the time left; under them the few things reached for mid-film, icons alone. The rest is under More.</summary>
    FrameworkElement BottomBar()
    {
        var line = Ends(Take(seek), At(Take(lengthText), 12, 0, 6));
        DockPanel.SetDock(Take(clockText), Dock.Left);
        line.Children.Insert(0, At(clockText, 6, 0, 12));
        line.Height = 40;

        var row = Place(Across(), HorizontalAlignment.Center, VerticalAlignment.Center);
        void Add(string icon, string name, bool on, Action onClick) => row.Children.Add(At(BarButton(icon, name, on, onClick), 9, 2, 9));
        Add("gauge", $"Speed ({rate}×)", rate != 1, () =>
        {
            if (!party.CanPickSpeed) { ShowHud("The leader sets the speed in a watch party", 2200); return; }
            Open(() => speedOpen = true);
        });
        Add("captions", "Audio & subtitles", player.Spu >= 0, () => Open(() => picking = true));
        // Only once it is in use: found the first time beside the audio tracks.
        if (shell.Settings.EqualizerOn) Add("sliders", "Equalizer", true, () => Open(() => equalizerOpen = true));
        Add("picture-in-picture-2", "Mini player (P)", false, TogglePip);
        Add("ellipsis", "More", scaleIdx != 0 || sleepIdx != 0 || session?.WholeFile == true, () => Open(() => more = true));
        if (series is not null) Add("list", "Episodes", false, () => Open(() => { episodesOpen = true; seriesSeason = null; }));
        // A guest goes on when the leader does.
        if (request.Next is not null && !party.Guest) Add("skip-forward", "Next episode (N)", false, PlayNext);
        Add(fullscreen ? "minimize" : "maximize", fullscreen ? "Exit full screen (F)" : "Full screen (F)", false, ToggleFullscreen);
        return Place(new StackPanel { Children = { line, row } }, HorizontalAlignment.Stretch, VerticalAlignment.Bottom);
    }

    /// <summary>One panel at a time.</summary>
    void Open(Action set)
    {
        CloseSheets();
        set();
        Render();
    }

    void ClosePanels()
    {
        CloseSheets();
        Render();
    }

    // ── Panels and sheets ───────────────────────────────────────────────────

    /// <summary>How far each list is scrolled: a redraw makes it anew, and would put it back at its start.</summary>
    readonly Dictionary<string, double> scrolled = new();

    ScrollViewer Scroller(string key, UIElement content, double start = 0)
    {
        var list = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content };
        list.Loaded += (_, _) => list.ScrollToVerticalOffset(scrolled.GetValueOrDefault(key, start));
        list.ScrollChanged += (_, e) => { if (e.VerticalChange != 0 && list.IsLoaded) scrolled[key] = e.VerticalOffset; };
        return list;
    }

    /// <summary>Down the right of the picture, which stays in view beside it; a click on it closes the panel.</summary>
    FrameworkElement Beside(FrameworkElement page, double width, Brush back) => new Grid
    {
        Children =
        {
            new Border { Background = Black(0x59), Tag = "dim" },
            new Border { Width = Math.Min(width, Math.Max(280, ActualWidth / ControlsScale * 0.94)), HorizontalAlignment = HorizontalAlignment.Right, Background = back, Child = page },
        },
    };

    /// <summary>A panel's icon button: Close, Invite, Leave.</summary>
    Button PanelIcon(string icon, double size, double pad, Action onClick, string name) => Tap(WIcon(icon, size), onClick, name, 99, new Thickness(pad));

    /// <summary>Episodes and Change stream: the name and a close, chips, and the list.</summary>
    FrameworkElement SidePanel(string title, double width, FrameworkElement? chips, FrameworkElement list, bool busy = false)
    {
        var head = Ends(Pad(WText(title, 18, null, FontWeights.Bold), 0, 0), PanelIcon("x", 22, 8, ClosePanels, "Close"));
        if (busy)
        {
            var spin = Spin(20);
            DockPanel.SetDock(spin, Dock.Right);
            head.Children.Insert(1, spin);
        }
        var page = new DockPanel { Margin = new Thickness(16, 12, 12, 0) };
        foreach (var part in new FrameworkElement?[] { head, chips })
            if (part is not null)
            {
                DockPanel.SetDock(part, Dock.Top);
                page.Children.Add(part);
            }
        page.Children.Add(list);
        return Beside(page, width, Black(0xeb));
    }

    /// <summary>A row of chips that scrolls sideways — the wheel, or a drag — with the picked one in view.</summary>
    static FrameworkElement Chips(IEnumerable<FrameworkElement> chips, FrameworkElement? picked)
    {
        var row = Across();
        foreach (var c in chips) row.Children.Add(At(c, 0, 0, 8));
        var rail = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = row, Margin = new Thickness(0, 6, 0, 4) };
        rail.PreviewMouseWheel += (_, e) => { rail.ScrollToHorizontalOffset(rail.HorizontalOffset - e.Delta); e.Handled = true; };
        Controls.Ui.DragScroll(rail);
        rail.Loaded += (_, _) => picked?.BringIntoView();
        return rail;
    }

    /// <summary>The phone's Chip in its dark colours: the app's own takes the theme's, which over the film may be light.</summary>
    Button DarkChip(string label, bool on, Action onClick, bool done = false)
    {
        var words = Across(Pad(WText(label, 14, on ? Brushes.White : Muted, on ? FontWeights.SemiBold : FontWeights.Medium), 0, 0));
        // A green tick on a season watched through.
        if (done) words.Children.Add(At(WIcon("check", 16, Green), 6));
        var chip = Tap(words, onClick, label, 18, new Thickness(16, 0, 16, 0), on ? Red : White(0x14));
        chip.Height = 36;
        return chip;
    }

    /// <summary>Every episode of the show by season, the one playing in view; picking one plays it.</summary>
    FrameworkElement EpisodesPanel()
    {
        var show = series!;
        var at = Meta.IndexOfEpisode(show.Episodes, request.Title, request.Title);
        var playing = at >= 0 ? show.Episodes[at] : null;
        // Specials after the seasons.
        var seasons = show.Episodes.Select(e => e.Season).Distinct().OrderBy(s => s == 0 ? int.MaxValue : s).ToList();
        var season = seriesSeason ?? playing?.Season ?? seasons[0];
        var seen = shell.EpisodeProgress(show.Episodes, show.Imdb);
        var chips = seasons.Select(s => DarkChip(s == 0 ? "Specials" : $"Season {s}", s == season, () => { seriesSeason = s; Render(); }, Meta.SeasonWatched(show.Episodes, s, seen))).ToList();
        LoadStills(show.Imdb, season);
        var shown = show.Episodes.Where(e => e.Season == season).ToList();
        var rows = Rows(shown.Select(ep => EpisodeRow(ep, stills.GetValueOrDefault($"{show.Imdb}:{season}")?.GetValueOrDefault(ep.Number) ?? show.Wide, ep.Id == playing?.Id, seen.GetValueOrDefault(ep.Id))));
        // A row is 84 high and 6 from the next.
        var list = Scroller($"episodes {season}", At(rows, 0, 6, 0, 16), Math.Max(0, shown.FindIndex(e => e.Id == playing?.Id)) * 90);
        return SidePanel("Episodes", 400, seasons.Count > 1 ? Chips(chips, chips.ElementAtOrDefault(seasons.IndexOf(season))) : null, list);
    }

    FrameworkElement EpisodeRow(Episode ep, string? backup, bool here, double seen)
    {
        // In percent.
        var watched = seen >= EpisodeLinks.Watched;
        // One not begun yet keeps its picture and name to itself, as on the title's page.
        var hidden = !here && seen < DetailView.Started && shell.Settings.HideSpoilers;
        var label = hidden ? $"Episode {ep.Number}" : $"{ep.Number}. {ep.Name}";
        var art = new Grid { Width = 128, Height = 72, Children = { hidden ? DetailView.SpoilerArt(ep.Thumbnail ?? backup, ep.Name, backup, 128, 72) : Controls.Ui.Art(ep.Thumbnail ?? backup, ep.Name, 128, 72, 6, fallback: backup) } };
        if (seen > 0 && !watched) art.Children.Add(Place(ProgressLine(seen / 100),HorizontalAlignment.Stretch, VerticalAlignment.Bottom));
        // Watched through: a green disc with a tick on the picture, and the word under the name.
        if (watched)
            art.Children.Add(At(Place(new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Green, Child = WIcon("check", 12) }, HorizontalAlignment.Right, VerticalAlignment.Top), 0, 4, 4));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Children = { Lines(WText(label, 14, null, FontWeights.SemiBold), 20, 2) } };
        if (watched) words.Children.Add(At(Across(WIcon("check", 13, Green), At(WText("Watched", 12, Green, FontWeights.SemiBold), 4)), 0, 2));
        if (here) words.Children.Add(At(WText("Now playing", 12, White(0xb3), FontWeights.Medium), 0, 2));
        return At(Tap(new DockPanel { Children = { art, words } }, () => PlayEpisode(ep), label, 8, new Thickness(6), here ? White(0x1f) : null, give: false), 0, 0, 0, 6);
    }

    /// <summary>
    /// Change stream, as on the phone: the other releases of what is playing, quality chips over them, each the phone's
    /// own card. The one playing is left out.
    /// </summary>
    FrameworkElement SourcesPanel()
    {
        var others = (sourceHits ?? new()).Where(h => h.Uri != request.HistoryUri).ToList();
        var qualities = others.Select(h => h.Quality).OfType<string>().Distinct()
            .OrderBy(q => Array.IndexOf(QualityOrder, q) is >= 0 and var i ? i : QualityOrder.Length).ToList();
        if (sourceQuality is not null && !qualities.Contains(sourceQuality)) sourceQuality = null;
        FrameworkElement? picked = null;
        var chips = new List<FrameworkElement>();
        foreach (var q in new string?[] { null }.Concat(qualities))
        {
            var on = q == sourceQuality;
            var chip = Tap(WText(q ?? "All", 15, null, on ? FontWeights.Bold : FontWeights.Medium), () => { sourceQuality = q; Render(); }, q ?? "All", 99, new Thickness(14, 7, 14, 7), on ? Red : White(0x1f));
            chips.Add(chip);
            if (on) picked = chip;
        }
        var rows = Rows(others.Where(h => sourceQuality is null || h.Quality == sourceQuality).Select(SourceRow));
        if (sourceHits is not null && others.Count == 0) rows.Children.Add(At(WText("No other release found.", 15, White(0xb3)), 0, 6));
        return SidePanel("Change stream", 480, qualities.Count > 1 ? Chips(chips, picked) : null, Scroller($"sources {sourceQuality}", At(rows, 0, 10, 0, 16)), sourceHits is null);
    }

    FrameworkElement SourceRow(Hit hit)
    {
        var tone = Controls.Ui.HealthTone(hit.Seeders);
        var (status, tint) = hit.Direct ? ("Direct", Green)
            : hit.IsTorrent && TorBox.IsCached(hit.Id) ? ("Instant", Green)
            : (tone.Label, tone.Fg switch { "Good" => Green, "Warn" => Amber, _ => Danger });
        Border TagOf(string text) => new() { CornerRadius = new CornerRadius(5), Background = White(0x17), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Child = WText(text, 11, null, FontWeights.SemiBold) };
        var facts = new DockPanel();
        if (hit.Quality is not null) facts.Children.Add(TagOf(hit.Quality));
        if (hit.Scope is "season" or "complete") facts.Children.Add(TagOf(hit.Scope == "season" ? "Pack" : "Complete"));
        facts.Children.Add(Pad(WText(string.Join("  ·  ", new[] { hit.Size > 0 ? Format.Bytes(hit.Size) : null, hit.IsTorrent ? $"{hit.Seeders} seeds" : null, hit.Addon.Length > 0 ? hit.Addon : null }.Where(s => s is not null)), 12, Faint, FontWeights.Medium), 0, 0));
        var name = Lines(WText(hit.Name, 14, null, FontWeights.Medium), 18, 2);
        var speed = Across(At(new Ellipse { Width = 6, Height = 6, Fill = tint, VerticalAlignment = VerticalAlignment.Center }, 8, 0, 5), Pad(WText(status, 12, tint, FontWeights.Bold), 0, 0));
        var body = new StackPanel { Children = { name, At(Ends(facts, speed), 0, 7) } };
        // Only what would spoil the stream, on its own line, and only when there is something to say. A pack's size is
        // many episodes: only a single file's over the running time is a bitrate.
        var mbps = duration > 0 && (hit.Scope == "episode" || hit.PerFileSize) ? hit.Size * 8.0 / (duration / 1000.0) / 1e6 : 0;
        if (Decoders.Choppy(hit.Release.Length > 0 ? hit.Release : hit.Name) is { } choppy) body.Children.Add(At(WText($"Choppy here ({choppy})", 11, Danger, FontWeights.Medium), 0, 4));
        else if (mbps >= 40) body.Children.Add(At(WText($"Needs {(int)mbps} Mb/s", 11, mbps >= 80 ? Danger : Amber, FontWeights.Medium), 0, 4));
        return At(Tap(body, () => SwitchStream(hit), hit.Name, 14, new Thickness(14, 12, 14, 12), White(0x0f), give: false), 0, 0, 0, 6);
    }

    /// <summary>A small card over the buttons, the film in full view round it: the phone's sheets fill its little screen,
    /// which here hid the whole picture for a few rows. A click anywhere else shuts it.</summary>
    FrameworkElement Card(FrameworkElement content, double width) => new Grid
    {
        Children =
        {
            new Border { Background = AllButClear, Tag = "dim" },
            Appear(new Border
            {
                Width = Math.Min(width, Math.Max(200, ActualWidth / ControlsScale - 32)), MaxHeight = Math.Clamp(ActualHeight / ControlsScale - 170, 160, 360),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 104),
                CornerRadius = new CornerRadius(12), Background = Frozen(Color.FromArgb(0xf2, 0x18, 0x18, 0x18)), BorderBrush = White(0x1f), BorderThickness = new Thickness(1),
                Padding = new Thickness(0, 10, 0, 8), Child = content,
            }, "card", 150, dy: 12),
        },
    };

    /// <summary>A card with its name and rows.</summary>
    /// <param name="start">How far down it opens.</param>
    FrameworkElement Sheet(string title, FrameworkElement rows, FrameworkElement? above = null, double width = 260, double start = 0)
    {
        var page = new DockPanel();
        foreach (var part in new FrameworkElement?[] { At(WText(title, 14, null, FontWeights.Bold), 14, 0, 14, 6), above })
            if (part is not null)
            {
                DockPanel.SetDock(part, Dock.Top);
                page.Children.Add(part);
            }
        page.Children.Add(Scroller(title, rows, start));
        return Card(page, width);
    }

    /// <param name="under">The hint on a line of its own, for one too long to stand at the end.</param>
    /// <param name="named">The label is a name — a chapter's, a font's — which isn't translated.</param>
    FrameworkElement SheetRow(string label, bool on, Action onClick, string? hint = null, bool under = false, bool named = false)
    {
        var name = WText(label, 13, on ? Brushes.White : Muted, on ? FontWeights.Bold : FontWeights.Medium);
        if (named) Words.AsWritten(name);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Children = { name } };
        var row = new DockPanel { Children = { Tick(on, Red) } };
        if (hint is not null)
        {
            var more = WText(hint, 12, Faint, FontWeights.Medium);
            if (under) words.Children.Add(more);
            else
            {
                // A chapter's name can be a sentence.
                more.MaxWidth = 150;
                DockPanel.SetDock(more, Dock.Right);
                row.Children.Add(At(Place(more, HorizontalAlignment.Right, VerticalAlignment.Center), 10));
            }
        }
        row.Children.Add(words);
        return Tap(row, onClick, label, 0, new Thickness(14, 7, 14, 7), give: false);
    }

    /// <summary>The place a tick goes in, so names line up ticked or not.</summary>
    static FrameworkElement Tick(bool on, Brush ink)
    {
        var box = new Grid { Width = 18, Height = 18 };
        if (on) box.Children.Add(WIcon("check", 16, ink));
        return box;
    }

    FrameworkElement SpeedSheet() => Sheet("Playback speed", Rows(Rates.Select(r => SheetRow($"{r}×", r == rate, () => { speedOpen = false; SetSpeed(r); }, r == 1 ? "Normal" : null))));

    FrameworkElement PictureSheet() => Sheet("Picture", Rows(Scales.Select((s, i) => SheetRow(s.Label, i == scaleIdx, () => { pictureOpen = false; SetScale(i); }))));

    /// <summary>Sleep and download are toggles: the sheet stays up, its hint showing the new setting.</summary>
    FrameworkElement MoreSheet()
    {
        var rows = new List<FrameworkElement>();
        if (chapters.Count > 0) rows.Add(SheetRow("Chapters", false, () => Open(() => chaptersOpen = true), ChapterNow is >= 0 and var at ? chapters[at].Name : null));
        rows.Add(SheetRow("Picture", false, () => Open(() => pictureOpen = true), Scales[scaleIdx].Label));
        rows.Add(SheetRow("Equalizer", false, () => Open(() => equalizerOpen = true), Sound?.Label ?? "Off"));
        rows.Add(SheetRow("Sleep timer", false, CycleSleep, SleepLabel));
        if (session is { Borrowed: false } or { Held: true }) rows.Add(SheetRow("Download ahead", false, ToggleWholeFile, session.WholeFile ? "Whole file" : "Next 5 minutes"));
        // Shut, so the numbers it turns on are in sight over the film.
        rows.Add(SheetRow("Stats", false, () => { more = false; ToggleInfo(); }, showInfo ? "On" : "Off"));
        if (session is not null) rows.Add(SheetRow("Save a copy", false, SaveCopy, "To the Downloads tab"));
        if (CanGoOut && media is not null && (others ??= OtherPlayers.Found()).Count > 0)
            rows.Add(SheetRow("Play in another app", false, () => { if (others.Count == 1) GoOutside(others[0].Path); else Open(() => playersOpen = true); }, others.Count == 1 ? others[0].Name : null));
        rows.Add(SheetRow("Keyboard shortcuts", false, () => { more = false; ShowShortcutsHelp(); }, "H"));
        return Sheet("More", Rows(rows));
    }

    /// <summary>Audio and subtitles side by side in one card, the online search at the end.</summary>
    FrameworkElement TracksPanel()
    {
        FrameworkElement Column(string name, StackPanel rows)
        {
            var heading = At(WText(name, 14, null, FontWeights.Bold), 10, 0, 0, 6);
            DockPanel.SetDock(heading, Dock.Top);
            return new DockPanel { Children = { heading, Scroller(name, rows) } };
        }
        var columns = new Grid { Margin = new Thickness(6, 0, 6, 0) };
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        var subs = Column("Subtitles", SubtitleList());
        Grid.SetColumn(subs, 2);
        columns.Children.Add(Column("Audio", AudioList()));
        columns.Children.Add(subs);
        return Card(columns, 520);
    }

    FrameworkElement TrackRow(string label, bool on, Action onClick, string? icon = null)
    {
        var name = Pad(Sliding(WText(label, 13, on ? Brushes.White : Muted, on ? FontWeights.Bold : FontWeights.Medium)), 8, 0);
        var mark = icon is null ? Tick(on, Brushes.White) : new Grid { Width = 18, Height = 18, Children = { WIcon(icon, 15, Muted) } };
        return Tap(new DockPanel { Children = { mark, name } }, onClick, label, 8, new Thickness(10, 6, 10, 6), give: false);
    }

    StackPanel AudioList()
    {
        var audio = player.AudioTrackDescription.Where(t => t.Id >= 0).ToList();
        if (audio.Count == 0) return Rows(new[] { At(WText("No audio tracks detected", 13, Faint), 14, 8) });
        return Rows(audio.Select<LibVLCSharp.Shared.Structures.TrackDescription, FrameworkElement>(t =>
        {
            var label = string.IsNullOrWhiteSpace(t.Name) ? $"Audio Track {t.Id}" : TrackName(t.Name);
            return TrackRow(label, player.AudioTrack == t.Id, () =>
            {
                // Stays open: the subtitles beside it are often the next thing changed.
                SetAudio(t.Id);
                ShowHud($"Audio: {label}");
                Render();
            });
        }).Concat(SoundRows()));
    }

    StackPanel SubtitleList()
    {
        void Pick(int id, string label)
        {
            SetSub(id);
            picking = false;
            ShowHud($"Subtitles: {label}", icon: "captions");
            Render();
        }
        var on = player.Spu;
        var list = Rows(new[] { TrackRow("Off", on < 0, () => Pick(-1, "Off")) });
        foreach (var t in player.SpuDescription.Where(t => t.Id >= 0))
        {
            var label = FriendlySub(t.Name, t.Id);
            list.Children.Add(TrackRow(label, on == t.Id, () => Pick(t.Id, label)));
        }
        list.Children.Add(TrackRow("Find subtitles online…", false, () =>
        {
            CloseSheets();
            searchingSubs = true;
            subQuery = request.MetaTitle ?? TitleText.SearchableName(request.Title);
            subResults = new();
            SearchSubs(subQuery);
            Render();
        }, "search"));
        list.Children.Add(TrackRow("Subtitle style", false, () => Open(() => styleOpen = true), "type"));
        if (on < 0) return list;
        list.Children.Add(TimingRows());
        list.Children.Add(SizeRow());
        return list;
    }

    /// <summary>"Timing" or "Size", a step down, the value, a step up.</summary>
    FrameworkElement StepRow(string name, FrameworkElement value, (string Icon, string Name, Action Go, bool Can) down, (string Icon, string Name, Action Go, bool Can) up)
    {
        FrameworkElement Step((string Icon, string Name, Action Go, bool Can) s)
        {
            var b = Tap(WIcon(s.Icon, 15), s.Go, s.Name, 99, new Thickness(7));
            b.Opacity = s.Can ? 1 : 0.35;
            return b;
        }
        var label = WText(name, 12, Muted, FontWeights.Medium);
        label.Width = 50;
        value.MinWidth = 56;
        return At(Across(Pad(label, 0, 0), Step(down), Pad(value, 0, 0), Step(up)), 10, 1);
    }

    /// <summary>Timing a tenth of a second at a time, the middle putting it back; and Sync to a line for a subtitle file.</summary>
    FrameworkElement TimingRows()
    {
        var reset = Tap(WText($"{(subDelay >= 0 ? "+" : "−")}{Math.Abs(subDelay) / 1000.0:0.0} s", 13, subDelay != 0 ? Red : Brushes.White, FontWeights.SemiBold), () => SetDelay(0), "Back to no delay");
        var box = Rows(new[] { StepRow("Timing", reset, ("minus", "Subtitles earlier", () => SetDelay(subDelay - 100), true), ("plus", "Subtitles later", () => SetDelay(subDelay + 100), true)) });
        // Only a subtitle file has lines to read; one built into the video is timed with − and +.
        if (externalSubs.Count == 0)
        {
            box.Children.Add(At(WText("Built into the video: use − and +.", 12, White(0x80)), 10, 0, 0, 2));
            return box;
        }
        var line = WText("Or click here when someone speaks", 12, Muted, FontWeights.Medium);
        line.TextDecorations = TextDecorations.Underline;
        box.Children.Add(At(Place(Tap(line, SyncToLine, "Sync the subtitles: click as someone starts speaking"), HorizontalAlignment.Left, VerticalAlignment.Center), 10, 0, 0, 2));
        if (syncNote is not null)
        {
            var note = WText(syncNote, 12, syncNote.StartsWith("No line") ? Amber : Green, FontWeights.Medium);
            note.TextWrapping = TextWrapping.Wrap;
            box.Children.Add(At(note, 10, 0, 10, 2));
        }
        return box;
    }

    /// <summary>Text size, as the phone's and the TV's panel has it: smaller, the size, bigger.</summary>
    FrameworkElement SizeRow()
    {
        var at = Array.FindIndex(AppSettings.SubSizes, s => s.Key == shell.Settings.SubSize);
        var name = WText(SizeName(shell.Settings.SubSize), 13, null, FontWeights.SemiBold);
        name.TextAlignment = TextAlignment.Center;
        return StepRow("Size", name, ("a-arrow-down", "Smaller subtitles", () => ResizeSubs(-1), at > 0), ("a-arrow-up", "Bigger subtitles", () => ResizeSubs(1), at < AppSettings.SubSizes.Length - 1));
    }

    string FriendlySub(string? raw, int id)
    {
        if (slaveTrackLabels.TryGetValue(id, out var custom) && !string.IsNullOrWhiteSpace(custom))
            return custom;
        var name = (raw ?? "").Trim();
        var external = externalSubs.FirstOrDefault(s => name.Contains(System.IO.Path.GetFileNameWithoutExtension(s.Path), StringComparison.OrdinalIgnoreCase));
        if (external is not null) return external.Label;
        return name.Length == 0 || (name.StartsWith("Track", StringComparison.OrdinalIgnoreCase) && name.Length < 9) ? $"Subtitle {id}" : TrackName(name);
    }

    /// <summary>"My.Film.2008.1080p.x265 - [English]" -> "English": some releases name each track after the file, and in
    /// a small card the language at the end, all that tells one from another, was cut off.</summary>
    static string TrackName(string name) => System.Text.RegularExpressions.Regex.Match(name, @"\w\.\w+\.\w+\..* - \[([^\]]+)\]$") is { Success: true } m ? m.Groups[1].Value : name;

    TextBox? subBox;

    /// <summary>The phone's Find subtitles, with a box over it to search by another name.</summary>
    FrameworkElement SearchSheet()
    {
        if (subBox is null)
        {
            subBox = new TextBox { Style = (Style)FindResource("Field"), Foreground = Brushes.White, CaretBrush = Brushes.White, Tag = "Search by title…", FontSize = 13 };
            subBox.KeyDown += OnSubKey;
            // Kept as it is typed: the sheet drawn again by anything put the old words back.
            subBox.TextChanged += (_, _) => subQuery = subBox.Text;
        }
        var typing = subBox.IsKeyboardFocusWithin;
        Detach(subBox);
        if (subBox.Text != subQuery) subBox.Text = subQuery;
        if (typing) Dispatcher.BeginInvoke(() => subBox.Focus(), DispatcherPriority.Input);
        var go = Tap(subLoading ? Spin(16, Brushes.White) : WIcon("search", 16), () => SearchSubs(subBox.Text), "Search", 17, back: Red);
        go.Width = go.Height = 34;
        var field = At(Ends(new Border { Background = White(0x14), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 0, 10, 0), Height = 34, Child = subBox }, At(go, 8)), 14, 0, 14, 4);

        // First, the language searched in — the Settings one — to change it right here.
        var rows = Rows(new[] { SheetRow("Language: " + (Lang.All.FirstOrDefault(l => l.Code == shell.Settings.SubLang)?.Name ?? shell.Settings.SubLang), false, () => Open(() => langOpen = true), "Change") });
        foreach (var sub in subResults)
            rows.Children.Add(SheetRow(sub.Language.Length > 0 ? sub.Language : "EN", false, () => ApplySub(sub), sub.DisplayName, under: true));
        if (subResults.Count == 0) rows.Children.Add(At(WText(subLoading ? "Searching…" : "Nothing found in this language", 13, Muted, FontWeights.Medium), 40, 7, 14, 7));
        return Sheet("Find subtitles", rows, field, 400);
    }

    /// <summary>The same list as Settings → Subtitles, and the same setting: kept for the next film, and a new pick looks again.</summary>
    FrameworkElement LangSheet() => Sheet("Subtitle language", Rows(Lang.All.Select(l => SheetRow(l.Name, l.Code == shell.Settings.SubLang, () =>
    {
        shell.ChangeSettings(shell.Settings with { SubLang = l.Code });
        Open(() => searchingSubs = true);
        SearchSubs(subQuery);
    }))));

    void OnSubKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || subBox is null) return;
        SearchSubs(subBox.Text);
        e.Handled = true;
    }

    // ── Over the picture ────────────────────────────────────────────────────

    /// <summary>
    /// Paused with the controls away: what you are watching, where you are in it and how much
    /// is left — the reason to glance at a paused screen. Clicks go through to the picture.
    /// </summary>
    FrameworkElement PauseCardView()
    {
        var width = Math.Clamp(ActualWidth / ControlsScale - 56, 100, 460);
        var room = studio is null ? width : Math.Max(60, width - 96);
        var mark = TitleMark(64, room);
        if (studio is not null)
        {
            mark.MaxWidth = room; // Its name too, when it has no logo.
            var beside = StudioLogo.Make(studio, 80, 30, plate: false, onPicture: true);
            beside.Margin = new Thickness(16, 0, 0, 0);
            mark = new StackPanel { Orientation = Orientation.Horizontal, Children = { mark, beside } };
        }
        var body = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(32, 0, 24, 0), Width = width,
            Children = { WText("You're watching", 15, Muted, FontWeights.Medium), At(mark, 0, 8) },
        };
        if (EpisodeTitle(quoted: true) is { } episode) body.Children.Add(At(WText(episode, 18, null, FontWeights.SemiBold), 0, 10));
        if (titleMeta is { } t)
        {
            // The IMDb badge, then year • runtime • genres.
            var facts = Across();
            if (t.Rating is { Length: > 0 } rating)
            {
                facts.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Imdb, Padding = new Thickness(5, 0, 5, 1), VerticalAlignment = VerticalAlignment.Center, Child = WText("IMDb", 11, Brushes.Black, FontWeights.Black) });
                facts.Children.Add(Pad(WText(rating, 13, null, FontWeights.SemiBold), 6, 14));
            }
            var rest = new[] { t.Year is { Length: > 9 } y ? y[..9] : t.Year, t.Runtime }.Concat(t.Genres.Take(2)).Where(s => !string.IsNullOrEmpty(s));
            facts.Children.Add(Pad(WText(string.Join("  •  ", rest), 13, Muted, FontWeights.Medium), 0, 0));
            body.Children.Add(At(facts, 0, 10));
        }
        if ((PlayingEpisode?.Overview ?? titleMeta?.Plot) is { Length: > 0 } plot) body.Children.Add(At(Lines(WText(plot, 14, White(0xcc)), 22, 3), 0, 10));
        if (duration > 0)
        {
            body.Children.Add(At(ProgressLine((double)current / duration, 4), 0, 18));
            body.Children.Add(At(Ends(WText($"{Format.Clock(current / 1000.0)} of {Format.Clock(duration / 1000.0)}", 15, null, FontWeights.SemiBold), WText(TimeLeft(duration - current), 15, Muted, FontWeights.Medium)), 0, 8));
            body.Children.Add(At(Take(livePauseEnds), 0, 4));
        }
        body.Children.Add(At(WText("PAUSED", 12, Muted, FontWeights.Bold), 0, 16));
        // Only after a moment, as on the phone and the TV: a quick pause is not a screen to read.
        return Appear(new Grid { Background = PauseVeil, IsHitTestVisible = false, Children = { body } }, "paused", 700, wait: 800);
    }

    /// <summary>Coarse "how much is left" — "1h 07m left", "23m left".</summary>
    static string TimeLeft(long ms)
    {
        var m = Math.Max(0, (int)Math.Round(ms / 60000.0));
        return m >= 60 ? $"{m / 60}h {m % 60:00}m left" : $"{m}m left";
    }

    FrameworkElement HudPill()
    {
        var words = Across(Pad(WText(hud!, 15, null, FontWeights.SemiBold), 0, 0));
        if (hudIcon is not null) words.Children.Insert(0, At(WIcon(hudIcon, 16), 0, 0, 8));
        return Appear(At(Place(new Border { CornerRadius = new CornerRadius(20), Background = Black(0xc7), Padding = new Thickness(18, 9, 18, 9), IsHitTestVisible = false, Child = words }, HorizontalAlignment.Center, VerticalAlignment.Top), 0, 20), "hud", 200, dy: -30);
    }

    void RenderFailure()
    {
        if (failure is null) return;
        var words = WText(failure, 15, null, FontWeights.SemiBold);
        words.TextWrapping = TextWrapping.Wrap;
        chrome.Children.Add(At(Place(new Border
        {
            CornerRadius = new CornerRadius(20), Background = failureFatal ? Frozen(Color.FromRgb(0xd0, 0x48, 0x3c)) : Black(0xc7), Padding = new Thickness(18, 9, 18, 9),
            MaxWidth = 640, Child = words,
        }, HorizontalAlignment.Center, VerticalAlignment.Top), 0, 20));
    }

    /// <summary>
    /// A skip's own sign, the phone's: the side it went to darkens in a curve, two chevrons and the running total on it.
    /// Beside the controls rather than in them, so skips in a row change it without a redraw.
    /// </summary>
    void ShowFlash(int seconds)
    {
        foreach (var old in floatLayer.Children.OfType<Grid>().Where(g => g.Tag as string == "flash").ToList()) floatLayer.Children.Remove(old);
        double w = overlay.ActualWidth * 0.4, h = overlay.ActualHeight;
        if (w <= 0 || h <= 0 || pip) return;
        var forward = seconds > 0;
        var ink = SeekBar.Way(seconds);
        // Straight along the screen's edge, bulging into the picture.
        var bulge = Geometry.Parse(forward
            ? FormattableString.Invariant($"M{w},0 H{w * 0.2} Q{-w * 0.2},{h / 2} {w * 0.2},{h} H{w} Z")
            : FormattableString.Invariant($"M0,0 H{w * 0.8} Q{w * 1.2},{h / 2} {w * 0.8},{h} H0 Z"));
        var chevrons = WIcon("chevrons-right", 34, ink);
        if (!forward) chevrons.LayoutTransform = new ScaleTransform(-1, 1);
        var words = new StackPanel { Children = { chevrons, At(Place(WText($"{Math.Abs(seconds)} seconds", 13, ink, FontWeights.Medium), HorizontalAlignment.Center, VerticalAlignment.Center), 0, 2) } };
        words.LayoutTransform = new ScaleTransform(ControlsScale, ControlsScale);
        var flash = new Grid { Width = w, Height = h, Tag = "flash", Children = { new Path { Data = bulge, Fill = Black(0x73) }, Place(words, HorizontalAlignment.Center, VerticalAlignment.Center) } };
        Canvas.SetLeft(flash, forward ? overlay.ActualWidth - w : 0);
        floatLayer.Children.Add(flash);
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(350)) { BeginTime = TimeSpan.FromMilliseconds(300) };
        fade.Completed += (_, _) => floatLayer.Children.Remove(flash);
        flash.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Skip recap, intro or credits, bottom-right, where Up next sits later and takes over from it.</summary>
    FrameworkElement SkipIntroButton()
    {
        var words = OnNow?.Label ?? "Skip intro";
        var skip = Tap(Across(WIcon("chevrons-right", 18, Brushes.Black), Pad(WText(words, 15, Brushes.Black, FontWeights.Bold), 8, 0)), SkipIntro, words, 99, new Thickness(18, 11, 18, 11), Brushes.White);
        return Appear(At(Place(new Border { Child = skip }, HorizontalAlignment.Right, VerticalAlignment.Bottom), 0, 0, 20, showUi ? 120 : 28), "intro", 250, dx: 60);
    }

    void SkipIntro()
    {
        if (OnNow is not { } i) return;
        // Nothing after the credits (their end may be infinity): the episode is seen, and the next one is what they skip to.
        if (i.Span == Core.Span.Credits && i.ToTheEnd(duration / 1000.0))
        {
            current = duration;
            PlayNext();
            return;
        }
        SeekTo((long)(i.End * 1000));
        Render();
    }

    const double NextPlayWidth = 120;

    /// <summary>Near the end: the next episode's still, its name, and a button that fills as the countdown runs.</summary>
    FrameworkElement UpNextCard()
    {
        var next = request.Next!.Value;
        // The one after this in the show's list, for its still; the show's backdrop when there is none.
        var after = titleMeta is { } t && PlayingEpisode is { } now ? t.Episodes.ElementAtOrDefault(t.Episodes.IndexOf(now) + 1) : null;
        var backup = titleMeta?.Wide ?? BackdropUrl;
        // Spoilers hidden: its number only, over the show's own picture.
        var hidden = after is not null && shell.Settings.HideSpoilers;
        var label = hidden ? Search.EpisodeTag(after!.Season, after.Number) : next.Name;
        var play = Tap(new Grid
        {
            Width = NextPlayWidth, Height = 38,
            Children = { Take(playFill), Place(Across(WIcon("play", 15, Brushes.Black), At(Take(livePlay), 8)), HorizontalAlignment.Center, VerticalAlignment.Center) },
        }, PlayNext, "Play the next episode (N)", 99, back: Brushes.White);
        var cancel = Tap(WText("Cancel", 14, null, FontWeights.SemiBold), () => { dismissedNext = true; Render(); }, "Cancel", 99, new Thickness(16, 0, 16, 0), White(0x24));
        cancel.Height = 38;
        var name = Lines(WText(label, 15, null, FontWeights.SemiBold), 20, 2);
        name.MaxWidth = 230;
        name.HorizontalAlignment = HorizontalAlignment.Left;
        var words = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { WText("NEXT EPISODE", 11, Muted, FontWeights.Bold), At(name, 0, 4, 0, 10), Across(play, At(cancel, 8)) } };
        var card = new Border { CornerRadius = new CornerRadius(12), Background = Frozen(Color.FromArgb(0xf2, 0x14, 0x14, 0x14)), Padding = new Thickness(12), Child = Across(Controls.Ui.Art(hidden ? backup : after?.Thumbnail ?? backup, label, 150, 84, 6, fallback: backup), words) };
        // Clear of the bar while the controls are up, which a mouse brings up far more than a finger does.
        return Appear(At(Place(card, HorizontalAlignment.Right, VerticalAlignment.Bottom), 0, 0, 16, showUi ? 120 : 16), "next", 250, dx: 120);
    }
}

/// <summary>
/// The loading screen's ring, the phone's: it fills red with the start, the percentage inside it. Until there is
/// anything to report — the wait for a stream's first pieces — it spins with no number: it sat at a still 0% and then
/// the film began. It glides to each new value, the numbers coming in steps.
/// </summary>
public sealed class Ring : FrameworkElement
{
    const double Size = 96, Radius = 45.5;
    static readonly Pen TrackPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x1f, 255, 255, 255)), 5));
    static readonly Pen ArcPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xe5, 0x09, 0x14)), 5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static readonly Typeface Face = new(Ui.Sans, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(Ring),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    readonly RotateTransform spin = new(0, Size / 2, Size / 2);
    bool spinning;
    double percent;

    public double Percent
    {
        get => percent;
        set
        {
            var next = Math.Clamp(value, 0, 100);
            if (next == percent) return;
            // Down only when it starts over, for another opening: at once, not a glide back.
            var ms = next < percent ? 0 : 300;
            percent = next;
            Spin(percent < 1);
            BeginAnimation(ShownProperty, new DoubleAnimation(next, TimeSpan.FromMilliseconds(ms)));
        }
    }

    public Ring()
    {
        Width = Height = Size;
        VerticalAlignment = VerticalAlignment.Center;
        RenderTransform = spin;
        Spin(true);
    }

    void Spin(bool on)
    {
        if (on == spinning) return;
        spinning = on;
        spin.BeginAnimation(RotateTransform.AngleProperty, on ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var c = new Point(Size / 2, Size / 2);
        dc.DrawEllipse(null, TrackPen, c, Radius, Radius);
        var shown = (double)GetValue(ShownProperty);
        // Waiting, with nothing to count yet: a quarter of the ring, turned by the spin.
        var part = spinning ? 0.25 : shown / 100;
        if (part >= 0.999) dc.DrawEllipse(null, ArcPen, c, Radius, Radius);
        else if (part > 0)
        {
            // Clockwise from twelve o'clock.
            var a = part * 2 * Math.PI;
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(new Point(c.X, c.Y - Radius), false, false);
                g.ArcTo(new Point(c.X + Radius * Math.Sin(a), c.Y - Radius * Math.Cos(a)), new Size(Radius, Radius), 0, a > Math.PI, SweepDirection.Clockwise, true, false);
            }
            arc.Freeze();
            dc.DrawGeometry(null, ArcPen, arc);
        }
        if (spinning) return;
        var text = new FormattedText($"{Math.Round(shown)}%", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Face, 20, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point(c.X - text.Width / 2, c.Y - text.Height / 2));
    }
}

/// <summary>The phone's rail at the picture's left edge, for volume here: a slim track filling upwards, a round knob on it; clicked or dragged.</summary>
public sealed class VolumeRail : FrameworkElement
{
    /// <summary>libVLC's ceiling.</summary>
    const double Top = 150;
    const double Knob = 7, Thick = 4;
    static readonly Brush TrackInk = Frozen(new SolidColorBrush(Color.FromArgb(0x47, 255, 255, 255)));

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public event Action<int>? Changed;

    int level;

    public int Level
    {
        set
        {
            if (value == level) return;
            level = value;
            InvalidateVisual();
        }
    }

    public VolumeRail()
    {
        Width = 36;
        Height = 120;
        Cursor = Cursors.Hand;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double x = ActualWidth / 2, run = ActualHeight - 2 * Knob, y = Knob + run * (1 - Math.Clamp(level / Top, 0, 1));
        // The whole of it takes the mouse, not only the thin line.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.DrawRoundedRectangle(TrackInk, null, new Rect(x - Thick / 2, Knob, Thick, run), Thick / 2, Thick / 2);
        dc.DrawRoundedRectangle(Brushes.White, null, new Rect(x - Thick / 2, y, Thick, Knob + run - y), Thick / 2, Thick / 2);
        dc.DrawEllipse(Brushes.White, null, new Point(x, y), Knob, Knob);
    }

    void Follow(MouseEventArgs e)
    {
        var to = (int)Math.Round(Top * Math.Clamp(1 - (e.GetPosition(this).Y - Knob) / (ActualHeight - 2 * Knob), 0, 1));
        // The settings are written with each change.
        if (to != level) Changed?.Invoke(to);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        Follow(e);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) Follow(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        e.Handled = true;
    }
}

/// <summary>The phone's thin scrubber: click anywhere on the track, or drag the head; under the mouse it swells, and tells the time there.</summary>
public sealed class SeekBar : FrameworkElement
{
    public event Action<double>? Scrub;
    public event Action<double>? Commit;

    static Brush Ink(byte a, byte r, byte g, byte b) { var ink = new SolidColorBrush(Color.FromArgb(a, r, g, b)); ink.Freeze(); return ink; }
    static readonly Brush TrackInk = Ink(0x40, 255, 255, 255), HereInk = Ink(0x70, 255, 255, 255), AheadInk = Ink(0x60, 255, 255, 255), Red = Ink(255, 0xe5, 0x09, 0x14);
    static readonly Brush On = Named(PlayerExtras.SeekOn), Back = Named(PlayerExtras.SeekBack);
    static readonly Dictionary<Core.Span, Brush> SkipInk = Enum.GetValues<Core.Span>().ToDictionary(s => s, s => Named(Intro.Tint(s)));
    static Brush Named(string color) { var ink = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); ink.Freeze(); return ink; }

    /// <summary>A seek's colour: green going on, red going back.</summary>
    public static Brush Way(double by) => by < 0 ? Back : On;

    static readonly Typeface Bold = new(Ui.Sans, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), SemiBold = new(Ui.Sans, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    /// <summary>How far the bar has risen to the mouse: 0.4 at rest, 1 held or under it.</summary>
    static readonly DependencyProperty LiftProperty = DependencyProperty.Register("Lift", typeof(double), typeof(SeekBar),
        new FrameworkPropertyMetadata(Rest, FrameworkPropertyMetadataOptions.AffectsRender));
    const double Rest = 0.4;

    double value;
    double? dragging;
    double? hover;

    /// <summary>In ms, for the time shown over the hovered spot.</summary>
    public long Duration { get; set; }

    /// <summary>The film's chapters, each at its second: a gap in the bar, and the name over the time.</summary>
    public IReadOnlyList<(string Name, double At)> Chapters { get; set; } = Array.Empty<(string, double)>();

    /// <summary>The recap, intro and credits, each in its own colour.</summary>
    public IReadOnlyList<Intro> Skips { get; set; } = Array.Empty<Intro>();

    public double Value
    {
        get => value;
        set
        {
            if (this.value == value) return;
            this.value = value;
            if (dragging is null) InvalidateVisual();
        }
    }

    /// <summary>Spans of the file already on disk, as 0–1 ratios; drawn behind the played part.</summary>
    public IReadOnlyList<(double From, double To)> Downloaded
    {
        get => downloaded;
        set
        {
            downloaded = value;
            InvalidateVisual();
        }
    }
    IReadOnlyList<(double From, double To)> downloaded = Array.Empty<(double, double)>();

    public SeekBar()
    {
        Height = 40;
        Cursor = Cursors.Hand;
    }

    void Raise() => BeginAnimation(LiftProperty, new DoubleAnimation(IsMouseOver || dragging is not null ? 1 : Rest, TimeSpan.FromMilliseconds(200)));

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var y = ActualHeight / 2;
        var lift = (double)GetValue(LiftProperty);
        var thick = 3 + 3 * lift;
        var knob = 8 * (0.6 + 0.6 * lift);
        var pct = Math.Clamp(dragging ?? value, 0, 1);
        void Stretch(Brush ink, double from, double to) => dc.DrawRoundedRectangle(ink, null, new Rect(w * from, y - thick / 2, Math.Max(1, w * (to - from)), thick), thick / 2, thick / 2);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight));
        Stretch(TrackInk, 0, 1);
        foreach (var (from, to) in downloaded) Stretch(HereInk, from, to);
        var at = dragging ?? (IsMouseOver ? hover : null);
        // Hovering ahead of the playhead lights the stretch up to the mouse, as YouTube does.
        if (dragging is null && at is double ahead && ahead > pct) Stretch(AheadInk, pct, ahead);
        // Dragged: what was played in white, and the stretch jumped over in its way's colour.
        var ink = dragging is null ? Red : Way(pct - start);
        Stretch(dragging is null ? Red : Brushes.White, 0, dragging is null ? pct : Math.Min(pct, start));
        if (dragging is not null) Stretch(ink, Math.Min(pct, start), Math.Max(pct, start));
        // Over the played part too, so each stays where it is once passed; a few seconds of a long film is still a dot, not a hair.
        if (w > thick) foreach (var (span, from, to) in Intro.OnBar(Skips, Duration / 1000.0)) Stretch(SkipInk[span], Math.Min(from, 1 - thick / w), Math.Max(to, Math.Min(from, 1 - thick / w) + thick / w));
        if (Duration > 0)
            foreach (var (_, chapter) in Chapters)
                if (chapter > 1) dc.DrawRectangle(Brushes.Black, null, new Rect(w * Math.Min(1, chapter * 1000 / Duration) - 1, y - thick / 2, 2, thick));
        var head = new Point(w * pct, y);
        dc.DrawEllipse(ink, null, head, knob, knob);
        if (at is double r && Duration > 0) DrawPeek(dc, r, w, y);
    }

    /// <summary>Above the bar, over the video: the chapter and the time at that spot, and how far from here it is.</summary>
    void DrawPeek(DrawingContext dc, double r, double w, double y)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Words(string text, Typeface face, double size, Brush ink) => new(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, ink, dpi);
        var time = Words(Format.Clock(r * Duration / 1000.0), Bold, 15, Brushes.Black);
        var off = (r - (dragging is null ? value : start)) * Duration / 1000.0;
        var jump = Words($"{(off < 0 ? "−" : "+")}{Format.Clock(Math.Abs(off))}", SemiBold, 13, Way(off));
        var pill = new Rect(0, 0, time.Width + 20, time.Height + 6);
        pill.X = Math.Clamp(w * r - pill.Width / 2, 0, Math.Max(0, w - pill.Width));
        pill.Y = y - 18 - jump.Height - 3 - pill.Height;
        dc.DrawRoundedRectangle(Brushes.White, null, pill, 6, 6);
        dc.DrawText(time, new Point(pill.X + 10, pill.Y + 3));
        dc.DrawText(jump, new Point(pill.X + (pill.Width - jump.Width) / 2, pill.Bottom + 3));
        if (PlayerView.ChapterAt(Chapters, r * Duration / 1000.0) is not (>= 0 and var i)) return;
        var name = Words(Chapters[i].Name, SemiBold, 13, Brushes.White);
        (name.MaxTextWidth, name.MaxLineCount, name.Trimming) = (320, 1, TextTrimming.CharacterEllipsis);
        dc.DrawText(name, new Point(Math.Clamp(w * r - name.Width / 2, 0, Math.Max(0, w - name.Width)), pill.Y - name.Height - 4));
    }

    // The peek is drawn outside the bar; only the bar itself takes the mouse.
    protected override HitTestResult? HitTestCore(PointHitTestParameters p) =>
        new Rect(RenderSize).Contains(p.HitPoint) ? new PointHitTestResult(this, p.HitPoint) : null;

    double RatioAt(MouseEventArgs e) => ActualWidth > 0 ? Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1) : 0;

    /// <summary>Where the film was as the drag began: dragging moves the clock along with it.</summary>
    double start;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        start = value;
        dragging = RatioAt(e);
        Raise();
        Scrub?.Invoke(dragging.Value);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseEnter(MouseEventArgs e) => Raise();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        hover = RatioAt(e);
        if (dragging is null) { InvalidateVisual(); return; }
        dragging = hover;
        Scrub?.Invoke(dragging.Value);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (dragging is null) return;
        var at = dragging.Value;
        dragging = null;
        ReleaseMouseCapture();
        Commit?.Invoke(at);
        Raise();
        InvalidateVisual();
        e.Handled = true;
    }

    /// <summary>The mouse taken from it mid-drag, by the bar going from the screen or another window: let go where it is, not left held.</summary>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        dragging = null;
        Raise();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        hover = null;
        Raise();
        InvalidateVisual();
    }
}
