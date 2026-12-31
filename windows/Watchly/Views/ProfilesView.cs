using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>
/// Who's watching — the TV's and the phone's profile screen (tv Pages.kt ProfilesScreen): pick a
/// profile or Guest, add one, manage them, and a PIN pad for a locked one. Over the whole window,
/// at every launch and whenever the rail's avatar is clicked.
/// </summary>
public sealed class ProfilesView : UserControl
{
    enum Mode { Pick, Manage, Edit, Pin }

    readonly Action<Profile> onPick;
    readonly Action? onCancel;
    readonly Action<Profile> onRemoved;
    readonly Grid root = new();
    List<Profile> profiles = Profiles.Load();
    Mode mode;
    /// <summary>The profile being edited (null: a new one) or unlocked.</summary>
    Profile? target;

    public ProfilesView(Action<Profile> onPick, Action? onCancel, Action<Profile> onRemoved)
    {
        this.onPick = onPick;
        this.onCancel = onCancel;
        this.onRemoved = onRemoved;
        mode = profiles.Count == 0 ? Mode.Edit : Mode.Pick;
        SetResourceReference(BackgroundProperty, "PageBg");
        Content = root;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (mode != Mode.Pick && profiles.Count > 0) Go(Mode.Pick);
            else onCancel?.Invoke();
            e.Handled = true;
        };
        Render();
    }

    void Go(Mode next, Profile? profile = null)
    {
        mode = next;
        target = profile;
        profiles = Profiles.Load();
        Render();
    }

    void Render()
    {
        root.Children.Clear();
        root.Children.Add(mode switch
        {
            Mode.Pick or Mode.Manage => Picker(),
            Mode.Edit => Editor(),
            _ => PinPad(),
        });
    }

    /// <summary>core Avatar: the profile's face on the raised page colour, washed with its colour.</summary>
    public static FrameworkElement Avatar(Profile p, double size) =>
        p.IsGuest ? Tile(Avatars.Of(p), p.Colour, size) : IconTile(IconOf(p), p.Colour, size);

    /// <summary>Its own picture when that is on this PC, else its person.</summary>
    static string IconOf(Profile p) => Avatars.Picture(p.Icon) is not null ? p.Icon! : Avatars.PersonOf(p);

    /// <summary>A person or saved picture filling its tile, as a brush so the corners clip it.</summary>
    public static FrameworkElement IconTile(string icon, string colourHex, double size) =>
        Avatars.Picture(icon) is { } picture
            ? Tiled(new Border { CornerRadius = new CornerRadius(size * 0.22), Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill } }, colourHex, size)
            : Tile(Avatars.Art(icon), colourHex, size);

    public static FrameworkElement Tile(AvatarArt art, string colourHex, double size) =>
        Tiled(new Image { Source = art.Image, Stretch = Stretch.Fill }, colourHex, size);

    static FrameworkElement Tiled(UIElement face, string colourHex, double size)
    {
        Color colour;
        try { colour = (Color)ColorConverter.ConvertFromString(colourHex); }
        catch { colour = Color.FromRgb(0xe5, 0x09, 0x14); }
        var radius = new CornerRadius(size * 0.22);
        var tile = new Border
        {
            Width = size, Height = size, CornerRadius = radius,
            Child = new Grid
            {
                Children =
                {
                    new Border { CornerRadius = radius, Background = new SolidColorBrush(Color.FromArgb(0x48, colour.R, colour.G, colour.B)) },
                    face,
                },
            },
        };
        tile.SetResourceReference(Border.BackgroundProperty, "SurfaceAlt");
        return tile;
    }

    FrameworkElement Picker()
    {
        var managing = mode == Mode.Manage;
        var tiles = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var p in profiles)
            tiles.Children.Add(Tile(p.Name, Avatar(p, 130), managing ? "edit-2" : p.Pin is not null ? "lock" : null, () => Open(p)));
        if (!managing) tiles.Children.Add(Tile("Guest", Avatar(Profiles.Guest, 130), null, () => Locked(Profiles.Guard(profiles), () => onPick(Profiles.Guest))));
        if (!managing && profiles.Count < Profiles.Most)
        {
            var plus = Ui.Card(Ui.Glyph("plus", 48, "Muted"), "Surface", 16);
            plus.Width = plus.Height = 130;
            tiles.Children.Add(Tile("Add profile", plus, null, () => Locked(Profiles.Guard(profiles), () => Go(Mode.Edit))));
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 48, 0, 0) };
        buttons.Children.Add(Ui.Action(managing ? "Done" : "Manage profiles", managing ? "check" : "edit-2", () => Go(managing ? Mode.Pick : Mode.Manage)));
        if (onCancel is not null && !managing)
        {
            var back = Ui.Action("Back", "arrow-left", onCancel);
            back.Margin = new Thickness(14, 0, 0, 0);
            buttons.Children.Add(back);
        }
        var heading = Ui.Text(managing ? "Manage profiles" : "Who's watching?", "Display", "Text", 44, FontWeights.Bold);
        heading.HorizontalAlignment = HorizontalAlignment.Center;
        heading.Margin = new Thickness(0, 0, 0, 44);
        return Centered(new StackPanel { Children = { heading, tiles, buttons } });
    }

    void Open(Profile p)
    {
        var own = p.Pin is not null ? p : null;
        // Under Manage profiles: a locked one is changed or deleted only with its PIN too, any other with the guard's.
        if (mode == Mode.Manage) Locked(own ?? Profiles.Guard(profiles), () => Go(Mode.Edit, p));
        else Locked(own, () => onPick(p));
    }

    /// <summary>What the PIN being asked for opens.</summary>
    Action unlocked = () => { };

    /// <summary><paramref name="then"/>, once <paramref name="by"/>'s PIN is right; at once where there is none to ask.</summary>
    void Locked(Profile? by, Action then)
    {
        unlocked = then;
        if (by is null) then();
        else Go(Mode.Pin, by);
    }

    /// <summary>A face over a name; the name lights up under the pointer, as the TV's does under focus.</summary>
    static FrameworkElement Tile(string name, FrameworkElement face, string? badge, Action onClick)
    {
        var art = new Grid { Children = { face } };
        if (badge is not null)
        {
            var mark = Ui.Glyph(badge, 16, "Text");
            mark.Foreground = Brushes.White;
            art.Children.Add(new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8), Child = mark,
            });
        }
        var label = Ui.Text(name, "TitleText", "Faint", 18, FontWeights.Medium);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.Margin = new Thickness(0, 14, 0, 0);
        var b = Ui.Button(new StackPanel { Width = 140, Children = { art, label } }, onClick, "Lift", name);
        b.Margin = new Thickness(14, 0, 14, 0);
        b.MouseEnter += (_, _) => { label.SetResourceReference(TextBlock.ForegroundProperty, "Text"); label.FontWeight = FontWeights.Bold; };
        b.MouseLeave += (_, _) => { label.SetResourceReference(TextBlock.ForegroundProperty, "Faint"); label.FontWeight = FontWeights.Medium; };
        return b;
    }

    FrameworkElement Editor()
    {
        var editing = target;
        var name = editing?.Name ?? "";
        var colour = editing?.Colour ?? Profiles.Colours[0];
        var icon = editing is not null ? IconOf(editing) : Avatars.Icons[0];
        var kids = editing?.Kids ?? false;
        var kidsRow = new StackPanel { Orientation = Orientation.Horizontal };
        var kidsHint = Ui.Text("", "Meta", "Faint", 13);
        kidsHint.Margin = new Thickness(0, 8, 0, 0);
        kidsHint.TextWrapping = TextWrapping.Wrap;
        void RefreshKids()
        {
            kidsRow.Children.Clear();
            var on = Ui.Chip("Kids profile", kids, () => { kids = true; RefreshKids(); }, kids ? "check" : null, "ChoiceChip");
            on.Margin = new Thickness(0, 0, 8, 0);
            kidsRow.Children.Add(on);
            kidsRow.Children.Add(Ui.Chip("Everything", !kids, () => { kids = false; RefreshKids(); }, style: "ChoiceChip"));
            kidsHint.Text = kids
                ? "Family films and series only. No addons, stream search or links — give your own profile a PIN so it stays that way."
                : "Every title, addons and stream search included.";
        }
        RefreshKids();
        var preview = new ContentControl { VerticalAlignment = VerticalAlignment.Top };
        var faces = new WrapPanel();
        var swatches = new StackPanel { Orientation = Orientation.Horizontal };
        void Refresh()
        {
            preview.Content = IconTile(icon, colour, 160);
            faces.Children.Clear();
            foreach (var emoji in Avatars.Icons)
            {
                var chosen = emoji == icon;
                var face = Ui.Button(new Border
                {
                    BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(14), Padding = new Thickness(2),
                    BorderBrush = chosen ? (Brush)FindResource("Accent") : Brushes.Transparent,
                    Child = IconTile(emoji, colour, 50),
                }, () => { icon = emoji; Refresh(); });
                face.Margin = new Thickness(0, 0, 6, 6);
                faces.Children.Add(face);
            }
            swatches.Children.Clear();
            foreach (var c in Profiles.Colours)
            {
                var swatch = Ui.Button(c == colour ? Ui.Glyph("check", 20, "OnAccent") : new Border(), () => { colour = c; Refresh(); }, "Solid", "Colour");
                swatch.Width = swatch.Height = 42;
                swatch.Tag = 21;
                swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
                swatch.Margin = new Thickness(0, 0, 12, 0);
                swatches.Children.Add(swatch);
            }
        }
        Refresh();

        async void UsePicture(string source)
        {
            if (await Avatars.SavePicture(source) is not { } saved)
            {
                MainWindow.Shell.Toast("Couldn't load that picture", true);
                return;
            }
            icon = saved;
            Refresh();
        }
        var link = new TextBox { Style = (Style)FindResource("Field"), Tag = "Link to an image", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        var linkBox = Ui.Card(link, "Surface", 8, new Thickness(14, 0, 14, 0));
        linkBox.Height = 44;
        linkBox.Margin = new Thickness(0, 10, 0, 0);
        linkBox.Visibility = Visibility.Collapsed;
        link.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || link.Text.Trim().Length == 0) return;
            e.Handled = true;
            UsePicture(link.Text.Trim());
            link.Clear();
            linkBox.Visibility = Visibility.Collapsed;
        };
        var fromPc = Ui.Action("From PC", "image", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp", Title = "Pick a picture" };
            if (dialog.ShowDialog() == true) UsePicture(dialog.FileName);
        });
        var fromUrl = Ui.Action("From URL", "link", () =>
        {
            linkBox.Visibility = linkBox.IsVisible ? Visibility.Collapsed : Visibility.Visible;
            if (linkBox.Visibility == Visibility.Visible) link.Focus();
        });
        fromUrl.Margin = new Thickness(10, 0, 0, 0);
        var ownPicture = new StackPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { fromPc, fromUrl } }, linkBox } };

        var input = new TextBox { Style = (Style)FindResource("Field"), Tag = "Name", Text = name, MaxLength = 20, FontSize = 16 };
        input.TextChanged += (_, _) => { name = input.Text; Refresh(); };
        var field = Ui.Card(input, "Surface", 8, new Thickness(14, 0, 14, 0));
        field.Height = 50;
        input.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };

        void Save()
        {
            if (editing is null) onPick(Profiles.Add(name, colour, icon, kids));
            else
            {
                MainWindow.Shell.ProfileEdited(Profiles.Edit(editing.Id, name, colour, icon, kids));
                Go(Mode.Pick);
            }
        }
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) Save(); };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 30, 0, 0) };
        buttons.Children.Add(Ui.Action("Save", "check", Save, primary: true));
        if (profiles.Count > 0) buttons.Children.Add(Spaced(Ui.Action("Cancel", "x", () => Go(Mode.Pick))));
        if (editing is not null)
            buttons.Children.Add(Spaced(Ui.Action("Delete profile", "trash-2", () => MainWindow.Shell.Confirm($"Delete {editing.Name}?", null, "Delete", () =>
            {
                Profiles.Remove(editing.Id);
                onRemoved(editing);
                Go(Mode.Pick);
            }))));

        var heading = Ui.Text(editing is null ? "Add a profile" : "Edit profile", "Display", "Text", 32, FontWeights.Bold);
        var hint = Ui.Text(editing is null ? "Its own library, My List and resume points." : "Change the name, the face or the colour.", "Meta", "Faint", 14);
        hint.Margin = new Thickness(0, 4, 0, 20);
        var faceLabel = Ui.Text("ICON", "Overline", "Faint");
        faceLabel.Margin = new Thickness(0, 22, 0, 10);
        var colourLabel = Ui.Text("COLOUR", "Overline", "Faint");
        colourLabel.Margin = new Thickness(0, 16, 0, 10);
        var kidsLabel = Ui.Text("KIDS", "Overline", "Faint");
        kidsLabel.Margin = new Thickness(0, 16, 0, 10);
        var form = new StackPanel { Width = 600, Margin = new Thickness(48, 0, 0, 0), Children = { heading, hint, field, faceLabel, faces, ownPicture, colourLabel, swatches, kidsLabel, kidsRow, kidsHint, buttons } };
        return Centered(new StackPanel { Orientation = Orientation.Horizontal, Children = { preview, form } });
    }

    FrameworkElement PinPad()
    {
        var p = target!;
        var line = Ui.Text("", "Body", null, 15);
        line.HorizontalAlignment = HorizontalAlignment.Center;
        line.Margin = new Thickness(0, 6, 0, 22);
        var box = PinBox();
        var card = Ui.Card(box, "Surface", 8, new Thickness(12, 6, 12, 6));
        var wrong = false;
        var shut = false;
        var look = PinWait(line, p.Id, wait =>
        {
            shut = wait is not null;
            // Dimmed rather than disabled, which would drop the keyboard, and Escape with it.
            card.Opacity = shut ? 0.4 : 1;
            line.Text = wait ?? (wrong ? "That's not the PIN. Try again." : "Enter your PIN to open this profile.");
            line.SetResourceReference(TextBlock.ForegroundProperty, shut || wrong ? "Danger" : "Muted");
        });
        // Opens on the fourth digit — nobody wants to reach for Enter after a PIN.
        box.PasswordChanged += (_, _) =>
        {
            if (shut && box.Password.Length > 0) box.Clear();
            if (box.Password.Length < 4) return;
            if (Profiles.TryPin(p.Id, box.Password))
            {
                unlocked();
                return;
            }
            wrong = true;
            box.Clear();
            look();
        };
        box.Loaded += (_, _) => box.Focus();
        var name = Ui.Text(p.Name, "Display", "Text", 32, FontWeights.Bold);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.Margin = new Thickness(0, 16, 0, 0);
        var face = Avatar(p, 110);
        face.HorizontalAlignment = HorizontalAlignment.Center;
        var back = Ui.Action("Back", "arrow-left", () => Go(Mode.Pick));
        back.HorizontalAlignment = HorizontalAlignment.Center;
        back.Margin = new Thickness(0, 24, 0, 0);
        var pad = new StackPanel { Children = { face, name, line, card } };
        if (p.Hint is { } words)
        {
            var hint = Words.AsWritten(Ui.Text(words, "Body", "Text", 15));
            hint.MaxWidth = 300;
            hint.TextAlignment = TextAlignment.Center;
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            hint.Margin = new Thickness(0, 14, 0, 0);
            hint.Visibility = Visibility.Collapsed;
            Button show = null!;
            show = Ui.Button(Ui.Text("Show hint", "Label", "Text", 14), () =>
            {
                show.Visibility = Visibility.Collapsed;
                hint.Visibility = Visibility.Visible;
                box.Focus();
            }, "Row");
            show.Padding = new Thickness(14, 8, 14, 8);
            show.Tag = 999;
            show.HorizontalAlignment = HorizontalAlignment.Center;
            show.Margin = new Thickness(0, 8, 0, 0);
            pad.Children.Add(show);
            pad.Children.Add(hint);
        }
        pad.Children.Add(back);
        return Centered(pad);
    }

    /// <summary>
    /// Tells <paramref name="show"/> how long <paramref name="id"/>'s PIN can't be tried for, in words, twice a second until
    /// it can, then null. Told once here; the answer looks again, after a wrong try. Stops with <paramref name="on"/>.
    /// </summary>
    public static Action PinWait(FrameworkElement on, string id, Action<string?> show)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        void Look()
        {
            var left = Profiles.PinWaitLeft(id);
            timer.IsEnabled = left > 0;
            show(left > 0 ? $"Too many wrong tries. Try again in {Format.Clock((left + 999) / 1000)}" : null);
        }
        timer.Tick += (_, _) => Look();
        on.Unloaded += (_, _) => timer.Stop();
        Look();
        return Look;
    }

    /// <summary>Four digits, shown as dots.</summary>
    public static PasswordBox PinBox()
    {
        var box = new PasswordBox
        {
            MaxLength = 4, Width = 196, FontSize = 26, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, PasswordChar = '•',
        };
        box.SetResourceReference(ForegroundProperty, "Text");
        box.SetResourceReference(PasswordBox.CaretBrushProperty, "Accent");
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsDigit);
        DataObject.AddPastingHandler(box, (_, e) => e.CancelCommand());
        return box;
    }

    static FrameworkElement Spaced(FrameworkElement e)
    {
        e.Margin = new Thickness(12, 0, 0, 0);
        return e;
    }

    static FrameworkElement Centered(FrameworkElement e)
    {
        e.HorizontalAlignment = HorizontalAlignment.Center;
        e.VerticalAlignment = VerticalAlignment.Center;
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = e };
    }
}
