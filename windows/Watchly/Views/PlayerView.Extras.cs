using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Watchly.Controls;
using Watchly.Core;
using Watchly.Engine;

namespace Watchly.Views;

/// <summary>
/// The player's newer parts, as the phone has them: night mode, the equalizer and the sound's timing, chapters, the
/// subtitles' look, playing in another app, "Are you still watching?" and what a film holds.
/// </summary>
public sealed partial class PlayerView
{
    // ── Sound ───────────────────────────────────────────────────────────────

    /// <summary>This player has been given an equalizer or night mode: taking them off one that never had them starts its sound over for nothing.</summary>
    bool tuned;

    /// <summary>The equalizer and night mode as <paramref name="s"/> has them, on the player as it is: playing or about to.</summary>
    void Tune(AppSettings s)
    {
        var gains = s.EqGains;
        if (gains is null && !s.NightMode && !tuned) return;
        try
        {
            if (gains is null) player.UnsetEqualizer();
            else
            {
                using var eq = new LibVLCSharp.Shared.Equalizer();
                eq.SetPreamp(Core.Equalizer.Preamp(gains));
                for (var i = 0; i < gains.Count; i++) eq.SetAmp(gains[i], (uint)i);
                player.SetEqualizer(eq);
            }
            // After the equalizer, which takes the place of whatever was there.
            if (s.NightMode && !SoundChain.Set(player.NativeReference, gains is null ? "compressor" : "equalizer:compressor"))
                Log.Player("night mode: libVLC didn't take it");
            tuned = gains is not null || s.NightMode;
        }
        catch (Exception e) { Log.Warn("player", $"sound: {e.Message}"); }
    }

    /// <summary>A choice of sound kept, and heard at once.</summary>
    void SetSound(AppSettings next)
    {
        shell.ChangeSettings(next);
        Tune(next);
        Render();
    }

    void DelayAudio(int ms)
    {
        var to = Math.Clamp(ms, -PlayerExtras.AudioMost, PlayerExtras.AudioMost);
        shell.ChangeSettings(shell.Settings with { AudioDelayMs = to });
        player.SetAudioDelay(to * 1000L);
        Render();
    }

    /// <summary>The sound on now; null with the equalizer off.</summary>
    EqSound? Sound => shell.Settings.EqualizerOn ? Core.Equalizer.Sounds.FirstOrDefault(s => s.Key == shell.Settings.EqPreset) : null;

    /// <summary>Under the audio tracks: night mode, the sound's timing, the equalizer.</summary>
    IEnumerable<FrameworkElement> SoundRows()
    {
        var s = shell.Settings;
        yield return TrackRow(s.NightMode ? "Night mode on" : "Night mode off", s.NightMode, () => SetSound(shell.Settings with { NightMode = !shell.Settings.NightMode }), "moon");
        yield return At(Wrapped("Voices and quiet sounds louder, loud scenes held back."), 36, 0, 8, 4);
        var ms = s.AudioDelayMs;
        var reset = Tap(WText($"{(ms >= 0 ? "+" : "−")}{Math.Abs(ms) / 1000.0:0.00} s", 13, ms != 0 ? Red : Brushes.White, FontWeights.SemiBold), () => DelayAudio(0), "Back to no delay");
        yield return StepRow("Timing", reset,
            ("minus", "Sound earlier", () => DelayAudio(shell.Settings.AudioDelayMs - PlayerExtras.AudioStep), ms > -PlayerExtras.AudioMost),
            ("plus", "Sound later", () => DelayAudio(shell.Settings.AudioDelayMs + PlayerExtras.AudioStep), ms < PlayerExtras.AudioMost));
        yield return TrackRow("Equalizer", s.EqualizerOn, () => Open(() => equalizerOpen = true), "sliders");
    }

    static TextBlock Wrapped(string text)
    {
        var words = WText(text, 12, White(0x80));
        words.TextWrapping = TextWrapping.Wrap;
        return words;
    }

    EqBars? bars;

    /// <summary>The sounds down the left, the picked one's ten bars beside them and what it does under those.</summary>
    FrameworkElement EqualizerCard()
    {
        var s = shell.Settings;
        if (bars is null)
        {
            bars = new EqBars(s) { Height = 190 };
            bars.SetValue(EqBars.LitProperty, Red);
            bars.Changed += (next, done) => { if (done) SetSound(next); else Tune(next); };
        }
        bars.Show(s);
        var sounds = Rows(new[] { TrackRow("Off", Sound is null, () => SetSound(shell.Settings.WithSound(null))) }
            .Concat(Core.Equalizer.Sounds.Select(sound => TrackRow(sound.Label, Sound == sound, () => SetSound(shell.Settings.WithSound(sound.Key))))));
        var heading = At(WText("Equalizer", 14, null, FontWeights.Bold), 10, 0, 0, 6);
        DockPanel.SetDock(heading, Dock.Top);
        var list = new DockPanel { Width = 170, Children = { heading, Scroller("equalizer", sounds) } };
        DockPanel.SetDock(list, Dock.Left);

        // Its height is kept, so the bars don't jump.
        var foot = new DockPanel { Height = 40, Margin = new Thickness(8, 6, 0, 0) };
        if (Sound?.Key == Core.Equalizer.Own && s.EqOwnGains.Any(g => g != 0))
        {
            var flat = DarkChip("Reset", false, () => SetSound(shell.Settings with { EqOwn = new() }));
            flat.Height = 30;
            DockPanel.SetDock(flat, Dock.Right);
            foot.Children.Add(flat);
        }
        foot.Children.Add(Pad(Lines(WText(Sound?.About ?? "", 12, White(0x99), FontWeights.Medium), 17, 2), 0, 8));
        return Card(new DockPanel { Margin = new Thickness(6, 0, 14, 0), Children = { list, Rows(new FrameworkElement[] { At(Take(bars), 8), foot }) } }, 620);
    }

    // ── Chapters ────────────────────────────────────────────────────────────

    /// <summary>The film's chapters, each at its second; empty when it has none, or only one.</summary>
    IReadOnlyList<(string Name, double At)> chapters = Array.Empty<(string, double)>();

    void LoadChapters()
    {
        try
        {
            var found = player.FullChapterDescriptions(-1).OrderBy(c => c.TimeOffset)
                .Select((c, i) => (string.IsNullOrWhiteSpace(c.Name) ? I18n.Tr($"Chapter {i + 1}") : c.Name.Trim(), c.TimeOffset / 1000.0)).ToList();
            if (found.Count < 2) return;
            seek.Chapters = chapters = found;
            Log.Player($"{found.Count} chapters");
        }
        catch (Exception e) { Log.Warn("player", $"chapters: {e.Message}"); }
    }

    /// <summary>The one on at <paramref name="second"/>, or -1. A seek lands a moment before the chapter it was for.</summary>
    internal static int ChapterAt(IReadOnlyList<(string Name, double At)> chapters, double second)
    {
        var i = chapters.Count - 1;
        while (i >= 0 && chapters[i].At > second + 0.5) i--;
        return i;
    }

    int ChapterNow => ChapterAt(chapters, current / 1000.0);

    FrameworkElement ChaptersSheet()
    {
        var now = ChapterNow;
        // A row is 32 high: the one on now in view, two before it.
        return Sheet("Chapters", Rows(chapters.Select((c, i) => SheetRow(c.Name, i == now, () => { chaptersOpen = false; SeekTo((long)(c.At * 1000)); Render(); }, Format.Clock(c.At), named: true))),
            width: 360, start: Math.Max(0, now - 2) * 32);
    }

    // ── The subtitles' look ─────────────────────────────────────────────────

    /// <summary>Outline, height, font, and sound descriptions left out. Each reopens the film where it is: see <see cref="Restyle"/>.</summary>
    FrameworkElement StyleSheet()
    {
        var s = shell.Settings;
        TextBlock Name(string text) => At(WText(text, 12, Faint, FontWeights.SemiBold), 14, 10, 14, 2);
        var rows = Rows(new[]
        {
            SheetRow("White", !s.SubYellow, () => Restyle(shell.Settings with { SubYellow = false })),
            SheetRow("Yellow", s.SubYellow, () => Restyle(shell.Settings with { SubYellow = true })),
            SheetRow("Box behind", s.SubBox, () => Restyle(shell.Settings with { SubBox = !shell.Settings.SubBox })),
        });
        // The box takes the edge's place.
        if (!s.SubBox)
        {
            rows.Children.Add(Name("Subtitle style"));
            foreach (var (key, label) in AppSettings.SubEdges) rows.Children.Add(SheetRow(label, s.SubEdge == key, () => Restyle(shell.Settings with { SubEdge = key })));
        }
        rows.Children.Add(Name("Subtitle position"));
        foreach (var (key, label) in AppSettings.SubRaises) rows.Children.Add(SheetRow(label, s.SubRaise == key, () => Restyle(shell.Settings with { SubRaise = key })));
        rows.Children.Add(Name("Subtitle font"));
        rows.Children.Add(SheetRow("Standard", s.SubFont.Length == 0, () => Restyle(shell.Settings with { SubFont = "" })));
        rows.Children.Add(SheetRow("Serif", s.SubFont == "serif", () => Restyle(shell.Settings with { SubFont = "serif" })));
        var own = s.SubFont is not ("" or "serif");
        rows.Children.Add(SheetRow("Your own font", own, () => Open(() => fontsOpen = true), own ? s.SubFont : null));
        rows.Children.Add(Name("Subtitles"));
        rows.Children.Add(SheetRow("Hide sound descriptions", s.HideSounds, () =>
        {
            var next = shell.Settings with { HideSounds = !shell.Settings.HideSounds };
            // Only a file added here changes with it.
            if (externalSubs.Count > 0) Restyle(next);
            else shell.ChangeSettings(next);
            Render();
        }));
        rows.Children.Add(At(Wrapped("Leaves out what is there for those who can't hear, such as [door creaks] and who is speaking. In subtitle files only, not in subtitles inside the film."), 40, 0, 14, 4));
        return Sheet("Subtitle style", rows, width: 320);
    }

    static readonly Lazy<List<string>> InstalledFonts = new(() => Fonts.SystemFontFamilies.Select(f => f.Source).Order().ToList());

    FrameworkElement FontsSheet()
    {
        var fonts = InstalledFonts.Value;
        return Sheet("Your own font", Rows(fonts.Select(f => SheetRow(f, shell.Settings.SubFont == f, () => { Open(() => styleOpen = true); Restyle(shell.Settings with { SubFont = f }); }, named: true))),
            width: 320, start: Math.Max(0, fonts.IndexOf(shell.Settings.SubFont) - 2) * 32);
    }

    /// <summary>
    /// A subtitle file without its sound descriptions; null when it has none. Written as it was read; bytes that are no
    /// Unicode go through one to one, so libVLC is left to work out their alphabet as it would have.
    /// </summary>
    internal static byte[]? Quieted(byte[] bytes)
    {
        if (IsPictures(bytes)) return null;
        Encoding code = new UTF8Encoding(false, throwOnInvalidBytes: true);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE })) code = Encoding.Unicode;
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF })) code = Encoding.BigEndianUnicode;
        string text;
        try { text = code.GetString(bytes); }
        catch (DecoderFallbackException) { text = (code = Encoding.Latin1).GetString(bytes); }
        // The mark at its head, kept there though the first line goes.
        var mark = text.StartsWith('\uFEFF') ? "\uFEFF" : "";
        text = text[mark.Length..];
        var quiet = SoundWords.WithoutInFile(text);
        return quiet == text ? null : code.GetBytes(mark + quiet);
    }

    /// <summary>What libVLC is given for a subtitle file with sound descriptions hidden: a copy without them, or the file itself.</summary>
    static string Quiet(string path)
    {
        try
        {
            if (Quieted(File.ReadAllBytes(path)) is not { } quiet) return path;
            var dir = Path.Combine(Paths.StreamCache, "subs");
            Directory.CreateDirectory(dir);
            var copy = Path.Combine(dir, $"quiet-{(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path):x8}-{Path.GetFileName(path)}");
            File.WriteAllBytes(copy, quiet);
            return copy;
        }
        catch (Exception e)
        {
            Log.Warn("player", $"sound descriptions left in '{Path.GetFileName(path)}': {e.Message}");
            return path;
        }
    }

    // ── In another app ──────────────────────────────────────────────────────

    /// <summary>The film is on in another app, and since when; the torrent goes on being served to it.</summary>
    (string App, string Url, DateTime Since)? outside;
    /// <summary>The players on this PC, looked for when More is first opened.</summary>
    List<(string Name, string Path)>? others;

    /// <summary>A watch party stays here, and so does a link whose server wants headers another app wouldn't send.</summary>
    bool CanGoOut => Party.Room is null && request.Headers is not { Count: > 0 };

    bool PlayOutside(string app, string url, double at)
    {
        // A file by its path: not every player takes the address of one.
        if (OtherPlayers.Open(app, request.LocalPath ?? url, at) is null) return false;
        outside = (OtherPlayers.NameOf(app), url, DateTime.UtcNow);
        Log.Player($"playing in {outside.Value.App}");
        Render();
        return true;
    }

    /// <summary>From More, mid-film: paused here, on there from the same spot.</summary>
    void GoOutside(string app)
    {
        if (media is null) return;
        CloseSheets();
        if (!PlayOutside(app, media.Mrl, current / 1000.0)) { ShowHud("That player couldn't open it, so it plays here.", 2500); return; }
        if (SafeState != VLCState.Paused) player.SetPause(true);
        SavePosition();
    }

    void PlayHere()
    {
        if (outside is not { } was) return;
        outside = null;
        if (media is null)
        {
            if (request.Remote is not null) WatchTorBox();
            Load(was.Url, request.ResumeAt);
        }
        else player.SetPause(false);
        Bump();
        Render();
    }

    /// <summary>
    /// The next minutes kept coming for the other app, by where it reads: its clock isn't known here.
    /// ponytail: a film of unknown length is taken for two hours; it only sets how far ahead is fetched.
    /// </summary>
    void FeedOutside(StreamSession s)
    {
        // Left alone while it opens the film: it reads the start and the index at the end first.
        if (outside is not { } at || (DateTime.UtcNow - at.Since).TotalSeconds < 15 || s.ReadingAt() is not { } reading) return;
        var length = duration > 0 ? duration / 1000.0 : 7200;
        _ = s.KeepBuffer(reading * length, length);
    }

    FrameworkElement PlayersSheet() => Sheet("Play in another app", Rows((others ??= OtherPlayers.Found()).Select(p => SheetRow(p.Name, false, () => GoOutside(p.Path), named: true))));

    FrameworkElement PlayingElsewhere(string app) => Notice(Brushes.Black, "external-link", $"Playing in {app}",
        "Watchly keeps the stream going for it. Leave this open until you're done.", ("Play here instead", PlayHere), ("Stop", RequestExit));

    // ── Are you still watching? ─────────────────────────────────────────────

    /// <summary>Episodes gone on by themselves in a row, nobody touching anything. Static: it outlives the episode, as the sleep timer does.</summary>
    static int untouched;
    bool askStill;

    /// <summary>Over the whole app too, as a test of it: MainWindow.ShowStillWatching.</summary>
    internal static FrameworkElement StillWatching(string name, Action goOn, Action stop) =>
        Notice(Black(0xcc), null, "Are you still watching?", name, ("Keep watching", goOn), ("I'm done", stop));

    /// <summary>A page over the film with two ways on, the first of them the red one with a play sign.</summary>
    static FrameworkElement Notice(Brush back, string? icon, string title, string line, (string Name, Action Go) first, (string Name, Action Go) second)
    {
        TextBlock Middle(TextBlock t) { t.TextAlignment = TextAlignment.Center; t.TextWrapping = TextWrapping.Wrap; return t; }
        Button Wide((string Name, Action Go) go, string? sign, Brush fill)
        {
            var words = Place(Across(Pad(WText(go.Name, 15, null, FontWeights.SemiBold), 0, 0)), HorizontalAlignment.Center, VerticalAlignment.Center);
            if (sign is not null) words.Children.Insert(0, At(WIcon(sign, 18), 0, 0, 8));
            var b = Controls.Ui.Button(words, go.Go);
            (b.Height, b.Background, b.Tag) = (44, fill, 22.0);
            return b;
        }
        var body = new StackPanel { Width = 332, Margin = new Thickness(24) };
        if (icon is not null) body.Children.Add(At(Place(WIcon(icon, 36, White(0x99)), HorizontalAlignment.Center, VerticalAlignment.Center), 0, 0, 0, 16));
        body.Children.Add(Middle(WText(title, icon is null ? 24 : 18, null, FontWeights.Bold)));
        // With no icon it is "Are you still watching?", and the line a title.
        var under = Middle(WText(line, 14, White(0xb3)));
        if (icon is null) Words.AsWritten(under);
        if (line.Length > 0) body.Children.Add(At(under, 0, 6));
        body.Children.Add(At(Wide(first, "play", Red), 0, 22));
        body.Children.Add(At(Wide(second, null, White(0x1f)), 0, 10));
        // Smaller where there is no room: the mini window.
        return new Grid { Background = back, Children = { new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = body } } };
    }

    // ── What a film holds ───────────────────────────────────────────────────

    readonly WarningsCard warnings = new() { LayoutTransform = new ScaleTransform(ControlsScale, ControlsScale) };
    bool warned;

    /// <summary>As a film starts, never as one is gone on with: its age rating, and the worst of what is in it.</summary>
    async Task LoadWarnings()
    {
        if (warned) return;
        warned = true;
        if (!shell.Settings.ContentWarnings || current > 60_000 || request.Imdb is not { Length: > 0 } imdb) return;
        try
        {
            var held = await ContentGuide.Of(imdb);
            var certificate = (await Tmdb.Title(imdb, request.Kind ?? (Search.ParseEpisode(request.Title) is not null ? "tv" : "movie")))?.Certificate;
            if (disposed || (held.Count == 0 && certificate is null)) return;
            warnings.Fill(certificate, held.Take(3).ToList());
            Render();
        }
        catch (Exception e) { Log.Warn("player", $"content warnings: {e.Message}"); }
    }

    /// <summary>Each panel these are drawn in, for the smoke test.</summary>
    internal IEnumerable<(string Name, Func<FrameworkElement> Make)> Panels()
    {
        seek.Chapters = chapters = new[] { ("Opening", 0.0), ("The long way round to the other side of the mountain", 90.0) };
        others = new() { ("VLC", "vlc.exe"), ("mpv", "mpv.exe") };
        yield return ("chapters", ChaptersSheet);
        yield return ("equalizer", EqualizerCard);
        yield return ("subtitle style", StyleSheet);
        yield return ("subtitle fonts", FontsSheet);
        yield return ("other players", PlayersSheet);
        yield return ("more", MoreSheet);
        yield return ("sound rows", () => Rows(SoundRows()));
        yield return ("playing elsewhere", () => PlayingElsewhere("VLC"));
        yield return ("still watching", () => StillWatching("Some Show", () => { }, () => { }));
        yield return ("content warnings", () =>
        {
            var card = new WarningsCard();
            card.Fill("TV-MA", new() { new("Violence", 3), new("Strong language", 2) });
            card.Clear = true;
            return card;
        });
    }
}

/// <summary>
/// What a film holds, at the top left as it begins, drawn as the phone does: a bar glides down, and just behind it each
/// line fades in as it slides down to its place, the next one starting before it has settled. All stays for five seconds
/// and goes the way it came. Only over a clear picture: it steps back for the controls, and is done if it had been read by then.
/// </summary>
public sealed class WarningsCard : Grid
{
    /// <summary>How much is drawn, in lines' turns: a line starts at its own number.</summary>
    static readonly DependencyProperty DrawnProperty = DependencyProperty.Register("Drawn", typeof(double), typeof(WarningsCard),
        new PropertyMetadata(0.0, (d, _) => ((WarningsCard)d).Paint()));
    static readonly KeySpline Ease = new(0.4, 0, 0.2, 1);

    readonly ScaleTransform down = new(1, 0);
    readonly StackPanel lines = new() { Margin = new Thickness(12, 0, 0, 0) };
    readonly DispatcherTimer hold = new() { Interval = TimeSpan.FromMilliseconds(PlayerExtras.WarningsMs) };
    bool clear, read, over;
    readonly Border bar;
    int turn;

    public WarningsCard()
    {
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(24);
        bar = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = down };
        bar.SetResourceReference(Border.BackgroundProperty, "Accent");
        Children.Add(bar);
        Children.Add(lines);
        hold.Tick += (_, _) => { hold.Stop(); over = true; To(0, All * PlayerExtras.TurnOutMs); };
    }

    double All => lines.Children.Count - 1 + PlayerExtras.LineTurns;

    public void Fill(string? certificate, List<ContentWarning> held)
    {
        TextBlock Text(string text, double size, double opacity, FontWeight weight) =>
            new() { Text = text, FontSize = size, FontWeight = weight, Foreground = Brushes.White, Opacity = opacity };
        lines.Children.Clear();
        if (certificate is not null) lines.Children.Add(Text(certificate, 12, 1, FontWeights.Bold));
        // In pieces, so each word is said in the viewer's language.
        foreach (var w in held)
            lines.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { Text(w.What, 11, 0.9, FontWeights.SemiBold), Text("  ·  ", 11, 0.6, FontWeights.Medium), Text(w.Word, 11, 0.6, FontWeights.Medium) } });
        foreach (FrameworkElement line in lines.Children)
        {
            line.Margin = new Thickness(0, 2, 0, 2);
            line.RenderTransform = new TranslateTransform();
        }
        Paint();
        if (clear) Begin();
    }

    /// <summary>Nothing else is over the picture.</summary>
    public bool Clear
    {
        set
        {
            if (value == clear) return;
            clear = value;
            if (lines.Children.Count == 0) return;
            if (clear)
            {
                if (!over) Begin();
                return;
            }
            hold.Stop();
            over = read;
            To(0, 150);
        }
    }

    void Begin() => To(All, All * PlayerExtras.TurnInMs, () => { read = true; hold.Start(); });

    void To(double drawn, double ms, Action? then = null)
    {
        var mine = ++turn;
        var move = new DoubleAnimation(drawn, TimeSpan.FromMilliseconds(ms));
        move.Completed += (_, _) => { if (mine == turn) then?.Invoke(); };
        BeginAnimation(DrawnProperty, move);
    }

    void Paint()
    {
        var drawn = (double)GetValue(DrawnProperty);
        // How far along a part is that starts at [from] and takes [turns].
        double Part(double from, double turns) => Ease.GetSplineProgress(Math.Clamp((drawn - from) / turns, 0, 1));
        down.ScaleY = Part(0, All);
        bar.Opacity = Part(0, 2);
        for (var i = 0; i < lines.Children.Count; i++)
        {
            var p = Part(i + 0.5, PlayerExtras.LineTurns - 0.5);
            lines.Children[i].Opacity = p;
            ((TranslateTransform)lines.Children[i].RenderTransform).Y = (p - 1) * 12;
        }
    }
}
