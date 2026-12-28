using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Watchly.Core;

namespace Watchly.Controls;

/// <summary>
/// windows/Watchly/Controls/Words.cs: every TextBlock in the viewer's language, translated where it is shown rather than
/// where it is made. A button's or a tooltip's words are a TextBlock too, so nothing has to ask. Each block keeps the
/// English it was given, so another language can be put on the screens already open.
/// </summary>
public static class Words
{
    sealed class Shown
    {
        public string English = "";
        public string Text = "";
        public bool AsWritten;
    }

    static readonly ConditionalWeakTable<TextBlock, Shown> known = new();

    public static void Start()
    {
        TextBlock.TextProperty.Changed.AddClassHandler<TextBlock>((t, _) => Show(t));
        // One made in another language, coming back on screen.
        Control.LoadedEvent.AddClassHandler<TextBlock>((t, _) => Show(t));
    }

    static void Show(TextBlock t)
    {
        var shown = known.GetOrCreateValue(t);
        if (shown.AsWritten) return;
        var now = t.Text ?? "";
        // Set by code since it was last translated: that is the English now.
        if (now != shown.Text) shown.English = now;
        var next = I18n.Tr(shown.English);
        shown.Text = next;
        // Not Text = next, which would cut a binding: a button's words come by one.
        if (next != now) t.SetCurrentValue(TextBlock.TextProperty, next);
    }

    /// <summary>What someone else wrote — a review, a story, a name — stays as it is: a short one could be one of the app's own phrases.</summary>
    public static TextBlock AsWritten(TextBlock t)
    {
        var shown = known.GetOrCreateValue(t);
        shown.AsWritten = true;
        // It was translated the moment it was given its text.
        if (t.Text == shown.Text) t.Text = shown.English;
        return t;
    }

    /// <summary>The screens open now in the language just picked.</summary>
    public static void Again(Visual root)
    {
        foreach (var t in root.GetVisualDescendants().OfType<TextBlock>()) Show(t);
    }
}
