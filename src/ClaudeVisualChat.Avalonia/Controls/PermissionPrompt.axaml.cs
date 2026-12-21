using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClaudeCliProtocol;

namespace ClaudeVisualChat.Controls;

/// <summary>Time source of <see cref="PermissionPrompt"/>; a test swaps it for a fake one.</summary>
internal interface IPromptClock
{
    TimeSpan Now { get; }
}

/// <summary>
/// The request Claude waits on (<see cref="ChatConversation.CurrentPermission"/>), above the reply box. Hidden while nothing is
/// asked, whatever took the request away.
/// <para>
/// On the desktop it is the card of the extension 2.1.310: a question per tool ("Allow this bash command?", "Make this edit to
/// <c>a.cs</c>?", "Do you want to proceed with <b>mcp__x__y</b>?", the last with the input folded under "Details"), what the tool
/// will do (the command, the url, the edit's diff), the options and, always under them, the field of "No" with "Esc to cancel".
/// The digits go to the visible options in order and the next one to the field; Enter takes the focused option, Esc and "No"
/// refuse at once with what the field says, and ↑/↓ move through the options and the field: ↓ stops at the field, the last
/// item, and ↑ on the first answer goes round to the field (<see cref="Move"/>). With <c>default_to_no</c> the keyboard
/// starts on "No" and the digits answer nothing. When the user has text in the reply box and edited it less than
/// <see cref="TypingPause"/> before, the card waits, and "Waiting for permission…" shows in its place. The request's own
/// description is never shown (the extension does not). Between what the tool will do and the options, the card says why the
/// claude asks (<see cref="PendingPermission.AskReason"/>) and what a hook said (<see cref="PendingPermission.HookReason"/>).
/// The card is 70 % of the view high at most (<see cref="ViewHeight"/>), and in a low view its parts give way, as the extension
/// 2.1.328's (a <see cref="ShrinkPanel"/>): the block of the title and the reasons scroll inside, and the title, the options, the
/// field and "Esc to cancel" stay whole (<see cref="UpdateShares"/>).
/// </para>
/// <para>
/// No answer reaches a request the user has not seen: keys and clicks on the options are ignored for <see cref="SettleTime"/>
/// after a request comes on screen (drawn disabled meanwhile, on the desktop), and a key held down answers once, until it is
/// released (the keyboard's repeat).
/// </para>
/// <para>
/// A button at the card's top right folds it to its title (<see cref="IsFolded"/>), so that the conversation behind it can be read:
/// folded, Esc refuses nothing and the other keys go on to the page. Unfolding arms the options again for <see cref="SettleTime"/>.
/// </para>
/// <para>
/// An <c>ExitPlanMode</c> request is the plan card: "Accept this plan?" with no plan text, and the options "Yes, and use auto mode"
/// (or "Yes, and auto-accept", when the view offers no auto mode: <see cref="Modes"/>), "Yes, and manually approve edits" and
/// "No, keep planning". A "Yes" asks for the next mode and approves (<see cref="ChatConversation.ApprovePlan"/>); "No" with nothing
/// written sends <see cref="StayInPlanMode"/>. With comments on the plan (<see cref="PlanReview.Comments"/>) the card is "Continue
/// planning": the list of comments over the title, each with a × that takes it away, and one answer, "Send feedback and keep
/// planning", which refuses with <see cref="PlanReview.Feedback"/> and clears them. The touch layout asks the same in its own flow.
/// </para>
/// <para>
/// An <c>AskUserQuestion</c> request is the question card (<see cref="QuestionCard"/>), in the parts' place, with its fold button in
/// its bar of tabs. The frame keeps what it does for any request (the fold, the pause, the clock and its timer, the wait for the
/// typing, which says "Waiting for your answer…") and sends the answers the card raises; the permission card's keys and buttons,
/// hidden, answer nothing then. In the touch layout the question card keeps its structure, with that layout's targets, pause and
/// no fold (QuestionCard.Touch.cs); the host's back button does not decline it (<see cref="CloseDenyFieldIfOpen"/>).
/// </para>
/// <para>
/// In the touch layout (pseudo-class <c>:touch</c>) the request is the 0.5.0 one: the title is a short question ("Edit
/// OrderService.cs?", "Run this command?", "Use Fetch?"), the command or the diff under it is as whole as ever, and the answers are
/// not numbered and go across the block at 48 px, the first one always in the accent. Option 3 opens the field, which has a button
/// under it that sends what is written, as Enter does, and while it is open the command or the diff shrinks to a peek, so that the
/// field and the button stay above the on-screen keyboard. Its pause is <see cref="TouchSettleTime"/>, and it never waits for
/// the typing.
/// </para>
/// </summary>
internal partial class PermissionPrompt : UserControl
{
    /// <summary>How long after the desktop's card comes on screen its options take no keys or clicks (the extension's 500 ms).</summary>
    internal static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(500);

    /// <summary>The same for the touch layout's request, which keeps the 0.5.0 pause.</summary>
    internal static readonly TimeSpan TouchSettleTime = TimeSpan.FromMilliseconds(300);

    /// <summary>How long the desktop's card waits after the user last edited text in the reply box.</summary>
    internal static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(1500);

    /// <summary>The most a refusal carries of what the field says (the host's contract).</summary>
    internal const int MaxDenyLength = 4000;

    /// <summary>What "No, keep planning" tells the claude when nothing is written in the field (the extension's sentence).</summary>
    internal const string StayInPlanMode = PlanReview.StayInPlanMode;

    /// <summary>The longest passage of a comment the card shows whole.</summary>
    internal const int MaxCommentQuoteLength = 80;

    private const string PlanTool = "ExitPlanMode";

    private static readonly StyledProperty<ChatStrings> StringsProperty =
        ClaudeChatView.StringsProperty.AddOwner<PermissionPrompt>();

    private static readonly StyledProperty<ChatLayout> LayoutProperty =
        ClaudeChatView.LayoutProperty.AddOwner<PermissionPrompt>();

    private static readonly JsonSerializerOptions IndentedJson = new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // "<" and accents as they are: the user reads it
    };

    /// <summary>The resource that is the most the detail (the command or the diff) grows to before it scrolls; the XAML binds to it.</summary>
    private const string DetailHeightKey = "ClaudeChat.PromptDetailMaxHeight";

    /// <summary>The resource that is its height instead while the touch layout's field of option 3 is open.</summary>
    private const string DetailPeekKey = "ClaudeChat.PromptDetailPeekHeight";

    private readonly EventHandler<KeyEventArgs> _anyKeyUp;

    /// <summary>Ticks while the desktop's card arms or waits for the typing to pause; stopped out of the window.</summary>
    private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };

    private ChatConversation? _conversation;
    private ChatConversation? _tracked;
    private PendingPermission? _request;
    private IPromptClock _clock = StopwatchClock.Instance;
    private IReadOnlyList<string> _modes = Array.Empty<string>();
    private TimeSpan _shownAt;
    private TopLevel? _topLevel;
    private bool _attached;

    /// <summary>True while the desktop's card waits for the typing in the reply box to pause (<see cref="TypingPause"/>).</summary>
    private bool _waiting;

    /// <summary>True while the touch layout's field of option 3 is open (the desktop's is always there).</summary>
    private bool _denyOpen;

    /// <summary>True while the desktop's card is folded to its title (see <see cref="IsFolded"/>).</summary>
    private bool _folded;

    /// <summary>See <see cref="ViewHeight"/>; 0 until the view says.</summary>
    private double _viewHeight;

    /// <summary>The resource the detail's height is bound to, the hook's cap on it, and the binding (see <see cref="UpdateDetailHeight"/>).</summary>
    private string? _detailKey;
    private double _detailCap = double.PositiveInfinity;
    private IDisposable? _detailBinding;

    /// <summary>The last request on screen; it stays when the prompt leaves the window, so that the same request is no new one.</summary>
    private PendingPermission? _lastRequest;

    /// <summary>The answer key that went down in the prompt and has not come up yet (the 11.0 events tell no repeat).</summary>
    private Key? _heldKey;

    /// <summary>The arrow that went down on the desktop's card and has not come up yet: it arriving again is the keyboard's repeat.</summary>
    private Key? _heldArrow;

    /// <summary>
    /// The ↓ pressed on the last item (the field) that no ↑ has undone yet: while above zero, ↑ takes one off and the keyboard stays
    /// (see <see cref="Move"/>). It starts over when the keyboard leaves the field, and with each request.
    /// </summary>
    private int _pastEnd;

    /// <summary>The plan on screen whose comments the card lists (listened to only in the window).</summary>
    private PlanReview? _watchedPlan;

    /// <summary>The plan on screen has comments: the card is "Continue planning", with the list and one answer.</summary>
    private bool _withComments;

    public PermissionPrompt()
    {
        InitializeComponent();
        _anyKeyUp = OnAnyKeyUp;
        _timer.Tick += (_, _) => Tick();
        YesButton.Click += (_, _) =>
        {
            if (Settled) Yes();
        };
        AlwaysButton.Click += (_, _) =>
        {
            if (Settled) Always();
        };
        NoButton.Click += (_, _) =>
        {
            if (!Settled) return;
            if (IsTouch) OpenDenyField();
            else Refuse(); // at once, with what the field says
        };
        DenySendButton.Click += (_, _) =>
        {
            // the field opens only after the pause, but the request may come back on screen with it open (the view leaves read-only)
            if (Settled) Refuse();
        };
        FoldButton.Click += (_, _) => SetFolded(!_folded);
        // the question card's answers go through the frame, which knows the request on screen and its pause
        Questions.Clock = _clock;
        Questions.Submitted += OnQuestionsSubmitted;
        Questions.Declined += OnQuestionsDeclined;
        Questions.FoldClicked += () => SetFolded(!_folded);
        Questions.TicksNeeded += UpdateTimer;
        Questions.TypedInReplyBox = TypedJustNow; // its guard for the typing counts the reply box as the wait for the typing does
        DetailsButton.PropertyChanged += (_, e) =>
        {
            if (e.Property == ToggleButton.IsCheckedProperty) UpdateDetails();
        };
        AskReasonScroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty
                || e.Property == ScrollViewer.OffsetProperty)
                UpdateAskReasonEdges();
        };
        AskReasonScroller.GotFocus += (_, e) =>
            AskReasonPanel.Classes.Set("focusVisible", e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional);
        AskReasonScroller.LostFocus += (_, _) => AskReasonPanel.Classes.Set("focusVisible", false);
        TitleScroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty)
            {
                // what gives way inside the block fits the room the scroll has, once it has been laid out
                var room = TitleScroller.Viewport.Height;
                TitleParts.Room = room > 0 ? room : double.PositiveInfinity;
            }
            if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty
                || e.Property == ScrollViewer.OffsetProperty)
                UpdateTitleEdges();
        };
        TitleScroller.GotFocus += (_, e) =>
            TitleBlock.Classes.Set("focusVisible", e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional);
        TitleScroller.LostFocus += (_, _) => TitleBlock.Classes.Set("focusVisible", false);
        Header.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty) UpdateShares(); // the block of the title keeps its title
        };
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        DenyBox.AddHandler(KeyDownEvent, OnDenyKeyDown, RoutingStrategies.Tunnel);
        foreach (var control in new Control[] { YesButton, AlwaysButton, NoButton, DenyBox })
        {
            control.GotFocus += (_, _) => UpdateSelected();
            control.LostFocus += (_, _) => UpdateSelected();
        }
        // the count past the end is the field's: the keyboard leaving it any way (↑, the mouse, Tab, an answer) undoes it
        DenyBox.LostFocus += (_, _) => _pastEnd = 0;
        IsVisible = false;
        Refresh();
    }

    /// <summary>
    /// Like the extension, one option shows in the accent: the one with the keyboard, else the one Enter starts on (option 1, or
    /// "No" with <c>default_to_no</c>); none while the field has it. Not in the touch layout, where the first answer is the accent
    /// whatever has the keyboard (a finger that presses another answer must not move it), so none is selected.
    /// </summary>
    private void UpdateSelected()
    {
        var options = new[] { YesButton, AlwaysButton, NoButton };
        Button? selected = null;
        if (!IsTouch)
        {
            foreach (var option in options)
            {
                if (option.IsFocused) selected = option;
            }
            if (selected == null && !DenyBox.IsFocused) selected = StartOption;
        }
        foreach (var option in options) option.Classes.Set("selected", ReferenceEquals(option, selected));
    }

    /// <summary>
    /// Raised when another request comes on screen, or none is left, or the desktop's card stops waiting for the typing; the
    /// argument tells whether the focus was inside the prompt just before.
    /// </summary>
    internal event Action<bool>? RequestChanged;

    internal ChatConversation? Conversation
    {
        get => _conversation;
        set
        {
            _conversation = value;
            if (_attached) Track(value);
        }
    }

    /// <summary>The request on screen.</summary>
    internal PendingPermission? Request => _request;

    /// <summary>
    /// The permission modes the view offers (<see cref="ClaudeChatView.AvailableModes"/>): the plan card's option 1 uses the auto mode
    /// when it is among them, and acceptEdits otherwise.
    /// </summary>
    internal IReadOnlyList<string> Modes
    {
        get => _modes;
        set
        {
            _modes = value ?? Array.Empty<string>();
            if (IsPlan) Fill();
        }
    }

    internal IPromptClock Clock
    {
        get => _clock;
        set
        {
            _clock = value;
            Questions.Clock = value; // the question card's advance to the next tab keeps the same time as the pause
        }
    }

    /// <summary>
    /// When the user last edited the reply box, while it has text (the conversation's <see cref="ChatConversation.Clock"/>); null
    /// when it is empty. The view hands it over from the reply box.
    /// </summary>
    internal Func<DateTimeOffset?>? LastTyped { get; set; }

    /// <summary>
    /// Says a sentence to the screen reader: the view hands over its live region, and the question card says through it that an
    /// answer is needed or that the typing must pause.
    /// </summary>
    internal Action<string>? Announce
    {
        get => Questions.Announce;
        set => Questions.Announce = value;
    }

    /// <summary>
    /// True while the desktop's card is folded to its title, so that the conversation behind it can be read (the button at its top
    /// right). It belongs to the request: a new one appears unfolded. The touch layout's request does not fold.
    /// </summary>
    internal bool IsFolded => _folded;

    /// <summary>
    /// True while the timer runs: the desktop's card arming, or waiting for the typing to pause; the question card arming, moving on
    /// to its next tab, or with the hint of a send held for the typing up.
    /// </summary>
    internal bool IsTicking => _timer.IsEnabled;

    /// <summary>
    /// The timer's tick: the card that waited for the typing comes once it paused, the question card moves on to the tab it is
    /// due to, and the options are drawn enabled once armed; the timer stops when none is left.
    /// </summary>
    internal void Tick()
    {
        if (_waiting && !TypedJustNow()) StopWaiting();
        Questions.Tick();
        UpdateArming();
        UpdateTimer();
    }

    /// <summary>The question card is on screen: the request is an <c>AskUserQuestion</c> and the card does not wait for the typing.</summary>
    internal bool ShowsQuestion => IsQuestion && !_waiting;

    private ChatStrings Strings => GetValue(StringsProperty) ?? ChatStrings.English;

    private bool IsTouch => GetValue(LayoutProperty) == ChatLayout.Touch;

    /// <summary>The request on screen is a plan to accept (<c>ExitPlanMode</c>).</summary>
    private bool IsPlan => _request?.ToolName == PlanTool;

    /// <summary>The request on screen is a question (<c>AskUserQuestion</c>): the question card answers it, never the options.</summary>
    private bool IsQuestion => _request?.ToolName == AskUserQuestion.ToolName;

    /// <summary>The mode the plan card's option 1 asks for: auto when the view offers it, acceptEdits otherwise.</summary>
    private string PlanFirstMode
    {
        get
        {
            foreach (var mode in _modes)
            {
                if (string.Equals(mode, "auto", StringComparison.Ordinal)) return "auto";
            }
            return "acceptEdits";
        }
    }

    /// <summary>The keyboard is in the field of "No", or on the button under it: what is typed there is text, not an answer.</summary>
    private bool InDenyField => DenyBox.IsKeyboardFocusWithin || DenySendButton.IsKeyboardFocusWithin;

    /// <summary>The request on screen has been there long enough to have been seen.</summary>
    private bool Settled => Clock.Now - _shownAt >= (IsTouch ? TouchSettleTime : SettleTime);

    /// <summary>The option the desktop's card starts on: "No" with <c>default_to_no</c>, else option 1.</summary>
    private Button StartOption => _withComments || (!IsTouch && _request is { DefaultToNo: true }) ? NoButton : YesButton;

    /// <summary>The conversation's plan under review when it is the request on screen; else null.</summary>
    private PlanReview? PlanOnScreen =>
        IsPlan && _tracked?.CurrentPlan is { } plan && ReferenceEquals(plan.Request, _request) ? plan : null;

    /// <summary>A panel is open (Esc closes it first: it is on top of the card).</summary>
    private bool PanelOpen => _tracked is { ShownPanel: not ChatPanel.None };

    /// <summary>
    /// True for a key that answered (or went down in) the prompt and is still held: the keyboard repeating it. The
    /// view takes these wherever the focus went, so a held 1 neither answers the next request nor types into the
    /// reply box.
    /// </summary>
    internal bool IsHeld(Key key) => _heldKey == key;

    /// <summary>
    /// Takes <paramref name="key"/> for held until it comes up (<see cref="IsHeld"/>): a key the view acted on above the card (an Esc
    /// that closed the plan's document) whose repeat must not answer the card.
    /// </summary>
    internal void Hold(Key key) => _heldKey = key;

    /// <summary>
    /// Puts the keyboard on the option Enter starts on (option 1, or the desktop card's "No" with <c>default_to_no</c>), so Enter
    /// and the digits answer at once; a question's on its card's chosen option, or its first, or, on a question with a preview, the
    /// option the keyboard was last on (never where the mouse rested; <see cref="QuestionCard.FocusStart()"/>).
    /// Not while the card waits for the typing in the reply box.
    /// </summary>
    internal void FocusFirstOption()
    {
        if (_waiting) return;
        if (_folded && !IsQuestion)
        {
            FoldButton.Focus(NavigationMethod.Tab); // folded, only the button is left to have it (a question's is in its card's bar)
            return;
        }
        // a prompt never shown before has no template yet, so its buttons are not on screen: lay it out first
        if (!YesButton.IsAttachedToVisualTree()) TopLevel.GetTopLevel(this)?.UpdateLayout();
        if (YesButton.IsAttachedToVisualTree())
        {
            FocusStart();
            return;
        }
        // asked inside a layout pass (a view built by a template), where laying out again does nothing: the
        // buttons arrive with this pass, so focus right after it, if the same request is still on screen
        var request = _request;
        Dispatcher.UIThread.Post(() =>
        {
            if (request != null && ReferenceEquals(request, _request) && !_waiting) FocusStart();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The keyboard to where the card on screen starts: a question's to its card, any other's to <see cref="StartOption"/>.</summary>
    private void FocusStart()
    {
        if (IsQuestion) Questions.FocusStart();
        else StartOption.Focus(NavigationMethod.Tab);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        // a held key may come up anywhere (the focus moves on after an answer): watch the whole window
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(KeyUpEvent, _anyKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        Track(_conversation);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        _timer.Stop(); // no timer runs in a control that is out of the window
        _topLevel?.RemoveHandler(KeyUpEvent, _anyKeyUp);
        _topLevel = null;
        _heldKey = null;
        _heldArrow = null;
        // back in a window, the request comes on screen again: the pause starts over and the view hears of it
        _request = null;
        Track(null); // the conversation outlives the view: let go of its events
    }

    /// <summary>Remembers an answer key going down in the prompt until it comes up.</summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ImeKeys.IsComposing(e)) return; // the input method's key is no answer key held down
        if (_request == null) return;
        // the question card's digits also count by the physical key (an AZERTY "&"), with Shift alone when the key types a digit
        var cardDigit = ShowsQuestion && QuestionCard.DigitOf(e) != 0;
        if (e.KeyModifiers != KeyModifiers.None && !cardDigit) return;
        var digit = !_folded && (OptionOf(e.Key) != 0 || cardDigit); // folded, the digits are the page's
        if (digit && (InDenyField || Questions.InTextField)) return; // text in a field, free to repeat
        if (digit || e.Key == Key.Enter) _heldKey = e.Key; // Enter clicks the focused option
    }

    private void OnAnyKeyUp(object? sender, KeyEventArgs e)
    {
        if (_heldKey == e.Key) _heldKey = null;
        if (_heldArrow == e.Key) _heldArrow = null;
    }

    /// <summary>
    /// The prompt is shown again after being hidden (the view left read-only): the user has not seen the request yet,
    /// so the pause before a key answers it starts over.
    /// </summary>
    internal void RestartPause()
    {
        _shownAt = Clock.Now;
        UpdateArming();
        UpdateTimer();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StringsProperty) Refresh();
        else if (change.Property == LayoutProperty) UpdateTouch();
    }

    /// <summary>
    /// In the touch layout (pseudo-class <c>:touch</c>) the request is the 0.5.0 one: the title asks (the layout changes what
    /// <see cref="Fill"/> writes), no answer is "selected" (the first is the accent), and the field of option 3, when open, has its
    /// button and the detail a peek (<see cref="UpdateDenyField"/>); it does not wait for the typing either.
    /// </summary>
    private void UpdateTouch()
    {
        PseudoClasses.Set(":touch", IsTouch);
        if (IsTouch) _folded = false;
        if (IsTouch && _waiting) StopWaiting();
        UpdateSelected();
        Refresh();
        UpdateDenyField();
        UpdateFold();
        UpdateCardHeight();
        UpdateArming();
        UpdateTimer();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (ImeKeys.IsComposing(e)) return; // the input method's key answers nothing
        // only plain keys: Ctrl+1 and the like belong to the app; a folded card has no answers, so the keys, Esc too, go on to the page
        if (e.Handled || _request == null || e.KeyModifiers != KeyModifiers.None || _folded) return;
        if (IsQuestion)
        {
            OnQuestionKeyDown(e);
            return;
        }
        if (InDenyField) return; // what is typed in the field is text
        if (IsTouch) OnTouchKeyDown(e);
        else OnCardKeyDown(e);
    }

    /// <summary>
    /// A question's keys are its card's (QuestionCard.Keys.cs) but Esc, which is the frame's as for any request: anywhere in the card
    /// but "Other"'s field it declines the question (<see cref="Escape"/>), and in the field it declines nothing and goes no further.
    /// The keys of the permission card's options answer nothing here: hidden, they may still have the keyboard, and would answer the
    /// question with options it never showed.
    /// </summary>
    private void OnQuestionKeyDown(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !ShowsQuestion || !Questions.IsKeyboardFocusWithin) return;
        if (!Questions.InTextField) Escape(e, OnQuestionsDeclined);
        else if (!PanelOpen) e.Handled = true; // swallowed, so the reply box does not stop Claude with it; a panel on top closes first
    }

    /// <summary>
    /// Esc on the desktop's card: an open panel is on top, and the view closes it first; too soon after the card came, Esc is only
    /// taken; after the pause it refuses (<paramref name="refuse"/>), and a held Esc refuses once.
    /// </summary>
    private void Escape(KeyEventArgs e, Action refuse)
    {
        if (PanelOpen) return; // the panel is on top: the view closes it first
        e.Handled = true;
        if (!Settled) return;
        _heldKey = Key.Escape; // a held Esc refuses once
        refuse();
    }

    /// <summary>
    /// The desktop card's keys: the digits, Esc for "No", and ↑/↓ (Enter is the focused button's own), which scroll the block that
    /// has the keyboard when it scrolls (the block of the title, why the claude asks), and otherwise move through the options and
    /// the field (<see cref="Move"/>: ↓ stops at the field, ↑ on the first answer goes round to it).
    /// </summary>
    private void OnCardKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Up || e.Key == Key.Down)
        {
            e.Handled = true;
            if (FocusedScroll() is { } scroll)
            {
                if (e.Key == Key.Down) scroll.LineDown();
                else scroll.LineUp();
                return;
            }
            Move(e.Key);
            return;
        }
        if (e.Key == Key.Escape)
        {
            Escape(e, Refuse);
            return;
        }
        var digit = OptionOf(e.Key);
        if (digit == 0 || _request!.DefaultToNo) return; // "No" first: the digits answer nothing
        var options = VisibleOptions();
        // the digit after the last option is the field; with two options, so is 4 (the field's number with three)
        var field = digit == options.Count + 1 || (options.Count == 2 && digit == 4);
        if (digit > options.Count && !field) return;
        e.Handled = true; // a handled key types no character
        if (!Settled) return; // too soon: the user has not seen this request yet
        if (field) DenyBox.Focus(NavigationMethod.Tab);
        else Activate(options[digit - 1]);
    }

    /// <summary>The touch layout's keys, as in 0.5.0: 1, 2 and 3, the last opening the field.</summary>
    private void OnTouchKeyDown(KeyEventArgs e)
    {
        var option = OptionOf(e.Key);
        if (_withComments)
        {
            // the one answer, "Send feedback and keep planning", opens the field, whose button sends
            if (option != 1) return;
            e.Handled = true;
            if (Settled) OpenDenyField();
            return;
        }
        if (option == 0 || option > 3 || (option == 2 && !AlwaysButton.IsVisible)) return;
        e.Handled = true; // a handled key types no character, so the 3 never lands in the field
        if (!Settled) return; // too soon: the user has not seen this request yet
        switch (option)
        {
            case 1:
                Yes();
                break;
            case 2:
                Always();
                break;
            default:
                OpenDenyField();
                break;
        }
    }

    /// <summary>The option a digit stands for (1 to 9), or 0.</summary>
    private static int OptionOf(Key key) => key switch
    {
        >= Key.D1 and <= Key.D9 => key - Key.D0,
        >= Key.NumPad1 and <= Key.NumPad9 => key - Key.NumPad0,
        _ => 0,
    };

    /// <summary>The options on screen, in order.</summary>
    private List<Button> VisibleOptions()
    {
        var options = new List<Button>();
        if (YesButton.IsVisible) options.Add(YesButton);
        if (AlwaysButton.IsVisible) options.Add(AlwaysButton);
        options.Add(NoButton);
        return options;
    }

    private void Activate(Button option)
    {
        if (ReferenceEquals(option, YesButton)) Yes();
        else if (ReferenceEquals(option, AlwaysButton)) Always();
        else Refuse();
    }

    /// <summary>
    /// Option 1: allows; for a plan, asks for <see cref="PlanFirstMode"/> and approves. Never a question's answer: Avalonia leaves the
    /// keyboard on an option hidden when the question came, and its Enter would allow the question with no answers.
    /// </summary>
    private void Yes()
    {
        if (IsQuestion) return;
        if (IsPlan) ApprovePlan(PlanFirstMode);
        else Answer(PermissionDecision.Allow);
    }

    /// <summary>Option 2: allows and remembers; for a plan, asks for the default mode and approves. Never a question's answer either.</summary>
    private void Always()
    {
        if (IsQuestion) return;
        if (IsPlan) ApprovePlan("default");
        else Answer(PermissionDecision.AllowAlways);
    }

    private void ApprovePlan(string mode)
    {
        var conversation = _tracked;
        var request = _request;
        if (conversation == null || request == null) return;
        conversation.ApprovePlan(request, mode);
    }

    /// <summary>The block that scrolls and has the keyboard (it takes it only while it scrolls); null when none has.</summary>
    private ScrollViewer? FocusedScroll()
    {
        foreach (var scroll in new[] { TitleScroller, AskReasonScroller })
        {
            if (scroll.Focusable && scroll.IsKeyboardFocusWithin) return scroll;
        }
        return null;
    }

    /// <summary>
    /// ↑/↓ on the desktop's card, through the options and then the field. From outside them, either arrow goes to the first. ↓ stops
    /// at the field: each press there that is no repeat counts, up to twice the items, and while the count is above zero ↑ takes one
    /// off and the keyboard stays; with none, ↑ goes up one, and from the first round to the field. A repeat is the same arrow
    /// arriving again before it came up (<see cref="OnAnyKeyUp"/>): ↓'s counts nothing at the field, and moves like a press elsewhere.
    /// </summary>
    private void Move(Key arrow)
    {
        var repeat = _heldArrow == arrow;
        _heldArrow = arrow;
        var stops = new List<Control>(VisibleOptions()) { DenyBox };
        var at = stops.FindIndex(c => c.IsKeyboardFocusWithin);
        var last = stops.Count - 1;
        if (at < 0)
        {
            stops[0].Focus(NavigationMethod.Tab);
            return;
        }
        if (arrow == Key.Down)
        {
            if (at < last) stops[at + 1].Focus(NavigationMethod.Tab);
            else if (!repeat) _pastEnd = Math.Min(_pastEnd + 1, 2 * stops.Count);
            return;
        }
        if (_pastEnd > 0)
        {
            _pastEnd--;
            return;
        }
        stops[at == 0 ? last : at - 1].Focus(NavigationMethod.Tab);
    }

    private void Track(ChatConversation? conversation)
    {
        if (!ReferenceEquals(conversation, _tracked))
        {
            if (_tracked != null)
            {
                _tracked.PropertyChanged -= OnConversationChanged;
                _tracked.PendingPermissions.CollectionChanged -= OnPendingChanged;
            }
            _tracked = conversation;
            if (_tracked != null)
            {
                _tracked.PropertyChanged += OnConversationChanged;
                _tracked.PendingPermissions.CollectionChanged += OnPendingChanged;
            }
        }
        // out of the window, only the events go: Avalonia is taking the tree apart, and coming back draws it again
        WatchComments();
        if (_attached) Update();
    }

    private void OnConversationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatConversation.CurrentPermission)) Update();
    }

    /// <summary>Listens to the comments of the plan on screen while in the window, and to no other plan's.</summary>
    private void WatchComments()
    {
        var plan = _attached ? PlanOnScreen : null;
        if (ReferenceEquals(plan, _watchedPlan)) return;
        if (_watchedPlan != null) _watchedPlan.Comments.CollectionChanged -= OnCommentsChanged;
        _watchedPlan = plan;
        if (_watchedPlan != null) _watchedPlan.Comments.CollectionChanged += OnCommentsChanged;
    }

    /// <summary>A comment came or went: the card changes with it; a keyboard that was on a × that went goes to the answer.</summary>
    private void OnCommentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var hadFocus = IsKeyboardFocusWithin;
        Fill();
        if (hadFocus && !IsKeyboardFocusWithin) FocusFirstOption();
    }

    private void OnPendingChanged(object? sender, NotifyCollectionChangedEventArgs e) => Update();

    /// <summary>Shows the conversation's current request, the next one or none.</summary>
    private void Update()
    {
        var request = _tracked?.CurrentPermission;
        var changed = !ReferenceEquals(request, _request);
        var hadFocus = IsKeyboardFocusWithin;
        if (changed)
        {
            _request = request;
            // a request that comes back after the prompt left the window is the same one, and stays folded
            if (!ReferenceEquals(request, _lastRequest)) _folded = false;
            if (request != null) _lastRequest = request;
            _shownAt = Clock.Now;
            _waiting = request != null && TypedJustNow();
            _pastEnd = 0; // the ↓ past the end were the last card's
            ResetDenyField();
            DetailsButton.IsChecked = false;
            WatchComments();
            Fill();
            UpdateQuestion();
            UpdateFold();
            DetailScroller.SetCurrentValue(ScrollViewer.OffsetProperty, default(Vector)); // a new request starts at its top
        }
        UpdateMorePending();
        UpdateShown();
        UpdateArming();
        UpdateTimer();
        if (changed && _attached) RequestChanged?.Invoke(hadFocus);
    }

    /// <summary>The user edited the text that is in the reply box less than <see cref="TypingPause"/> ago (desktop only).</summary>
    private bool TypedJustNow() =>
        !IsTouch && _tracked != null && LastTyped?.Invoke() is { } typed && _tracked.Clock() - typed < TypingPause;

    /// <summary>The typing paused: the card comes on screen now, its pause starts, and the view hears of it.</summary>
    private void StopWaiting()
    {
        var hadFocus = IsKeyboardFocusWithin;
        _waiting = false;
        _shownAt = Clock.Now;
        UpdateShown();
        if (_attached && _request != null) RequestChanged?.Invoke(hadFocus);
    }

    /// <summary>
    /// The prompt shows while there is a request; the card, or "Waiting for permission…" ("Waiting for your answer…" for a
    /// question) in its place.
    /// </summary>
    private void UpdateShown()
    {
        IsVisible = _request != null;
        Frame.IsVisible = !_waiting;
        WaitingText.IsVisible = _waiting;
    }

    /// <summary>
    /// A question has the question card in the parts' place, handed the request (a new one starts a new draft; none keeps the last
    /// one's, see <see cref="QuestionCard.Request"/>); and the wait for the typing names the answer it waits for.
    /// </summary>
    private void UpdateQuestion()
    {
        var question = IsQuestion;
        Questions.Request = question ? _request : null;
        Questions.IsVisible = question;
        Parts.IsVisible = !question;
        WaitingText.Text = question ? Strings.WaitingForAnswer : Strings.WaitingForPermission;
    }

    /// <summary>
    /// Folds the desktop's card to its title, or opens it again; the new state moves the keyboard to the button, and an open card
    /// is armed anew (its options take no key or click for <see cref="SettleTime"/>), as when it first came.
    /// </summary>
    private void SetFolded(bool folded)
    {
        if (IsTouch || _request == null || folded == _folded) return;
        _folded = folded;
        UpdateFold();
        // a question's button is in its bar, hidden here: the keyboard stays where it is, on that button or on the tab that opened it
        if (!IsQuestion && !FoldButton.IsFocused) FoldButton.Focus(NavigationMethod.Tab);
        if (!folded) RestartPause();
    }

    /// <summary>
    /// The card as the fold leaves it: folded, only the title shows, on one line; the button names the other state, and the
    /// touch layout has none. A question folds to its bar of tabs, which has the button.
    /// </summary>
    private void UpdateFold()
    {
        var strings = Strings;
        var name = _folded ? strings.PermissionExpand : strings.PermissionCollapse;
        Frame.Classes.Set("folded", _folded);
        FoldButton.Classes.Set("folded", _folded);
        FoldBack.Classes.Set("folded", _folded);
        FoldBack.IsVisible = !IsTouch && !IsQuestion;
        Questions.IsFolded = _folded;
        Header.Classes.Set("foldable", !IsTouch);
        AutomationProperties.SetName(FoldButton, name);
        ToolTip.SetTip(FoldButton, name);
        UpdateParts();
    }

    /// <summary>
    /// The parts that show: folded, only the title; open, the title and each part that has something to say. The block of the title
    /// gives way (GivesWay 3) before the reasons when the claude gives a reason for asking, as the extension's does; with only a hook's reason the hook gives way (2) before the title block (1).
    /// </summary>
    private void UpdateParts()
    {
        var open = !_folded;
        CommentsPanel.IsVisible = _withComments && open;
        NotesPanel.IsVisible = open;
        DetailScroller.IsVisible = open;
        DescriptionScroller.IsVisible = open && !string.IsNullOrEmpty(DescriptionText.Text);
        ArgumentsText.IsVisible = open && !string.IsNullOrEmpty(ArgumentsText.Text);
        AskReasonPanel.IsVisible = open && !string.IsNullOrEmpty(AskReasonText.Text);
        HookReasonPanel.IsVisible = open && !string.IsNullOrEmpty(HookReasonText.Text);
        Answers.IsVisible = open;
        ShrinkPanel.SetGivesWay(TitleBlock, AskReasonPanel.IsVisible ? 3 : 1);
        UpdateAskReasonEdges();
        UpdateTitleEdges();
        UpdateDetailHeight();
    }

    /// <summary>
    /// The height of the view the card is in (<see cref="ClaudeChatView"/> hands it over as it changes): on the desktop the card is
    /// 70 % of it at most, and, with a hook's reason, what the tool will do 40 % of it less 3.4 of its font.
    /// </summary>
    internal double ViewHeight
    {
        get => _viewHeight;
        set
        {
            if (value == _viewHeight) return;
            _viewHeight = value;
            Questions.ViewHeight = value; // the question area has its own cap in the view
            UpdateCardHeight();
            UpdateDetailHeight();
        }
    }

    /// <summary>
    /// The width of the view the card is in (<see cref="ClaudeChatView"/> hands it over as it changes): the question card's preview is
    /// beside the options from <see cref="QuestionCard.BesideWidth"/>, and under them below it.
    /// </summary>
    internal double ViewWidth
    {
        get => Questions.ViewWidth;
        set => Questions.ViewWidth = value;
    }

    /// <summary>The most of the view the desktop's card takes (the extension's 70vh); the touch layout's has no ceiling.</summary>
    private const double CardMaxShare = 0.7;

    /// <summary>The share of the view what the tool will do takes at most with a hook's reason (the extension's 40vh)...</summary>
    private const double HookDetailShare = 0.4;

    /// <summary>...less this many of its font (3.4em).</summary>
    private const double HookDetailLessEm = 3.4;

    /// <summary>The block of the title keeps at least this many of its font (4.5em)...</summary>
    private const double TitleBlockMinEm = 4.5;

    /// <summary>...or its title, up to 7.5 of its font, and 1.8 of its font more.</summary>
    private const double TitleMaxEm = 7.5, TitleMoreEm = 1.8;

    /// <summary>What the tool will do keeps 5.25 of its font when it gives way inside the block.</summary>
    private const double DetailMinEm = 5.25;

    /// <summary>A description that gives way keeps a line and a half of its font.</summary>
    private const double DescriptionMinEm = 1.5;

    /// <summary>What a hook said keeps 3 of the chat's font.</summary>
    private const double HookMinEm = 3;

    private void UpdateCardHeight() =>
        Frame.MaxHeight = !IsTouch && _viewHeight > 0 ? CardMaxShare * _viewHeight : double.PositiveInfinity;

    /// <summary>A size of the theme (a <c>ClaudeChat.*</c> key), or <paramref name="fallback"/> when it has none.</summary>
    private double ThemeSize(string key, double fallback) =>
        this.TryFindResource(key, out var found) && found is double size ? size : fallback;

    /// <summary>
    /// How far each part gives way, in its own font: the block of the title down to 4.5 of it, or to its title (up to 7.5 of it)
    /// and 1.8 of it more; inside it, what the tool will do down to 5.25 of its font, and the description to a line and a half; what
    /// a hook said, to 3 of the chat's font. A part that wants less keeps what it wants. In a view so low that even these do not
    /// leave the answers, the field and "Esc to cancel" their room, the reasons go on giving way to nothing and the block of the
    /// title to its title (the floors), and inside the block what the tool will do and the description keep theirs and scroll
    /// with it.
    /// </summary>
    private void UpdateShares()
    {
        var card = ThemeSize("ClaudeChat.PromptFontSize", 14.3);
        var code = ThemeSize("ClaudeChat.PromptCodeFontSize", 12.87);
        var chat = ThemeSize("ClaudeChat.FontSize", 13);
        var title = Header.Bounds.Height;
        ShrinkPanel.SetMinShare(TitleBlock, Math.Max(TitleBlockMinEm * card, Math.Min(title, TitleMaxEm * card) + TitleMoreEm * card));
        ShrinkPanel.SetFloor(TitleBlock, title);
        var detail = DetailMinEm * code + DetailScroller.Margin.Top + DetailScroller.Margin.Bottom;
        ShrinkPanel.SetMinShare(DetailScroller, detail);
        ShrinkPanel.SetFloor(DetailScroller, detail);
        var description = DescriptionMinEm * code + DescriptionScroller.Margin.Top + DescriptionScroller.Margin.Bottom;
        ShrinkPanel.SetMinShare(DescriptionScroller, description);
        ShrinkPanel.SetFloor(DescriptionScroller, description);
        ShrinkPanel.SetMinShare(HookReasonPanel, HookMinEm * chat + HookReasonPanel.Margin.Top + HookReasonPanel.Margin.Bottom);
    }

    /// <summary>
    /// The most what the tool will do grows to before it scrolls by itself: <see cref="DetailHeightKey"/> (no limit on the desktop, and
    /// 240 px in the touch layout), <see cref="DetailPeekKey"/> while the touch layout's field of option 3 is open, and on the desktop,
    /// with a hook's reason, no more than 40 % of the view less 3.4 of its font.
    /// </summary>
    private void UpdateDetailHeight()
    {
        var key = IsTouch && _denyOpen ? DetailPeekKey : DetailHeightKey;
        var cap = !IsTouch && HookReasonPanel.IsVisible && _viewHeight > 0
            ? Math.Max(0, HookDetailShare * _viewHeight - HookDetailLessEm * ThemeSize("ClaudeChat.PromptCodeFontSize", 12.87))
            : double.PositiveInfinity;
        if (key == _detailKey && cap == _detailCap) return;
        _detailKey = key;
        _detailCap = cap;
        _detailBinding?.Dispose();
        _detailBinding = null;
        if (double.IsPositiveInfinity(cap))
            _detailBinding = DetailScroller.Bind(MaxHeightProperty, DetailScroller.GetResourceObservable(key));
        else
            DetailScroller.MaxHeight = Math.Min(ThemeSize(key, double.PositiveInfinity), cap);
    }

    /// <summary>
    /// The lines over and under the block of the title show the widget's border where there is more to scroll to; the block takes
    /// the keyboard, with its name, only while it scrolls.
    /// </summary>
    private void UpdateTitleEdges()
    {
        var scroller = TitleScroller;
        var hidden = scroller.Extent.Height - scroller.Viewport.Height;
        var scrolls = TitleBlock.IsVisible && !_folded && hidden > 0.5;
        TitleTopLine.Classes.Set("more", scrolls && scroller.Offset.Y > 0.5);
        TitleBottomLine.Classes.Set("more", scrolls && scroller.Offset.Y < hidden - 0.5);
        scroller.Focusable = scrolls;
        scroller.IsTabStop = scrolls;
        if (scrolls) AutomationProperties.SetName(scroller, Strings.PermissionRequestDetails);
        else scroller.ClearValue(AutomationProperties.NameProperty);
    }

    /// <summary>
    /// The desktop card's options are drawn disabled until it is armed; the question card's "Submit answers" and × count from
    /// then on, in either layout, and never while the card waits for the typing (hidden, it may still have the keyboard).
    /// </summary>
    private void UpdateArming()
    {
        Options.Classes.Set("arming", !IsTouch && _request != null && !_waiting && !Settled);
        Questions.IsArmed = _request != null && !_waiting && Settled;
    }

    private void UpdateTimer()
    {
        // the question card arms in the touch layout too, which draws no arming; and moves on to its next tab on a tick
        var question = ShowsQuestion && (!Questions.IsArmed || Questions.NeedsTicks);
        var needed = _attached && _request != null && (_waiting || Options.Classes.Contains("arming") || question);
        if (needed && !_timer.IsEnabled) _timer.Start();
        else if (!needed) _timer.Stop();
    }

    private void Refresh()
    {
        var strings = Strings;
        DenyBox.Watermark = strings.DenyPlaceholder;
        DenySendText.Text = strings.Send;
        HintText.Text = strings.PermissionEscToCancel;
        UpdateQuestion(); // and "Waiting for…" in the new language
        DetailsText.Text = strings.PermissionDetails;
        HookReasonLabel.Text = strings.PermissionHookSays;
        AutomationProperties.SetName(AskReasonPanel, strings.PermissionWhyAsks);
        UpdateFold();
        Fill();
        UpdateMorePending();
    }

    /// <summary>The title, what the tool will do and the options of the request on screen.</summary>
    private void Fill()
    {
        DiffPanel.Children.Clear();
        NotesPanel.Children.Clear();
        ExtraText.Text = "";
        DetailsJson.Text = "";
        DescriptionText.Text = "";
        ArgumentsText.Text = "";
        var request = _request;
        var strings = Strings;
        var plan = IsPlan;
        var comments = PlanOnScreen?.Comments;
        _withComments = comments is { Count: > 0 };
        FillComments(comments, strings);
        YesButton.IsVisible = !_withComments; // with comments, the one answer is "Send feedback and keep planning"
        NoButton.Classes.Set("primary", _withComments);
        YesText.Text = plan ? (PlanFirstMode == "auto" ? strings.PlanYesAutoMode : strings.PlanYesAutoAccept) : strings.PermissionYes;
        NoText.Text = _withComments ? strings.PlanSendFeedback
            : plan ? strings.PlanKeepPlanning : IsTouch ? strings.PermissionNo : strings.PermissionRefuse;
        FillAlways(request, strings);
        var detail = "";
        if (request != null)
        {
            detail = IsTouch ? FillTouch(request, strings) : FillCard(request, strings);
        }
        else
        {
            SetTitle("");
        }
        // never cut: the end of a command may be the part that matters; a long one scrolls inside the prompt
        SummaryText.Text = detail;
        SummaryBox.IsVisible = detail.Length > 0;
        ExtraBox.IsVisible = !string.IsNullOrEmpty(ExtraText.Text);
        AlwaysButton.IsVisible = request != null && !_withComments && (plan || request.CanAllowAlways); // a plan's option 2 approves by hand
        HintText.IsVisible = !IsTouch;
        FillReasons(request);
        UpdateNumbers();
        UpdateDetails();
        UpdateSelected();
        UpdateParts();
        UpdateShares();
        DescriptionScroller.SetCurrentValue(ScrollViewer.OffsetProperty, default(Vector));
    }

    /// <summary>How many of its font the text of a reason grows to before it scrolls (the extension's 6.75em).</summary>
    private const double ReasonMaxEm = 6.75;

    /// <summary>The font of a reason's text, to the chat's font (the extension's .99em).</summary>
    private const double ReasonFontEm = 0.99;

    /// <summary>The room over the text of why the claude asks, inside its scroll (the extension's 4 px).</summary>
    private const double AskReasonTopSpace = 4;

    /// <summary>
    /// The desktop card's two blocks between what the tool will do and the options: why the claude asks
    /// (<see cref="PendingPermission.AskReason"/>) and what a hook said (<see cref="PendingPermission.HookReason"/>), each hidden when
    /// there is none to show. Their text is .99 of the chat's font; the touch layout keeps its request as it was, without them.
    /// </summary>
    private void FillReasons(PendingPermission? request)
    {
        var ask = request != null && !IsTouch ? request.AskReason : null;
        var hook = request != null && !IsTouch ? request.HookReason : null;
        var fontSize = ReasonFontEm * (this.TryFindResource("ClaudeChat.FontSize", out var found) && found is double size ? size : 13);
        foreach (var text in new[] { AskReasonText, HookReasonText })
        {
            text.FontSize = fontSize;
            text.LineHeight = 1.5 * fontSize;
        }
        AskReasonText.Text = ask;
        AskReasonScroller.MaxHeight = ReasonMaxEm * fontSize + AskReasonTopSpace;
        AskReasonScroller.SetCurrentValue(ScrollViewer.OffsetProperty, default(Vector)); // a new request starts at its top
        HookReasonText.Text = hook;
        HookReasonScroller.MaxHeight = ReasonMaxEm * fontSize;
        HookReasonScroller.SetCurrentValue(ScrollViewer.OffsetProperty, default(Vector));
    }

    /// <summary>
    /// The lines over and under why the claude asks show the widget's border where there is more to scroll to, and the block takes
    /// the keyboard only while it scrolls.
    /// </summary>
    private void UpdateAskReasonEdges()
    {
        var scroller = AskReasonScroller;
        var hidden = scroller.Extent.Height - scroller.Viewport.Height;
        var scrolls = AskReasonPanel.IsVisible && hidden > 0.5;
        AskReasonTopLine.Classes.Set("more", scrolls && scroller.Offset.Y > 0.5);
        AskReasonBottomLine.Classes.Set("more", scrolls && scroller.Offset.Y < hidden - 0.5);
        scroller.Focusable = scrolls;
        scroller.IsTabStop = scrolls;
    }

    /// <summary>
    /// Option 2. On the desktop it names the rule and where it is saved, as the extension does, the place (and "2 more") underlined
    /// with a tooltip, and then what a mode change that comes with the rules does, in plain words. The touch layout keeps the 0.5.0
    /// sentence, which has no tooltip to reach, and says "this session" only when
    /// every rule it saves stays in the session: the claude may keep one in the settings.
    /// </summary>
    private void FillAlways(PendingPermission? request, ChatStrings strings)
    {
        AlwaysText.Inlines!.Clear();
        ToolTip.SetTip(AlwaysText, null);
        if (IsPlan)
        {
            AlwaysText.Text = strings.PlanYesManual;
            return;
        }
        if (IsTouch || request == null)
        {
            AlwaysText.Text = request == null || request.AllowAlwaysStaysInSession
                ? strings.PermissionYesAlways
                : strings.PermissionYesAlwaysBeyondSession;
            return;
        }
        var label = AllowAlwaysLabels.Of(request.Suggestions, strings);
        var text = label.Text;
        // the mode change, when one comes with the rules, is said after the place, as plain words
        var after = label.ModeText != null && text.EndsWith(label.ModeText, StringComparison.Ordinal) ? label.ModeText : "";
        var said = text.Substring(0, text.Length - after.Length);
        var tail = label.Destination != null && said.EndsWith(label.Destination, StringComparison.Ordinal) ? label.Destination : null;
        if (tail == null) after = "";
        var head = tail == null ? text : said.Substring(0, said.Length - tail.Length);
        var more = label.MoreText != null ? head.LastIndexOf(label.MoreText, StringComparison.Ordinal) : -1;
        if (tail == null && more < 0)
        {
            AlwaysText.Text = text;
        }
        else
        {
            AlwaysText.Text = null;
            var inlines = AlwaysText.Inlines;
            if (more >= 0)
            {
                if (more > 0) inlines.Add(new Run(head.Substring(0, more)));
                inlines.Add(Hint(label.MoreText!, "• " + string.Join("\n• ", label.More)));
                if (more + label.MoreText!.Length < head.Length) inlines.Add(new Run(head.Substring(more + label.MoreText.Length)));
            }
            else if (head.Length > 0)
            {
                inlines.Add(new Run(head));
            }
            if (tail != null) inlines.Add(Hint(tail, label.DestinationTip!));
            if (after.Length > 0) inlines.Add(new Run(after));
        }
        // a rule that was cut shows whole when the pointer rests on the option
        if (label.FullText != null) ToolTip.SetTip(AlwaysText, label.FullText);
    }

    /// <summary>Words with a dotted underline and a tooltip, inline in a sentence (a <see cref="Run"/> cannot show one).</summary>
    private static InlineUIContainer Hint(string words, string tip)
    {
        var hint = new InlineText { Text = words };
        hint.Classes.Add("ClaudeChatAllowAlwaysHint");
        ToolTip.SetTip(hint, tip);
        return new InlineUIContainer(hint);
    }

    /// <summary>
    /// A <see cref="TextBlock"/> inside a sentence that tells the sentence where its own letters stand, so that they sit on the
    /// sentence's baseline. Without it Avalonia 11.1 and later stand the whole block on the baseline, its bottom there, and the
    /// words rise by the depth under their letters (about 4 px); 11.0 puts the block at the top of the line, where its letters
    /// already stand on the baseline, and the value changes nothing there. Styled as a <see cref="TextBlock"/>.
    /// </summary>
    private sealed class InlineText : TextBlock
    {
        protected override Type StyleKeyOverride => typeof(TextBlock);

        protected override Size MeasureOverride(Size availableSize)
        {
            var size = base.MeasureOverride(availableSize);
            // measured by its container before the sentence's lines are made, which then read the value
            var lines = TextLayout.TextLines;
            var baseline = lines.Count > 0 ? Padding.Top + lines[0].Baseline : 0;
            // BaselineOffset is an attached property that inherits: set on purpose on this leaf, which has no children to pass it to
            if (GetBaselineOffset(this) != baseline) SetBaselineOffset(this, baseline);
            return size;
        }
    }

    /// <summary>The touch layout's request, as in 0.5.0: a short question and the command or the file's diff. Returns the detail.</summary>
    private string FillTouch(PendingPermission request, ChatStrings strings)
    {
        var detail = request.Summary;
        switch (KindOf(request.ToolName))
        {
            case ToolKind.Command:
                SetTitle(strings.PermissionRunCommandQuestion);
                // the whole command, not its summary's first line: the user says yes to all of it
                detail = InputString(request, "command") ?? detail;
                break;
            case ToolKind.File:
                SetTitle(EditFileQuestion(request, strings));
                AddDiff(request, strings);
                break;
            case ToolKind.Plan:
                if (_withComments)
                {
                    SetTitle(strings.PlanContinuePlanning);
                    AddNote(strings.FormatPlanCommentsIncluded(PlanOnScreen!.Comments.Count), muted: true);
                }
                else
                {
                    SetTitle(strings.PlanAccept); // already a question; the plan's text is not the card's
                }
                detail = "";
                break;
            default:
                SetTitle(request.ToolName == "SandboxNetworkAccess"
                    ? strings.PermissionNetworkAccess : strings.FormatUseToolQuestion(request.DisplayName));
                // an MCP tool shows the first text of its input, whole, as in 0.5.0 (not the rows' summary, a field cut at 40
                // characters), and so does a tool whose summary has nothing to say: the user is asked about something
                if (ToolPresentation.McpName(request.ToolName) != null || string.IsNullOrEmpty(detail))
                    detail = ToolPresentation.FirstString(request.Input);
                break;
        }
        return detail;
    }

    /// <summary>The desktop's card, as the extension 2.1.310 asks for each tool. Returns what goes in the box under the title.</summary>
    private string FillCard(PendingPermission request, ChatStrings strings)
    {
        switch (request.ToolName)
        {
            case "Bash":
            case "PowerShell":
                SetTitle(request.ToolName == "Bash" ? strings.PermissionBash : strings.PermissionPowerShell);
                DescriptionText.Text = InputString(request, "description"); // under the command, as in 2.1.329
                // the whole command: the user says yes to all of it (the extension lets it be edited; the host can't send that)
                return InputString(request, "command") ?? request.Summary;
            case "Edit":
            case "Write":
            case "Read":
                var name = FileName(request, "file_path");
                if (name.Length == 0) break; // nothing to name: asked as any other tool
                SetTitle(request.ToolName == "Edit" ? strings.PermissionEdit
                    : request.ToolName == "Write" ? strings.PermissionWrite : strings.PermissionRead, name, "ClaudeChatPermissionPath");
                // unlike the extension, which opens an editor tab with it, the diff stays in the card: the component has no tab
                if (request.ToolName != "Read") AddDiff(request, strings);
                return "";
            case "Glob":
            case "Grep":
                var path = InputString(request, "path");
                var glob = request.ToolName == "Glob";
                if (string.IsNullOrEmpty(path)) SetTitle(glob ? strings.PermissionGlobAnywhere : strings.PermissionGrepAnywhere);
                else SetTitle(glob ? strings.PermissionGlob : strings.PermissionGrep, path, "ClaudeChatPermissionPath");
                return "";
            case "WebFetch":
                SetTitle(strings.PermissionWebFetch);
                return InputString(request, "url") ?? "";
            case "WebSearch":
                SetTitle(strings.PermissionWebSearch);
                ExtraText.Text = strings.FormatSearchDomains(InputStrings(request, "allowed_domains"), InputStrings(request, "blocked_domains"));
                return InputString(request, "query") ?? "";
            case "SandboxNetworkAccess":
                SetTitle(strings.PermissionNetworkAccess);
                return InputString(request, "host") ?? "";
            case PlanTool:
                // the plan itself is not in the card (the extension shows it beside the chat)
                if (_withComments)
                {
                    SetTitle(strings.PlanContinuePlanning);
                    AddNote(strings.FormatPlanCommentsIncluded(PlanOnScreen!.Comments.Count), muted: true);
                    return "";
                }
                SetTitle(strings.PlanAccept);
                AddNote(strings.PlanCommentHint, muted: true);
                return "";
            case "Skill":
                var skill = (InputString(request, "skill") ?? "").TrimStart('/');
                SetTitle(strings.PermissionSkill, "/" + skill, "ClaudeChatPermissionPath");
                AddNote(strings.PermissionSkillNote, muted: false);
                DescriptionText.Text = SkillDescription(skill);
                var arguments = InputString(request, "args");
                if (!string.IsNullOrEmpty(arguments)) ArgumentsText.Text = strings.FormatSkillArguments(arguments!);
                return "";
        }
        // everything else (MCP, MultiEdit, NotebookEdit, Agent…): the raw name in bold, and its input folded under "Details"
        SetTitle(strings.PermissionProceed, request.ToolName, "ClaudeChatPermissionTool");
        if (request.Input.ValueKind == JsonValueKind.Object && request.Input.EnumerateObject().MoveNext())
            DetailsJson.Text = JsonSerializer.Serialize(request.Input, IndentedJson).Replace("\r\n", "\n");
        return "";
    }

    /// <summary>The diff of an edit, all of it (not the list's 20 lines a side: the user says yes to the whole change, Ruling 30).</summary>
    private void AddDiff(PendingPermission request, ChatStrings strings)
    {
        var diff = ToolPresentation.Diff(request.ToolName, request.Input, maxLinesPerSide: null);
        if (diff != null && diff.Count > 0) DiffPanel.Children.Add(ToolCallView.DiffBox(diff, strings, whole: true)); // the request scrolls
    }

    /// <summary>A line under the desktop card's title: the description's color (<paramref name="muted"/>) or the text's.</summary>
    private void AddNote(string? text, bool muted)
    {
        if (string.IsNullOrEmpty(text)) return;
        var line = new TextBlock { Text = text };
        line.Classes.Add(muted ? "ClaudeChatPermissionDescription" : "ClaudeChatPermissionNote");
        NotesPanel.Children.Add(line);
    }

    /// <summary>
    /// The plan's comments over the title: "Comments (N)", then, for each one, its passage in straight quotes (cut at
    /// <see cref="MaxCommentQuoteLength"/> characters and "…") over its words, with a × that takes it away ("Remove comment").
    /// </summary>
    private void FillComments(IList<PlanComment>? comments, ChatStrings strings)
    {
        CommentsList.Children.Clear();
        if (comments == null || comments.Count == 0) return;
        CommentsTitle.Text = strings.FormatPlanComments(comments.Count);
        var plan = PlanOnScreen;
        foreach (var comment in comments)
        {
            var quote = new TextBlock { Text = "\"" + PlanReview.Clip(comment.Quote, MaxCommentQuoteLength) + "\"" };
            quote.Classes.Add("ClaudeChatPlanCommentRowQuote");
            var words = new TextBlock { Text = comment.Text };
            words.Classes.Add("ClaudeChatPlanCommentRowText");
            var remove = new Button { Content = new TextBlock { Text = "×" } };
            remove.Classes.Add("ClaudeChatButton");
            remove.Classes.Add("ClaudeChatPlanCommentRemove");
            AutomationProperties.SetName(remove, strings.PlanRemoveComment);
            ToolTip.SetTip(remove, strings.PlanRemoveComment);
            var taken = comment;
            remove.Click += (_, _) => plan?.RemoveComment(taken);
            DockPanel.SetDock(remove, Dock.Right);
            var row = new Border { Child = new DockPanel { Children = { remove, new StackPanel { Children = { quote, words } } } } };
            row.Classes.Add("ClaudeChatPlanCommentRow");
            CommentsList.Children.Add(row);
        }
    }

    /// <summary>A skill's description, from the commands the claude lists; null when it does not list it.</summary>
    private string? SkillDescription(string skill)
    {
        if (_tracked == null || skill.Length == 0) return null;
        foreach (var command in _tracked.Commands)
        {
            if (string.Equals(command.Name, skill, StringComparison.Ordinal)) return command.Description;
        }
        return null;
    }

    /// <summary>
    /// The title: plain, or with <c>{0}</c> taken by <paramref name="value"/> in a run of its own, of class
    /// <paramref name="valueClass"/> (a file's name in the editor's font, a tool's raw name in bold).
    /// </summary>
    private void SetTitle(string format, string? value = null, string? valueClass = null)
    {
        var inlines = TitleText.Inlines!;
        inlines.Clear();
        var at = value == null ? -1 : format.IndexOf("{0}", StringComparison.Ordinal);
        if (at < 0)
        {
            TitleText.Text = format;
            return;
        }
        TitleText.Text = null;
        if (at > 0) inlines.Add(new Run(format.Substring(0, at)));
        var run = new Run(value);
        if (valueClass != null) run.Classes.Add(valueClass);
        inlines.Add(run);
        var rest = format.Substring(at + 3);
        if (rest.Length > 0) inlines.Add(new Run(rest));
    }

    /// <summary>
    /// The desktop's numbers are those of the visible options, in order ("No" is 2 without option 2), and none shows with
    /// <c>default_to_no</c>; the touch layout hides them.
    /// </summary>
    private void UpdateNumbers()
    {
        var number = 1;
        if (YesButton.IsVisible) YesNumber.Text = (number++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (AlwaysButton.IsVisible || IsTouch) AlwaysNumber.Text = (number++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        NoNumber.Text = IsTouch ? "3" : number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Options.Classes.Set("noNumbers", !IsTouch && _request is { DefaultToNo: true });
    }

    /// <summary>"Details" shows when there is an input to fold, and the input when it is unfolded.</summary>
    private void UpdateDetails()
    {
        var any = !string.IsNullOrEmpty(DetailsJson.Text);
        DetailsButton.IsVisible = any;
        DetailsBox.IsVisible = any && DetailsButton.IsChecked == true;
    }

    private void UpdateMorePending()
    {
        var waiting = _tracked == null || _request == null ? 0 : _tracked.PendingPermissions.Count - 1;
        var more = waiting > 0 ? Strings.FormatMorePending(waiting) : "";
        MoreText.Text = more;
        MoreText.IsVisible = waiting > 0;
        Questions.MorePending = more; // a question's card says it in its bar: this line hides with the parts
    }

    private void Answer(PermissionDecision decision, string? message = null)
    {
        var conversation = _tracked;
        var request = _request;
        if (conversation == null || request == null) return;
        conversation.AnswerPermission(request, decision, message);
    }

    /// <summary>The question card on screen, after the pause, for the request it shows: its answers and its × count only then.</summary>
    private bool QuestionMayAnswer => _request != null && ShowsQuestion && Settled && ReferenceEquals(Questions.Request, _request);

    /// <summary>"Submit answers": the question is allowed with the answers, in the order of its questions.</summary>
    private void OnQuestionsSubmitted(IReadOnlyList<QuestionAnswer> answers)
    {
        var conversation = _tracked;
        if (conversation == null || !QuestionMayAnswer) return;
        conversation.AnswerQuestions(_request!, answers);
    }

    /// <summary>The question card's ×: the question is refused with the extension's sentence.</summary>
    private void OnQuestionsDeclined()
    {
        if (QuestionMayAnswer) Answer(PermissionDecision.Deny, AskUserQuestion.DeclineMessage);
    }

    private void OpenDenyField()
    {
        if (_request == null) return;
        if (!_denyOpen)
        {
            DenyBox.Clear();
            _denyOpen = true;
            UpdateDenyField();
        }
        DenyBox.Focus(NavigationMethod.Tab);
    }

    /// <summary>A new request: the field starts empty (and, in the touch layout, closed).</summary>
    private void ResetDenyField()
    {
        _denyOpen = false;
        DenyBox.Clear();
        UpdateDenyField();
    }

    /// <summary>
    /// The host's back button (<see cref="ClaudeChatView.CloseTopLayer"/>) closes the touch layout's field of option 3 when it is
    /// open and on screen (a request that is hidden, in a read-only view, keeps its field as it was), and the request stays. The
    /// keyboard goes to "No", the answer that opened the field, if the field had it, as Esc in the field does it. False when there
    /// was no field to close, and always on the desktop, where the field is part of the card and no layer.
    /// </summary>
    internal bool CloseDenyFieldIfOpen()
    {
        if (!IsTouch || !_denyOpen || !DenyBox.IsEffectivelyVisible) return false;
        var hadKeyboard = InDenyField;
        CloseDenyField();
        if (hadKeyboard) NoButton.Focus(NavigationMethod.Tab);
        return true;
    }

    private void CloseDenyField()
    {
        _denyOpen = false;
        DenyBox.Clear();
        UpdateDenyField();
    }

    /// <summary>
    /// The desktop's field is always there, under the options. The touch layout's opens with option 3, and is typed in with the
    /// on-screen keyboard up, which leaves the view some 400 DIPs. So in that layout, while the field is open, the button under it
    /// is there and the detail (the command or the diff) shrinks to a peek, for the title, the answers, the field and its button
    /// to stay above the keyboard; closing the field gives the detail its room back. The detail's height is the resource
    /// <see cref="DetailPeekKey"/> then, the one of <see cref="DetailHeightKey"/> otherwise.
    /// </summary>
    private void UpdateDenyField()
    {
        DenyBox.IsVisible = IsTouch ? _denyOpen : true;
        DenySendButton.IsVisible = IsTouch && _denyOpen;
        UpdateDetailHeight();
    }

    private void OnDenyKeyDown(object? sender, KeyEventArgs e)
    {
        if (ImeKeys.IsComposing(e)) return; // the input method's key: it refuses and moves nothing
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (IsTouch)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Refuse();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseDenyField();
                NoButton.Focus(NavigationMethod.Tab);
            }
            return;
        }
        // the desktop: Enter and Esc both send "No" with the text; ↑/↓ go on through the options (↓ stops here)
        if (e.Key == Key.Up || e.Key == Key.Down)
        {
            e.Handled = true;
            Move(e.Key);
        }
        else if (e.Key == Key.Enter || (e.Key == Key.Escape && !PanelOpen))
        {
            e.Handled = true;
            if (!Settled) return;
            _heldKey = e.Key;
            Refuse();
        }
    }

    /// <summary>
    /// Answers no with what is written in the field ("No" or Esc on the desktop, Enter in the field, the touch layout's button):
    /// nothing written is a plain no, and the host sends the claude its default text (for a plan, <see cref="StayInPlanMode"/>);
    /// what is written goes trimmed, and cut to <see cref="MaxDenyLength"/> characters. A question is declined by its own card
    /// (<see cref="OnQuestionsDeclined"/>), never from this field, hidden with it on screen but maybe still with the keyboard.
    /// </summary>
    private void Refuse()
    {
        if (IsQuestion) return;
        var text = DenyBox.Text;
        if (PlanOnScreen is { Comments.Count: > 0 } plan)
        {
            // the plan's comments go as feedback, with what the field says, and are cleared once sent
            Answer(PermissionDecision.Deny, plan.Feedback(text));
            plan.Comments.Clear();
            return;
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            Answer(PermissionDecision.Deny, IsPlan ? StayInPlanMode : null);
            return;
        }
        var message = text!.Trim();
        if (message.Length > MaxDenyLength) message = LongPastes.Truncate(message, MaxDenyLength);
        Answer(PermissionDecision.Deny, message);
    }

    /// <summary>
    /// The touch layout's title for an edit: "Edit OrderService.cs?", the file named by the last part of its path (the
    /// notebook's, for a NotebookEdit). A request that gives no path asks about the tool.
    /// </summary>
    private static string EditFileQuestion(PendingPermission request, ChatStrings strings)
    {
        var name = FileName(request, request.ToolName == "NotebookEdit" ? "notebook_path" : "file_path");
        return name.Length > 0 ? strings.FormatEditFileQuestion(name) : strings.FormatUseToolQuestion(request.DisplayName);
    }

    /// <summary>The last part of a path in the tool's input; empty when it gives none.</summary>
    private static string FileName(PendingPermission request, string property)
    {
        var path = InputString(request, property);
        return string.IsNullOrEmpty(path) ? "" : ChatFile.LastSegment(path!);
    }

    /// <summary>A text of the tool's input; null when the input has none by that name.</summary>
    private static string? InputString(PendingPermission request, string name) =>
        request.Input.ValueKind == JsonValueKind.Object
        && request.Input.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>The texts of a list in the tool's input; empty when it has none by that name.</summary>
    private static IReadOnlyList<string> InputStrings(PendingPermission request, string name)
    {
        var list = new List<string>();
        if (request.Input.ValueKind == JsonValueKind.Object
            && request.Input.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) list.Add(item.GetString()!);
            }
        }
        return list;
    }

    /// <summary>Real time, from a stopwatch; the question card's too, until the frame hands it its own.</summary>
    internal sealed class StopwatchClock : IPromptClock
    {
        public static readonly StopwatchClock Instance = new StopwatchClock();

        private readonly Stopwatch _watch = Stopwatch.StartNew();

        public TimeSpan Now => _watch.Elapsed;
    }

    private enum ToolKind
    {
        Command,
        File,
        Plan,
        Other,
    }

    /// <summary>The touch layout's kinds of request (0.5.0, and the plan of 0.6.0).</summary>
    private static ToolKind KindOf(string toolName) => toolName switch
    {
        "Bash" or "PowerShell" => ToolKind.Command,
        "Edit" or "Write" or "MultiEdit" or "NotebookEdit" => ToolKind.File,
        PlanTool => ToolKind.Plan,
        _ => ToolKind.Other,
    };
}
