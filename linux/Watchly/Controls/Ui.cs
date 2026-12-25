using System.Collections;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Watchly.Controls;

/// <summary>WPF's SetResourceReference, for code ported from windows/Watchly: the property follows the app resource.</summary>
public static class Res
{
    public static T SetResourceReference<T>(this T c, AvaloniaProperty property, string key) where T : Control
    {
        c.Bind(property, c.GetResourceObservable(key));
        return c;
    }

    public static IBrush Brush(string key) => Theme.Brush(key);

    /// <summary>
    /// WPF's IsVisibleChanged, which follows the ancestors too (a tab switch, a page or the player over this one):
    /// <paramref name="changed"/> once this is on the page, and as it or anything it sits in is hidden or shown.
    /// </summary>
    public static void OnShown(this Control c, Action changed)
    {
        var watched = new List<Visual>();
        void Moved(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty) Dispatcher.UIThread.Post(changed);
        }
        c.AttachedToVisualTree += (_, _) =>
        {
            foreach (var a in c.GetSelfAndVisualAncestors()) { a.PropertyChanged += Moved; watched.Add(a); }
            Dispatcher.UIThread.Post(changed);
        };
        c.DetachedFromVisualTree += (_, _) =>
        {
            foreach (var a in watched) a.PropertyChanged -= Moved;
            watched.Clear();
        };
    }
}

/// <summary>windows/Watchly/Controls/Ui.cs Motion: fades and short settles, opacity and transforms only.</summary>
public static class Motion
{
    public const double Fast = 167, Normal = 250;

    static readonly Easing Out = new CubicEaseOut();

    /// <summary>The fade each thing is in. A newer one ends it: left to run, the older set its own end over the newer's.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Visual, CancellationTokenSource> fading = new();

    static void EndFade(Visual e)
    {
        if (fading.TryGetValue(e, out var older)) older.Cancel();
    }

    public static void Fade(Visual e, double to, double ms = Fast, Action? done = null)
    {
        // A button fades by itself (App.axaml's transition). An animation over that, each setting the other off as it
        // ended, threw "The observable can only be subscribed once" when a row's arrows came and went.
        if (e.Transitions?.OfType<TransitionBase>().Any(t =>t.Property == Visual.OpacityProperty) == true)
        {
            e.Opacity = to;
            if (done is not null) DispatcherTimer.RunOnce(done, TimeSpan.FromMilliseconds(ms));
            return;
        }
        var a = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(ms),
            Easing = Out,
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, e.Opacity) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, to) } },
            },
        };
        EndFade(e);
        var mine = new CancellationTokenSource();
        fading.AddOrUpdate(e, mine);
        a.RunAsync(e, mine.Token).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (!mine.IsCancellationRequested) e.Opacity = to;
            done?.Invoke();
        }));
    }

    public static void Enter(Control e, double dy = 14, double dx = 0, double ms = Normal, double delay = 0)
    {
        var a = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(ms),
            Delay = TimeSpan.FromMilliseconds(delay),
            Easing = Out,
            FillMode = FillMode.Both,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, 0d), new Setter(TranslateTransform.XProperty, dx), new Setter(TranslateTransform.YProperty, dy) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, 1d), new Setter(TranslateTransform.XProperty, 0d), new Setter(TranslateTransform.YProperty, 0d) } },
            },
        };
        if (e.RenderTransform is null) e.RenderTransform = new TranslateTransform();
        EndFade(e);
        _ = a.RunAsync(e);
    }

    public static void Pop(Control e, double from = 0.96, double ms = Fast) => Enter(e, 6, 0, ms);
}

/// <summary>windows/Watchly/Controls/Ui.cs: small builders for the pieces every screen repeats, same names and arguments.</summary>
public static class Ui
{
    public const double Gutter = 24;
    public const double LiftRoom = 6;

    public static readonly FontFamily Sans = new("avares://Watchly/Assets/Fonts#Poppins");

    /// <summary>Item templates by the Windows app's names ("PosterCard", "RailCard", …); views add their own (ResumeCard).</summary>
    public static readonly Dictionary<string, Func<object, Control>> Templates = new()
    {
        ["PosterCard"] = o => PosterCard((Core.Title)o),
        ["RailCard"] = o => RailCard((Core.Title)o),
    };

    static FontWeight W(FontWeight? w, FontWeight fallback) => w ?? fallback;

    public static TextBlock Text(string text, string style, string? brush = null, double? size = null, FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text };
        t.Classes.Add(style);
        if (brush is not null) t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        if (size is not null) t.FontSize = size.Value;
        if (weight is not null) t.FontWeight = weight.Value;
        return t;
    }

    public static Icon Glyph(string kind, double size, string brush)
    {
        var icon = new Icon { Kind = kind, Size = size, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Icon.ForegroundProperty, brush);
        return icon;
    }

    public static Button Button(object content, Action onClick, string style = "Bare", string? tooltip = null)
    {
        var b = new Button { Content = content };
        b.Classes.Add("w");
        b.Classes.Add(style);
        if (tooltip is not null) ToolTip.SetTip(b, tooltip);
        b.Click += (_, e) => { e.Handled = true; onClick(); };
        return b;
    }

    public static Button Round(string icon, Action onClick, string iconBrush = "Text", string background = "SurfaceAlt", double size = 40, double iconSize = 18, string? tooltip = null)
    {
        var b = Button(Glyph(icon, iconSize, iconBrush), onClick, "Round", tooltip);
        b.Width = b.Height = size;
        b.CornerRadius = new CornerRadius(size / 2);
        b.SetResourceReference(TemplatedControl.BackgroundProperty, background);
        return b;
    }

    public static Border Card(Control child, string background = "Surface", double radius = 10, Thickness? padding = null)
    {
        var card = Brushed(new Border { Child = child, CornerRadius = new CornerRadius(radius), Padding = padding ?? new Thickness(12), BorderThickness = new Thickness(1) }, background);
        card.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        return card;
    }

    public static T Pill<T>(T border) where T : Border
    {
        border.SizeChanged += (_, e) => border.CornerRadius = new CornerRadius(Math.Min(e.NewSize.Height, e.NewSize.Width) / 2);
        return border;
    }

    public static T Brushed<T>(T border, string key) where T : Border
    {
        border.SetResourceReference(Border.BackgroundProperty, key);
        return border;
    }

    /// <summary>A shelf's heading: the name in bold, "See all ›" on the right.</summary>
    public static Control Head(string title, Action? seeAll, double sidePadding = Gutter)
    {
        var row = new DockPanel { Margin = new Thickness(sidePadding, 0, sidePadding - 10, 8 - LiftRoom), LastChildFill = false };
        var text = Text(title, "TitleText", "Text", 18, FontWeight.Bold);
        text.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(text, Dock.Left);
        row.Children.Add(text);
        if (seeAll is not null)
        {
            var link = Button(new StackPanel { Orientation = Orientation.Horizontal, Children = { Text("See all", "Meta"), Glyph("chevron-right", 16, "Muted") } }, seeAll, "Row");
            link.Padding = new Thickness(10, 6, 10, 6);
            DockPanel.SetDock(link, Dock.Right);
            row.Children.Add(link);
        }
        return row;
    }

    static ItemsControl Items(IEnumerable items, string template, Func<Panel> panel) => new()
    {
        ItemsSource = items,
        ItemTemplate = new FuncDataTemplate<object>((o, _) => o is null ? new Panel() : Templates[template](o), true),
        ItemsPanel = new FuncTemplate<Panel?>(panel),
        Focusable = false,
    };

    /// <summary>One horizontal shelf, virtualised; arrows page it on hover, Shift+wheel or a drag scrolls it.</summary>
    public static Control Rail(IEnumerable items, string template, double height, double sidePadding = Gutter)
    {
        var list = Items(items, template, () => new VirtualizingStackPanel { Orientation = Orientation.Horizontal });
        list.Margin = new Thickness(sidePadding, LiftRoom, sidePadding, LiftRoom);
        var rail = new ScrollViewer
        {
            Content = list,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Height = height + LiftRoom * 2,
        };
        PassWheel(rail);
        DragScroll(rail);
        var grid = new Grid { Background = Brushes.Transparent, Children = { rail } };

        Button Arrow(string icon, HorizontalAlignment side, int direction)
        {
            var b = Round(icon, () => PageRail(rail, direction), "Text", "SurfaceAlt", 40, 20);
            b.HorizontalAlignment = side;
            b.VerticalAlignment = VerticalAlignment.Top;
            b.Margin = new Thickness(6, LiftRoom + height * 0.32, 6, 0);
            b.Opacity = 0;
            b.IsHitTestVisible = false;
            return b;
        }
        var left = Arrow("chevron-left", HorizontalAlignment.Left, -1);
        var right = Arrow("chevron-right", HorizontalAlignment.Right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        void Arrows(bool on)
        {
            foreach (var b in new[] { left, right })
            {
                b.IsHitTestVisible = on;
                Motion.Fade(b, on ? 0.92 : 0, 140);
            }
        }
        grid.PointerEntered += (_, _) => Arrows(true);
        grid.PointerExited += (_, _) => Arrows(false);
        return grid;
    }

    const double CardStep = 176;

    static void PageRail(ScrollViewer rail, int direction)
    {
        var cards = Math.Max(1, Math.Floor(rail.Viewport.Width / CardStep));
        var target = Math.Clamp(rail.Offset.X + direction * cards * CardStep, 0, Math.Max(0, rail.Extent.Width - rail.Viewport.Width));
        SmoothScroll(rail, target);
    }

    static readonly Dictionary<ScrollViewer, double> animating = new();

    static void SmoothScroll(ScrollViewer rail, double to)
    {
        var from = rail.Offset.X;
        animating[rail] = to;
        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(12) };
        timer.Tick += (_, _) =>
        {
            if (!animating.TryGetValue(rail, out var current) || current != to) { timer.Stop(); return; }
            var t = Math.Min(1, (DateTime.UtcNow - started).TotalMilliseconds / 320);
            var eased = 1 - Math.Pow(1 - t, 3);
            rail.Offset = new Vector(from + (to - from) * eased, rail.Offset.Y);
            if (t >= 1)
            {
                timer.Stop();
                animating.Remove(rail);
            }
        };
        timer.Start();
    }

    /// <summary>The wheel goes on to the page unless Shift is held, which scrolls the shelf.</summary>
    public static void PassWheel(ScrollViewer rail)
    {
        rail.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
            {
                var d = Math.Abs(e.Delta.X) > 0 ? e.Delta.X : e.Delta.Y;
                rail.Offset = new Vector(Math.Clamp(rail.Offset.X - d * 120, 0, Math.Max(0, rail.Extent.Width - rail.Viewport.Width)), 0);
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>Avalonia's ScrollViewer already scrolls smoothly; kept so ported pages read the same.</summary>
    public static void SmoothWheel(ScrollViewer sv) { }

    /// <summary>Click and drag to swipe a shelf; past a few pixels the drag keeps the release from opening a card.</summary>
    public static void DragScroll(ScrollViewer rail)
    {
        Point? start = null;
        double origin = 0;
        var dragging = false;
        rail.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(rail).Properties.IsLeftButtonPressed) return;
            animating.Remove(rail);
            start = e.GetPosition(rail);
            origin = rail.Offset.X;
            dragging = false;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        rail.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (start is null) return;
            if (!e.GetCurrentPoint(rail).Properties.IsLeftButtonPressed) { start = null; return; }
            var dx = e.GetPosition(rail).X - start.Value.X;
            if (!dragging)
            {
                if (Math.Abs(dx) < 6) return;
                dragging = true;
                e.Pointer.Capture(rail);
            }
            rail.Offset = new Vector(Math.Clamp(origin - dx, 0, Math.Max(0, rail.Extent.Width - rail.Viewport.Width)), 0);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        rail.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (dragging)
            {
                e.Handled = true;
                e.Pointer.Capture(null);
            }
            dragging = false;
            start = null;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>Calibration knobs: how much of a long list is there at once, about two screens, and how much each time the window is idle.</summary>
    public const int AtOnce = 48;
    const int WhenIdle = 12;

    /// <summary>
    /// A long list put in a piece at a time: hundreds of rows built in one go stopped the window for a second. The rest
    /// follow while nothing else is waiting, and stop with the page.
    /// </summary>
    public static void Fill<T>(Control host, IReadOnlyList<T> items, Action<T> add, int atOnce = AtOnce)
    {
        var next = Math.Min(items.Count, atOnce);
        for (var i = 0; i < next; i++) add(items[i]);
        void More()
        {
            if (next >= items.Count) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!host.IsLoaded)
                {
                    void Back(object? s, Avalonia.Interactivity.RoutedEventArgs e) { host.Loaded -= Back; More(); }
                    host.Loaded += Back;
                    return;
                }
                for (var end = Math.Min(items.Count, next + WhenIdle); next < end; next++) add(items[next]);
                More();
            }, DispatcherPriority.ContextIdle);
        }
        More();
    }

    /// <summary>A wrapping grid of posters, columns sized to the window.</summary>
    public static ItemsControl Grid(IEnumerable<Core.Title> items, string template = "PosterCard", int atOnce = AtOnce)
    {
        var shown = new System.Collections.ObjectModel.ObservableCollection<Core.Title>();
        var list = Items(shown, template, () => new ColumnWrap { MinColumn = 150 });
        Fill(list, items as IReadOnlyList<Core.Title> ?? items.ToList(), shown.Add, atOnce);
        return list;
    }

    public static Control Spinner(double size = 22, string brush = "Accent")
    {
        var arc = new Arc { Width = size, Height = size, StartAngle = 0, SweepAngle = 270, StrokeThickness = Math.Max(2, size / 9), StrokeLineCap = PenLineCap.Round };
        arc.SetResourceReference(Shape.StrokeProperty, brush);
        arc.RenderTransform = new RotateTransform();
        var spin = new Animation
        {
            Duration = TimeSpan.FromSeconds(0.9),
            IterationCount = IterationCount.Infinite,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(RotateTransform.AngleProperty, 0d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(RotateTransform.AngleProperty, 360d) } },
            },
        };
        // Looping animations can't go through RunAsync; as a style it runs while the arc is shown.
        arc.Styles.Add(new Style(x => x.OfType<Arc>()) { Animations = { spin } });
        return arc;
    }

    public static Control Empty(string icon, string title, string text) => new StackPanel
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 48, 0, 48),
        Children =
        {
            Brushed(new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(32), Child = Glyph(icon, 24, "Faint"), Margin = new Thickness(0, 0, 0, 16), HorizontalAlignment = HorizontalAlignment.Center }, "SurfaceAlt"),
            Center(Text(title, "TitleText", "Text", 16)),
            Center(Wrap(Text(text, "Body", "Faint"), 320)),
        },
    };

    static T Center<T>(T e) where T : Control { e.HorizontalAlignment = HorizontalAlignment.Center; if (e is TextBlock t) t.TextAlignment = TextAlignment.Center; return e; }
    static TextBlock Wrap(TextBlock t, double max) { t.MaxWidth = max; t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 8, 0, 0); return t; }

    /// <summary>0..1, as the Windows app's bars.</summary>
    public static ProgressBar Bar(double value, double height = 3, string brush = "Accent")
    {
        var bar = new ProgressBar { Value = value, Height = height };
        bar.Classes.Add("Bar");
        bar.SetResourceReference(TemplatedControl.ForegroundProperty, brush);
        return bar;
    }

    /// <summary>A poster/still as a rounded picture over its name's colour.</summary>
    public static Control Art(string? url, string name, double width, double height, double radius = 12, int decode = 0, string? fallback = null)
    {
        var grid = new Grid { Width = width, Height = height };
        grid.Children.Add(new Border { CornerRadius = new CornerRadius(radius), Background = new SolidColorBrush(Hsl(Core.TitleText.HueOf(name), 0.34, 0.74)) });
        foreach (var layer in fallback == url ? new[] { url } : new[] { fallback, url })
            if (Core.History.IsRemote(layer))
                grid.Children.Add(new Border { CornerRadius = new CornerRadius(radius), ClipToBounds = true, Child = Images.View(layer, decode > 0 ? decode : (int)(width * 2)) });
        return grid;
    }

    public static Color Hsl(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    /// <summary>"Keanu Reeves" → "KR".</summary>
    public static string Initials(string name) =>
        string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

    /// <summary>core Artwork: the poster over a dark tint of the name's hue, the name on the tint until it lands.</summary>
    public static Control Poster(Core.Title t, double height, double radius = 6)
    {
        var tint = new Border
        {
            CornerRadius = new CornerRadius(radius),
            Background = new SolidColorBrush(Hsl(Core.TitleText.HueOf(t.Name), 0.42, 0.34)),
            Child = new TextBlock { Text = t.Name, Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10), MaxHeight = 60 },
        };
        var grid = new Grid { Height = height, Children = { tint } };
        if (Core.History.IsRemote(t.Poster))
            grid.Children.Add(new Border { CornerRadius = new CornerRadius(radius), ClipToBounds = true, Child = Images.View(t.Poster, 300) });
        if (t.Rating is { } rating)
            grid.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(6),
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.Parse("#B8000000")),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(4, 1), Background = Theme.Brush("Imdb"), Child = new TextBlock { Text = "IMDb", FontSize = 9, FontWeight = FontWeight.Black, Foreground = Brushes.Black } },
                        new TextBlock { Text = rating, Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeight.Bold, Margin = new Thickness(4, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            });
        return grid;
    }

    static Button TitleCard(Core.Title t, double width, double posterHeight, string under, double right)
    {
        var name = Text(t.Name, "Label", "Text", 13, FontWeight.SemiBold);
        name.Margin = new Thickness(0, 6, 0, 0);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var sub = Text(under, "Meta", "Faint", 12);
        sub.TextTrimming = TextTrimming.CharacterEllipsis;
        var b = Button(new StackPanel { Children = { Poster(t, posterHeight), name, sub } }, () => MainWindow.Shell.OpenTitle(t), "Lift", t.Name);
        b.Width = width;
        b.Margin = new Thickness(0, 0, right, 0);
        b.VerticalAlignment = VerticalAlignment.Top;
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.VerticalContentAlignment = VerticalAlignment.Top;
        return b;
    }

    /// <summary>Home's rows: the 2:3 poster, its name and its year.</summary>
    public static Button RailCard(Core.Title t) => TitleCard(t, 160, 240, t.Year ?? "", 16);

    /// <summary>Search results, lists, whole shelves: the poster with name and year · Series.</summary>
    public static Button PosterCard(Core.Title t) => TitleCard(t, 140, 210, $"{t.Year}{(t.Kind == "tv" ? " · Series" : "")}", 10);

    /// <summary>A page heading: the name large, an action slot on the right, the page under it.</summary>
    public static (Grid Root, StackPanel Actions, ContentControl Body) Screen(string title, Action? back = null)
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var header = new DockPanel { Margin = new Thickness(24, 24, 24, 14), LastChildFill = false };
        if (back is not null)
        {
            var button = Round("arrow-left", back, "Text", "Tint", 40, 20, "Back");
            button.Margin = new Thickness(0, 0, 14, 0);
            DockPanel.SetDock(button, Dock.Left);
            header.Children.Add(button);
        }
        var name = Text(title, "Display");
        name.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(name, Dock.Left);
        header.Children.Add(name);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 8 };
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        root.Children.Add(header);
        var body = new ContentControl { Focusable = false };
        Avalonia.Controls.Grid.SetRow(body, 1);
        root.Children.Add(body);
        return (root, actions, body);
    }

    /// <summary>A search field in its rounded surface: icon, box, and a slot for a clear button.</summary>
    public static (Border Box, TextBox Input, ContentControl Trailing) SearchField(string hint, double height = 50, double radius = 8)
    {
        var input = new TextBox { Watermark = hint, VerticalAlignment = VerticalAlignment.Center };
        input.Classes.Add("Field");
        var trailing = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        var dock = new DockPanel();
        var icon = Glyph("search", 20, "Faint");
        icon.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(trailing, Dock.Right);
        dock.Children.Add(icon);
        dock.Children.Add(trailing);
        dock.Children.Add(input);
        var box = Brushed(new Border { Height = height, CornerRadius = new CornerRadius(radius), Padding = new Thickness(14, 0, 12, 0), Child = dock, Cursor = new Cursor(StandardCursorType.Ibeam), BorderThickness = new Thickness(1) }, "TintLo");
        box.PointerPressed += (_, _) => input.Focus();
        box.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        input.GotFocus += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "Faint");
        input.LostFocus += (_, _) => box.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        return (box, input, trailing);
    }

    public static ToggleButton Chip(string label, bool on, Action onClick, string? icon = null, string style = "Chip", bool done = false)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var chip = new ToggleButton { IsChecked = on, Content = content };
        chip.Classes.Add("w");
        chip.Classes.Add(style);
        if (icon is not null)
        {
            var glyph = new Icon { Kind = icon, Size = 13, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            glyph.Bind(Icon.ForegroundProperty, chip.GetObservable(TemplatedControl.ForegroundProperty));
            content.Children.Add(glyph);
        }
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        if (done)
        {
            var tick = Glyph("check", 13, "Good");
            tick.Margin = new Thickness(5, 0, 0, 0);
            content.Children.Add(tick);
        }
        chip.Click += (_, _) => { chip.IsChecked = on; onClick(); };
        return chip;
    }

    /// <summary>The title's logo when there is one, else its name set large; the name shows until the logo lands.</summary>
    public static Control TitleMark(Core.Title title, double maxHeight, double maxWidth, double fontSize = 28, IBrush? colour = null)
    {
        var name = Text(title.Name, "Display", "Text", fontSize);
        if (colour is not null) name.Foreground = colour;
        name.TextWrapping = TextWrapping.Wrap;
        name.MaxWidth = maxWidth;
        name.HorizontalAlignment = HorizontalAlignment.Left;
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Children = { name } };
        if (!Core.History.IsRemote(title.Logo)) return grid;
        var image = new Image { Stretch = Stretch.Uniform, MaxHeight = maxHeight, MaxWidth = maxWidth, HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
        // Most logos are white: on a light page they need a dark halo to be seen at all.
        if (Watchly.Theme.IsLight) image.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 16, OffsetX = 0, OffsetY = 0, Opacity = 0.7 };
        grid.Children.Add(image);
        Images.Into(image, title.Logo, 600, ok =>
        {
            image.IsVisible = ok;
            name.IsVisible = !ok;
        });
        return grid;
    }

    static LinearGradientBrush Mask(RelativePoint from, RelativePoint to, params (byte Alpha, double At)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = from, EndPoint = to };
        foreach (var (alpha, at) in stops) brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 0, 0, 0), at));
        return brush;
    }

    static readonly RelativePoint Start = new(0, 0, RelativeUnit.Relative), Right = new(1, 0, RelativeUnit.Relative), Foot = new(0, 1, RelativeUnit.Relative);
    static readonly IBrush FadeLeft = Mask(Start, Right, (0, 0), (0x40, 0.1), (0xff, 0.35)), FadeFoot = Mask(Start, Foot, (0xff, 0.6), (0, 1));
    static readonly IBrush SoftLeft = Mask(Start, Right, (0, 0), (0x26, 0.1375), (0xff, 0.55)), SoftFoot = Mask(Start, Foot, (0xff, 0.45), (0, 1));

    /// <summary>Hero art fading into the page: gone at the left edge, whole by the middle; gone at the foot.</summary>
    /// <param name="soft">Over the cinematic backdrop: melting in from further, as the phone's featherWide.</param>
    public static Grid FadedArt(Control picture, bool soft = false) => new()
    {
        OpacityMask = soft ? SoftFoot : FadeFoot,
        Children = { new Grid { OpacityMask = soft ? SoftLeft : FadeLeft, Children = { picture } } },
    };


    /// <summary>core Facts: the IMDb badge, then year • runtime • genres.</summary>
    public static Control Facts(Core.Title title, int genres = 2)
    {
        var row = new WrapPanel();
        if (title.Rating is not null)
        {
            var badge = Brushed(new Border
            {
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 1, 5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "IMDb", FontSize = 11, FontWeight = FontWeight.Black, Foreground = Brushes.Black },
            }, "Imdb");
            var score = Text(title.Rating, "Meta", "Text", 13, FontWeight.SemiBold);
            score.Margin = new Thickness(6, 0, 14, 0);
            score.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(badge);
            row.Children.Add(score);
        }
        var facts = new[] { title.Year is { Length: > 9 } y ? y[..9] : title.Year, title.Runtime is { } runtime ? Core.Format.Runtime(runtime) : null }.Concat(title.Genres.Take(genres)).Where(f => !string.IsNullOrEmpty(f));
        var line = Text(string.Join("  •  ", facts), "Meta", "Text", 13);
        line.Opacity = 0.85;
        line.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(line);
        return row;
    }

    /// <summary>The TV's button: an icon and a word, the accent for the main action.</summary>
    public static Button Action(string label, string icon, Action onClick, bool primary = false, double width = double.NaN)
    {
        var fg = primary ? "OnAccent" : "Text";
        var words = Text(label, "Label", fg, 15, FontWeight.SemiBold);
        words.Margin = new Thickness(10, 0, 0, 0);
        var b = Button(new StackPanel { Orientation = Orientation.Horizontal, Children = { Glyph(icon, 18, fg), words } }, onClick, primary ? "PillGlow" : "Pill");
        b.Width = width;
        return b;
    }

    /// <summary>An icon over a word; a toggle that is on sits in a disc of <paramref name="onBrush"/>.</summary>
    public static Button IconAction(string icon, string label, Action onClick, bool on = false, string onBrush = "Good", double width = 84)
    {
        var disc = Brushed(new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Opacity = on ? 1 : 0 }, onBrush);
        var glyph = Glyph(icon, 22, "Text");
        if (on) glyph.Foreground = Brushes.White;
        var words = Text(label, "Meta", on ? onBrush : "Muted", 12, on ? FontWeight.SemiBold : FontWeight.Medium);
        words.HorizontalAlignment = HorizontalAlignment.Center;
        words.Margin = new Thickness(0, 4, 0, 0);
        var b = Button(new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 6),
            Children = { new Grid { Width = 40, Height = 40, Children = { disc, glyph } }, words },
        }, onClick, "Row");
        b.Width = width;
        return b;
    }

    public static Border Rule(double height = 16) => Brushed(new Border { Width = 1, Height = height, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center }, "Line");

    public static (string Label, string Fg, string Bg) HealthTone(int seeders) => Core.Search.Health(seeders) switch
    {
        "fast" => ("Fast", "Good", "GoodSoft"),
        "good" => ("Good", "Good", "GoodSoft"),
        "weak" => ("Weak", "Warn", "WarnSoft"),
        _ => ("No seeds", "Danger", "DangerSoft"),
    };

    /// <summary>A file, folder or address in whatever the desktop opens it with: xdg-open on Linux, open on a Mac.</summary>
    public static void Launch(string target) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false, ArgumentList = { target } });

    /// <summary>A web page in the browser. Only http(s).</summary>
    public static void Open(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
        try { Launch(uri.AbsoluteUri); } catch { }
    }

    /// <summary>A vertical page that scrolls, with the window's padding at the foot.</summary>
    public static ScrollViewer Scroll(Control content) => new() { Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
}

/// <summary>A WrapPanel sharing its width out in equal columns, as many as fit <see cref="MinColumn"/>.</summary>
public sealed class ColumnWrap : WrapPanel
{
    public double MinColumn { get; set; } = 520;
    public bool FillRow { get; set; }

    protected override Size MeasureOverride(Size available)
    {
        if (!double.IsInfinity(available.Width) && available.Width > 0)
        {
            var columns = Math.Max(1, Math.Floor(available.Width / MinColumn));
            var items = Children.Count(c => c.IsVisible);
            if (FillRow && items > 0) columns = Math.Min(columns, items);
            ItemWidth = Math.Floor(available.Width / columns);
        }
        return base.MeasureOverride(available);
    }
}
