using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

using Cord.App.Ui;
using Cord.Client;
using static Cord.App.Ui.K;

namespace Cord.App.Views;

/// <summary>notes.txt: person controls (mute, block), GIF picker, soundboard and thread tools.</summary>
public sealed partial class MainView
{
    // ---------- who played that sound: its emoji shows on that person in the voice list and on their call tile for 3 s ----------
    public static readonly Dictionary<int, (string Emoji, string Name, DateTime Until)> SoundMarks = new();
    public static event Action<int>? SoundMarked;
    private readonly HashSet<int> _markSoon = new();
    private void MarkSound(int uid, string emoji, string name)
    {
        var until = DateTime.UtcNow.AddSeconds(3);
        var same = SoundMarks.TryGetValue(uid, out var was) && was.Until > DateTime.UtcNow; SoundMarks[uid] = (emoji, name, until);
        // someone pressing fast: draw a new emoji at most three times a second, and nothing when it's the same one
        if (same && was.Emoji == emoji) { }
        else if (!same) { SoundMarked?.Invoke(uid); RenderSide(); }
        else if (_markSoon.Add(uid)) DispatcherTimer.RunOnce(() => { _markSoon.Remove(uid); SoundMarked?.Invoke(uid); RenderSide(); }, TimeSpan.FromMilliseconds(330));
        DispatcherTimer.RunOnce(() => { if (SoundMarks.TryGetValue(uid, out var x) && x.Until <= DateTime.UtcNow) { SoundMarks.Remove(uid); SoundMarked?.Invoke(uid); RenderSide(); } }, TimeSpan.FromMilliseconds(3050));
    }
    /// <summary>The emoji bubble for someone who just played a sound, or null.</summary>
    public static Control? SoundMark(int uid, double size)
    {
        if (!SoundMarks.TryGetValue(uid, out var x) || x.Until <= DateTime.UtcNow) return null;
        var t = new TextBlock { Text = x.Emoji, FontSize = size, FontFamily = Emoji.Font, IsHitTestVisible = false };
        ToolTip.SetTip(t, "Played " + x.Name);
        t.Effect = new Avalonia.Media.DropShadowEffect { BlurRadius = 6, OffsetX = 0, OffsetY = 2, Color = Avalonia.Media.Color.FromArgb(150, 0, 0, 0) };
        if (!Settings.P.ReduceMotion)
        {
            t.RenderTransform = new Avalonia.Media.ScaleTransform(0.3, 0.3); t.RenderTransformOrigin = Avalonia.RelativePoint.Center;
            t.Transitions = new Avalonia.Animation.Transitions { new Avalonia.Animation.TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(180) } };
            t.AttachedToVisualTree += (_, _) => DispatcherTimer.RunOnce(() => t.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("scale(1)"), TimeSpan.FromMilliseconds(16));
        }
        return t;
    }

    private void InitNotes()
    {
        C.SoundPlayed += s =>
        {
            if (Voice.Channel != s.Channel || C.Blocked.Contains(s.UserId)) return;
            MarkSound(s.UserId, s.Emoji.Length > 0 ? s.Emoji : "🔊", s.Name); // the sound's emoji pops up on whoever played it
            if (Voice.Deafened || Settings.P.SoundboardMuted || Settings.P.Voice.LocalMutes.Contains(s.UserId) || Settings.P.SoundMutes.Contains(s.UserId)) return; // you muted the soundboard, this person, or this person's sounds
            Sounds.PlayBoard(C.Api, s.File, (int)(s.Volume * Settings.P.SoundboardVolume / 100.0), s.UserId);
        };
        // keep the soundboard of the server you're talking in on this computer, so sounds play without a delay
        C.SoundsChanged += sid => { if (Voice.Channel is int vc && C.ChannelOf(vc)?.ServerId == sid && C.Sounds.TryGetValue(sid, out var l)) Sounds.Prefetch(C.Api, l.Select(x => x.File)); };
        C.VoiceJoined += (cid, _, _) => { if (C.ChannelOf(cid)?.ServerId is int sid) C.LoadSounds(sid); };
        C.SoundsStopped += (ch, u) => { if (Voice.Channel == ch) Sounds.Stop(u == 0 ? null : u); };
        C.BlockChanged += (u, on) =>
        {
            if (on && Voice.Channel is int vc && C.ChannelOf(vc) is { IsDm: true } dm && dm.DmUser == u) Voice.Leave();
            if (_server == 0) RenderSide();
            RenderMembers();
        };
        C.ThreadsLoaded += OnThreadsLoaded;
    }

    /// <summary>What the file dialog shows for each place. Windows goes by the name, Android by the kind (without one it shows every file).</summary>
    private static FilePickerFileType PickType(Want want, string kind, string[] patterns) => new(kind)
    {
        Patterns = patterns,
        MimeTypes = want switch
        {
            Want.Picture => new[] { "image/*" }, Want.Gif => new[] { "image/gif", "image/webp" }, Want.ClearPicture => new[] { "image/png", "image/gif", "image/webp" },
            Want.Sound => new[] { "audio/*", "application/ogg" }, Want.Wav => new[] { "audio/x-wav", "audio/wav", "audio/wave", "audio/vnd.wave" },
            Want.Font => new[] { "font/ttf", "font/otf", "application/x-font-ttf", "application/x-font-otf", "application/octet-stream" },
            Want.Background => new[] { "image/*", "video/*", "text/html" }, Want.Media => new[] { "image/*", "video/*", "audio/*" },
            _ => new[] { "application/json", "text/plain", "application/octet-stream" },
        },
    };
    /// <summary>Asks for one file of one kind (or uses CORD_PICK in UI tests). Another kind of file is refused, whatever its name says.</summary>
    internal async Task<string?> PickPath(Want want, string title, string kind, params string[] patterns)
    {
        var path = TestPick();
        if (path == null)
        {
            var files = await Files.Choose(_w.StorageProvider, new FilePickerOpenOptions { Title = title, AllowMultiple = false, FileTypeFilter = new[] { PickType(want, kind, patterns) } });
            try { path = files.Count == 0 ? null : await Files.Local(files[0]); } catch (Exception e) { Toasts.Show("Couldn't read that file: " + e.Message, true); return null; }
        }
        if (path == null) return null;
        if (await Task.Run(() => FileKind.Refuse(want, path)) is { Length: > 0 } why) { Toasts.Show(why, true); return null; }
        return path;
    }

    // ---------- mute / block one person ----------
    /// <summary>Menu items for one person: mute just for you, mute their notifications, block.</summary>
    public IEnumerable<Control> PersonItems(int uid)
    {
        if (uid == C.Me || uid == 0) yield break;
        var name = C.UserOf(uid).Shown;
        yield return new Separator();
        var vmuted = Settings.P.Voice.LocalMutes.Contains(uid);
        yield return ChatPane.Mi(vmuted ? "Unmute" : "Mute", () =>
        {
            Settings.Update(p => { if (!p.Voice.LocalMutes.Remove(uid)) p.Voice.LocalMutes.Add(uid); });
            Voice.NotifyChanged();
            Toasts.Show(vmuted ? $"You can hear {name} again." : $"{name} is muted for you. Their sounds are too.");
        }, vmuted ? "mic" : "mic-off");
        var smuted = Settings.P.SoundMutes.Contains(uid);
        yield return ChatPane.Mi(smuted ? "Unmute Soundboard" : "Mute Soundboard", () =>
        {
            Settings.Update(p => { if (!p.SoundMutes.Remove(uid)) p.SoundMutes.Add(uid); });
            if (!smuted) Sounds.Stop(uid);
            Toasts.Show(smuted ? $"You can hear {name}'s sounds again." : $"You won't hear {name}'s sounds.");
        }, "music");
        var nmuted = Settings.P.MutedNotify.Contains(uid);
        yield return ChatPane.Mi(nmuted ? "Unmute Notifications" : "Mute Notifications", () =>
        {
            Settings.Update(p => { if (!p.MutedNotify.Remove(uid)) p.MutedNotify.Add(uid); });
            Toasts.Show(nmuted ? $"You'll get notifications from {name} again." : $"No more notifications from {name}.");
        }, nmuted ? "bell" : "bell-off");
        var blocked = C.Blocked.Contains(uid);
        yield return ChatPane.Mi(blocked ? "Unblock" : "Block", async () =>
        {
            if (blocked) { C.Block(uid, false); return; }
            if (await Dialog.Confirm($"Block {name}?", "They won't be able to message you or call you, they'll be removed from your friends, and their messages will be hidden for you (you can still click to show one).", "Block"))
                C.Block(uid, true);
        }, "block").With(i => { if (!blocked) i.Classes.Add("danger"); });
    }

    // ---------- GIF picker ----------
    /// <param name="own">Shows the servers' own GIFs instead (a third tab, when given).</param>
    public void OpenGifPicker(Control anchor, Action<string> send, Pop.Shower? show = null, Action? own = null, string first = "")
    {
        Pop.Handle? pop = null;
        var tiles = new WrapPanel { Orientation = Orientation.Horizontal };
        var scroll = new ScrollViewer { Content = tiles, Height = show == null ? 380 : 336, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var status = Hint("");
        var box = Input("", C.GifSearch ? "Search GIFs" : "Search your favourites", 100);
        string mode = "fav", query = ""; int page = 0; bool more = false, busy = false; int gen = 0;
        Button favTab = null!, trendTab = null!;
        favTab = Btn("Favourites", () => Show("fav"), "small");
        trendTab = Btn("Trending", () => Show("trend"), "small");
        trendTab.IsVisible = C.GifSearch;
        var ownTab = Btn("Server GIFs", () => own?.Invoke(), "small"); ownTab.IsVisible = own != null;

        Control Tile(GifInfo g)
        {
            var img = new AnimatedImage { MaxSide = 220, Stretch = Stretch.UniformToFill }.Load(C.Api.GifUrl(g.Preview.Length > 0 ? g.Preview : g.Url));
            var fav = C.GifFavourites?.Any(f => f.Url == g.Url) == true;
            Button star = null!;
            // (the action runs inside Ic's own click: K.Btn marks clicks handled, so a second Click handler would never run)
            star = Ic("star", fav ? "Remove from favourites" : "Add to favourites", () =>
            {
                fav = !fav;
                if (fav) C.AddGifFavourite(g); else C.RemoveGifFavourite(g.Url);
                star.Classes.Set("on", fav); ToolTip.SetTip(star, fav ? "Remove from favourites" : "Add to favourites");
            }, 16, "tool");
            star.Classes.Set("on", fav);
            star.HorizontalAlignment = HorizontalAlignment.Right; star.VerticalAlignment = VerticalAlignment.Top;
            star.Background = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)); star.Margin = new Thickness(4);
            var cell = new Grid { Width = 203, Height = 140, Margin = new Thickness(0, 0, 6, 6), Background = K.Brush("Panel"), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
            cell.Children.Add(img); cell.Children.Add(star);
            ToolTip.SetTip(cell, g.Title.Length > 0 ? g.Title : null);
            cell.PointerReleased += (_, e) => { if (e.Source is Visual v && star.IsVisualAncestorOf(v)) return; pop?.Close(); send(g.Url); };
            return cell;
        }

        async void Load(bool reset)
        {
            var my = reset ? ++gen : gen;
            if (reset) { tiles.Children.Clear(); page = 0; more = false; scroll.Offset = default; }
            if (mode == "fav")
            {
                var l = (C.GifFavourites ?? new()).Where(g => query.Length == 0 || g.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || g.Url.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var g in l) tiles.Children.Add(Tile(g));
                status.Text = C.GifFavourites == null ? "Loading…" : l.Count == 0 ? (C.GifSearch ? "No favourites yet. Click the star on any GIF to keep it here." : "No favourites yet. Upload a GIF or click the star on a GIF in chat.") : "";
                return;
            }
            if (busy) return; busy = true; status.Text = "Loading…";
            try
            {
                var (list, m, off) = await C.Api.SearchGifs(C.Token, query, page);
                if (my != gen) return;
                if (off) { status.Text = "GIF search isn't set up on this server."; return; }
                foreach (var g in list) tiles.Children.Add(Tile(g));
                more = m; page++;
                status.Text = tiles.Children.Count == 0 ? "No GIFs found." : "";
            }
            catch (Exception e) { status.Text = "Couldn't load GIFs: " + e.Message; }
            finally { busy = false; }
        }
        void Show(string m)
        {
            mode = m;
            favTab.Classes.Set("primary", m == "fav"); trendTab.Classes.Set("primary", m != "fav");
            Load(true);
        }
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        debounce.Tick += (_, _) => { debounce.Stop(); query = box.Text?.Trim() ?? ""; if (C.GifSearch && query.Length > 0) mode = "search"; else if (mode == "search") mode = "trend"; favTab.Classes.Set("primary", mode == "fav"); trendTab.Classes.Set("primary", mode != "fav"); Load(true); };
        box.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        scroll.ScrollChanged += (_, _) => { if (mode != "fav" && more && !busy && scroll.Offset.Y + scroll.Viewport.Height > scroll.Extent.Height - 200) Load(false); };
        void Favs() { if (mode == "fav") Load(true); }
        C.GifFavouritesChanged += Favs;
        var upload = Lbl("upload", "Upload a GIF", "Upload a GIF from your computer (it's added to your favourites)", async () =>
        {
            if (await PickPath(Want.Gif, "Choose a GIF", "GIFs", "*.gif", "*.webp") is not { } path || await MediaGate.Stop(C, path, C.DirectMedia)) return;
            status.Text = "Uploading…";
            try
            {
                var a = await C.Api.Upload(C.Token, path, null, CancellationToken.None);
                var url = $"/f/{a.Id}/{Uri.EscapeDataString(a.Name)}";
                C.AddGifFavourite(new GifInfo(url, url, 0, 0, Path.GetFileNameWithoutExtension(path)));
                status.Text = "";
                pop?.Close(); send(url);
            }
            catch (Exception e) { status.Text = "Upload failed: " + e.Message; }
        }, "small");
        var root = Col(8, Cols("*,Auto", box, upload.Margin(8, 0, 0, 0)), Row(6, favTab, trendTab, ownTab), status, scroll).With(p => { p.Width = 436; p.Margin = new Thickness(4); });
        root.DetachedFromVisualTree += (_, _) => { C.GifFavouritesChanged -= Favs; debounce.Stop(); };
        if (C.GifFavourites == null) C.LoadGifFavourites();
        pop = show == null ? Pop.Show(anchor, root) : show(anchor, root);
        Show(first.Length > 0 ? first : C.GifSearch && (C.GifFavourites?.Count ?? 0) == 0 ? "trend" : "fav");
        if (!Sys.Phone) Dispatcher.UIThread.Post(() => box.Focus(), DispatcherPriority.Input);
    }

    // ---------- soundboard ----------
    /// <summary>One list with search: your own sounds first, then a section for each server (the one you're talking in first).
    /// Footer: volume, mute the soundboard for yourself, stop your own sounds, and stop everyone's (with Stop Everyone's Sounds).</summary>
    public void OpenSoundboard(Control anchor)
    {
        var vch = Voice.Channel is int vc0 ? C.ChannelOf(vc0) : null;
        var vsid = vch?.ServerId ?? 0;
        var extOk = vch == null || vch.IsDm || vch.Can(Perm.ExternalSounds);
        var list = Col(12);
        var search = Input("", "Search sounds", 40);
        void Preview(SoundInfo s) => Sounds.PlayBoard(C.Api, s.File, (int)(s.Volume * Settings.P.SoundboardVolume / 100.0), 0);

        Control Tile(SoundInfo x, Server? s, bool ext)
        {
            Control pic = x.Emoji.Length > 0 ? T(x.Emoji, "").With(t => { t.FontFamily = Emoji.Font; t.FontSize = 18; }) : new Glyph("music", 18) { Stroke = K.Brush("Accent") };
            pic.VerticalAlignment = VerticalAlignment.Center; pic.Margin = new Thickness(0, 0, 8, 0);
            var b = Btn(Cols("Auto,*", pic, T(x.Name, "small").With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center; })), () =>
            {
                if (Voice.Channel == null) { Preview(x); return; }
                if (ext) { Toasts.Show("This channel doesn't allow sounds from other servers."); return; }
                if (Voice.Deafened) { Toasts.Show("Undeafen to play sounds."); return; }
                C.PlaySound(x.Id);
            }, "sound");
            ToolTip.SetTip(b, x.Name + (s != null ? $"  ·  added by {C.NameIn(s.Id, x.UserId)}" : "  ·  your own sound") + (ext ? "\nThis channel doesn't allow sounds from other servers" : "") + "\nRight-click for more");
            b.ContextRequested += (_, e) =>
            {
                e.Handled = true;
                var items = new List<Control> { ChatPane.Mi("Preview", () => Preview(x), "play") };
                if (s == null || x.UserId == C.Me || s.Can(Perm.ManageExpressions))
                {
                    items.Add(ChatPane.Mi("Edit", () => EditSound(x), "edit"));
                    items.Add(ChatPane.Mi("Remove", async () => { if (await Dialog.Confirm("Remove Sound", $"Remove \"{x.Name}\" from {(s == null ? "your sounds" : s.Name + "'s soundboard")}?", "Remove")) C.DeleteSound(x.Id); }, "trash").With(i => i.Classes.Add("danger")));
                }
                new ContextMenu { ItemsSource = items }.Open(b);
            };
            return b;
        }
        Control? Section(int sid, string q)
        {
            var s = sid == 0 ? null : C.Servers.FirstOrDefault(x => x.Id == sid);
            if (sid != 0 && s == null) return null;
            var ext = sid != vsid && sid != 0 && !extOk;
            var known = C.Sounds.TryGetValue(sid, out var all);
            var l = (all ?? new()).Where(x => q.Length == 0 || x.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || x.Emoji == q).ToList();
            var canAdd = s == null || s.Can(Perm.CreateSounds);
            if (q.Length > 0 && l.Count == 0) return null;
            if (known && l.Count == 0 && sid != 0 && sid != vsid) return null; // other servers without sounds don't take up room
            var icon = s != null ? (Control)new Avatar(20).ServerIcon(C, s) : new Glyph("user", 18);
            icon.VerticalAlignment = VerticalAlignment.Center; icon.Margin = new Thickness(0, 0, 8, 0);
            var add = canAdd ? Ic("plus", s == null ? "Add one of your own sounds" : "Add a sound to " + s.Name, () => _ = UploadSound(sid, s == null ? "your sounds" : s.Name + "'s soundboard"), 16, "tool") : null;
            var head = Cols("Auto,*,Auto,Auto", icon, T(s?.Name ?? "Your sounds", "").With(t => { t.FontWeight = FontWeight.SemiBold; t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; }),
                T(ext ? "not allowed in this channel" : known ? l.Count.ToString() : "", "muted", "small").With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(8, 0); }), add);
            Control grid;
            if (!known) grid = Hint("Loading…");
            else if (l.Count == 0) grid = Hint(s == null ? "Sounds you add here are yours: play them in any call." : canAdd ? "No sounds yet. Add one with +." : "No sounds yet.");
            else { var g = new UniformGrid { Columns = 3, Opacity = ext ? 0.45 : 1, Margin = new Thickness(-3) }; foreach (var x in l) g.Children.Add(Tile(x, s, ext)); grid = g; }
            return Col(6, head, grid);
        }
        var asked = new HashSet<int>();
        void Render()
        {
            list.Children.Clear();
            var q = (search.Text ?? "").Trim();
            var order = new List<int> { 0 }; if (vsid != 0) order.Add(vsid); order.AddRange(C.Servers.Select(x => x.Id).Where(id => id != vsid));
            foreach (var sid in order)
            {
                if (!C.Sounds.ContainsKey(sid) && asked.Add(sid)) C.LoadSounds(sid);
                if (Section(sid, q) is { } sec) list.Children.Add(sec);
            }
            if (list.Children.Count == 0) list.Children.Add(Hint("No sound matches \"" + q + "\"."));
        }
        void Changed(int sid) => Render();
        search.TextChanged += (_, _) => Render();

        var vol = new Slider { Minimum = 0, Maximum = 100, Value = Settings.P.SoundboardVolume, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(vol, "How loud sounds are for you");
        vol.ValueChanged += (_, e) => Settings.Update(p => p.SoundboardVolume = (int)e.NewValue);
        Button B(string icon, string text, string tip, Action a, params string[] cls)
        {
            var b = Btn(Row(6, new Glyph(icon, 16) { VerticalAlignment = VerticalAlignment.Center }, T(text, "small").With(t => t.VerticalAlignment = VerticalAlignment.Center)), a, cls.Prepend("flat").ToArray());
            b.Padding = new Thickness(10, 6); b.Margin = new Thickness(0, 0, 6, 0); ToolTip.SetTip(b, tip); return b;
        }
        Button mute = null!;
        void PaintMute()
        {
            var on = Settings.P.SoundboardMuted;
            var r = (StackPanel)mute.Content!; r.Children[0] = new Glyph(on ? "headphones-off" : "headphones", 16) { VerticalAlignment = VerticalAlignment.Center }; ((TextBlock)r.Children[1]).Text = on ? "Muted" : "Mute";
            mute.Classes.Set("bad", on);
            ToolTip.SetTip(mute, on ? "You don't hear the soundboard. Click to hear it again." : "Stop hearing sounds others play");
        }
        mute = B("headphones", "Mute", "", () => { Settings.Update(p => p.SoundboardMuted = !p.SoundboardMuted); if (Settings.P.SoundboardMuted) Sounds.Stop(); PaintMute(); });
        PaintMute();
        var canStop = vch != null && !vch.IsDm && vch.Can(Perm.StopSounds);
        var foot = Rows("Auto,Auto", Cols("Auto,*", new Glyph("speaker", 18).With(g => { g.VerticalAlignment = VerticalAlignment.Center; g.Margin = new Thickness(0, 0, 10, 0); }), vol),
            Row(0, mute, B("stop", Voice.Channel == null ? "Stop" : "Stop Mine", "Stop the sounds you played", () => { Sounds.Stop(Voice.Channel == null ? null : C.Me); if (Voice.Channel != null) C.StopSounds(); }),
                canStop ? B("stop", "Stop All", "Stop every sound playing in the call, whoever played it", () => C.StopSounds(true), "bad") : null));
        var root = Col(10, Row(8, new Glyph("music", 18) { VerticalAlignment = VerticalAlignment.Center }, T("Soundboard", "h2")), search,
            new ScrollViewer { Content = list.With(l => l.Margin = new Thickness(0, 0, 12, 0)), MinHeight = 120, MaxHeight = 340, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            Hint(Voice.Channel == null ? "You're not in a call: a click previews the sound." : "A click plays the sound for everyone in the call."), foot)
            .With(p => { p.Width = 460; p.Margin = new Thickness(4); });
        root.AttachedToVisualTree += (_, _) => { C.SoundsChanged -= Changed; C.SoundsChanged += Changed; };
        root.DetachedFromVisualTree += (_, _) => C.SoundsChanged -= Changed;
        Render();
        Pop.Show(anchor, root);
    }

    /// <summary>Picks a sound file, asks for its name and emoji, and adds it to a server (0: your own sounds).</summary>
    private async Task UploadSound(int sid, string where)
    {
        if (await PickPath(Want.Sound, "Choose a sound", "Sounds", "*.mp3", "*.ogg", "*.wav", "*.m4a", "*.flac", "*.opus", "*.webm") is not { } path) return;
        if (Settings.P.CutMusic && C.CanCutMusic)
        {
            Toasts.Show("Checking the file on this device…"); var (clean, why) = await MediaGate.Prepare(C, path, C.MediaRulesOf(sid), null, "audio");
            if (why.Length > 0) { Toasts.Show("Not sent. " + why, true); return; } path = clean;
        }
        else if (await MediaGate.Stop(C, path, C.MediaRulesOf(sid), "audio")) return;
        var file = Path.GetFileNameWithoutExtension(path);
        var name = Input(file.Length > 32 ? file[..32] : file, "Name", 32); var emo = Input("", "Emoji (optional)", 8);
        Dialog.Form("Add Sound", $"Add {Path.GetFileName(path)} to {where}.", new Control[] { Col(6, T("NAME", "label"), name), Col(6, T("EMOJI", "label"), emo) }, "Upload", () =>
        {
            var n = (name.Text ?? "").Trim(); var e = (emo.Text ?? "").Trim();
            if (n.Length == 0) return false;
            _ = Task.Run(async () =>
            {
                try { var a = await C.Api.Upload(C.Token, path, null, CancellationToken.None); Dispatcher.UIThread.Post(() => C.AddSound(sid, a.Id, n, e)); }
                catch (Exception ex) { Toasts.Show("Upload failed: " + ex.Message, true); }
            });
            Toasts.Show("Uploading sound…");
            return true;
        });
    }

    /// <summary>notes5.1: Server Settings > Soundboard: the server's sounds with who added them; upload, preview, edit, remove.</summary>
    private Control SoundboardPage(Server s)
    {
        var rows = Col(6);
        if (!C.Sounds.TryGetValue(s.Id, out var l)) rows.Children.Add(Hint("Loading…"));
        else
        {
            if (l.Count == 0) rows.Children.Add(Hint("No sounds yet."));
            var manage = s.Can(Perm.ManageExpressions);
            foreach (var snd in l)
            {
                var x = snd;
                var info = Col(2, T(x.Name, "").With(t => t.FontWeight = FontWeight.SemiBold), T($"added by {C.NameIn(s.Id, x.UserId)}  ·  volume {x.Volume}%", "muted", "small"));
                var tools = Row(4, Ic("play", "Preview", () => Sounds.PlayBoard(C.Api, x.File, (int)(x.Volume * Settings.P.SoundboardVolume / 100.0), 0), 16, "tool"));
                if (manage || x.UserId == C.Me)
                {
                    tools.Children.Add(Ic("edit", "Edit", () => EditSound(x), 16, "tool"));
                    tools.Children.Add(Ic("trash", "Remove", async () => { if (await Dialog.Confirm("Remove Sound", $"Remove \"{x.Name}\" from {s.Name}'s soundboard?", "Remove")) C.DeleteSound(x.Id); }, 16, "tool"));
                }
                rows.Children.Add(new Border { Background = K.Brush("Side"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8),
                    Child = Cols("Auto,*,Auto", (x.Emoji.Length > 0 ? T(x.Emoji, "").With(t => { t.FontFamily = Emoji.Font; t.FontSize = 22; }) : (Control)new Glyph("music", 22) { Stroke = K.Brush("Accent") }).With(t => { t.Margin = new Thickness(0, 0, 10, 0); t.VerticalAlignment = VerticalAlignment.Center; }), info, tools) });
            }
        }
        var upload = Lbl("upload", "Upload Sound", "Add a sound to this server", () => _ = UploadSound(s.Id, s.Name + "'s soundboard"), "primary");
        upload.IsVisible = s.Can(Perm.CreateSounds);
        return SettingsShell.PageOf("Soundboard",
            Hint("This server's sounds. Everyone here can play them in voice channels (with Use Soundboard); other servers can play them too where Use External Sounds is allowed. Each sound shows who added it."),
            upload.With(b => b.HorizontalAlignment = HorizontalAlignment.Left), Hint("Any audio file: MP3, OGG, WAV, FLAC, M4A or WebM."),
            T(C.Sounds.TryGetValue(s.Id, out var l2) ? $"SOUNDS — {l2.Count}" : "SOUNDS", "label"), rows);
    }

    private void EditSound(SoundInfo s)
    {
        var name = Input(s.Name, "Name", 32);
        var emo = Input(s.Emoji, "Emoji", 8);
        var vol = new Slider { Minimum = 0, Maximum = 200, Value = s.Volume, HorizontalAlignment = HorizontalAlignment.Stretch };
        var lbl = T($"VOLUME {s.Volume}%", "label");
        vol.ValueChanged += (_, e) => lbl.Text = $"VOLUME {(int)e.NewValue}%";
        Dialog.Form("Edit Sound", null, new Control[] { Col(6, T("NAME", "label"), name), Col(6, T("EMOJI", "label"), emo), Col(6, lbl, vol) }, "Save", () =>
        {
            var n = (name.Text ?? "").Trim(); if (n.Length == 0) return false;
            C.EditSound(s.Id, n, (emo.Text ?? "").Trim(), (int)vol.Value); return true;
        });
    }

    // ---------- threads ----------
    private Overlay.Layer? _threadsLayer;
    private int _threadsFor;
    /// <summary>All threads of a channel (open and closed), like Discord's thread browser.</summary>
    public void OpenThreads(int parent)
    {
        _threadsFor = parent;
        _threadsLayer?.Close();
        _threadsLayer = Overlay.Show(new Border { Width = 460, Padding = new Thickness(20), Child = Col(10, T("Threads", "h1"), Hint("Loading…")) });
        C.LoadThreads(parent);
    }
    private void OnThreadsLoaded(int parent, List<ThreadInfo> list)
    {
        if (parent == _tabThreadsFor) { _tabThreads = list; if (Settings.P.SideTab == "threads") RenderMembers(); }
        if (parent != _threadsFor || _threadsLayer is not { IsOpen: true } layer) return;
        var ch = C.ChannelOf(parent);
        var body = Col(4);
        void Section(string title, IEnumerable<ThreadInfo> l)
        {
            var items = l.ToList();
            if (items.Count == 0) return;
            body.Children.Add(T($"{title.ToUpperInvariant()} — {items.Count}", "label").Margin(0, 8, 0, 2));
            foreach (var t in items)
            {
                var th = t;
                var when = th.Last > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(th.Last).LocalDateTime.ToString("d MMM, HH:mm") : "";
                var row = Btn(Cols("Auto,*,Auto", new Glyph(th.Locked ? "lock" : th.Closed ? "archive" : "thread", 18).With(g => g.Margin = new Thickness(0, 0, 10, 0)),
                    Col(0, T(th.Name, "").With(x => { x.FontWeight = FontWeight.SemiBold; x.TextTrimming = TextTrimming.CharacterEllipsis; }),
                        T($"{(th.StartedBy > 0 ? "Started by " + C.NameIn(ch?.ServerId, th.StartedBy) + " • " : "")}{Plural(th.Messages, "message", "messages")}{(th.Locked ? " • locked" : "")}", "muted", "small")),
                    T(when, "muted", "small").With(x => x.VerticalAlignment = VerticalAlignment.Center)), () => { layer.Close(); Open(ch?.ServerId ?? 0, th.Id); });
                row.HorizontalAlignment = HorizontalAlignment.Stretch; row.HorizontalContentAlignment = HorizontalAlignment.Stretch; row.Padding = new Thickness(10, 8);
                row.Classes.Add("link");
                body.Children.Add(row);
            }
        }
        Section("Open", list.Where(t => !t.Closed));
        Section("Closed", list.Where(t => t.Closed));
        if (list.Count == 0) body.Children.Add(Hint($"No threads here yet. {(Sys.Phone ? "Hold" : "Hover")} a message and pick \"Create Thread\" to start one."));
        layer.Card.Child = new Border { Width = 460, Padding = new Thickness(20), Child = Col(10, T($"Threads in #{ch?.Name}", "h1"), new ScrollViewer { Content = body, MaxHeight = 460 }) };
    }

    /// <summary>Thread options: rename, close or reopen, lock or unlock, delete.</summary>
    public void ThreadMenu(Channel th, Control anchor)
    {
        var mod = th.Can(Perm.ManageMessages) || th.Can(Perm.ManageChannels);
        var owner = th.StartedBy == C.Me;
        var items = new List<Control>();
        if (mod || owner)
        {
            items.Add(ChatPane.Mi("Rename Thread", async () =>
            {
                var n = await Dialog.Prompt("Rename Thread", null, "Thread name", th.Name, "Save", max: 100);
                if (!string.IsNullOrWhiteSpace(n)) C.UpdateThread(th.Id, name: n.Trim());
            }));
            items.Add(ChatPane.Mi(th.Closed ? "Reopen Thread" : "Close Thread", () => C.UpdateThread(th.Id, closed: !th.Closed)));
        }
        if (mod) items.Add(ChatPane.Mi(th.Locked ? "Unlock Thread" : "Lock Thread", () => C.UpdateThread(th.Id, locked: !th.Locked)));
        items.Add(ChatPane.Mi("All Threads in #" + (C.ChannelOf(th.ParentId)?.Name ?? "channel"), () => OpenThreads(th.ParentId)));
        if (mod || owner) items.Add(ChatPane.Mi("Delete Thread", async () =>
        {
            if (await Dialog.Confirm("Delete Thread", $"Delete \"{th.Name}\" and every message in it? This can't be undone.", "Delete Thread"))
            { C.DeleteThread(th.Id); Open(th.ServerId ?? 0, th.ParentId); }
        }).With(i => i.Classes.Add("danger")));
        new ContextMenu { ItemsSource = items }.Open(anchor);
    }
}
