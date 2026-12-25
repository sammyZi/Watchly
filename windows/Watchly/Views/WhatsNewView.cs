using System.Windows;
using System.Windows.Controls;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>What this version brings (<see cref="WhatsNew"/>): once after an update, and again from Settings.</summary>
public sealed class WhatsNewView : UserControl
{
    public WhatsNewView(Action onDone)
    {
        SetResourceReference(BackgroundProperty, "PageBg");
        var words = new StackPanel { MaxWidth = 640, Margin = new Thickness(40), VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Ui.Text("What's new", "Display", "Text", 34, FontWeights.ExtraBold));
        var version = Ui.Text($"New in version {Updates.Version}", "Meta", "Accent", 15, FontWeights.SemiBold);
        version.Margin = new Thickness(0, 4, 0, 24);
        words.Children.Add(version);
        foreach (var f in WhatsNew.Now)
        {
            var text = Ui.Text(f.Text, "Meta", "Muted", 14);
            text.TextWrapping = TextWrapping.Wrap;
            var icon = Ui.Glyph(f.Icon, 26, "Accent");
            icon.Margin = new Thickness(0, 0, 18, 0);
            DockPanel.SetDock(icon, Dock.Left);
            words.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 18), Children = { icon, new StackPanel { Children = { Ui.Text(f.Title, "Label", "Text", 16, FontWeights.Bold), text } } } });
        }
        var go = Ui.Button(Ui.Text("Continue", "Label", "OnAccent", 15, FontWeights.SemiBold), onDone, "PillGlow");
        go.HorizontalAlignment = HorizontalAlignment.Left;
        go.Margin = new Thickness(0, 8, 0, 0);
        words.Children.Add(go);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = words };
    }
}
