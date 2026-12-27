using System.Windows;
using System.Windows.Controls;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>One title at random, of the kind, genre, rating and years picked (mobile PressMe.kt).</summary>
public sealed class PressMeView : UserControl
{
    readonly StackPanel filters = new() { Margin = new Thickness(24, 0, 24, 8) };
    readonly ContentControl result = new() { Focusable = false, Margin = new Thickness(24, 18, 24, 40) };
    bool busy;

    /// <summary>Home's row for it: Edit Home moves it or puts it away.</summary>
    public static FrameworkElement Card(Thickness margin)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 28, 0) };
        words.Children.Add(Ui.Text("Can't decide?", "TitleText", "Text", 18, FontWeights.Bold));
        words.Children.Add(Ui.Text("A random film, series or anime, by genre and rating.", "Meta", "Muted", 13));
        var card = new Border
        {
            Margin = margin, CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 14, 20, 14), HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { words, Ui.Action("Press me", "dices", () => MainWindow.Shell.OpenRandom(), true) } },
        };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        return card;
    }

    public PressMeView()
    {
        var (root, _, body) = Ui.Screen("Can't decide?", () => MainWindow.Shell.CloseLayer(this));
        var press = Ui.Action("Press me", "dices", Press, true);
        press.HorizontalAlignment = HorizontalAlignment.Left;
        press.Margin = new Thickness(24, 8, 0, 0);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Children = { filters, press, result } } };
        Ui.SmoothWheel(scroll);
        body.Content = scroll;
        Content = root;
        Filters();
        // Pressed on Home already: that press is answered.
        Press();
    }

    void Filters()
    {
        filters.Children.Clear();
        void Row<T>(IEnumerable<(T Value, string Label)> of, T on, Action<T> pick)
        {
            var row = new WrapPanel();
            foreach (var (value, label) in of)
            {
                var chip = Ui.Chip(label, EqualityComparer<T>.Default.Equals(value, on), () => { pick(value); Filters(); });
                chip.Margin = new Thickness(0, 0, 8, 6);
                row.Children.Add(chip);
            }
            filters.Children.Add(row);
        }
        Row(PressMe.Kinds.Select(k => (k.Kind, k.Label)), PressMe.Kind, PressMe.Ask);
        Row(PressMe.GenresOf(PressMe.Kind).Select(g => ((string?)g, g)).Prepend((null, "Any genre")), PressMe.Genre, g => PressMe.Genre = g);
        Row(PressMe.Ratings.Select(r => (r.Min, r.Label)), PressMe.AtLeast, r => PressMe.AtLeast = r);
        Row(PressMe.Years.Select(y => (y.Decade, y.Label)), PressMe.Decade, y => PressMe.Decade = y);
    }

    async void Press()
    {
        if (busy) return;
        busy = true;
        if (result.Content is not DockPanel) result.Content = new Grid { Children = { Ui.Spinner() }, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 24, 0, 0) };
        try
        {
            var (found, note) = await PressMe.Press(MainWindow.Shell.HistoryList);
            result.Content = found is null ? Ui.Text(note!, "Body", "Muted") : Show(found);
        }
        finally { busy = false; }
    }

    static FrameworkElement Show(Title t)
    {
        var words = new StackPanel { Margin = new Thickness(14, 0, 0, 0), MaxWidth = 620 };
        words.Children.Add(Ui.Text(t.Name, "TitleText", "Text", 22, FontWeights.Bold));
        words.Children.Add(Ui.Text(string.Join("  ·  ", new[] { t.Score is null ? null : $"IMDb {t.Rating}", t.Year }.Concat(t.Genres.Take(3)).Where(s => !string.IsNullOrEmpty(s))), "Meta", "Muted", 13));
        if (t.Plot is { Length: > 0 } about)
        {
            var plot = Ui.Text(about, "Body", "Text", 14);
            plot.TextWrapping = TextWrapping.Wrap;
            plot.TextTrimming = TextTrimming.CharacterEllipsis;
            plot.MaxHeight = 104;
            plot.Margin = new Thickness(0, 10, 0, 0);
            words.Children.Add(plot);
        }
        var open = Ui.Button("Details", () => MainWindow.Shell.OpenTitle(t), "Pill");
        open.HorizontalAlignment = HorizontalAlignment.Left;
        open.Margin = new Thickness(0, 14, 0, 0);
        words.Children.Add(open);
        var row = new DockPanel();
        var poster = new ContentPresenter { Content = t, ContentTemplate = (DataTemplate)Application.Current.FindResource("PosterCard"), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(poster, Dock.Left);
        row.Children.Add(poster);
        words.HorizontalAlignment = HorizontalAlignment.Left;
        row.Children.Add(words);
        return row;
    }
}
