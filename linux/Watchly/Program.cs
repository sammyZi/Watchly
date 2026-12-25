using Avalonia;
using Avalonia.Media;

namespace Watchly;

static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The AppImage's own libraries are for Watchly, not for the browser or file manager it opens. This is only what
        // .NET hands to those: the loader and libVLC read the process's own environment, which stays as it was.
        if (Environment.GetEnvironmentVariable("WATCHLY_LD_LIBRARY_PATH") is { } was)
        {
            Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", was == "" ? null : was);
            Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH", null);
            Environment.SetEnvironmentVariable("WATCHLY_LD_LIBRARY_PATH", null);
        }
        // .NET answers "" for ~/.local/share or ~/.config when they don't exist yet (a fresh account),
        // and the shared code then keeps its library in whatever folder Watchly was started from.
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create);
        // No IPv6 route (WSL's NAT, many home networks) but DNS still answers with IPv6 addresses, and .NET
        // tries those first: every request, tracker and DHT bootstrap hung until its timeout. IPv4 only, then.
        if (!HasIPv6()) AppContext.SetSwitch("System.Net.DisableIPv6", true);
        if (!args.Contains("--smoke") && !args.Contains("--shots") && !App.First(args)) return 0;
        // Release names are read with far more patterns than the 15 .NET keeps built: each was built again per name.
        System.Text.RegularExpressions.Regex.CacheSize = 256;
        App.Args = args;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>A global IPv6 address on some interface: link-local, unique-local and loopback ones reach nothing outside.</summary>
    static bool HasIPv6()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(u => u.Address)
                .Any(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                    && !System.Net.IPAddress.IsLoopback(a) && !a.IsIPv6LinkLocal && !a.IsIPv6SiteLocal && !a.IsIPv6UniqueLocal);
        }
        catch
        {
            return true;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new FontManagerOptions { DefaultFamilyName = "avares://Watchly/Assets/Fonts#Poppins" })
        .LogToTrace();
}
