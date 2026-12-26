using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Cord.App.Ui;
using Cord.Client;
using Cord.Media.Audio;
using static Cord.App.Ui.K;

namespace Cord.App.Views;

/// <summary>Spec 2 message box tools: the format toolbar, silent typing, and recording voice messages.</summary>
public sealed partial class ChatPane
{
    private Border? _inner;
    private Grid? _composeRow;
    private StackPanel? _tools;
    private readonly Border _fmtBar = new() { IsVisible = false, Padding = new Thickness(8, 6), Margin = new Thickness(0, 0, 0, 4), CornerRadius = new CornerRadius(8), Classes = { "replybar" } };

    /// <summary>A message's text as you see it: without what the server filters, and without gen Z words if the server removes them or you hid them.</summary>
    private string Shown(string text)
    {
        var x = Srv?.Filter.Clean(text) ?? text;
        return Settings.P.HideGenZ || Srv is { Filter.GenZ: true } ? Profanity.CleanGenZ(x) : x;
    }

    private Control BuildTools()
    {
        _tools = Row(0);
        _tools.VerticalAlignment = VerticalAlignment.Center;
        PaintTools();
        return _tools;
    }

    private void PaintTools()
    {
        if (_tools == null) return;
        _tools.Children.Clear();
        AddNoteTools();
        var ch = _c.ChannelOf(Channel.Id) ?? Channel;
        if ((ch.IsDm || ch.Can(Perm.SendVoice)) && !ch.IsForum) _tools.Children.Add(Ic("mic", "Record a voice message", StartRecording, 20, "tool"));
        AddExpressionTools(ch); // view once, while it's on (ChatPane.Expressions.cs)
        foreach (var b in _tools.Children.OfType<Button>()) { b.Classes.Add("sq"); b.Margin = new Thickness(6, 0, 0, 0); } // square toolbar buttons (PlatMO)
    }

    // ---------- formatting ----------
    private static readonly (string label, string tip, string open, string close, bool line)[] Formats =
    {
        ("B", "Bold (Ctrl+B)", "**", "**", false), ("I", "Italic (Ctrl+I)", "*", "*", false), ("U", "Underline (Ctrl+U)", "__", "__", false),
        ("S", "Strikethrough", "~~", "~~", false), ("H1", "Big heading", "# ", "", true), ("H2", "Medium heading", "## ", "", true), ("H3", "Small heading", "### ", "", true),
        ("❝", "Quote", "> ", "", true), ("</>", "Code", "`", "`", false), ("{ }", "Code block", "```\n", "\n```", false), ("||", "Spoiler", "||", "||", false),
    };

    private Control BuildFormatBar()
    {
        var row = new WrapPanel();
        foreach (var f in Formats)
        {
            var b = Btn(T(f.label, "").With(t => { if (f.label == "I") t.FontStyle = FontStyle.Italic; if (f.label == "U") t.TextDecorations = TextDecorations.Underline; if (f.label == "S") t.TextDecorations = TextDecorations.Strikethrough; }),
                () => { if (f.line) LinePrefix(f.open); else Surround(f.open, f.close); }, "fmt").Tip(f.tip);
            b.Margin = new Thickness(0, 0, 4, 0);
            row.Children.Add(b);
        }
        row.Children.Add(Hint("Select text, then pick a style.").With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(8, 0); }));
        _fmtBar.Child = row;
        return _fmtBar;
    }

    /// <summary>Wraps the selection (or the caret) in markers like ** **.</summary>
    private void Surround(string open, string? close = null)
    {
        close ??= open;
        var text = _box.Text ?? "";
        int a = Math.Min(_box.SelectionStart, _box.SelectionEnd), b = Math.Max(_box.SelectionStart, _box.SelectionEnd);
        a = Math.Clamp(a, 0, text.Length); b = Math.Clamp(b, 0, text.Length);
        if (a == b) a = b = Math.Clamp(_box.CaretIndex, 0, text.Length);
        _box.Text = text[..a] + open + text[a..b] + close + text[b..];
        _box.SelectionStart = a + open.Length; _box.SelectionEnd = b + open.Length;
        _box.Focus();
    }

    /// <summary>Starts the current line with a marker like "# " (pressing it again removes it).</summary>
    private void LinePrefix(string prefix)
    {
        var text = _box.Text ?? "";
        var caret = Math.Clamp(_box.CaretIndex, 0, text.Length);
        var start = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        var line = text[start..];
        foreach (var p in new[] { "### ", "## ", "# ", "> " }) if (line.StartsWith(p)) { text = text.Remove(start, p.Length); caret -= p.Length; if (p == prefix) { _box.Text = text; _box.CaretIndex = Math.Max(start, caret); _box.Focus(); return; } break; }
        _box.Text = text.Insert(start, prefix);
        _box.CaretIndex = Math.Max(start, caret) + prefix.Length;
        _box.Focus();
    }

    // ---------- voice messages ----------
    private IAudioInput? _rec;
    private readonly List<short> _recSamples = new();
    private int _recRate = 48000;
    private float _recLevel;
    private bool _recOnce; // each person can listen to it once
    private bool _recOn; private int _recTurn; // the bar shows at once; the microphone opens behind it

    private void StartRecording()
    {
#if PHONE
        if (!MainActivity.Has(Permit.Mic)) { _ = AskFirst(); return; }
        async Task AskFirst() { if (await MainActivity.Ask(Permit.Mic)) StartRecording(); else Toasts.Show("Allow the microphone to record a voice message.", true); }
#endif
        var audio = _main.Voice.Audio;
        if (audio == null) { Toasts.Show("Recording voice messages needs Windows.", true); return; }
        if (_recOn) return;
        _recOn = true; var turn = ++_recTurn; _recLevel = 0; lock (_recSamples) _recSamples.Clear();
        IAudioInput Open()
        {
            IAudioInput mic;
#if PHONE
            mic = audio is PhoneAudio phone ? phone.OpenRecorder(Settings.P.InputDevice) : audio.OpenMicrophone(Settings.P.InputDevice);
#else
            mic = audio.OpenMicrophone(Settings.P.InputDevice);
#endif
            mic.Samples += (buf, ch, rate) =>
            {
                if (turn != _recTurn) return; _recRate = rate;
                var s = buf.Span; float peak = 0;
                lock (_recSamples)
                    for (int i = 0; i + ch - 1 < s.Length; i += ch)
                    {
                        float v = 0; for (int c = 0; c < ch; c++) v += s[i + c];
                        v /= ch; peak = Math.Max(peak, Math.Abs(v));
                        _recSamples.Add((short)Math.Clamp(v * 32767, -32768, 32767));
                    }
                _recLevel = Math.Max(peak, _recLevel * 0.9f);
            };
            mic.Failed += e => Dispatcher.UIThread.Post(() => { if (turn != _recTurn) return; Toasts.Show("Microphone stopped: " + e, true); StopRecording(false); });
            try { mic.Start(); } catch { mic.Dispose(); throw; }
            return mic;
        }
        async Task Begin()
        {
            try
            {
                var mic = Sys.Phone ? await Task.Run(Open) : Open(); // a phone can take half a second for it
                if (turn == _recTurn) _rec = mic; else _ = Task.Run(mic.Dispose); // cancelled meanwhile
            }
            catch (Exception e) { if (turn != _recTurn) return; StopRecording(false); Toasts.Show("Couldn't open your microphone: " + e.Message, true); }
        }
        var time = T("0:00", "").With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.FontWeight = FontWeight.SemiBold; t.MinWidth = 40; });
        var level = new ProgressBar { Minimum = 0, Maximum = 1, MinWidth = 0, Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            if (turn != _recTurn) { timer.Stop(); return; }
            TimeSpan t; lock (_recSamples) t = TimeSpan.FromSeconds(_recSamples.Count / (double)_recRate); // what is really recorded
            time.Text = CallTime(t); level.Value = Math.Min(1, _recLevel * 2);
            if (t.TotalMinutes >= 10) StopRecording(true); // keep voice messages to 10 minutes
        };
        timer.Start();
        var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = K.Brush("Danger"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) };
        _recOnce = _onceNext; // the "view once" button counts for a recording too
        Button one = null!;
        void PaintOne() { one.Classes.Set("primary", _recOnce); one.Classes.Set("outline", !_recOnce); ToolTip.SetTip(one, _recOnce ? "One time is on: each person can listen to it once" : "One time: each person can listen to it once"); }
        one = Lbl("once", "One time", "", () => { _recOnce = !_recOnce; PaintOne(); }, "outline").With(b => { b.VerticalAlignment = VerticalAlignment.Center; b.Margin = new Thickness(0, 0, 8, 0); });
        PaintOne();
        _inner!.Child = Cols("Auto,Auto,*,Auto,Auto,Auto", dot, time, level, one,
            Btn("Cancel", () => StopRecording(false), "outline").With(b => { b.VerticalAlignment = VerticalAlignment.Center; b.Margin = new Thickness(0, 0, 8, 0); }),
            Lbl("send", "Send", "Send this voice message", () => StopRecording(true), "primary").With(b => { b.Margin = new Thickness(0, 6, 8, 6); }));
        _inner.MinHeight = 46;
        _ = Begin();
    }

    private void StopRecording(bool send)
    {
        if (!_recOn) return;
        _recOn = false; _recTurn++; var rec = _rec; _rec = null;
        if (rec != null) { if (Sys.Phone) _ = Task.Run(rec.Dispose); else try { rec.Dispose(); } catch { } }
        _inner!.Child = _composeRow;
        FocusBox();
        short[] samples; lock (_recSamples) { samples = _recSamples.ToArray(); _recSamples.Clear(); }
        if (!send) return;
        if (samples.Length < _recRate / 2) { Toasts.Show("That was too short to send."); return; }
        var once = _recOnce; var reply = _replyTo?.Id ?? 0; TakeOnce(); _ = Finish(samples, _recRate, once, reply);
    }
    private async Task Finish(short[] samples, int rate, bool once, int reply)
    {
        try { var path = await Task.Run(() => MakeVoiceFile(samples, rate)); await SendVoiceMessage(path, once, reply); }
        catch (Exception e) { Toasts.Show("Couldn't save the recording: " + e.Message, true); }
    }
    private static string MakeVoiceFile(short[] samples, int rate)
    {
        if (Settings.P.Voice.CurrentEffect() is { } vfx && rate == 48000) // the voice changer applies to voice messages too
        {
            var fx = new Cord.Media.Audio.VoiceChanger(); var buf = new float[960];
            for (int o = 0; o + 960 <= samples.Length; o += 960)
            {
                for (int i = 0; i < 960; i++) buf[i] = samples[o + i] / 32768f;
                fx.Process(buf, vfx);
                for (int i = 0; i < 960; i++) samples[o + i] = (short)Math.Clamp(buf[i] * 32767f, -32768, 32767);
            }
        }
        // voice is fine at 16 kHz: a third of the size of 48 kHz (10 minutes is about 19 MB)
        if (rate % 16000 == 0 && rate / 16000 >= 2)
        {
            var k = rate / 16000; var small = new short[samples.Length / k];
            for (int i = 0; i < small.Length; i++) { int sum = 0; for (int j = 0; j < k; j++) sum += samples[i * k + j]; small[i] = (short)(sum / k); }
            samples = small; rate = 16000;
        }
        var path = Path.Combine(Path.GetTempPath(), $"voice-message-{DateTime.Now:yyyyMMdd-HHmmss}-{Math.Max(1, (int)Math.Round(samples.Length / (double)rate))}s.wav");
        File.WriteAllBytes(path, Ringtone.Wav(samples, rate)); return path;
    }

    /// <summary>A recording that couldn't be sent waits here, one for each channel, until it is sent again or deleted.</summary>
    private static readonly Dictionary<int, (string Path, bool Once, int Reply)> Unsent = new();
    private readonly Border _unsent = new() { IsVisible = false, Padding = new Thickness(12, 6, 6, 6), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(8), Background = K.Brush("Side"), BorderBrush = K.Brush("Danger"), BorderThickness = new Thickness(1) };
    private void PaintUnsent()
    {
        var cid = Channel.Id; _unsent.IsVisible = Unsent.TryGetValue(cid, out var u); if (!_unsent.IsVisible) { _unsent.Child = null; return; }
        _unsent.Child = Cols("*,Auto,Auto", T("Voice message not sent", "small").With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.Wrap; }),
            Btn("Delete", () => { Unsent.Remove(cid); try { File.Delete(u.Path); } catch { } PaintUnsent(); }, "outline").With(b => b.Margin = new Thickness(0, 0, 8, 0)),
            Lbl("send", "Send again", "Send this voice message again", () => { if (Unsent.Remove(cid)) { PaintUnsent(); _ = SendVoiceMessage(u.Path, u.Once, u.Reply); } }, "primary"));
    }

    private async Task SendVoiceMessage(string path, bool once, int reply)
    {
        var cid = Channel.Id; var done = false; SetReply(null);
        DispatcherTimer.RunOnce(() => { if (!done) Toasts.Show("Still sending your voice message…"); }, TimeSpan.FromSeconds(4));
        try
        {
            var a = await _c.UploadFor(cid, path, null, CancellationToken.None);
            _c.SendMessage(cid, "", reply, new List<string> { a.Id }, new[] { a }, once);
            _stick = true; try { File.Delete(path); } catch { }
        }
        catch (Exception e)
        {
            if (Unsent.TryGetValue(cid, out var old)) try { File.Delete(old.Path); } catch { }
            Unsent[cid] = (path, once, reply); if (_main.CurrentChat is { } now && now.Channel.Id == cid) now.PaintUnsent();
            Toasts.Show("Couldn't send the voice message: " + e.Message, true); Log.Voice("voice message: " + e.Message);
        }
        finally { done = true; }
    }
}
