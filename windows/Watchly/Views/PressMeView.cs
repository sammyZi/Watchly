using System.Windows;
using System.Windows.Controls;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>One title at random, its own picture filling the page (mobile PressMe.kt). The four filters are one line of buttons, each with its list.</summary>
public sealed class PressMeView : UserControl
{
    readonly StackPanel filters = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(32, 4, 24, 0) };
    readonly Grid art = new() { IsHitTestVisible = false };
    readonly ContentControl words = new() { Focusable = false };
    readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 24, 0, 0) };
    Title? found;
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
        // The words stand on the buttons, which stay under the mouse from one title to the next.
        var foot = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(32, 0, 0, 56), Children = { words, buttons } };
        body.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        body.VerticalContentAlignment = VerticalAlignment.Stretch;
        body.Content = new Grid { Children = { foot, filters } };
        Content = new Grid { Children = { art, root } };
        Filters();
        Buttons(null);
        // Pressed on Home already: that press is answered.
        Press();
    }

    void Filters()
    {
        filters.Children.Clear();
        var all = PressMe.Filters;
        for (var i = 0; i < all.Length; i++)
        {
            var (at, f) = (i, all[i]);
            var menu = new ContextMenu();
            var changed = false;
            foreach (var (label, ticked, pick) in f.Options)
            {
                var item = new MenuItem { Header = label, IsChecked = ticked, StaysOpenOnClick = f.Many };
                item.Click += (_, _) =>
                {
                    pick();
                    if (!f.Many) { Filters(); Press(); return; }
                    changed = true;
                    // Several genres: the list stays for the next one, with its ticks as they are now.
                    var now = PressMe.Filters[at].Options;
                    Dispatcher.BeginInvoke(() => { for (var n = 0; n < now.Length; n++) ((MenuItem)menu.Items[n]!).IsChecked = now[n].Ticked; });
                };
                menu.Items.Add(item);
            }
            menu.Closed += (_, _) => { if (changed) { Filters(); Press(); } };
            System.Windows.Controls.Primitives.ToggleButton chip = null!;
            // The click ticks or unticks the chip itself: put back, it says only whether the filter leaves something out.
            chip = Ui.Chip(f.Now, f.On, () => { chip.IsChecked = f.On; menu.PlacementTarget = chip; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true; });
            chip.ContextMenu = menu;
            chip.Margin = new Thickness(0, 0, 10, 0);
            var arrow = Ui.Glyph("chevron-down", 14, f.On ? "OnAccent" : "Muted");
            arrow.Margin = new Thickness(6, 0, 0, 0);
            ((StackPanel)chip.Content!).Children.Add(arrow);
            filters.Children.Add(chip);
        }
    }

    void Buttons(Title? now)
    {
        // Left as they are from one to the next: the keyboard stays on Skip.
        var same = buttons.Children.Count > 0 && (found is null) == (now is null);
        found = now;
        if (same) return;
        buttons.Children.Clear();
        buttons.Children.Add(Ui.Action(found is null ? "Press me" : "Skip", "dices", Press, true));
        if (found is null) return;
        var open = Ui.Button("Details", () => MainWindow.Shell.OpenTitle(found!), "Pill");
        open.Margin = new Thickness(12, 0, 0, 0);
        buttons.Children.Add(open);
    }

    async void Press()
    {
        if (busy) return;
        busy = true;
        if (found is null) words.Content = new Grid { Children = { Ui.Spinner() }, HorizontalAlignment = HorizontalAlignment.Left };
        try
        {
            var (one, note) = await PressMe.Press(MainWindow.Shell.HistoryList);
            var now = one is null ? Ui.Text(note!, "Body", "Muted") : Words(one);
            words.Content = now;
            Motion.Enter(now, 10, 0, 320, 60);
            Picture(one);
            Buttons(one);
        }
        finally { busy = false; }
    }

    /// <summary>The billboard's picture, on the right and faded into the page; the one before it fades out under it.</summary>
    void Picture(Title? t)
    {
        foreach (var before in art.Children.OfType<Grid>().ToList()) Motion.Fade(before, 0, 450, () => art.Children.Remove(before));
        if (t?.Wide is not { } wide || ImageUrl.Load(wide, 1920) is not { } image) return;
        var picture = Ui.FadedArt(new Border { Background = new System.Windows.Media.ImageBrush(image) { Stretch = System.Windows.Media.Stretch.UniformToFill, AlignmentY = System.Windows.Media.AlignmentY.Top } });
        Grid.SetColumn(picture, 1);
        var stage = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(24, GridUnitType.Star) }, new ColumnDefinition { Width = new GridLength(76, GridUnitType.Star) } }, Children = { picture }, Opacity = 0 };
        art.Children.Add(stage);
        Motion.Fade(stage, 1, 450);
    }

    /// <summary>What was found: its logo, facts and plot.</summary>
    public static FrameworkElement Words(Title t)
    {
        var facts = Ui.Facts(t, 3);
        facts.Margin = new Thickness(0, 14, 0, 0);
        var words = new StackPanel { MaxWidth = 470, HorizontalAlignment = HorizontalAlignment.Left, Children = { Ui.TitleMark(t, 96, 380, 34), facts } };
        if (t.Plot is { Length: > 0 } about)
        {
            var plot = Ui.Text(about, "Body", "Text", 14);
            plot.Opacity = 0.78;
            plot.TextWrapping = TextWrapping.Wrap;
            plot.TextTrimming = TextTrimming.WordEllipsis;
            plot.MaxHeight = 66;
            plot.Margin = new Thickness(0, 10, 0, 0);
            words.Children.Add(plot);
        }
        return words;
    }
}
