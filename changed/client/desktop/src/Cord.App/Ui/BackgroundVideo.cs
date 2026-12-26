using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Cord.Client;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Cord.App.Ui;

/// <summary>
/// A custom background (Appearance > Custom Background): a picture, a video that plays silently on a loop, or an .html page, behind the panels,
/// in place of the waves. Drawn into a bitmap like the chat video player, so the panels sit on top of it.
/// Scaled down to at most 1280 wide and paused while the window is minimized or hidden, to keep it light.
/// An .html page runs in Windows' own web view, off screen, and its pictures are drawn here (HtmlPage.cs), so the panels stay on top.
/// </summary>
public sealed class BackgroundVideo : Panel
{
    private readonly Image _img = new() { Stretch = Stretch.UniformToFill };
    private VlcPlayer? _mp;
    private LibVLCSharp.Shared.Media? _media;
    private HtmlPage? _page;
    private string _playing = "";

    public static bool IsVideo(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".webm" or ".mkv" or ".mov" or ".m4v" or ".avi" or ".gif";
    public static bool IsPicture(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp";
    public static bool IsHtml(string path) => Path.GetExtension(path).ToLowerInvariant() is ".html" or ".htm";
    /// <summary>What to show now, or null for the waves (reduce motion turns videos and pages off, not pictures).</summary>
    public static string? Active => Settings.P.Background is { Length: > 0 } f && (IsPicture(f) || ((IsVideo(f) || (IsHtml(f) && HtmlPage.Available)) && !Settings.P.ReduceMotion)) && Checked ? f : null;

    // ---------- the content filter ----------
    /// <summary>Which file it is: when it changes on disk, it's checked again.</summary>
    public static string Stamp(string path) { try { var i = new FileInfo(path); return i.Exists ? $"{i.FullName}|{i.Length}|{i.LastWriteTimeUtc.Ticks}" : ""; } catch { return ""; } }
    public static bool Checked => Stamp(Settings.P.Background) is { Length: > 0 } s && s == Settings.P.BackgroundChecked;
    /// <summary>Why this file can't be a background, or "". Its sound is never played, so music isn't looked for.</summary>
    public static async Task<string> Refuse(CordClient c, string path)
    {
        var rules = c.MediaRulesOf(0) is { } r ? r with { Music = false } : null;
        Toasts.Show("Checking the file on this device…");
        return IsHtml(path) ? await HtmlPage.Refuse(c, path, rules) : rules is { Any: true } ? await MediaGate.Refuse(c, path, rules) : "";
    }
    private static bool _checking;
    /// <summary>After signing in: a background that was chosen before 0.0.23, or changed on disk, is checked before it shows.</summary>
    public static async Task CheckOld(CordClient c)
    {
        var f = Settings.P.Background; if (_checking || f.Length == 0 || Checked || !File.Exists(f)) return;
        _checking = true;
        try
        {
            var stamp = Stamp(f); var why = await Refuse(c, f);
            if (Settings.P.Background != f) return;
            if (why.Length > 0) { Toasts.Show("Your background was taken off. " + why, true); Settings.Update(p => p.Background = ""); }
            else Settings.Update(p => p.BackgroundChecked = stamp);
        }
        finally { _checking = false; }
    }

    public BackgroundVideo()
    {
        IsHitTestVisible = false; ClipToBounds = true;
        Children.Add(_img);
        AttachedToVisualTree += (_, _) =>
        {
            Settings.Changed += Sync; Sync();
            // pause while minimized or hidden in the tray
            if (TopLevel.GetTopLevel(this) is Window w) w.PropertyChanged += (_, e) => { if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty) Sync(); };
        };
        DetachedFromVisualTree += (_, _) => { Settings.Changed -= Sync; Stop(); };
    }

    public void Sync()
    {
        var want = Active;
        Opacity = Math.Clamp(Settings.P.BackgroundOpacity, 10, 100) / 100.0;
        IsVisible = want != null;
        var hidden = TopLevel.GetTopLevel(this) is Window w && (!w.IsVisible || w.WindowState == WindowState.Minimized);
        if (want == null || hidden) { Stop(); return; }
        if (want == _playing && (_mp != null || IsPicture(want) || IsHtml(want))) return;
        Stop();
        if (IsPicture(want))
        {
            _playing = want;
            try
            {
                var pic = new Bitmap(want);
                if (pic.PixelSize.Width > 2560) { var small = pic.CreateScaledBitmap(new PixelSize(2560, Math.Max(1, (int)(pic.PixelSize.Height * 2560.0 / pic.PixelSize.Width)))); pic.Dispose(); pic = small; }
                _img.Source = pic;
            }
            catch { Toasts.Show("The background picture couldn't be opened.", true); }
            return;
        }
        if (IsHtml(want)) { _playing = want; _ = ShowPage(want); return; }
        if (VideoPlayer.Vlc is not { } vlc) return;
        _playing = want;
        var mp = new VlcPlayer(vlc) { Mute = true, Volume = 0 };
        _fmt = Format; _cleanup = (ref IntPtr _) => { }; _lock = Lock; _unlock = (_, _, _) => { }; _display = Display;
        mp.SetVideoFormatCallbacks(_fmt, _cleanup);
        mp.SetVideoCallbacks(_lock, _unlock, _display);
        mp.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() => Toasts.Show("The background video couldn't be played. Showing the waves instead.", true));
        _mp = mp;
        // options of one file start with ":" (with "--" VLC ignores them, and the video played only once)
        var media = _media = new LibVLCSharp.Shared.Media(vlc, new Uri(want), ":input-repeat=65535", ":no-audio");
        // a file VLC doesn't repeat by itself starts again here; VLC can't be told so from inside its own event
        mp.EndReached += (_, _) => Task.Run(() => { lock (mp) { if (_mp != mp) return; try { mp.Stop(); mp.Play(media); } catch { } } });
        mp.Play(media);
    }

    private async Task ShowPage(string path)
    {
        try
        {
            var size = TopLevel.GetTopLevel(this)?.ClientSize ?? new Size(1280, 720);
            var page = await HtmlPage.Open(path, (int)size.Width, (int)size.Height);
            if (_playing != path || _page != null) { page.Dispose(); return; }
            _page = page; await page.Play(b => { if (_page != page) { b.Dispose(); return; } var old = _img.Source as Bitmap; _img.Source = b; old?.Dispose(); });
        }
        catch (Exception e) { Log.Voice("html background: " + e.Message); if (_playing == path) Toasts.Show("The background page couldn't be opened.", true); }
    }
    protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); _page?.Resize((int)e.NewSize.Width, (int)e.NewSize.Height); }

    private void Stop()
    {
        var page = _page; _page = null; page?.Dispose();
        var mp = _mp; var media = _media; _mp = null; _media = null; _playing = "";
        _img.Source = null;
        if (mp == null) return;
        Task.Run(() => { lock (mp) { try { mp.Stop(); mp.Dispose(); media?.Dispose(); } catch { } } FreeBuffer(); }); // stopping can wait on the decoder
    }

    // ---------- pictures from LibVLC into the bitmap (same approach as VideoPlayer) ----------
    private VlcPlayer.LibVLCVideoFormatCb? _fmt; private VlcPlayer.LibVLCVideoCleanupCb? _cleanup;
    private VlcPlayer.LibVLCVideoLockCb? _lock; private VlcPlayer.LibVLCVideoUnlockCb? _unlock; private VlcPlayer.LibVLCVideoDisplayCb? _display;
    private IntPtr _buf; private int _w, _h, _pitch, _pending;
    private readonly object _gate = new();
    private WriteableBitmap? _wb;

    private uint Format(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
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
    private IntPtr Lock(IntPtr opaque, IntPtr planes) { Marshal.WriteIntPtr(planes, _buf); return IntPtr.Zero; }
    private void Display(IntPtr opaque, IntPtr picture)
    {
        lock (_gate)
        {
            if (_buf == IntPtr.Zero || _mp == null) return;
            if (_wb == null || _wb.PixelSize.Width != _w || _wb.PixelSize.Height != _h)
                _wb = new WriteableBitmap(new PixelSize(_w, _h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using var fb = _wb.Lock();
            unsafe
            {
                if (fb.RowBytes == _pitch) Buffer.MemoryCopy((void*)_buf, (void*)fb.Address, (long)fb.RowBytes * _h, (long)_pitch * _h);
                else for (int y = 0; y < _h; y++) Buffer.MemoryCopy((void*)(_buf + y * _pitch), (void*)(fb.Address + y * fb.RowBytes), fb.RowBytes, Math.Min(_pitch, fb.RowBytes));
            }
        }
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            _pending = 0;
            if (_mp == null) return;
            if (_img.Source != _wb) _img.Source = _wb;
            _img.InvalidateVisual();
        }, DispatcherPriority.Render);
    }
    private void FreeBuffer() { lock (_gate) { if (_buf != IntPtr.Zero) { Marshal.FreeHGlobal(_buf); _buf = IntPtr.Zero; } } }
}
