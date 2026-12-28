using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Watchly.Views;

namespace Watchly.Controls;

/// <summary>windows/Watchly/Controls/Filters.cs: a line of filters, as Search and a studio's page have them.</summary>
public static class Filters
{
    /// <summary>One filter: a chip saying what it is set to, red while it leaves anything out, with its list under it. The first option is "any".</summary>
    public static ToggleButton Pick<T>(IReadOnlyList<(T Value, string Label)> options, T now, Action<T> pick)
    {
        var at = Math.Max(0, options.ToList().FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, now)));
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        for (var i = 0; i < options.Count; i++)
        {
            var (value, label) = options[i];
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.CheckBox, IsChecked = i == at };
            item.Click += (_, _) => pick(value);
            menu.Items.Add(item);
        }
        ToggleButton chip = null!;
        // The click ticks or unticks the chip itself: put back, it says only whether the filter leaves something out.
        chip = Ui.Chip(options[at].Label, at > 0, () => { chip.IsChecked = at > 0; menu.Open(chip); });
        chip.ContextMenu = menu;
        var arrow = Ui.Glyph("chevron-down", 14, at > 0 ? "OnAccent" : "Muted");
        arrow.Margin = new Thickness(6, 0, 0, 0);
        ((StackPanel)chip.Content!).Children.Add(arrow);
        return chip;
    }

    /// <summary>The chips on one line that scrolls when the window is narrow; <paramref name="clear"/>, while any filter is on, is a cross after them that never scrolls away.</summary>
    public static Control Row(IEnumerable<Control> chips, Action? clear)
    {
        var strip = OrderUi.Strip(chips.Select(c => { c.Margin = new Thickness(0, 0, 8, 0); return c; }));
        ((StackPanel)strip.Content!).Margin = new Thickness(Ui.Gutter, 0, clear is null ? Ui.Gutter - 8 : -8, 0);
        var line = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
        if (clear is not null)
        {
            var cross = Ui.Round("x", clear, "Text", "Tint", 36, 18, "Clear");
            cross.Margin = new Thickness(8, 0, Ui.Gutter, 0);
            DockPanel.SetDock(cross, Dock.Right);
            line.Children.Add(cross);
        }
        line.Children.Add(strip);
        return line;
    }
}
