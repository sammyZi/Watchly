using Avalonia.Controls;
using Watchly.Core;

namespace Watchly.Views;

// STUB: replaced by the port of windows/Watchly/Views/HomeView.
public sealed class HomeView : UserControl
{
    public HomeView() { }
}
public sealed record ResumeTile(Title Title, HistoryItem Item, int Index, double Progress, string? Stamp);
