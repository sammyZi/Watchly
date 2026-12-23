using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LibVLCSharp.Shared;
using Watchly.Core;

namespace Watchly.Views;

/// <summary>
/// The watch party in the player: its side of the sync (Core/PartyDriver, the phone's and TV's rules),
/// the party sheet with who is here, the chat and reactions, and the cards over the picture.
/// </summary>
public sealed partial class PlayerView
{
    readonly PartyDriver party;
    bool partyOpen;
    /// <summary>The open sheet is a party's, not the start offer: with the room gone it shuts rather than offer to start another.</summary>
    bool partyWasRoom;
    /// <summary>Reactions rise here, over the controls and never rebuilt with them.</summary>
    readonly Canvas floatLayer = new() { IsHitTestVisible = false };
    /// <summary>Kept across redraws, or a message half typed would go with every one.</summary>
    readonly TextBox chatBox = new()
    {
        FontSize = 15, MaxLength = Party.ChatMax, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Background = Brushes.Transparent, Foreground = Brushes.White, CaretBrush = Brushes.White, BorderThickness = new Thickness(0),
    };
    /// <summary>The word in the box until something is typed; and the button beside it, red once there is something to send.</summary>
    readonly TextBlock chatHint = new() { Text = "Message", FontSize = 15, Foreground = White(0x73), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    Button? chatSend;
    /// <summary>The panel's People tab, rather than its chat.</summary>
    bool partyPeople;

    // ---------------------------------------------------------------- what the party asks of the player

    double IPartyPlayer.PartyTime => disposed ? 0 : Math.Max(0, SafeTime() / 1000.0);
    double IPartyPlayer.PartySpot => current / 1000.0;
    bool IPartyPlayer.PartyPaused => SafeState == VLCState.Paused;
    bool IPartyPlayer.PartyLoaded => started && !Preparing && duration > 0;
    bool IPartyPlayer.PartyStarved => buffering || stalled;
    bool IPartyPlayer.PartySeeking => (DateTime.UtcNow - seekAt).TotalMilliseconds < 1500;
    float IPartyPlayer.PartyRate => (float)rate;
    string? IPartyPlayer.PartyFile => SharedFile();
    string? IPartyPlayer.PartyImdb => request.Imdb;

    long SafeTime()
    {
        try { return player.Time; } catch { return current; }
    }

    /// <summary>The playing file's name as the torrent has it, without its folders — what the phone and TV send.</summary>
    string? SharedFile()
    {
        if (request.Torrent is { } t && request.FileIndex >= 0 && request.FileIndex < t.Files.Count)
            return System.IO.Path.GetFileName(t.Files[request.FileIndex].Path.ToString());
        return null;
    }

    PartyMedia? IPartyPlayer.PartyShare()
    {
        if (SharedFile() is not { } file) return null;
        var hash = request.Torrent?.InfoHashes.V1OrV2.ToHex();
        // The torrent's own trackers with it, where its peers are.
        var trackers = request.Torrent?.AnnounceUrls.SelectMany(tier => tier).Where(t => t.StartsWith("udp:") || t.StartsWith("http"));
        var uri = Party.ShareableUri(request.HistoryUri ?? request.Link, request.Torrent?.Name ?? file, hash, trackers);
        // And the working public trackers this PC adds itself: an old release's own are mostly dead,
        // and a guest given only those found a handful of peers. Fitted to the relay's message again after.
        if (uri is not null) uri = Party.ShareableUri(TitleText.WithTrackers(uri), request.Torrent?.Name ?? file, null);
        return uri is null ? null : new PartyMedia(uri, file, request.MetaTitle ?? request.Title, request.Imdb, request.Kind, null);
    }

    void IPartyPlayer.PartyPause(bool on)
    {
        if (disposed || !started) return;
        try
        {
            if (on) player.SetPause(true);
            else if (SafeState is VLCState.Ended or VLCState.Stopped) player.Play();
            else player.SetPause(false);
        }
        catch { }
        Render();
    }

    void IPartyPlayer.PartySteer(float r)
    {
        if (disposed) return;
        try { player.SetRate(r); } catch { }
        Log.Player($"party: speed {r:0.00}");
        KeepAudio("a speed change");
    }

    void IPartyPlayer.PartyShowRate(float r)
    {
        rate = r;
        Render();
    }

    void IPartyPlayer.PartyJump(double seconds) => SeekTo((long)(seconds * 1000), fromParty: true);
    void IPartyPlayer.PartySay(string text) => ShowHud(text, 2400);
    void IPartyPlayer.PartySave() => SavePosition();
    void IPartyPlayer.PartyRedraw() => Ui(Refresh);

    // ---------------------------------------------------------------- the button and the sheet

    string PartyLabel => Party.Room is { } r ? $"Watch party · {Math.Max(r.People, r.Members.Count)}" + (r.Unread > 0 ? " · new" : "")
        : Party.Last is { Leader: true } ? "Reopen watch party" : Party.Last is not null ? "Rejoin watch party" : "Watch party";

    void OpenParty()
    {
        // The party just left, back again: a guest straight in, a leader's same room reopened.
        if (Party.Room is null && Party.Last is not null) Party.Rejoin();
        // No party yet: the sheet offers "Start a watch party", and nothing begins until it is pressed.
        else if (Party.Room is null && ((IPartyPlayer)this).PartyShare() is null)
        {
            ShowHud("Only a torrent can be watched together — this one is a file or a plain link.", 3000);
            return;
        }
        var open = !partyOpen;
        CloseSheets();
        partyOpen = open;
        partyPeople = false;
        party.PanelOpen = partyOpen;
        Render();
    }

    void CopyInvite(Room r)
    {
        try
        {
            // The code, and where to type it; a room from an older link has none, and copies that link.
            Clipboard.SetText(r.Code is { } code
                ? $"Join my watch party for {request.MetaTitle ?? request.Title} in Watchly — code {Party.ShowCode(code)}\n(Join party, on the left of Watchly's window)"
                : $"Watch {request.MetaTitle ?? request.Title} with me on Watchly: {r.Link}");
            ShowHud(r.Code is { } c ? $"Party code {Party.ShowCode(c)} copied — send it to your friends" : "Invite link copied — paste it to your friends", 3000);
        }
        catch
        {
            ShowHud("Couldn't copy the invite", 2400);
        }
    }

    void SendChat()
    {
        Party.Room?.Say(chatBox.Text);
        chatBox.Text = "";
    }

    static readonly Brush PartyBack = Frozen(Color.FromArgb(0xf2, 0x10, 0x10, 0x12));
    static readonly Brush OwnBlue = Frozen(Color.FromRgb(0x7a, 0xa7, 0xff));

    /// <summary>A filled button with words, and an icon before them.</summary>
    Button Filled(string label, Action onClick, Brush? back, double radius, Thickness pad, string? icon = null, double size = 15, Brush? ink = null, string? tip = null)
    {
        var words = Across(Pad(WText(label, size, ink, FontWeights.Bold), 0, 0));
        if (icon is not null) words.Children.Insert(0, At(WIcon(icon, 18), 0, 0, 8));
        return Tap(words, onClick, tip ?? label, radius, pad, back);
    }

    /// <summary>The party button with no party yet: what a watch party is, and one button to begin it.</summary>
    FrameworkElement StartPartyPanel()
    {
        party.PanelOpen = true;
        TextBlock Middle(TextBlock t) { t.TextAlignment = TextAlignment.Center; t.TextWrapping = TextWrapping.Wrap; return t; }
        var words = Middle(WText("Start a party and share its code. Everyone who joins with it plays the film in step with you, with chat and reactions. No account, and only play, pause and the spot are shared — encrypted.", 13, White(0xb3)));
        words.MaxWidth = 340;
        var start = Filled("Start a watch party", () =>
        {
            if (((IPartyPlayer)this).PartyShare() is not { } media) return;
            CopyInvite(Party.Host(media));
            Render();
        }, Red, 10, new Thickness(20, 12, 20, 12), "users");
        start.MinWidth = 240;
        var body = Place(new StackPanel
        {
            Children =
            {
                Place(WIcon("users", 44, White(0x99)), HorizontalAlignment.Center, VerticalAlignment.Center),
                At(Middle(WText($"Watch {request.MetaTitle ?? request.Title} together", 18, null, FontWeights.SemiBold)), 0, 18),
                At(words, 0, 8),
                At(Place(start, HorizontalAlignment.Center, VerticalAlignment.Center), 0, 20),
            },
        }, HorizontalAlignment.Stretch, VerticalAlignment.Center);
        var head = Ends(Pad(WText("Watch party", 15, null, FontWeights.Bold), 0, 0), PanelIcon("x", 20, 9, ClosePanels, "Close"));
        DockPanel.SetDock(head, Dock.Top);
        return Beside(new DockPanel { Margin = new Thickness(18, 10, 8, 8), Children = { head, At(body, 0, 0, 10) } }, 460, PartyBack);
    }

    /// <summary>The party beside the film: its code, who is here, and the chat with its reactions — the phone's panel.</summary>
    FrameworkElement PartyPanel()
    {
        var r = Party.Room!;
        party.PanelOpen = true;
        r.Unread = 0;
        var people = r.Members.Values.OrderByDescending(m => m.Leader).ThenByDescending(m => m.Me).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var page = new DockPanel { Margin = new Thickness(14, 10, 8, 8) };
        void Put(FrameworkElement e, Dock side) { DockPanel.SetDock(e, side); page.Children.Add(e); }

        var name = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                WText(r.Leader ? "Your watch party" : "Watch party", 15, null, FontWeights.Bold),
                WText(r.Connected ? $"{Math.Max(people.Count, r.People)} watching · encrypted" : "Reconnecting…", 12, r.Connected ? White(0x8c) : Amber),
            },
        };
        Put(Ends(name, Across(
            PanelIcon("user-plus", 20, 9, () => CopyInvite(r), "Invite"),
            PanelIcon("log-out", 20, 9, () => { partyOpen = false; Party.Leave(); Render(); }, r.Leader ? "End party" : "Leave"),
            PanelIcon("x", 20, 9, ClosePanels, "Close"))), Dock.Top);

        if (r.Code is { } code)
        {
            var line = Ends(Across(Pad(WText("Party code", 12, White(0x8c)), 0, 10), Pad(WText(Party.ShowCode(code), 18, null, FontWeights.Bold), 0, 0)), WIcon("copy", 16, White(0xb3)));
            Put(At(Tap(line, () => CopyInvite(r), "Copy the party code", 10, new Thickness(12, 8, 12, 8), White(0x14), give: false), 0, 8, 6), Dock.Top);
        }

        if (party.HeldFor is { Count: > 0 } held)
        {
            var wait = Ends(Across(Spin(14, Amber), Pad(WText($"Waiting for {string.Join(", ", held)}", 13, null, FontWeights.Medium), 8, 8)),
                r.Leader ? Filled("Go on", party.GoOnWithout, null, 8, new Thickness(8, 4, 8, 4), size: 13, ink: Amber) : new Border());
            Put(new Border { CornerRadius = new CornerRadius(10), Background = Frozen(Color.FromArgb(0x29, 0xff, 0xb3, 0x40)), Padding = new Thickness(12, 6, 8, 6), Margin = new Thickness(0, 6, 6, 0), Child = wait }, Dock.Top);
        }

        Button Tab(string label, bool on, Action pick, int column)
        {
            var words = WText(label, 13, on ? Brushes.White : White(0x99), on ? FontWeights.Bold : FontWeights.Medium);
            words.HorizontalAlignment = HorizontalAlignment.Center;
            var b = Tap(words, pick, label, 8, new Thickness(7), on ? White(0x29) : null, give: false);
            Grid.SetColumn(b, column);
            return b;
        }
        var tabs = new Grid { Children = { Tab("Chat", !partyPeople, () => { partyPeople = false; Render(); }, 0), Tab($"People · {people.Count}", partyPeople, () => { partyPeople = true; Render(); }, 1) } };
        tabs.ColumnDefinitions.Add(new ColumnDefinition());
        tabs.ColumnDefinitions.Add(new ColumnDefinition());
        Put(new Border { CornerRadius = new CornerRadius(10), Background = White(0x12), Padding = new Thickness(3), Margin = new Thickness(0, 8, 6, 6), Child = tabs }, Dock.Top);

        if (partyPeople) page.Children.Add(Scroller("people", PeopleList(people)));
        else ChatPage(r, page);
        return Beside(page, 460, PartyBack);
    }

    FrameworkElement PeopleList(List<PartyMember> people)
    {
        var list = Rows(people.Select(PersonRow));
        if (people.Count <= 1)
        {
            var alone = WText("No one else yet — send them the party code.", 13, White(0x8c));
            alone.TextWrapping = TextWrapping.Wrap;
            list.Children.Add(At(alone, 0, 8));
        }
        list.Children.Add(At(WText("ON THE PICTURE", 11, Faint, FontWeights.Bold), 0, 16, 0, 8));
        var s = shell.Settings;
        list.Children.Add(Across(
            DarkChip("Chat messages", s.PartyShowChat, () => { shell.ChangeSettings(shell.Settings with { PartyShowChat = !shell.Settings.PartyShowChat }); Render(); }),
            At(DarkChip("Reactions", s.PartyShowReactions, () => { shell.ChangeSettings(shell.Settings with { PartyShowReactions = !shell.Settings.PartyShowReactions }); Render(); }), 8)));
        return list;
    }

    /// <summary>What was said, the reactions across under it, and the message row always in sight at the foot.</summary>
    void ChatPage(Room r, DockPanel page)
    {
        var typing = chatBox.IsKeyboardFocusWithin;
        chatBox.KeyDown -= OnChatKey;
        chatBox.KeyDown += OnChatKey;
        chatBox.TextChanged -= OnChatTyped;
        chatBox.TextChanged += OnChatTyped;
        chatSend = Tap(WIcon("send-horizontal", 20), SendChat, "Send (Enter)", 22);
        chatSend.Width = chatSend.Height = 44;
        OnChatTyped(chatBox, null);
        var field = new Border { Height = 44, CornerRadius = new CornerRadius(22), Background = White(0x1a), Padding = new Thickness(16, 0, 16, 0), Child = new Grid { Children = { Take(chatHint), Take(chatBox) } } };
        var row = At(Ends(field, At(chatSend, 8)), 0, 6, 6);
        DockPanel.SetDock(row, Dock.Bottom);
        page.Children.Add(row);
        if (typing) Dispatcher.BeginInvoke(() => chatBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);

        var reactions = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 6, 6, 0) };
        foreach (var e in Party.Reactions) reactions.Children.Add(Tap(Reaction(e, 30, new Thickness(6, 4, 6, 4)), () => r.React(e), $"React {e}"));
        DockPanel.SetDock(reactions, Dock.Bottom);
        page.Children.Add(reactions);

        // Last, so it fills what is left.
        if (r.Chat.Count == 0)
        {
            var words = WText("Only the people in this party see it, and it's gone when the party ends.", 13, White(0x8c));
            words.TextWrapping = TextWrapping.Wrap;
            words.TextAlignment = TextAlignment.Center;
            words.MaxWidth = 280;
            page.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    Place(WIcon("message-circle", 28, White(0x66)), HorizontalAlignment.Center, VerticalAlignment.Center),
                    At(Place(WText("Say hello", 15, null, FontWeights.SemiBold), HorizontalAlignment.Center, VerticalAlignment.Center), 0, 10),
                    At(words, 0, 4),
                },
            });
            return;
        }
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = Rows(r.Chat.Select(ChatRow)) };
        scroll.Loaded += (_, _) => scroll.ScrollToEnd();
        page.Children.Add(scroll);
    }

    void OnChatTyped(object sender, TextChangedEventArgs? e)
    {
        chatHint.Visibility = chatBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (chatSend is not null) chatSend.Background = string.IsNullOrWhiteSpace(chatBox.Text) ? White(0x1a) : Red;
    }

    void OnChatKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        SendChat();
        e.Handled = true;
    }

    internal static FrameworkElement NameDot(string name, double size)
    {
        uint[] hues = { 0xFFE5484D, 0xFF3E63DD, 0xFF30A46C, 0xFFF76B15, 0xFF8E4EC6, 0xFF12A594, 0xFFD6409F, 0xFFFFB224 };
        // The phone's and TV's hash of the name, so the same person has the same colour everywhere.
        var h = hues[(KotlinHash(name) & int.MaxValue) % hues.Length];
        var letter = WText(name.Trim().Length > 0 ? name.Trim()[..1].ToUpperInvariant() : "?", size * 0.45, Brushes.White, FontWeights.Bold);
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        letter.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
            Background = new SolidColorBrush(Color.FromArgb((byte)(h >> 24), (byte)(h >> 16), (byte)(h >> 8), (byte)h)),
            Child = letter,
        };
    }

    /// <summary>Java's String.hashCode, which the phone and TV colour by.</summary>
    static int KotlinHash(string s)
    {
        var h = 0;
        foreach (var c in s) h = unchecked(31 * h + c);
        return h;
    }

    FrameworkElement PersonRow(PartyMember m)
    {
        var (word, colour) = m.Status switch
        {
            "watching" => ("Watching", Green),
            "paused" => ("Paused", White(0x8c)),
            "loading" => ("Loading…", Amber),
            "behind" => ("Watching on their own", OwnBlue),
            _ => ("Opening the film…", White(0x8c)),
        };
        var name = Across(WText(m.Name + (m.Me ? " (you)" : ""), 15, null, FontWeights.SemiBold));
        if (m.Leader) name.Children.Add(At(WIcon("crown", 14, Frozen(Color.FromRgb(0xf5, 0xc5, 0x42))), 6));
        return At(Across(NameDot(m.Name, 32), Pad(new StackPanel { Children = { name, WText(word, 13, colour) } }, 10, 0)), 0, 6, 0, 6);
    }

    FrameworkElement ChatRow(ChatLine l)
    {
        if (l.From is null) return At(Place(WText(l.Text, 13, White(0x80)), HorizontalAlignment.Center, VerticalAlignment.Center), 0, 4, 0, 4);
        var text = WText(l.Text, 15);
        text.TextWrapping = TextWrapping.Wrap;
        var words = new StackPanel();
        if (!l.Mine) words.Children.Add(WText(l.From, 13, White(0xa6), FontWeights.Bold));
        words.Children.Add(text);
        var bubble = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(11, 7, 11, 7), MaxWidth = 300, Child = words,
            Background = l.Mine ? Frozen(Color.FromArgb(0xd9, 0xe5, 0x09, 0x14)) : White(0x1a),
        };
        if (l.Mine) return At(Place(bubble, HorizontalAlignment.Right, VerticalAlignment.Center), 40, 3, 6, 3);
        return At(Across(Place(NameDot(l.From, 24), HorizontalAlignment.Left, VerticalAlignment.Top), At(bubble, 8)), 0, 3, 0, 3);
    }

    // ---------------------------------------------------------------- over the picture

    void PartyCards()
    {
        if (Party.Room is null) return;

        if (party.HeldFor is { Count: > 0 } held && party.AskShown is null && party.Choice is null)
        {
            var others = held.Where(h => h != party.Me).ToList();
            var text = others.Count == 0 ? "Everyone is waiting while yours loads"
                : held.Contains(party.Me) ? $"Waiting for you and {string.Join(", ", others)}"
                : $"Waiting for {string.Join(", ", others)} to load";
            var row = Across(Spin(18), Pad(WText(text, 15, null, FontWeights.SemiBold), 10, 10));
            if (party.Leader) row.Children.Add(Filled("Go on", party.GoOnWithout, Red, 8, new Thickness(14, 9, 14, 9)));
            chrome.Children.Add(Appear(TopCard(row), "held", 200));
        }

        if (party.Choice is { } c)
        {
            var verb = c.SeekTo is null ? "pause" : "jump";
            var asks = party.LeaderState?.Asks != false;
            var message = WText(asks ? $"Just for you, or ask the leader to {verb} for everyone?" : $"Only the leader can {verb} the party — or {verb} just for you, and catch up after.", 13, White(0xb3));
            message.TextWrapping = TextWrapping.Wrap;
            message.MaxWidth = 300;
            message.TextAlignment = TextAlignment.Center;
            var pad = new Thickness(16, 11, 16, 11);
            var buttons = Across(Filled("Just me", party.JustMe, White(0x1f), 10, pad, "user"));
            if (asks) buttons.Children.Add(At(Filled("Everyone", party.Everyone, Red, 10, pad, "users"), 10));
            // Esc and a click outside are not the card's: it needs its own way out.
            buttons.Children.Add(At(Filled("Cancel", party.DismissChoice, null, 10, pad, ink: White(0xb3)), 4));
            var title = WText(c.SeekTo is { } to ? $"Jump to {Format.Clock(to)}" : "Pause", 18, null, FontWeights.Bold);
            chrome.Children.Add(Appear(Place(new Border
            {
                CornerRadius = new CornerRadius(14), Background = PartyBack, Padding = new Thickness(16),
                Child = new StackPanel { Children = { Place(title, HorizontalAlignment.Center, VerticalAlignment.Center), At(message, 0, 4), At(Place(buttons, HorizontalAlignment.Center, VerticalAlignment.Center), 0, 14) } },
            }, HorizontalAlignment.Center, VerticalAlignment.Center), "choice", 200));
        }

        if (party.AskShown is { } a)
        {
            var what = a.What switch { "pause" => "pause", "play" => "play", _ => $"jump to {Format.Clock(a.Pos)}" };
            chrome.Children.Add(Appear(TopCard(Across(
                WIcon("users", 18, Red),
                Pad(WText($"{a.From} asks to {what}", 15, null, FontWeights.SemiBold), 10, 10),
                Filled("No", party.Refuse, null, 8, new Thickness(12, 9, 12, 9), ink: White(0xb3)),
                Filled("Allow", () => party.Allow(a), Red, 8, new Thickness(14, 9, 14, 9)))), "ask", 200));
        }

        if (party.Guest && party.Detached && !locked)
        {
            var row = Across(WIcon("user", 16, OwnBlue), Pad(WText("On your own", 13, null, FontWeights.SemiBold), 8, 12), Filled("Catch up", party.CatchUp, Red, 16, new Thickness(14, 8, 14, 8), size: 13));
            chrome.Children.Add(Appear(At(Place(new Border { CornerRadius = new CornerRadius(24), Background = Black(0xcc), Padding = new Thickness(16, 6, 6, 6), Child = row },
                HorizontalAlignment.Center, VerticalAlignment.Bottom), 0, 0, 0, showUi ? 132 : 22), "own", 200));
        }

        if (party.Peek is { From: { } from } peek && !SheetOpen && !locked)
        {
            var text = Lines(WText(peek.Text, 15), 21, 2);
            text.MaxWidth = 262;
            var card = Tap(Across(NameDot(from, 24), Pad(new StackPanel { Children = { WText(from, 13, White(0xb3), FontWeights.Bold), text } }, 10, 0)), OpenParty, "Open the chat", 12, new Thickness(12, 9, 12, 9), Black(0xc7), give: false);
            card.MaxWidth = 320;
            chrome.Children.Add(Appear(At(Place(card, HorizontalAlignment.Left, VerticalAlignment.Bottom), 16, 0, 0, showUi ? 130 : 24), $"peek {from}: {peek.Text}", 250, dx: -120));
        }
    }

    static Border TopCard(UIElement content) => At(Place(new Border
    {
        CornerRadius = new CornerRadius(12), Background = Black(0xd9), Padding = new Thickness(16, 6, 6, 6), MinHeight = 48,
        Child = content,
    }, HorizontalAlignment.Center, VerticalAlignment.Top), 0, 64 + BarDrop);

    /// <summary>The picture for each reaction the phone and TV send: Fluent Emoji, as the profile faces are.</summary>
    static readonly Dictionary<string, string> ReactionFiles = new()
    {
        ["😂"] = "laugh", ["😮"] = "wow", ["😱"] = "scream", ["❤️"] = "heart", ["👏"] = "clap", ["🔥"] = "fire",
    };

    static readonly Dictionary<string, System.Windows.Media.Imaging.BitmapImage> reactionArt = new();

    /// <summary>
    /// A reaction in colour. WPF draws emoji fonts in black and white only, which left every reaction a grey
    /// outline; the pictures are the same Fluent set as the profile faces. Text for anything unknown.
    /// </summary>
    static FrameworkElement Reaction(string emoji, double size, Thickness margin)
    {
        if (!ReactionFiles.TryGetValue(emoji, out var file))
            return new TextBlock { Text = emoji, FontSize = size * 0.75, Margin = margin, HorizontalAlignment = HorizontalAlignment.Center };
        if (!reactionArt.TryGetValue(file, out var art))
        {
            art = new System.Windows.Media.Imaging.BitmapImage();
            art.BeginInit();
            art.UriSource = new Uri($"pack://application:,,,/Assets/Reactions/{file}.png");
            art.DecodePixelWidth = 128;
            art.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            art.EndInit();
            art.Freeze();
            reactionArt[file] = art;
        }
        var image = new Image { Source = art, Width = size, Height = size, Margin = margin, HorizontalAlignment = HorizontalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }

    /// <summary>A reaction rising up the picture and fading, with who sent it under it.</summary>
    void Float(string who, string emoji)
    {
        if (disposed) return;
        var w = Math.Max(200, overlay.ActualWidth);
        var h = Math.Max(200, overlay.ActualHeight);
        var name = WText(who, 12, Brushes.White);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var item = new StackPanel
        {
            Children = { Reaction(emoji, 52, new Thickness(0)), name },
        };
        Canvas.SetLeft(item, w * (0.55 + Random.Shared.NextDouble() * 0.35));
        Canvas.SetTop(item, h * 0.8);
        floatLayer.Children.Add(item);
        var time = TimeSpan.FromMilliseconds(2600);
        item.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(h * 0.8, h * 0.25, time));
        var fade = new DoubleAnimation(1, 0, time) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) => floatLayer.Children.Remove(item);
        item.BeginAnimation(OpacityProperty, fade);
    }
}
