using Avalonia.Threading;
using Cord.Client;

namespace Cord.App;

/// <summary>When the app is connected, and when it sleeps.</summary>
public static class Sleep
{
    private static DispatcherTimer? _timer; private static int _woken; private static TaskCompletionSource? _fetched;
    private static CordClient? C => CordApp.Window?.Client;

    /// <summary>Works out again if the app has to be connected. After it was left it stays for 15 more seconds, for a quick look at another app.</summary>
    public static void Update()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Update); return; }
        if (C is not { } c) return; c.Background(PhoneNotes.Away && !KeepAlive.Online);
        if (!PhoneNotes.Away || KeepAlive.Wanted || _woken > 0) { _timer?.Stop(); c.Connection.Resume(); return; }
        if (c.Connection.Resting) return;
        _timer ??= Make(); if (!_timer.IsEnabled) _timer.Start();
    }
    private static DispatcherTimer Make() { var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) }; t.Tick += (_, _) => { t.Stop(); Now(); }; return t; }
    private static void Now() { if (PhoneNotes.Away && !KeepAlive.Wanted && _woken == 0) C?.Connection.Rest(); }

    /// <summary>The phone stops the app in a moment: say goodbye to the server now.</summary>
    public static void Rest() => C?.Connection.Rest();

    /// <summary>Asks the server for what came while the app slept.</summary>
    public static void Missed() { if (C is { } c && c.Connection.IsOpen) c.GetMissed(); }
    internal static void Fetched() { PhoneNotes.Maybe(null); _fetched?.TrySetResult(); }

    /// <summary>Runs on the thread of whoever woke the app: connect, let the notifications come up, and go back to sleep.</summary>
    internal static void Woken(bool call, bool tell = true)
    {
        var got = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var there = false;
        Dispatcher.UIThread.Post(() =>
        {
            if (Settings.P.TokenProtected.Length == 0) { got.TrySetResult(); return; }
            _woken++; there = true; _fetched = got; CordApp.Wake(); Update(); Missed(); // when it isn't connected yet, the answer to "Ready" asks
        });
        var ok = got.Task.Wait(TimeSpan.FromSeconds(16)); if (ok) Thread.Sleep(1500); // a call rings right after the answer, and the sound of a notification has to end
        using var end = new ManualResetEventSlim();
        Dispatcher.UIThread.Post(() => { if (there) { _woken--; if (!ok && tell && PhoneNotes.Away) PhoneNotes.Maybe(call ? "Someone is calling you. Open the app to answer." : "You may have new messages"); Update(); if (_woken == 0) Now(); } end.Set(); });
        end.Wait(2000);
    }
}
