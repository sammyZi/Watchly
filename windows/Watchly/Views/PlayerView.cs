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
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Lazy<LibVLC>> sized = new();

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
    /// libVLC reads the subtitle size only when an instance starts — not from a media option —
    /// so each size gets its own instance, made once (milliseconds, after Instance cached the plugins).
    /// </summary>
    public static LibVLC For(int subRel) => sized.GetOrAdd(subRel, rel => new(() =>
    {
        _ = Instance.Value;
        var lib = new LibVLC(Args.Append($"--freetype-rel-fontsize={rel}").ToArray());
        Listen(lib);
        return lib;
    })).Value;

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
        ("Crop", "fill", true, 0),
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
    LibVLC vlc = VlcLibrary.For(MainWindow.Shell.Settings.SubRel);
    readonly Grid overlay = new() { Background = Brushes.Black };
    readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    readonly DispatcherTimer clickTimer = new() { Interval = TimeSpan.FromMilliseconds(230) };
    readonly CancellationTokenSource life = new();

    StreamSession? session;
    Media? media;
    bool disposed;
    Core.Title? titleMeta;
    /// <summary>The title's logo for the pause card; null (no logo) falls back to its name.</summary>
    BitmapSource? logo;
    /// <summary>When the pause card came up, so a re-render mid-fade carries the fade on.</summary>
    DateTime? pauseCardAt;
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
    bool SheetOpen => picking || searchingSubs || more || episodesOpen || partyOpen || speedOpen;
    void CloseSheets() => picking = searchingSubs = more = episodesOpen = partyOpen = sourcesOpen = speedOpen = false;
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
    /// <summary>IntroDB's window for this episode, once it answers.</summary>
    Intro? intro;
    /// <summary>Once per intro: seeking back into it to watch it is not undone.</summary>
    bool autoSkipped;
    bool fullscreen;
    /// <summary>Set by Play next while the episode being left was fullscreen; the next player takes it up.</summary>
    static bool nextFullscreen;
    readonly bool startFullscreen;
    bool pip;
    string? failure;
    bool failureFatal;
    string? hud;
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
    Point lastMousePos;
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
    readonly TextBlock clockText = new() { Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.Medium, MinWidth = 52, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock lengthText = new() { Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.Medium, MinWidth = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    readonly SeekBar seek = new();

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
        overlay.Children.Add(chrome);
        // Over the controls and never rebuilt with them, so a reaction rises on through a redraw.
        overlay.Children.Add(floatLayer);
        overlay.MouseMove += OnOverlayMouseMove;
        overlay.MouseLeave += OnOverlayMouseLeave;
        overlay.MouseLeftButtonDown += OnPictureDown;
        overlay.MouseWheel += OnOverlayMouseWheel;
        PreviewKeyDown += (_, e) => HandleKey(e);
        PreviewKeyUp += (_, e) => HandleKeyUp(e);
        System.Windows.Interop.ComponentDispatcher.ThreadFilterMessage += OnThreadMessage;

        seek.Scrub += ratio => { seekAt = DateTime.UtcNow; current = (long)(ratio * duration); UpdateClock(); Bump(); };
        seek.Commit += ratio => SeekTo((long)(ratio * duration));

        // Stretch and Crop follow the window's shape, so a resize re-applies them (once it settles).
        scaleAfterResize.Tick += (_, _) => { scaleAfterResize.Stop(); ApplyScale(); };
        SizeChanged += (_, _) => { scaleAfterResize.Stop(); scaleAfterResize.Start(); };

        tick.Tick += (_, _) => OnTick();
        hideTimer.Tick += (_, _) =>
        {
            if (disposed) return;
            if (SheetOpen)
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
        if (intro is not null || request.Imdb is not { Length: > 0 } imdb) return;
        var ep = PlayingEp;
        var key = (object?)ep ?? "none";
        if (Equals(introAsked, key)) return;
        introAsked = key;
        var found = ep is { } at ? await IntroDb.Find(imdb, at.Season, at.Episode)
            : request.Kind == "movie" ? await IntroDb.Find(imdb) : null;
        // An earlier ask, still out when this one answered, never clears what it found.
        if (found is null || disposed) return;
        intro = found;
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
        if (PauseCard) Render();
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
            // Too little film in hand: held on the loading screen, not begun and stopped a second later (OnTick lets it go).
            if (firstPlay && !letGo && FilmInHand() < 1)
            {
                heldSince ??= DateTime.UtcNow;
                player.SetPause(true);
                return;
            }
            (letGo, heldSince) = (true, null);
            OnPlaying();
            Bump();
            Render();
        });
        p.Paused += (_, _) => On(Render);
        p.Buffering += (_, e) => On(() =>
        {
            bufferPct = e.Cache;
            var now = e.Cache < 100;
            if (now != buffering) { buffering = now; Render(); }
        });
        p.LengthChanged += (_, e) => On(() =>
        {
            if (e.Length <= 0) return;
            duration = e.Length;
            if (request.HistoryUri is not null) shell.SaveDuration(request.HistoryUri, request.FileIndex, duration / 1000.0);
            UpdateClock();
        });
        p.TimeChanged += (_, e) => On(() =>
        {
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
        var p = e.GetPosition(overlay);
        if ((p - lastMousePos).LengthSquared > 16)
        {
            lastMousePos = p;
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
                    shell.Toast(warning, true);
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
            if (!disposed && !moved && SafeState != VLCState.Paused)
                LeaveTorBox("TorBox didn't start — trying peers. If this won't play either, this release's video may not suit this PC: try another.");
        };
        timer.Start();
    }

    void Load(string url, double startSeconds)
    {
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
        started = true;
        buffering = true;
        (letGo, heldSince) = (false, null);
        current = (long)(startSeconds * 1000);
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
    /// Calibration knobs: seconds of film in hand before the picture, when it arrives well faster than it plays, about
    /// as fast, and slower; and the longest it is held for them.
    /// </summary>
    const double HandFast = 1, HandEven = 3, HandSlow = 8, HoldSeconds = 10;

    /// <summary>How much of the film in hand that a smooth start wants is here, 0–1. A link, a file here, a download: 1.</summary>
    double FilmInHand()
    {
        if (session is not { Borrowed: false } s || duration <= 0 || s.Progress is not { Percent: < 100 } now) return 1;
        var size = s.Meta.Files[request.FileIndex].Size;
        var perSecond = size / (duration / 1000.0);
        if (perSecond <= 0) return 1;
        var want = perSecond * (now.Speed > perSecond * 1.5 ? HandFast : now.Speed > perSecond ? HandEven : HandSlow);
        // No more than what is left of it.
        want = Math.Min(want, size * (1 - current / (double)duration) * 0.8);
        return want <= 0 ? 1 : Math.Min(1, s.InHand / want);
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
            if (TrackFor(player.SpuDescription, sl) is { } sub)
            {
                if (player.Spu != sub) SetSub(sub);
                return;
            }
            await Task.Delay(300);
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

    /// <summary>
    /// A size up or down. libVLC sizes subtitle text when its instance starts, so the video reopens
    /// where it is in a player on that size's instance, with the same subtitle picked.
    /// </summary>
    async void ResizeSubs(int step)
    {
        if (resizing) return;
        var next = shell.Settings.Resized(step);
        if (next.SubSize == shell.Settings.SubSize || media is null) return;
        resizing = true;
        try
        {
            shell.ChangeSettings(next);
            var spu = player.Spu;
            restoreSub = (slaveTracks.FirstOrDefault(kv => kv.Value == spu).Key, spu);
            restoreAudio = SafeAudio() is >= 0 and var voice ? voice : null;
            restorePause = SafeState == VLCState.Paused;
            ShowHud($"Subtitle size: {SizeName(next.SubSize)}");
            var old = player;
            // Stopped before the window goes to the new player: libVLC drawing into a window taken from it
            // crashed the app (an access violation in msvcrt). Stop waits for libVLC's threads: off the UI thread.
            await Task.Run(() => { try { old.Stop(); } catch { } });
            if (disposed) return;
            vlc = VlcLibrary.For(next.SubRel);
            player = NewPlayer();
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

    /// <summary>A subtitle-size swap under way: a second press waits for it, rather than swapping a player mid-stop.</summary>
    bool resizing;

    static string SizeName(string key) => char.ToUpperInvariant(key[0]) + key[1..];

    /// <summary>A subtitle track (-1: off), with the audio checked after: see <see cref="KeepAudio"/>.</summary>
    void SetSub(int id)
    {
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
            player.AddSlave(MediaSlaveType.Subtitle, new Uri(path).AbsoluteUri, select);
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
                ShowHud($"Subtitles: {label}");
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
            _ = session.KeepBuffer(current / 1000.0, duration / 1000.0);
            seek.Downloaded = OnBar(session);
            // Well before the end — 70% through, or ten minutes left — the next episode is made ready (mobile Player.kt).
            if (request.Next is not null && duration > 0 && (current >= duration * 0.7 || duration - current <= 600_000)) _ = session.WarmNext();
        }
        if (showInfo) UpdateInfo();
        if (heldSince is { } since && ((DateTime.UtcNow - since).TotalSeconds > HoldSeconds || FilmInHand() >= 1))
        {
            Log.Player($"film in hand after {(DateTime.UtcNow - since).TotalMilliseconds:0} ms: {(session is { } s ? Format.Bytes(s.InHand) : "")}");
            (letGo, heldSince) = (true, null);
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
        if (intro is { } skipping && !autoSkipped && !party.Guest && shell.Settings.AutoSkipIntro && duration > 0 && IsPlayingSafe && skipping.Covers(current / 1000.0))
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
        picking, more, searchingSubs, hud, UpNextVisible, SkipIntroVisible,
        failure, failureFatal, scaleIdx, rate, fullscreen, pip, showInfo,
        userMuted, tracksVersion,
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
        if (Signature() != lastSignature) Render();
        else UpdateLive();
    }

    void UpdateLive()
    {
        if (disposed) return;
        UpdateClock();
        if (stats is { } s)
        {
            liveSwarm.Text = $"{s.Seeds}/{s.Peers}";
            liveSpeed.Text = Format.Speed(s.Speed);
            livePct.Text = $"· {s.Percent:0}%";
            liveMeta.Text = $"{Format.Speed(s.Speed)} · {s.Seeds} seeds · {s.Peers} peers";
        }
        // No swarm to report on for a file on disk or a link.
        var plain = request.LocalPath is not null || request.Link is not null;
        liveStage.Text = plain ? "Opening" : !started ? StageLabel(stats) : $"Buffering {Math.Round(bufferPct)}%";
        liveUpNext.Text = $"Up next in {Math.Max(0, (int)Math.Ceiling((duration - current) / 1000.0))}s";
        liveVolume.Text = shell.Settings.Volume.ToString();
        volumeFill.Height = VolumeTrack * Math.Clamp(shell.Settings.Volume, 0, 150) / 150.0;
        var ends = DateTime.Now.AddMilliseconds(Math.Max(0, duration - current) / rate);
        liveNow.Text = DateTime.Now.ToString("t");
        liveEnds.Text = duration > 0 ? $"Ends at {ends:t}" : "";
        livePauseEnds.Text = $"Ends at {ends:t} if you resume now";
        liveDot.Fill = plain || (stats?.Peers ?? 0) > 0 ? Green : White(0x55);
        ring.Percent = bufferPct;
    }

    static TextBlock Live(double size, byte alpha, FontWeight? weight = null) => new()
    {
        FontSize = size,
        Foreground = new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)),
        FontWeight = weight ?? FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
    };

    readonly TextBlock liveSwarm = Live(11, 0xd0, FontWeights.Medium);
    readonly TextBlock liveSpeed = Live(11, 0xd0, FontWeights.Medium);
    readonly TextBlock livePct = Live(11, 0x90);
    readonly TextBlock liveMeta = Live(11, 0x80);
    readonly TextBlock liveStage = Live(12, 0xb0);
    readonly TextBlock liveUpNext = Live(11, 0xa0);
    readonly TextBlock liveVolume = Live(12, 0xff, FontWeights.SemiBold);
    readonly TextBlock liveNow = Live(14, 0xff, FontWeights.Bold);
    readonly TextBlock liveEnds = Live(11, 0xa0);
    readonly TextBlock livePauseEnds = Live(11, 0x80);
    readonly System.Windows.Shapes.Ellipse liveDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    readonly Ring ring = new();
    /// <summary>The volume meter's fill, out of 150 (libVLC's ceiling).</summary>
    readonly Border volumeFill = new() { CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Bottom, Background = Brushes.White, IsHitTestVisible = false };
    const double VolumeTrack = 72;

    void SavePosition()
    {
        if (request.HistoryUri is null || current <= 0) return;
        shell.SavePosition(request.HistoryUri, request.FileIndex, current / 1000.0, duration > 0 ? session?.ReadingAtPlayhead(current / (double)duration) : null);
    }

    /// <summary>Paused with the controls away: what you are watching and how much is left.</summary>
    bool PauseCard => started && !Preparing && !showUi && !locked && !pip && !buffering && !stalled && SafeState == VLCState.Paused;

    bool SkipIntroVisible => intro is { } i && started && duration > 0 && !Preparing && !locked && !SheetOpen && !UpNextVisible && i.Covers(current / 1000.0);

    bool UpNextVisible =>request.Next is not null && !dismissedNext && Sleep[sleepIdx] >= 0 && duration > 0 && duration - current <= UpNextSeconds * 1000;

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
        var best = await Task.Run(() => files
            .Select(f => { try { return SubtitleSync.Find(SubtitleSync.Starts(File.ReadAllText(f)), pressMs, delay, anchored); } catch { return null; } })
            .Where(m => m is not null)
            .MinBy(m => m!.DistanceMs));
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

    /// <summary>Timing a tenth of a second at a time, the middle putting it back; and Sync to this line for a subtitle file.</summary>
    FrameworkElement TimingRows()
    {
        var box = new StackPanel();
        FrameworkElement Step(string glyph, long by, string tip)
        {
            var b = Controls.Ui.Button(WIcon(glyph, 16), () => { SetDelay(subDelay + by); Bump(); }, "Bare", tip);
            b.Padding = new Thickness(8);
            b.Tag = 8;
            return b;
        }
        var value = WText($"{(subDelay >= 0 ? "+" : "−")}{Math.Abs(subDelay) / 1000.0:0.0} s", 12);
        value.Width = 56;
        value.TextAlignment = TextAlignment.Center;
        var reset = Controls.Ui.Button(value, () => { SetDelay(0); Bump(); }, "Bare", "Back to no delay");
        reset.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Margin = new Thickness(10, 2, 4, 4) };
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Children = { Step("minus", -100, "Subtitles earlier"), reset, Step("plus", 100, "Subtitles later") } };
        DockPanel.SetDock(steps, Dock.Right);
        row.Children.Add(steps);
        var label = WText("Timing", 12, White(0x90));
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        box.Children.Add(row);
        // Only a subtitle file has lines to read; one built into the video is timed with − and +.
        if (player.Spu >= 0 && externalSubs.Count > 0)
        {
            box.Children.Add(Option("Sync to this line — click as someone starts speaking", false, SyncToLine));
            if (syncNote is not null)
            {
                var note = WText(syncNote, 11, White(0x90));
                note.TextWrapping = TextWrapping.Wrap;
                note.Margin = new Thickness(10, 2, 10, 6);
                box.Children.Add(note);
            }
        }
        return box;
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

    /// <summary>Every episode of the show by season, the one playing in view; picking one plays it.</summary>
    FrameworkElement EpisodeSheet()
    {
        var show = series!;
        var at = Meta.IndexOfEpisode(show.Episodes, request.Title, request.Title);
        var playing = at >= 0 ? show.Episodes[at] : null;
        // Specials after the seasons.
        var seasons = show.Episodes.Select(e => e.Season).Distinct().OrderBy(s => s == 0 ? int.MaxValue : s).ToList();
        var season = seriesSeason ?? playing?.Season ?? seasons[0];
        var seen = shell.EpisodeProgress(show.Episodes, show.Imdb);
        var chips = new WrapPanel { Margin = new Thickness(0, 8, 0, 6) };
        if (seasons.Count > 1)
            foreach (var s in seasons)
            {
                var chip = Controls.Ui.Chip(s == 0 ? "Specials" : $"Season {s}", s == season, () => { seriesSeason = s; Render(); }, done: Meta.SeasonWatched(show.Episodes, s, seen));
                chip.Margin = new Thickness(0, 0, 8, 6);
                chips.Children.Add(chip);
            }
        var shown = show.Episodes.Where(e => e.Season == season).ToList();
        LoadStills(show.Imdb, season);
        const double RowHeight = 84;
        var rows = new StackPanel();
        foreach (var ep in shown)
        {
            var backup = stills.GetValueOrDefault($"{show.Imdb}:{season}")?.GetValueOrDefault(ep.Number) ?? show.Wide;
            var art = new Grid { Width = 128, Height = 72, Children = { Controls.Ui.Art(ep.Thumbnail ?? backup, ep.Name, 128, 72, 6, fallback: backup) } };
            var watched = seen.GetValueOrDefault(ep.Id) >= Stremio.WatchedAt;
            if (seen.GetValueOrDefault(ep.Id) is > 0 and < Stremio.WatchedAt and var part)
            {
                var bar = Controls.Ui.Bar(part);
                bar.VerticalAlignment = VerticalAlignment.Bottom;
                art.Children.Add(bar);
            }
            // Watched through: a green disc with a tick on the picture, and the word under the name.
            if (watched)
                art.Children.Add(new Border
                {
                    Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = (Brush)FindResource("Good"),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0),
                    Child = Controls.Ui.Glyph("check", 12, "OnAccent"),
                });
            var here = ep.Id == playing?.Id;
            var name = WText($"{ep.Number}. {ep.Name}", 14, Brushes.White, FontWeights.SemiBold);
            name.TextWrapping = TextWrapping.Wrap;
            name.MaxHeight = 40;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Children = { name } };
            if (watched)
                words.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0),
                    Children = { Controls.Ui.Glyph("check", 13, "Good"), WText(" Watched", 12, (Brush)FindResource("Good"), FontWeights.SemiBold) },
                });
            if (here) words.Children.Add(WText("Now playing", 12, White(0xb0)));
            var dock = new DockPanel();
            DockPanel.SetDock(art, Dock.Left);
            dock.Children.Add(art);
            dock.Children.Add(words);
            var row = Controls.Ui.Button(new Border { Height = RowHeight, Padding = new Thickness(6), CornerRadius = new CornerRadius(8), Background = here ? White(0x1f) : Brushes.Transparent, Child = dock }, () => PlayEpisode(ep));
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            rows.Children.Add(row);
        }
        var heading = WText("Episodes", 18, Brushes.White, FontWeights.Bold);
        // The list gets what is left above the controls once the heading and the season chips have theirs: a show
        // with many seasons wraps its chips onto more lines, and a fixed share left the last row cut off.
        double Taken(FrameworkElement e)
        {
            e.Measure(new Size(400, double.PositiveInfinity));
            return e.DesiredSize.Height;
        }
        // The sheet's own margins (68 above, 96 below), padding (12) and the page's margin (20).
        var room = ActualHeight / ControlsScale - 68 - 96 - 12 - 20;
        var list = new ScrollViewer { MaxHeight = Math.Max(120, room - Taken(heading) - Taken(chips)), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows };
        var index = shown.FindIndex(e => e.Id == playing?.Id);
        if (index > 0) list.Loaded += (_, _) => list.ScrollToVerticalOffset(index * RowHeight);
        return SheetBox(new StackPanel
        {
            Width = 400,
            Margin = new Thickness(10),
            Children = { heading, chips, list },
        });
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

    /// <summary>
    /// Change stream, as on the phone: the other releases of what is playing, quality chips over them, each row
    /// what the title's page shows of it (DetailView.SourceRow) in the player's own colours. The one playing is left out.
    /// </summary>
    FrameworkElement SourceSheet()
    {
        var heading = WText("Change stream", 18, Brushes.White, FontWeights.Bold);
        var others = (sourceHits ?? new()).Where(h => h.Uri != request.HistoryUri).ToList();
        var qualities = others.Select(h => h.Quality).OfType<string>().Distinct()
            .OrderBy(q => Array.IndexOf(QualityOrder, q) is >= 0 and var i ? i : QualityOrder.Length).ToList();
        if (sourceQuality is not null && !qualities.Contains(sourceQuality)) sourceQuality = null;
        var chips = new WrapPanel { Margin = new Thickness(0, 8, 0, 6) };
        if (qualities.Count > 1)
            foreach (var q in new string?[] { null }.Concat(qualities))
            {
                var chip = Controls.Ui.Chip(q ?? "All", q == sourceQuality, () => { sourceQuality = q; Render(); });
                chip.Margin = new Thickness(0, 0, 8, 6);
                chips.Children.Add(chip);
            }
        var rows = new StackPanel();
        if (sourceHits is null) rows.Children.Add(WText("Finding releases…", 13, White(0xb0)));
        else if (others.Count == 0) rows.Children.Add(WText("No other release found.", 13, White(0xb0)));
        foreach (var hit in others.Where(h => sourceQuality is null || h.Quality == sourceQuality))
        {
            var tone = Controls.Ui.HealthTone(hit.Seeders);
            var dock = new DockPanel();
            if (hit.Quality is not null)
            {
                var tag = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Background = White(0x24), Child = WText(hit.Quality, 11, Brushes.White, FontWeights.Bold) };
                DockPanel.SetDock(tag, Dock.Left);
                dock.Children.Add(tag);
            }
            var grade = hit.Direct ? WText("Direct", 13, (Brush)FindResource("Good"), FontWeights.Bold)
                : WText(tone.Label, 13, (Brush)FindResource(tone.Fg), FontWeights.Bold);
            grade.VerticalAlignment = VerticalAlignment.Center;
            grade.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(grade, Dock.Right);
            dock.Children.Add(grade);
            var name = WText(hit.Name, 13, Brushes.White, FontWeights.SemiBold);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.ToolTip = hit.Name;
            var scope = hit.Scope switch { "season" => "Season pack", "complete" => "Complete series", _ => null };
            var facts = WText(string.Join("  ·  ", new[] { scope, hit.Size > 0 ? Format.Bytes(hit.Size) : null, hit.IsTorrent ? hit.SwarmText : null, hit.Addon.Length > 0 ? hit.Addon : null }.Where(s => s is not null)), 12, White(0x99));
            facts.Margin = new Thickness(0, 2, 0, 0);
            var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, facts } };
            if (hit.IsTorrent && TorBox.IsCached(hit.Id)) lines.Children.Add(WText("Instant · TorBox", 12, (Brush)FindResource("Good"), FontWeights.SemiBold));
            dock.Children.Add(lines);
            var picked = hit;
            var row = Controls.Ui.Button(new Border { Padding = new Thickness(12, 10, 10, 10), CornerRadius = new CornerRadius(8), Background = White(0x14), Child = dock }, () => SwitchStream(picked));
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.Margin = new Thickness(0, 0, 0, 6);
            rows.Children.Add(row);
        }
        double Taken(FrameworkElement e)
        {
            e.Measure(new Size(480, double.PositiveInfinity));
            return e.DesiredSize.Height;
        }
        // As the Episodes sheet: what is left above the controls once the heading and chips have theirs.
        var room = ActualHeight / ControlsScale - 68 - 96 - 12 - 20;
        var list = new ScrollViewer { MaxHeight = Math.Max(120, room - Taken(heading) - Taken(chips)), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows };
        return SheetBox(new StackPanel { Width = 480, Margin = new Thickness(10), Children = { heading, chips, list } });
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
        Leave(next.Go);
    }

    /// <summary>On to another episode.</summary>
    void Leave(Func<Task> go)
    {
        SavePosition();
        dismissedNext = true;
        carrySleep = true;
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
        overlay.Cursor = null;
        if (!showUi) { showUi = true; Render(); }
        hideTimer.Stop();
        hideTimer.Interval = TimeSpan.FromSeconds(SheetOpen ? 12 : 3.5);
        hideTimer.Start();
    }

    void ToggleUi()
    {
        if (locked) { Bump(); return; }
        if (SheetOpen) { CloseSheets(); Render(); return; }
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
        if (Keyboard.FocusedElement is TextBox)
        {
            if (e.Key == Key.Escape) { searchingSubs = false; Render(); e.Handled = true; }
            return;
        }
        if (locked && e.Key != Key.Escape) { Bump(); e.Handled = true; return; }
        switch (e.Key)
        {
            // Space pauses on its release: held, it plays at 2× instead (HandleKeyUp).
            case Key.Space:
                if (SpaceDown()) { e.Handled = true; return; }
                break;
            case Key.K or Key.MediaPlayPause:
                TogglePlay();
                break;
            case Key.Left or Key.J:
                Skip(-SkipSeconds);
                break;
            case Key.Right or Key.L:
                Skip(SkipSeconds);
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
                userMuted = !userMuted;
                player.Mute = userMuted;
                // Not player.Mute: libVLC applies it to the audio output a moment later, so
                // reading it back straight away still gives the old state ("Muted" on unmute).
                ShowHud(userMuted ? "Muted" : $"Volume {shell.Settings.Volume}%");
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
    /// mean it is held, and a playing film runs at 2× until it is let go. True for a repeat.
    /// </summary>
    bool SpaceDown()
    {
        if (!spaceDown) { spaceDown = true; spaceHeld = false; return false; }
        if (spaceHeld) return true;
        spaceHeld = true;
        if (!IsPlayingSafe) spaceHeld = false; // paused: held or tapped, its release plays
        else if (!party.CanPickSpeed) ShowHud("The leader sets the speed in a watch party", 2200);
        else
        {
            boosting = true;
            player.SetRate(2f);
            ShowHud("2× — let go of Space for normal speed", 600_000);
            Render();
        }
        return true;
    }

    public void HandleKeyUp(KeyEventArgs e)
    {
        if (e.Key != Key.Space || !spaceDown || disposed) return;
        spaceDown = false;
        e.Handled = true;
        if (boosting)
        {
            boosting = false;
            player.SetRate((float)rate);
            ShowHud($"Speed {rate}x", 900);
            Render();
        }
        else if (!spaceHeld && !locked) TogglePlay();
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
            ShowHud($"Subtitles: {FriendlySub(first.Name, first.Id)}");
        }
        else
        {
            var idx = tracks.FindIndex(t => t.Id == currentId);
            if (idx >= 0 && idx < tracks.Count - 1)
            {
                var next = tracks[idx + 1];
                SetSub(next.Id);
                ShowHud($"Subtitles: {FriendlySub(next.Name, next.Id)}");
            }
            else
            {
                SetSub(-1);
                ShowHud("Subtitles: Off");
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
            ShowHud("Subtitles: Off");
        }
        else
        {
            var first = tracks[0];
            SetSub(first.Id);
            ShowHud($"Subtitles: {FriendlySub(first.Name, first.Id)}");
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

    FrameworkElement SpeedSheet()
    {
        var list = new StackPanel { Width = 220 };
        list.Children.Add(SheetTitle("PLAYBACK SPEED"));
        foreach (var r in Rates)
            list.Children.Add(Option($"{r}×", r == rate, () => { speedOpen = false; SetSpeed(r); }, r == 1 ? "Normal" : null));
        return SheetBox(list);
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
        player.Time = to;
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
        SeekTo(current + seconds * 1000L);
        ShowHud($"{(skipSum < 0 ? "−" : "+")}{Math.Abs(skipSum)} seconds");
    }

    void StepVolume(int by) => SetVolume(shell.Settings.Volume + by);

    void SetVolume(int level)
    {
        var next = Math.Clamp(level, 0, 150);
        player.Volume = next;
        player.Mute = false;
        userMuted = false;
        ShowHud($"Volume {next}%");
        shell.ChangeSettings(shell.Settings with { Volume = next });
    }

    void ShowHud(string text, int durationMs = 1200)
    {
        hud = text;
        hudTimer.Stop();
        hudTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
        hudTimer.Start();
        Render();
    }

    void Warn(string message)
    {
        failure = message;
        failureFatal = false;
        var until = DateTime.UtcNow.AddSeconds(3);
        Render();
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        t.Tick += (_, _) => { t.Stop(); if (!failureFatal && DateTime.UtcNow >= until) { failure = null; Render(); } };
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

    void CycleScale()
    {
        scaleIdx = (scaleIdx + 1) % Scales.Length;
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
                var graphHeading = WText("DOWNLOAD VS VIDEO BITRATE · LAST 2 MIN", 10, White(0x80), FontWeights.SemiBold);
                graphHeading.Margin = new Thickness(0, 0, 0, 4);
                Row(graphHeading);
                graph.Margin = new Thickness(0, 0, 0, 2);
                Row(graph);
            }
            foreach (var index in sections)
            {
                var (section, rows) = InfoLayout[index];
                var heading = WText(section, 10, White(0x80), FontWeights.SemiBold);
                heading.Margin = new Thickness(0, grid.RowDefinitions.Count == 0 ? 0 : 10, 0, 4);
                Row(heading);
                foreach (var name in rows)
                {
                    var label = WText(name, 11, White(0x90));
                    label.Margin = new Thickness(0, 1, 16, 1);
                    var value = WText("—", 11, null, FontWeights.Medium);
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
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            // Below the top bar, above the seek bar and actions.
            Margin = new Thickness(16, 64, 16, 150),
            IsHitTestVisible = false,
            Child = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = Black(0xcc),
                Padding = new Thickness(14, 12, 14, 12),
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
            SetInfo("Fetching", s.Borrowed ? "Whole file (download)" : s.WholeFile ? "Whole file" : "Next 5 minutes");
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
    const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;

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
            window.Topmost = true;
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

    async void SearchSubs(string? typed = null)
    {
        var q = (typed ?? subQuery).Trim();
        if (q.Length == 0) q = request.MetaTitle ?? TitleText.SearchableName(request.Title);
        if (q.Length == 0 && request.Imdb is null) return;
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
            subResults = results.Take(25).ToList();
        }
        catch (Exception e)
        {
            Warn(e.Message.Contains("401") || e.Message.Contains("403") ? "SubDL rejected the key" : e.Message);
        }
        finally
        {
            subLoading = false;
            Render();
        }
    }

    async void ApplySub(Sub sub)
    {
        try
        {
            var path = await SubDL.Save(sub);
            if (!externalSubs.Any(s => s.Path == path)) externalSubs.Add(new SavedSub(path, sub.DisplayName));
            if (request.HistoryUri is not null)
                shell.SaveSubs(request.HistoryUri, request.FileIndex, externalSubs.Where(s => !s.Path.StartsWith(Paths.StreamCache, StringComparison.OrdinalIgnoreCase)).ToList());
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

    // ── Render ──────────────────────────────────────────────────────────────

    static Brush White(byte alpha = 255) => new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255));
    static Brush Black(byte alpha) => new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
    // Frozen: a shared brush then belongs to no thread.
    // The phone's and the TV's red: the played part, what is on, what is selected.
    static readonly Brush Red = Frozen(Color.FromRgb(0xe5, 0x09, 0x14));
    static readonly Brush RedLight = Frozen(Color.FromRgb(0xff, 0x5a, 0x63));
    static readonly Brush Imdb = Frozen(Color.FromRgb(0xf5, 0xc5, 0x18));
    static readonly Brush Green = Frozen(Color.FromRgb(0x46, 0xd3, 0x69));
    static readonly Brush Sheet = Frozen(Color.FromArgb(0xf2, 0x14, 0x14, 0x14));
    static Brush Frozen(Color color) { var b = new SolidColorBrush(color); b.Freeze(); return b; }

    /// <summary>Dark at the top and bottom where the controls are, the picture left clear in the middle.</summary>
    static readonly Brush Scrim = Gradient(new Point(0, 0), new Point(0, 1), (0xbf, 0), (0x26, 0.3), (0x26, 0.6), (0xd9, 1));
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

    static Icon WIcon(string kind, double size, Brush? brush = null) => new() { Kind = kind, Size = size, Foreground = brush ?? Brushes.White };

    static TextBlock WText(string text, double size, Brush? brush = null, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = brush ?? Brushes.White,
        FontWeight = weight ?? FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    Button Circle(UIElement content, double size, Action onClick, byte alpha = 0x88, string? tooltip = null)
    {
        var b = Controls.Ui.Button(content, () => { onClick(); Bump(); }, "Bare", tooltip);
        b.Width = b.Height = size;
        b.Tag = size / 2;
        b.Background = Black(alpha);
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        b.VerticalContentAlignment = VerticalAlignment.Center;
        return b;
    }

    void UpdateClock()
    {
        clockText.Text = Format.Clock(current / 1000.0);
        // Time left, as Netflix shows it — the number people actually want.
        lengthText.Text = duration > 0 ? $"-{Format.Clock(Math.Max(0, duration - current) / 1000.0)}" : "--:--";
        seek.Value = duration > 0 ? (double)current / duration : 0;
        seek.Duration = duration;
    }


    static string StageLabel(Progress? p) => p?.State switch
    {
        "Metadata" => "Reading torrent",
        "Hashing" or "Starting" => "Checking files",
        "Downloading" => "Buffering",
        _ => "Finding peers",
    };

    void Render()
    {
        if (disposed) return;
        lastSignature = Signature();
        chrome.Children.Clear();
        foreach (var live in new FrameworkElement[] { liveSwarm, liveSpeed, livePct, liveMeta, liveStage, liveUpNext, liveVolume, liveNow, liveEnds, livePauseEnds, liveDot, ring, volumeFill }) Detach(live);
        if (infoPanel.IsValueCreated) Detach(infoPanel.Value);
        overlay.Cursor = !showUi && started && player.IsPlaying ? Cursors.None : null;
        Dispatcher.BeginInvoke(UpdateLive, DispatcherPriority.Render);

        if (Preparing)
        {
            // One loading screen, the phone's: the title's own backdrop, its name, and a ring
            // that fills with libVLC's buffer once it has the stream.
            overlay.Background = Brushes.Black;
            if (request.Imdb is { Length: > 0 } imdb && ImageUrl.Load($"https://images.metahub.space/background/medium/{imdb}/img", 1280) is { } backdrop)
            {
                chrome.Children.Add(new Grid
                {
                    ClipToBounds = true,
                    // Past the edges: a blur fades out at its own border.
                    Children = { new Border { Margin = new Thickness(-24), Background = new ImageBrush(backdrop) { Stretch = Stretch.UniformToFill }, Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 14 } } },
                });
            }
            chrome.Children.Add(new Border { Background = Veil });

            var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = WText(ShownTitle, 30, null, FontWeights.Bold);
            name.TextWrapping = TextWrapping.Wrap;
            name.MaxHeight = 84;
            body.Children.Add(name);
            if (EpisodeLine is { } episode)
            {
                var line = WText(episode, 14, null, FontWeights.SemiBold);
                line.Margin = new Thickness(0, 6, 0, 0);
                body.Children.Add(line);
            }
            var status = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
            status.Children.Add(Pad(liveDot, 0, 8));
            status.Children.Add(Pad(liveStage, 0, 0));
            if (stats is not null) status.Children.Add(Pad(liveMeta, 10, 0));
            body.Children.Add(status);

            var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(56, 0, 56, 0), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
            // Before libVLC has the stream there is no buffer to count: a spinner, not an empty ring.
            UIElement gauge = started ? Pad(ring, 32, 0) : Pad((FrameworkElement)Spin(), 32, 0);
            DockPanel.SetDock(gauge, Dock.Right);
            row.Children.Add(gauge);
            row.Children.Add(body);
            chrome.Children.Add(row);
            var back = Circle(WIcon("arrow-left", 20), 40, RequestExit, 0x88, "Back");
            back.HorizontalAlignment = HorizontalAlignment.Left;
            back.VerticalAlignment = VerticalAlignment.Top;
            back.Margin = new Thickness(16);
            chrome.Children.Add(back);
            RenderFailure();
            return;
        }

        overlay.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        var waiting = buffering || stalled;

        if (pip)
        {
            // Only what a mini window needs, on hover: close, back to full, play/pause.
            if (waiting && !showUi)
            {
                chrome.Children.Add(new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Children = { Spin() } });
            }
            if (!showUi) return;
            chrome.Children.Add(new Border { Background = Black(0x60), Tag = "dim" });
            var close = Circle(WIcon("x", 16), 32, RequestExit, 0x88, "Close");
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.VerticalAlignment = VerticalAlignment.Top;
            close.Margin = new Thickness(8);
            chrome.Children.Add(close);
            var expand = Circle(WIcon("maximize", 16), 32, TogglePip, 0x88, "Back to the full player (P)");
            expand.HorizontalAlignment = HorizontalAlignment.Left;
            expand.VerticalAlignment = VerticalAlignment.Top;
            expand.Margin = new Thickness(8);
            chrome.Children.Add(expand);
            var toggle = Circle(waiting ? Spin() : WIcon(player.IsPlaying ? "pause" : "play", 22), 48, TogglePlay, 0xaa, "Play / pause (Space)");
            toggle.HorizontalAlignment = HorizontalAlignment.Center;
            toggle.VerticalAlignment = VerticalAlignment.Center;
            chrome.Children.Add(toggle);
            return;
        }

        if (showUi && locked)
        {
            var unlock = Circle(WIcon("lock", 20), 46, () => Lock(false), 0xaa, "Unlock controls");
            unlock.HorizontalAlignment = HorizontalAlignment.Left;
            unlock.VerticalAlignment = VerticalAlignment.Center;
            unlock.Margin = new Thickness(20, 0, 0, 0);
            chrome.Children.Add(unlock);
        }

        if (showUi && !locked)
        {
            // Dark at the top and bottom where the controls are, not a flat wash over the picture.
            chrome.Children.Add(new Border { Background = Scrim, Tag = "dim" });

            // Top: back, the title big with the episode under it; on the right the clock, when
            // the film ends, and how fast it is arriving. The swarm went to More.
            var top = new DockPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16) };
            var back = Circle(WIcon("arrow-left", 20), 40, RequestExit, 0x55, "Back (Esc)");
            DockPanel.SetDock(back, Dock.Left);
            top.Children.Add(back);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            liveNow.HorizontalAlignment = HorizontalAlignment.Right;
            liveEnds.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { liveNow, liveEnds } });
            if (session is not null && stats is not null)
            {
                // Fixed width: it changes every second and must not shove the clock around.
                liveSpeed.MinWidth = 58;
                right.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(14),
                    Background = Black(0x77),
                    Height = 28,
                    Padding = new Thickness(10, 0, 10, 0),
                    Margin = new Thickness(14, 0, 0, 0),
                    Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { WIcon("download", 12, White(0xb0)), Pad(liveSpeed, 5, 0) } },
                });
            }
            DockPanel.SetDock(right, Dock.Right);
            top.Children.Add(right);
            var heading = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
            heading.Children.Add(WText(ShownTitle, 18, null, FontWeights.Bold));
            if (EpisodeLine is { } episode)
            {
                // "S1:E2 · Like a Boy", as on the phone and the TV.
                var named = PlayingEp is { } pe ? titleMeta?.Episodes.FirstOrDefault(e => e.Season == pe.Season && e.Number == pe.Episode)?.Name : null;
                heading.Children.Add(WText(named is { Length: > 0 } ? $"{episode} · {named}" : episode, 12, White(0xb0)));
            }
            top.Children.Add(heading);
            chrome.Children.Add(top);

            // Centre: transport.
            var center = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            center.Children.Add(Circle(SkipGlyph("rotate-ccw"), 56, () => Skip(-SkipSeconds), 0x88, "Back 10 seconds (←)"));
            UIElement playGlyph = waiting ? Spin() : WIcon(player.IsPlaying ? "pause" : "play", 28);
            var play = Circle(playGlyph, 68, TogglePlay, 0xaa, "Play / pause (Space)");
            play.Margin = new Thickness(28, 0, 28, 0);
            center.Children.Add(play);
            center.Children.Add(Circle(SkipGlyph("rotate-cw"), 56, () => Skip(SkipSeconds), 0x88, "Forward 10 seconds (→)"));
            chrome.Children.Add(center);

            // Left edge: volume, the phone's brightness pill — a step at a time, or click the meter.
            var meter = new Border
            {
                Width = 6,
                Height = VolumeTrack,
                CornerRadius = new CornerRadius(3),
                Background = White(0x33),
                Margin = new Thickness(0, 4, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "Volume",
                Child = volumeFill,
            };
            meter.MouseLeftButtonDown += (_, e) =>
            {
                SetVolume((int)Math.Round((1 - e.GetPosition(meter).Y / VolumeTrack) * 150));
                Bump();
                e.Handled = true;
            };
            var speaker = WIcon(userMuted ? "volume-x" : "volume", 14);
            speaker.HorizontalAlignment = HorizontalAlignment.Center;
            var rail = new Border
            {
                Width = 48,
                CornerRadius = new CornerRadius(24),
                Background = new SolidColorBrush(Color.FromArgb(0xb3, 0x0b, 0x0e, 0x14)),
                BorderBrush = White(0x2e),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(0, 4, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(20, 0, 0, 0),
                Child = new StackPanel
                {
                    Children =
                    {
                        RailButton("plus", () => StepVolume(5), "Louder (↑)"),
                        meter,
                        new StackPanel { Margin = new Thickness(0, 8, 0, 2), Children = { speaker, Centered(liveVolume) } },
                        RailButton("minus", () => StepVolume(-5), "Quieter (↓)"),
                    },
                },
            };
            chrome.Children.Add(rail);

            // Bottom: the time so far, the red bar and the time left; under it the short Netflix row.
            var bottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 16, 10) };
            var seekRow = new DockPanel();
            DockPanel.SetDock(clockText, Dock.Left);
            DockPanel.SetDock(lengthText, Dock.Right);
            Detach(clockText);
            Detach(lengthText);
            Detach(seek);
            seekRow.Children.Add(clockText);
            seekRow.Children.Add(lengthText);
            seek.Margin = new Thickness(10, 0, 10, 0);
            seekRow.Children.Add(seek);
            bottom.Children.Add(seekRow);
            UpdateClock();

            // What you reach for while watching, and nothing else; the rest waits in More.
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            actions.Children.Add(Action("fast-forward", $"Speed ({rate}x)", rate != 1 || speedOpen, () =>
            {
                if (!party.CanPickSpeed) { ShowHud("The leader sets the speed in a watch party", 2200); return; }
                var open = !speedOpen;
                CloseSheets();
                speedOpen = open;
                Render();
            }));
            actions.Children.Add(Action("lock", "Lock", false, () => Lock(true)));
            actions.Children.Add(Action("subtitles", "Audio & Subtitles", player.Spu >= 0 || picking, () =>
            {
                var open = !picking;
                CloseSheets();
                picking = open;
                Render();
            }));
            if (series is not null) actions.Children.Add(Action("list", "Episodes", episodesOpen, () =>
            {
                var open = !episodesOpen;
                CloseSheets();
                episodesOpen = open;
                seriesSeason = null;
                Render();
            }));
            if (request.Next is not null) actions.Children.Add(Action("skip-forward", "Next Episode", false, PlayNext));
            if (Party.Enabled && shell.Settings.PartyOn && !KidsMode.On) actions.Children.Add(Action("users", PartyLabel, partyOpen || Party.Room is not null, OpenParty));
            // Another release of what is playing, from where it is — as on the phone; not a guest's, who follows the leader.
            if (request.ChangeStream is not null && !party.Guest) actions.Children.Add(Action("layers", "Change stream", sourcesOpen, OpenSources));
            actions.Children.Add(Action("more-horizontal", "More", more, () =>
            {
                var open = !more;
                CloseSheets();
                more = open;
                Render();
            }));
            actions.Children.Add(Action(fullscreen ? "minimize" : "maximize", fullscreen ? "Exit full screen" : "Full screen", false, ToggleFullscreen));
            bottom.Children.Add(actions);
            chrome.Children.Add(bottom);
        }

        // Stays up with the controls hidden, like VLC's statistics window; clicks go through it.
        if (showInfo) chrome.Children.Add(infoPanel.Value);

        if (picking) chrome.Children.Add(TrackSheet());
        if (more) chrome.Children.Add(MoreSheet());
        if (speedOpen) chrome.Children.Add(SpeedSheet());
        if (episodesOpen && series is not null) chrome.Children.Add(EpisodeSheet());
        if (sourcesOpen) chrome.Children.Add(SourceSheet());
        if (searchingSubs) chrome.Children.Add(SearchSheet());
        // The party's sheet; with no party, the one offering to start one — unless the party was just left, then it shuts.
        if (partyOpen && Party.Room is not null) { partyWasRoom = true; chrome.Children.Add(PartySheet()); }
        else if (partyOpen && !partyWasRoom) chrome.Children.Add(StartPartySheet());
        else { partyOpen = false; partyWasRoom = false; }
        if (PauseCard)
        {
            pauseCardAt ??= DateTime.UtcNow;
            chrome.Children.Add(PauseCardView());
        }
        else pauseCardAt = null;

        if (waiting && !showUi)
        {
            var box = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            box.Children.Add(Spin());
            var label = WText("Buffering", 12, White(0xd0));
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new Thickness(0, 8, 0, 0);
            box.Children.Add(label);
            if (stats is not null)
            {
                liveMeta.HorizontalAlignment = HorizontalAlignment.Center;
                liveMeta.Margin = new Thickness(0);
                box.Children.Add(liveMeta);
            }
            chrome.Children.Add(box);
        }

        if (hud is not null)
        {
            chrome.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(18),
                Background = Black(0xcc),
                Padding = new Thickness(16, 9, 16, 9),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 76, 0, 0),
                IsHitTestVisible = false,
                Child = WText(hud, 14, null, FontWeights.Medium),
            });
        }

        if (SkipIntroVisible) chrome.Children.Add(SkipIntroButton());
        if (UpNextVisible) chrome.Children.Add(UpNextCard());
        PartyCards();
        RenderFailure();
    }

    void RenderFailure()
    {
        if (failure is null) return;
        var banner = new Border
        {
            CornerRadius = new CornerRadius(17),
            Background = failureFatal ? new SolidColorBrush(Color.FromRgb(0xd0, 0x48, 0x3c)) : Black(0xcc),
            Padding = new Thickness(16, 8, 16, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 24, 0, 0),
            Child = WText(failure, 12),
        };
        chrome.Children.Add(banner);
    }

    static FrameworkElement Pad(FrameworkElement e, double left, double right)
    {
        Detach(e);
        e.Margin = new Thickness(left, 0, right, 0);
        e.VerticalAlignment = VerticalAlignment.Center;
        return e;
    }

    static FrameworkElement Centered(FrameworkElement e)
    {
        Detach(e);
        e.HorizontalAlignment = HorizontalAlignment.Center;
        return e;
    }

    static void Detach(FrameworkElement? e)
    {
        if (e is null) return;
        if (e.Parent is Panel p) p.Children.Remove(e);
        else if (e.Parent is Decorator d) d.Child = null;
        else if (e.Parent is ContentControl cc) cc.Content = null;
    }

    static UIElement Spin()
    {
        var s = Controls.Ui.Spinner(24);
        ((Control)s).Foreground = Brushes.White;
        return s;
    }

    static UIElement SkipGlyph(string kind) => new Grid
    {
        Children =
        {
            WIcon(kind, 24),
            new TextBlock { Text = SkipSeconds.ToString(), Foreground = Brushes.White, FontSize = 8, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) },
        },
    };

    Button RailButton(string icon, Action onClick, string tooltip)
    {
        var b = Controls.Ui.Button(WIcon(icon, 18), () => { onClick(); Bump(); }, "Bare", tooltip);
        b.Width = 44;
        b.Height = 44;
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        b.VerticalContentAlignment = VerticalAlignment.Center;
        return b;
    }

    /// <summary>One button of the bottom row: icon beside its label, as Netflix lays it out.</summary>
    Button Action(string icon, string label, bool on, Action onClick)
    {
        // Icons only, as on the phone: the name is the tooltip.
        var glyph = WIcon(icon, 22, on ? RedLight : Brushes.White);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var b = Controls.Ui.Button(glyph, () => { onClick(); Bump(); }, "Bare", label);
        b.Padding = new Thickness(12);
        b.Margin = new Thickness(6, 0, 6, 0);
        b.Tag = 8;
        return b;
    }

    /// <summary>One line of the More sheet: glyph, name, and the current setting on the right.</summary>
    Button MoreRow(string icon, string label, string? value, bool on, Action onClick)
    {
        var dock = new DockPanel();
        var glyph = WIcon(icon, 18, on ? RedLight : Brushes.White);
        glyph.Margin = new Thickness(0, 0, 14, 0);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(glyph, Dock.Left);
        dock.Children.Add(glyph);
        if (value is not null)
        {
            var shown = WText(value, 12, on ? RedLight : White(0x90));
            shown.VerticalAlignment = VerticalAlignment.Center;
            shown.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(shown, Dock.Right);
            dock.Children.Add(shown);
        }
        var name = WText(label, 13);
        name.VerticalAlignment = VerticalAlignment.Center;
        dock.Children.Add(name);
        var b = Controls.Ui.Button(dock, () => { onClick(); Bump(); }, "Bare", label);
        b.Padding = new Thickness(16, 11, 16, 11);
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.Tag = 8;
        return b;
    }

    /// <summary>Above the bottom row, at the right — where the phone's sheets and Netflix's panels sit.</summary>
    static Border SheetBox(UIElement content) => new()
    {
        CornerRadius = new CornerRadius(14),
        Background = Sheet,
        Padding = new Thickness(6),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 68, 16, 96),
        Child = content,
    };

    FrameworkElement MoreSheet()
    {
        var list = new StackPanel { Width = 300 };
        // The swarm, which used to crowd the top bar.
        if (session is not null && stats is not null)
        {
            liveMeta.HorizontalAlignment = HorizontalAlignment.Left;
            liveMeta.Margin = new Thickness(16, 8, 16, 6);
            list.Children.Add(liveMeta);
        }
        list.Children.Add(MoreRow("maximize", "Picture", Scales[scaleIdx].Label, scaleIdx != 0, CycleScale));
        list.Children.Add(MoreRow("search", "Find subtitles", null, false, () =>
        {
            CloseSheets();
            searchingSubs = true;
            subQuery = request.MetaTitle ?? TitleText.SearchableName(request.Title);
            subResults = new();
            SearchSubs(subQuery);
            Render();
        }));
        if (session is not null && !session.Borrowed)
            list.Children.Add(MoreRow(session.WholeFile ? "hard-drive" : "clock", "Download", session.WholeFile ? "Whole file" : "Next 5 min", session.WholeFile, ToggleWholeFile));
        if (session is not null) list.Children.Add(MoreRow("download", "Save a copy", null, false, SaveCopy));
        list.Children.Add(MoreRow("pip", "Mini player", null, false, () => { more = false; TogglePip(); }));
        list.Children.Add(MoreRow("info", "Stats for nerds", showInfo ? "On" : "Off", showInfo, ToggleInfo));
        list.Children.Add(MoreRow("clock", "Sleep timer", SleepLabel, sleepIdx != 0, CycleSleep));
        list.Children.Add(MoreRow("type", "Keyboard shortcuts", "H", false, ShowShortcutsHelp));
        return SheetBox(new ScrollViewer { MaxHeight = Math.Max(160, ActualHeight / ControlsScale - 200), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });
    }

    /// <summary>
    /// Paused with the controls away: what you are watching, where you are in it and how much
    /// is left — the reason to glance at a paused screen. Clicks go through to the picture.
    /// </summary>
    FrameworkElement PauseCardView()
    {
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(64, 0, 64, 0), MaxWidth = 640 };
        body.Children.Add(WText("You're watching", 14, White(0xa0)));
        if (logo is not null)
        {
            // The title's own logo, as the TV draws it; its name only when there is none.
            body.Children.Add(new Image { Source = logo, MaxHeight = 90, MaxWidth = 460, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) });
        }
        else
        {
            var name = WText(ShownTitle, 34, null, FontWeights.Bold);
            name.TextWrapping = TextWrapping.Wrap;
            name.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(name);
        }
        var at = PlayingEp;
        var ep = at is { } a ? titleMeta?.Episodes.FirstOrDefault(e => e.Season == a.Season && e.Number == a.Episode) : null;
        if (EpisodeLine is { } episode)
        {
            var line = WText(ep is { Name.Length: > 0 } ? $"{episode}  “{ep.Name}”" : episode, 15, null, FontWeights.SemiBold);
            line.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(line);
        }
        if (titleMeta is { } t)
        {
            // The TV's facts row: the IMDb badge, then year • runtime • genres.
            var facts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            if (t.Rating is { Length: > 0 } rating)
            {
                facts.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(3),
                    Background = Imdb,
                    Padding = new Thickness(5, 0, 5, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = WText("IMDb", 11, Brushes.Black, FontWeights.Black),
                });
                facts.Children.Add(Pad(WText(rating, 13, null, FontWeights.SemiBold), 6, 14));
            }
            var rest = new[] { t.Year is { Length: > 9 } y ? y[..9] : t.Year, t.Runtime }.Concat(t.Genres.Take(3)).Where(s => !string.IsNullOrEmpty(s));
            facts.Children.Add(WText(string.Join("  •  ", rest), 13, White(0xd8)));
            body.Children.Add(facts);
        }
        if ((ep?.Overview ?? titleMeta?.Plot) is { Length: > 0 } plot)
        {
            var text = WText(plot, 14, White(0xcc));
            text.TextWrapping = TextWrapping.Wrap;
            text.MaxWidth = 560;
            text.MaxHeight = 14 * 1.4 * 4;
            text.HorizontalAlignment = HorizontalAlignment.Left;
            text.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(text);
        }
        if (duration > 0)
        {
            const double width = 360;
            var ratio = Math.Clamp((double)current / duration, 0, 1);
            body.Children.Add(new Grid
            {
                Width = width,
                Height = 4,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 22, 0, 0),
                Children =
                {
                    new Border { CornerRadius = new CornerRadius(2), Background = White(0x40) },
                    new Border { CornerRadius = new CornerRadius(2), Background = Red, Width = width * ratio, HorizontalAlignment = HorizontalAlignment.Left },
                },
            });
            var times = new DockPanel { Width = width, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            var left = WText(TimeLeft(duration - current), 13, White(0xa0));
            DockPanel.SetDock(left, Dock.Right);
            times.Children.Add(left);
            times.Children.Add(WText($"{Format.Clock(current / 1000.0)} of {Format.Clock(duration / 1000.0)}", 13, null, FontWeights.SemiBold));
            body.Children.Add(times);
            livePauseEnds.HorizontalAlignment = HorizontalAlignment.Left;
            livePauseEnds.Margin = new Thickness(0, 2, 0, 0);
            body.Children.Add(livePauseEnds);
        }
        var paused = WText("PAUSED", 12, White(0x90), FontWeights.SemiBold);
        paused.Margin = new Thickness(0, 22, 0, 0);
        body.Children.Add(paused);
        var card = new Grid { Background = PauseVeil, IsHitTestVisible = false, Children = { body } };
        // Fades up over 700ms, as the TV's does; Render() rebuilds the card, so pick up where the fade is.
        var shown = (DateTime.UtcNow - (pauseCardAt ?? DateTime.UtcNow)).TotalMilliseconds;
        if (shown < 700) card.BeginAnimation(OpacityProperty, new DoubleAnimation(shown / 700, 1, TimeSpan.FromMilliseconds(700 - shown)));
        return card;
    }

    /// <summary>Coarse "how much is left" — "1h 07m left", "23m left".</summary>
    static string TimeLeft(long ms)
    {
        var m = Math.Max(0, (int)Math.Round(ms / 60000.0));
        return m >= 60 ? $"{m / 60}h {m % 60:00}m left" : $"{m}m left";
    }

    FrameworkElement Option(string label, bool active, Action onClick, string? note = null)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { WText(label, 12) } };
        if (note is not null) text.Children.Add(WText(note, 10, White(0x90)));
        var dock = new DockPanel();
        if (active)
        {
            var check = WIcon("check", 16);
            DockPanel.SetDock(check, Dock.Right);
            dock.Children.Add(check);
        }
        dock.Children.Add(text);
        var b = Controls.Ui.Button(dock, () => { onClick(); Bump(); }, "Bare", label);
        b.Padding = new Thickness(10, 9, 10, 9);
        b.Tag = 8;
        b.Background = active ? Red : Brushes.Transparent;
        return b;
    }

    /// <summary>Audio on the left, subtitles on the right, in one panel — Netflix's Audio &amp; Subtitles.</summary>
    FrameworkElement TrackSheet() => SheetBox(new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Children =
        {
            new ScrollViewer { MaxHeight = Math.Max(160, ActualHeight / ControlsScale - 200), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = AudioList() },
            new Border { Width = 1, Background = White(0x1a), Margin = new Thickness(6, 8, 6, 8) },
            new ScrollViewer { MaxHeight = Math.Max(160, ActualHeight / ControlsScale - 200), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = SubtitleList() },
        },
    });

    StackPanel AudioList()
    {
        var panel = new StackPanel { Width = 240 };
        panel.Children.Add(SheetTitle("AUDIO"));
        var audio = player.AudioTrackDescription.Where(t => t.Id >= 0).ToList();
        if (audio.Count == 0)
        {
            var none = WText("No audio tracks detected", 12, White(0x70));
            none.Margin = new Thickness(10, 8, 10, 8);
            panel.Children.Add(none);
        }
        else
        {
            foreach (var t in audio)
            {
                var id = t.Id;
                var label = string.IsNullOrWhiteSpace(t.Name) ? $"Audio Track {id}" : t.Name;
                panel.Children.Add(Option(label, player.AudioTrack == id, () =>
                {
                    // Stays open: the subtitles beside it are often the next thing changed.
                    SetAudio(id);
                    ShowHud($"Audio: {label}");
                    Render();
                }));
            }
        }
        return panel;
    }

    StackPanel SubtitleList()
    {
        var subs = new StackPanel { Width = 280 };
        subs.Children.Add(SheetTitle("SUBTITLES"));
        subs.Children.Add(Option("Off", player.Spu < 0, () => { SetSub(-1); picking = false; ShowHud("Subtitles: Off"); Render(); }));
        var tracks = player.SpuDescription.Where(t => t.Id >= 0).ToList();
        foreach (var t in tracks)
        {
            var id = t.Id;
            var label = FriendlySub(t.Name, id);
            subs.Children.Add(Option(label, player.Spu == id, () => { SetSub(id); picking = false; ShowHud($"Subtitles: {label}"); Render(); }));
        }
        if (tracks.Count == 0)
        {
            var none = WText("No subtitles found. Use More → Find subtitles to search online.", 12, White(0x70));
            none.TextWrapping = TextWrapping.Wrap;
            none.Margin = new Thickness(10, 8, 10, 8);
            subs.Children.Add(none);
        }
        subs.Children.Add(SizeRow());
        subs.Children.Add(TimingRows());
        return subs;
    }

    /// <summary>Text size, as the phone's and the TV's Audio &amp; Subtitles panel has it: smaller, the size, bigger.</summary>
    FrameworkElement SizeRow()
    {
        var size = shell.Settings.SubSize;
        FrameworkElement Step(string glyph, int step, string tip)
        {
            var at = Array.FindIndex(AppSettings.SubSizes, s => s.Key == size) + step;
            var b = Controls.Ui.Button(WIcon(glyph, 16), () => { ResizeSubs(step); Bump(); }, "Bare", tip);
            b.Padding = new Thickness(8);
            b.Tag = 8;
            b.Opacity = at >= 0 && at < AppSettings.SubSizes.Length ? 1 : 0.35;
            return b;
        }
        var row = new DockPanel { Margin = new Thickness(10, 10, 4, 4) };
        var name = WText(SizeName(size), 12);
        name.Width = 56;
        name.TextAlignment = TextAlignment.Center;
        name.VerticalAlignment = VerticalAlignment.Center;
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Children = { Step("minus", -1, "Smaller subtitles"), name, Step("plus", 1, "Bigger subtitles") } };
        DockPanel.SetDock(steps, Dock.Right);
        row.Children.Add(steps);
        var label = WText("Size", 12, White(0x90));
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        return new StackPanel { Children = { new Border { Height = 1, Background = White(0x1a), Margin = new Thickness(6, 8, 6, 0) }, row } };
    }

    string FriendlySub(string? raw, int id)
    {
        if (slaveTrackLabels.TryGetValue(id, out var custom) && !string.IsNullOrWhiteSpace(custom))
            return custom;
        var name = (raw ?? "").Trim();
        var external = externalSubs.FirstOrDefault(s => name.Contains(Path.GetFileNameWithoutExtension(s.Path), StringComparison.OrdinalIgnoreCase));
        if (external is not null) return external.Label;
        return name.Length == 0 || (name.StartsWith("Track", StringComparison.OrdinalIgnoreCase) && name.Length < 9) ? $"Subtitle {id}" : name;
    }

    static TextBlock SheetTitle(string text) => new()
    {
        Text = text,
        FontSize = 11,
        FontWeight = FontWeights.Medium,
        Foreground = White(0x70),
        Margin = new Thickness(10, 6, 10, 4),
    };

    TextBox? subBox;
    void OnSubText(object sender, TextChangedEventArgs e) => subQuery = subBox?.Text ?? "";

    FrameworkElement SearchSheet()
    {
        var panel = new StackPanel { Width = 420 };
        panel.Children.Add(SheetTitle("FIND SUBTITLES"));

        Detach(subBox);
        subBox ??= new TextBox
        {
            Style = (Style)FindResource("Field"),
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            Tag = "Search by title…",
            FontSize = 13,
        };
        subBox.Text = subQuery;
        // Kept as it is typed: the sheet drawn again by anything put the old words back.
        subBox.TextChanged -= OnSubText;
        subBox.TextChanged += OnSubText;
        subBox.KeyDown -= OnSubKey;
        subBox.KeyDown += OnSubKey;
        var field = new Border { Background = White(0x14), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 0, 10, 0), Height = 36, Child = subBox };
        var go = Controls.Ui.Button(subLoading ? Spin() : WIcon("search", 16), () => { subQuery = subBox.Text; SearchSubs(subBox.Text); }, "Bare", "Search");
        go.Width = go.Height = 36;
        go.Tag = 8;
        go.Background = Red;
        go.HorizontalContentAlignment = HorizontalAlignment.Center;
        go.VerticalContentAlignment = VerticalAlignment.Center;
        go.Margin = new Thickness(8, 0, 0, 0);
        var row = new DockPanel { Margin = new Thickness(4, 4, 4, 6) };
        DockPanel.SetDock(go, Dock.Right);
        row.Children.Add(go);
        row.Children.Add(field);
        panel.Children.Add(row);

        // The language to look in: kept for the next film, and a new pick looks again.
        var langMenu = new ContextMenu();
        foreach (var l in Lang.All)
        {
            var item = new MenuItem { Header = l.Name, IsChecked = l.Code == shell.Settings.SubLang };
            var code = l.Code;
            item.Click += (_, _) =>
            {
                shell.ChangeSettings(shell.Settings with { SubLang = code });
                SearchSubs(subBox?.Text);
            };
            langMenu.Items.Add(item);
        }
        Button langButton = null!;
        langButton = Controls.Ui.Button(
            new StackPanel { Orientation = Orientation.Horizontal, Children = { WIcon("languages", 14, White(0xb0)), new TextBlock { Text = "Language: " + (Lang.All.FirstOrDefault(l => l.Code == shell.Settings.SubLang)?.Name ?? shell.Settings.SubLang), Foreground = White(0xb0), FontSize = 12, Margin = new Thickness(8, 0, 0, 0) } } },
            () => { langMenu.PlacementTarget = langButton; langMenu.IsOpen = true; }, "Bare", "Subtitle language");
        langButton.Padding = new Thickness(10, 7, 10, 7);
        langButton.Tag = 8;
        langButton.Margin = new Thickness(0, 0, 0, 4);
        langButton.ContextMenu = langMenu;
        panel.Children.Add(langButton);

        if (subResults.Count > 0)
        {
            var list = new StackPanel();
            foreach (var r in subResults)
            {
                var captured = r;
                var meta = string.Join(" · ", new[] { r.Language.Length > 0 ? r.Language : "EN", "SRT", r.Season is null ? null : $"S{r.Season}", r.Episode is null ? null : $"E{r.Episode}" }.Where(s => s is not null));
                var dock = new DockPanel();
                var dl = WIcon("download", 14, White(0x80));
                DockPanel.SetDock(dl, Dock.Right);
                dock.Children.Add(dl);
                dock.Children.Add(new StackPanel { Children = { WText(r.DisplayName, 12), WText(meta, 10, White(0x60)) } });
                var b = Controls.Ui.Button(dock, () => ApplySub(captured), "Bare", r.DisplayName);
                b.Padding = new Thickness(10, 9, 10, 9);
                b.Tag = 8;
                list.Children.Add(b);
            }
            panel.Children.Add(new ScrollViewer { MaxHeight = Math.Max(120, ActualHeight - 260), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });
        }
        else
        {
            UIElement empty = subLoading ? Centered((FrameworkElement)Spin()) : Centered(WText(subQuery.Length > 0 || request.Imdb is not null ? "No subtitles found" : "Enter a search term and press Search", 12, White(0x60)));
            ((FrameworkElement)empty).Margin = new Thickness(0, 20, 0, 20);
            panel.Children.Add(empty);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = Black(0xdd),
            Padding = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 68, 16, 0),
            Child = panel,
        };
    }

    void OnSubKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || subBox is null) return;
        subQuery = subBox.Text;
        SearchSubs(subBox.Text);
        e.Handled = true;
    }

    /// <summary>Skip intro, bottom-right, where Up next sits later.</summary>
    FrameworkElement SkipIntroButton()
    {
        var ink = new SolidColorBrush(Color.FromRgb(0x0b, 0x0e, 0x14));
        var skip = Controls.Ui.Button(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { WIcon("chevrons-right", 16, ink), Pad(WText("Skip intro", 14, ink, FontWeights.Bold), 8, 0) },
        }, SkipIntro, "Bare");
        skip.Background = Brushes.White;
        skip.Tag = 8;
        skip.Padding = new Thickness(18, 10, 18, 10);
        skip.HorizontalAlignment = HorizontalAlignment.Right;
        skip.VerticalAlignment = VerticalAlignment.Bottom;
        skip.Margin = new Thickness(0, 0, 16, showUi ? 110 : 24);
        return skip;
    }

    void SkipIntro()
    {
        if (intro is not { } i) return;
        SeekTo((long)(i.End * 1000));
        Render();
    }

    FrameworkElement UpNextCard()
    {
        var next = request.Next!.Value;
        var cancel = Controls.Ui.Button(WText("Cancel", 12, White(0xa0), FontWeights.Medium), () => { dismissedNext = true; Render(); }, "Bare");
        cancel.Padding = new Thickness(8);
        var play = Controls.Ui.Button(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { WIcon("play", 14, new SolidColorBrush(Color.FromRgb(0x0b, 0x0e, 0x14))), Pad(WText("Play", 13, new SolidColorBrush(Color.FromRgb(0x0b, 0x0e, 0x14)), FontWeights.SemiBold), 6, 0) },
        }, PlayNext, "Bare");
        play.Background = Brushes.White;
        play.Tag = 999;
        play.Padding = new Thickness(14, 8, 14, 8);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 280, Children = { liveUpNext, WText(next.Name, 13, null, FontWeights.Medium) } };
        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0xe6, 0x0b, 0x0e, 0x14)),
            Padding = new Thickness(14, 8, 8, 8),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 16, showUi ? 110 : 24),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, Pad(cancel, 12, 4), play } },
        };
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
        if (!carrySleep) sleepIdx = 0;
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
        if (Window.GetWindow(overlay) is { } controls && controls != Window.GetWindow(this)) controls.Hide();
        // The video window keeps its player until CloseCore has stopped libVLC: see there.
    }
}

/// <summary>The thin scrubber: click anywhere on the track, or drag the head.</summary>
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

/// <summary>
/// The loading screen's ring: it fills red with the buffer, the percentage inside it. Until libVLC has
/// anything to report — the whole wait for a stream's first pieces, when its read is parked on the engine —
/// it spins with no number: it sat at a still 0% and then the film began.
/// </summary>
public sealed class Ring : FrameworkElement
{
    readonly RotateTransform spin = new(0, Size / 2, Size / 2);
    bool spinning;

    void Spin(bool on)
    {
        if (on == spinning) return;
        spinning = on;
        if (on) spin.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        else
        {
            spin.BeginAnimation(RotateTransform.AngleProperty, null);
            spin.Angle = 0;
        }
    }

    const double Size = 64, Radius = 26;
    static readonly Pen TrackPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)), 5));
    static readonly Pen ArcPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xe5, 0x09, 0x14)), 5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static readonly Typeface Face = new(Ui.Sans, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    double percent;

    public double Percent
    {
        get => percent;
        set
        {
            var next = Math.Clamp(value, 0, 100);
            if (Math.Abs(next - percent) < 0.5) return;
            percent = next;
            Spin(percent < 1);
            InvalidateVisual();
        }
    }

    public Ring()
    {
        Width = Height = Size;
        RenderTransform = spin;
        Spin(true);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var c = new Point(Size / 2, Size / 2);
        dc.DrawEllipse(null, TrackPen, c, Radius, Radius);
        var p = percent / 100;
        if (percent < 1)
        {
            // Waiting, with nothing to count yet: a quarter of the ring, turned by the spin.
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(new Point(c.X, c.Y - Radius), false, false);
                g.ArcTo(new Point(c.X + Radius, c.Y), new Size(Radius, Radius), 0, false, SweepDirection.Clockwise, true, false);
            }
            arc.Freeze();
            dc.DrawGeometry(null, ArcPen, arc);
            return;
        }
        if (p >= 0.999)
        {
            dc.DrawEllipse(null, ArcPen, c, Radius, Radius);
        }
        else if (p > 0)
        {
            // Clockwise from twelve o'clock.
            var a = p * 2 * Math.PI;
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(new Point(c.X, c.Y - Radius), false, false);
                g.ArcTo(new Point(c.X + Radius * Math.Sin(a), c.Y - Radius * Math.Cos(a)), new Size(Radius, Radius), 0, a > Math.PI, SweepDirection.Clockwise, true, false);
            }
            arc.Freeze();
            dc.DrawGeometry(null, ArcPen, arc);
        }
        var text = new FormattedText($"{Math.Round(percent)}%", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Face, 13, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point(c.X - text.Width / 2, c.Y - text.Height / 2));
    }
}

public sealed class SeekBar : FrameworkElement
{
    public event Action<double>? Scrub;
    public event Action<double>? Commit;

    double value;
    double? dragging;
    double? hover;

    /// <summary>In ms, for the time shown over the hovered spot.</summary>
    public long Duration { get; set; }

    public double Value
    {
        get => value;
        set
        {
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
        Height = 36;
        Cursor = Cursors.Hand;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var y = ActualHeight / 2;
        var pct = Math.Clamp(dragging ?? value, 0, 1);
        // The phone's and the TV's bar: 4px, the played part red, what is on disk lighter.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight));
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)), null, new Rect(0, y - 2, w, 4), 2, 2);
        var white = new SolidColorBrush(Color.FromArgb(0x70, 255, 255, 255));
        foreach (var (from, to) in downloaded)
            dc.DrawRectangle(white, null, new Rect(w * from, y - 2, Math.Max(1, w * (to - from)), 4));
        var at = dragging ?? (IsMouseOver ? hover : null);
        // Hovering ahead of the playhead lights the stretch up to the mouse, as YouTube does.
        if (dragging is null && at is double ahead && ahead > pct)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x60, 255, 255, 255)), null, new Rect(w * pct, y - 2, w * (ahead - pct), 4));
        var red = new SolidColorBrush(Color.FromRgb(0xe5, 0x09, 0x14));
        dc.DrawRoundedRectangle(red, null, new Rect(0, y - 2, w * pct, 4), 2, 2);
        // The knob swells under the mouse, with a soft red halo while held — the TV's knob.
        var held = IsMouseOver || dragging is not null;
        if (held) dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x55, 0xe5, 0x09, 0x14)), null, new Point(w * pct, y), 13, 13);
        dc.DrawEllipse(red, null, new Point(w * pct, y), held ? 9 : 7, held ? 9 : 7);
        if (at is double r && Duration > 0) DrawPeek(dc, r, w, y);
    }

    /// <summary>Above the bar, over the video: the time at that spot.</summary>
    void DrawPeek(DrawingContext dc, double r, double w, double y)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var time = new FormattedText(Format.Clock(r * Duration / 1000.0), System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.White, dpi);
        var shade = new SolidColorBrush(Color.FromArgb(0xc0, 0, 0, 0));
        var x = w * r;
        var pill = new Rect(0, y - 12 - time.Height - 4, time.Width + 12, time.Height + 4);
        pill.X = Math.Clamp(x - pill.Width / 2, 0, Math.Max(0, w - pill.Width));
        dc.DrawRoundedRectangle(shade, null, pill, 4, 4);
        dc.DrawText(time, new Point(pill.X + 6, pill.Y + 2));
    }

    // The peek is drawn outside the bar; only the bar itself takes the mouse.
    protected override HitTestResult? HitTestCore(PointHitTestParameters p) =>
        new Rect(RenderSize).Contains(p.HitPoint) ? new PointHitTestResult(this, p.HitPoint) : null;

    double RatioAt(MouseEventArgs e) => ActualWidth > 0 ? Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1) : 0;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        dragging = RatioAt(e);
        Scrub?.Invoke(dragging.Value);
        InvalidateVisual();
        e.Handled = true;
    }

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
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        hover = null;
        InvalidateVisual();
    }
}
