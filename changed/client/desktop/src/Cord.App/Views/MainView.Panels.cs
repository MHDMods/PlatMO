using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Cord.App.Ui;
using Cord.Client;
using static Cord.App.Ui.K;

namespace Cord.App.Views;

/// <summary>0.0.29: the size of the side panels, the text chat of voice channels, and saying yes to a QR code.</summary>
public sealed partial class MainView
{
    private void InitNew()
    {
        C.RailChanged += RenderRail; C.EventsChanged += sid => { if (sid == _server) RenderSide(); }; C.VoiceChanged += _ => RailVoicesMaybe(); Voice.Changed += RailVoicesMaybe; RailDrag();
        RichText.ChannelOf = id => C.ChannelOf(id) is { } c ? (c.IsVoice ? "" : "#") + c.Name : null; RichText.ChannelClicked += GoToChannel;
#if PHONE
        C.Ready += OfferQr;
#endif
    }
    private void GoToChannel(int id) { if (_w.Client != C) return; if (C.ChannelOf(id) is not { } c) { Toasts.Show("You can't see this channel."); return; } if (c.IsPost) GoToPost(c.ServerId ?? 0, id); else Open(c.ServerId ?? 0, id); }

    // ---------- sizes: drag the line between the panels, double click for the normal size ----------
    /// <summary>dir: 1 when the panel is left of the line, -1 when it is right of it.</summary>
    private Control Grip(Control panel, double min, double max, double normal, int dir, Func<double> saved, Action<double> save)
    {
        void Set(double w) => panel.Width = Math.Round(Math.Clamp(w, min, Math.Max(min, Math.Min(max, (Bounds.Width > 0 ? Bounds.Width : 5000) - 560))));
        var start = saved(); panel.Width = start > 0 ? Math.Clamp(start, min, max) : normal;
        var g = new Border { Width = 8, Margin = dir > 0 ? new Thickness(-4, 0) : new Thickness(-4, 0), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeWestEast), Child = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Center }, ZIndex = 5 }.Tip("Drag to change the size, double click for the normal size");
        var line = (Border)g.Child!; double x = 0, w0 = 0; var down = false; ToolTip.SetShowDelay(g, 900);
        g.PointerEntered += (_, _) => line.Background = K.Brush("Accent"); g.PointerExited += (_, _) => { if (!down) line.Background = null; };
        g.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(g).Properties.IsLeftButtonPressed) return; e.Handled = true; if (e.ClickCount == 2) { down = false; panel.Width = normal; save(0); return; }
            down = true; x = e.GetPosition(this).X; w0 = panel.Bounds.Width; e.Pointer.Capture(g);
        };
        g.PointerMoved += (_, e) => { if (down) Set(w0 + dir * (e.GetPosition(this).X - x)); };
        void End() { if (!down) return; down = false; line.Background = null; if (Math.Abs(panel.Width - w0) > 0.5) save(panel.Width); }
        g.PointerReleased += (_, e) => { e.Pointer.Capture(null); End(); }; g.PointerCaptureLost += (_, _) => End();
        g.Bind(IsVisibleProperty, panel.GetObservable(IsVisibleProperty)); return g;
    }

    // ---------- the text chat of a voice channel ----------
    internal static bool VoiceChatOn => Settings.P.VoiceChat;
    /// <summary>The messages of this channel are on the screen when it is open.</summary>
    private bool ChatShown(int cid) => VoiceChatOn || C.ChannelOf(cid) is not { IsVoice: true };
    private void ShowVoiceChat(int cid) { if (!ChatShown(cid)) Settings.Update(p => p.VoiceChat = true); }
    private void ToggleVoiceChat() { Settings.Update(p => p.VoiceChat = !p.VoiceChat); if (VoiceChatOn) C.MarkRead(_channel); RenderRail(); RenderSide(); RenderHeader(); RefreshPane(true); }

    /// <summary>A voice channel with its chat next to it (on a phone the chat is underneath, like in a direct message with a call).</summary>
    private sealed class VoiceLayout : Grid
    {
        public ChatPane Chat { get; }
        public VoiceLayout(MainView main, Control call, ChatPane chat)
        {
            Chat = chat; ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"); var box = new Border { BorderBrush = K.Brush("Line"), BorderThickness = new Thickness(1, 0, 0, 0), Child = chat };
            var grip = main.Grip(box, 260, 900, 400, -1, () => Settings.P.VoiceChatWidth, w => Settings.Update(p => p.VoiceChatWidth = w)); SetColumn(call, 0); SetColumn(grip, 1); SetColumn(box, 2); Children.Add(call); Children.Add(box); Children.Add(grip);
            SizeChanged += (_, e) => box.MaxWidth = Math.Max(240, e.NewSize.Width * 0.6);
        }
    }
    private Control VoicePane(Channel ch, Control call)
    {
        if (!VoiceChatOn || !ch.Can(Perm.View)) return call;
        var chat = new ChatPane(this, C, ch); return Sys.Phone ? new DmLayout(call, chat) : new VoiceLayout(this, call, chat);
    }

    // ---------- log in on another device with a QR code ----------
    /// <summary>text: what the code says. Asks first, and shows which device it is.</summary>
    internal async void ApproveQr(string text)
    {
        if (QrLogin.Read(text) is not { } q) { Toasts.Show("That is not a log in code.", true); return; }
        if (!string.Equals(q.Host, C.Api.Server.Authority, StringComparison.OrdinalIgnoreCase)) { Toasts.Show("That code is from another server.", true); return; }
        try
        {
            var (device, address) = await C.Api.QrLook(C.Token, q.Id); var yes = false;
            Dialog.Form("Log in on another device?", "Only say yes if you are looking at this code on your own screen. Whoever shows it gets into your account.",
                new Control[] { ItemCard(Cols("Auto,*", new Glyph("screen", 28) { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center }, Col(2, T(device.Length > 0 ? device : "Unknown device", "name"), Hint(address.Length > 0 ? "Address: " + address : "Unknown address")))) }, "Yes, Log In", () => { yes = true; _ = Go(); return true; })
                .Closed += () => { if (!yes) _ = C.Api.QrNo(C.Token, q.Id); };
        }
        catch (Exception e) { Toasts.Show(e.Message, true); }
        async Task Go() { try { await C.ApproveQr(q.Id, q.Key); Toasts.Show("The other device is logged in."); } catch (Exception e) { Toasts.Show(e.Message, true); } }
    }
    /// <summary>Password and Security: how to log in somewhere else with this device.</summary>
    private async void QrHelp()
    {
#if PHONE
        const string how = "Open the log in page on the other device: it shows a code. Point your phone's camera app at it, open the link it shows, and press Open in the App. If your camera can't read codes, paste the link here.";
#else
        const string how = "Open the log in page on the other device: it shows a code. Scan it with a phone that is logged in. If you have the link of the code, you can also paste it here.";
#endif
        if (await Dialog.Prompt("Log In Another Device", how, "Link of the code", "", "Continue", max: 300) is { } t && t.Trim().Length > 0) ApproveQr(t);
    }
#if PHONE
    /// <summary>A code's link opened the app: asked as soon as it is connected.</summary>
    internal static string? WaitingQr { get; set; }
    internal void OfferQr() { if (WaitingQr is not { } q || C.Me == 0) return; WaitingQr = null; ApproveQr(q); }
#endif
}
