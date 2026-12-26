using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Cord.App.Ui;
using static Cord.App.Ui.K;

namespace Cord.App.Views;

// After connecting: says whether this app is the same version as the server, and offers the server's one when it isn't, newer or older.
public sealed partial class MainView
{
    private readonly Border _update = new() { IsVisible = false, Background = K.Brush("Rail"), BorderBrush = K.Brush("Accent"), BorderThickness = new Thickness(0, 0, 0, 2), Padding = new Thickness(12, 6) };
    private bool _askingUpdate; private string _versionTold = ""; // what was already said, so a dropped connection doesn't say it again

    private void InitUpdate() => C.Ready += () => _ = CheckVersion();

    private async Task CheckVersion()
    {
        if (_askingUpdate) return; _askingUpdate = true;
        try
        {
            if (await C.Api.Uploaded(Sys.Phone) is not { } up) return; // no answer: what shows stays
#if IOS
            up = up with { Id = "", Version = "" }; // what the server offers for phones is the Android app: only the version counts here
#endif
            var than = AppBuild.Against(up); if (than is null or 0) _update.IsVisible = false;
            var key = C.Api.Server + " " + up.Id + " " + up.ServerVersion; if (than == null || key == _versionTold) return; _versionTold = key;
            if (than == 0) Toasts.Show($"Same version as the server ({AppBuild.Version})."); else ShowVersions(up, than > 0);
        }
        catch (Exception e) { Log.Voice("version check: " + e.Message); }
        finally { _askingUpdate = false; }
    }

    private void ShowVersions(Cord.Client.UploadedApp up, bool newer)
    {
        var file = up.Id.Length > 0; var theirs = file ? up.Version : up.ServerVersion;
        var remove = Sys.Phone && file && !newer && theirs != AppBuild.Version ? " Uninstall this app before you install that one." : ""; // Android refuses to put a lower version over a higher one
        var text = T((theirs == AppBuild.Version ? $"The server has {(newer ? "a newer" : "an older")} build of version {theirs} than this app."
            : $"This app is version {AppBuild.Version}. The server has {theirs}, which is {(newer ? "newer" : "older")}.") + remove, "name");
        text.TextWrapping = TextWrapping.Wrap; text.VerticalAlignment = VerticalAlignment.Center;
        var get = !file ? null : Btn("Download " + theirs, () =>
        {
            RichText.Open(C.Api.UploadedUrl(Sys.Phone).ToString()); _update.IsVisible = false;
            if (remove == "") Toasts.Show("When the download is done, open the file to install it. You stay logged in.");
        }, "primary");
        _update.Child = Cols("*,Auto", text, Row(8, Btn("Close", () => _update.IsVisible = false, "outline"), get).With(r => { r.VerticalAlignment = VerticalAlignment.Center; r.Margin = new Thickness(12, 0, 0, 0); }));
        _update.IsVisible = true;
    }
}
