using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.iOS;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using AVFoundation;
using Foundation;
using UIKit;

namespace PlatMO.Test;

static class Program { static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate)); }

[Register("AppDelegate")]
public class AppDelegate : AvaloniaAppDelegate<TestApp>;

public class TestApp : Application
{
    public override void Initialize() { Styles.Add(new FluentTheme()); RequestedThemeVariant = ThemeVariant.Dark; }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime one) one.MainView = new TestPage();
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>One page that tries the things the real app needs: drawing, typing, scrolling, the internet and the microphone.</summary>
public class TestPage : UserControl
{
    static readonly HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(15) };
    readonly StackPanel _lines = new() { Spacing = 8 };
    readonly TextBox _server = new() { PlaceholderText = "Server address, like chat.example.com", MinHeight = 44 };

    public TestPage()
    {
        Background = new SolidColorBrush(Color.FromRgb(6, 25, 31));
        var logo = new Image { Width = 84, Height = 84, Source = new Bitmap(AssetLoader.Open(new Uri("avares://PlatMO.Test/logo.png"))) };
        var title = new TextBlock { Text = "PlatMO iPhone test", FontSize = 24, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center };
        Content = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 14, Margin = new Thickness(24, 72, 24, 48), MaxWidth = 480, Children = { logo, title, _server, Press("Check the Server", Server), Press("Check the Internet", Internet), Press("Check the Microphone", Microphone), _lines } }
        };
        Say("The app started and can draw.");
        Say("iOS " + UIDevice.CurrentDevice.SystemVersion + ", .NET " + Environment.Version);
        // GitHub's pretend iPhone has nobody to press the button
        if (Environment.GetEnvironmentVariable("PLATMO_AUTO") == "1") Loaded += async (_, _) => await Try(Internet);
    }

    Button Press(string text, Func<Task> run)
    {
        var b = new Button { Content = text, MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.Click += async (_, _) => { b.IsEnabled = false; await Try(run); b.IsEnabled = true; };
        return b;
    }

    async Task Try(Func<Task> run) { try { await run(); } catch (Exception e) { Say("Failed: " + e.GetType().Name + ": " + e.Message, true); } }

    void Say(string text, bool bad = false)
    {
        Console.WriteLine("PLATMO-TEST " + text);
        _lines.Children.Insert(0, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = bad ? Brushes.Salmon : Brushes.LightGreen });
    }

    async Task Internet()
    {
        using var r = await Web.GetAsync("https://www.apple.com/library/test/success.html");
        Say("Internet: answer " + (int)r.StatusCode);
    }

    async Task Server()
    {
        var a = (_server.Text ?? "").Trim(); if (a == "") { Say("Type the server address first.", true); return; }
        if (!a.Contains("://")) a = "https://" + a;
        using var d = JsonDocument.Parse(await Web.GetStringAsync(new Uri(new Uri(a), "/api/info")));
        Say("Server: " + d.RootElement.GetProperty("n").GetString() + ", version " + d.RootElement.GetProperty("v").GetString());
    }

    async Task Microphone()
    {
        var yes = await AVCaptureDevice.RequestAccessForMediaTypeAsync(AVAuthorizationMediaType.Audio);
        Say(yes ? "Microphone: allowed" : "Microphone: not allowed", !yes);
    }
}
