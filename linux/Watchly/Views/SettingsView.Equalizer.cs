using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>
/// windows/Watchly/Views/SettingsView.Equalizer.cs: Settings, Experimental: the equalizer, off until asked for. The same
/// bars as in the player.
/// </summary>
public sealed partial class SettingsView
{
    /// <summary>Kept, so a picked sound's bars glide there over the page's redraw.</summary>
    EqBars? bars;

    void ExperimentalPage()
    {
        if (bars is null)
        {
            bars = new EqBars(S) { Height = 220, Margin = new Thickness(0, 18, 0, 0) };
            bars.SetResourceReference(EqBars.InkProperty, "Text");
            bars.SetResourceReference(EqBars.LitProperty, "Accent");
            bars.Changed += (next, done) => { if (done) Set(next); };
        }
        else (bars.Parent as Panel)?.Children.Remove(bars);
        bars.Show(S);

        var sound = S.EqualizerOn ? Equalizer.Sounds.FirstOrDefault(s => s.Key == S.EqPreset) : null;
        var about = Ui.Text("Changes how films sound here. Switch between sounds while a film plays, beside its audio tracks.", "Meta", "Faint", 13);
        about.TextWrapping = TextWrapping.Wrap;
        about.Margin = new Thickness(0, 0, 0, 14);
        var chips = new WrapPanel();
        foreach (var s in Equalizer.Sounds.Prepend(null))
        {
            var chip = Ui.Chip(s?.Label ?? "Off", s == sound, () => Set(S.WithSound(s?.Key)));
            chip.Margin = new Thickness(0, 0, 8, 8);
            chips.Children.Add(chip);
        }
        // Its height is kept, so nothing jumps.
        var foot = new DockPanel { Height = 40, Margin = new Thickness(0, 8, 0, 0) };
        if (sound?.Key == Equalizer.Own && S.EqOwnGains.Any(g => g != 0))
        {
            var flat = Ui.Chip("Reset", false, () => Set(S with { EqOwn = new() }));
            flat.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(flat, Dock.Right);
            foot.Children.Add(flat);
        }
        var does = Ui.Text(sound?.About ?? "", "Meta", "Faint", 13);
        does.VerticalAlignment = VerticalAlignment.Center;
        foot.Children.Add(does);
        page.Children.Add(Group("Equalizer", new StackPanel { MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left, Children = { about, chips, bars, foot } }));
    }
}
