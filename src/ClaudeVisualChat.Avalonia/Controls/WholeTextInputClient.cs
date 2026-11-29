using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;

namespace ClaudeVisualChat.Controls;

/// <summary>
/// What a text box tells the keyboard, with the whole text in the place of one line of it. The text box of Avalonia 11.0
/// tells the text of the visual line the caret is on, and the selection counted from that line's start. The keyboard of a
/// phone writes a word while it is being typed, replacing it at each letter by where it is in that text: when the word wraps
/// to the next line the text and the positions change under it, and letters are lost or written twice. Here the text is all
/// of the box's and a position is a position in it, so a line that wraps changes nothing. The rest (where the caret is on
/// the screen, the text not yet committed) is the box's own client's.
/// </summary>
internal sealed class WholeTextInputClient : TextInputMethodClient
{
    private readonly TextBox _box;
    private readonly TextInputMethodClient _own;
    private bool _selecting;

    public WholeTextInputClient(TextBox box, TextInputMethodClient own)
    {
        _box = box;
        _own = own;
        own.TextViewVisualChanged += (_, _) => RaiseTextViewVisualChanged();
        own.CursorRectangleChanged += (_, _) => RaiseCursorRectangleChanged();
        own.ResetRequested += (_, _) => RequestReset();
        box.PropertyChanged += OnBoxPropertyChanged;
    }

    /// <summary>Where the keyboard needs it: Android, whose keyboards write a word while it is typed.</summary>
    public static bool IsNeeded { get; } = RuntimeInformation.IsOSPlatform(OSPlatform.Create("ANDROID"));

    /// <summary>
    /// From now on the keyboard that asks <paramref name="box"/> for its client gets one that tells the whole text, while
    /// <paramref name="isOn"/> says so (by default, where <see cref="IsNeeded"/>). It is for a box that wraps its text: one of a
    /// single line already tells all of it.
    /// </summary>
    public static void Attach(TextBox box, Func<bool>? isOn = null)
    {
        WholeTextInputClient? whole = null;
        // after the text box's own answer, which is a handler of its class
        box.AddHandler(InputElement.TextInputMethodClientRequestedEvent, (_, e) =>
        {
            if (!(isOn?.Invoke() ?? IsNeeded) || e.Client == null || e.Client is WholeTextInputClient) return;
            // one for the box's client, as long as that is the same: a new one each time would start the keyboard again
            if (whole == null || !ReferenceEquals(whole._own, e.Client)) whole = new WholeTextInputClient(box, e.Client);
            e.Client = whole;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public override Visual TextViewVisual => _own.TextViewVisual;

    public override bool SupportsPreedit => _own.SupportsPreedit;

    public override bool SupportsSurroundingText => true;

    public override string SurroundingText => _box.Text ?? "";

    public override Rect CursorRectangle => _own.CursorRectangle;

    public override TextSelection Selection
    {
        get => new TextSelection(_box.SelectionStart, _box.SelectionEnd);
        set
        {
            var length = SurroundingText.Length;
            _selecting = true; // told once, when both ends are in place
            try
            {
                _box.SelectionStart = Math.Min(Math.Max(value.Start, 0), length);
                _box.SelectionEnd = Math.Min(Math.Max(value.End, 0), length);
            }
            finally
            {
                _selecting = false;
            }
            RaiseSelectionChanged();
        }
    }

    public override void SetPreeditText(string? preeditText) => _own.SetPreeditText(preeditText);

    public override void SetPreeditText(string? preeditText, int? cursorPos) => _own.SetPreeditText(preeditText, cursorPos);

    private void OnBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextBox.TextProperty) RaiseSurroundingTextChanged();
        else if (!_selecting && (e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty))
            RaiseSelectionChanged();
    }
}
