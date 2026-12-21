using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace ClaudeVisualChat.Controls;

/// <summary>
/// The question card in the touch layout (the frame's <c>:touch</c>, ClaudeChatTouch.axaml), with what that layout does to the
/// permission card: targets of 48 px, the button its first answer ("Submit answers", or "Next question" while another question has none; the accent, no "1"), no "Esc to cancel", no fold (the
/// button hides; the × declines), and the frame's pause of 300 ms with no wait for the typing. The preview shows the option tapped
/// last: a finger resting on an option, or coming down on it to scroll the list, moves nothing. Once "Other"'s field has the keyboard,
/// the list scrolls to keep it in sight, after the layout pass, and again as the on-screen keyboard makes the view lower. A change of
/// layout keeps the draft and drops what was on its way, as the view going read-only does.
/// <para>
/// In both layouts the tabs scroll sideways in a strip with no bar (a finger, the wheel, or the card itself), and the tab on view is
/// brought into sight whenever it changes: on a phone, with targets of 48 px, the tabs pass the edge almost always.
/// </para>
/// </summary>
internal sealed partial class QuestionCard
{
    private static readonly StyledProperty<ChatLayout> LayoutProperty =
        ClaudeChatView.LayoutProperty.AddOwner<QuestionCard>();

    /// <summary>The strip the tabs scroll in, sideways; the fold button, "+N waiting" and the × stay out of it.</summary>
    private readonly ScrollViewer _tabStrip = new ScrollViewer();

    /// <summary>A bringing of the tab on view, or of "Other"'s field, waits for the layout pass.</summary>
    private bool _tabInViewPosted, _fieldInViewPosted;

    private bool IsTouch => GetValue(LayoutProperty) == ChatLayout.Touch;

    private void BuildTabStrip()
    {
        _tabStrip.Classes.Add("ClaudeChatQuestionTabStrip");
        _tabStrip.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _tabStrip.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _tabStrip.Content = _tabs;
    }

    /// <summary>"Other"'s field taking the keyboard, and the list growing or shrinking under it, keep the field in sight (touch only).</summary>
    private void WatchFieldInView()
    {
        _field.GotFocus += (_, _) => KeepFieldInView();
        _area.PropertyChanged += (_, e) =>
        {
            if ((e.Property == ScrollViewer.ViewportProperty || e.Property == ScrollViewer.ExtentProperty) && InTextField)
                KeepFieldInView();
        };
    }

    /// <summary>The other layout: the draft stays, what was on its way is dropped, and the fold button and the hint follow.</summary>
    private void OnLayoutChanged()
    {
        DropPending();
        UpdateFold();
    }

    /// <summary>The tab on view comes into the strip's sight, once the layout pass has placed it.</summary>
    private void BringCurrentTabIntoView()
    {
        if (_tabInViewPosted) return;
        _tabInViewPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _tabInViewPosted = false;
            if (_draft is { } draft && draft.Current < _tabButtons.Count) _tabButtons[draft.Current].BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>In the touch layout, the list scrolls to "Other"'s field while it has the keyboard, once the layout pass has placed it.</summary>
    private void KeepFieldInView()
    {
        if (!IsTouch || _fieldInViewPosted) return;
        _fieldInViewPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _fieldInViewPosted = false;
            if (IsTouch && InTextField && _field.IsEffectivelyVisible) _field.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
}
