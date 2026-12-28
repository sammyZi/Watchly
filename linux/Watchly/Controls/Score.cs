using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Watchly.Core;

namespace Watchly.Controls;

/// <summary>windows/Watchly/Controls/Score.cs: the IMDb mark on a poster, looked up where the card's list came without a score.</summary>
public static class Score
{
    /// <summary>To lie over the poster of <paramref name="of"/>, a Title or a TmdbCard.</summary>
    public static Control Mark(object of)
    {
        var host = new Panel();
        if (of is Title { Rating: { } known }) host.Children.Add(Badge(known));
        else host.Loaded += (_, _) => Ask(host, of);
        return host;
    }

    /// <summary>Only once the card has been there a moment, so a fling past asks nothing.</summary>
    static async void Ask(Panel host, object of)
    {
        bool Here() => host.IsLoaded && host.Children.Count == 0;
        await Task.Delay(300);
        if (!Here()) return;
        var imdb = of is TmdbCard card ? await Tmdb.ImdbOf(card) : ((Title)of).Imdb;
        if (!Here() || imdb?.StartsWith("tt") != true) return;
        if (await Meta.RatingOf(imdb, (of as TmdbCard)?.Kind ?? ((Title)of).Kind) is { } score && Here()) host.Children.Add(Badge(score));
    }

    /// <summary>Templates.xaml ImdbMark: on art, so white on a dark plate in either theme.</summary>
    static Border Badge(string rating) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(6),
        CornerRadius = new CornerRadius(5),
        Background = new SolidColorBrush(Color.Parse("#B8000000")),
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(4, 1), Background = Theme.Brush("Imdb"), Child = new TextBlock { Text = "IMDb", FontSize = 9, FontWeight = FontWeight.Black, Foreground = Brushes.Black } },
                new TextBlock { Text = rating, Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeight.Bold, Margin = new Thickness(4, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center },
            },
        },
    };
}
