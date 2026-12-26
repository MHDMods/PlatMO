using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Cord.App.Ui;
using Cord.Client;
using static Cord.App.Ui.K;

namespace Cord.App.Views;

// 0.0.21 (notes5): polls, view-once messages and server stickers in the chat, and their buttons in the message box
public sealed partial class ChatPane
{
    private bool _onceNext; // the next message you send is view once

    private bool TakeOnce() { var o = _onceNext; if (o) { _onceNext = false; PaintTools(); } return o; }

    private void AddExpressionTools(Channel ch)
    {
        if (_tools == null) return;
        // only there while it's on, so you see it and can turn it off
        if (_onceNext) _tools.Children.Add(Ic("once", "View once is on: each person can open your next message one time. Click to turn it off.", () => { _onceNext = false; PaintTools(); }, 20, "tool", "on"));
    }

    /// <summary>The plus button: everything else you can add or switch, in one list.</summary>
    private void OpenPlus()
    {
        var ch = _c.ChannelOf(Channel.Id) ?? Channel; var items = new List<Control>();
        void Add(string text, string icon, Action a, bool on = false) => items.Add(Mi(on ? text + "  ✓" : text, a, icon));
        if (ch.IsDm || ch.Can(Perm.AttachFiles)) Add("Upload a File", "upload", () => _ = PickFiles());
#if PHONE
        if (ch.IsDm || ch.Can(Perm.AttachFiles)) { Add("Take a Photo", "photo", () => _ = FromCamera(false)); Add("Record a Video", "camera", () => _ = FromCamera(true)); }
#endif
        if ((ch.IsDm || ch.Can(Perm.CreatePolls)) && !ch.IsForum) Add("Create a Poll", "poll", PollDialog);
        Add("Insert a Date", "clock", DateDialog); if (!ch.IsForum) Add("Use a Command", "text", () => { _box.Text = "/"; _box.CaretIndex = 1; _box.Focus(); });
        if (!ch.IsForum) Add("Send as View Once", "once", () => { _onceNext = !_onceNext; PaintTools(); if (_onceNext) Toasts.Show("View once: each person can open your next message one time"); }, _onceNext);
        items.Add(new Separator());
        Add("Text Formatting", "text", () => _fmtBar.IsVisible = !_fmtBar.IsVisible, _fmtBar.IsVisible);
        var silent = Settings.P.HideTyping;
        Add("Silent Typing", silent ? "keyboard-off" : "keyboard", () => { Settings.Update(p => p.HideTyping = !p.HideTyping); Toasts.Show(Settings.P.HideTyping ? "Silent typing on: nobody sees you typing." : "Silent typing off."); }, silent);
        new ContextMenu { ItemsSource = items, Placement = PlacementMode.TopEdgeAlignedLeft }.Open(_plus!);
    }

    private static string _lastExpr = "e"; // the tab used last opens first
    /// <summary>Emojis, stickers and GIFs in one window with a tab for each.</summary>
    private void OpenExpressions(Control anchor)
    {
        var slot = new ContentControl(); Pop.Handle? pop = null; var tabs = new Dictionary<string, Button>();
        Pop.Handle Into(Control a, Control content) { slot.Content = content; return new Pop.Handle(() => pop?.Close()); }
        async void SendGif(string url) { if (Channel.IsForum) Insert(((_box.Text ?? "").Length > 0 ? " " : "") + url); else if (CanSend && !await MediaGate.StopGif(_c, url, _c.MediaRulesOf(Channel.ServerId ?? 0))) _c.SendMessage(Channel.Id, url); }
        void Gifs(string first) => _main.OpenGifPicker(anchor, SendGif, Into, _c.Servers.Count == 0 ? null : () => OpenStickers(anchor, "g", Into, Gifs), first);
        void Go(string what)
        {
            _lastExpr = what; foreach (var (k, b) in tabs) b.Classes.Set("primary", k == what);
            if (what == "g") Gifs("");
            else if (what == "s") OpenStickers(anchor, "s", Into, null);
            else Emoji.Open(anchor, e =>
            {
                var t = _box.Text ?? ""; var at = Math.Clamp(_box.CaretIndex, 0, t.Length);
                _box.Text = t.Insert(at, e); _box.CaretIndex = at + e.Length; _box.Focus();
            }, Hidden, Into);
        }
        if (Channel.IsForum && _lastExpr == "s") _lastExpr = "e"; // a sticker is a message of its own
        foreach (var (k, text, icon) in new[] { ("e", "Emojis", "smile"), ("s", "Stickers", "sticker"), ("g", "GIFs", "gif") }.Where(x => !Channel.IsForum || x.Item1 != "s"))
            tabs[k] = Lbl(icon, text, "", () => Go(k), "small").With(b => { b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Center; });
        Go(_lastExpr);
        pop = Pop.Show(anchor, Col(8, Cols("*,6,*,6,*", tabs["e"], null, tabs["s"], null, tabs["g"]), slot).With(p => { if (!Sys.Phone) p.Width = 444; }));
    }

    // ---------- view once ----------
    private Control OnceBody(Message m)
    {
        var kinds = m.OnceKinds.Count > 0 ? m.OnceKinds : m.Attachments.Select(a => a.Mime.Split('/')[0]).ToList();
        var kind = kinds.Contains("video") ? "video" : kinds.Contains("image") ? "photo" : kinds.Contains("audio") ? "audio" : kinds.Count > 0 ? "file" : "message";
        string title, sub; var canOpen = false; var voice = m.OnceVoice; var what = voice ? "One time voice message" : "View once " + kind;
        if (m.UserId == _c.Me) { title = what; sub = m.Failed ? "Not sent" : m.Sending ? "Sending…" : m.OpenedBy.Count == 0 ? (voice ? "Not played yet" : "Not opened yet") : (voice ? "Played by " : "Opened by ") + Plural(m.OpenedBy.Count, "person", "people"); }
        else if (m.OpenedBy.Contains(_c.Me)) { title = voice ? "Played" : "Opened"; sub = voice ? "One time voice message" : kind; }
        else { title = what; sub = Sys.Phone ? "Tap to " + (voice ? "listen" : "open") : voice ? "Click to listen. You can listen once." : "Click to open. You can open it once."; canOpen = true; }
        var card = new Border
        {
            Background = K.Brush("Side"), BorderBrush = K.Brush("Divider"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18), Padding = new Thickness(12, 8),
            HorizontalAlignment = HorizontalAlignment.Left, Opacity = title is "Opened" or "Played" ? 0.7 : 1,
            Child = Row(8, voice ? Row(2, new Glyph("mic", 20) { VerticalAlignment = VerticalAlignment.Center }, new Glyph("once", 14) { VerticalAlignment = VerticalAlignment.Bottom }) : new Glyph("once", 20) { VerticalAlignment = VerticalAlignment.Center }, T(title, "").With(t => { t.FontWeight = FontWeight.SemiBold; t.VerticalAlignment = VerticalAlignment.Center; }),
                T(sub, "muted", "small").With(t => t.VerticalAlignment = VerticalAlignment.Center)),
        };
        if (m.UserId == _c.Me && m.OpenedBy.Count > 0 && !Channel.IsDm) ToolTip.SetTip(card, string.Join(", ", m.OpenedBy.Take(20).Select(u => _c.NameIn(Channel.ServerId, u))));
        if (canOpen)
        {
            card.Cursor = new Cursor(StandardCursorType.Hand);
            var asked = false;
            card.OnClick(_ => { if (asked) return; asked = true; _c.OpenOnce(m.Id); });
        }
        return card;
    }

    // ---------- polls ----------
    private Control PollBody(Message m)
    {
        var pl = m.Poll!;
        var votes = pl.Votes.Count == pl.Options.Count ? pl.Votes : pl.Options.Select(_ => new List<int>()).ToList();
        var total = votes.SelectMany(v => v).Distinct().Count();
        var mine = votes.Select(v => v.Contains(_c.Me)).ToList();
        var voted = mine.Any(x => x);
        var ended = pl.Ended;
        var most = votes.Select(v => v.Count).DefaultIfEmpty(0).Max();
        var col = Col(6, T(pl.Question, "").With(t => { t.FontSize = 16; t.FontWeight = FontWeight.Bold; t.TextWrapping = TextWrapping.Wrap; }),
            T(ended ? "Poll ended" : pl.Multi ? "Select one or more answers" : "Select one answer", "muted", "small"));
        for (var i = 0; i < pl.Options.Count; i++)
        {
            var idx = i; var n = votes[i].Count; var pct = total == 0 ? 0 : (int)Math.Round(100.0 * n / total);
            var showPct = voted || ended;
            var fill = new Border { Background = new SolidColorBrush(ended && n > 0 && n == most ? Color.FromArgb(80, 35, 165, 90) : Color.FromArgb(70, 88, 101, 242)), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(7) };
            var check = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(pl.Multi ? 4 : 9), BorderThickness = new Thickness(2), BorderBrush = mine[i] ? K.Brush("Accent") : K.Brush("Muted"), Background = mine[i] ? K.Brush("Accent") : Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center,
                Child = mine[i] ? new Glyph("check", 12) { Stroke = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null };
            var line = Cols("Auto,*,Auto", check, T(pl.Options[i], "").With(t => { t.Margin = new Thickness(10, 0); t.TextWrapping = TextWrapping.Wrap; t.VerticalAlignment = VerticalAlignment.Center; }),
                T(showPct ? pct + "%" : "", "muted").With(t => { t.FontWeight = FontWeight.SemiBold; t.VerticalAlignment = VerticalAlignment.Center; }));
            var grid = new Grid { Children = { fill, line.Margin(12, 9, 12, 9) } };
            var opt = new Border { CornerRadius = new CornerRadius(8), Child = grid, ClipToBounds = true, Classes = { "answer" } };
            if (mine[i]) opt.Classes.Add("mine");
            opt.SizeChanged += (_, e) => fill.Width = showPct ? e.NewSize.Width * pct / 100.0 : 0;
            if (showPct) ToolTip.SetTip(opt, Plural(n, "vote", "votes") + (n > 0 && !Channel.IsDm ? ": " + string.Join(", ", votes[i].Take(15).Select(u => _c.NameIn(Channel.ServerId, u))) : ""));
            if (!ended && !m.Sending)
            {
                opt.Classes.Add("can"); opt.Cursor = new Cursor(StandardCursorType.Hand);
                opt.OnClick(_ =>
                {
                    var sel = Enumerable.Range(0, mine.Count).Where(k => mine[k]).ToList();
                    if (pl.Multi) { if (sel.Contains(idx)) sel.Remove(idx); else sel.Add(idx); } else sel = sel.Contains(idx) ? new() : new() { idx };
                    _c.Vote(m.Id, sel);
                });
            }
            col.Children.Add(opt);
        }
        var left = DateTimeOffset.FromUnixTimeMilliseconds(pl.Ends) - DateTimeOffset.UtcNow;
        var foot = Row(6, T(Plural(total, "vote", "votes") + "  ·  " + (ended ? "Ended " + Stamp(DateTimeOffset.FromUnixTimeMilliseconds(pl.Ends).LocalDateTime) : left.TotalDays >= 1 ? $"{Math.Ceiling(left.TotalDays)} days left" : left.TotalHours >= 1 ? $"{Math.Ceiling(left.TotalHours)}h left" : $"{Math.Max(1, Math.Ceiling(left.TotalMinutes))}m left"), "muted", "small").With(t => t.VerticalAlignment = VerticalAlignment.Center));
        if (voted && !ended) foot.Children.Add(Small("undo", "Remove Vote", () => _c.Vote(m.Id, Array.Empty<int>())));
        if (!ended && !m.Sending && (m.UserId == _c.Me || (!Channel.IsDm && (_c.ChannelOf(Channel.Id)?.Can(Perm.ManageMessages) ?? false))))
            foot.Children.Add(Small("stop", "End Poll", async () => { if (await Dialog.Confirm("End this poll now?", "Nobody can vote after it ends.", "End Poll", false)) _c.EndPoll(m.Id); }, "bad"));
        col.Children.Add(foot);
        return new Border { Background = K.Brush("Side"), BorderBrush = K.Brush("Divider"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Width = 440, HorizontalAlignment = HorizontalAlignment.Left, Child = col }; // a fixed width, so showing the results doesn't make it grow
    }

    private void PollDialog()
    {
        var q = Input("", "What do you want to ask?", 300);
        var answers = new List<TextBox>();
        var list = Col(6);
        Button more = null!;
        void Add()
        {
            if (answers.Count >= 10) return;
            var box = Input("", "Answer " + (answers.Count + 1), 55);
            Grid row = null!;
            row = Cols("*,Auto", box, Ic("trash", "Remove answer", () => { if (answers.Count <= 2) return; answers.Remove(box); list.Children.Remove(row); more.IsEnabled = true; }, 16, "tool").Margin(6, 0, 0, 0));
            answers.Add(box); list.Children.Add(row);
            if (more != null) more.IsEnabled = answers.Count < 10;
        }
        more = Small("plus", "Add Answer", () => { Add(); answers[^1].Focus(); }); more.HorizontalAlignment = HorizontalAlignment.Left;
        Add(); Add();
        var hours = new[] { (1, "1 hour"), (4, "4 hours"), (8, "8 hours"), (24, "24 hours"), (72, "3 days"), (168, "1 week"), (336, "2 weeks"), (0, "Custom...") };
        var dur = new ComboBox { ItemsSource = hours.Select(h => h.Item2).ToList(), SelectedIndex = 3, MinWidth = 200 };
        // a custom duration: a number and a unit (minutes, hours, days), from 1 minute to 30 days
        var units = new[] { ("Minutes", 1), ("Hours", 60), ("Days", 1440) };
        var num = new NumericUpDown { Minimum = 1, Maximum = 999, Value = 2, Increment = 1, FormatString = "0", Width = 120 };
        var unit = new ComboBox { ItemsSource = units.Select(u => u.Item1).ToList(), SelectedIndex = 1, MinWidth = 120 };
        var customRow = Row(8, num, unit).With(r => r.IsVisible = false);
        dur.SelectionChanged += (_, _) => customRow.IsVisible = hours[Math.Max(0, dur.SelectedIndex)].Item1 == 0;
        int Minutes() => hours[Math.Max(0, dur.SelectedIndex)].Item1 is > 0 and var hr ? hr * 60 : (int)(num.Value ?? 1) * units[Math.Max(0, unit.SelectedIndex)].Item2;
        var multi = new CheckBox { Content = "Allow more than one answer" };
        Dialog.Form("Create a poll", null, new Control[] { T("QUESTION", "label"), q, T("ANSWERS", "label"), list, more, T("DURATION", "label"), dur, customRow, multi }, "Post", () =>
        {
            var o = answers.Select(a => (a.Text ?? "").Trim()).Where(a => a.Length > 0).ToList();
            if ((q.Text ?? "").Trim().Length == 0 || o.Count < 2) { Toasts.Show("A poll needs a question and at least two answers", true); return false; }
            var mins = Minutes();
            if (mins > 30 * 1440) { Toasts.Show("A poll can run for up to 30 days", true); return false; }
            _c.SendPoll(Channel.Id, q.Text!.Trim(), o, multi.IsChecked == true, mins);
            return true;
        });
    }

    // ---------- stickers and server GIFs ----------
    private Control StickerBody(StickerRef sk)
    {
        if (sk.Gone) return Row(6, new Glyph("sticker", 18), T("Deleted sticker", "muted").With(t => t.FontStyle = FontStyle.Italic));
        var img = new AnimatedImage { MaxSide = 160, Width = 160, Height = 160, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left }.Load(_c.StickerUrl(sk.Id));
        ToolTip.SetTip(img, sk.Name + (_c.ServerOf(sk.ServerId) is { } s ? "  ·  from " + s.Name : ""));
        return img;
    }

    /// <param name="kind">"s": stickers, "g": the servers' own GIFs (gifs: opens the other GIF tabs).</param>
    private void OpenStickers(Control anchor, string kind, Pop.Shower show, Action<string>? gifs)
    {
        var here = Srv;
        var ext = Channel.IsDm || (_c.ChannelOf(Channel.Id)?.Can(Perm.ExternalStickers) ?? false);
        var servers = new List<Server>(); if (here != null) servers.Add(here);
        if (ext) servers.AddRange(_c.Servers.Where(s => s != here));
        foreach (var s in servers) { bool has; lock (_c.Stickers) has = _c.Stickers.ContainsKey(s.Id); if (!has) _c.LoadStickers(s.Id); }
        Pop.Handle? pop = null;
        var q = Input("", kind == "s" ? "Search stickers" : "Search server GIFs", 40);
        var body = Col(8);
        var scroll = new ScrollViewer { Content = body, Height = 380, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        void Fill()
        {
            body.Children.Clear(); var f = (q.Text ?? "").Trim(); var any = false; var loading = false;
            foreach (var s in servers)
            {
                List<Sticker>? l; lock (_c.Stickers) _c.Stickers.TryGetValue(s.Id, out l);
                if (l == null) { loading = true; continue; }
                var mine = l.Where(x => x.Kind == kind && (f.Length == 0 || x.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || x.Emoji.Contains(f))).ToList();
                if (mine.Count == 0) continue; any = true;
                body.Children.Add(T(s.Name.ToUpperInvariant(), "label"));
                var w = new WrapPanel();
                foreach (var x in mine)
                {
                    var img = new AnimatedImage { MaxSide = 120, Width = 84, Height = 84, Stretch = Stretch.Uniform }.Load(_c.StickerUrl(x.Id));
                    var cell = new Button { Content = img, Padding = new Thickness(4), Margin = new Thickness(0, 0, 6, 6), Classes = { "tool" } };
                    ToolTip.SetTip(cell, (x.Emoji.Length > 0 ? x.Emoji + " " : "") + x.Name);
                    var sid = s.Id;
                    cell.Click += (_, e) => { e.Handled = true; pop?.Close(); if (CanSend) _c.SendSticker(Channel.Id, x, sid); };
                    w.Children.Add(cell);
                }
                body.Children.Add(w);
            }
            if (!any) body.Children.Add(Hint(loading ? "Loading…" : kind == "s" ? "No stickers yet." : "No server GIFs yet."));
        }
        var tabs = gifs == null ? null : Row(6, Btn("Favourites", () => gifs("fav"), "small"), _c.GifSearch ? Btn("Trending", () => gifs("trend"), "small") : null, Btn("Server GIFs", () => { }, "small", "primary"));
        void Changed(int sid) { if (servers.Any(s => s.Id == sid)) Avalonia.Threading.Dispatcher.UIThread.Post(Fill); }
        _c.StickersChanged += Changed;
        q.TextChanged += (_, _) => Fill();
        var upload = here != null && here.Can(Perm.CreateExpressions) ? Btn("Upload", () => { pop?.Close(); _ = _main.UploadSticker(here, kind); }, "small") : null;
        var content = Col(8, Cols("*,Auto", q, upload?.Margin(6, 0, 0, 0)), tabs, scroll,
            Hint(here == null ? "From your servers." : ext ? "From this server first, then your other servers." : "Only the ones from this server can be used here."));
        content.DetachedFromVisualTree += (_, _) => _c.StickersChanged -= Changed;
        Fill();
        pop = show(anchor, content);
        if (!Sys.Phone) Avalonia.Threading.Dispatcher.UIThread.Post(() => q.Focus());
    }
}
