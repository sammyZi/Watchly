using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Watchly.Core;

namespace Watchly;

/// <summary>What only a Mac asks of an app: its menu bar, and staying awake during a film. Nothing here does anything on Linux.</summary>
static class Mac
{
    static Process? awake;
    static bool wanted;

    /// <summary>
    /// The screen stays on while a film plays. libVLC sees to that on Windows and Linux, but has nothing for it on a Mac.
    /// caffeinate is the system's own, and ends with Watchly (-w) should Watchly crash.
    /// </summary>
    public static void StayAwake(bool on)
    {
        if (!OperatingSystem.IsMacOS() || on == wanted) return;
        wanted = on;
        try
        {
            if (on) awake = Process.Start("/usr/bin/caffeinate", new[] { "-d", "-i", "-w", Environment.ProcessId.ToString() });
            else
            {
                awake?.Kill();
                awake?.Dispose();
                awake = null;
            }
        }
        catch (Exception e) { Log.Warn("mac", $"caffeinate: {e.Message}"); }
    }

    /// <summary>The menu under the app's name; Avalonia adds Services, Hide and Quit. Without one it says "About Avalonia".</summary>
    public static void AppMenu(Application app)
    {
        if (!OperatingSystem.IsMacOS()) return;
        I18n.Use(AppSettings.Load().Language ?? "");
        NativeMenu.SetMenu(app, new NativeMenu
        {
            Item("About Watchly", null, () => Controls.Ui.Open(Updates.Website)),
            new NativeMenuItemSeparator(),
            Item("Settings", new KeyGesture(Key.OemComma, KeyModifiers.Meta), () => MainWindow.Shell?.ShowTab("settings")),
        });
    }

    /// <summary>The Window menu, which is also what makes ⌘W, ⌘M and ⌃⌘F work. <paramref name="on"/> shows it; it acts on <paramref name="window"/>.</summary>
    public static void Menus(Window on, Window window)
    {
        if (!OperatingSystem.IsMacOS()) return;
        NativeMenu.SetMenu(on, new NativeMenu
        {
            new NativeMenuItem(I18n.Tr("Window"))
            {
                Menu = new NativeMenu
                {
                    Item("Minimize", new KeyGesture(Key.M, KeyModifiers.Meta), () => window.WindowState = WindowState.Minimized),
                    Item("Full screen", new KeyGesture(Key.F, KeyModifiers.Meta | KeyModifiers.Control),
                        () => window.WindowState = window.WindowState == WindowState.FullScreen ? WindowState.Maximized : WindowState.FullScreen),
                    new NativeMenuItemSeparator(),
                    Item("Close", new KeyGesture(Key.W, KeyModifiers.Meta), window.Close),
                },
            },
        });
    }

    static NativeMenuItem Item(string words, KeyGesture? keys, Action act)
    {
        var item = new NativeMenuItem(I18n.Tr(words)) { Gesture = keys };
        item.Click += (_, _) => act();
        return item;
    }
}
