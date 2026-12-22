using System;
using System.Collections.Generic;
using ClaudeCliProtocol;

namespace ClaudeVisualChat;

/// <summary>How an <c>AskUserQuestion</c> call stands, as its row in the conversation says it.</summary>
internal enum QuestionState
{
    /// <summary>The card is still open: the row is any running call's.</summary>
    Running,

    /// <summary>"Answered".</summary>
    Answered,

    /// <summary>"Declined".</summary>
    Declined,

    /// <summary>"No answer".</summary>
    NoAnswer,

    /// <summary>"Session ended before an answer": only from a history that ended with the call open.</summary>
    SessionEnded,
}

/// <summary>What the row of an <c>AskUserQuestion</c> call shows.</summary>
/// <param name="State">How the call stands.</param>
/// <param name="Questions">The call's questions, or null when its input has none that can be read.</param>
/// <param name="Answers">The answers read from the result, in the order of the questions; null when there are none to mark.</param>
/// <param name="RawText">The result as it came, when it is not one of the standard texts or its answers cannot be read; else null.</param>
/// <param name="RawInPlaceOfList">The raw text stands in the list's place (answers that cannot be read); else it goes under the list.</param>
internal sealed record QuestionRowView(QuestionState State, IReadOnlyList<AskedQuestion>? Questions,
    IReadOnlyList<QuestionAnswer>? Answers, string? RawText, bool RawInPlaceOfList);

/// <summary>Reads what the row of an <c>AskUserQuestion</c> call shows from the call alone, the same live, in a recording and in a history.</summary>
internal static class QuestionRow
{
    /// <summary>
    /// The row of the call. In this order: a history that ended with the call open; a call still running (declined on the card too: its
    /// result is on its way); one the card declined, whatever its result says; then its result (the whole one, <see cref="ToolCallItem.FullResultText"/>, else <see cref="ToolCallItem.ResultText"/>). A success is
    /// "Answered" with the answers its text holds, told from a note by the parts of the result when the claude sent them (a text that is none of the standard ones shows raw under the list, and one whose
    /// answers cannot be read shows raw in its place), unless it says the user did not answer. An error or a refusal is "Declined"
    /// when it starts with the refusal sentence, else "No answer", with its text raw under the list when it has one.
    /// </summary>
    internal static QuestionRowView Of(ToolCallItem item)
    {
        if (item == null) throw new ArgumentNullException(nameof(item));
        var questions = AskUserQuestion.ReadQuestions(item.Input);
        if (item.SessionEnded) return Plain(QuestionState.SessionEnded, questions);
        if (item.Status == ToolStatus.Running) return Plain(QuestionState.Running, questions);
        if (item.QuestionDeclined) return Plain(QuestionState.Declined, questions);

        var text = item.FullResultText ?? item.ResultText;
        if (item.Status == ToolStatus.Succeeded)
        {
            var result = AskUserQuestion.ReadResult(text, questions, item.ResultParts);
            switch (result.Outcome)
            {
                case QuestionOutcome.AnsweredWithOptions:
                case QuestionOutcome.AnsweredInWords:
                case QuestionOutcome.Responded:
                    return result.Answers != null
                        ? new QuestionRowView(QuestionState.Answered, questions, result.Answers, null, false)
                        : new QuestionRowView(QuestionState.Answered, questions, null, text, true);
                case QuestionOutcome.NotAnswered:
                    return Plain(QuestionState.NoAnswer, questions);
                default:
                    return new QuestionRowView(QuestionState.Answered, questions, null, Raw(text), false);
            }
        }

        // failed or refused
        if (Raw(text) == null) return Plain(QuestionState.NoAnswer, questions);
        if (text!.StartsWith(ToolErrorText.RefusalPrefix, StringComparison.Ordinal)) return Plain(QuestionState.Declined, questions);
        return new QuestionRowView(QuestionState.NoAnswer, questions, null, text, false);
    }

    private static QuestionRowView Plain(QuestionState state, IReadOnlyList<AskedQuestion>? questions) =>
        new QuestionRowView(state, questions, null, null, false);

    /// <summary>The text to show raw: null when there is none, or only blank space.</summary>
    private static string? Raw(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
