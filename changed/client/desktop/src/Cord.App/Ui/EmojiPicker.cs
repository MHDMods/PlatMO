using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static Cord.App.Ui.K;

namespace Cord.App.Ui;

/// <summary>A small popup next to a control that closes when you click elsewhere.</summary>
public static class Pop
{
    public sealed class Handle(Action close) { public void Close() => close(); }
    /// <summary>How a picker puts its content on the screen: in its own popup, or in a tab of one that is already open.</summary>
    public delegate Handle Shower(Control anchor, Control content);
    public static Handle Show(Control anchor, Control content, PlacementMode at = PlacementMode.TopEdgeAlignedLeft)
    {
        if (Sys.Phone)
        { // a phone has no room next to a button: it slides over the bottom of the screen
            content.Margin = new Thickness(content.Margin.Left < 0 ? 0 : 12);
            var l = Overlay.Show(content); l.Card.VerticalAlignment = VerticalAlignment.Bottom; l.Card.HorizontalAlignment = HorizontalAlignment.Stretch; l.Card.Margin = new Thickness(6);
            return new Handle(l.Close);
        }
        var f = new Flyout { Content = content, Placement = at, ShowMode = FlyoutShowMode.Standard };
        f.ShowAt(anchor);
        return new Handle(f.Hide);
    }
}

/// <summary>The emoji list (client/emoji.txt, shared with the website) and a picker with search, categories and skin tones.</summary>
public static class Emoji
{
    public sealed record Item(string E, string Name, bool Tones);
    public sealed record Group(string Name, List<Item> Items);
    private static List<Group>? _groups;
    public static List<Group> Groups => _groups ??= Load();
    private static List<Group> Load()
    {
        var l = new List<Group>();
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Cord.emoji.txt");
        if (s == null) return l;
        using var r = new StreamReader(s);
        Group? g = null;
        while (r.ReadLine() is { } line)
        {
            if (line.Length == 0 || line.StartsWith("# ")) continue;
            if (line[0] == '#' && !line.Contains('\t')) { l.Add(g = new Group(line[1..], new())); continue; } // a group ("#️⃣" keycap lines have tabs)
            var p = line.Split('\t');
            if (g != null && p.Length >= 2) g.Items.Add(new Item(p[0], p[1], p.Length > 2 && p[2] == "1"));
        }
        return l;
    }
    private static readonly string[] Skins = { "", "\U0001F3FB", "\U0001F3FC", "\U0001F3FD", "\U0001F3FE", "\U0001F3FF" };
    public static string WithSkin(Item x)
    {
        if (!x.Tones || Settings.P.SkinTone <= 0) return x.E;
        var e = x.E.Replace("\uFE0F", "");
        var first = char.IsSurrogatePair(e, 0) ? 2 : 1;
        return e[..first] + Skins[Math.Clamp(Settings.P.SkinTone, 0, 5)] + e[first..];
    }
    private static HashSet<string>? _all;
    /// <summary>Only emoji that are in the list count (an older list had more; those drop out of "Frequently used").</summary>
    private static bool InList(string e) { _all ??= Groups.SelectMany(g => g.Items.Select(i => i.E)).ToHashSet(); return _all.Contains(e) || _all.Contains(System.Text.RegularExpressions.Regex.Replace(e, "\uD83C[\uDFFB-\uDFFF]", "")); }
    public static List<string> Recent { get { var r = Settings.P.RecentEmoji.Where(InList).ToList(); return r.Count > 0 ? r : new() { "👍", "❤️", "🔥", "🎉", "💯", "✅" }; } }
    private static void Use(string e) { var r = Recent.Where(x => x != e).ToList(); r.Insert(0, e); Settings.P.RecentEmoji = r.Take(24).ToList(); Settings.Save(); }

#if PHONE
    public static readonly FontFamily Font = CordApp.UiFont; // a phone finds its emojis by itself, see Emojis.cs
#else
    public static readonly FontFamily Font = new("Segoe UI Emoji, Apple Color Emoji, Noto Color Emoji, sans-serif");
#endif

    /// <summary>Opens the picker above a control; pick gets the chosen emoji. hidden leaves out emojis the server's content filter blocks.
    /// notes5: themed like the rest of the app (and the website): category tabs down the left, every category in one
    /// scrolling list with its heading, and a preview of the emoji under the pointer at the bottom.</summary>
    public static void Open(Control anchor, Action<string> pick, Func<string, bool>? hidden = null, Pop.Shower? show = null)
    {
        Pop.Handle? pop = null;
        var q = Input("", "Find the perfect emoji", 40);
        var list = new StackPanel { Spacing = 0 };
        var scroll = new ScrollViewer { Content = list, Height = 330, Width = 352, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(6, 4, 8, 4) };
        var tabs = new StackPanel { Spacing = 2 };
        var big = new TextBlock { Text = "🙂", FontFamily = Font, FontSize = 28, VerticalAlignment = VerticalAlignment.Center };
        var name = T("Pick an emoji", "").With(t => { t.FontWeight = FontWeight.SemiBold; t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; });
        var heads = new List<Control>();
        // notes5.1: opens without lag: light cells (a Border with the emoji, no Button and no tooltip; the name shows at the bottom),
        // and only the first categories are made straight away; the others follow a moment later, one at a time
        var hover = K.Brush("Hover");
        Control Cell(string e, string n)
        {
            var b = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
                Child = new TextBlock { Text = e, FontFamily = Font, FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            b.PointerEntered += (_, _) => { b.Background = hover; big.Text = e; name.Text = ":" + n.Replace(' ', '_') + ":"; };
            b.PointerExited += (_, _) => b.Background = Brushes.Transparent;
            b.PointerReleased += (_, ev) => { ev.Handled = true; Use(e); pop?.Close(); pick(e); };
            return b;
        }
        WrapPanel Grid() => new() { ItemWidth = 40, ItemHeight = 40 };
        bool Shown(string e) => hidden == null || !hidden(e);
        var fillVersion = 0;
        TextBlock Head(string text) => T(text.ToUpperInvariant(), "label").With(t => t.Margin = new Thickness(2, 10, 0, 4));
        void Fill()
        {
            list.Children.Clear(); heads.Clear(); fillVersion++;
            var f = (q.Text ?? "").Trim().ToLowerInvariant();
            if (f.Length > 0)
            {
                var g = Grid();
                foreach (var x in Groups.SelectMany(g => g.Items).Where(x => x.Name.Contains(f)).Take(300)) { var e = WithSkin(x); if (Shown(e)) g.Children.Add(Cell(e, x.Name)); }
                list.Children.Add(g.Children.Count == 0 ? Hint("No emoji found").Margin(4, 10, 0, 0) : g);
            }
            else
            {
                var h0 = Head("Frequently used"); heads.Add(h0); list.Children.Add(h0);
                var g0 = Grid(); foreach (var e in Recent) if (Shown(e)) g0.Children.Add(Cell(e, e)); list.Children.Add(g0);
                var later = new List<(WrapPanel, List<(string, string)>)>();
                foreach (var grp in Groups)
                {
                    var h = Head(grp.Name); heads.Add(h); list.Children.Add(h);
                    var items = grp.Items.Select(x => (WithSkin(x), x.Name)).Where(x => Shown(x.Item1)).ToList();
                    var g = Grid(); g.Height = Math.Ceiling(items.Count / 8.0) * 40; list.Children.Add(g); // keeps its place (and the scroll bar right) before it's filled
                    later.Add((g, items));
                }
                void FillGroup(int i) { var (g, items) = later[i]; foreach (var (e, n) in items) g.Children.Add(Cell(e, n)); g.Height = double.NaN; }
                FillGroup(0);
                var v = ++fillVersion;
                void Next(int i)
                {
                    if (i >= later.Count || v != fillVersion) return;
                    FillGroup(i);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => Next(i + 1), Avalonia.Threading.DispatcherPriority.Background);
                }
                Avalonia.Threading.Dispatcher.UIThread.Post(() => Next(1), Avalonia.Threading.DispatcherPriority.Background);
            }
            scroll.Offset = default;
            Mark(0);
        }
        void Mark(int k) { for (var i = 0; i < tabs.Children.Count; i++) if (tabs.Children[i] is Button b) { b.Opacity = i == k ? 1 : 0.5; b.Background = i == k ? K.Brush("Selected") : Brushes.Transparent; } }
        for (var i = -1; i < Groups.Count; i++)
        {
            var idx = i + 1;
            var e = i < 0 ? "🕘" : Groups[i].Items.FirstOrDefault()?.E ?? "?";
            var b = new Button { Content = new TextBlock { Text = e, FontFamily = Font, FontWeight = FontWeight.Normal, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center }, Width = 36, Height = 32, Padding = new Thickness(0), Classes = { "tool" }, CornerRadius = new CornerRadius(6) };
            ToolTip.SetTip(b, i < 0 ? "Frequently used" : Groups[i].Name);
            b.Click += (_, ev) =>
            {
                ev.Handled = true;
                if ((q.Text ?? "").Length > 0) q.Text = "";
                if (idx < heads.Count && heads[idx].TranslatePoint(default, list) is { } p) scroll.Offset = new Vector(0, p.Y - 4);
                Mark(idx);
            };
            tabs.Children.Add(b);
        }
        scroll.ScrollChanged += (_, _) =>
        {
            if (heads.Count == 0) return;
            var k = 0;
            for (var i = 0; i < heads.Count; i++) if (heads[i].TranslatePoint(default, list) is { } p && p.Y <= scroll.Offset.Y + 8) k = i;
            Mark(k);
        };
        var tones = new StackPanel { Orientation = Orientation.Horizontal };
        string[] hands = { "✋", "✋🏻", "✋🏼", "✋🏽", "✋🏾", "✋🏿" };
        void PaintTones()
        {
            tones.Children.Clear();
            for (var i = 0; i < 6; i++)
            {
                var t = i;
                var b = new Button { Content = new TextBlock { Text = hands[i], FontFamily = Font, FontWeight = FontWeight.Normal, FontSize = 15 }, Padding = new Thickness(2), Classes = { "tool" }, Opacity = Settings.P.SkinTone == i ? 1 : 0.45 };
                ToolTip.SetTip(b, i == 0 ? "Default skin tone" : $"Skin tone {i}");
                b.Click += (_, ev) => { ev.Handled = true; Settings.P.SkinTone = t; Settings.Save(); PaintTones(); Fill(); };
                tones.Children.Add(b);
            }
        }
        q.TextChanged += (_, _) => Fill();
        PaintTones(); Fill();
        var top = new Border { Background = K.Brush("Side"), Padding = new Thickness(10), BorderBrush = K.Brush("Divider"), BorderThickness = new Thickness(0, 0, 0, 1), Child = Cols("*,Auto", q, tones.Margin(6, 0, 0, 0)) };
        var side = new Border { Background = K.Brush("Side"), Padding = new Thickness(4, 6), BorderBrush = K.Brush("Divider"), BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { Content = tabs, Height = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden } };
        var foot = new Border { Background = K.Brush("Side"), Padding = new Thickness(12, 8), MinHeight = 46, BorderBrush = K.Brush("Divider"), BorderThickness = new Thickness(0, 1, 0, 0), Child = Row(10, big, name) };
        var content = new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = K.Brush("Panel"), Child = Rows("Auto,Auto,Auto", top, Cols("Auto,*", side, scroll), foot), Margin = new Thickness(show == null ? -8 : 0) };
        pop = show == null ? Pop.Show(anchor, content) : show(anchor, content);
        if (!Sys.Phone) Avalonia.Threading.Dispatcher.UIThread.Post(() => q.Focus());
    }
}