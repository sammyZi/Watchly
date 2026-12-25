using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Watchly.Controls;
using Watchly.Core;
using Watchly.Engine;

namespace Watchly.Views;

/// <summary>
/// src/screens/DownloadsScreen.tsx: what is downloading now, with pause, stop
/// and per-file skip, and everything already saved grouped by show and season.
/// windows/Watchly/Views/DownloadsView.xaml and its code, built in code: the XAML's bindings
/// and triggers are each card's Refresh, run when its download says something changed.
/// </summary>
public sealed class DownloadsView : UserControl
{
    readonly MainWindow shell = MainWindow.Shell;
    readonly HashSet<string> openShows = new();
    readonly TextBox AddBox;
    readonly TextBlock FolderText = Ui.Text("", "Meta", "Faint", 12);
    readonly TextBlock SavedHeading = Ui.Text("SAVED", "Overline");
    readonly ColumnWrap SavedList = new() { MinColumn = 480 };
    readonly ContentControl EmptySlot = new() { Focusable = false };

    public DownloadsView()
    {
        // The heading: the accent's download badge, then the page's name.
        var badge = Ui.Brushed(new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 12, 0), Child = Ui.Glyph("download", 17, "Accent") }, "AccentSoft");
        var name = Ui.Text("Downloads", "Display");
        name.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(badge, Dock.Left);
        var header = new DockPanel { Margin = new Thickness(24, 20, 24, 12), Children = { badge, name } };

        // BitTorrent-style: paste a magnet or pick a .torrent and it downloads everything in it.
        AddBox = new TextBox { Watermark = "Paste a magnet link or .torrent URL to download it", VerticalAlignment = VerticalAlignment.Center };
        AddBox.Classes.Add("Field");
        AddBox.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) Add((AddBox.Text ?? "").Trim()); }, RoutingStrategies.Tunnel);
        var linkIcon = Ui.Glyph("link", 16, "Faint");
        linkIcon.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(linkIcon, Dock.Left);
        var add = Ui.Button(Ui.Text("Add", "Label", "OnAccent", 15, FontWeight.SemiBold), () => Add((AddBox.Text ?? "").Trim()), "PillAccent");
        add.Height = 38;
        add.CornerRadius = new CornerRadius(19);
        add.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(add, Dock.Right);
        var browse = Ui.Button(IconLabel("file", 14, ".torrent", 6), Browse, "Pill", "Open a .torrent file");
        browse.Height = 38;
        browse.CornerRadius = new CornerRadius(19);
        DockPanel.SetDock(browse, Dock.Right);
        var addBar = Ui.Brushed(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 0, 6, 0),
            Height = 50,
            Margin = new Thickness(0, 4, 0, 10),
            // Any torrent at all isn't for a kids profile. The pages are built again when kids mode changes.
            IsVisible = !KidsMode.On,
            Child = new DockPanel { Children = { linkIcon, add, browse, AddBox } },
        }, "Surface");

        // Where new downloads land, changeable right here as well as in Settings.
        var change = Ui.Button(Ui.Text("Change", "Label", "Accent", 12, FontWeight.SemiBold), () => ChangeFolder(null));
        change.VerticalAlignment = VerticalAlignment.Center;
        change.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(change, Dock.Right);
        var drive = Ui.Glyph("hard-drive", 13, "Faint");
        drive.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(drive, Dock.Left);
        FolderText.FontWeight = FontWeight.Normal;
        FolderText.TextTrimming = TextTrimming.CharacterEllipsis;
        FolderText.VerticalAlignment = VerticalAlignment.Center;
        var folderRow = new DockPanel { Margin = new Thickness(4, 0, 0, 18), Children = { change, drive, FolderText } };

        var activeList = new ItemsControl
        {
            ItemsSource = Downloads.Instance.Live,
            ItemTemplate = new FuncDataTemplate<ActiveDownload>((row, _) => row is null ? new Panel() : ActiveCard(row), false),
            ItemsPanel = new FuncTemplate<Panel?>(() => new ColumnWrap { MinColumn = 560, FillRow = true }),
            Focusable = false,
        };
        SavedHeading.Margin = new Thickness(4, 8, 0, 12);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel { Margin = new Thickness(24, 0, 24, 120), Children = { addBar, folderRow, activeList, SavedHeading, SavedList, EmptySlot } },
        };
        Grid.SetRow(scroll, 1);
        Content = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { header, scroll } };

        Downloads.Instance.Live.CollectionChanged += (_, _) => RenderSaved();
        SavedDownloads.Changed += () => Dispatcher.UIThread.Post(RenderSaved);
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && IsVisible) { RenderSaved(); ShowFolder(); } };
        shell.SettingsChanged += ShowFolder;
        RenderSaved();
        ShowFolder();
    }

    /// <summary>An icon in Muted and a word, as the XAML's pill contents.</summary>
    static StackPanel IconLabel(string icon, double size, string label, double gap, Icon? glyph = null, TextBlock? text = null)
    {
        glyph ??= new Icon();
        glyph.Kind = icon;
        glyph.Size = size;
        glyph.SetResourceReference(Icon.ForegroundProperty, "Muted");
        text ??= new TextBlock();
        text.Text = label;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Margin = new Thickness(gap, 0, 0, 0);
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, text } };
    }

    /// <summary>SetResourceReference only when the key changes: cards repaint every second.</summary>
    static void Paint(Control c, AvaloniaProperty property, string key)
    {
        if (c.Tag as string == key) return;
        c.Tag = key;
        c.SetResourceReference(property, key);
    }

    /// <summary>Runs <paramref name="refresh"/> on the UI thread whenever the item says something changed.</summary>
    static void Follow(System.ComponentModel.INotifyPropertyChanged item, Action refresh) =>
        item.PropertyChanged += (_, _) =>
        {
            if (Dispatcher.UIThread.CheckAccess()) refresh();
            else Dispatcher.UIThread.Post(refresh);
        };

    void ShowFolder()
    {
        FolderText.Text = $"Saving to {shell.Settings.DownloadDir}";
        ToolTip.SetTip(FolderText, shell.Settings.DownloadDir);
    }

    async void ChangeFolder(ActiveDownload? failed)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var dir = shell.Settings.DownloadDir;
        var start = Directory.Exists(dir) ? await storage.TryGetFolderFromPathAsync(dir) : null;
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Where should downloads go?", SuggestedStartLocation = start });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } path) return;
        shell.ChangeSettings(shell.Settings with { DownloadFolder = path });
        // A download that failed on the old folder picks the new one up straight away.
        if (failed is { HasError: true }) _ = Downloads.Instance.Retry(failed);
    }

    async void Browse()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Download a torrent",
            FileTypeFilter = new[] { new FilePickerFileType("Torrent files") { Patterns = new[] { "*.torrent" } } },
        });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) Add(path);
    }

    void Add(string source)
    {
        if (!TitleText.IsTorrentSource(source))
        {
            shell.Toast("That is not a magnet link or a .torrent", true);
            return;
        }
        AddBox.Clear();
        Downloads.Instance.Start(new DownloadJob { Uri = source, All = true, Title = TitleText.TitleOf(source) });
    }

    /// <summary>Linux: the file manager opens on the folder; there is no Explorer /select to point at the file.</summary>
    static void Reveal(string path)
    {
        try
        {
            var dir = path;
            if (File.Exists(path)) dir = Path.GetDirectoryName(path) ?? path;
            else Directory.CreateDirectory(path);
            Ui.Launch(dir);
        }
        catch { }
    }

    // ── The live card: artwork, stage, progress, swarm, controls, queue ──

    Control ActiveCard(ActiveDownload row)
    {
        var tint = new Border { CornerRadius = new CornerRadius(6) };
        var art = new Grid
        {
            Width = 84,
            Height = 126,
            Children = { tint, new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = Images.View(row.Poster, 168) } },
        };
        DockPanel.SetDock(art, Dock.Left);

        var counts = Ui.Text("", "Meta", "Accent", 12);
        counts.Margin = new Thickness(8, 3, 0, 0);
        DockPanel.SetDock(counts, Dock.Right);
        var headline = Ui.Text("", "Label", "Text", 17, FontWeight.SemiBold);
        headline.TextTrimming = TextTrimming.CharacterEllipsis;

        var spinner = Ui.Spinner(13);
        spinner.Margin = new Thickness(0, 0, 8, 0);
        var stage = Ui.Text("", "Meta", null, 12);

        var overallText = Ui.Text("", "Label", "Text", 15, FontWeight.SemiBold);
        overallText.Margin = new Thickness(12, 0, 0, 0);
        overallText.MinWidth = 40;
        overallText.TextAlignment = TextAlignment.Right;
        overallText.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(overallText, Dock.Right);
        var overall = Ui.Bar(0, 6);
        overall.Maximum = 100;
        overall.VerticalAlignment = VerticalAlignment.Center;

        var eta = Ui.Text("", "Meta", "Muted", 12);
        eta.FontWeight = FontWeight.Normal;
        eta.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(eta, Dock.Right);
        var size = Ui.Text("", "Meta", "Muted", 12);
        size.FontWeight = FontWeight.Normal;
        size.TextTrimming = TextTrimming.CharacterEllipsis;
        var swarm = Ui.Text("", "Meta", "Faint", 11);
        swarm.FontWeight = FontWeight.Normal;
        swarm.Margin = new Thickness(0, 4, 0, 0);

        var words = new StackPanel
        {
            Margin = new Thickness(16, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                new DockPanel { Children = { counts, headline } },
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { spinner, stage } },
                new DockPanel { Margin = new Thickness(0, 14, 0, 0), Children = { overallText, overall } },
                new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { eta, size } },
                swarm,
            },
        };
        var top = new DockPanel { Children = { art, words } };

        // What went wrong, where it can be fixed.
        var fix = Ui.Button(IconLabel("folder", 13, "Change folder", 6), () => ChangeFolder(row), "Pill");
        fix.Height = 32;
        fix.CornerRadius = new CornerRadius(16);
        fix.Margin = new Thickness(10, 0, 0, 0);
        fix.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(fix, Dock.Right);
        var cross = Ui.Glyph("x", 14, "Danger");
        cross.VerticalAlignment = VerticalAlignment.Top;
        cross.Margin = new Thickness(0, 1, 8, 0);
        DockPanel.SetDock(cross, Dock.Left);
        var errorText = Ui.Text("", "Meta", "Danger", 12);
        errorText.FontWeight = FontWeight.Normal;
        errorText.TextWrapping = TextWrapping.Wrap;
        errorText.VerticalAlignment = VerticalAlignment.Center;
        var error = Ui.Brushed(new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10),
            Margin = new Thickness(0, 14, 0, 0),
            Child = new DockPanel { Children = { fix, cross, errorText } },
        }, "DangerSoft");

        var pauseIcon = new Icon();
        var pauseText = new TextBlock();
        var pause = Ui.Button(IconLabel("pause", 15, "Pause", 8, pauseIcon, pauseText), async () =>
        {
            if (row.HasError) await Downloads.Instance.Retry(row);
            else if (row.Paused) await Downloads.Instance.Resume(row);
            else await Downloads.Instance.Pause(row);
        }, "Pill");
        var stop = Ui.Button(IconLabel("x", 15, "Stop", 8), () =>
            shell.Confirm("Stop download?", $"{row.Headline} will be removed. Finished files stay; unfinished ones are deleted.", "Stop",
                () => _ = Downloads.Instance.Stop(row), "x"), "Pill");
        var open = Ui.Round("folder", () => Reveal(row.SaveDirOrDefault()), "Muted", "Control", 40, 16, "Show in folder");
        pause.HorizontalAlignment = stop.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(stop, 2);
        Grid.SetColumn(open, 4);
        var controls = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*,8,Auto"), Margin = new Thickness(0, 14, 0, 0), Children = { pause, stop, open } };

        // The phone's per-download order: everything at once, or episode by episode.
        ToggleButton Order(string label, string tip, bool inOrder)
        {
            var chip = new ToggleButton { Content = label, Height = 32 };
            chip.Classes.Add("w");
            chip.Classes.Add("ChoiceChip");
            ToolTip.SetTip(chip, tip);
            // Picking one switches; picking the one already on keeps it on.
            chip.Click += (_, _) =>
            {
                chip.IsChecked = row.InOrder == inOrder;
                if (row.InOrder != inOrder) _ = Downloads.Instance.SetOrder(row, inOrder);
            };
            return chip;
        }
        var fastest = Order("Fastest", "Every file at once — done soonest overall", false);
        var ordered = Order("In order", "The next episode first, so you can start watching while the rest come", true);
        ordered.Margin = new Thickness(8, 0, 0, 0);
        var order = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Children = { fastest, ordered } };

        var chevron = Ui.Glyph("chevron-up", 16, "Faint");
        DockPanel.SetDock(chevron, Dock.Right);
        var fileCount = Ui.Text("", "Meta", "Faint", 11);
        var queueToggle = Ui.Button(new DockPanel { Children = { chevron, fileCount } }, () => row.QueueOpen = !row.QueueOpen);
        queueToggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        queueToggle.Margin = new Thickness(0, 10, 0, 4);
        // A season's episodes in as many columns as the card is wide.
        var queueList = new ItemsControl
        {
            ItemsSource = row.Queue,
            ItemTemplate = new FuncDataTemplate<QueueFile>((file, _) => file is null ? new Panel() : QueueRow(row, file), false),
            ItemsPanel = new FuncTemplate<Panel?>(() => new ColumnWrap { MinColumn = 340 }),
            Focusable = false,
        };
        var queue = new StackPanel { Children = { Ui.Brushed(new Border { Height = 1, Margin = new Thickness(0, 14, 0, 0) }, "Line"), queueToggle, queueList } };

        string? hueOf = null;
        void Refresh()
        {
            if (hueOf != row.Headline)
            {
                hueOf = row.Headline;
                tint.Background = new SolidColorBrush(Ui.Hsl(TitleText.HueOf(row.Headline ?? ""), 0.34, 0.74));
            }
            counts.Text = row.Counts;
            headline.Text = row.Headline;
            ToolTip.SetTip(headline, row.Headline);
            spinner.IsVisible = row.Starting;
            stage.Text = row.Stage;
            Paint(stage, TextBlock.ForegroundProperty, row.HasError ? "Danger" : row.Paused ? "Muted" : "Accent");
            overallText.Text = $"{row.Overall:0}%";
            overall.Value = row.Overall;
            eta.Text = row.EtaLine;
            size.Text = row.SizeLine;
            swarm.Text = row.SwarmLine;
            swarm.IsVisible = !string.IsNullOrEmpty(row.SwarmLine);
            error.IsVisible = row.HasError;
            errorText.Text = row.Error;
            pauseIcon.Kind = row.HasError ? "rotate-cw" : row.Paused ? "play" : "pause";
            pauseText.Text = row.HasError ? "Retry" : row.Paused ? "Resume" : "Pause";
            order.IsVisible = queue.IsVisible = row.HasQueue;
            fastest.IsChecked = row.Fastest;
            ordered.IsChecked = row.OrderedChip;
            chevron.Kind = row.QueueOpen ? "chevron-up" : "chevron-down";
            queueList.IsVisible = row.QueueOpen;
            fileCount.Text = $"{row.Queue.Count} FILES";
        }
        Follow(row, Refresh);
        row.Queue.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(Refresh);
        Refresh();

        return Ui.Brushed(new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 14, 14),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Children = { top, error, controls, order, queue } },
        }, "Surface");
    }

    /// <summary>One file in a season download: DownloadsScreen's queue row.</summary>
    Control QueueRow(ActiveDownload row, QueueFile file)
    {
        var num = Ui.Text(file.Mark, "Label", null, 12, FontWeight.SemiBold);
        num.HorizontalAlignment = HorizontalAlignment.Center;
        num.VerticalAlignment = VerticalAlignment.Center;
        var mark = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(8), Child = num };
        DockPanel.SetDock(mark, Dock.Left);

        var actionIcon = new Icon { Size = 16 };
        var action = Ui.Button(actionIcon, async () =>
        {
            if (!Downloads.Instance.Live.Contains(row)) return;
            if (file.IsOff) await Downloads.Instance.Include(row, file.Index);
            else if (file.IsDone && Downloads.FilePath(row, file.Index) is { } path) shell.PlayLocal(path, file.Title);
            else await Downloads.Instance.Skip(row, file.Index);
        }, "Round");
        action.Width = action.Height = 32;
        action.CornerRadius = new CornerRadius(16);
        action.Background = Brushes.Transparent;
        DockPanel.SetDock(action, Dock.Right);

        var name = Ui.Text(file.Title, "Label", null, 14, FontWeight.Medium);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(name, file.Name);
        var percentText = Ui.Text("", "Meta", "Accent", 12);
        percentText.Margin = new Thickness(8, 0, 0, 0);
        percentText.MinWidth = 34;
        percentText.TextAlignment = TextAlignment.Right;
        DockPanel.SetDock(percentText, Dock.Right);
        var bar = Ui.Bar(0);
        bar.Maximum = 100;
        bar.VerticalAlignment = VerticalAlignment.Center;
        var progress = new DockPanel { Margin = new Thickness(0, 4, 0, 0), Children = { percentText, bar } };
        var detail = Ui.Text("", "Meta", "Faint", 12);
        detail.FontWeight = FontWeight.Normal;

        void Refresh()
        {
            Paint(mark, Border.BackgroundProperty, file.IsDone ? "GoodSoft" : file.IsActive ? "AccentSoft" : "Control");
            Paint(num, TextBlock.ForegroundProperty, file.IsDone ? "Good" : file.IsActive ? "Accent" : "Faint");
            Paint(name, TextBlock.ForegroundProperty, file.IsOff ? "Faint" : "Text");
            actionIcon.Kind = file.IsOff ? "plus" : file.IsDone ? "play" : "x";
            Paint(actionIcon, Icon.ForegroundProperty, file.IsOff || file.IsDone ? "Accent" : "Faint");
            ToolTip.SetTip(action, file.State);
            progress.IsVisible = file.IsActive;
            percentText.Text = $"{file.Percent:0}%";
            bar.Value = file.Percent;
            detail.IsVisible = !file.IsActive;
            detail.Text = file.Detail;
        }
        Follow(file, Refresh);
        Refresh();

        return new DockPanel
        {
            Margin = new Thickness(0, 6, 18, 6),
            Children =
            {
                mark,
                action,
                new StackPanel { Margin = new Thickness(12, 0), VerticalAlignment = VerticalAlignment.Center, Children = { name, progress, detail } },
            },
        };
    }

    // ── Saved ──

    static string ShowTitle(SavedDownload d)
    {
        if (!string.IsNullOrEmpty(d.TitleName)) return d.TitleName!;
        var name = TitleText.SearchableName(d.Name);
        return name.Length > 0 ? name : d.Name;
    }

    static string SeasonLabel(int? season) => season is null ? "" : season == 0 ? "Specials" : $"Season {season}";

    void RenderSaved()
    {
        var items = SavedDownloads.Load();
        SavedList.Children.Clear();
        SavedHeading.IsVisible = items.Count > 0;
        EmptySlot.Content = items.Count == 0 && Downloads.Instance.Live.Count == 0
            ? Ui.Empty("download", "Nothing saved yet", KidsMode.On ? "Nothing downloaded yet. Download from a title's page, and it plays here without a connection."
                : "Downloads you start live here until you delete them. Paste a magnet link above to download any torrent.")
            : null;

        var shows = items
            .GroupBy(ShowTitle)
            .Select(g => (Title: g.Key, Poster: g.Select(d => d.Poster).FirstOrDefault(p => p is not null), Seasons: g
                .GroupBy(d => Search.ParseEpisode(d.Name)?.Season)
                .OrderBy(s => s.Key ?? 999)
                .Select(s => (Season: s.Key, Items: s.OrderBy(d => Search.ParseEpisode(d.Name)?.Episode ?? Search.ParseAbsolute(d.Name) ?? 0).ThenBy(d => d.Name, Comparer<string>.Create(Format.Natural)).ToList()))
                .ToList()));

        foreach (var show in shows)
        {
            var count = show.Seasons.Sum(s => s.Items.Count);
            if (count == 1)
            {
                SavedList.Children.Add(SavedRow(show.Seasons[0].Items[0], false));
                continue;
            }
            var open = openShows.Contains(show.Title);
            var meta = show.Seasons.Count > 1 ? $"{show.Seasons.Count} seasons · {count} episodes"
                : show.Seasons[0].Season is not null ? $"{SeasonLabel(show.Seasons[0].Season)} · {count} episodes"
                : $"{count} files";

            var head = new DockPanel();
            var art = Ui.Art(show.Poster, show.Title, 44, 66, 8);
            DockPanel.SetDock(art, Dock.Left);
            head.Children.Add(art);
            var paths = show.Seasons.SelectMany(s => s.Items).Select(d => d.Path).ToList();
            var delete = Ui.Round("trash-2", () => shell.Confirm("Delete downloads?", $"{show.Title} will be removed from this list and from disk.", "Delete",
                () => SavedDownloads.Remove(paths)), "Faint", "Control", 32, 15, $"Delete {show.Title}");
            DockPanel.SetDock(delete, Dock.Right);
            head.Children.Add(delete);
            var chevron = Ui.Glyph(open ? "chevron-up" : "chevron-down", 16, "Faint");
            chevron.Margin = new Thickness(8, 0, 8, 0);
            DockPanel.SetDock(chevron, Dock.Right);
            head.Children.Add(chevron);
            head.Children.Add(new StackPanel
            {
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children = { Ui.Text(show.Title, "Label", "Text", 14, FontWeight.SemiBold), Ui.Text(meta, "Meta") },
            });
            var title = show.Title;
            var toggle = Ui.Button(head, () =>
            {
                if (!openShows.Remove(title)) openShows.Add(title);
                RenderSaved();
            }, "Row");
            toggle.Padding = new Thickness(6);
            toggle.Margin = new Thickness(-6);
            toggle.CornerRadius = new CornerRadius(8);

            var stack = new StackPanel { Children = { toggle } };
            if (open)
            {
                foreach (var season in show.Seasons)
                {
                    if (show.Seasons.Count > 1 && season.Season is not null)
                    {
                        var label = Ui.Text(SeasonLabel(season.Season).ToUpperInvariant(), "Overline", "Muted");
                        label.Margin = new Thickness(0, 10, 0, 2);
                        stack.Children.Add(label);
                    }
                    foreach (var entry in season.Items) stack.Children.Add(SavedRow(entry, true));
                }
            }
            var card = Ui.Card(stack, "Surface", 10, new Thickness(12));
            card.Margin = new Thickness(0, 0, 12, 12);
            card.VerticalAlignment = VerticalAlignment.Top;
            SavedList.Children.Add(card);
        }
    }

    Control SavedRow(SavedDownload entry, bool nested)
    {
        var at = Search.ParseEpisode(entry.Name);
        var ep = at is null ? Search.ParseAbsolute(entry.Name) is int n ? $"Episode {n}" : null
            : at.Value.Season == 0 ? $"Special {at.Value.Episode}" : $"Episode {at.Value.Episode}";
        var dock = new DockPanel();
        if (!nested)
        {
            var art = Ui.Art(entry.Poster, entry.TitleName ?? entry.Name, 44, 66, 8);
            DockPanel.SetDock(art, Dock.Left);
            dock.Children.Add(art);
        }
        var delete = Ui.Round("trash-2", () => shell.Confirm("Delete download?", $"{ShowTitle(entry)} will be removed from this list and from disk.", "Delete",
            () => SavedDownloads.Remove(new[] { entry.Path })), "Faint", "Control", 32, 15, "Delete");
        var reveal = Ui.Round("folder", () => Reveal(entry.Path), "Muted", "Control", 32, 14, "Show in folder");
        reveal.Margin = new Thickness(0, 0, 6, 0);
        var play = Ui.Brushed(new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Margin = new Thickness(0, 0, 8, 0), Child = new Grid { Children = { Ui.Glyph("play", 16, "OnAccent") } } }, "Accent");
        foreach (var e in new Control[] { delete, reveal, play })
        {
            DockPanel.SetDock(e, Dock.Right);
            dock.Children.Add(e);
        }
        var name = Ui.Text(nested && ep is not null ? ep : ShowTitle(entry), "Label", "Text", 14, FontWeight.SemiBold);
        ToolTip.SetTip(name, entry.Name);
        dock.Children.Add(new StackPanel
        {
            Margin = new Thickness(nested ? 0 : 12, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                name,
                Ui.Text(string.Join(" · ", new[] { nested ? null : ep, entry.Size > 0 ? Format.Bytes(entry.Size) : null, Format.Ago(entry.At) }.Where(s => s is not null)), "Meta"),
            },
        });
        var button = Ui.Button(dock, () => shell.PlayLocal(entry.Path, Path.GetFileNameWithoutExtension(entry.Name)), "Row");
        // Padding out toward the card's edge, taken back as margin: the wash has room, and nothing moves.
        button.Padding = new Thickness(6);
        button.CornerRadius = new CornerRadius(8);
        if (nested)
        {
            button.Margin = new Thickness(-6, 2, -6, -6);
            return button;
        }
        button.Margin = new Thickness(-6);
        var card = Ui.Card(button, "Surface", 10, new Thickness(12));
        card.Margin = new Thickness(0, 0, 12, 12);
        card.VerticalAlignment = VerticalAlignment.Top;
        return card;
    }
}

static class ActiveDownloadExtensions
{
    public static string SaveDirOrDefault(this ActiveDownload row) => row.SaveDir.Length > 0 ? row.SaveDir : AppSettings.Load().DownloadDir;
}
