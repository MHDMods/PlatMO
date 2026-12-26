using AVFoundation;
using CoreFoundation;
using CoreMedia;
using CoreVideo;
using Cord.App;
using Cord.Media.Audio;
using Foundation;
using SkiaSharp;
using UIKit;

namespace Cord.Media.Video;

/// <summary>The iPhone's cameras. Pictures come upright, however the phone is held.</summary>
public sealed class Camera : IVideoSource
{
    private static bool Front(AVCaptureDevice d) => d.Position == AVCaptureDevicePosition.Front;
    private static List<AVCaptureDevice> All() => AVCaptureDeviceDiscoverySession.Create(new[] { AVCaptureDeviceType.BuiltInWideAngleCamera }, AVMediaTypes.Video, AVCaptureDevicePosition.Unspecified).Devices.OrderBy(d => Front(d) ? 0 : 1).ToList();
    /// <summary>The front camera first: that's the one people expect in a call.</summary>
    public static List<DeviceInfo> List()
    {
        try { int f = 0, b = 0; return All().Select((d, n) => new DeviceInfo(d.UniqueID, Front(d) ? "Front camera" + (++f > 1 ? " " + f : "") : "Back camera" + (++b > 1 ? " " + b : ""), n == 0)).ToList(); } catch { return new(); }
    }
    /// <summary>The camera on the other side of the phone.</summary>
    public static string Other(string? id) { var l = List(); var now = l.FirstOrDefault(c => c.Id == id) ?? l.FirstOrDefault(); return l.FirstOrDefault(c => c.Name.StartsWith("Front") != now?.Name.StartsWith("Front"))?.Id ?? ""; }

    public string Name { get; private init; } = ""; public string Id { get; private init; } = ""; public event Action<string>? Failed;
    private readonly AVCaptureSession _s = new(); private Got? _got; private AVCaptureVideoDataOutput? _o; private readonly DispatchQueue _q = new("camera"); private readonly List<NSObject> _watch = new(); private SKBitmap? _latest; private readonly object _lock = new(); private volatile bool _gone;

    public static async Task<Camera> Open(string? id, int height)
    {
        var all = All(); if (all.Count == 0) throw new InvalidOperationException("No camera found.");
        if (!await MainActivity.Ask(Permit.Camera)) throw new InvalidOperationException("allow the camera for this app in the iPhone's settings.");
        var d = all.FirstOrDefault(x => x.UniqueID == id) ?? all[0]; var cam = new Camera { Name = Front(d) ? "Front camera" : "Back camera", Id = d.UniqueID };
        try { await Task.Run(() => cam.Begin(d, height)); } catch { cam.Dispose(); throw; }
        cam.Upright(0); return cam;
    }
    private void Begin(AVCaptureDevice d, int height)
    {
        var i = AVCaptureDeviceInput.FromDevice(d, out var e); if (i == null || e != null) throw new InvalidOperationException("the camera didn't start (" + e?.LocalizedDescription + ").");
        _s.BeginConfiguration(); _s.AutomaticallyConfiguresApplicationAudioSession = false; // the call's sound stays as it is
        var size = height > 720 ? AVCaptureSession.Preset1920x1080 : height > 480 ? AVCaptureSession.Preset1280x720 : AVCaptureSession.Preset640x480; if (_s.CanSetSessionPreset(size)) _s.SessionPreset = size;
        if (!_s.CanAddInput(i)) throw new InvalidOperationException("the camera can't be used now."); _s.AddInput(i);
        _o = new AVCaptureVideoDataOutput { AlwaysDiscardsLateVideoFrames = true, WeakVideoSettings = new CVPixelBufferAttributes { PixelFormatType = CVPixelFormatType.CV32BGRA }.Dictionary };
        _o.SetSampleBufferDelegate(_got = new Got(this), _q); if (!_s.CanAddOutput(_o)) throw new InvalidOperationException("the camera can't be used now."); _s.AddOutput(_o); _s.CommitConfiguration();
        _watch.Add(NSNotificationCenter.DefaultCenter.AddObserver(AVCaptureSession.RuntimeErrorNotification, _ => { if (!_gone) Failed?.Invoke("the camera stopped."); }, _s));
        _s.StartRunning();
    }
    /// <summary>Turns the picture the way the app stands on the screen now.</summary>
    private void Upright(int ms) => Task.Delay(ms).ContinueWith(_ => NSRunLoop.Main.BeginInvokeOnMainThread(() =>
    {
        if (_gone) return;
        if (_watch.Count < 2) { UIDevice.CurrentDevice.BeginGeneratingDeviceOrientationNotifications(); _watch.Add(NSNotificationCenter.DefaultCenter.AddObserver(UIDevice.OrientationDidChangeNotification, _ => Upright(400))); }
        var now = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>().FirstOrDefault()?.InterfaceOrientation ?? UIInterfaceOrientation.Portrait;
        var to = now switch { UIInterfaceOrientation.LandscapeLeft => AVCaptureVideoOrientation.LandscapeLeft, UIInterfaceOrientation.LandscapeRight => AVCaptureVideoOrientation.LandscapeRight, UIInterfaceOrientation.PortraitUpsideDown => AVCaptureVideoOrientation.PortraitUpsideDown, _ => AVCaptureVideoOrientation.Portrait };
        if (_o?.ConnectionFromMediaType(AVMediaTypes.Video.GetConstant()!) is { SupportsVideoOrientation: true } c && c.VideoOrientation != to) c.VideoOrientation = to;
    }));
    private sealed class Got(Camera c) : AVCaptureVideoDataOutputSampleBufferDelegate
    {
        public override unsafe void DidOutputSampleBuffer(AVCaptureOutput o, CMSampleBuffer s, AVCaptureConnection _)
        {
            using (s) // iOS only has a few of these: each one has to go back at once
                try
                {
                    if (c._gone) return; using var p = s.GetImageBuffer() as CVPixelBuffer; if (p == null || p.Lock(CVPixelBufferLock.ReadOnly) != CVReturn.Success) return;
                    try
                    {
                        int w = (int)p.Width & ~1, h = (int)p.Height & ~1; var b = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque)); var from = (byte*)p.BaseAddress; var to = (byte*)b.GetPixels(); var row = (long)p.BytesPerRow;
                        for (var y = 0; y < h; y++) Buffer.MemoryCopy(from + y * row, to + (long)y * b.RowBytes, b.RowBytes, w * 4);
                        lock (c._lock) { c._latest?.Dispose(); c._latest = b; if (c._gone) { b.Dispose(); c._latest = null; } }
                    }
                    finally { p.Unlock(CVPixelBufferLock.ReadOnly); }
                }
                catch (Exception e) { if (!c._gone) Log.Voice("camera: " + e.Message); }
        }
    }
    public SKBitmap? Grab() { lock (_lock) { var b = _latest; _latest = null; return b; } }
    public void Dispose()
    {
        if (_gone) return; _gone = true; NSNotificationCenter.DefaultCenter.RemoveObservers(_watch);
        Task.Run(() => { try { _s.StopRunning(); } catch { } }); lock (_lock) { _latest?.Dispose(); _latest = null; }
    }
}
