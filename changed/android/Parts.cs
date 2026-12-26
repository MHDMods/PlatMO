using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Cord.App.Ui;
using Cord.Client;
using static Cord.App.Ui.K;

// Small phone versions of desktop classes, with the same names, so the shared files can use them without knowing. The iPhone app uses this file too.

namespace Cord.App
{
    /// <summary>A phone doesn't let an app see which other apps are open, so it never reports a game.</summary>
    public static class Activity
    {
        public sealed record Found(string Name, bool Game);
        public static Found? Look() => null;
    }
    public static class Startup { public static bool Supported => false; public static void Apply(bool on) { } }
}

namespace Cord.App.Ui
{
    /// <summary>.html backgrounds need a computer. Pictures and videos work.</summary>
    public sealed class HtmlPage : IDisposable
    {
        public static bool Available => false;
        public static Task<HtmlPage> Open(string path, int w, int h) => throw new PlatformNotSupportedException();
        public void Resize(int w, int h) { }
        public Task Play(Action<Bitmap> show) => Task.CompletedTask;
        public void Dispose() { }
        public static Task<string> Refuse(CordClient c, string path, MediaRules? rules) => Task.FromResult(".html backgrounds only work in the app for computers.");
    }
}

namespace Cord.App.Views
{
    /// <summary>The voice drop-out tester is a tool for computers.</summary>
    public static class FaultWindow { public static void Open(CordClient c, VoiceSession v) => Toasts.Show("The drop-out simulator is in the app for computers."); }
    /// <summary>The big prayer reminder: a gold card over the app, and a notification when the app isn't on the screen.</summary>
    public static class PrayerCard
    {
        private static Overlay.Layer? _open;
        private static readonly IBrush Gold = new SolidColorBrush(Color.Parse("#FFB800")), Dark = new SolidColorBrush(Color.Parse("#1A1200"));
        public static void Show(MainWindow main, string title, string text)
        {
            _open?.Close(); if (!main.IsActive) PhoneNotes.Prayer(title, text);
            Overlay.Layer? l = null;
            var ok = Btn("OK", () => l!.Close(), "pray"); ok.Background = Dark; ok.Foreground = Gold; ok.FontSize = 18; ok.FontWeight = FontWeight.Bold; ok.CornerRadius = new CornerRadius(8); ok.Padding = new Thickness(26, 14);
            ok.HorizontalAlignment = HorizontalAlignment.Stretch; ok.HorizontalContentAlignment = HorizontalAlignment.Center;
            var moon = new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(32), Background = Dark, HorizontalAlignment = HorizontalAlignment.Center,
                Child = new Glyph("moon", 34) { Stroke = Gold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            TextBlock Mid(TextBlock t, double size) { t.FontSize = size; t.Foreground = Dark; t.TextAlignment = Avalonia.Media.TextAlignment.Center; return t; }
            l = _open = Overlay.Show(new Border { Background = Gold, BorderBrush = Brushes.White, BorderThickness = new Thickness(4), CornerRadius = new CornerRadius(8), Padding = new Thickness(22),
                Child = Col(14, moon, Mid(Wrap(title, "h1"), 26), Mid(Wrap(text), 17), ok) });
            var off = DispatcherTimer.RunOnce(() => l.Close(), TimeSpan.FromMinutes(5));
            l.Closed += () => { off.Dispose(); if (_open == l) { _open = null; Notifier.PrayerSound(false); PhoneNotes.PrayerDone(); } };
            if (Settings.P.Sounds) Notifier.PrayerSound(true);
        }
    }
}
