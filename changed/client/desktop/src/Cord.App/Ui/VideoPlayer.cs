using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;
using static Cord.App.Ui.K;

namespace Cord.App.Ui;

/// <summary>
/// A video player inside the app (LibVLC decodes almost any format: mp4, mov, mkv, webm, H.264, H.265, AV1...).
/// Pictures are drawn into an ordinary bitmap (no separate native window), so it works inside chat and overlays.
/// Play/pause, seek bar, time, mute and volume, and a bigger view.
/// </summary>
public sealed class VideoPlayer : UserControl
{
    // ---------- one LibVLC for the whole app ----------
    private static LibVLC? _vlc;
    private static volatile bool _tried;
    private static readonly object Loading = new();
    private static VideoPlayer? _current; // only one plays at a time
    public static LibVLC? Vlc
    {
        get
        {
            if (_tried) return _vlc;
            lock (Loading)
            {
            if (_tried) return _vlc;
            try
            {
                // the exe is a single file, so point VLC at the libvlc folder beside it (on Linux/macOS the system VLC is used)
                var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "libvlc", Environment.Is64BitProcess ? "win-x64" : "win-x86");
#if PHONE
                // the phone app loads it when it starts
#else
                if (OperatingSystem.IsWindows() && System.IO.Directory.Exists(dir)) Core.Initialize(dir); else Core.Initialize();
#endif
                _vlc = new LibVLC("--no-video-title-show", "--no-osd", "--no-snapshot-preview", "--quiet");
            }
            catch (Exception e) { Log.Voice("video player unavailable: " + e.Message); _vlc = null; }
            _tried = true;
            return _vlc;
            }
        }
    }
    public static bool Available => Vlc != null;

    private readonly Uri _url;
    private VlcPlayer? _mp;
    private readonly Image _img = new() { Stretch = Stretch.Uniform };
    private readonly Border _poster;
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1000, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _vol = new() { Minimum = 0, Maximum = 100, Value = Sys.Phone ? 100 : 80, Width = 70, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _time = new() { Foreground = Brushes.White, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Text = "0:00" };
    private readonly Button _play, _mute;
    private readonly Grid _bar;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _sync;
    public event Action? ExpandRequested;

    public VideoPlayer(Uri url, string name, bool showExpand = true)
    {
        _url = Cord.Client.ServerTrust.ForMedia(url);
        _poster = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), Width = 64, Height = 64, CornerRadius = new CornerRadius(32), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Glyph("play", 32) { Stroke = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        _poster.OnClick(_ => Toggle());
        ToolTip.SetTip(_poster, "Play " + name);
        Button B(string icon, string tip, Action a) => Ic(icon, tip, a, 18, "tool").With(b => { b.Foreground = Brushes.White; b.Padding = new Thickness(4); });
        _play = B("play", "Play", Toggle);
        _mute = B("speaker", "Mute", () => { if (_mp != null) _mp.Mute = !_mp.Mute; Paint(); });
        _bar = Cols("Auto,*,Auto,Auto,Auto,Auto", _play, _seek.Margin(8, 0, 8, 0), _time, _mute, Sys.Phone ? null : _vol.Margin(4, 0, 4, 0), showExpand ? B("expand", "Bigger", () => ExpandRequested?.Invoke()) : null);
        _bar.Background = new SolidColorBrush(Color.FromArgb(190, 0, 0, 0));
        _bar.VerticalAlignment = VerticalAlignment.Bottom;
        var stage = new Panel { Background = Brushes.Black, Children = { _img, _poster } };
        stage.OnClick(e => { if (e.Source == stage || e.Source == _img) { if (e.ClickCount == 2) ExpandRequested?.Invoke(); else Toggle(); } });
        Content = new Panel { Children = { stage, _bar } };
        _seek.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty && !_sync && _mp is { IsSeekable: true } mp) mp.Position = (float)(_seek.Value / 1000); };
        _vol.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty && _mp != null) { _mp.Volume = (int)_vol.Value; if (_mp.Mute && _vol.Value > 0) _mp.Mute = false; } };
        _tick.Tick += (_, _) => Paint();
        DetachedFromVisualTree += (_, _) => { if (!Moving) Stop(); };
    }

    /// <summary>Set while the player moves between the chat and the big view, so it keeps playing.</summary>
    public bool Moving { get; set; }

    public void Toggle()
    {
        if (Vlc is not { } vlc) { Toasts.Show("The video player couldn't start. Use Download or Open in browser.", true); return; }
        if (_mp == null) Start(vlc);
        else if (_mp.IsPlaying) _mp.Pause();
        else
        {
            if (_mp.State == VLCState.Ended || _mp.State == VLCState.Stopped)
            {
                // play again from the start; Stop waits on the decoder, so do it off the UI thread
                var m = _mp; _poster.IsVisible = false;
                Task.Run(() => { m.Stop(); m.Play(); Dispatcher.UIThread.Post(() => { if (_mp == m) { _tick.Start(); Paint(); } }); });
                if (_current != null && _current != this) _current.Pause();
                _current = this;
                return;
            }
            _mp.Play();
            if (_current != null && _current != this) _current.Pause();
            _current = this;
        }
        _tick.Start();
        Paint();
    }
    public void Pause() { if (_mp?.IsPlaying == true) _mp.Pause(); Paint(); }

    private void Start(LibVLC vlc)
    {
        if (_current != null && _current != this) _current.Pause();
        _current = this;
        _mp = new VlcPlayer(vlc) { Volume = (int)_vol.Value };
        _fmt = Format; _cleanup = Cleanup; _lock = Lock; _unlock = (_, _, _) => { }; _display = Display;
        _mp.SetVideoFormatCallbacks(_fmt, _cleanup);
        _mp.SetVideoCallbacks(_lock, _unlock, _display);
        _mp.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() => Toasts.Show("This video couldn't be played. Try Download.", true));
        _mp.EndReached += (_, _) => Dispatcher.UIThread.Post(Paint);
        using var media = new LibVLCSharp.Shared.Media(vlc, _url);
        _mp.Play(media);
        _poster.IsVisible = false;
    }

    private void Stop()
    {
        _tick.Stop();
        if (_current == this) _current = null;
        var mp = _mp; _mp = null;
        if (mp == null) return;
        // stopping can wait on the decoder: never on the UI thread
        Task.Run(() => { try { mp.Stop(); mp.Dispose(); } catch { } FreeBuffer(); });
        _poster.IsVisible = true;
    }

    private static string Fmt(long ms) { var t = TimeSpan.FromMilliseconds(Math.Max(0, ms)); return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss"); }
    private void Paint()
    {
        var mp = _mp;
        var playing = mp?.IsPlaying == true;
        _play.Content = new Glyph(playing ? "pause" : "play", 18);
        ToolTip.SetTip(_play, playing ? "Pause" : "Play");
        _mute.Content = new Glyph(mp?.Mute == true || _vol.Value == 0 ? "headphones-off" : "speaker", 18);
        if (mp == null) return;
        var len = mp.Length; var ended = mp.State == VLCState.Ended;
        _sync = true;
        if (!_seek.IsPointerOver || !playing) _seek.Value = ended ? 1000 : Math.Max(0, mp.Position) * 1000;
        _sync = false;
        _time.Text = len > 0 ? $"{Fmt(ended ? len : mp.Time)} / {Fmt(len)}" : Fmt(mp.Time);
        if (ended || mp.State == VLCState.Error) { _tick.Stop(); _poster.IsVisible = true; }
    }

    // ---------- pictures from LibVLC (on its threads) into a bitmap ----------
    private VlcPlayer.LibVLCVideoFormatCb? _fmt; private VlcPlayer.LibVLCVideoCleanupCb? _cleanup;
    private VlcPlayer.LibVLCVideoLockCb? _lock; private VlcPlayer.LibVLCVideoUnlockCb? _unlock; private VlcPlayer.LibVLCVideoDisplayCb? _display;
    private IntPtr _buf; private int _w, _h, _pitch;
    private readonly object _gate = new();
    private WriteableBitmap? _wb;
    private int _pending;

    private uint Format(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
        // RV32 = 4 bytes per pixel, B G R X in memory: the same as Bgra8888. Big videos are scaled down to 1280 wide.
        Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);
        if (width > 1280) { height = (uint)(height * 1280.0 / width) & ~1u; width = 1280; }
        lock (_gate)
        {
            FreeBuffer();
            _w = (int)width; _h = (int)height; _pitch = _w * 4;
            _buf = Marshal.AllocHGlobal(_pitch * _h);
        }
        pitches = (uint)_pitch; lines = (uint)_h;
        return 1;
    }
    private void Cleanup(ref IntPtr opaque) { }
    private IntPtr Lock(IntPtr opaque, IntPtr planes) { Marshal.WriteIntPtr(planes, _buf); return IntPtr.Zero; }
    // Smooth playback (up to 60 fps): each decoded picture is copied straight into the on-screen bitmap on VLC's
    // thread (one memcpy, no per-frame allocations), then the image is asked to redraw. Pictures the screen can't
    // keep up with are skipped rather than queued. Only the preview is scaled; the file itself is never changed.
    private void Display(IntPtr opaque, IntPtr picture)
    {
        lock (_gate)
        {
            if (_buf == IntPtr.Zero || _mp == null) return;
            if (_wb == null || _wb.PixelSize.Width != _w || _wb.PixelSize.Height != _h)
            {
                _wb = new WriteableBitmap(new PixelSize(_w, _h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                _newBitmap = true;
            }
            using (var fb = _wb.Lock())
            {
                unsafe
                {
                    if (fb.RowBytes == _pitch) Buffer.MemoryCopy((void*)_buf, (void*)fb.Address, (long)fb.RowBytes * _h, (long)_pitch * _h);
                    else for (int y = 0; y < _h; y++) Buffer.MemoryCopy((void*)(_buf + y * _pitch), (void*)(fb.Address + y * fb.RowBytes), fb.RowBytes, Math.Min(_pitch, fb.RowBytes));
                }
            }
        }
        if (Interlocked.Exchange(ref _pending, 1) == 1) return; // a redraw is already on its way
        Dispatcher.UIThread.Post(() =>
        {
            _pending = 0;
            if (_mp == null) return;
            if (_newBitmap || _img.Source != _wb) { _newBitmap = false; _img.Source = _wb; _poster.IsVisible = false; }
            _img.InvalidateVisual();
        }, DispatcherPriority.Render);
    }
    private volatile bool _newBitmap;
    private void FreeBuffer() { lock (_gate) { if (_buf != IntPtr.Zero) { Marshal.FreeHGlobal(_buf); _buf = IntPtr.Zero; } } }
}
