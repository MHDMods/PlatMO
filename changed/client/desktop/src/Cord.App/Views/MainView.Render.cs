using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Cord.App.Ui;
using Cord.Client;
using static Cord.App.Ui.K;

namespace Cord.App.Views;

public sealed partial class MainView
{
    /// <summary>The mark next to the server's owner (client/icons/crown.svg).</summary>
    private static Control Crown() => new Border { Background = Brushes.Transparent, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = new Glyph("crown", 14) { Filled = true, Stroke = new SolidColorBrush(Color.Parse("#f0b232")) } }.Tip("Server Owner");
    private readonly List<(int uid, Border ring)> _speakRings = new();

    // ---------- server rail (what is in it: MainView.Rail.cs) ----------
    private static Control RailItem(Control icon, string name, bool selected, bool unread, int mentions, int voice, bool here, Action click, Action<Control>? setup, bool home = false, bool add = false, Color? folder = null)
    {
        double size = UiRef.L("railIcon");
        icon.IsHitTestVisible = false;
        var face = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), ClipToBounds = true, BorderThickness = new Thickness(1),
            Child = icon, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand), HorizontalAlignment = HorizontalAlignment.Center,
            Transitions = new Avalonia.Animation.Transitions { new Avalonia.Animation.CornerRadiusTransition { Property = Border.CornerRadiusProperty, Duration = TimeSpan.FromMilliseconds(150) } },
        };
        var pill = new Border
        {
            Width = 4, Height = 0, CornerRadius = new CornerRadius(0, 4, 4, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            Transitions = new Avalonia.Animation.Transitions { new Avalonia.Animation.DoubleTransition { Property = HeightProperty, Duration = TimeSpan.FromMilliseconds(150) } },
        };
        var hasPicture = icon is Avatar;
        void Paint(bool hover)
        {
            var lit = hover || selected;
            face.CornerRadius = new CornerRadius(lit || folder != null ? 16 : size / 2);
            if (icon is Avatar av) av.SetCorner(lit ? 16 : size / 2);
            if (folder is { } fc) { face.Background = new SolidColorBrush(Color.FromArgb(72, fc.R, fc.G, fc.B)); face.BorderBrush = Brushes.Transparent; pill.Height = selected ? 40 : hover ? 20 : unread ? 8 : 0; pill.Background = K.Brush(selected ? "Accent" : "Strong"); return; }
            face.BorderBrush = hasPicture ? Brushes.Transparent : lit ? (home ? K.Brush("LineStrong") : Brushes.Transparent) : K.Brush("Line");
            face.Background = hasPicture ? Brushes.Transparent : !lit ? K.Brush("Bg") : home ? K.Brush("AccentSoft") : add ? K.Brush("Online") : K.Brush("Accent");
            if (icon is TextBlock t) t.Foreground = lit ? K.Brush("OnAccent") : K.Brush("Text");
            if (icon is Glyph g && add) g.Stroke = lit ? K.Brush("OnAccent") : K.Brush("Online");
            pill.Height = selected ? 40 : hover ? 20 : unread ? 8 : 0;
            pill.Background = selected ? K.Brush("Accent") : K.Brush("Strong");
        }
        Paint(false);
        var stack = new Panel { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, Children = { face } };
        if (mentions > 0)
            stack.Children.Add(new Border
            {
                Background = K.Brush("Danger"), CornerRadius = new CornerRadius(10), MinWidth = 20, Height = 20, Padding = new Thickness(4, 0), IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -4, -4), BorderBrush = K.Brush("Rail"), BorderThickness = new Thickness(3),
                Child = new TextBlock { Text = mentions > 99 ? "99+" : mentions.ToString(), FontSize = 10, FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
        if (voice > 0 || here)
            stack.Children.Add(new Border
            {
                Background = K.Brush(here ? "Online" : "Input"), CornerRadius = new CornerRadius(10), Width = 20, Height = 20, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = mentions > 0 ? VerticalAlignment.Top : VerticalAlignment.Bottom, Margin = new Thickness(0, -4, -4, -4), BorderBrush = K.Brush("Rail"), BorderThickness = new Thickness(3),
                Child = new Glyph("speaker", 10) { Stroke = here ? Brushes.White : K.Brush("Strong"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
        var row = new Panel { Width = UiRef.L("railWidth"), Background = Brushes.Transparent, Children = { pill, stack } };
        ToolTip.SetTip(face, new TextBlock { Text = name + (here ? "  ·  you are in voice here" : voice > 0 ? $"  ·  {voice} in voice" : ""), FontWeight = FontWeight.SemiBold, FontSize = 14, Foreground = K.Brush("Strong") });
        ToolTip.SetPlacement(face, PlacementMode.Right); ToolTip.SetHorizontalOffset(face, 12); ToolTip.SetShowDelay(face, 0);
        face.PointerEntered += (_, _) => Paint(true);
        face.PointerExited += (_, _) => Paint(false);
        if (Sys.Phone || home || add) face.OnClick(_ => click()); // the others are clicked and dragged in RailDrag
        setup?.Invoke(face);
        return row;
    }

    private static Avalonia.Media.IImage? _logo;
    private static Avalonia.Media.IImage? LogoImage()
    {
        if (_logo != null) return _logo;
        try { return _logo = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Cord/Assets/icon.png"))); } catch { return null; }
    }

    private static string Initials(string name)
    {
        var parts = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var t = string.Concat(parts.Select(w => char.IsSurrogate(w[0]) && w.Length > 1 ? w[..2] : w[..1]));
        return t.Length > 3 ? t[..3] : t;
    }

    private async void AddServer()
    {
        var pick = await Dialog.Choose("Add a server", "Your server is where you and your friends hang out.",
            ("Create My Own", "Start a new server with a text and a voice channel."), ("Join a Server", "Use an invite link from a friend."));
        if (pick == 0)
        {
            var n = await Dialog.Prompt("Customize your server", "Give your new server a name. You can change it later.", "Server name", C.MeUser.Shown + "'s server", "Create");
            if (!string.IsNullOrWhiteSpace(n))
            {
                // once it's there, the invite window opens: link, how long it works, how many can use it
                var before = C.Servers.Select(x => x.Id).ToHashSet();
                void Made(int? sid) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (C.Servers.FirstOrDefault(x => x.Owner == C.Me && !before.Contains(x.Id)) is not { } mine) return; C.ServersChanged -= Made; if (before.Add(mine.Id)) ShowInvite(mine); });
                C.ServersChanged += Made; C.CreateServer(n.Trim());
                _ = Task.Delay(10_000).ContinueWith(_ => C.ServersChanged -= Made);
            }
        }
        else if (pick == 1)
        {
            var k = await Dialog.Prompt("Join a server", "Paste the invite link (or code) you were given.", "Invite link", "", "Join Server", max: 300);
            if (!string.IsNullOrWhiteSpace(k)) C.JoinServer(InviteCodeOf(k));
        }
    }

    // ---------- channel list / DM list ----------
    private void RenderSide()
    {
        _sideList.Children.Clear(); _speakRings.Clear();
        if (_server == 0)
        {
            _sideHeader.Child = Btn(T("Find or start a conversation", "muted", "small").With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center; }), QuickSwitcher).Tip("Jump to a DM, channel or server (Ctrl+K)").With(b => { b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.BorderBrush = K.Brush("Line"); b.BorderThickness = new Thickness(1); b.Background = K.Brush("Rail"); b.Padding = new Thickness(8, 6); b.VerticalAlignment = VerticalAlignment.Center; });
            var pending = C.Friends.Count(f => f.Value == "in");
            var fb = Btn(Cols("Auto,*,Auto", new Glyph("friends", 22) { Margin = new Thickness(4, 0, 14, 0) }, T("Friends", "name").With(t => t.VerticalAlignment = VerticalAlignment.Center), Badge(pending)), () =>
            {
                OpenFriends();
#if PHONE
                Slide(0);
#endif
            }, "item");
            if (_channel == 0) fb.Classes.Add("selected");
            _sideList.Children.Add(fb.Margin(0, 8, 0, 0));
            _sideList.Children.Add(T("DIRECT MESSAGES", "cat").Margin(16, 12, 8, 4));
            foreach (var d in C.Dms.OrderByDescending(d => C.Logs.TryGetValue(d.Id, out var l) && l.Messages.Count > 0 ? l.Messages[^1].Time : d.Id))
            {
                var u = C.UserOf(d.DmUser);
                var inCall = (C.VoiceStates.GetValueOrDefault(d.Id)?.Count ?? 0) > 0;
                var b = Btn(Cols("Auto,*,Auto,Auto", new Avatar(32).Person(C, u.Id, true).Margin(0, 0, 10, 0), T(u.Shown, "name").With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; }),
                    inCall ? new Glyph("phone", 16) { Stroke = K.Brush("Online"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0) }.Tip("Call in progress") : null,
                    Badge(C.Mentions.GetValueOrDefault(d.Id))), () => Open(0, d.Id), "item");
                if (d.Id == _channel) b.Classes.Add("selected");
                if (C.Unread.Contains(d.Id)) b.Classes.Add("unread");
                b.ContextRequested += (_, e) => { e.Handled = true; UserMenu(u.Id, b); };
                _sideList.Children.Add(b);
            }
            if (C.Dms.Count == 0) _sideList.Children.Add(Hint("No conversations yet.").Margin(16, 4, 16, 4));
            return;
        }
        var s = C.ServerOf(_server)!;
        // same as the website: name with a menu arrow, then Invite and Server Settings buttons (shared/README.md)
        var invite = s.Invite.Length > 0 ? Ic("user-plus", "Invite people", () => ShowInvite(s), 18) : null;
        var settings = s.Can(Perm.ManageServer) || s.Can(Perm.ManageRoles) || s.Can(Perm.Kick) || s.Can(Perm.Ban) || s.Can(Perm.AuditLog) ? Ic("settings", "Server settings", () => OpenServerSettings(s), 18) : null;
        var header = Cols("Auto,*,Auto,Auto", T(s.Name, "h2").With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center; t.MaxWidth = 140; }),
            T(" ⌄", "muted").With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.HorizontalAlignment = HorizontalAlignment.Left; }), invite, settings);
        header.Background = Brushes.Transparent;
        header.OnClick(_ => ServerMenu(s).Open(_sideHeader));
        _sideHeader.Child = header;
        EventsRow(s); foreach (var (g, l) in Groups(s)) Section(s, g, l);
    }

    private static Control? Badge(int n) => n <= 0 ? null : new Border
    {
        Background = K.Brush("Danger"), CornerRadius = new CornerRadius(8), MinWidth = 16, Height = 16, Padding = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = n > 99 ? "99+" : n.ToString(), FontSize = 10, FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
    };

    private async void RenameGroup(Server s, bool voice)
    {
        var def = voice ? "Voice Channels" : "Text Channels";
        var v = await Dialog.Prompt("Rename Group", $"Leave it empty to use \"{def}\".", "Group name", s.GroupNames.ElementAtOrDefault(voice ? 1 : 0) ?? "", "Save", max: 30);
        if (v == null) return;
        var g = new[] { s.GroupNames.ElementAtOrDefault(0) ?? "", s.GroupNames.ElementAtOrDefault(1) ?? "" };
        g[voice ? 1 : 0] = v.Trim();
        C.UpdateServer(s.Id, groups: g);
    }

    private void Section(Server s, Category g, List<Channel> list)
    {
        var shut = Shut(s, g);
        var head = Cols("Auto,*,Auto", new Glyph("chevron", 12) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-12, 0, 2, 0), RenderTransform = shut ? new RotateTransform(-90) : null }, T(g.Name.ToUpperInvariant(), "cat").With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; }), s.Can(Perm.ManageChannels) ? Ic("plus", "Create Channel", () => CreateChannelDialog(s, g.Key == "v", g.Own ? g.Key : ""), 16).With(b => { b.MinHeight = b.MinWidth = UiRef.L("categoryButton"); b.Padding = new Thickness(2); }) : null);
        head.Margin = new Thickness(16, UiRef.L("categoryTop"), 8, UiRef.L("categoryBottom"));
        head.Background = Brushes.Transparent; head.OnClick(_ => ToggleShut(s, g)); // a click closes or opens it; right-click for its name, permissions and place
        head.ContextRequested += (_, e) => { e.Handled = true; CategoryMenu(s, g).Open(head); };
        if (shut) list = list.Where(c => c.Id == _channel || C.Unread.Contains(c.Id) || Voice.Channel == c.Id || s.Channels.Any(x => x.ParentId == c.Id && x.Id == _channel)).ToList();
        _sideList.Children.Add(head);
        foreach (var c in list)
        {
            var voice = c.IsVoice; var icon = new Glyph(voice ? "speaker" : c.IsForum ? "forum" : "hash", 20).Margin(0, 0, 6, 0).With(g => g.VerticalAlignment = VerticalAlignment.Center);
            // the gear fades in on hover (Opacity, not IsVisible), so nothing in the row moves
            var gear = s.Can(Perm.ManageChannels) || s.Can(Perm.ManageRoles) ? Ic("settings", "Edit Channel", () => OpenChannelSettings(c), 16).With(b => { b.MinHeight = 20; b.MinWidth = 20; b.Padding = new Thickness(2); }) : null;
            var room = voice ? C.VoiceStates.GetValueOrDefault(c.Id) : null;
            var count = voice && c.UserLimit > 0 ? T($"{room?.Count ?? 0}/{c.UserLimit}", "muted", "small").With(t => t.VerticalAlignment = VerticalAlignment.Center) : null;
            var nsfw = c.Nsfw ? T("18+", "small").With(t => { t.Foreground = K.Brush("Danger"); t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(4, 0); }) : null;
            var talk = voice && !Sys.Phone ? Ic("thread", "Open the chat", () => { ShowVoiceChat(c.Id); Open(s.Id, c.Id); }, 16).With(b => { b.MinHeight = 20; b.MinWidth = 20; b.Padding = new Thickness(2); }) : null;
            var b = Btn(Cols("Auto,*,Auto,Auto,Auto,Auto,Auto", icon, T(c.Name, "name").With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center; }), nsfw, Badge(C.Mentions.GetValueOrDefault(c.Id)), count, talk, gear),
                () => { if (voice && Voice.Channel != c.Id && c.Can(Perm.Connect)) Voice.Join(c.Id); Open(s.Id, c.Id); }, "item", "chan");
            if (c.Id == _channel) b.Classes.Add("selected");
            if (C.Unread.Contains(c.Id)) b.Classes.Add("unread");
            if (talk != null) { talk.Opacity = 0; b.PointerEntered += (_, _) => talk.Opacity = 1; b.PointerExited += (_, _) => talk.Opacity = 0; }
            if (gear != null && Sys.Phone) gear.IsVisible = false; // a long press on the channel opens its menu
            else if (gear != null)
            {
                gear.Opacity = c.Id == _channel ? 1 : 0;
                b.PointerEntered += (_, _) => gear.Opacity = 1;
                b.PointerExited += (_, _) => gear.Opacity = c.Id == _channel ? 1 : 0;
            }
            b.ContextRequested += (_, e) => { e.Handled = true; ChannelMenu(s, c).Open(b); };
            _sideList.Children.Add(b);
            if (voice && c.VoiceStatus.Length > 0) // the channel status (Set Channel Status in the channel's menu)
                _sideList.Children.Add(T(c.VoiceStatus, "muted", "small").With(t => { t.Margin = new Thickness(44, -4, 8, 2); t.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(t, c.VoiceStatus); }));
            foreach (var t in s.Channels.Where(x => x.IsThread && x.ParentId == c.Id && (x.IsPost ? PostInSide(x) : !x.Closed || x.Id == _channel)))
            {
                var tb = Btn(Cols("Auto,*,Auto", new Glyph("thread", 16).Margin(0, 0, 6, 0).With(g => g.VerticalAlignment = VerticalAlignment.Center),
                    T(t.Name, "name").With(x => { x.TextTrimming = TextTrimming.CharacterEllipsis; x.FontSize = 13; x.VerticalAlignment = VerticalAlignment.Center; }), Badge(C.Mentions.GetValueOrDefault(t.Id))), () => Open(s.Id, t.Id), "item", "chan");
                tb.Padding = new Thickness(26, 0, 8, 0); // indented under its channel, same size as a channel row (ui.json)
                if (t.Id == _channel) tb.Classes.Add("selected");
                if (C.Unread.Contains(t.Id)) tb.Classes.Add("unread");
                if (t.IsPost) tb.ContextRequested += (_, e) => { e.Handled = true; PostMenu(t, tb); };
                _sideList.Children.Add(tb);
            }
            if (room == null) continue;
            foreach (var (uid, st) in room)
            {
                var av = new Avatar(24).Person(C, uid, server: s);
                var ring = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(2), Padding = new Thickness(0), Child = av, BorderBrush = Voice.Speaking.Contains(uid) ? K.Brush("Online") : Brushes.Transparent };
                _speakRings.Add((uid, ring));
                var flags = Row(3); if (st.Phone) flags.Children.Add(PhoneMark());
                if (st.Screen) flags.Children.Add(new Border { Background = K.Brush("Danger"), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0), Child = new TextBlock { Text = "LIVE", FontSize = 9, FontWeight = FontWeight.Bold, Foreground = Brushes.White } });
                if (st.Camera) flags.Children.Add(new Glyph("camera", 14));
                if (Settings.P.Voice.LocalMutes.Contains(uid)) flags.Children.Add(new Glyph("speaker", 14) { Stroke = new SolidColorBrush(Color.FromRgb(0xff, 0xc5, 0x31)) }.Tip("Muted for you"));
                flags.Children.AddRange(K.MuteMarks(st, 14));
                flags.VerticalAlignment = VerticalAlignment.Center;
                Control face = ring;
                if (SoundMark(uid, 16) is { } mark) { mark.HorizontalAlignment = HorizontalAlignment.Right; mark.VerticalAlignment = VerticalAlignment.Top; mark.Margin = new Thickness(0, -8, -10, 0); face = new Panel { Children = { ring, mark } }; }
                var row = Btn(Cols("Auto,*,Auto", face.Margin(0, 0, 8, 0), T(C.NameIn(s.Id, uid), "").With(t => { t.FontSize = 13; t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; }), flags),
                    () => ShowProfile(uid, null), "item");
                row.Margin = new Thickness(32, 0, 8, 0); row.Padding = new Thickness(6, 3);
                row.ContextRequested += (_, e) => { e.Handled = true; UserMenu(uid, row); };
                _sideList.Children.Add(row);
            }
        }
    }

    private ContextMenu ServerMenu(Server s)
    {
        var items = new List<MenuItem>();
        if (s.Invite.Length > 0) items.Add(ChatPane.Mi("Invite People", () => ShowInvite(s)));
        if (s.Can(Perm.ManageServer) || s.Can(Perm.ManageRoles) || s.Can(Perm.Kick) || s.Can(Perm.Ban) || s.Can(Perm.AuditLog)) items.Add(ChatPane.Mi("Server Settings", () => OpenServerSettings(s)));
        if (s.Can(Perm.ManageChannels)) { items.Add(ChatPane.Mi("Create Channel", () => CreateChannelDialog(s, false), "plus")); items.Add(ChatPane.Mi("Create Category", () => CategoryDialog(s), "folder")); }
        items.Add(ChatPane.Mi("Events", () => EventsDialog(s.Id), "calendar")); if (s.Can(Perm.CreateEvents)) items.Add(ChatPane.Mi("Create Event", () => EventDialog(s, null), "calendar"));
        items.Add(FolderItem(s));
        if (s.Can(Perm.ChangeNick) || s.Can(Perm.ManageNicks)) items.Add(ChatPane.Mi("Edit Server Profile", () => EditNick(s, C.Me)));
        items.Add(ChatPane.Mi("Mark As Read", () => { foreach (var c in s.Channels) C.MarkRead(c.Id); RenderRail(); RenderSide(); }));
        if (Settings.P.DeveloperMode) items.Add(ChatPane.Mi("Copy Server ID", () => _ = Copy(Ids.Pub(s.Id, IdKind.Server))));
        if (s.Owner != C.Me) items.Add(ChatPane.Mi("Leave Server", async () => { if (await Dialog.Confirm($"Leave '{s.Name}'", $"Are you sure you want to leave {s.Name}? You won't be able to rejoin unless you are re-invited.", "Leave Server")) C.LeaveServer(s.Id); }).With(i => i.Classes.Add("danger")));
        return new ContextMenu { ItemsSource = items };
    }

    private ContextMenu ChannelMenu(Server s, Channel c)
    {
        var items = new List<MenuItem> { ChatPane.Mi("Mark As Read", () => { C.MarkRead(c.Id); RenderSide(); RenderRail(); }) };
        if (s.Can(Perm.ManageChannels) || s.Can(Perm.ManageRoles)) items.Add(ChatPane.Mi("Edit Channel", () => OpenChannelSettings(c)));
        if (c.IsVoice && (c.Can(Perm.SetVoiceStatus) && Voice.Channel == c.Id || c.Can(Perm.ManageChannels))) items.Add(ChatPane.Mi(c.VoiceStatus.Length > 0 ? "Change Channel Status" : "Set Channel Status", () => VoiceStatusDialog(c)));
        if (s.Can(Perm.ManageChannels))
        {
            items.Add(CategoryItem(s, c));
            items.Add(ChatPane.Mi("Move Up", () => C.MoveChannel(c.Id, -1)));
            items.Add(ChatPane.Mi("Move Down", () => C.MoveChannel(c.Id, 1)));
            items.Add(ChatPane.Mi("Delete Channel", async () => { if (await Dialog.Confirm("Delete Channel", $"Are you sure you want to delete {(c.IsVoice ? "" : "#")}{c.Name}? This cannot be undone.", "Delete Channel")) C.DeleteChannel(c.Id); }).With(i => i.Classes.Add("danger")));
        }
        if (Settings.P.DeveloperMode) items.Add(ChatPane.Mi("Copy Channel ID", () => _ = Copy(Ids.Pub(c.Id, IdKind.Channel))));
        return new ContextMenu { ItemsSource = items };
    }


    // ---------- header ----------
    private void RenderHeader()
    {
        var ch = _channel == 0 ? null : C.ChannelOf(_channel);
        var tools = Row(6);
        // PlatMO header: a search box, then square icon buttons with tooltips (the website's .sbox and .ic.sq)
        Button Sq(string icon, string tip, Action a, bool on = false) { var b = Icon(icon, tip, a, "sq"); if (on) b.Classes.Add("on"); tools.Children.Add(b); return b; }
#if PHONE
        var narrow = !_wide; if (narrow) { tools.Spacing = 2; if (ch != null && (!ch.IsVoice || VoiceChatOn)) Sq("search", "Search messages", () => OpenSearch(ch.IsDm ? "dm" : "c")); }
#else
        const bool narrow = false;
#endif
        if (ch != null && (!ch.IsVoice || VoiceChatOn) && !narrow)
        {
            var sb = new Button { Classes = { "sbox" }, Content = Cols("Auto,*", new Glyph("search", 14) { Margin = new Thickness(0, 0, 8, 0) }, T("Search…", "muted")), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ToolTip.SetTip(sb, "Search messages");
            sb.Click += (_, _) => OpenSearch(ch.IsDm ? "dm" : "c");
            tools.Children.Add(sb);
        }
        if (ch != null && ch.IsDm) Sq("phone", Voice.Channel == ch.Id ? "In Call" : "Start a voice call", () => StartCall(ch.Id), Voice.Channel == ch.Id);
        if (ch != null && !ch.IsDm && !ch.IsVoice && !ch.IsThread && !ch.IsForum) Sq("thread", "Threads in this channel", () => OpenThreads(ch.Id));
        if (ch is { IsPost: true } && !narrow) Sq(ch.Following ? "bell" : "bell-off", ch.Following ? "You follow this post. Click to stop." : "Follow this post to hear about new messages", () => C.FollowPost(ch.Id, !ch.Following), ch.Following);
        if (ch is { IsPost: true }) { Button? pm = null; pm = Sq("more", "Post options", () => PostMenu(C.ChannelOf(ch.Id) ?? ch, pm!)); }
        else if (ch is { IsThread: true }) { Button? tm = null; tm = Sq("settings", "Thread options", () => ThreadMenu(ch, tm!)); }
        if (ch is { IsVoice: true })
        {
            var n = C.Mentions.GetValueOrDefault(ch.Id); var vb = Sq("thread", VoiceChatOn ? "Hide the chat" : "Show the chat" + (n > 0 ? $" ({Plural(n, "mention", "mentions")})" : ""), ToggleVoiceChat, VoiceChatOn);
            if (!VoiceChatOn && C.Unread.Contains(ch.Id)) vb.Content = new Panel { Children = { new Glyph("thread", 20), new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = K.Brush("Danger"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -3, -3, 0) } } };
        }
        if (ch != null && (!ch.IsVoice || VoiceChatOn) && !ch.IsForum) Sq("pin", "Pinned Messages", () => CurrentChat?.ShowPins());
#if PHONE
        if (narrow) { if (ch != null && !ch.IsDm && !ch.IsVoice) Sq("users", "Members", () => { Settings.Update(p => p.ShowMembers = true); Slide(1); }); }
        else
#endif
        if (ch != null && !ch.IsDm && !ch.IsVoice) Sq("users", Settings.P.ShowMembers ? "Hide Member List" : "Show Member List", () => Settings.Update(p => p.ShowMembers = !p.ShowMembers), Settings.P.ShowMembers);
        Control title;
        if (ch == null) title = _server == 0 ? Row(8, new Glyph("friends", 22), T("Friends", "h2").With(t => t.VerticalAlignment = VerticalAlignment.Center)) : T("", "h2");
        else if (ch.IsDm) title = Row(8, new Avatar(24).Person(C, ch.DmUser, true), T(C.UserOf(ch.DmUser).Shown, "h2").With(t => t.VerticalAlignment = VerticalAlignment.Center), E2EBadge(ch));
        else
        {
            var r = Row(8, new Glyph(ch.IsVoice ? "speaker" : ch.IsForum ? "forum" : ch.IsThread ? "thread" : "hash", 22) { VerticalAlignment = VerticalAlignment.Center });
            if (ch.IsThread && C.ChannelOf(ch.ParentId) is { } parent)
            {
                r.Children.Add(T(parent.Name, "muted").With(t => { t.FontSize = 16; t.VerticalAlignment = VerticalAlignment.Center; t.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand); }).OnClick(_ => Open(_server, parent.Id)));
                r.Children.Add(new Glyph("chevron", 16) { VerticalAlignment = VerticalAlignment.Center });
            }
            r.Children.Add(T(ch.Name, "h2").With(t => t.VerticalAlignment = VerticalAlignment.Center));
            if (ch.IsThread && (ch.Locked || ch.Closed)) r.Children.Add(new Glyph(ch.Locked ? "lock" : "archive", 16) { VerticalAlignment = VerticalAlignment.Center }.Tip(ch.Locked ? "Locked" : "Closed"));
            if (ch.Nsfw) r.Children.Add(new Border { Background = K.Brush("Danger"), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = "18+", FontSize = 11, Foreground = Brushes.White } });
            if (ch.Topic.Length > 0 && !narrow && !ch.IsForum)
            {
                r.Children.Add(new Border { Width = 1, Height = 24, Background = K.Brush("Divider"), Margin = new Thickness(4, 0) });
                r.Children.Add(T(ch.Topic, "muted").With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.MaxWidth = 600; }).OnClick(_ => Dialog.Form("#" + ch.Name, ch.Topic, Array.Empty<Control>(), "Close", () => true, cancelText: "")));
            }
            title = r;
            if (ch.IsThread)
            { // a long title ends in dots instead of being cut
                var g = new Grid { HorizontalAlignment = HorizontalAlignment.Left, ColumnSpacing = 8 }; var parts = r.Children.ToList(); r.Children.Clear();
                foreach (var x in parts)
                {
                    var name = x is TextBlock tx && tx.Text == ch.Name && tx.Classes.Contains("h2"); if (name) ((TextBlock)x).TextTrimming = TextTrimming.CharacterEllipsis;
                    Grid.SetColumn(x, g.ColumnDefinitions.Count); g.ColumnDefinitions.Add(new ColumnDefinition(name ? GridLength.Star : GridLength.Auto)); g.Children.Add(x);
                }
                title = g;
            }
        }
        title.VerticalAlignment = VerticalAlignment.Center; title.ClipToBounds = true; title.Margin = new Thickness(0, 0, 12, 0);
        tools.VerticalAlignment = VerticalAlignment.Center;
#if PHONE
        _header.Padding = new Thickness(narrow ? 8 : 16, 0);
        if (narrow) _header.Child = Cols("Auto,*,Auto", Icon("menu", "Servers and channels", () => Slide(-1), "sq").Margin(0, 0, 10, 0), title, tools);
        else
#endif
        _header.Child = Cols("*,Auto", title, tools);
    }

    // ---------- members ----------
    private List<ThreadInfo>? _tabThreads; private int _tabThreadsFor;
    /// <summary>The right panel: tabs for Members, Threads and Voice, the same as the website's #members (PlatMO layout).</summary>
    private void RenderMembers()
    {
        var ch = _channel == 0 ? null : C.ChannelOf(_channel);
        var s = _server == 0 ? null : C.ServerOf(_server);
        _members.IsVisible = s != null && ch != null && !ch.IsVoice && Settings.P.ShowMembers;
        _rtabs.Children.Clear(); _rtabs.ColumnDefinitions.Clear(); _rbody.Children.Clear();
        if (!_members.IsVisible || s == null) return;
        var parent = ch == null ? null : ch.IsPost || ch.IsForum ? null : ch.IsThread ? C.ChannelOf(ch.ParentId) : !ch.IsDm && !ch.IsVoice ? ch : null;
        var tab = Settings.P.SideTab == "threads" && parent != null ? "threads" : Settings.P.SideTab == "voice" ? "voice" : "members";
        var inVoice = s.Channels.Where(c => c.IsVoice).Sum(c => C.VoiceStates.TryGetValue(c.Id, out var r) ? r.Count : 0);
        var i = 0;
        foreach (var (id, label) in new[] { ("members", "Members"), ("threads", "Threads"), ("voice", "Voice" + (inVoice > 0 ? " · " + inVoice : "")) })
        {
            var key = id; if (id == "threads" && (ch!.IsForum || ch.IsPost)) continue; // a forum has posts instead
            var b = new Button { Content = label, Classes = { "rtab" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (tab == id) b.Classes.Add("on");
            if (id == "threads" && parent == null) { b.IsEnabled = false; ToolTip.SetTip(b, "Open a text channel to see its threads"); }
            b.Click += (_, _) => { Settings.Update(p => p.SideTab = key); if (key == "threads" && parent != null) { _tabThreadsFor = parent.Id; _tabThreads = null; C.LoadThreads(parent.Id); } RenderMembers(); };
            // the selected tab is underlined in the accent colour
            var u = new Border { BorderThickness = new Thickness(0, 0, 0, 2), BorderBrush = tab == id ? K.Brush("Accent") : Brushes.Transparent, Child = b };
            _rtabs.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star)); Grid.SetColumn(u, i++); _rtabs.Children.Add(u);
        }
        if (tab == "threads") { RenderThreadTab(parent!); return; }
        if (tab == "voice") { RenderVoiceTab(s); return; }
        var list = _rbody;
        var online = s.Members.Where(u => C.UserOf(u).Online).ToList();
        var offline = s.Members.Where(u => !C.UserOf(u).Online).ToList();
        var shown = new HashSet<int>();
        foreach (var role in s.Roles.Where(r => r.Hoist && !r.IsEveryone))
        {
            var group = online.Where(u => !shown.Contains(u) && s.RolesOf(u).Any(r => r.Id == role.Id)).OrderBy(u => C.NameIn(s.Id, u), StringComparer.CurrentCultureIgnoreCase).ToList();
            if (group.Count == 0) continue;
            list.Children.Add(Cat($"{role.Name} — {group.Count}"));
            foreach (var u in group) { list.Children.Add(MemberRow(s, u)); shown.Add(u); }
        }
        var rest = online.Where(u => !shown.Contains(u)).OrderBy(u => C.NameIn(s.Id, u), StringComparer.CurrentCultureIgnoreCase).ToList();
        if (rest.Count > 0) { list.Children.Add(Cat($"Online — {rest.Count}")); foreach (var u in rest) list.Children.Add(MemberRow(s, u)); }
        if (offline.Count > 0) { list.Children.Add(Cat($"Offline — {offline.Count}")); foreach (var u in offline.OrderBy(u => C.NameIn(s.Id, u), StringComparer.CurrentCultureIgnoreCase)) list.Children.Add(MemberRow(s, u).With(r => r.Opacity = 0.45)); }
    }
    /// <summary>A mono uppercase section label (".cat" on the website).</summary>
    private static TextBlock Cat(string text) => T(text.ToUpperInvariant(), "cat").Margin(4, 14, 4, 6);

    private void RenderThreadTab(Channel parent)
    {
        if (_tabThreadsFor != parent.Id || _tabThreads == null)
        {
            if (_tabThreadsFor != parent.Id) { _tabThreadsFor = parent.Id; _tabThreads = null; C.LoadThreads(parent.Id); }
            _rbody.Children.Add(Hint("Loading…").Margin(4, 12, 4, 0)); return;
        }
        _rbody.Children.Add(Cat("Threads in #" + parent.Name));
        if (_tabThreads.Count == 0) { _rbody.Children.Add(Hint($"No threads yet. {(Sys.Phone ? "Hold" : "Hover")} a message and pick Create Thread.").Margin(4, 4, 4, 0)); return; }
        foreach (var t in _tabThreads)
        {
            var th = t;
            var card = new Border { Classes = { "rcard" }, Child = Col(2,
                Row(8, new Glyph(th.Locked ? "lock" : th.Closed ? "archive" : "thread", 16) { VerticalAlignment = VerticalAlignment.Center }, T(th.Name, "").With(x => { x.FontWeight = FontWeight.SemiBold; x.TextTrimming = TextTrimming.CharacterEllipsis; x.MaxWidth = 220; })),
                T($"{Plural(th.Messages, "message", "messages")} · {(th.Closed ? "closed" : "open")}", "muted", "small")) };
            if (_channel == th.Id) card.Classes.Add("on");
            if (th.Closed) card.Opacity = 0.6;
            card.OnClick(_ => Open(parent.ServerId ?? 0, th.Id));
            _rbody.Children.Add(card);
        }
    }

    private void RenderVoiceTab(Server s)
    {
        var rooms = s.Channels.Where(c => c.IsVoice).ToList();
        if (rooms.Count == 0) { _rbody.Children.Add(Hint("This server has no voice channels.").Margin(4, 12, 4, 0)); return; }
        foreach (var c in rooms)
        {
            var ch = c;
            C.VoiceStates.TryGetValue(c.Id, out var room);
            var count = (room?.Count ?? 0) + (c.UserLimit > 0 ? "/" + c.UserLimit : "");
            var body = Col(4, Cols("Auto,*,Auto", new Glyph("speaker", 16) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) },
                T(c.Name, "").With(x => { x.FontWeight = FontWeight.SemiBold; x.TextTrimming = TextTrimming.CharacterEllipsis; x.VerticalAlignment = VerticalAlignment.Center; }),
                T(count, "mono", "muted").With(x => x.VerticalAlignment = VerticalAlignment.Center)));
            if (room != null)
                foreach (var (u, st) in room)
                {
                    var uid = u;
                    var r = Row(8, new Avatar(22).Person(C, uid, false), T(C.NameIn(s.Id, uid), "").With(x => { x.VerticalAlignment = VerticalAlignment.Center; x.TextTrimming = TextTrimming.CharacterEllipsis; x.MaxWidth = 160; }));
                    if (st.Phone) r.Children.Add(PhoneMark());
                    if (st.Screen) r.Children.Add(new Border { Background = K.Brush("Danger"), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = "LIVE", FontSize = 10, FontWeight = FontWeight.Bold, Foreground = Brushes.White } });
                    r.Children.AddRange(K.MuteMarks(st, 14));
                    r.Margin = new Thickness(4, 2, 0, 0); r.Background = Brushes.Transparent;
                    r.OnClick(e => { ShowProfile(uid, r); });
                    body.Children.Add(r);
                }
            var here = Voice.Channel == c.Id;
            var join = new Button { Content = here ? "Open" : "Join", Classes = { "flat" }, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), IsEnabled = c.Can(Perm.Connect) };
            join.Click += (_, _) => { if (!here && ch.Can(Perm.Connect)) Voice.Join(ch.Id); Open(s.Id, ch.Id); };
            body.Children.Add(join);
            var card = new Border { Classes = { "rcard" }, Child = body };
            if (here) card.Classes.Add("on");
            _rbody.Children.Add(card);
        }
    }

    private Control MemberRow(Server s, int uid)
    {
        var name = C.NameIn(s.Id, uid);
        var color = s.ColorOf(uid) is { } hex ? CordApp.GradientBrush(hex, 90, K.Brush("Text")) : K.Brush("Text");
        var crown = uid == s.Owner ? Crown() : null;
        var tmo = s.TimedOut(uid) ? T(" ⏱", "").Tip("Timed out") : null;
        var act = C.UserOf(uid).Activity; // "Playing Minecraft"
        var line = Row(0, Names.Paint(T(name, "").With(t => { t.Foreground = color; t.FontWeight = FontWeight.Medium; t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.MaxWidth = 150; }), null, s.ServerFonts.GetValueOrDefault(uid) is { Length: > 0 } sfont ? sfont : C.UserOf(uid).NameFont), crown, C.UserOf(uid).IsCustomBot ? BotTag(true).Margin(6, 0, 0, 0) : null, tmo);
        var row = new Border
        {
            Classes = { "member" }, Padding = new Thickness(8, 0), MinHeight = UiRef.L("memberRowHeight"),
            Child = Cols("Auto,*", new Avatar(32).Person(C, uid, true, s).Margin(0, 0, 12, 0), act.Length > 0 ? Col(0, line, T(act, "muted").With(t => { t.FontSize = 12; t.TextTrimming = TextTrimming.CharacterEllipsis; }).Tip(act)) : line),
        };
        row.Child!.VerticalAlignment = VerticalAlignment.Center;
        row.OnClick(_ => ShowProfile(uid, row));
        row.ContextRequested += (_, e) => { e.Handled = true; UserMenu(uid, row); };
        return row;
    }

    // ---------- voice + user panels ----------
    private void RenderVoicePanel()
    {
        var cid = Voice.Channel;
        _voicePanel.IsVisible = cid != null;
        if (cid == null) return;
        var ch = C.ChannelOf(cid.Value); var s = C.ServerOfChannel(cid.Value);
        var status = T("Voice Connected", "").With(t => { t.Foreground = K.Brush("Online"); t.FontWeight = FontWeight.Bold; t.FontSize = 13; });
        var where = T(ch?.IsDm == true ? "Call with " + C.UserOf(ch.DmUser).Shown : $"{ch?.Name} / {s?.Name}", "muted", "small").With(t => t.TextTrimming = TextTrimming.CharacterEllipsis);
        var info = Col(0, Cols("*,Auto", status, CallStats(false)), where).OnClick(_ => { if (ch != null) Open(s?.Id ?? 0, ch.Id); });
        // one row of equal buttons, the same as the website's voice panel (sizes from shared/ui.json)
        var gap = UiRef.L("voiceButtonGap");
        var buttons = new UniformGrid { Rows = 1, Margin = new Thickness(-gap / 2, 6, -gap / 2, 0) };
        Button V(string icon, string tip, Action a, string cls = "")
        {
            var b = Icon(icon, tip, a, "vb");
            if (cls != "") b.Classes.Add(cls);
            b.Margin = new Thickness(gap / 2, 0); b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Center;
            buttons.Children.Add(b); return b;
        }
        V(Voice.MicIcon, Voice.MicTip, Voice.ToggleMute, Voice.MicOff ? "red" : "");
        V(Voice.DeafIcon, Voice.DeafTip, Voice.ToggleDeafen, Voice.Deafened ? "red" : "");
        V(Voice.Camera != null ? "camera" : "camera-off", Voice.Camera != null ? "Turn Off Camera" : "Turn On Camera", Voice.ToggleCamera, Voice.Camera != null ? "green" : "");
#if !IOS
        V(Voice.Screen != null ? "screen-stop" : "screen", Voice.Screen != null ? "Stop Streaming" : "Share Your Screen", () => { if (Voice.Screen != null) Voice.StopScreen(); else PickScreen(); }, Voice.Screen != null ? "green" : "");
#endif
        Button? fxb = null; var fxOn = Settings.P.Voice.CurrentEffect() is { } curFx;
        fxb = V("voicefx", fxOn ? "Voice Changer: " + Settings.P.Voice.CurrentEffect()!.Name : "Voice Changer", () => OpenVoiceFxMenu(fxb!), fxOn ? "green" : "");
        Button? sb = null; sb = V("music", "Soundboard", () => OpenSoundboard(sb!));
        V("hangup", "Disconnect", Voice.Leave, "hang");
        _voicePanel.Child = Col(0, info, buttons);
    }

    private void RenderUserPanel()
    {
        if (C.Me == 0) return;
        var me = C.MeUser;
        var av = new Avatar(32).Person(C, C.Me, true); av.SetStatusBackground("Panel");
        var who = Col(0, Names.Paint(T(me.Shown, "").With(t => { t.FontWeight = FontWeight.SemiBold; t.FontSize = 14; t.TextTrimming = TextTrimming.CharacterEllipsis; t.Foreground = K.Brush("Strong"); }), C.MyProfile.Accent.Contains(',') ? C.MyProfile.Accent : null, me.NameFont),
            T(Voice.Channel != null && Settings.P.Voice.Mode == "ptt" ? "Push to talk" : me.Activity.Length > 0 && C.MyProfile.Status == "on" ? me.Activity : Names.StatusNames.GetValueOrDefault(C.MyProfile.Status, "Online"), "muted", "small").With(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
        who.VerticalAlignment = VerticalAlignment.Center;
        var me1 = Cols("Auto,*", av.Margin(0, 0, 8, 0), who);
        me1.Background = Brushes.Transparent; me1.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        me1.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == Avalonia.Input.MouseButton.Left) StatusMenu(me1); };
        ToolTip.SetTip(me1, "Set your status");
        var mute = Icon(Voice.MicIcon, Voice.MicTip + " (Ctrl+Shift+M)", Voice.ToggleMute, Voice.MicOff ? "red" : "");
        var deaf = Icon(Voice.DeafIcon, Voice.DeafTip + " (Ctrl+Shift+D)", Voice.ToggleDeafen, Voice.Deafened ? "red" : "");
        var shows = C.MyProfile.ShareActivity;
        var game = Icon(shows ? "gamepad" : "gamepad-off", shows ? "Others see what you're playing. Click to hide it." : "What you're playing is hidden. Click to show it.", () => { C.UpdateMyProfile(shareActivity: !shows); Toasts.Show(shows ? "What you're playing is hidden" : "Others can see what you're playing"); }, shows ? "" : "red");
        var gear = Icon("settings", "User Settings", OpenUserSettings);
        _userPanel.Child = Cols("*,Auto,Auto,Auto,Auto", me1, Sys.Phone ? null : game, mute, deaf, gear).With(g => g.VerticalAlignment = VerticalAlignment.Center);
    }

    /// <summary>The lock next to a DM's name: encrypted end to end, waiting for the other person, or locked on this device.</summary>
    /// <summary>Only a lock icon in the header; what it means is in its tooltip (the same as the website).</summary>
    private Control? E2EBadge(Channel ch)
    {
        Button b;
        if (C.NeedsUnlock) b = Icon("lock", "Encrypted messages are locked on this device. Click to unlock them with your password.", () => _ = UnlockE2E(), "icon");
        else if (C.IsSealedDm(ch.Id)) { b = Icon("lock", "End-to-end encrypted: only you and " + C.UserOf(ch.DmUser).Shown + " can read these messages and files. The server only stores locked data.", () => { }, "icon"); if (b.Content is Glyph g) g.Stroke = K.Brush("Online"); }
        else if (C.HasKey) { b = Icon("lock", C.UserOf(ch.DmUser).Shown + " hasn't signed in since encryption was added, so messages here aren't encrypted end to end yet. They're still encrypted on the server's disk.", () => { }, "icon"); b.Opacity = 0.5; }
        else return null;
        b.VerticalAlignment = VerticalAlignment.Center; b.Name = "e2eBadge";
        return b;
    }
    private async Task UnlockE2E()
    {
        var pass = await Dialog.Prompt("Unlock Encrypted Messages", "Your direct messages are encrypted end to end. Enter your account password once on this device to read them.", "Password", "", "Unlock", true, 200);
        if (string.IsNullOrEmpty(pass)) return;
        if (C.UnlockE2E(pass)) { Toasts.Show("Encrypted messages unlocked on this device."); RefreshPane(true); }
        else Toasts.Show("That password didn't unlock them.", true);
    }
}
