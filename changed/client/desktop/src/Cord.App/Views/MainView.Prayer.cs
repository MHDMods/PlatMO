using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using System.Globalization;

using Cord.App.Ui;
using Cord.Client;
using static Cord.App.Ui.K;
using static Cord.App.Ui.SettingsShell;

namespace Cord.App.Views;

/// <summary>Prayer reminder (Settings > Notifications): times worked out on this device from the place you pick, the same as on the website.</summary>
public sealed partial class MainView
{
    private static readonly HashSet<string> PrayDone = new();
    private static Prayer.Times PrayerDay(PrayerOptions o, int add = 0) =>
        Prayer.For(DateOnly.FromDateTime(DateTime.Now).AddDays(add), o.Lat!.Value, o.Lon!.Value, Prayer.MethodFor(o.Method, o.Lat.Value, o.Lon.Value), o.Hanafi);
    private static string Clock(DateTime utc) => utc.ToLocalTime().ToString(ChatPane.TimeFormat(true), CultureInfo.InvariantCulture);

    private static bool _prayAsked;
    /// <summary>The reminders of yesterday, today and tomorrow: one can fall on the other side of midnight.</summary>
    private static IEnumerable<Prayer.Reminder> PrayPlan(PrayerOptions o) => new[] { -1, 0, 1 }.SelectMany(d => Prayer.Plan(PrayerDay(o, d), DateTime.Now.Date.AddDays(d).DayOfWeek == DayOfWeek.Friday, o.Off, o.Before, k => o.Iqama ? o.IqamaOf(k) : 0, o.Jummah));
    /// <summary>When the next reminder comes (UTC), or null.</summary>
    internal static DateTime? NextPrayer() { var o = Settings.P.Prayer.Now; if (!o.On || !o.Ready) return null; var l = PrayPlan(o).Select(r => r.At).Where(t => t > DateTime.UtcNow.AddSeconds(5)).ToList(); return l.Count == 0 ? null : l.Min(); }
#if IOS
    /// <summary>The reminders of the next days. An iPhone shows them itself, also while the app is closed.</summary>
    internal static List<(DateTime At, string Title, string Text)> ComingPrayers()
    {
        var o = Settings.P.Prayer.Now; var l = new List<(DateTime, string, string)>(); if (!o.On || !o.Ready) return l;
        foreach (var r in Enumerable.Range(0, 8).SelectMany(d => Prayer.Plan(PrayerDay(o, d), DateTime.Now.Date.AddDays(d).DayOfWeek == DayOfWeek.Friday, o.Off, o.Before, k => o.Iqama ? o.IqamaOf(k) : 0, o.Jummah)).OrderBy(r => r.At))
        {
            if (r.At <= DateTime.UtcNow.AddSeconds(5)) continue; var soon = r.Kind != "iqama" && r.At < r.For.AddSeconds(-30);
            l.Add((r.At, r.Kind == "iqama" ? "Iqama of " + r.Name : (soon ? "Almost time for " : "Time for ") + r.Name, (r.Kind == "jummah" ? "The khutbah starts at " : r.Kind == "iqama" ? "It starts now, " : soon ? "The adhan is at " : "") + Clock(r.For) + (o.Guessed ? " in " + o.Place : "")));
        }
        return l;
    }
#endif
    internal void PrayTick()
    {
        var o = Settings.P.Prayer.Now; if (!o.On) return;
        if (!o.Ready) { if (!_prayAsked) { _prayAsked = true; Toasts.Show("Prayer reminder: pick your city in Settings > Notifications."); } return; }
        var now = DateTime.UtcNow;
        foreach (var r in PrayPlan(o))
        {
            var late = now - r.At;
            if (late < TimeSpan.Zero || late > TimeSpan.FromMinutes(3) || !PrayDone.Add(r.Key + r.For.Ticks)) continue; // up to 3 minutes late (the computer was asleep), never older
            var min = Math.Max(1, Math.Round((r.For - now).TotalMinutes)); var soon = $"in about {min} minute{(min == 1 ? "" : "s")}";
            var text = (r.Kind == "jummah" ? "Jummah: the khutbah starts " + soon : r.Kind == "iqama" ? "It is time for the iqama of " + r.Name : now < r.For.AddSeconds(-30) ? $"{r.Name} is {soon}" : "It is time for " + r.Name) + " (" + Clock(r.For) + ")" + (o.Guessed ? " in " + o.Place : "");
            if (o.Big)
            {
                var soonNow = r.Kind != "iqama" && now < r.For.AddSeconds(-30); // the card stays a while, so it says a time and not "in 5 minutes"
                PrayerCard.Show(_w, r.Kind == "iqama" ? "Iqama of " + r.Name : (soonNow ? "Almost time for " : "Time for ") + r.Name,
                    (r.Kind == "jummah" ? "The khutbah starts at " : r.Kind == "iqama" ? "It starts now, " : soonNow ? "The adhan is at " : "") + Clock(r.For) + (o.Guessed ? " in " + o.Place : ""));
            }
            else if (Settings.P.Notify) Notifier.Notify("Prayer reminder", text, () => _w.Activate()); else { Notifier.Chime(); Toasts.Show(text); }
        }
    }

    private Control PrayerSettings()
    {
        var host = new ContentControl();
        void Set(Action<PrayerOptions> f, bool redraw = true) { Settings.Update(p => { p.Prayer = p.Prayer.Now; p.Prayer.Chosen = true; p.Prayer.Guessed = false; f(p.Prayer); }); if (redraw) Paint(); }
        Control Mins(string label, int value, Action<int> set)
        {
            var box = Input(value.ToString(CultureInfo.InvariantCulture), "", 3); box.Width = 74;
            void Done() { if (int.TryParse(box.Text, out var n) && n is >= 0 and <= 120) { if (n != value) set(n); } else { box.Text = value.ToString(CultureInfo.InvariantCulture); Toasts.Show("Pick 0 to 120 minutes. 0 means no reminder.", true); } }
            box.LostFocus += (_, _) => Done(); box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Done(); } };
            Avalonia.Automation.AutomationProperties.SetName(box, label);
            return Col(4, T(label, "muted", "small"), box);
        }
        void Paint()
        {
            var o = Settings.P.Prayer.Now;
            var on = Toggle("Prayer reminder", "A reminder for each prayer, worked out from your location.", o.On, v => Set(x => x.On = v));
            if (!o.On) { host.Content = on; return; }
            var hasPlace = o.Ready; var known = Prayer.Cities.FindIndex(c => c.Name == o.Place);
            var cities = new List<(int, string)> { (-1, hasPlace && known < 0 ? "Other place" : "Pick a city…") };
            cities.AddRange(Prayer.Cities.Select((c, i) => (i, c.Name)));
            var city = Combo(cities, hasPlace ? known : -1, i => { if (i >= 0) Set(x => { var c = Prayer.Cities[i]; x.Lat = c.Lat; x.Lon = c.Lon; x.Place = c.Name; }); });
            city.IsTextSearchEnabled = true; // type the first letters to jump to a city
            static string N(double? v) => v?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";
            var lat = Input(N(o.Lat), "Latitude, 25.286", 12); var lon = Input(N(o.Lon), "Longitude, 51.533", 12);
            void Coords()
            {
                if (!double.TryParse(lat.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var la) || !double.TryParse(lon.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var lo) || Math.Abs(la) > 90 || Math.Abs(lo) > 180)
                { Toasts.Show("Type numbers: latitude from -90 to 90, longitude from -180 to 180.", true); return; }
                var (near, km) = Prayer.Nearest(la, lo);
                Set(x => { x.Lat = la; x.Lon = lo; x.Place = km < 60 ? "Near " + near.Name : N(la) + ", " + N(lo); });
            }
            var col = Col(14, on, Field("City", city, (o.Guessed ? $"Found from the country set in {(Sys.Phone ? "your phone" : "Windows")}. Pick another city if it's wrong. " : "") + "Not in the list? Type your coordinates below (" + (Sys.Phone ? "hold" : "right-click") + " your place on any online map to copy them)."),
                Field("Other place", Cols("*,8,*,Auto", lat, null, lon, Btn("Use", Coords, "outline").Margin(8, 0, 0, 0))),
                Field("Calculation method", Combo(new[] { ("auto", "Automatic (by location)") }.Concat(Prayer.Methods.Select(m => (m.Id, m.Name))), o.Method, v => Set(x => x.Method = v))),
                Field("Asr", Combo(new[] { (false, "Standard (Shafi, Maliki, Hanbali)"), (true, "Hanafi (later)") }, o.Hanafi, v => Set(x => x.Hanafi = v))),
                Field("Remind me before the adhan", Combo(new[] { (0, "At the time"), (5, "5 minutes before"), (10, "10 minutes before"), (15, "15 minutes before"), (30, "30 minutes before") }, o.Before, v => Set(x => x.Before = v))),
                Toggle("Iqama reminder", "A second reminder some minutes after the adhan, when the prayer starts in the mosque.", o.Iqama, v => Set(x => x.Iqama = v)));
            col.Children.Insert(1, Toggle("Big reminder", (Sys.Phone ? "A large gold card with a knocking sound, and a notification when you are in another app." : "A large gold card at the top of the screen, above other apps, with a knocking sound.") + " It stays until you press OK, for up to 5 minutes. Off: a small notice for a few seconds.", o.Big, v => Set(x => x.Big = v)));
            if (o.Big) col.Children.Insert(2, Btn("Show an Example", () => PrayerCard.Show(_w, "Time for Maghrib", "This is an example"), "outline").With(b => b.HorizontalAlignment = HorizontalAlignment.Left));
            if (o.Iqama) col.Children.Add(Field("Iqama", (Prayer.Prayers.Select(p => Mins(p.Name, o.IqamaOf(p.Key), v => Set(x => x.IqamaMinutes[p.Key] = v))).ToArray() is var all && Sys.Phone ? WrapRow(all) : Row(10, all)), "Minutes between the adhan and the iqama in your mosque."));
            col.Children.Add(Field("Friday", Row(10, Mins("Jummah", o.Jummah, v => Set(x => x.Jummah = v))), "On Fridays the Dhuhr reminder comes this many minutes before the adhan, because the khutbah starts with the adhan. 0 gives the usual Dhuhr reminder."));
            if (hasPlace)
            {
                var t = PrayerDay(o); var now = DateTime.UtcNow; var next = Prayer.Prayers.Select(p => p.Key).FirstOrDefault(k => t.Of(k) > now);
                var grid = new Avalonia.Controls.Primitives.UniformGrid { Columns = 5, Margin = new Thickness(-3) };
                foreach (var (key, name) in Prayer.Prayers)
                {
                    var off = o.Off.Contains(key); var jum = key == "dhuhr" && DateTime.Now.DayOfWeek == DayOfWeek.Friday && o.Jummah > 0;
                    var sub = jum ? "Jummah" : o.Iqama && o.IqamaOf(key) > 0 ? "Iqama " + Clock(t.Of(key).AddMinutes(o.IqamaOf(key))) : "";
                    var b = Btn(Col(3, T(name, "muted", "small").With(x => x.HorizontalAlignment = HorizontalAlignment.Center), T(Clock(t.Of(key)), "").With(x => { x.FontWeight = FontWeight.SemiBold; x.HorizontalAlignment = HorizontalAlignment.Center; }), T(sub, "muted", "small").With(x => x.HorizontalAlignment = HorizontalAlignment.Center),
                        new Glyph(off ? "bell-off" : "bell", 14).With(g => g.HorizontalAlignment = HorizontalAlignment.Center)), () => Set(x => { if (!x.Off.Remove(key)) x.Off.Add(key); }), "sound");
                    b.Height = 92; b.HorizontalContentAlignment = HorizontalAlignment.Center; b.Opacity = off ? 0.55 : 1;
                    if (key == next) b.BorderBrush = K.Brush("Accent");
                    ToolTip.SetTip(b, off ? $"No reminder for {name}: click to turn it on" : $"Click to turn the {name} reminder off");
                    grid.Children.Add(b);
                }
                col.Children.Add(Field("Today" + (o.Place.Length > 0 ? " in " + (o.Place.StartsWith("Near ") ? "the area of " + o.Place[5..] : o.Place) : ""), grid));
            }
            col.Children.Add(Hint("These times are calculated, so they can be up to about 5 minutes off your local mosque. Follow the adhan where you live. " + (Sys.Phone ? "Reminders also come while the app is closed." : "Reminders come while " + CordApp.Config.Name + " is running, also in the tray.")));
            host.Content = col;
        }
        Paint();
        return host;
    }
}
