using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Cord.App.Ui;
using Cord.Client;
using Cord.Media.Audio;
using SkiaSharp;
using static Cord.App.Ui.K;
using static Cord.App.Ui.SettingsShell;

namespace Cord.App.Views;

public sealed partial class MainView
{
    private SettingsShell? _userSettings;

    public void OpenUserSettings() => OpenUserSettings(null);

    public void OpenUserSettings(string? start)
    {
        if (_userSettings is { Layer.IsOpen: true }) return;
        var pages = new List<SPage>
        {
            new("User Settings", "My Account", AccountPage, Key: "account", Keywords: "username email server address delete disable"),
            new("User Settings", "Profiles", ProfilesPage, Key: "Profiles", Keywords: "avatar banner display name pronouns bio about accent colour gradient name font per-server nickname"),
            new("User Settings", "Password and Security", SecurityPage, Key: "security", OnShow: () => C.LoadSessions(), Keywords: "password two-factor 2fa authenticator backup codes sessions devices sign out"),
            new("User Settings", "Account Status", StatusPage, Key: "status", OnShow: () => C.LoadAccountStatus(), Keywords: "bans timeouts restrictions standing"),
            new("User Settings", "Data & Privacy", PrivacyPage, Key: "privacy", Keywords: "direct messages dms friends export download data streamer activity playing game program hide"),
            new("User Settings", "Connections", ConnectionsPage, Key: "connections", Keywords: "github youtube twitch steam instagram links sites"),
            new("User Settings", "My Bots", BotsPage, Key: "bots", OnShow: () => C.LoadMyBots(), Keywords: "bot token slash commands program"),
            new("App Settings", "Appearance", AppearancePage, Key: "appearance", Keywords: "theme dark light ash onyx contrast custom gradient compact cozy font size spacing zoom embeds previews background waves picture video html wallpaper"),
            new("App Settings", "Accessibility", AccessibilityPage, Key: "accessibility", Keywords: "reduce motion animation saturation contrast colour blind status shapes gif"),
            new("App Settings", "Voice & Video", VoicePage, Key: "voice", Keywords: "microphone mic speakers headphones input output push to talk noise echo gain camera webcam preview screen share resolution fps 60"),
            new("App Settings", "Notifications", NotificationsPage, Key: "notifications", Keywords: "sounds badges unread typing indicator per-server mute"),
            new("App Settings", "Keybinds", KeybindsPage, Key: "keybinds", Keywords: "shortcuts keys push to talk"),
            new("App Settings", "Language & Time", LanguagePage, Key: "language", Keywords: "clock 24-hour date format"),
            new("App Settings", "System", SystemPage, Key: "system", Keywords: "startup windows tray minimize hardware acceleration"),
            new("App Settings", "Advanced", AdvancedPage, Key: "advanced", Keywords: "developer mode ids folder logs version"),
            new("", "Log Out", null, Action: async () => { if (await Dialog.Confirm("Log Out", "Are you sure you want to log out?", "Log Out")) _w.SignOut(); }, Danger: true),
        };
        if (Sys.Phone) pages.RemoveAll(p => p.Key == "keybinds");
        var shell = new SettingsShell(pages, start);
        _userSettings = shell;
        void OnMe() { if (shell.CurrentKey is "account" or "Profiles" or "privacy" or "security" or "connections" && !shell.Unsaved) shell.Refresh(); }
        void OnUser(int u) { if (u == C.Me) OnMe(); }
        C.MyProfileChanged += OnMe; C.UserChanged += OnUser;
        HookSettingsEvents(shell);
        shell.Closed += () => { C.MyProfileChanged -= OnMe; C.UserChanged -= OnUser; Voice.StopTest(); _meter?.Stop(); StopCamPreview(); };
    }

    // ---------- My Account ----------
    private Control AccountPage()
    {
        var me = C.MeUser;
        var card = new Border
        {
            Background = K.Brush("Rail"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16),
            Child = Cols("Auto,*,Auto", new Avatar(72).Person(C, C.Me).Margin(0, 0, 16, 0),
                Col(2, T(me.Shown, "h1"), T(me.Name, "muted")).With(c => c.VerticalAlignment = VerticalAlignment.Center),
                Btn("Edit User Profile", () => _userSettings?.Go(new SPage("User Settings", "Profiles", ProfilesPage, Key: "Profiles")), "primary").With(b => b.VerticalAlignment = VerticalAlignment.Center)),
        };
        var cur = _w.Server?.ToString().TrimEnd('/') ?? "";
        var def = CordApp.Config.DefaultServer;
        var rows = Col(16,
            Row2("USERNAME", me.Name, "Edit", ChangeUsername),
            Row2("EMAIL", C.MyProfile.Email.Length == 0 ? "You haven't added an email." : Settings.P.StreamerMode ? "hidden (streamer mode)" : C.MyProfile.Email, C.MyProfile.Email.Length == 0 ? "Add" : "Edit", ChangeEmail),
            Row2("SERVER ADDRESS", Settings.P.StreamerMode ? "hidden (streamer mode)" : cur, CordApp.Config.LockServer ? null : "Change", ChangeServerAddress),
            def.Length > 0 && def != cur && !CordApp.Config.LockServer
                ? Cols("*,Auto", Hint("The default server for this app is " + def + "."), Btn("Use Default", () => SwitchServer(def), "outline").With(b => b.VerticalAlignment = VerticalAlignment.Center))
                : null);
        var box = new Border { Background = K.Brush("Side"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16), Child = rows };

        return PageOf("My Account", card, box,
            Divider(8),
            T("Account Removal", "h2"),
            Hint("Disabling your account signs you out everywhere and hides you (you show as offline and nobody can DM you) until you log in again. Deleting removes your profile and servers you own for good; your messages stay, shown as from a deleted user."),
            Row(8, Btn("Disable Account", DisableAccount, "danger"), Btn("Delete Account", DeleteAccount, "danger")));
    }

    private static Control Row2(string label, string value, string? button, Action act) =>
        Cols("*,Auto", Col(2, T(label, "label"), T(value, "")), button == null ? null : Btn(button, act).With(b => b.VerticalAlignment = VerticalAlignment.Center));

    private void ChangeUsername()
    {
        var name = Input(C.MeUser.Name, "", 24);
        var pw = Input("", "", 200, password: true);
        var err = Hint(""); err.Foreground = K.Brush("Danger"); err.IsVisible = false;
        Overlay.Layer? layer = null;
        void Ok(string w) { if (w == "rename") { layer?.Close(); Toasts.Show("Username changed"); } }
        void Err(string e) { if (layer is { IsOpen: true }) { err.Text = e; err.IsVisible = true; } }
        C.Ok += Ok; C.Error += Err;
        layer = Dialog.Form("Change your username", "Enter a new username and your current password.",
            new Control[] { Field("Username", name, "Letters, numbers, dots, dashes and underscores, 2 to 24 long."), Field("Current Password", pw), err }, "Done",
            () => { err.IsVisible = false; C.ChangeUsername((name.Text ?? "").Trim(), pw.Text ?? ""); return false; });
        layer.Closed += () => { C.Ok -= Ok; C.Error -= Err; };
    }

    private void ChangePassword()
    {
        var old = Input("", "", 200, true); var n1 = Input("", "", 200, true); var n2 = Input("", "", 200, true);
        var others = new CheckBox { Content = "Also sign out my other devices", IsChecked = true };
        var err = Hint(""); err.Foreground = K.Brush("Danger"); err.IsVisible = false;
        Overlay.Layer? layer = null;
        void Ok(string w) { if (w == "passwd") { layer?.Close(); Toasts.Show("Password changed"); } }
        void Err(string e) { if (layer is { IsOpen: true }) { err.Text = e; err.IsVisible = true; } }
        C.Ok += Ok; C.Error += Err;
        layer = Dialog.Form("Update your password", "Enter your current password and a new one.",
            new Control[] { Field("Current Password", old), Field("New Password", n1, "At least 8 characters."), Field("Confirm New Password", n2), others, err }, "Done",
            () =>
            {
                err.IsVisible = true;
                if ((n1.Text ?? "").Length < 8) { err.Text = "The new password must be at least 8 characters."; return false; }
                if (n1.Text != n2.Text) { err.Text = "The new passwords don't match."; return false; }
                err.IsVisible = false;
                C.ChangePassword(old.Text ?? "", n1.Text!, others.IsChecked == true);
                return false;
            });
        layer.Closed += () => { C.Ok -= Ok; C.Error -= Err; };
    }

    private void DeleteAccount()
    {
        var pw = Input("", "", 200, true);
        Dialog.Form("Delete Account", "Are you sure? This removes your account for good and can't be undone. Enter your password to confirm.",
            new Control[] { Field("Password", pw) }, "Delete Account", () => { C.DeleteAccount(pw.Text ?? ""); return true; }, danger: true);
    }

    private async void ChangeServerAddress()
    {
        var cur = _w.Server?.ToString().TrimEnd('/') ?? "";
        var v = await Dialog.Prompt("Change server", "Connect to a different server. You'll need to log in there.", "Server address", cur, "Switch", max: 300);
        if (string.IsNullOrWhiteSpace(v)) return;
        v = v.Trim();
        if (await Api.Find(v) is { } found) v = found.ToString();
        else if (!v.Contains("://")) v = "https://" + v;
        if (!Uri.TryCreate(v, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) { Toasts.Show("That doesn't look like a server address.", true); return; }
        if (u.ToString().TrimEnd('/') == cur) return;
        _w.SignOut("Log in to " + u.Authority, newServer: u);
    }

    private async void SwitchServer(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u)) return;
        if (await Dialog.Confirm("Use the default server", $"Switch to {u.Authority}? You'll need to log in there.", "Switch", danger: false))
            _w.SignOut("Log in to " + u.Authority, newServer: u);
    }

    /// <summary>Ask for a picture file, let the user crop and zoom it (spec 2 editor), and hand back 256 px PNG/JPEG bytes. GIFs are kept as they are so they stay animated.</summary>
    public async void PickImage(Func<byte[], Task> use, bool round = true, string title = "Edit Image", int server = 0)
    {
        try
        {
            byte[] raw;
            if (TestPick() is { } testFile) raw = await File.ReadAllBytesAsync(testFile); // automated UI tests (no file dialog)
            else
            {
                var files = await Files.Choose(_w.StorageProvider, new FilePickerOpenOptions
                {
                    Title = "Choose a picture", AllowMultiple = false,
                    FileTypeFilter = new[] { new FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.bmp" }, MimeTypes = new[] { "image/*" } } },
                });
                if (files.Count == 0) return;
                await using var s = await files[0].OpenReadAsync();
                using var ms = new MemoryStream(); await s.CopyToAsync(ms);
                raw = ms.ToArray();
            }
            if (FileKind.Refuse(Want.Picture, raw) is { Length: > 0 } no) { Toasts.Show(no, true); return; }
            // notes5.1: GIFs too: crop, zoom and turn, and they stay animated (CropEditor makes an animated GIF)
            if (await MediaGate.Stop(C, raw, C.MediaRulesOf(server))) return;
            var bytes = await CropEditor.Show(raw, 256, 256, round, title);
            if (bytes == null) return;
            if (bytes.Length > 10 * 1048576) { Toasts.Show("That picture is over 10 MB. Pick a smaller one, or zoom in more.", true); return; }
            await use(bytes);
        }
        catch (Exception e) { Toasts.Show("Couldn't use that picture: " + e.Message, true); }
    }

    /// <summary>With CORD_DEBUG=1 and CORD_PICK set, picture pickers use that file (for automated UI tests).</summary>
    internal static string? TestPick() => Environment.GetEnvironmentVariable("CORD_DEBUG") == "1" && Environment.GetEnvironmentVariable("CORD_PICK") is { Length: > 0 } p && File.Exists(p) ? p : null;

    internal static byte[]? SquareImage(byte[] data, int size)
    {
        using var src = SKBitmap.Decode(data);
        if (src == null) return null;
        var side = Math.Min(src.Width, src.Height);
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var img = SKImage.FromBitmap(src);
        var from = new SKRect((src.Width - side) / 2f, (src.Height - side) / 2f, (src.Width + side) / 2f, (src.Height + side) / 2f);
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawImage(img, from, new SKRect(0, 0, size, size), new SKSamplingOptions(SKCubicResampler.Mitchell));
        using var snap = surface.Snapshot();
        using var png = snap.Encode(SKEncodedImageFormat.Png, 100);
        if (png.Size <= 200 * 1024) return png.ToArray();
        using var jpg = snap.Encode(SKEncodedImageFormat.Jpeg, 85);
        return jpg.ToArray();
    }

    // ---------- Voice & Video ----------
    private DispatcherTimer? _meter;
    private Control VoicePage()
    {
        var o = Settings.P.Voice;
        var sys = Voice.Audio;
        Control devices;
        if (sys == null) devices = Wrap("Voice needs Windows. On this computer you can join calls and see video, but not talk or listen.", "muted");
        else
        {
            IReadOnlyList<DeviceInfo> mics = Array.Empty<DeviceInfo>(), spk = Array.Empty<DeviceInfo>();
            string? err = null;
            try { mics = sys.Microphones(); spk = sys.Speakers(); } catch (Exception e) { err = e.Message; Log.Voice("list devices: " + e); }
            var inCb = Combo(new[] { ("", "Default") }.Concat(mics.Select(d => (d.Id, d.Name + (d.IsDefault ? " (default)" : "")))), Settings.P.InputDevice, v => { Settings.Update(p => p.InputDevice = v); Voice.DevicesChanged(); });
            var outCb = Combo(new[] { ("", "Default") }.Concat(spk.Select(d => (d.Id, d.Name + (d.IsDefault ? " (default)" : "")))), Settings.P.OutputDevice, v => { Settings.Update(p => p.OutputDevice = v); Voice.DevicesChanged(); });
            devices = Col(16,
                Cols("*,16,*", Field("Input Device", inCb, mics.Count == 0 ? "No microphones found. Check it's plugged in and allowed in Windows Settings > Privacy > Microphone." : null), null, Field("Output Device", outCb, spk.Count == 0 ? "No speakers or headphones found." : null)),
                err == null ? null : Hint("Couldn't list devices: " + err),
                Cols("*,16,*", SliderField("Input Volume", 0, 200, o.InputVolume, v => $"{(int)v}%", v => Settings.Update(p => p.Voice.InputVolume = (int)v)), null,
                    SliderField("Output Volume", 0, 200, o.OutputVolume, v => $"{(int)v}%", v => Settings.Update(p => p.Voice.OutputVolume = (int)v))));
        }

        // mic test meter
        var level = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = K.Brush("Online"), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        var thresholdMark = new Border { Width = 2, Height = 14, Background = K.Brush("Strong"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsVisible = !o.AutoThreshold && o.Mode == "va" };
        var track = new Panel { Height = 14, Children = { new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = K.Brush("Rail"), VerticalAlignment = VerticalAlignment.Center }, level, thresholdMark } };
        level.VerticalAlignment = VerticalAlignment.Center;
        Button? testBtn = null;
        testBtn = Btn(Voice.Testing ? "Stop Testing" : "Let's Check", () =>
        {
            if (Voice.Channel != null) { Toasts.Show("You're in a call, so the meter already shows your mic."); return; }
#if PHONE
            if (!Voice.Testing && !MainActivity.Has(Permit.Mic)) { _ = MainActivity.Ask(Permit.Mic).ContinueWith(t => { if (t.Result) Dispatcher.UIThread.Post(() => { if (!Voice.Testing) { Voice.StartTest(); testBtn!.Content = "Stop Testing"; } }); }); return; }
#endif
            if (Voice.Testing) Voice.StopTest(); else Voice.StartTest();
            testBtn!.Content = Voice.Testing ? "Stop Testing" : "Let's Check";
        }, "primary");
        _meter?.Stop();
        _meter = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) =>
        {
            var w = track.Bounds.Width;
            level.Width = w * Voice.Engine.InputLevel / 100;
            level.Background = K.Brush(Voice.Engine.GateOpen || (Voice.Testing && Voice.Engine.InputLevel > (o.AutoThreshold ? 30 : o.Threshold)) ? "Online" : "Muted");
            thresholdMark.Margin = new Thickness(w * o.Threshold / 100, 0, 0, 0);
        });
        _meter.Start();
        var test = Field("Mic Test", Cols("Auto,*", testBtn.Margin(0, 0, 16, 0), track.With(t => t.VerticalAlignment = VerticalAlignment.Center)), "Talk and watch the bar. Green means people would hear you.");

        var threshold = SliderField("Input Sensitivity", 0, 100, o.Threshold, v => $"{(int)v}", v => Settings.Update(p => p.Voice.Threshold = v));
        threshold.IsVisible = !o.AutoThreshold && o.Mode == "va";
        var auto = Toggle("Automatically determine input sensitivity", null, o.AutoThreshold, v => { Settings.Update(p => p.Voice.AutoThreshold = v); threshold.IsVisible = !v; thresholdMark.IsVisible = !v; });
        auto.IsVisible = o.Mode == "va";
        var pttHint = Hint(Sys.Phone ? "Hold the \"Hold to talk\" button in the call to talk." : $"Hold {KeyName(Settings.P.PttKey)} to talk (change it in Keybinds). It works while other apps are in front.");
        pttHint.IsVisible = o.Mode == "ptt";
        var mode = Radio("mode", new[] { ("va", "Voice Activity", (string?)null), ("ptt", "Push to Talk", null) }, o.Mode, v =>
        {
            Settings.Update(p => p.Voice.Mode = v);
            auto.IsVisible = v == "va"; threshold.IsVisible = v == "va" && !Settings.P.Voice.AutoThreshold; thresholdMark.IsVisible = threshold.IsVisible; pttHint.IsVisible = v == "ptt";
            RenderUserPanel();
        });

        // camera
        Control camera;
        try
        {
            var cams = VoiceSession.FakeMedia ? new List<DeviceInfo> { new("test", "Test pattern") } : Cord.Media.Video.Camera.List();
            camera = Col(16,
                Field("Camera", Combo(new[] { ("", "Default") }.Concat(cams.Select(d => (d.Id, d.Name))), Settings.P.CameraDevice, v => Settings.Update(p => p.CameraDevice = v)), cams.Count == 0 ? "No cameras found." : null),
                Field("Camera Quality", Combo(new[] { (360, "360p"), (480, "480p"), (720, "720p") }, Settings.P.CameraHeight, v => Settings.Update(p => p.CameraHeight = v))));
        }
        catch (Exception e) { camera = Hint("Couldn't list cameras: " + e.Message); }

        var lim = C.Voice;
        return PageOf("Voice & Video",
            devices, test,
            Divider(4), Field("Input Mode", mode), pttHint, auto, threshold,
            Divider(4), T("Voice Processing", "h2"),
            Toggle("Noise suppression", "Removes background sounds from your microphone with a neural network (RNNoise): typing, clicks, fans, traffic, other people in the room. Your voice stays clear. It runs on this device, so the server does no extra work.", o.NoiseSuppression, v => Settings.Update(p => p.Voice.NoiseSuppression = v)),
            Toggle("Echo suppression", "Stops your speakers being sent back through your mic.", o.EchoSuppression, v => Settings.Update(p => p.Voice.EchoSuppression = v)),
            Toggle("Automatic gain control", "Keeps your voice at a steady volume.", o.AutoGain, v => Settings.Update(p => p.Voice.AutoGain = v)),
            Toggle("Join calls muted", null, Settings.P.JoinMuted, v => Settings.Update(p => p.JoinMuted = v)),
            VoiceFxSettings(),
            Divider(4), T("Video", "h2"), camera, CamPreview(),
            Field("Screen Share Quality", Cols("*,16,*", Combo(new[] { (480, "480p"), (720, "720p"), (1080, "1080p"), (1440, "1440p"), (0, "Source") }, Settings.P.ScreenHeight, v => Settings.Update(p => p.ScreenHeight = v)), null,
                Combo(new[] { (5, "5 fps"), (15, "15 fps"), (30, "30 fps"), (60, "60 fps") }, Settings.P.ScreenFps, v => Settings.Update(p => p.ScreenFps = v))),
                lim == null ? "Voice is off on this server." : $"This server allows screens up to {lim.ScreenHeight}p at {lim.ScreenFps} fps, {lim.ScreenKbps} kbps."),
            Toggle("Share computer sound when streaming", Voice.Audio?.SystemSoundExcludesSelf == false ? "On this Windows version others may hear the call echo while you share sound." : null, Settings.P.ScreenSound, v => Settings.Update(p => p.ScreenSound = v)),
            C.CanCutMusic ? Col(16, Divider(4), T("Music Remover", "h2"),
                Toggle("Remove the music from sounds and videos I send", "For computers with a good graphics card (without one it works too, but takes long). When a file or soundboard sound has music in it, the music is taken out on this device and only the voices are sent, as a new file. The first time it downloads about 65 MB from this server.", Settings.P.CutMusic, v => Settings.Update(p => p.CutMusic = v))) : null,
            Hint("Problems? The voice log is at " + Path.Combine(Settings.Folder, "voice.log")));
    }

    // ---------- Keybinds ----------
    private Control KeybindsPage()
    {
        var capturing = false;
        Button? keyBtn = null;
        keyBtn = Btn(KeyName(Settings.P.PttKey), () => { capturing = true; keyBtn!.Content = "Press a key…"; keyBtn.Focus(); }, "primary");
        keyBtn.KeyDown += (_, e) =>
        {
            if (!capturing) return;
            e.Handled = true; capturing = false;
            if (e.Key == Key.Escape) { keyBtn.Content = KeyName(Settings.P.PttKey); return; }
            var vk = VirtualKey(e.Key);
            if (vk == 0) { keyBtn.Content = KeyName(Settings.P.PttKey); Toasts.Show("That key can't be used for push to talk."); return; }
            Settings.Update(p => p.PttKey = vk);
            keyBtn.Content = KeyName(vk);
        };
        keyBtn.LostFocus += (_, _) => { if (capturing) { capturing = false; keyBtn.Content = KeyName(Settings.P.PttKey); } };
        var mouse = Combo(new[] { (0, "Keyboard key"), (0x05, "Mouse side button 1"), (0x06, "Mouse side button 2"), (0x04, "Middle mouse button") }, Settings.P.PttKey is 4 or 5 or 6 ? Settings.P.PttKey : 0,
            v => { if (v != 0) { Settings.Update(p => p.PttKey = v); keyBtn.Content = KeyName(v); } });
        // each shortcut: click it, press the new keys (Esc cancels, Backspace turns it off); keys used by another action move here
        var binds = Col(6);
        void FillBinds()
        {
            binds.Children.Clear();
            foreach (var (id, what, _) in Keybinds.Actions)
            {
                var def = Keybinds.Default(id);
                Button b = null!;
                var listening = false;
                b = Btn(Keybinds.Pretty(Keybinds.Of(id)), () => { listening = true; MainView.KeyCapture = true; b.Content = "Press keys…"; b.Focus(); }, "flat");
                b.MinWidth = 170;
                void Stop() { listening = false; MainView.KeyCapture = false; }
                b.KeyDown += (_, e) =>
                {
                    if (!listening) return;
                    e.Handled = true;
                    if (e.Key == Key.Escape) { Stop(); b.Content = Keybinds.Pretty(Keybinds.Of(id)); return; }
                    if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None) { Stop(); Keybinds.Set(id, ""); FillBinds(); return; }
                    var c = Keybinds.Combo(e.Key, e.KeyModifiers);
                    if (c.Length == 0) return; // only a modifier so far
                    if (!c.StartsWith("Ctrl+") && !c.StartsWith("Alt+") && !System.Text.RegularExpressions.Regex.IsMatch(c, @"^(Shift\+)?F\d")) { b.Content = "Add Ctrl or Alt (or use an F key)"; return; }
                    Stop(); Keybinds.Set(id, c); FillBinds();
                };
                b.LostFocus += (_, _) => { if (listening) { Stop(); b.Content = Keybinds.Pretty(Keybinds.Of(id)); } };
                var reset = Ic("undo", "Reset to " + Keybinds.Pretty(def), () => { Keybinds.Reset(id); FillBinds(); }, 16, "tool");
                reset.IsVisible = Keybinds.Of(id) != def;
                binds.Children.Add(Cols("*,Auto,32", T(what, "").With(t => t.VerticalAlignment = VerticalAlignment.Center), b, reset));
            }
        }
        FillBinds();
        var list = Col(8);
        foreach (var (k, what) in new[] { ("Up arrow (empty box)", "Edit your last message"), ("Enter", "Send message"), ("Shift + Enter", "New line"), ("Esc", "Close a page or dialog") })
            list.Children.Add(Cols("*,Auto", T(what, ""), new Border { Background = K.Brush("Rail"), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2), Child = T(k, "small") }));
        return PageOf("Keybinds",
            Field("Push to Talk Key", Cols("Auto,16,*", keyBtn, null, mouse), "Click the button and press any key. Turn on Push to Talk in Voice & Video."),
            SliderField("Push to Talk Release Delay", 0, 1000, Settings.P.PttReleaseDelay, v => $"{(int)v} ms", v => Settings.Update(p => p.PttReleaseDelay = (int)v), 20),
            Divider(4), T("Shortcuts", "h2"), Hint("Click a shortcut and press the new keys. Esc cancels, Backspace turns it off. Shortcuts with Ctrl or Alt work while you type."), binds,
            Btn("Reset all shortcuts", () => { Keybinds.ResetAll(); FillBinds(); }, "flat").With(x => x.HorizontalAlignment = HorizontalAlignment.Left),
            Divider(4), T("Always", "h2"), list);
    }

    internal static string KeyName(int vk) => vk switch
    {
        0x04 => "Middle mouse", 0x05 => "Mouse 4", 0x06 => "Mouse 5", 0xC0 => "` (backtick)", 0x20 => "Space", 0x10 => "Shift", 0x11 => "Ctrl", 0x12 => "Alt",
        0xA0 => "Left Shift", 0xA1 => "Right Shift", 0xA2 => "Left Ctrl", 0xA3 => "Right Ctrl", 0xA4 => "Left Alt", 0xA5 => "Right Alt", 0x14 => "Caps Lock", 0x09 => "Tab",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(), >= 0x41 and <= 0x5A => ((char)vk).ToString(), >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        >= 0x60 and <= 0x69 => "Numpad " + (vk - 0x60),
        _ => $"Key {vk}",
    };

    /// <summary>Avalonia key to the Windows virtual-key code that push to talk watches.</summary>
    internal static int VirtualKey(Key k) => k switch
    {
        >= Key.A and <= Key.Z => 0x41 + (k - Key.A),
        >= Key.D0 and <= Key.D9 => 0x30 + (k - Key.D0),
        >= Key.F1 and <= Key.F24 => 0x70 + (k - Key.F1),
        >= Key.NumPad0 and <= Key.NumPad9 => 0x60 + (k - Key.NumPad0),
        Key.OemTilde => 0xC0, Key.Space => 0x20, Key.Tab => 0x09, Key.CapsLock => 0x14,
        Key.LeftShift => 0xA0, Key.RightShift => 0xA1, Key.LeftCtrl => 0xA2, Key.RightCtrl => 0xA3, Key.LeftAlt => 0xA4, Key.RightAlt => 0xA5,
        Key.OemMinus => 0xBD, Key.OemPlus => 0xBB, Key.OemOpenBrackets => 0xDB, Key.OemCloseBrackets => 0xDD, Key.OemSemicolon => 0xBA, Key.OemQuotes => 0xDE,
        Key.OemComma => 0xBC, Key.OemPeriod => 0xBE, Key.OemQuestion => 0xBF, Key.OemBackslash => 0xDC, Key.OemPipe => 0xDC,
        Key.Insert => 0x2D, Key.Home => 0x24, Key.End => 0x23, Key.PageUp => 0x21, Key.PageDown => 0x22,
        _ => 0,
    };

    // ---------- Advanced ----------
    private Control AdvancedPage() => PageOf("Advanced",
        Toggle("Developer Mode", "Adds 'Copy ID' to the " + (Sys.Phone ? "long-press" : "right-click") + " menus for servers, channels, people and messages.", Settings.P.DeveloperMode, v => Settings.Update(p => p.DeveloperMode = v)),
        Sys.Phone ? null : Divider(4),
        Sys.Phone ? null : Field("Testing", Btn("Open Voice Drop-out Simulator", () => FaultWindow.Open(C, Voice)),
            "A separate window that can drop your connection, cut voice and video, or add packet loss and delay, to see how calls cope. Shortcut: Ctrl+Shift+F9."),
        Divider(4),
        Sys.Phone ? null : Field("App Folder", Cols("*,Auto", T(Settings.Folder, "small").With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.Wrap; }),
            Btn("Open", () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Settings.Folder) { UseShellExecute = true }); } catch (Exception e) { Toasts.Show(e.Message, true); } })),
            "Your settings, crash.log and voice.log live here."),
        Field("Version", T($"{CordApp.Config.Name} {(Sys.Phone ? "phone" : "desktop")} {(AppBuild.Version.Length > 0 ? AppBuild.Version : "test build")}  •  .NET {Environment.Version}  •  {System.Runtime.InteropServices.RuntimeInformation.OSDescription}", "small").With(t => t.TextWrapping = TextWrapping.Wrap)));
}
