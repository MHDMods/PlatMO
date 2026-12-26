using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.iOS;
using Avalonia.Threading;
using AVFoundation;
using BackgroundTasks;
using Cord.App.Ui;
using Cord.App.Views;
using Foundation;
using UIKit;

namespace Cord.App;

/// <summary>The app as iOS starts it. The window and everything in it are the same classes the Windows app uses.</summary>
public static class Start
{
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Crash(e.ExceptionObject as Exception, "fatal");
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Crash(e.Exception, "task"); e.SetObserved(); };
        UIApplication.Main(args, null, typeof(AppDelegate));
    }
}

[Register("AppDelegate")]
public class AppDelegate : AvaloniaAppDelegate<CordApp>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder b)
    {
        Settings.AppName = PhoneConfig.Name; // the log goes into the right folder from the first line
        MainActivity.Begin(); PhoneNotes.Begin(); PrayerAlarm.Begin();
        Engines.Find(); Fit.Start(); Hold.Start(); Files.Tidy(); PhonePush.Start();
        return base.CustomizeAppBuilder(b).AfterSetup(_ =>
        {
            Emojis.Use();
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Log.Crash(e.Exception, "ui"); e.Handled = true;
                Toasts.Show("Something went wrong (saved to crash.log): " + e.Exception.Message, true);
            };
            // before the first screen: the link may be what started the app
            if (Application.Current?.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime l) l.Activated += (_, e) => { if (e is ProtocolActivatedEventArgs p) MainActivity.Link(p.Uri.OriginalString); };
            Dispatcher.UIThread.Post(SelfTest.Run);
        });
    }
}

/// <summary>What the app asks the person for.</summary>
public static class Permit { public const string Mic = "mic", Camera = "camera"; }

/// <summary>What the shared phone code wants to know from the phone. Named after the Android class that does the same there.</summary>
public static class MainActivity
{
    /// <summary>The app is on the screen now.</summary>
    public static bool Showing { get; private set; }
    private static readonly List<NSObject> Watch = new(); private static nint _stay = -1;

    internal static void Begin()
    {
        void On(NSString what, Action f) => Watch.Add(NSNotificationCenter.DefaultCenter.AddObserver(what, _ => f()));
        On(UIApplication.WillEnterForegroundNotification, () => Shown(true)); On(UIApplication.DidBecomeActiveNotification, () => Shown(true)); On(UIApplication.DidEnterBackgroundNotification, () => Shown(false));
        On(UIApplication.WillTerminateNotification, () => { try { Settings.Save(); } catch { } });
    }
    private static void Shown(bool on)
    {
        if (Showing == on) return; Showing = on; if (on) { PhoneNotes.Seen(); Rested(); } else StayAwhile();
        // when the app was just started, the window is made in this same moment: after it
        Dispatcher.UIThread.Post(() => { if (Showing == on) CordApp.Window?.Shown(on); }, on ? DispatcherPriority.Normal : DispatcherPriority.Send);
    }
    /// <summary>iOS gives an app that was left about half a minute: enough to finish sending, and to say goodbye to the server.</summary>
    private static void StayAwhile()
    {
        if (_stay >= 0) return;
        _stay = UIApplication.SharedApplication.BeginBackgroundTask("finish", () => { Sleep.Rest(); Rested(); });
    }
    private static void Rested() { if (_stay < 0) return; var s = _stay; _stay = -1; UIApplication.SharedApplication.EndBackgroundTask(s); }

    internal static void Link(string link)
    {
        if (link.Length >= 300 || !link.StartsWith("platmo:", StringComparison.OrdinalIgnoreCase)) return;
        Dispatcher.UIThread.Post(() => { MainView.WaitingQr = link; CordApp.Window?.Main?.OfferQr(); });
    }

    // ---------- asking iOS ----------
    private static AVAuthorizationMediaType Kind(string p) => p == Permit.Mic ? AVAuthorizationMediaType.Audio : AVAuthorizationMediaType.Video;
    public static bool Has(string p) => AVCaptureDevice.GetAuthorizationStatus(Kind(p)) == AVAuthorizationStatus.Authorized;
    /// <summary>Asks the person for a permission. iOS asks only once; after a no it can only be changed in its settings.</summary>
    public static Task<bool> Ask(string p)
    {
        if (Has(p)) return Task.FromResult(true); var t = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        AVCaptureDevice.RequestAccessForMediaType(Kind(p), ok => t.TrySetResult(ok)); return t.Task;
    }
    /// <summary>The page of this app in the iPhone's settings.</summary>
    public static void OpenSettings(bool notifications)
    {
        var url = notifications ? UIApplication.OpenNotificationSettingsUrl : UIApplication.OpenSettingsUrlString;
        UIApplication.SharedApplication.OpenUrl(new NSUrl(url), new UIApplicationOpenUrlOptions(), ok => { if (!ok) Log.Voice("settings didn't open"); });
    }
    /// <summary>The page that is on top now: new ones have to open over it.</summary>
    internal static UIViewController? Top()
    {
        var w = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>().SelectMany(s => s.Windows).OrderByDescending(x => x.IsKeyWindow).FirstOrDefault();
        var c = w?.RootViewController; while (c?.PresentedViewController is { IsBeingDismissed: false } up) c = up; return c;
    }
    /// <summary>The screen stays on while a camera is on or a video is watched.</summary>
    internal static void StayOn(bool on) => NSRunLoop.Main.BeginInvokeOnMainThread(() => UIApplication.SharedApplication.IdleTimerDisabled = on);
}

/// <summary>The parts of the app that aren't C#: where they are.</summary>
internal static class Engines
{
    public static void Find()
    {
        try
        { // the picture filter's engine is built into the app itself on an iPhone, not a file beside it
            Microsoft.ML.OnnxRuntime.OrtEnv.DisableDllImportResolver = true;
            System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(Microsoft.ML.OnnxRuntime.OrtEnv).Assembly, (name, _, _) => name.Contains("onnxruntime", StringComparison.OrdinalIgnoreCase) ? System.Runtime.InteropServices.NativeLibrary.GetMainProgramHandle() : IntPtr.Zero);
        }
        catch (Exception e) { Log.Voice("picture filter: " + e.Message); }
        try { LibVLCSharp.Shared.Core.Initialize(); } catch (Exception e) { Log.Voice("video player: " + e.Message); }
    }
}
