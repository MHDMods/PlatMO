using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using Cord.App.Ui;
using Cord.Client;
using static Cord.App.Ui.K;

namespace Cord.App.Views;

/// <summary>A voice channel: everyone's tile (camera or picture), screen shares, who's talking, and the call buttons.</summary>
public sealed class CallView : UserControl
{
    private readonly MainView _main;
    private readonly CordClient _c;
    private readonly VoiceSession _v;
    public Channel Channel { get; }
    private readonly Panel _stage = new();
    private readonly Panel _bar = Sys.Phone ? new WrapPanel { ItemSpacing = 10, LineSpacing = 10, HorizontalAlignment = HorizontalAlignment.Center, ItemsAlignment = WrapPanelItemsAlignment.Center }
        : new StackPanel { Orientation = Orientation.Horizontal, Spacing = UiRef.L("callBarGap"), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly ContentControl _stats = new() { HorizontalAlignment = HorizontalAlignment.Center };
    /// <summary>Hold to talk, on a phone (a computer has a key for it).</summary>
    private readonly Border _talk = new() { IsVisible = false, Background = K.Brush("Panel"), CornerRadius = new CornerRadius(28), Height = 56, Child = T("Hold to talk", "h2").With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }) };
    /// <summary>Why a shared screen can't be controlled.</summary>
    private string NoControl(int uid, VoiceState? st) => st?.Phone == true ? _c.UserOf(uid).Shown + "'s phone doesn't allow control yet. They can turn it on in the phone app, in the window that opens when they share their screen."
        : _c.UserOf(uid).Shown + " is sharing from the website, or only one window. To let you control it, they need to share a whole screen from the Windows app.";
    private void Hold(bool on) { _v.Engine.PushToTalkHeld = on; _talk.Background = K.Brush(on ? "Online" : "Panel"); }
    private readonly Dictionary<string, Tile> _tiles = new();
    private string? _focus, _clicked;
    private bool _focusWatched;

    private readonly bool _popped;
    public CallView(MainView main, CordClient c, VoiceSession v, Channel ch, bool popped = false)
    {
        _main = main; _c = c; _v = v; Channel = ch; _popped = popped;
        Background = K.Brush("Stage");
        // the same layout as the website: tiles with an 8px gap, then ping and time above the call buttons (shared/ui.json)
        var g = UiRef.L("stageGap");
        Content = Rows("*,Auto", _stage.Margin(g / 2, g / 2, g / 2, g / 2), new StackPanel { Spacing = 8, Margin = new Thickness(12), Children = { _stats, _talk, _bar } });
        void Rebuild() => Build();
        void Frame(int uid, byte kind) => OnFrame(uid, kind);
        void Spk(int uid, bool on) { foreach (var t in _tiles.Values.Where(t => t.Uid == uid && !t.IsScreen)) t.Border.Classes.Set("speaking", on); }
        void VoiceChanged(int cid) { if (cid == Channel.Id) Build(); }
        v.Changed += Rebuild; v.FrameArrived += Frame; v.SpeakingChanged += Spk; c.VoiceChanged += VoiceChanged; c.UserChanged += _ => Build();
        DetachedFromVisualTree += (_, _) => { v.Changed -= Rebuild; v.FrameArrived -= Frame; v.SpeakingChanged -= Spk; c.VoiceChanged -= VoiceChanged; };
        _talk.PointerPressed += (_, e) => { e.Pointer.Capture(_talk); e.Handled = true; Hold(true); }; _talk.PointerReleased += (_, e) => { e.Handled = true; Hold(false); }; _talk.PointerCaptureLost += (_, _) => Hold(false);
        if (Sys.Phone) DetachedFromVisualTree += (_, _) => Hold(false);
        Build();
    }

    internal bool InHere => _v.Channel == Channel.Id;

    private void Build()
    {
        var room = _c.VoiceStates.GetValueOrDefault(Channel.Id) ?? new();
        var keys = new List<string>();
        foreach (var (uid, st) in room)
        {
            if (st.Screen) keys.Add(uid + ":3");
            keys.Add(uid + ":2");
        }
        foreach (var k in _tiles.Keys.Except(keys).ToList()) _tiles.Remove(k);
        foreach (var k in keys)
        {
            var parts = k.Split(':'); var uid = int.Parse(parts[0]); var screen = parts[1] == "3";
            if (!_tiles.TryGetValue(k, out var t)) _tiles[k] = t = new Tile(this, uid, screen, k);
            t.Update(room[uid]);
            if (_v.Frames.TryGetValue((uid, screen ? (byte)3 : (byte)2), out var f)) t.SetFrame(f);
            else if (!screen) t.SetFrame(null);
            t.Border.Classes.Set("speaking", !screen && _v.Speaking.Contains(uid));
        }
        if (_focus != null && !_tiles.ContainsKey(_focus)) _focus = null;
        // you stopped watching the screen that was big: let go of it, like the website does
        var unwatched = _focus != null && _tiles[_focus].Unwatched;
        if (unwatched && _focusWatched) { _focus = null; unwatched = false; }
        _focusWatched = _focus != null && !unwatched;
        Layout(keys);
        BuildBar();
    }

    private void Layout(List<string> keys)
    {
        _stage.Children.Clear();
        if (keys.Count == 0)
        {
            _stage.Children.Add(Col(12, T("No one is here yet", "h1").With(t => t.HorizontalAlignment = HorizontalAlignment.Center),
                Hint("Join to start talking. Others will see you here.").With(t => t.HorizontalAlignment = HorizontalAlignment.Center))
                .With(p => { p.VerticalAlignment = VerticalAlignment.Center; p.HorizontalAlignment = HorizontalAlignment.Center; }));
            return;
        }
        foreach (var t in _tiles.Values) (t.Border.Parent as Panel)?.Children.Remove(t.Border);
        var g = UiRef.L("stageGap");
        // big tiles: the one you clicked, or else the screen shares you are watching (like the website)
        var big = _focus != null ? new List<string> { _focus } : keys.Where(k => _tiles[k].IsScreen && _tiles[k].Uid != _c.Me && _v.Watching.Contains(_tiles[k].Uid)).ToList();
        if (big.Count > 0 && keys.Count > big.Count)
        {
            var main = new FitGrid { Gap = g };
            foreach (var k in big) main.Children.Add(_tiles[k].Border.With(b => { b.Width = b.Height = double.NaN; b.Margin = default; }));
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var k in keys.Except(big)) { var b = _tiles[k].Border; b.Width = 200; b.Height = 112; b.Margin = default; strip.Children.Add(b); }
            _stage.Children.Add(Rows("*,Auto", main, new ScrollViewer { Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 8, 0, 0) }));
            return;
        }
        // everyone the same size, 16:9, as big as fits, with a short last row centred (three people: two on top, one centred below)
        var grid = new FitGrid { Gap = g };
        foreach (var k in keys) { var b = _tiles[k].Border; b.Width = b.Height = double.NaN; b.Margin = default; grid.Children.Add(b); }
        _stage.Children.Add(grid);
    }

    /// <summary>Lays tiles out at 16:9, picking the column count that makes them biggest, and centres each row and the whole block.</summary>
    private sealed class FitGrid : Panel
    {
        public double Gap { get; set; } = 8;
        private (int cols, double w, double h) Fit(Size s)
        {
            int n = Children.Count; if (n == 0) return (1, 0, 0);
            double W = double.IsInfinity(s.Width) ? 1280 : s.Width, H = double.IsInfinity(s.Height) ? 720 : s.Height;
            (int, double, double) best = (1, 0, 0);
            for (int c = 1; c <= n; c++)
            {
                int r = (n + c - 1) / c;
                double w = (W - Gap * (c - 1)) / c, h = (H - Gap * (r - 1)) / r;
                if (w <= 0 || h <= 0) continue;
                if (w / h > 16 / 9.0) w = h * 16 / 9; else h = w * 9 / 16;
                if (w > best.Item2) best = (c, w, h);
            }
            return best;
        }
        protected override Size MeasureOverride(Size s)
        {
            var (_, w, h) = Fit(s);
            foreach (var c in Children) c.Measure(new Size(w, h));
            return new Size(double.IsInfinity(s.Width) ? 0 : s.Width, double.IsInfinity(s.Height) ? 0 : s.Height);
        }
        protected override Size ArrangeOverride(Size s)
        {
            var (cols, w, h) = Fit(s);
            int n = Children.Count, rows = (n + cols - 1) / cols;
            double top = (s.Height - (rows * h + (rows - 1) * Gap)) / 2;
            for (int i = 0; i < n; i++)
            {
                int r = i / cols, inRow = Math.Min(cols, n - r * cols), c = i % cols;
                double left = (s.Width - (inRow * w + (inRow - 1) * Gap)) / 2;
                Children[i].Arrange(new Rect(left + c * (w + Gap), top + r * (h + Gap), w, h));
            }
            return s;
        }
    }

    internal void ToggleFocus(string key) { _focus = _focus == key ? null : key; _focusWatched = false; Build(); }

    /// <summary>A click on a tile, the same as on the website: every click counts, a second quick one on the same tile also opens the picture in full screen.</summary>
    private void Clicked(Tile t, string key, int count)
    {
        ToggleFocus(key);
        if (count == 2 && _clicked == key && _v.Frames.ContainsKey((t.Uid, t.IsScreen ? (byte)3 : (byte)2))) _main.FullScreenStream(t.Uid, t.IsScreen ? (byte)3 : (byte)2);
        _clicked = key;
    }

    internal void Refresh() => BuildBar();

    private void BuildBar()
    {
        _bar.Children.Clear(); _stats.Content = null; _talk.IsVisible = Sys.Phone && InHere && (Settings.P.Voice.Mode == "ptt" || _v.Engine.ForcePushToTalk);
        if (!InHere)
        {
            var room = _c.VoiceStates.GetValueOrDefault(Channel.Id);
            var full = Channel.UserLimit > 0 && room != null && room.Count >= Channel.UserLimit && !(_c.ServerOfChannel(Channel.Id)?.Can(Perm.MoveMembers) ?? false);
            var join = Btn(full ? "Channel is full" : Channel.IsDm ? "Join Call" : "Join Voice", () => _v.Join(Channel.Id), "green");
            join.IsEnabled = !full && Channel.Can(Perm.Connect);
            if (!Channel.Can(Perm.Connect)) join.Content = "You can't join this channel";
            join.Padding = new Thickness(24, 12);
            _bar.Children.Add(join);
            return;
        }
        // icon-only round buttons (no words next to them); the tooltip and screen-reader name say what each does
        Button Call(string icon, string label, string tip, Action a, params string[] cls) => Ic(icon, tip, a, 20, cls.Prepend("call").ToArray());
        _bar.Children.Add(Call(_v.MicIcon, _v.MicTip, _v.MicTip, _v.ToggleMute, _v.MicOff ? "red" : "")); // deafened means muted too
        _bar.Children.Add(Call(_v.DeafIcon, _v.DeafTip, _v.DeafTip, _v.ToggleDeafen, _v.Deafened ? "red" : ""));
        _bar.Children.Add(Call(_v.Camera != null ? "camera" : "camera-off", "Camera", _v.Camera != null ? "Turn Off Camera" : "Turn On Camera", _v.ToggleCamera, _v.Camera != null ? "on" : ""));
#if PHONE
        if (_v.Camera != null) _bar.Children.Add(Call("undo", "Turn", "Switch between the front and back camera", _v.TurnCamera, ""));
        Button? spk = null; spk = Call("speaker", "Speaker", "Where the sound comes out", () =>
        {
            var on = Settings.P.OutputDevice; var items = new List<Control>(); void Put(string id, string name) => items.Add(ChatPane.Mi((on == id ? "✓ " : "") + name, () => { Settings.Update(p => p.OutputDevice = id); _v.DevicesChanged(); }, "speaker"));
            Put("", "Automatic"); foreach (var d in _v.Audio!.Speakers()) Put(d.Id, d.Name);
            new ContextMenu { ItemsSource = items, Placement = PlacementMode.TopEdgeAlignedLeft }.Open(spk!);
        }, ""); _bar.Children.Add(spk);
#endif
#if !IOS // Apple only lets an app share the whole screen through a second small app beside it
        _bar.Children.Add(Call(_v.Screen != null ? "screen-stop" : "screen", _v.Screen != null ? "Stop" : "Share", _v.Screen != null ? "Stop Streaming" : "Share Your Screen", () => { if (_v.Screen != null) _v.StopScreen(); else _main.PickScreen(); }, _v.Screen != null ? "on" : ""));
#endif
        var shares = (_c.VoiceStates.GetValueOrDefault(Channel.Id) ?? new()).Where(p => p.Value.Screen && p.Key != _c.Me).Select(p => p.Key).ToList();
        if (shares.Count > 1)
        {
            Button? eye = null; eye = Call(shares.Any(_v.Watching.Contains) ? "eye" : "eye-off", "Streams", "Choose which streams to watch", () => WatchMenu(shares).Open(eye!), "");
            _bar.Children.Add(eye);
        }
        if (_v.Controller != 0) _bar.Children.Add(Call("pointer", "Stop Control", $"Take your screen back from {_c.UserOf(_v.Controller).Shown}", _v.TakeBackControl, "red"));
        var fx = Settings.P.Voice.CurrentEffect();
        Button? fxb = null; fxb = Call("voicefx", "Voice", fx != null ? "Voice Changer: " + fx.Name : "Voice Changer", () => _main.OpenVoiceFxMenu(fxb!), fx != null ? "on" : ""); _bar.Children.Add(fxb);
        Button? sb = null; sb = Call("music", "Sounds", "Soundboard", () => _main.OpenSoundboard(sb!), ""); _bar.Children.Add(sb);
        // pop the whole call into its own window (or back into the main one)
        if (_popped)
        {
            _bar.Children.Add(Call("pin", _main.PopTopmost ? "Unpin" : "On Top", _main.PopTopmost ? "Stop keeping this window on top" : "Keep this window on top of other windows", _main.TogglePopTopmost, _main.PopTopmost ? "on" : ""));
            _bar.Children.Add(Call("minimize", "Pop In", "Put the call back in the main window", _main.PopInCall, ""));
        }
        else if (!Sys.Phone) _bar.Children.Add(Call("pip", "Pop Out", "Open the call in its own window", _main.PopOutCall, ""));
        _bar.Children.Add(Call("hangup", "Leave", "Disconnect", _v.Leave, "hang"));
        _stats.Content = _main.CallStats(false);
    }

    private ContextMenu WatchMenu(List<int> shares)
    {
        var sid = _c.ServerOfChannel(Channel.Id)?.Id;
        var items = new List<object>();
        foreach (var u in shares)
        {
            var on = _v.Watching.Contains(u); var uu = u;
            items.Add(ChatPane.Mi((on ? "Stop watching " : "Watch ") + _c.NameIn(sid, u), () => _v.Watch(uu, !on), on ? "eye-off" : "eye"));
        }
        items.Add(new Separator());
        items.Add(ChatPane.Mi("Watch all", () => { foreach (var u in shares) _v.Watch(u, true); }, "eye"));
        items.Add(ChatPane.Mi("Stop watching all", () => { foreach (var u in shares) _v.Watch(u, false); }, "eye-off"));
        return new ContextMenu { ItemsSource = items, Placement = PlacementMode.TopEdgeAlignedLeft };
    }

    private void OnFrame(int uid, byte kind)
    {
        var key = uid + ":" + kind;
        if (!_tiles.TryGetValue(key, out var t)) { if (kind == 3) Build(); return; }
        if (_v.Frames.TryGetValue((uid, kind), out var f)) t.SetFrame(f);
    }

    private sealed class Tile
    {
        public int Uid { get; }
        public bool IsScreen { get; }
        public Border Border { get; }
        private readonly JpegView _img = new();
        private readonly Avatar _av;
        private readonly TextBlock _label = new() { Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, FontSize = 13 };
        private readonly StackPanel _icons = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        private readonly CallView _view;
        private readonly Button _watch;
        private readonly Border _rcBar; private readonly StackPanel _phoneKeys; private readonly Button? _ask;
        private readonly ZoomPan? _zoom;
        private VoiceState? _st;
        private bool Remote => IsScreen && Uid != _view._c.Me;
        public bool Unwatched => Remote && !_view._v.Watching.Contains(Uid);

        public Tile(CallView view, int uid, bool screen, string key)
        {
            _view = view; Uid = uid; IsScreen = screen;
            _av = new Avatar(80).Person(view._c, uid);
            _av.HorizontalAlignment = HorizontalAlignment.Center; _av.VerticalAlignment = VerticalAlignment.Center;
            var label = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8),
                Child = Row(6, _label, _icons),
            };
            // someone else's share waits for you to press Watch Stream, so it costs nothing until you want it
            _watch = Lbl("eye", "Watch Stream", "Watch this screen share", () => view._v.Watch(uid, true), "green");
            _watch.HorizontalAlignment = HorizontalAlignment.Center; _watch.VerticalAlignment = VerticalAlignment.Center; _watch.Margin = new Thickness(0, 130, 0, 0);
            _watch.IsVisible = false;
            // in a small tile (the strip under a big one) the button sits in the middle instead of under the picture
            void Fit()
            {
                var hgt = Border!.Bounds.Height; var small = hgt < 220;
                var k = Math.Clamp((hgt - 50) / 100, 0.4, 1); // the picture shrinks to fit small tiles instead of spilling over the name
                _av.RenderTransform = k < 1 ? new ScaleTransform(k, k) : null; _watch.Margin = new Thickness(0, small ? 0 : 130, 0, 0); _av.Opacity = small && Unwatched ? 0.35 : 1; }
            // while you control this screen: a bar on top with Release, and the picture takes your mouse and keys
            _rcBar = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(190, 0, 0, 0)), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 4, 4), Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsVisible = false,
                Child = Row(8, new Glyph("pointer", 14) { Stroke = Brushes.White }, new TextBlock { Text = "Controlling " + view._c.NameIn(view._c.ServerOfChannel(view.Channel.Id)?.Id, uid) + "'s screen", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                    _phoneKeys = Row(4, new[] { ("Back", 0x1B), ("Home", 0x5B), ("Apps", 0x5D) }.Select(k => (Control)Btn(k.Item1, () => view._v.PressKey(k.Item2)).With(b => { b.Focusable = false; b.Padding = new Thickness(10, 3); })).ToArray()),
                    Btn("Release", () => view._v.ReleaseControl()).With(b => b.Padding = new Thickness(10, 3))),
            };
            // a shared screen can be zoomed (wheel or the buttons) and dragged around, for small text
            Control picture = _img;
            if (screen) { var zp = new Panel { Children = { _img } }; _zoom = new ZoomPan(zp, _img, () => view._v.Controlling == uid); picture = zp; }
            if (Sys.Phone && screen) { _ask = Lbl("pointer", "Request control", "Request control", () => { if (_st?.Controllable == true) view._v.RequestControl(uid); else Toasts.Show(view.NoControl(uid, _st)); }); _ask.HorizontalAlignment = HorizontalAlignment.Right; _ask.VerticalAlignment = VerticalAlignment.Top; _ask.Margin = new Thickness(8); _ask.IsVisible = false; }
            var panel = new Panel { Children = { _av, picture, label, _watch, _rcBar } }; if (_ask != null) panel.Children.Add(_ask);
            if (screen && Sys.Phone && uid == view._c.Me) panel.Children.Add(new TextBlock { Text = "You are sharing your screen", Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0), IsHitTestVisible = false });
            Border = new Border { Classes = { "tile" }, MinHeight = 100, ClipToBounds = true, Child = panel };
            Border.SizeChanged += (_, _) => Fit();
#if !PHONE // a phone has its own page for it (ControlPage)
            if (screen && uid != view._c.Me) RemoteControl.Hook(_img, Border, view._v, uid);
#endif
            // the soundboard emoji of a sound this person just played, big in the middle of the tile
            Control? mark = null;
            void Mark(int u)
            {
                if (u != uid || screen) return;
                if (mark != null) panel.Children.Remove(mark);
                mark = MainView.SoundMark(uid, 46);
                if (mark != null) { mark.HorizontalAlignment = HorizontalAlignment.Center; mark.VerticalAlignment = VerticalAlignment.Center; panel.Children.Add(mark); }
            }
            Border.AttachedToVisualTree += (_, _) => { MainView.SoundMarked += Mark; Mark(uid); };
            Border.DetachedFromVisualTree += (_, _) => MainView.SoundMarked -= Mark;
            _img.Shown += () => _av.IsVisible = false;
            Border.OnClick(e =>
            {
#if PHONE
                if (IsScreen && view._v.Controlling == uid) { view._main.ControlPage(); return; }
#endif
                if (IsScreen && view._v.Controlling == uid) return; view.Clicked(this, key, e.ClickCount); });
            Border.ContextRequested += (_, e) =>
            {
                e.Handled = true;
                if (IsScreen && view._v.Controlling == uid && e.Source is Visual src && (src == _img || src.GetVisualAncestors().Contains(_img))) return; // that right-click went to their screen
                if (!IsScreen) { view._main.UserMenu(uid, Border); return; }
                var items = new List<object>();
                if (Unwatched) items.Add(ChatPane.Mi("Watch Stream", () => view._v.Watch(uid, true), "eye"));
                else
                {
                    if (Remote)
                    {
                        // the stream's own sound: volume, mute, and turning it down while people talk
                        var o = Settings.P.Voice;
                        var vol = o.StreamVolume.GetValueOrDefault(uid, 100);
                        var lbl = T($"Stream Volume {vol}%", "small");
                        var sl = new Slider { Minimum = 0, Maximum = 400, Value = vol, Width = 180 };
                        sl.ValueChanged += (_, e) => { var v = (int)e.NewValue; if (v is > 94 and < 106) v = 100; lbl.Text = $"Stream Volume {v}%"; Settings.Update(p => { if (v == 100) p.Voice.StreamVolume.Remove(uid); else p.Voice.StreamVolume[uid] = v; }); };
                        items.Add(new MenuItem { Header = Col(2, lbl, sl), StaysOpenOnClick = true, Classes = { "plain" } });
                        items.Add(ChatPane.Mi(o.StreamMutes.Contains(uid) ? "Unmute Stream" : "Mute Stream", () => Settings.Update(p => { if (!p.Voice.StreamMutes.Remove(uid)) p.Voice.StreamMutes.Add(uid); }), o.StreamMutes.Contains(uid) ? "speaker" : "mic-off"));
                        items.Add(ChatPane.Mi(o.Attenuation ? "Stop Lowering While People Talk" : "Lower While People Talk", () => Settings.Update(p => p.Voice.Attenuation = !p.Voice.Attenuation)));
                        if (o.Attenuation)
                        {
                            var al = T($"Lower By {o.AttenuationStrength}%", "small");
                            var asl = new Slider { Minimum = 0, Maximum = 100, Value = o.AttenuationStrength, Width = 180 };
                            asl.ValueChanged += (_, e) => { var v = (int)e.NewValue; al.Text = $"Lower By {v}%"; Settings.Update(p => p.Voice.AttenuationStrength = v); };
                            items.Add(new MenuItem { Header = Col(2, al, asl), StaysOpenOnClick = true, Classes = { "plain" } });
                        }
                        items.Add(new Separator());
                        items.Add(ChatPane.Mi("Pop Out Stream", () => view._main.PopOutStream(uid, 3), "pip"));
                        items.Add(ChatPane.Mi("Full Screen", () => view._main.FullScreenStream(uid, 3), "expand"));
                        items.Add(ChatPane.Mi("Stop Watching", () => view._v.Watch(uid, false), "eye-off"));
                    }
                    if (Remote && _st?.Controllable != true && view.InHere) { items.Add(new Separator()); items.Add(ChatPane.Mi("Request Control", () => Toasts.Show(view.NoControl(uid, _st)), "pointer")); }
                    if (Remote && _st?.Controllable == true && view.InHere)
                        items.Add(view._v.Controlling == uid ? ChatPane.Mi("Release Control", () => view._v.ReleaseControl(), "pointer") : ChatPane.Mi("Request Control", () => view._v.RequestControl(uid), "pointer"));
                    items.Add(ChatPane.Mi(view._focus == key ? "Exit Focus" : "Focus", () => view.ToggleFocus(key)));
                }
                items.Add(new Separator());
                items.Add(ChatPane.Mi("Profile", () => view._main.UserMenu(uid, Border)));
                new ContextMenu { ItemsSource = items }.Open(Border);
            };
        }

        public void Update(VoiceState st)
        {
            var name = _view._c.NameIn(_view._c.ServerOfChannel(_view.Channel.Id)?.Id, Uid);
            _label.Text = IsScreen ? name + " — screen" : name;
            _icons.Children.Clear();
            if (IsScreen) _icons.Children.Add(new Border { Background = K.Brush("Danger"), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0), Child = new TextBlock { Text = "LIVE", FontSize = 10, FontWeight = FontWeight.Bold, Foreground = Brushes.White } });
            else
            {
                if (st.Phone) _icons.Children.Add(K.PhoneMark(15));
                if (Settings.P.Voice.LocalMutes.Contains(Uid)) _icons.Children.Add(new Glyph("speaker", 15) { Stroke = new SolidColorBrush(Color.FromRgb(0xff, 0xc5, 0x31)) }.Tip("Muted for you"));
                _icons.Children.AddRange(K.MuteMarks(st, 15, Brushes.White));
            }
            _st = st;
            var ctl = IsScreen && _view._v.Controlling == Uid;
            _rcBar.IsVisible = ctl; _phoneKeys.IsVisible = st.Phone;
            if (st.Phone && _rcBar.Child is StackPanel bar) { _rcBar.HorizontalAlignment = HorizontalAlignment.Left; _rcBar.Margin = new Thickness(8, 8, 0, 0); bar.Orientation = Orientation.Vertical; bar.Children[0].HorizontalAlignment = HorizontalAlignment.Left; } // a phone's picture is narrow, so the bar goes beside it
            if (_ask != null) _ask.IsVisible = Remote && !Unwatched && !ctl && _view.InHere; if (_ask != null) _ask.Opacity = st.Controllable ? 1 : 0.6; Border.Classes.Set("rcon", ctl);
            _watch.IsVisible = Unwatched;
            _av.Opacity = Border.Bounds.Height < 220 && Unwatched ? 0.35 : 1;
            _img.IsVisible = !Unwatched;
            if (Unwatched) { _zoom?.Reset(); _img.Show((Cord.Media.Video.Picture?)null); _av.IsVisible = true; }
            if (IsScreen && !_img.HasPicture) _av.IsVisible = true;
            if (!IsScreen && !st.Camera) SetFrame(null);
        }

        public void SetFrame(Cord.Media.Video.Picture? pic)
        {
            if (pic == null) { _img.Show((Cord.Media.Video.Picture?)null); _av.IsVisible = true; return; }
            _img.Show(pic);
        }
    }
}
