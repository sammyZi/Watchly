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

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        Log.Info("app", $"Watchly {typeof(App).Assembly.GetName().Version} for Linux starting up (pid {Environment.ProcessId}, log {Log.FilePath})");
        var settings = AppSettings.Load();
        Theme.Apply(settings.ThemeMode);
        Theme.SetAmoled(settings.Amoled);
        Theme.SetAccent(settings.Accent);
        I18n.Use(settings.Language ?? "");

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

        var window = new MainWindow(Args.FirstOrDefault(Opens));
        desktop.MainWindow = window;
        desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
        desktop.Exit += (_, _) => Log.Close();
        Listen(window);
        window.Opened += (_, _) => Views.PlayerView.Warm();
        base.OnFrameworkInitializationCompleted();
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
        single = new Mutex(true, Pipe, out var first);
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
