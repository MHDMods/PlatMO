using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Cord.Client;
using Cord.Media;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;
using SkiaSharp;

namespace Cord.App.Ui;

/// <summary>
/// Looks at a picture, video or sound on this device before it's sent, and says why it can't go (0.0.22). Nothing is uploaded
/// to be checked and nobody is told. The scoring is in Cord.Media/MediaCheck.cs; this reads the files (videos and sounds
/// through LibVLC) and gets the models from the server the first time. A file that can't be checked is let through, unless
/// the filter is always on ("mandatoryFilter"): then it's refused.
/// </summary>
public static class MediaGate
{
    private static string Ext(string name) => Path.GetExtension(name).ToLowerInvariant();
    public static bool IsPicture(string name) => Ext(name) is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".avif";
    public static bool IsVideo(string name) => Ext(name) is ".mp4" or ".webm" or ".mov" or ".mkv" or ".m4v" or ".avi";
    public static bool IsAudio(string name) => Ext(name) is ".mp3" or ".ogg" or ".wav" or ".m4a" or ".flac" or ".opus" or ".aac";

    public static string Reason(string bad) => bad switch { "hair" => "It looks like it shows a woman with uncovered hair", "body" => "It looks like it shows an uncovered body", "draw" => "It looks like a drawing of a person or an animal", "flag" => "It looks like a pride flag or the flag of Israel", "music" => "It has music in it", _ => "" };

    private static byte[] Head(string path) { using var f = File.OpenRead(path); var b = new byte[16]; var n = f.ReadAtLeast(b, 16, false); return b[..n]; }
    /// <summary>What a file is by its first bytes, when its name doesn't say: a picture named notes.txt is still a picture.</summary>
    private static string RealType(string path)
    {
        if (IsPicture(path) || IsVideo(path) || IsAudio(path)) return "";
        try
        {
            var t = System.Text.Encoding.Latin1.GetString(Head(path));
            bool At(int i, string s) => t.Length >= i + s.Length && t.AsSpan(i, s.Length).SequenceEqual(s);
            return At(0, "\u0089PNG") || At(0, "\u00ff\u00d8\u00ff") || At(0, "GIF8") || (At(0, "RIFF") && At(8, "WEBP")) || At(4, "ftypavi") || At(4, "ftyphei") || At(4, "ftypmif1") ? "image"
                : At(4, "ftyp") || At(0, "\u001aE\u00df\u00a3") ? "video" : At(0, "OggS") || At(0, "fLaC") || At(0, "ID3") || (At(0, "RIFF") && At(8, "WAVE")) ? "audio" : "";
        }
        catch { return ""; }
    }
    /// <summary>A .webm, .mp4 or .mkv with only sound in it (songs and voice files are often saved like that). When it can't be told, it counts as a video.</summary>
    private static async Task<bool> OnlySound(LibVLC vlc, string path)
    {
        try
        {
            using var media = new LibVLCSharp.Shared.Media(vlc, new Uri(path));
            var how = await media.Parse(MediaParseOptions.ParseLocal, 10000); await Task.Yield(); // LibVLC answers on its own thread, and using it again from there crashes
            if (how != MediaParsedStatus.Done) return false;
            var t = media.Tracks; return t.Any(x => x.TrackType == TrackType.Audio) && !t.Any(x => x.TrackType == TrackType.Video);
        }
        catch { return false; }
    }
    /// <summary>A program, by its name or what's inside (the server refuses them too, but it can't see into encrypted files).</summary>
    public static bool IsProgram(string path)
    {
        if (Ext(path.TrimEnd('.', ' ')) is ".exe" or ".msi" or ".msix" or ".appx" or ".bat" or ".cmd" or ".com" or ".scr" or ".pif" or ".ps1" or ".vbs" or ".vbe" or ".wsf" or ".hta" or ".cpl" or ".jar" or ".apk" or ".lnk" or ".reg" or ".dll" or ".sys" or ".dmg" or ".pkg" or ".deb" or ".rpm" or ".appimage") return true;
        var x = Convert.ToHexString(Head(path));
        return x.StartsWith("4D5A") || x.StartsWith("7F454C46") || x.StartsWith("FEEDFACE") || x.StartsWith("FEEDFACF") || x.StartsWith("CEFAEDFE") || x.StartsWith("CFFAEDFE");
    }

    /// <summary>Checks a file. say: short progress texts ("Checking…"), called from any thread. type: "image", "video" or "audio" when the name doesn't tell.</summary>
    public static async Task<MediaVerdict> Check(CordClient c, string path, MediaRules? rules, Action<string>? say = null, string type = "")
    {
        var v = new MediaVerdict(); if (rules is not { Any: true }) return v;
        if (type == "") type = RealType(path);
        bool pic = type == "image" || (type == "" && IsPicture(path)), vid = type == "video" || (type == "" && IsVideo(path)), aud = type == "audio" || (type == "" && IsAudio(path));
        if (!pic && !vid && !aud) return v;
        say?.Invoke("Getting ready to check it…");
        return await Task.Run(async () =>
        {
            try
            {
                var vlc = pic ? null : VideoPlayer.Vlc; // not on the window's thread: the first time it reads all of VLC's parts from disk
                if (vid && vlc != null && await OnlySound(vlc, path)) (vid, aud) = (false, true);
                if (rules.Look && (pic || vid))
                {
                    await Model(c, "picture", say); if (rules.Pictures) foreach (var m in MediaCheck.PeopleModels) await Model(c, m, say);
                    say?.Invoke("Checking…");
                    if (pic) MediaCheck.Pictures(MediaCheck.Decode(await File.ReadAllBytesAsync(path)), rules.Strict, v, 9, rules.Pictures, rules.Drawings);
                    else if (vlc != null) MediaCheck.Pictures(Frames(vlc, path), rules.Strict, v, 2, rules.Pictures, rules.Drawings);
                    if (v.Bad.Length > 0) return v;
                }
                if (rules.Music && (vid || aud))
                {
                    await Model(c, "music", say); say?.Invoke("Checking…");
                    if (vlc != null) MediaCheck.Sound(await Pcm(vlc, path), rules.Strict, v); else v.Unchecked = true;
                }
            }
            catch (Exception e) { v.Unchecked = true; v.Why = e is CordException ? e.Message : ""; Log.Voice("media check: " + e.Message); }
            return v;
        });
    }
    /// <summary>Why this file can't be sent, or "" when it can.</summary>
    public static async Task<string> Refuse(CordClient c, string path, MediaRules? rules, Action<string>? say = null, string type = "")
    {
        var v = await Check(c, path, rules, say, type);
        if (v.Unchecked && c.MustFilter) return "It couldn't be checked on this device, so it can't be sent." + (v.Why.Length > 0 ? " " + v.Why : "");
        return v.Bad.Length == 0 ? "" : Reason(v.Bad) + (v.Bad == "music" ? "" : $" ({v.Picture * 100:0}% sure)") + ", which is not allowed here.";
    }
    /// <summary>For a file picked in a dialog: shows why and answers true when it can't be used.</summary>
    public static async Task<bool> Stop(CordClient c, string path, MediaRules? rules, string type = "")
    {
        if (rules is not { Any: true }) return false;
        var job = Refuse(c, path, rules, null, type);
        if (await Task.WhenAny(job, Task.Delay(700)) != job) Toasts.Show("Checking the file on this device…");
        var why = await job; if (why.Length > 0) Toasts.Show("Not sent. " + why, true);
        return why.Length > 0;
    }
    public static async Task<bool> Stop(CordClient c, byte[] picture, MediaRules? rules)
    {
        if (rules is not { Look: true }) return false;
        var tmp = Path.Combine(Path.GetTempPath(), "platmo-check-" + Guid.NewGuid().ToString("n"));
        try { await File.WriteAllBytesAsync(tmp, picture); return await Stop(c, tmp, rules, "image"); } finally { try { File.Delete(tmp); } catch { } }
    }
    /// <summary>A GIF from the picker: the server hands it over, like it does to show it.</summary>
    public static async Task<bool> StopGif(CordClient c, string url, MediaRules? rules)
        => rules is { Look: true } && await c.Api.Image(c.Api.GifUrl(url)) is { } b && await Stop(c, b, rules);

    // a model comes from the server once and stays in the app's folder
    private static int _early;
    /// <summary>
    /// A little after signing in, in the background: loads VLC and gets the checker's files from the server, so the first picture or
    /// sound you send doesn't wait for them.
    /// </summary>
    public static async Task GetReady(CordClient c)
    {
        if (Interlocked.Exchange(ref _early, 1) == 1) return;
        try
        {
            await Task.Delay(4000); await Task.Run(() => VideoPlayer.Vlc);
            await Task.Run(() => // what the music remover left behind when the app was closed in the middle
            {
                var d = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "platmo-cut")); if (!d.Exists) return;
                foreach (var x in d.GetDirectories()) if (x.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) try { x.Delete(true); } catch { }
            });
            var need = new List<string>(); if (c.MediaRulesOf(0) is { } r) { if (r.Music) need.Add("music"); if (r.Look) need.Add("picture"); if (r.Pictures) need.AddRange(MediaCheck.PeopleModels); }
            foreach (var m in need) if (!MediaCheck.HasFile(m, ModelFolder)) await Task.Run(() => MediaCheck.GetFile(m, ModelFolder, Fetch(c, m, "checker", null)));
        }
        catch (Exception e) { Log.Voice("checker files: " + e.Message); _early = 0; } // again the next time it connects
    }
    private static string ModelFolder => Path.Combine(Settings.Folder, "models");
    private static Task Model(CordClient c, string which, Action<string>? say) => MediaCheck.Ensure(which, ModelFolder, Fetch(c, which, "checker", say));
    private static Func<string, string, IProgress<double>?, Task> Fetch(CordClient c, string which, string what, Action<string>? say) => async (name, path, _) =>
    {
        double size = MediaCheck.ModelSize(which);
        using var t = new Timer(_ => { try { say?.Invoke($"Getting the {what} ready (first time only): {(File.Exists(path) ? Math.Min(99, new FileInfo(path).Length / size * 100) : 0):0}%"); } catch { } }, null, 200, 300);
        await c.Api.DownloadSteady(new Uri(c.Api.Server, "/models/" + name), path);
    };

    // ---------- the music remover (Settings > Voice & Video, off unless you turn it on) ----------
    private static readonly SemaphoreSlim CutOne = new(1); private static MusicCut? _cut;
    /// <summary>
    /// Before a file is sent: takes the music out of a sound or video when you turned that on, then checks it. Gives the file to send
    /// (a new one in a temporary folder when music was removed) and why it can't be sent ("" when it can).
    /// </summary>
    public static async Task<(string Path, string Why)> Prepare(CordClient c, string path, MediaRules? rules, Action<string>? say = null, string type = "")
    {
        var cut = "";
        if (Settings.P.CutMusic && c.CanCutMusic)
        {
            var kind = type.Length > 0 ? type : RealType(path); if (kind.Length == 0) kind = IsVideo(path) ? "video" : IsAudio(path) ? "audio" : "";
            if (kind is "video" or "audio" )
                try { path = await Task.Run(() => VideoPlayer.Vlc is { } vlc ? Cut(c, vlc, path, kind == "video", say) : Task.FromResult(path)); }
                catch (Exception e) { Log.Voice("music remover: " + e); cut = e is CutException ? e.Message : "The music couldn't be removed."; }
        }
        var why = await Refuse(c, path, rules, say, type);
        return (path, why.Length > 0 && cut.Length > 0 && why.StartsWith(Reason("music")) ? cut : why);
    }
    private sealed class CutException(string m) : Exception(m);
    private static async Task<string> Cut(CordClient c, LibVLC vlc, string path, bool video, Action<string>? say)
    {
        await Model(c, "music", say); say?.Invoke("Checking…");
        var v = new MediaVerdict(); MediaCheck.Sound(await Pcm(vlc, path), "high", v, "cut"); if (v.Bad.Length == 0) return path;
        var model = await MediaCheck.GetFile("voice", ModelFolder, Fetch(c, "voice", "music remover", say)); say?.Invoke("Removing the music…");
        var both = await Pcm(vlc, path, MusicCut.Rate, 2); int n = both.Length / 2; if (n == 0) return path;
        if (n > MusicCut.Rate * 900) throw new CutException("The music can only be removed from files of up to 15 minutes.");
        float[] l = new float[n], r = new float[n]; for (var i = 0; i < n; i++) { l[i] = both[i * 2]; r[i] = both[i * 2 + 1]; }
        await CutOne.WaitAsync();
        try
        {
            void Pct(double p) => say?.Invoke($"Removing the music{(_cut!.Gpu ? "" : " (no graphics card, so this takes long)")}: {p * 100:0}%");
            _cut ??= new MusicCut(model);
            try { (l, r) = _cut.Voices(l, r, Pct); }
            catch (Microsoft.ML.OnnxRuntime.OnnxRuntimeException e) when (_cut.Gpu) // the graphics card couldn't do it (not enough memory, most likely)
            { Log.Voice("music remover, graphics card: " + e.Message); _cut.Dispose(); _cut = null; _cut = new MusicCut(model, false); (l, r) = _cut.Voices(l, r, Pct); }
        }
        finally { _cut?.Dispose(); _cut = null; CutOne.Release(); } // it holds a lot of the card's memory, so it isn't kept
        double sum = 0; foreach (var x in l) sum += x * x; var silent = Math.Sqrt(sum / n) < .002;
        if (video && await OnlySound(vlc, path)) video = false; // no picture in it: it becomes a sound file
        if (silent && !video) throw new CutException("There is only music in it, so nothing would be left.");
        l = MusicCut.To48(l); r = MusicCut.To48(r);
        var dir = Path.Combine(Path.GetTempPath(), "platmo-cut", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); var name = Path.GetFileNameWithoutExtension(path);
        if (!video) { var o = Path.Combine(dir, name + ".ogg"); await File.WriteAllBytesAsync(o, MusicCut.Ogg(l, r)); return o; }
        say?.Invoke("Putting the video back together…");
        try { return await Remux(vlc, path, dir, name, l, r); } catch { try { Directory.Delete(dir, true); } catch { } throw; }
    }
    // the same video with other sound: the picture is copied as it is
    private static async Task<string> Remux(LibVLC vlc, string path, string dir, string name, float[] l, float[] r)
    {
        var wav = Path.Combine(dir, "voice.wav"); MusicCut.Wav(wav, l, r);
        var ext = Path.GetExtension(path).ToLowerInvariant(); var (mux, codec, end) = ext switch { ".webm" => ("avformat{mux=webm}", "vorb", ".webm"), ".mkv" => ("mkv", "mp4a", ".mkv"), _ => ("mp4", "mp4a", ".mp4") };
        string to = Path.Combine(dir, name + end), quiet = Path.Combine(dir, "quiet" + end);
        string Out(string file) => "std{access=file,mux=" + mux + ",dst='" + file.Replace("'", "\\'") + "'}";
        await Write(path, quiet, ":no-sout-audio", ":sout=#" + Out(quiet)); // first without any sound: with two sounds LibVLC keeps the old one
        await Write(quiet, to, ":input-slave=" + new Uri(wav).AbsoluteUri, ":sout=#transcode{acodec=" + codec + ",ab=160,channels=2,samplerate=48000}:" + Out(to));
        async Task Write(string from, string file, params string[] options)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); using var media = new LibVLCSharp.Shared.Media(vlc, new Uri(from), options); using var mp = new VlcPlayer(vlc);
            mp.EndReached += (_, _) => done.TrySetResult(); mp.EncounteredError += (_, _) => done.TrySetException(new InvalidDataException("the video couldn't be written"));
            if (!mp.Play(media)) throw new InvalidDataException("the video couldn't be written");
            // LibVLC doesn't always say when it can't go on: with nothing new for 20 seconds, it's given up instead of waiting forever
            var moved = Environment.TickCount64; var last = -1L;
            while (await Task.WhenAny(done.Task, Task.Delay(500)) != done.Task)
            {
                var size = 0L; try { using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); size = f.Length; } catch { }
                if (size != last) { last = size; moved = Environment.TickCount64; }
                else if (Environment.TickCount64 - moved > 20000) { await Task.WhenAny(Task.Run(mp.Stop), Task.Delay(5000)); throw new InvalidDataException("the video couldn't be written: nothing came for 20 seconds"); }
            }
            await done.Task; await Task.Run(mp.Stop);
        }
        File.Delete(wav); File.Delete(quiet); if (!File.Exists(to) || new FileInfo(to).Length < 1000) throw new InvalidDataException("the video couldn't be written");
        return to;
    }

    // ---------- reading videos and sounds with LibVLC ----------
    /// <summary>Up to seven pictures spread over a video.</summary>
    private static IEnumerable<SKBitmap> Frames(LibVLC vlc, string path)
    {
        using var g = new Grabber(vlc, path);
        if (!g.Start()) yield break;
        foreach (var at in g.Length > 1000 ? new[] { .03, .15, .3, .45, .6, .75, .9 } : new[] { 0.0 }) if (g.At(at) is { } b) yield return b;
    }
    private sealed class Grabber : IDisposable
    {
        private readonly VlcPlayer _mp; private readonly LibVLCSharp.Shared.Media _media;
        private readonly VlcPlayer.LibVLCVideoFormatCb _fmt; private readonly VlcPlayer.LibVLCVideoCleanupCb _clean; private readonly VlcPlayer.LibVLCVideoLockCb _lock; private readonly VlcPlayer.LibVLCVideoUnlockCb _unlock; private readonly VlcPlayer.LibVLCVideoDisplayCb _show;
        private readonly object _gate = new(); private readonly AutoResetEvent _new = new(false); private readonly ManualResetEventSlim _dead = new(false);
        private IntPtr _buf; private int _w, _h;
        public long Length => _mp.Length;
        public Grabber(LibVLC vlc, string path)
        {
            _mp = new VlcPlayer(vlc) { Mute = true }; _media = new LibVLCSharp.Shared.Media(vlc, new Uri(path), ":no-audio");
            _fmt = (ref IntPtr _, IntPtr chroma, ref uint w, ref uint h, ref uint pitch, ref uint lines) =>
            {
                Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);
                if (w > 960) { h = Math.Max(2, (uint)(h * 960.0 / w) & ~1u); w = 960; }
                lock (_gate) { if (_buf != IntPtr.Zero) Marshal.FreeHGlobal(_buf); _w = (int)w; _h = (int)h; _buf = Marshal.AllocHGlobal(_w * 4 * _h); }
                pitch = w * 4; lines = h; return 1;
            };
            _clean = (ref IntPtr _) => { }; _lock = (_, planes) => { Marshal.WriteIntPtr(planes, _buf); return IntPtr.Zero; }; _unlock = (_, _, _) => { }; _show = (_, _) => _new.Set();
            _mp.SetVideoFormatCallbacks(_fmt, _clean); _mp.SetVideoCallbacks(_lock, _unlock, _show);
            _mp.EncounteredError += (_, _) => { _dead.Set(); _new.Set(); }; _mp.EndReached += (_, _) => { _dead.Set(); _new.Set(); };
        }
        public bool Start() => _mp.Play(_media) && _new.WaitOne(8000) && (_w > 0);
        public SKBitmap? At(double pos)
        {
            if (!_dead.IsSet && pos > 0) { _mp.Position = (float)pos; _new.Reset(); _new.WaitOne(3000); _new.WaitOne(500); } // the second one is surely after the jump
            lock (_gate)
            {
                if (_buf == IntPtr.Zero) return null;
                var b = new SKBitmap(new SKImageInfo(_w, _h, SKColorType.Bgra8888, SKAlphaType.Opaque));
                unsafe { Buffer.MemoryCopy((void*)_buf, (void*)b.GetPixels(), (long)b.RowBytes * _h, (long)_w * 4 * _h); }
                return b;
            }
        }
        public void Dispose() { try { _mp.Stop(); _mp.Dispose(); _media.Dispose(); } catch { } lock (_gate) if (_buf != IntPtr.Zero) { Marshal.FreeHGlobal(_buf); _buf = IntPtr.Zero; } }
    }
    /// <summary>The sound of a file (up to 20 minutes), converted as fast as the PC can. With two channels: left, right, left, right...</summary>
    private static async Task<float[]> Pcm(LibVLC vlc, string path, int rate = 16000, int channels = 1)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "platmo-check-" + Guid.NewGuid().ToString("n") + ".wav");
        try
        {
            await ToWav(vlc, path, tmp, rate, channels, 1200);
            return File.Exists(tmp) ? MediaCheck.ReadWav(tmp) : Array.Empty<float>(); // a video without sound makes none
        }
        finally { try { File.Delete(tmp); } catch { } }
    }
    /// <summary>Writes the sound of any file as a .wav.</summary>
    public static async Task ToWav(LibVLC vlc, string path, string to, int rate, int channels, int seconds)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); // never go on from LibVLC's own thread
        using var media = new LibVLCSharp.Shared.Media(vlc, new Uri(path), ":no-video", ":no-sout-video", ":sout-audio", ":stop-time=" + seconds,
            ":sout=#transcode{vcodec=none,acodec=s16l,channels=" + channels + ",samplerate=" + rate + "}:std{access=file,mux=wav,dst='" + to.Replace("'", "\\'") + "'}");
        using var mp = new VlcPlayer(vlc);
        mp.EndReached += (_, _) => done.TrySetResult(); mp.EncounteredError += (_, _) => done.TrySetException(new InvalidDataException("the sound couldn't be read"));
        if (!mp.Play(media)) throw new InvalidDataException("the sound couldn't be read");
        await done.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await Task.Run(mp.Stop); // finishes the file
    }

    // ---------- received in a direct message ----------
    private static readonly ConcurrentDictionary<string, string?> Seen = new(); // key -> null while checking, "" fine, or what was found
    /// <summary>What was found in a received file: "" fine, null while it's being checked. The first call starts it; done runs on the UI thread. file gives its path (temporary: deleted after).</summary>
    public static string? Found(string key, CordClient c, string type, Func<Task<(string Path, bool Temp)?>> file, Action done, MediaRules? rules = null)
    {
        if (Seen.TryGetValue(key, out var v)) return v;
        Seen[key] = null;
        _ = Task.Run(async () =>
        {
            var bad = "";
            try
            {
                if (await file() is { } f) try { var v = await Check(c, f.Path, rules ?? c.MediaRulesOf(0), null, type); bad = v.Bad.Length == 0 && v.Unchecked && c.MustFilter ? "un" : v.Bad; } finally { if (f.Temp) try { File.Delete(f.Path); } catch { } }
            }
            catch (Exception e) { Log.Voice("media check: " + e.Message); if (c.MustFilter) bad = "un"; }
            Seen[key] = bad; Dispatcher.UIThread.Post(done);
        });
        return null;
    }
    /// <summary>Gets a file from the server into a temporary one, for Found.</summary>
    public static Func<Task<(string, bool)?>> FromServer(CordClient c, Uri url) => async () =>
    {
        if (url.IsFile) return (url.LocalPath, false);
        var tmp = Path.Combine(Path.GetTempPath(), "platmo-check-" + Guid.NewGuid().ToString("n")); await c.Api.Download(url, tmp); return (tmp, true);
    };
}
