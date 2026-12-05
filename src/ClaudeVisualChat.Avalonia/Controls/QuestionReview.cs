using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using ClaudeCliProtocol;

namespace ClaudeVisualChat.Controls;

/// <summary>
/// The list under the state line of a question's row, as the extension's: 8 px inside, 16 px between its parts. Each question shows its
/// text and its options read-only (the question card's look, without the hover, the focus or a click); the answer's options are marked
/// and, when something was chosen, the others are at 60 %; "Other" shows, marked, only when the answer had typed text, with that text
/// under it as it was written (line breaks kept). With no answers (declined, no answer, session ended) nothing is marked nor faded.
/// The result's raw text, when there is one, goes under the list, or in its place when the answers could not be read.
/// </summary>
internal sealed class QuestionReview : Border
{
    public QuestionReview(QuestionRowView view, ChatStrings strings)
    {
        if (view == null) throw new ArgumentNullException(nameof(view));
        if (strings == null) throw new ArgumentNullException(nameof(strings));
        Classes.Add("ClaudeChatQuestionReview");
        var list = new StackPanel();
        list.Classes.Add("ClaudeChatQuestionReviewList");
        if (!view.RawInPlaceOfList && view.Questions != null)
        {
            foreach (var question in view.Questions) list.Children.Add(Question(question, AnswerTo(question, view.Answers), strings));
        }
        if (view.RawText != null)
        {
            var raw = new SelectableTextBlock { Text = view.RawText };
            raw.Classes.Add("ClaudeChatQuestionRaw");
            list.Children.Add(raw);
        }
        Child = list;
    }

    /// <summary>Whether a row with this view has a list to show: some question to list, or a raw text.</summary>
    internal static bool HasContent(QuestionRowView view) =>
        view.RawText != null || (!view.RawInPlaceOfList && view.Questions is { Count: > 0 });

    /// <summary>The answer the result gave to <paramref name="question"/>, taken apart; null when it gave none.</summary>
    private static AnswerParts? AnswerTo(AskedQuestion question, IReadOnlyList<QuestionAnswer>? answers)
    {
        if (answers == null) return null;
        foreach (var answer in answers)
        {
            if (string.Equals(answer.Question, question.Question, StringComparison.Ordinal))
                return AskUserQuestion.SplitAnswer(question, answer.Answer);
        }
        return null;
    }

    /// <summary>The question's text over its options, 8 px apart, the options 2 px apart.</summary>
    private static StackPanel Question(AskedQuestion question, AnswerParts? answer, ChatStrings strings)
    {
        var text = new TextBlock { Text = question.Question };
        text.Classes.Add("ClaudeChatQuestionText");
        var options = new StackPanel();
        options.Classes.Add("ClaudeChatQuestionOptions");
        var typed = answer?.Typed;
        var anyChosen = typed != null || answer is { Labels.Count: > 0 };
        foreach (var option in question.Options)
        {
            var chosen = answer != null && answer.Labels.Contains(option.Label);
            options.Children.Add(Option(question.MultiSelect, option.Label, option.Description, chosen, anyChosen && !chosen));
        }
        if (typed != null) options.Children.Add(Option(question.MultiSelect, strings.QuestionOther, typed, chosen: true, faded: false, typed: true));
        var block = new StackPanel { Children = { text, options } };
        block.Classes.Add("ClaudeChatQuestionReviewBlock");
        return block;
    }

    /// <summary>
    /// An option as the card draws it (a radio button for a single choice, a check box for a multiple one), that takes no pointer and no
    /// focus. <paramref name="note"/> is its description, or for "Other" (<paramref name="typed"/>) the text typed.
    /// </summary>
    private static ToggleButton Option(bool multiple, string label, string? note, bool chosen, bool faded, bool typed = false)
    {
        var text = new TextBlock { Text = label };
        text.Classes.Add("ClaudeChatQuestionLabel");
        var content = new StackPanel { Children = { text } };
        if (!string.IsNullOrEmpty(note))
        {
            var under = new TextBlock { Text = note };
            under.Classes.Add(typed ? "ClaudeChatQuestionTyped" : "ClaudeChatQuestionDescription");
            content.Children.Add(under);
        }
        ToggleButton row = multiple ? new CheckBox() : new RadioButton();
        row.Content = content;
        row.IsChecked = chosen;
        row.IsHitTestVisible = false;
        row.Focusable = false;
        row.IsTabStop = false;
        row.Classes.Add("ClaudeChatQuestionOption");
        row.Classes.Add("review");
        row.Classes.Set("faded", faded);
        AutomationProperties.SetName(row, label);
        return row;
    }
}
