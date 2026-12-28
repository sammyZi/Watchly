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
            await Task.Delay(10000);
            using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)w.Bounds.Width, (int)w.Bounds.Height));
            bmp.Render(w);
            bmp.Save(Path.Combine(dir, name + ".png"));
        }
        await Snap("start");
        foreach (var tab in new[] { "home", "search", "addons", "history", "downloads", "settings" })
        {
            w.ShowTab(tab);
            await Snap(tab);
        }
        w.ShowTab("home");
        w.OpenTitle(new Title { Imdb = "tt0133093", Kind = "movie", Name = "The Matrix", Year = "1999" });
        await Snap("detail");
        w.OpenTitle(new Title { Imdb = "tt0903747", Kind = "tv", Name = "Breaking Bad", Year = "2008" });
        await Snap("detail-series");
        if (Args.ElementAtOrDefault(Array.IndexOf(Args, "--shots") + 2) is { } film)
        {
            // The picture is a native view RenderTargetBitmap can't see: whoever runs this takes the screen itself.
            w.PlayLocal(film, "Test film");
            await Task.Delay(15000);
            w.WindowState = Avalonia.Controls.WindowState.FullScreen;
            await Task.Delay(15000);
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
