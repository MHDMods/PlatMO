using Cord.App.Ui;

namespace Cord.App;

#if !SELFTEST
/// <summary>Only in the app that GitHub builds for its pretend iPhone (see below).</summary>
internal static class SelfTest { public static void Run() { } }
#else
/// <summary>
/// Tries the parts of the app that can be tried without a person: on GitHub's pretend iPhone, against a server that runs beside it.
/// Each line it writes starts with PLATMO-TEST. "shot" asks for a picture of the screen.
/// </summary>
internal static class SelfTest
{
    private static int _bad;
    private static void Say(string s) { Console.WriteLine("PLATMO-TEST " + s); Log.Voice("test " + s); }
    private static async Task Try(string what, Func<Task<string>> f)
    {
        try { Say("ok   " + what + ": " + await f().WaitAsync(TimeSpan.FromSeconds(60))); } catch (Exception e) { _bad++; Say("FAIL " + what + ": " + e.GetType().Name + " " + e.Message + " " + e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()); }
    }
    private static async Task Shot(string name) { await Task.Delay(1500); Say("shot " + name); await Task.Delay(6000); }
    private static async Task Until(Func<bool> f, string what, int s = 30) { for (var i = 0; i < s * 10; i++) { if (f()) return; await Task.Delay(100); } throw new TimeoutException(what); }
    private static void Need(bool b, string what) { if (!b) throw new InvalidOperationException(what); }

    public static async void Run()
    {
        var server = Environment.GetEnvironmentVariable("PLATMO_SERVER"); if (server == null) return;
        Say($"started: iOS {UIKit.UIDevice.CurrentDevice.SystemVersion}, .NET {Environment.Version}, version {AppBuild.Version}");
        await Shot("login");
        await Try("key store", () => { var b = new byte[] { 1, 2, 3 }; var l = System.Security.Cryptography.ProtectedData.Protect(b, null, 0); Need(System.Security.Cryptography.ProtectedData.Unprotect(l, null, 0).SequenceEqual(b), "not the same"); return Task.FromResult(l[0] == 1 ? "locked with the keychain" : "the keychain didn't work, kept as it is"); });
        await Try("sound file", () => Task.Run(() =>
        {
            var p = Path.Combine(Path.GetTempPath(), "t.wav"); File.WriteAllBytes(p, Ringtone.Wav(Knocks.Samples("message", 22050, .9), 22050));
            using (var r = new NAudio.Wave.MediaFoundationReader(p)) { var b = new byte[r.Length + 100]; var n = 0; int k; while ((k = r.Read(b, n, b.Length - n)) > 0) n += k; Need(n > 1000 && b.Any(x => x != 0), "empty"); r.Position = 1000; Need(r.Position == 1000, "seek"); }
            var pcm = Cord.Media.Windows.SoundMixer.Read(p); return $"{pcm!.Length / 96000.0:0.00} s";
        }));
        await Try("speaker", async () => { var p = Path.Combine(Path.GetTempPath(), "t.wav"); using var f = await Task.Run(() => new Cord.Media.Windows.FilePlayer(p, null)); f.Play(); await Until(() => f.State.Done, "the end never came", 15); return f.State.Position.TotalSeconds.ToString("0.00") + " s played"; });
        await Try("video codec", () => Task.Run(Codec));
        await Try("picture filter engine", () => Task.Run(() => "version " + Microsoft.ML.OnnxRuntime.OrtEnv.Instance().GetVersionString()));
        await Try("video player engine", () => Task.Run(() => { Need(VideoPlayer.Available, "not there"); return "version " + VideoPlayer.Vlc!.Version; }));
        await Try("noise filter", () => Task.Run(() => { using var n = Cord.Media.Audio.RnNoise.TryCreate() ?? throw new InvalidOperationException(Cord.Media.Audio.RnNoise.Problem); n.Process(new float[480]); return "runs"; }));
        await Try("log in", async () =>
        {
            var api = new Cord.Client.Api(new Uri(server)); var token = await api.Login("ana", "long-password"); Settings.Update(p => { p.Server = server; p.Username = "ana"; }); Settings.Token = token; Settings.Save(); Need(Settings.Token == token, "the login wasn't kept");
            CordApp.Window!.Start(new Uri(server), token, "long-password"); await Until(() => CordApp.Window?.Main?.C.Servers.Count > 0, "no servers came"); return CordApp.Window!.Main!.C.Servers[0].Name;
        });
        var m = CordApp.Window?.Main; if (m == null || m.C.Servers.Count == 0) { Say("done, " + (_bad + 1) + " failed"); return; }
        var s = m.C.Servers[0]; var text = s.Channels.First(c => !c.IsVoice && !c.IsForum);
        await Shot("list");
        await Try("message", async () => { m.Open(s.Id, text.Id); await Task.Delay(1500); var t = "Hello from the iPhone app 👋 " + DateTime.Now.ToString("HH:mm:ss"); Need(m.C.SendMessage(text.Id, t), "not sent"); await Task.Delay(2000); return text.Name; });
        await Try("picture", async () =>
        {
            var p = Path.Combine(Path.GetTempPath(), "test.png"); using (var b = new SkiaSharp.SKBitmap(640, 360)) { using (var c = new SkiaSharp.SKCanvas(b)) { c.Clear(new SkiaSharp.SKColor(20, 60, 90)); using var k = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(0, 202, 222) }; c.DrawCircle(320, 180, 110, k); } using var d = b.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90); File.WriteAllBytes(p, d.ToArray()); }
            var a = await m.C.Api.Upload(m.C.Token, p); Need(m.C.SendMessage(text.Id, "", 0, new[] { a.Id }, new[] { a }), "not sent"); await Task.Delay(3000); return a.Name + ", " + a.Size + " bytes";
        });
        await Shot("chat");
        await Try("keyboard", async () =>
        { // the box to write in has to move up above it
            var box = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(m).OfType<Avalonia.Controls.TextBox>().Last(b => b.IsEffectivelyVisible); box.Focus(); await Task.Delay(2000);
            var top = Avalonia.Controls.TopLevel.GetTopLevel(box)!; var pane = top.InputPane; var end = Avalonia.VisualExtensions.TranslatePoint(box, new Avalonia.Point(0, box.Bounds.Height), top)?.Y ?? 0;
            return $"{pane?.State}, keyboard from {pane?.OccludedRect.Y:0}, box ends at {end:0}, screen {top.Bounds.Width:0}x{top.Bounds.Height:0}, safe {top.InsetsManager?.SafeAreaPadding}";
        });
        await Shot("keyboard"); Avalonia.Controls.TopLevel.GetTopLevel(m)?.FocusManager?.Focus(null);
        await Try("voice chat", async () =>
        {
            var v = s.Channels.First(c => c.IsVoice); m.Voice.Join(v.Id); await Until(() => m.Voice.Channel == v.Id, "didn't join"); await Task.Delay(4000);
            return "joined " + v.Name + ", microphone " + (m.Voice.Engine.HasMicrophone ? "on, level " + m.Voice.Engine.InputLevel.ToString("0.0") : "off");
        });
        await Shot("voice"); m.Voice.Leave(); m.OpenUserSettings(); await Shot("settings"); Overlay.CloseAll();
        Say("done, " + _bad + " failed");
    }

    /// <summary>Two seconds of a moving picture there and back.</summary>
    private static unsafe string Codec()
    {
        const int w = 640, h = 360; using var e = new Cord.Media.Video.H264Encoder(w, h, 30, 1_500_000, false); using var d = new Cord.Media.Video.H264Decoder(); var from = new byte[w * h * 4]; var to = new byte[w * h * 4]; int sent = 0, seen = 0, size = 0; double off = 0;
        fixed (byte* a = from) fixed (byte* b = to)
        {
            var at = (IntPtr)b;
            for (var i = 0; i < 60; i++)
            {
                for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) { var p = a + (y * w + x) * 4; p[0] = (byte)(x * 255 / w); p[1] = (byte)(y * 255 / h); p[2] = (byte)(i * 4); p[3] = 255; }
                if (i == 30) e.ForceKey(); var o = e.Encode((IntPtr)a, w * 4, (uint)(i * 33), out var key); if (o == null) continue; sent++; size += o.Length; Need(i is not (0 or 30) || key, "picture " + i + " isn't a whole one");
                if (!d.Decode(o, (_, _) => (at, w * 4), out var dw, out var dh, out var broken)) { Need(!broken, "broken at " + i); continue; }
                Need(dw == w && dh == h, dw + "x" + dh); seen++; long sum = 0; for (var k = 0; k < from.Length; k += 97) sum += Math.Abs(a[k] - b[k]); off = sum / (from.Length / 97.0);
            }
        }
        Need(sent > 50 && seen > 50, sent + " sent, " + seen + " seen"); Need(off < 12, "colours are " + off.ToString("0.0") + " off"); return $"{e.Codec}, {seen} of 60 pictures, {size / 1024} KB, {off:0.0} off";
    }
}
#endif
