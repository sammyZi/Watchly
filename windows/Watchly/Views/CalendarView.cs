using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>
/// mobile CalendarPage.kt: what comes out and when, a month at a time. The days with something on them show its
/// poster, and beside them is the month's list, or one day's, clicked.
/// </summary>
public sealed class CalendarView : UserControl, IDisposable
{
    /// <summary>The months that can be turned to, this one first.</summary>
    const int Months = 12;
    const double DayHeight = 92;

    readonly MainWindow shell = MainWindow.Shell;
    readonly string today = Upcoming.Today;
    readonly StackPanel actions;
    readonly StackPanel month = new() { Margin = new Thickness(24, 0, 12, 32), MaxWidth = 640, VerticalAlignment = VerticalAlignment.Top };
    readonly StackPanel list = new() { Margin = new Thickness(12, 0, 24, 32) };
    /// <summary>Null until the year is in.</summary>
    List<Coming>? all;
    int at;
    string? picked;

    public CalendarView()
    {
        var (root, slot, body) = Ui.Screen("Calendar", () => shell.CloseLayer(this));
        actions = slot;
        var page = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        foreach (var (side, column) in new[] { (month, 0), (list, 1) })
        {
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = side };
            Ui.SmoothWheel(scroll);
            Grid.SetColumn(scroll, column);
            page.Children.Add(scroll);
        }
        body.Content = page;
        Content = root;
        Net.OnlineChanged += OnOnline;
        Show();
        Load();
    }

    public void Dispose() => Net.OnlineChanged -= OnOnline;

    /// <summary>Opened with no connection the page is empty: it fills once there is one.</summary>
    void OnOnline() => Dispatcher.BeginInvoke(() => { if (Net.IsOnline && all is not { Count: > 0 }) Load(); });

    async void Load()
    {
        // From the 1st: what came out earlier this month is on its days too.
        try { all = await Upcoming.Load(shell.HistoryList, shell.SavedList, $"{today[..7]}-01", $"{Upcoming.MonthAfter(today[..7], Months - 1)}-31"); }
        catch (Exception e) when (e is not OutOfMemoryException) { all ??= new(); }
        Show();
    }

    void Turn(int to)
    {
        at = to;
        picked = null;
        Show();
    }

    void Show()
    {
        var shown = Upcoming.MonthAfter(today[..7], at);
        var days = (all ?? new()).GroupBy(c => c.Date).ToDictionary(g => g.Key, g => g.ToList());

        actions.Children.Clear();
        void Act(FrameworkElement button)
        {
            button.Margin = new Thickness(8, 0, 0, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            actions.Children.Add(button);
        }
        if (at > 0) Act(Ui.Button("Today", () => Turn(0), "Pill"));
        var ahead = (all ?? new()).Where(c => string.CompareOrdinal(c.Date, today) >= 0).ToList();
        if (ahead.Count > 0) Act(Ui.Button("Add to calendar", () => Save(ahead), "Pill"));

        month.Children.Clear();
        var back = Ui.Round("chevron-left", () => Turn(at - 1), tooltip: "Previous month");
        var on = Ui.Round("chevron-right", () => Turn(at + 1), tooltip: "Next month");
        back.IsEnabled = at > 0;
        on.IsEnabled = at < Months - 1;
        on.Margin = new Thickness(8, 0, 0, 0);
        var turns = new StackPanel { Orientation = Orientation.Horizontal, Children = { back, on } };
        DockPanel.SetDock(turns, Dock.Right);
        var name = Ui.Text(Upcoming.Written($"{shown}-01", "MMMM yyyy"), "TitleText", "Text", 22, FontWeights.Bold);
        name.VerticalAlignment = VerticalAlignment.Center;
        month.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { turns, name } });

        var page = Upcoming.Page(shown, CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek);
        // A grid of its own: the names' row is not as tall as the days'.
        var names = new UniformGrid { Columns = 7, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var date in page.Take(7))
        {
            var day = Ui.Text(Upcoming.Written(date, "ddd"), "Meta", "Faint", 12, FontWeights.SemiBold);
            day.HorizontalAlignment = HorizontalAlignment.Center;
            names.Children.Add(day);
        }
        month.Children.Add(names);
        var grid = new UniformGrid { Columns = 7 };
        // Only the weeks with a day of this month in them: four to six.
        foreach (var date in page.Chunk(7).Where(w => w.Any(d => d.StartsWith(shown))).SelectMany(w => w))
            grid.Children.Add(date.StartsWith(shown) ? Day(date, days.GetValueOrDefault(date)) : new Border());
        month.Children.Add(grid);

        list.Children.Clear();
        var listed = days.Where(d => picked is null ? d.Key.StartsWith(shown) && string.CompareOrdinal(d.Key, today) >= 0 : d.Key == picked).OrderBy(d => d.Key, StringComparer.Ordinal).ToList();
        foreach (var (date, items) in listed) list.Children.Add(DayList(date, items));
        if (listed.Count > 0) return;
        list.Children.Add(all is null
            ? new Grid { Margin = new Thickness(0, 40, 0, 0), Children = { Ui.Spinner() } }
            : Ui.Empty("calendar", "Calendar", days.Count == 0 ? "Watch a series or save a film, and its coming dates show here." : "Nothing more out this month."));
    }

    /// <summary>A day: a bare number, or over the poster of the first thing out, how many there are in the corner; today's in a disc.</summary>
    FrameworkElement Day(string date, List<Coming>? items)
    {
        var number = Ui.Text(date[8..].TrimStart('0'), "Label", items is null ? string.CompareOrdinal(date, today) < 0 ? "Faint" : "Muted" : null, 14, FontWeights.SemiBold);
        number.HorizontalAlignment = HorizontalAlignment.Center;
        number.VerticalAlignment = VerticalAlignment.Center;
        if (items is not null) number.Foreground = Brushes.White;
        FrameworkElement mark = number;
        if (date == today)
        {
            number.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
            mark = Ui.Brushed(new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), HorizontalAlignment = HorizontalAlignment.Center, Child = number }, "Accent");
        }
        var gap = new Thickness(3);
        if (items is null)
        {
            mark.VerticalAlignment = VerticalAlignment.Center;
            return new Grid { Height = DayHeight, Margin = gap, Children = { mark } };
        }

        mark.VerticalAlignment = VerticalAlignment.Bottom;
        mark.Margin = new Thickness(0, 0, 0, 5);
        var first = items[0].Title;
        var box = new Grid
        {
            Height = DayHeight,
            Children = { Ui.Art(first.Poster ?? first.Wide, first.Name, double.NaN, DayHeight, 8, 200), new Border { CornerRadius = new CornerRadius(8), Background = OrderUi.FootFade }, mark },
            Opacity = string.CompareOrdinal(date, today) < 0 ? 0.45 : 1,
        };
        if (items.Count > 1)
        {
            var count = OrderUi.Tag($"{items.Count}", Brushes.White, Brushes.Black);
            count.HorizontalAlignment = HorizontalAlignment.Right;
            count.Margin = new Thickness(4);
            box.Children.Add(count);
        }
        if (date == picked) box.Children.Add(Ringed());
        var button = Ui.Button(box, () => { picked = picked == date ? null : date; Show(); }, "Lift", string.Join(", ", items.Select(i => i.Title.Name).Distinct()));
        button.Margin = gap;
        return button;
    }

    static Border Ringed()
    {
        var ring = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2) };
        ring.SetResourceReference(Border.BorderBrushProperty, "Text");
        return ring;
    }

    /// <summary>A day of the list: its date large at the side, and what it brings, a card each.</summary>
    FrameworkElement DayList(string date, List<Coming> items)
    {
        var tint = date == today ? "Accent" : null;
        var side = new StackPanel
        {
            Width = 54,
            Children = { Ui.Text(Upcoming.Written(date, "ddd"), "Meta", tint ?? "Faint", 13, FontWeights.SemiBold), Ui.Text(date[8..].TrimStart('0'), "TitleText", tint ?? "Text", 24, FontWeights.Bold) },
        };
        DockPanel.SetDock(side, Dock.Left);
        var cards = new StackPanel();
        foreach (var coming in items)
        {
            var name = Words.AsWritten(Ui.Text(coming.Title.Name, "Label", "Text", 14, FontWeights.SemiBold));
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var what = Ui.Text(coming.What, "Meta", "Muted", 12);
            what.TextTrimming = TextTrimming.CharacterEllipsis;
            what.Margin = new Thickness(0, 2, 0, 0);
            var art = Ui.Art(coming.Title.Poster ?? coming.Title.Wide, coming.Title.Name, 46, 68, 6);
            DockPanel.SetDock(art, Dock.Left);
            var row = new DockPanel { Children = { art, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0), Children = { name, what } } } };
            var button = Ui.Button(Ui.Card(row, padding: new Thickness(8)), () => shell.OpenTitle(coming.Title), "Row");
            button.Tag = 10;
            button.Margin = new Thickness(0, 0, 0, 8);
            cards.Children.Add(button);
        }
        return new DockPanel { Margin = new Thickness(0, 0, 0, 10), Children = { side, cards } };
    }

    /// <summary>The .ics of these dates, saved where the viewer says, then opened: the calendar app takes it in.</summary>
    internal static void Save(List<Coming> items)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "watchly-upcoming.ics", Filter = "Calendar file (*.ics)|*.ics", DefaultExt = ".ics" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, Upcoming.Ics(items));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warn("upcoming", $"calendar file: {e.Message}");
        }
    }
}
