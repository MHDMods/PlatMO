using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Cord.App.Ui;
using Cord.Client;
using static Cord.App.Ui.K;

namespace Cord.App.Views;

/// <summary>0.0.29: slash commands of bots, dates, and link previews that can be taken away.</summary>
public sealed partial class ChatPane
{
    // ---------- slash commands ----------
    /// <summary>One of the app's own commands. Do null: the text after it is changed (SlashText).</summary>
    private sealed record AppCommand(string Name, string Icon, string About, Action? Do);
    /// <summary>What the app itself does after "/". A bot's command with the same name comes first.</summary>
    private List<AppCommand> AppCommands()
    {
        var ch = _c.ChannelOf(Channel.Id) ?? Channel; var l = new List<AppCommand>(); if (ch.IsForum) return l;
        void Add(string name, string icon, string about, Action? a, bool may = true) { if (may) l.Add(new(name, icon, about, a)); }
        Action Expr(string k) => () => { _lastExpr = k; if (_expr != null) OpenExpressions(_expr); };
        Add("upload", "upload", "Upload a file", () => _ = PickFiles(), ch.IsDm || ch.Can(Perm.AttachFiles));
#if PHONE
        Add("photo", "photo", "Take a photo", () => _ = FromCamera(false), ch.IsDm || ch.Can(Perm.AttachFiles));
#endif
        Add("poll", "poll", "Create a poll", PollDialog, ch.IsDm || ch.Can(Perm.CreatePolls));
        Add("date", "calendar", "Insert a date everyone sees in their own time", DateDialog);
        Add("emoji", "smile", "Pick an emoji", Expr("e")); Add("sticker", "sticker", "Send a sticker", Expr("s")); Add("gif", "gif", "Send a GIF", Expr("g"));
        Add("voice", "mic", "Record a voice message", StartRecording, ch.IsDm || ch.Can(Perm.SendVoice));
        Add("spoiler", "eye-off", "Hide your text until people click it", null);
        Add("once", "once", "Your next message can be opened one time", () => { _onceNext = true; PaintTools(); FocusBox(); Toasts.Show("View once: each person can open your next message one time"); });
        Add("silent", Settings.P.HideTyping ? "keyboard-off" : "keyboard", Settings.P.HideTyping ? "Let others see you typing again" : "Hide that you are typing", () => { Settings.Update(p => p.HideTyping = !p.HideTyping); Toasts.Show(Settings.P.HideTyping ? "Silent typing on: nobody sees you typing." : "Silent typing off."); });
        if (Srv is { } s)
        {
            Add("invite", "user-plus", "Invite people to this server", () => _main.ShowInvite(s), s.Invite.Length > 0);
            Add("nick", "edit", "Change your nickname in this server", () => _main.EditNick(s, _c.Me), s.Can(Perm.ChangeNick) || s.Can(Perm.ManageNicks));
            Add("events", "calendar", "See the events of this server", () => _main.EventsDialog(s.Id));
        }
        Add("search", "search", "Search messages", () => _main.OpenSearch("c")); Add("settings", "settings", "Open your settings", () => _main.OpenUserSettings());
        var had = _c.CommandsIn(ch.Id).Select(c => c.Name).ToHashSet(); l.RemoveAll(a => had.Contains(a.Name)); return l;
    }
    /// <summary>"/spoiler text" becomes the hidden text itself.</summary>
    private string SlashText(string x)
    {
        var m = Regex.Match(x, @"^/spoiler\s+([\s\S]+)$", RegexOptions.IgnoreCase); if (!m.Success || AppCommands().All(a => a.Name != "spoiler")) return x;
        return string.Join("\n", m.Groups[1].Value.Replace("|", "").Split('\n').Select(l => l.Trim().Length == 0 ? "" : "||" + l.Trim() + "||"));
    }
    private void CommandForm(BotCommand c, Dictionary<string, string> given)
    {
        if (c.Options.Count == 0) { _c.UseCommand(Channel.Id, c, new()); return; }
        var values = new Dictionary<string, string>(given); var fields = new List<Control>(); var boxes = new List<(CommandOption O, Control In)>();
        foreach (var o in c.Options)
        {
            Control input;
            if (o.Choices is { } ch)
            { if (!ch.Contains(values.GetValueOrDefault(o.Name, ""))) values[o.Name] = o.Needed && ch.Count > 0 ? ch[0] : ""; input = SettingsShell.Combo((o.Needed ? ch : ch.Prepend("")).Select(x => (x, x.Length > 0 ? x : "Not set")), values[o.Name], v => values[o.Name] = v); }
            else { var t = Input(given.GetValueOrDefault(o.Name, ""), o.About, 1000); t.TextChanged += (_, _) => values[o.Name] = t.Text ?? ""; input = t; }
            boxes.Add((o, input)); fields.Add(SettingsShell.Field(o.Name + (o.Needed ? "" : " (optional)"), input, o.Choices != null && o.About.Length > 0 ? o.About : null));
        }
        var d = Dialog.Form("/" + c.Name, c.About.Length > 0 ? c.About : null, fields, "Send", () =>
        {
            foreach (var (o, i) in boxes) if (o.Needed && values.GetValueOrDefault(o.Name, "").Trim().Length == 0) { i.Focus(); return false; }
            _c.UseCommand(Channel.Id, c, values.Where(v => v.Value.Trim().Length > 0).ToDictionary(v => v.Key, v => v.Value.Trim())); return true;
        });
        if (boxes[0].In is TextBox first) Dispatcher.UIThread.Post(() => first.Focus(), DispatcherPriority.Background);
    }
    /// <summary>"/name something" typed out: true when it was a command (nothing else is sent then).</summary>
    private bool SlashTyped(string x)
    {
        var m = Regex.Match(x, @"^/([\w-]{1,32})(?:\s+([\s\S]+))?$"); if (!m.Success || _c.CommandsIn(Channel.Id).FirstOrDefault(k => k.Name == m.Groups[1].Value.ToLowerInvariant()) is not { } c)
        {
            if (!m.Success || m.Groups[2].Value.Length > 0 || AppCommands().FirstOrDefault(a => a.Name == m.Groups[1].Value.ToLowerInvariant()) is not { } own) return false;
            if (own.Do == null) Toasts.Show("Write your text after /" + own.Name); else Dispatcher.UIThread.Post(own.Do); return true;
        }
        var rest = m.Groups[2].Value.Trim(); var given = new Dictionary<string, string>(); var need = c.Options.Where(o => o.Needed).ToList();
        if (rest.Length > 0) foreach (var o in c.Options) if (Regex.Match(rest, @"(?:^|\s)" + Regex.Escape(o.Name) + @":(\S+)") is { Success: true } v) given[o.Name] = v.Groups[1].Value;
        if (rest.Length > 0 && given.Count == 0 && c.Options.Count > 0) given[(need.FirstOrDefault() ?? c.Options[0]).Name] = rest;
        if (need.All(o => given.ContainsKey(o.Name)) && (rest.Length > 0 || c.Options.Count == 0) && c.Options.All(o => o.Choices == null || !given.TryGetValue(o.Name, out var g) || o.Choices.Contains(g))) _c.UseCommand(Channel.Id, c, given); else CommandForm(c, given);
        return true;
    }
    /// <summary>The line above a bot's answer: who used which command.</summary>
    private Control UsedCommand(CommandUse u) => Row(6, new Glyph("text", 14) { VerticalAlignment = VerticalAlignment.Center }, T((u.User == _c.Me ? "You" : _c.NameIn(Channel.ServerId, u.User)) + " used", "muted", "small"), T("/" + u.Name, "small").With(t => t.FontWeight = Avalonia.Media.FontWeight.SemiBold));
    private Control OnlyYou(Message m) => Row(6, new Glyph("eye", 14) { VerticalAlignment = VerticalAlignment.Center, Stroke = K.Brush(m.NoAnswer ? "Danger" : "Muted") }, T("Only you can see this.", m.NoAnswer ? "danger" : "muted", "small").With(t => t.VerticalAlignment = VerticalAlignment.Center), Btn("Dismiss", () => _c.Dismiss(m), "link").With(b => b.FontSize = 12));

    // ---------- dates ----------
    private void DateDialog()
    {
        var w = new WhenInput(Dates.NextHour()); var style = "f"; var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        void Paint() { if (w.Value is { } v) host.Content = SettingsShell.Combo(Dates.Styles.Select(s => (s.Key, Dates.Text(Dates.Ms(v) / 1000, s.Key))), style, x => style = x); }
        w.Changed += Paint; Paint();
        Dialog.Form("Insert a Date", null, new Control[] { SettingsShell.Field("Date and time", w), SettingsShell.Field("How it looks", host), Hint("Everyone sees it in their own time zone. Yours is " + Dates.Zone + ".") }, "Insert", () =>
        {
            if (w.Value is not { } v) { Toasts.Show("Pick a date"); return false; }
            var t = _box.Text ?? ""; var at = Math.Clamp(_box.CaretIndex, 0, t.Length); var x = $"<t:{Dates.Ms(v) / 1000}:{style}> "; _box.Text = t[..at] + x + t[at..]; _box.CaretIndex = at + x.Length; Dispatcher.UIThread.Post(FocusBox); return true;
        });
    }

    // ---------- link previews off and on again (the links stay) ----------
    private bool MayHidePreviews(Message m) => m.System == 0 && !m.OnlyYou && !m.Sending && m.NoEmbed != 1 && m.Text.Contains("http") && Urls.IsMatch(m.Text) && !IsGif(m.Text) && (m.UserId == _c.Me || !Channel.IsDm && (_c.ChannelOf(Channel.Id)?.Can(Perm.ManageMessages) ?? false));
    private async void HidePreviews(Message m) { if (_shiftHeld || await Dialog.Confirm("Remove the preview?", "The link stays in the message. You can bring the preview back from the message menu.", "Remove")) _c.HidePreviews(m.Id, true); }
}
