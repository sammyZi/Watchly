using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>mobile Home.kt ReleaseSheet: every release a title was played from, newest first, each with its size and where it was left; picking one goes on with it.</summary>
public sealed class ReleasesView : UserControl
{
    public ReleasesView(string name, List<HistoryItem> releases)
    {
        var shell = MainWindow.Shell;
        var (root, _, body) = Ui.Screen(name, () => shell.CloseLayer(this));
        var list = new StackPanel { Margin = new Thickness(24, 0, 24, 32), MaxWidth = 760 };
        foreach (var item in releases)
        {
            var index = item.LastFileIndex!.Value;
            var label = Words.AsWritten(Ui.Text(item.TorrentName ?? item.Title, "Label", "Text", 14, FontWeight.SemiBold));
            label.TextWrapping = TextWrapping.Wrap;
            var size = item.Files?.FirstOrDefault(f => f.Index == index)?.Size;
            var hint = Ui.Text(string.Join("  ·  ", new[] { size > 0 ? Format.Bytes(size.Value) : null, History.Stamp(item) }.OfType<string>()), "Meta", "Muted", 12);
            hint.Margin = new Thickness(0, 4, 0, 0);
            var row = Ui.Button(Ui.Card(new StackPanel { Children = { label, hint } }, padding: new Thickness(16, 12, 16, 12)), () => { shell.CloseLayer(this); shell.PlayFile(item, index); }, "Row");
            row.CornerRadius = new CornerRadius(10);
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.Margin = new Thickness(0, 0, 0, 8);
            list.Children.Add(row);
        }
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
        Ui.SmoothWheel(scroll);
        body.Content = scroll;
        Content = root;
    }
}
