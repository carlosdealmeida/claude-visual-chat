using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClaudeCliProtocol;

namespace ClaudeVisualChat.Controls;

/// <summary>
/// The card of a question (an <c>AskUserQuestion</c> request), in the permission card's frame (<see cref="PermissionPrompt"/>),
/// as the extension draws it: a tab for each question (its header), the question on view with its options (a radio button each
/// for a single choice, a check box each for a multiple one) and "Other" last, whose field takes an answer in the user's words;
/// then the button ("Next question", then "Submit answers") and the hint; the options take the keys 1 to 9. The bar of tabs also
/// has "+N waiting", the fold button and a × that declines. What the user chose lives in a <see cref="QuestionDraft"/>, one for each request: a request
/// whose questions cannot be read, or that came with its answers, has none, says "No questions provided" and can only be
/// declined. The frame keeps what it does for any request (the fold, the pause before an answer counts, the clock and its timer,
/// the wait for the typing in the reply box, the count of the queue, Esc) and sends the two answers the card raises. The keys,
/// the guard for the typing and where the keyboard goes are in QuestionCard.Keys.cs; the preview of the option highlighted,
/// beside the options or under them, in QuestionCard.Preview.cs; the touch layout, and the strip the tabs scroll in, in
/// QuestionCard.Touch.cs.
/// </summary>
internal sealed partial class QuestionCard : UserControl
{
    /// <summary>How long after a single choice on a question that is not the last the card moves on to the next tab.</summary>
    internal static readonly TimeSpan AdvanceTime = TimeSpan.FromMilliseconds(300);

    /// <summary>The question area is at least this many of the card's font high (4em)...</summary>
    private const double AreaMinEm = 4;

    /// <summary>...and at most this share of the view less 8.5 of the font (70vh - 8.5em)...</summary>
    private const double AreaViewShare = 0.7, AreaLessEm = 8.5;

    /// <summary>...and never more than this share of it (40vh): the extension's clamp(4em, 70vh - 8.5em, 40vh).</summary>
    private const double AreaMaxShare = 0.4;

    private static readonly StyledProperty<ChatStrings> StringsProperty =
        ClaudeChatView.StringsProperty.AddOwner<QuestionCard>();

    /// <summary>The view is read-only: the card is hidden, and the frame keeps its request (see <see cref="Request"/>).</summary>
    private static readonly StyledProperty<bool> ViewIsReadOnlyProperty =
        ClaudeChatView.ViewIsReadOnlyProperty.AddOwner<QuestionCard>();

    /// <summary>The card's font, the em of the area's height: the theme's <c>ClaudeChat.PromptFontSize</c>, followed as it changes.</summary>
    private static readonly StyledProperty<double> EmProperty =
        AvaloniaProperty.Register<QuestionCard, double>("Em", 14.3);

    private readonly Border _bar = new Border();
    private readonly StackPanel _tabs = new StackPanel { Orientation = Orientation.Horizontal };
    private readonly TextBlock _more = new TextBlock();
    private readonly Button _fold = new Button();
    private readonly Button _close = new Button();
    private readonly DockPanel _body = new DockPanel();
    private readonly Border _topLine = new Border();
    private readonly Border _bottomLine = new Border();
    private readonly ScrollViewer _area = new ScrollViewer();
    private readonly TextBlock _question = new TextBlock();
    private readonly TextBlock _empty = new TextBlock();
    private readonly StackPanel _options = new StackPanel();
    private readonly TextBox _field = new TextBox();
    private readonly Button _submit = new Button();
    private readonly TextBlock _submitText = new TextBlock();
    private readonly TextBlock _hint = new TextBlock();

    /// <summary>The tabs of the draft's questions, in order.</summary>
    private readonly List<Button> _tabButtons = new List<Button>();

    /// <summary>The rows of the question on screen and the label each chooses; null for "Other", the last.</summary>
    private readonly List<(ToggleButton Row, string? Label)> _rows = new List<(ToggleButton, string?)>();

    private PendingPermission? _request;

    /// <summary>The request the draft is for: it outlives <see cref="Request"/> going null, and only a different request replaces it.</summary>
    private PendingPermission? _draftRequest;

    private QuestionDraft? _draft;

    /// <summary>The question whose options are on screen; -1 for none.</summary>
    private int _shown = -1;

    private ToggleButton? _otherRow;
    private TextBlock? _otherText;

    /// <summary>When the card moves on from <see cref="_advanceFrom"/> to the next tab; null when no single choice asked for it.</summary>
    private TimeSpan? _advanceAt;

    private int _advanceFrom;
    private bool _armed;
    private bool _folded;
    private double _viewHeight;

    /// <summary>True while the card writes the draft's text into "Other"'s field (its change is no typing).</summary>
    private bool _writingField;

    /// <summary>True while the card marks the rows as the draft has them (their change is no choice).</summary>
    private bool _writingChoices;

    public QuestionCard()
    {
        // the bar: the tabs, then "+N waiting", the fold button and the ×, in the order Tab goes through them. In a narrow pane the
        // tabs scroll sideways in their column (QuestionCard.Touch.cs), and never cover the buttons nor take their clicks
        var foldIcon = new Path();
        foldIcon.Classes.Add("ClaudeChatPermissionFoldIcon");
        _fold.Content = foldIcon;
        _fold.Classes.Add("ClaudeChatButton");
        _fold.Classes.Add("ClaudeChatPermissionFold");
        _fold.Click += (_, _) => FoldClicked?.Invoke();
        var closeIcon = new Path();
        closeIcon.Classes.Add("ClaudeChatQuestionCloseIcon");
        var closeBox = new Viewbox { Child = closeIcon };
        closeBox.Classes.Add("ClaudeChatQuestionCloseIcon");
        _close.Content = closeBox;
        _close.Classes.Add("ClaudeChatButton");
        _close.Classes.Add("ClaudeChatQuestionClose");
        _close.Click += (_, _) => Decline();
        _tabs.Classes.Add("ClaudeChatQuestionTabs");
        BuildTabStrip();
        _more.Classes.Add("ClaudeChatPermissionMore"); // as the permission card's, and no stop for Tab
        _more.IsVisible = false;
        Grid.SetColumn(_more, 1);
        Grid.SetColumn(_fold, 2);
        Grid.SetColumn(_close, 3);
        _bar.Classes.Add("ClaudeChatQuestionBar");
        _bar.Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), Children = { _tabStrip, _more, _fold, _close } };

        // the question and its options, which scroll between the two lines
        _question.Classes.Add("ClaudeChatQuestionText");
        _empty.Classes.Add("ClaudeChatQuestionEmpty");
        _options.Classes.Add("ClaudeChatQuestionOptions");
        _options.Classes.Add("keysHidden"); // the keys show once the keyboard is on an option (QuestionCard.Keys.cs)
        var block = new StackPanel { Children = { _empty, _question, _options } };
        block.Classes.Add("ClaudeChatQuestionBlock");
        _area.Content = block;
        _area.Classes.Add("ClaudeChatQuestionArea");
        _area.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _area.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _area.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty
                || e.Property == ScrollViewer.OffsetProperty)
                UpdateEdges();
        };
        _topLine.Classes.Add("ClaudeChatPermissionReasonLine");
        _bottomLine.Classes.Add("ClaudeChatPermissionReasonLine");
        DockPanel.SetDock(_topLine, Dock.Top);
        DockPanel.SetDock(_bottomLine, Dock.Bottom);
        _body.Classes.Add("ClaudeChatQuestionBody");
        _body.Children.Add(_topLine);
        _body.Children.Add(_bottomLine);
        _body.Children.Add(_area);

        // "Other"'s field: under the "Other" row once chosen, moved along as the questions change
        _field.Classes.Add("ClaudeChatField");
        _field.Classes.Add("ClaudeChatQuestionField");
        _field.AcceptsReturn = true;
        _field.NewLine = "\n"; // Shift+Enter breaks the line as a paste keeps it, on every platform: one answer, one kind of line end
        _field.TextWrapping = TextWrapping.Wrap;
        _field.MaxLength = QuestionDraft.MaxTyped;
        _field.IsVisible = false;
        WholeTextInputClient.Attach(_field); // it wraps: see there
        _field.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) OnFieldChanged();
        };
        WatchFieldInView();

        // the button and the hint under it: the digits are the options', so the button has no number
        _submitText.Classes.Add("ClaudeChatOptionText");
        _submit.Content = _submitText;
        _submit.Classes.Add("ClaudeChatButton");
        _submit.Classes.Add("ClaudeChatOption");
        _submit.Classes.Add("primary");
        _submit.Click += (_, _) => PressButton();
        _hint.Classes.Add("ClaudeChatPermissionHint");

        // the area, with the preview beside or under it, takes what the bar, the button and the hint leave, when the frame's 70 % of
        // the view binds
        BuildPreview();
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
        Grid.SetRow(_layout, 1);
        Grid.SetRow(_submit, 2);
        Grid.SetRow(_hint, 3);
        root.Children.Add(_bar);
        root.Children.Add(_layout);
        root.Children.Add(_submit);
        root.Children.Add(_hint);
        Content = root;
        ListenToKeys();

        Bind(EmProperty, this.GetResourceObservable("ClaudeChat.PromptFontSize"));
        Label();
        ShowQuestion();
        UpdateSubmit();
    }

    /// <summary>Raised with the answers, in the order of the questions, when "Submit answers" can send them (<see cref="CanSubmit"/>).</summary>
    internal event Action<IReadOnlyList<QuestionAnswer>>? Submitted;

    /// <summary>Raised when the × declines to answer, after the frame's pause.</summary>
    internal event Action? Declined;

    /// <summary>Raised by the fold button, and by a tab clicked while the card is folded (it opens the card on its question).</summary>
    internal event Action? FoldClicked;

    /// <summary>Raised when the card starts to need the frame's ticks (<see cref="NeedsTicks"/>).</summary>
    internal event Action? TicksNeeded;

    /// <summary>
    /// The question on screen, or null while the request on screen is no question (or there is none). A new request gets a new draft,
    /// on its first tab, and only a different request replaces it: the draft stays with its request through a null, and while the view
    /// is away (out of the window, or read-only), where the frame keeps the request and hands the same one back. Any change drops an
    /// advance on its way, and a change of the preview the mouse asked for (they were the last request's), and so does the card leaving
    /// the window or the view going read-only: the card comes back on the tab and the option it showed.
    /// </summary>
    internal PendingPermission? Request
    {
        get => _request;
        set
        {
            if (ReferenceEquals(value, _request)) return;
            _request = value;
            CancelAdvance();
            CancelHover();
            StopPausing(); // a send held for the typing was the last request's
            if (value != null && !ReferenceEquals(value, _draftRequest))
            {
                _draftRequest = value;
                SetDraft(value.Questions is { } questions && !value.InputHasAnswers ? new QuestionDraft(questions) : null);
            }
            UpdateSubmit();
        }
    }

    /// <summary>What the user chose so far; null with no request yet, or with no questions to answer.</summary>
    internal QuestionDraft? Draft => _draft;

    /// <summary>The frame's clock, which times the advance to the next tab as it times the pause.</summary>
    internal IPromptClock Clock { get; set; } = PermissionPrompt.StopwatchClock.Instance;

    /// <summary>The frame's pause after the card came is over: the button and the × count from then on (a click on an option always does).</summary>
    internal bool IsArmed
    {
        get => _armed;
        set
        {
            if (value == _armed) return;
            _armed = value;
            UpdateSubmit();
        }
    }

    /// <summary>The frame folded the card: only the bar of tabs is left.</summary>
    internal bool IsFolded
    {
        get => _folded;
        set
        {
            if (value == _folded) return;
            _folded = value;
            UpdateFold();
        }
    }

    /// <summary>
    /// "+2 waiting", in the bar: the requests queued behind this one, as the frame counts and words them for any request (the
    /// permission card's line hides with its parts); empty when none waits, and then nothing shows.
    /// </summary>
    internal string MorePending
    {
        get => _more.Text ?? "";
        set
        {
            _more.Text = value;
            _more.IsVisible = !string.IsNullOrEmpty(value);
        }
    }

    /// <summary>The height of the view the card is in, which caps the question area (<see cref="UpdateAreaHeight"/>); 0 while unknown.</summary>
    internal double ViewHeight
    {
        get => _viewHeight;
        set
        {
            if (value == _viewHeight) return;
            _viewHeight = value;
            UpdateAreaHeight();
        }
    }

    /// <summary>
    /// An advance to the next tab is on its way, a send held for the typing has its hint up, or the preview waits for the mouse to
    /// rest on an option: the frame's timer has to tick (<see cref="Tick"/>).
    /// </summary>
    internal bool NeedsTicks => _advanceAt != null || _pausing || _hoverAt != null;

    /// <summary>
    /// The frame's tick: once the typing paused, the hint is back to what the keyboard's place says again; the option the mouse rested on for
    /// <see cref="HoverTime"/> is the one the preview shows; a single choice made <see cref="AdvanceTime"/> ago moves the card on to the
    /// next tab.
    /// </summary>
    internal void Tick()
    {
        if (_pausing && !TypingGuardHolds) StopPausing();
        TickHover();
        if (_advanceAt is not { } at || Clock.Now < at) return;
        _advanceAt = null;
        if (_draft is { } draft && draft.Current == _advanceFrom && !draft.IsLast) draft.Current = _advanceFrom + 1;
    }

    private ChatStrings Strings => GetValue(StringsProperty) ?? ChatStrings.English;

    /// <summary>
    /// The button, saying "Submit answers", can send: the frame's pause is over, every question of the request on screen has an answer, and the answers
    /// together fit what the claude takes, so that the conversation cannot refuse them once they are sent.
    /// </summary>
    private bool CanSubmit =>
        _armed && _request != null && ReferenceEquals(_request, _draftRequest) && _draft is { AllAnswered: true } draft && Fits(draft);

    /// <summary>The answers together are no longer than the claude's <see cref="AskUserQuestion.MaxAnswersLength"/>.</summary>
    private static bool Fits(QuestionDraft draft)
    {
        long length = 0;
        for (var i = 0; i < draft.Questions.Count; i++) length += draft.Answer(i).Length;
        return length <= AskUserQuestion.MaxAnswersLength;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StringsProperty) Label();
        else if (change.Property == EmProperty) UpdateAreaHeight();
        else if (change.Property == ViewIsReadOnlyProperty && change.GetNewValue<bool>()) DropPending(); // hidden, the frame's timer runs on
        else if (change.Property == LayoutProperty) OnLayoutChanged();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DropPending(); // out of the window no tick comes, and the frame hands the same request back
    }

    /// <summary>
    /// The view is away: what was on its way (an advance, the hint of a send held for the typing, a change of the preview) is dropped,
    /// so the card comes back on the tab and the option it showed, with what was chosen.
    /// </summary>
    private void DropPending()
    {
        CancelAdvance();
        StopPausing();
        CancelHover();
    }

    private void SetDraft(QuestionDraft? draft)
    {
        if (_draft != null) _draft.Changed -= OnDraftChanged;
        _draft = draft;
        if (_draft != null) _draft.Changed += OnDraftChanged;
        BuildTabs();
        ShowQuestion();
    }

    private void OnDraftChanged()
    {
        if (_draft == null) return;
        if (_draft.Current != _shown)
        {
            var follows = KeyboardFollows(out var method); // asked before the rows that may have the keyboard go
            CancelAdvance(); // another tab: what was on its way from this one is no longer wanted
            ShowQuestion();
            if (follows) FocusStart(method);
            BringCurrentTabIntoView();
        }
        else
        {
            UpdateChoices();
        }
        UpdateTabs();
        UpdateSubmit();
    }

    /// <summary>
    /// One tab for each question, its header cut at 120 px, the strip at its start; the tab on view underlined, a tab answered dimmed.
    /// A tab that takes the keyboard comes into the strip's sight.
    /// </summary>
    private void BuildTabs()
    {
        _tabs.Children.Clear();
        _tabButtons.Clear();
        _tabStrip.SetCurrentValue(ScrollViewer.OffsetProperty, default(Vector));
        var questions = _draft?.Questions ?? Array.Empty<AskedQuestion>();
        for (var i = 0; i < questions.Count; i++)
        {
            var index = i;
            var label = new TextBlock { Text = questions[i].Header };
            label.Classes.Add("ClaudeChatQuestionTabLabel");
            var tab = new Button { Content = label };
            tab.Classes.Add("ClaudeChatButton");
            tab.Classes.Add("ClaudeChatQuestionTab");
            AutomationProperties.SetName(tab, questions[i].Header);
            tab.Click += (_, _) => ShowTab(index);
            tab.GotFocus += (_, _) => tab.BringIntoView();
            _tabs.Children.Add(tab);
            _tabButtons.Add(tab);
        }
        UpdateTabs();
    }

    private void UpdateTabs()
    {
        var draft = _draft;
        for (var i = 0; i < _tabButtons.Count; i++)
        {
            _tabButtons[i].Classes.Set("current", draft != null && draft.Current == i);
            _tabButtons[i].Classes.Set("answered", draft != null && draft.IsAnswered(i));
        }
    }

    /// <summary>A tab clicked: its question; a folded card opens on it.</summary>
    private void ShowTab(int index)
    {
        if (_draft == null) return;
        CancelAdvance();
        _draft.Current = index;
        if (_folded) FoldClicked?.Invoke();
    }

    /// <summary>
    /// The question of the tab on view, with a row for each option and "Other" last, "Other"'s field under it; with no draft, "No
    /// questions provided". Built anew for each question, so that no row of another one keeps the keyboard.
    /// </summary>
    private void ShowQuestion()
    {
        _options.Children.Clear();
        _rows.Clear();
        _otherRow = null;
        _otherText = null;
        _area.SetCurrentValue(ScrollViewer.OffsetProperty, default(Vector)); // a question starts at its top
        var draft = _draft;
        _empty.IsVisible = draft == null;
        _question.IsVisible = draft != null;
        _options.IsVisible = draft != null;
        if (draft == null)
        {
            _shown = -1;
            _field.IsVisible = false;
            UpdatePreview();
            return;
        }
        var index = draft.Current;
        var asked = draft.Questions[index];
        _shown = index;
        _question.Text = asked.Question;
        foreach (var option in asked.Options) AddRow(index, asked.MultiSelect, option.Label, option.Description);
        AddRow(index, asked.MultiSelect, null, null);
        _options.Children.Add(_field);
        UpdateChoices();
        UpdatePreview(); // on its first option
        PostKeyMarks(); // the rows are new: the keyboard may have gone with the old ones
    }

    /// <summary>A row of the question: a radio button for a single choice, a check box for a multiple one; null is "Other".</summary>
    private void AddRow(int question, bool multiple, string? label, string? description)
    {
        var text = new TextBlock { Text = label ?? Strings.QuestionOther };
        text.Classes.Add("ClaudeChatQuestionLabel");
        Control line = text;
        var number = _rows.Count + 1; // the key of the option: its place, and "Other"'s is the one after the last option
        if (number <= MaxKey)
        {
            // the label and its key on one line, the key at the right (the label first, so a reader meets it first)
            var key = new TextBlock { Text = number.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            key.Classes.Add("ClaudeChatQuestionKey");
            Grid.SetColumn(key, 1);
            line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { text, key } };
        }
        var content = new StackPanel { Children = { line } };
        if (!string.IsNullOrEmpty(description))
        {
            var note = new TextBlock { Text = description };
            note.Classes.Add("ClaudeChatQuestionDescription");
            content.Children.Add(note);
        }
        ToggleButton row = multiple ? new CheckBox() : new RadioButton();
        row.Content = content;
        row.Classes.Add("ClaudeChatQuestionOption");
        AutomationProperties.SetName(row, text.Text);
        if (number <= MaxKey) AutomationProperties.SetAcceleratorKey(row, number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        row.PropertyChanged += (_, e) =>
        {
            if (e.Property == ToggleButton.IsCheckedProperty) OnRowChecked(question, label, e.GetNewValue<bool?>() == true);
        };
        row.Click += (_, _) => Clicked(question, label);
        WatchHighlight(row);
        if (label == null)
        {
            row.Classes.Add("other");
            _otherRow = row;
            _otherText = text;
        }
        _options.Children.Add(row);
        _rows.Add((row, label));
    }

    /// <summary>
    /// A row chosen with a key: the draft chooses it (a key never moves on by itself; Enter on the chosen option does). "Other" takes
    /// the keyboard to its field once chosen.
    /// </summary>
    private void Choose(int question, string? label)
    {
        var draft = _draft;
        if (draft == null || question != _shown) return;
        if (label == null)
        {
            CancelAdvance();
            draft.ChooseOther(question);
            if (draft.OtherChosen(question)) _field.Focus(NavigationMethod.Tab);
            return;
        }
        draft.Choose(question, label);
    }

    /// <summary>
    /// A row checked or unchecked by anything but the card itself: the mouse's click, a tap, or a screen reader that selects or
    /// toggles the row through its automation peer. The draft takes it, so what the row shows (and the reader says) is what is sent:
    /// a row checked is chosen, and a check box unchecked is unchosen, in the order they are checked. A radio button unchecked only by
    /// its group is left to the row checked, which comes with it; one unchecked alone gets its mark back from the draft, which keeps
    /// a single choice until another is made. Nothing here moves on to the next tab: only a click does (<see cref="Clicked"/>).
    /// </summary>
    private void OnRowChecked(int question, string? label, bool isChecked)
    {
        if (_writingChoices || _draft is not { } draft || question != _shown) return;
        var multiple = draft.Questions[question].MultiSelect;
        var inDraft = label == null ? draft.OtherChosen(question) : draft.Chosen(question).Contains(label);
        if (inDraft == isChecked) return;
        if (!isChecked && !multiple)
        {
            Dispatcher.UIThread.Post(UpdateChoices); // after the row its group checked has had its say
            return;
        }
        if (label == null)
        {
            CancelAdvance();
            draft.ChooseOther(question);
        }
        else
        {
            draft.Choose(question, label);
        }
    }

    /// <summary>
    /// A row clicked, before the pause too: the row has already gone to the draft as it was checked (<see cref="OnRowChecked"/>), so
    /// the click only does what a click adds. On a single choice of a question that is not the last it moves on to the next tab
    /// <see cref="AdvanceTime"/> later, a click on the option already chosen too; "Other" never does, and takes the keyboard to its
    /// field once chosen.
    /// </summary>
    private void Clicked(int question, string? label)
    {
        var draft = _draft;
        if (draft == null || question != _shown) return;
        if (label == null)
        {
            CancelAdvance();
            if (draft.OtherChosen(question)) _field.Focus(NavigationMethod.Tab);
            return;
        }
        if (!draft.Questions[question].MultiSelect && draft.Chosen(question).Contains(label) && !draft.IsLast) StartAdvance(question);
    }

    /// <summary>
    /// The rows as the draft has them, and "Other"'s field with its text while "Other" is chosen. The card's own marks are not
    /// choices (<see cref="OnRowChecked"/>).
    /// </summary>
    private void UpdateChoices()
    {
        var draft = _draft;
        if (draft == null || _shown < 0) return;
        var chosen = draft.Chosen(_shown);
        _writingChoices = true;
        try
        {
            foreach (var (row, label) in _rows)
                row.SetCurrentValue(ToggleButton.IsCheckedProperty, label == null ? draft.OtherChosen(_shown) : chosen.Contains(label));
        }
        finally
        {
            _writingChoices = false;
        }
        _field.IsVisible = draft.OtherChosen(_shown);
        WriteField(draft.Typed(_shown));
    }

    /// <summary>
    /// What is typed in "Other"'s field goes to the draft, which keeps it as it can be sent: when it keeps something else (a text the
    /// box's limit cut inside a pair, half a pair from a paste), the field gets the draft's text back, with the caret at its end. The
    /// typing counts for the guard of a send from the keyboard.
    /// </summary>
    private void OnFieldChanged()
    {
        if (_writingField || _draft is not { } draft || _shown < 0) return;
        _fieldTypedAt = Clock.Now;
        var typed = _field.Text ?? "";
        draft.SetTyped(_shown, typed);
        WriteField(draft.Typed(_shown));
    }

    private void WriteField(string text)
    {
        if ((_field.Text ?? "") == text) return;
        _writingField = true;
        try
        {
            _field.Text = text;
            _field.CaretIndex = text.Length;
        }
        finally
        {
            _writingField = false;
        }
    }

    private void StartAdvance(int question)
    {
        _advanceFrom = question;
        _advanceAt = Clock.Now + AdvanceTime;
        TicksNeeded?.Invoke();
    }

    private void CancelAdvance() => _advanceAt = null;

    private void Submit()
    {
        if (!CanSubmit) return; // drawn disabled then; nothing goes that the conversation could refuse
        Submitted?.Invoke(_draft!.Answers());
    }

    private void Decline()
    {
        if (_armed && _request != null) Declined?.Invoke(); // it may have just appeared under the pointer
    }

    /// <summary>
    /// A question other than the one on view still has no answer: the button says "Next question" and moves on. Once the one on view
    /// is the only one left, or none is, it says "Submit answers" (which waits for the answer, if the one on view has none).
    /// </summary>
    private bool NextMode => _draft is { } draft && NextUnanswered(draft) >= 0;

    /// <summary>
    /// "Next question" can act: the frame's pause is over and the question on view has an answer. The one it goes to is the first
    /// without an answer after this one, going round to the first.
    /// </summary>
    private bool CanNext =>
        _armed && _request != null && ReferenceEquals(_request, _draftRequest) && _draft is { } draft
        && draft.IsAnswered(draft.Current) && NextUnanswered(draft) >= 0;

    /// <summary>The first question without an answer after the one on view, going round to the first; -1 when none is left.</summary>
    private static int NextUnanswered(QuestionDraft draft)
    {
        var count = draft.Questions.Count;
        for (var step = 1; step < count; step++)
        {
            var index = (draft.Current + step) % count;
            if (!draft.IsAnswered(index)) return index;
        }
        return -1;
    }

    /// <summary>What a click on the button does: moves on to the next question without an answer, or sends once every question has one.</summary>
    private void PressButton()
    {
        if (!NextMode) Submit();
        else GoNext();
    }

    private void GoNext()
    {
        if (!CanNext) return; // drawn disabled then
        var draft = _draft!;
        // read before the change: the button goes dim with it, and with it goes its ring
        var onButton = _submit.IsKeyboardFocusWithin;
        var method = _submit.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Pointer;
        CancelAdvance();
        draft.Current = NextUnanswered(draft);
        // the button goes dim: the keyboard goes to the question it opened, showing it when a key brought it there (as a tab does), not after a click
        if (onButton) FocusStart(method);
    }

    private void UpdateSubmit()
    {
        var next = NextMode;
        _submitText.Text = next ? Strings.QuestionNext : Strings.QuestionSubmit;
        _submit.IsEnabled = next ? CanNext : CanSubmit;
        UpdateHint();
    }

    /// <summary>Folded, only the bar is left; the fold button names the other state, and the touch layout, where the card does not fold, has none.</summary>
    private void UpdateFold()
    {
        var name = _folded ? Strings.PermissionExpand : Strings.PermissionCollapse;
        _bar.Classes.Set("folded", _folded);
        _fold.Classes.Set("folded", _folded);
        _fold.IsVisible = !IsTouch;
        AutomationProperties.SetName(_fold, name);
        ToolTip.SetTip(_fold, name);
        _layout.IsVisible = !_folded; // the options and the preview
        _submit.IsVisible = !_folded;
        UpdateHint();
    }

    /// <summary>
    /// The question area's most height: the extension's clamp(4em, 70vh - 8.5em, 40vh), the em being the card's font, or the
    /// preview's heights when the question shows one (<see cref="SizeAroundPreview"/>). No ceiling while the view's height is unknown;
    /// the frame's own (70 % of the view) holds anyway.
    /// </summary>
    private void UpdateAreaHeight()
    {
        var em = GetValue(EmProperty);
        var cap = _viewHeight > 0
            ? Math.Max(AreaMinEm * em, Math.Min(AreaViewShare * _viewHeight - AreaLessEm * em, AreaMaxShare * _viewHeight))
            : double.PositiveInfinity;
        if (!SizeAroundPreview(em, cap)) _area.MaxHeight = cap;
    }

    /// <summary>The lines over and under the question show the widget's border where there is more to scroll to, as the reason's do.</summary>
    private void UpdateEdges()
    {
        var hidden = _area.Extent.Height - _area.Viewport.Height;
        var scrolls = hidden > 0.5;
        _topLine.Classes.Set("more", scrolls && _area.Offset.Y > 0.5);
        _bottomLine.Classes.Set("more", scrolls && _area.Offset.Y < hidden - 0.5);
    }

    private void Label()
    {
        var strings = Strings;
        UpdateSubmit(); // the button's text and the hint
        _empty.Text = strings.QuestionNoQuestions;
        _field.Watermark = strings.QuestionTypeYourAnswer;
        AutomationProperties.SetName(_close, strings.QuestionClose);
        ToolTip.SetTip(_close, strings.QuestionClose);
        if (_otherText != null) _otherText.Text = strings.QuestionOther;
        if (_otherRow != null) AutomationProperties.SetName(_otherRow, strings.QuestionOther);
        ShowHighlight(); // the preview's caption of "Other", its name and "No preview for this option"
        UpdateFold();
    }
}
