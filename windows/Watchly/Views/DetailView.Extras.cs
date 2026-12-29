using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>The title page's extras (mobile TitleExtras.kt): studios, reviews, words in the app's language, hidden episodes.</summary>
public sealed partial class DetailView
{
    // ── In the app's language ──

    /// <summary>The story in the app's language; null until TMDB answers, or when it has none.</summary>
    string? plotHere;
    /// <summary>Episodes' names and stories in it, by season: one ask each. Only for show — sources are found by the names they came with.</summary>
    readonly Dictionary<int, Dictionary<int, EpisodeWords>> episodeWords = new();

    async void LoadPlot()
    {
        if (!shell.Settings.LocalDetails) return;
        plotHere = await Tmdb.Plot(title.Imdb, title.Kind, old => { plotHere = old; RenderSoon(); }) ?? plotHere;
        if (plotHere is not null) RenderSoon();
    }

    async void LoadWords(int season)
    {
        if (!shell.Settings.LocalDetails || !episodeWords.TryAdd(season, new())) return;
        var found = await Tmdb.WordsOf(title.Imdb, season, old => { episodeWords[season] = old; RenderSoon(); });
        if (found.Count == 0) return;
        episodeWords[season] = found;
        RenderSoon();
    }

    // ── Spoilers ──

    /// <summary>core STARTED, in percent: below this an episode hasn't been begun.</summary>
    const double Started = 2;
    /// <summary>Hidden episodes shown after all, by id.</summary>
    readonly HashSet<string> peeked = new();

    bool IsHidden(Episode ep, double seen) => shell.Settings.HideSpoilers && seen < Started && !peeked.Contains(ep.Id);

    /// <summary>An episode's picture, blurred past telling. Drawn past its edges, which a blur makes see-through, and cut back to them.</summary>
    static FrameworkElement SpoilerArt(string? url, string name, string? fallback)
    {
        var art = Ui.Art(url, name, 172, 114, 0, 264, fallback);
        art.Margin = new Thickness(-20);
        art.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 30 };
        // Kept as drawn, or the blur would be worked out again with every frame of a scroll.
        return new Grid { Width = 132, Height = 74, Clip = new RectangleGeometry(new Rect(0, 0, 132, 74), 6, 6), CacheMode = new BitmapCache(), Children = { art } };
    }

    // ── A copy already here ──

    /// <summary>
    /// The film, or the picked episode, with no addon's help: the copy saved on this PC, else the release it was played
    /// from before. Null with neither. A saved file knows its title by name alone, so a film's year has to agree.
    /// </summary>
    Action? OwnCopy()
    {
        bool IsPicked(string name, string path) => picked is null
            ? Search.ParseEpisode(name) is null && (TitleText.YearOf(name) is not { } year || title.Year?.StartsWith(year) != false)
            : Meta.IndexOfEpisode(title.Episodes, name, path) is >= 0 and var i && title.Episodes[i].Id == picked.Id;
        if (SavedDownloads.Load().FirstOrDefault(d => d.TitleName == title.Name && IsPicked(d.Name, d.Path)) is { } saved)
            return () => shell.PlayLocal(saved.Path, System.IO.Path.GetFileNameWithoutExtension(saved.Name));
        foreach (var item in shell.HistoryList.Where(h => h.Imdb == title.Imdb).OrderByDescending(h => h.LastPlayed))
        {
            var index = picked is null ? item.LastFileIndex
                : item.Files?.FirstOrDefault(f => f.IsVideo && IsPicked(f.Name, f.Path))?.Index
                    // A link's file may say no episode: it is the one it was opened for.
                    ?? (item.Files is not { Count: > 1 } && shell.Links.GetValueOrDefault(picked.Id) == item.Uri ? item.LastFileIndex : null);
            if (index is int at) return () => shell.PlayFile(item, at);
        }
        return null;
    }

    // ── Studios ──

    /// <summary>The logo the studio beside it has already waited for.</summary>
    string? markShown;

    /// <summary>
    /// The title's mark with its network's or first studio's logo beside it, on nothing but the page; it opens what else
    /// is theirs. Not for kids: that is a page of titles nobody has checked.
    /// </summary>
    FrameworkElement MarkAndStudio()
    {
        var mark = Ui.TitleMark(title, 80, 320);
        if (KidsMode.On || tmdb?.Studios.FirstOrDefault(s => s.Logo is not null) is not { } studio) return mark;
        var link = Ui.Button(StudioLogo.Make(studio, 80, 32, plate: false), () => shell.OpenStudio(studio), "Lift");
        AutomationProperties.SetName(link, studio.Name);
        link.Padding = new Thickness(0, 8, 0, 8);
        link.Margin = new Thickness(14, 0, 0, 0);
        link.VerticalAlignment = VerticalAlignment.Center;
        // Not before the title's own logo: it would stand beside the name, then jump. One that never comes isn't waited for long.
        if (title.Logo != markShown && ImageUrl.Load(title.Logo, 600) is DrawingImage { Drawing: ImageDrawing { ImageSource: null } } coming)
        {
            link.Visibility = Visibility.Hidden;
            var url = title.Logo;
            void Show()
            {
                markShown = url;
                link.Visibility = Visibility.Visible;
            }
            coming.Changed += (_, _) => Show();
            async void Late()
            {
                await Task.Delay(2500);
                Show();
            }
            Late();
        }
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { mark, link } };
    }

    /// <summary>Studios or networks by their logos, each opening what else is theirs.</summary>
    FrameworkElement StudioRow(List<Studio> studios)
    {
        var plates = studios.Select(studio =>
        {
            var button = Ui.Button(new Grid { Width = 128, Height = 72, Children = { StudioLogo.Make(studio, 84, 36, plate: true) } }, () => shell.OpenStudio(studio), "Lift");
            AutomationProperties.SetName(button, studio.Name);
            button.Margin = new Thickness(0, 0, 10, 0);
            return (UIElement)button;
        });
        return new StackPanel { Margin = new Thickness(0, 18, 0, 0), Children = { Heading(title.Kind == "tv" ? "Network" : "Studios", 16), OrderUi.Strip(plates) } };
    }

    // ── Reviews ──

    /// <summary>The review open under the cards; clicked again, it closes.</summary>
    Review? reading;

    static FrameworkElement ReviewHead(Review r)
    {
        var author = Words.AsWritten(Ui.Text(r.Author, "Label", "Text", 14, FontWeights.SemiBold));
        author.MaxWidth = 150;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { author } };
        if (r.Score is not null)
        {
            var star = Ui.Glyph("star", 13, "Imdb");
            star.Margin = new Thickness(10, 0, 4, 0);
            var score = Ui.Text($"{r.Score}/10", "Meta", "Text", 13, FontWeights.SemiBold);
            score.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(star);
            row.Children.Add(score);
        }
        if (r.On is not null)
        {
            var on = Ui.Text(r.On, "Meta", "Faint", 12);
            on.VerticalAlignment = VerticalAlignment.Center;
            on.Margin = new Thickness(10, 0, 0, 0);
            row.Children.Add(on);
        }
        return row;
    }

    /// <summary>What viewers wrote on TMDB: the first lines on a card each, and the one clicked whole under them.</summary>
    FrameworkElement ReviewCards(List<Review> reviews)
    {
        var whole = new Border();
        void Read(Review? r)
        {
            reading = r;
            if (r is null) { whole.Child = null; return; }
            var words = Words.AsWritten(Ui.Text(r.Text, "Body", "Text", 14));
            words.Margin = new Thickness(0, 8, 0, 0);
            // Solid, unlike the lists: pages of words are no reading over a picture.
            var card = Ui.Card(new StackPanel { Children = { ReviewHead(r), words } }, "Surface", 10, new Thickness(16));
            card.Margin = new Thickness(0, 6, 0, 0);
            whole.Child = card;
        }
        var cards = reviews.Select(r =>
        {
            // No more than the card can hold: some run to pages, and all of it would be measured.
            var words = Words.AsWritten(Ui.Text(r.Text.Length > 500 ? r.Text[..500] : r.Text, "Meta", "Muted", 13));
            words.TextWrapping = TextWrapping.Wrap;
            words.TextTrimming = TextTrimming.WordEllipsis;
            words.LineHeight = 19;
            words.MaxHeight = 78;
            words.Margin = new Thickness(0, 6, 0, 0);
            var card = Ui.Card(new StackPanel { Children = { ReviewHead(r), words } }, "Surface", 10, new Thickness(14));
            (card.Width, card.Height) = (320, 138);
            var button = Ui.Button(card, () => Read(reading == r ? null : r), "Lift");
            button.Margin = new Thickness(0, 0, 10, 0);
            return (UIElement)button;
        });
        var strip = OrderUi.Strip(cards);
        if (reading is not null) Read(reading);
        var more = Ui.Text("From TMDB. More on these sites:", "Meta", "Faint", 13);
        more.Margin = new Thickness(0, 10, 0, 10);
        return new StackPanel { Children = { strip, whole, more } };
    }
}
