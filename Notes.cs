using Avalonia.Threading;
using BackgroundTasks;
using Cord.App.Views;
using Cord.Client;
using Foundation;
using UIKit;
using UserNotifications;

namespace Cord.App;

/// <summary>Notifications of the iPhone: messages, incoming calls and prayer times.</summary>
public static class PhoneNotes
{
    private static UNUserNotificationCenter M => UNUserNotificationCenter.Current;
    /// <summary>The app isn't on the screen.</summary>
    public static bool Away => !MainActivity.Showing;
    private static int _next; private static readonly long Run = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); // the app may have been closed in between: its older notifications keep their own names
    /// <summary>"server:channel" of the message that is about to be shown, so a tap finds it also when the app was closed meanwhile.</summary>
    public static string Where = ""; private static string _go = "";
    private static readonly Dictionary<string, Action> Acts = new(); private static readonly List<string> Shown = new();
    private static Taps? _taps;

    /// <summary>Before iOS has finished starting the app: a tap may be what started it.</summary>
    internal static void Begin()
    {
        M.Delegate = _taps = new Taps();
        M.SetNotificationCategories(new NSSet<UNNotificationCategory>(UNNotificationCategory.FromIdentifier("ring", new[]
        {
            UNNotificationAction.FromIdentifier("answer", "Answer", UNNotificationActionOptions.Foreground), UNNotificationAction.FromIdentifier("decline", "Decline", UNNotificationActionOptions.Destructive),
        }, Array.Empty<string>(), UNNotificationCategoryOptions.CustomDismissAction)));
    }
    private sealed class Taps : UNUserNotificationCenterDelegate
    {
        // the app is open: it shows its own cards and plays its own sounds
        public override void WillPresentNotification(UNUserNotificationCenter c, UNNotification n, Action<UNNotificationPresentationOptions> done) => done(UNNotificationPresentationOptions.None);
        public override void DidReceiveNotificationResponse(UNUserNotificationCenter c, UNNotificationResponse r, Action done)
        {
            var act = r.ActionIdentifier?.ToString() is "answer" or "decline" ? r.ActionIdentifier.ToString() : r.IsDefaultAction ? r.Notification.Request.Content.UserInfo?["act"]?.ToString() ?? "" : "";
            Dispatcher.UIThread.Post(() => { try { if (act != "") Do(act); } finally { done(); } });
        }
    }

    private static void Do(string act)
    {
        if (Acts.Remove(act, out var f)) { f(); return; }
        if (act[0] == 'm' && act.Split(':') is { Length: 3 } w) { _go = w[1] + ":" + w[2]; Go(); }
    }
    /// <summary>Opens the chat of a tapped notification, once the app is connected.</summary>
    public static void Go() { if (_go == "" || CordApp.Window is not { Main: { } m, Client.Connection.IsOpen: true }) return; var w = _go.Split(':'); if (int.TryParse(w[0], out var s) && int.TryParse(w[1], out var c) && !m.OpenFrom(s, c)) return; _go = ""; } // not there yet: "Ready" tries again
    /// <summary>iOS doesn't let an app come to the front by itself.</summary>
    public static void OpenApp() { }

    /// <summary>A sound of the app as a file where iOS looks for the sounds of notifications. null: it couldn't be saved.</summary>
    private static UNNotificationSound? Sound(string name, Func<byte[]?> make)
    {
        try
        {
            if (make() is not { } wav) return null; var dir = Path.Combine(NSSearchPath.GetDirectories(NSSearchPathDirectory.LibraryDirectory, NSSearchPathDomain.User)[0], "Sounds"); Directory.CreateDirectory(dir);
            // a changed sound gets another name: iOS remembers the old one
            var f = name + "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(wav))[..12] + ".wav"; var p = Path.Combine(dir, f);
            if (!File.Exists(p)) { foreach (var old in Directory.GetFiles(dir, name + "-*.wav")) File.Delete(old); File.WriteAllBytes(p, wav); }
            return UNNotificationSound.GetSound(f);
        }
        catch (Exception e) { Log.Voice("notification sound: " + e.Message); return null; }
    }
    private static void Show(string id, string title, string text, string group, string act, UNNotificationSound? sound, UNNotificationInterruptionLevel level = UNNotificationInterruptionLevel.Active, UNNotificationTrigger? when = null)
    {
        using var c = new UNMutableNotificationContent { Title = title, Body = text, ThreadIdentifier = group, InterruptionLevel = level }; if (sound != null) c.Sound = sound;
        if (group == "ring") c.CategoryIdentifier = "ring"; if (act != "") c.UserInfo = new NSDictionary("act", act);
        M.AddNotificationRequest(UNNotificationRequest.FromIdentifier(id, c, when), e => { if (e != null) Log.Voice("notification: " + e.LocalizedDescription); });
    }

    public static void Message(string title, string text, Action open)
    {
        var id = "m" + Run + "-" + ++_next; var act = id + (Where == "" ? "" : ":" + Where); Where = ""; Acts[act] = open; Shown.Add(id);
        Show(id, title, text, "msg", act, Settings.P.Sounds && Settings.P.NoteVolume > 0 ? Sound("note", Notifier.Wav) : null);
        while (Shown.Count > 8) { M.RemoveDeliveredNotifications(new[] { Shown[0] }); foreach (var k in Acts.Keys.Where(k => k == Shown[0] || k.StartsWith(Shown[0] + ":")).ToList()) Acts.Remove(k); Shown.RemoveAt(0); }
    }
    /// <summary>On Android: the phone was woken but couldn't reach the server. An iPhone isn't woken for messages.</summary>
    public static void Maybe(string? text) { }
    /// <summary>The app is on the screen again: the messages are seen there.</summary>
    public static void Seen()
    {
        M.GetDeliveredNotifications(all => { var ids = all.Select(n => n.Request.Identifier).Where(i => i.StartsWith('m')).ToArray(); if (ids.Length > 0) M.RemoveDeliveredNotifications(ids); }); Shown.Clear();
    }

    public static void Ring(string who, Action answer, Action decline)
    {
        Acts["answer"] = answer; Acts["decline"] = decline; KeepAlive.Ringing(true);
        Show("ring", who, "Incoming call", "ring", "", Settings.P.Ring == "off" || !Settings.P.Sounds ? null : Sound("ring", RingSound), UNNotificationInterruptionLevel.TimeSensitive);
    }
    /// <summary>The ringtone, repeated for as long as iOS plays a sound (30 seconds at most).</summary>
    private static byte[]? RingSound()
    {
        if (Ringtone.Make(Settings.P.Ring, Settings.P.RingVolume) is not { } w) return null; var at = Wavs.Data(w, out var rate, out var ch, out _); var one = (w.Length - at) / (ch * 2) * (ch * 2); if (at < 0 || one <= 0) return null;
        var n = Math.Max(1, (int)(28.0 * rate * ch * 2 / one)); var len = Math.Min(one * n, 28 * rate * ch * 2); var all = new short[len / 2]; for (var i = 0; i < len; i += one) Buffer.BlockCopy(w, at, all, i, Math.Min(one, len - i));
        return ch == 1 ? Ringtone.Wav(all.ToList(), rate) : w.Length <= len ? w : null;
    }
    public static void RingDone() { KeepAlive.Ringing(false); M.RemoveDeliveredNotifications(new[] { "ring" }); M.RemovePendingNotificationRequests(new[] { "ring" }); Acts.Remove("answer"); Acts.Remove("decline"); }

    // prayer times are given to iOS ahead of time (PrayerAlarm), so nothing to show at the moment itself
    public static void Prayer(string title, string text) { }
    public static void PrayerDone() => M.GetDeliveredNotifications(all => { var ids = all.Select(n => n.Request.Identifier).Where(i => i.StartsWith("pray")).ToArray(); if (ids.Length > 0) M.RemoveDeliveredNotifications(ids); });
    internal static void PlanPrayers(List<(DateTime At, string Title, string Text)> list)
    {
        M.GetPendingNotificationRequests(old => NSRunLoop.Main.BeginInvokeOnMainThread(() =>
        {
            var ids = old.Select(o => o.Identifier).Where(i => i.StartsWith("pray")).ToArray(); if (ids.Length > 0) M.RemovePendingNotificationRequests(ids); if (list.Count == 0) return;
            var sound = Settings.P.Sounds ? Sound("prayer", () => Ringtone.Wav(Knocks.Samples("prayer", 44100, Notifier.PrayerVolume), 44100)) : null; var now = DateTime.UtcNow;
            foreach (var (at, title, text) in list.Take(50)) // iOS keeps 64 at most
                if ((at - now).TotalSeconds is > 1 and var s) Show("pray" + new DateTimeOffset(at).ToUnixTimeSeconds(), title, text, "pray", "", sound, UNNotificationInterruptionLevel.TimeSensitive, UNTimeIntervalNotificationTrigger.CreateTrigger(s, false));
        }));
    }

    /// <summary>After the first login: may the app show notifications? iOS asks only the first time.</summary>
#if SELFTEST // nobody is there to answer the question
    public static void AskOnce() { }
#else
    public static void AskOnce() => M.RequestAuthorization(UNAuthorizationOptions.Alert | UNAuthorizationOptions.Sound, (ok, e) => { if (e != null) Log.Voice("notifications: " + e.LocalizedDescription); });
#endif
}

/// <summary>What goes on while the app isn't on the screen. In a call iOS lets it run because it plays sound; otherwise it stops it after about half a minute.</summary>
public static class KeepAlive
{
    private static string _call = ""; private static bool _muted, _cam, _ringing, _files;
    /// <summary>In a call: others see this person online.</summary>
    public static bool Online => _call != "";
    public static bool Wanted => Online || _ringing || _files;
    public static void Ringing(bool on) { _ringing = on; if (on) Refresh(); else DispatcherTimer.RunOnce(Refresh, TimeSpan.FromSeconds(3)); } // an answered call goes on
    public static void Files(bool on) { if (_files == on) return; _files = on; Refresh(); }
    public static void Update(MainView m)
    {
        var v = m.Voice; var ch = v.Channel is int id ? m.C.ChannelOf(id) : null;
        _call = ch == null ? "" : ch.IsDm ? "@" + m.C.UserOf(ch.DmUser).Shown : ch.Name + "."; _muted = v.Muted; _cam = v.Camera != null;
        MainActivity.StayOn(_call != "" && (_cam || v.Watching.Count > 0)); Refresh();
    }
    public static void Refresh() => Sleep.Update();
}

/// <summary>
/// Waking a closed iPhone app needs Apple's own push service, and that needs a paid Apple Developer account. Until then: messages come when
/// the app is opened, and when iOS lets it look for a moment.
/// </summary>
public static class PhonePush
{
    public static bool Works => false;
    public static string Why => "Apple only wakes apps of paid developer accounts";
    public static void Start() => Api.Sent += () => Dispatcher.UIThread.Post(() => KeepAlive.Files(false));
    public static void Setup() { }
    public static void Off(string why) { }
}

/// <summary>What iOS does for the app while it is closed: prayer reminders on time, and now and then a look for new messages.</summary>
public static class PrayerAlarm
{
    private const string Look = "app.platmo.phone.look"; // the same as in Info.plist
    internal static void Begin()
    {
        try { if (!BGTaskScheduler.Shared.Register(Look, null, Looked)) Log.Voice("looking for messages: iOS didn't take it"); } catch (Exception e) { Log.Voice("looking for messages: " + e.Message); }
    }
    /// <summary>Each time the app is left.</summary>
    public static void Set()
    {
        var on = Settings.P.TokenProtected.Length > 0;
        try { PhoneNotes.PlanPrayers(on ? MainView.ComingPrayers() : new()); } catch (Exception e) { Log.Voice("prayer times: " + e.Message); }
        if (on) Again(); else BGTaskScheduler.Shared.CancelAll();
    }
    private static void Again()
    {
        var r = new BGAppRefreshTaskRequest(Look) { EarliestBeginDate = NSDate.FromTimeIntervalSinceNow(15 * 60) };
        if (!BGTaskScheduler.Shared.Submit(r, out var e)) Log.Voice("looking for messages: " + e?.LocalizedDescription);
    }
    private static void Looked(BGTask t)
    {
        Again(); var done = 0; void End(bool ok) { if (Interlocked.Exchange(ref done, 1) == 0) t.SetTaskCompleted(ok); }
        t.ExpirationHandler = () => { Sleep.Rest(); End(false); };
        Task.Run(() => { try { Sleep.Woken(false, tell: false); Dispatcher.UIThread.Post(() => { try { PhoneNotes.PlanPrayers(MainView.ComingPrayers()); } catch { } }); } catch (Exception e) { Log.Crash(e, "look"); } End(true); });
    }
}
