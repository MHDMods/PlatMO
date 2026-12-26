using Cord.App.Ui;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Cord.App;

/// <summary>
/// Short sounds: the soundboard (files from the server) and the voice action sounds (join, leave, mute, deafen...), on your chosen
/// speaker. On Windows they're mixed into one stream (SoundMixer), so pressing fast doesn't slow the app down. VLC plays what's
/// too long to keep in memory, and everything on other systems.
/// </summary>
public static class Sounds
{
    private static readonly List<(VlcPlayer Mp, int User)> Playing = new();

    /// <summary>Plays a file or link. volume: 0-200 (%). user: who played it (so "stop" can stop theirs).</summary>
    public static void Play(string urlOrPath, int volume, int user = 0)
    {
        if (VideoPlayer.Vlc is not { } vlc) return;
        Task.Run(() =>
        {
            try
            {
                var mp = new VlcPlayer(vlc) { Volume = Math.Clamp(volume, 0, 200) };
                if (Settings.P.OutputDevice.Length > 0) try { mp.SetOutputDevice(Settings.P.OutputDevice); } catch { }
                using var media = urlOrPath.Contains("://") ? new LibVLCSharp.Shared.Media(vlc, Cord.Client.ServerTrust.ForMedia(new Uri(urlOrPath))) : new LibVLCSharp.Shared.Media(vlc, urlOrPath, FromType.FromPath);
                media.AddOption(":no-video");
                media.AddOption(":file-caching=0"); // local files start right away (VLC's default waits 300 ms)
                media.AddOption(":network-caching=150");
                List<VlcPlayer> old; // each of these is a whole player, so only two a person and six in all
                lock (Playing)
                {
                    old = Playing.Where(p => p.User == user).SkipLast(1).Concat(Playing.SkipLast(5)).Select(p => p.Mp).Distinct().ToList();
                    Playing.RemoveAll(p => old.Contains(p.Mp)); Playing.Add((mp, user));
                }
                foreach (var o in old) Task.Run(() => { try { o.Stop(); o.Dispose(); } catch { } });
                mp.EndReached += (_, _) => Done(mp);
                mp.EncounteredError += (_, _) => Done(mp);
                mp.Play(media);
            }
            catch { }
        });
    }
    // ---------- soundboard: files are kept on this computer so a sound starts the moment someone presses it ----------
    private static readonly Dictionary<string, Task<string?>> Local = new();
    private static readonly string Dir = Path.Combine(Path.GetTempPath(), "cord-soundboard");
    /// <summary>The sound's file on this computer, downloaded once (in the background) and reused.</summary>
    public static Task<string?> Cached(Cord.Client.Api api, Cord.Client.Attachment f)
    {
        lock (Local)
        {
            if (Local.TryGetValue(f.Id, out var t) && !(t.IsCompleted && t.Result == null)) return t;
            t = Task.Run(async () =>
            {
                try
                {
                    Directory.CreateDirectory(Dir);
                    var path = Path.Combine(Dir, f.Id + Path.GetExtension(f.Name));
                    if (!File.Exists(path)) { var tmp = path + ".part"; await api.Download(api.FileUrl(f), tmp); File.Move(tmp, path, true); }
                    return (string?)path;
                }
                catch { return null; }
            });
            Local[f.Id] = t; return t;
        }
    }
    /// <summary>Downloads a server's sounds ahead of time (when you join its voice channel or the list changes).</summary>
    public static void Prefetch(Cord.Client.Api api, IEnumerable<Cord.Client.Attachment> files) { foreach (var f in files) _ = Cached(api, f); }
    private static readonly Cord.Media.Windows.SoundMixer? Mixer = Sys.Native ? new() : null;
    private static readonly Dictionary<string, (Task<short[]?> Pcm, long Used)> Ready = new(); // sounds read into memory, the ones used last
    private static readonly Dictionary<int, int> Waiting = new(); // user -> presses that wait for their file
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Task<short[]?> Pcm(string path)
    {
        lock (Ready)
        {
            var now = Environment.TickCount64;
            if (!Ready.TryGetValue(path, out var x) || x.Pcm.IsFaulted) x.Pcm = Task.Run(async () =>
            {
                try { return Cord.Media.Windows.SoundMixer.Read(path); }
                catch when (VideoPlayer.Vlc is not null)
                { // Windows can't read every kind (.ogg, .opus): VLC writes a copy it can read
                    var wav = path + ".wav"; if (!File.Exists(wav)) { var tmp = path + "." + Guid.NewGuid().ToString("n") + ".part"; await MediaGate.ToWav(VideoPlayer.Vlc!, path, tmp, 48000, 2, Cord.Media.Windows.SoundMixer.MaxSeconds + 5); File.Move(tmp, wav, true); }
                    return Cord.Media.Windows.SoundMixer.Read(wav);
                }
            });
            Ready[path] = (x.Pcm, now);
            // at most about 80 MB (a second is 0.2 MB)
            long sum = 0; foreach (var k in Ready.OrderByDescending(r => r.Value.Used).Select(r => r.Key).ToList()) { var t = Ready[k].Pcm; if (t.IsCompletedSuccessfully) sum += (t.Result?.Length ?? 0) * 2L; if (sum > 80_000_000 && k != path) Ready.Remove(k); }
            return x.Pcm;
        }
    }
    /// <summary>Plays a soundboard sound from the copy on this computer (fetched first if needed).</summary>
    public static void PlayBoard(Cord.Client.Api api, Cord.Client.Attachment f, int volume, int user)
    {
        var t = Cached(api, f);
        if (Sys.Native && Mixer is { } mix)
        {
            lock (Waiting) { var n = Waiting.GetValueOrDefault(user); if (n >= Cord.Media.Windows.SoundMixer.PerUser) return; Waiting[user] = n + 1; }
            _ = Task.Run(async () =>
            {
                try
                {
                    var gen = Volatile.Read(ref _stops); var path = await t; if (path == null) return;
                    short[]? pcm; try { pcm = await Pcm(path); } catch { pcm = null; }
                    if (gen != Volatile.Read(ref _stops)) return; // stopped while it was loading
                    if (pcm == null) Play(path, volume, user); else mix.Play(pcm, Math.Clamp(volume, 0, 200) / 100f, user, Settings.P.OutputDevice);
                }
                catch (Exception e) { Log.Voice("sound: " + e.Message); }
                finally { lock (Waiting) { if (--Waiting[user] <= 0) Waiting.Remove(user); } }
            });
            return;
        }
        if (t.IsCompletedSuccessfully && t.Result != null) { Play(t.Result, volume, user); return; }
        Play(api.FileUrl(f).ToString(), volume, user);
    }

    private static int _stops;
    private static void Done(VlcPlayer mp)
    {
        lock (Playing) Playing.RemoveAll(p => p.Mp == mp);
        Task.Run(() => { try { mp.Stop(); mp.Dispose(); } catch { } }); // never dispose from VLC's own event thread
    }
    /// <summary>Stops everything (or only what one person played).</summary>
    public static void Stop(int? user = null)
    {
        Interlocked.Increment(ref _stops); if (Sys.Native) Mixer?.Stop(user);
        List<VlcPlayer> l;
        lock (Playing) { l = Playing.Where(p => user == null || p.User == user).Select(p => p.Mp).ToList(); Playing.RemoveAll(p => user == null || p.User == user); }
        foreach (var mp in l) Task.Run(() => { try { mp.Stop(); mp.Dispose(); } catch { } });
    }

    // ---------- voice action sounds, made here as little WAV files ----------
    private static readonly Dictionary<string, string> Files = new();
    public static void Effect(string kind)
    {
        if (!Settings.P.VoiceSounds || !Knocks.All.ContainsKey(kind)) return;
        string path;
        lock (Files)
        {
            if (!Files.TryGetValue(kind, out path!))
            {
                path = Path.Combine(Path.GetTempPath(), $"cord-knock-{kind}.wav");
                File.WriteAllBytes(path, Ringtone.Wav(Knocks.Samples(kind, 44100, 0.6), 44100));
                Files[kind] = path;
            }
        }
        if (Sys.Native && Mixer is { } mix) { var v = Settings.P.VoiceSoundVolume; _ = Task.Run(async () => { try { if (await Pcm(path) is { } pcm) mix.Play(pcm, v / 100f, -1, Settings.P.OutputDevice); } catch (Exception e) { Log.Voice("sound: " + e.Message); } }); return; }
        Play(path, Settings.P.VoiceSoundVolume);
    }
}
