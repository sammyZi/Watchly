using System.IO;
using System.Windows;
using System.Windows.Threading;
using Watchly.Core;
using Watchly.Engine;

namespace Watchly;

public partial class App : Application
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(int dwProcessId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AllocConsole();

    const int ATTACH_PARENT_PROCESS = -1;

    /// <summary>This process only handed a link to the Watchly already open: it has no log to close.</summary>
    static bool forwarded;

    protected override void OnExit(ExitEventArgs e)
    {
        if (!forwarded) Log.Close();
        base.OnExit(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Release names are read with far more patterns than the 15 .NET keeps built: each was built again per name.
        System.Text.RegularExpressions.Regex.CacheSize = 256;

        if (!AttachConsole(ATTACH_PARENT_PROCESS))
        {
            if (e.Args.Contains("--console") || e.Args.Contains("-c"))
                AllocConsole();
        }

        if (e.Args.Contains("--smoke"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(Smoke.Run(this));
            return;
        }

        // A magnet, a .torrent, or an addon site's Install link (the installer registers stremio://).
        // And a watch party invite (watchly://party/…, the installer registers watchly://).
        var incoming = e.Args.FirstOrDefault(Opens);
        // A Watchly already open takes it — and with no link, just comes to the front: a second one would fight it for
        // the torrent ports. Before the first log line: a process that only hands a link on opened a log of its own,
        // which pushed real runs' logs out and read the open one's as a crash.
        single = new Mutex(true, Pipe, out var first);
        if (!first && Forward(incoming ?? Show))
        {
            forwarded = true;
            Shutdown();
            return;
        }

        Log.Info("app", $"Watchly {typeof(App).Assembly.GetName().Version} starting up (pid {Environment.ProcessId}, log {Log.FilePath})");
        var settings = AppSettings.Load();
        Theme.Apply(settings.ThemeMode);
        Theme.SetAmoled(settings.Amoled);
        Theme.SetAccent(settings.Accent);
        Theme.SetTint(settings.TintPages);
        // The words, before the first window: every TextBlock is translated as it loads.
        I18n.Use(settings.Language ?? "");
        Controls.Words.Start();

        DispatcherUnhandledException += (_, args) =>
        {
            // One bad response must not take the whole app down; say what happened instead.
            Log.Error("app", "Unhandled exception", args.Exception);
            (MainWindow as MainWindow)?.Toast(args.Exception.GetBaseException().Message, true);
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("app", "Unobserved task exception", args.Exception);
            args.SetObserved();
        };
        // On a thread of its own (a library's pool work, as MonoTorrent's peer exchange crashed): the app goes
        // whatever is done here, but its last line says why, in its own log under %LOCALAPPDATA%\Watchly\logs.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("app", "Fatal: the app is closing", args.ExceptionObject as Exception);

        var window = new MainWindow(incoming);
        MainWindow = window;
        if (first) Listen(window);
        // Neither is needed for the first frame, and on a cold disk after boot both compete
        // with the window for it: libVLC loads, and old builds are cleared, once it is up.
        window.ContentRendered += (_, _) =>
        {
            Views.PlayerView.Warm();
            _ = Task.Run(RemoveOldBuilds);
        };
        window.Show();
    }

    /// <summary>What Watchly opens from outside: a magnet or .torrent, an addon's stremio:// link, a watch party invite.</summary>
    static bool Opens(string a) => TitleText.IsTorrentSource(a)
        || a.StartsWith("stremio://", StringComparison.OrdinalIgnoreCase)
        || a.StartsWith("watchly://party", StringComparison.OrdinalIgnoreCase)
        // AniList's approval page hands the sign-in back as watchly://anilist#access_token=….
        || a.StartsWith("watchly://anilist", StringComparison.OrdinalIgnoreCase);

    /// <summary>One per Windows account: the pipe's name, and the mutex that says a Watchly is open.</summary>
    static readonly string Pipe = $"Watchly-{Environment.UserName}";
    /// <summary>Held for the app's life; let go, a second Watchly would think it was the first.</summary>
    static Mutex? single;

    /// <summary>
    /// Closing (the window gone, the torrents still stopping): Watchly opened again now is a new one, not this one
    /// brought to the front, which would never show. Called on the UI thread, which owns the mutex.
    /// </summary>
    public static void LetGo()
    {
        try { single?.ReleaseMutex(); } catch { } // not ours: a second Watchly whose first didn't answer
        single?.Dispose();
        single = null;
    }

    /// <summary>What a second Watchly opened with no link sends: the open one comes to the front.</summary>
    const string Show = "watchly:show";

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int dwProcessId);

    /// <summary>Hands a link to the Watchly already open; false when none answered, so this one opens it.</summary>
    static bool Forward(string link)
    {
        try
        {
            // This process was started by the person, so it may bring a window forward; it lets the open Watchly do
            // so, or Windows only flashes its taskbar button.
            AllowSetForegroundWindow(-1);
            using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", Pipe, System.IO.Pipes.PipeDirection.Out);
            pipe.Connect(1500);
            using var writer = new StreamWriter(pipe);
            writer.Write(link);
            return true;
        }
        catch (Exception e)
        {
            Log.Warn("app", $"no open Watchly took the link: {e.Message}");
            return false;
        }
    }

    /// <summary>Links from a second Watchly, one at a time, for as long as this one is open.</summary>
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
                if (link == Show)
                    _ = window.Dispatcher.BeginInvoke(window.Reveal);
                // Only what the command line could have brought: nothing else is acted on.
                else if (link.Length > 0 && link.Length < 8192 && Opens(link))
                    _ = window.Dispatcher.BeginInvoke(() => window.Incoming(link));
            }
            catch (Exception e)
            {
                Log.Warn("app", $"link pipe: {e.Message}");
                await Task.Delay(1000);
            }
        }
    });

    /// <summary>
    /// The single-file exe of earlier versions unpacked itself (≈250 MB, libVLC and all) to
    /// %TEMP%\.net\Watchly\&lt;build id&gt;\, and nothing ever removed those folders. The app runs from its
    /// install folder now, so every one of them is left over — but one whose build is still running is
    /// left whole: deleting it would strip the files that build hasn't loaded yet (a libVLC plugin it
    /// opens later). Renaming doesn't tell — Windows renames a folder with a running exe in it — but a
    /// loaded DLL can't be opened for writing, so that is the test. Nothing is written.
    /// </summary>
    static void RemoveOldBuilds()
    {
        try
        {
            var current = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd('\\'));
            var root = new DirectoryInfo(Path.Combine(Path.GetTempPath(), ".net", "Watchly"));
            if (!root.Exists) return;
            foreach (var dir in root.EnumerateDirectories())
            {
                if (dir.FullName.Equals(current.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (InUse(dir)) continue;
                    dir.Delete(true);
                    Log.Info("app", $"removed an old build's files: {dir.Name}");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception e)
        {
            Log.Warn("app", $"old build cleanup: {e.Message}");
        }
    }

    static bool InUse(DirectoryInfo dir)
    {
        // WPF's renderer first: a running build always has it loaded, so a live folder is found
        // before this briefly holds (and so blocks) any file that build might open next.
        var files = dir.EnumerateFiles("*", SearchOption.AllDirectories)
            .OrderBy(f => f.Name.Equals("wpfgfx_cor3.dll", StringComparison.OrdinalIgnoreCase) ? 0 : 1);
        foreach (var file in files)
        {
            try
            {
                using var _ = file.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }
        return false;
    }

}
