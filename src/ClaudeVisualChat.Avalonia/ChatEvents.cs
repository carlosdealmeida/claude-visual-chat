using System;
using System.Collections.Generic;
using ClaudeCliProtocol;

namespace ClaudeVisualChat;

public sealed class PermissionAnsweredEventArgs : EventArgs
{
    public PermissionAnsweredEventArgs(PendingPermission request, PermissionDecision decision, string? message)
        : this(request, decision, message, Array.Empty<QuestionAnswer>())
    {
    }

    public PermissionAnsweredEventArgs(PendingPermission request, PermissionDecision decision, string? message,
        IReadOnlyList<QuestionAnswer> answers)
    {
        Request = request ?? throw new ArgumentNullException(nameof(request));
        Decision = decision;
        Message = message;
        Answers = answers ?? Array.Empty<QuestionAnswer>();
    }

    public PendingPermission Request { get; }

    public PermissionDecision Decision { get; }

    /// <summary>What to tell Claude on a <see cref="PermissionDecision.Deny"/>.</summary>
    public string? Message { get; }

    /// <summary>The answers to the questions of an <c>AskUserQuestion</c> request, in the order given; empty for any other answer.</summary>
    public IReadOnlyList<QuestionAnswer> Answers { get; }

    /// <summary>
    /// The answer as a command of the protocol library, for a host that talks to the claude through a
    /// <see cref="ClaudeSession"/> or a transport of its own. It names the request, the decision, the message and the
    /// answers; the tool's input is not in it: whoever writes the claude's stdin takes it from the request it read itself.
    /// </summary>
    public AnswerPermission ToCommand() => new AnswerPermission(Request.RequestId, Decision, Message) { Answers = Answers };
}

/// <summary>
/// A message the user sent; give it back to <see cref="ChatConversation.UndoSubmit(MessageSubmittedEventArgs)"/> when
/// it cannot be delivered.
/// </summary>
public sealed class MessageSubmittedEventArgs : EventArgs
{
    public MessageSubmittedEventArgs(string text, IReadOnlyList<ChatImage>? images = null)
        : this(text, images, null)
    {
    }

    internal MessageSubmittedEventArgs(string text, IReadOnlyList<ChatImage>? images, IReadOnlyList<ChatFile>? files)
    {
        Text = text ?? "";
        Images = images ?? Array.Empty<ChatImage>();
        Files = files ?? Array.Empty<ChatFile>();
        Uuid = Guid.NewGuid().ToString();
    }

    /// <summary>What the user wrote; the files are not named in it (see <see cref="Files"/>).</summary>
    public string Text { get; }

    /// <summary>
    /// A new id for the message, made when it is sent. <see cref="Protocol.StdinMessages.UserMessage(MessageSubmittedEventArgs)"/>
    /// writes it, and the claude names the message by it when it tells what became of it (<c>command_lifecycle</c>).
    /// </summary>
    public string Uuid { get; }

    /// <summary>The images sent with the message; empty when there are none.</summary>
    public IReadOnlyList<ChatImage> Images { get; }

    /// <summary>
    /// The files sent with the message; empty when there are none. The host sends each one to the claude's machine,
    /// setting <see cref="ChatFile.Progress"/> as it goes and <see cref="ChatFile.RemotePath"/> when done (both on the
    /// UI thread: post them from an upload worker), then sends
    /// the text followed by one <see cref="AttachedFileLine.Format"/> line per file; when that fails, it
    /// gives the message back with <see cref="ChatConversation.UndoSubmit"/>, and the files go back to the reply box.
    /// </summary>
    public IReadOnlyList<ChatFile> Files { get; }

    private IReadOnlyList<string> _inlinePastes = Array.Empty<string>();

    /// <summary>
    /// The long pastes (over 800 characters, or over 2 line breaks) of the reply box that are still in <see cref="Text"/>, each once;
    /// empty when there are none. <see cref="Protocol.StdinMessages.UserMessage(MessageSubmittedEventArgs)"/> writes them as
    /// <c>inline_pastes</c>, which the claude may use to tell the pasted text from the rest. A host that writes the line itself may
    /// leave them out: nothing depends on them.
    /// </summary>
    public IReadOnlyList<string> InlinePastes
    {
        get => _inlinePastes;
        init => _inlinePastes = value ?? Array.Empty<string>();
    }

    /// <summary>
    /// The message as a command of the protocol library, for a host that talks to the claude through a
    /// <see cref="ClaudeSession"/> or a transport of its own: the text, followed by one <see cref="AttachedFileLine.Format"/>
    /// line for each file that landed (<see cref="ChatFile.RemotePath"/>), the images as data, the <see cref="Uuid"/> and the
    /// <see cref="InlinePastes"/>. Make it once the files have all landed.
    /// </summary>
    public SendUserMessage ToCommand()
    {
        var text = Text;
        foreach (var file in Files)
        {
            if (string.IsNullOrEmpty(file.RemotePath)) continue;
            var marker = AttachedFileLine.Format(file.RemotePath!);
            text = text.Length == 0 ? marker : text + "\n" + marker;
        }
        return new SendUserMessage(text) { Images = ChatImage.AsData(Images), Uuid = Uuid, InlinePastes = InlinePastes };
    }

    /// <summary>The conversation that sent it; null for one made by hand.</summary>
    internal ChatConversation? Owner { get; set; }

    /// <summary>The message as shown; null when the conversation does not echo what is sent.</summary>
    internal UserMessageItem? Item { get; set; }

    internal bool Undone { get; set; }
}

/// <summary>A permission mode the user asked for, not yet confirmed by the claude.</summary>
public sealed class PermissionModeRequestedEventArgs : EventArgs
{
    public PermissionModeRequestedEventArgs(string mode)
    {
        Mode = mode ?? "";
    }

    /// <summary>The mode asked for (<c>plan</c>, <c>default</c>, <c>acceptEdits</c>, <c>auto</c>…).</summary>
    public string Mode { get; }
}

/// <summary>A model the user asked for, not yet confirmed by the claude.</summary>
public sealed class ModelRequestedEventArgs : EventArgs
{
    public ModelRequestedEventArgs(string model)
    {
        Model = model ?? "";
    }

    /// <summary>The model asked for, as the claude takes it (<c>sonnet</c>, <c>opus</c>, a full model id…).</summary>
    public string Model { get; }
}

/// <summary>A slash command the conversation handles itself instead of sending it as a message.</summary>
public sealed class CommandInvokedEventArgs : EventArgs
{
    public CommandInvokedEventArgs(string name, string arguments)
    {
        Name = name ?? "";
        Arguments = arguments ?? "";
    }

    /// <summary>The command, without the slash (<c>context</c>, <c>usage</c>, <c>rc</c>…).</summary>
    public string Name { get; }

    /// <summary>What followed the name, trimmed; empty when nothing did.</summary>
    public string Arguments { get; }
}

/// <summary>An effort level the user asked for, not yet confirmed by the claude.</summary>
public sealed class EffortRequestedEventArgs : EventArgs
{
    public EffortRequestedEventArgs(string? effort)
    {
        Effort = effort;
    }

    /// <summary>The level asked for (<c>low</c>, <c>medium</c>, <c>high</c>…); null to go back to the model's own.</summary>
    public string? Effort { get; }
}

/// <summary>The panel the conversation asks the view to show over the reply box.</summary>
public enum ChatPanel
{
    None,
    Context,
    Usage,

    /// <summary>The Agent map: the conversation's subagents, over the whole view (<see cref="ChatConversation.ShowAgents"/>).</summary>
    Agents,
}

/// <summary>The state of the browser extension, which the host reports.</summary>
public enum ChatBrowserStatus
{
    Off,
    Connecting,
    Connected,
    NoBrowser,
    Error,
}

/// <summary>The state of the Remote Control.</summary>
public enum ChatRemoteControlStatus
{
    Off,
    Connecting,
    Connected,
    Error,
}

/// <summary>The user asked to open a web page (a link of the view, such as how feedback is used); the host opens it.</summary>
public sealed class LinkRequestedEventArgs : EventArgs
{
    public LinkRequestedEventArgs(string url)
    {
        Url = url ?? "";
    }

    /// <summary>The page to open.</summary>
    public string Url { get; }
}

/// <summary>
/// The user clicked a file path in the view: the path of a tool call's header (Read, Edit, Write, MultiEdit, NotebookEdit), a code span that looks like a path
/// in a reply, or a Markdown link that is not a web address. The host resolves it against its own folder and opens it.
/// </summary>
public sealed class PathActivatedEventArgs : EventArgs
{
    public PathActivatedEventArgs(string path, int? line)
    {
        Path = path ?? "";
        Line = line;
    }

    /// <summary>The path as written (absolute or relative, without a <c>:line</c> suffix); the host resolves it.</summary>
    public string Path { get; }

    /// <summary>The line the text points to (<c>main.css:42</c>, <c>#L42</c>), or null when it names none.</summary>
    public int? Line { get; }
}

/// <summary>
/// The user rated a reply, or told what went wrong with it; the host sends it to Anthropic (the extension's <c>message_rated</c> and
/// <c>submit_feedback</c>). A rating comes with <see cref="Details"/> null; what the user wrote after a bad rating comes as a second
/// event, with <see cref="Positive"/> false and the text in <see cref="Details"/>.
/// </summary>
public sealed class FeedbackRequestedEventArgs : EventArgs
{
    public FeedbackRequestedEventArgs(AssistantTextItem item, bool? positive, string? details)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        Positive = positive;
        Details = details;
    }

    /// <summary>The reply rated: the last text of its turn. Its <see cref="AssistantTextItem.Uuid"/> names it to the claude.</summary>
    public AssistantTextItem Item { get; }

    /// <summary>True for "Good response", false for "Bad response", null when the user took the rating back (a second click on it).</summary>
    public bool? Positive { get; }

    /// <summary>
    /// What the user wrote in "What went wrong?" and sent, trimmed and 4,000 characters at most (it may be empty); null for the rating
    /// itself.
    /// </summary>
    public string? Details { get; }
}

/// <summary>
/// The conversation wants what a running Bash or PowerShell command has printed so far (<see cref="ChatConversation.TaskOutputRequested"/>):
/// the host makes a new request id, puts it in <see cref="RequestId"/> inside the handler and sends
/// <see cref="Protocol.StdinMessages.GetTaskOutput"/> with it and <see cref="TaskId"/>.
/// </summary>
public sealed class TaskOutputRequestedEventArgs : EventArgs
{
    public TaskOutputRequestedEventArgs(string taskId, string toolUseId)
    {
        TaskId = taskId ?? "";
        ToolUseId = toolUseId ?? "";
    }

    /// <summary>The claude's task that runs the command (the <c>task_id</c> of its <c>system/task_started</c>).</summary>
    public string TaskId { get; }

    /// <summary>The tool call of the command (<see cref="ToolCallItem.ToolUseId"/>).</summary>
    public string ToolUseId { get; }

    /// <summary>
    /// The id of the request the host sent; the answer, which names only it, is matched to the command by it. Left null or empty, the
    /// host sent nothing, and the conversation does not ask again for that command.
    /// </summary>
    public string? RequestId { get; set; }
}

/// <summary>
/// The user asked to stop a task running in the background (<see cref="ChatConversation.TaskStopRequested"/>): the host makes a new
/// request id, puts it in <see cref="RequestId"/> inside the handler and sends <see cref="Protocol.StdinMessages.StopTask"/> with it
/// and <see cref="TaskId"/>.
/// </summary>
public sealed class TaskStopRequestedEventArgs : EventArgs
{
    public TaskStopRequestedEventArgs(string taskId)
    {
        TaskId = taskId ?? "";
    }

    /// <summary>The claude's task to stop (<see cref="BackgroundTaskInfo.TaskId"/>).</summary>
    public string TaskId { get; }

    /// <summary>
    /// The id of the request the host sent; the answer, which names only it, is matched to the task by it. Left null or empty, the
    /// host sent nothing, and the stop fails at once (<see cref="BackgroundTaskInfo.StopFailed"/>).
    /// </summary>
    public string? RequestId { get; set; }
}

/// <summary>The user asked to open the Remote Control link; the host opens it.</summary>
public sealed class RemoteControlLinkRequestedEventArgs : EventArgs
{
    public RemoteControlLinkRequestedEventArgs(string url)
    {
        Url = url;
    }

    public string Url { get; }
}
