using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Cord.App.Ui;
using Cord.App.Views;
using Cord.Client;

namespace Cord.App;

/// <summary>
/// The phone's screen, in place of the desktop's MainWindow: the sign-in screen or the app, with overlays and notices on top.
/// It lives as long as the app does. Android may close and open the screen around it meanwhile.
/// </summary>
public sealed class MainWindow : UserControl
{
    private readonly ContentControl _host = new();
    private readonly LayoutTransformControl _zoom;
    private readonly Border _room;
    public CordClient? Client { get; private set; }
    public Uri? Server { get; private set; }
    public MainView? Main { get; private set; }
    private bool _signingOut;
    public bool IsActive { get; private set; } = true;
    public WindowIcon? Icon => null;
    private TopLevel? Top => TopLevel.GetTopLevel(this);
    public IClipboard? Clipboard => Top?.Clipboard;
    public ILauncher? Launcher => Top?.Launcher;
    public IStorageProvider StorageProvider => Top!.StorageProvider;

    public MainWindow()
    {
        var overlay = new Panel { IsVisible = false };
        var toasts = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 176), IsHitTestVisible = false };
        var notes = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 8, 8, 0) };
        _zoom = new LayoutTransformControl { Child = new Panel { Children = { _host, overlay, notes, toasts } } };
        Content = _room = new Border { Child = _zoom };
        Background = K.Brush("Rail");
        Overlay.Attach(overlay, this); Toasts.Attach(toasts); Notifier.Attach(notes);
        ApplyZoom(); Settings.Changed += ApplyZoom; Settings.Changed += KeepAlive.Refresh;
        CordApp.ThemeChanged += Bars;
#if IOS
        EdgeSwipe();
#endif

        var token = Settings.Token;
        if (token != null && Uri.TryCreate(Settings.P.Server, UriKind.Absolute, out var srv)) Start(srv, token);
        else ShowLogin();
    }

    // ---------- the phone's screen around it ----------
    /// <summary>Android made a new screen: take this out of the old one first.</summary>
    public MainWindow Fresh() { if (Parent is ContentControl c) c.Content = null; else if (Parent is Panel p) p.Children.Remove(this); return this; }
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e); if (Top is not { } t) return;
        t.BackRequested += OnBack; if (t.InputPane is { } k) k.StateChanged += OnKeyboard; Bars();
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e); if (Top is not { } t) return;
        _follow?.Stop(); t.BackRequested -= OnBack; if (t.InputPane is { } k) k.StateChanged -= OnKeyboard;
    }
    /// <summary>The bars of the phone at the top and bottom take the colour of the app.</summary>
    private void Bars() { if (Top?.InsetsManager is { } i) { i.DisplayEdgeToEdgePreference = true; if (K.Brush("Rail") is ISolidColorBrush b) i.SystemBarColor = b.Color; } }
    /// <summary>The keyboard covers the bottom of the screen: everything moves up above it.</summary>
    private void OnKeyboard(object? s, InputPaneStateEventArgs e)
    {
        var h = e.NewState == InputPaneState.Open && Top is { } t ? t.Bounds.Height - e.EndRect.Y : 0; var safe = Top?.InsetsManager?.SafeAreaPadding.Bottom ?? 0; // EndRect.Height leaves the bar at the bottom out, its top is exact
        _room.Padding = new Thickness(0, 0, 0, Math.Max(0, h - safe));
        if (e.NewState != InputPaneState.Open) { _follow?.Stop(); return; }
#if ANDROID
        if (_follow == null) { _follow = new() { Interval = TimeSpan.FromMilliseconds(150) }; _follow.Tick += (_, _) => FollowKeyboard(); }
        _settled = Environment.TickCount64 + 600; _follow.Start();
#endif
    }
    private DispatcherTimer? _follow;
#if ANDROID
    private long _settled;
    /// <summary>A keyboard can grow or shrink while it is open (a row of suggestions, emojis, another language) without telling: its real height is looked up while it shows.</summary>
    private void FollowKeyboard()
    {
        if (Environment.TickCount64 < _settled || Top is not { } t || MainActivity.One?.Window?.DecorView is not { } view) return; // still sliding in
        if (AndroidX.Core.View.ViewCompat.GetRootWindowInsets(view) is not { } all || !all.IsVisible(AndroidX.Core.View.WindowInsetsCompat.Type.Ime())) return;
        var h = (all.GetInsets(AndroidX.Core.View.WindowInsetsCompat.Type.Ime())?.Bottom ?? 0) / t.RenderScaling;
        var to = Math.Max(0, h - (t.InsetsManager?.SafeAreaPadding.Bottom ?? 0));
        if (Math.Abs(to - _room.Padding.Bottom) > 1) _room.Padding = new Thickness(0, 0, 0, to);
    }
#else
    /// <summary>An iPhone has no Back button. A finger that comes in from the left edge does the same, while a page or dialog is open (the chat has its own swipe there).</summary>
    private void EdgeSwipe()
    {
        Point? from = null;
        AddHandler(PointerPressedEvent, (_, e) => { var p = e.GetPosition(this); from = p.X <= 26 && Overlay.AnyOpen && e.Pointer.Type == PointerType.Touch && e.Pointer.IsPrimary ? p : null; }, RoutingStrategies.Tunnel, true);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (from is not { } f) return; var d = e.GetPosition(this) - f; if (Math.Abs(d.Y) > 40 && Math.Abs(d.Y) > d.X) { from = null; return; }
            if (d.X < 70) return; from = null; e.Pointer.Capture(null); e.Handled = true; OnBack(null, e);
        }, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, (_, _) => from = null, RoutingStrategies.Tunnel, true);
    }
#endif
    /// <summary>Back arrives as Esc first, which closes an open menu or list. Then it has done its work.</summary>
    private static long _menuAt;
    static MainWindow() => Avalonia.Controls.Primitives.Popup.IsOpenProperty.Changed.AddClassHandler<Avalonia.Controls.Primitives.Popup>((_, e) => { if (e.NewValue is false && e.OldValue is true) _menuAt = Environment.TickCount64; });
    private void OnBack(object? s, RoutedEventArgs e)
    {
        e.Handled = true;
        if (Environment.TickCount64 - _menuAt < 400) { _menuAt = 0; return; }
        if (Overlay.CloseTop() || Main?.GoBack() == true) return;
#if ANDROID
        MainActivity.One?.MoveTaskToBack(true);
#endif
    }
    internal void Shown(bool on)
    {
        IsActive = on; if (on) Settings.Save();
        KeepAlive.Files(!on && Cord.Client.Api.Sending); if (!on) PrayerAlarm.Set();
        Sleep.Update(); if (on) Sleep.Missed(); Main?.Shown(on);
    }

    private double _lastZoom;
    private void ApplyZoom()
    {
        var z = Math.Clamp(Settings.P.Zoom, 50, 200) / 100.0; if (Math.Abs(z - _lastZoom) < 0.001) return;
        _lastZoom = z; _zoom.LayoutTransform = Math.Abs(z - 1) < 0.001 ? null : new ScaleTransform(z, z);
    }

    // ---------- the same as on the desktop ----------
    public void ShowLogin(string? message = null) { Main = null; _host.Content = new LoginView(this, message); }

    /// <summary>Signed in: connect and show the app.</summary>
    public void Start(Uri server, string token, string? password = null)
    {
        Server = server;
        var c = new CordClient(server, token) { Post = a => Dispatcher.UIThread.Post(a), KeyStore = new DeviceKeyStore(), PendingPassword = password };
        Client = c; c.Connection.Quiet = PhoneNotes.Away && !KeepAlive.Online; c.Ready += PhonePush.Setup; c.Ready += Sleep.Missed; c.Ready += () => Dispatcher.UIThread.Post(PhoneNotes.Go); c.PushChanged += PhonePush.Setup;
        c.SignedOut += () => SignOut("You were signed out. Please log in again.", serverSide: false);
        UploadedFonts.Attach(c);
        var m = Main = new MainView(this, c);
        m.Voice.Changed += () => KeepAlive.Update(m); KeepAlive.Refresh();
        var loading = new LoadingView(); loading.Status("connecting to the server", 30);
        _host.Content = new Panel { Children = { m, loading } };
        var ready = false; c.Ready += () => { ready = true; loading.Status("loading your servers", 85); loading.Done(); PhoneNotes.AskOnce(); };
        DispatcherTimer.RunOnce(() => loading.Status("still trying to reach the server", 30), TimeSpan.FromSeconds(4));
        DispatcherTimer.RunOnce(() =>
        {
            if (ready || Client != c) return;
            loading.Status($"can't reach {server.Authority}, still trying", 30);
            loading.Offer("Change Server Address", () => SignOut($"Couldn't reach {server.Authority}. Check the server address.", serverSide: false));
        }, TimeSpan.FromSeconds(10));
        c.Start();
    }

    /// <summary>Back to the sign-in screen. Safe to call more than once.</summary>
    public async void SignOut(string? message = null, bool serverSide = true, Uri? newServer = null)
    {
        if (_signingOut) return; _signingOut = true;
        try
        {
            var c = Client; var m = Main; Client = null; Main = null;
            Overlay.CloseAll();
            Settings.Update(p => { if (newServer != null) p.Server = newServer.ToString().TrimEnd('/'); });
            Settings.Token = null; Settings.Save(); PhonePush.Off("");
            ShowLogin(message); m?.Shutdown(); KeepAlive.Refresh();
            if (c != null) { if (serverSide) await c.Api.Logout(c.Token); await c.DisposeAsync(); }
        }
        catch (Exception e) { Log.Crash(e, "sign out"); }
        finally { _signingOut = false; }
    }
    public void UpdateTray() => KeepAlive.Refresh();
    public void Activate() => BringToFront();
    public void BringToFront() => PhoneNotes.OpenApp();
}
