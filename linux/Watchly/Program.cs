using Avalonia;
using Avalonia.Media;

namespace Watchly;

static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // .NET answers "" for ~/.local/share or ~/.config when they don't exist yet (a fresh account),
        // and the shared code then keeps its library in whatever folder Watchly was started from.
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create);
        if (!args.Contains("--smoke") && !args.Contains("--shots") && !App.First(args)) return 0;
        App.Args = args;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new FontManagerOptions { DefaultFamilyName = "avares://Watchly/Assets/Fonts#Poppins" })
        .LogToTrace();
}
