using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json;
using ClaudeCliProtocol;

namespace ClaudeVisualChat;

/// <summary>One entry of the conversation list.</summary>
public abstract class ChatItem : ChatObservableObject
{
}

/// <summary>
/// A line under a message, for something the IDE sent along with it: the output of a terminal, a browser tab, the browser's
/// instructions, or the code selected in the editor. <paramref name="Kind"/> is a stable code (<c>terminal</c>, <c>browser-tab</c>,
/// <c>browser-instructions</c>, <c>selection</c>), <paramref name="Label"/> the text of the line ("Terminal output: build"), in the
/// language of the conversation, and <paramref name="Content"/> what the block held (empty for a block that held nothing).
/// </summary>
public sealed record MessageContext(string Kind, string Label, string Content)
{
    /// <summary>
    /// Whether the line is open to its content. It is kept here, not in the control, because the list recycles its rows; the view
    /// changes it, and it takes no part in equality.
    /// </summary>
    internal bool IsExpanded { get; set; }

    public bool Equals(MessageContext? other) =>
        other != null && Kind == other.Kind && Label == other.Label && Content == other.Content;

    public override int GetHashCode() => (Kind, Label, Content).GetHashCode();
}

/// <summary>A message the user sent.</summary>
public sealed class UserMessageItem : ChatItem
{
    private DateTimeOffset? _timestamp;
    private bool _isTextExpanded;

    public UserMessageItem(string text, IReadOnlyList<ChatImage>? images = null)
        : this(text, images, null)
    {
    }

    public UserMessageItem(string text, IReadOnlyList<ChatImage>? images, IReadOnlyList<ChatFile>? files)
    {
        Text = text ?? "";
        Images = images ?? Array.Empty<ChatImage>();
        Files = files ?? Array.Empty<ChatFile>();
    }

    /// <summary>What the user wrote, without the lines that name the attached files.</summary>
    public string Text { get; }

    /// <summary>The images sent with the message; empty when there are none.</summary>
    public IReadOnlyList<ChatImage> Images { get; }

    /// <summary>
    /// The files sent with the message; empty when there are none. A message read back from the claude or from a
    /// session file has the files its marker lines name, with no size.
    /// </summary>
    public IReadOnlyList<ChatFile> Files { get; }

    /// <summary>
    /// What the IDE sent before the text, as expandable lines under the message (a terminal's output, a browser tab, the browser's
    /// instructions, a selection of code); empty when there is none. Only a message read back from a session file has them.
    /// </summary>
    public IReadOnlyList<MessageContext> Context { get; init; } = Array.Empty<MessageContext>();

    /// <summary>When it was sent; null when unknown. The view shows it above the message.</summary>
    public DateTimeOffset? Timestamp
    {
        get => _timestamp;
        set => SetField(ref _timestamp, value);
    }

    /// <summary>
    /// Whether the text shows whole instead of folded at 60 px behind "Show more". Only a text taller than that folds; "Show more"
    /// and "Show less" turn it on and off. It lives here because the list recycles its rows.
    /// </summary>
    public bool IsTextExpanded
    {
        get => _isTextExpanded;
        set => SetField(ref _isTextExpanded, value);
    }

    /// <summary>
    /// The line under the message while it is held in <see cref="ChatConversation.QueuedMessages"/> (it ran at once, while Claude
    /// worked); a <see cref="MetaLineItem"/> under it once it goes into the list. Null for none. The conversation changes it by
    /// putting the message back in its place in the queue, which is what the view follows.
    /// </summary>
    internal string? QueuedNotice { get; set; }

    /// <summary>
    /// False for a line the user did not write: the claude's own (synthetic) one, or one of a subagent's. The reply box does not recall it
    /// with the arrow keys. True for every other message, and for one built by hand.
    /// </summary>
    internal bool IsUserPrompt { get; set; } = true;
}

/// <summary>Text from Claude; grows while <see cref="IsStreaming"/>.</summary>
public sealed class AssistantTextItem : ChatItem
{
    private string _text = "";
    private bool _isStreaming;
    private DateTimeOffset? _timestamp;
    private bool _isBookmarked;
    private string? _uuid;
    private bool? _rating;

    public string Text
    {
        get => _text;
        set => SetField(ref _text, value ?? "");
    }

    /// <summary>
    /// When Claude wrote it, from its assistant line; null while it is still arriving or when the line has none.
    /// </summary>
    public DateTimeOffset? Timestamp
    {
        get => _timestamp;
        set => SetField(ref _timestamp, value);
    }

    public bool IsStreaming
    {
        get => _isStreaming;
        set => SetField(ref _isStreaming, value);
    }

    /// <summary>
    /// Whether the user bookmarked it, with the bookmark button under the turn it ends (the view marks the last text of a turn). It is
    /// kept here, in memory, because the list recycles its rows.
    /// </summary>
    public bool IsBookmarked
    {
        get => _isBookmarked;
        set => SetField(ref _isBookmarked, value);
    }

    /// <summary>
    /// The <c>uuid</c> of the claude's line that brought it (what a rating names it by); null for an item built by hand, or while it
    /// is still arriving.
    /// </summary>
    public string? Uuid
    {
        get => _uuid;
        internal set => SetField(ref _uuid, value);
    }

    /// <summary>The user's rating of the turn this text ends: true for good, false for bad, null for none. Kept for the row that shows it.</summary>
    internal bool? Rating
    {
        get => _rating;
        set => SetField(ref _rating, value);
    }
}

/// <summary>Claude's thinking; collapsed unless <see cref="IsExpanded"/>.</summary>
public sealed class ThinkingItem : ChatItem
{
    private string _text = "";
    private bool _isStreaming;
    private bool _isExpanded;
    private long? _durationMs;
    private long? _estimatedTokens;
    private readonly TokenCountUp _countUp = new TokenCountUp();

    public string Text
    {
        get => _text;
        set => SetField(ref _text, value ?? "");
    }

    public bool IsStreaming
    {
        get => _isStreaming;
        set => SetField(ref _isStreaming, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    /// <summary>
    /// How long the thought took, once it is whole: from the session file, or from the conversation's clock between
    /// the start and the end of the thought as it arrived. Null while it arrives, or when nothing tells it.
    /// </summary>
    public long? DurationMs
    {
        get => _durationMs;
        set => SetField(ref _durationMs, value);
    }

    /// <summary>
    /// The tokens the claude has used thinking so far, while the thought arrives (<c>system/thinking_tokens</c>, or the sum of its
    /// deltas); null when nothing tells, and again once the turn ends. Only the main agent's thoughts have it. The line counts up to
    /// it over a few seconds (<see cref="DisplayedTokens"/>), so what is shown is not this value at once.
    /// </summary>
    public long? EstimatedTokens
    {
        get => _estimatedTokens;
        internal set
        {
            if (_estimatedTokens == value) return;
            _countUp.Set(value, TokenCountUp.NowMs()); // before the event: the line that follows it reads the count
            SetField(ref _estimatedTokens, value);
        }
    }

    /// <summary>The count the line shows at <paramref name="nowMs"/> (the clock of <see cref="TokenCountUp.NowMs"/>): the estimate on its way up.</summary>
    internal long DisplayedTokens(long nowMs) => _countUp.Display(nowMs);

    /// <summary>True while the count shown is still on its way to <see cref="EstimatedTokens"/>.</summary>
    internal bool IsCountingUp(long nowMs) => _countUp.IsMoving(nowMs);

    /// <summary>The <c>uuid</c> of the claude's line that brought it (what a later line names to replace it); null until that line comes.</summary>
    internal string? Uuid { get; set; }
}

/// <summary>
/// Claude called the advisor: a line of the timeline that reads "Advisor", in bold. <see cref="AdvisorResultItem"/> with the same id is
/// its verdict, when it comes.
/// </summary>
public sealed class AdvisorCallItem : ChatItem
{
    public AdvisorCallItem(string toolUseId)
    {
        ToolUseId = toolUseId ?? "";
    }

    /// <summary>The call's id (<c>srvtoolu_…</c>).</summary>
    public string ToolUseId { get; }

    /// <summary>The <c>uuid</c> of the claude's line that brought it (what a later line names to replace it); null until that line comes.</summary>
    internal string? Uuid { get; set; }
}

/// <summary>
/// The advisor's verdict: a line like a thought's, "Advisor has reviewed the conversation" (or that it declined, or was unavailable), which
/// opens to what it said when that came readable (<see cref="CanExpand"/>). It shows without its call when the call never came.
/// </summary>
public sealed class AdvisorResultItem : ChatItem
{
    private AdvisorOutcome _outcome;
    private string? _text;
    private string? _errorCode;
    private bool _isExpanded;

    public AdvisorResultItem(string toolUseId)
    {
        ToolUseId = toolUseId ?? "";
    }

    /// <summary>The id of the call it answers.</summary>
    public string ToolUseId { get; }

    public AdvisorOutcome Outcome
    {
        get => _outcome;
        internal set
        {
            if (SetField(ref _outcome, value)) OnPropertyChanged(nameof(CanExpand));
        }
    }

    /// <summary>
    /// What the advisor said, in Markdown; null, empty or only white space when there is nothing to open (a redacted verdict, an
    /// error).
    /// </summary>
    public string? Text
    {
        get => _text;
        internal set
        {
            if (SetField(ref _text, value)) OnPropertyChanged(nameof(CanExpand));
        }
    }

    /// <summary>Why it was unavailable (<c>overloaded</c>…), shown after its line; null when not told.</summary>
    public string? ErrorCode
    {
        get => _errorCode;
        internal set => SetField(ref _errorCode, value);
    }

    /// <summary>Whether the line is open to <see cref="Text"/>; it lives here because the list recycles its rows.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    /// <summary>The line opens: the advisor was reached and said something readable.</summary>
    public bool CanExpand => Outcome != AdvisorOutcome.Unavailable && !string.IsNullOrWhiteSpace(Text);

    /// <summary>The <c>uuid</c> of the claude's line that brought it (what a later line names to replace it); null until that line comes.</summary>
    internal string? Uuid { get; set; }
}

/// <summary>State of a tool call.</summary>
public enum ToolStatus
{
    Running,
    Succeeded,
    Failed,
    Rejected,
    /// <summary>
    /// The call did not finish: the turn stopped before it ran (a question was open, or the user interrupted), or the user interrupted
    /// it while it ran, and then it may have done part of its work.
    /// </summary>
    Stopped,
}

/// <summary>A tool call, its result and, for a subagent, the items it produced (<see cref="Children"/>).</summary>
public sealed class ToolCallItem : ChatItem
{
    private string _toolUseId = "";
    private string _name = "";
    private string _summary = "";
    private JsonElement _input;
    private ToolStatus _status;
    private string? _resultText;
    private string? _fullResultText;
    private string? _rejectionReason;
    private IReadOnlyList<ChatImage>? _resultImages;
    private int _hiddenResultLines;
    private IReadOnlyList<DiffLine>? _diff;
    private IReadOnlyList<TodoEntry>? _todos;
    private bool _isExpanded;
    private bool _isOutputExpanded;
    private bool _isInputExpanded;
    private AgentInfo? _agent;
    private string? _liveOutput;
    private long _liveOutputBytes;
    private bool _liveOutputTruncated;
    private bool _questionDeclined;
    private bool _sessionEnded;
    private bool _questionsFolded;

    public string ToolUseId
    {
        get => _toolUseId;
        set => SetField(ref _toolUseId, value ?? "");
    }

    public string Name
    {
        get => _name;
        set => SetField(ref _name, value ?? "");
    }

    /// <summary>One line about the call (a path, a command…); empty until the full input arrives.</summary>
    public string Summary
    {
        get => _summary;
        set => SetField(ref _summary, value ?? "");
    }

    /// <summary>The tool input; <c>{}</c> until the full input arrives.</summary>
    public JsonElement Input
    {
        get => _input;
        set => SetField(ref _input, value);
    }

    public ToolStatus Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    /// <summary>The first <see cref="ToolPresentation.OutputLines"/> lines of the result.</summary>
    public string? ResultText
    {
        get => _resultText;
        set => SetField(ref _resultText, value);
    }

    /// <summary>
    /// The whole result, up to <see cref="ToolPresentation.MaxKeptResultChars"/> characters; for Bash, PowerShell and TaskOutput
    /// without the plain color codes, and with the other control sequences and hidden characters shown as symbols. Null until the
    /// result arrives.
    /// </summary>
    public string? FullResultText
    {
        get => _fullResultText;
        internal set => SetField(ref _fullResultText, value);
    }

    /// <summary>
    /// What the claude's text of the result is made of, piece by piece; empty when it did not say. The lengths count the text as it
    /// came, so they fit <see cref="FullResultText"/> only when nothing was cut or changed there.
    /// </summary>
    internal IReadOnlyList<ResultPart> ResultParts { get; set; } = Array.Empty<ResultPart>();

    /// <summary>The images the result carried (a screenshot of Claude in Chrome); null when it came with none or has not arrived.</summary>
    public IReadOnlyList<ChatImage>? ResultImages
    {
        get => _resultImages;
        internal set => SetField(ref _resultImages, value);
    }

    /// <summary>
    /// What the user typed when they refused the call: the result's text when the claude marked it as refused by the user
    /// and the text is not its standard sentence. Null for a refusal without a reason, and for a call that was not refused.
    /// </summary>
    public string? RejectionReason
    {
        get => _rejectionReason;
        internal set => SetField(ref _rejectionReason, value);
    }

    /// <summary>
    /// What a running Bash or PowerShell command has printed so far, as the claude last told the host
    /// (<see cref="ChatConversation.TaskOutputRequested"/>): without terminal codes, each line as a terminal leaves it after its carriage
    /// returns, and its last 100,000 characters at most. Null when nothing was told, and again once the result arrives or the call
    /// stops running without one.
    /// </summary>
    public string? LiveOutput
    {
        get => _liveOutput;
        internal set => SetField(ref _liveOutput, value);
    }

    /// <summary>How many bytes the command has printed in all (the answer's <c>total_bytes</c>), with <see cref="LiveOutput"/>.</summary>
    internal long LiveOutputBytes
    {
        get => _liveOutputBytes;
        set => SetField(ref _liveOutputBytes, value);
    }

    /// <summary>The claude kept only the end of what the command printed (the answer's <c>truncated</c>), with <see cref="LiveOutput"/>.</summary>
    internal bool LiveOutputTruncated
    {
        get => _liveOutputTruncated;
        set => SetField(ref _liveOutputTruncated, value);
    }

    /// <summary>Result lines left out of <see cref="ResultText"/>.</summary>
    public int HiddenResultLines
    {
        get => _hiddenResultLines;
        set => SetField(ref _hiddenResultLines, value);
    }

    public IReadOnlyList<DiffLine>? Diff
    {
        get => _diff;
        set => SetField(ref _diff, value);
    }

    public IReadOnlyList<TodoEntry>? Todos
    {
        get => _todos;
        set => SetField(ref _todos, value);
    }

    /// <summary>Items of the subagent this call started.</summary>
    public ObservableCollection<ChatItem> Children { get; } = new ObservableCollection<ChatItem>();

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    /// <summary>
    /// Whether the output (OUT) shows whole instead of cut at 60 px. A click on a long output turns it on and another turns it off.
    /// It lives here because the list recycles its rows.
    /// </summary>
    public bool IsOutputExpanded
    {
        get => _isOutputExpanded;
        set => SetField(ref _isOutputExpanded, value);
    }

    /// <summary>The same for what went in: the command (IN) or the file written.</summary>
    public bool IsInputExpanded
    {
        get => _isInputExpanded;
        set => SetField(ref _isInputExpanded, value);
    }

    /// <summary>
    /// For an Agent (or Task) call, the agent it started, which the conversation links when it knows it: its row reads the prompt
    /// and, for a background agent, its state there. Null for any other call, and for an item built by hand.
    /// </summary>
    internal AgentInfo? Agent
    {
        get => _agent;
        set => SetField(ref _agent, value);
    }

    /// <summary>The <c>uuid</c> of the claude's line that brought it (what a later line names to replace it); null until that line comes.</summary>
    internal string? Uuid { get; set; }

    /// <summary>
    /// For an <c>AskUserQuestion</c> call, the user declined its card (<see cref="ChatConversation.AnswerPermission"/> with a deny), marked
    /// before the result comes: the row says "Declined" whatever the result says (a deny with the host's own message, say).
    /// </summary>
    internal bool QuestionDeclined
    {
        get => _questionDeclined;
        set => SetField(ref _questionDeclined, value);
    }

    /// <summary>
    /// For an <c>AskUserQuestion</c> call, the history ended with it still without a result (the session ended before an answer); a
    /// request for it or a result that comes after all clears it.
    /// </summary>
    internal bool SessionEnded
    {
        get => _sessionEnded;
        set => SetField(ref _sessionEnded, value);
    }

    /// <summary>
    /// For an <c>AskUserQuestion</c> call, its state line is folded and the list of its questions hidden; it starts open. It lives here
    /// because the list recycles its rows.
    /// </summary>
    internal bool QuestionsFolded
    {
        get => _questionsFolded;
        set => SetField(ref _questionsFolded, value);
    }
}

/// <summary>Duration, tokens and cost of a finished turn.</summary>
public sealed class TurnFooterItem : ChatItem
{
    public TurnFooterItem(long? durationMs, long? inputTokens, long? outputTokens, double? costUsd, bool isError)
    {
        DurationMs = durationMs;
        InputTokens = inputTokens;
        OutputTokens = outputTokens;
        CostUsd = costUsd;
        IsError = isError;
    }

    public long? DurationMs { get; }

    public long? InputTokens { get; }

    public long? OutputTokens { get; }

    public double? CostUsd { get; }

    public bool IsError { get; }
}

/// <summary>
/// The token count of a thought on its way up, like the extension's: the first value takes 1,200 ms to reach; each next one takes the
/// time since the one before, but no less than 300 ms and no more than 3,000 ms; a value below the count shown is shown at once. The
/// state is the item's, so a row of the list that is reused for another item shows that item's count.
/// </summary>
internal sealed class TokenCountUp
{
    /// <summary>The time the first value takes to reach.</summary>
    internal const long FirstMs = 1200;

    internal const long MinMs = 300;

    internal const long MaxMs = 3000;

    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    private bool _hasValue;
    private long _from;
    private long _to;
    private long _startMs;
    private long _durationMs;
    private long _lastMs;

    /// <summary>Test seam: the milliseconds <see cref="NowMs"/> gives, in place of the real clock.</summary>
    internal static Func<long>? ClockOverride { get; set; }

    /// <summary>Milliseconds on a clock that only goes forward.</summary>
    internal static long NowMs() => ClockOverride?.Invoke() ?? Clock.ElapsedMilliseconds;

    /// <summary>A new target at <paramref name="nowMs"/>; null forgets the count.</summary>
    internal void Set(long? value, long nowMs)
    {
        if (value == null)
        {
            _hasValue = false;
            _from = _to = 0;
            return;
        }
        var shown = Display(nowMs);
        if (!_hasValue)
        {
            _from = 0;
            _durationMs = FirstMs;
        }
        else if (value.Value < shown)
        {
            _from = value.Value; // a lower value jumps straight to it
            _durationMs = 0;
        }
        else
        {
            _from = shown;
            _durationMs = Math.Max(MinMs, Math.Min(MaxMs, nowMs - _lastMs));
        }
        _hasValue = true;
        _to = value.Value;
        _startMs = nowMs;
        _lastMs = nowMs;
    }

    /// <summary>The count shown at <paramref name="nowMs"/>.</summary>
    internal long Display(long nowMs)
    {
        if (!_hasValue) return 0;
        if (_durationMs <= 0 || nowMs >= _startMs + _durationMs) return _to;
        if (nowMs <= _startMs) return _from;
        return _from + (long)((_to - _from) * ((nowMs - _startMs) / (double)_durationMs));
    }

    internal bool IsMoving(long nowMs) => _hasValue && _durationMs > 0 && nowMs < _startMs + _durationMs;
}

/// <summary>What a <see cref="NoticeItem"/> tells.</summary>
public enum NoticeKind
{
    /// <summary>The user stopped the claude.</summary>
    Interrupted,
    Compacted,
    ApiRetry,
    TurnFailed,
    /// <summary>The user stopped the claude while it used a tool.</summary>
    ToolInterrupted,
}

/// <summary>A one-line notice; the view picks the text for <see cref="Kind"/>.</summary>
public sealed class NoticeItem : ChatItem
{
    public NoticeItem(NoticeKind kind)
    {
        Kind = kind;
    }

    public NoticeKind Kind { get; }

    /// <summary>The error text the claude gave for a failed turn or a retry; null when it gave none. Screen readers hear it.</summary>
    public string? Message { get; init; }
}

/// <summary>
/// The card that marks a compaction of the conversation: "Compacted chat · manual · 36k tokens freed", closed until it is opened to
/// the summary the claude wrote. It replaces the notice (<see cref="NoticeKind.Compacted"/>) that the boundary and the summary used to be.
/// </summary>
public sealed class CompactionItem : ChatItem
{
    private string? _summary;
    private bool _isExpanded;

    /// <summary>What started it: <c>manual</c> (the user ran <c>/compact</c>) or <c>auto</c> (the context was full); empty when the line does not tell.</summary>
    public string Trigger { get; init; } = "";

    /// <summary>The tokens the conversation held before; null when not told.</summary>
    public long? TokensBefore { get; init; }

    /// <summary>The summary the claude wrote of the conversation, in Markdown; null until it arrives, or when it never does.</summary>
    public string? Summary
    {
        get => _summary;
        set => SetField(ref _summary, value);
    }

    /// <summary>Whether the card is open to the summary.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }
}

/// <summary>
/// A message that came from somewhere other than the user: an agent, another session, a channel, or the notice of a background task. It is
/// a line that opens: "Message from @maria: the first words…". It is not a <see cref="UserMessageItem"/>, so it is no prompt: it does not
/// pin to the top of the view, does not count as one in the prompt history, and has no part in a turn's copy.
/// </summary>
public sealed class ExternalMessageItem : ChatItem
{
    private bool _isExpanded;

    /// <param name="kind">
    /// <c>agent</c>, <c>cross-session</c>, <c>channel</c> or <c>task-notification</c>, or the name of the tag of a wrapped notice
    /// (<c>teammate-message</c>, <c>bash-stdout</c>…).
    /// </param>
    public ExternalMessageItem(string kind)
    {
        Kind = kind ?? "";
    }

    /// <summary>What sort of message it is (see the constructor).</summary>
    public string Kind { get; }

    /// <summary>
    /// The short name of the sender, with every character that is no letter, digit, dot, dash or underscore turned into "-", and cut at
    /// 20 characters with "…". Null when the line did not record who sent it: the card then says so ("Sender not recorded").
    /// </summary>
    public string? Sender { get; init; }

    /// <summary>The sender's name as it came, when it differs from <see cref="Sender"/> (shown as "From …" when open); else null.</summary>
    public string? SenderName { get; init; }

    /// <summary>The first line of the body, whitespace collapsed, up to 512 characters and then "…"; empty when the body has no text.</summary>
    public string Preview { get; init; } = "";

    /// <summary>The attributes of the tag, in order (<c>from</c>, <c>source</c>…), as they were written.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Attributes { get; init; } = Array.Empty<KeyValuePair<string, string>>();

    /// <summary>The message itself, line breaks kept. For the notice of a task, its summary.</summary>
    public string Body { get; init; } = "";

    /// <summary>Whether the card is open. It lives here because the list recycles its rows.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    /// <summary>The parts of the message, for the card that does not know the sender (and for the notice of a task).</summary>
    internal IReadOnlyList<TaggedSection> Sections { get; init; } = Array.Empty<TaggedSection>();

    /// <summary>Whether <see cref="Sections"/> are drawn as a list of two columns (a notice of a task).</summary>
    internal bool UsesColumns { get; init; }
}

/// <summary>What a slash command the claude ran locally printed (<c>/compact</c>, <c>/context</c>…).</summary>
public sealed class CommandOutputItem : ChatItem
{
    public CommandOutputItem(string text)
    {
        Text = text ?? "";
    }

    public string Text { get; }
}

/// <summary>
/// A line the conversation says to the user about a command or an event of its own (what <c>/copy</c> did): italic, in the
/// secondary color, selectable. It has no part in the timeline.
/// </summary>
public sealed class MetaLineItem : ChatItem
{
    public MetaLineItem(string text)
    {
        Text = text ?? "";
    }

    public string Text { get; }
}

/// <summary>
/// The notice that a message from another session is held for the user to review, still held, released to the claude or dropped
/// (<c>system/peer_message_hold</c>): a line like a <see cref="MetaLineItem"/>, with a link after it that asks the host to open the user
/// settings file when <see cref="PointsToUserSettings"/> and the host listens to <see cref="ChatConversation.UserSettingsFileRequested"/>.
/// </summary>
public sealed class PeerHoldItem : ChatItem
{
    public PeerHoldItem(string text, bool pointsToUserSettings)
    {
        Text = text ?? "";
        PointsToUserSettings = pointsToUserSettings;
    }

    /// <summary>The notice, in the language of the conversation when it was said.</summary>
    public string Text { get; }

    /// <summary>Whether the user settings file can change what the notice tells about (the link to it is for these).</summary>
    public bool PointsToUserSettings { get; }
}

/// <summary>
/// What a slash command printed in one line, as the extension shows it: a divider, the text between two wavy rules (the date line's).
/// "Set model to X" is "Switched to X" with the short label "Switched model". A label that does not fit, or any label in a panel of
/// 330 px or less, can be tapped to show the whole <see cref="Text"/>.
/// </summary>
public sealed class DividerItem : ChatItem
{
    private bool _isOpen;

    public DividerItem(string text, string? shortText = null)
    {
        Text = text ?? "";
        ShortText = string.IsNullOrEmpty(shortText) ? null : shortText;
    }

    /// <summary>The whole text.</summary>
    public string Text { get; }

    /// <summary>What a panel of 330 px or less shows in place of <see cref="Text"/> until it is tapped; null when there is no shorter label.</summary>
    public string? ShortText { get; }

    /// <summary>Whether the whole <see cref="Text"/> is shown, in as many lines as it takes.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set => SetField(ref _isOpen, value);
    }
}
