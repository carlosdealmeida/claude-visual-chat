using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.VisualTree;
using ClaudeVisualChat.Controls;
using ClaudeCliProtocol;
using Xunit;

namespace ClaudeVisualChat.Tests.Ui;

/// <summary>
/// The reply box of the touch layout and the phone's keyboard. A finger on a button of the bar takes the keyboard from the
/// box as it comes down: the keyboard closes, the window grows and the bar goes down with it, away from under the finger.
/// And the keyboard of a phone writes a word while it is still being typed, replacing it at each letter.
/// </summary>
public class TouchKeyboardTests
{
    /// <summary>How far the bar goes down when the keyboard closes, in these tests.</summary>
    private const double Keyboard = 300;

    private sealed class Ui
    {
        public Ui(bool busy = false)
        {
            Conversation = TouchSamples.Opus();
            Conversation.MessageSubmitted += (_, e) => Sent.Add(e.Text);
            Conversation.StopRequested += (_, _) => Stops++;
            if (busy) Conversation.Submit("first");
            View = UiHelpers.TouchView(Conversation);
            View.Margin = new Thickness(0, 0, 0, Keyboard); // the keyboard is open: the view ends where it starts
            Window = UiHelpers.ShowPhone(View);
            Composer = UiHelpers.Composer(View);
            Input = UiHelpers.Input(View);
            Sent.Clear();
        }

        public ChatConversation Conversation { get; }
        public ClaudeChatView View { get; }
        public Window Window { get; }
        public ChatComposer Composer { get; }
        public TextBox Input { get; }
        public List<string> Sent { get; } = new();
        public int Stops { get; private set; }

        public Button Button(string name) => Composer.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

        public Point Center(Control control) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)!.Value;

        /// <summary>The keyboard closes: the view takes the room it had, and the bar is <see cref="Keyboard"/> lower.</summary>
        public void CloseKeyboard()
        {
            View.Margin = default;
            UiHelpers.Pump();
            UiHelpers.DrawFrames();
        }

        public void Write(string text)
        {
            Input.Focus();
            Input.Text = text;
            Input.CaretIndex = text.Length;
            UiHelpers.Pump();
            UiHelpers.DrawFrames();
        }
    }

    [AvaloniaFact]
    public void A_tap_on_send_sends_though_the_keyboard_closed_and_took_the_button_from_under_the_finger()
    {
        var ui = new Ui();
        ui.Write("hello");
        var send = ui.Button("TouchSend");
        var finger = ui.Center(send);

        ui.Window.MouseMove(finger, RawInputModifiers.None);
        ui.Window.MouseDown(finger, MouseButton.Left, RawInputModifiers.None);
        ui.CloseKeyboard();
        Assert.NotEqual(finger, ui.Center(send)); // the button is somewhere else now
        ui.Window.MouseUp(finger, MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();

        Assert.Equal(new[] { "hello" }, ui.Sent);
        Assert.Equal("", ui.Input.Text);
    }

    [AvaloniaFact]
    public void A_tap_on_stop_stops_though_the_keyboard_closed_and_took_the_button_from_under_the_finger()
    {
        var ui = new Ui(busy: true);
        ui.Input.Focus();
        UiHelpers.Pump();
        UiHelpers.DrawFrames();
        var stop = ui.Button("TouchStop");
        var finger = ui.Center(stop);

        ui.Window.MouseMove(finger, RawInputModifiers.None);
        ui.Window.MouseDown(finger, MouseButton.Left, RawInputModifiers.None);
        ui.CloseKeyboard();
        ui.Window.MouseUp(finger, MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();

        Assert.Equal(1, ui.Stops);
    }

    [AvaloniaFact]
    public void A_tap_that_lands_on_the_button_sends_once()
    {
        var ui = new Ui();
        ui.Write("hello");

        UiHelpers.Click(ui.Window, ui.Button("TouchSend")); // nothing moved: the button's own click

        Assert.Equal(new[] { "hello" }, ui.Sent);
    }

    [AvaloniaFact]
    public void A_finger_that_slides_off_send_sends_nothing()
    {
        var ui = new Ui();
        ui.Write("hello");
        var send = ui.Button("TouchSend");
        var finger = ui.Center(send);

        // the bar stays where it is and the finger leaves the button before it lifts
        ui.Window.MouseMove(finger, RawInputModifiers.None);
        ui.Window.MouseDown(finger, MouseButton.Left, RawInputModifiers.None);
        ui.Window.MouseMove(finger + new Vector(0, -80), RawInputModifiers.LeftMouseButton);
        ui.Window.MouseUp(finger + new Vector(0, -80), MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();

        Assert.Empty(ui.Sent);
        Assert.Equal("hello", ui.Input.Text);

        // and the same with the keyboard closing meanwhile: a finger that moved is no tap
        ui.Write("hello");
        finger = ui.Center(send);
        ui.Window.MouseMove(finger, RawInputModifiers.None);
        ui.Window.MouseDown(finger, MouseButton.Left, RawInputModifiers.None);
        ui.CloseKeyboard();
        ui.Window.MouseUp(finger + new Vector(0, -80), MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();

        Assert.Empty(ui.Sent);
    }

    [AvaloniaFact]
    public void Send_in_the_touch_layout_does_not_give_the_keyboard_back_to_the_box()
    {
        // the keyboard closed: the person reads the answer, and a tap on send must not open it
        var ui = new Ui();
        ui.CloseKeyboard();
        ui.Input.Text = "hello";
        UiHelpers.Pump();
        Assert.False(ui.Input.IsFocused);

        UiHelpers.Click(ui.Window, ui.Button("TouchSend"));

        Assert.Equal(new[] { "hello" }, ui.Sent);
        Assert.False(ui.Input.IsFocused);

        // the keyboard open: the tap sends and the keyboard goes
        ui.Write("again");
        UiHelpers.Click(ui.Window, ui.Button("TouchSend"));

        Assert.Equal(new[] { "hello", "again" }, ui.Sent);
        Assert.False(ui.Input.IsFocused);
    }

    private const string Wrapped =
        "inclusive vou mandar o access do ap para eles lerem e depois a gente conversa com calma sobre o que cada um achou";

    private static TextInputMethodClient ClientOf(TextBox input)
    {
        var query = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        input.RaiseEvent(query);
        return query.Client!;
    }

    [AvaloniaFact]
    public void The_keyboard_of_a_phone_is_told_the_whole_text_not_the_line_the_caret_is_on()
    {
        var ui = new Ui();
        ui.Write(Wrapped);

        // what the text box says by itself (Avalonia 11.0): the text of the visual line of the caret, and a selection
        // counted from its start. A word that wraps to the next line while it is typed changes both under the keyboard
        ui.Composer.WholeTextForInputMethod = false;
        var line = ClientOf(ui.Input);
        Assert.NotEqual(Wrapped, line.SurroundingText);
        Assert.EndsWith(line.SurroundingText.TrimEnd(), Wrapped);
        Assert.NotEqual(new TextSelection(Wrapped.Length, Wrapped.Length), line.Selection);

        ui.Composer.WholeTextForInputMethod = true;
        var whole = ClientOf(ui.Input);
        Assert.Equal(Wrapped, whole.SurroundingText);
        Assert.Equal(new TextSelection(Wrapped.Length, Wrapped.Length), whole.Selection);
        Assert.Same(whole, ClientOf(ui.Input)); // one client for the box: asked again, the keyboard is not started again

        // the keyboard selects what it replaces by where it is in the whole text
        var word = Wrapped.IndexOf("lerem", System.StringComparison.Ordinal);
        whole.Selection = new TextSelection(word, word + 5);
        Assert.Equal("lerem", ui.Input.SelectedText);
        Assert.Equal(new TextSelection(word, word + 5), whole.Selection);

        // out of the text: brought to its ends
        whole.Selection = new TextSelection(-3, Wrapped.Length + 9);
        Assert.Equal(new TextSelection(0, Wrapped.Length), whole.Selection);
    }

    [AvaloniaFact]
    public void The_whole_text_client_tells_what_changed_and_keeps_the_rest_of_the_box_s_own()
    {
        var ui = new Ui();
        ui.Write(Wrapped);
        ui.Composer.WholeTextForInputMethod = false;
        var own = ClientOf(ui.Input);
        ui.Composer.WholeTextForInputMethod = true;
        var whole = ClientOf(ui.Input);
        var (texts, selections) = (0, 0);
        whole.SurroundingTextChanged += (_, _) => texts++;
        whole.SelectionChanged += (_, _) => selections++;

        ui.Input.Text = Wrapped + "!";
        Assert.Equal(1, texts);
        Assert.Equal(Wrapped + "!", whole.SurroundingText);

        ui.Input.CaretIndex = 3;
        Assert.True(selections > 0);
        Assert.Equal(new TextSelection(3, 3), whole.Selection);

        // setting the selection tells it once, not once for each end
        selections = 0;
        whole.Selection = new TextSelection(10, 20);
        Assert.Equal(1, selections);

        Assert.Same(own.TextViewVisual, whole.TextViewVisual);
        Assert.Equal(own.CursorRectangle, whole.CursorRectangle);
        Assert.Equal(own.SupportsPreedit, whole.SupportsPreedit);
        Assert.True(whole.SupportsSurroundingText);
    }

    [AvaloniaFact]
    public void Any_box_that_wraps_can_be_given_the_whole_text_client()
    {
        // the feedback's field and the plan's comment box wrap too, and get it the same way
        var box = new TextBox { AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var on = false;
        WholeTextInputClient.Attach(box, () => on);
        UiHelpers.ShowPhone(box);
        box.Focus();
        box.Text = Wrapped;
        box.CaretIndex = Wrapped.Length;
        UiHelpers.Pump();
        UiHelpers.DrawFrames();

        Assert.NotEqual(Wrapped, ClientOf(box).SurroundingText);
        on = true;
        Assert.Equal(Wrapped, ClientOf(box).SurroundingText);
        Assert.False(WholeTextInputClient.IsNeeded); // the tests do not run on Android
    }

    [AvaloniaFact]
    public void Off_a_phone_the_box_s_own_client_is_left_alone()
    {
        // the tests do not run on Android: the default is the text box's own client
        var ui = new Ui();
        ui.Write(Wrapped);

        Assert.False(ui.Composer.WholeTextForInputMethod);
        Assert.StartsWith("Avalonia.", ClientOf(ui.Input).GetType().FullName);
    }
}
