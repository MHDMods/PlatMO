using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Cord.App.Ui;
using Cord.Client;
using static Cord.App.Ui.K;

namespace Cord.App.Views;

/// <summary>The message box: reply bar, files waiting to send (with upload progress), the @ picker, typing.</summary>
public sealed partial class ChatPane
{
    private readonly TextBox _box;
    private long _lastTypingSent;
    private Message? _replyTo;
    private readonly Border _replyBar = new() { IsVisible = false, Padding = new Thickness(16, 8), CornerRadius = new CornerRadius(8, 8, 0, 0), Classes = { "replybar" } };
    private readonly WrapPanel _pendingRow = new() { IsVisible = false, Margin = new Thickness(0, 0, 0, 6) };
    // picked files and messages still uploading belong to the channel, not to this page: they go on, and are still here, when you come back
    private sealed class Carry
    {
        public readonly List<Pending> Files = new();
        public readonly StackPanel Outbox = new() { Spacing = 6, Margin = new Thickness(16, 0, 16, 6) };
        /// <summary>Draws the picked files on the page that shows them now.</summary>
        public Action? Draw;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CordClient, Dictionary<int, Carry>> Carried = new();
    private readonly Carry _carry;
    private List<Pending> _pending => _carry.Files;
    private StackPanel _outbox => _carry.Outbox;
    private static Carry CarryOf(CordClient c, int channel) => Carried.GetOrCreateValue(c).TryGetValue(channel, out var x) ? x : new();
    private void CarryHere() { Carried.GetOrCreateValue(_c)[Channel.Id] = _carry; _carry.Draw = DrawPending; if (_pending.Count > 0) DrawPending(); }
    private void CarryAway()
    {
        if (_carry.Draw != DrawPending) return; // another page of this channel took over
        _carry.Draw = null;
        var going = _outbox.Children.Any(x => x.Tag == null);
        if (going) Dispatcher.UIThread.Post(() => { if (_carry.Draw == null) Toasts.Show("Your files keep uploading and will be sent when they are done."); }, DispatcherPriority.Background); // not when the page only moved
        if (_pending.Count == 0 && _outbox.Children.Count == 0) Carried.GetOrCreateValue(_c).Remove(Channel.Id);
    }
    private Button? _plus;

    private sealed class Pending
    {
        public string Path = "", Name = "";
        public long Size;
        public Attachment? Done;
        public string? Error;
        /// <summary>Refused by the content filter: nothing goes out with it.</summary>
        public bool No;
        /// <summary>Checked and fine: until then there's no preview of it.</summary>
        public bool Clean;
        public double Progress;
        /// <summary>The small preview, made once and off the window's thread (a big photo takes a while to open).</summary>
        public Avalonia.Media.Imaging.Bitmap? Thumb;
        public CancellationTokenSource Cts = new();
        public ProgressBar Bar = new() { Minimum = 0, Maximum = 1, Height = 6, MinWidth = 0 };
        public TextBlock Label = new() { FontSize = 11, Opacity = 0.75 };
        public event Action? Changed;
        public void Report(double v)
        {
            Progress = v; Bar.Value = v;
            Label.Text = $"{(int)(v * 100)}%  ·  {ChatPane.Size((long)(Size * v))} of {ChatPane.Size(Size)}";
            Changed?.Invoke();
        }
        public void Finish() => Changed?.Invoke();
    }

    // messages sent while their files are still uploading: shown at the bottom of the chat with live progress, sent when done
    private void Outbox(string text, int reply, List<Pending> files, bool once = false)
    {
        var bars = Col(6);
        foreach (var f in files)
        {
            var name = T(f.Name, "small").With(t => t.TextTrimming = TextTrimming.CharacterEllipsis);
            if (f.Done == null && f.Error == null && f.Progress > 0) f.Report(f.Progress);
            bars.Children.Add(Col(3, Cols("*,Auto", name, Detach(f.Label)), Detach(f.Bar)));
        }
        var title = T($"Uploading {files.Count} file{(files.Count == 1 ? "" : "s")}…", "small", "muted");
        Border card = null!;
        void Cancel() { foreach (var f in files) f.Cts.Cancel(); _outbox.Children.Remove(card); }
        card = new Border
        {
            Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(8), Background = K.Brush("Side"), Opacity = 0.9,
            Child = Cols("Auto,*,Auto", new Avatar(32).Person(_c, _c.Me, server: Srv).Margin(0, 0, 12, 0),
                Col(6, title, text.Length > 0 ? T(text, "").With(t => t.TextWrapping = TextWrapping.Wrap) : new Control(), bars),
                Ic("close", "Cancel", Cancel, 16, "tool").With(b => b.VerticalAlignment = VerticalAlignment.Top)),
        };
        _outbox.Children.Add(card);
        _stick = true; Dispatcher.UIThread.Post(() => _scroll.ScrollToEnd(), DispatcherPriority.Background);
        void Check()
        {
            if (!_outbox.Children.Contains(card) || files.Any(f => f.Done == null && f.Error == null)) return;
            if (files.Where(f => f.No).ToList() is { Count: > 0 } no)
            { // a refused file: nothing is sent, and the card says why
                files.RemoveAll(f => f.No);
                card.Tag = "no"; title.Text = "Not sent"; title.Classes.Remove("muted"); title.Classes.Add("danger");
                card.Opacity = 1; card.BorderBrush = K.Brush("Danger"); card.BorderThickness = new Thickness(1);
                bars.Children.Clear();
                foreach (var f in no) bars.Children.Add(Col(2, Cols("*,Auto", T(f.Name, "small").With(t => t.TextTrimming = TextTrimming.CharacterEllipsis), T("Not allowed here", "danger", "small")), Wrap(f.Error!, "danger", "small")));
                if (text.Length > 0 || files.Count > 0) bars.Children.Add(Btn("Send Without It", Check, "outline").With(b => b.HorizontalAlignment = HorizontalAlignment.Left));
                return;
            }
            _outbox.Children.Remove(card);
            var ids = files.Where(f => f.Done != null).Select(f => f.Done!.Id).ToList();
            if (text.Length == 0 && ids.Count == 0) return;
            _c.SendMessage(Channel.Id, _c.EncodeMentions(Channel.Id, text), reply, ids.Count > 0 ? ids : null, files.Where(f => f.Done != null).Select(f => f.Done!), once);
            if (_carry.Draw == null) Toasts.Show("Your files were sent to " + (Channel.IsDm ? "the direct message" : "#" + Channel.Name) + "."); // you're somewhere else, for example in voice
        }
        foreach (var f in files) f.Changed += () => Dispatcher.UIThread.Post(Check);
        Check();
    }

    // ---------- the @ picker ----------
    private readonly Popup _picker = new() { Placement = PlacementMode.TopEdgeAlignedLeft, IsLightDismissEnabled = true };
    private readonly StackPanel _pickList = new() { Spacing = 1 };
    private sealed record Pick(Control Icon, string Name, string Sub, string Put, Action? Do = null);
    private readonly TextBlock _pickTitle = T("MEMBERS", "label"); private List<Pick> _picks = new();
    private int _pickIndex;
    private int _pickStart = -1;

    public void FocusBox() { if (!Sys.Phone) _box.Focus(); } // on a phone the keyboard only opens when you tap the box
    public void Insert(string text) { _box.Text = (_box.Text ?? "") + text; _box.CaretIndex = _box.Text.Length; _box.Focus(); }

    private TextBox BuildBox()
    {
        var name = Channel.IsDm ? "@" + _c.UserOf(Channel.DmUser).Shown : Channel.IsThread || Channel.IsVoice ? Channel.Name : "#" + Channel.Name;
        var box = new TextBox
        {
            PlaceholderText = "Message " + name, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 240,
            Padding = new Thickness(4, 11, 16, 11), BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center,
        };
        box.Classes.Add("composer");
        box.TemplateApplied += (_, e) =>
        {
            // the composer has no focus ring on the web, so drop every border the theme template draws
            foreach (var b in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(box).OfType<Border>())
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { b.BorderThickness = new Thickness(0); });
        };
        box.AddHandler(KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        box.TextChanged += (_, _) =>
        {
            UpdatePicker(); UpdateCount();
            if (string.IsNullOrEmpty(box.Text) || Settings.P.HideTyping) return;
            var now = Environment.TickCount64;
            if (now - _lastTypingSent > 4000) { _lastTypingSent = now; _c.SendTyping(Channel.Id); }
        };
        box.PropertyChanged += (_, e) => { if (e.Property == TextBox.CaretIndexProperty) UpdatePicker(); };
        _picker.Child = new Border { Background = K.Brush("Side"), CornerRadius = new CornerRadius(8), Padding = new Thickness(6), BorderBrush = K.Brush("Divider"), BorderThickness = new Thickness(1), MinWidth = 320, Child = Col(4, _pickTitle.Margin(6, 4, 0, 2), new ScrollViewer { Content = _pickList, MaxHeight = Sys.Phone ? 230 : 320, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }) };
        return box;
    }

    private Control BuildComposer()
    {
        _plus = Ic("plus", "File, poll and more", OpenPlus, 20, "tool", "sq");
        _plus.VerticalAlignment = VerticalAlignment.Center;
        // PlatMO composer: the text on top, then a toolbar row (tools, a "0/2,000" counter and the send button), like the website's .cbox/.cbar
        _box.Padding = new Thickness(14, 12, 14, 10);
        var send = new Button { Classes = { "send" }, Content = new Glyph("send", 18), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        ToolTip.SetTip(send, "Send (Enter)"); if (Sys.Phone) send.Focusable = false; _sendBtn = send; send.Click += (_, _) => { Send(); if (!Channel.IsForum) FocusBox(); }; // on a phone the keyboard stays as it is
        if (Sys.Phone) { send.VerticalAlignment = VerticalAlignment.Bottom; send.Margin = new Thickness(0, 5, 8, 5); } // beside the text, right above the keyboard: always in reach while typing
        var bar = new Border { BorderBrush = K.Brush("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(8, 6, 8, 6),
            Child = Sys.Phone ? Cols("*,Auto,Auto", new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = Row(0, _plus, BuildTools()) }, _count)
                : Cols("Auto,Auto,*,Auto,Auto", _plus, BuildTools(), null, _count, send) };
        var inner = new Border { Background = K.Brush("Input"), BorderBrush = K.Brush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(UiRef.L("radius")), Child = _composeRow = Rows("Auto,Auto", Sys.Phone ? Cols("*,Auto", _box, send) : _box, bar) };
        _box.GotFocus += (_, _) => inner.BorderBrush = K.Brush("LineStrong"); _box.LostFocus += (_, _) => inner.BorderBrush = K.Brush("Line");
        _inner = inner;
        PaintUnsent();
        var box = Col(0, _replyBar, _pendingRow, _unsent, BuildFormatBar(), inner);
        var root = Col(2, box, Cols("*,Auto", _typing, _hint), _picker).Margin(Sys.Phone ? 8 : 16, 0, Sys.Phone ? 8 : 16, 6);
        _picker.PlacementTarget = box;
        UpdateCount();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = _box.IsEnabled ? DragDropEffects.Copy : DragDropEffects.None; });
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (!_box.IsEnabled) return;
            if (e.DataTransfer.TryGetFiles() is { } files) foreach (var f in files) if (f.TryGetLocalPath() is { } p && File.Exists(p)) AddFile(p);
        });
        return root;
    }

    /// <summary>Disables the box when you can't post here (permissions, timeout) and shows slowmode.</summary>
    public void UpdatePermissions()
    {
        var srv = Channel.ServerId is int sid ? _c.ServerOf(sid) : null;
        if (srv != null && !Channel.IsForum && _shownFilter != null && srv.Filter.Key != _shownFilter) RenderAll(); // content filter changed: show messages cleaned
        var ch = _c.ChannelOf(Channel.Id) ?? Channel;
        var timedOut = srv?.TimedOut(_c.Me) == true;
        var blocked = ch.IsDm && _c.Blocked.Contains(ch.DmUser);
        var locked = ch.IsThread && ch.Locked && !(srv?.Can(Perm.ManageMessages) ?? false);
        var bot = ch.IsDm && _c.UserOf(ch.DmUser).IsBot;
        var can = ch.CanWrite && !timedOut && !blocked && !locked && !bot;
        _box.IsEnabled = can;
        if (_plus != null) { _plus.IsEnabled = can; }
        PaintTools(); // poll, voice message and sticker buttons follow the channel's permissions
        if (_tools != null) _tools.IsEnabled = can;
        if (!can) { _box.Text = ""; _box.PlaceholderText = bot ? $"{_c.UserOf(ch.DmUser).Shown} only sends notices. Replies are not read." : blocked ? $"You blocked {_c.UserOf(ch.DmUser).Shown}. Unblock them to send a message." : locked ? ch.IsPost ? "This post is locked. Only moderators can write here." : "This thread is locked. Only moderators can write here." : timedOut ? "You're timed out and can't talk right now." : "You don't have permission to send messages in this channel."; }
        else if (ch.IsThread && ch.Closed) _box.PlaceholderText = $"This {(ch.IsPost ? "post" : "thread")} is closed. Sending a message reopens it.";
        else if (ch.IsForum) _box.PlaceholderText = "Write your post";
        else if (ch.IsPost) _box.PlaceholderText = "Answer in this post";
        else _box.PlaceholderText = "Message " + (ch.IsDm ? "@" + _c.UserOf(ch.DmUser).Shown : ch.IsThread || ch.IsVoice ? ch.Name : "#" + ch.Name); // clears an old notice (like "You blocked …" after unblocking)
        var mod = srv != null && (srv.Can(Perm.ManageMessages) || srv.Can(Perm.ManageChannels));
        _hint.Text = ch.Slowmode > 0 && !mod ? $"Slowmode is on: one {(ch.IsForum ? "post" : "message")} every {Duration(ch.Slowmode)}" : "";
        if (Channel.IsForum) PaintForum();
    }

    private void SetReply(Message? m)
    {
        if (_replyTo != null && _rows.TryGetValue(_replyTo.Id, out var old)) old.Classes.Remove("replying");
        _replyTo = m;
        _replyBar.IsVisible = m != null;
        if (m == null) return;
        if (_rows.TryGetValue(m.Id, out var row)) row.Classes.Add("replying");
        var who = T(_c.NameIn(Channel.ServerId, m.UserId), "").With(t => t.FontWeight = FontWeight.SemiBold);
        _replyBar.Child = Cols("*,Auto", Row(4, T("Replying to", "muted", "small"), who.With(t => t.FontSize = 12)).With(r => r.VerticalAlignment = VerticalAlignment.Center),
            Ic("close", "Cancel reply", () => SetReply(null), 16, "tool"));
        _box.Focus();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_picker.IsOpen && _picks.Count > 0)
        {
            if (e.Key == Key.Down) { e.Handled = true; _pickIndex = (_pickIndex + 1) % _picks.Count; RenderPicks(); return; }
            if (e.Key == Key.Up) { e.Handled = true; _pickIndex = (_pickIndex - 1 + _picks.Count) % _picks.Count; RenderPicks(); return; }
            if (e.Key is Key.Enter or Key.Tab) { e.Handled = true; ChoosePick(_picks[_pickIndex]); return; }
            if (e.Key == Key.Escape) { e.Handled = true; ClosePicker(); return; }
        }
        if (e.Key == Key.Escape && _replyTo != null) { e.Handled = true; SetReply(null); return; }
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.B or Key.I or Key.U)
        {
            e.Handled = true;
            if (e.Key == Key.B) Surround("**"); else if (e.Key == Key.I) Surround("*"); else Surround("__");
            return;
        }
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !Sys.Phone) // a phone's Enter makes a new line, the button sends
        {
            e.Handled = true;
            Send();
        }
        else if (e.Key == Key.Up && string.IsNullOrEmpty(_box.Text))
        {
            var mine = _c.LogOf(Channel.Id).Messages.LastOrDefault(m => m.UserId == _c.Me && m.System == 0);
            if (mine != null) { e.Handled = true; StartEdit(mine); }
        }
        else if ((e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control)) || (e.Key == Key.Insert && e.KeyModifiers == KeyModifiers.Shift)) _ = PasteFiles();
    }

    // "1,950 / 2,000" near the limit, red when over (longer text can go as a .txt file)
    private readonly TextBlock _count = new() { Classes = { "mono" }, Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
    private void UpdateCount()
    {
        var n = (_box.Text ?? "").Trim().Length; var max = _c.MaxMessageLength;
        _count.Text = n > max ? $"{n - max:N0} over the {max:N0} limit" : $"{n:N0}/{max:N0}";
        if (Sys.Phone) _count.IsVisible = n >= max - 200; // no room for it until it matters
        _count.Foreground = n > max ? K.Brush("Danger") : n >= max - 200 ? new SolidColorBrush(Color.Parse("#f0b232")) : K.Brush("Faint");
    }

    private async void Send()
    {
        if (Channel.IsForum) { SendPost(); return; }
        var text = SlashText((_box.Text ?? "").Trim());
        if (text.Length > _c.MaxMessageLength)
        {
            // too long for one message: offer to send it as a text file instead
            var ok = await Dialog.Confirm("Message too long", $"This message has {text.Length:N0} characters, and messages can have up to {_c.MaxMessageLength:N0}. Send it as a text file (message.txt) instead? People can open it or download it.", "Send as File", false);
            if (!ok || !_box.IsEnabled) return;
            var dir = Path.Combine(Path.GetTempPath(), "cord-text-" + Guid.NewGuid().ToString("n")[..8]); Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "message.txt");
            await File.WriteAllTextAsync(path, text, new System.Text.UTF8Encoding(false));
            AddFile(path);
            _box.Text = "";
            text = "";
        }
        if (_pending.Where(p => p.No).ToList() is { Count: > 0 } no)
        { // a refused file goes out of the box and nothing is sent; the text stays, so Enter again sends that alone
            _pending.RemoveAll(p => p.No); RenderPending();
            Toasts.Show((no.Count == 1 ? no[0].Name + " is not allowed here" : no.Count + " files are not allowed here") + ", so nothing was sent. " + no[0].Error, true); return;
        }
        if (text.StartsWith('/') && _pending.Count == 0 && SlashTyped(text)) { _box.Text = ""; SetReply(null); _lastTypingSent = 0; return; }
        if (OnceRefuses(_pending)) return;
        if (_pending.Any(p => p.Done == null && p.Error == null))
        {
            if (Channel.IsDm && _c.DmFilter && Profanity.Has(text)) { Toasts.Show("Not sent: that has swearing or an insult in it", true); return; }
            if (Channel.IsDm && _c.HidesText(text)) { Toasts.Show("Not sent. " + CordClient.HaramRefused + ".", true); return; }
            // don't make people wait: the message shows with its upload progress and goes out when the files are up
            Outbox(text, _replyTo?.Id ?? 0, _pending.Where(p => p.Error == null).ToList(), TakeOnce());
            _box.Text = ""; _pending.Clear(); RenderPending(); SetReply(null); _lastTypingSent = 0;
            return;
        }
        var files = _pending.Where(p => p.Done != null).Select(p => p.Done!.Id).ToList();
        if (text.Length == 0 && files.Count == 0) return;
        if (!_c.SendMessage(Channel.Id, _c.EncodeMentions(Channel.Id, text), _replyTo?.Id ?? 0, files.Count > 0 ? files : null, _pending.Where(p => p.Done != null).Select(p => p.Done!).ToList(), _onceNext)) return; // refused: the text stays in the box
        TakeOnce();
        _box.Text = "";
        _pending.Clear(); RenderPending();
        SetReply(null);
        _lastTypingSent = 0;
        _stick = true;
    }

    // ---------- mentions ----------
    private void UpdatePicker()
    {
        var text = _box.Text ?? "";
        var caret = Math.Min(_box.CaretIndex, text.Length);
        if (text.StartsWith('/') && caret > 0 && !text.Any(char.IsWhiteSpace) && !Channel.IsForum)
        { // commands of the bots here, then the app's own
            _picks = _c.CommandsIn(Channel.Id).Where(c => c.Name.StartsWith(text[1..caret], StringComparison.OrdinalIgnoreCase)).Take(50).Select(c => new Pick(new Avatar(24).Person(_c, c.Bot, server: Srv), "/" + c.Name, c.About, "", () => { _box.Text = ""; CommandForm(c, new()); }))
                .Concat(AppCommands().Where(a => a.Name.StartsWith(text[1..caret], StringComparison.OrdinalIgnoreCase)).Select(a => new Pick(new Glyph(a.Icon, 20), "/" + a.Name, a.About, "/" + a.Name + " ", a.Do == null ? null : () => { _box.Text = ""; Dispatcher.UIThread.Post(a.Do, DispatcherPriority.Background); }))).ToList();
            if (_picks.Count == 0) { ClosePicker(); return; } _pickTitle.Text = "COMMANDS"; _pickStart = 0; _pickIndex = Math.Min(_pickIndex, _picks.Count - 1); RenderPicks(); _picker.IsOpen = true; return;
        }
        var at = text.LastIndexOfAny(new[] { '@', '#' }, Math.Max(0, caret - 1));
        if (caret == 0 || at < 0 || (at > 0 && !char.IsWhiteSpace(text[at - 1]) && text[at - 1] != '(')) { ClosePicker(); return; }
        var q = text[(at + 1)..caret];
        if (q.Length > 24 || q.Any(ch => char.IsWhiteSpace(ch))) { ClosePicker(); return; }
        if (text[at] == '#')
        {
            if (Srv is not { } srv || q.StartsWith('#')) { ClosePicker(); return; } _pickTitle.Text = "CHANNELS";
            _picks = srv.Channels.Where(c => !c.IsThread && c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).OrderBy(c => !c.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)).ThenBy(c => c.Position).Take(8)
                .Select(c => new Pick(new Glyph(c.IsVoice ? "speaker" : c.IsForum ? "forum" : "hash", 20), c.Name, srv.CategoryName(c.Group), "#" + c.Name + " ")).ToList();
        }
        else
        {
            _pickTitle.Text = "MEMBERS"; var pool = _c.MentionPool(Channel.Id).Where(u => !u.Deleted).ToList();
            _picks = pool.Where(u => q.Length == 0 || u.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) || u.Shown.StartsWith(q, StringComparison.OrdinalIgnoreCase) || _c.NameIn(Channel.ServerId, u.Id).StartsWith(q, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(u => u.Status != "off").ThenBy(u => u.Name).Take(8).Select(u => new Pick(new Avatar(24).Person(_c, u.Id, server: Srv), _c.NameIn(Channel.ServerId, u.Id), u.Name, "@" + u.Name + " ")).ToList();
        }
        if (_picks.Count == 0) { ClosePicker(); return; }
        _pickStart = at; _pickIndex = Math.Min(_pickIndex, _picks.Count - 1);
        RenderPicks();
        _picker.IsOpen = true;
    }
    private void RenderPicks()
    {
        _pickList.Children.Clear();
        for (var i = 0; i < _picks.Count; i++)
        {
            var u = _picks[i]; Detach(u.Icon); u.Icon.Margin = new Thickness(0, 0, 10, 0); u.Icon.VerticalAlignment = VerticalAlignment.Center;
            var b = Btn(Cols("Auto,*,Auto", u.Icon, T(u.Name, ""), T(u.Sub, "muted", "small").With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.MaxWidth = 260; t.TextTrimming = TextTrimming.CharacterEllipsis; t.Margin = new Thickness(12, 0, 0, 0); })),
                () => ChoosePick(u), "item");
            b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            if (i == _pickIndex) { b.Classes.Add("selected"); Dispatcher.UIThread.Post(() => b.BringIntoView(), DispatcherPriority.Background); }
            _pickList.Children.Add(b);
        }
    }
    private void ChoosePick(Pick u)
    {
        if (u.Do != null) { ClosePicker(); u.Do(); return; }
        var text = _box.Text ?? "";
        var caret = Math.Min(_box.CaretIndex, text.Length);
        if (_pickStart < 0 || _pickStart > caret) { ClosePicker(); return; }
        var insert = u.Put;
        _box.Text = text[.._pickStart] + insert + text[caret..];
        _box.CaretIndex = _pickStart + insert.Length;
        ClosePicker();
        _box.Focus();
    }
    private void ClosePicker() { _picker.IsOpen = false; _pickStart = -1; _pickIndex = 0; }

    // ---------- files ----------
    private async Task PickFiles()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        if (MainView.TestPick() is { } test) { AddFile(test); return; } // automated UI tests (no file dialog)
        var files = await Files.Choose(top.StorageProvider, new FilePickerOpenOptions { AllowMultiple = true, Title = "Upload files" });
        foreach (var f in files)
            try { if (await Files.Local(f, _c.MaxUploadMB) is { } p) AddFile(p); } catch (Exception e) { Toasts.Show($"Couldn't read {f.Name}: {e.Message}", true); }
    }

#if PHONE
    /// <summary>Opens the phone's camera; what it takes waits above the message box, like any file, until you send it.</summary>
    private async Task FromCamera(bool video)
    {
        if (_main.Voice.Camera != null) { Toasts.Show("Turn off your camera in the call first."); return; }
        try { if (await PhoneCamera.Take(video, _c.MaxUploadMB) is { } p) AddFile(p); } catch (Exception e) { Toasts.Show("Couldn't use the camera: " + e.Message, true); }
    }
#endif

    private async Task PasteFiles()
    {
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clip == null) return;
        try
        {
            if (await clip.TryGetDataAsync() is not { } d) return;
            var added = 0;
            if (await d.TryGetFilesAsync() is { } files) foreach (var f in files) if (f.TryGetLocalPath() is { } p && File.Exists(p)) { AddFile(p); added++; }
            // text goes into the box by itself; cells or text from an office program come with a picture of themselves, and the text is meant
            if (added > 0 || !string.IsNullOrWhiteSpace(await d.TryGetTextAsync())) return;
            if (await CopiedPicture(d) is { } pic) AddFile(pic);
        }
        catch (Exception e) { Toasts.Show("Couldn't paste that: " + e.Message, true); }
    }
    private static readonly DataFormat<byte[]> PngFormat = DataFormat.CreateBytesPlatformFormat("PNG"), GifFormat = DataFormat.CreateBytesPlatformFormat("GIF"), JpegFormat = DataFormat.CreateBytesPlatformFormat("JFIF");
    /// <summary>A copied picture (a screenshot, "Copy image" in a browser or photo app) as a file: the copied file itself when it's there, so nothing is lost, else what Windows makes of it.</summary>
    private static async Task<string?> CopiedPicture(IAsyncDataTransfer d)
    {
        var dir = Path.Combine(Path.GetTempPath(), "cord-pasted", Guid.NewGuid().ToString("N")); var name = "pasted-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        foreach (var (format, ext) in new[] { (GifFormat, ".gif"), (PngFormat, ".png"), (JpegFormat, ".jpg") })
            if (d.Contains(format) && await d.TryGetValueAsync(format) is { Length: > 16 } b) { Directory.CreateDirectory(dir); var p = Path.Combine(dir, name + ext); await File.WriteAllBytesAsync(p, b); return p; }
        if (await d.TryGetBitmapAsync() is not { } bmp) return null;
        using (bmp) { Directory.CreateDirectory(dir); var p = Path.Combine(dir, name + ".png"); bmp.Save(p); return p; }
    }
    /// <summary>Ctrl+V while the message box isn't what's clicked (and no other text field is).</summary>
    public async Task PasteHere()
    {
        if (!_box.IsEnabled) return;
        _box.Focus(); _box.Paste(); await PasteFiles();
    }

    private void AddFile(string path)
    {
        var size = new FileInfo(path).Length;
        if (_c.MaxUploadMB > 0 && size > _c.MaxUploadMB * 1024L * 1024L) { Toasts.Show($"{Path.GetFileName(path)} is too big. The limit here is {_c.MaxUploadMB} MB.", true); return; }
        var p = new Pending { Path = path, Name = Path.GetFileName(path), Size = size };
        _pending.Add(p);
        RenderPending();
        _ = Upload(p);
    }

    private static readonly SemaphoreSlim UploadSlots = new(3);
    private async Task Upload(Pending p)
    {
        try
        {
            var last = 0L;
            var prog = new Progress<double>(v => { var now = Environment.TickCount64; if (v < 1 && now - last < 100) return; last = now; p.Report(v); });
            p.Report(0); p.Label.Text = "Waiting for the files before it…";
            await UploadSlots.WaitAsync(p.Cts.Token); // at most 3 at a time, so a big batch doesn't choke the connection
            p.Label.Text = "Getting ready…";
            try
            {
                // the picture and music check comes first, so a refused file never leaves this device (MediaGate.cs)
                var (file, why) = !_c.ProgramsAllowed && MediaGate.IsProgram(p.Path) ? (p.Path, "Programs can't be sent here.") : await MediaGate.Prepare(_c, p.Path, _c.MediaRulesOf(Channel.ServerId ?? 0), t => Dispatcher.UIThread.Post(() => { if (p.Done == null && p.Progress == 0) p.Label.Text = t; })).WaitAsync(p.Cts.Token); // removing the file frees its place right away
                var cut = file != p.Path; if (cut) { p.Path = file; p.Name = Path.GetFileName(file); p.Size = new FileInfo(file).Length; } // without its music
                p.Cts.Token.ThrowIfCancellationRequested();
                if (why.Length > 0) { p.Error = why; p.No = true; Toasts.Show($"{p.Name} was not sent. {why}", true); Dispatcher.UIThread.Post(() => { p.Finish(); RenderPending(); }); return; }
                p.Clean = true; Dispatcher.UIThread.Post(RenderPending);
                p.Done = await _c.UploadFor(Channel.Id, p.Path, prog, p.Cts.Token);
                if (cut) try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch { }
            }
            finally { UploadSlots.Release(); }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) { p.Error = e.Message; Toasts.Show($"Couldn't upload {p.Name}: {e.Message}", true); }
        Dispatcher.UIThread.Post(() => { p.Finish(); RenderPending(); });
    }

    private void RenderPending() => _carry.Draw?.Invoke();
    private void DrawPending()
    {
        if (_postWaits && _pending.All(p => p.Done != null || p.Error != null)) Dispatcher.UIThread.Post(SendPost); // the post was waiting for these
        _pendingRow.Children.Clear();
        _pendingRow.IsVisible = _pending.Count > 0;
        foreach (var p in _pending)
        {
            var pp = p;
            var isImg = new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" }.Contains(Path.GetExtension(p.Path).ToLowerInvariant());
            Control thumb = new Glyph(isImg ? p.Error != null && !p.Clean ? "eye-off" : "image" : "file", 32) { HorizontalAlignment = HorizontalAlignment.Center };
            // no preview until the check is done, and none of a refused picture
            if (isImg && p.Clean)
            {
                if (p.Thumb != null) thumb = new Image { Source = p.Thumb, Height = 80, Stretch = Stretch.UniformToFill };
                else MakeThumb(p);
            }
            var status = p.Error != null ? T(p.Error, "small").With(t => { t.Foreground = K.Brush("Danger"); t.TextWrapping = TextWrapping.Wrap; t.MaxLines = 4; t.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(t, p.Error); }) : p.Done != null ? T(Size(p.Size), "muted", "small") : (Control)Col(3, Detach(p.Bar), Detach(p.Label));
            var card = new Border
            {
                Width = 170, Padding = new Thickness(8), Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(8), Background = K.Brush("Side"),
                Child = new Grid { Children = { Col(6, new Border { Height = 80, Child = thumb, ClipToBounds = true, CornerRadius = new CornerRadius(4) }, T(p.Name, "small").With(t => t.TextTrimming = TextTrimming.CharacterEllipsis), status),
                    Ic("trash", "Remove", () => { pp.Cts.Cancel(); _pending.Remove(pp); RenderPending(); }, 16, "tool", "red").With(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.VerticalAlignment = VerticalAlignment.Top; }),
                    isImg && !p.Path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) && p.Error == null && p.Clean ? Ic("undo", "Turn right", () => RotatePending(pp), 16, "tool").With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.VerticalAlignment = VerticalAlignment.Top; b.RenderTransform = new ScaleTransform(-1, 1); }) : new Panel() } },
            };
            _pendingRow.Children.Add(card);
        }
    }

    private async void MakeThumb(Pending p)
    {
        var path = p.Path;
        try
        {
            p.Thumb = await Task.Run(() => { using var f = File.OpenRead(path); return Avalonia.Media.Imaging.Bitmap.DecodeToWidth(f, 320); });
            if (_pending.Contains(p)) RenderPending();
        }
        catch { } // not a picture this can open: the icon stays
    }

    /// <summary>notes5: turn a picture a quarter right before sending it (it's uploaded again, turned). GIFs keep their animation, so they aren't turned.</summary>
    private void RotatePending(Pending p)
    {
        try
        {
            using var src = SkiaSharp.SKBitmap.Decode(p.Path) ?? throw new Exception("not a picture");
            using var dst = new SkiaSharp.SKBitmap(src.Height, src.Width);
            using (var cv = new SkiaSharp.SKCanvas(dst)) { cv.Translate(dst.Width, 0); cv.RotateDegrees(90); cv.DrawBitmap(src, 0, 0); }
            var ext = Path.GetExtension(p.Path).ToLowerInvariant();
            var fmt = ext == ".png" ? SkiaSharp.SKEncodedImageFormat.Png : ext == ".webp" ? SkiaSharp.SKEncodedImageFormat.Webp : SkiaSharp.SKEncodedImageFormat.Jpeg;
            var dir = Path.Combine(Path.GetTempPath(), "cord-turned", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            var name = fmt == SkiaSharp.SKEncodedImageFormat.Jpeg && ext is not (".jpg" or ".jpeg") ? Path.ChangeExtension(p.Name, ".jpg") : p.Name;
            var path = Path.Combine(dir, name);
            using (var fs = File.Create(path)) dst.Encode(fs, fmt, 92);
            var at = _pending.IndexOf(p);
            p.Cts.Cancel();
            var np = new Pending { Path = path, Name = name, Size = new FileInfo(path).Length };
            if (at >= 0) _pending[at] = np; else _pending.Add(np);
            RenderPending();
            _ = Upload(np);
        }
        catch (Exception e) { Toasts.Show("Couldn't turn the picture: " + e.Message, true); }
    }

    private static Control Detach(Control c) { if (c.Parent is Panel pp) pp.Children.Remove(c); return c; }
    public static string Size(long b) => b < 1024 ? $"{b} B" : b < 1024 * 1024 ? $"{b / 1024.0:0.#} KB" : b < 1024L * 1024 * 1024 ? $"{b / 1048576.0:0.#} MB" : $"{b / 1073741824.0:0.##} GB";
}
