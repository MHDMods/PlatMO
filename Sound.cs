using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using AudioToolbox;
using AudioUnit;
using AVFoundation;
using Cord.App;
using Cord.Media.Audio;
using Foundation;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// The shared players (FilePlayer, SoundMixer) are written against NAudio's Windows classes. These are the same classes for the iPhone.

namespace NAudio.CoreAudioApi
{
    public enum DataFlow { Render, Capture }
    public enum Role { Console, Multimedia, Communications }
    public enum AudioClientShareMode { Shared, Exclusive }
    public sealed class MMDevice { public string ID { get; init; } = ""; }
    /// <summary>iOS picks the speaker itself (loudspeaker, cable or Bluetooth).</summary>
    public sealed class MMDeviceEnumerator : IDisposable
    {
        public MMDevice GetDevice(string id) => new() { ID = id };
        public MMDevice GetDefaultAudioEndpoint(DataFlow f, Role r) => new();
        public void Dispose() { }
    }
}

namespace NAudio.Wave
{
    /// <summary>Plays a wave source through an audio queue.</summary>
    public sealed class WasapiOut(MMDevice device, AudioClientShareMode mode, bool useEvents, int latency) : IDisposable
    {
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;
        private volatile PlaybackState _state = PlaybackState.Stopped;
        public PlaybackState PlaybackState => _state;
        private IWaveProvider _src = null!; private OutputAudioQueue? _q; private readonly BlockingCollection<IntPtr> _free = new(); private Thread? _run; private readonly object _gate = new(); private int _size; private const int Pieces = 4;

        internal static AudioStreamBasicDescription Pcm(int rate, int channels, bool floats)
        {
            var b = floats ? 4 : 2;
            return new AudioStreamBasicDescription(AudioFormatType.LinearPCM)
            {
                SampleRate = rate, FormatFlags = (floats ? AudioFormatFlags.IsFloat : AudioFormatFlags.IsSignedInteger) | AudioFormatFlags.IsPacked,
                BytesPerPacket = b * channels, FramesPerPacket = 1, BytesPerFrame = b * channels, ChannelsPerFrame = channels, BitsPerChannel = b * 8,
            };
        }
        public void Init(IWaveProvider s)
        {
            _src = s; var f = s.WaveFormat; _q = new OutputAudioQueue(Pcm(f.SampleRate, f.Channels, f.Encoding == WaveFormatEncoding.IeeeFloat));
            _q.BufferCompleted += (_, e) => { try { _free.Add(e.IntPtrBuffer); } catch { } }; // comes on a thread of iOS
            _size = f.BlockAlign * (f.SampleRate * Math.Max(20, latency / Pieces) / 1000);
            for (var i = 0; i < Pieces; i++) { var r = _q.AllocateBuffer(_size, out IntPtr b); if (r != AudioQueueStatus.Ok) throw new InvalidOperationException("the speaker didn't open (" + r + ")"); _free.Add(b); }
        }
        public void Play()
        {
            lock (_gate)
            {
                if (_state == PlaybackState.Playing || _q == null) return; var was = _state; PhoneSession.ForPlaying(); _state = PlaybackState.Playing;
                if (_q.Start() is not AudioQueueStatus.Ok and var r) { _state = was; throw new InvalidOperationException("the speaker didn't start (" + r + ")"); }
                if (was == PlaybackState.Paused && _run is { IsAlive: true }) { Monitor.PulseAll(_gate); return; }
                _run = new Thread(Loop) { IsBackground = true, Name = "player" }; _run.Start();
            }
        }
        public void Pause() { lock (_gate) if (_state == PlaybackState.Playing) { _state = PlaybackState.Paused; _q?.Pause(); } }
        public void Stop() { Thread? r; lock (_gate) { if (_state == PlaybackState.Stopped) return; _state = PlaybackState.Stopped; r = _run; Monitor.PulseAll(_gate); } if (r != Thread.CurrentThread) r?.Join(500); _q?.Stop(true); }
        private void Loop()
        {
            Exception? bad = null;
            try
            {
                var b = new byte[_size];
                while (true)
                {
                    lock (_gate) { while (_state == PlaybackState.Paused) Monitor.Wait(_gate); if (_state == PlaybackState.Stopped) return; }
                    if (!_free.TryTake(out var to, 200)) continue; // the player is full, or paused in between
                    var n = _src.Read(b, 0, b.Length); if (n <= 0) { _free.Add(to); break; }
                    Copy(b, n, to);
                    if (_q!.EnqueueBuffer(to, n, null) is not AudioQueueStatus.Ok and var r) throw new IOException("the speaker stopped (" + r + ")");
                }
                while (_free.Count < Pieces) { lock (_gate) { while (_state == PlaybackState.Paused) Monitor.Wait(_gate); if (_state == PlaybackState.Stopped) return; } Thread.Sleep(10); } // the rest that is still in the speaker
                _q!.Stop(true);
            }
            catch (Exception e) { bad = e; }
            lock (_gate) { if (_state == PlaybackState.Stopped && bad == null) return; _state = PlaybackState.Stopped; }
            PlaybackStopped?.Invoke(this, new StoppedEventArgs(bad));
        }
        private static unsafe void Copy(byte[] b, int n, IntPtr to) { var q = (AudioQueueBuffer*)to; Marshal.Copy(b, 0, q->AudioData, n); }
        public void Dispose() { Stop(); lock (_gate) { try { _q?.Dispose(); } catch { } _q = null; } }
    }

    /// <summary>Reads any sound file iOS knows (mp3, m4a, wav, flac, caf) as 16-bit samples, with seeking. The others (ogg, webm) are turned into wav by the video player's engine first, as on Windows.</summary>
    public sealed class MediaFoundationReader : WaveStream
    {
        private readonly ExtAudioFile _f; private readonly WaveFormat _w; private readonly long _frames; private long _at; private readonly object _gate = new(); private bool _gone;
        public MediaFoundationReader(string path)
        {
            using var url = NSUrl.FromFilename(path); _f = ExtAudioFile.OpenUrl(url, out var e)!; if (_f == null || e != ExtAudioFileError.OK) throw new NotSupportedException("this kind of sound can't be read here (" + e + ")");
            var d = _f.FileDataFormat; _w = new WaveFormat((int)d.SampleRate, 16, Math.Clamp(d.ChannelsPerFrame, 1, 8));
            _f.ClientDataFormat = WasapiOut.Pcm(_w.SampleRate, _w.Channels, false); _frames = Math.Max(0, _f.FileLengthFrames);
        }
        public override WaveFormat WaveFormat => _w;
        public override long Length => _frames * _w.BlockAlign;
        public override long Position
        {
            get { lock (_gate) return _at * _w.BlockAlign; }
            set { lock (_gate) { if (_gone) return; var to = Math.Clamp(value / _w.BlockAlign, 0, Math.Max(_frames, 0)); _f.Seek(to); _at = to; } }
        }
        public override unsafe int Read(byte[] b, int off, int count)
        {
            lock (_gate)
            {
                var n = count / _w.BlockAlign; if (_gone || n <= 0) return 0;
                fixed (byte* p = &b[off])
                {
                    using var l = new AudioBuffers(1); l[0] = new AudioBuffer { NumberChannels = _w.Channels, DataByteSize = n * _w.BlockAlign, Data = (IntPtr)p };
                    var got = _f.Read((uint)n, l, out var e); if (e != ExtAudioFileError.OK) throw new IOException("the sound file can't be read (" + e + ")");
                    _at += got; return (int)got * _w.BlockAlign;
                }
            }
        }
        protected override void Dispose(bool d) { lock (_gate) { if (_gone) return; _gone = true; _f.Dispose(); } base.Dispose(d); }
    }
}

namespace Cord.App
{
    /// <summary>
    /// What the app tells iOS about its sound. Quiet by default (short sounds follow the switch on the side of the phone), "playing" for voice
    /// messages and videos, "talking" in a call, "recording" for a voice message.
    /// </summary>
    internal static class PhoneSession
    {
        private enum Want { Quiet, Playing, Recording, Talking, Listening }
        private static readonly object Gate = new(); private static Want _now = Want.Quiet, _is = (Want)(-1); private static string _speaker = "", _mic = "";
        public static AVAudioSession S => AVAudioSession.SharedInstance();
        private static bool Busy => _now is Want.Recording or Want.Talking or Want.Listening;

        public static void ForPlaying() { lock (Gate) if (!Busy) { _now = Want.Playing; Apply(); } }
        public static void ForNotes() { lock (Gate) if (_is == (Want)(-1)) Apply(); }
        /// <summary>A call starts or changes. mic: false when only listening.</summary>
        public static void ForCall(bool speaker, bool mic, string output, string input) { lock (Gate) { _speaker = output; _mic = input; _now = speaker ? mic ? Want.Talking : Want.Listening : Want.Recording; Apply(true); } }
        public static void Done() { lock (Gate) { if (!Busy) return; _now = Want.Quiet; Apply(); try { S.SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation); } catch { } _is = (Want)(-1); } }
        /// <summary>The video player's engine sets up the sound for itself, which would take the microphone away in a call.</summary>
        public static bool Taken() { lock (Gate) return _now is Want.Talking or Want.Recording && S.Category != AVAudioSession.CategoryPlayAndRecord; }

        private static void Apply(bool again = false)
        {
            if (_is == _now && !again) return; NSError? e = null; var both = AVAudioSessionCategoryOptions.AllowBluetooth | AVAudioSessionCategoryOptions.AllowBluetoothA2DP;
            var ok = _now switch
            {
                Want.Talking => S.SetCategory(AVAudioSessionCategory.PlayAndRecord, AVAudioSessionMode.VoiceChat, both | (_speaker == Ear ? 0 : AVAudioSessionCategoryOptions.DefaultToSpeaker), out e),
                Want.Recording => S.SetCategory(AVAudioSessionCategory.PlayAndRecord, AVAudioSessionMode.Default, both | AVAudioSessionCategoryOptions.DefaultToSpeaker, out e),
                Want.Playing or Want.Listening => S.SetCategory(AVAudioSessionCategory.Playback, AVAudioSessionMode.Default, AVAudioSessionCategoryOptions.MixWithOthers, out e),
                _ => S.SetCategory(AVAudioSessionCategory.Ambient, AVAudioSessionMode.Default, AVAudioSessionCategoryOptions.MixWithOthers, out e),
            };
            if (!ok) Log.Voice("sound setup " + _now + ": " + e?.LocalizedDescription);
            if (Busy) { S.SetPreferredSampleRate(48000, out _); S.SetPreferredIOBufferDuration(0.02, out _); }
            if (!S.SetActive(true, out e)) { Log.Voice("sound start " + _now + ": " + e?.LocalizedDescription); if (Busy) throw new InvalidOperationException(e?.LocalizedDescription ?? "iOS didn't allow it"); }
            _is = _now; if (Busy) Route();
        }
        internal const string Loud = "Loudspeaker", Ear = "Phone (at your ear)", Own = "Phone microphone";
        internal static string Name(AVAudioSessionPortDescription p)
        {
            var t = p.PortType?.ToString() ?? "";
            return t.Contains("BuiltInMic") ? Own : t.Contains("BuiltInSpeaker") || t == "Speaker" ? Loud : t.Contains("Receiver") ? Ear : t.StartsWith("Head") ? "Headphones (cable)" : t.StartsWith("USB") ? "USB: " + p.PortName : t.StartsWith("Bluetooth") ? "Bluetooth: " + p.PortName : p.PortName ?? t;
        }
        /// <summary>The chosen speaker and microphone; else what is plugged in or connected, else the loudspeaker.</summary>
        private static void Route()
        {
            if (_now is not (Want.Talking or Want.Recording)) return;
            try
            {
                var ins = S.AvailableInputs ?? Array.Empty<AVAudioSessionPortDescription>();
                // a headset's speaker goes with its microphone, so the choice of a speaker decides both
                var pick = _speaker is Loud or Ear ? ins.FirstOrDefault(p => Name(p) == (_mic == "" ? Own : _mic)) : (_speaker != "" ? ins.FirstOrDefault(p => Name(p) == _speaker) : null) ?? (_mic != "" ? ins.FirstOrDefault(p => Name(p) == _mic) : null);
                S.SetPreferredInput(pick!, out _); S.OverrideOutputAudioPort(_speaker == Loud ? AVAudioSessionPortOverride.Speaker : AVAudioSessionPortOverride.None, out _);
            }
            catch (Exception e) { Log.Voice("speaker: " + e.Message); }
        }
    }

    /// <summary>The app's own short sounds (knocks, ringtones), made as WAV data by the shared code.</summary>
    public static class PhoneSounds
    {
        private static AVAudioPlayer? _long; private static readonly HashSet<AVAudioPlayer> Live = new(); // kept while they play
        public static void Play(byte[] wav, bool loop, bool ring = false, bool alarm = false)
        {
            if (PhoneNotes.Away) return; // the notification brings the sound itself then
            NSRunLoop.Main.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    if (ring || alarm) PhoneSession.ForPlaying(); else PhoneSession.ForNotes(); // a call and a prayer time are heard with the phone on silent too, as the person can turn them off here
                    using var d = NSData.FromArray(wav); var p = AVAudioPlayer.FromData(d, out var e); if (p == null) { Log.Voice("sound: " + e?.LocalizedDescription); return; }
                    if (loop) p.NumberOfLoops = -1; if (ring || alarm) { Drop(_long); _long = p; }
                    Live.Add(p); p.Play(); if (loop) return;
                    Task.Delay((int)(p.Duration * 1000) + 300).ContinueWith(_ => NSRunLoop.Main.BeginInvokeOnMainThread(() => { if (_long == p) _long = null; Drop(p); }));
                }
                catch (Exception e) { Log.Voice("sound: " + e.Message); }
            });
        }
        public static void Stop() => NSRunLoop.Main.BeginInvokeOnMainThread(() => { Drop(_long); _long = null; });
        private static void Drop(AVAudioPlayer? p) { if (p == null || !Live.Remove(p)) return; try { p.Stop(); p.Dispose(); } catch { } }
    }

    /// <summary>Call sound: one unit of iOS for microphone and speaker together, because its echo remover has to hear both.</summary>
    public sealed class PhoneAudio : IAudioSystem
    {
        private static IReadOnlyList<DeviceInfo> Distinct(IEnumerable<string> l) => l.Where(n => n != "").Distinct().Select(n => new DeviceInfo(n, n)).ToList();
        private static AVAudioSessionPortDescription[] Inputs() { try { return PhoneSession.S.AvailableInputs ?? Array.Empty<AVAudioSessionPortDescription>(); } catch { return Array.Empty<AVAudioSessionPortDescription>(); } }
        public IReadOnlyList<DeviceInfo> Microphones() => Distinct(Inputs().Select(PhoneSession.Name).Prepend(PhoneSession.Own));
        public IReadOnlyList<DeviceInfo> Speakers() => Distinct(new[] { PhoneSession.Loud, PhoneSession.Ear }.Concat(Inputs().Select(PhoneSession.Name).Where(n => n != PhoneSession.Own)));
        public IAudioInput OpenMicrophone(string? id) => new Mic(id ?? "");
        /// <summary>For voice messages. In a call it listens along; without one it is the plain microphone.</summary>
        public IAudioInput OpenRecorder(string? id) => new Mic(id ?? "");
        public IAudioOutput OpenSpeaker(string? id) => new Speaker(id ?? "");
        public IAudioInput OpenSystemSound() => throw new NotSupportedException("an iPhone doesn't share the sound of other apps.");
        public bool SystemSoundExcludesSelf => true;

        private sealed class Mic(string id) : IAudioInput
        {
            public event Action<ReadOnlyMemory<float>, int, int>? Samples; public event Action<string>? Failed;
            public void Start() { if (!MainActivity.Has(Permit.Mic)) throw new InvalidOperationException("allow the microphone for this app in the iPhone's settings."); Unit.Add(this, id); }
            internal void Got(ReadOnlyMemory<float> m) => Samples?.Invoke(m, 1, 48000);
            internal void Broke(string why) => Failed?.Invoke(why);
            public void Dispose() => Unit.Remove(this);
        }
        private sealed class Speaker(string id) : IAudioOutput
        {
            public event Action<string>? Failed;
            public void Start(Func<float[], int> pull) => Unit.Open(this, id, pull);
            internal void Broke(string why) => Failed?.Invoke(why);
            public void Dispose() => Unit.Close(this);
        }

        /// <summary>The one unit all of them share. It starts again whenever somebody comes or goes, and when iOS takes the sound away and gives it back.</summary>
        private static unsafe class Unit
        {
            private static readonly object Gate = new(); private static readonly List<Mic> Mics = new(); private static Speaker? _speaker; private static Func<float[], int>? _pull; private static string _out = "", _in = "";
            private static AudioUnit.AudioUnit? _u; private static bool _watching; private static int _turn;
            // iOS's own sound thread must never wait, so it only puts samples into and takes them out of these
            private static readonly Ring Heard = new(48000), Said = new(48000); private static readonly SemaphoreSlim HeardMore = new(0), SaidLess = new(0);
            private static IntPtr _buf; private const int Most = 4096; private static AudioBuffers? _list;

            public static void Add(Mic m, string id) { lock (Gate) { Mics.Add(m); _in = id; try { Again(); } catch { Mics.Remove(m); if (Mics.Count > 0 || _speaker != null) try { Again(); } catch { } throw; } } }
            public static void Remove(Mic m) { lock (Gate) if (Mics.Remove(m)) Quietly(); }
            public static void Open(Speaker s, string id, Func<float[], int> pull) { lock (Gate) { _speaker = s; _pull = pull; _out = id; try { Again(); } catch { _speaker = null; _pull = null; throw; } } }
            public static void Close(Speaker s) { lock (Gate) if (_speaker == s) { _speaker = null; _pull = null; Quietly(); } }
            private static void Quietly() { try { Again(); } catch (Exception e) { Broken(e.Message); } }
            private static void Broken(string why) { var m = Mics.ToArray(); var s = _speaker; Task.Run(() => { foreach (var x in m) x.Broke(why); s?.Broke(why); }); }

            private static void Halt()
            {
                _turn++; var u = _u; _u = null; if (u == null) return; try { u.Stop(); u.Uninitialize(); } catch { } u.Dispose(); Heard.Clear(); Said.Clear(); HeardMore.Release(); SaidLess.Release();
            }
            private static void Again()
            {
                Halt(); bool speak = _speaker != null, listen = Mics.Count > 0; if (!speak && !listen) { PhoneSession.Done(); return; }
                Watch(); PhoneSession.ForCall(speak, listen, _out, _in);
                // talking and listening at once: the unit with the echo remover. Only one of them: the plain one
                var d = AudioComponentDescription.CreateOutput(speak && listen ? AudioTypeOutput.VoiceProcessingIO : AudioTypeOutput.Remote);
                var c = AudioComponent.FindNextComponent(null, ref d) ?? throw new InvalidOperationException("no sound unit"); var u = new AudioUnit.AudioUnit(c);
                void Ok(AudioUnitStatus s, string what) { if (s == AudioUnitStatus.OK) return; u.Dispose(); throw new InvalidOperationException(what + " (" + s + ")"); }
                var f = WasapiOut.Pcm(48000, 1, true);
                Ok(u.SetEnableIO(listen, AudioUnitScopeType.Input, 1), "microphone"); Ok(u.SetEnableIO(speak, AudioUnitScopeType.Output, 0), "speaker"); Ok(u.SetMaximumFramesPerSlice(Most, AudioUnitScopeType.Global, 0), "size");
                if (speak) { Ok(u.SetFormat(f, AudioUnitScopeType.Input, 0), "speaker format"); Ok(u.SetRenderCallback(Say, AudioUnitScopeType.Input, 0), "speaker"); }
                if (listen) { Ok(u.SetFormat(f, AudioUnitScopeType.Output, 1), "microphone format"); Ok(u.SetInputCallback(Hear, AudioUnitScopeType.Global, 0), "microphone"); if (_buf == 0) { _buf = Marshal.AllocHGlobal(Most * 4); _list = new AudioBuffers(1); } }
                if (speak && listen) Louder(u);
                var turn = _turn; Said.Clear(); Heard.Clear();
                if (speak) new Thread(() => Fill(turn)) { IsBackground = true, Name = "speaker", Priority = ThreadPriority.Highest }.Start();
                if (listen) new Thread(() => Give(turn)) { IsBackground = true, Name = "microphone", Priority = ThreadPriority.Highest }.Start();
                _u = u; var r = u.Initialize(); if (r == AudioUnitStatus.OK) r = u.Start(); if (r != AudioUnitStatus.OK) { Halt(); throw new InvalidOperationException("the sound didn't start (" + r + ")"); }
            }

            // ---------- on iOS's sound thread ----------
            private static AudioUnitStatus Say(AudioUnitRenderActionFlags flags, AudioTimeStamp t, uint bus, uint n, AudioBuffers data)
            {
                var to = new Span<float>((void*)data[0].Data, (int)n); var got = Said.Take(to); if (got < to.Length) to[got..].Clear(); SaidLess.Release(); return AudioUnitStatus.OK;
            }
            private static AudioUnitStatus Hear(AudioUnitRenderActionFlags flags, AudioTimeStamp t, uint bus, uint n, AudioUnit.AudioUnit u)
            {
                if (_list is not { } l || n > Most) return AudioUnitStatus.OK; l[0] = new AudioBuffer { NumberChannels = 1, DataByteSize = (int)n * 4, Data = _buf };
                var s = u.Render(ref flags, t, bus, n, l); if (s == AudioUnitStatus.OK) { Heard.Put(new ReadOnlySpan<float>((void*)_buf, (int)n)); HeardMore.Release(); } return s;
            }
            // ---------- on threads of our own ----------
            private static void Fill(int turn)
            {
                var b = new float[OpusEncoder.FrameSize];
                try { while (turn == _turn && _pull is { } pull) { if (Said.Count >= b.Length * 2) { SaidLess.Wait(20); continue; } pull(b); if (turn == _turn) Said.Put(b); } }
                catch (Exception e) { if (turn == _turn) Broken(e.Message); }
            }
            private static void Give(int turn)
            {
                try
                {
                    while (turn == _turn)
                    {
                        if (Heard.Count < 960) { HeardMore.Wait(50); continue; } var b = new float[960]; Heard.Take(b); if (turn != _turn) return;
                        Mic[] l; lock (Gate) l = Mics.ToArray(); foreach (var m in l) m.Got(b);
                    }
                }
                catch (Exception e) { if (turn == _turn) Broken(e.Message); }
            }

            // ---------- when iOS changes something ----------
            private static void Watch()
            {
                if (_watching) return; _watching = true; var c = NSNotificationCenter.DefaultCenter;
                c.AddObserver(AVAudioSession.InterruptionNotification, n =>
                { // an ordinary phone call, or Siri
                    var began = new AVAudioSessionInterruptionEventArgs(n).InterruptionType == AVAudioSessionInterruptionType.Began; Log.Voice("sound " + (began ? "taken by iOS" : "given back")); if (!began) Restart(300);
                });
                c.AddObserver(AVAudioSession.MediaServicesWereResetNotification, _ => Restart(300));
                c.AddObserver(AVAudioSession.RouteChangeNotification, _ => { if (PhoneSession.Taken()) Restart(150); });
                c.AddObserver(UIKit.UIApplication.DidBecomeActiveNotification, _ => { AudioUnit.AudioUnit? u; lock (Gate) u = _u; if (u is { IsPlaying: false }) Restart(0); }); // not every phone call says when it is over
            }
            private static void Restart(int ms) => Task.Delay(ms).ContinueWith(_ => { lock (Gate) if (_u != null || _speaker != null || Mics.Count > 0) Quietly(); });

            // iOS makes every other sound of the app very quiet in a call (videos, the soundboard). From iOS 17 on it can be told not to.
            [DllImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")] private static extern int AudioUnitSetProperty(IntPtr unit, uint id, uint scope, uint element, void* data, uint size);
            private static void Louder(AudioUnit.AudioUnit u) { if (!OperatingSystem.IsIOSVersionAtLeast(17)) return; var v = stackalloc uint[2]; v[0] = 0; v[1] = 10; try { AudioUnitSetProperty(u.Handle, 2108, 0, 0, v, 8); } catch (Exception e) { Log.Voice("ducking: " + e.Message); } }
        }

        /// <summary>Samples on their way between two threads.</summary>
        private sealed class Ring(int size)
        {
            private readonly float[] _b = new float[size]; private int _at, _n; private readonly object _g = new();
            public int Count { get { lock (_g) return _n; } }
            public void Clear() { lock (_g) _n = 0; }
            public void Put(ReadOnlySpan<float> s)
            {
                lock (_g)
                {
                    if (_n + s.Length > size) { var over = _n + s.Length - size; _at = (_at + over) % size; _n -= over; } // nobody takes them: the oldest go
                    var w = (_at + _n) % size; var a = Math.Min(s.Length, size - w); s[..a].CopyTo(_b.AsSpan(w)); s[a..].CopyTo(_b); _n += s.Length;
                }
            }
            public int Take(Span<float> s) { lock (_g) { var n = Math.Min(s.Length, _n); var a = Math.Min(n, size - _at); _b.AsSpan(_at, a).CopyTo(s); _b.AsSpan(0, n - a).CopyTo(s[a..]); _at = (_at + n) % size; _n -= n; return n; } }
        }
    }
}
