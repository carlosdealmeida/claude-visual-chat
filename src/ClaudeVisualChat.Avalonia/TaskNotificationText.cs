using System;
using System.Globalization;
using ClaudeCliProtocol;

namespace ClaudeVisualChat;

// a copy of the one ClaudeCliProtocol keeps to itself: the conversation reads the notice of a session file with it
/// <summary>
/// The <c>&lt;task-notification&gt;</c> text a session file keeps as a user message when a background task ends:
/// tags <c>task-id</c>, <c>tool-use-id</c>, <c>status</c>, <c>summary</c>, <c>result</c> and <c>usage</c> (with
/// <c>subagent_tokens</c>, <c>tool_uses</c> and <c>duration_ms</c>).
/// </summary>
internal static class TaskNotificationText
{
    public const string Prefix = "<task-notification>";

    /// <summary>
    /// The task that ended, with the <c>result</c> (else the <c>summary</c>) as its summary; null when the text is
    /// not a notification or has no task id.
    /// </summary>
    public static AgentTaskFinished? Read(string text)
    {
        if (text == null || !text.TrimStart().StartsWith(Prefix, StringComparison.Ordinal)) return null;
        // the result is the agent's own text and may hold anything: the tags before it are read from the start,
        // the result up to its last closing tag, and the usage that follows it from the end
        var taskId = Tag(text, "task-id", false)?.Trim();
        if (string.IsNullOrEmpty(taskId)) return null;
        var usage = Tag(text, "usage", true) ?? "";
        return new AgentTaskFinished(
            taskId!,
            Tag(text, "tool-use-id", false)?.Trim() ?? "",
            Tag(text, "status", false)?.Trim() ?? "",
            Tag(text, "result", true) ?? Tag(text, "summary", false),
            Number(usage, "subagent_tokens"),
            (int?)Number(usage, "tool_uses"),
            Number(usage, "duration_ms"));
    }

    private static long? Number(string text, string tag) =>
        long.TryParse(Tag(text, tag, false)?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : (long?)null;

    /// <summary>
    /// The inside of a tag: from its first opening to the next closing, or, with <paramref name="toLastClose"/>,
    /// to the last closing (for the result, whose text may hold the same tag). The usage, after the result, opens
    /// at its last opening.
    /// </summary>
    private static string? Tag(string text, string tag, bool toLastClose)
    {
        var open = "<" + tag + ">";
        var close = "</" + tag + ">";
        var start = tag == "usage"
            ? text.LastIndexOf(open, StringComparison.Ordinal)
            : text.IndexOf(open, StringComparison.Ordinal);
        if (start < 0) return null;
        start += open.Length;
        var end = toLastClose
            ? text.LastIndexOf(close, StringComparison.Ordinal)
            : text.IndexOf(close, start, StringComparison.Ordinal);
        return end < start ? null : text.Substring(start, end - start);
    }
}
