using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ClaudeVisualChat.Controls;

/// <summary>
/// The question card's keyboard, as the measurement's item 7 has it with the spec's decisions: ↑/↓ go round the options and "Other",
/// ←/→ change the question without going round, Space and Enter choose, Enter on the chosen option of a single choice moves on (and
/// on the last question sends), the keys 1 to 9 (the number row, the numeric keypad, or the physical key of the number row on a layout
/// where it types something else) choose the option of that number as a click does, and send nothing; in "Other"'s field Enter and
/// Ctrl/Cmd+Enter move on and Shift+Enter breaks the line. Esc is the frame's, as for any request. Enter, the digits and the send wait
/// for the frame's pause; a send from the keyboard also waits for the typing (<see cref="TypingGuardHolds"/>), and a click never does.
/// A folded card takes no key: they go on to the page.
/// </summary>
internal sealed partial class QuestionCard
{
    /// <summary>The last key that chooses an option: the tenth option and the ones after it have none.</summary>
    private const int MaxKey = 9;

    /// <summary>The row or "Submit answers" that Space went down on: it acts when Space comes up there, as a button's Space does.</summary>
    private Control? _spaceOn;

    /// <summary>When the user last typed in "Other"'s field (<see cref="Clock"/>); null before any typing.</summary>
    private TimeSpan? _fieldTypedAt;

    /// <summary>A send from the keyboard was held for the typing: the hint says so until the typing pauses (on a tick).</summary>
    private bool _pausing;

    /// <summary>Says a sentence to the screen reader: the view's live region, which the frame hands over. Null says nothing.</summary>
    internal Action<string>? Announce { get; set; }

    /// <summary>
    /// The user typed in the reply box less than <see cref="PermissionPrompt.TypingPause"/> ago, as the frame counts it for the wait
    /// for the typing; null counts no typing there.
    /// </summary>
    internal Func<bool>? TypedInReplyBox { get; set; }

    /// <summary>The keyboard is in "Other"'s field: the keys are text there, a digit is no answer and Esc declines nothing.</summary>
    internal bool InTextField => _field.IsKeyboardFocusWithin;

    /// <summary>
    /// Puts the keyboard where the card starts: on the chosen option of the question on view (the first chosen, in their order), or on
    /// its first option; on a question with a preview, on the option the keyboard was last on, once it came to one (the card comes back
    /// where the keyboard was, never where the mouse rested); on the fold button when folded, and on the × when there is nothing to
    /// answer.
    /// </summary>
    internal void FocusStart() => FocusStart(NavigationMethod.Tab);

    private void FocusStart(NavigationMethod method)
    {
        // a card never shown before has no template yet, so its rows are not on screen: lay it out first
        if (!_options.IsAttachedToVisualTree()) TopLevel.GetTopLevel(this)?.UpdateLayout();
        var start = StartControl();
        if (start.IsAttachedToVisualTree())
        {
            if (!start.IsFocused) start.Focus(method);
            return;
        }
        // asked inside a layout pass, where laying out again does nothing: the rows arrive with this pass, so focus right after it,
        // if the card still has the same request
        var request = _request;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(request, _request) && StartControl() is { IsFocused: false } later) later.Focus(method);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The control <see cref="FocusStart()"/> puts the keyboard on.</summary>
    private Control StartControl()
    {
        if (_folded) return _fold;
        if (_draft is not { } draft || _shown < 0 || _rows.Count == 0) return _close;
        if (KeyboardRow is { } before) return before;
        var chosen = draft.Chosen(_shown);
        foreach (var (row, label) in _rows)
        {
            if (label == null ? draft.OtherChosen(_shown) : chosen.Contains(label)) return row;
        }
        return _rows[0].Row;
    }

    /// <summary>
    /// The keyboard on an option, in "Other"'s field or on a tab follows the card to the question it shows next. It shows on the option
    /// it goes to (<paramref name="method"/>) when it showed where it was, that is when a key took it there, as a browser has it; a
    /// click does not light the next option up.
    /// </summary>
    private bool KeyboardFollows(out NavigationMethod method)
    {
        method = NavigationMethod.Pointer;
        if (_folded || !(_options.IsKeyboardFocusWithin || _tabs.IsKeyboardFocusWithin)) return false;
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is StyledElement focused
            && focused.Classes.Contains(":focus-visible"))
            method = NavigationMethod.Tab;
        return true;
    }

    private void ListenToKeys()
    {
        // on their way down, before the rows and "Submit answers", which take Enter and Space as a click (a row's would move on to the
        // next question, the button's would send with no guard), and before the field, which takes Enter for a line break
        AddHandler(KeyDownEvent, OnKeyDownFirst, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUpFirst, RoutingStrategies.Tunnel);
        WatchKeyMarks();
    }

    private void OnKeyDownFirst(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ImeKeys.IsComposing(e) || _folded) return; // folded, the keys go on to the page
        if (InTextField)
        {
            OnFieldKeyDown(e);
            return;
        }
        var source = e.Source as Control;
        var row = RowOf(source);
        var onSubmit = ReferenceEquals(source, _submit);
        var plain = e.KeyModifiers == KeyModifiers.None;
        // hidden while the frame waits for the typing, the card may keep the keyboard: its keys are taken there, and do nothing
        var shown = IsEffectivelyVisible;
        if ((e.Key == Key.Space || e.Key == Key.Enter) && (row >= 0 || onSubmit))
        {
            e.Handled = true;
            if (!plain || !shown) return; // Shift+Enter and the like choose and send nothing
            if (e.Key == Key.Space) _spaceOn = source; // it acts as it comes up, as a button's does: a held Space acts once
            else if (row >= 0) EnterOnRow(row);
            else KeyboardPress();
            return;
        }
        if (DigitOf(e) is > 0 and var digit)
        {
            e.Handled = true; // a handled key types no character
            if (shown) ChooseByKey(digit);
            return;
        }
        if (!plain) return;
        // the arrows on an option or in the bar of tabs; on "Submit answers" they do nothing
        var arrows = shown && (row >= 0 || _bar.IsKeyboardFocusWithin) && _draft != null;
        switch (e.Key)
        {
            case Key.Up or Key.Down when arrows:
                e.Handled = true;
                MoveRow(row, e.Key == Key.Down);
                break;
            case Key.Left or Key.Right when arrows:
                e.Handled = true;
                ChangeQuestion(e.Key == Key.Right ? 1 : -1);
                break;
        }
    }

    /// <summary>
    /// The number a key stands for, 1 to 9; 0 for any other key. The digits of the number row and of the numeric keypad by their key; a
    /// key that is no digit (the "&amp;" of the number row's first key on an AZERTY layout) by its physical place in that row. No
    /// modifier counts, except Shift alone when the key types a digit (the AZERTY's Shift+"&amp;" types "1"; Shift+1 of a QWERTY types "!").
    /// </summary>
    internal static int DigitOf(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Shift)
            return e.KeySymbol is { Length: 1 } symbol && symbol[0] >= '1' && symbol[0] <= '9' ? symbol[0] - '0' : 0;
        if (e.KeyModifiers != KeyModifiers.None) return 0;
        if (e.Key >= Key.D0 && e.Key <= Key.D9) return e.Key - Key.D0;
        if (e.Key >= Key.NumPad0 && e.Key <= Key.NumPad9) return e.Key - Key.NumPad0;
        if (e.PhysicalKey >= PhysicalKey.Digit1 && e.PhysicalKey <= PhysicalKey.Digit9) return e.PhysicalKey - PhysicalKey.Digit0;
        return 0;
    }

    /// <summary>
    /// A digit, after the pause: the option of that number is chosen as a click chooses it, and the keyboard goes there. On a single
    /// choice of a question that is not the last the card moves on <see cref="AdvanceTime"/> later, as after a click. A number with no
    /// option does nothing.
    /// </summary>
    private void ChooseByKey(int number)
    {
        if (!_armed || _draft is not { } draft || _shown < 0 || number > _rows.Count) return;
        var (row, label) = _rows[number - 1];
        row.Focus(NavigationMethod.Tab);
        Choose(_shown, label);
        if (label != null && !draft.Questions[_shown].MultiSelect && draft.Chosen(_shown).Contains(label) && !draft.IsLast)
            StartAdvance(_shown);
    }

    private bool _keyMarksPosted;

    /// <summary>
    /// The marks of the keys show while the keyboard is on an option and hide in "Other" and in its field, where a digit is text or
    /// not a key (the "Other" row has its own key, but the field it opens takes the digits as text), and while the card has no
    /// keyboard. The keyboard leaving is told after it has gone to its next place, so a move from one option to the next never blinks.
    /// </summary>
    private void WatchKeyMarks()
    {
        AddHandler(GotFocusEvent, (_, e) => ShowKeyMarks(e.Source as Visual), RoutingStrategies.Bubble);
        AddHandler(LostFocusEvent, (_, _) => PostKeyMarks(), RoutingStrategies.Bubble);
    }

    private void PostKeyMarks()
    {
        if (_keyMarksPosted) return;
        _keyMarksPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _keyMarksPosted = false;
            ShowKeyMarks(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual);
        }, DispatcherPriority.Input);
    }

    private void ShowKeyMarks(Visual? focused)
    {
        var inCard = focused != null && (ReferenceEquals(focused, this) || this.IsVisualAncestorOf(focused));
        var hide = !inCard || ReferenceEquals(focused, _otherRow) || ReferenceEquals(focused, _field) || _field.IsKeyboardFocusWithin;
        _options.Classes.Set("keysHidden", hide);
        UpdateHint(); // the keyboard going to or from the button or a chosen option changes what Enter says
    }

    private void OnKeyUpFirst(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space) return;
        var on = _spaceOn;
        _spaceOn = null;
        if (e.Handled) return;
        var source = e.Source as Control;
        var row = RowOf(source);
        if (row < 0 && !ReferenceEquals(source, _submit)) return;
        e.Handled = true; // the button's own Space would click it as it comes up
        if (!ReferenceEquals(on, source)) return; // it went down somewhere else
        if (row >= 0) Choose(_shown, _rows[row].Label);
        else KeyboardPress(); // a click of the keyboard, held for the typing as Enter is
    }

    /// <summary>
    /// In "Other"'s field, after the pause, Enter, Ctrl+Enter and Cmd+Enter move on to the next question when this one has an answer,
    /// and do nothing on the last (with no answer, the screen reader hears that one is needed); none breaks the line. Shift+Enter is the
    /// field's line break, and every other key is typing.
    /// </summary>
    private void OnFieldKeyDown(KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Control or KeyModifiers.Meta)) return;
        e.Handled = true;
        if (!_armed || _draft is not { } draft || _shown < 0) return;
        if (!draft.IsAnswered(_shown)) Announce?.Invoke(Strings.QuestionAnswerNeeded);
        else if (!draft.IsLast) draft.Current = _shown + 1; // the keyboard follows to the next question
    }

    /// <summary>
    /// Enter on a row, after the pause: a row not chosen is chosen as Space chooses it (a check box chosen is unchosen, and sends
    /// nothing). On the chosen option of a single choice it moves on to the next question <see cref="AdvanceTime"/> later, as a click
    /// does, and on the last question it does what the button does. On a chosen check box Enter goes on to the button (see
    /// <see cref="EnterPassesOn"/>).
    /// </summary>
    private void EnterOnRow(int index)
    {
        if (!_armed || _draft is not { } draft || _shown < 0) return;
        var label = _rows[index].Label;
        if (label != null && !draft.Questions[_shown].MultiSelect && draft.Chosen(_shown).Contains(label))
        {
            if (draft.IsLast) KeyboardPress();
            else StartAdvance(_shown);
            return;
        }
        if (EnterPassesOn(index)) KeyboardPress();
        else Choose(_shown, label);
    }

    /// <summary>
    /// Enter on a chosen check box leaves it as it is and goes on to the button, the extension's rule: while "Next question" is
    /// ready, on any chosen box; once every question has an answer, on the last chosen box in the order of the list (the others, and
    /// "Other", unchoose as before).
    /// </summary>
    private bool EnterPassesOn(int index)
    {
        if (_draft is not { } draft || _shown < 0 || !draft.Questions[_shown].MultiSelect) return false;
        var label = _rows[index].Label;
        if (label == null || !draft.Chosen(_shown).Contains(label)) return false;
        if (NextMode) return true;
        for (var i = index + 1; i < _rows.Count; i++)
        {
            var later = _rows[i].Label;
            if (later != null && draft.Chosen(_shown).Contains(later)) return false;
        }
        return !draft.OtherChosen(_shown); // "Other" chosen after it is the last
    }

    /// <summary>
    /// What Enter, Space or a click of the keyboard does on the button: moves on to the next question without an answer (the screen
    /// reader hears that one is needed when this one has none), or sends once every question has one (<see cref="KeyboardSubmit"/>).
    /// </summary>
    private void KeyboardPress()
    {
        if (!NextMode)
        {
            KeyboardSubmit();
            return;
        }
        if (!_armed || _draft is not { } draft) return;
        if (!draft.IsAnswered(draft.Current)) Announce?.Invoke(Strings.QuestionAnswerNeeded);
        else GoNext();
    }

    /// <summary>↑/↓: the keyboard to the option before or after, going round past "Other" and the first; from the bar, to the first or to "Other".</summary>
    private void MoveRow(int from, bool down)
    {
        var count = _rows.Count;
        var to = from < 0 ? (down ? 0 : count - 1) : (from + (down ? 1 : count - 1)) % count;
        _rows[to].Row.Focus(NavigationMethod.Directional);
    }

    /// <summary>←/→: the question before or after, never going round past the first or the last; the keyboard goes to its choice, or its first option.</summary>
    private void ChangeQuestion(int step)
    {
        var draft = _draft!;
        var to = draft.Current + step;
        if (to < 0 || to >= draft.Questions.Count) return;
        draft.Current = to;
        FocusStart(NavigationMethod.Directional); // from the fold button or the ×, too
    }

    /// <summary>The index of <paramref name="control"/> among the rows on screen; -1 when it is none of them.</summary>
    private int RowOf(Control? control)
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            if (ReferenceEquals(_rows[i].Row, control)) return i;
        }
        return -1;
    }

    /// <summary>
    /// A send from the keyboard, with the button saying "Submit answers": Enter or Space on it, Enter on the chosen option of the last question. It waits for
    /// the pause and for every answer (the screen reader hears that one is needed), and is held while the user types
    /// (<see cref="TypingGuardHolds"/>): the hint and the screen reader then say to pause typing.
    /// </summary>
    private void KeyboardSubmit()
    {
        if (!_armed || _request == null || _draft is not { } draft) return;
        if (!draft.AllAnswered)
        {
            Announce?.Invoke(Strings.QuestionAnswerNeeded);
            return;
        }
        if (TypingGuardHolds)
        {
            _pausing = true;
            UpdateHint();
            Announce?.Invoke(Strings.QuestionPauseTyping);
            TicksNeeded?.Invoke(); // the hint comes back on the first tick after the typing paused
            return;
        }
        Submit();
    }

    /// <summary>
    /// The guard for the typing (decision C2): the user typed in the reply box or in "Other"'s field less than
    /// <see cref="PermissionPrompt.TypingPause"/> ago, so a key meant for the text could send the answers. Off when a question is a
    /// multiple choice, as in the extension.
    /// </summary>
    private bool TypingGuardHolds =>
        _draft is { AnyMultiSelect: false } && (FieldTypedJustNow || TypedInReplyBox?.Invoke() == true);

    private bool FieldTypedJustNow => _fieldTypedAt is { } typed && Clock.Now - typed < PermissionPrompt.TypingPause;

    /// <summary>
    /// The hint under the button: "Pause typing, then answer" while a send waits for the typing; else, with the keyboard on the active
    /// button or on an option whose Enter goes on, what that Enter does ("Enter to continue" or "Enter to submit", each with
    /// "Esc to cancel"); else "Esc to cancel". Folded, none; in the touch layout only the first, as its permission card says nothing
    /// of Esc.
    /// </summary>
    private void UpdateHint()
    {
        string text;
        if (_pausing) text = Strings.QuestionPauseTyping;
        else if (EnterActs() is { } sends) text = sends ? Strings.QuestionHintSubmit : Strings.QuestionHintContinue;
        else text = Strings.PermissionEscToCancel;
        _hint.Text = text;
        _hint.IsVisible = !_folded && (_pausing || !IsTouch);
    }

    /// <summary>
    /// Null when Enter where the keyboard is does nothing of the button's; else whether it sends the answers (true) or moves on
    /// (false): on the active button, on a chosen option of a single choice (it moves on, or on the last question does what the button
    /// does) and on a check box that goes on to the button.
    /// </summary>
    private bool? EnterActs()
    {
        if (_folded || !_submit.IsEnabled || _draft is not { } draft) return null;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        if (focused == null) return null;
        var sends = !NextMode;
        if (ReferenceEquals(focused, _submit)) return sends;
        var row = RowOf(focused);
        if (row < 0 || _shown < 0 || _shown != draft.Current) return null;
        var label = _rows[row].Label;
        if (label == null || !draft.Chosen(_shown).Contains(label)) return null;
        if (draft.Questions[_shown].MultiSelect) return EnterPassesOn(row) ? sends : null;
        return draft.IsLast ? sends : false;
    }

    private void StopPausing()
    {
        if (!_pausing) return;
        _pausing = false;
        UpdateHint();
    }
}
