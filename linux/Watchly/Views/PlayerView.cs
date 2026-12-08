using Avalonia.Controls;
using Watchly.Core;

namespace Watchly.Views;

// STUB: replaced by the port of windows/Watchly/Views/PlayerView.
public sealed class PlayerView : UserControl
{
    public static void Warm() { }
    public event Action? Exited;
    public event Action<double, string>? TorBoxFailed;
    public Task Closed => Task.CompletedTask;
    public PlayerView(PlaybackRequest request) { }
    public void HandleKey(Avalonia.Input.KeyEventArgs e) { }
    public void RequestExit() => Exited?.Invoke();
    public Task Shutdown() => Task.CompletedTask;
}
