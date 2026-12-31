using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>src/screens/CatalogScreen.tsx — everything on one shelf, as a grid.</summary>
public sealed class CatalogView : UserControl, IDisposable
{
    /// <summary>Loads it again, while what is up says it couldn't be; null otherwise.</summary>
    Action? again;

    void OnOnline() => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (Net.IsOnline) again?.Invoke(); });

    public void Dispose() => Net.OnlineChanged -= OnOnline;

    public CatalogView(Shelf shelf)
    {
        Net.OnlineChanged += OnOnline;
        var (root, _, body) = Ui.Screen(shelf.Heading, () => MainWindow.Shell.CloseLayer(this));
        body.Content = new Grid { Children = { Ui.Spinner() }, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 32, 0, 0) };
        Content = root;
        Load(shelf, body);
    }

    /// <summary>Cinemeta hands the shelf over by popularity; this reorders what arrived.</summary>
    string sort = "popular";

    async void Load(Shelf shelf, ContentControl body)
    {
        again = null;
        var titles = KidsMode.Only(await Meta.LoadCatalog(shelf.Kind, shelf.Genre));
        if (titles.Count == 0)
        {
            again = () => Load(shelf, body);
            body.Content = Ui.Empty("wifi-off", "Could not load this shelf", "Check the connection — it loads again when you are back online.");
            return;
        }

        titles = SourceRules.Unwatched(titles);
        var chips = new WrapPanel { Margin = new Thickness(24, 0, 24, 4) };
        var grid = new ContentControl { Focusable = false };
        // Top rated is the genre's real best, not just its most popular reordered. An addon's list, or the week's trending, is only itself.
        List<Title>? best = null;
        async void Sort(string key)
        {
            sort = key;
            if (key == "rating" && best is null && shelf.Genre != Meta.TrendingShelf && shelf.Genre?.StartsWith(Addons.ShelfPrefix) != true)
                best = SourceRules.Unwatched(KidsMode.Only(await Meta.LoadTop(shelf.Kind, shelf.Genre)));
            Show();
        }
        void Show()
        {
            chips.Children.Clear();
            var sliders = Ui.Glyph("sliders", 13, "Faint");
            sliders.Margin = new Thickness(0, 0, 8, 0);
            sliders.VerticalAlignment = VerticalAlignment.Center;
            chips.Children.Add(sliders);
            foreach (var (key, label) in Meta.Sorts)
            {
                var chip = Ui.Chip(label, sort == key, () => Sort(key));
                chip.Margin = new Thickness(0, 0, 8, 6);
                chips.Children.Add(chip);
            }
            grid.Content = Ui.Grid(Meta.SortTitles(sort == "rating" && best is { Count: > 0 } ? best : titles, sort));
        }
        Show();

        var page = new DockPanel();
        DockPanel.SetDock(chips, Dock.Top);
        page.Children.Add(chips);
        page.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(24, 8, 24, 40),
            Content = grid,
        });
        body.Content = page;
    }
}
