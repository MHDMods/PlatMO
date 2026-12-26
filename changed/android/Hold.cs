#if ANDROID
using Android.Views;
#endif
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Cord.App.Ui;

/// <summary>
/// Holding a finger on something opens the menu that the right mouse button opens on a computer. A finger that moves (to scroll or swipe)
/// or a second finger stops it, and letting go after the menu opened doesn't also count as a tap.
/// </summary>
internal static class Hold
{
    /// <summary>This touch opened a menu, so it isn't a tap any more.</summary>
    public static bool Fired { get; private set; }
    /// <summary>How far a finger may move and still count as staying in place.</summary>
    public const double Still = 12;
    private static readonly TimeSpan After = TimeSpan.FromMilliseconds(450);
    private static DispatcherTimer? _timer; private static PointerPressedEventArgs? _press; private static Point _at; private static bool _down, _many;

    public static void Start()
    {
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((top, e) =>
        {
            Stop(); Fired = false; _down = e.Pointer.Type == PointerType.Touch;
            _many = _down && !e.Pointer.IsPrimary; if (!_down || _many) return; // two fingers zoom or scroll
            for (var v = e.Source as Visual; v != null; v = v.GetVisualParent()) if (v is TextBox or Slider || v is Control { } c && c.Classes.Contains("touch")) return; // these use a long touch themselves
            _press = e; _at = e.GetPosition(top);
            _timer ??= new DispatcherTimer(After, DispatcherPriority.Input, (_, _) => Now()); _timer.Stop(); _timer.Start();
        }, RoutingStrategies.Tunnel, true);
        InputElement.PointerMovedEvent.AddClassHandler<TopLevel>((top, e) => { if (_press == null) return; var d = e.GetPosition(top) - _at; if (Math.Abs(d.X) > Still || Math.Abs(d.Y) > Still) Stop(); }, RoutingStrategies.Tunnel, true);
        InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>((_, e) => { Stop(); _down = false; if (Fired) e.Handled = true; }, RoutingStrategies.Tunnel, true);
        // Avalonia has its own long touch too: whichever comes first opens the menu, the other one is ignored
        Control.ContextRequestedEvent.AddClassHandler<TopLevel>((_, e) => { if (_down && (Fired || _many)) e.Handled = true; }, RoutingStrategies.Tunnel, true);
        Control.ContextRequestedEvent.AddClassHandler<TopLevel>((_, e) => { if (_down && e.Handled && !Fired) { Fired = true; Stop(); Buzz(); } }, RoutingStrategies.Bubble, true);
    }
    private static void Stop() { _timer?.Stop(); _press = null; }
    private static void Now()
    {
        var p = _press; Stop(); if (p?.Source is not Interactive src || Fired) return;
        src.RaiseEvent(new ContextRequestedEventArgs(p));
        if (Fired) p.Pointer.Capture(null); // the button under the finger lets go
    }
#if IOS
    public static void Buzz() { try { using var f = new UIKit.UIImpactFeedbackGenerator(UIKit.UIImpactFeedbackStyle.Medium); f.ImpactOccurred(); } catch { } }
#else
    public static void Buzz() { try { MainActivity.One?.Window?.DecorView?.PerformHapticFeedback(FeedbackConstants.LongPress); } catch { } }
#endif
}
