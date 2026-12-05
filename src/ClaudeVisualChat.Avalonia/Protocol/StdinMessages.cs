using System;
using System.Collections.Generic;
using Lib = ClaudeCliProtocol;

namespace ClaudeVisualChat.Protocol
{
    /// <summary>
    /// Builds the lines to write to the stdin of <c>claude -p --input-format stream-json</c>, from what the conversation
    /// tells in its events. Each one is a single JSON line without the trailing line feed. Text outside ASCII is escaped
    /// (<c>\u00E3</c>), so the line reads the same whatever encoding the host gives the process stdin.
    /// </summary>
    /// <remarks>
    /// The lines are written by <see cref="Lib.StdinWriter"/>, of the ClaudeCliProtocol package. A host that talks to the
    /// claude through a <see cref="Lib.ClaudeSession"/> sends commands instead of these lines
    /// (<see cref="MessageSubmittedEventArgs.ToCommand"/>, <see cref="PermissionAnsweredEventArgs.ToCommand"/>,
    /// <see cref="Lib.SetModel"/>…), and the session makes the request ids.
    /// <see cref="ChatConversation.TaskOutputRequested"/> and <see cref="ChatConversation.TaskStopRequested"/> need the id of
    /// the request inside their handler: the session's <c>SendAsync(command, out var requestId)</c>, with a
    /// <see cref="Lib.GetTaskOutput"/> or a <see cref="Lib.StopTask"/>, tells the id as soon as the call returns, and
    /// the answer comes through the session like any other.
    /// </remarks>
    public static class StdinMessages
    {
        public const string DefaultDenyMessage = Lib.StdinWriter.DefaultDenyMessage;

        /// <summary>
        /// A user turn. Without images the content is the plain text; with images it is an array of the image
        /// blocks followed by the text block (left out when the text is empty).
        /// </summary>
        public static string UserMessage(string text, IReadOnlyList<ChatImage>? images = null)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            return Lib.StdinWriter.Write(new Lib.SendUserMessage(text) { Images = ChatImage.AsData(images) });
        }

        /// <summary>
        /// The message the user sent, as <see cref="UserMessage(string, IReadOnlyList{ChatImage})"/> writes its text and images,
        /// with its <see cref="MessageSubmittedEventArgs.Uuid"/>: the claude then tells what became of it (<c>command_lifecycle</c>),
        /// and a message held in <see cref="ChatConversation.QueuedMessages"/> goes into the list as soon as the claude takes it.
        /// Each of its files that landed (<see cref="ChatFile.RemotePath"/>) is named by a line of its own after the text
        /// (<see cref="Lib.AttachedFileLine.Format"/>), so write it once they all have. A host that uses it should use it for every
        /// message: once the claude tells of one, a request to the API no longer releases the held ones, so a message written
        /// without its uuid stays held until the turn's end. The long pastes of the message
        /// (<see cref="MessageSubmittedEventArgs.InlinePastes"/>), if there are any, go in <c>inline_pastes</c>.
        /// </summary>
        public static string UserMessage(MessageSubmittedEventArgs e)
        {
            if (e == null) throw new ArgumentNullException(nameof(e));
            return Lib.StdinWriter.Write(e.ToCommand());
        }

        /// <summary>
        /// The answer to a <c>can_use_tool</c> request: <c>allow</c> sends the request's input back as <c>updatedInput</c>,
        /// unchanged except that the answers of an <c>AskUserQuestion</c> (<see cref="PermissionAnsweredEventArgs.Answers"/>),
        /// when the event carries them, are added to it as <c>answers</c>, each question with its answer; "allow always" also
        /// sends the request's suggestions as <c>updatedPermissions</c>, and <c>deny</c> sends the message.
        /// </summary>
        public static string PermissionResponse(PermissionAnsweredEventArgs e)
        {
            if (e == null) throw new ArgumentNullException(nameof(e));
            var pending = e.Request;
            // the request as the claude sent it: its input and its suggestions go back as they came
            var request = new Lib.PermissionRequested(
                pending.RequestId, pending.ToolName, pending.DisplayName, pending.Description, pending.ToolUseId,
                pending.Input, pending.Suggestions);
            return Lib.StdinWriter.Write(e.ToCommand(), request);
        }

        public static string SetPermissionMode(string requestId, string mode) => Control(requestId, new Lib.SetPermissionMode(mode));

        public static string SetModel(string requestId, string model) => Control(requestId, new Lib.SetModel(model));

        public static string Interrupt(string requestId) => Control(requestId, new Lib.Interrupt());

        public static string Initialize(string requestId) => Control(requestId, new Lib.Initialize());

        /// <summary>Sets the effort level for the session; null clears it (back to the model's default).</summary>
        public static string ApplyEffort(string requestId, string? effort) => Control(requestId, new Lib.ApplyEffort(effort));

        public static string GetSettings(string requestId) => Control(requestId, new Lib.GetSettings());

        public static string GetContextUsage(string requestId) => Control(requestId, new Lib.GetContextUsage());

        /// <summary>
        /// Asks what the command the claude runs as the task <paramref name="taskId"/> has printed so far
        /// (<see cref="ChatConversation.TaskOutputRequested"/>). The answer carries <c>output</c>, <c>total_bytes</c> and
        /// <c>truncated</c>; give it to <see cref="ChatConversation.AppendLine"/> like any other line.
        /// </summary>
        public static string GetTaskOutput(string requestId, string taskId)
        {
            if (taskId == null) throw new ArgumentNullException(nameof(taskId));
            return Control(requestId, new Lib.GetTaskOutput(taskId));
        }

        /// <summary>
        /// Asks the claude to stop the task <paramref name="taskId"/> running in the background
        /// (<see cref="ChatConversation.TaskStopRequested"/>). The claude ends the task (its <c>task_notification</c> says
        /// <c>stopped</c>) and then answers; give every line to <see cref="ChatConversation.AppendLine"/> like any other.
        /// </summary>
        public static string StopTask(string requestId, string taskId)
        {
            if (taskId == null) throw new ArgumentNullException(nameof(taskId));
            return Control(requestId, new Lib.StopTask(taskId));
        }

        public static string RemoteControl(string requestId, bool enabled) => Control(requestId, new Lib.SetRemoteControl(enabled));

        public static string GetChromeStatus(string requestId) => Control(requestId, new Lib.GetChromeStatus());

        /// <summary>The line of a control request, with the id the host chose for it.</summary>
        private static string Control(string requestId, Lib.ControlCommand command)
        {
            if (requestId == null) throw new ArgumentNullException(nameof(requestId));
            return Lib.StdinWriter.Write(command with { RequestId = requestId });
        }
    }
}
