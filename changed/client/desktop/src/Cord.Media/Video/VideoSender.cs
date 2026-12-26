using SkiaSharp;

namespace Cord.Media.Video;

/// <summary>A camera, a screen or a window. The sender asks for the newest picture at its own pace.</summary>
public interface IVideoSource : IDisposable
{
    string Name { get; }
    /// <summary>The newest picture, or null if nothing new. The caller disposes it.</summary>
    SKBitmap? Grab();
    event Action<string>? Failed;
}

/// <summary>
/// Sends a video source, scaled to the chosen height at the chosen frame rate.
/// With OpenH264 loaded (the normal case) it sends H.264 video, kinds 5 (camera) and 6 (screen), in the same packet
/// format as the website: full quality at a steady frame rate within the server's bandwidth limit, with a keyframe
/// every 4 seconds (12 on a slow connection, because they are big) and whenever the server asks for one (someone started watching or missed a packet).
/// Without OpenH264 it falls back to JPEG pictures (kinds 2 and 3), adjusting quality, then frame rate, to fit the
/// limit, and skipping unchanged pictures so a still screen costs almost nothing.
/// </summary>
public sealed class VideoSender : IDisposable
{
    public const byte KindCamera = 2, KindScreen = 3;
    private readonly IVideoSource _src;
    private readonly byte _kind;
    private readonly Action<byte, byte[]> _send;
    private readonly Func<int> _backlog;
    private readonly CancellationTokenSource _stop = new();
    private int _quality = 70;
    private ulong _lastHash;
    private long _lastSent;

    public int MaxHeight { get; set; }
    public int Fps { get; set; }
    /// <summary>The most this may use. Less when the connection can't carry it.</summary>
    public int Kbps { get; set; }
    private readonly Func<int>? _room; private int _coding; // kbps the encoder is set to
    private int Now => Math.Min(Kbps, _room?.Invoke() ?? Kbps);
    /// <summary>The newest picture sent, for your own preview tile (every frame).</summary>
    public event Action<Picture>? Preview;
    /// <summary>true when sending H.264 (kinds 5/6), false for JPEG pictures (kinds 2/3).</summary>
    public bool UsesH264 => _codec;
    public string Codec => _h264?.Codec ?? (_codec ? "" : "jpeg");
    /// <summary>Frames left out because the connection was behind (H.264 only).</summary>
    public int FramesSkipped { get; private set; }
    /// <summary>Send a keyframe next (the server asks when someone starts watching or missed a packet).</summary>
    public void RequestKeyframe() => _keyWanted = true;
    private volatile bool _codec;
    private volatile bool _keyWanted = true;
    private H264Encoder? _h264;
    private long _lastKey;
    private readonly long _t0 = Environment.TickCount64;
    private readonly PixelRing _previewRing = new(3);
    public event Action<string>? Failed;
    public string Name => _src.Name;
    public int FramesSent { get; private set; }

    public VideoSender(IVideoSource src, byte kind, int maxHeight, int fps, int kbps, Action<byte, byte[]> send, Func<int> backlog, bool h264 = true, Func<int>? room = null)
    {
        _src = src; _kind = kind; MaxHeight = maxHeight; Fps = fps; Kbps = kbps; _send = send; _backlog = backlog; _room = room;
        _codec = h264 && OpenH264.Enabled && OpenH264.Available;
        _src.Failed += e => Failed?.Invoke(e);
#if ANDROID
        if (_codec && src is IDirectSource d) { new Thread(() => Direct(d)) { IsBackground = true, Name = "screen video" }.Start(); return; }
#endif
        _ = Task.Run(Loop);
    }

#if ANDROID
    /// <summary>The phone's screen goes straight into the video chip; this only sends what comes out. If the chip refuses, the usual way is used.</summary>
    private void Direct(IDirectSource src)
    {
        H264Stream? e = null; var size = _size; bool full = false, any = false;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                if (src.Turned() || e == null || size != _size)
                {
                    size = _size; var old = e; _coding = Now; e = src.Direct(Math.Max(1, Fps), (int)(_coding * 1000 * 0.95), size); old?.Dispose();
                    _keyWanted = true; full = false;
                }
                if (_backlog() > 2 != full) { full = !full; e.Pause(full); }
                if (Now is var may && Math.Abs(may - _coding) > _coding * 0.08) { _coding = may; e.SetBitrate((int)(may * 1000 * 0.95)); }
                var now = Environment.TickCount64;
                if (!full && (_keyWanted || now - _lastKey > (_coding < 2500 ? 12000 : 4000))) { _keyWanted = false; _lastKey = now; e.ForceKey(); }
                var data = e.Next(1_000_000 / Math.Max(1, Fps), out var key);
                if (full) { FramesSkipped++; Fits(false); }
                if (data == null) continue;
                Fits(true); Packet(data, key, e.Codec, Environment.TickCount64); any = true;
            }
        }
        catch (Exception x) when (!any && !_stop.IsCancellationRequested) { Cord.App.Log.Voice("direct video: " + x.Message); try { src.Plain(); _ = Task.Run(Loop); } catch { } }
        catch (Exception x) { if (!_stop.IsCancellationRequested) Failed?.Invoke("Screen sharing stopped: " + x.Message); }
        finally { e?.Dispose(); }
    }
#endif
    private void Packet(byte[] data, bool key, string kind, long now)
    {
        var codec = key ? System.Text.Encoding.ASCII.GetBytes(kind) : Array.Empty<byte>();
        var packet = new byte[6 + codec.Length + data.Length];
        packet[0] = (byte)(key ? 1 : 0);
        BitConverter.TryWriteBytes(packet.AsSpan(1, 4), (uint)(now - _t0));
        packet[5] = (byte)codec.Length;
        codec.CopyTo(packet, 6); data.CopyTo(packet, 6 + codec.Length);
        _send((byte)(_kind + 3), packet);
        _lastSent = now; FramesSent++;
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    private volatile int _fps;
    private SKBitmap? _pending;            // newest captured picture waiting for the encoder (guarded by _gate)
    private bool _encoding;                // guarded by _gate
    private readonly object _gate = new();
    private double _avgBytes;              // running average JPEG size
    private double _scale = 1;             // extra downscale when even low quality doesn't fit the budget

    /// <summary>
    /// Paces captures on a fixed schedule (deadlines, so slow steps don't add up). Capture and encoding run in
    /// parallel: the loop keeps grabbing on time while another thread scales and encodes; if the encoder is still busy,
    /// only the newest capture waits for it. On Windows the system timer is set to 1 ms while sending, otherwise waits
    /// round up to 15.6 ms and 60 fps can't be reached.
    /// </summary>
    private async Task Loop()
    {
        _fps = Math.Max(1, Fps);
        var fine = OperatingSystem.IsWindows();
        if (fine) try { timeBeginPeriod(1); } catch { fine = false; }
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double next = 0;
            while (!_stop.IsCancellationRequested)
            {
                var period = 1000.0 / Math.Max(1, _fps);
                SKBitmap? frame = null;
                try { frame = _src.Grab(); } catch (Exception e) { Failed?.Invoke(e.Message); }
                if (frame != null)
                {
                    bool start;
                    lock (_gate)
                    {
                        _pending?.Dispose(); _pending = frame;
                        start = !_encoding; if (start) _encoding = true;
                    }
                    if (start) _ = Task.Run(EncodeLoop);
                }
                next += period;
                var now = sw.Elapsed.TotalMilliseconds;
                if (now - next > period) next = now; // fell behind (slow capture): restart the schedule, don't burst
                var wait = (int)(next - now);
                try { if (wait > 0) await Task.Delay(wait, _stop.Token); else await Task.Yield(); } catch { return; }
            }
        }
        finally
        {
            if (fine) try { timeEndPeriod(1); } catch { }
            lock (_gate) { _pending?.Dispose(); _pending = null; }
        }
    }

    private void EncodeLoop()
    {
        while (true)
        {
            SKBitmap? f;
            lock (_gate) { f = _pending; _pending = null; if (f == null || _stop.IsCancellationRequested) { _encoding = false; f?.Dispose(); return; } }
            try { _fps = _codec ? StepH264(f) : Step(f, _fps); }
            catch (Exception e) { Failed?.Invoke(e.Message); }
            finally { f.Dispose(); }
        }
    }

    private int Step(SKBitmap frame, int fps)
    {
        var now = Environment.TickCount64;
        var hash = Fingerprint(frame);
        if (hash == _lastHash && now - _lastSent < 2000) return fps; // nothing changed (still resend every 2 s for people who just joined)
        _lastHash = hash;

        var h = Math.Min(frame.Height, (int)(MaxHeight * _scale)) & ~1;
        var w = (int)Math.Round(frame.Width * (h / (double)frame.Height)) & ~1;
        SKBitmap? scaled = null;
        var pic = frame;
        if (h != frame.Height) { scaled = frame.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None)); pic = scaled ?? frame; }
        byte[] jpeg;
        using (scaled)
        using (var img = SKImage.FromBitmap(pic))
        using (var data = img.Encode(SKEncodedImageFormat.Jpeg, _quality))
            jpeg = data.ToArray();

        // Stay under the server's byte budget smoothly, so it never has to drop pictures (dropped pictures = stutter):
        // 1. quality first, 2. then a little less resolution, 3. the frame rate follows the average size, changing gently.
        _avgBytes = _avgBytes == 0 ? jpeg.Length : _avgBytes * 0.85 + jpeg.Length * 0.15;
        var bytesPerSec = Now * 125.0 * 0.9;
        var target = bytesPerSec / Math.Max(1, Fps);
        if (_avgBytes > target * 1.1 && _quality > 40) _quality = Math.Max(40, _quality - 3);
        else if (_avgBytes < target * 0.7 && _quality < 80) _quality = Math.Min(80, _quality + 1);
        if (_quality <= 40 && _avgBytes > target * 1.3 && _scale > 0.5) _scale = Math.Max(0.5, _scale * 0.92);
        else if (_quality >= 70 && _avgBytes < target * 0.6 && _scale < 1) _scale = Math.Min(1, _scale / 0.92);
        var fit = (int)Math.Clamp(bytesPerSec / Math.Max(1, _avgBytes), 2, Fps);
        if (_backlog() > 1) fps = Math.Max(2, (int)(fps * 0.8)); // the link can't keep up
        else if (fit < fps) fps = Math.Max(fit, fps - 2);
        else if (fps < fit) fps++;
        if (jpeg.Length > 1_900_000) return fps; // too big for the server
        _send(_kind, jpeg);
        _lastSent = now; FramesSent++;
        Preview?.Invoke(Picture.FromJpeg(jpeg));
        return fps;
    }

    private double _size = 1; private int _went, _left, _calm; private long _sizeAt; // a smaller picture while the connection is too slow for this one
    private void Fits(bool sent)
    {
        if (sent) _went++; else _left++;
        var now = Environment.TickCount64; if (_sizeAt == 0) _sizeAt = now; if (now - _sizeAt < 2000) return;
        var part = _left / (double)Math.Max(1, _went + _left); _went = _left = 0; _sizeAt = now; _calm = part < 0.05 ? _calm + 1 : 0;
        if (part > 0.35 && _size > 0.5) { _size = _size > 0.75 ? 0.75 : 0.5; _calm = -4; } // many pictures left out: a smaller one moves better
        else if (_calm >= 5 && _size < 1) { _size = _size < 0.75 ? 0.75 : 1; _calm = 0; }
    }

    private unsafe int StepH264(SKBitmap frame)
    {
        var full = _backlog() > 2; Fits(!full); if (full) { FramesSkipped++; return Fps; } // the link is behind: leave this picture out before encoding, so nothing breaks
        var h = Math.Min(frame.Height, MaxHeight) & ~1;
        var w = h == frame.Height ? frame.Width & ~1 : (int)Math.Round(frame.Width * (h / (double)frame.Height)) & ~1;
        if (_size < 1) { w = (int)(w * _size) & ~15; h = (int)(h * _size) & ~15; } // phones' video chips like steps of 16
        if (w < 16 || h < 16) return Fps;
        SKBitmap? scaled = null;
        var pic = frame;
#if PHONE
        const bool either = true; // the phone's encoder takes both orders of colours, so nothing has to be turned around first
#else
        const bool either = false;
#endif
        if (h != (frame.Height & ~1) || w != (frame.Width & ~1) || !either && frame.ColorType != SKColorType.Bgra8888)
        {
            scaled = frame.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            if (scaled == null) return Fps;
            pic = scaled;
        }
        using (scaled)
        {
            if (_h264 == null || _h264.Width != w || _h264.Height != h)
            {
                _h264?.Dispose(); _h264 = null; _coding = Now;
                try { _h264 = new H264Encoder(w, h, Math.Max(1, Fps), (int)(_coding * 1000 * 0.95), _kind == KindScreen); }
                catch (Exception e) { _codec = false; Failed?.Invoke("H.264 isn't working, sending pictures instead (" + e.Message + ")"); return _fps; }
                _keyWanted = true;
            }
            if (Now is var may && Math.Abs(may - _coding) > _coding * 0.08) { _coding = may; _h264.SetBitrate((int)(may * 1000 * 0.95)); }
            var now = Environment.TickCount64;
            if (_keyWanted || now - _lastKey > (_coding < 2500 ? 12000 : 4000)) { _keyWanted = false; _lastKey = now; _h264.ForceKey(); }
            var data = _h264.Encode(pic.GetPixels(), pic.RowBytes, (uint)(now - _t0), out var key
#if PHONE
                , pic.ColorType == SKColorType.Rgba8888
#endif
                );
            if (data == null) return Fps;
            Packet(data, key, _h264.Codec, now);
            if (Preview != null)
            { // your own tile: a copy of every frame sent, so your preview moves as smoothly as what others see
                var buf = _previewRing.Next(w * h * 4);
                var src = (byte*)pic.GetPixels();
                fixed (byte* dst = buf) for (int y = 0; y < h; y++) Buffer.MemoryCopy(src + (long)y * pic.RowBytes, dst + y * w * 4, w * 4, w * 4);
                Preview(Picture.FromPixels(buf, w, h));
            }
        }
        return Fps;
    }

    /// <summary>A fingerprint of every other pixel on every other row, to skip pictures that didn't change.</summary>
    private static unsafe ulong Fingerprint(SKBitmap b)
    {
        var p = (byte*)b.GetPixels();
        if (p == null) return 0;
        ulong h = 1469598103934665603;
        int row = b.RowBytes, w = b.Width;
        for (int y = 0; y < b.Height; y += 2)
        {
            var r = (uint*)(p + y * row);
            for (int x = 0; x < w; x += 2) { h ^= r[x]; h *= 1099511628211; }
        }
        return h;
    }

    public void Dispose()
    {
        _stop.Cancel(); try { _src.Dispose(); } catch { }
        // the encoder is freed by the encode thread's last use; wait briefly for it to finish
        _ = Task.Run(async () => { for (int i = 0; i < 50; i++) { lock (_gate) if (!_encoding) break; await Task.Delay(20); } lock (_gate) { if (!_encoding) { _h264?.Dispose(); _h264 = null; } } });
    }
}
