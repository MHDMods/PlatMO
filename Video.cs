using System.Runtime.InteropServices;
using CoreFoundation;
using CoreMedia;
using CoreVideo;
using Foundation;
using VideoToolbox;

namespace Cord.Media.Video;

/// <summary>H.264 on an iPhone: its own video chip (VideoToolbox) instead of the OpenH264 library. Same class names as on the desktop.</summary>
public static class OpenH264
{
    public static bool Available => true;
    public static string? Problem => null;
    public static bool Enabled { get; set; } = true;
    public static Task<bool> EnsureAsync(Action<string>? status = null) => Task.FromResult(true);
    public static bool TryLoad() => true;
    /// <summary>"avc1.42e02a": the kind of H.264, from the first bytes of the stream.</summary>
    public static string CodecString(ReadOnlySpan<byte> d) { var i = Sps(d); return i >= 0 && i + 4 < d.Length ? $"avc1.{d[i + 1]:x2}{d[i + 2]:x2}{d[i + 3]:x2}" : "avc1.42e02a"; }
    /// <summary>Where the start data (SPS) begins in a packet, -1 when it has none.</summary>
    internal static int Sps(ReadOnlySpan<byte> d) { for (var i = 0; i + 6 < d.Length && i < 400; i++) if (d[i] == 0 && d[i + 1] == 0 && d[i + 2] == 1 && (d[i + 3] & 31) == 7) return i + 3; return -1; }
}

/// <summary>One H.264 encoder. Not thread safe. The network format has start codes between the parts, Apple's has their length in front: both ways are turned here.</summary>
public sealed unsafe class H264Encoder : IDisposable
{
    private VTCompressionSession? _s; private readonly int _fps; private int _bps; private bool _force = true; private byte[]? _out; private bool _key; private VTStatus _bad; private readonly object _gate = new();
    public int Width { get; } public int Height { get; } public string Codec { get; private set; } = "";
    public H264Encoder(int width, int height, int fps, int bps, bool screen) { Width = width & ~1; Height = height & ~1; _fps = fps; _bps = bps; Open(); }
    private void Open()
    {
        _s = VTCompressionSession.Create(Width, Height, CMVideoCodecType.H264, Done, null, new CVPixelBufferAttributes(CVPixelFormatType.CV32BGRA, Width, Height)) ?? throw new InvalidOperationException("this iPhone didn't open its H.264 encoder for " + Width + "x" + Height);
        // the kind every browser plays, one picture in and one out
        var r = _s.SetCompressionProperties(new VTCompressionProperties { RealTime = true, AllowFrameReordering = false, ProfileLevel = VTProfileLevel.H264BaselineAutoLevel, ExpectedFrameRate = _fps, MaxKeyFrameIntervalDuration = 10, MaxKeyFrameInterval = _fps * 10 });
        if (r != VTStatus.Ok) Cord.App.Log.Voice("encoder settings: " + r);
        SetBitrate(_bps); _s.PrepareToEncodeFrames(); _force = true;
    }
    public void ForceKey() => _force = true;
    public void SetBitrate(int bps) { _bps = bps; _s?.SetCompressionProperties(new VTCompressionProperties { AverageBitRate = bps, DataRateLimits = new List<VTDataRateLimit> { new((uint)(bps / 8 * 1.5), 1) } }); }

    public byte[]? Encode(IntPtr bgra, int stride, uint ms, out bool key, bool rgba = false)
    {
        key = false; if (_s == null) try { Open(); } catch { return null; }
        using var p = _s!.GetPixelBufferPool()?.CreatePixelBuffer() ?? new CVPixelBuffer(Width, Height, CVPixelFormatType.CV32BGRA); if (p.Lock(CVPixelBufferLock.None) != CVReturn.Success) return null;
        try { var to = (byte*)p.BaseAddress; var row = (int)p.BytesPerRow; for (var y = 0; y < Height; y++) Buffer.MemoryCopy((byte*)bgra + (long)y * stride, to + (long)y * row, row, Width * 4); } finally { p.Unlock(CVPixelBufferLock.None); }
        lock (_gate) { _out = null; _bad = VTStatus.Ok; }
        var how = _force ? new VTEncodeFrameOptions { ForceKeyFrame = true }.Dictionary : null; var at = new CMTime(ms, 1000);
        var r = _s.EncodeFrame(p, at, CMTime.Invalid, how, IntPtr.Zero, out _); if (r == VTStatus.Ok) r = _s.CompleteFrames(at); // wait for this one picture
        lock (_gate)
        {
            if (r != VTStatus.Ok || _bad != VTStatus.Ok) { Close(); return null; } // iOS takes the chip away while the app isn't on the screen: a new one next time
            if (_out == null) return null; key = _key; if (key) _force = false; return _out;
        }
    }
    private void Done(IntPtr source, VTStatus status, VTEncodeInfoFlags flags, CMSampleBuffer? b)
    {
        lock (_gate)
        {
            if (status != VTStatus.Ok) { _bad = status; return; } if (b?.GetDataBuffer() is not { } data) return;
            using (data)
            {
                if (data.CopyDataBytes(0, data.DataLength, out var d) != CMBlockBufferError.None || d == null) return;
                for (var i = 0; i + 4 <= d.Length;) { var n = d[i] << 24 | d[i + 1] << 16 | d[i + 2] << 8 | d[i + 3]; if (n <= 0 || n > d.Length - i - 4) break; d[i] = d[i + 1] = d[i + 2] = 0; d[i + 3] = 1; i += 4 + n; }
                _key = b.GetSampleAttachments(false) is not { Length: > 0 } a || a[0].NotSync != true;
                if (_key && b.GetVideoFormatDescription() is { } f)
                    using (f)
                    { // the start data travels beside the picture in Apple's format
                        var head = new List<byte>(); nuint count = 1; for (nuint i = 0; i < count; i++) { if (f.GetH264ParameterSet(i, out count, out _, out _) is not { } set) break; head.AddRange(new byte[] { 0, 0, 0, 1 }); head.AddRange(set); }
                        d = head.Concat(d).ToArray(); Codec = OpenH264.CodecString(d);
                    }
                _out = d;
            }
        }
    }
    private void Close() { var s = _s; _s = null; s?.Dispose(); _force = true; }
    public void Dispose() => Close();
}

/// <summary>One H.264 decoder. Not thread safe.</summary>
public sealed unsafe class H264Decoder : IDisposable
{
    private VTDecompressionSession? _s; private CMVideoFormatDescription? _f; private byte[] _sps = Array.Empty<byte>(), _pps = Array.Empty<byte>(); private long _n;
    private Func<int, int, (IntPtr ptr, int stride)>? _target; private int _w, _h; private bool _got; private VTStatus _bad;

    public bool Decode(ReadOnlySpan<byte> d, Func<int, int, (IntPtr ptr, int stride)> target, out int width, out int height, out bool broken)
    {
        width = height = 0; broken = false; if (d.IsEmpty) return false; byte[]? sps = null, pps = null; using var body = new MemoryStream(d.Length + 16);
        foreach (var (from, to) in Parts(d))
        {
            var part = d[from..to]; var kind = part[0] & 31;
            if (kind == 7) sps = part.ToArray(); else if (kind == 8) pps = part.ToArray(); else if (kind is 1 or 5) { var n = part.Length; body.Write(stackalloc byte[] { (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n }); body.Write(part); }
        }
        if (sps != null && pps != null && (_s == null || !sps.AsSpan().SequenceEqual(_sps) || !pps.AsSpan().SequenceEqual(_pps))) { _sps = sps; _pps = pps; Open(); }
        if (_s == null || _f == null) { broken = true; return false; } if (body.Length == 0) return false;
        using var data = CMBlockBuffer.FromMemoryBlock(body.ToArray(), 0, 0, out var e1); if (data == null || e1 != CMBlockBufferError.None) { broken = true; return false; }
        var time = new[] { new CMSampleTimingInfo { PresentationTimeStamp = new CMTime(++_n, 1000), Duration = CMTime.Invalid, DecodeTimeStamp = CMTime.Invalid } };
        using var sample = CMSampleBuffer.CreateReady(data, _f, 1, time, new[] { (nuint)body.Length }, out var e2); if (sample == null || e2 != CMSampleBufferError.None) { broken = true; return false; }
        _target = target; _got = false; _bad = VTStatus.Ok;
        var r = _s.DecodeFrame(sample, 0, IntPtr.Zero, out _); _s.WaitForAsynchronousFrames(); _target = null; // the picture is copied out in Done
        if (r != VTStatus.Ok || _bad != VTStatus.Ok) { Close(); broken = true; return false; }
        width = _w; height = _h; return _got;
    }
    /// <summary>The parts between the start codes (00 00 01).</summary>
    private static List<(int, int)> Parts(ReadOnlySpan<byte> d)
    {
        var l = new List<(int, int)>(); var from = -1; var i = 0;
        while (true)
        {
            var k = d[i..].IndexOf(new byte[] { 0, 0, 1 }); var end = k < 0 ? d.Length : i + k;
            if (from >= 0) { var to = end; while (to > from && d[to - 1] == 0) to--; if (to > from) l.Add((from, to)); }
            if (k < 0) return l; from = i = end + 3;
        }
    }
    private void Open()
    {
        Close(); _f = CMVideoFormatDescription.FromH264ParameterSets(new List<byte[]> { _sps, _pps }, 4, out var e); if (_f == null || e != CMFormatDescriptionError.None) { _f = null; return; }
        _s = VTDecompressionSession.Create(Done, _f, null, new CVPixelBufferAttributes { PixelFormatType = CVPixelFormatType.CV32BGRA });
    }
    private void Done(IntPtr source, VTStatus status, VTDecodeInfoFlags flags, CVImageBuffer? b, CMTime at, CMTime length)
    {
        if (status != VTStatus.Ok) { _bad = status; return; } if (b is not CVPixelBuffer p || _target is not { } target) return;
        if (p.Lock(CVPixelBufferLock.ReadOnly) != CVReturn.Success) return;
        try
        {
            _w = (int)p.Width & ~1; _h = (int)p.Height & ~1; var (to, stride) = target(_w, _h); if (to == IntPtr.Zero) return;
            var from = (byte*)p.BaseAddress; var row = (int)p.BytesPerRow; for (var y = 0; y < _h; y++) Buffer.MemoryCopy(from + (long)y * row, (byte*)to + (long)y * stride, stride, Math.Min(stride, _w * 4)); _got = true;
        }
        finally { p.Unlock(CVPixelBufferLock.ReadOnly); }
    }
    private void Close() { var s = _s; _s = null; s?.Dispose(); _f?.Dispose(); _f = null; }
    public void Dispose() => Close();
}
