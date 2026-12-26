using System.Globalization;
using AVFoundation;
using CoreGraphics;
using Foundation;
using PhotosUI;
using UIKit;
using UniformTypeIdentifiers;

namespace Cord.App;

/// <summary>Runs something of iOS's own screens on its main thread and waits for the answer.</summary>
internal static class Screens
{
    public static Task<T> Ask<T>(Action<UIViewController, TaskCompletionSource<T>> f)
    {
        var t = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        NSRunLoop.Main.BeginInvokeOnMainThread(() => { try { if (MainActivity.Top() is { } top) f(top, t); else throw new InvalidOperationException("the app isn't on the screen."); } catch (Exception e) { t.TrySetException(e); } });
        return t.Task;
    }
    /// <summary>On an iPad a menu hangs on something: the middle of the bottom.</summary>
    public static void Hang(UIViewController c, UIViewController top) { if (c.PopoverPresentationController is { } p) { p.SourceView = top.View!; p.SourceRect = new CGRect(top.View!.Bounds.GetMidX(), top.View.Bounds.GetMaxY() - 60, 1, 1); } }
    public static string NewFile(string name) { var dir = Path.Combine(Path.GetTempPath(), "picked", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); return Path.Combine(dir, name); }
    public static string Now => DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
}

/// <summary>Photos and videos from the iPhone's own library. The app only sees the ones that are picked, so iOS doesn't have to ask.</summary>
public static class PhonePhotos
{
    /// <summary>1: from the photos, 2: from the files, 0: nothing.</summary>
    public static Task<int> Ask() => Screens.Ask<int>((top, t) =>
    {
        var a = UIAlertController.Create(null, null, UIAlertControllerStyle.ActionSheet);
        a.AddAction(UIAlertAction.Create("Photos", UIAlertActionStyle.Default, _ => t.TrySetResult(1))); a.AddAction(UIAlertAction.Create("Files", UIAlertActionStyle.Default, _ => t.TrySetResult(2)));
        a.AddAction(UIAlertAction.Create("Cancel", UIAlertActionStyle.Cancel, _ => t.TrySetResult(0))); Screens.Hang(a, top); top.PresentViewController(a, true, null);
    });

    public static async Task<List<string>> Pick(bool pictures, bool videos, bool many)
    {
        var got = await Screens.Ask<PHPickerResult[]>((top, t) =>
        {
            var c = new PHPickerConfiguration { SelectionLimit = many ? 10 : 1, PreferredAssetRepresentationMode = PHPickerConfigurationAssetRepresentationMode.Compatible }; // JPEG and H.264, which every browser shows
            var f = new List<PHPickerFilter>(); if (pictures) f.Add(PHPickerFilter.ImagesFilter); if (videos) f.Add(PHPickerFilter.VideosFilter); c.Filter = PHPickerFilter.GetAnyFilterMatchingSubfilters(f.ToArray());
            var p = new PHPickerViewController(c); var d = new Picked(t); p.Delegate = d; if (p.PresentationController is { } pc) pc.Delegate = d; Keep = d; top.PresentViewController(p, true, null);
        });
        var l = new List<string>(); foreach (var r in got) try { if (await Load(r.ItemProvider) is { } path) l.Add(path); } catch (Exception e) { Ui.Toasts.Show("Couldn't read that file: " + e.Message, true); }
        return l;
    }
    private static object? Keep; // iOS only holds its answer-taker loosely
    private sealed class Picked(TaskCompletionSource<PHPickerResult[]> t) : NSObject, IPHPickerViewControllerDelegate, IUIAdaptivePresentationControllerDelegate
    {
        public void DidFinishPicking(PHPickerViewController p, PHPickerResult[] r) => p.DismissViewController(true, () => t.TrySetResult(r));
        [Export("presentationControllerDidDismiss:")] public void Gone(UIPresentationController c) => t.TrySetResult(Array.Empty<PHPickerResult>());
    }
    private static async Task<string?> Load(NSItemProvider i)
    {
        var kinds = i.RegisteredContentTypes; var kind = kinds.FirstOrDefault(k => k.ConformsTo(UTTypes.Gif)) ?? kinds.FirstOrDefault(k => k.ConformsTo(UTTypes.Movie)) ?? kinds.FirstOrDefault(k => k.ConformsTo(UTTypes.Image)); if (kind == null) throw new InvalidOperationException("this kind isn't known.");
        var film = kind.ConformsTo(UTTypes.Movie); var name = string.Concat((i.SuggestedName ?? (film ? "video-" : "photo-") + Screens.Now).Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' ? c : '_'));
        var t = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        i.LoadFileRepresentation(kind.Identifier, (url, e) =>
        { // the file is only there until this returns
            try { if (url?.Path is not { } from) throw new InvalidOperationException(e?.LocalizedDescription ?? "iOS gave no file."); var end = Path.GetExtension(from); var to = Screens.NewFile(Path.GetFileNameWithoutExtension(name) + end); File.Copy(from, to, true); t.TrySetResult(to); } catch (Exception x) { t.TrySetException(x); }
        });
        var path = await t.Task; var ext = Path.GetExtension(path).ToLowerInvariant();
        if (film && ext is ".mov" or ".qt") return await Films.Mp4(path, AVAssetExportSession.PresetPassthrough) ?? path;
        if (ext is ".heic" or ".heif") { var to = Path.ChangeExtension(path, ".jpg"); await Task.Run(() => PhoneCamera.Upright(UIImage.FromFile(path) ?? throw new InvalidOperationException("the photo can't be read."), to)); File.Delete(path); return to; }
        return path;
    }

    /// <summary>iOS's own sheet with Save Image, Save to Files and the other apps. false: closed without choosing.</summary>
    public static Task<bool> Share(string path) => Screens.Ask<bool>((top, t) =>
    {
        var a = new UIActivityViewController(new NSObject[] { NSUrl.FromFilename(path) }, null) { CompletionWithItemsHandler = (_, ok, _, e) => { if (e != null) t.TrySetException(new IOException(e.LocalizedDescription)); else t.TrySetResult(ok); } };
        Screens.Hang(a, top); top.PresentViewController(a, true, null);
    });
}

internal static class Films
{
    /// <summary>The same video as an .mp4 file, which every browser and computer plays. null: iOS couldn't.</summary>
    public static async Task<string?> Mp4(string from, NSString how)
    {
        var to = Path.ChangeExtension(from, ".mp4"); using var url = NSUrl.FromFilename(from); using var asset = AVAsset.FromUrl(url); using var s = AVAssetExportSession.FromAsset(asset, how.ToString()); if (s == null) return null;
        s.OutputUrl = NSUrl.FromFilename(to); s.OutputFileType = AVFileTypes.Mpeg4.GetConstant()!; s.ShouldOptimizeForNetworkUse = true; // it can start playing before all of it has arrived
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); s.ExportAsynchronously(() => t.TrySetResult()); await t.Task;
        if (s.Status != AVAssetExportSessionStatus.Completed) { Log.Voice("video: " + s.Error?.LocalizedDescription); try { File.Delete(to); } catch { } return null; }
        try { File.Delete(from); } catch { } return to;
    }
}

public static class PhoneCamera
{
    private const int Most = 4096; // the longest side of a photo that is sent
    private static object? _keep;
    /// <summary>A path to what was taken, or null when the person went back.</summary>
    public static async Task<string?> Take(bool video, int maxMB)
    {
        if (!UIImagePickerController.IsSourceTypeAvailable(UIImagePickerControllerSourceType.Camera)) throw new InvalidOperationException("no camera was found.");
        if (!await MainActivity.Ask(Permit.Camera)) throw new InvalidOperationException("allow the camera for this app in the iPhone's settings.");
        if (video) await MainActivity.Ask(Permit.Mic); // without it the video has no sound
        var name = (video ? "video-" : "photo-") + Screens.Now; var raw = Screens.NewFile(name + ".mov");
        var (image, film) = await Screens.Ask<(UIImage?, bool)>((top, t) =>
        {
            var p = new UIImagePickerController { SourceType = UIImagePickerControllerSourceType.Camera, MediaTypes = new[] { (video ? UTTypes.Movie : UTTypes.Image).Identifier } };
            if (video) { p.VideoQuality = UIImagePickerControllerQualityType.At1280x720; p.VideoMaximumDuration = 600; }
            var d = new Taken(raw, t); p.Delegate = d; _keep = d; top.PresentViewController(p, true, null);
        });
        _keep = null; if (film) return await Films.Mp4(raw, AVAssetExportSession.Preset1280x720) ?? raw;
        if (image == null) { try { Directory.Delete(Path.GetDirectoryName(raw)!, true); } catch { } return null; }
        var done = Path.Combine(Path.GetDirectoryName(raw)!, name + ".jpg"); await Task.Run(() => { using (image) Upright(image, done); }); return done;
    }
    private sealed class Taken(string raw, TaskCompletionSource<(UIImage?, bool)> t) : UIImagePickerControllerDelegate
    {
        public override void Canceled(UIImagePickerController p) => p.DismissViewController(true, () => t.TrySetResult((null, false)));
        public override void FinishedPickingMedia(UIImagePickerController p, NSDictionary info)
        {
            try
            {
                if (info[UIImagePickerController.MediaURL] is NSUrl { Path: { } from }) { File.Copy(from, raw, true); p.DismissViewController(true, () => t.TrySetResult((null, true))); return; }
                var i = info[UIImagePickerController.OriginalImage] as UIImage; p.DismissViewController(true, () => t.TrySetResult((i, false)));
            }
            catch (Exception e) { p.DismissViewController(true, () => t.TrySetException(e)); }
        }
    }
    /// <summary>A phone saves a photo lying on its side with a note on how to turn it, and often the place it was taken. This turns it for real and leaves every note out.</summary>
    internal static void Upright(UIImage i, string to)
    {
        double w = i.Size.Width * i.CurrentScale, h = i.Size.Height * i.CurrentScale; if (w <= 0 || h <= 0) throw new InvalidOperationException("the photo can't be read."); var k = Math.Min(1, Most / Math.Max(w, h)); var size = new CGSize(Math.Round(w * k), Math.Round(h * k));
        using var f = new UIGraphicsImageRendererFormat { Scale = 1, Opaque = true, PreferredRange = UIGraphicsImageRendererFormatRange.Standard }; using var r = new UIGraphicsImageRenderer(size, f);
        using var d = r.CreateJpeg((nfloat)0.9, _ => i.Draw(new CGRect(CGPoint.Empty, size))); File.WriteAllBytes(to, d.ToArray());
    }
}
