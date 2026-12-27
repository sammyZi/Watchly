using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Watchly.Controls;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>
/// src/screens/HistoryScreen.tsx: history, watch later and favourites. Each
/// history row is a torrent that expands to its episodes, so a season pack can
/// be resumed at any of them.
/// </summary>
public sealed class LibraryView : UserControl, IDisposable
{
    readonly MainWindow shell = MainWindow.Shell;
    readonly StackPanel actions;
    readonly StackPanel tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 4, 24, 8) };
    readonly ContentControl searchSlot = new() { Focusable = false };
    readonly ContentControl list = new() { Focusable = false };
    readonly HashSet<string> expanded = new();
    readonly HashSet<string> openFolders = new();
    string view = "history";
    /// <summary>My List's chip: null this PC's list and the accounts' together, "pc" this PC's alone, else an account's name.</summary>
    string? listFrom;

    /// <summary>My List as the chip picks it.</summary>
    List<Title> Listed()
    {
        var lists = Saved.Lists();
        if (listFrom is not null && listFrom != "pc" && lists.All(a => a.Name != listFrom)) listFrom = null;
        return listFrom switch
        {
            null => Saved.MyList(shell.SavedList, lists.SelectMany(a => a.Seen)),
            "pc" => Saved.MyList(shell.SavedList, Array.Empty<StremioSeen>()),
            var name => Saved.MyList(Array.Empty<SavedTitle>(), lists.First(a => a.Name == name).Seen),
        };
    }
    readonly ScrollViewer scroller;
    /// <summary>Scrolled down, the list is built whole: a short one first would lose the viewer's place.</summary>
    int AtOnce => scroller.Offset.Y > 0 ? int.MaxValue : Ui.AtOnce;
    bool searching;
    TextBox? query;
    Control? queryBox;
    bool dirty;

    public LibraryView()
    {
        var (root, actionSlot, body) = Ui.Screen("Library");
        actions = actionSlot;
        var dock = new DockPanel();
        DockPanel.SetDock(tabs, Dock.Top);
        DockPanel.SetDock(searchSlot, Dock.Top);
        dock.Children.Add(tabs);
        dock.Children.Add(searchSlot);
        scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
        // Not the ScrollViewer's Padding: it isn't taken off the width the page is given, so cards and rows ran off the right.
        list.Margin = new Thickness(24, 12, 24, 32);
        dock.Children.Add(scroller);
        body.Content = dock;
        Content = root;

        shell.LibraryChanged += OnLibrary;
        this.OnShown(() => { if (dirty) OnLibrary(); });
        Render();
    }

    /// <summary>Under the player or another page it waits: a film saves its place every few seconds.</summary>
    void OnLibrary()
    {
        if (IsEffectivelyVisible) Render(); else dirty = true;
    }

    public void Dispose() => shell.LibraryChanged -= OnLibrary;

    void Render()
    {
        dirty = false;
        var history = shell.HistoryList;
        var saved = shell.SavedList;

        actions.Children.Clear();
        var pool = Saved.ToPickFrom(saved, history).Where(t => Keep(t.Kind == "tv")).ToList();
        if (pool.Count > 0)
        {
            var surprise = Ui.Action("Surprise me", "dices", () => { if (Saved.Pick(pool) is { } t) shell.OpenTitle(t); });
            surprise.Margin = new Thickness(0, 0, 8, 0);
            actions.Children.Add(surprise);
        }
        if (history.Count > 0 && view == "history")
        {
            var find = Ui.Round(searching ? "x" : "search", ToggleSearch, searching ? "OnAccent" : "Muted", searching ? "Accent" : "Surface", 40, 17, "Search titles and files");
            find.Margin = new Thickness(0, 0, 8, 0);
            actions.Children.Add(find);
            actions.Children.Add(Ui.Round("trash-2", shell.AskClearHistory, "Danger", "DangerSoft", 40, 16, "Clear watch history"));
        }

        tabs.Children.Clear();
        foreach (var (key, label, icon, count) in new[]
        {
            ("history", "History", "clock", history.Count),
            ("later", "My List", "bookmark", Listed().Count),
            ("watched", "Watched", "check-circle", Saved.WatchedShelf(history).Count),
            ("favorite", "Favourites", "heart", Saved.InList(saved, "favorite").Count),
        })
        {
            var chip = Ui.Chip(count > 0 ? $"{label} {count}" : label, view == key, () =>
            {
                view = key;
                searching = false;
                query = null;
                queryBox = null;
                Render();
            }, icon);
            chip.Margin = new Thickness(0, 0, 8, 0);
            tabs.Children.Add(chip);
        }

        // Taken out and put back, the box lost the keyboard: a sync landing mid-word cut the typing off.
        if (!(searching && view == "history" && query is not null)) searchSlot.Content = null;
        if (searching && view == "history")
        {
            if (query is null)
            {
                var (box, input, trailing) = Ui.SearchField("Search titles and files");
                box.Margin = new Thickness(24, 8, 24, 0);
                input.TextChanged += (_, _) =>
                {
                    trailing.Content = !string.IsNullOrEmpty(input.Text) ? Ui.Button(Ui.Glyph("x-circle", 15, "Faint"), () => input.Clear()) : null;
                    RenderList();
                };
                query = input;
                queryBox = box;
                searchSlot.Content = box;
                Dispatcher.UIThread.Post(() => input.Focus(), DispatcherPriority.Input);
            }
            else
            {
                searchSlot.Content = queryBox;
            }
        }
        RenderList();
    }

    void ToggleSearch()
    {
        searching = !searching;
        if (!searching) { query = null; queryBox = null; }
        Render();
    }

    static string Haystack(HistoryItem item) =>
        string.Join(' ', new[] { item.TorrentName, item.Title }.Concat(item.Files?.Select(f => f.Name) ?? Enumerable.Empty<string>())).ToLowerInvariant();

    void RenderList()
    {
        if (view != "history")
        {
            var all = view switch
            {
                "later" => Listed(),
                "watched" => Saved.WatchedShelf(shell.HistoryList),
                _ => Saved.InList(shell.SavedList, view).Select(s => s.AsTitle()).ToList(),
            };
            var titles = all.Where(t => Keep(t.Kind == "tv")).ToList();
            Control body = titles.Count > 0
                ? Ui.Grid(titles, atOnce: AtOnce)
                : view == "watched"
                    ? Ui.Empty("check-circle", "Nothing watched yet", "Films you watch to the end, and series you have watched episodes of, collect here. A finished film leaves My List.")
                    : Ui.Empty(view == "later" ? "bookmark" : "heart",
                        view == "later" ? "Nothing in My List" : "No favourites yet",
                        $"Open any title and use the {(view == "later" ? "bookmark" : "heart")} in the top corner to put it here.");
            // Whose list, as the phone's My List: this PC's, or Stremio's or Nuvio's library. Only with one signed in.
            var lists = Saved.Lists();
            var top = new StackPanel();
            if (view == "later" && lists.Count > 0)
            {
                var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
                foreach (var (key, label) in new (string?, string)[] { (null, "All"), ("pc", "This PC") }.Concat(lists.Select(a => ((string?)a.Name, a.Name))))
                {
                    var chip = Ui.Chip(label, listFrom == key, () => { listFrom = key; Render(); }, style: "ChoiceChip");
                    chip.Margin = new Thickness(0, 0, 8, 0);
                    chips.Children.Add(chip);
                }
                top.Children.Add(chips);
            }
            if (all.Count > 0) top.Children.Add(KindChips(all.Select(t => (t.Imdb, t.Kind == "tv"))));
            DockPanel.SetDock(top, Dock.Top);
            list.Content = new DockPanel { Children = { top, body } };
            return;
        }

        // One row per title — its newest started release — however many it was played from.
        var history = History.LatestPerTitle(shell.HistoryList);
        var q = query?.Text?.Trim().ToLowerInvariant() ?? "";
        var matched = q.Length == 0 ? history : history.Where(h => Haystack(h).Contains(q)).ToList();
        // After a reinstall this PC's history is empty; what the accounts have still belongs here — every signed-in one,
        // as the phone's History: Stremio and Nuvio, and Simkl, MDBList and AniList, whose shows were missing here.
        var accounts = new[] { Trackers.Synced }.Concat(Trackers.All.Where(t => t.Connected).Select(t => t.Library)).Append(AniList.Library);
        var stremioAll = KidsMode.Only(accounts.SelectMany(l => l.NotIn(shell.HistoryList)).DistinctBy(s => s.Imdb)
            .Where(s => q.Length == 0 || s.Title.ToLowerInvariant().Contains(q))
            .Select(s => new Title { Imdb = s.Imdb, Kind = s.Kind, Name = s.Title, Year = s.Year, Poster = $"https://images.metahub.space/poster/medium/{s.Imdb}/img" }));
        var shown = matched.Where(h => Keep(h.Kind == "tv")).ToList();
        var fromStremio = stremioAll.Where(t => Keep(t.Kind == "tv")).ToList();
        var page = new StackPanel();
        if (q.Length == 0 && StremioCard() is { } card) page.Children.Add(card);
        if (matched.Count + stremioAll.Count > 0)
            page.Children.Add(KindChips(matched.Select(h => (h.Imdb ?? h.Uri, h.Kind == "tv")).Concat(stremioAll.Select(t => (t.Imdb, t.Kind == "tv")))));
        if (shown.Count == 0 && fromStremio.Count == 0)
        {
            page.Children.Add(q.Length > 0
                ? Ui.Empty("search", "No matches", $"Nothing in your library matches “{q}”.")
                : Ui.Empty("inbox", "Nothing here yet", "Torrents you stream show up here with every file they contain, each with its own resume point."));
            list.Content = page;
            return;
        }

        if (shown.Count > 0)
        {
            var count = Ui.Text(q.Length > 0
                ? $"{shown.Count} {(shown.Count == 1 ? "match" : "matches")}"
                : $"{history.Count} {(history.Count == 1 ? "torrent" : "torrents")} · right-click a row to remove it", "Meta");
            count.Margin = new Thickness(0, 0, 0, 12);
            var rows = new ColumnWrap();
            Ui.Fill(rows, shown, item => rows.Children.Add(Row(item, history)), AtOnce);
            page.Children.Add(count);
            page.Children.Add(rows);
        }
        if (fromStremio.Count > 0)
        {
            var heading = Ui.Text("From your accounts", "TitleText", "Text", 17, FontWeight.Bold);
            heading.Margin = new Thickness(0, shown.Count > 0 ? 24 : 0, 0, 4);
            var hint = Ui.Text("On your Stremio, Nuvio, Simkl, MDBList or AniList account, or paused on another device or before this PC — open one to play it from where you were.", "Meta", "Faint", 12);
            hint.Margin = new Thickness(0, 0, 0, 12);
            page.Children.Add(heading);
            page.Children.Add(hint);
            page.Children.Add(Ui.Grid(fromStremio, atOnce: AtOnce));
        }
        list.Content = page;
    }

    /// <summary>Movies or Series alone (null: both), on every tab: a long shelf is a long way down to the other half otherwise.</summary>
    bool? kind;

    bool Keep(bool series) => kind is null || kind == series;

    /// <summary>All / Movies / Series, with how many of each — every title once, by its id.</summary>
    Control KindChips(IEnumerable<(string Id, bool Series)> titles)
    {
        var once = titles.GroupBy(t => t.Id).Select(g => g.First().Series).ToList();
        var series = once.Count(s => s);
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var (key, label) in new (bool?, string)[] { (null, $"All {once.Count}"), (false, $"Movies {once.Count - series}"), (true, $"Series {series}") })
        {
            var chip = Ui.Chip(label, kind == key, () => { kind = key; Render(); }, style: "ChoiceChip");
            chip.Margin = new Thickness(0, 0, 8, 0);
            chips.Children.Add(chip);
        }
        return chips;
    }

    /// <summary>Where the history is, the Stremio account is offered — until signed in, or put off with Not now.</summary>
    Control? StremioCard()
    {
        if (Stremio.Connected || shell.Who is not { IsGuest: false } || Store.LoadOwn<bool>("stremio-later", false)) return null;
        var connect = Ui.Button(Ui.Text("Sign in to Stremio", "Label", "Accent", 13, FontWeight.SemiBold), () => _ = shell.ConnectStremio());
        var later = Ui.Button(Ui.Text("Not now", "Label", "Muted", 13), () => { Store.SaveOwn("stremio-later", true); Render(); });
        later.Margin = new Thickness(20, 0, 0, 0);
        var words = Ui.Text("Your Stremio library, Continue Watching and addons here, kept in step both ways. Sign in on Stremio's own page — your password never comes to Watchly.", "Meta", "Faint", 12);
        words.TextWrapping = TextWrapping.Wrap;
        var card = Ui.Card(new StackPanel
        {
            Children =
            {
                Ui.Text("Bring your Stremio library", "TitleText", "Text", 15, FontWeight.SemiBold),
                words,
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Children = { connect, later } },
            },
        }, "Surface", 10, new Thickness(16));
        card.Margin = new Thickness(0, 0, 0, 16);
        return card;
    }

    /// <summary>src/components/HistoryRow.tsx.</summary>
    Control Row(HistoryItem item, List<HistoryItem> kin)
    {
        var videos = (item.Files ?? new()).Where(f => f.IsVideo).ToList();
        var lastPosition = item.LastFileIndex is int li ? item.PositionOf(li) : null;
        var lastDuration = item.LastFileIndex is int ld ? item.DurationOf(ld) : null;
        var percent = lastDuration > 0 && lastPosition > 0 ? Math.Round(lastPosition.Value / lastDuration.Value * 100) : 0;
        var watched = videos.Count(f => item.DurationOf(f.Index) is > 0 and var d && item.PositionOf(f.Index) is > 0 and var p && p / d * 100 >= EpisodeLinks.Watched);

        string? progressLabel = videos.Count > 1
            ? watched >= videos.Count ? "All watched" : watched > 0 ? $"{watched}/{videos.Count} watched" : percent > 0 ? $"{percent}% into ep. 1" : null
            : percent >= EpisodeLinks.Watched ? "Watched" : percent > 0 ? $"{percent}% watched" : null;
        var meta = string.Join(" · ", new[] { videos.Count > 1 ? $"{videos.Count} episodes" : null, lastPosition > 0 ? $"at {Format.Clock(lastPosition.Value)}" : null, Format.Ago(item.At) }.Where(s => s is not null));

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 4, 0) };
        var title = Ui.Text(item.DisplayName, "TitleText", "Text", 15, FontWeight.SemiBold);
        ToolTip.SetTip(title, item.TorrentName ?? item.Title);
        body.Children.Add(title);
        if (item.TitleName is not null) body.Children.Add(Ui.Text(item.TorrentName ?? item.Title, "Meta", "Faint", 11));
        if (progressLabel is not null)
        {
            var label = Ui.Text(progressLabel, "Meta", "Accent", 11, FontWeight.Medium);
            label.Margin = new Thickness(0, 6, 0, 4);
            body.Children.Add(label);
            if (lastDuration > 0 && lastPosition > 0)
            {
                // Ui.Bar here is 0..1, the Windows one 0..100.
                var bar = Ui.Bar(percent / 100, 4);
                bar.MaxWidth = 360;
                bar.HorizontalAlignment = HorizontalAlignment.Left;
                bar.Width = 360;
                body.Children.Add(bar);
            }
        }
        var metaText = Ui.Text(meta, "Meta", "Faint", 11);
        metaText.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(metaText);

        var art = Ui.Art(History.PosterOf(item, shell.SavedList, kin), item.DisplayName, 66, 99);
        var head = new DockPanel();
        DockPanel.SetDock(art, Dock.Left);
        head.Children.Add(art);

        var remove = Ui.Round("trash-2", () => shell.AskRemove(item), "Faint", "Control", 32, 14, "Remove from history");
        remove.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(remove, Dock.Right);
        head.Children.Add(remove);
        head.Children.Add(body);

        // Padding out to the card's own edge, taken back as margin: the wash fills the card's top, and nothing moves.
        var headButton = Ui.Button(head, () => shell.OpenItem(item), "Row");
        headButton.Padding = new Thickness(6);
        headButton.Margin = new Thickness(-6);
        headButton.CornerRadius = new CornerRadius(8);
        headButton.ContextMenu = new ContextMenu
        {
            Items =
            {
                Menu("Open title page", () => shell.OpenItem(item)),
                Menu("Play last file", () => { if (item.LastFileIndex is int i) shell.PlayFile(item, i); else if (videos.Count > 0) shell.PlayFile(item, videos[0].Index); }),
                Menu("Remove from history", () => shell.AskRemove(item)),
            },
        };

        var card = new StackPanel { Children = { headButton } };

        if (videos.Count > 1)
        {
            var open = expanded.Contains(item.Uri);
            var more = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var toggle = Ui.Button(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Ui.Text((open ? "Episodes" : $"{videos.Count} episodes").ToUpperInvariant(), "Overline"), Ui.Glyph(open ? "chevron-up" : "chevron-down", 14, "Faint") },
            }, () =>
            {
                if (!expanded.Remove(item.Uri)) expanded.Add(item.Uri);
                RenderList();
            });
            toggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var dl = Ui.Round("download", () => shell.DownloadSeason(item, null), "Accent", "Control", 32, 14, "Download every episode");
            DockPanel.SetDock(dl, Dock.Right);
            more.Children.Add(dl);
            more.Children.Add(toggle);
            card.Children.Add(Divider());
            card.Children.Add(more);
            if (open) card.Children.Add(Files(item, videos));
        }
        else if (videos.Count == 1)
        {
            var dl = Ui.Round("download", () => shell.DownloadFile(item, videos[0].Index), "Accent", "Control", 32, 14, "Download");
            dl.HorizontalAlignment = HorizontalAlignment.Right;
            dl.Margin = new Thickness(0, 12, 0, 0);
            card.Children.Add(Divider());
            card.Children.Add(dl);
        }

        var border = Ui.Card(card, "Surface", 10, new Thickness(10));
        border.Margin = new Thickness(0, 0, 12, 12);
        border.VerticalAlignment = VerticalAlignment.Top;
        return border;
    }

    static MenuItem Menu(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    static Control Divider() => Ui.Brushed(new Border { Height = 1, Margin = new Thickness(0, 12, 0, 0) }, "Line");

    Control Files(HistoryItem item, List<TorrentFileInfo> videos)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var group in Pick.GroupByFolder(videos))
        {
            var key = item.Uri + "|" + (group.Dir.Length > 0 ? group.Dir : group.Folder);
            var folderOpen = group.Folder.Length == 0 || openFolders.Contains(key);
            if (group.Folder.Length > 0)
            {
                var row = new DockPanel { Margin = new Thickness(4, 12, 4, 4) };
                var dl = Ui.Round("download", () => shell.DownloadSeason(item, group.Files.Select(f => f.Index).ToList()), "Accent", "Control", 32, 14, $"Download {group.Folder}");
                DockPanel.SetDock(dl, Dock.Right);
                row.Children.Add(dl);
                var bytes = group.Files.Sum(f => f.Size);
                var chevron = Ui.Glyph(folderOpen ? "chevron-down" : "chevron-right", 14, "Faint");
                var size = Ui.Text($"{group.Files.Count} · {Format.Bytes(bytes)}", "Overline");
                var folder = Ui.Text(group.Folder.ToUpperInvariant(), "Overline", "Muted");
                folder.Margin = new Thickness(6, 0, 6, 0);
                DockPanel.SetDock(chevron, Dock.Left);
                DockPanel.SetDock(size, Dock.Right);
                var toggle = Ui.Button(new DockPanel { Children = { chevron, size, folder } }, () =>
                {
                    if (!openFolders.Remove(key)) openFolders.Add(key);
                    RenderList();
                });
                toggle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                row.Children.Add(toggle);
                stack.Children.Add(row);
            }
            if (!folderOpen) continue;
            foreach (var file in group.Files) stack.Children.Add(FileRow(item, file));
        }
        return stack;
    }

    Control FileRow(HistoryItem item, TorrentFileInfo file)
    {
        var position = item.PositionOf(file.Index);
        var duration = item.DurationOf(file.Index);
        var number = Search.ParseEpisode(file.Name)?.Episode ?? Search.ParseAbsolute(file.Name) ?? file.Index + 1;
        var numberText = Ui.Text(number.ToString("00"), "Meta", "Faint", 12, FontWeight.SemiBold);
        numberText.HorizontalAlignment = HorizontalAlignment.Center;
        numberText.VerticalAlignment = VerticalAlignment.Center;
        var mark = Ui.Brushed(new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Child = new Grid { Children = { numberText } },
        }, "Control");

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        var name = Ui.Text(file.Name, "Label", "Text", 14);
        ToolTip.SetTip(name, file.Name);
        body.Children.Add(name);
        body.Children.Add(Ui.Text(Format.Bytes(file.Size) + (position > 0 ? $" · {Format.Clock(position.Value)}" : ""), "Meta"));
        if (position > 0 && duration > 0)
        {
            var bar = Ui.Bar(position.Value / duration.Value, 3);
            bar.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(bar);
        }

        var dl = Ui.Round("download", () => shell.DownloadFile(item, file.Index), "Muted", "Control", 32, 14, "Download");
        var play = Ui.Brushed(new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Margin = new Thickness(6, 0, 0, 0), Child = new Grid { Children = { Ui.Glyph("play", 14, "OnAccent") } } }, "Accent");
        var dock = new DockPanel { Margin = new Thickness(4, 6, 4, 6) };
        DockPanel.SetDock(mark, Dock.Left);
        DockPanel.SetDock(play, Dock.Right);
        DockPanel.SetDock(dl, Dock.Right);
        dock.Children.Add(mark);
        dock.Children.Add(play);
        dock.Children.Add(dl);
        dock.Children.Add(body);
        var row = Ui.Button(dock, () => shell.PlayFile(item, file.Index), "Row");
        row.CornerRadius = new CornerRadius(8);
        return row;
    }
}
