using Avalonia.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.VisualTree;
using Cord.App.Ui;
using static Cord.App.Ui.K;

namespace Cord.App.Views;

/// <summary>
/// The main screen on a phone: the chat fills it, the servers and channels slide in from the left, the members from the right (a button or
/// a swipe). On a tablet or a phone on its side everything stands next to each other, as on a computer.
/// </summary>
public sealed partial class MainView
{
    private const double WideFrom = 840;
    private Border _left = null!, _dim = null!, _right = null!; private Control _mid = null!; private Panel _phone = null!; private bool _wide; private int _open; // -1 left, 1 right, 0 the chat

    private Control PhoneLayout(Border rail, Border side, Control center)
    {
        side.Width = double.NaN; _left = new Border { Classes = { "exact" }, Child = Cols("Auto,*", rail, side), HorizontalAlignment = HorizontalAlignment.Left, Background = K.Brush("Rail") };
        _members.Width = double.NaN; _right = new Border { Classes = { "exact" }, Child = _members, HorizontalAlignment = HorizontalAlignment.Right, Background = K.Brush("Rail") };
        _dim = new Border { Background = Brushes.Black, Opacity = 0, IsHitTestVisible = false }; _dim.PointerPressed += (_, e) => { e.Handled = true; Slide(0); }; _mid = center;
        _phone = new Panel { Children = { center, _dim, _left, _right }, ClipToBounds = true, Background = Brushes.Transparent };
        _phone.SizeChanged += (_, _) => Fit(); Swipes(); return _phone;
    }
    private double LeftWidth => _wide ? UiRef.L("railWidth") + UiRef.L("sidebarWidth") : Math.Min(400, _phone.Bounds.Width * 0.88);
    private double RightWidth => _wide ? UiRef.L("membersWidth") : Math.Min(340, _phone.Bounds.Width * 0.82);
    private void Fit()
    {
        _wide = _phone.Bounds.Width >= WideFrom; _left.Width = LeftWidth; _right.Width = RightWidth; if (_wide) _open = 0;
        Place(_open, false); RenderHeader();
    }
    /// <summary>at: -1 the left list is open, 0 the chat, 1 the members; between them while a finger moves it.</summary>
    private void Place(double at, bool smooth)
    {
        var members = _members.IsVisible; _right.IsVisible = members;
        void Move(Border b, double x)
        {
            b.Transitions = smooth && !Settings.P.ReduceMotion ? new Transitions { new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(170), Easing = new CubicEaseOut() } } : null;
            b.RenderTransform = TransformOperations.Parse($"translateX({x.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}px)");
        }
        Move(_left, _wide ? 0 : -LeftWidth * (1 - Math.Clamp(-at, 0, 1))); Move(_right, _wide ? 0 : RightWidth * (1 - Math.Clamp(at, 0, 1)));
        _mid.Margin = _wide ? new Thickness(LeftWidth, 0, members ? RightWidth : 0, 0) : default;
        _dim.Transitions = smooth ? new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(170) } } : null;
        _dim.Opacity = _wide ? 0 : Math.Min(1, Math.Abs(at)) * 0.55; _dim.IsHitTestVisible = !_wide && Math.Abs(at) > 0.5;
    }
    internal void Slide(int to)
    {
        if (_phone == null || _wide) return; if (to != _open) MainWindowTools.HideKeyboard(this);
        _open = to; Place(to, true);
    }
    private void Swipes()
    {
        Point? from = null; var moving = false; double at = 0; ulong when = 0;
        _phone.AddHandler(PointerPressedEvent, (_, e) =>
        {
            from = null; moving = false; if (_wide || e.Pointer.Type != PointerType.Touch || !e.Pointer.IsPrimary) return; // two fingers zoom, one swipes
            for (var v = e.Source as Visual; v != null && v != _phone; v = v.GetVisualParent()) if (v is Slider or GridSplitter or TextBox || v is ScrollViewer s && s.Extent.Width > s.Viewport.Width + 1 || v == _mini || v is Control c && c.Classes.Contains("zoomed")) return; // these use sideways movement themselves
            from = e.GetPosition(_phone); when = e.Timestamp;
        }, RoutingStrategies.Tunnel, true);
        _phone.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (from is not { } f) return; if (Hold.Fired) { from = null; return; } var d = e.GetPosition(_phone) - f;
            if (!moving) { if (Math.Abs(d.Y) > 14 && Math.Abs(d.Y) > Math.Abs(d.X)) { from = null; return; } if (Math.Abs(d.X) < 18 || Math.Abs(d.X) < Math.Abs(d.Y) * 1.6) return; moving = true; e.Pointer.Capture(_phone); }
            at = _open - d.X / (_open < 0 || _open == 0 && d.X > 0 ? LeftWidth : RightWidth); at = _open switch { < 0 => Math.Clamp(at, -1, 0), > 0 => Math.Clamp(at, 0, 1), _ => Math.Clamp(at, -1, _members.IsVisible ? 1 : 0) };
            Place(at, false); e.Handled = true;
        }, RoutingStrategies.Tunnel, true);
        _phone.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (from is not { } f) return; from = null; if (!moving) return; moving = false; e.Pointer.Capture(null); e.Handled = true;
            var quick = e.Timestamp - when < 300; var d = at - _open; Slide(Math.Abs(d) > (quick ? 0.12 : 0.4) ? _open == 0 ? Math.Sign(d) : 0 : _open);
        }, RoutingStrategies.Tunnel, true);
        _phone.PointerCaptureLost += (_, _) => { if (moving) { moving = false; from = null; Place(_open, true); } };
    }
    /// <summary>The phone's Back button. false: nothing left to go back from.</summary>
    internal bool GoBack()
    {
        if (_open > 0) { Slide(0); return true; }
        if (!_wide && _open == 0) { Slide(-1); return true; }
        return false;
    }
    /// <summary>The red bar only comes when it really takes a while: after the app slept it connects again in a moment.</summary>
    private void OfflineSoon() => DispatcherTimer.RunOnce(() => _offline.IsVisible = !C.Connection.IsOpen && !C.Connection.Resting, TimeSpan.FromSeconds(3));
    private void OnMissed(List<(Cord.Client.Message Message, bool Mention)> l, List<Cord.Client.MissedCall> calls)
    {
        RenderRail(); RenderSide(); Sleep.Fetched(); if (!PhoneNotes.Away) return; // on the screen: the marks at the channels are enough
        foreach (var (m, mention) in l) Tell(m, mention); foreach (var c in calls) CallMissed(c.Channel, c.UserId);
    }
    internal bool OpenFrom(int sid, int cid) { if (_first || C.ChannelOf(cid) == null) return false; Open(sid, cid); return true; }
    private void CallMissed(int cid, int uid) { PhoneNotes.Where = "0:" + cid; if (Settings.P.Notify && !C.Blocked.Contains(uid)) PhoneNotes.Message("Missed call", C.UserOf(uid).Shown + " called you", () => { _w.Activate(); Open(0, cid); }); }
    internal void Shown(bool on) { if (on) { _offline.IsVisible = false; if (!C.Connection.IsOpen) OfflineSoon(); C.MarkRead(_channel); RenderRail(); } UpdateVoiceView(); }

    // ---------- sharing the phone's screen ----------
#if ANDROID
    /// <summary>How to turn on the switch that lets someone control this phone. Android only lets the person do it themselves.</summary>
    private void ControlHelp()
    {
        Control Step(string n, string text) => Cols("28,*", T(n, "h2"), T(text).With(t => t.TextWrapping = TextWrapping.Wrap));
        Overlay.Layer? d = null;
        d = Dialog.Form("Let others control this phone", "You turn this on once. After that, people who watch your screen can ask, and nothing happens until you press Allow.", new Control[]
        {
            Step("1", "Press Open Settings."),
            Step("2", $"Open Installed apps (or Downloaded apps), then {CordApp.Config.Name}, and turn it on."),
            Step("3", "Come back here."),
            T("If Android says it is restricted: press App Info below, open the menu with three dots at the top right, choose Allow restricted settings, and do step 1 again.", "muted", "small").With(t => t.TextWrapping = TextWrapping.Wrap),
            Btn("App Info", () => PhoneTouch.OpenSettings(true)),
        }, "Open Settings", () => { PhoneTouch.OpenSettings(false); return false; }, cancelText: "Close");
        void Done() { if (!PhoneTouch.Ready) return; d.Close(); Toasts.Show("Done. People who watch your screen can now ask to control this phone."); }
        PhoneTouch.Switched += Done; d.Closed += () => PhoneTouch.Switched -= Done;
    }

    private void PickPhoneScreen()
    {
        var sound = new CheckBox { Content = "Share the sound of other apps", IsChecked = Settings.P.ScreenSound, IsVisible = OperatingSystem.IsAndroidVersionAtLeast(29) };
        var hs = new[] { 480, 720, 1080 }; var quality = new ComboBox { ItemsSource = hs.Select(h => h + "p").ToArray(), SelectedIndex = Math.Max(0, Array.IndexOf(hs, Settings.P.ScreenHeight) is >= 0 and var q ? q : 1), HorizontalAlignment = HorizontalAlignment.Stretch };
        var fs = new[] { 15, 30, 60 }; var fps = new ComboBox { ItemsSource = fs.Select(f => f + " fps").ToArray(), SelectedIndex = Math.Max(0, Array.IndexOf(fs, Settings.P.ScreenFps) is >= 0 and var r ? r : 1), HorizontalAlignment = HorizontalAlignment.Stretch };
        // others may control this phone once Android's own switch for it is on
        var may = new CheckBox { Content = "Others can ask to control this phone", IsChecked = Settings.P.PhoneControl }; var set = Btn("Let others control this phone…", ControlHelp);
        void Which() { may.IsVisible = PhoneTouch.Ready; set.IsVisible = !PhoneTouch.Ready; } Which(); PhoneTouch.Switched += Which;
        var sheet = Dialog.Form("Share your screen", "Others see everything on your screen, also other apps and notifications, until you stop.",
            new Control[] { Cols("*,12,*", Col(6, T("RESOLUTION", "label"), quality), null, Col(6, T("FRAME RATE", "label"), fps)), sound, may, set }, "Share", () => { Go(); return true; });
        sheet.Closed += () => PhoneTouch.Switched -= Which;
        async void Go()
        {
            int h = hs[Math.Max(0, quality.SelectedIndex)], f = fs[Math.Max(0, fps.SelectedIndex)]; var s = sound.IsVisible && sound.IsChecked == true; Settings.Update(p => { p.ScreenHeight = h; p.ScreenFps = f; p.ScreenSound = s; p.PhoneControl = may.IsChecked == true; });
            try { if (C.Voice is { ScreenHeight: > 0 } v) h = Math.Min(h, v.ScreenHeight); if (await PhoneScreen.Open(h) is { } src) { if (Voice.Channel == null) src.Dispose(); else Voice.StartScreen(src, s); } }
            catch (Exception e) { Toasts.Show("Couldn't start sharing: " + e.Message, true); Log.Voice("screen: " + e); _ = KeepAlive.Sharing(false); }
        }
    }
#else
    private void PickPhoneScreen() => Toasts.Show("The iPhone app can't share its screen yet.");
#endif
}

internal static class MainWindowTools
{
    public static void HideKeyboard(Visual v) { if (TopLevel.GetTopLevel(v) is { FocusManager: { } f } && f.GetFocusedElement() is TextBox) f.Focus(null); }
}
