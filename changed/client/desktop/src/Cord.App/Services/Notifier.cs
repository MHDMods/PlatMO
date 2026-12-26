using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Cord.App.Ui;

namespace Cord.App;

/// <summary>New-message alerts: a card in the corner of the window, a short chime, and a flashing taskbar button.</summary>
public static class Notifier
{
    private static StackPanel? _host;
    public static void Attach(StackPanel host) => _host = host;

    public static void Notify(string title, string text, Action open)
    {
        var p = Settings.P;
#if PHONE
        if (PhoneNotes.Away) { if (p.Notify) { PhoneNotes.Message(title, text, open); if (p.Sounds) Chime(); } return; } // the app isn't on the screen: a notification of the phone
#endif
        if (p.Sounds) Chime();
        if (p.FlashTaskbar) Flash();
        if (!p.Notify || _host == null) return;
        if (text.Length > 140) text = text[..140] + "…";
        Border? card = null;
        card = new Border
        {
            Background = K.Brush("Panel"), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10), Width = 320,
            BoxShadow = BoxShadows.Parse("0 4 16 0 #60000000"), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Child = K.Col(2, K.T(title, "").With(t => { t.FontWeight = FontWeight.SemiBold; t.TextTrimming = TextTrimming.CharacterEllipsis; }),
                K.Wrap(text, "muted", "small").With(t => t.MaxLines = 3)),
        };
        card.PointerPressed += (_, e) => { e.Handled = true; _host.Children.Remove(card); open(); };
        _host.Children.Insert(0, card);
        while (_host.Children.Count > 3) _host.Children.RemoveAt(_host.Children.Count - 1);
        DispatcherTimer.RunOnce(() => _host.Children.Remove(card), TimeSpan.FromSeconds(6));
    }

    // ---------- sound: short knocks, ticks or beeps made here (no notes), or a .wav file of your own ----------
    public static readonly (string id, string name)[] Choices = { ("double", "Double knock"), ("knock", "Single knock"), ("low", "Low knock"), ("ticks", "Ticks"), ("beeps", "Beeps"), ("custom", "My own sound") };
    public const double Longest = 5; // seconds of a sound of your own
    private static byte[]? _wav; private static string _made = ""; private static long _until;
    internal static byte[] Wav()
    {
        var p = Settings.P; var own = p.Note == "custom" && p.NoteFile.Length > 0 && (p.NoteChecked || !Ringtone.MustCheck) && File.Exists(p.NoteFile);
        var want = $"{p.Note} {p.NoteVolume} {(own ? File.GetLastWriteTimeUtc(p.NoteFile).Ticks : 0)}"; if (_wav != null && _made == want) return _wav;
        var k = Math.Clamp(p.NoteVolume, 0, 100) / 100.0; byte[]? w = null;
        if (own) try { w = Ringtone.Scale(File.ReadAllBytes(p.NoteFile), k, Longest); } catch { }
        if (w == null && p.Note == "beeps")
        {
            var s = new List<short>(); const int rate = 22050;
            for (var r = 0; r < 2; r++) for (var i = 0; i < rate * 0.16; i++) { var t = i / (double)rate; s.Add((short)(t >= 0.08 ? 0 : Math.Sin(2 * Math.PI * 880 * t) * Math.Min(1, t / 0.005) * Math.Min(1, (0.08 - t) / 0.005) * k * 11000)); }
            w = Ringtone.Wav(s, rate);
        }
        w ??= Ringtone.Wav(Knocks.Samples(p.Note switch { "knock" => "noteKnock", "low" => "noteLow", "ticks" => "noteTicks", _ => "message" }, 22050, k * 0.9), 22050);
        _made = want; return _wav = w;
    }
    /// <summary>now: play it even while the last one still sounds (the Play button). Otherwise many messages at once don't pile up.</summary>
    public static void Chime(bool now = false)
    {
        if (!now && Environment.TickCount64 < _until) return;
        try { var w = Wav(); _until = Environment.TickCount64 + (long)((w.Length - 44) * 1000.0 / Math.Max(1, BitConverter.ToInt32(w, 28))); } catch { }
#if PHONE
        if (Settings.P.NoteVolume > 0) PhoneSounds.Play(Wav(), false);
        return;
#else
        if (!OperatingSystem.IsWindows() || Ringtone.Ringing || Settings.P.NoteVolume == 0) return; // (Windows plays one at a time: a message never cuts off the ringtone)
        try
        {
            PlaySound(_playing = Wav(), IntPtr.Zero, 0x0004 /*MEMORY*/ | 0x0001 /*ASYNC*/ | 0x0010 /*NODEFAULT*/);
        }
        catch { }
#endif
    }

    private static byte[]? _playing; // kept while Windows plays it from memory
    private static byte[]? _prayer;
    /// <summary>The prayer reminder's own sound: firm knocks at full strength, about four seconds. false: stop it.</summary>
    public static void PrayerSound(bool on)
    {
#if PHONE
        if (on) PhoneSounds.Play(_prayer ??= Ringtone.Wav(Knocks.Samples("prayer", 44100, PrayerVolume), 44100), false, alarm: true); else PhoneSounds.Stop();
        return;
#else
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (!on) { StopSound(IntPtr.Zero, IntPtr.Zero, 0); return; }
            _prayer ??= Ringtone.Wav(Knocks.Samples("prayer", 44100, PrayerVolume), 44100);
            PlaySound(_prayer, IntPtr.Zero, 0x0004 | 0x0001 | 0x0010);
        }
        catch { }
#endif
    }
    public const double PrayerVolume = 1.6; // the same as on the website (prayCard in features6.js)

    // ---------- taskbar flash ----------
    public static void Flash()
    {
#if !PHONE
        if (!OperatingSystem.IsWindows() || CordApp.Window is not { } win || win.IsActive) return;
        try
        {
            var h = win.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (h == IntPtr.Zero) return;
            var fi = new FLASHWINFO { cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(), hwnd = h, dwFlags = 2 /*TRAY*/ | 12 /*TIMERNOFG*/, uCount = 3 };
            FlashWindowEx(ref fi);
        }
        catch { }
#endif
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")] private static extern bool StopSound(IntPtr sound, IntPtr hmod, uint flags);
    [DllImport("winmm.dll")] private static extern bool PlaySound(byte[] sound, IntPtr hmod, uint flags);
}
