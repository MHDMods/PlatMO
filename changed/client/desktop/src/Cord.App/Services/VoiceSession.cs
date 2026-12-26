using System.Runtime.InteropServices;
using Avalonia.Threading;
using Cord.App.Ui;
using Cord.Client;
using Cord.Media;
using Cord.Media.Audio;
using Cord.Media.Video;

namespace Cord.App;

/// <summary>
/// Your part in a voice channel: microphone and speakers (native WASAPI), mute/deafen, push to talk,
/// camera and screen share, and the pictures and speaking indicators coming from others.
/// </summary>
public sealed class VoiceSession : IDisposable
{
    public static bool FakeMedia => Environment.GetEnvironmentVariable("CORD_FAKEMEDIA") == "1";
    public IAudioSystem? Audio { get; }
    public VoiceEngine Engine { get; }
    private readonly CordClient _c;

    public int? Channel { get; private set; }
    /// <summary>When this call started (for the call timer).</summary>
    public DateTime Since { get; private set; } = DateTime.UtcNow;
    public bool Muted { get; private set; } = Settings.P.JoinMuted;
    public bool Deafened { get; private set; }
    public VoicePerms Perms { get; private set; } = new(true, true, false, 64);
    public VideoSender? Camera { get; private set; }
    public VideoSender? Screen { get; private set; }
    public HashSet<int> Speaking { get; } = new();
    /// <summary>Other people's screen shares you chose to watch. The server sends nothing for a share until you press Watch Stream.</summary>
    public HashSet<int> Watching { get; } = new();
    private volatile int _camCap = int.MaxValue, _screenCap = int.MaxValue; // what the people watching can take
    /// <summary>Newest picture per (person, 2 camera / 3 screen), whether it came as H.264 or JPEG.</summary>
    public Dictionary<(int uid, byte kind), Picture> Frames { get; } = new();
    /// <summary>H.264 decoders per (person, 5 camera / 6 screen).</summary>
    private readonly Dictionary<(int uid, byte kind), VideoReceiver> _receivers = new();

    /// <summary>Anything about the call changed (UI thread).</summary>
    public event Action? Changed;
    public event Action<int, byte>? FrameArrived;   // UI thread, throttled per tile by the UI
    public event Action<int, bool>? SpeakingChanged; // UI thread
    private Timer? _ptt;
    private bool _confirmed;
    private long _pttReleaseAt;

    public VoiceSession(CordClient c)
    {
        _c = c;
#if PHONE
        Audio = FakeMedia ? new FakeAudio() : new PhoneAudio();
#else
        Audio = FakeMedia ? new FakeAudio() : OperatingSystem.IsWindows() ? new Cord.Media.Windows.WindowsAudio() : null;
#endif
        Engine = new VoiceEngine(Audio, Settings.P.Voice) { Me = c.Me };
        Engine.Send = (k, d) => { if (Channel != null) _c.Connection.SendMedia(k, d); };
        Engine.Speaking += (u, on) => Dispatcher.UIThread.Post(() =>
        {
            if (on ? Speaking.Add(u) : Speaking.Remove(u)) SpeakingChanged?.Invoke(u, on);
        });
        Engine.DeviceError += e => { Log.Voice(e); Toasts.Show(e, true); };
        c.Media += OnMedia;
        c.VoiceJoined += OnJoined;
        c.VoicePermsChanged += OnPerms;
        c.VoiceKicked += () => { Toasts.Show("You were disconnected from voice."); Stop(false); };
        c.ControlRequested += u => { if (Screen == null || !Controllable || _controller == u) { if (_controller != u) _c.AnswerControl(u, false); return; } ControlAsked?.Invoke(u); };
        c.ControlAnswered += (u, ok) =>
        {
            if (ok) { Controlling = u; Toasts.Show($"{_c.UserOf(u).Shown} let you control their screen. " + (Sys.Phone ? "" : "Click it to start, and use ") + $"{(Sys.Phone ? "Press " : "")}Release to stop."); }
            else Toasts.Show($"{_c.UserOf(u).Shown} said no to control.");
            Changed?.Invoke();
        };
        c.ControlEnded += u =>
        {
            if (_controller == u) { StopBeingControlled(); Toasts.Show($"{_c.UserOf(u).Shown} stopped controlling your screen."); }
            if (Controlling == u) { _held.Clear(); Controlling = 0; Toasts.Show($"Control of {_c.UserOf(u).Shown}'s screen ended."); }
            Changed?.Invoke();
        };
        c.VideoCapped += (k, kbps) => { if (k == 5) _camCap = kbps; else if (k == 6) _screenCap = kbps; };
        c.KeyframeRequested += k => { if (k == 5) Camera?.RequestKeyframe(); else if (k == 6) Screen?.RequestKeyframe(); };
        c.VoiceChanged += cid =>
        {
            if (cid != Channel) return;
            var room = c.VoiceStates.GetValueOrDefault(cid);
            if (room == null || !room.ContainsKey(c.Me)) { if (_confirmed) Stop(false); Changed?.Invoke(); return; } // moved or disconnected by a moderator
            _confirmed = true;
            var now = room.Keys.Where(u => u != c.Me).ToHashSet();
            if (now.Except(_peers).Any(u => !c.Blocked.Contains(u))) Sounds.Effect("other_join");
            else if (_peers.Except(now).Any(u => !c.Blocked.Contains(u))) Sounds.Effect("other_leave");
            foreach (var u in now.Intersect(_peers)) if (room[u].Screen && !_sharing.Contains(u) && !c.Blocked.Contains(u)) Sounds.Effect("stream");
            _sharing = now.Where(u => room[u].Screen).ToHashSet();
            Watching.IntersectWith(_sharing); // a share that ended is no longer watched
            _peers = now;
            Engine.PrioritySpeakers = room.Where(kv => kv.Value.Priority).Select(kv => kv.Key).ToHashSet();
            foreach (var key in Frames.Keys.Where(k => !room.TryGetValue(k.uid, out var st) || (k.kind == 2 ? !st.Camera : !st.Screen)).ToList()) Frames.Remove(key);
            lock (_receivers)
                foreach (var key in _receivers.Keys.Where(k => !room.TryGetValue(k.uid, out var st) || (k.kind == 5 ? !st.Camera : !st.Screen)).ToList())
                { _receivers[key].Dispose(); _receivers.Remove(key); }
            foreach (var u in Speaking.Where(u => !room.ContainsKey(u)).ToList()) { Speaking.Remove(u); Engine.Remove(u); }
            Changed?.Invoke();
        };
        c.Ready += () => { if (Channel is int ch) { _confirmed = false; Watching.Clear(); Log.Voice("reconnected, rejoining " + ch); c.JoinVoice(ch, Muted, Deafened); } };
    }

    // ---------- joining ----------
#if PHONE
    private bool _asked;
#endif
    public void Join(int cid)
    {
        if (_c.Voice == null) { Toasts.Show("Voice is turned off on this server.", true); return; }
        if (Channel == cid) return;
#if PHONE
        if (!_asked && !MainActivity.Has(Permit.Mic)) { _asked = true; MainActivity.Ask(Permit.Mic).ContinueWith(_ => Dispatcher.UIThread.Post(() => Join(cid))); return; } // asked once; without it you can still listen
#endif
        if (Channel != null) Stop(true);
        Engine.Me = _c.Me;
        Channel = cid; _confirmed = false; Since = DateTime.UtcNow;
        Log.Voice($"join {cid}");
        _c.JoinVoice(cid, Muted, Deafened);
        Changed?.Invoke();
    }

    private void OnJoined(int cid, int[] peers, VoicePerms p)
    {
        if (cid != Channel) return;
        Perms = p;
        if (p.ServerDeafened) { Muted = Deafened = true; Toasts.Show("A moderator deafened you."); }
        Engine.CanSpeak = p.Speak; Engine.Bitrate = Math.Clamp(p.Bitrate, 8, 128); Engine.ForcePushToTalk = p.PushToTalkOnly;
        if (p.PushToTalkOnly && Settings.P.Voice.Mode != "ptt") Toasts.Show(Sys.Phone ? "This channel needs push to talk: hold the button in the call to talk." : "This channel needs push to talk: hold " + Cord.App.Views.MainView.KeyName(Settings.P.PttKey) + " to talk.");
        Engine.Muted = Muted; Engine.Deafened = Deafened;
        if (Audio == null) Toasts.Show("Voice needs Windows: you're in the channel but can't hear or talk on this computer.", true);
        else { Testing = false; if (!Engine.HasMicrophone) Engine.StartMicrophone(Settings.P.InputDevice); Engine.StartSpeaker(Settings.P.OutputDevice); }
        StartPtt();
        _ = OpenH264.EnsureAsync(m => Dispatcher.UIThread.Post(() => Toasts.Show(m))).ContinueWith(t => Log.Voice(t.Result ? "H.264 video ready" : "H.264 unavailable, using pictures: " + OpenH264.Problem));
        if (Camera != null || Screen != null) // rejoined after the connection dropped: the server doesn't know they are still on
        { _c.SetVoiceState(Muted, Deafened, Camera != null, Screen != null, Controllable); Camera?.RequestKeyframe(); Screen?.RequestKeyframe(); }
        _peers = peers.ToHashSet(); Sounds.Effect("join");
        Log.Voice($"joined {cid} with {peers.Length} others, speak={p.Speak} video={p.Video} {p.Bitrate} kbps");
        Changed?.Invoke();
    }

    private void OnPerms(VoicePerms p)
    {
        Engine.CanSpeak = p.Speak; Engine.Bitrate = Math.Clamp(p.Bitrate, 8, 128);
        if (p.PushToTalkOnly && !Engine.ForcePushToTalk && Settings.P.Voice.Mode != "ptt") Toasts.Show("This channel now needs push to talk.");
        Engine.ForcePushToTalk = p.PushToTalkOnly;
        var wasSd = Perms.ServerDeafened;
        Perms = p;
        if (p.ServerDeafened && !wasSd) { Toasts.Show("A moderator deafened you."); Muted = Deafened = true; Sounds.Stop(); Engine.Muted = Engine.Deafened = true; }
        else if (!p.ServerDeafened && wasSd) { Toasts.Show("A moderator undeafened you."); Deafened = false; Engine.Deafened = false; }
        else if (p.ServerMuted) Toasts.Show("A moderator muted you.");
        if (!p.Video) { StopCamera(); StopScreen(); }
        if (p.ServerDeafened != wasSd) Sync(); // others see it right away too
        Changed?.Invoke();
    }

    public void Leave() => Stop(true);

    // ---------- remote control ----------
    /// <summary>You're sharing a whole screen from this app, so others may ask to control it.</summary>
    public bool Controllable { get; private set; }
    private (int X, int Y, int W, int H) _controlRect;
    private volatile int _controller;
    private IInputSink? _sink;
    /// <summary>The person you let control your screen (0 = nobody).</summary>
    public int Controller => _controller;
    /// <summary>With fake media (tests, Linux): what a controller would have done, instead of moving the real mouse.</summary>
    public RecordingInput? TestInput { get; private set; }
    /// <summary>The person whose screen you control (0 = nobody).</summary>
    public int Controlling { get; private set; }
    /// <summary>Someone asked to control your screen: the UI asks you, then calls AllowControl or DenyControl.</summary>
    public event Action<int>? ControlAsked;
    private readonly HashSet<(byte, int)> _held = new();

    public void AllowControl(int viewer)
    {
        if (Screen == null || !Controllable) return;
        if (_controller != viewer) TakeBackControl();
#if PHONE
        if (PhoneTouch.One is { } touch) _sink = touch;
        else
#else
        if (OperatingSystem.IsWindows() && !FakeMedia) _sink = new Cord.Media.Windows.InputInjector(_controlRect.X, _controlRect.Y, _controlRect.W, _controlRect.H);
        else
#endif
        _sink = TestInput = new RecordingInput();
        _controller = viewer;
        _c.AnswerControl(viewer, true);
        Log.Voice($"{viewer} may control the shared screen");
        Changed?.Invoke();
    }
#if PHONE
    /// <summary>The service that can touch this phone was turned on or off, or the choice changed.</summary>
    public void PhoneControl()
    {
        var on = Settings.P.PhoneControl && PhoneTouch.Ready; if (Screen == null || on == Controllable) return;
        if (!on) TakeBackControl(); Controllable = on; Sync();
    }
#endif
    public void DenyControl(int viewer) => _c.AnswerControl(viewer, false);
    /// <summary>Take your screen back from whoever controls it.</summary>
    public void TakeBackControl() { var u = _controller; if (u == 0) return; StopBeingControlled(); _c.EndControl(u); Changed?.Invoke(); }
    private void StopBeingControlled() { _controller = 0; try { _sink?.ReleaseAll(); } catch { } _sink = null; }

    public void RequestControl(int sharer) { _c.RequestControl(sharer); Toasts.Show($"Asked {_c.UserOf(sharer).Shown} to let you control their screen."); }
    public void ReleaseControl()
    {
        var u = Controlling; if (u == 0) return;
        foreach (var (t, v) in _held.ToList()) SendControl(t == RemoteInput.KeyDown ? new RemoteInput(RemoteInput.KeyUp, v, 0, 0) : new RemoteInput(RemoteInput.Up, 0, 0, v)); // nothing stays pressed
        Controlling = 0; _c.EndControl(u); Changed?.Invoke();
    }
    /// <summary>This person's shared screen is a phone's.</summary>
    public bool OnPhone(int uid) => Channel is int ch && _c.VoiceStates.TryGetValue(ch, out var room) && room.TryGetValue(uid, out var st) && st.Phone;
    /// <summary>Presses one key: 0x1B is Back on a phone, 0x5B Home, 0x5D the open apps.</summary>
    public void PressKey(int vk) { SendControl(new RemoteInput(RemoteInput.KeyDown, vk, 0, 0)); SendControl(new RemoteInput(RemoteInput.KeyUp, vk, 0, 0)); }
    /// <summary>Send one mouse or keyboard event to the screen you control.</summary>
    public void SendControl(RemoteInput e)
    {
        if (Controlling == 0) return;
        if (e.Type == RemoteInput.KeyDown) _held.Add((RemoteInput.KeyDown, e.A)); else if (e.Type == RemoteInput.KeyUp) _held.Remove((RemoteInput.KeyDown, e.A));
        else if (e.Type == RemoteInput.Down) _held.Add((RemoteInput.Down, e.C)); else if (e.Type == RemoteInput.Up) _held.Remove((RemoteInput.Down, e.C));
        var b = e.Encode(Controlling); _c.Connection.SendMedia(7, b);
    }

    /// <summary>Start or stop watching someone's screen share.</summary>
    public void Watch(int uid, bool on)
    {
        if (Channel == null || uid == _c.Me || (on ? !Watching.Add(uid) : !Watching.Remove(uid))) return;
        _c.WatchScreen(uid, on);
        if (!on)
        {
            Frames.Remove((uid, 3));
            lock (_receivers) if (_receivers.Remove((uid, 6), out var r)) r.Dispose(); // the next watch starts clean from a keyframe
        }
        Changed?.Invoke();
    }

    private void Stop(bool tell)
    {
        if (Channel == null) return;
        Log.Voice("leave " + Channel);
        if (tell) _c.LeaveVoice();
        Channel = null; _peers.Clear();
        Sounds.Effect("leave"); Sounds.Stop();
        StopCamera(false); StopScreen(false);
        Engine.StopMicrophone(); Engine.StopSpeaker(); Engine.Clear();
        _ptt?.Dispose(); _ptt = null;
        Frames.Clear(); Speaking.Clear(); Watching.Clear(); _held.Clear(); Controlling = 0;
        lock (_receivers) { foreach (var r in _receivers.Values) r.Dispose(); _receivers.Clear(); }
        Changed?.Invoke();
    }

    // ---------- buttons ----------
    /// <summary>The picture on the mute and deafen buttons: in a circle when a moderator (or the owner's panel) did it.</summary>
    public string MicIcon => ModMuted ? "mic-ban" : MicOff ? "mic-off" : "mic";
    public string DeafIcon => !Deafened ? "headphones" : Channel != null && Perms.ServerDeafened ? "headphones-ban" : "headphones-off";
    public bool ModMuted => Channel != null && Perms.ServerMuted;
    public bool MicOff => Muted || Deafened || ModMuted; // deafened means muted too
    public string MicTip => ModMuted ? "Muted by a moderator" : Muted ? "Unmute" : "Mute";
    public string DeafTip => Channel != null && Perms.ServerDeafened ? "Deafened by a moderator" : Deafened ? "Undeafen" : "Deafen";
    public void ToggleMute()
    {
        if (ModMuted) { Toasts.Show("A moderator muted you."); return; }
        if (!Perms.Speak && Muted && Channel != null) { Toasts.Show("You can't speak in this channel."); return; }
        Muted = !Muted; if (!Muted) Deafened = false;
        Sounds.Effect(Muted ? "mute" : "unmute");
        Sync();
    }
    public void NotifyChanged() => Changed?.Invoke();
    public void ToggleDeafen() { if (Perms.ServerDeafened && Channel != null) { Toasts.Show("A moderator deafened you."); return; } Deafened = !Deafened; if (Deafened) Sounds.Stop(); Sounds.Effect(Deafened ? "deafen" : "undeafen"); Sync(); }
    private HashSet<int> _sharing = new(), _peers = new();
    private bool? _sCam, _sScr;
    private void Sync()
    {
        Engine.Muted = Muted; Engine.Deafened = Deafened;
        if (Channel != null)
        { // sounds for your own camera and screen share
            bool cam = Camera != null, scr = Screen != null;
            if (_sCam is bool pc && pc != cam) Sounds.Effect(cam ? "cam_on" : "cam_off");
            if (_sScr is bool ps && ps != scr) Sounds.Effect(scr ? "share_on" : "share_off");
            _sCam = cam; _sScr = scr;
        }
        else { _sCam = null; _sScr = null; }
        if (Channel != null) _c.SetVoiceState(Muted, Deafened, Camera != null, Screen != null, Controllable);
        Changed?.Invoke();
    }

    public async void ToggleCamera()
    {
        if (Camera != null) { StopCamera(); return; }
        if (Channel == null) return;
        if (!Perms.Video) { Toasts.Show("You don't have permission to use video here."); return; }
        try
        {
            await OpenH264.EnsureAsync(m => Dispatcher.UIThread.Post(() => Toasts.Show(m)));
            if (Camera != null || Channel == null) return;
            IVideoSource src = FakeMedia ? new TestPattern("Camera", 640, 480) : await Cord.Media.Video.Camera.Open(Settings.P.CameraDevice, Settings.P.CameraHeight);
            var v = _c.Voice!;
            _camCap = int.MaxValue; Camera = new VideoSender(src, VideoSender.KindCamera, Settings.P.CameraHeight, 24, v.CameraKbps, (k, d) => { if (Channel != null) _c.Connection.SendMedia(k, d); }, () => _c.Connection.VideoBacklog, room: () => Math.Min(_camCap, Screen == null ? _c.Connection.Pace.Kbps : _c.Connection.Pace.Kbps / 4));
            var cam = Camera; cam.Preview += j => { if (Camera == cam) Show(_c.Me, 2, j); };
            Log.Voice("camera " + (Camera.UsesH264 ? "H.264" : "JPEG pictures"));
            Camera.Failed += e => Toasts.Show("Camera: " + e, true);
            Sync();
        }
        catch (Exception e) { Toasts.Show("Couldn't start the camera: " + e.Message, true); Log.Voice("camera: " + e); }
    }
#if PHONE
    /// <summary>From the front camera to the back one, or the other way round.</summary>
    public void TurnCamera() { if (Camera == null) return; var id = Cord.Media.Video.Camera.Other(Settings.P.CameraDevice); if (id == "") return; Settings.Update(p => p.CameraDevice = id); StopCamera(false); ToggleCamera(); }
#endif
    private void StopCamera(bool sync = true) { var c = Camera; Camera = null; c?.Dispose(); Frames.Remove((_c.Me, 2)); if (sync) Sync(); }

    public void StartScreen(IVideoSource src, bool sound)
    {
        StopScreen(false);
        if (Channel == null) return;
        if (!Perms.Video) { Toasts.Show("You don't have permission to stream here."); return; }
        var v = _c.Voice!;
        var limit = v.ScreenHeight > 0 ? v.ScreenHeight : 1440;
        var height = Settings.P.ScreenHeight <= 0 ? limit : Math.Min(Settings.P.ScreenHeight, limit);
        var fps = Math.Clamp(Settings.P.ScreenFps, 1, v.ScreenFps > 0 ? v.ScreenFps : 60);
#if PHONE
        Controllable = Settings.P.PhoneControl && PhoneTouch.Ready;
        height = 4320; // the phone's screen already comes in the chosen size (its short side counts, so an upright phone stays readable)
#endif
        // a whole monitor shared from Windows can be controlled by someone you allow (never a single window)
#if !PHONE
        Controllable = false;
        if (OperatingSystem.IsWindows() && src is Cord.Media.Windows.ScreenCapture.Source { Target: { IsWindow: false } t }) { Controllable = true; _controlRect = (t.X, t.Y, t.Width, t.Height); }
        else
#endif
        if (FakeMedia && src is TestPattern && src.Name == "Test pattern") Controllable = true;
        _screenCap = int.MaxValue; Screen = new VideoSender(src, VideoSender.KindScreen, height, fps, v.ScreenKbps, (k, d) => { if (Channel != null) _c.Connection.SendMedia(k, d); }, () => _c.Connection.VideoBacklog, room: () => Math.Min(_screenCap, Camera == null ? _c.Connection.Pace.Kbps : _c.Connection.Pace.Kbps * 3 / 4));
#if !PHONE // on a phone the picture would show itself inside itself, and drawing that all the time makes everything slow
        var scr = Screen; scr.Preview += j => { if (Screen == scr) Show(_c.Me, 3, j); };
#endif
        Screen.Failed += e => Dispatcher.UIThread.Post(() => { Toasts.Show(e, true); StopScreen(); });
        if (sound) Engine.StartScreenAudio();
        Log.Voice($"screen share {src.Name} {height}p {fps} fps, sound={sound}, {(Screen.UsesH264 ? "H.264" : "JPEG pictures")}");
        Sync();
    }
    public void StopScreen(bool sync = true) { StopBeingControlled(); Controllable = false; var s = Screen; Screen = null; s?.Dispose(); Engine.StopScreenAudio(); Frames.Remove((_c.Me, 3)); if (sync) Sync(); }

    // ---------- incoming ----------
    private readonly Dictionary<(int, byte), long> _lastUi = new();
    private void OnMedia(byte kind, int uid, ReadOnlyMemory<byte> data)
    {
        if (Channel == null) return;
        if (kind is VoiceEngine.KindMic or VoiceEngine.KindScreenAudio) { Engine.Receive(kind, uid, data.Span); return; }
        if (kind == 7) { if (uid == _controller && _controller != 0 && Screen != null && RemoteInput.Parse(data.Span) is { } ev) try { _sink?.Apply(ev); if (FakeMedia) Log.Voice("control input " + ev); } catch { } return; } // remote control input
        if (kind is 5 or 6) { Receiver(uid, kind).Push(data.ToArray()); return; }
        if (kind is not (VideoSender.KindCamera or VideoSender.KindScreen)) return;
        Show(uid, kind, Picture.FromJpeg(data.ToArray()));
    }

    // Pictures go to the UI thread at most one at a time per tile: if the UI is busy, the newest replaces the waiting one.
    private readonly Dictionary<(int, byte), Picture> _waiting = new();
    private void Show(int uid, byte kind, Picture p)
    {
        bool post;
        lock (_waiting) { post = !_waiting.ContainsKey((uid, kind)); _waiting[(uid, kind)] = p; }
        if (!post) return;
        Dispatcher.UIThread.Post(() =>
        {
            Picture? pic;
            lock (_waiting) { _waiting.Remove((uid, kind), out pic); }
            if (Channel == null || pic == null) return;
            if (uid == _c.Me && (kind == 2 ? Camera == null : Screen == null)) return; // your own camera or share just stopped
            if (uid != _c.Me && kind == 3 && !Watching.Contains(uid)) return; // a late picture from a share you stopped watching
            Frames[(uid, kind)] = pic;
            FrameArrived?.Invoke(uid, kind);
        }, DispatcherPriority.Render);
    }

    private VideoReceiver Receiver(int uid, byte kind)
    {
        lock (_receivers)
        {
            if (_receivers.TryGetValue((uid, kind), out var r)) return r;
            r = new VideoReceiver($"{uid}:{kind}");
            var ui = (byte)(kind - 3); // shown in the same tiles as pictures: 5 camera -> 2, 6 screen -> 3
            r.Decoded += p => Show(uid, ui, p);
            r.NeedKeyframe += () => _c.RequestKeyframe(uid, kind);
            r.Unsupported += codec => Dispatcher.UIThread.Post(() => Toasts.Show($"{_c.Users.GetValueOrDefault(uid)?.Name ?? "Someone"} is sending {codec} video, which this app can't play.", true));
            if (!OpenH264.Available) _ = OpenH264.EnsureAsync();
            _receivers[(uid, kind)] = r;
            return r;
        }
    }

    // ---------- push to talk (works while other apps are focused) ----------
    private void StartPtt()
    {
        _ptt?.Dispose();
        if (!OperatingSystem.IsWindows() || Audio == null) return;
        _ptt = new Timer(_ =>
        {
            if (Settings.P.Voice.Mode != "ptt" && !Engine.ForcePushToTalk) { Engine.PushToTalkHeld = false; return; }
            var down = (GetAsyncKeyState(Settings.P.PttKey) & 0x8000) != 0;
            var now = Environment.TickCount64;
            if (down) { _pttReleaseAt = now + Settings.P.PttReleaseDelay; Engine.PushToTalkHeld = true; }
            else if (now >= _pttReleaseAt) Engine.PushToTalkHeld = false;
        }, null, 0, 15);
    }
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    // ---------- mic test (settings) ----------
    public bool Testing { get; private set; }
    public void StartTest()
    {
        if (Channel != null) return; // the call already uses the mic
        Testing = true;
        Engine.StartMicrophone(Settings.P.InputDevice);
    }
    public void StopTest() { if (!Testing) return; Testing = false; if (Channel == null && !Engine.Monitor) Engine.StopMicrophone(); }

    /// <summary>notes5.1: hear yourself with the voice changer (settings and the call's voice changer menu).</summary>
    public void StartMonitor()
    {
        Engine.Monitor = true;
        if (Channel != null) return; // the call already has the mic and the speakers
        if (!Engine.HasMicrophone) Engine.StartMicrophone(Settings.P.InputDevice);
        Engine.StartSpeaker(Settings.P.OutputDevice);
    }
    public void StopMonitor()
    {
        if (!Engine.Monitor) return;
        Engine.Monitor = false;
        if (Channel != null) return;
        if (!Testing) Engine.StopMicrophone();
        Engine.StopSpeaker();
    }

    /// <summary>Restart devices after a change in settings.</summary>
    public void DevicesChanged()
    {
        if (Channel != null) { Engine.StartMicrophone(Settings.P.InputDevice); Engine.StartSpeaker(Settings.P.OutputDevice); }
        else if (Testing) Engine.StartMicrophone(Settings.P.InputDevice);
    }

    public void Dispose()
    {
        Stop(true);
        _c.Media -= OnMedia;
        Engine.Dispose();
    }
}
