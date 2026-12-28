using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Watchly.Controls;

/// <summary>A stand-in: the studio's name. The studio pages bring the real one, with the logo.</summary>
public static class StudioLogo
{
    public static FrameworkElement Make(Core.Studio studio, double maxWidth, double maxHeight, bool plate)
    {
        var name = Words.AsWritten(Ui.Text(studio.Name, "Label", "Text", 13, FontWeights.SemiBold));
        name.MaxWidth = maxWidth;
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.VerticalAlignment = VerticalAlignment.Center;
        if (!plate) return name;
        name.Foreground = Brushes.White;
        return new Border { CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x29)), Child = name };
    }
}
