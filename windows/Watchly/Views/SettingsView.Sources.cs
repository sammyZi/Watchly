using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>Settings → Media servers and Plugins: beside the Addons tab, the other places streams come from (the phone's Sources.kt).</summary>
public sealed partial class SettingsView
{
    /// <summary>What is typed there, kept across the page being drawn again.</summary>
    string serverAddress = "", serverUser = "", serverPassword = "", repoLink = "";
    bool sourceBusy;
    /// <summary>Waiting for Plex's page to be approved; cancelling it stops the wait.</summary>
    CancellationTokenSource? plexWait;

    List<Entry> SourceEntries() => new()
    {
        new("server", "Media servers", MediaServers.List.Count > 0 ? string.Join(", ", MediaServers.List.Select(s => s.Name)) : "Play from your own Jellyfin, Emby or Plex", "jellyfin emby plex home library", () => Go("Media servers")),
        new("puzzle", "Plugins", Plugins.List.Count > 0 ? string.Join(", ", Plugins.List.Select(r => r.Name)) : "Find streams with Nuvio plugins", "nuvio repository scrapers", () => Go("Plugins")),
    };

    /// <summary>Runs a job of these pages and toasts what it answers, or what went wrong: our own words, as another failure's message may name a link with a key in it.</summary>
    async void Work(string otherwise, Func<Task<string>> job)
    {
        if (sourceBusy) return;
        sourceBusy = true;
        Render();
        try { shell.Toast(await job()); }
        catch (Exception e)
        {
            Log.Warn("sources", $"{otherwise}: {e.GetType().Name}");
            shell.Toast(e is InvalidOperationException ? e.Message : otherwise, true);
        }
        finally
        {
            sourceBusy = false;
            Render();
        }
    }

    static TextBlock SourceHint(string text)
    {
        var hint = Ui.Text(text, "Meta", "Faint", 13);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.MaxWidth = 720;
        hint.HorizontalAlignment = HorizontalAlignment.Left;
        hint.Margin = new Thickness(0, 0, 0, 14);
        return hint;
    }

    static FrameworkElement OnOff(bool on, Action toggle)
    {
        var chip = Ui.Chip(on ? "On" : "Off", on, toggle);
        chip.VerticalAlignment = VerticalAlignment.Center;
        return chip;
    }

    /// <summary>A box under the pages' own fields: <paramref name="kept"/> hears every key, Enter goes on.</summary>
    TextBox SourceField(string hint, string text, Action<string> kept, Action enter)
    {
        var box = new TextBox { Style = (Style)FindResource("Field"), Tag = hint, FontSize = 15, Text = text };
        box.TextChanged += (_, _) => kept(box.Text);
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) enter(); };
        return box;
    }

    void MediaServersPage()
    {
        page.Children.Add(SourceHint("Films and series on your own server play straight from it, among a title's other sources, and its libraries are rows on Home. Your sign-in stays encrypted on this device."));
        foreach (var s in MediaServers.List)
        {
            var logo = new Border
            {
                Width = 42, Height = 42, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 14, 0),
                Background = new ImageBrush(new System.Windows.Media.Imaging.BitmapImage(new Uri($"https://www.google.com/s2/favicons?sz=128&domain={s.Domain}"))) { Stretch = Stretch.Uniform },
            };
            DockPanel.SetDock(logo, Dock.Left);
            var remove = Ui.Action("Remove server", "trash-2", () => MediaServers.Remove(s.Id));
            remove.Margin = new Thickness(12, 0, 0, 0);
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Children = { OnOff(s.On, () => MediaServers.Toggle(s.Id)), remove } };
            var row = Row(s.Name, string.Join(" · ", new[] { s.Kind.ToString(), s.User }.Where(t => t.Length > 0)), controls);
            var card = Ui.Card(new DockPanel { Children = { logo, row } }, "Surface", 14, new Thickness(18, 4, 18, 4));
            card.Margin = new Thickness(0, 0, 0, 14);
            page.Children.Add(card);
        }

        var password = new PasswordBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 15, VerticalContentAlignment = VerticalAlignment.Center, Password = serverPassword };
        password.SetResourceReference(ForegroundProperty, "Text");
        password.SetResourceReference(PasswordBox.CaretBrushProperty, "Accent");
        // The password box shows no hint of its own: a word over it until something is typed.
        var word = Ui.Text("Password", "Label", "Faint", 15);
        word.IsHitTestVisible = false;
        word.VerticalAlignment = VerticalAlignment.Center;
        word.Margin = new Thickness(2, 0, 0, 0);
        void ShowWord() => word.Visibility = serverPassword.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowWord();
        password.PasswordChanged += (_, _) => { serverPassword = password.Password; ShowWord(); };
        void SignIn() => Work("Couldn't sign in to that server", async () =>
        {
            var s = await MediaServers.SignIn(serverAddress, serverUser, serverPassword);
            serverAddress = serverUser = serverPassword = "";
            return $"Added {s.Name}";
        });
        password.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) SignIn(); };
        var user = SourceField("Username", serverUser, t => serverUser = t, () => password.Focus());
        var address = SourceField("Server address", serverAddress, t => serverAddress = t, () => user.Focus());
        page.Children.Add(Group("Jellyfin or Emby", new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                // What is typed goes to that server and nowhere else.
                Input("server", address), Input("user", user), Input("lock", new Grid { Children = { word, password } }),
                Actions(Pill(sourceBusy ? "Signing in…" : "Add server", SignIn, primary: true)),
            },
        }));

        var waiting = plexWait is not null;
        var plex = Pill(waiting ? "Cancel" : "Sign in with Plex", () => { if (plexWait is { } w) w.Cancel(); else SignInToPlex(); }, primary: !waiting);
        page.Children.Add(Group("Plex", new StackPanel { Children = { SourceHint(waiting ? "Waiting for your approval…" : "You sign in on Plex's own page, and come back here."), Actions(plex) } }));
    }

    async void SignInToPlex()
    {
        using var stop = plexWait = new CancellationTokenSource();
        Render();
        try
        {
            var pin = await MediaServers.StartPlex();
            Ui.Open(pin.Page);
            shell.Toast($"Added {string.Join(", ", (await MediaServers.AwaitPlex(pin, stop.Token)).Select(s => s.Name))}");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            Log.Warn("sources", $"Plex sign-in: {e.GetType().Name}");
            shell.Toast(e is InvalidOperationException ? e.Message : "Couldn't sign in to Plex", true);
        }
        finally
        {
            plexWait = null;
            Render();
        }
    }

    void PluginsPage()
    {
        page.Children.Add(SourceHint("Plugins made for Nuvio find streams too, beside your addons. Watchly comes with none. They are other people's code: add only repositories you trust."));
        void Add() => Work("Couldn't add that repository", async () =>
        {
            var added = await Plugins.Add(repoLink);
            repoLink = "";
            return $"Added {added.Name}";
        });
        page.Children.Add(Group("Add a repository", new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            Children = { Input("link", SourceField("https://…/manifest.json", repoLink, t => repoLink = t, Add)), Actions(Pill(sourceBusy ? "One moment…" : "Add repository", Add, primary: true)) },
        }));
        foreach (var r in Plugins.List)
        {
            var rows = new StackPanel { Children = { Row(r.Name, string.Join(" · ", new[] { r.Version.Length > 0 ? $"v{r.Version}" : "", r.Host }.Where(t => t.Length > 0))), Divider() } };
            foreach (var p in r.Plugins) rows.Children.Add(Row(p.Name, p.About.Length > 0 ? p.About : null, OnOff(Plugins.IsOn(p.Id), () => Plugins.Toggle(p.Id))));
            var actions = Actions(
                Pill("Update", () => Work("Couldn't update that repository", async () => $"Updated {(await Plugins.Add(r.Url)).Name}")),
                Pill("Remove", () => Plugins.Remove(r.Url)));
            actions.Margin = new Thickness(0, 8, 0, 2);
            rows.Children.Add(actions);
            var card = Ui.Card(rows, "Surface", 14, new Thickness(22, 8, 22, 8));
            card.Margin = new Thickness(0, 0, 0, 14);
            page.Children.Add(card);
        }
    }
}
