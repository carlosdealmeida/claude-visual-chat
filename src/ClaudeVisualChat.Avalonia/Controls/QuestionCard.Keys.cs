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
/// on the last question sends), "1" sends; in "Other"'s field Enter and Ctrl/Cmd+Enter move on and Shift+Enter breaks the line. Esc is
/// the frame's, as for any request. Enter, "1" and the send wait for the frame's pause; a send from the keyboard also waits for the
/// typing (<see cref="TypingGuardHolds"/>), and a click never does. A folded card takes no key: they go on to the page.
/// </summary>
internal sealed partial class QuestionCard
{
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
            else KeyboardSubmit();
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
            case Key.D1 or Key.NumPad1:
                e.Handled = true; // a handled key types no character
                KeyboardSubmit();
                break;
        }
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
        if (row >= 0) Choose(_shown, _rows[row].Label, advance: false);
        else KeyboardSubmit(); // a click of the keyboard, held for the typing as Enter is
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
    /// nothing); on the chosen option of a single choice it moves on to the next question <see cref="AdvanceTime"/> later, as a click
    /// does, and on the last question it sends.
    /// </summary>
    private void EnterOnRow(int index)
    {
        if (!_armed || _draft is not { } draft || _shown < 0) return;
        var label = _rows[index].Label;
        if (label != null && !draft.Questions[_shown].MultiSelect && draft.Chosen(_shown).Contains(label))
        {
            if (draft.IsLast) KeyboardSubmit();
            else StartAdvance(_shown);
            return;
        }
        Choose(_shown, label, advance: false);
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
    /// A send from the keyboard: "1", Enter or Space on "Submit answers", Enter on the chosen option of the last question. It waits for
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
    /// The hint under the button: "Esc to cancel", or "Pause typing, then answer" while a send waits for the typing. Folded, none; in
    /// the touch layout only the second, as its permission card says nothing of Esc.
    /// </summary>
    private void UpdateHint()
    {
        _hint.Text = _pausing ? Strings.QuestionPauseTyping : Strings.PermissionEscToCancel;
        _hint.IsVisible = !_folded && (_pausing || !IsTouch);
    }

    private void StopPausing()
    {
        if (!_pausing) return;
        _pausing = false;
        UpdateHint();
    }
}
