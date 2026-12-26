using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Cord.App.Ui;
using Cord.Client;
using Cord.Media.Video;
using SkiaSharp;
using static Cord.App.Ui.K;
using static Cord.App.Ui.SettingsShell;

namespace Cord.App.Views;

/// <summary>The newer user settings pages: Profiles, Password and Security, Account Status, Data &amp; Privacy, Appearance,
/// Accessibility, Notifications, Language &amp; Time and System. They mirror the web app's pages.</summary>
public sealed partial class MainView
{
    private List<SessionInfo>? _sessions;
    private List<Restriction>? _restrictions;

    private void HookSettingsEvents(SettingsShell shell)
    {
        void Sess(List<SessionInfo> l) { _sessions = l; if (shell.CurrentKey == "security") shell.Refresh(); }
        void Acct(List<Restriction> l) { _restrictions = l; if (shell.CurrentKey == "status") shell.Refresh(); }
        void Setup(string secret, string uri) => TwoFactorDialog(secret, uri);
        void Codes(List<string> codes) => BackupCodesDialog(codes);
        void Off() { Toasts.Show("Two-factor authentication is off."); shell.Refresh(); }
        void Ok(string w) { if (w == "mprof") Toasts.Show("Server profile saved"); }
        void Bots() { if (shell.CurrentKey == "bots") shell.Refresh(); }
        void Token(int bot, string token) => BotTokenDialog(token);
        C.MyBotsChanged += Bots; C.BotToken += Token; shell.Closed += () => { C.MyBotsChanged -= Bots; C.BotToken -= Token; };
        C.SessionsLoaded += Sess; C.AccountStatusLoaded += Acct; C.TwoFactorSetup += Setup; C.BackupCodes += Codes; C.TwoFactorOff += Off; C.Ok += Ok;
        shell.Closed += () => { C.SessionsLoaded -= Sess; C.AccountStatusLoaded -= Acct; C.TwoFactorSetup -= Setup; C.BackupCodes -= Codes; C.TwoFactorOff -= Off; C.Ok -= Ok; };
    }

    private static Control Card(params Control?[] kids) => new Border { Background = K.Brush("Side"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16), Child = Col(14, kids) };

    // ---------- My Account extras ----------
    /// <summary>A new address is saved only after the code sent to it is typed in.</summary>
    private void ChangeEmail()
    {
        var mail = Input(C.MyProfile.Email, "you@example.com", 120); var pw = Input("", "", 200, true); var code = Input("", "123456", 6);
        var err = Hint(""); err.Foreground = K.Brush("Danger"); err.IsVisible = false;
        Overlay.Layer? first = null, second = null;
        void Err(string e) { if (first is { IsOpen: true } || second is { IsOpen: true }) { err.Text = e; err.IsVisible = true; } }
        void Off() { C.Ok -= Ok; C.Error -= Err; C.EmailCode -= Sent; }
        void Ok(string w) { if (w != "email") return; Off(); first?.Close(); second?.Close(); Toasts.Show(C.MyProfile.Email.Length > 0 ? "Email saved" : "Email removed"); _userSettings?.Refresh(); }
        void Sent(string to)
        {
            if (first is not { IsOpen: true }) return;
            err = Hint(""); err.Foreground = K.Brush("Danger"); err.IsVisible = false;
            second = Dialog.Form("Check Your Email", $"We sent a 6 digit code to {to}. It works for 15 minutes. Your email is saved when you enter it.", new Control[] { Field("Code", code), err }, "Confirm", () =>
            {
                var c = (code.Text ?? "").Trim(); if (c.Length != 6 || !c.All(char.IsAsciiDigit)) { Err("Enter the 6 digit code from the email."); return false; }
                err.IsVisible = false; C.ConfirmEmail(c); return false;
            });
            second.Closed += Off; first.Close(); Dispatcher.UIThread.Post(() => code.Focus(), DispatcherPriority.Input);
        }
        C.Ok += Ok; C.Error += Err; C.EmailCode += Sent;
        first = Dialog.Form(C.MyProfile.Email.Length > 0 ? "Change your email" : "Add an email", "Only you see it. We send a code to the address to check that it is yours." + (C.MyProfile.Email.Length > 0 ? " Leave it empty to remove your email." : ""),
            new Control[] { Field("Email", mail), Field("Current Password", pw), err }, "Continue", () =>
            {
                if ((pw.Text ?? "").Length == 0) { Err("Enter your current password."); return false; }
                err.IsVisible = false; C.ChangeEmail((mail.Text ?? "").Trim(), pw.Text!); return false;
            });
        first.Closed += () => { if (second == null) Off(); };
    }

    private void DisableAccount()
    {
        var pw = Input("", "", 200, true);
        Dialog.Form("Disable Account", "You'll be signed out everywhere and look offline. Logging in again turns your account back on. Enter your password to confirm.",
            new Control[] { Field("Password", pw) }, "Disable Account", () => { C.DisableAccount(pw.Text ?? ""); return true; }, danger: true);
    }

    // ---------- Profiles ----------
    private string _profTab = "main";
    private int _profServer;

    private Control ProfilesPage()
    {
        var tabs = Row(6);
        void Tab(string id, string label) { var b = Btn(label, () => { if (_profTab == id) return; if (_userSettings is { Unsaved: true } us) { us.Nudge(); return; } _profTab = id; _userSettings?.Refresh(); }, "item"); if (_profTab == id) b.Classes.Add("selected"); tabs.Children.Add(b); }
        Tab("main", "Main Profile"); Tab("server", "Per-server Profiles");
        return PageOf("Profiles", tabs, _profTab == "main" ? MainProfile() : ServerProfile());
    }

    private Control MainProfile()
    {
        var mp = C.MyProfile;
        var display = Input(mp.Display, C.MeUser.Name, 32);
        var pronouns = Input(mp.Pronouns, "Add your pronouns", 40);
        var bio = Input(mp.Bio, "Tell people about yourself", 190); bio.AcceptsReturn = true; bio.TextWrapping = TextWrapping.Wrap; bio.MinHeight = 90;
        var count = T($"{mp.Bio.Length}/190", "muted", "small").With(t => t.HorizontalAlignment = HorizontalAlignment.Right);
        var accent = mp.Accent; var font = mp.NameFont; var deco = mp.Decoration; var pcolor = mp.ProfileColor;
        Border? bar = null;
        var preview = new ContentControl();
        void Preview() => preview.Content = MiniCard(display.Text is { Length: > 0 } d ? d : C.MeUser.Name, pronouns.Text ?? "", bio.Text ?? "", accent, font,
            mp.BannerVersion > 0 ? C.Api.BannerUrl(C.Me, mp.BannerVersion) : null, new Avatar(72).Person(C, C.Me).Decorate(deco), pcolor);
        void Dirty()
        {
            bar!.IsVisible = display.Text != mp.Display || pronouns.Text != mp.Pronouns || bio.Text != mp.Bio || accent != mp.Accent || font != mp.NameFont || deco != mp.Decoration || pcolor != mp.ProfileColor;
            count.Text = $"{(bio.Text ?? "").Length}/190";
            Preview();
        }
        bar = SaveBar(() => { C.UpdateMyProfile(display: (display.Text ?? "").Trim(), bio: bio.Text ?? "", pronouns: (pronouns.Text ?? "").Trim(), accent: accent, nameFont: font, decoration: deco, profileColor: pcolor); bar!.IsVisible = false; Toasts.Show("Profile saved"); },
            () => { display.Text = mp.Display; pronouns.Text = mp.Pronouns; bio.Text = mp.Bio; accent = mp.Accent; font = mp.NameFont; deco = mp.Decoration; pcolor = mp.ProfileColor; _userSettings?.Refresh(); });
        display.TextChanged += (_, _) => Dirty(); pronouns.TextChanged += (_, _) => Dirty(); bio.TextChanged += (_, _) => Dirty();

        var avatar = Row(8, Btn("Change Avatar", () => PickImage(async bytes => { try { await C.Api.SetAvatar(C.Token, bytes); Toasts.Show("Avatar updated"); } catch (Exception e) { Toasts.Show(e.Message, true); } }), "primary"),
            C.MeUser.AvatarVersion > 0 ? Btn("Remove Avatar", async () => { try { await C.Api.SetAvatar(C.Token, null); } catch (Exception e) { Toasts.Show(e.Message, true); } }, "outline") : null);
        var banner = Row(8, Btn("Change Banner", () => PickBanner(async bytes => { try { await C.Api.SetBanner(C.Token, bytes); Toasts.Show("Banner updated"); } catch (Exception e) { Toasts.Show(e.Message, true); } }), "primary"),
            mp.BannerVersion > 0 ? Btn("Remove Banner", async () => { try { await C.Api.SetBanner(C.Token, null); } catch (Exception e) { Toasts.Show(e.Message, true); } }, "outline") : null);
        var fontBox = FontPicker(Names.Fonts.Select(kv => (kv.Key, kv.Value)), font, v => { font = v; Dirty(); });
        var decoBox = Combo(Avatar.Decorations.Select(d => (d.id, d.name)), deco, v => { deco = v; Dirty(); });
        Preview();
        var form = Col(18,
            Field("Display Name", display, "Shown instead of your username. Leave empty to use your username."),
            Field("Pronouns", pronouns),
            Field("Avatar", avatar, "PNG, JPEG, GIF or WebP, cropped square."),
            Field("Profile Banner", banner, "A wide picture at the top of your profile (shown at 960×384)."),
            Field("Profile Colour", GradPicker.Build(accent, v => { accent = v; Dirty(); }), "Used for your banner when you don't have one. Pick two or three colours for a gradient."),
            Field("Name Font", fontBox, "How your name looks in chat and on your profile. Upload your own .ttf or .otf: everyone else gets it from the server."),
            Field("Avatar Decoration", decoBox, "A ring around your avatar that everyone sees."),
            Field("Profile Background", GradPicker.Build(pcolor, v => { pcolor = v; Dirty(); }), "Fills your profile card. Pick two or three colours for a gradient."),
            Field("Your Own Decorations", DecoUploads(), "Upload a picture with a transparent background: PNG, GIF or WebP (animated GIF and WebP move), up to 8 MB. The avatar frame is drawn around your avatar (square, about 1.4 times the avatar, empty in the middle), the banner overlay over your banner, and the profile overlay over your whole profile card."),
            Col(6, T("ABOUT ME", "label"), bio, count), bar);
        return Split(form, Col(6, T("PREVIEW", "label"), preview), 600);
    }

    private Control MiniCard(string name, string pronouns, string bio, string accent, string font, Uri? bannerUrl, Control avatar, string profileColor = "")
    {
        var cardBg = profileColor.Length > 0 ? CordApp.GradientBrush(profileColor, 180, K.Brush("Rail")) : K.Brush("Rail");
        var banner = new Border { Height = 96, ClipToBounds = true, Background = accent.Length > 0 ? CordApp.GradientBrush(accent, 135, new SolidColorBrush(ColorFor(C.Me))) : new SolidColorBrush(ColorFor(C.Me)) };
        if (bannerUrl != null) _ = LoadBanner(banner, bannerUrl);
        var ring = new Border { CornerRadius = new CornerRadius(42), BorderThickness = new Thickness(5), BorderBrush = K.Brush("Rail"), Background = K.Brush("Rail"), Child = avatar, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(14, -40, 0, 0) };
        return new Border
        {
            Width = 300, CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = cardBg,
            Child = Col(0, banner, ring, Col(4, Names.Paint(T(name, "h1"), null, font), T(C.MeUser.Name + (pronouns.Length > 0 ? " • " + pronouns : ""), "muted", "small"),
                bio.Length > 0 ? Divider(6) : null, bio.Length > 0 ? RichText.Build(bio, false, null, 13) : null).Margin(14, 6, 14, 14)),
        };
    }

    /// <summary>Per-server profile: every field of the main profile (nickname, pronouns, avatar, banner, colours, name font,
    /// decoration, About Me) just for one server. Empty uses the main profile. One Save Changes bar, like every settings page.</summary>
    private Control ServerProfile()
    {
        if (C.Servers.Count == 0) return Wrap("Join a server to set a profile just for it.", "muted");
        var s = C.ServerOf(_profServer) ?? C.Servers[0];
        _profServer = s.Id;
        ComboBox pick = null!;
        pick = Combo(C.Servers.Select(x => (x.Id, x.Name)), s.Id, v => { if (v == s.Id) return; if (_userSettings is { Unsaved: true } us) { us.Nudge(); pick.SelectedIndex = C.Servers.FindIndex(x => x.Id == s.Id); return; } _profServer = v; _userSettings?.Refresh(); });
        var mp = C.MyProfile;
        var nick0 = s.Nicks.GetValueOrDefault(C.Me, "");
        var nick = Input(nick0, C.MeUser.Shown, 32); nick.IsEnabled = s.Can(Perm.ChangeNick) || s.Can(Perm.ManageNicks);
        var pronouns = Input("", mp.Pronouns.Length > 0 ? mp.Pronouns : "Add your pronouns", 40);
        var bio = Input("", "Leave empty to use your main About Me", 190); bio.AcceptsReturn = true; bio.TextWrapping = TextWrapping.Wrap; bio.MinHeight = 80;
        string pr0 = "", bio0 = "", ac0 = "", nf0 = "", dc0 = "", pb0 = "";
        string accent = "", font = "", deco = "", pcolor = "";
        var loaded = false;
        Border? bar = null;
        var preview = new ContentControl();
        var holder = new ContentControl();
        void Preview() => preview.Content = MiniCard(nick.Text is { Length: > 0 } n ? n : C.MeUser.Shown, (pronouns.Text is { Length: > 0 } p ? p : mp.Pronouns), bio.Text is { Length: > 0 } b ? b : mp.Bio,
            accent.Length > 0 ? accent : mp.Accent, font.Length > 0 ? font : mp.NameFont, mp.BannerVersion > 0 ? C.Api.BannerUrl(C.Me, mp.BannerVersion) : null,
            new Avatar(72).Person(C, C.Me, false, s).Decorate(deco.Length > 0 ? deco : mp.Decoration), pcolor.Length > 0 ? pcolor : mp.ProfileColor);
        void Dirty()
        {
            if (bar == null) return;
            bar.IsVisible = loaded && ((nick.Text ?? "") != nick0 || (pronouns.Text ?? "") != pr0 || (bio.Text ?? "") != bio0 || accent != ac0 || font != nf0 || deco != dc0 || pcolor != pb0);
            Preview();
        }
        void Build()
        {
            var fontBox = FontPicker(new[] { ("", "Same as main profile") }.Concat(Names.Fonts.Select(kv => (kv.Key, kv.Value))), font, v => { font = v; Dirty(); });
            var decoBox = Combo(new[] { ("", "Same as main profile") }.Concat(Avatar.Decorations.Where(d => d.id != "").Select(d => (d.id, d.name))), deco, v => { deco = v; Dirty(); });
            holder.Content = Col(18,
                Field("Profile Colour", Col(6, GradPicker.Build(accent, v => { accent = v; Dirty(); }), Btn("Use main profile colour", () => { accent = ""; Dirty(); Build(); }, "outline")), "Shown on your banner in this server when you don't have a server banner."),
                Field("Name Font", fontBox),
                Field("Avatar Decoration", decoBox),
                Field("Profile Background", Col(6, GradPicker.Build(pcolor, v => { pcolor = v; Dirty(); }), Btn("Use main profile background", () => { pcolor = ""; Dirty(); Build(); }, "outline"))));
        }
        void OnProf(Profile p)
        {
            if (p.UserId != C.Me || p.ServerId != s.Id || loaded) return;
            loaded = true;
            pr0 = p.ServerPronouns; bio0 = p.ServerBio; ac0 = p.ServerAccent; nf0 = p.ServerNameFont; dc0 = p.ServerDecoration; pb0 = p.ServerProfileColor;
            pronouns.Text = pr0; bio.Text = bio0; accent = ac0; font = nf0; deco = dc0; pcolor = pb0;
            Build(); Dirty();
        }
        C.ProfileLoaded += OnProf;
        bio.DetachedFromVisualTree += (_, _) => C.ProfileLoaded -= OnProf;
        nick.TextChanged += (_, _) => Dirty(); pronouns.TextChanged += (_, _) => Dirty(); bio.TextChanged += (_, _) => Dirty();
        bar = SaveBar(() =>
        {
            if ((nick.Text ?? "").Trim() != nick0) C.SetNickname(s.Id, C.Me, (nick.Text ?? "").Trim());
            C.SetServerProfile(s.Id, bio.Text ?? "", (pronouns.Text ?? "").Trim(), accent, font, deco, pcolor);
            nick0 = (nick.Text ?? "").Trim(); pr0 = (pronouns.Text ?? "").Trim(); bio0 = bio.Text ?? ""; ac0 = accent; nf0 = font; dc0 = deco; pb0 = pcolor;
            bar!.IsVisible = false; Toasts.Show("Server profile saved");
        }, () => { nick.Text = nick0; pronouns.Text = pr0; bio.Text = bio0; accent = ac0; font = nf0; deco = dc0; pcolor = pb0; Build(); bar!.IsVisible = false; Preview(); });
        bar.IsVisible = false;
        Build(); Preview();
        C.LoadProfile(C.Me, s.Id);
        var hasAv = s.ServerAvatars.ContainsKey(C.Me);
        var form = Col(18,
            Wrap("Show a different look in one server. Anything you leave empty uses your main profile.", "muted"),
            Field("Server", pick),
            Field("Nickname", nick, nick.IsEnabled ? "Only shown in this server." : "This server doesn't let you change your nickname."),
            Field("Pronouns", pronouns),
            Field("Server Avatar", Row(12, new Avatar(56).Person(C, C.Me, false, s),
                Btn("Change", () => PickImage(async bytes => { try { await C.Api.SetAvatar(C.Token, s.Id, bytes); Toasts.Show("Server avatar updated"); } catch (Exception e) { Toasts.Show(e.Message, true); } }, server: s.Id), "primary").With(b => b.VerticalAlignment = VerticalAlignment.Center),
                hasAv ? Btn("Remove", async () => { try { await C.Api.SetAvatar(C.Token, s.Id, null); } catch (Exception e) { Toasts.Show(e.Message, true); } }, "outline").With(b => b.VerticalAlignment = VerticalAlignment.Center) : null)),
            Field("Server Banner", Row(8, Btn("Change", () => PickBanner(async bytes => { try { await C.Api.SetBanner(C.Token, bytes, s.Id); Toasts.Show("Server banner updated"); } catch (Exception e) { Toasts.Show(e.Message, true); } }, server: s.Id), "primary"),
                Btn("Remove", async () => { try { await C.Api.SetBanner(C.Token, null, s.Id); } catch (Exception e) { Toasts.Show(e.Message, true); } }, "outline"))),
            holder,
            Col(6, T("ABOUT ME IN THIS SERVER", "label"), bio), bar);
        return Split(form, Col(6, T("PREVIEW", "label"), preview), 600);
    }
    /// <summary>A wide banner: crop to 5:2 and shrink to 960×384.</summary>
    private async void PickBanner(Func<byte[], Task> use, int server = 0)
    {
        try
        {
            var files = await Files.Choose(_w.StorageProvider, new FilePickerOpenOptions
            {
                Title = "Choose a banner", AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.bmp" }, MimeTypes = new[] { "image/*" } } },
            });
            if (files.Count == 0) return;
            await using var st = await files[0].OpenReadAsync();
            using var ms = new MemoryStream(); await st.CopyToAsync(ms);
            var raw = ms.ToArray();
            if (FileKind.Refuse(Want.Picture, raw) is { Length: > 0 } no) { Toasts.Show(no, true); return; }
            // notes5.1: GIFs too: crop, zoom and turn, and they stay animated
            if (await MediaGate.Stop(C, raw, C.MediaRulesOf(server))) return;
            var bytes = await CropEditor.Show(raw, 960, 384, false, "Edit Banner");
            if (bytes == null) return;
            if (bytes.Length > 15 * 1048576) { Toasts.Show("That picture is over 15 MB. Pick a smaller one, or zoom in more.", true); return; }
            await use(bytes);
        }
        catch (Exception e) { Toasts.Show("Couldn't use that picture: " + e.Message, true); }
    }
    internal static byte[]? WideImage(byte[] data, int w, int h)
    {
        using var src = SKBitmap.Decode(data);
        if (src == null) return null;
        var scale = Math.Max((float)w / src.Width, (float)h / src.Height);
        float sw = w / scale, sh = h / scale;
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var img = SKImage.FromBitmap(src);
        surface.Canvas.DrawImage(img, new SKRect((src.Width - sw) / 2, (src.Height - sh) / 2, (src.Width + sw) / 2, (src.Height + sh) / 2), new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
        using var snap = surface.Snapshot();
        using var jpg = snap.Encode(SKEncodedImageFormat.Jpeg, 85);
        return jpg.ToArray();
    }

    // ---------- Password and Security ----------
    private Control SecurityPage()
    {
        var mp = C.MyProfile;
        Control twoFa = mp.TwoFactor
            ? Col(10, Row(8, new Glyph("shield", 20) { Stroke = K.Brush("Online") }, T("Two-factor authentication is on", "").With(t => t.FontWeight = FontWeight.SemiBold)),
                Hint($"You have {Plural(mp.BackupCodesLeft, "backup code", "backup codes")} left. Each one works once if you lose your phone."),
                Row(8, Btn("View New Backup Codes", () => AskPassword("New Backup Codes", "Your old backup codes stop working.", "Continue", p => C.NewBackupCodes(p))),
                    Btn("Remove 2FA", () => AskPassword("Remove Two-Factor Authentication", "You'll only need your password to log in.", "Remove 2FA", p => C.DisableTwoFactor(p)), "danger")))
            : Col(10, Hint("Protect your account with a 6-digit code from an authenticator app (Google Authenticator, Microsoft Authenticator, Aegis, 1Password, and others) whenever you log in."),
                Btn("Enable Authenticator App", () => AskPassword("Enable Two-Factor Authentication", "Enter your password to continue.", "Continue", p => C.StartTwoFactor(p)), "primary").With(b => b.HorizontalAlignment = HorizontalAlignment.Left));
        var sessions = Col(8);
        if (_sessions == null) sessions.Children.Add(Hint("Loading…"));
        else
            foreach (var se in _sessions.OrderByDescending(x => x.ThisDevice).ThenByDescending(x => x.LastUsed))
            {
                var sx = se;
                var when = DateTimeOffset.FromUnixTimeMilliseconds(se.LastUsed > 0 ? se.LastUsed : se.Created).LocalDateTime;
                sessions.Children.Add(new Border
                {
                    Background = K.Brush("Side"), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10),
                    Child = Cols("Auto,*,Auto", new Glyph(se.Device.Contains("Desktop") ? "screen" : "link", 26) { Margin = new Thickness(0, 0, 12, 0) },
                        Col(2, T(se.Device.Length > 0 ? se.Device : "Unknown device", "").With(t => t.FontWeight = FontWeight.SemiBold),
                            T((se.ThisDevice ? "This device" : "Last active " + ChatPane.FormatDate(when, false) + " " + when.ToString(ChatPane.TimeFormat(true))) + (se.Address.Length > 0 && !Settings.P.StreamerMode ? "  •  " + se.Address : ""), "muted", "small")),
                        se.ThisDevice ? null : Ic("close", "Sign out this device", () => C.SignOutSession(sx.Id), 18, "tool", "red")),
                });
            }
        return PageOf("Password and Security",
            Card(T("Password", "h2"), Btn("Change Password", ChangePassword, "primary").With(b => b.HorizontalAlignment = HorizontalAlignment.Left)),
            Card(T("Two-Factor Authentication", "h2"), twoFa),
            Card(T("Log In With a QR Code", "h2"), Hint("The log in page on a computer shows a code. With a phone that is logged in you get in there without typing your password."), Btn("Log In Another Device", QrHelp).With(b => b.HorizontalAlignment = HorizontalAlignment.Left)),
            Card(Cols("*,Auto", T("Devices", "h2"), Btn("Sign Out All Other Devices", async () => { if (await Dialog.Confirm("Sign out other devices", "Everyone else using your account will have to log in again.", "Sign Out")) { C.SignOutOtherDevices(); C.LoadSessions(); } }, "outline")),
                Hint("Everywhere you're logged in right now."), sessions));
    }

    private static void AskPassword(string title, string text, string ok, Action<string> go)
    {
        var pw = Input("", "", 200, true);
        Dialog.Form(title, text, new Control[] { Field("Password", pw) }, ok, () => { if ((pw.Text ?? "").Length == 0) return false; go(pw.Text!); return true; }, false);
    }

    private void TwoFactorDialog(string secret, string uri)
    {
        var code = Input("", "123456", 8);
        var grouped = string.Join(" ", Enumerable.Range(0, (secret.Length + 3) / 4).Select(i => secret.Substring(i * 4, Math.Min(4, secret.Length - i * 4))));
        Dialog.Form("Set Up Your Authenticator App", null, new Control[]
        {
            Wrap(Sys.Phone ? "1. Open the link below with your authenticator app, or add an account there with \"Enter a setup key\"." : "1. Scan this code with your authenticator app, or add an account there with \"Enter a setup key\".", ""),
            Sys.Phone ? Btn("Open in My Authenticator App", async () => { try { if (CordApp.Window?.Launcher is not { } l || !await l.LaunchUriAsync(new Uri(uri))) Toasts.Show("No authenticator app took it. Use the setup key."); } catch (Exception e) { Toasts.Show(e.Message, true); } }, "primary") : new QrPicture(uri, 200) { HorizontalAlignment = HorizontalAlignment.Center },
            Card(T("SETUP KEY", "label"), new SelectableTextBlock { Text = grouped, FontFamily = new FontFamily("Cascadia Code,Consolas,DejaVu Sans Mono,monospace"), FontSize = 16 },
                Row(12, Btn("Copy key", () => _ = Copy(secret), "outline"), Btn("Copy otpauth link", () => _ = Copy(uri), "outline"))),
            Wrap("2. Type the 6-digit code it shows.", ""),
            code,
        }, "Activate", () =>
        {
            var c = (code.Text ?? "").Replace(" ", "");
            if (c.Length != 6) { Toasts.Show("The code has 6 digits."); return false; }
            C.ConfirmTwoFactor(c);
            return true;
        }, false);
    }

    private void BackupCodesDialog(List<string> codes)
    {
        var text = string.Join("\n", codes);
        var grid = new WrapPanel();
        foreach (var c in codes) grid.Children.Add(new Border { Width = 160, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(4), Background = K.Brush("Rail"), Child = new SelectableTextBlock { Text = c, FontFamily = new FontFamily("Cascadia Code,Consolas,DejaVu Sans Mono,monospace") } });
        Dialog.Form("Backup Codes", "Two-factor authentication is on. Keep these somewhere safe: each code logs you in once if you lose your authenticator. They won't be shown again.",
            new Control[] { grid, Btn("Copy all", () => _ = Copy(text), "outline") }, "Done", () => true, cancelText: "");
        _userSettings?.Refresh();
    }

    // ---------- Account Status ----------
    private Control StatusPage()
    {
        var list = Col(10);
        if (_restrictions == null) list.Children.Add(Hint("Loading…"));
        else if (_restrictions.Count == 0)
            list.Children.Add(Card(Row(10, new Glyph("check", 26) { Stroke = K.Brush("Online") }, Col(2, T("All good!", "h2"), Hint("You aren't banned or timed out anywhere.")))));
        else
            foreach (var r in _restrictions)
                list.Children.Add(Card(T(r.Server, "h2"),
                    T(r.Banned ? "Banned" : "Timed out until " + DateTimeOffset.FromUnixTimeMilliseconds(r.Until).LocalDateTime.ToString("g"), "").With(t => t.Foreground = K.Brush("Danger")),
                    r.Reason.Length > 0 ? Hint("Reason: " + r.Reason) : null));
        return PageOf("Account Status", Wrap("Bans and timeouts on your account across the servers on this site.", "muted"), list,
            Hint("Family Center and the other parental tools from big chat apps aren't part of this self-hosted app."));
    }

    // ---------- Data & Privacy ----------
    private Control PrivacyPage()
    {
        var dmp = C.MyProfile.DmPrivacy;
        return PageOf("Data & Privacy",
            Field("Who can send you direct messages", Radio("dmp", new[]
            {
                ("2", "Everyone", (string?)"Anyone with an account here can message you."),
                ("1", "Friends and people in my servers", "Friends, and anyone who shares a server with you."),
                ("3", "Friends only", "Only people on your friends list."),
                ("0", "Nobody", "Nobody can message you in DMs, friends included. You can still read old conversations."),
            }, dmp.ToString(), v => C.UpdateMyProfile(dmPrivacy: int.Parse(v)))),
            Sys.Phone ? null : Divider(4),
            Sys.Phone ? null : Toggle("Show what I'm using", "Others see the game or work program you have open, like \"Playing Minecraft\". Turn it off and nobody sees it. Browsers, chats, music and video players are never shown, and nothing is shown while you are invisible.", C.MyProfile.ShareActivity, v => C.UpdateMyProfile(shareActivity: v)),
            Divider(4),
            C.MustFilter ? Hint("Always on here. Direct messages are encrypted, so this device does the checking and the server never sees them. Swearing, insults, music, drawings of people and animals, pictures that aren't allowed, links to adult or gambling sites and their names are not sent, and are hidden if someone gets one through.") : null,
            C.DmFilter && !C.MustFilter ? Hint("Direct messages with swearing or insults are not sent. Your app checks them on this device, since they are encrypted and nobody else can read them.") : null,
            C.MustFilter ? null : Toggle("Hide swearing and insults in direct messages", "Checked on this device only. A hidden message can still be opened with Show, and nobody is told.", Settings.P.HideDmSwearing, v => { Settings.Update(p => p.HideDmSwearing = v); RefreshPane(true); }),
            C.DirectMedia is { Any: true } && !C.MustFilter ? Toggle("Hide pictures, videos and music people send you that are not allowed", "Each one is checked on this device before you see it, and you can still show it. The first check downloads up to 165 MB from this server, once.", Settings.P.HideDmMedia, v => { Settings.Update(p => p.HideDmMedia = v); RefreshPane(true); }) : null,
            Divider(4),
            Toggle("Hide gen Z words", "Sigma, skibidi, rizz, low taper fade, 67 on its own and more show as *** in every message you read, direct messages included. Only for you.", Settings.P.HideGenZ, v => { Settings.Update(p => p.HideGenZ = v); RefreshPane(true); }),
            Divider(4), MediaTest(),
            Divider(4),
            Toggle("Streamer Mode", "Hides message text in notifications, and your email, server address, sign-in places and invite codes on screen.", Settings.P.StreamerMode, v => Settings.Update(p => p.StreamerMode = v)),
            Divider(4),
            T("Blocked People", "h2"),
            BlockedList(),
            Divider(4),
            T("Your Data", "h2"),
            Hint("Download a copy of your account: profile, friends, servers, your messages and a list of your files, as one JSON file."),
            Btn("Request My Data", ExportData, "primary").With(b => b.HorizontalAlignment = HorizontalAlignment.Left));
    }

    private async void ExportData()
    {
        try { if (await Files.Save(_w.StorageProvider, new FilePickerSaveOptions { SuggestedFileName = $"{CordApp.Config.Name.ToLowerInvariant()}-data-{C.MeUser.Name}.json", Title = "Save your data" }, path => C.Api.ExportData(C.Token, path)) is { } saved) Toasts.Show("Saved " + saved); }
        catch (Exception e) { Toasts.Show("Export failed: " + e.Message, true); }
    }

    // ---------- Appearance ----------
    private string? _editTheme;
    private Control AppearancePage()
    {
        void SetTheme(string v) { Settings.Update(p => p.Theme = v); CordApp.ApplyTheme(); _userSettings?.Refresh(); }
        var cards = new WrapPanel();
        Control ThemeCard(string id, string name, Color bg, Color side, Color acc, IBrush? fill = null)
        {
            var sel = Settings.P.Theme == id;
            var swatch = new Border { Width = 96, Height = 64, CornerRadius = new CornerRadius(8), Background = fill ?? new SolidColorBrush(bg), BorderThickness = new Thickness(sel ? 3 : 1), BorderBrush = sel ? K.Brush("Accent") : K.Brush("Divider"),
                Child = Cols("28,*", new Border { Background = new SolidColorBrush(side), CornerRadius = new CornerRadius(6, 0, 0, 6) }, new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(acc), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }) };
            var b = Btn(Col(6, swatch, T(name, "small").With(t => t.HorizontalAlignment = HorizontalAlignment.Center)), () => SetTheme(id));
            b.Background = Brushes.Transparent; b.Padding = new Thickness(4); b.Margin = new Thickness(0, 0, 8, 8);
            return b;
        }
        var cc = CordApp.Config.Colors;
        Color P(string x) => CordApp.ParseColor(x, Colors.Gray);
        // each theme shows once: a built-in theme with the config's own colours is the same theme as the config card
        // (it was listed twice as "PlatMO"), and custom themes with the same name and colours (imported twice) show once
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Sig(string bg, string side, string acc, string grad = "") => $"{P(bg)}|{P(side)}|{P(acc)}|{grad}";
        seen.Add(Sig(cc["background"], cc["sidebar"], cc["accent"]));
        var twin = CordApp.Presets.FirstOrDefault(x => Sig(x.Value.Bg, x.Value.Side, x.Value.Accent ?? cc["accent"]) == Sig(cc["background"], cc["sidebar"], cc["accent"])).Key;
        if (twin != null && Settings.P.Theme == twin) Settings.Update(p => p.Theme = "config");
        cards.Children.Add(ThemeCard("config", twin != null ? CordApp.Presets[twin].Name : CordApp.Config.Name, P(cc["background"]), P(cc["sidebar"]), P(cc["accent"])));
        foreach (var (id, pr) in CordApp.Presets) if (seen.Add(Sig(pr.Bg, pr.Side, pr.Accent ?? cc["accent"])) && seen.Add("name:" + pr.Name)) cards.Children.Add(ThemeCard(id, pr.Name, P(pr.Bg), P(pr.Side), P(pr.Accent ?? cc["accent"])));
        foreach (var t in Settings.P.CustomThemes) if (seen.Add(t.Name + "|" + Sig(t.Background, t.Sidebar, t.Accent, t.Gradient + t.Angle))) cards.Children.Add(ThemeCard(t.Id, t.Name, P(t.Background), P(t.Sidebar), P(t.Accent), t.Gradient.Length > 0 ? CordApp.GradientBrush(t.Gradient, t.Angle, Brushes.Gray) : null));
        var add = Btn(Col(6, new Border { Width = 96, Height = 64, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = K.Brush("Muted"), Child = new Glyph("plus", 26) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } },
            T("New theme", "small").With(t => t.HorizontalAlignment = HorizontalAlignment.Center)), () =>
            {
                var t = new CustomTheme { Id = "c" + DateTime.UtcNow.Ticks.ToString("x"), Name = "My theme " + (Settings.P.CustomThemes.Count + 1) };
                Settings.Update(p => { p.CustomThemes.Add(t); p.Theme = t.Id; });
                _editTheme = t.Id; CordApp.ApplyTheme(); _userSettings?.Refresh();
            });
        add.Background = Brushes.Transparent; add.Padding = new Thickness(4); add.VerticalAlignment = VerticalAlignment.Top;
        cards.Children.Add(add);
        var custom = Settings.P.CustomThemes.FirstOrDefault(t => t.Id == Settings.P.Theme);
        var preview = new Border { Background = K.Brush("BgFill"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16), Child = Cols("Auto,*", new Avatar(40).Person(C, C.Me).Margin(0, 0, 12, 0), Col(2, Names.Of(C, null, C.Me), RichText.Build("This is how messages look with your settings. **Nice!** Here's a link: https://example.com", false))) };
        var files = Row(8, Btn("Import Theme…", ImportTheme), Btn("Export This Theme", ExportTheme, "outline"));
        return PageOf("Appearance", preview,
            Field("Theme", cards),
            Field("Theme Files", files, "Share themes as .cordtheme files. They work in the website and this app."),
            custom != null ? ThemeBuilder(custom) : null,
            Toggle("Background waves", "Slow light waves behind the panels, as in the PlatMO look. Also switched with \"waves\" in the status bar.", Settings.P.Waves, v => Settings.Update(p => p.Waves = v)),
            BackgroundField(),
            Field("Message Display", Radio("display", new[] { ("cozy", "Cozy", (string?)"Avatars and names on every group of messages."), ("compact", "Compact", "Fit more messages on screen.") }, Settings.P.Compact ? "compact" : "cozy",
                v => Settings.Update(p => p.Compact = v == "compact"))),
            Field("Interface Font", FontPicker(CordApp.UiFonts.Select(kv => (kv.Key, kv.Key.Length == 0 ? kv.Value : kv.Value.Split(',')[0])), Settings.P.UiFont, v => { Settings.Update(p => p.UiFont = v); CordApp.ApplyTheme(); }), "Fonts uploaded to this server are listed too."),
            SliderField("Chat Font Scaling", 12, 24, Settings.P.ChatFontSize, v => $"{(int)v}px", v => { Settings.Update(p => p.ChatFontSize = (int)v); CordApp.ApplyTheme(); }),
            SliderField("Space Between Message Groups", 0, 24, Settings.P.MessageGap, v => $"{(int)v}px", v => Settings.Update(p => p.MessageGap = (int)v), 2),
            SliderField("Zoom Level", 50, 200, Settings.P.Zoom, v => $"{(int)v}%", v => Settings.Update(p => p.Zoom = (int)Math.Round(v / 10) * 10), 10),
            Toggle("Show link previews", "Cards with a title and picture under links (YouTube too). Made by the server, so sites don't see your address.", Settings.P.ShowEmbeds, v => Settings.Update(p => p.ShowEmbeds = v)),
            Toggle("Show member list", "The list of people on the right of text channels.", Settings.P.ShowMembers, v => Settings.Update(p => p.ShowMembers = v)),
            Hint("Message changes show when you next open a channel."));
    }

    private Control ThemeBuilder(CustomTheme t)
    {
        void Save(Action<CustomTheme> f) { Settings.Update(_ => f(t)); CordApp.ApplyTheme(); }
        Control Swatch(string label, string value, Action<string> set)
        {
            var cp = new ColorPicker { Color = CordApp.ParseColor(value, Colors.Gray), IsAlphaEnabled = false, IsAlphaVisible = false };
            cp.ColorChanged += (_, e) => set($"#{e.NewColor.R:x2}{e.NewColor.G:x2}{e.NewColor.B:x2}");
            return Col(4, T(label.ToUpperInvariant(), "label"), cp).Margin(0, 0, 16, 12);
        }
        var name = Input(t.Name, "", 30);
        name.LostFocus += (_, _) => { Save(x => x.Name = (name.Text ?? "").Trim() is { Length: > 0 } n ? n : "My theme"); _userSettings?.Refresh(); };
        var grid = new WrapPanel
        {
            Children =
            {
                Swatch("Accent", t.Accent, v => Save(x => x.Accent = v)), Swatch("Chat", t.Background, v => Save(x => x.Background = v)),
                Swatch("Sidebar", t.Sidebar, v => Save(x => x.Sidebar = v)), Swatch("Server list", t.ServerList, v => Save(x => x.ServerList = v)),
                Swatch("Message box", t.Input, v => Save(x => x.Input = v)), Swatch("Text", t.Text, v => Save(x => x.Text = v)), Swatch("Muted text", t.Muted, v => Save(x => x.Muted = v)),
            },
        };
        var angle = SliderField("Gradient Angle", 0, 360, t.Angle, v => $"{(int)v}°", v => Save(x => x.Angle = (int)v), 15);
        return Card(Cols("*,Auto", T("Custom Theme", "h2"), Btn("Delete Theme", async () =>
            {
                if (!await Dialog.Confirm("Delete Theme", $"Delete '{t.Name}'?", "Delete")) return;
                Settings.Update(p => { p.CustomThemes.Remove(t); p.Theme = "dark"; }); CordApp.ApplyTheme(); _userSettings?.Refresh();
            }, "outline")),
            Field("Name", name), grid,
            Field("Chat Background Gradient", GradPicker.Build(t.Gradient, v => Save(x => x.Gradient = v), true, () => t.Angle), "Optional. Two or three colours blend behind the messages."),
            angle);
    }

    // ---------- Accessibility ----------
    private Control AccessibilityPage() => PageOf("Accessibility",
        Toggle("Reduce motion", "Turns off fades and animations.", Settings.P.ReduceMotion, v => Settings.Update(p => p.ReduceMotion = v)),
        Toggle("Show status shapes", "Idle shows a moon, Do Not Disturb a bar and offline a ring, so status isn't told by colour alone (helps with colour blindness).", Settings.P.StatusShapes, v => { Settings.Update(p => p.StatusShapes = v); RenderUserPanel(); RenderMembers(); }),
        SliderField("Saturation", 0, 100, Settings.P.Saturation, v => $"{(int)v}%", v => { Settings.Update(p => p.Saturation = (int)v); CordApp.ApplyTheme(); }, 5),
        SliderField("Contrast", 50, 150, Settings.P.Contrast, v => $"{(int)v}%", v => { Settings.Update(p => p.Contrast = (int)v); CordApp.ApplyTheme(); }, 5),
        Field("High contrast theme", Btn("Use High Contrast", () => { Settings.Update(p => p.Theme = "contrast"); CordApp.ApplyTheme(); }), "Black backgrounds, white text and a bright accent."),
        Hint("Reduce motion also stops GIFs and animated decorations from moving. Screen readers can read buttons and messages: icons carry names and messages are plain text."));

    // custom background: a picture, video or .html page in place of the waves
    private Control BackgroundField()
    {
        var host = new ContentControl();
        void Fill()
        {
            var f = Settings.P.Background;
            var name = f.Length == 0 ? "Waves (default)" : Path.GetFileName(f) + (!File.Exists(f) ? "  (file not found, showing the waves)" : !BackgroundVideo.Checked ? "  (not checked yet, showing the waves)" : BackgroundVideo.IsHtml(f) && !HtmlPage.Available ? "  (needs Microsoft Edge WebView2, showing the waves)" : "");
            host.Content = Col(8,
                Cols("*,Auto,Auto", T(name, "").With(t => { t.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; }),
                    Btn("Choose Picture, Video or HTML…", async () =>
                    {
                        if (await PickPath(Want.Background, "Choose a background", "Pictures, videos and .html pages", "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.mp4", "*.webm", "*.mkv", "*.mov", "*.m4v", "*.gif", "*.html", "*.htm") is not { } path) return;
                        if (BackgroundVideo.IsHtml(path) && !HtmlPage.Available) { Toasts.Show("An .html background needs Microsoft Edge WebView2, which this device doesn't have.", true); return; }
                        if (await BackgroundVideo.Refuse(C, path) is { Length: > 0 } why) { Toasts.Show("Not used as the background. " + why, true); return; }
                        Settings.Update(p => { p.Background = path; p.BackgroundChecked = BackgroundVideo.Stamp(path); }); Fill(); Toasts.Show("Background changed");
                    }).Margin(8, 0, 0, 0),
                    f.Length > 0 ? Btn("Use Waves", () => { Settings.Update(p => p.Background = ""); Fill(); }).Margin(8, 0, 0, 0) : null),
                f.Length > 0 ? SliderField("Strength", 10, 100, Settings.P.BackgroundOpacity, v => $"{(int)v}%", v => Settings.Update(p => p.BackgroundOpacity = (int)v), 5) : null);
        }
        Fill();
        return Field("Custom Background", host, "A picture, a video or an .html page of your own behind the panels instead of the waves. Videos are silent and loop. An .html page can't load anything from the internet. Reduce motion turns videos and pages off.");
    }

    // ---------- Notifications ----------
    private Control NotificationsPage()
    {
        var servers = Col(8);
        foreach (var s in C.Servers)
        {
            var sid = s.Id.ToString();
            servers.Children.Add(Cols("*,Auto", T(s.Name, "").With(t => t.VerticalAlignment = VerticalAlignment.Center),
                Combo(new[] { ("", "Default"), ("all", "All messages"), ("mentions", "Only @mentions"), ("none", "Nothing") }, Settings.P.ServerNotify.GetValueOrDefault(sid, ""),
                    v => Settings.Update(p => { if (v.Length == 0) p.ServerNotify.Remove(sid); else p.ServerNotify[sid] = v; })).With(c => c.MinWidth = 200)));
        }
        if (C.Servers.Count == 0) servers.Children.Add(Hint("You aren't in any servers yet."));
        return PageOf("Notifications",
            Toggle("Show notifications", (Sys.Phone ? "A notification for new messages." : "A card in the corner of the window for new messages.") + " Do Not Disturb turns them off.", Settings.P.Notify, v => Settings.Update(p => p.Notify = v)),
            Field("Notify me about", Radio("nm", new[] { ("all", "All messages", (string?)null), ("mentions", "Only @mentions, replies and direct messages", null), ("none", "Nothing", null) }, Settings.P.NotifyMode, v => Settings.Update(p => p.NotifyMode = v))),
            Toggle("Sounds", "A short chime for notifications.", Settings.P.Sounds, v => { Settings.Update(p => p.Sounds = v); if (v) Notifier.Chime(true); }),
            Toggle("Voice channel sounds", "Short sounds when you or others join or leave, and when you mute, unmute, deafen or undeafen.", Settings.P.VoiceSounds, v => { Settings.Update(p => p.VoiceSounds = v); if (v) Sounds.Effect("join"); }),
            SliderField("Voice Sound Volume", 0, 100, Settings.P.VoiceSoundVolume, v => $"{(int)v}%", v => Settings.Update(p => p.VoiceSoundVolume = (int)v), 5),
            NoteSettings(),
            RingSettings(),
            Sys.Phone ? null : Toggle("Flash the taskbar", "When the window isn't in front.", Settings.P.FlashTaskbar, v => Settings.Update(p => p.FlashTaskbar = v)),
            Toggle("Unread mention badges", "Red counters on servers, channels and DMs.", Settings.P.UnreadBadges, v => { Settings.Update(p => p.UnreadBadges = v); RenderRail(); RenderSide(); }),
            Toggle("Let people see when I'm typing", "Turn off to stop sending the typing indicator. You'll still see others typing.", !Settings.P.HideTyping, v => Settings.Update(p => p.HideTyping = !v)),
            Divider(4), PrayerSettings(),
            Divider(4), T("Per-server", "h2"), servers);
    }

    // ---------- Language & Time ----------
    private Control LanguagePage()
    {
        var now = DateTime.Now;
        return PageOf("Language & Time",
            Field("Language", Combo(new[] { ("en", "English") }, "en", _ => { }), "More languages can be added to the app's text later."),
            Toggle("Use 24-hour time", now.ToString("HH:mm") + " instead of " + now.ToString("h:mm tt"), Settings.P.Use24h, v => Settings.Update(p => p.Use24h = v)),
            Field("Date format", Combo(new[] { ("", "Day first (" + now.ToString("dd/MM/yyyy") + ")"), ("mdy", "Month first (" + now.ToString("MM/dd/yyyy") + ")"), ("iso", "Year first (" + now.ToString("yyyy-MM-dd") + ")") }, Settings.P.DateFormat, v => Settings.Update(p => p.DateFormat = v))));
    }

    // ---------- System ----------
#if IOS
    private Control SystemPage() => PageOf("System",
        Hint("An iPhone pauses an app a few seconds after you leave it. New messages come when you open the app again, or when your iPhone lets it look for a moment, which can take a long time. A call goes on when you leave the app."),
        Field("Notifications", Btn("Open Notification Settings", () => MainActivity.OpenSettings(true)).With(b => b.HorizontalAlignment = HorizontalAlignment.Left), "Choose how notifications show and sound."),
        Field("Permissions", Btn("Open App Settings", () => MainActivity.OpenSettings(false)).With(b => b.HorizontalAlignment = HorizontalAlignment.Left), "Microphone, camera and photos."));
#elif PHONE
    private static void AndroidPage(string action) { try { var i = new Android.Content.Intent(action); if (action == Android.Provider.Settings.ActionAppNotificationSettings) i.PutExtra(Android.Provider.Settings.ExtraAppPackage, Android.App.Application.Context.PackageName); MainActivity.One?.StartActivity(i); } catch (Exception e) { Toasts.Show(e.Message, true); } }
    private Control SystemPage() => PageOf("System",
        Toggle("Messages while the app is closed", PhonePush.Works ? "The app sleeps, and your phone is woken when a message or a call comes. A call always goes on when you leave the app." : "Messages and calls arrive while the app is closed. The app stays connected for it (" + PhonePush.Why + "), so Android shows a small notification, and it uses a little battery. A call always goes on when you leave the app.", Settings.P.MinimizeToTray, v => { Settings.Update(p => p.MinimizeToTray = v); PhonePush.Setup(); KeepAlive.Refresh(); }),
        Field("Battery", Btn("Open Battery Settings", () => AndroidPage(Android.Provider.Settings.ActionIgnoreBatteryOptimizationSettings)).With(b => b.HorizontalAlignment = HorizontalAlignment.Left), "Some phones stop apps to save battery. If messages come late, set this app to \"not optimized\" here."),
        Field("Notifications", Btn("Open Notification Settings", () => AndroidPage(Android.Provider.Settings.ActionAppNotificationSettings)).With(b => b.HorizontalAlignment = HorizontalAlignment.Left), "Choose which notifications may vibrate or show on the lock screen."));
#else
    private Control SystemPage() => PageOf("System",
        Startup.Supported
            ? Toggle("Open on startup", "Start " + CordApp.Config.Name + " when you sign in to Windows.", Settings.P.OpenOnStartup, v => { Settings.Update(p => p.OpenOnStartup = v); Startup.Apply(v); })
            : Hint("Open on startup is available on Windows."),
        Toggle("Minimize to tray", "Closing the window keeps " + CordApp.Config.Name + " running in the notification area so you still get messages and stay in calls. Right-click the tray icon to quit.", Settings.P.MinimizeToTray, v => { Settings.Update(p => p.MinimizeToTray = v); _w.UpdateTray(); }),
        Toggle("Hardware acceleration", "Draws the app with your graphics card. Turn off if the window flickers or shows black areas. Takes effect when you restart the app.", Settings.P.HardwareAcceleration, v => Settings.Update(p => p.HardwareAcceleration = v)));
#endif

    // ---------- webcam preview (Voice & Video) ----------
    private VideoSender? _camPreview;
    private void StopCamPreview() { _camPreview?.Dispose(); _camPreview = null; }
    private Control CamPreview()
    {
        var img = new JpegView();
        var box = new Border { Width = 320, Height = 180, CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = new SolidColorBrush(Color.FromRgb(10, 10, 12)), Child = new Panel { Children = { new Glyph("camera", 40) { Stroke = K.Brush("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, img } } };
        Button? btn = null;
        btn = Btn(_camPreview != null ? "Stop Video" : "Test Video", async () =>
        {
            if (_camPreview != null) { StopCamPreview(); img.Show((Picture?)null); btn!.Content = "Test Video"; return; }
            if (Voice.Camera != null) { Toasts.Show("Your camera is already on in the call."); return; }
            try
            {
                IVideoSource src = VoiceSession.FakeMedia ? new TestPattern("Camera", 640, 480) : await Camera.Open(Settings.P.CameraDevice, Settings.P.CameraHeight);
                _camPreview = new VideoSender(src, VideoSender.KindCamera, Settings.P.CameraHeight, 15, 2000, (_, _) => { }, () => 0, h264: false);
                _camPreview.Preview += j => Dispatcher.UIThread.Post(() => img.Show(j));
                _camPreview.Failed += e => Dispatcher.UIThread.Post(() => { Toasts.Show("Camera: " + e, true); StopCamPreview(); });
                btn!.Content = "Stop Video";
            }
            catch (Exception e) { Toasts.Show("Couldn't start the camera: " + e.Message, true); }
        }, "primary");
        return Field("Video Preview", Col(8, box.With(b => b.HorizontalAlignment = HorizontalAlignment.Left), btn));
    }

    private Control DecoUploads()
    {
        var col = Col(8);
        foreach (var (k, label) in new[] { ("a", "Avatar frame"), ("b", "Banner overlay"), ("p", "Profile overlay") })
        {
            var has = C.MeUser.UploadedDeco.TryGetValue(k, out var v);
            var prev = new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(6), Background = K.Brush("Rail"), ClipToBounds = true,
                Child = has ? new AnimatedImage { MaxSide = 128 }.Load(C.Api.DecorationUrl(C.Me, k, v)) : T("None", "muted", "small").With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; }) };
            var slot = k;
            var up = Btn(has ? "Change" : "Upload", async () =>
            {
                if (await PickPath(Want.ClearPicture, "Choose a " + label.ToLowerInvariant(), "Transparent pictures", "*.png", "*.gif", "*.webp") is not { } path || await MediaGate.Stop(C, path, C.DirectMedia)) return;
                try
                {
                    var bytes = await File.ReadAllBytesAsync(path);
                    await C.Api.UploadDecoration(C.Token, slot, bytes);
                    DispatcherTimer.RunOnce(() => _userSettings?.Refresh(), TimeSpan.FromMilliseconds(400));
                    AdjustDeco(slot, label, new AnimatedImage { MaxSide = 720 }.Load(bytes)); // then size and position, like an avatar or banner
                }
                catch (Exception e) { Toasts.Show(e.Message, true); }
            }, "primary");
            var rm = has ? Btn("Remove", async () => { try { await C.Api.UploadDecoration(C.Token, slot, null); DispatcherTimer.RunOnce(() => _userSettings?.Refresh(), TimeSpan.FromMilliseconds(400)); } catch (Exception e) { Toasts.Show(e.Message, true); } }, "outline") : null;
            var adj = has ? Btn("Adjust", () => AdjustDeco(slot, label, new AnimatedImage { MaxSide = 720 }.Load(C.Api.DecorationUrl(C.Me, slot, v))), "outline") : null;
            col.Children.Add(Row(12, prev, Col(4, T(label, "name"), Row(8, up, adj, rm)).With(c => c.VerticalAlignment = VerticalAlignment.Center)));
        }
        return col;
    }

    /// <summary>The size / position / opacity editor for an uploaded decoration (the website's decoAdjust): drag to move, wheel or slider to resize.</summary>
    private void AdjustDeco(string slot, string label, AnimatedImage img)
    {
        var p = (int[])C.MeUser.DecoOf(slot).Clone();
        img.IsHitTestVisible = false;
        Control stage;
        if (slot == "a")
        {
            var av = new Avatar(120).Person(C, C.Me, false); av.Frame(null);
            img.Width = img.Height = 120 * 1.36; img.Margin = new Thickness(-120 * 0.18); img.Stretch = Stretch.Uniform;
            stage = new Panel { Width = 120, Height = 120, Margin = new Thickness(36), Children = { av, img } };
        }
        else if (slot == "b")
        {
            img.Stretch = Stretch.UniformToFill;
            stage = new Border { Width = 340, Height = 120, CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = K.Brush("Accent"), Child = img };
        }
        else
        {
            img.Stretch = Stretch.UniformToFill;
            var card = Col(0, new Border { Height = 90, Background = K.Brush("Accent") }, new Avatar(80).Person(C, C.Me, false).With(a => { a.Margin = new Thickness(16, -40, 0, 0); a.HorizontalAlignment = HorizontalAlignment.Left; }),
                T(C.MeUser.Shown, "h2").Margin(16, 8, 16, 0));
            stage = new Border { Width = 300, Height = 340, CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = K.Brush("Bg"), Child = new Panel { Children = { card, img } } };
        }
        Slider S(int min, int max, int i) { var sl = new Slider { Minimum = min, Maximum = max, Value = p[i], Width = 260 }; return sl; }
        p[3] = Math.Min(p[3], K.DecoMaxOpacity);
        var size = S(30, 250, 0); var op = S(10, K.DecoMaxOpacity, 3);
        var sizeT = T("", "mono"); var opT = T("", "mono");
        var painting = false;
        void Paint() { painting = true; K.Deco(img, p); size.Value = p[0]; op.Value = p[3]; sizeT.Text = p[0] + "%"; opT.Text = p[3] + "%"; painting = false; }
        size.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty && !painting) { p[0] = (int)size.Value; Paint(); } };
        op.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty && !painting) { p[3] = (int)op.Value; Paint(); } };
        var box = new Border { Background = K.Brush("Side"), CornerRadius = new CornerRadius(6), Padding = new Thickness(18), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center, Child = stage, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeAll) };
        Point? drag = null;
        box.PointerPressed += (_, e) => { drag = e.GetPosition(box); e.Pointer.Capture(box); };
        box.PointerMoved += (_, e) =>
        {
            if (drag is not { } d) return;
            var now = e.GetPosition(box); var w = Math.Max(1, img.Bounds.Width); var h = Math.Max(1, img.Bounds.Height);
            p[1] = Math.Clamp((int)Math.Round(p[1] + (now.X - d.X) / w * 100), -60, 60); p[2] = Math.Clamp((int)Math.Round(p[2] + (now.Y - d.Y) / h * 100), -60, 60);
            drag = now; Paint();
        };
        box.PointerReleased += (_, e) => { drag = null; e.Pointer.Capture(null); };
        box.PointerWheelChanged += (_, e) => { p[0] = Math.Clamp(p[0] + (e.Delta.Y > 0 ? 5 : -5), 30, 250); Paint(); e.Handled = true; };
        Overlay.Layer? layer = null;
        var save = Btn("Save", async () =>
        {
            try { await C.Api.AdjustDecoration(C.Token, slot, p); layer?.Close(); Toasts.Show(label + " saved"); DispatcherTimer.RunOnce(() => _userSettings?.Refresh(), TimeSpan.FromMilliseconds(400)); }
            catch (Exception ex) { Toasts.Show(ex.Message, true); }
        }, "primary");
        var content = new Border
        {
            Padding = new Thickness(20),
            Child = Col(12, T("Adjust your " + label.ToLowerInvariant(), "h1"), Hint("Drag to move it, use the mouse wheel or the sliders to change its size and how see-through it is."),
                box,
                Cols("70,*,50", T("Size", "muted").With(t => t.VerticalAlignment = VerticalAlignment.Center), size, sizeT.With(t => t.VerticalAlignment = VerticalAlignment.Center)),
                Cols("70,*,50", T("Opacity", "muted").With(t => t.VerticalAlignment = VerticalAlignment.Center), op, opT.With(t => t.VerticalAlignment = VerticalAlignment.Center)),
                Cols("Auto,*,Auto,Auto", Btn("Reset", () => { p = new[] { 100, 0, 0, 100 }; Paint(); }, "outline"), null, Btn("Cancel", () => layer?.Close(), "outline").Margin(0, 0, 8, 0), save)),
        };
        layer = Overlay.Show(content, maxWidth: 480);
        Paint();
    }

    private Control BlockedList()
    {
        var col = Col(6);
        if (C.Blocked.Count == 0) col.Children.Add(Hint($"You haven't blocked anyone. {(Sys.Phone ? "Hold" : "Right-click")} someone and pick Block to stop them messaging or calling you."));
        foreach (var uid in C.Blocked.ToList())
        {
            var id = uid;
            col.Children.Add(Cols("Auto,*,Auto", new Avatar(32).Person(C, id).Margin(0, 0, 10, 0), T(C.UserOf(id).Shown, "name").With(t => t.VerticalAlignment = VerticalAlignment.Center),
                Btn("Unblock", () => { C.Block(id, false); DispatcherTimer.RunOnce(() => _userSettings?.Refresh(), TimeSpan.FromMilliseconds(300)); })));
        }
        return col;
    }

    // ---------- theme files (.cordtheme, shared with the website) ----------
    private CustomTheme CurrentTheme()
    {
        var c = CordApp.Config.Colors; var id = Settings.P.Theme;
        if (Settings.P.CustomThemes.FirstOrDefault(t => t.Id == id) is { } ct) return ct;
        if (CordApp.Presets.TryGetValue(id, out var pr))
            return new CustomTheme { Name = pr.Name, Accent = pr.Accent ?? c["accent"], Background = pr.Bg, Sidebar = pr.Side, ServerList = pr.Rail, Input = pr.Input, Text = pr.Text, Muted = pr.Muted };
        return new CustomTheme { Name = CordApp.Config.Name + " colours", Accent = c["accent"], Background = c["background"], Sidebar = c["sidebar"], ServerList = c["serverList"], Input = c["input"], Text = c["text"], Muted = c["mutedText"] };
    }
    private async void ExportTheme()
    {
        var t = CurrentTheme();
        var file = await _w.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = t.Name + ".cordtheme", Title = "Export theme", DefaultExtension = "cordtheme",
            FileTypeChoices = new[] { new FilePickerFileType("Cord theme") { Patterns = new[] { "*.cordtheme" } } } });
        if (file == null) return;
        var j = new System.Text.Json.Nodes.JsonObject
        {
            ["cord-theme"] = 1, ["name"] = t.Name, ["accent"] = t.Accent, ["background"] = t.Background, ["sidebar"] = t.Sidebar, ["serverList"] = t.ServerList,
            ["input"] = t.Input, ["text"] = t.Text, ["muted"] = t.Muted, ["gradient"] = t.Gradient, ["angle"] = t.Angle,
        };
        try { await using var st = await file.OpenWriteAsync(); if (st.CanSeek) st.SetLength(0); await st.WriteAsync(System.Text.Encoding.UTF8.GetBytes(j.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }))); Toasts.Show("Saved " + file.Name); }
        catch (Exception e) { Toasts.Show("Couldn't save: " + e.Message, true); }
    }
    private async void ImportTheme()
    {
        if (await PickPath(Want.Any, "Import a theme", "Theme", "*.cordtheme", "*.json", "*.css") is not { } path) return;
        try
        {
            var text = await File.ReadAllTextAsync(path); CustomTheme? t;
            if (path.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            { // from BetterDiscord or Vencord
                var extra = ""; if (BdTheme.Imports(text).ToList() is { Count: > 0 } parts) { Toasts.Show("Getting the parts of this theme…"); foreach (var u in parts) extra += await C.Api.ThemePart(C.Token, u) + "\n"; }
                t = BdTheme.Read(text, extra, Path.GetFileName(path)) ?? throw new Exception("There are no colours in that theme that can be used here.");
            }
            else t = ParseTheme(text) ?? throw new Exception("That isn't a Cord theme file.");
            Settings.Update(p => { p.CustomThemes.Add(t); p.Theme = t.Id; });
            CordApp.ApplyTheme(); _userSettings?.Refresh();
            Toasts.Show($"Imported \"{t.Name}\"" + (path.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ? ": its colours, without its layout" : ""));
        }
        catch (Exception e) { Toasts.Show("Couldn't import: " + e.Message, true); }
    }
    /// <summary>Reads a .cordtheme file; colours must be #rrggbb (bad ones fall back to the defaults).</summary>
    internal static CustomTheme? ParseTheme(string json)
    {
        System.Text.Json.Nodes.JsonObject? j;
        try { j = System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject; } catch { return null; }
        if (j == null || (j["cord-theme"] == null && j["background"] == null)) return null;
        var d = new CustomTheme();
        string Col(string k, string def) => j[k]?.GetValueKind() == System.Text.Json.JsonValueKind.String && System.Text.RegularExpressions.Regex.IsMatch(j[k]!.GetValue<string>(), "^#[0-9a-fA-F]{6}$") ? j[k]!.GetValue<string>() : def;
        var grad = j["gradient"]?.GetValueKind() == System.Text.Json.JsonValueKind.String ? j["gradient"]!.GetValue<string>() : "";
        if (!grad.Split(',', StringSplitOptions.TrimEntries).All(x => System.Text.RegularExpressions.Regex.IsMatch(x, "^#[0-9a-fA-F]{6}$"))) grad = "";
        var name = j["name"]?.GetValueKind() == System.Text.Json.JsonValueKind.String ? j["name"]!.GetValue<string>().Trim() : "";
        return new CustomTheme
        {
            Id = "c" + DateTime.UtcNow.Ticks.ToString("x"), Name = name.Length > 0 ? name[..Math.Min(30, name.Length)] : "Imported theme",
            Accent = Col("accent", d.Accent), Background = Col("background", d.Background), Sidebar = Col("sidebar", d.Sidebar), ServerList = Col("serverList", d.ServerList),
            Input = Col("input", d.Input), Text = Col("text", d.Text), Muted = Col("muted", d.Muted), Gradient = grad,
            Angle = j["angle"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number ? Math.Clamp(j["angle"]!.GetValue<int>(), 0, 360) : 135,
        };
    }
}
