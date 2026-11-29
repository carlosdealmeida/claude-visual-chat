using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace ClaudeVisualChat.Controls;

/// <summary>
/// A tap on a button that moved away from under the finger. On a phone the finger takes the keyboard from the text box as it
/// comes down; the on-screen keyboard closes, the window grows and what is at its bottom goes down with it. The finger lifts
/// where it came down, which is no longer over the button, and the button takes that for a finger that slid off: no click.
/// This gives the click when the finger lifts where it came down, in the window, and the button gave none by itself.
/// </summary>
internal static class ShiftedTap
{
    /// <summary>How far a finger may move, in each direction, and still be a tap: the size Avalonia gives a touch tap.</summary>
    private const double Slop = 10;

    public static void Attach(Button button)
    {
        Point? down = null;
        var clicked = false;
        button.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            clicked = false;
            down = e.GetCurrentPoint(button).Properties.IsLeftButtonPressed ? InWindow(button, e) : null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        button.Click += (_, _) => clicked = true;
        // a gesture took the finger (a scroll, a swipe): it is no tap. The pointer is let go after the release is told, so a
        // tap is judged before this
        button.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => down = null, RoutingStrategies.Direct, handledEventsToo: true);
        // after the button's own handling, which gives the click when the finger lifts over it
        button.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            var (from, to) = (down, InWindow(button, e));
            down = null;
            if (clicked || from == null || to == null || e.InitialPressMouseButton != MouseButton.Left) return;
            if (Math.Abs(to.Value.X - from.Value.X) > Slop || Math.Abs(to.Value.Y - from.Value.Y) > Slop) return;
            if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) return;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>Where the pointer is in the window: a place that does not move when the layout does.</summary>
    private static Point? InWindow(Visual visual, PointerEventArgs e) =>
        visual.GetVisualRoot() is Visual root ? e.GetPosition(root) : null;
}
