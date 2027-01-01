using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using LibVLCSharp.WPF;
using Watchly.Controls;
using Watchly.Core;
using Watchly.Engine;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Watchly.Views;

/// <summary>
/// Starting libVLC loads every plugin DLL (300+) unless plugins.dat caches
/// them, and the package ships none — seconds on a cold disk, which froze the
/// window on first play. App warms it on a worker at launch; the first run
/// also writes the cache (if the folder is writable) so later ones skip the scan.
/// Its own class, not a PlayerView static: touching a PlayerView static from the
/// worker ran PlayerView's type initializer there, and the brushes it made then
/// belonged to that thread ("Cannot use a DependencyObject that belongs to a
/// different thread than its parent Freezable").
/// </summary>
static class VlcLibrary
{
    // No metadata lookups on the internet and no Lua scripts (which do such lookups): what is
    // played stays on this machine. The Lua plugin isn't shipped either — see Watchly.csproj.
    // --verbose=1: warnings and errors reach Listen below. Under --quiet a 4K film froze and lost its sound with
    // the buffer full and nothing in the log to say whether the decoder, the audio output or the stream was at fault.
    static readonly string[] Args = { "--no-video-title-show", "--no-osd", "--verbose=1", "--no-metadata-network-access", "--no-lua" };
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<LibVLC>> styled = new();

    /// <summary>When each VLC warning was last written, and how many came since: "picture is too late" comes by the hundred.</summary>
    static readonly Dictionary<string, (long At, int Since)> heard = new();

    /// <summary>libVLC's warnings and errors into the log, each kind at most every 5 s with a count of the rest.</summary>
    /// <summary>Until when every libVLC line is logged, debug ones too: the opening, where a native crash leaves nothing else.</summary>
    static long verboseUntil;

    /// <summary>Log all of libVLC for the next <paramref name="ms"/>; the log flushes each line, so a crash's last step shows.</summary>
    public static void Verbose(int ms) => verboseUntil = Environment.TickCount64 + ms;

    static void Listen(LibVLC lib) => lib.Log += (_, e) =>
    {
        if (Environment.TickCount64 < verboseUntil) { Log.Player($"vlc[{e.Level}] {e.Module}: {e.Message}"); return; }
        if (e.Level < LogLevel.Warning) return;
        var key = $"{e.Module}: {e.Message}";
        // Numbers in a message (a timestamp, a delay) would make every line a kind of its own.
        var kind = System.Text.RegularExpressions.Regex.Replace(key, @"-?\d+", "#");
        var now = Environment.TickCount64;
        string? line = null;
        lock (heard)
        {
            if (!heard.TryGetValue(kind, out var h) || now - h.At > 5000)
            {
                line = h.Since > 0 ? $"vlc {key} (and {h.Since} more like it)" : $"vlc {key}";
                heard[kind] = (now, 0);
            }
            else heard[kind] = (h.At, h.Since + 1);
        }
        if (line is not null) Log.Player(line);
    };

    public static readonly Lazy<LibVLC> Instance = new(() =>
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        LibVLCSharp.Shared.Core.Initialize();
        var plugins = Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64", "plugins");
        var args = Args.ToList();
        if (!File.Exists(Path.Combine(plugins, "plugins.dat"))) args.Add("--reset-plugins-cache");
        var made = new LibVLC(args.ToArray());
        Listen(made);
        Log.Player($"libVLC ready in {clock.ElapsedMilliseconds} ms");
        return made;
    });

    /// <summary>
    /// libVLC reads the subtitles' look only when an instance starts — not from a media option —
    /// so each gets its own instance, made once (milliseconds, after Instance cached the plugins).
    /// </summary>
    /// <param name="height">The picture's, in pixels.</param>
    public static LibVLC For(AppSettings s, double height)
    {
        var args = PlayerExtras.VlcArgs(s, height);
        return styled.GetOrAdd(string.Join('\n', args), look => new(() =>
        {
            _ = Instance.Value;
            var lib = new LibVLC(Args.Concat(args).ToArray());
            Listen(lib);
            return lib;
        })).Value;
    }

    public static void Warm() => _ = Task.Run(() => Instance.Value);
}

/// <summary>
/// src/screens/PlayerScreen.tsx on libVLC — the same engine the phone uses, so
/// every codec, container, audio track and subtitle format plays. The controls
/// are ours, drawn over the video, because no engine ships an overlay that knows
/// about swarm stats or piece-level buffering.
/// </summary>
public sealed partial class PlayerView : UserControl, IDisposable, IPartyPlayer
{
    const int SkipSeconds = 10;
    const double ControlsScale = 1.25;
    const int UpNextSeconds = 30;
    /// <summary>The phone's speeds.</summary>
    static readonly double[] Rates = { 0.5, 0.75, 1, 1.25, 1.5, 2 };
    static readonly (string Label, string? Aspect, bool Crop, float Scale)[] Scales =
    {
        ("Best fit", null, false, 0),
        ("Stretch", "fill", false, 0),
        ("Zoom to fill", "fill", true, 0),
        ("16:9", "16:9", false, 0),
        ("4:3", "4:3", false, 0),
        ("Original", null, false, 1),
    };

    public static void Warm() => VlcLibrary.Warm();

    public event Action? Exited;

    readonly PlaybackRequest request;
    readonly MainWindow shell = MainWindow.Shell;
    readonly VideoView video = new();
    MediaPlayer player;
    /// <summary>Gets about in a .ts or .m2ts, which libVLC can't.</summary>
    readonly TsJumps ts;
    LibVLC vlc = VlcLibrary.For(MainWindow.Shell.Settings, PictureHeight);
    /// <summary>In pixels, not WPF's units: the window's, as the player has no size of its own while it is made.</summary>
    static double PictureHeight => MainWindow.Shell.ActualHeight * VisualTreeHelper.GetDpi(MainWindow.Shell).DpiScaleY;
    readonly Grid overlay = new() { Background = Brushes.Black };
    readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromMilliseconds(300) };
    /// <summary>The bar goes after this long untouched, in seconds, as on the phone.</summary>
    const int HideAfter = 4;
    readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromSeconds(HideAfter) };
    readonly DispatcherTimer clickTimer = new() { Interval = TimeSpan.FromMilliseconds(230) };
    readonly CancellationTokenSource life = new();

    StreamSession? session;
    Media? media;
    bool disposed;
    Core.Title? titleMeta;
    /// <summary>The network or first studio, beside the title on the pause card.</summary>
    Studio? studio;
    /// <summary>The title's logo for the pause card; null (no logo) falls back to its name.</summary>
    BitmapSource? logo;
    bool started;
    bool showUi = true;
    bool locked;
    bool buffering;
    bool stalled;
    double bufferPct;
    long duration;
    long current;
    long lastMovedTime = -1;
    DateTime lastMovedAt = DateTime.UtcNow;
    DateTime seekAt = DateTime.MinValue;
    int reloads;
    /// <summary>Where the last recovery restarted, in ms — five seconds past it counts as going again.</summary>
    long reloadFrom;
    int scaleIdx;
    double rate = 1;
    /// <summary>Audio &amp; Subtitles: the two lists side by side, as Netflix shows them.</summary>
    bool picking;
    bool searchingSubs;
    /// <summary>Everything that is not in the bottom row — the phone's More sheet.</summary>
    bool more;
    /// <summary>Playback speed: every speed in a list to pick from, as the phone's sheet.</summary>
    bool speedOpen;
    /// <summary>The picture modes, and the languages to look for subtitles in: lists to pick from too.</summary>
    bool pictureOpen, langOpen;
    /// <summary>The film's chapters, the equalizer, the subtitles' look, the fonts here, the other players here.</summary>
    bool chaptersOpen, equalizerOpen, styleOpen, fontsOpen, playersOpen;
    bool SheetOpen => picking || searchingSubs || more || episodesOpen || partyOpen || sourcesOpen || speedOpen || pictureOpen || langOpen
        || chaptersOpen || equalizerOpen || styleOpen || fontsOpen || playersOpen;
    void CloseSheets()
    {
        picking = searchingSubs = more = episodesOpen = partyOpen = sourcesOpen = speedOpen = pictureOpen = langOpen = false;
        chaptersOpen = equalizerOpen = styleOpen = fontsOpen = playersOpen = false;
        // Opened again, a list starts from its own start.
        scrolled.Clear();
    }
    /// <summary>Change stream: open, the releases found (null while asking), and the quality the list is narrowed to.</summary>
    bool sourcesOpen;
    List<Core.Hit>? sourceHits;
    string? sourceQuality;
    static readonly string[] QualityOrder = { "4K", "2160p", "1080p", "720p", "480p" };
    /// <summary>The show this is an episode of, once its episode list is in, and the season on show in the list.</summary>
    Core.Title? series;
    int? seriesSeason;
    /// <summary>TMDB's stills for the season on show, where metahub's are 404s; and which season they are.</summary>
    readonly Dictionary<string, Dictionary<int, string>> stills = new();
    bool episodesOpen;
    bool dismissedNext;
    /// <summary>IntroDB's recap, intro and credits for this episode, once it answers, and the one on now.</summary>
    List<Intro> skips = new();
    Intro? OnNow => Intro.At(skips, current / 1000.0, duration / 1000.0, next: request.Next is not null && !dismissedNext && Sleep[sleepIdx] >= 0 && !party.Guest);
    /// <summary>Once per intro: seeking back into it to watch it is not undone.</summary>
    bool autoSkipped;
    bool fullscreen;
    /// <summary>Set by Play next while the episode being left was fullscreen; the next player takes it up.</summary>
    static bool nextFullscreen;
    readonly bool startFullscreen;
    bool pip;
    string? failure;
    bool failureFatal;
    string? hud, hudIcon;
    /// <summary>Clears the HUD on its own: left to the tick, anything that failed earlier in it kept the HUD up for good.</summary>
    readonly DispatcherTimer hudTimer = new(DispatcherPriority.Normal);
    DateTime lastSave = DateTime.UtcNow;
    readonly List<SavedSub> externalSubs;
    readonly HashSet<string> addedSlaves = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<int, string> slaveTrackLabels = new();
    /// <summary>The track each added file became, by path.</summary>
    readonly Dictionary<string, int> slaveTracks = new(StringComparer.OrdinalIgnoreCase);
    List<Sub> subResults = new();
    bool subLoading;
    string subQuery = "";
    Progress? stats;
    /// <summary>On the screen, and kept through the episodes: a new player under a mouse left where it was is no move.</summary>
    static Point lastMousePos;
    DateTime lastLog = DateTime.MinValue;

    bool IsPlayingSafe
    {
        get
        {
            if (disposed) return false;
            try
            {
                var p = player;
                return p.NativeReference != IntPtr.Zero && p.IsPlaying;
            }
            catch
            {
                return false;
            }
        }
    }

    VLCState SafeState
    {
        get
        {
            if (disposed) return VLCState.Stopped;
            try
            {
                var p = player;
                return p.NativeReference != IntPtr.Zero ? p.State : VLCState.Stopped;
            }
            catch
            {
                return VLCState.Stopped;
            }
        }
    }

    // Chrome, rebuilt when state changes rather than bound.
    readonly Grid chrome = new();

    public PlayerView(PlaybackRequest request)
    {
        this.request = request;
        ArmSleep();
        // Subtitles found online and kept for this file. The torrent's own come fresh from the
        // stream each time: ones stored before were every episode's of a pack, not just this one's.
        externalSubs = request.SavedSubs.Where(s => File.Exists(s.Path) && !s.Path.StartsWith(Paths.StreamCache, StringComparison.OrdinalIgnoreCase)).ToList();
        if (request.LocalPath is not null)
        {
            try
            {
                var dir = Path.GetDirectoryName(request.LocalPath);
                if (dir is not null && Directory.Exists(dir))
                {
                    // A season's folder holds every episode's subtitles; only this video's go on.
                    var names = Directory.GetFiles(dir).Select(Path.GetFileName).OfType<string>().Where(n => Pick.IsSubtitleName(n) || Pick.IsVideoName(n)).ToList();
                    var files = names.Select((n, i) => new TorrentFileInfo { Index = i, Path = n, Name = n, IsVideo = Pick.IsVideoName(n), IsSubtitle = Pick.IsSubtitleName(n) }).ToList();
                    var me = files.FindIndex(f => f.Name.Equals(Path.GetFileName(request.LocalPath), StringComparison.OrdinalIgnoreCase));
                    foreach (var f in me < 0 ? Enumerable.Empty<string>() : Pick.SubtitlesFor(files, me).Select(i => Path.Combine(dir, files[i].Name)))
                    {
                        if (!externalSubs.Any(s => s.Path.Equals(f, StringComparison.OrdinalIgnoreCase)))
                            externalSubs.Add(new SavedSub(f, Path.GetFileName(f)));
                    }
                }
            }
            catch { }
        }
        Background = Brushes.Black;
        Focusable = true;

        party = new PartyDriver(this, () => shell.Settings);
        party.Floats += Float;
        ts = new(spot => player.Position = spot);
        player = NewPlayer();
        video.MediaPlayer = player;
        infoPanel = new(BuildInfoPanel);
        // Picture mode and speed carry over from the last video (volume already does).
        scaleIdx = Math.Max(0, Array.FindIndex(Scales, s => s.Label == shell.Settings.PlayerScale));
        if (Rates.Contains(shell.Settings.PlaybackRate)) rate = shell.Settings.PlaybackRate;
        LoadSeries();
        video.Content = overlay;
        Content = video;

        // Sized for a phone; on a desktop screen watched from further away everything reads
        // small. One scale keeps text, icons and buttons in proportion.
        chrome.LayoutTransform = new ScaleTransform(ControlsScale, ControlsScale);
        // Said here: the overlay is a window of its own (LibVLCSharp's), which does not get the main window's font.
        System.Windows.Documents.TextElement.SetFontFamily(overlay, Controls.Ui.Sans);
        // Under the controls and not rebuilt with them: it draws itself in.
        overlay.Children.Add(warnings);
        overlay.Children.Add(chrome);
        // Over the controls and never rebuilt with them, so a reaction rises on through a redraw.
        overlay.Children.Add(floatLayer);
        overlay.MouseMove += OnOverlayMouseMove;
        overlay.MouseLeave += OnOverlayMouseLeave;
        overlay.MouseLeftButtonDown += OnPictureDown;
        overlay.MouseWheel += OnOverlayMouseWheel;
        overlay.PreviewMouseDown += (_, _) => untouched = 0;
        PreviewKeyDown += (_, e) => HandleKey(e);
        PreviewKeyUp += (_, e) => HandleKeyUp(e);
        System.Windows.Interop.ComponentDispatcher.ThreadFilterMessage += OnThreadMessage;
        Application.Current.Deactivated += OnAppLeft;
        Application.Current.Activated += OnAppBack;

        seek.Scrub += ratio => { seekAt = DateTime.UtcNow; current = (long)(ratio * duration); UpdateClock(); Bump(); };
        seek.Commit += ratio => SeekTo((long)(ratio * duration));
        // The rail shows the number itself: no HUD, whose redraw would take the rail from under the mouse.
        volume.Changed += level => { SetVolume(level, quiet: true); UpdateLive(); Bump(); };

        // Stretch and Zoom to fill follow the window's shape, so a resize re-applies them (once it settles).
        scaleAfterResize.Tick += (_, _) => { scaleAfterResize.Stop(); ApplyScale(); };
        SizeChanged += (_, _) => { scaleAfterResize.Stop(); scaleAfterResize.Start(); };

        // Caught here: a timer whose tick throws is never started again, and the clock and the saved place stood still from then on.
        tick.Tick += (_, _) => { try { OnTick(); } catch (Exception e) { Log.Error("player", "tick", e); } };
        hideTimer.Tick += (_, _) =>
        {
            if (disposed) return;
            if (SheetOpen || Mouse.Captured is SeekBar or VolumeRail)
            {
                return;
            }
            // Paused hides too: the paused screen is the pause card, not the controls.
            if (IsPlayingSafe || SafeState is VLCState.Playing or VLCState.Paused)
            {
                hideTimer.Stop();
                showUi = false;
                Render();
            }
            else
            {
                hideTimer.Interval = TimeSpan.FromSeconds(2);
            }
        };
        clickTimer.Tick += (_, _) => { clickTimer.Stop(); ToggleUi(); };
        hudTimer.Tick += (_, _) => { hudTimer.Stop(); hud = null; Render(); };

        startFullscreen = nextFullscreen;
        nextFullscreen = false;
        Loaded += (_, _) =>
        {
            Focus();
            Keyboard.Focus(this);
            if (startFullscreen && !fullscreen) ToggleFullscreen();
        };
        tick.Start();
        Render();
        _ = Start();
        _ = LoadTitleMeta();
        _ = LoadIntro();
    }

    /// <summary>The episode the intro was last asked for: a pack's "- 05" is only placed once the episode list or the torrent is in.</summary>
    object? introAsked;

    /// <summary>This episode's or film's intro — asked again as the episode becomes known, as on the TV.</summary>
    async Task LoadIntro()
    {
        if (skips.Count > 0 || request.Imdb is not { Length: > 0 } imdb) return;
        var ep = PlayingEp;
        var key = (object?)ep ?? "none";
        if (Equals(introAsked, key)) return;
        introAsked = key;
        var found = ep is { } at ? await IntroDb.Find(imdb, at.Season, at.Episode)
            : request.Kind == "movie" ? await IntroDb.Find(imdb) : new();
        // An earlier ask, still out when this one answered, never clears what it found.
        if (found.Count == 0 || disposed) return;
        seek.Skips = skips = found;
        Render();
    }

    /// <summary>The pause card's rating, facts and plot — Cinemeta's, cached, so usually already here.</summary>
    async Task LoadTitleMeta()
    {
        if (request.Imdb is not { Length: > 0 } imdb) return;
        var kind = request.Kind ?? (Search.ParseEpisode(request.Title) is not null ? "tv" : "movie");
        try
        {
            titleMeta = await Meta.LoadTitle(imdb, kind);
            logo = await ImageUrl.Fetch($"https://images.metahub.space/logo/medium/{imdb}/img");
        }
        catch { }
        if (disposed) return;
        _ = LoadIntro();
        if (PauseCard || Preparing) Render();
        if (KidsMode.On) return;
        try { studio = (await Tmdb.Title(imdb, kind))?.Studios.FirstOrDefault(s => s.Logo is not null); }
        catch (Exception e) { Log.Warn("player", $"studio: {e.Message}"); }
        if (studio is not null && !disposed && PauseCard) Render();
    }

    /// <summary>The libVLC player, its events wired.</summary>
    MediaPlayer NewPlayer()
    {
        var p = new MediaPlayer(vlc) { EnableHardwareDecoding = true, EnableKeyInput = false, EnableMouseInput = false };
        // A player swapped out for a new subtitle size still reports while it stops: ignored.
        void On(Action action) => Ui(() => { if (p == player) action(); });

        p.Playing += (_, _) => On(() =>
        {
            buffering = false;
            // The audio output exists now, and it picks up whatever mute Windows remembered
            // for this app (a pause in an older build muted it); only the viewer's M mutes.
            // Likewise the saved volume: set before playback there is no output to take it.
            player.Mute = userMuted;
            player.Volume = shell.Settings.Volume;
            // A player swapped in for a new subtitle size keeps the timing.
            if (subDelay != 0) player.SetSpuDelay(subDelay * 1000);
            if (shell.Settings.AudioDelayMs != 0) player.SetAudioDelay(shell.Settings.AudioDelayMs * 1000L);
            // Too little film in hand: held on the loading screen, not begun and stopped a second later (OnTick lets it go).
            if (firstPlay && !letGo && FilmInHand() < 1)
            {
                if (heldSince is null) (heldSince, heldAt) = (DateTime.UtcNow, session?.ReadTo);
                player.SetPause(true);
                return;
            }
            (letGo, heldSince, heldAt) = (true, null, null);
            // A film opens on its picture alone: the controls come with the mouse, or stay round what is open in them.
            var alone = firstPlay && !restorePause && !SheetOpen;
            OnPlaying();
            if (alone) { hideTimer.Stop(); showUi = false; }
            else Bump();
            Render();
        });
        p.Paused += (_, _) => On(Render);
        p.Buffering += (_, e) => On(() =>
        {
            bufferPct = e.Cache;
            ts.Buffered(e.Cache);
            var now = e.Cache < 100;
            if (now != buffering) { buffering = now; Render(); }
        });
        p.LengthChanged += (_, e) => On(() => { if (e.Length > 0) Runs(e.Length); });
        p.PositionChanged += (_, e) => On(() => ts.Position(e.Position));
        p.TimeChanged += (_, e) => On(() =>
        {
            if (!ts.Time(e.Time)) return;
            // Between asking for a seek and it landing this still reports the old spot.
            if ((DateTime.UtcNow - seekAt).TotalMilliseconds < 1200) return;
            current = e.Time;
            if (Math.Abs(current - request.ResumeAt * 1000) > 1000) moved = true;
            if (current > reloadFrom + 5000) reloads = 0;
            UpdateClock();
        });
        p.EndReached += (_, _) => On(OnEnded);
        p.EncounteredError += (_, _) => On(() =>
        {
            // From TorBox: on to Watchly's own engine at the same spot, not an error on screen.
            if (request.Remote is not null && !leftTorBox) { LeaveTorBox("TorBox stopped — streaming from peers instead."); return; }
            // libVLC has given up on it: said as "waiting for data", the picture never came back.
            if (duration > 0 && media is not null) Reopen("Playback stalled — trying again", ReopenAfterError);
            else Fail("This file could not be played", true);
        });
        // The picture mode goes in once the video output exists, not while libVLC is creating it.
        p.Vout += (_, e) => On(() =>
        {
            hasVout = e.Count > 0;
            if (hasVout) ApplyScale();
        });
        p.ESAdded += (_, _) => On(() => tracksVersion++);
        p.ESDeleted += (_, _) => On(() => tracksVersion++);
        p.ESSelected += (_, _) => On(() => tracksVersion++);
        return p;
    }

    void OnOverlayMouseMove(object sender, MouseEventArgs e)
    {
        if (disposed) return;
        var p = overlay.PointToScreen(e.GetPosition(overlay));
        if ((p - lastMousePos).LengthSquared > 16)
        {
            lastMousePos = p;
            untouched = 0;
            Bump();
        }
    }

    void OnOverlayMouseLeave(object sender, MouseEventArgs e)
    {
        if (disposed) return;
        if (!SheetOpen && IsPlayingSafe)
        {
            hideTimer.Stop();
            hideTimer.Interval = TimeSpan.FromSeconds(1);
            hideTimer.Start();
        }
    }

    void OnOverlayMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (disposed) return;
        untouched = 0;
        StepVolume(e.Delta > 0 ? 5 : -5);
        e.Handled = true;
    }

    void OnThreadMessage(ref System.Windows.Interop.MSG msg, ref bool handled)
    {
        if (handled || disposed) return;
        const int WM_KEYDOWN = 0x0100;
        const int WM_SYSKEYDOWN = 0x0104;
        const int WM_KEYUP = 0x0101;
        var up = msg.message == WM_KEYUP;
        if (msg.message != WM_KEYDOWN && msg.message != WM_SYSKEYDOWN && !up) return;

        if (Keyboard.FocusedElement is TextBox) return;

        var key = KeyInterop.KeyFromVirtualKey((int)msg.wParam);
        if (key == Key.None) return;

        var window = Window.GetWindow(this) ?? Application.Current?.MainWindow;
        var source = (window is not null ? PresentationSource.FromVisual(window) : null)
                  ?? System.Windows.Interop.HwndSource.FromHwnd(msg.hwnd);
        if (source is null) return;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = up ? Keyboard.KeyUpEvent : Keyboard.KeyDownEvent
        };
        if (up) HandleKeyUp(args); else HandleKey(args);
        if (args.Handled)
        {
            handled = true;
        }
    }

    /// <summary>libVLC events arrive on its own threads; one queued just before closing must not touch a disposed player.</summary>
    void Ui(Action action) => Dispatcher.BeginInvoke(() => { if (!disposed) action(); });

    // ── Source ──────────────────────────────────────────────────────────────

    async Task Start()
    {
        string url;
        try
        {
            if (request.Remote is not null)
            {
                url = request.Remote;
                WatchTorBox();
            }
            else if (request.LocalPath is not null)
            {
                url = new Uri(request.LocalPath).AbsoluteUri;
            }
            else if (request.Link is not null)
            {
                url = request.Link;
            }
            else
            {
                // How far through a resume is, by the length saved the last time this file played: the
                // engine fetches that spot while the player is still reading the header and the index.
                // Where it was reading there, when this very file was left at that spot: by time alone it was off (ByteAts).
                var entry = shell.HistoryList.FirstOrDefault(h => h.Uri == request.HistoryUri);
                var length = entry?.DurationOf(request.FileIndex) ?? 0;
                var resumeRatio = request.ResumeAt <= 0 ? 0
                    : entry?.PositionOf(request.FileIndex) == request.ResumeAt && entry.ByteAtOf(request.FileIndex) is double byteAt ? byteAt
                    : length > 0 ? request.ResumeAt / length : 0;
                session = await StreamSession.Start(request.Torrent!, request.FileIndex, shell.Settings.RemoveFilesAfterStop, request.HistoryUri, life.Token, request.ResumeAt > 0, resumeRatio);
                if (disposed) { await session.DisposeAsync(); return; }
                // A program in the release: never fetched (only the video and its subtitles are), but it marks a fake.
                var runnable = Pick.Runnable(session.Meta.Files);
                if (Pick.RunnableWarning(runnable) is { } warning)
                {
                    Log.Warn("stream", $"release holds runnable file(s), never fetched: {string.Join(", ", runnable)}");
                    // Here, not the shell's toast: that one is behind the film.
                    Warn(warning, 10);
                }
                session.WholeFile = shell.Settings.StreamWholeFile;
                url = session.Url;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e)
        {
            Fail($"Could not start: {e.Message}", true);
            return;
        }
        // The torrent's file names are in now: an episode only they could place.
        _ = LoadIntro();
        // Every video in another app, once there is something to hand it. A watch party stays here.
        if (shell.Settings.ExternalPlayer is { Length: > 0 } app && CanGoOut)
        {
            if (PlayOutside(app, url, request.ResumeAt)) return;
            Warn("That player couldn't open it, so it plays here.");
        }
        Load(url, request.ResumeAt);
    }

    /// <summary>
    /// TorBox's stream failed, or hasn't moved in 20 s, with where it got to: the shell reopens the
    /// file from Watchly's own engine. Once — the reopened player isn't on TorBox.
    /// </summary>
    public event Action<double, string>? TorBoxFailed;
    bool leftTorBox;
    /// <summary>The picture has moved: watched a while and sought back to the start is not a stream that never began.</summary>
    bool moved;

    void LeaveTorBox(string why)
    {
        if (leftTorBox || request.Remote is null || disposed) return;
        leftTorBox = true;
        TorBoxFailed?.Invoke(current / 1000.0, why);
    }

    /// <summary>
    /// No error comes for a video libVLC can't decode: the picture just never moves. 45 seconds of
    /// that (not paused) and the film goes to the swarm instead of hanging on "Opening" — as long as
    /// the phone and TV give it (TORBOX_STALL_MS): a big remux over HTTPS can take a while to start.
    /// </summary>
    void WatchTorBox()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!disposed && !moved && outside is null && SafeState != VLCState.Paused)
                LeaveTorBox("TorBox didn't start — trying peers. If this won't play either, this release's video may not suit this PC: try another.");
        };
        timer.Start();
    }

    /// <summary>How long the film is, in ms.</summary>
    void Runs(long length)
    {
        duration = length;
        if (request.HistoryUri is not null) shell.SaveDuration(request.HistoryUri, request.FileIndex, duration / 1000.0);
        UpdateClock();
    }

    async void Load(string url, double startSeconds)
    {
        if (ts.Length == 0 && TsJumps.Needed(url))
        {
            var length = await TsJumps.LengthOf(url, request.Headers);
            if (disposed) return;
            Log.Player($"the file's own clock says {length / 1000} s");
            ts.Length = length;
            if (length > 0) Runs(length);
        }
        var old = media;
        media = new Media(vlc, new Uri(url),
            ":network-caching=600",
            ":file-caching=300",
            ":live-caching=300",
            ":clock-jitter=0",
            $":start-time={startSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        // ponytail: libVLC sends only these two of a link's headers (an addon's proxyHeaders).
        foreach (var (k, v) in request.Headers ?? new())
        {
            if (k.Equals("user-agent", StringComparison.OrdinalIgnoreCase)) media.AddOption($":http-user-agent={v}");
            else if (k.Equals("referer", StringComparison.OrdinalIgnoreCase)) media.AddOption($":http-referrer={v}");
        }
        // libVLC finds the ones beside a film by itself too, sound descriptions and all.
        if (shell.Settings.HideSounds) media.AddOption(":no-sub-autodetect-file");
        // The ring starts over with a new loading screen, never while one is up.
        if (!Preparing) startShare = 0;
        bufferPct = 0;
        started = true;
        buffering = true;
        (letGo, heldSince, heldAt) = (false, null, null);
        current = (long)(startSeconds * 1000);
        ts.Opened(current);
        if (old is not null)
        {
            // A reload opens a new video window: black loading screen again until it plays,
            // and the new media needs its external subtitles attached afresh.
            firstPlay = true;
            addedSlaves.Clear();
            slaveTrackLabels.Clear();
            slaveTracks.Clear();
        }
        Log.Player($"open {url} at {startSeconds:0.#} s");
        // Every libVLC line through the opening: a native crash there leaves only this (and a dump in CrashDumps).
        VlcLibrary.Verbose(30_000);
        Tune(shell.Settings);
        player.Play(media);
        player.SetRate((float)rate);
        old?.Dispose();
        Render();
    }

    bool firstPlay = true;
    /// <summary>The subtitle to pick again after a reload for a new size: an external file's path, else a track id.</summary>
    (string? Path, int Id)? restoreSub;
    int? restoreAudio;
    bool restorePause;
    /// <summary>The tracks picked in this film, by the viewer or for their languages; null while they are libVLC's own choice.</summary>
    int? pickedSub, pickedAudio;

    /// <summary>What a reload puts back: it opened the film's first audio and no subtitles, whatever had been picked.</summary>
    void KeepTracks()
    {
        if (pickedSub is int sub) restoreSub = (slaveTracks.FirstOrDefault(kv => kv.Value == sub).Key, sub);
        restoreAudio = pickedAudio;
    }

    /// <summary>The picture may begin; and since when it has been held back for more film.</summary>
    bool letGo;
    DateTime? heldSince;
    /// <summary>
    /// Where the player had read to as it was held: it reads on while held, and what it took in since is in hand too.
    /// </summary>
    long? heldAt;
    /// <summary>While held: when, and all that had come by then. See <see cref="SpeedNow"/>.</summary>
    readonly List<(DateTime At, long Bytes)> came = new();
    /// <summary>Calibration knob: how far back the speed is judged over while held.</summary>
    const double SpeedSeconds = 1.5;

    /// <summary>
    /// What came in over the last moments, by the second. MonoTorrent's own figure is an average that starts from
    /// nothing: for seconds it called a fast line slow, so eight seconds of film were waited for where two would do.
    /// </summary>
    double SpeedNow()
    {
        if (came.Count < 3) return 0;
        var (at, bytes) = came[^1];
        var back = came.FindLast(c => (at - c.At).TotalSeconds >= SpeedSeconds) is { Bytes: > 0 } old ? old : came[0];
        return (bytes - back.Bytes) / Math.Max(0.1, (at - back.At).TotalSeconds);
    }

    /// <summary>
    /// Calibration knobs: seconds of film in hand before the picture, when it arrives well faster than it plays, about
    /// as fast, and slower; and the longest it is held for them.
    /// </summary>
    const double HandFast = 2, HandEven = 3, HandSlow = 8;

    /// <summary>Longer where the viewer asked for more in hand, or a slow film would never have it.</summary>
    double HoldSeconds => shell.Settings.BufferMb > 1 ? 30 : 10;

    /// <summary>How much of the film in hand that a smooth start wants is here, 0–1. A link, a file here, a download: 1.</summary>
    double FilmInHand()
    {
        if (session is not { Borrowed: false } s || duration <= 0 || s.Progress is not { Percent: < 100 } now) return 1;
        var size = s.Meta.Files[request.FileIndex].Size;
        var perSecond = size / (duration / 1000.0);
        if (perSecond <= 0) return 1;
        var speed = Math.Max(now.Speed, SpeedNow());
        var want = perSecond * (speed > perSecond * 1.5 ? HandFast : speed > perSecond ? HandEven : HandSlow);
        if (shell.Settings.BufferMb > 1) want = Math.Max(want, shell.Settings.BufferMb * 1024.0 * 1024);
        // No more than what is left of it.
        want = Math.Min(want, size * (1 - current / (double)duration) * 0.8);
        return want <= 0 ? 1 : Math.Min(1, (heldAt is long from ? s.InHandFrom(from) : s.InHand) / want);
    }

    void OnPlaying()
    {
        if (!firstPlay) return;
        firstPlay = false;
        var restore = restoreSub;
        restoreSub = null;
        foreach (var sub in externalSubs) AddSlave(sub.Path, restore?.Path is { } p && p.Equals(sub.Path, StringComparison.OrdinalIgnoreCase));
        if (restore is { Path: null, Id: var id }) _ = PickAgain(id);
        if (restoreAudio is int voice && voice != SafeAudio()) SetAudio(voice);
        restoreAudio = null;
        if (restorePause) player.SetPause(true);
        restorePause = false;
        LoadChapters();
        _ = LoadWarnings();
        _ = ApplyLangs();
    }

    /// <summary>The Settings languages, once per video — not again on a reload for a new subtitle size.</summary>
    bool langsDone;

    /// <summary>The video's audio and subtitles in the Settings languages, where it has them, as on the phone and TV.</summary>
    async Task ApplyLangs()
    {
        if (langsDone) return;
        langsDone = true;
        var s = shell.Settings;
        if (Lang.All.FirstOrDefault(l => l.Code == s.AudioLang) is { } a && TrackFor(player.AudioTrackDescription, a) is { } audio && SafeAudio() != audio)
        {
            SetAudio(audio);
        }
        if (Lang.All.FirstOrDefault(l => l.Code == s.DefaultSubLang) is not { } sl) return;
        // A subtitle file beside the video is listed a moment after it starts.
        for (var i = 0; i < 10 && !disposed; i++)
        {
            if (TurnOn(sl)) return;
            await Task.Delay(300);
        }
        // Not in this film: the second language, unless something was picked meanwhile.
        if (!disposed && pickedSub is null && Lang.All.FirstOrDefault(l => l.Code == s.DefaultSubLang2) is { } second) TurnOn(second);

        bool TurnOn(Lang lang)
        {
            if (TrackFor(player.SpuDescription, lang) is not { } sub) return false;
            if (player.Spu != sub) SetSub(sub);
            return true;
        }
    }

    static readonly System.Text.RegularExpressions.Regex ExtraTrack = new(@"\b(forced|commentary|signs)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The track in <paramref name="lang"/> by its name: a full one before forced, commentary or signs.</summary>
    static int? TrackFor(IEnumerable<LibVLCSharp.Shared.Structures.TrackDescription> tracks, Lang lang)
    {
        var hits = tracks.Where(t => t.Id >= 0 && lang.Match.IsMatch(t.Name ?? "")).ToList();
        return hits.Count == 0 ? null : hits.FirstOrDefault(t => !ExtraTrack.IsMatch(t.Name ?? ""), hits[0]).Id;
    }

    /// <summary>The film's own track, once libVLC lists it again — or none, if subtitles were off.</summary>
    async Task PickAgain(int id)
    {
        for (var i = 0; i < 20 && !disposed; i++)
        {
            if (id < 0 || player.SpuDescription.Any(t => t.Id == id))
            {
                if (player.Spu != id) SetSub(id);
                return;
            }
            await Task.Delay(150);
        }
    }

    void ResizeSubs(int step)
    {
        var next = shell.Settings.Resized(step);
        if (resizing || next.SubSize == shell.Settings.SubSize) return;
        Restyle(next);
        ShowHud($"Subtitle size: {SizeName(next.SubSize)}");
    }

    /// <summary>
    /// Subtitles to look as <paramref name="next"/> says. libVLC settles that when its instance starts, so the video
    /// reopens where it is in a player on that look's instance, with the same subtitle picked.
    /// </summary>
    async void Restyle(AppSettings next)
    {
        if (resizing || next == shell.Settings || media is null) return;
        resizing = true;
        try
        {
            shell.ChangeSettings(next);
            var spu = player.Spu;
            restoreSub = (slaveTracks.FirstOrDefault(kv => kv.Value == spu).Key, spu);
            restoreAudio = SafeAudio() is >= 0 and var voice ? voice : null;
            restorePause = SafeState == VLCState.Paused;
            var old = player;
            // Stopped before the window goes to the new player: libVLC drawing into a window taken from it
            // crashed the app (an access violation in msvcrt). Stop waits for libVLC's threads: off the UI thread.
            await Task.Run(() => { try { old.Stop(); } catch { } });
            if (disposed) return;
            vlc = VlcLibrary.For(next, PictureHeight);
            player = NewPlayer();
            tuned = false;
            // It has no picture mode yet, and no picture to give one to.
            appliedScale = (null, null, 0);
            hasVout = false;
            video.MediaPlayer = player;
            _ = Task.Run(() => { try { old.Dispose(); } catch { } });
            Load(media.Mrl, current / 1000.0);
        }
        finally
        {
            resizing = false;
        }
    }

    /// <summary>A swap for the subtitles' look under way: a second press waits for it, rather than swapping a player mid-stop.</summary>
    bool resizing;

    internal static string SizeName(string key) => char.ToUpperInvariant(key[0]) + key[1..];

    /// <summary>The subtitles that were on when they were turned off: what C turns on again.</summary>
    int offSub = -1;

    /// <summary>A subtitle track (-1: off), with the audio checked after: see <see cref="KeepAudio"/>.</summary>
    void SetSub(int id)
    {
        if (id < 0 && player.Spu is >= 0 and var was) offSub = was;
        pickedSub = id;
        try { player.SetSpu(id); } catch { }
        KeepAudio("a subtitle change");
    }

    void SetAudio(int id)
    {
        pickedAudio = id;
        try { player.SetAudioTrack(id); } catch { }
    }

    int SafeAudio()
    {
        try { return player.AudioTrack; } catch { return -1; }
    }

    /// <summary>
    /// The sound went in a watch party as subtitles came on and the guest sped up to catch up: libVLC can drop its
    /// audio track on a rate change or a track switch. Checked a moment after: dropped, the track it had is put back.
    /// </summary>
    void KeepAudio(string why)
    {
        var had = SafeAudio();
        if (had < 0) return;
        var on = player;
        _ = Task.Delay(600).ContinueWith(_ => Ui(() =>
        {
            if (on != player || SafeAudio() >= 0) return;
            Log.Player($"audio: dropped after {why} (track {had}) — putting it back");
            try { player.SetAudioTrack(had); } catch { }
        }));
    }

    /// <summary>The torrent's subtitle files already copied out and attached, by their path in the torrent.</summary>
    readonly HashSet<string> torrentSubs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A copy of a torrent's subtitle file for libVLC, in the stream cache (so it is never kept as a saved subtitle), or
    /// null while it isn't whole on disk: shorter than the torrent says, or holding zero bytes where text should be
    /// (MonoTorrent's cache not yet written out). UTF-16 files, which hold zero bytes by nature, are known by their mark.
    /// </summary>
    string? SubtitleCopy(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var expected = session?.Meta.Files.FirstOrDefault(f => path.EndsWith(f.Path.Replace('/', Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))?.Size;
            if (bytes.Length == 0 || (expected is > 0 && bytes.Length < expected)) return null;
            var utf16 = bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF));
            // Pictures, not text (VobSub, PGS), are full of zeros by nature: known by how they begin, and whole once
            // their end is. Taken for a file not yet written, they were read again three times a second for the whole film.
            var pictures = IsPictures(bytes);
            if (pictures ? bytes.AsSpan(Math.Max(0, bytes.Length - 2048)).IndexOfAnyExcept((byte)0) < 0 : !utf16 && Array.IndexOf(bytes, (byte)0) >= 0) return null;
            var dir = Path.Combine(Paths.StreamCache, "subs");
            Directory.CreateDirectory(dir);
            // One name for a VobSub's two files: libVLC finds the pictures (.sub) by the index's (.idx) name.
            var copy = Path.Combine(dir, $"{Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(Path.ChangeExtension(path, null))):x8}-{Path.GetFileName(path)}");
            File.WriteAllBytes(copy, bytes);
            return copy;
        }
        catch (Exception ex)
        {
            Log.Warn("player", $"subtitle not ready to attach '{Path.GetFileName(path)}': {ex.Message}");
            return null;
        }
    }

    /// <summary>A VobSub's .sub (an MPEG stream) or a PGS .sup, rather than subtitles as text.</summary>
    static bool IsPictures(ReadOnlySpan<byte> bytes) => bytes.StartsWith(new byte[] { 0, 0, 1, 0xBA }) || bytes.StartsWith("PG"u8);

    void AddSlave(string path, bool select)
    {
        if (!addedSlaves.Add(path))
        {
            // Picked again: switch to the track it already is, rather than load it twice.
            if (select && slaveTracks.TryGetValue(path, out var id) && player.Spu != id) SetSub(id);
            return;
        }
        var label = externalSubs.FirstOrDefault(s => s.Path.Equals(path, StringComparison.OrdinalIgnoreCase))?.Label
                 ?? Path.GetFileName(path);
        try
        {
            var before = player.SpuDescription.Select(t => t.Id).ToHashSet();
            // libVLC selects the file itself when asked to; selecting again is a track switch.
            player.AddSlave(MediaSlaveType.Subtitle, new Uri(shell.Settings.HideSounds ? Quiet(path) : path).AbsoluteUri, select);
            _ = LabelNewTrack(path, label, select, before);
        }
        catch (Exception ex)
        {
            Log.Warn("player", $"AddSlave failed for '{path}': {ex.Message}");
        }
    }

    /// <summary>
    /// Name the one track the file added, once libVLC lists it. Only a track that was not there
    /// before counts: this used to name, and select, every subtitle not yet named — a film's own
    /// tracks too — and each select is a track switch that makes libVLC resync the stream, so
    /// adding one subtitle lagged and smeared the picture.
    /// </summary>
    async Task LabelNewTrack(string path, string label, bool select, HashSet<int> before)
    {
        for (var i = 0; i < 20 && !disposed; i++)
        {
            await Task.Delay(150);
            if (disposed) return;
            var added = player.SpuDescription.Select(t => t.Id).FirstOrDefault(id => id >= 0 && !before.Contains(id) && !slaveTrackLabels.ContainsKey(id), -1);
            if (added < 0) continue;
            slaveTrackLabels[added] = label;
            slaveTracks[path] = added;
            if (select)
            {
                pickedSub = added;
                if (player.Spu != added) SetSub(added);
                ShowHud($"Subtitles: {label}", icon: "captions");
            }
            else if (picking) Render();
            return;
        }
    }

    void OnTick()
    {
        if (disposed) return;
        party.Tick();
        if (session is not null)
        {
            stats = session.Progress;
            if (outside is null) _ = session.KeepBuffer(current / 1000.0, duration / 1000.0);
            else FeedOutside(session);
            seek.Downloaded = OnBar(session);
            // Well before the end — 70% through, or ten minutes left — the next episode is made ready (mobile Player.kt).
            if (request.Next is not null && duration > 0 && (current >= duration * 0.7 || duration - current <= 600_000)) _ = session.WarmNext();
        }
        if (showInfo) UpdateInfo();
        if (heldSince is null) came.Clear();
        else if (session is { } from) came.Add((DateTime.UtcNow, from.Manager.Monitor.DataBytesReceived));
        if (heldSince is { } since && ((DateTime.UtcNow - since).TotalSeconds > HoldSeconds || FilmInHand() >= 1))
        {
            Log.Player($"film in hand after {(DateTime.UtcNow - since).TotalMilliseconds:0} ms: {(session is { } s ? Format.Bytes(s.InHandFrom(heldAt ?? 0)) : "")}");
            (letGo, heldSince, heldAt) = (true, null, null);
            player.SetPause(false);
        }

        // The stall libVLC never reports: the socket blocks on a piece that has
        // not landed, the picture freezes, and no event fires. A clock that stops
        // is the only signal there is.
        if (IsPlayingSafe)
        {
            if (current != lastMovedTime) { lastMovedTime = current; lastMovedAt = DateTime.UtcNow; }
            var nowStalled = (DateTime.UtcNow - lastMovedAt).TotalMilliseconds > 1200;
            if (nowStalled != stalled) { stalled = nowStalled; Render(); }
        }
        else if (stalled)
        {
            stalled = false;
            Render();
        }

        // A guest's skip would only be asked about: the leader's own brings everyone along.
        // Never a recap: after months away it is what the viewer needs, so that is always the button.
        if (!autoSkipped && !party.Guest && shell.Settings.AutoSkipIntro && duration > 0 && OnNow is { Span: Core.Span.Intro } skipping && IsPlayingSafe)
        {
            autoSkipped = true;
            SeekTo((long)(skipping.End * 1000));
            ShowHud("Skipped intro");
        }

        // The torrent's own subtitle files, once the film is playing and only as a checked copy: handed to libVLC while it
        // was still opening the film, straight from MonoTorrent's file — its last pieces still in the disk cache, zeros on
        // disk — libVLC's subtitle reader ran off the end and the app crashed (an access violation in msvcrt.dll).
        if (session is not null && IsPlayingSafe)
        {
            var ready = session.ReadySubtitles().ToList();
            // A VobSub's pictures before its index, which opens them.
            foreach (var path in ready.OrderBy(p => p.EndsWith(".idx", StringComparison.OrdinalIgnoreCase)))
            {
                if (!torrentSubs.Add(path)) continue;
                if (SubtitleCopy(path) is not { } copy)
                {
                    // Not whole on disk yet: looked at again next tick.
                    torrentSubs.Remove(path);
                    continue;
                }
                // The index is what libVLC opens, not the pictures beside it.
                if (path.EndsWith(".sub", StringComparison.OrdinalIgnoreCase) && ready.Contains(Path.ChangeExtension(path, ".idx"), StringComparer.OrdinalIgnoreCase)) continue;
                if (!externalSubs.Any(s => s.Path.Equals(copy, StringComparison.OrdinalIgnoreCase)))
                    externalSubs.Add(new SavedSub(copy, Path.GetFileName(path)));
                AddSlave(copy, false);
            }
        }

        if ((DateTime.UtcNow - lastLog).TotalSeconds >= 3)
        {
            lastLog = DateTime.UtcNow;
            if (stats is not null)
            {
                Log.Player($"{Format.Speed(stats.Speed)} · seeds={stats.Seeds} · peers={stats.Peers} · {stats.State} · {Format.Clock(current / 1000.0)}/{Format.Clock(duration / 1000.0)} · buf={bufferPct:0}%"
                    + ((bufferPct < 100 || stalled) && session is not null ? $" · {session.Waiting()}" : ""));
            }
        }

        if ((DateTime.UtcNow - lastSave).TotalSeconds >= 5 && current > 0)
        {
            lastSave = DateTime.UtcNow;
            SavePosition();
        }

        Refresh();
    }

    string lastSignature = "";

    /// <summary>
    /// Everything that changes the shape of the controls. Rebuilding them on
    /// every tick would swallow clicks — a press and its release landing on two
    /// different buttons — so a tick only rebuilds when this moves, and
    /// otherwise just updates the numbers in place.
    /// </summary>
    string Signature() => string.Join('|',
        started, Preparing, showUi, locked, buffering || stalled, started && IsPlayingSafe, PauseCard,
        picking, more, searchingSubs, hud, UpNextVisible, SkipIntroVisible, OnNow?.Span,
        failure, failureFatal, scaleIdx, rate, fullscreen, pip, showInfo,
        userMuted, tracksVersion, askStill, outside,
        stats != null, subLoading, subResults.Count, partyOpen, party.Signature);

    /// <summary>
    /// Bumped by libVLC's own track events (added, removed, selected), so a track change still
    /// redraws the controls. Asking libVLC for the current tracks on every tick instead crashed
    /// natively while a remux was still setting up its many tracks, like the volume read did.
    /// </summary>
    int tracksVersion;

    /// <summary>
    /// Until libVLC has actually started playing, the video window under the controls is
    /// unpainted (white), so the black loading screen stays up. Keying this on the clock
    /// ("current &lt;= 0") broke on resume: the clock starts at the resume point, the
    /// see-through controls went up at once, and the white showed through as grey.
    /// </summary>
    bool Preparing => !started || firstPlay;

    void Refresh()
    {
        // Not while a bar is dragged: a redraw takes it out for a moment, and the mouse lets go of it.
        if (Signature() != lastSignature && Mouse.Captured is not (SeekBar or VolumeRail or EqBars)) Render();
        else UpdateLive();
    }

    void SavePosition()
    {
        if (request.HistoryUri is null || current <= 0) return;
        shell.SavePosition(request.HistoryUri, request.FileIndex, current / 1000.0, duration > 0 ? session?.ReadingAtPlayhead(current / (double)duration) : null);
    }

    /// <summary>Paused with the controls away: what you are watching and how much is left.</summary>
    bool PauseCard => started && !Preparing && !showUi && !SheetOpen && !locked && !pip && !buffering && !stalled && SafeState == VLCState.Paused;

    bool SkipIntroVisible => started && duration > 0 && !Preparing && !locked && !SheetOpen && !UpNextVisible && OnNow is not null;

    bool UpNextVisible => request.Next is not null && !party.Guest && !dismissedNext && Sleep[sleepIdx] >= 0 && duration > 0 && duration - current <= UpNextSeconds * 1000;

    // ── Sleep timer and subtitle timing — the phone's and the TV's ──────────

    /// <summary>Sleep timer steps, in minutes; -1 is "at the end of this episode".</summary>
    static readonly int[] Sleep = { 0, 15, 30, 60, -1 };
    // Static: the timer outlives the episode, as on the phone — the next one's player picks it up (ArmSleep).
    // A player left any way but on to the next episode clears it (CloseCore).
    static int sleepIdx;
    static DateTime sleepEnds;
    /// <summary>Leaving for the next episode: the sleep timer carries on into its player.</summary>
    bool carrySleep;

    /// <summary>A timed sleep set in the episode before: run on to its end time here.</summary>
    void ArmSleep()
    {
        if (Sleep[sleepIdx] <= 0) return;
        sleepTimer.Interval = sleepEnds > DateTime.Now ? sleepEnds - DateTime.Now : TimeSpan.FromSeconds(1);
        sleepTimer.Tick -= SleepRanOut;
        sleepTimer.Tick += SleepRanOut;
        sleepTimer.Start();
    }
    readonly System.Windows.Threading.DispatcherTimer sleepTimer = new();
    /// <summary>Subtitles shown this much later (negative: earlier), in ms.</summary>
    long subDelay;
    long? syncedLine;
    string? syncNote;

    string SleepLabel => Sleep[sleepIdx] switch
    {
        0 => "Off",
        < 0 => "End of episode",
        _ => $"{Math.Max(1, (int)Math.Ceiling((sleepEnds - DateTime.Now).TotalMinutes))} min left",
    };

    void CycleSleep()
    {
        sleepIdx = (sleepIdx + 1) % Sleep.Length;
        sleepTimer.Stop();
        if (Sleep[sleepIdx] > 0)
        {
            sleepEnds = DateTime.Now.AddMinutes(Sleep[sleepIdx]);
            sleepTimer.Interval = sleepEnds - DateTime.Now;
            sleepTimer.Tick -= SleepRanOut;
            sleepTimer.Tick += SleepRanOut;
            sleepTimer.Start();
        }
        ShowHud(Sleep[sleepIdx] switch { 0 => "Sleep timer off", < 0 => "Stop after this episode", _ => $"Pause in {Sleep[sleepIdx]} min" });
        Render();
    }

    /// <summary>Pause where we are and keep the place.</summary>
    void SleepRanOut(object? sender, EventArgs e)
    {
        sleepTimer.Stop();
        // Run out while the next episode was opening: paused once it is up, not left playing.
        if (Preparing)
        {
            sleepTimer.Interval = TimeSpan.FromSeconds(1);
            sleepTimer.Start();
            return;
        }
        sleepIdx = 0;
        if (SafeState == VLCState.Playing) player.SetPause(true);
        SavePosition();
        ShowHud("Sleep timer — paused", 2500);
        Render();
    }

    void SetDelay(long ms)
    {
        subDelay = ms;
        player.SetSpuDelay(ms * 1000);
        Log.Info("player", $"subtitle delay set to {ms}ms");
        Render();
    }

    /// <summary>As a line begins: the subtitle file's nearest line is moved to this moment.</summary>
    async void SyncToLine()
    {
        var pressMs = current;
        var files = externalSubs.Select(s => s.Path).ToList();
        var anchored = syncedLine;
        var delay = subDelay;
        // The lines on screen: one that was only a sound is not among them.
        var hide = shell.Settings.HideSounds;
        string Read(string f) => File.ReadAllText(f) is var text && hide ? SoundWords.WithoutInFile(text) : text;
        var best = await Task.Run(() => files
            .Select(f => { try { return SubtitleSync.Find(SubtitleSync.Starts(Read(f)), pressMs, delay, anchored); } catch { return null; } })
            .Where(m => m is not null)
            .MinBy(m => m!.DistanceMs));
        if (disposed) return;
        if (best is null) syncNote = "No line near that moment. Click just as someone starts speaking.";
        else if (Math.Abs(best.DelayMs - subDelay) < 150) syncNote = "Already in sync.";
        else
        {
            syncedLine = best.LineMs;
            SetDelay(best.DelayMs);
            syncNote = $"Synced. Subtitles now show {Math.Abs(best.DelayMs) / 1000.0:0.0} s {(best.DelayMs >= 0 ? "later" : "earlier")}.";
        }
        Render();
    }

    void OnEnded()
    {
        // "End of stream" over a torrent can mean the connection dropped twenty
        // minutes into a three-hour film. Only the real end counts as the end.
        var nearEnd = duration > 0 && current >= duration - 10_000;
        // A guest goes on when the leader does.
        if (nearEnd && party.Guest) return;
        // The sleep timer said this episode was the last.
        if (nearEnd && Sleep[sleepIdx] < 0)
        {
            sleepIdx = 0;
            RequestExit();
            return;
        }
        if (nearEnd && request.Next is not null && !dismissedNext)
        {
            // Not all night: a few with nobody touching anything, and it asks first.
            if (shell.Settings.StillWatching && untouched >= PlayerExtras.StillAfter - 1 && Party.Room is null)
            {
                CloseSheets();
                askStill = true;
                SavePosition();
                Render();
                return;
            }
            untouched++;
            PlayNext();
            return;
        }
        if (duration > 0 && !nearEnd && media is not null)
        {
            Reopen("Stream dropped — picking it back up", TimeSpan.Zero);
            return;
        }
        RequestExit();
    }

    /// <summary>Calibration knob: what refused the film once is given this long before it is asked again.</summary>
    static readonly TimeSpan ReopenAfterError = TimeSpan.FromSeconds(3);

    /// <summary>The film again from where it stopped, with the tracks picked; said to have failed after three in one place.</summary>
    async void Reopen(string why, TimeSpan after)
    {
        if (reloads > 2)
        {
            Fail("The stream keeps dropping", true);
            return;
        }
        reloads++;
        reloadFrom = current;
        KeepTracks();
        Warn(why);
        var (on, at) = (player, current / 1000.0);
        await Task.Delay(after);
        if (disposed || on != player || media is null) return;
        Load(media.Mrl, at);
    }

    async void LoadSeries()
    {
        if (request.GoEpisode is null || request.Kind != "tv" || request.Imdb is not { } imdb) return;
        var show = await Meta.LoadTitle(imdb, "tv");
        if (show is not { Episodes.Count: > 0 }) return;
        series = show;
        // Later, not here: from the cache this runs before the player has finished being built.
        _ = Dispatcher.BeginInvoke(Render, System.Windows.Threading.DispatcherPriority.Background);
    }

    async void LoadStills(string imdb, int season)
    {
        var key = $"{imdb}:{season}";
        if (!stills.TryAdd(key, new())) return;
        var found = await Tmdb.Stills(imdb, season);
        if (found.Count == 0) return;
        stills[key] = found;
        Render();
    }

    /// <summary>Change stream opened: the releases asked for the first time, the sheet up meanwhile.</summary>
    void OpenSources()
    {
        var open = !sourcesOpen;
        CloseSheets();
        sourcesOpen = open;
        Render();
        if (!open || sourceHits is not null || request.Streams is not { } find) return;
        _ = Task.Run(async () =>
        {
            List<Core.Hit> hits;
            try { hits = await find(life.Token); }
            catch { hits = new(); }
            await Dispatcher.InvokeAsync(() =>
            {
                sourceHits = hits;
                if (!disposed && sourcesOpen) Render();
            });
        });
    }

    /// <summary>A release picked from Change stream: this one closes, its spot saved, and that one opens there.</summary>
    void SwitchStream(Core.Hit hit)
    {
        CloseSheets();
        Render();
        if (request.ChangeStream is not { } change || party.Guest) return;
        Leave(() => change(hit));
    }

    void PlayEpisode(Episode ep)
    {
        CloseSheets();
        Render();
        if (request.GoEpisode is not { } go || series is not { } show) return;
        if (Meta.IndexOfEpisode(show.Episodes, request.Title, request.Title) is >= 0 and var at && show.Episodes[at].Id == ep.Id) return;
        Leave(() => go(show, ep));
    }

    void PlayNext()
    {
        if (request.Next is not { } next || party.Guest) return;
        // Next late in an episode is done with it: an anime's ending and preview are skipped before the watched mark.
        if (duration > 0 && current >= duration * NextFinishes) current = duration;
        Leave(next.Go);
    }

    void PlayPrevious()
    {
        if (request.Previous is { } previous && !party.Guest) Leave(previous);
    }

    /// <summary>Next pressed this far in counts the episode watched, as on the phone.</summary>
    const double NextFinishes = 0.7;

    /// <summary>On to another episode.</summary>
    void Leave(Func<Task> go)
    {
        SavePosition();
        dismissedNext = true;
        carrySleep = true;
        if (session is { } s) s.GoesOn = true;
        var wasFullscreen = fullscreen;
        // Hand the screen back first: if the next episode has to be searched for
        // and nothing turns up, the page underneath is where that is said.
        // As soon as the picture is off, not when the swarm has been said goodbye to: that was seconds more of black.
        _ = Task.WhenAny(Close(), pictureOff.Task).ContinueWith(_ => Dispatcher.BeginInvoke(async () =>
        {
            Exited?.Invoke();
            // Only for the player this opens; a search that finds nothing leaves no flag behind.
            nextFullscreen = wasFullscreen;
            try { await go(); } finally { nextFullscreen = false; }
        }));
    }

    // ── Controls ────────────────────────────────────────────────────────────

    void Bump()
    {
        if (boosting) return; // nothing over the film while space holds it at 2×, a nudged mouse or not
        overlay.Cursor = null;
        if (!showUi) { showUi = true; Render(); }
        hideTimer.Stop();
        hideTimer.Interval = TimeSpan.FromSeconds(SheetOpen ? 12 : HideAfter);
        hideTimer.Start();
    }

    void ToggleUi()
    {
        if (locked) { Bump(); return; }
        if (SheetOpen) { CloseSheets(); Render(); return; }
        if (boosting) return;
        showUi = !showUi;
        if (showUi) Bump();
        Render();
    }

    void OnPictureDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource != overlay && e.OriginalSource is not Border { Tag: "dim" }) return;
        if (SheetOpen) { CloseSheets(); Render(); return; }
        if (pip)
        {
            // The mini window has no title bar: the picture is the handle. Double-click goes back.
            if (e.ClickCount == 2) TogglePip();
            else try { Window.GetWindow(this)?.DragMove(); } catch { }
            return;
        }
        if (e.ClickCount == 2)
        {
            clickTimer.Stop();
            if (!locked) ToggleFullscreen();
            return;
        }
        clickTimer.Start();
    }

    public void HandleKey(KeyEventArgs e)
    {
        if (e.Handled || disposed) return;
        untouched = 0;
        // Its page over the film takes the keys there is something for.
        if (askStill || outside is not null)
        {
            if (e.Key is Key.Escape or Key.Back or Key.BrowserBack) RequestExit();
            else if (askStill && e.Key is Key.Enter or Key.Space) PlayNext();
            else if (e.Key is Key.F or Key.F11) ToggleFullscreen();
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is TextBox)
        {
            if (e.Key == Key.Escape) { CloseSheets(); Render(); e.Handled = true; }
            return;
        }
        if (locked && e.Key != Key.Escape) { Bump(); e.Handled = true; return; }
        switch (e.Key)
        {
            // Space pauses on its release: held, it plays at 2× instead (HandleKeyUp).
            case Key.Space:
                SpaceDown();
                e.Handled = true;
                return;
            case Key.K or Key.MediaPlayPause:
                TogglePlay();
                break;
            case Key.Left or Key.J:
                Skip(-SkipSeconds);
                break;
            case Key.Right or Key.L:
                Skip(SkipSeconds);
                break;
            case Key.MediaPreviousTrack:
                PlayPrevious();
                break;
            case Key.MediaNextTrack:
                PlayNext();
                break;
            // Volume shows its own little readout; it must not pull up the whole control bar.
            case Key.Up:
                StepVolume(5);
                e.Handled = true;
                return;
            case Key.Down:
                StepVolume(-5);
                e.Handled = true;
                return;
            case Key.M:
                ToggleMute();
                e.Handled = true;
                return;
            case Key.A:
                CycleAudio();
                break;
            case Key.S:
                CycleSubtitles();
                break;
            case Key.C:
                ToggleSubtitles();
                break;
            case Key.OemOpenBrackets:
                AdjustSpeed(-1);
                break;
            case Key.OemCloseBrackets:
                AdjustSpeed(1);
                break;
            case Key.D0 or Key.NumPad0:
                SeekRatio(0);
                break;
            case Key.D1 or Key.NumPad1:
                SeekRatio(0.1);
                break;
            case Key.D2 or Key.NumPad2:
                SeekRatio(0.2);
                break;
            case Key.D3 or Key.NumPad3:
                SeekRatio(0.3);
                break;
            case Key.D4 or Key.NumPad4:
                SeekRatio(0.4);
                break;
            case Key.D5 or Key.NumPad5:
                SeekRatio(0.5);
                break;
            case Key.D6 or Key.NumPad6:
                SeekRatio(0.6);
                break;
            case Key.D7 or Key.NumPad7:
                SeekRatio(0.7);
                break;
            case Key.D8 or Key.NumPad8:
                SeekRatio(0.8);
                break;
            case Key.D9 or Key.NumPad9:
                SeekRatio(0.9);
                break;
            case Key.Home:
                SeekTo(0);
                ShowHud("Start (0:00)");
                break;
            case Key.End:
                if (duration > 0)
                {
                    SeekTo(Math.Max(0, duration - 10_000));
                    ShowHud($"End ({Format.Clock((duration - 10_000) / 1000.0)})");
                }
                break;
            case Key.H or Key.OemQuestion:
                ShowShortcutsHelp();
                break;
            case Key.F or Key.F11:
                ToggleFullscreen();
                break;
            case Key.P:
                TogglePip();
                break;
            case Key.I:
                ToggleInfo();
                break;
            case Key.N when request.Next is not null:
                PlayNext();
                break;
            case Key.Escape:
                if (locked) { Lock(false); break; }
                if (SheetOpen) { CloseSheets(); Render(); break; }
                if (fullscreen) { ToggleFullscreen(); break; }
                if (pip) { TogglePip(); break; }
                RequestExit();
                break;
            case Key.BrowserBack or Key.Back:
                RequestExit();
                break;
            default:
                return;
        }
        e.Handled = true;
        // Seeking shows its own little readout (like volume); only other keys bring up the controls.
        if (e.Key is not (Key.Left or Key.Right or Key.J or Key.L or Key.Home or Key.End
            or >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9)) Bump();
    }

    bool spaceDown, spaceHeld, boosting;

    /// <summary>
    /// Space went down. The press itself waits for its release (a tap pauses or plays); the keyboard's repeats
    /// mean it is held, and a playing film runs at 2× until it is let go, with no controls over it.
    /// </summary>
    void SpaceDown()
    {
        if (!spaceDown) { spaceDown = true; spaceHeld = false; return; }
        if (spaceHeld) return;
        spaceHeld = true;
        if (!IsPlayingSafe) spaceHeld = false; // paused: held or tapped, its release plays
        else if (!party.CanPickSpeed) ShowHud("The leader sets the speed in a watch party", 2200);
        else
        {
            boosting = true;
            showUi = false;
            player.SetRate(2f);
            ShowHud("2×", 600_000, "fast-forward");
        }
    }

    public void HandleKeyUp(KeyEventArgs e)
    {
        if (e.Key != Key.Space || !spaceDown || disposed) return;
        e.Handled = true;
        if (!boosting && !spaceHeld && !locked) { TogglePlay(); Bump(); }
        LetGoOfSpace();
    }

    /// <summary>Back to the film's own speed. Also when another app takes the keyboard: that one is told of the release, not this.</summary>
    void LetGoOfSpace()
    {
        spaceDown = false;
        if (!boosting) return;
        boosting = false;
        player.SetRate((float)rate);
        ShowHud($"Speed {rate}x", 900);
        Render();
    }

    void CycleAudio()
    {
        var tracks = player.AudioTrackDescription.Where(t => t.Id >= 0).ToList();
        if (tracks.Count <= 1)
        {
            ShowHud(tracks.Count == 1 ? $"Audio: {tracks[0].Name}" : "No audio tracks detected");
            return;
        }
        var currentId = player.AudioTrack;
        var idx = tracks.FindIndex(t => t.Id == currentId);
        var next = tracks[(idx + 1) % tracks.Count];
        SetAudio(next.Id);
        var label = string.IsNullOrWhiteSpace(next.Name) ? $"Track {next.Id}" : next.Name;
        ShowHud($"Audio: {label}");
        Render();
    }

    void CycleSubtitles()
    {
        var tracks = player.SpuDescription.Where(t => t.Id >= 0).ToList();
        if (tracks.Count == 0)
        {
            ShowHud("No subtitles available");
            return;
        }
        var currentId = player.Spu;
        if (currentId < 0)
        {
            var first = tracks[0];
            SetSub(first.Id);
            ShowHud($"Subtitles: {FriendlySub(first.Name, first.Id)}", icon: "captions");
        }
        else
        {
            var idx = tracks.FindIndex(t => t.Id == currentId);
            if (idx >= 0 && idx < tracks.Count - 1)
            {
                var next = tracks[idx + 1];
                SetSub(next.Id);
                ShowHud($"Subtitles: {FriendlySub(next.Name, next.Id)}", icon: "captions");
            }
            else
            {
                SetSub(-1);
                ShowHud("Subtitles: Off", icon: "captions");
            }
        }
        Render();
    }

    void ToggleSubtitles()
    {
        var tracks = player.SpuDescription.Where(t => t.Id >= 0).ToList();
        if (tracks.Count == 0)
        {
            ShowHud("No subtitles available");
            return;
        }
        if (player.Spu >= 0)
        {
            SetSub(-1);
            ShowHud("Subtitles: Off", icon: "captions");
        }
        else
        {
            var back = tracks[Math.Max(0, tracks.FindIndex(t => t.Id == offSub))];
            SetSub(back.Id);
            ShowHud($"Subtitles: {FriendlySub(back.Name, back.Id)}", icon: "captions");
        }
        Render();
    }

    void AdjustSpeed(int direction)
    {
        if (!party.CanPickSpeed) { ShowHud("The leader sets the speed in a watch party", 2200); return; }
        var currentIdx = Array.IndexOf(Rates, rate);
        if (currentIdx < 0) currentIdx = Array.IndexOf(Rates, 1.0);
        SetSpeed(Rates[Math.Clamp(currentIdx + direction, 0, Rates.Length - 1)]);
    }

    void SetSpeed(double to)
    {
        rate = to;
        player.SetRate((float)rate);
        shell.ChangeSettings(shell.Settings with { PlaybackRate = rate });
        ShowHud($"Speed {rate}x");
        Render();
    }

    void SeekRatio(double ratio)
    {
        if (duration <= 0) return;
        var target = (long)(ratio * duration);
        SeekTo(target);
        ShowHud($"{Format.Clock(target / 1000.0)} ({(int)(ratio * 100)}%)");
    }

    void ShowShortcutsHelp()
    {
        ShowHud("F: Fullscreen · P: Mini player · I: Stats · Space: Play/Pause · ←/→: 10s · ↑/↓: Vol · A: Audio · S: Subs · [: Slower · ]: Faster", 3000);
    }

    bool userMuted;

    void TogglePlay()
    {
        if (!started || disposed) return;
        // In a party, Play and Pause may be the party's: asked, or "go on without them".
        if (party.OnTogglePause()) { Render(); return; }
        // No muting around pause: libVLC's mute is Windows' mute for this app's audio session,
        // which Windows remembers — pause, close, and every later launch started silent.
        if (IsPlayingSafe) player.SetPause(true);
        else if (SafeState == VLCState.Ended || SafeState == VLCState.Stopped) player.Play();
        else player.SetPause(false);
        Render();
    }

    /// <summary>Where the stream read when a seek was asked for: until it moves, the downloaded spans can't be placed against the new playhead.</summary>
    double? readAtSeek;

    /// <summary>What is downloaded, on the running-time bar, lined up at the playhead: see <see cref="StreamSession.OnTimeline"/>.</summary>
    List<(double From, double To)> OnBar(StreamSession s)
    {
        var spans = s.Downloaded();
        if (duration <= 0 || s.ReadingAt() is not { } reading) return spans;
        // Just after a seek libVLC hasn't asked for the new spot yet: nothing drawn until the stream follows.
        if (reading == readAtSeek && (DateTime.UtcNow - seekAt).TotalSeconds < 5) return new();
        return StreamSession.OnTimeline(spans, reading, (double)current / duration);
    }

    /// <summary><paramref name="fromParty"/>: a jump the watch party decided on — any other a guest is asked about first.</summary>
    void SeekTo(long ms, bool fromParty = false)
    {
        if (duration <= 0) return;
        if (!fromParty && party.OnSeek(ms / 1000.0)) return;
        var to = Math.Clamp(ms, 0, duration - 1000);
        seekAt = DateTime.UtcNow;
        readAtSeek = session?.ReadingAt();
        current = to;
        // The clock is held still for 1.2 s after a seek (see TimeChanged); don't read that as a stall.
        lastMovedAt = seekAt.AddMilliseconds(1200);
        if (ts.Length > 0) ts.Seek(to);
        else player.Time = to;
        UpdateClock();
        party.Tell();
    }

    int skipSum;
    DateTime skipAt;

    /// <summary>Skips in a row in one direction add up to one running total, as on the phone: +10, +20, +30 seconds.</summary>
    void Skip(int seconds)
    {
        var now = DateTime.UtcNow;
        skipSum = (now - skipAt).TotalMilliseconds < 1000 && skipSum != 0 && (skipSum < 0) == (seconds < 0) ? skipSum + seconds : seconds;
        skipAt = now;
        Log.Player($"skip {seconds:+0;-0} s from {Format.Clock(current / 1000.0)}");
        SeekTo(current + seconds * 1000L);
        ShowFlash(skipSum);
    }

    void StepVolume(int by) => SetVolume(shell.Settings.Volume + by);

    void ToggleMute()
    {
        userMuted = !userMuted;
        player.Mute = userMuted;
        // Not player.Mute: libVLC applies it to the audio output a moment later, so
        // reading it back straight away still gives the old state ("Muted" on unmute).
        ShowHud(userMuted ? "Muted" : $"Volume {shell.Settings.Volume}%", icon: userMuted ? "volume-x" : "volume");
    }

    void SetVolume(int level, bool quiet = false)
    {
        var next = Math.Clamp(level, 0, 150);
        player.Volume = next;
        player.Mute = false;
        userMuted = false;
        if (!quiet) ShowHud($"Volume {next}%", icon: "volume");
        shell.ChangeSettings(shell.Settings with { Volume = next });
    }

    void ShowHud(string text, int durationMs = 1200, string? icon = null)
    {
        (hud, hudIcon) = (text, icon);
        hudTimer.Stop();
        hudTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
        hudTimer.Start();
        Render();
    }

    void Warn(string message, int seconds = 3)
    {
        failure = message;
        failureFatal = false;
        Render();
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        t.Tick += (_, _) => { t.Stop(); if (!failureFatal && ReferenceEquals(failure, message)) { failure = null; Render(); } };
        t.Start();
    }

    void Fail(string message, bool fatal)
    {
        failure = message;
        failureFatal = fatal;
        buffering = false;
        Render();
    }

    void Lock(bool on)
    {
        locked = on;
        if (on) showUi = false;
        ShowHud(on ? "Locked" : "Unlocked");
        if (!on) Bump();
    }

    void SetScale(int to)
    {
        scaleIdx = to;
        ApplyScale();
        shell.ChangeSettings(shell.Settings with { PlayerScale = Scales[scaleIdx].Label });
        ShowHud(Scales[scaleIdx].Label);
    }

    // ── Stats panel ─────────────────────────────────────────────────────────

    bool showInfo;
    readonly SpeedGraph graph = new();
    readonly Dictionary<string, TextBlock> infoValues = new();
    DateTime infoAt;
    int infoTracksVersion = -1;
    string videoInfo = "—", audioInfo = "—";

    void ToggleInfo()
    {
        showInfo = !showInfo;
        infoAt = default;
        if (showInfo) UpdateInfo();
        Render();
    }

    static readonly (string Section, string[] Rows)[] InfoLayout =
    {
        ("TORRENT", new[] { "Seeders", "Leechers", "Connections", "Download", "Upload", "File", "Ahead", "Pieces", "Fetching" }),
        ("VIDEO", new[] { "Codec", "Resolution", "Frame rate", "Displayed", "Lost frames" }),
        ("AUDIO", new[] { "Track", "Played buffers", "Lost buffers" }),
        ("STREAM", new[] { "Input bitrate", "Content bitrate", "Average bitrate", "Read", "Corrupted", "Discontinuities" }),
    };

    readonly Lazy<FrameworkElement> infoPanel;

    /// <summary>
    /// Two columns (graph, torrent and audio | video and stream), in a Viewbox that only ever
    /// shrinks: it sits between the top bar and the bottom controls, and in a small window it
    /// scales down to fit there rather than running over the seek bar.
    /// </summary>
    FrameworkElement BuildInfoPanel()
    {
        Grid Column(bool withGraph, params int[] sections)
        {
            var grid = new Grid { Width = 272 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            void Row(UIElement left, UIElement? right = null)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var r = grid.RowDefinitions.Count - 1;
                Grid.SetRow(left, r);
                if (right is null) Grid.SetColumnSpan(left, 2);
                grid.Children.Add(left);
                if (right is null) return;
                Grid.SetRow(right, r);
                Grid.SetColumn(right, 1);
                grid.Children.Add(right);
            }
            if (withGraph)
            {
                var graphHeading = WText("DOWNLOAD VS VIDEO BITRATE · LAST 2 MIN", 11, Faint, FontWeights.Bold);
                graphHeading.Margin = new Thickness(0, 0, 0, 4);
                Row(graphHeading);
                graph.Margin = new Thickness(0, 0, 0, 2);
                Row(graph);
            }
            foreach (var index in sections)
            {
                var (section, rows) = InfoLayout[index];
                var heading = WText(section, 11, Faint, FontWeights.Bold);
                heading.Margin = new Thickness(0, grid.RowDefinitions.Count == 0 ? 0 : 10, 0, 4);
                Row(heading);
                foreach (var name in rows)
                {
                    var label = WText(name, 12, Faint);
                    label.Margin = new Thickness(0, 1, 16, 1);
                    var value = WText("—", 12, null, FontWeights.Medium);
                    value.Margin = new Thickness(0, 1, 0, 1);
                    value.TextAlignment = TextAlignment.Right;
                    infoValues[name] = value;
                    Row(label, value);
                }
            }
            return grid;
        }

        var right = Column(false, 1, 3);
        right.Margin = new Thickness(24, 0, 0, 0);
        return new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            // At the left, as on the phone and the TV; its margins are Draw's.
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Child = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = Black(0xc7),
                Padding = new Thickness(14, 10, 14, 10),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { Column(true, 0, 2), right },
                },
            },
        };
    }

    void SetInfo(string name, string value)
    {
        if (infoValues.TryGetValue(name, out var t)) t.Text = value;
    }

    static string Kbps(double kbps) => kbps >= 1000 ? $"{kbps / 1000:0.0} Mb/s" : $"{kbps:0} kb/s";

    /// <summary>
    /// Once a second while the panel is up. Swarm numbers are MonoTorrent's own; the picture and
    /// sound figures are libVLC's input statistics. Tracks are read only when libVLC reports a
    /// track change, never on the tick (see <see cref="tracksVersion"/>).
    /// </summary>
    void UpdateInfo()
    {
        if (disposed) return;
        _ = infoPanel.Value; // builds the rows SetInfo fills
        if (DateTime.UtcNow - infoAt < TimeSpan.FromSeconds(1)) return;
        infoAt = DateTime.UtcNow;

        if (session is { } s)
        {
            var m = s.Manager;
            var p = s.Progress;
            var file = m.Files[s.FileIndex];
            var (have, total) = s.Pieces();
            SetInfo("Seeders", p.Seeds.ToString());
            SetInfo("Leechers", p.Peers.ToString());
            SetInfo("Connections", m.OpenConnections.ToString());
            SetInfo("Download", Format.Speed(p.Speed));
            SetInfo("Upload", Format.Speed(p.UploadSpeed));
            SetInfo("File", $"{p.Percent:0.0}% of {Format.Bytes(file.Length)}");
            // On disk straight on from the playhead, in running time: what would play with nothing more from peers.
            var pos = duration > 0 ? (double)current / duration : 0;
            var run = OnBar(s).FirstOrDefault(d => d.From <= pos && pos < d.To);
            SetInfo("Ahead", duration > 0 ? $"{Span((run.To - pos) * duration / 1000.0)} downloaded" : "—");
            SetInfo("Pieces", $"{have} / {total} · {Format.Bytes(m.Torrent?.PieceLength ?? 0)}");
            SetInfo("Fetching", s.Borrowed && !s.Held ? "Whole file (download)" : s.WholeFile ? "Whole file" : "Next 5 minutes");
        }
        else
        {
            foreach (var name in InfoLayout[0].Rows) SetInfo(name, "—");
            SetInfo("File", "Local file");
        }

        var downMbps = session is { } s3 ? s3.Progress.Speed * 8 / 1e6 : 0;
        var m2 = media;
        if (m2 is null || !started)
        {
            graph.Push(downMbps, 0);
            return;
        }
        if (infoTracksVersion != tracksVersion)
        {
            infoTracksVersion = tracksVersion;
            ReadTracks(m2);
        }
        SetInfo("Codec", videoInfo.Split('|')[0]);
        SetInfo("Resolution", videoInfo.Split('|').ElementAtOrDefault(1) ?? "—");
        SetInfo("Frame rate", videoInfo.Split('|').ElementAtOrDefault(2) ?? "—");
        SetInfo("Track", audioInfo);

        var st = m2.Statistics;
        SetInfo("Displayed", st.DisplayedPictures.ToString("N0"));
        SetInfo("Lost frames", st.LostPictures.ToString("N0"));
        SetInfo("Played buffers", st.PlayedAudioBuffers.ToString("N0"));
        SetInfo("Lost buffers", st.LostAudioBuffers.ToString("N0"));
        // × 8000 = kb/s, the same scaling VLC's own statistics window uses.
        SetInfo("Input bitrate", Kbps(st.InputBitrate * 8000));
        SetInfo("Content bitrate", Kbps(st.DemuxBitrate * 8000));
        var length = session is { } s2 ? s2.Manager.Files[s2.FileIndex].Length
            : request.LocalPath is { } lp && File.Exists(lp) ? new FileInfo(lp).Length : 0;
        SetInfo("Average bitrate", length > 0 && duration > 0 ? Kbps(length * 8.0 / duration) : "—");
        SetInfo("Read", Format.Bytes(st.ReadBytes));
        SetInfo("Corrupted", st.DemuxCorrupted.ToString("N0"));
        SetInfo("Discontinuities", st.DemuxDiscontinuity.ToString("N0"));
        graph.Push(downMbps, st.DemuxBitrate * 8); // × 8000 kb/s ÷ 1000 = Mb/s
    }

    void ReadTracks(Media m)
    {
        try
        {
            // MediaTrack is a struct, and a default one reads as an audio track: go by index.
            var tracks = m.Tracks;
            var vi = Array.FindIndex(tracks, t => t.TrackType == TrackType.Video);
            if (vi >= 0)
            {
                var video = tracks[vi];
                var v = video.Data.Video;
                var fps = v.FrameRateDen > 0 ? $"{(double)v.FrameRateNum / v.FrameRateDen:0.###} fps" : "—";
                videoInfo = $"{Codec(m, TrackType.Video, video.Codec)}|{v.Width} × {v.Height}|{fps}";
            }
            var audioId = player.AudioTrack;
            var ai = Array.FindIndex(tracks, t => t.TrackType == TrackType.Audio && t.Id == audioId);
            if (ai < 0) ai = Array.FindIndex(tracks, t => t.TrackType == TrackType.Audio);
            if (ai >= 0)
            {
                var a = tracks[ai];
                var d = a.Data.Audio;
                var lang = string.IsNullOrEmpty(a.Language) ? "" : $" · {a.Language}";
                audioInfo = $"{Codec(m, TrackType.Audio, a.Codec)} · {d.Channels} ch · {d.Rate / 1000.0:0.#} kHz{lang}";
            }
        }
        catch (Exception e)
        {
            Log.Warn("player", $"track info: {e.Message}");
        }
    }

    static string Codec(Media m, TrackType type, uint fourcc)
    {
        var name = m.CodecDescription(type, fourcc);
        if (!string.IsNullOrWhiteSpace(name)) return name;
        var b = BitConverter.GetBytes(fourcc);
        return System.Text.Encoding.ASCII.GetString(b).Trim();
    }

    /// <summary>What libVLC was last given; it starts with none of it (best fit).</summary>
    (string? Crop, string? Aspect, float Scale) appliedScale = (null, null, 0);
    bool hasVout;
    readonly DispatcherTimer scaleAfterResize = new() { Interval = TimeSpan.FromMilliseconds(200) };

    /// <summary>
    /// Only once the video output exists, and only what changed: libVLC crashed (in the crop
    /// setter, and natively in strlen) when these strings were set while it was still creating
    /// the output — on every start in Stretch mode. Best fit sets nothing at all.
    /// </summary>
    void ApplyScale()
    {
        if (disposed || !hasVout) return;
        var mode = Scales[scaleIdx];
        var ratio = ActualWidth > 0 && ActualHeight > 0 ? $"{(int)ActualWidth}:{(int)ActualHeight}" : null;
        var want = (Crop: mode.Crop ? ratio : null, Aspect: mode.Aspect == "fill" ? (mode.Crop ? null : ratio) : mode.Aspect, mode.Scale);
        if (want.Crop != appliedScale.Crop) player.CropGeometry = want.Crop;
        if (want.Aspect != appliedScale.Aspect) player.AspectRatio = want.Aspect;
        if (want.Scale != appliedScale.Scale) player.Scale = want.Scale;
        appliedScale = want;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;

    /// <summary>Where the window sat before fullscreen, to put it back exactly.</summary>
    RECT windowedRect;

    /// <summary>
    /// Straight to the monitor's edges and straight back, by window rectangle. Going through
    /// WindowState.Normal (needed to make a borderless maximized WPF window cover the taskbar)
    /// shrank the window for a frame each way, and whatever was behind it flashed through.
    /// </summary>
    void ToggleFullscreen()
    {
        var window = Window.GetWindow(this) ?? Application.Current?.MainWindow;
        if (window is null) return;
        SetFullscreen(window, !fullscreen);
        ShowHud(fullscreen ? "Fullscreen" : "Windowed");
        Dispatcher.BeginInvoke(ApplyScale, DispatcherPriority.Background);
        Render();
    }

    /// <summary>Where the window sat before picture-in-picture, and its minimum size (the mini window is smaller).</summary>
    RECT pipRect;
    Size pipMin;
    bool pipMaximised;

    void TogglePip()
    {
        var window = Window.GetWindow(this) ?? Application.Current?.MainWindow;
        if (window is null) return;
        if (fullscreen) SetFullscreen(window, false);
        SetPip(window, !pip);
        showUi = false;
        Dispatcher.BeginInvoke(ApplyScale, DispatcherPriority.Background);
        Render();
    }

    /// <summary>A small always-on-top window in the corner of the screen, just the picture; drag it anywhere.</summary>
    void SetPip(Window window, bool on)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        pip = on;
        if (on)
        {
            // Out of maximised, which it still was at this size: Windows won't let a maximised window be dragged.
            pipMaximised = window.WindowState == WindowState.Maximized;
            if (pipMaximised) window.WindowState = WindowState.Normal;
            GetWindowRect(hwnd, out pipRect);
            pipMin = new Size(window.MinWidth, window.MinHeight);
            var info = new MONITORINFO { Size = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref info);
            window.MinWidth = window.MinHeight = 0;
            window.Topmost = true;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            // A quarter of the screen's width, in the film's shape, 16 px (scaled) off the corner.
            var w = info.Work;
            var ratio = VideoRatio();
            var width = (w.Right - w.Left) / 4;
            var height = (int)(width / ratio);
            var margin = (int)(16 * VisualTreeHelper.GetDpi(window).DpiScaleX);
            SetWindowPos(hwnd, IntPtr.Zero, w.Right - width - margin, w.Bottom - height - margin, width, height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        else
        {
            window.Topmost = false;
            window.WindowStyle = WindowStyle.SingleBorderWindow;
            window.ResizeMode = ResizeMode.CanResize;
            window.MinWidth = pipMin.Width;
            window.MinHeight = pipMin.Height;
            var r = pipRect;
            if (r.Right > r.Left)
                SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            if (pipMaximised) window.WindowState = WindowState.Maximized;
        }
    }

    double VideoRatio()
    {
        uint w = 0, h = 0;
        try { player.Size(0, ref w, ref h); } catch { }
        return w > 0 && h > 0 ? Math.Clamp((double)w / h, 1, 2.4) : 16.0 / 9;
    }

    void SetFullscreen(Window window, bool on)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (on && pip) SetPip(window, false);
        fullscreen = on;
        if (on)
        {
            GetWindowRect(hwnd, out windowedRect);
            var info = new MONITORINFO { Size = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref info);
            window.Topmost = AppActive;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            var m = info.Monitor;
            SetWindowPos(hwnd, IntPtr.Zero, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        else
        {
            window.Topmost = false;
            window.WindowStyle = WindowStyle.SingleBorderWindow;
            window.ResizeMode = ResizeMode.CanResize;
            var r = windowedRect;
            if (r.Right > r.Left)
                SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
    }

    static bool AppActive => Application.Current.Windows.OfType<Window>().Any(w => w.IsActive);

    /// <summary>
    /// Full screen stays above everything (the taskbar too) only while Watchly has the keyboard. Kept there
    /// always, an app that took the keyboard was hidden behind the film, and → and Space went to it unseen.
    /// </summary>
    void OnAppLeft(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (disposed || AppActive) return;
        LetGoOfSpace();
        if (!fullscreen || Window.GetWindow(this) is not { } window) return;
        Log.Player("another app has the keyboard: full screen no longer stays above it");
        window.Topmost = false;
        // No longer pinned it is still in front of every ordinary window: behind the one in use now.
        if (GetForegroundWindow() is var front && front != IntPtr.Zero)
            SetWindowPos(new System.Windows.Interop.WindowInteropHelper(window).Handle, front, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    });

    void OnAppBack(object? sender, EventArgs e)
    {
        if (!disposed && fullscreen && Window.GetWindow(this) is { } window) window.Topmost = true;
    }

    /// <summary>
    /// What streaming fetches: only the next five minutes past the playhead (the default,
    /// light on data and disk), or the whole file so the rest plays without waiting.
    /// Remembered for next time. "Save" is still what keeps a copy in Downloads.
    /// </summary>
    void ToggleWholeFile()
    {
        if (session is null) return;
        session.WholeFile = !session.WholeFile;
        shell.ChangeSettings(shell.Settings with { StreamWholeFile = session.WholeFile });
        ShowHud(session.WholeFile ? "Downloading the whole file" : "Downloading only the next 5 minutes", 1800);
    }

    void SaveCopy()
    {
        if (request.Torrent is null || request.HistoryUri is null) return;
        var item = shell.HistoryList.FirstOrDefault(h => h.Uri == request.HistoryUri);
        if (item is null) return;
        shell.Toast("Downloading — see the Downloads tab");
        Downloads.Instance.Start(new DownloadJob
        {
            Uri = item.Uri,
            FileIndices = new() { request.FileIndex },
            Title = item.Title,
            TitleName = item.TitleName,
            Poster = item.Poster,
            Imdb = item.Imdb,
            Kind = item.Kind,
        });
        Warn("Downloading — see the Downloads tab");
    }

    /// <summary>Goes up with every subtitle search: an older one's answer gives way to a newer's.</summary>
    int subTurn;

    async void SearchSubs(string? typed = null)
    {
        var q = (typed ?? subQuery).Trim();
        if (q.Length == 0) q = request.MetaTitle ?? TitleText.SearchableName(request.Title);
        if (q.Length == 0 && request.Imdb is null) return;
        var turn = ++subTurn;
        subLoading = true;
        subResults = new();
        Render();
        try
        {
            var at = PlayingEp;
            var useImdb = request.Imdb is not null && (typed is null || typed.Trim().Length == 0 || typed.Trim() == request.MetaTitle);
            // The viewer's subtitles addons; SubDL joins in once the viewer has given their key in Settings.
            var results = await Subtitles.Find(q, useImdb ? request.Imdb : null, at?.Season, at?.Episode,
                at is not null || request.Kind == "tv" ? "tv" : request.Kind == "movie" ? "movie" : null,
                request.Title, shell.Settings.SubLang);
            if (turn != subTurn) return;
            subResults = results.Take(25).ToList();
        }
        catch (Exception e)
        {
            if (turn != subTurn) return;
            Warn(e.Message.Contains("401") || e.Message.Contains("403") ? "SubDL rejected the key" : e.Message);
        }
        subLoading = false;
        Render();
    }

    async void ApplySub(Sub sub)
    {
        try
        {
            var path = await SubDL.Save(sub);
            if (!externalSubs.Any(s => s.Path == path)) externalSubs.Add(new SavedSub(path, sub.DisplayName));
            if (request.HistoryUri is not null)
                shell.SaveSubs(request.HistoryUri, request.FileIndex, externalSubs.Where(s => !s.Path.StartsWith(Paths.StreamCache, StringComparison.OrdinalIgnoreCase)).ToList());
            // Left while it downloaded: kept for next time, but libVLC's player is gone.
            if (disposed) return;
            AddSlave(path, true);
            searchingSubs = false;
            picking = true;
            Render();
        }
        catch (Exception e)
        {
            Warn(e.Message);
        }
    }

    // ── What is playing, in words (what is drawn: PlayerView.Chrome.cs) ────

    /// <summary>The title's own name, the release file name only when nothing better is known.</summary>
    string ShownTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(request.MetaTitle)) return request.MetaTitle;
            var name = TitleText.SearchableName(request.Title);
            return name.Length > 0 ? name : request.Title;
        }
    }

    /// <summary>
    /// "S1:E4" when the file names an episode; long anime by its number through the show
    /// ("Episode 1071"), and a release that names no season ("One Piece - 1071") by its bare number.
    /// </summary>
    string? EpisodeLine
    {
        get
        {
            if (PlayingEp is { } at)
                return titleMeta is { NumberedThrough: true } t && Meta.AbsoluteNumber(t.Episodes, at.Season, at.Episode) is int n ? $"Episode {n}" : $"S{at.Season}:E{at.Episode}";
            return request.Kind != "movie" && Search.ParseAbsolute(request.Title) is int bare ? $"Episode {bare}" : null;
        }
    }

    (object? Key, (int Season, int Episode)? Ep) playingEpCache;

    /// <summary>
    /// The episode playing: by its own S/E; else by the series' episode list — "Show S2 - 05", "- 05" in a
    /// season's folder, a number through the show; else — an addon's link named "1080p" — the episode it was
    /// played as from the episode page. Kept until the list or the file changes: on One Piece the count is slow.
    /// </summary>
    (int Season, int Episode)? PlayingEp
    {
        get
        {
            var path = session is { } s && s.FileIndex >= 0 && s.FileIndex < s.Manager.Files.Count ? s.Manager.Files[s.FileIndex].Path : request.Title;
            var key = (titleMeta, path);
            if (Equals(playingEpCache.Key, key)) return playingEpCache.Ep;
            (int Season, int Episode)? ep = Search.ParseEpisode(request.Title);
            if (ep is null && request.Kind != "movie")
            {
                if (titleMeta is { Episodes.Count: > 0 } t)
                {
                    var i = Meta.IndexOfEpisode(t.Episodes, request.Title, path);
                    if (i >= 0) ep = (t.Episodes[i].Season, t.Episodes[i].Number);
                }
                if (ep is null && request.HistoryUri is { } uri && shell.HistoryList.FirstOrDefault(h => h.Uri == uri) is { } item)
                    ep = shell.PlayedAs(item, Math.Max(0, request.FileIndex));
            }
            playingEpCache = (key, ep);
            return ep;
        }
    }

    /// <summary>"4m 12s", "1h 5m": how long a stretch of the film runs.</summary>
    static string Span(double seconds)
    {
        var t = (long)Math.Max(0, seconds);
        return t >= 3600 ? $"{t / 3600}h {t % 3600 / 60}m" : t >= 60 ? $"{t / 60}m {t % 60}s" : $"{t} s";
    }

    // ── Leaving ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Back to the page underneath at once. Stopping libVLC and letting go of the
    /// torrent (tracker goodbyes, flushing the disk cache, deleting the stream
    /// files) takes seconds; that used to happen before the screen came back.
    /// </summary>
    public void RequestExit()
    {
        if (disposed) return;
        // Out of the film is out of the party — ended, for its leader.
        Party.Leave();
        _ = Close();
        Exited?.Invoke();
    }

    Task? closing;
    /// <summary>libVLC stopped, and the torrent on its way out: the next one can start, and waits by itself if it is the same torrent.</summary>
    readonly TaskCompletionSource pictureOff = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Finishes when libVLC and the stream are fully shut down — the host keeps the video window until then.</summary>
    public Task Closed => closing ?? Task.CompletedTask;

    /// <summary>Checkpoint, stop the picture and the stream, give the window back.</summary>
    Task Close() => closing ??= CloseCore();

    async Task CloseCore()
    {
        sleepTimer.Stop();
        if (!carrySleep) sleepIdx = untouched = 0;
        overlay.Background = Brushes.Black;
        Background = Brushes.Black;
        SavePosition();
        if (fullscreen) ToggleFullscreen();
        Dispose();
        var p = player;
        var m = media;
        var s = session;
        // All of it off the UI thread, stream last: libVLC reads from it until it stops.
        Log.Player("close: stopping libVLC");
        await Task.Run(() => { try { p.Stop(); } catch { } });
        Log.Player("close: libVLC stopped, releasing the player");
        // Only now, with libVLC stopped, does the video window let go of it. Taken away while libVLC still ran —
        // Back pressed on a film stuck opening — it drew into a window that was gone, and the app crashed
        // (an access violation in msvcrt.dll).
        video.MediaPlayer = null;
        await Task.Run(() => { try { m?.Dispose(); p.Dispose(); } catch { } });
        // libVLC has let go of the video window: close it and the controls window for good.
        // The app's window takes focus first: closing an active owned window hands focus to
        // whatever app is behind, and Watchly dropped out of sight between episodes.
        Application.Current?.MainWindow?.Activate();
        video.Dispose();
        var goodbye = Task.CompletedTask;
        // Back from the first step only once the engine knows this torrent is leaving (TorrentEngine.Settled).
        if (s is not null) await Task.Run(() => { goodbye = s.DisposeAsync().AsTask(); });
        pictureOff.TrySetResult();
        await goodbye;
    }

    public Task Shutdown() => Close();

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { party.Dispose(); } catch { }
        try { System.Windows.Interop.ComponentDispatcher.ThreadFilterMessage -= OnThreadMessage; } catch { }
        if (Application.Current is { } app) { app.Deactivated -= OnAppLeft; app.Activated -= OnAppBack; }
        try
        {
            var window = Window.GetWindow(this) ?? Application.Current?.MainWindow;
            if (window != null && fullscreen) SetFullscreen(window, false);
            if (window != null && pip) SetPip(window, false);
        }
        catch { }
        overlay.MouseMove -= OnOverlayMouseMove;
        overlay.MouseLeave -= OnOverlayMouseLeave;
        overlay.MouseLeftButtonDown -= OnPictureDown;
        overlay.MouseWheel -= OnOverlayMouseWheel;
        overlay.Background = Brushes.Black;
        Background = Brushes.Black;
        life.Cancel();
        tick.Stop();
        hideTimer.Stop();
        clickTimer.Stop();
        hudTimer.Stop();
        // The controls live in LibVLCSharp's own see-through window over the video, which
        // only hides when the VideoView unloads — and that waits for libVLC and the torrent
        // to finish closing, seconds after Back or closing the app. Hide it now.
        if (Window.GetWindow(overlay) is { } controls && controls != Window.GetWindow(this))
        {
            // Hidden while it has the keyboard, it would hand that to another app, not to Watchly's window.
            if (controls.IsActive) Application.Current?.MainWindow?.Activate();
            controls.Hide();
        }
        // The video window keeps its player until CloseCore has stopped libVLC: see there.
    }
}

/// <summary>
/// Two lines over the last two minutes, one sample a second, in Mb/s: download speed (red, filled)
/// and the video's own bitrate (white). Red above white = the buffer is growing.
/// </summary>
public sealed class SpeedGraph : FrameworkElement
{
    const int Samples = 120;
    readonly List<(double Down, double Rate)> points = new();
    static readonly Brush Red = Frozen(new SolidColorBrush(Color.FromRgb(0xe5, 0x09, 0x14)));
    static readonly Brush Fill = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0xe5, 0x09, 0x14)));
    static readonly Pen RedPen = Frozen(new Pen(Red, 1.5));
    static readonly Pen WhitePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xd0, 255, 255, 255)), 1.2));
    static readonly Pen GridPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)), 1));
    static readonly Typeface Face = new("Segoe UI");

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public SpeedGraph()
    {
        Height = 92;
        IsHitTestVisible = false;
    }

    public void Push(double downMbps, double rateMbps)
    {
        points.Add((Math.Max(0, downMbps), Math.Max(0, rateMbps)));
        if (points.Count > Samples) points.RemoveAt(0);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight - 22; // bottom strip for the legend
        if (w <= 0 || h <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var top = Math.Max(1, points.Count == 0 ? 1 : points.Max(p => Math.Max(p.Down, p.Rate)) * 1.15);

        dc.DrawLine(GridPen, new Point(0, 0.5), new Point(w, 0.5));
        dc.DrawLine(GridPen, new Point(0, h / 2), new Point(w, h / 2));
        dc.DrawLine(GridPen, new Point(0, h - 0.5), new Point(w, h - 0.5));
        dc.DrawText(new FormattedText($"{top:0.#} Mb/s", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 9, Brushes.Gray, dpi), new Point(2, 2));

        if (points.Count >= 2)
        {
            double X(int i) => w - (points.Count - 1 - i) * (w / (Samples - 1));
            double Y(double v) => h - v / top * h;
            Geometry Line(Func<(double Down, double Rate), double> pick, bool closed)
            {
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(new Point(X(0), closed ? h : Y(pick(points[0]))), closed, closed);
                    if (closed) c.LineTo(new Point(X(0), Y(pick(points[0]))), true, true);
                    for (var i = 1; i < points.Count; i++) c.LineTo(new Point(X(i), Y(pick(points[i]))), true, true);
                    if (closed) c.LineTo(new Point(X(points.Count - 1), h), true, true);
                }
                g.Freeze();
                return g;
            }
            dc.DrawGeometry(Fill, null, Line(p => p.Down, true));
            dc.DrawGeometry(null, RedPen, Line(p => p.Down, false));
            dc.DrawGeometry(null, WhitePen, Line(p => p.Rate, false));
        }

        // The legend carries the latest value of each line: the white one sits near the bottom
        // whenever the download is much faster, and is hard to read off the scale there.
        var (down, rate) = points.Count > 0 ? points[^1] : (0, 0);
        var legend = h + 6;
        FormattedText Label(string text) => new(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 10.5, Brushes.White, dpi);
        dc.DrawRectangle(Red, null, new Rect(0, legend + 5, 10, 3));
        var first = Label($"Download {down:0.0} Mb/s");
        dc.DrawText(first, new Point(14, legend));
        var x = 14 + first.Width + 16;
        dc.DrawRectangle(WhitePen.Brush, null, new Rect(x, legend + 5, 10, 3));
        dc.DrawText(Label($"Video {rate:0.0} Mb/s"), new Point(x + 14, legend));
    }
}
