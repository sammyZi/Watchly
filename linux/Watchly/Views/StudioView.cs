using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>What a studio made, or a network's series, best known first — mobile TitleExtras.kt StudioScreen.</summary>
public sealed class StudioView : UserControl
{
    static readonly (int? Value, string Label)[] Ratings = { (null, "Any rating"), (6, "TMDB 6+"), (7, "TMDB 7+"), (8, "TMDB 8+") };

    /// <summary>ponytail: every card stays built, so the list ends at 500 titles; a virtualised grid if anyone gets there.</summary>
    const int LastPage = 25;

    readonly Studio studio;
    readonly ScrollViewer scroll;
    readonly ContentControl filters = new() { Focusable = false };
    readonly ColumnWrap grid = new() { MinColumn = 150 };
    /// <summary>Under the cards: the spinner, or why there are no more.</summary>
    readonly ContentControl foot = new() { Focusable = false };

    string kind;
    // Null is any.
    string? genrePicked;
    int? decade, atLeast;

    readonly HashSet<int> shown = new();
    int page;
    /// <summary>Counts the lists asked for: an answer for the one before is not drawn in this one.</summary>
    int latest;
    bool busy, stopped;

    public StudioView(Studio studio)
    {
        this.studio = studio;
        kind = studio.Network ? "tv" : "movie";
        var (root, _, body) = Ui.Screen(studio.Name, () => MainWindow.Shell.CloseLayer(this));
        var header = (DockPanel)root.Children[0];
        Words.AsWritten((TextBlock)header.Children[1]);
        if (studio.Logo is not null)
        {
            var plate = StudioLogo.Make(studio, 110, 44, true);
            plate.Margin = new Thickness(0, 0, 18, 0);
            DockPanel.SetDock(plate, Dock.Left);
            header.Children.Insert(1, plate);
        }

        scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Margin = new Thickness(Ui.Gutter, 8, Ui.Gutter, 40), Children = { grid, foot } } }; // see LibraryView: not Padding
        Ui.SmoothWheel(scroll);
        scroll.ScrollChanged += (_, _) => More();
        // Back from a title opened while a page was on its way.
        this.OnShown(() => { if (IsEffectivelyVisible) Soon(); });
        DockPanel.SetDock(filters, Dock.Top);
        body.Content = new DockPanel { Children = { filters, scroll } };
        Content = root;
        Restart();
    }

    /// <summary>One films have and series don't is off while series show.</summary>
    string? Genre => Tmdb.StudioGenres(kind).Contains(genrePicked!) ? genrePicked : null;

    void Restart()
    {
        BuildFilters();
        latest++;
        page = 0;
        busy = stopped = false;
        shown.Clear();
        grid.Children.Clear();
        scroll.ScrollToHome();
        Next();
    }

    void BuildFilters()
    {
        var chips = new List<Control>();
        // A network has series alone.
        if (!studio.Network)
        {
            chips.Add(Ui.Chip("Films", kind == "movie", () => { kind = "movie"; Restart(); }, "film"));
            chips.Add(Ui.Chip("Series", kind == "tv", () => { kind = "tv"; Restart(); }, "tv"));
            chips.Add(Ui.Rule());
        }
        chips.Add(Filters.Pick(Tmdb.StudioGenres(kind).Select(g => ((string?)g, g)).Prepend((null, "Any genre")).ToList(), Genre, g => { genrePicked = g; Restart(); }));
        chips.Add(Filters.Pick(PressMe.Years, decade, d => { decade = d; Restart(); }));
        // TMDB's score, as that is what it can narrow by: the cards' own come one at a time, after.
        chips.Add(Filters.Pick(Ratings, atLeast, r => { atLeast = r; Restart(); }));
        filters.Content = Filters.Row(chips, Filtered ? () => { genrePicked = null; decade = atLeast = null; Restart(); } : null);
    }

    bool Filtered => Genre is not null || decade is not null || atLeast is not null;

    /// <summary>Once what was just added has its height: a tall window has room for more than a page.</summary>
    void Soon() => Dispatcher.UIThread.Post(More, DispatcherPriority.Loaded);

    void More()
    {
        if (page > 0 && IsLoaded && IsEffectivelyVisible && scroll.Offset.Y > scroll.Extent.Height - scroll.Viewport.Height - 600) Next();
    }

    async void Next()
    {
        if (busy || stopped) return;
        busy = true;
        var mine = latest;
        foot.Content = new Border { Child = Ui.Spinner(28), Margin = new Thickness(0, 24, 0, 24) };
        List<TmdbCard>? cards = null;
        try { cards = await Tmdb.MadeBy(studio, kind, page + 1, Genre, decade, atLeast); }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Warn("studio", $"{studio.Id} page {page + 1}: {e.Message}"); }
        if (mine != latest) return;
        busy = false;
        if (cards is null)
        {
            stopped = true;
            var again = Ui.Button("Try again", () => { stopped = false; Next(); }, "Pill");
            again.HorizontalAlignment = HorizontalAlignment.Center;
            var failed = (StackPanel)Ui.Empty("wifi-off", "Could not load this page", "TMDB can't be reached. Check the connection and try again.");
            again.Margin = new Thickness(0, 16, 0, 0);
            failed.Children.Add(again);
            foot.Content = failed;
            return;
        }
        page++;
        foreach (var card in cards.Where(c => shown.Add(c.Id)))
        {
            var button = OrderUi.Card(card);
            button.Margin = new Thickness(0, 0, 0, 18);
            grid.Children.Add(button);
        }
        stopped = cards.Count == 0 || page == LastPage;
        foot.Content = !stopped || shown.Count > 0 ? null
            : Filtered ? Ui.Empty("search", "Nothing matches the filters", "Try a lower rating, or another genre.") : Ui.Empty("search", "Nothing here", "");
        if (!stopped) Soon();
    }
}
