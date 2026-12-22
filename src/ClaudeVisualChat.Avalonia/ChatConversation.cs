using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using ClaudeVisualChat.Imaging;
using System.Text.Json;
using ClaudeCliProtocol;
using ClaudeVisualChat.Protocol;

namespace ClaudeVisualChat;

/// <summary>
/// The conversation as an observable list of items. Feed it the claude's output with <see cref="AppendLine"/> (or a
/// session file with <see cref="LoadTranscript"/>); what the user does comes back as events for the host to send to
/// the claude (see <see cref="StdinMessages"/>). Not thread-safe: call everything on the UI thread.
/// </summary>
public sealed class ChatConversation : ChatObservableObject
{
    private const string InterruptedText = "[Request interrupted by user]";
    private const string ToolInterruptedText = "[Request interrupted by user for tool use]";
    private const string TaskNotificationPrefix = TaskNotificationText.Prefix;
    private const string AgentTaskType = "local_agent";
    private const string RejectedResultPrefix = "User rejected";
    private const string RejectedTextPrefix = ToolErrorText.RefusalPrefix;
    private const string DefaultModelValue = "default";
    private const string ExitPlanModeTool = "ExitPlanMode";
    private const string AutoMode = "auto";
    private const string AcceptEditsMode = "acceptEdits";
    private static readonly string[] LocalCommandNames = { "context", "usage", "remote-control", "rc", "chrome", "copy", "tasks", "bashes", "workflows" };
    private static readonly IReadOnlyList<string> LocalCommandList = new System.Collections.ObjectModel.ReadOnlyCollection<string>(LocalCommandNames);

    /// <summary>How many of the latest finished replies <c>/copy N</c> counts.</summary>
    private const int CopyableReplies = 20;

    private readonly Dictionary<string, ToolCallItem> _tools = new Dictionary<string, ToolCallItem>();
    private readonly HashSet<ToolCallItem> _nestedTools = new HashSet<ToolCallItem>();
    private readonly List<ToolCallItem> _turnTools = new List<ToolCallItem>();
    private readonly List<LiveBlock> _live = new List<LiveBlock>();
    /// <summary>The advisor's lines by their call's id: each block comes twice in the stream (its start, then its line).</summary>
    private readonly Dictionary<string, AdvisorCallItem> _advisorCalls = new Dictionary<string, AdvisorCallItem>(StringComparer.Ordinal);
    private readonly Dictionary<string, AdvisorResultItem> _advisorResults = new Dictionary<string, AdvisorResultItem>(StringComparer.Ordinal);
    /// <summary>
    /// The main agent's message being streamed (its <c>message_start</c>); null when none is, or once the turn ended. Its blocks whose line
    /// has not come are an attempt the claude may abandon.
    /// </summary>
    private string? _streamingMessageId;
    /// <summary>Sent messages shown at once, oldest first, whose repetition by the claude has not arrived.</summary>
    private readonly List<MessageSubmittedEventArgs> _echoes = new List<MessageSubmittedEventArgs>();
    /// <summary>Messages sent since the conversation was idle, while the claude has not answered: they alone keep it busy.</summary>
    private readonly List<MessageSubmittedEventArgs> _unanswered = new List<MessageSubmittedEventArgs>();
    /// <summary>The messages of <see cref="QueuedMessages"/> as they were sent, in the same order.</summary>
    private readonly List<MessageSubmittedEventArgs> _held = new List<MessageSubmittedEventArgs>();
    /// <summary>
    /// The claude tells what became of the messages sent with their uuid (<c>command_lifecycle</c>): it says when it takes each held
    /// one, so a request to the API no longer releases them.
    /// </summary>
    private bool _claudeTellsLifecycle;
    /// <summary>Agents a session file left without an end: a task line from the live claude brings them back to running.</summary>
    private readonly HashSet<AgentInfo> _agentsStoppedByHistory = new HashSet<AgentInfo>();

    /// <summary>The tasks whose end came live (<c>system/task_notification</c>): a replayed notice of the same task is not shown again as a card.</summary>
    private readonly HashSet<string> _tasksToldLive = new HashSet<string>(StringComparer.Ordinal);
    /// <summary>The kinds of task <see cref="BackgroundTasks"/> lists: the workflows (shells and monitors may join them later).</summary>
    private static readonly string[] ListedTaskTypes = { "local_workflow" };
    /// <summary>When the <c>task_started</c> line of a listed kind came, for a task no snapshot has listed yet.</summary>
    private readonly Dictionary<string, DateTimeOffset> _backgroundStarts = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
    /// <summary>How the notification of a listed task said it ended, for when it leaves the snapshot.</summary>
    private readonly Dictionary<string, BackgroundTaskStatus> _backgroundEnds = new Dictionary<string, BackgroundTaskStatus>(StringComparer.Ordinal);
    /// <summary>An agent was added or its state changed since the agents were last looked at (see <see cref="Apply"/>).</summary>
    private bool _agentsChanged;
    /// <summary>How many times the agents' states were worked out; a test's way to see that a piece of text does not.</summary>
    internal int AgentStateUpdates { get; private set; }
    private readonly Dictionary<PendingPermission, AgentInfo> _requestAgents = new Dictionary<PendingPermission, AgentInfo>(); // queued requests without agent_id, and their agent
    private StreamJsonParser _parser = new StreamJsonParser();
    private int _runningAgents;
    private PendingPermission? _currentPermission;
    private PlanReview? _currentPlan;
    /// <summary>A plan was approved with the auto mode, and the claude has neither applied nor refused it yet (see <see cref="ApprovePlan"/>).</summary>
    private bool _autoModeAsked;
    private bool _isBusy;
    private bool _isStreaming;
    private string? _status;
    private readonly HashSet<string> _startupHooks = new HashSet<string>(StringComparer.Ordinal);
    private string? _sessionId;
    private string? _model;
    private string? _requestedModel;
    private string? _effort;
    private string? _requestedEffort;
    private string? _fastModeState;
    private bool _ultrathinkAvailable;
    private string? _workingDirectory;
    private IReadOnlyList<SlashCommand> _commands = Array.Empty<SlashCommand>();
    private IReadOnlyList<string> _terminalCommands = Array.Empty<string>();
    private IReadOnlyList<ModelOption>? _availableModels;
    private ChatPanel _shownPanel;
    private ContextUsage? _contextUsage;
    private UsageLimits? _usageLimits;
    private AccountInfo? _account;
    private double _sessionCostUsd;
    private double _lastResultCostUsd;
    private long _sessionDurationMs;
    private long _sessionApiDurationMs;
    private long _lastResultApiMs;
    private string? _contextError;
    private string? _usageError;
    private string _permissionMode = "default";
    private bool _interruptedThisTurn;
    private bool _sawThinkingTokens;
    private CompactionItem? _compaction;
    private Func<DateTimeOffset> _clock = () => DateTimeOffset.Now;
    private DateTimeOffset? _cacheAnchor;
    private DateTimeOffset? _promptCacheExpiresAt;
    private TimeSpan? _promptCacheTtl;
    private bool _isPromptCacheCompacted;
    private ChatBrowserStatus _browserStatus;
    private string? _browserError;
    private ChatRemoteControlStatus _remoteControlStatus;
    private string? _remoteControlUrl;
    private string? _title;
    private string? _remoteControlError;
    private bool _autoModeNoticeSeen;
    private ModelRefusalFallback? _lastModelFallback;
    private AuthConflict? _authConflict;
    private string? _dismissedAuthConflictKey;

    private readonly ObservableCollection<AssistantTextItem> _bookmarks = new ObservableCollection<AssistantTextItem>();
    private ChatStrings _strings = ChatStrings.English;
    private int? _pendingCopy; // the N of a /copy typed while Claude works
    private EventHandler<LinkRequestedEventArgs>? _linkRequested;
    private EventHandler<FeedbackRequestedEventArgs>? _feedbackRequested;
    private EventHandler<PathActivatedEventArgs>? _pathActivated;
    private EventHandler? _userSettingsFileRequested;
    private readonly HashSet<string> _heldPeerMessages = new HashSet<string>(StringComparer.Ordinal); // the uuids shown as held
    private EventHandler<TaskOutputRequestedEventArgs>? _taskOutputRequested;
    private EventHandler<TaskStopRequestedEventArgs>? _taskStopRequested;

    public ChatConversation()
    {
        Bookmarks = new ReadOnlyObservableCollection<AssistantTextItem>(_bookmarks);
        PendingPermissions.CollectionChanged += OnPendingPermissionsChanged;
        Items.CollectionChanged += OnItemsChangedForBookmarks;
    }

    private readonly HashSet<AssistantTextItem> _watched = new HashSet<AssistantTextItem>();

    /// <summary>
    /// The list follows the mark: a reply of the list that is bookmarked by code (a host restoring them) joins <see cref="Bookmarks"/>,
    /// and leaves it when unmarked, as a click on the bookmark button does. A reply that leaves the list keeps its bookmark (the
    /// panel says it is no longer shown), except a reply the claude discarded (<see cref="Retire"/>); the items emptied take the
    /// bookmarks with them.
    /// </summary>
    private void OnItemsChangedForBookmarks(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var old in _watched) old.PropertyChanged -= OnWatchedItemChanged;
            _watched.Clear();
            if (_bookmarks.Count > 0) _bookmarks.Clear();
            foreach (var item in Items) Watch(item);
            return;
        }
        if (e.NewItems != null)
            foreach (var added in e.NewItems.OfType<AssistantTextItem>()) Watch(added);
    }

    private void Watch(ChatItem item)
    {
        if (!(item is AssistantTextItem reply) || !_watched.Add(reply)) return;
        reply.PropertyChanged += OnWatchedItemChanged;
        if (reply.IsBookmarked && !_bookmarks.Contains(reply)) _bookmarks.Add(reply);
    }

    private void OnWatchedItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AssistantTextItem.IsBookmarked) || !(sender is AssistantTextItem reply)) return;
        if (reply.IsBookmarked)
        {
            if (!_bookmarks.Contains(reply)) _bookmarks.Add(reply);
        }
        else _bookmarks.Remove(reply);
    }

    public event EventHandler<MessageSubmittedEventArgs>? MessageSubmitted;

    /// <summary>Raised by <see cref="UndoSubmit"/>: the reply box takes the text back when it is empty.</summary>
    public event EventHandler<MessageSubmittedEventArgs>? SubmitUndone;

    public event EventHandler<PermissionAnsweredEventArgs>? PermissionAnswered;

    /// <summary>
    /// Raised when the user asks for another permission mode (<see cref="SetPermissionMode"/>), before the claude
    /// confirms it: the host sends <c>set_permission_mode</c>, and <see cref="PermissionMode"/> changes only when the
    /// claude's answer arrives.
    /// </summary>
    public event EventHandler<PermissionModeRequestedEventArgs>? PermissionModeRequested;

    /// <summary>
    /// Raised when the user asks for another model (<see cref="SetModel"/>), before the claude confirms it: the host
    /// sends <c>set_model</c>; the model waits in <see cref="RequestedModel"/>, and <see cref="Model"/> changes only
    /// when the claude reports it.
    /// </summary>
    public event EventHandler<ModelRequestedEventArgs>? ModelRequested;

    /// <summary>
    /// Raised when the user asks for another effort level (<see cref="SetEffort"/>), before the claude confirms it:
    /// the host sends <c>apply_flag_settings</c>; the level waits in <see cref="RequestedEffort"/>, and
    /// <see cref="Effort"/> changes only when the claude reports it.
    /// </summary>
    public event EventHandler<EffortRequestedEventArgs>? EffortRequested;

    /// <summary>
    /// Raised for a local command (<see cref="LocalCommands"/>), by <see cref="InvokeCommand"/> and so by
    /// <see cref="Submit"/>: the host acts on it (the Remote Control, the browser); nothing goes to the claude.
    /// </summary>
    public event EventHandler<CommandInvokedEventArgs>? CommandInvoked;

    /// <summary>
    /// Raised by <c>/copy</c> with the text of the reply to copy: the view writes it to the clipboard and answers with
    /// <see cref="ReportCopy"/>. Without a view listening, nothing is copied and nothing is said.
    /// </summary>
    internal event EventHandler<string>? CopyRequested;

    /// <summary>
    /// The texts of the lines the conversation says itself (<see cref="MetaLineItem"/>): the view that shows it sets its own, so they
    /// come in its language; English until then. A line already in the list stays as it was said.
    /// </summary>
    internal ChatStrings Strings
    {
        get => _strings;
        set => _strings = value ?? ChatStrings.English;
    }

    public event EventHandler? StopRequested;

    /// <summary>Raised by <see cref="DisconnectBrowser"/> while the browser is not <see cref="ChatBrowserStatus.Off"/>: the host disconnects it and sets <see cref="BrowserStatus"/>.</summary>
    public event EventHandler? BrowserDisconnectRequested;

    /// <summary>Raised by <see cref="OpenRemoteControl"/> when there is a link: the host opens the URL; the component never does.</summary>
    public event EventHandler<RemoteControlLinkRequestedEventArgs>? RemoteControlLinkRequested;

    /// <summary>
    /// Raised when the user asks to open a web page of the view ("Learn how we use your feedback"): the host opens the URL; the
    /// component never does. The links show only while the host listens to this event.
    /// </summary>
    public event EventHandler<LinkRequestedEventArgs>? LinkRequested
    {
        add
        {
            _linkRequested += value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
        remove
        {
            _linkRequested -= value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Raised when the user clicks a file path in the view: the path in the header of a Read, Edit, Write, MultiEdit or NotebookEdit call, a code span of a
    /// reply that looks like a path (<c>src/app/main.css:42</c>), or a Markdown link whose target is not a web address (the line
    /// comes from <c>#L42</c> or <c>:42</c>). The host opens the file; the component never does. The paths look clickable only
    /// while the host listens to this event, so a host that does not is drawn exactly as before.
    /// </summary>
    public event EventHandler<PathActivatedEventArgs>? PathActivated
    {
        add
        {
            _pathActivated += value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
        remove
        {
            _pathActivated -= value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Raised when the user clicks "Open user settings file" in the notice of a held message from another session
    /// (<see cref="PeerHoldItem"/>): the host opens Claude Code's user settings file (<c>~/.claude/settings.json</c>); the component
    /// never does. The link shows only while the host listens to this event.
    /// </summary>
    public event EventHandler? UserSettingsFileRequested
    {
        add
        {
            _userSettingsFileRequested += value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
        remove
        {
            _userSettingsFileRequested -= value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Raised when the user rates a reply with the thumbs under its turn, takes the rating back, or sends what went wrong after a bad
    /// one (see <see cref="FeedbackRequestedEventArgs"/>): the host sends it to Anthropic. The thumbs show only while the host listens
    /// to this event, only under a reply that has its line's <see cref="AssistantTextItem.Uuid"/> (what the rating names it by), and
    /// never in a read-only view.
    /// </summary>
    public event EventHandler<FeedbackRequestedEventArgs>? FeedbackRequested
    {
        add
        {
            _feedbackRequested += value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
        remove
        {
            _feedbackRequested -= value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Raised while a Bash or PowerShell call runs in the foreground as a task of the claude (<c>system/task_started</c>, of the type
    /// <c>local_bash</c>), when the view wants what the command has printed so far: at most once a second for each command, and not
    /// while the answer to the last request has not come. The host makes a new request id, sets
    /// <see cref="TaskOutputRequestedEventArgs.RequestId"/> to it inside the handler and sends <see cref="StdinMessages.GetTaskOutput"/>
    /// with it; the claude's answer comes back through <see cref="AppendLine"/> and becomes the call's <see cref="ToolCallItem.LiveOutput"/>.
    /// The answer must reach <see cref="AppendLine"/> after the handler has returned: the request is known only then, so an answer
    /// given inside the handler (a test double, an in-process relay) is taken for a line of no request, and the command is not asked
    /// about again. The third error answer (a claude that does not know the request) stops the asking for that command, and so does an answer without <c>output</c> at once. Nothing is asked
    /// while the host does not listen to this event. The event comes from the view's timer, not from something the person did, so a
    /// handler that may fail (a pipe to a claude that has exited) catches its own exception.
    /// </summary>
    public event EventHandler<TaskOutputRequestedEventArgs>? TaskOutputRequested
    {
        add
        {
            _taskOutputRequested += value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
        remove
        {
            _taskOutputRequested -= value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Raised when the user asks to stop a task of <see cref="BackgroundTasks"/> (the Stop of its detail in the Agent map), while it
    /// runs and no earlier stop of it waits. The task says <see cref="BackgroundTaskInfo.IsStopping"/> already. The host makes a new
    /// request id, sets <see cref="TaskStopRequestedEventArgs.RequestId"/> to it inside the handler and sends
    /// <see cref="StdinMessages.StopTask"/> with it; the claude's answer comes back through <see cref="AppendLine"/>, after the handler
    /// has returned (as for <see cref="TaskOutputRequested"/>). An error answer, or no request id, makes it
    /// <see cref="BackgroundTaskInfo.StopFailed"/>; a success makes the task <see cref="BackgroundTaskStatus.Stopped"/> when it leaves the
    /// snapshot (or has left it) with no notification telling how it ended. The Stop shows only while the host listens to this event.
    /// </summary>
    public event EventHandler<TaskStopRequestedEventArgs>? TaskStopRequested
    {
        add
        {
            _taskStopRequested += value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
        remove
        {
            _taskStopRequested -= value;
            HostHandlersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The host began or stopped listening to <see cref="LinkRequested"/>, <see cref="FeedbackRequested"/>, <see cref="PathActivated"/>,
    /// <see cref="UserSettingsFileRequested"/>, <see cref="TaskOutputRequested"/> or <see cref="TaskStopRequested"/>.
    /// </summary>
    internal event EventHandler? HostHandlersChanged;

    /// <summary>The longest text of "What went wrong?" that goes to the host.</summary>
    internal const int MaxFeedbackLength = 4000;

    /// <summary>Whether the host opens links (it listens to <see cref="LinkRequested"/>).</summary>
    internal bool CanOpenLinks => _linkRequested != null;

    /// <summary>Whether the host opens file paths (it listens to <see cref="PathActivated"/>).</summary>
    internal bool CanActivatePaths => _pathActivated != null;

    /// <summary>Whether the host opens the user settings file (it listens to <see cref="UserSettingsFileRequested"/>).</summary>
    internal bool CanOpenUserSettingsFile => _userSettingsFileRequested != null;

    /// <summary>Asks the host to open the user settings file (raises <see cref="UserSettingsFileRequested"/>).</summary>
    internal void RequestUserSettingsFile()
    {
        if (PressStoppedFling) return;
        _userSettingsFileRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Whether the host takes feedback (it listens to <see cref="FeedbackRequested"/>).</summary>
    internal bool CanSendFeedback => _feedbackRequested != null;

    /// <summary>
    /// The bookmarked replies, in the order they were marked (the bookmark button under a reply marks it); observable, and emptied with
    /// the items (<see cref="Clear"/>, <see cref="LoadTranscript"/>). The bookmarks panel shows it.
    /// </summary>
    public ReadOnlyObservableCollection<AssistantTextItem> Bookmarks { get; }

    /// <summary>Marks <paramref name="item"/> as bookmarked, at the end of <see cref="Bookmarks"/>, or takes its bookmark away.</summary>
    internal void ToggleBookmark(AssistantTextItem item)
    {
        if (item == null) throw new ArgumentNullException(nameof(item));
        if (item.IsBookmarked)
        {
            item.IsBookmarked = false;
            _bookmarks.Remove(item);
        }
        else
        {
            item.IsBookmarked = true;
            if (!_bookmarks.Contains(item)) _bookmarks.Add(item);
        }
    }

    /// <summary>
    /// The press of the click under way stopped the list while it moved by itself after a fling (the view tells): as in the phone's own
    /// lists, that touch only stops it, so the click opens no path and no link.
    /// </summary>
    internal bool PressStoppedFling { get; set; }

    /// <summary>Tells the host the user clicked <paramref name="path"/> (raises <see cref="PathActivated"/>); nothing for an empty one.</summary>
    internal void ActivatePath(string path, int? line)
    {
        if (string.IsNullOrEmpty(path) || PressStoppedFling) return;
        _pathActivated?.Invoke(this, new PathActivatedEventArgs(path, line));
    }

    /// <summary>Asks the host to open <paramref name="url"/> (raises <see cref="LinkRequested"/>); nothing for an empty one.</summary>
    internal void RequestLink(string url)
    {
        if (string.IsNullOrEmpty(url) || PressStoppedFling) return;
        _linkRequested?.Invoke(this, new LinkRequestedEventArgs(url));
    }

    /// <summary>
    /// The user clicked a thumb under the turn <paramref name="item"/> ends: the rating becomes that one, or none when it already was,
    /// and the host is told (<see cref="FeedbackRequested"/>). True when the reply is now rated bad, so "What went wrong?" asks more.
    /// </summary>
    internal bool RateAnswer(AssistantTextItem item, bool positive)
    {
        if (item == null) throw new ArgumentNullException(nameof(item));
        bool? rating = item.Rating == positive ? (bool?)null : positive;
        item.Rating = rating;
        _feedbackRequested?.Invoke(this, new FeedbackRequestedEventArgs(item, rating, null));
        return rating == false;
    }

    /// <summary>What the user wrote in "What went wrong?" about a reply rated bad: trimmed, cut at <see cref="MaxFeedbackLength"/>, to the host.</summary>
    internal void SendFeedbackDetails(AssistantTextItem item, string? details)
    {
        if (item == null) throw new ArgumentNullException(nameof(item));
        var text = (details ?? "").Trim();
        if (text.Length > MaxFeedbackLength) text = LongPastes.Truncate(text, MaxFeedbackLength);
        _feedbackRequested?.Invoke(this, new FeedbackRequestedEventArgs(item, false, text));
    }

    /// <summary>Images waiting to go with the next message; <see cref="Submit"/> takes them all.</summary>
    public ObservableCollection<ChatImage> Attachments { get; } = new ObservableCollection<ChatImage>();

    /// <summary>The most images one message may carry.</summary>
    public int MaxImages { get; set; } = 10;

    /// <summary>The most bytes all the images of one message may add up to (about 5 MB once in base64).</summary>
    public int ImageBudgetBytes { get; set; } = 3_750_000;

    /// <summary>The longest side, in pixels, an attached image keeps.</summary>
    public int MaxImageSide { get; set; } = 1568;

    /// <summary>
    /// PDF, text and CSV files waiting to go with the next message (<see cref="AddFileAsync"/>, <see cref="AddFile"/>);
    /// <see cref="Submit"/> takes them all. Images go to <see cref="Attachments"/>, with their own limits.
    /// </summary>
    public ObservableCollection<ChatFile> Files { get; } = new ObservableCollection<ChatFile>();

    /// <summary>The most files one message may carry.</summary>
    public int MaxFiles { get; set; } = 5;

    /// <summary>The largest file that may be attached, in bytes (25 MB by default).</summary>
    public long MaxFileBytes { get; set; } = 25L * 1024 * 1024;

    public ObservableCollection<ChatItem> Items { get; } = new ObservableCollection<ChatItem>();

    /// <summary>
    /// The messages sent while <see cref="IsBusy"/> (<see cref="Submit"/>), oldest first: the host sent them at once, and the
    /// claude has not taken them yet. The view shows them at the end of the list, under "Working…". Each one moves to
    /// <see cref="Items"/> when the claude takes it: when it says so for the message's uuid (<c>command_lifecycle</c>: "started"
    /// takes it and every earlier one; "completed", "cancelled", "discarded" or "refused" that one alone), when it repeats the
    /// message, or else, all of them together, at the first request to the API after they were sent (the claude takes a message
    /// sent during a turn into that turn) or at the turn's end. <see cref="UndoSubmit"/>, <see cref="Clear"/> and
    /// <see cref="LoadTranscript"/> take them out. Empty while <see cref="EchoSubmittedMessages"/> is false. Read it, do not
    /// change it.
    /// </summary>
    public ObservableCollection<UserMessageItem> QueuedMessages { get; } = new ObservableCollection<UserMessageItem>();

    /// <summary>
    /// The subagents of the conversation, the newest first: each Agent call, filled by the claude's task lines and by
    /// the call's result (or, in a session file, by the task notification).
    /// </summary>
    public ObservableCollection<AgentInfo> Agents { get; } = new ObservableCollection<AgentInfo>();

    /// <summary>
    /// The workflows running in the background, as the claude's last <c>system/background_tasks_changed</c> snapshot has them, in
    /// its order (subagents are in <see cref="Agents"/>; commands are not listed). A task that stays in the snapshot keeps its
    /// instance; one that leaves is taken out after it gets its <see cref="BackgroundTaskInfo.EndedAt"/> and its final
    /// <see cref="BackgroundTaskInfo.Status"/>. <see cref="Clear"/> takes them all out the same way, each one
    /// <see cref="BackgroundTaskStatus.Ended"/> first. A session file never fills it.
    /// </summary>
    public ObservableCollection<BackgroundTaskInfo> BackgroundTasks { get; } = new ObservableCollection<BackgroundTaskInfo>();

    /// <summary>How many of the <see cref="Agents"/> are <see cref="AgentStatus.Running"/>.</summary>
    public int RunningAgents
    {
        get => _runningAgents;
        private set => SetField(ref _runningAgents, value);
    }

    /// <summary>Permission requests in arrival order; the view shows <see cref="CurrentPermission"/>.</summary>
    public ObservableCollection<PendingPermission> PendingPermissions { get; } =
        new ObservableCollection<PendingPermission>();

    public PendingPermission? CurrentPermission => _currentPermission;

    /// <summary>
    /// The plan of the <c>ExitPlanMode</c> request on screen (<see cref="CurrentPermission"/>); null when that is another
    /// request, or none. A new one for each request; the one that leaves keeps its <see cref="PlanReview.Outcome"/>.
    /// </summary>
    internal PlanReview? CurrentPlan => _currentPlan;

    /// <summary>True from a submitted message or Claude's first block until the turn ends.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value) && !value)
            {
                _sawThinkingTokens = false; // the session stopped: the next thought counts afresh
                CancelPendingCopy(); // and no reply is coming for a /copy that waited (the turn that ends takes it first)
            }
        }
    }

    /// <summary>True while a text or a thought is arriving in pieces (a tool call arriving does not count).</summary>
    public bool IsStreaming
    {
        get => _isStreaming;
        private set => SetField(ref _isStreaming, value);
    }

    /// <summary>
    /// What the claude says it is doing (<c>system/status</c>: <c>compacting</c> while it makes room, <c>requesting</c> while a request
    /// to the API is out); null when it says nothing. Cleared when the turn ends and by <see cref="Clear"/>.
    /// </summary>
    public string? Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    /// <summary>
    /// True while a <c>SessionStart</c> or <c>Setup</c> hook of the claude has begun and not answered: the session is not ready yet.
    /// Cleared when the turn ends and by <see cref="Clear"/>, so a hook that never answers does not hold it for ever.
    /// </summary>
    public bool IsRunningStartupHooks => _startupHooks.Count > 0;

    public string? SessionId
    {
        get => _sessionId;
        set => SetField(ref _sessionId, value);
    }

    /// <summary>
    /// The conversation's title, which the host sets (the first prompt, or the title the claude generated): the Agent map's main
    /// card says it. Null or blank, the card says "This session". The conversation does not change it, and
    /// <see cref="Clear"/> keeps it.
    /// </summary>
    public string? Title
    {
        get => _title;
        set => SetField(ref _title, value);
    }

    /// <summary>The model the claude reports; <see cref="SetModel"/> only asks for a change.</summary>
    public string? Model
    {
        get => _model;
        private set
        {
            var before = _model;
            if (!SetField(ref _model, value)) return;
            OnPropertyChanged(nameof(CurrentModel));
            if (before != null && !SameModel(before, value)) UltrathinkAvailable = false; // what the claude said was about the other model
        }
    }

    /// <summary>
    /// True while the claude says that the word <c>ultrathink</c> in a prompt raises the turn's effort, for the model in use: the reply box
    /// paints the word then. From the <c>system/init</c> of the current model (or of the first model told) and from every
    /// <c>get_settings</c> reply; false until told, after a turn whose effort changed by itself (<see cref="PerTurnEffortChanged"/>), and
    /// when the model changes or the user picks one. The claude raises the effort itself: nothing is asked.
    /// </summary>
    public bool UltrathinkAvailable
    {
        get => _ultrathinkAvailable;
        private set => SetField(ref _ultrathinkAvailable, value);
    }

    /// <summary>
    /// The two ids name the same model: equal without case, once trimmed and without a trailing <c>[...]</c> (<c>claude-opus-5-5[1m]</c>).
    /// </summary>
    internal static bool SameModel(string? a, string? b)
    {
        string? Bare(string? id)
        {
            if (id == null) return null;
            var trimmed = id.Trim();
            var open = ModelSuffixStart(trimmed);
            return open > 0 ? trimmed.Substring(0, open) : trimmed;
        }
        return string.Equals(Bare(a), Bare(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The models the session offers; null until the claude tells. Also filled by <c>ModelsAvailable</c>.</summary>
    public IReadOnlyList<ModelOption>? AvailableModels
    {
        get => _availableModels;
        set
        {
            if (SetField(ref _availableModels, value)) OnPropertyChanged(nameof(CurrentModel));
        }
    }

    /// <summary>
    /// The offered model that <see cref="Model"/> is: the one whose value equals it, else the first whose resolved
    /// model equals it, leaving out the <c>default</c> entry; then the same two tries with a trailing <c>[...]</c>
    /// suffix of the id stripped (<c>claude-opus-5-5[1m]</c>); null when none is.
    /// </summary>
    public ModelOption? CurrentModel
    {
        get
        {
            if (_availableModels == null || _model == null) return null;
            var found = Find(_model);
            if (found != null) return found;
            var open = ModelSuffixStart(_model);
            return open > 0 ? Find(_model.Substring(0, open)) : null;
        }
    }

    /// <summary>The trailing <c>[...]</c> of <see cref="Model"/> (<c>[1m]</c>) when <see cref="CurrentModel"/> matched without it; else null.</summary>
    public string? ModelSuffix
    {
        get
        {
            if (_availableModels == null || _model == null || Find(_model) != null) return null;
            var open = ModelSuffixStart(_model);
            return open > 0 && Find(_model.Substring(0, open)) != null ? _model.Substring(open) : null;
        }
    }

    private static int ModelSuffixStart(string model) =>
        model.EndsWith("]", StringComparison.Ordinal) ? model.LastIndexOf('[') : -1;

    private ModelOption? Find(string id)
    {
        foreach (var model in _availableModels!)
        {
            if (model.Value == id) return model;
        }
        foreach (var model in _availableModels!)
        {
            if (model.ResolvedModel == id && model.Value != DefaultModelValue) return model;
        }
        return null;
    }

    /// <summary>
    /// The fast mode the claude last reported (<c>fast_mode_state</c> of the init and of a result): <c>on</c>, <c>cooldown</c> or
    /// <c>off</c>; null until it tells. A line without the field leaves it as it was, and a value this version does not know is kept
    /// (the reply box shows the bolt for <c>on</c> and <c>cooldown</c> only). A history replay does not set it.
    /// </summary>
    public string? FastModeState
    {
        get => _fastModeState;
        private set => SetField(ref _fastModeState, value);
    }

    /// <summary>The effort the claude reports; null when it has none (or has not told). <see cref="SetEffort"/> only asks.</summary>
    public string? Effort
    {
        get => _effort;
        private set => SetField(ref _effort, value);
    }

    /// <summary>The effort asked for with <see cref="SetEffort"/> and not yet confirmed; null when nothing waits.</summary>
    public string? RequestedEffort
    {
        get => _requestedEffort;
        private set => SetField(ref _requestedEffort, value);
    }

    /// <summary>The commands the claude lists (its <c>initialize</c> answer); set by the host or by <c>CommandsAvailable</c>.</summary>
    public IReadOnlyList<SlashCommand> Commands
    {
        get => _commands;
        set
        {
            if (SetField(ref _commands, value ?? Array.Empty<SlashCommand>())) OnPropertyChanged(nameof(PaletteCommands));
        }
    }

    /// <summary>The commands the terminal handles itself, from the session start; they are not for the palette.</summary>
    public IReadOnlyList<string> TerminalCommands
    {
        get => _terminalCommands;
        private set
        {
            if (SetField(ref _terminalCommands, value)) OnPropertyChanged(nameof(PaletteCommands));
        }
    }

    /// <summary>The names of the commands the conversation handles itself, without the slash.</summary>
    public static IReadOnlyList<string> LocalCommands => LocalCommandList;

    /// <summary>
    /// What the palette lists: <see cref="Commands"/> without the terminal ones, plus the <see cref="LocalCommands"/>
    /// the claude did not list (with no description), by name.
    /// </summary>
    public IReadOnlyList<SlashCommand> PaletteCommands
    {
        get
        {
            var list = new List<SlashCommand>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var command in _commands)
            {
                if (_terminalCommands.Contains(command.Name) || !names.Add(command.Name)) continue;
                list.Add(command);
            }
            foreach (var name in LocalCommandNames)
            {
                if (names.Add(name)) list.Add(new SlashCommand(name, "", name == "copy" ? "[N]" : ""));
            }
            return list;
        }
    }

    /// <summary>The panel to show over the reply box; <see cref="ClosePanel"/> hides it.</summary>
    public ChatPanel ShownPanel
    {
        get => _shownPanel;
        private set => SetField(ref _shownPanel, value);
    }

    /// <summary>The context window usage the claude last reported; null until it does.</summary>
    public ContextUsage? ContextUsage
    {
        get => _contextUsage;
        private set => SetField(ref _contextUsage, value);
    }

    /// <summary>The rate limit windows the claude last reported; null until it does.</summary>
    public UsageLimits? UsageLimits
    {
        get => _usageLimits;
        private set => SetField(ref _usageLimits, value);
    }

    /// <summary>The login the claude reported in the answer to <c>initialize</c>; null until it does (and always, where the host strips it).</summary>
    public AccountInfo? Account
    {
        get => _account;
        private set => SetField(ref _account, value);
    }

    /// <summary>
    /// What the session cost so far, in US dollars, from the turns' <c>result</c> lines. The claude counts the cost of its process
    /// from the start, so the figure only grows within one; a figure lower than the one before is a new process, and adds. This is
    /// a heuristic: the first figure of a resumed process that is not lower than the last one of the one before is read as growth of
    /// that one, and the session's total comes out too low by the difference.
    /// </summary>
    public double SessionCostUsd
    {
        get => _sessionCostUsd;
        private set => SetField(ref _sessionCostUsd, value);
    }

    /// <summary>The time the turns took on the clock ("wall" time), in milliseconds: the <c>duration_ms</c> of the <c>result</c> lines, added up.</summary>
    public long SessionDurationMs
    {
        get => _sessionDurationMs;
        private set => SetField(ref _sessionDurationMs, value);
    }

    /// <summary>
    /// The time the session spent on the API, in milliseconds: the <c>duration_api_ms</c> of the <c>result</c> lines. The claude counts it from the
    /// start of its process, so it follows the same rule as <see cref="SessionCostUsd"/>; a turn that never reached the API reports 0 and adds nothing.
    /// </summary>
    public long SessionApiDurationMs
    {
        get => _sessionApiDurationMs;
        private set => SetField(ref _sessionApiDurationMs, value);
    }

    /// <summary>Why <c>/context</c> got no data (the error of the host's last answer, while the panel is open); null when it did not fail.</summary>
    internal string? ContextError
    {
        get => _contextError;
        private set => SetField(ref _contextError, value);
    }

    /// <summary>Why <c>/usage</c> got no data; "" when the answer said nothing more than that it failed; null when it did not fail.</summary>
    internal string? UsageError
    {
        get => _usageError;
        private set => SetField(ref _usageError, value);
    }

    /// <summary>
    /// The model asked for with <see cref="SetModel"/> and not yet confirmed; null when nothing waits. The claude
    /// reports the model in use at the start of every turn (<c>system/init</c>), which clears it.
    /// </summary>
    public string? RequestedModel
    {
        get => _requestedModel;
        private set => SetField(ref _requestedModel, value);
    }

    /// <summary>Paths under this folder show relative in tool summaries. Set it before loading a session file.</summary>
    public string? WorkingDirectory
    {
        get => _workingDirectory;
        set => SetField(ref _workingDirectory, value);
    }

    /// <summary>The mode the claude reports; <see cref="SetPermissionMode"/> only asks for a change.</summary>
    public string PermissionMode
    {
        get => _permissionMode;
        private set
        {
            if (value == AutoMode) _autoModeAsked = false; // applied: an error from now on is not its refusal
            SetField(ref _permissionMode, value);
        }
    }

    /// <summary>
    /// When true (the default), <see cref="Submit"/> adds the message to <see cref="Items"/> at once, since the
    /// claude does not repeat it in its output. Set it to false only with a stream that repeats the user's messages
    /// (for example <c>--replay-user-messages</c>); otherwise sent messages never show. When true and the stream does
    /// repeat them, each repetition matching the oldest sent message not yet repeated is dropped, so nothing shows twice.
    /// </summary>
    public bool EchoSubmittedMessages { get; set; } = true;

    /// <summary>The time a message gets when <see cref="Submit"/> adds it. The local clock by default.</summary>
    public Func<DateTimeOffset> Clock
    {
        get => _clock;
        set => _clock = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// When the prompt cache expires: the last request (the last top-level user line, or the message just sent) plus
    /// the cache's lifetime, never beyond <c>Clock() + lifetime</c>. Null until the claude reports cache use.
    /// </summary>
    public DateTimeOffset? PromptCacheExpiresAt
    {
        get => _promptCacheExpiresAt;
        private set => SetField(ref _promptCacheExpiresAt, value);
    }

    /// <summary>The lifetime of the cache the claude last reported (1 h or 5 min); kept when a later report has none.</summary>
    public TimeSpan? PromptCacheTtl
    {
        get => _promptCacheTtl;
        private set => SetField(ref _promptCacheTtl, value);
    }

    /// <summary>True after a compaction until the next cache use is reported: the cache is cold.</summary>
    public bool IsPromptCacheCompacted
    {
        get => _isPromptCacheCompacted;
        private set => SetField(ref _isPromptCacheCompacted, value);
    }

    /// <summary>The browser extension's state; the host sets it.</summary>
    public ChatBrowserStatus BrowserStatus
    {
        get => _browserStatus;
        set => SetField(ref _browserStatus, value);
    }

    /// <summary>Why the browser is in <see cref="ChatBrowserStatus.Error"/>; the host sets it.</summary>
    public string? BrowserError
    {
        get => _browserError;
        set => SetField(ref _browserError, value);
    }

    /// <summary>The Remote Control state; the host sets it, and the claude's <c>bridge_state</c> moves it.</summary>
    public ChatRemoteControlStatus RemoteControlStatus
    {
        get => _remoteControlStatus;
        set => SetField(ref _remoteControlStatus, value);
    }

    /// <summary>The Remote Control session link; the host sets it, or the claude's answer brings it.</summary>
    public string? RemoteControlUrl
    {
        get => _remoteControlUrl;
        set => SetField(ref _remoteControlUrl, value);
    }

    /// <summary>Why the Remote Control failed.</summary>
    public string? RemoteControlError
    {
        get => _remoteControlError;
        set => SetField(ref _remoteControlError, value);
    }

    /// <summary>
    /// True once the "Auto mode is enabled" notice of an empty conversation was closed. The host keeps it between sessions:
    /// it is observable, and the notice stays away while it is true.
    /// </summary>
    public bool AutoModeNoticeSeen
    {
        get => _autoModeNoticeSeen;
        set => SetField(ref _autoModeNoticeSeen, value);
    }

    /// <summary>
    /// The last switch of model the claude's safeguards made (<c>system/model_refusal_fallback</c>), which the "Switched to" band
    /// shows; null for none, or once <see cref="DismissModelFallback"/> closed it. A session file never sets it, and a newer
    /// switch replaces it.
    /// </summary>
    public ModelRefusalFallback? LastModelFallback
    {
        get => _lastModelFallback;
        private set => SetField(ref _lastModelFallback, value);
    }

    /// <summary>Closes the "Switched to" band (the × of it): <see cref="LastModelFallback"/> becomes null.</summary>
    public void DismissModelFallback() => LastModelFallback = null;

    /// <summary>
    /// The pair of sources the claude said it has an auth token and an API key from, in the answer to <c>initialize</c> (its
    /// <c>auth_conflict</c>); null for none, until it answers, and always where the host does not pass that answer on. The warning
    /// over the reply box shows it.
    /// </summary>
    public AuthConflict? AuthConflict
    {
        get => _authConflict;
        private set => SetField(ref _authConflict, value);
    }

    /// <summary>
    /// The pair the user closed the warning of (<c>TokenSource + "\n" + ApiKeySource</c>), so that the warning stays away for that pair
    /// only; null for none. A host may keep it between runs and set it again. An answer without a conflict clears it.
    /// </summary>
    public string? DismissedAuthConflictKey
    {
        get => _dismissedAuthConflictKey;
        set => SetField(ref _dismissedAuthConflictKey, value);
    }

    /// <summary>Closes the warning of the pair in <see cref="AuthConflict"/> (the × of it): <see cref="DismissedAuthConflictKey"/> becomes its key.</summary>
    public void DismissAuthConflict()
    {
        if (AuthConflict is { } conflict) DismissedAuthConflictKey = AuthConflictKey(conflict);
    }

    internal static string AuthConflictKey(AuthConflict conflict) => conflict.TokenSource + "\n" + conflict.ApiKeySource;

    // ---- input ----

    /// <summary>Applies one line of <c>claude -p --output-format stream-json</c>; odd lines are ignored.</summary>
    public void AppendLine(string line)
    {
        foreach (var e in _parser.Parse(line))
            Apply(e);
    }

    public void Apply(ClaudeEvent e)
    {
        if (e == null) throw new ArgumentNullException(nameof(e));
        switch (e)
        {
            case SessionStarted started:
                if (started.SessionId != null) SessionId = started.SessionId;
                // taken only for the model in use: an init of another one is about that one (and the new model turns it off below)
                if (started.UltrathinkAvailable is { } ultrathink && (_model == null || SameModel(_model, started.Model)))
                    UltrathinkAvailable = ultrathink;
                if (started.Model != null) Model = started.Model;
                RequestedModel = null; // the turn runs with the model it reports, whatever was asked
                if (started.WorkingDirectory != null) WorkingDirectory = started.WorkingDirectory;
                if (started.PermissionMode != null) PermissionMode = started.PermissionMode;
                TerminalCommands = started.TerminalCommands;
                if (started.FastModeState != null) FastModeState = started.FastModeState;
                break;
            case CommandsAvailable available:
                Commands = available.Commands;
                break;
            case ModelsAvailable models:
                AvailableModels = models.Models;
                break;
            case AuthConflictReported reported:
                AuthConflict = reported.Conflict;
                if (reported.Conflict == null) DismissedAuthConflictKey = null;
                break;
            case SettingsApplied applied:
                if (applied.Model != null)
                {
                    Model = applied.Model;
                    RequestedModel = null;
                }
                if (applied.HasEffort)
                {
                    Effort = applied.Effort;
                    RequestedEffort = null;
                }
                UltrathinkAvailable = applied.UltrathinkAvailable == true; // the settings in force: a reply without it means no
                break;
            case PerTurnEffortChanged:
                UltrathinkAvailable = false;
                break;
            case ContextUsageReported context:
                ContextError = null;
                ContextUsage = context.Usage;
                break;
            case UsageLimitsReported limits:
                UsageError = null;
                UsageLimits = MergeLimits(UsageLimits, limits.Limits);
                break;
            case AccountReported account:
                Account = account.Account;
                break;
            case CommandEcho echo:
                OnCommandEcho(echo);
                break;
            case CommandOutput output:
                OnCommandOutput(output.Text);
                break;
            case Informational info:
                // a warning or an error (a hook blocked the prompt) is a line of its own; the plain information is not shown, as in the extension
                if (info.Text.Length > 0 && !string.Equals(info.Level, "info", StringComparison.OrdinalIgnoreCase))
                    Items.Add(new MetaLineItem(info.Text.Trim()));
                break;
            case StatusChanged status:
                Status = string.IsNullOrEmpty(status.Status) ? null : status.Status;
                if (status.PermissionMode != null) PermissionMode = status.PermissionMode;
                // one per request to the API: the claude takes what was sent during the turn into the next one (the recording of 2.1.310)
                if (status.Status == "requesting" && !_claudeTellsLifecycle) ReleaseHeld(_held.Count);
                break;
            case HookStarted hook:
                if (hook.HookEvent == "SessionStart" || hook.HookEvent == "Setup") SetStartupHook(hook.HookId, true);
                break;
            case HookFinished finished:
                SetStartupHook(finished.HookId, false);
                break;
            case CommandLifecycle lifecycle:
                OnCommandLifecycle(lifecycle);
                break;
            case AssistantBlock block:
                OnAssistantBlock(block);
                break;
            case MessageStarted started:
                OnMessageStarted(started);
                break;
            case BlockStarted started:
                OnBlockStarted(started);
                break;
            case BlockDelta delta:
                OnBlockDelta(delta);
                break;
            case ThinkingTokens thinkingTokens:
                OnThinkingTokens(thinkingTokens);
                break;
            case BlockStopped stopped:
                OnBlockStopped(stopped);
                break;
            case UserBlock user:
                OnUserBlock(user);
                break;
            case PermissionRequested request:
                OnPermissionRequested(request);
                break;
            case PermissionCancelled cancelled:
                RemovePermission(cancelled.RequestId);
                break;
            case ControlAcknowledged ack:
                OnControlAcknowledged(ack);
                break;
            case TurnCompleted completed:
                OnTurnCompleted(completed);
                break;
            case SystemNotice notice:
                OnSystemNotice(notice);
                break;
            case PromptCacheUsed cache:
                OnPromptCacheUsed(cache);
                break;
            case RemoteControlChanged remote:
                OnRemoteControlChanged(remote);
                break;
            case ModelRefusalFallback fallback:
                if (!string.IsNullOrEmpty(fallback.FallbackModel)) LastModelFallback = fallback;
                break;
            case PeerMessageHold hold:
                OnPeerMessageHold(hold);
                break;
            case AgentTaskStarted started:
                OnAgentTaskStarted(started);
                break;
            case AgentTaskProgress progress:
                OnAgentTaskProgress(progress);
                break;
            case AgentTaskUpdated updated:
                OnAgentTaskUpdated(updated);
                break;
            case AgentTaskFinished finished:
                OnAgentTaskFinished(finished);
                _tasksToldLive.Add(finished.TaskId);
                AddBackgroundTaskLine(finished);
                break;
            case BackgroundTasksChanged changed:
                OnBackgroundTasksChanged(changed);
                break;
        }
        UpdateStreaming();
        // the agents are looked at after what can change them (a task line, an Agent call or its result, a turn that ends), not at every piece of text
        if (_agentsChanged || e is AgentTaskStarted || e is AgentTaskProgress || e is AgentTaskUpdated || e is AgentTaskFinished)
            UpdateRunningAgents();
    }

    /// <summary>A text or a thought is still arriving: one of the streamed blocks has not ended.</summary>
    private void UpdateStreaming()
    {
        var streaming = false;
        foreach (var live in _live)
        {
            if (live.Item is AssistantTextItem { IsStreaming: true } || live.Item is ThinkingItem { IsStreaming: true })
            {
                streaming = true;
                break;
            }
        }
        IsStreaming = streaming;
    }

    /// <summary>True while <see cref="LoadTranscript"/> runs: what changes then is history, which a screen reader is not told.</summary>
    internal bool IsLoadingHistory { get; private set; }

    /// <summary>Replaces the items with a Claude Code session file (<c>.jsonl</c>), line by line.</summary>
    public void LoadTranscript(IEnumerable<string> lines)
    {
        if (lines == null) throw new ArgumentNullException(nameof(lines));
        IsLoadingHistory = true;
        try
        {
            Replay(lines);
        }
        finally
        {
            IsLoadingHistory = false;
        }
    }

    private void Replay(IEnumerable<string> lines)
    {
        Clear();
        var events = lines.SelectMany(TranscriptParser.Parse).ToList();
        // a message delivered from the queue may be in the file as a user line too: it shows once
        var userUuids = new HashSet<string>(
            events.OfType<UserBlock>().Where(u => !u.IsQueuedCommand && u.Uuid != null).Select(u => u.Uuid!), StringComparer.Ordinal);
        foreach (var e in events)
        {
            if (e is UserBlock { IsQueuedCommand: true, Uuid: { } uuid } && userUuids.Contains(uuid)) continue;
            Apply(e);
        }
        EndStreaming();
        // the history holds no turn ends: what it marked belongs to past turns, not to the next live one
        _turnTools.Clear();
        ForgetCommandTasks(); // nor is a command it started
        ForgetStatus(); // a start-up hook the file never answered is not running now
        _interruptedThisTurn = false;
        IsBusy = false;
        SettleAgentsLeftRunning();
        MarkQuestionsLeftOpen();
        UpdateStreaming();
        UpdateRunningAgents();
    }

    /// <summary>
    /// A question the history left without a result never got its answer: the session ended first. Only a history can tell; live, the
    /// conversation does not know the process ended. A request for the call or its result, coming after all, takes the mark away
    /// (<see cref="OnPermissionRequested"/>, <see cref="OnToolResult"/>).
    /// </summary>
    private void MarkQuestionsLeftOpen()
    {
        foreach (var tool in _tools.Values)
        {
            if (tool.Name == AskUserQuestion.ToolName && tool.Status == ToolStatus.Running) tool.SessionEnded = true;
        }
    }

    /// <summary>
    /// Empties the items (and their bookmarks), the queued messages, the agents, the background tasks (each one
    /// <see cref="BackgroundTaskStatus.Ended"/> first) and the pending requests. Session details stay.
    /// </summary>
    public void Clear()
    {
        Items.Clear();
        _heldPeerMessages.Clear();
        LastModelFallback = null; // a switch of the session that is gone
        _held.Clear();
        if (QueuedMessages.Count > 0) QueuedMessages.Clear();
        _claudeTellsLifecycle = false; // a claude of the next session may not tell: the requests release again until one does
        if (_bookmarks.Count > 0) _bookmarks.Clear(); // they were items of the list
        _pendingCopy = null;
        Agents.Clear();
        _agentsStoppedByHistory.Clear();
        _tasksToldLive.Clear();
        if (BackgroundTasks.Count > 0)
        {
            // a host holding a task sees it end, as one that leaves the snapshot with no notification
            var now = _clock();
            foreach (var task in BackgroundTasks)
            {
                task.EndedAt = now;
                task.Status = BackgroundTaskStatus.Ended;
            }
            BackgroundTasks.Clear();
        }
        _backgroundStarts.Clear(); // the next session's tasks are its own
        _backgroundEnds.Clear();
        _taskStopRequests.Clear(); // and so are its requests, which may reuse the ids
        _stoppedOnRequest.Clear();
        if (PendingPermissions.Count > 0) PendingPermissions.Clear();
        _tools.Clear();
        _nestedTools.Clear();
        _turnTools.Clear();
        _live.Clear();
        _advisorCalls.Clear(); // the next session's ids are its own
        _advisorResults.Clear();
        _streamingMessageId = null;
        ForgetCommandTasks();
        _taskOutputRequests.Clear(); // the next session's requests may reuse the ids
        _parser = new StreamJsonParser();
        _echoes.Clear();
        _unanswered.Clear();
        _interruptedThisTurn = false;
        _sawThinkingTokens = false;
        _compaction = null;
        _autoModeAsked = false;
        _cacheAnchor = null; // the cache belongs to the items; the browser and Remote Control belong to the host
        PromptCacheExpiresAt = null;
        PromptCacheTtl = null;
        IsPromptCacheCompacted = false;
        ForgetStatus();
        IsBusy = false;
        UpdateStreaming();
        UpdateRunningAgents();
    }

    // ---- user actions ----

    /// <summary>
    /// Sends a message with the <see cref="Attachments"/> and the <see cref="Files"/>, which it empties; blank text is
    /// ignored unless there is an image or a file. Works while busy: the claude queues it. Sent while <see cref="IsBusy"/>, the
    /// message waits in <see cref="QueuedMessages"/> until the claude takes it; sent while idle, it goes to <see cref="Items"/> at once.
    /// </summary>
    public bool Submit(string text) => SubmitWithPastes(text, null);

    /// <summary>
    /// <see cref="Submit(string)"/> for the reply box, which also says the long pastes that are in the text
    /// (<see cref="MessageSubmittedEventArgs.InlinePastes"/>). A command typed in the box is not a message and takes none.
    /// </summary>
    internal bool SubmitWithPastes(string text, IReadOnlyList<string>? inlinePastes)
    {
        var blank = string.IsNullOrWhiteSpace(text);
        if (blank && Attachments.Count == 0 && Files.Count == 0) return false;
        if (!blank && TryLocalCommand(text.Trim(), out var name, out var arguments))
        {
            InvokeCommand(name, arguments);
            return true;
        }
        if (blank) text = "";
        var images = Attachments.Count == 0 ? null : new List<ChatImage>(Attachments);
        Attachments.Clear();
        var files = Files.Count == 0 ? null : new List<ChatFile>(Files);
        Files.Clear();
        var submitted = new MessageSubmittedEventArgs(text, images, files) { Owner = this, InlinePastes = inlinePastes ?? Array.Empty<string>() };
        _cacheAnchor = _clock();
        if (EchoSubmittedMessages)
        {
            submitted.Item = new UserMessageItem(text, images, files) { Timestamp = _clock() };
            if (IsBusy)
            {
                // busy: the message waits until the claude takes it, so it never lands above the answer to the one before
                _held.Add(submitted);
                QueuedMessages.Add(submitted.Item);
            }
            else
            {
                Items.Add(submitted.Item);
            }
            _echoes.Add(submitted);
        }
        // the messages that alone keep the conversation busy are the ones sent before the claude started on them
        if (!IsBusy || _unanswered.Count > 0) _unanswered.Add(submitted);
        IsBusy = true;
        MessageSubmitted?.Invoke(this, submitted);
        return true;
    }

    /// <summary>
    /// The prompts the reply box recalls with the up and down arrows, oldest first: the user's messages in <see cref="Items"/> (those a
    /// session file or the claude's echo brought back too) and then those waiting in <see cref="QueuedMessages"/>. Trimmed; the empty
    /// ones (an image or a file alone) are left out and repeats are kept. A synthetic line and a subagent's are no prompt of the user's.
    /// </summary>
    internal List<string> RecallablePrompts()
    {
        var prompts = new List<string>();
        foreach (var item in Items) AddPrompt(prompts, item);
        foreach (var item in QueuedMessages) AddPrompt(prompts, item);
        return prompts;
    }

    private static void AddPrompt(List<string> prompts, ChatItem item)
    {
        if (item is not UserMessageItem { IsUserPrompt: true } message) return;
        var text = message.Text.Trim();
        if (text.Length > 0) prompts.Add(text);
    }

    /// <summary>
    /// Fits the image to <see cref="ImageBudgetBytes"/> and <see cref="MaxImageSide"/> off the UI thread and adds it to
    /// <see cref="Attachments"/>. Await it on the UI thread: the adding happens in the continuation.
    /// </summary>
    public async Task<AddImageResult> AddImageAsync(byte[] encoded)
    {
        if (encoded == null) throw new ArgumentNullException(nameof(encoded));
        if (Attachments.Count >= MaxImages) return AddImageResult.TooMany;
        var remaining = ImageBudgetBytes - AttachedBytes();
        var side = MaxImageSide;
        var fitted = await Task.Run(() => ImageFitter.Fit(encoded, remaining, side));
        if (fitted == null)
            return ImageFitter.Measure(encoded) == null ? AddImageResult.NotAnImage : AddImageResult.TooBig;
        // other images may have come while this one was being fitted
        if (Attachments.Count >= MaxImages) return AddImageResult.TooMany;
        if (fitted.Data.Length > ImageBudgetBytes - AttachedBytes()) return AddImageResult.TooBig;
        Attachments.Add(ChatImage.FromBytes(fitted.Data, fitted.MediaType));
        return AddImageResult.Added;
    }

    /// <summary>Takes an image out of <see cref="Attachments"/>.</summary>
    public void RemoveAttachment(ChatImage image)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        Attachments.Remove(image);
    }

    /// <summary>
    /// Adds a PDF, text or CSV file from the disk to <see cref="Files"/>: a <c>.pdf</c> that begins with
    /// <c>%PDF-</c>, or a <c>.txt</c>, <c>.log</c>, <c>.md</c>, <c>.json</c> or <c>.csv</c> with no null byte in its
    /// first 8 KB, of <see cref="MaxFileBytes"/> at most. Only the size and the first 8 KB are read, off the UI thread:
    /// the host reads the file itself, in parts, from <see cref="ChatFile.LocalPath"/>. Await it on the UI thread: the
    /// adding happens in the continuation. A file that cannot be read is <see cref="AddFileResult.NotSupported"/>.
    /// </summary>
    public async Task<AddFileResult> AddFileAsync(string path)
    {
        if (path == null) throw new ArgumentNullException(nameof(path));
        if (Files.Count >= MaxFiles) return AddFileResult.TooMany;
        var maxBytes = MaxFileBytes;
        var found = await Task.Run(() => InspectFile(path, maxBytes));
        if (found.Result != AddFileResult.Added) return found.Result;
        // other files may have come while this one was being read
        if (Files.Count >= MaxFiles) return AddFileResult.TooMany;
        Files.Add(new ChatFile(found.Name, found.Size, found.Kind, found.FullPath));
        return AddFileResult.Added;
    }

    /// <summary>
    /// Adds a file that does not come from the disk (a paste, a download) to <see cref="Files"/>, by its name and its
    /// bytes, with the rules of <see cref="AddFileAsync"/>; the bytes stay in <see cref="ChatFile.Content"/>.
    /// </summary>
    public AddFileResult AddFile(string name, byte[] content)
    {
        if (name == null) throw new ArgumentNullException(nameof(name));
        if (content == null) throw new ArgumentNullException(nameof(content));
        if (Files.Count >= MaxFiles) return AddFileResult.TooMany;
        var fileName = ChatFile.LastSegment(name);
        if (ChatFile.KindOf(fileName) is not { } kind) return AddFileResult.NotSupported;
        if (content.Length > MaxFileBytes) return AddFileResult.TooBig;
        if (!ChatFile.StartFits(kind, content, content.Length)) return AddFileResult.NotSupported;
        Files.Add(new ChatFile(fileName, content.Length, kind, null, content));
        return AddFileResult.Added;
    }

    /// <summary>Takes a file out of <see cref="Files"/>.</summary>
    public void RemoveFile(ChatFile file)
    {
        if (file == null) throw new ArgumentNullException(nameof(file));
        Files.Remove(file);
    }

    /// <summary>The kind, the size and the first bytes of a file on the disk; never throws.</summary>
    private static FoundFile InspectFile(string path, long maxBytes)
    {
        try
        {
            var full = System.IO.Path.GetFullPath(path);
            var name = System.IO.Path.GetFileName(full);
            if (ChatFile.KindOf(name) is not { } kind) return new FoundFile(AddFileResult.NotSupported);
            var info = new System.IO.FileInfo(full);
            if (!info.Exists) return new FoundFile(AddFileResult.NotSupported);
            if (info.Length > maxBytes) return new FoundFile(AddFileResult.TooBig);
            var head = new byte[ChatFile.TextCheckBytes];
            var count = 0;
            using (var stream = new System.IO.FileStream(full, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                       System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
            {
                int read;
                while (count < head.Length && (read = stream.Read(head, count, head.Length - count)) > 0) count += read;
            }
            if (!ChatFile.StartFits(kind, head, count)) return new FoundFile(AddFileResult.NotSupported);
            return new FoundFile(AddFileResult.Added, name, full, info.Length, kind);
        }
        catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException || e is ArgumentException
                                  || e is NotSupportedException || e is System.Security.SecurityException)
        {
            return new FoundFile(AddFileResult.NotSupported);
        }
    }

    private readonly struct FoundFile
    {
        public FoundFile(AddFileResult result, string name = "", string fullPath = "", long size = 0, ChatFileKind kind = ChatFileKind.Text)
        {
            Result = result;
            Name = name;
            FullPath = fullPath;
            Size = size;
            Kind = kind;
        }

        public AddFileResult Result { get; }
        public string Name { get; }
        public string FullPath { get; }
        public long Size { get; }
        public ChatFileKind Kind { get; }
    }

    private static int DecodedLength(string data)
    {
        var length = data.Length;
        var padding = 0;
        if (length > 0 && data[length - 1] == '=') padding++;
        if (length > 1 && data[length - 2] == '=') padding++;
        return length / 4 * 3 - padding + (length % 4 == 0 ? 0 : length % 4 - 1);
    }

    private int AttachedBytes()
    {
        var total = 0;
        foreach (var image in Attachments) total += DecodedLength(image.Data);
        return total;
    }

    /// <summary>
    /// Takes back a message the host could not deliver (no connection, refused, a file that did not get through): its
    /// images and files go back to the reply box when it holds none, it leaves <see cref="Items"/> (or <see cref="QueuedMessages"/>), the
    /// conversation stops waiting for its repetition, and <see cref="IsBusy"/> goes back to false when only the
    /// messages sent while idle kept it busy and the claude has not answered since. Raises <see cref="SubmitUndone"/>
    /// with the text, even after <see cref="Clear"/> or <see cref="LoadTranscript"/>. Works inside
    /// <see cref="MessageSubmitted"/>. False when the message was already taken back or is not this conversation's.
    /// </summary>
    public bool UndoSubmit(MessageSubmittedEventArgs submitted)
    {
        if (submitted == null) throw new ArgumentNullException(nameof(submitted));
        if (!ReferenceEquals(submitted.Owner, this) || submitted.Undone) return false;
        submitted.Undone = true;
        var held = _held.IndexOf(submitted);
        if (held >= 0)
        {
            _held.RemoveAt(held);
            QueuedMessages.Remove(submitted.Item!);
        }
        else if (submitted.Item != null)
        {
            Items.Remove(submitted.Item);
        }
        // the images go back to the reply box unless it already holds others
        if (Attachments.Count == 0)
        {
            foreach (var image in submitted.Images) Attachments.Add(image);
        }
        // so do the files, no longer being sent: their × shows again, and a new send starts over
        if (Files.Count == 0)
        {
            foreach (var file in submitted.Files)
            {
                file.Progress = null;
                file.RemotePath = null;
                Files.Add(file);
            }
        }
        _echoes.Remove(submitted);
        if (_unanswered.Remove(submitted) && _unanswered.Count == 0) IsBusy = false;
        SubmitUndone?.Invoke(this, submitted);
        return true;
    }

    /// <summary>
    /// Takes the request out of <see cref="PendingPermissions"/> and raises <see cref="PermissionAnswered"/>.
    /// A request that already left the queue (cancelled, answered elsewhere, its tool already has a result, turn
    /// over) raises no <see cref="PermissionAnswered"/>: the claude is no longer waiting for it, and a late answer
    /// would only reach its stdin as noise.
    /// </summary>
    public void AnswerPermission(PendingPermission request, PermissionDecision decision, string? message = null)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        Answer(request, decision, message, Array.Empty<QuestionAnswer>());
    }

    /// <summary>
    /// Allows an <c>AskUserQuestion</c> request with the answers to its <see cref="PendingPermission.Questions"/>, as
    /// <see cref="AnswerPermission"/> does: the request leaves the queue and <see cref="PermissionAnswered"/> carries the
    /// <paramref name="answers"/> (<see cref="PermissionAnsweredEventArgs.Answers"/>) in the order given. Valid answers to a
    /// request that already left the queue do nothing.
    /// </summary>
    /// <remarks>
    /// Everything is checked first, before the queue is looked at, and a refused answer leaves the request queued. The
    /// protocol library refuses the same answers when the command is written, but by then the request would be gone.
    /// </remarks>
    /// <exception cref="ArgumentNullException">The request, the list, an item, or the question or the answer of an item is null.</exception>
    /// <exception cref="ArgumentException">
    /// The request is not an <c>AskUserQuestion</c> with readable questions and no <c>answers</c> in its input; an answer names a
    /// question the request did not ask (compared exactly) or repeats one; a question is left without an answer; an answer is empty,
    /// only blank space or has a UTF-16 surrogate with no partner; or the answers together have more than
    /// <see cref="AskUserQuestion.MaxAnswersLength"/> characters.
    /// </exception>
    public void AnswerQuestions(PendingPermission request, IReadOnlyList<QuestionAnswer> answers)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (answers == null) throw new ArgumentNullException(nameof(answers));
        foreach (var item in answers)
        {
            if (item == null || item.Question == null || item.Answer == null)
                throw new ArgumentNullException(nameof(answers), "An answer, its question or its text is null.");
        }
        CheckQuestionAnswers(request, answers);
        Answer(request, PermissionDecision.Allow, null, answers);
    }

    /// <summary>
    /// The part of the protocol library's rule for answers that can be told without its (internal) check: the same
    /// refusals, so that none of them comes after the request left the queue.
    /// </summary>
    private static void CheckQuestionAnswers(PendingPermission request, IReadOnlyList<QuestionAnswer> answers)
    {
        if (request.Questions is not { } questions)
            throw new ArgumentException("The request has no readable questions to answer.", nameof(request));
        if (request.InputHasAnswers)
            throw new ArgumentException("The request input already has answers.", nameof(request));
        var asked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var question in questions) asked.Add(question.Question);
        var answered = new HashSet<string>(StringComparer.Ordinal);
        long length = 0;
        foreach (var item in answers)
        {
            if (!asked.Contains(item.Question))
                throw new ArgumentException("An answer names a question the request did not ask.", nameof(answers));
            if (!answered.Add(item.Question))
                throw new ArgumentException("A question is answered twice.", nameof(answers));
            if (string.IsNullOrWhiteSpace(item.Answer))
                throw new ArgumentException("An answer is empty or only blank space.", nameof(answers));
            if (HasLoneSurrogate(item.Answer))
                throw new ArgumentException("An answer has a UTF-16 surrogate with no partner.", nameof(answers));
            length += item.Answer.Length;
        }
        if (answered.Count != asked.Count)
            throw new ArgumentException("Every question needs an answer.", nameof(answers));
        if (length > AskUserQuestion.MaxAnswersLength)
            throw new ArgumentException("The answers together have more than " + AskUserQuestion.MaxAnswersLength + " characters.", nameof(answers));
    }

    /// <summary>A high surrogate with no low one after it, or a low one with no high one before it: text that cannot be written as UTF-8.</summary>
    private static bool HasLoneSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
                else return true;
            }
            else if (char.IsLowSurrogate(text[i]))
            {
                return true;
            }
        }
        return false;
    }

    private void Answer(PendingPermission request, PermissionDecision decision, string? message, IReadOnlyList<QuestionAnswer> answers)
    {
        var index = IndexOfPermission(request.RequestId);
        if (index < 0) return;
        var queued = PendingPermissions[index];
        // the plan knows how it ended before it stops being the current one
        if (_currentPlan != null && ReferenceEquals(_currentPlan.Request, queued))
            _currentPlan.Outcome = decision == PermissionDecision.Deny ? PlanOutcome.Rejected : PlanOutcome.Approved;
        // a question declined on its card: marked now, its row says so whatever the result says
        if (decision == PermissionDecision.Deny && queued.ToolName == AskUserQuestion.ToolName
            && queued.ToolUseId != null && _tools.TryGetValue(queued.ToolUseId, out var asked))
            asked.QuestionDeclined = true;
        PendingPermissions.RemoveAt(index);
        PermissionAnswered?.Invoke(this, new PermissionAnsweredEventArgs(queued, decision, message, answers));
    }

    /// <summary>
    /// The plan card's "Yes" for an <c>ExitPlanMode</c> request: asks for <paramref name="mode"/> (<see cref="SetPermissionMode"/>)
    /// and allows the request right after, without waiting, as the claude applies them in the order it reads them. If the auto
    /// mode was asked for and the claude answers a control request with an error before it applies it, acceptEdits is asked for
    /// instead, once. A request that already left the queue gets neither.
    /// </summary>
    internal void ApprovePlan(PendingPermission request, string mode)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (mode == null) throw new ArgumentNullException(nameof(mode));
        if (IndexOfPermission(request.RequestId) < 0) return; // the claude no longer waits for it
        _autoModeAsked = mode == AutoMode;
        SetPermissionMode(mode);
        AnswerPermission(request, PermissionDecision.Allow);
    }

    /// <summary>Drops a request without answering it (for one answered somewhere else).</summary>
    public void DismissPermission(string requestId) => RemovePermission(requestId);

    /// <summary>
    /// Asks for a mode: raises <see cref="PermissionModeRequested"/>; <see cref="PermissionMode"/> changes when the
    /// claude confirms.
    /// </summary>
    public void SetPermissionMode(string mode)
    {
        if (mode == null) throw new ArgumentNullException(nameof(mode));
        PermissionModeRequested?.Invoke(this, new PermissionModeRequestedEventArgs(mode));
    }

    /// <summary>
    /// Asks for a model: raises <see cref="ModelRequested"/>; the model waits in <see cref="RequestedModel"/>, and
    /// <see cref="Model"/> changes when the claude reports it.
    /// </summary>
    public void SetModel(string model)
    {
        if (model == null) throw new ArgumentNullException(nameof(model));
        UltrathinkAvailable = false; // until the claude tells for the model it switches to
        RequestedModel = model;
        ModelRequested?.Invoke(this, new ModelRequestedEventArgs(model));
    }

    /// <summary>
    /// Asks for an effort level (null for the model's own): raises <see cref="EffortRequested"/>; the level waits in
    /// <see cref="RequestedEffort"/>, and <see cref="Effort"/> changes when the claude reports it.
    /// </summary>
    public void SetEffort(string? level)
    {
        RequestedEffort = level;
        EffortRequested?.Invoke(this, new EffortRequestedEventArgs(level));
    }

    /// <summary>
    /// Runs a local command: raises <see cref="CommandInvoked"/>, and <c>context</c>, <c>usage</c> and <c>tasks</c> (with its
    /// alias <c>bashes</c>, and <c>workflows</c>, which open the Agent map too) also show their panel. Nothing goes to the claude
    /// and no item is added.
    /// </summary>
    public void InvokeCommand(string name, string arguments)
    {
        if (name == null) throw new ArgumentNullException(nameof(name));
        arguments ??= "";
        if (name == "context")
        {
            ContextError = null; // asked again
            ShownPanel = ChatPanel.Context;
        }
        else if (name == "usage")
        {
            UsageError = null;
            ShownPanel = ChatPanel.Usage;
        }
        else if (name == "copy") Copy(arguments);
        else if (name == "tasks" || name == "bashes" || name == "workflows") ShowAgents();
        CommandInvoked?.Invoke(this, new CommandInvokedEventArgs(name, arguments));
    }

    /// <summary>
    /// <c>/copy [N]</c>: the Nth-latest finished reply (a turn's <see cref="ChatTurns.AnswerText"/>, 1 being the latest) goes to
    /// <see cref="CopyRequested"/>. A line says what is wrong with an argument or with the count; while Claude works, the
    /// copy waits for the turn to end and takes the reply it writes.
    /// </summary>
    private void Copy(string arguments)
    {
        var text = arguments.Trim();
        var n = 1;
        if (text.Length > 0 && (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out n) || n < 1))
        {
            Items.Add(new MetaLineItem(Strings.FormatCopyUsage(text)));
            return;
        }
        if (IsBusy)
        {
            _pendingCopy = n;
            Items.Add(new MetaLineItem(Strings.CopyWaiting));
            return;
        }
        CopyReply(n);
    }

    private void CopyReply(int n)
    {
        var replies = FinishedReplies();
        if (replies.Count == 0) Items.Add(new MetaLineItem(Strings.CopyNothing));
        else if (n > replies.Count) Items.Add(new MetaLineItem(Strings.FormatCopyOnly(replies.Count)));
        else CopyRequested?.Invoke(this, replies[n - 1]);
    }

    /// <summary>The answers of the latest turns that wrote something, up to the 20 <c>/copy</c> counts, the latest first.</summary>
    private List<string> FinishedReplies()
    {
        var replies = new List<string>();
        for (var i = Items.Count - 1; i >= 0 && replies.Count < CopyableReplies; i--)
        {
            if (Items[i] is not TurnFooterItem) continue;
            var answer = ChatTurns.AnswerText(Items, i);
            if (answer.Length > 0) replies.Add(answer);
        }
        return replies;
    }

    /// <summary>What came of the write the view did for <see cref="CopyRequested"/>: a line with the size of the <paramref name="text"/>, or that the clipboard refused it.</summary>
    internal void ReportCopy(bool ok, string text)
    {
        if (text == null) throw new ArgumentNullException(nameof(text));
        Items.Add(new MetaLineItem(ok ? Strings.FormatCopied(text) : Strings.CopyFailed));
    }

    /// <summary>Asks the host to disconnect the browser (raises <see cref="BrowserDisconnectRequested"/>) unless it is off; the state changes when the host sets it.</summary>
    public void DisconnectBrowser()
    {
        if (_browserStatus == ChatBrowserStatus.Off) return;
        BrowserDisconnectRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Asks the host to open the Remote Control link (raises <see cref="RemoteControlLinkRequested"/>); nothing without a link.</summary>
    public void OpenRemoteControl()
    {
        var url = _remoteControlUrl;
        if (url == null || url.Length == 0) return;
        RemoteControlLinkRequested?.Invoke(this, new RemoteControlLinkRequestedEventArgs(url));
    }

    /// <summary>Hides the panel.</summary>
    public void ClosePanel() => ShownPanel = ChatPanel.None;

    /// <summary>Shows the Agent map (<see cref="ChatPanel.Agents"/>), as the "N agents" chip does; <see cref="ClosePanel"/> hides it.</summary>
    public void ShowAgents() => ShownPanel = ChatPanel.Agents;

    /// <summary>A trimmed text of the form <c>/name arguments</c> whose name is one of <see cref="LocalCommands"/>.</summary>
    private static bool TryLocalCommand(string text, out string name, out string arguments)
    {
        name = arguments = "";
        if (text.Length < 2 || text[0] != '/') return false;
        var end = 1;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        var token = text.Substring(1, end - 1);
        if (Array.IndexOf(LocalCommandNames, token) < 0) return false;
        name = token;
        arguments = text.Substring(end).Trim();
        return true;
    }

    /// <summary>
    /// Asks the claude to stop; the turn ends when its result arrives. A <c>/copy</c> that waited for the reply is dropped, and a
    /// line says so.
    /// </summary>
    public void Stop()
    {
        CancelPendingCopy(); // the person gave up on the reply it waited for
        StopRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A <c>/copy</c> that waited for a reply that will not come: its line ("Copying once…") gets its end.</summary>
    private void CancelPendingCopy()
    {
        if (_pendingCopy == null) return;
        _pendingCopy = null;
        Items.Add(new MetaLineItem(Strings.CopyCancelled));
    }

    // ---- assistant blocks ----

    /// <summary>Claude is answering: the turn keeps the conversation busy, whatever happens to the messages sent.</summary>
    private void ClaudeIsWorking()
    {
        _compaction = null; // the claude went on: a summary that comes now is not the one of the last compaction
        _unanswered.Clear();
        IsBusy = true;
    }

    private void OnAssistantBlock(AssistantBlock e)
    {
        if (e.Supersedes.Count > 0) RetireSuperseded(e.Supersedes);
        // the main agent writes another message: the one that was streaming was dropped where its line had not come
        if (e.ParentToolUseId == null && !e.IsSynthetic && e.MessageId.Length > 0 && _streamingMessageId != null
            && e.MessageId != _streamingMessageId)
            RetireAttempt();
        ClaudeIsWorking();
        ReviveFromHistory(e.ParentToolUseId);
        var live = FindLive(e.MessageId, e.ParentToolUseId, e.Block);
        switch (e.Block)
        {
            case TextContentBlock text:
                if (live?.Item is AssistantTextItem streamedText)
                {
                    streamedText.Text = text.Text;
                    streamedText.IsStreaming = false;
                    streamedText.Timestamp = e.Timestamp;
                    streamedText.Uuid = e.Uuid;
                    Complete(live);
                }
                else
                {
                    Place(new AssistantTextItem { Text = text.Text, Timestamp = e.Timestamp, Uuid = e.Uuid }, e.ParentToolUseId);
                }
                break;
            case ThinkingBlock thinking:
                if (live?.Item is ThinkingItem streamedThinking)
                {
                    streamedThinking.Text = thinking.Text;
                    streamedThinking.IsStreaming = false;
                    streamedThinking.EstimatedTokens = null;
                    streamedThinking.DurationMs ??= e.ThinkingDurationMs ?? live.Elapsed(_clock());
                    streamedThinking.Uuid = e.Uuid;
                    Complete(live);
                }
                else
                {
                    Place(new ThinkingItem { Text = thinking.Text, DurationMs = e.ThinkingDurationMs, Uuid = e.Uuid }, e.ParentToolUseId);
                }
                break;
            case ToolUseBlock tool:
                if (ToolPresentation.HiddenTools.Contains(tool.Name)) break;
                if (live?.Item is ToolCallItem streamedTool)
                {
                    if (streamedTool.ToolUseId.Length == 0 && tool.Id.Length > 0)
                    {
                        // the block started without an id: take it now so results and subagent items find the call
                        streamedTool.ToolUseId = tool.Id;
                        Register(streamedTool);
                    }
                    Fill(streamedTool, tool);
                    streamedTool.Uuid = e.Uuid;
                    Reveal(live); // its input is whole: if the stop did not bring it yet, it shows now
                    Complete(live);
                }
                else
                {
                    var item = new ToolCallItem { ToolUseId = tool.Id, Name = tool.Name, Status = ToolStatus.Running, Uuid = e.Uuid };
                    Fill(item, tool);
                    AddTool(item, e.ParentToolUseId);
                }
                if (IsAgentTool(tool.Name)) OnAgentCall(tool, e.ParentToolUseId, e.Timestamp);
                break;
            case AdvisorUseBlock advisor:
                ShowAdvisorCall(advisor, e.ParentToolUseId, e.Uuid);
                if (live != null) Complete(live); // its line came: no longer an attempt the claude may drop
                break;
            case AdvisorResultBlock verdict:
                ShowAdvisorResult(verdict, e.ParentToolUseId, e.Uuid);
                if (live != null) Complete(live);
                break;
        }
    }

    /// <summary>
    /// The advisor's call takes one line per id: the start of its block in the stream, its assistant line and a line said again are the
    /// same call; the line gives it its <c>uuid</c>. Returns the item when it is new, null when the call was already there. Its start
    /// in the stream is followed as a block (so an attempt dropped before its line takes it away), but its deltas and stop change nothing.
    /// </summary>
    private AdvisorCallItem? ShowAdvisorCall(AdvisorUseBlock advisor, string? parentToolUseId, string? uuid)
    {
        if (advisor.Id.Length > 0 && _advisorCalls.TryGetValue(advisor.Id, out var known))
        {
            if (uuid != null) known.Uuid = uuid;
            return null;
        }
        var item = new AdvisorCallItem(advisor.Id) { Uuid = uuid };
        if (advisor.Id.Length > 0) _advisorCalls[advisor.Id] = item;
        Place(item, parentToolUseId);
        return item;
    }

    /// <summary>
    /// The advisor's verdict, one line per id too: said again, it updates the line. It needs no call before it. Returns the item when it
    /// is new, null when it updated the one there.
    /// </summary>
    private AdvisorResultItem? ShowAdvisorResult(AdvisorResultBlock verdict, string? parentToolUseId, string? uuid)
    {
        var id = verdict.ToolUseId;
        var known = _advisorResults.TryGetValue(id, out var found);
        var item = known ? found : new AdvisorResultItem(id);
        item.Outcome = verdict.Outcome;
        item.Text = verdict.Text;
        item.ErrorCode = verdict.ErrorCode;
        if (uuid != null) item.Uuid = uuid;
        if (known) return null;
        if (id.Length > 0) _advisorResults[id] = item;
        Place(item, parentToolUseId);
        return item;
    }

    private void Fill(ToolCallItem item, ToolUseBlock tool)
    {
        item.Name = tool.Name;
        item.Input = tool.Input;
        item.Summary = ToolPresentation.Summary(tool.Name, tool.Input, WorkingDirectory);
        item.Diff = ToolPresentation.Diff(tool.Name, tool.Input);
        item.Todos = ToolPresentation.Todos(tool.Name, tool.Input);
    }

    private void OnBlockStarted(BlockStarted e)
    {
        ClaudeIsWorking();
        ReviveFromHistory(e.ParentToolUseId);
        ChatItem item;
        switch (e.Block)
        {
            case TextContentBlock text:
                item = new AssistantTextItem { Text = text.Text, IsStreaming = true };
                break;
            case ThinkingBlock thinking:
                item = new ThinkingItem { Text = thinking.Text, IsStreaming = true };
                break;
            case ToolUseBlock tool:
                // a call shows once its input is complete (the block's stop, or its assistant line), like the extension's; a hidden
                // tool's never does. Until then "Working…" is all there is: the call is not what IsStreaming counts.
                if (ToolPresentation.HiddenTools.Contains(tool.Name)) return;
                var call = new ToolCallItem
                {
                    ToolUseId = tool.Id, Name = tool.Name, Input = tool.Input, Status = ToolStatus.Running,
                };
                _live.Add(new LiveBlock(e.MessageId, e.ParentToolUseId, e.Index, call) { Hidden = true });
                return;
            case AdvisorUseBlock advisor:
                if (ShowAdvisorCall(advisor, e.ParentToolUseId, null) is { } advisorCall)
                    _live.Add(new LiveBlock(e.MessageId, e.ParentToolUseId, e.Index, advisorCall));
                return;
            case AdvisorResultBlock verdict:
                // whole in its start: its line, when it comes, is the same
                if (ShowAdvisorResult(verdict, e.ParentToolUseId, null) is { } result)
                    _live.Add(new LiveBlock(e.MessageId, e.ParentToolUseId, e.Index, result));
                return;
            default:
                return;
        }
        _live.Add(new LiveBlock(e.MessageId, e.ParentToolUseId, e.Index, item) { StartedAt = _clock() });
        Place(item, e.ParentToolUseId);
    }

    private void OnBlockDelta(BlockDelta e)
    {
        var live = FindStreamed(e.MessageId, e.Index);
        if (live == null || live.Completed) return;
        if (e.Kind == DeltaKind.Text && live.Item is AssistantTextItem text)
            text.Text += e.Text;
        else if (e.Kind == DeltaKind.Thinking && live.Item is ThinkingItem thinking)
        {
            thinking.Text += e.Text;
            // the deltas count only until the claude tells the absolute count itself; the main agent's thoughts show it, a subagent's do not
            if (!_sawThinkingTokens && e.EstimatedTokens is long tokens && live.ParentToolUseId == null)
            {
                live.DeltaTokens += tokens;
                thinking.EstimatedTokens = live.DeltaTokens;
            }
        }
        // input_json deltas are not shown: the assistant line brings the whole input
    }

    /// <summary>The claude's own count of the thought that is arriving: it is for the main agent's latest one still streaming.</summary>
    private void OnThinkingTokens(ThinkingTokens e)
    {
        _sawThinkingTokens = true;
        for (var i = _live.Count - 1; i >= 0; i--)
        {
            if (_live[i].Item is ThinkingItem { IsStreaming: true } thought && _live[i].ParentToolUseId == null)
            {
                thought.EstimatedTokens = e.EstimatedTokens;
                return;
            }
        }
    }

    private void OnBlockStopped(BlockStopped e)
    {
        var live = FindStreamed(e.MessageId, e.Index);
        if (live == null) return;
        if (live.Item is ThinkingItem { IsStreaming: true } thought) thought.DurationMs ??= live.Elapsed(_clock());
        StopStreaming(live.Item);
        Reveal(live);
        live.Stopped = true;
        if (live.Completed) _live.Remove(live);
    }

    /// <summary>
    /// The first streamed block of that message, of the same kind, not yet completed. A block that came without a
    /// message id (its <c>message_start</c> arrived before the host started listening) belongs to any message of the
    /// same agent.
    /// </summary>
    private LiveBlock? FindLive(string messageId, string? parentToolUseId, ContentBlock block)
    {
        foreach (var live in _live)
        {
            if (live.Completed) continue;
            if (live.MessageId.Length == 0 ? live.ParentToolUseId != parentToolUseId : live.MessageId != messageId) continue;
            switch (block)
            {
                case TextContentBlock _ when live.Item is AssistantTextItem:
                case ThinkingBlock _ when live.Item is ThinkingItem:
                    return live;
                case ToolUseBlock tool when live.Item is ToolCallItem call
                                            && (call.ToolUseId == tool.Id || call.ToolUseId.Length == 0 || tool.Id.Length == 0):
                case AdvisorUseBlock advisor when live.Item is AdvisorCallItem advisorCall && advisorCall.ToolUseId == advisor.Id:
                case AdvisorResultBlock verdict when live.Item is AdvisorResultItem advisorResult && advisorResult.ToolUseId == verdict.ToolUseId:
                    return live;
            }
        }
        return null;
    }

    private LiveBlock? FindStreamed(string messageId, int index)
    {
        for (var i = _live.Count - 1; i >= 0; i--)
        {
            var live = _live[i];
            if (live.Index == index && live.MessageId == messageId) return live;
        }
        return null;
    }

    /// <summary>A streamed call whose input is complete takes its place in the list (once).</summary>
    private void Reveal(LiveBlock live)
    {
        if (!live.Hidden || live.Item is not ToolCallItem call) return;
        live.Hidden = false;
        AddTool(call, live.ParentToolUseId);
    }

    private void Complete(LiveBlock live)
    {
        live.Completed = true;
        if (live.Stopped) _live.Remove(live);
    }

    /// <summary>The turn ended: what was still arriving stays as it is, a partial text included; nothing is an attempt any more.</summary>
    private void EndStreaming()
    {
        foreach (var live in _live)
            StopStreaming(live.Item);
        _live.Clear();
        _streamingMessageId = null;
    }

    // ---- what the claude discards ----

    /// <summary>
    /// A message of the main agent begins: the one streaming before it was abandoned where its line had not come (the claude dropped that
    /// attempt and starts over). A subagent's message changes nothing.
    /// </summary>
    private void OnMessageStarted(MessageStarted e)
    {
        if (e.ParentToolUseId != null) return;
        RetireAttempt();
        _streamingMessageId = e.MessageId;
    }

    /// <summary>
    /// The blocks of the main agent's message streaming whose line has not come leave: their items leave the list, and a call not shown
    /// yet is only forgotten. The blocks that got their line stay.
    /// </summary>
    private void RetireAttempt()
    {
        if (_streamingMessageId == null) return;
        var attempt = _live.Where(live => live.MessageId == _streamingMessageId && live.ParentToolUseId == null && !live.Completed).ToList();
        foreach (var live in attempt)
        {
            if (live.Hidden) _live.Remove(live);
            else Retire(live.Item);
        }
    }

    /// <summary>The items brought by the lines <paramref name="uuids"/> names (a line that replaces them came) leave, wherever they are.</summary>
    private void RetireSuperseded(IReadOnlyList<string> uuids)
    {
        var gone = new List<ChatItem>();
        void Collect(IEnumerable<ChatItem> list)
        {
            foreach (var item in list)
            {
                if (UuidOf(item) is { } uuid && uuids.Contains(uuid)) gone.Add(item); // its children go with it
                else if (item is ToolCallItem call) Collect(call.Children);
            }
        }
        Collect(Items);
        foreach (var item in gone) Retire(item);
    }

    private static string? UuidOf(ChatItem item) => item switch
    {
        AssistantTextItem text => text.Uuid,
        ThinkingItem thought => thought.Uuid,
        ToolCallItem call => call.Uuid,
        AdvisorCallItem advisorCall => advisorCall.Uuid,
        AdvisorResultItem advisorResult => advisorResult.Uuid,
        _ => null,
    };

    /// <summary>
    /// A reply the claude discarded leaves the conversation: a bookmarked text loses its bookmark first; the item, and every call in it,
    /// is forgotten as a call and as a streamed block, stops streaming, and a call still running stops running (a row the list keeps
    /// for later stops asking about it), takes its permission requests and its agent with it; then it leaves the list that holds it
    /// (the conversation's, or a call's <see cref="ToolCallItem.Children"/>).
    /// </summary>
    private void Retire(ChatItem item)
    {
        if (item is AssistantTextItem reply)
        {
            if (reply.IsBookmarked) ToggleBookmark(reply);
            if (_watched.Remove(reply)) reply.PropertyChanged -= OnWatchedItemChanged;
        }
        ForgetRetired(item);
        RemoveFrom(Items, item);
    }

    private void ForgetRetired(ChatItem item)
    {
        _live.RemoveAll(live => ReferenceEquals(live.Item, item));
        StopStreaming(item);
        // an advisor line that left is forgotten by its id: a rewrite that uses the id again shows its own
        if (item is AdvisorCallItem advisorCall && _advisorCalls.TryGetValue(advisorCall.ToolUseId, out var knownCall)
            && ReferenceEquals(knownCall, advisorCall))
            _advisorCalls.Remove(advisorCall.ToolUseId);
        if (item is AdvisorResultItem advisorResult && _advisorResults.TryGetValue(advisorResult.ToolUseId, out var knownResult)
            && ReferenceEquals(knownResult, advisorResult))
            _advisorResults.Remove(advisorResult.ToolUseId);
        if (!(item is ToolCallItem call)) return;
        if (_tools.TryGetValue(call.ToolUseId, out var known) && ReferenceEquals(known, call)) _tools.Remove(call.ToolUseId);
        _turnTools.Remove(call);
        _nestedTools.Remove(call);
        ForgetCommandTaskOf(call.ToolUseId);
        if (call.Status == ToolStatus.Running) Reject(call);
        RemovePermissionsFor(call.ToolUseId);
        if (FindAgent(call.ToolUseId) is { } agent)
        {
            Agents.Remove(agent);
            _agentsStoppedByHistory.Remove(agent);
            _agentsChanged = true;
        }
        foreach (var child in call.Children) ForgetRetired(child);
    }

    /// <summary>Takes <paramref name="item"/> out of <paramref name="list"/> or of the children of a call in it; looked for from the end.</summary>
    private static bool RemoveFrom(ObservableCollection<ChatItem> list, ChatItem item)
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(list[i], item))
            {
                list.RemoveAt(i);
                return true;
            }
            if (list[i] is ToolCallItem { Children.Count: > 0 } call && RemoveFrom(call.Children, item)) return true;
        }
        return false;
    }

    private static void StopStreaming(ChatItem item)
    {
        if (item is AssistantTextItem text) text.IsStreaming = false;
        else if (item is ThinkingItem thinking)
        {
            thinking.IsStreaming = false;
            thinking.EstimatedTokens = null;
        }
    }

    // ---- user blocks ----

    private void OnUserBlock(UserBlock e)
    {
        // a top-level user line (message or tool result) is a request: the cache lifetime counts from it
        if (e.ParentToolUseId == null) _cacheAnchor = e.Timestamp ?? _clock();
        ReviveFromHistory(e.ParentToolUseId); // a subagent's own tool result: it runs
        if (e.Block is ToolResultBlock result)
            OnToolResult(e, result);
        else if (e.Block is TextContentBlock text)
            OnUserText(e, text.Text, ImagesOf(e));
    }

    private void OnToolResult(UserBlock e, ToolResultBlock result)
    {
        RemovePermissionsFor(result.ToolUseId);
        ForgetCommandTaskOf(result.ToolUseId);
        if (FindAgent(result.ToolUseId) is { } agent) OnAgentResult(agent, e, result);
        if (!_tools.TryGetValue(result.ToolUseId, out var tool)) return;
        var cut = ToolPresentation.Truncate(result.Text, ToolPresentation.OutputLines);
        tool.ResultParts = result.Parts; // before the text, which tells the row to read both
        tool.ResultText = cut.Text;
        tool.HiddenResultLines = cut.HiddenLines;
        tool.FullResultText = KeptResult(tool.Name, result.Text);
        tool.RejectionReason = RefusalReason(result);
        tool.ResultImages = ToolPresentation.ChromeAction(tool.Name) == "computer" ? ResultImagesOf(result) : null; // only that action draws them
        tool.LiveOutput = null; // the result shows what it printed
        tool.LiveOutputBytes = 0;
        tool.LiveOutputTruncated = false;
        tool.SessionEnded = false; // the session went on: the result says how the question ended
        tool.Status = ResultStatus(e, result);
    }

    /// <summary>The images a tool result carried, or null when it had none. Kept only for the Claude in Chrome <c>computer</c> action, the one row that draws them.</summary>
    private static IReadOnlyList<ChatImage>? ResultImagesOf(ToolResultBlock result)
    {
        if (result.Images.Count == 0) return null;
        var images = new List<ChatImage>(result.Images.Count);
        foreach (var image in result.Images) images.Add(new ChatImage(image.MediaType, image.Data));
        return images;
    }

    /// <summary>
    /// The whole result for the item: a command's output as <see cref="CommandOutputText.Result"/> shows it, and cut at the cap, a
    /// little before it when the cap falls inside a <c>\u{…}</c> or between the two halves of a surrogate pair
    /// (<see cref="CommandOutputText.CutOutsideSymbols"/>).
    /// </summary>
    private static string KeptResult(string toolName, string text)
    {
        if (toolName == "Bash" || toolName == "PowerShell" || toolName == "TaskOutput") text = CommandOutputText.Result(text);
        return CommandOutputText.CutOutsideSymbols(text, ToolPresentation.MaxKeptResultChars);
    }

    /// <summary>
    /// What the user typed when they refused a call. The claude says it never ran by the meta of the result; its text is the
    /// typed text, unless the user typed none, and then it is the claude's own sentence. A refusal can also come as the claude's
    /// sentence followed by "The user provided the following reason for the rejection: " and the typed text: the reason is what
    /// follows. The sentence alone has no reason.
    /// </summary>
    private static string? RefusalReason(ToolResultBlock result)
    {
        var text = result.Text;
        if (text.StartsWith(RejectedTextPrefix, StringComparison.Ordinal))
        {
            return ToolErrorText.TypedReasonOf(text);
        }
        if (result.NonExecutionKind != "permission-rule" && result.NonExecutionKind != "user-rejected") return null;
        return text.Trim().Length == 0 ? null : text;
    }

    private static ToolStatus ResultStatus(UserBlock e, ToolResultBlock result)
    {
        // interrupted while it ran: the claude sends it with everything a refusal has, and only the text corrects it
        if (result.IsError && ToolErrorText.WasStoppedWhileRunning(result.Text)) return ToolStatus.Stopped;
        if (e.ToolUseResult is { ValueKind: JsonValueKind.String } structured
            && (structured.GetString() ?? "").StartsWith(RejectedResultPrefix, StringComparison.Ordinal))
            return ToolStatus.Rejected;
        if (result.Text.StartsWith(RejectedTextPrefix, StringComparison.Ordinal))
            return ToolStatus.Rejected;
        // A deny with a message comes back as an error ("Error: <message>"); only the meta tells it never ran.
        if (result.NonExecutionKind == "permission-rule" || result.NonExecutionKind == "user-rejected")
            return ToolStatus.Rejected;
        // a call the claude skipped because the turn stopped (a question was open) or the user interrupted: not a failure
        if (result.NonExecutionKind == "cancelled" || result.NonExecutionKind == "interrupted")
            return ToolStatus.Stopped;
        return result.IsError ? ToolStatus.Failed : ToolStatus.Succeeded;
    }

    /// <summary>The images of a user line, leaving out those that came without data.</summary>
    private static IReadOnlyList<ChatImage>? ImagesOf(UserBlock e)
    {
        List<ChatImage>? images = null;
        foreach (var image in e.Images)
        {
            if (image.Data.Length == 0) continue;
            (images ??= new List<ChatImage>()).Add(new ChatImage(image.MediaType, image.Data));
        }
        return images;
    }

    private void OnUserText(UserBlock e, string text, IReadOnlyList<ChatImage>? images)
    {
        // only the claude's two exact texts are interruptions; any other text is the user's message as written
        if (text == InterruptedText || text == ToolInterruptedText)
        {
            _interruptedThisTurn = true;
            AddNotice(text == InterruptedText ? NoticeKind.Interrupted : NoticeKind.ToolInterrupted, e.ParentToolUseId);
            return;
        }
        // a task notification is the claude telling itself that a background subagent finished: it ends the agent. A session file keeps
        // it as a user line (with an origin of the kind task-notification, or none), and it shows as a card of unknown sender, unless
        // the notice of that same task already came live (system/task_notification): a replay then says it twice
        if (text.TrimStart().StartsWith(TaskNotificationPrefix, StringComparison.Ordinal))
        {
            var finished = TaskNotificationText.Read(text);
            if (finished != null) OnAgentTaskFinished(finished);
            var toldLive = finished != null && _tasksToldLive.Contains(finished.TaskId);
            var fromTheTask = e.Origin == null || e.Origin.Kind == "task-notification";
            if (!toldLive && fromTheTask && !e.IsMeta && TaggedMessage.Read(text) is { } notice)
                Place(ExternalMessage(notice, null, null), e.ParentToolUseId);
            return;
        }
        if (e.IsMeta)
        {
            // the claude marks a message from an agent or another session as meta (it is no prompt of the user's); its origin still
            // says who sent it, and then it is a card. Any other meta line stays out, as before
            if (e.Origin != null && TaggedMessage.Read(text) is { } meta && ExternalCardFor(e, meta) is { } metaCard)
                Place(metaCard, e.ParentToolUseId);
            return;
        }
        // the summary of a compaction is the card's, not a message: the session file marks it, and the live line says it is synthetic
        // right after the boundary (the main agent's line: a subagent's synthetic line is not the summary of the main compaction)
        if (e.IsCompactSummary || (e.IsSynthetic && e.ParentToolUseId == null && _compaction != null))
        {
            AddCompactionSummary(text, e.ParentToolUseId);
            return;
        }
        // a message that is exactly one tagged block came from an agent, another session or a channel: a card, not the user's text
        if (TaggedMessage.Read(text) is { } tagged && ExternalCardFor(e, tagged) is { } card)
        {
            Place(card, e.ParentToolUseId);
            return;
        }
        // what the queue delivered as a task's notice but is no notice: not a message the person wrote, so it stays out (as before
        // the queue was read)
        if (e.IsQueuedCommand && e.Origin?.Kind == "task-notification") return;
        // the files the host sent are named by lines at the end of the text: chips, not text
        var (shown, paths) = AttachedFileLine.Split(text);
        if (shown.Length == 0 && images == null && paths.Count == 0 && e.Context.Count == 0) return; // lines the IDE sent keep their message
        // Split takes the line breaks before the markers off: a sent text that ended with one still matches
        if (e.ParentToolUseId == null && _echoes.Count > 0
            && (_echoes[0].Text == text || _echoes[0].Text.TrimEnd('\r', '\n') == shown))
        {
            DropEcho(); // the claude repeated what Submit already shows
            return;
        }
        List<ChatFile>? files = null;
        foreach (var path in paths) (files ??= new List<ChatFile>()).Add(ChatFile.FromRemotePath(path));
        Place(new UserMessageItem(shown, images, files)
        {
            Timestamp = e.Timestamp,
            IsUserPrompt = !e.IsSynthetic && e.ParentToolUseId == null,
            Context = ContextLines(e.Context),
        }, e.ParentToolUseId);
    }

    /// <summary>The lines under a message for the blocks the IDE sent before its text, labelled in the language of the conversation.</summary>
    private IReadOnlyList<MessageContext> ContextLines(IReadOnlyList<IdeContextBlock> blocks)
    {
        if (blocks.Count == 0) return Array.Empty<MessageContext>();
        var lines = new List<MessageContext>(blocks.Count);
        foreach (var block in blocks)
            lines.Add(new MessageContext(block.Kind, Strings.FormatContextLabel(block.Kind, block.Subject), block.Content));
        return lines;
    }

    /// <summary>
    /// The card for a tagged message. A wrapped notice, and a message that nothing says the origin of, are cards that do not know their
    /// sender ("Sender not recorded"); a message whose origin fits what it says is a card that names the sender; one whose origin does
    /// not (a human's, say) is left to be the text it was.
    /// </summary>
    private static ExternalMessageItem? ExternalCardFor(UserBlock e, TaggedMessage message)
    {
        var origin = e.Origin;
        if (origin == null) return ExternalMessage(message, null, null);
        if (message.IsWrappedNotice || message.Kind == TaggedMessage.TaskKind || !OriginFits(origin, message)) return null;
        // a message from another session says its sender's name in the origin, a channel's in the tag
        return ExternalMessage(message, origin.Kind == "peer" ? origin.Name : null, origin);
    }

    /// <summary>
    /// Whether the origin of a line is the sender the message claims. A message from a channel needs a channel's origin. A message
    /// from an agent needs a peer that is a task of this session (the origin names the task); a message from another session needs a
    /// peer that is not, and no note saying the sender is an agent of this session. Anything else (a human's line, say) does not fit.
    /// </summary>
    private static bool OriginFits(MessageOrigin origin, TaggedMessage message)
    {
        switch (message.Kind)
        {
            case TaggedMessage.ChannelKind:
                return origin.Kind == "channel";
            case TaggedMessage.AgentKind:
                return origin.Kind == "peer" && !string.IsNullOrEmpty(origin.SenderTaskId);
            case TaggedMessage.CrossSessionKind:
                // a note that calls the sender an agent of this session contradicts an origin with no task
                return origin.Kind == "peer" && string.IsNullOrEmpty(origin.SenderTaskId) && message.Tail != TaggedMessage.DescendantTail;
            default:
                return false;
        }
    }

    private static ExternalMessageItem ExternalMessage(TaggedMessage message, string? originName, MessageOrigin? origin)
    {
        string? sender = null;
        string? senderName = null;
        if (origin != null)
        {
            var name = originName ?? message.FromName ?? "";
            var handle = TaggedMessage.Handle(name);
            sender = handle.Length > 0 ? handle : message.Kind == TaggedMessage.AgentKind ? "agent" : "peer";
            var full = TaggedMessage.PlainName(name);
            senderName = full.Length > 0 && full != sender ? full : null;
        }
        return new ExternalMessageItem(message.Kind)
        {
            Sender = sender,
            SenderName = senderName,
            Preview = TaggedMessage.Preview(message.Body),
            Attributes = message.Attributes,
            Body = message.Body,
            Sections = message.Sections,
            UsesColumns = message.Columns,
        };
    }

    /// <summary>
    /// The notice of a task that ended (<c>system/task_notification</c>) says in a line what the agent did, when the agent ran in the
    /// background: the first line of the summary, and "…" when the summary goes on (it can hold the agent's whole answer).
    /// </summary>
    private void AddBackgroundTaskLine(AgentTaskFinished e)
    {
        if (string.IsNullOrWhiteSpace(e.Summary) || FindAgent(e.ToolUseId, e.TaskId) is not { IsBackground: true }) return;
        var line = TaggedMessage.Preview(e.Summary!);
        if (line.Length == 0) return;
        var linesWithText = 0;
        foreach (var part in e.Summary!.Split('\n'))
        {
            if (part.Trim().Length > 0) linesWithText++;
        }
        Items.Add(new MetaLineItem(linesWithText > 1 && !line.EndsWith("…", StringComparison.Ordinal) ? line + "…" : line));
    }

    /// <summary>What <c>/model</c> prints when typed as a command; a <c>set_model</c> request (<see cref="SetModel"/>) prints nothing.</summary>
    private const string SetModelPrefix = "Set model to ";

    /// <summary>
    /// What a local command printed: one line is a divider ("Set model to X" says "Switched to X", with a short label), more are
    /// the command's output as printed.
    /// </summary>
    private void OnCommandOutput(string text)
    {
        var line = text.Trim();
        if (line.Length == 0 || line.IndexOf('\n') >= 0)
        {
            Items.Add(new CommandOutputItem(text));
            return;
        }
        if (line.StartsWith(SetModelPrefix, StringComparison.Ordinal) && line.Length > SetModelPrefix.Length)
            Items.Add(new DividerItem(Strings.FormatSwitchedTo(line.Substring(SetModelPrefix.Length).Trim()), Strings.SwitchedModel));
        else
            Items.Add(new DividerItem(line));
    }

    private void OnCommandEcho(CommandEcho e)
    {
        var text = "/" + e.Name + (e.Arguments.Length == 0 ? "" : " " + e.Arguments);
        if (_echoes.Count > 0 && _echoes[0].Text == text)
        {
            DropEcho(); // the claude repeated what Submit already shows
            return;
        }
        Items.Add(new UserMessageItem(text));
    }

    /// <summary>The claude repeated the oldest sent message: it is not waited for any longer, and if it was held, the claude took it and every earlier one.</summary>
    private void DropEcho()
    {
        var echo = _echoes[0];
        _echoes.RemoveAt(0);
        var held = _held.IndexOf(echo);
        if (held >= 0) ReleaseHeld(held + 1);
    }

    // ---- the queue ----

    /// <summary>
    /// The notice of a message from another session that is held: the first hold says "Held" and the next of the same message "Still
    /// holding"; a release says so only for a message shown as held (or one that names no uuid); a drop says why.
    /// </summary>
    private void OnPeerMessageHold(PeerMessageHold e)
    {
        var strings = Strings;
        var sender = strings.FormatPeerSender(e.From, e.FromName);
        var uuid = string.IsNullOrEmpty(e.MessageUuid) ? null : e.MessageUuid;
        switch (e.State)
        {
            case "held":
                {
                    var again = uuid != null && !_heldPeerMessages.Add(uuid);
                    Items.Add(new PeerHoldItem(strings.FormatPeerHeld(sender, again, e.Cause), ChatStrings.PeerCausePointsToUserSettings(e.Cause)));
                    break;
                }
            case "released":
                if (uuid != null && !_heldPeerMessages.Remove(uuid)) break;
                Items.Add(new PeerHoldItem(strings.PeerReleased.Replace("{0}", sender), false));
                break;
            case "dropped":
                if (uuid != null) _heldPeerMessages.Remove(uuid);
                Items.Add(new PeerHoldItem(strings.FormatPeerDropped(sender, e.Outcome), false));
                break;
        }
    }

    /// <summary>What the claude says of a message sent with its uuid: it takes held ones, or ran one at once.</summary>
    private void OnCommandLifecycle(CommandLifecycle e)
    {
        _claudeTellsLifecycle = true;
        var index = _held.FindIndex(h => h.Uuid == e.CommandUuid);
        if (index < 0) return;
        var item = _held[index].Item!;
        if (e.RanAhead)
        {
            // it ran while Claude worked, and stays held until the claude says it is done
            if (item.QueuedNotice != null) return;
            item.QueuedNotice = Strings.RanAtOnce;
            QueuedMessages[index] = item; // the view follows the queue
            return;
        }
        switch (e.State)
        {
            case "started":
                ReleaseHeld(index + 1);
                break;
            case "completed":
            case "cancelled":
            case "discarded":
            case "refused":
                ReleaseAt(index);
                break;
        }
    }

    /// <summary>The <paramref name="count"/> oldest held messages go into the list, in the order they were sent.</summary>
    private void ReleaseHeld(int count)
    {
        for (var i = 0; i < count && _held.Count > 0; i++) ReleaseAt(0);
    }

    private void ReleaseAt(int index)
    {
        var item = _held[index].Item!;
        _held.RemoveAt(index);
        // the queue is read-only by contract; one a host changed anyway still loses this item, wherever it is
        if (index < QueuedMessages.Count && ReferenceEquals(QueuedMessages[index], item)) QueuedMessages.RemoveAt(index);
        else QueuedMessages.Remove(item);
        Items.Add(item);
        if (item.QueuedNotice != null) Items.Add(new MetaLineItem(item.QueuedNotice));
    }

    // ---- agents ----

    private static bool IsAgentTool(string name) => name == "Agent" || name == "Task";

    private AgentInfo? FindAgent(string? toolUseId)
    {
        if (string.IsNullOrEmpty(toolUseId)) return null;
        foreach (var agent in Agents)
        {
            if (agent.Id == toolUseId) return agent;
        }
        return null;
    }

    /// <summary>The agent of a task line: by its call's id, else by the task id.</summary>
    private AgentInfo? FindAgent(string? toolUseId, string taskId)
    {
        var agent = FindAgent(toolUseId);
        if (agent != null) return agent;
        foreach (var candidate in Agents)
        {
            if (candidate.TaskId == taskId) return candidate;
        }
        return null;
    }

    private AgentInfo NewAgent(string id, DateTimeOffset startedAt)
    {
        _agentsChanged = true;
        var agent = new AgentInfo(id) { StartedAt = startedAt };
        Agents.Insert(0, agent);
        return agent;
    }

    private void UpdateRunningAgents()
    {
        _agentsChanged = false;
        var running = 0;
        foreach (var agent in Agents)
        {
            if (agent.Status == AgentStatus.Running) running++;
        }
        RunningAgents = running;
        UpdateAgentStates();
    }

    /// <summary>An Agent (or Task) call with its whole input: it starts the agent, or completes the one a task line started.</summary>
    private void OnAgentCall(ToolUseBlock tool, string? parentToolUseId, DateTimeOffset? timestamp)
    {
        _agentsChanged = true;
        if (tool.Id.Length == 0) return;
        var agent = FindAgent(tool.Id);
        if (agent == null)
        {
            agent = NewAgent(tool.Id, timestamp ?? _clock());
            agent.Depth = parentToolUseId == null ? 1 : (FindAgent(parentToolUseId)?.Depth ?? 1) + 1;
            if (JsonHelpers.Prop(tool.Input, "run_in_background") is { ValueKind: JsonValueKind.True })
                agent.IsBackground = true;
        }
        else if (timestamp != null)
        {
            agent.StartedAt = timestamp.Value;
        }
        agent.ParentId ??= parentToolUseId;
        if (agent.Description.Length == 0) agent.Description = JsonHelpers.Str(tool.Input, "description") ?? "";
        agent.AgentType ??= JsonHelpers.Str(tool.Input, "subagent_type");
        if (JsonHelpers.Str(tool.Input, "prompt") is { Length: > 0 } prompt) agent.Prompt = prompt; // the call's own, over a task line's
        LinkCall(agent);
    }

    /// <summary>The Agent call's row gets its agent, for the prompt and the background line.</summary>
    private void LinkCall(AgentInfo agent)
    {
        if (_tools.TryGetValue(agent.Id, out var call)) call.Agent = agent;
    }

    private void OnAgentTaskStarted(AgentTaskStarted e)
    {
        OnBackgroundTaskStarted(e);
        // a command the agent runs (local_bash) is a task too, but no agent; nor is a workflow
        if (e.TaskType == CommandTaskType) OnCommandTaskStarted(e);
        if (e.TaskType.Length > 0 && e.TaskType != AgentTaskType) return;
        var agent = FindAgent(e.ToolUseId, e.TaskId);
        if (agent == null)
        {
            if (e.TaskType.Length == 0 || e.ToolUseId.Length == 0) return;
            agent = NewAgent(e.ToolUseId, _clock());
        }
        agent.TaskId = e.TaskId;
        agent.IsBackground = e.IsBackground;
        agent.Depth = e.Depth;
        if (agent.Description.Length == 0) agent.Description = e.Description;
        agent.AgentType ??= e.AgentType;
        if (agent.Prompt == null && !string.IsNullOrEmpty(e.Prompt)) agent.Prompt = e.Prompt;
        Resume(agent);
        ReviveFromHistory(agent.ParentId);
        LinkCall(agent);
    }

    private void OnAgentTaskProgress(AgentTaskProgress e)
    {
        var agent = FindAgent(e.ToolUseId, e.TaskId);
        if (agent == null) return;
        agent.TaskId ??= e.TaskId;
        if (e.Activity != null) agent.Activity = e.Activity;
        if (e.Tokens != null) agent.Tokens = e.Tokens;
        if (e.ToolUses != null) agent.ToolUses = e.ToolUses;
        if (e.DurationMs != null) agent.DurationMs = e.DurationMs;
        Resume(agent);
        ReviveFromHistory(agent.ParentId);
    }

    /// <summary>A failure or a stop ends the agent here; <c>completed</c> waits for the notification or the result, which bring it.</summary>
    private void OnAgentTaskUpdated(AgentTaskUpdated e)
    {
        if (EndsCommandTask(e)) ForgetCommandTask(e.TaskId);
        var agent = FindAgent(null, e.TaskId);
        if (agent == null || agent.Status != AgentStatus.Running || e.Status == null) return;
        var status = EndStatus(e.Status);
        if (status != AgentStatus.Completed) agent.Status = status;
    }

    private void OnAgentTaskFinished(AgentTaskFinished e)
    {
        ForgetCommandTask(e.TaskId);
        // a listed task stays in the list until the snapshot drops it: then it takes how its notification said it ended
        if (FindBackgroundTask(e.TaskId) >= 0 || _backgroundStarts.ContainsKey(e.TaskId)) _backgroundEnds[e.TaskId] = BackgroundEnd(e.Status);
        var agent = FindAgent(e.ToolUseId, e.TaskId);
        if (agent == null) return;
        _agentsStoppedByHistory.Remove(agent);
        agent.TaskId ??= e.TaskId;
        agent.Status = EndStatus(e.Status);
        if (e.Summary != null) agent.Result = e.Summary;
        if (e.Tokens != null) agent.Tokens = e.Tokens;
        if (e.ToolUses != null) agent.ToolUses = e.ToolUses;
        if (e.DurationMs != null) agent.DurationMs = e.DurationMs;
    }

    /// <summary>
    /// The result of the Agent call. A foreground agent's (<c>totalTokens</c>) ends it with its totals; a background
    /// one's (<c>isAsync</c>) only tells the model, and the notification ends it later. Without the structured result
    /// (an older claude, a refusal, an error), the tool result's own status and text are used.
    /// </summary>
    private void OnAgentResult(AgentInfo agent, UserBlock e, ToolResultBlock result)
    {
        _agentsChanged = true;
        if (e.ToolUseResult is { ValueKind: JsonValueKind.Object } structured)
        {
            var agentId = JsonHelpers.Str(structured, "agentId");
            if (agentId != null && agent.TaskId != null && agentId != agent.TaskId) return; // another call's result
            if (agentId != null) agent.TaskId ??= agentId;
            if (JsonHelpers.Str(structured, "resolvedModel") is { } model) agent.Model = model;
            agent.AgentType ??= JsonHelpers.Str(structured, "agentType");
            if (JsonHelpers.Bool(structured, "isAsync"))
            {
                agent.IsBackground = true;
                return;
            }
            if (JsonHelpers.Long(structured, "totalTokens") is { } tokens)
            {
                _agentsStoppedByHistory.Remove(agent);
                agent.Status = AgentStatus.Completed;
                agent.Tokens = tokens;
                if (JsonHelpers.Long(structured, "totalDurationMs") is { } duration) agent.DurationMs = duration;
                if (JsonHelpers.Long(structured, "totalToolUseCount") is { } uses) agent.ToolUses = (int)uses;
                agent.Result = ResultText(JsonHelpers.Prop(structured, "content")) ?? result.Text;
                return;
            }
        }
        if (agent.Status != AgentStatus.Running) return;
        switch (ResultStatus(e, result))
        {
            case ToolStatus.Rejected:
            case ToolStatus.Stopped:
                agent.Status = AgentStatus.Stopped;
                break;
            case ToolStatus.Failed:
                agent.Status = AgentStatus.Failed;
                agent.Result = result.Text;
                break;
            default:
                if (agent.IsBackground) break; // the launch receipt of a background agent: it ends with its notification
                agent.Status = AgentStatus.Completed;
                agent.Result = result.Text;
                break;
        }
    }

    /// <summary>The <c>content</c> of an agent's result: a string, or the texts of its blocks joined by a blank line.</summary>
    private static string? ResultText(JsonElement? content)
    {
        if (content == null) return null;
        var c = content.Value;
        if (c.ValueKind == JsonValueKind.String) return c.GetString();
        if (c.ValueKind != JsonValueKind.Array) return null;
        var texts = new List<string>();
        foreach (var block in c.EnumerateArray())
        {
            if (JsonHelpers.Str(block, "type") == "text" && JsonHelpers.Str(block, "text") is { } text) texts.Add(text);
        }
        return texts.Count == 0 ? null : string.Join("\n\n", texts);
    }

    private static AgentStatus EndStatus(string status)
    {
        switch (status)
        {
            case "":
            case "completed":
                return AgentStatus.Completed;
            case "failed":
            case "error":
                return AgentStatus.Failed;
            default: // killed, stopped…
                return AgentStatus.Stopped;
        }
    }

    /// <summary>
    /// At the end of a session file, every agent with no end is <see cref="AgentStatus.Stopped"/>, remembered as
    /// stopped by the history: a sign of life from the live claude brings it back (<see cref="ReviveFromHistory"/>,
    /// <see cref="Resume"/>).
    /// </summary>
    private void SettleAgentsLeftRunning()
    {
        foreach (var agent in Agents)
        {
            if (agent.Status != AgentStatus.Running) continue;
            _agentsChanged = true;
            agent.Status = AgentStatus.Stopped;
            _agentsStoppedByHistory.Add(agent);
        }
    }

    /// <summary>
    /// A line of a subagent (its <c>parent_tool_use_id</c>) proves that agent runs: when the history had stopped it,
    /// it runs again, and so do the callers the history had stopped.
    /// </summary>
    private void ReviveFromHistory(string? parentToolUseId)
    {
        if (_agentsStoppedByHistory.Count == 0) return;
        var agent = FindAgent(parentToolUseId);
        var steps = Agents.Count; // a guard against a loop of parents
        while (agent != null && steps-- > 0)
        {
            if (_agentsStoppedByHistory.Remove(agent))
            {
                _agentsChanged = true;
                agent.Status = AgentStatus.Running;
            }
            agent = FindAgent(agent.ParentId);
        }
    }

    /// <summary>A task line of the agent itself: it runs, whatever ended it before (the history, or an end it was resumed from).</summary>
    private void Resume(AgentInfo agent)
    {
        _agentsStoppedByHistory.Remove(agent);
        _agentsChanged = true;
        agent.Status = AgentStatus.Running;
    }

    /// <summary>
    /// A failed or interrupted turn takes its foreground agents with it, and the foreground agents those called.
    /// Background agents go on, with the agents they call.
    /// </summary>
    private void StopForegroundAgents()
    {
        // oldest first, so a caller is settled before the agents it called
        for (var i = Agents.Count - 1; i >= 0; i--)
        {
            var agent = Agents[i];
            if (agent.Status != AgentStatus.Running || agent.IsBackground) continue;
            var caller = FindAgent(agent.ParentId);
            if (caller == null || caller.Status != AgentStatus.Running)
            {
                _agentsChanged = true;
                agent.Status = AgentStatus.Stopped;
            }
        }
    }

    // ---- the tasks in the background ----

    /// <summary>The start of a task of a listed kind: the listed task takes it, or it waits for the snapshot that lists it.</summary>
    private void OnBackgroundTaskStarted(AgentTaskStarted e)
    {
        if (Array.IndexOf(ListedTaskTypes, e.TaskType) < 0) return;
        var at = FindBackgroundTask(e.TaskId);
        if (at >= 0) BackgroundTasks[at].StartedAt ??= _clock();
        else if (!_backgroundStarts.ContainsKey(e.TaskId)) _backgroundStarts[e.TaskId] = _clock();
    }

    /// <summary>
    /// A new snapshot: the tasks of the listed kinds, in its order. The ones that left get their end and are taken out; the ones
    /// that stay keep their instance; a new one takes the start its task line told, if it came first.
    /// </summary>
    private void OnBackgroundTasksChanged(BackgroundTasksChanged e)
    {
        var listed = new List<BackgroundTaskEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in e.Tasks)
        {
            if (Array.IndexOf(ListedTaskTypes, entry.TaskType) >= 0 && ids.Add(entry.TaskId)) listed.Add(entry);
        }
        for (var i = BackgroundTasks.Count - 1; i >= 0; i--)
        {
            var task = BackgroundTasks[i];
            if (ids.Contains(task.TaskId)) continue;
            task.EndedAt = _clock();
            task.Status = _backgroundEnds.TryGetValue(task.TaskId, out var end) ? end
                : _stoppedOnRequest.Contains(task) ? BackgroundTaskStatus.Stopped
                : BackgroundTaskStatus.Ended;
            _backgroundEnds.Remove(task.TaskId);
            _stoppedOnRequest.Remove(task);
            BackgroundTasks.RemoveAt(i);
        }
        // what is left is all in the snapshot: each goes to its place, after the ones already placed
        for (var i = 0; i < listed.Count; i++)
        {
            var entry = listed[i];
            var at = FindBackgroundTask(entry.TaskId);
            if (at < 0)
            {
                var task = new BackgroundTaskInfo(entry.TaskId, entry.TaskType, entry.Description);
                if (_backgroundStarts.TryGetValue(entry.TaskId, out var started))
                {
                    task.StartedAt = started;
                    _backgroundStarts.Remove(entry.TaskId);
                }
                BackgroundTasks.Insert(i, task);
                continue;
            }
            if (at != i) BackgroundTasks.Move(at, i);
            if (entry.Description.Length > 0) BackgroundTasks[i].Description = entry.Description;
        }
    }

    /// <summary>The index in <see cref="BackgroundTasks"/> of the task with that id; -1 when it is not listed.</summary>
    private int FindBackgroundTask(string taskId)
    {
        for (var i = 0; i < BackgroundTasks.Count; i++)
        {
            if (BackgroundTasks[i].TaskId == taskId) return i;
        }
        return -1;
    }

    /// <summary>What a task notification's status means for a listed task once it leaves the snapshot.</summary>
    private static BackgroundTaskStatus BackgroundEnd(string status) => status switch
    {
        "completed" => BackgroundTaskStatus.Finished,
        "failed" => BackgroundTaskStatus.Failed,
        "stopped" or "killed" => BackgroundTaskStatus.Stopped,
        _ => BackgroundTaskStatus.Ended,
    };

    // ---- stopping a task in the background ----

    /// <summary>The stop requests the host sent and the claude has not answered, by their id, with the task each one stops.</summary>
    private readonly Dictionary<string, BackgroundTaskInfo> _taskStopRequests = new Dictionary<string, BackgroundTaskInfo>(StringComparer.Ordinal);

    /// <summary>The listed tasks the claude said it stopped: one that leaves the snapshot with no notification was stopped, not ended.</summary>
    private readonly HashSet<BackgroundTaskInfo> _stoppedOnRequest = new HashSet<BackgroundTaskInfo>();

    /// <summary>Whether the user can stop a task in the background (the host listens to <see cref="TaskStopRequested"/>).</summary>
    internal bool CanStopTasks => _taskStopRequested != null;

    /// <summary>
    /// Asks the host to stop <paramref name="task"/> (raises <see cref="TaskStopRequested"/>), when the host listens, the task is one
    /// of <see cref="BackgroundTasks"/>, it runs and no stop of it waits. True when the event was raised. The task is
    /// <see cref="BackgroundTaskInfo.IsStopping"/> from before the event; the host's
    /// <see cref="TaskStopRequestedEventArgs.RequestId"/> becomes the request that waits for its answer, and none fails the stop at
    /// once. A handler that throws still leaves the request it named.
    /// </summary>
    internal bool RequestTaskStop(BackgroundTaskInfo task)
    {
        if (task == null) throw new ArgumentNullException(nameof(task));
        var handler = _taskStopRequested;
        if (handler == null || task.Status != BackgroundTaskStatus.Running || task.IsStopping || !BackgroundTasks.Contains(task)) return false;
        task.StopFailed = false;
        task.IsStopping = true;
        var args = new TaskStopRequestedEventArgs(task.TaskId);
        try
        {
            handler(this, args);
        }
        finally
        {
            if (string.IsNullOrEmpty(args.RequestId))
            {
                task.IsStopping = false;
                task.StopFailed = true;
            }
            else
            {
                _taskStopRequests[args.RequestId!] = task;
            }
        }
        return true;
    }

    /// <summary>
    /// The answer to a stop request, which only this takes (true): an error fails the stop; a success ends the waiting and marks the
    /// task as stopped on request, so that it reads <see cref="BackgroundTaskStatus.Stopped"/> once out of the snapshot with no
    /// notification (the claude answers after the task has left it, which turns its <see cref="BackgroundTaskStatus.Ended"/> into a
    /// stop). False for an answer to any other request.
    /// </summary>
    private bool TakeTaskStop(ControlAcknowledged e)
    {
        if (!_taskStopRequests.TryGetValue(e.RequestId, out var task)) return false;
        _taskStopRequests.Remove(e.RequestId);
        task.IsStopping = false;
        if (e.IsError)
        {
            task.StopFailed = true;
            return true;
        }
        if (task.Status == BackgroundTaskStatus.Running) _stoppedOnRequest.Add(task);
        else if (task.Status == BackgroundTaskStatus.Ended) task.Status = BackgroundTaskStatus.Stopped;
        return true;
    }

    // ---- the output of a running command ----

    private const string CommandTaskType = "local_bash";

    /// <summary>The least time between two requests for the output of the same command.</summary>
    private static readonly TimeSpan TaskOutputInterval = TimeSpan.FromSeconds(1);

    /// <summary>The commands the claude runs in the foreground as a task (<c>local_bash</c>), by their task id.</summary>
    private readonly Dictionary<string, CommandTask> _commandTasks = new Dictionary<string, CommandTask>(StringComparer.Ordinal);

    /// <summary>
    /// The output requests the host sent and the claude has not answered, by their id, with the command each one asked about. A
    /// command forgotten since leaves its request here, so that the late answer is dropped instead of being taken for another request.
    /// </summary>
    private readonly Dictionary<string, CommandTask> _taskOutputRequests = new Dictionary<string, CommandTask>(StringComparer.Ordinal);

    /// <summary>A command running as a task, and how the asking for its output goes.</summary>
    private sealed class CommandTask
    {
        public CommandTask(string taskId, string toolUseId)
        {
            TaskId = taskId;
            ToolUseId = toolUseId;
        }

        public string TaskId { get; }

        public string ToolUseId { get; }

        /// <summary>The host sent no request for it, the claude gave no output, or its reads failed three times: it is not asked about again.</summary>
        public bool HasNoOutput { get; set; }

        /// <summary>How many of its reads were answered with an error; a success in between does not take one off.</summary>
        public int FailedReads { get; set; }

        /// <summary>The request sent for it that has no answer yet; null when none.</summary>
        public string? PendingRequestId { get; set; }

        /// <summary>When it was last asked about; null before the first request.</summary>
        public DateTimeOffset? LastAskedAt { get; set; }

        /// <summary>It is no longer asked about: an answer about it is dropped.</summary>
        public bool IsForgotten { get; set; }
    }

    /// <summary>The error answers to its output requests after which a command is not asked about again.</summary>
    private const int MaxFailedReads = 3;

    /// <summary>Whether the host is asked for the output of the running commands (it listens to <see cref="TaskOutputRequested"/>).</summary>
    internal bool CanRequestTaskOutput => _taskOutputRequested != null;

    /// <summary>
    /// Asks the host for what <paramref name="item"/> has printed so far (raises <see cref="TaskOutputRequested"/>), when the host
    /// listens, the item is a Bash or PowerShell call still running as a task of the claude, the claude did not say it has no output,
    /// the last request about it was answered, and a second has passed since that request (by <see cref="Clock"/>). True when the event
    /// was raised. The host's <see cref="TaskOutputRequestedEventArgs.RequestId"/> becomes the request that waits for its answer; none
    /// means it is not asked about again. A handler that throws still leaves the request it named.
    /// </summary>
    internal bool RequestTaskOutput(ToolCallItem item)
    {
        if (item == null) throw new ArgumentNullException(nameof(item));
        var handler = _taskOutputRequested;
        if (handler == null || item.Status != ToolStatus.Running || (item.Name != "Bash" && item.Name != "PowerShell")) return false;
        var task = CommandTaskOf(item.ToolUseId);
        if (task == null || task.HasNoOutput || task.PendingRequestId != null) return false;
        var now = _clock();
        if (task.LastAskedAt is DateTimeOffset last && now - last < TaskOutputInterval) return false;
        task.LastAskedAt = now;
        var args = new TaskOutputRequestedEventArgs(task.TaskId, task.ToolUseId);
        try
        {
            handler(this, args);
        }
        finally
        {
            if (string.IsNullOrEmpty(args.RequestId))
            {
                task.HasNoOutput = true;
            }
            else
            {
                task.PendingRequestId = args.RequestId;
                _taskOutputRequests[args.RequestId!] = task;
            }
        }
        return true;
    }

    /// <summary>A command the claude starts as a task: one in the foreground, of a known call, is asked about; any other is not.</summary>
    private void OnCommandTaskStarted(AgentTaskStarted e)
    {
        if (e.IsBackground || e.ToolUseId.Length == 0) ForgetCommandTask(e.TaskId);
        else if (!_commandTasks.ContainsKey(e.TaskId)) _commandTasks[e.TaskId] = new CommandTask(e.TaskId, e.ToolUseId);
    }

    private CommandTask? CommandTaskOf(string toolUseId)
    {
        foreach (var task in _commandTasks.Values)
        {
            if (task.ToolUseId == toolUseId) return task;
        }
        return null;
    }

    private void ForgetCommandTask(string taskId)
    {
        if (!_commandTasks.TryGetValue(taskId, out var task)) return;
        task.IsForgotten = true;
        _commandTasks.Remove(taskId);
    }

    /// <summary>The call <paramref name="toolUseId"/> got its result, or left the conversation: its command is not asked about any more.</summary>
    private void ForgetCommandTaskOf(string toolUseId)
    {
        if (CommandTaskOf(toolUseId) is { } task) ForgetCommandTask(task.TaskId);
    }

    /// <summary>The turn ended, or the history was read: no command is asked about; the answers still due are dropped when they come.</summary>
    private void ForgetCommandTasks()
    {
        foreach (var task in _commandTasks.Values) task.IsForgotten = true;
        _commandTasks.Clear();
    }

    /// <summary>A task update that ends the command's asking: it went to the background, or it ended.</summary>
    private static bool EndsCommandTask(AgentTaskUpdated e) =>
        e.IsBackgrounded == true || e.Status == "completed" || e.Status == "failed" || e.Status == "killed";

    /// <summary>
    /// The answer to an output request, which only this takes (true): one without an <c>output</c> text stops the asking for its
    /// command at once, and so does the third error answer (the first and the second leave the next request to go out; a success
    /// between them takes none off, and the last text stays); a text that is empty once prepared (<see cref="LiveOutputText.Prepare"/>) keeps the output there was; any other
    /// becomes the call's <see cref="ToolCallItem.LiveOutput"/>. An answer about a command forgotten since is dropped. False for an
    /// answer to any other request.
    /// </summary>
    private bool TakeTaskOutput(ControlAcknowledged e)
    {
        if (!_taskOutputRequests.TryGetValue(e.RequestId, out var task)) return false;
        _taskOutputRequests.Remove(e.RequestId);
        if (task.PendingRequestId == e.RequestId) task.PendingRequestId = null;
        if (task.IsForgotten || !_tools.TryGetValue(task.ToolUseId, out var call) || call.Status != ToolStatus.Running) return true;
        var body = e.Response is { ValueKind: JsonValueKind.Object } response ? response : (JsonElement?)null;
        var output = body == null ? null : JsonHelpers.Str(body.Value, "output");
        if (e.IsError)
        {
            if (++task.FailedReads >= MaxFailedReads) task.HasNoOutput = true;
            return true;
        }
        if (output == null)
        {
            task.HasNoOutput = true;
            return true;
        }
        var truncated = JsonHelpers.Bool(body!.Value, "truncated");
        var text = LiveOutputText.Prepare(output, truncated);
        if (text.Length == 0) return true;
        call.LiveOutputBytes = JsonHelpers.Long(body.Value, "total_bytes") ?? 0;
        call.LiveOutputTruncated = truncated;
        call.LiveOutput = text;
        return true;
    }

    // ---- permissions ----

    private void OnPermissionRequested(PermissionRequested e)
    {
        foreach (var queued in PendingPermissions)
        {
            if (queued.RequestId == e.RequestId) return;
        }
        // the call of a plan may come without it (input {}): the request carries it, and the row and its document read it there
        if (e.ToolName == ExitPlanModeTool && e.ToolUseId != null && _tools.TryGetValue(e.ToolUseId, out var call)
            && !PlanReview.HasPlan(call.Input) && PlanReview.HasPlan(e.Input))
        {
            call.Input = e.Input;
            call.Summary = ToolPresentation.Summary(e.ToolName, e.Input, WorkingDirectory);
        }
        var request = new PendingPermission(
            e.RequestId, e.ToolName, e.DisplayName ?? e.ToolName, e.Description, e.ToolUseId,
            ToolPresentation.Summary(e.ToolName, e.Input, WorkingDirectory), e.Input, e.Suggestions)
        {
            AgentId = e.AgentId,
            DefaultToNo = e.DefaultToNo,
            SuppressAlwaysAllowRule = e.SuppressAlwaysAllowRule,
            DecisionReason = e.DecisionReason,
            DecisionReasonType = e.DecisionReasonType,
            DecisionReasonCode = e.DecisionReasonCode,
            McpServerSource = e.McpServerSource,
        };
        if (e.AgentId == null && AskingAgent(e.ToolUseId) is { } asking) _requestAgents[request] = asking;
        // a question the history left open is asked again: the session went on, and the row runs while the card is open
        if (e.ToolUseId != null && _tools.TryGetValue(e.ToolUseId, out var asked)) asked.SessionEnded = false;
        PendingPermissions.Add(request);
    }

    /// <summary>
    /// The agent a request that names none belongs to (no recording shows a subagent's request yet, so the claude may leave
    /// <c>agent_id</c> out): the agent whose step asks; none when the step is the main agent's own; else, for a step the
    /// conversation has not seen, the agent that started running last. Decided when the request comes.
    /// </summary>
    private AgentInfo? AskingAgent(string? toolUseId)
    {
        if (toolUseId != null && _tools.TryGetValue(toolUseId, out var step))
        {
            if (!_nestedTools.Contains(step)) return null; // the main agent's own call
            foreach (var agent in Agents)
            {
                if (_tools.TryGetValue(agent.Id, out var call) && call.Children.Contains(step)) return agent;
            }
        }
        foreach (var agent in Agents) // newest first
        {
            if (agent.Status == AgentStatus.Running) return agent;
        }
        return null;
    }

    /// <summary>The agent a queued request belongs to: by its <c>agent_id</c> (the agent's task id), else as decided when it came.</summary>
    private AgentInfo? AgentOf(PendingPermission request)
    {
        if (request.AgentId == null) return _requestAgents.TryGetValue(request, out var linked) ? linked : null;
        foreach (var agent in Agents)
        {
            if (agent.TaskId == request.AgentId) return agent;
        }
        return null;
    }

    /// <summary>
    /// After every change of the agents or of the queue: which agents wait for a request of theirs, and what the agents each one
    /// started (at any depth) are doing. Each agent is looked at once, from the agents it started up.
    /// </summary>
    private void UpdateAgentStates()
    {
        AgentStateUpdates++;
        if (Agents.Count == 0) return;
        HashSet<AgentInfo>? asking = null;
        foreach (var request in PendingPermissions)
        {
            if (AgentOf(request) is { } agent) (asking ??= new HashSet<AgentInfo>()).Add(agent);
        }
        foreach (var agent in Agents)
            agent.IsWaitingForPermission = agent.Status == AgentStatus.Running && asking != null && asking.Contains(agent);

        Dictionary<string, List<AgentInfo>>? started = null;
        foreach (var agent in Agents)
        {
            if (agent.ParentId == null) continue;
            started ??= new Dictionary<string, List<AgentInfo>>();
            if (!started.TryGetValue(agent.ParentId, out var list)) started[agent.ParentId] = list = new List<AgentInfo>();
            list.Add(agent);
        }
        if (started == null)
        {
            foreach (var agent in Agents) agent.Nested = AgentNesting.None; // no agent started another
            return;
        }
        var nested = new Dictionary<AgentInfo, AgentNesting>();
        foreach (var agent in Agents) agent.Nested = Nesting(agent, started, nested);
    }

    /// <summary>What the agents <paramref name="agent"/> started, at any depth, are doing; each agent's is worked out once.</summary>
    private static AgentNesting Nesting(AgentInfo agent, Dictionary<string, List<AgentInfo>> started, Dictionary<AgentInfo, AgentNesting> done)
    {
        if (done.TryGetValue(agent, out var known)) return known;
        done[agent] = AgentNesting.None; // a loop of parents ends here
        var nesting = AgentNesting.None;
        if (started.TryGetValue(agent.Id, out var children))
        {
            foreach (var child in children)
            {
                nesting |= Nesting(child, started, done);
                if (child.IsWaitingForPermission) nesting |= AgentNesting.Waiting;
                nesting |= child.Status switch
                {
                    AgentStatus.Running => AgentNesting.Working,
                    AgentStatus.Failed => AgentNesting.Failed,
                    AgentStatus.Stopped => AgentNesting.Stopped,
                    _ => AgentNesting.None,
                };
            }
        }
        done[agent] = nesting;
        return nesting;
    }

    private PendingPermission? RemovePermission(string? requestId)
    {
        var index = IndexOfPermission(requestId);
        if (index < 0) return null;
        var queued = PendingPermissions[index];
        PendingPermissions.RemoveAt(index);
        return queued;
    }

    private int IndexOfPermission(string? requestId)
    {
        for (var i = 0; i < PendingPermissions.Count; i++)
        {
            if (PendingPermissions[i].RequestId == requestId) return i;
        }
        return -1;
    }

    private void RemovePermissionsFor(string toolUseId)
    {
        for (var i = PendingPermissions.Count - 1; i >= 0; i--)
        {
            if (PendingPermissions[i].ToolUseId == toolUseId) PendingPermissions.RemoveAt(i);
        }
    }

    private void OnPendingPermissionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset) _requestAgents.Clear();
        else if (e.OldItems != null)
        {
            foreach (PendingPermission gone in e.OldItems) _requestAgents.Remove(gone);
        }
        UpdateAgentStates();
        var first = PendingPermissions.Count > 0 ? PendingPermissions[0] : null;
        // the plan first: whoever hears that the current request changed finds its plan already there
        if (!ReferenceEquals(_currentPlan?.Request, first))
        {
            var plan = first != null && first.ToolName == ExitPlanModeTool ? new PlanReview(first) : null;
            SetField(ref _currentPlan, plan, nameof(CurrentPlan));
        }
        SetField(ref _currentPermission, first, nameof(CurrentPermission));
    }

    // ---- control, turn end and notices ----

    private void OnControlAcknowledged(ControlAcknowledged e)
    {
        if (TakeTaskOutput(e)) return; // the answer to an output request, an error too, is that request's alone
        if (TakeTaskStop(e)) return; // and so is the answer to a stop
        if (e.IsError)
        {
            // the host asked for the data of the panel that is open, and the claude refused
            if (!_autoModeAsked)
            {
                if (ShownPanel == ChatPanel.Context && ContextUsage == null) ContextError = e.Error ?? "";
                else if (ShownPanel == ChatPanel.Usage && UsageLimits == null && Account == null) UsageError = e.Error ?? "";
                return;
            }
            // the auto mode a plan was approved with was refused: the next best, which needs no gate
            _autoModeAsked = false;
            SetPermissionMode(AcceptEditsMode);
            return;
        }
        if (e.Response is not { ValueKind: JsonValueKind.Object } response) return;
        if (response.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String)
            PermissionMode = mode.GetString() ?? PermissionMode;
    }

    private void SetStartupHook(string id, bool running)
    {
        var before = _startupHooks.Count > 0;
        if (running) _startupHooks.Add(id);
        else _startupHooks.Remove(id);
        if (before != _startupHooks.Count > 0) OnPropertyChanged(nameof(IsRunningStartupHooks));
    }

    private void ForgetStatus()
    {
        Status = null;
        if (_startupHooks.Count == 0) return;
        _startupHooks.Clear();
        OnPropertyChanged(nameof(IsRunningStartupHooks));
    }

    private void OnTurnCompleted(TurnCompleted e)
    {
        if (e.FastModeState != null) FastModeState = e.FastModeState;
        ForgetStatus();
        RemoveTurnPermissions();
        EndStreaming();
        if (e.IsError || _interruptedThisTurn)
        {
            RejectToolsLeftRunning();
            StopForegroundAgents();
        }
        if (e.IsError && !_interruptedThisTurn) Items.Add(new NoticeItem(NoticeKind.TurnFailed) { Message = e.ErrorMessage });
        Items.Add(new TurnFooterItem(e.DurationMs, e.InputTokens, e.OutputTokens, e.CostUsd, e.IsError));
        AddToSession(e);
        _turnTools.Clear();
        ForgetCommandTasks();
        _interruptedThisTurn = false;
        _autoModeAsked = false; // the claude answers a mode request at once: an error after the turn is about something else
        _unanswered.Clear();
        var pendingCopy = _pendingCopy; // the turn's end is the one the copy waited for, not a cancel
        _pendingCopy = null;
        IsBusy = false;
        if (pendingCopy is int copy) CopyReply(copy);
        // what is still held came after the turn's last request to the API: the claude has it, for its next turn
        ReleaseHeld(_held.Count);
    }

    /// <summary>
    /// A rate limit event replaces the windows it names and keeps the others: it carries only the two windows, and a later one must not
    /// take away the Sonnet's and the models' that the host's <c>get_usage</c> reply brought. That reply is a whole snapshot and replaces them all.
    /// </summary>
    private static UsageLimits MergeLimits(UsageLimits? before, UsageLimits reported)
    {
        if (before == null || reported.IsSnapshot || reported.Windows.Count == 0) return reported; // an empty report empties the list, as it always did
        var windows = new List<UsageWindow>(reported.Windows);
        foreach (var old in before.Windows)
        {
            if (!reported.Windows.Any(w => w.Name == old.Name && w.Model == old.Model)) windows.Add(old);
        }
        return new UsageLimits(windows);
    }

    /// <summary>The turn's time and cost go into the session's totals.</summary>
    private void AddToSession(TurnCompleted e)
    {
        if (e.DurationMs is long duration && duration > 0) SessionDurationMs += duration;
        // the cost and the API time are the process's running totals: the part since the last result is new; lower than the last, a new process began
        if (e.CostUsd is double cost && cost > 0)
        {
            SessionCostUsd += cost >= _lastResultCostUsd ? cost - _lastResultCostUsd : cost;
            _lastResultCostUsd = cost;
        }
        if (e.ApiDurationMs is long api && api > 0)
        {
            SessionApiDurationMs += api >= _lastResultApiMs ? api - _lastResultApiMs : api;
            _lastResultApiMs = api;
        }
    }

    /// <summary>
    /// The turn is over, so the claude no longer waits for its requests. A subagent's requests stay: a subagent
    /// in the background may ask after the result, and they leave by cancel, by the tool result or by dismissal.
    /// </summary>
    private void RemoveTurnPermissions()
    {
        for (var i = PendingPermissions.Count - 1; i >= 0; i--)
        {
            var id = PendingPermissions[i].ToolUseId;
            if (id != null && _tools.TryGetValue(id, out var tool) && _nestedTools.Contains(tool)) continue;
            PendingPermissions.RemoveAt(i);
        }
    }

    /// <summary>
    /// After an interrupted or failed turn, its tool calls still running without a result never ran (the user
    /// stopped while the input was arriving, say). A subagent's work is left alone: its own items, and the call
    /// that started it while any of its items still runs. Those change only with their results.
    /// </summary>
    private void RejectToolsLeftRunning()
    {
        foreach (var tool in _turnTools)
        {
            if (tool.Status == ToolStatus.Running && !_nestedTools.Contains(tool) && !HasRunningChild(tool))
                Reject(tool);
        }
    }

    /// <summary>A call that stops running without a result: it is rejected, and what the command had printed so far goes.</summary>
    private static void Reject(ToolCallItem tool)
    {
        tool.LiveOutput = null;
        tool.LiveOutputBytes = 0;
        tool.LiveOutputTruncated = false;
        tool.Status = ToolStatus.Rejected;
    }

    private static bool HasRunningChild(ToolCallItem tool)
    {
        foreach (var child in tool.Children)
        {
            if (child is ToolCallItem call && (call.Status == ToolStatus.Running || HasRunningChild(call)))
                return true;
        }
        return false;
    }

    private void OnPromptCacheUsed(PromptCacheUsed e)
    {
        IsPromptCacheCompacted = false;
        if (e.Ttl != null) PromptCacheTtl = e.Ttl;
        if (_promptCacheTtl == null) return;
        var now = _clock();
        var anchor = _cacheAnchor ?? now;
        if (anchor > now) anchor = now; // an anchor from a clock ahead of ours never pushes the expiry past now + lifetime
        PromptCacheExpiresAt = anchor + _promptCacheTtl.Value;
    }

    private void OnRemoteControlChanged(RemoteControlChanged e)
    {
        if (e.Url != null) RemoteControlUrl = e.Url;
        switch (e.State)
        {
            case "ready":
                RemoteControlStatus = ChatRemoteControlStatus.Connecting;
                RemoteControlError = null;
                break;
            case "connected":
                RemoteControlStatus = ChatRemoteControlStatus.Connected;
                RemoteControlError = null;
                break;
            case "failed":
                RemoteControlStatus = ChatRemoteControlStatus.Error;
                RemoteControlError = e.Detail;
                break;
        }
    }

    private void OnSystemNotice(SystemNotice e)
    {
        if (e.Subtype == "compact_boundary")
        {
            IsPromptCacheCompacted = true;
            _compaction = new CompactionItem { Trigger = e.Trigger ?? "", TokensBefore = e.PreTokens };
            Items.Add(_compaction);
        }
        else if (e.Subtype == "api_retry")
        {
            AddNotice(NoticeKind.ApiRetry, null, e.ErrorMessage);
        }
    }

    /// <summary>The summary goes into the card the last boundary made; a summary with no boundary before it makes a card of its own.</summary>
    private void AddCompactionSummary(string summary, string? parentToolUseId)
    {
        if (_compaction != null && _compaction.Summary == null)
        {
            _compaction.Summary = summary;
            _compaction = null;
            return;
        }
        Container(parentToolUseId).Add(new CompactionItem { Summary = summary });
    }

    /// <summary>Adds a notice unless the same notice is already the last item (one compaction is marked twice).</summary>
    private void AddNotice(NoticeKind kind, string? parentToolUseId, string? message = null)
    {
        var target = Container(parentToolUseId);
        if (target.Count > 0 && target[target.Count - 1] is NoticeItem last && last.Kind == kind) return;
        target.Add(new NoticeItem(kind) { Message = message });
    }

    // ---- placement ----

    private void Register(ToolCallItem item)
    {
        if (item.ToolUseId.Length > 0) _tools[item.ToolUseId] = item;
    }

    /// <summary>Registers a new tool call of this turn and places it; remembers when it belongs to a subagent.</summary>
    private void AddTool(ToolCallItem item, string? parentToolUseId)
    {
        Register(item);
        _turnTools.Add(item);
        var container = Container(parentToolUseId);
        if (!ReferenceEquals(container, Items)) _nestedTools.Add(item);
        container.Add(item);
    }

    private void Place(ChatItem item, string? parentToolUseId) => Container(parentToolUseId).Add(item);

    /// <summary>The subagent's tool call when it is known, else the top-level list.</summary>
    private ObservableCollection<ChatItem> Container(string? parentToolUseId) =>
        parentToolUseId != null && _tools.TryGetValue(parentToolUseId, out var parent) ? parent.Children : Items;

    private sealed class LiveBlock
    {
        public LiveBlock(string messageId, string? parentToolUseId, int index, ChatItem item)
        {
            MessageId = messageId;
            ParentToolUseId = parentToolUseId;
            Index = index;
            Item = item;
        }

        /// <summary>Empty when the block started before its <c>message_start</c> was seen.</summary>
        public string MessageId { get; }

        public string? ParentToolUseId { get; }

        public int Index { get; }

        public ChatItem Item { get; }

        /// <summary>The assistant line for this block arrived.</summary>
        public bool Completed { get; set; }

        /// <summary>The <c>content_block_stop</c> for this block arrived.</summary>
        public bool Stopped { get; set; }

        /// <summary>A tool call whose input is still arriving: its item is not in the list yet.</summary>
        public bool Hidden { get; set; }

        /// <summary>When the block started to arrive, by the conversation's clock.</summary>
        public DateTimeOffset StartedAt { get; set; }

        /// <summary>For a thought: the sum of the <c>estimated_tokens</c> of its deltas, the count when the claude sends no other.</summary>
        public long DeltaTokens { get; set; }

        public long Elapsed(DateTimeOffset now) => Math.Max(0, (long)Math.Round((now - StartedAt).TotalMilliseconds));
    }
}
