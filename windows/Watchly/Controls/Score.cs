using System.Windows;
using System.Windows.Controls;
using Watchly.Core;

namespace Watchly.Controls;

/// <summary>
/// The IMDb mark on a poster, looked up where the card's list came without a score (core BrowseParts.kt imdbScore).
/// Put on an empty Grid over the poster, with the card's Title or TmdbCard.
/// </summary>
public static class Score
{
    public static readonly DependencyProperty OfProperty = DependencyProperty.RegisterAttached("Of", typeof(object), typeof(Score), new PropertyMetadata(null, Changed));
    public static object? GetOf(DependencyObject o) => o.GetValue(OfProperty);
    public static void SetOf(DependencyObject o, object? value) => o.SetValue(OfProperty, value);

    static void Changed(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        var host = (Grid)o;
        if (host.Children.Count == 0)
        {
            host.Children.Add(new ContentPresenter { ContentTemplate = (DataTemplate)Application.Current.FindResource("ImdbMark") });
            host.Loaded += (_, _) => Ask(host);
        }
        // A shelf's card is used again for another title as it scrolls.
        ((ContentPresenter)host.Children[0]).Content = e.NewValue as Title ?? new Title { Kind = (e.NewValue as TmdbCard)?.Kind ?? "movie" };
        if (host.IsLoaded) Ask(host);
    }

    /// <summary>Only once the card has been there a moment, so a fling past asks nothing.</summary>
    static async void Ask(Grid host)
    {
        var of = GetOf(host);
        var mark = (ContentPresenter)host.Children[0];
        if (of is null || mark.Content is not Title { Rating: null } title) return;
        bool Here() => host.IsLoaded && ReferenceEquals(GetOf(host), of);
        await Task.Delay(300);
        if (!Here()) return;
        var imdb = of is TmdbCard card ? await Tmdb.ImdbOf(card) : title.Imdb;
        if (!Here() || imdb?.StartsWith("tt") != true) return;
        if (await Meta.RatingOf(imdb, title.Kind) is { } score && Here()) mark.Content = title with { Rating = score };
    }
}
