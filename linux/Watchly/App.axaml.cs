using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Watchly.Core;

namespace Watchly;

/// <summary>windows/Watchly/App.xaml.cs: one Watchly per user, links handed to it over a pipe, theme and words before the window.</summary>
public partial class App : Application
{
    public static string[] Args = Array.Empty<string>();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        I18n.Device = DeviceLanguage;
        Mac.AppMenu(this);
    }

    /// <summary>"de" for LANG=de_DE.UTF-8. A Mac app isn't given LANG; its list of languages is asked for instead.</summary>
    static string DeviceLanguage()
    {
        if (OperatingSystem.IsMacOS())
            try
            {
                using var ask = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/defaults", "read -g AppleLanguages") { RedirectStandardOutput = true })!;
                return System.Text.RegularExpressions.Regex.Match(ask.StandardOutput.ReadToEnd(), "[a-z]{2,3}").Value;
            }
            catch (Exception e) { Log.Warn("app", $"device language: {e.Message}"); }
        var said = new[] { "LC_ALL", "LC_MESSAGES", "LANG" }.Select(Environment.GetEnvironmentVariable).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        return (said ?? "").Split('_', '.', '-', '@')[0].ToLowerInvariant();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        Log.Info("app", $"Watchly {typeof(App).Assembly.GetName().Version} for {(OperatingSystem.IsMacOS() ? "Mac" : "Linux")} starting up (pid {Environment.ProcessId}, log {Log.FilePath})");
        var settings = AppSettings.Load();
        Theme.Apply(settings.ThemeMode);
        Theme.SetAmoled(settings.Amoled);
        Theme.SetAccent(settings.Accent);
        Theme.SetTint(settings.TintPages);
        // The words, before the first window: every TextBlock is translated as it is given its text.
        I18n.Use(settings.Language ?? "");
        Controls.Words.Start();

        Dispatcher.UIThread.UnhandledException += (_, args) =>
        {
            Log.Error("app", "Unhandled exception", args.Exception);
            MainWindow.Shell?.Toast(args.Exception.GetBaseException().Message, true);
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("app", "Unobserved task exception", args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("app", "Fatal: the app is closing", args.ExceptionObject as Exception);

        if (Args.Contains("--smoke"))
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            Dispatcher.UIThread.Post(() => desktop.Shutdown(Smoke.Run()), DispatcherPriority.Background);
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var shots = Array.IndexOf(Args, "--shots");
        // Screenshot runs are for a throwaway box (CI, a container): they take the terms as read to reach the screens.
        if (shots >= 0)
        {
            Store.Save("legal-accepted", Legal.Updated);
            if (Profiles.Load().Count == 0) Store.Save("last-profile", Profiles.Add("Me", Profiles.Colours[0], "").Id);
            WhatsNew.Seen(); // it would lie over every screen
        }
        var window = new MainWindow(Args.FirstOrDefault(Opens));
        desktop.MainWindow = window;
        Mac.Menus(window, window);
        if (shots >= 0) window.Opened += async (_, _) => await Shots(window, Args.ElementAtOrDefault(shots + 1) ?? ".", desktop);
        desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
        desktop.Exit += (_, _) => Log.Close();
        Listen(window);
        // A Mac hands links and .torrent files over as events, never as arguments.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activation) activation.Activated += (_, e) =>
        {
            var link = e switch
            {
                ProtocolActivatedEventArgs p => p.Uri.OriginalString,
                FileActivatedEventArgs f => f.Files.Select(x => x.Path.LocalPath).FirstOrDefault(),
                _ => null,
            };
            if (link is { Length: < 8192 } && Opens(link)) window.Incoming(link);
        };
        window.Opened += (_, _) => Views.PlayerView.Warm();
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>`--shots dir [film]`: every tab and a title page, rendered to PNGs once real data has had time to load; then the film plays, in a window and fullscreen.</summary>
    static async Task Shots(MainWindow w, string dir, IClassicDesktopStyleApplicationLifetime desktop)
    {
        Directory.CreateDirectory(dir);
        async Task Snap(string name)
        {
            await Task.Delay(name.StartsWith("set-") ? 2500 : 7000);
            using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height));
            bmp.Render(w);
            bmp.Save(Path.Combine(dir, name + ".png"));
            // That one leaves out blur and shadow: the Mac's own picture of its screen has them.
            if (!OperatingSystem.IsMacOS()) return;
            Directory.CreateDirectory(Path.Combine(dir, "screen"));
            using var take = System.Diagnostics.Process.Start("/usr/sbin/screencapture", new[] { "-x", Path.Combine(dir, "screen", name + ".png") });
            await take!.WaitForExitAsync();
        }
        await Snap("start");
        foreach (var tab in new[] { "home", "search", "addons", "history", "downloads", "settings" })
        {
            w.ShowTab(tab);
            await Snap(tab);
        }
        // From here on for this branch alone, by reflection: the app's own code stays as it ships.
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        T Find<T>() where T : Avalonia.Visual => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<T>().First();
        void Call(object on, string method, params object?[] with) => on.GetType().GetMethods(Any).First(m => m.Name == method && m.GetParameters().Length == with.Length).Invoke(on, with);
        void Put(object on, string field, object? value) => on.GetType().GetField(field, Any)!.SetValue(on, value);
        async Task Try(string what, Func<Task> run)
        {
            try { await run(); }
            catch (Exception e) { Log.Error("shots", what, e); }
        }
        foreach (var section in new[] { "Playback", "Appearance", "Account", "Experimental" })
            await Try(section, async () =>
            {
                var page = Find<Views.SettingsView>();
                Call(page, "Go", section);
                await Snap("set-" + section.ToLowerInvariant());
                // Its foot, on a page longer than the window.
                foreach (var s in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(page).OfType<Avalonia.Controls.ScrollViewer>()) s.ScrollToEnd();
                await Snap("set-" + section.ToLowerInvariant() + "-foot");
            });
        async Task Foot(string name)
        {
            foreach (var by in new[] { 700, 1500 })
            {
                foreach (var s in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Find<Views.DetailView>()).OfType<Avalonia.Controls.ScrollViewer>()) if (s.Extent.Height > s.Viewport.Height) s.Offset = new Vector(s.Offset.X, by);
                await Snap($"set-{name}-{by}");
            }
        }
        w.ShowTab("home");
        w.OpenTitle(new Title { Imdb = "tt0133093", Kind = "movie", Name = "The Matrix", Year = "1999" });
        await Snap("detail");
        await Try("detail foot", () => Foot("detail"));
        w.CloseLayer(Find<Views.DetailView>());
        w.ChangeSettings(w.Settings with { HideSpoilers = true });
        w.OpenTitle(new Title { Imdb = "tt0903747", Kind = "tv", Name = "Breaking Bad", Year = "2008" });
        await Snap("detail-series");
        await Try("series foot", () => Foot("series"));
        w.CloseLayer(Find<Views.DetailView>());
        await Try("studio", async () =>
        {
            w.OpenStudio(Tmdb.Studios.First(s => s.Name == "Netflix"));
            await Snap("studio");
            w.CloseLayer(Find<Views.StudioView>());
        });
        await Try("arabic", async () =>
        {
            w.ChangeSettings(w.Settings with { Language = "ar" });
            w.ShowTab("settings");
            await Snap("set-arabic");
            w.ChangeSettings(w.Settings with { Language = "" });
        });
        await Try("light", async () =>
        {
            w.ChangeSettings(w.Settings with { ThemeMode = "light", TintPages = true });
            w.ShowTab("search");
            await Snap("light-search");
            w.OpenTitle(new Title { Imdb = "tt0133093", Kind = "movie", Name = "The Matrix", Year = "1999" });
            await Snap("light-detail");
            w.CloseLayer(Find<Views.DetailView>());
            w.ChangeSettings(w.Settings with { ThemeMode = "dark" });
            await Snap("set-tinted-dark");
            w.ChangeSettings(w.Settings with { TintPages = false });
        });
        await Try("pin", async () =>
        {
            var me = Profiles.Load()[0];
            Profiles.SetPin(me.Id, "1234", "The year I was born");
            w.ShowProfiles();
            await Task.Delay(500);
            Call(Find<Views.ProfilesView>(), "Open", Profiles.Load()[0]);
            await Snap("set-pin");
            for (var i = 0; i < 5; i++) Profiles.TryPin(me.Id, "0000");
            Call(Find<Views.ProfilesView>(), "Open", Profiles.Load()[0]);
            await Snap("set-pin-shut");
            Profiles.SetPin(me.Id, "");
            Call(w, "ClosePicker");
        });
        if (Args.ElementAtOrDefault(Array.IndexOf(Args, "--shots") + 2) is { } film)
        {
            // The picture is a native view RenderTargetBitmap can't see: the Mac takes its own screen.
            async Task Screen(string name)
            {
                await Task.Delay(1500);
                if (!OperatingSystem.IsMacOS()) return;
                using var take = System.Diagnostics.Process.Start("/usr/sbin/screencapture", new[] { "-x", Path.Combine(dir, name + ".png") });
                await take!.WaitForExitAsync();
            }
            w.ChangeSettings(w.Settings with { NightMode = true, EqualizerOn = true, EqPreset = "BASS", ContentWarnings = true });
            w.PlayLocal(film, "Test film");
            await Task.Delay(8000);
            await Screen("play-start");
            await Try("player", async () =>
            {
                var player = Find<Views.PlayerView>();
                foreach (var panel in new[] { "more", "chaptersOpen", "equalizerOpen", "styleOpen", "picking" })
                {
                    Call(player, "CloseSheets");
                    Put(player, "showUi", true);
                    Put(player, panel, true);
                    Call(player, "Render");
                    await Screen("play-" + panel);
                }
                Call(player, "CloseSheets");
                Put(player, "askStill", true);
                Call(player, "Render");
                await Screen("play-still-watching");
                Put(player, "askStill", false);
                Call(player, "Render");
            });
            w.WindowState = Avalonia.Controls.WindowState.FullScreen;
            await Task.Delay(5000);
            await Screen("play-fullscreen");
        }
        desktop.Shutdown();
    }

    public static bool Opens(string a) => TitleText.IsTorrentSource(a)
        || a.StartsWith("stremio://", StringComparison.OrdinalIgnoreCase)
        || a.StartsWith("watchly://party", StringComparison.OrdinalIgnoreCase)
        || a.StartsWith("watchly://anilist", StringComparison.OrdinalIgnoreCase);

    // .NET's named pipes are Unix domain sockets here; the mutex is per user, as on Windows.
    static readonly string Pipe = $"Watchly-{Environment.UserName}";
    static Mutex? single;
    const string Show = "watchly:show";

    /// <summary>False when another Watchly is open and took the link: this one quits.</summary>
    public static bool First(string[] args)
    {
        // Global: without it, it is per terminal session here, and each launch is one of its own.
        single = new Mutex(true, @"Global\" + Pipe, out var first);
        if (first) return true;
        try
        {
            using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", Pipe, System.IO.Pipes.PipeDirection.Out);
            pipe.Connect(1500);
            using var writer = new StreamWriter(pipe);
            writer.Write(args.FirstOrDefault(Opens) ?? Show);
            return false;
        }
        catch (Exception e)
        {
            Log.Warn("app", $"no open Watchly took the link: {e.Message}");
            return true;
        }
    }

    public static void LetGo()
    {
        try { single?.ReleaseMutex(); } catch { }
        single?.Dispose();
        single = null;
    }

    static void Listen(MainWindow window) => _ = Task.Run(async () =>
    {
        while (true)
        {
            try
            {
                await using var server = new System.IO.Pipes.NamedPipeServerStream(Pipe, System.IO.Pipes.PipeDirection.In, 1,
                    System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync();
                using var reader = new StreamReader(server);
                var link = (await reader.ReadToEndAsync()).Trim();
                if (link == Show) Dispatcher.UIThread.Post(window.Reveal);
                else if (link.Length > 0 && link.Length < 8192 && Opens(link)) Dispatcher.UIThread.Post(() => window.Incoming(link));
            }
            catch (Exception e)
            {
                Log.Warn("app", $"link pipe: {e.Message}");
                await Task.Delay(1000);
            }
        }
    });
}
