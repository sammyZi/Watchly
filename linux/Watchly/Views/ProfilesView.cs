using Avalonia.Controls;
using Watchly.Core;

namespace Watchly.Views;

// STUB: replaced by the port of windows/Watchly/Views/ProfilesView.
public sealed class ProfilesView : UserControl
{
    public ProfilesView(Action<Profile> onPick, Action? onCancel, Action<Profile> onRemoved) { }
    public static Control Avatar(Profile p, double size) => new Border { Width = size, Height = size };
}
