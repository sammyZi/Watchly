using Avalonia;
using Avalonia.Media;

namespace Watchly;

static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--smoke")) return Smoke.Run();
        if (!args.Contains("--shots") && !App.First(args)) return 0;
        App.Args = args;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new FontManagerOptions { DefaultFamilyName = "avares://Watchly/Assets/Fonts#Poppins" })
        .LogToTrace();
}
