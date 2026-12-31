using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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
        this.SetResourceReference(BackgroundProperty, "PageBg");
        Content = root;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (mode != Mode.Pick && profiles.Count > 0) Go(Mode.Pick);
            else onCancel?.Invoke();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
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
    public static Control Avatar(Profile p, double size) =>
        p.IsGuest ? Tile(Avatars.Of(p), p.Colour, size) : IconTile(IconOf(p), p.Colour, size);

    /// <summary>Its own picture when that is on this PC, else its person.</summary>
    static string IconOf(Profile p) => Avatars.Picture(p.Icon) is not null ? p.Icon! : Avatars.PersonOf(p);

    /// <summary>A person or saved picture filling its tile; the tile's rounded corners clip it.</summary>
    public static Control IconTile(string icon, string colourHex, double size) =>
        Avatars.Picture(icon) is { } picture
            ? Tiled(new Image { Source = picture, Stretch = Stretch.UniformToFill }, colourHex, size)
            : Tile(Avatars.Art(icon), colourHex, size);

    public static Control Tile(AvatarArt art, string colourHex, double size) =>
        Tiled(new Image { Source = art.Image, Stretch = Stretch.Fill }, colourHex, size);

    static Control Tiled(Control face, string colourHex, double size)
    {
        if (!Color.TryParse(colourHex, out var colour)) colour = Color.FromRgb(0xe5, 0x09, 0x14);
        var radius = new CornerRadius(size * 0.22);
        var tile = new Border
        {
            Width = size, Height = size, CornerRadius = radius, ClipToBounds = true,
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

    Control Picker()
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
        var heading = Ui.Text(managing ? "Manage profiles" : "Who's watching?", "Display", "Text", 44, FontWeight.Bold);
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
    static Control Tile(string name, Control face, string? badge, Action onClick)
    {
        var art = new Grid { Children = { face } };
        if (badge is not null)
            art.Children.Add(new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8),
                Child = new Icon { Kind = badge, Size = 16, Foreground = Brushes.White },
            });
        var label = Ui.Text(name, "TitleText", "Faint", 18, FontWeight.Medium);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.Margin = new Thickness(0, 14, 0, 0);
        var b = Ui.Button(new StackPanel { Width = 140, Children = { art, label } }, onClick, "Lift", name);
        b.Margin = new Thickness(14, 0, 14, 0);
        b.PointerEntered += (_, _) => { label.SetResourceReference(TextBlock.ForegroundProperty, "Text"); label.FontWeight = FontWeight.Bold; };
        b.PointerExited += (_, _) => { label.SetResourceReference(TextBlock.ForegroundProperty, "Faint"); label.FontWeight = FontWeight.Medium; };
        return b;
    }

    Control Editor()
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
                    BorderBrush = chosen ? Res.Brush("Accent") : Brushes.Transparent,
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
                swatch.CornerRadius = new CornerRadius(21);
                swatch.Background = new SolidColorBrush(Color.Parse(c));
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
        var link = new TextBox { Watermark = "Link to an image", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        link.Classes.Add("Field");
        var linkBox = Ui.Card(link, "Surface", 8, new Thickness(14, 0, 14, 0));
        linkBox.Height = 44;
        linkBox.Margin = new Thickness(0, 10, 0, 0);
        linkBox.IsVisible = false;
        link.KeyDown += (_, e) =>
        {
            var text = link.Text?.Trim() ?? "";
            if (e.Key != Key.Enter || text.Length == 0) return;
            e.Handled = true;
            UsePicture(text);
            link.Text = "";
            linkBox.IsVisible = false;
        };
        var fromPc = Ui.Action("From PC", "image", async () =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Pick a picture",
                FileTypeFilter = new[] { new FilePickerFileType("Pictures") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp" } } },
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) UsePicture(path);
        });
        var fromUrl = Ui.Action("From URL", "link", () =>
        {
            linkBox.IsVisible = !linkBox.IsVisible;
            if (linkBox.IsVisible) link.Focus();
        });
        fromUrl.Margin = new Thickness(10, 0, 0, 0);
        var ownPicture = new StackPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { fromPc, fromUrl } }, linkBox } };

        var input = new TextBox { Watermark = "Name", Text = name, MaxLength = 20, FontSize = 16 };
        input.Classes.Add("Field");
        input.TextChanged += (_, _) => { name = input.Text ?? ""; Refresh(); };
        var field = Ui.Card(input, "Surface", 8, new Thickness(14, 0, 14, 0));
        field.Height = 50;
        input.Loaded += (_, _) => Dispatcher.UIThread.Post(() => { input.Focus(); input.SelectAll(); });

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

        var heading = Ui.Text(editing is null ? "Add a profile" : "Edit profile", "Display", "Text", 32, FontWeight.Bold);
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

    Control PinPad()
    {
        var p = target!;
        var line = Ui.Text("", "Body", null, 15);
        line.HorizontalAlignment = HorizontalAlignment.Center;
        line.Margin = new Thickness(0, 6, 0, 22);
        var box = PinBox();
        var card = Ui.Card(box, "Surface", 8, new Thickness(12, 6, 12, 6));
        var wrong = false;
        var look = PinWait(line, p.Id, wait =>
        {
            // Dimmed and read-only rather than disabled, which would drop the keyboard, and Escape with it.
            var shut = box.IsReadOnly = wait is not null;
            card.Opacity = shut ? 0.4 : 1;
            line.Text = wait ?? (wrong ? "That's not the PIN. Try again." : "Enter your PIN to open this profile.");
            line.SetResourceReference(TextBlock.ForegroundProperty, shut || wrong ? "Danger" : "Muted");
        });
        // Opens on the fourth digit — nobody wants to reach for Enter after a PIN.
        box.TextChanged += (_, _) =>
        {
            var pin = box.Text ?? "";
            if (pin.Length < 4) return;
            if (Profiles.TryPin(p.Id, pin))
            {
                unlocked();
                return;
            }
            wrong = true;
            box.Text = "";
            look();
        };
        box.Loaded += (_, _) => Dispatcher.UIThread.Post(() => box.Focus());
        var name = Ui.Text(p.Name, "Display", "Text", 32, FontWeight.Bold);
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
            hint.IsVisible = false;
            Button show = null!;
            show = Ui.Button(Ui.Text("Show hint", "Label", "Text", 14), () =>
            {
                show.IsVisible = false;
                hint.IsVisible = true;
                box.Focus();
            }, "Row");
            show.Padding = new Thickness(14, 8, 14, 8);
            show.CornerRadius = new CornerRadius(18);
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
    public static Action PinWait(Control on, string id, Action<string?> show)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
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

    /// <summary>Four digits, shown as dots. Its Text is the PIN, TextChanged its PasswordChanged.</summary>
    public static TextBox PinBox()
    {
        var box = new TextBox { MaxLength = 4, Width = 196, FontSize = 26, PasswordChar = '•', TextAlignment = TextAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
        box.Classes.Add("Field");
        box.AddHandler(TextInputEvent, (_, e) => { if (e.Text is { } t && !t.All(char.IsDigit)) e.Handled = true; }, RoutingStrategies.Tunnel);
        box.PastingFromClipboard += (_, e) => e.Handled = true;
        return box;
    }

    static Control Spaced(Control e)
    {
        e.Margin = new Thickness(12, 0, 0, 0);
        return e;
    }

    static Control Centered(Control e)
    {
        e.HorizontalAlignment = HorizontalAlignment.Center;
        e.VerticalAlignment = VerticalAlignment.Center;
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = e };
    }
}
