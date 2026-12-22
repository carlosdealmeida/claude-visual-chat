using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ClaudeVisualChat.Controls;
using ClaudeCliProtocol;
using Xunit;
using AssistantBlock = ClaudeCliProtocol.AssistantBlock;
using TextContentBlock = ClaudeCliProtocol.TextContentBlock;
using ToolResultBlock = ClaudeCliProtocol.ToolResultBlock;
using ToolUseBlock = ClaudeCliProtocol.ToolUseBlock;
using UserBlock = ClaudeCliProtocol.UserBlock;

namespace ClaudeVisualChat.Tests.Ui;

/// <summary>
/// The row an <c>AskUserQuestion</c> call leaves in the conversation: "Question" or "Questions", a line with how it ended that opens
/// and folds the list of the questions, each with its options read-only and the answer marked.
/// </summary>
public class QuestionReviewTests
{
    private const string OneQuestion =
        "{\"questions\":[{\"question\":\"Which one?\",\"header\":\"Pick\",\"multiSelect\":false,\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]}]}";

    private const string TwoQuestions =
        "{\"questions\":[" +
        "{\"question\":\"Which one?\",\"header\":\"Pick\",\"multiSelect\":false,\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]}," +
        "{\"question\":\"Which more?\",\"header\":\"More\",\"multiSelect\":true,\"options\":[{\"label\":\"X\"},{\"label\":\"Y\"}]}]}";

    private static JsonElement J(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static (ClaudeChatView View, Window Window) Open(ChatConversation conversation)
    {
        var view = new ClaudeChatView { Conversation = conversation };
        return (view, UiHelpers.Show(view));
    }

    private static ToolCallItem Question(ChatConversation c) =>
        c.Items.OfType<ToolCallItem>().Single(t => t.Name == AskUserQuestion.ToolName);

    private static ToolCallView RowOf(Visual root, ToolCallItem item) =>
        root.GetVisualDescendants().OfType<ToolCallView>().Single(v => ReferenceEquals(v.DataContext, item));

    private static QuestionReview? Review(Visual row) =>
        row.GetVisualDescendants().OfType<QuestionReview>().SingleOrDefault(r => r.IsEffectivelyVisible);

    private static ToggleButton StateLine(Visual row) =>
        row.GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Classes.Contains("ClaudeChatQuestionState"));

    /// <summary>The options of the review, by the label they show ("Other" too, when it is there).</summary>
    private static Dictionary<string, ToggleButton> Options(Visual row) =>
        Review(row)!.GetVisualDescendants().OfType<ToggleButton>()
            .Where(b => b.Classes.Contains("ClaudeChatQuestionOption"))
            .ToDictionary(b => b.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("ClaudeChatQuestionLabel")).Text!);

    /// <summary>The recording's lines up to the request of its question, which is still open.</summary>
    private static ChatConversation UpToTheRequest(string scenario)
    {
        var c = new ChatConversation();
        foreach (var line in FixtureFiles.StreamLines(scenario))
        {
            c.AppendLine(line);
            if (line.Contains("\"can_use_tool\"")) break;
        }
        return c;
    }

    /// <summary>A question call with <paramref name="input"/>, and its result when there is one.</summary>
    private static ChatConversation Asked(string input, string? result = null, bool isError = false)
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("toolu_q", AskUserQuestion.ToolName, J(input))));
        if (result != null) c.Apply(new UserBlock(null, new ToolResultBlock("toolu_q", result, isError), null, false, false));
        return c;
    }

    [AvaloniaTheory]
    [InlineData("stream")]
    [InlineData("transcript")]
    public void The_recorded_answers_show_in_the_row(string source)
    {
        var c = UiHelpers.Recording("question-answered", source);
        var (view, window) = Open(c);
        var row = RowOf(view, Question(c));

        var texts = UiHelpers.Texts(row);
        Assert.Contains("Questions", texts);
        Assert.Contains("Answered · 2 questions", texts);
        Assert.Contains("Which database should the demo use?", texts);
        Assert.Contains("Which checks should run on each commit?", texts);
        var options = Options(row);
        Assert.Equal(new[] { "PostgreSQL", "SQLite", "MySQL", "Unit tests", "Lint", "Build" }, options.Keys);
        foreach (var (label, option) in options)
        {
            var chosen = label is "PostgreSQL" or "Lint" or "Unit tests";
            Assert.Equal(chosen, option.IsChecked == true);
            Assert.Equal(chosen ? 1.0 : 0.6, option.Opacity, 3);
            Assert.False(option.IsHitTestVisible); // read-only: no hover, no click
            Assert.False(option.Focusable);
        }
        Assert.DoesNotContain("Other", texts); // nothing was typed
        Assert.Null(Review(row)!.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("ClaudeChatQuestionRaw")));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("stream")]
    [InlineData("transcript")]
    public void An_answer_with_a_note_marks_its_option(string source)
    {
        var c = UiHelpers.Recording("question-noted", source);
        var (view, window) = Open(c);
        var row = RowOf(view, Question(c));

        var options = Options(row);
        Assert.Equal(new[] { "PostgreSQL", "Lint" }, options.Where(o => o.Value.IsChecked == true).Select(o => o.Key));
        Assert.DoesNotContain("Other", options.Keys); // the note is no typed answer
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("stream")]
    [InlineData("transcript")]
    public void The_typed_answer_shows_under_other(string source)
    {
        var c = UiHelpers.Recording("question-typed", source);
        var (view, window) = Open(c);
        var row = RowOf(view, Question(c));

        var texts = UiHelpers.Texts(row);
        Assert.Contains("Question", texts);
        Assert.Contains("Answered · 1 question", texts);
        var options = Options(row);
        Assert.Equal(new[] { "Aurora", "Basalt", "Other" }, options.Keys);
        Assert.True(options["Other"].IsChecked);
        Assert.Equal(1.0, options["Other"].Opacity, 3);
        Assert.Contains("Call it Granite, after the rock.", UiHelpers.Texts(options["Other"]));
        Assert.False(options["Aurora"].IsChecked);
        Assert.Equal(0.6, options["Aurora"].Opacity, 3);
        Assert.Equal(0.6, options["Basalt"].Opacity, 3);
        window.Close();
    }

    [AvaloniaFact]
    public void The_typed_answer_keeps_its_line_breaks()
    {
        var c = Asked(OneQuestion,
            "The user answered: \"Which one?\"=\"First line\nSecond line\". Read the answers carefully.");
        var (view, window) = Open(c);
        var row = RowOf(view, Question(c));

        var other = Options(row)["Other"];
        var typed = other.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "First line\nSecond line");
        Assert.Equal(Avalonia.Media.TextWrapping.Wrap, typed.TextWrapping);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("stream")]
    [InlineData("transcript")]
    public void The_declined_question_shows_every_option_unmarked(string source)
    {
        var c = UiHelpers.Recording("question-declined", source);
        var (view, window) = Open(c);
        var row = RowOf(view, Question(c));

        var texts = UiHelpers.Texts(row);
        Assert.Contains("Question", texts);
        Assert.Contains("Declined · 1 question", texts);
        var options = Options(row);
        Assert.Equal(new[] { "MIT", "Apache-2.0" }, options.Keys);
        Assert.All(options.Values, o => Assert.False(o.IsChecked));
        Assert.All(options.Values, o => Assert.Equal(1.0, o.Opacity, 3));
        // the refusal sentence is not shown: the state says it
        Assert.DoesNotContain(texts, t => t.Contains("doesn't want to proceed"));
        window.Close();
    }

    [AvaloniaFact]
    public void A_history_that_ends_with_the_question_open_says_the_session_ended()
    {
        var lines = new List<string>();
        foreach (var line in FixtureFiles.TranscriptLines("question-answered"))
        {
            if (line.Contains("\"tool_result\"")) break;
            lines.Add(line);
        }
        var c = new ChatConversation();
        c.LoadTranscript(lines);
        var call = Question(c);
        Assert.True(call.SessionEnded);
        var (view, window) = Open(c);
        var row = RowOf(view, call);

        var texts = UiHelpers.Texts(row);
        Assert.Contains("Questions", texts);
        Assert.Contains("Session ended before an answer · 2 questions", texts);
        Assert.All(Options(row).Values, o => Assert.False(o.IsChecked));
        Assert.All(Options(row).Values, o => Assert.Equal(1.0, o.Opacity, 3));

        // a result that comes after all (the session goes on) takes the mark away
        c.Apply(new UserBlock(null, new ToolResultBlock(call.ToolUseId, "The user did not answer the questions.", false), null, false, false));
        UiHelpers.Pump();
        Assert.False(call.SessionEnded);
        Assert.Contains("No answer · 2 questions", UiHelpers.Texts(row));
        window.Close();
    }

    [AvaloniaFact]
    public void A_request_for_the_question_left_open_takes_the_session_ended_mark_away()
    {
        var lines = new List<string>();
        foreach (var line in FixtureFiles.TranscriptLines("question-answered"))
        {
            if (line.Contains("\"tool_result\"")) break;
            lines.Add(line);
        }
        var c = new ChatConversation();
        c.LoadTranscript(lines);
        var call = Question(c);
        Assert.True(call.SessionEnded);
        var (view, window) = Open(c);
        var row = RowOf(view, call);

        // the session goes on, and the claude asks again for the same call
        c.Apply(new ClaudeCliProtocol.PermissionRequested(
            "req-again", AskUserQuestion.ToolName, AskUserQuestion.ToolName, null, call.ToolUseId, call.Input, null));
        UiHelpers.Pump();

        Assert.False(call.SessionEnded);
        Assert.Equal(QuestionState.Running, QuestionRow.Of(call).State);              // the running row, while the card is open
        Assert.Same(c.CurrentPermission, c.PendingPermissions.Single());
        Assert.DoesNotContain(UiHelpers.Texts(row), t => t.Contains("Session ended before an answer"));
        Assert.Null(Review(row));
        window.Close();
    }

    [AvaloniaFact]
    public void An_interrupted_turn_leaves_no_answer()
    {
        var c = UpToTheRequest("question-answered");
        var (view, window) = Open(c);
        c.Apply(new UserBlock(null, new TextContentBlock("[Request interrupted by user for tool use]"), null, false, false));
        c.Apply(new TurnCompleted("error_during_execution", true, 1, null, null, null));
        UiHelpers.Pump();

        var call = Question(c);
        Assert.Equal(ToolStatus.Rejected, call.Status);
        Assert.False(call.SessionEnded); // live, the component cannot know the process ended
        var row = RowOf(view, call);
        Assert.Contains("No answer · 2 questions", UiHelpers.Texts(row));
        Assert.All(Options(row).Values, o => Assert.False(o.IsChecked));
        window.Close();
    }

    [AvaloniaFact]
    public void An_error_without_text_is_no_answer()
    {
        var c = Asked(OneQuestion, "", isError: true);
        var (view, window) = Open(c);
        var row = RowOf(view, Question(c));

        var texts = UiHelpers.Texts(row);
        Assert.Contains("Question", texts);
        Assert.Contains("No answer · 1 question", texts);
        Assert.DoesNotContain(ChatStrings.English.ToolOutput, texts); // not the generic error box
        window.Close();
    }

    [AvaloniaFact]
    public void An_unknown_error_is_no_answer_with_the_text_under_the_list()
    {
        var c = Asked(OneQuestion, "The permission flow closed", isError: true);
        var (view, window) = Open(c);
        var row = RowOf(view, Question(c));

        Assert.Contains("No answer · 1 question", UiHelpers.Texts(row));
        var review = Review(row)!;
        var raw = review.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("ClaudeChatQuestionRaw"));
        Assert.Equal("The permission flow closed", raw.Text);
        Assert.Equal(2, Options(row).Count); // the list stays, above the text
        var list = review.GetVisualDescendants().OfType<ToggleButton>().Last();
        Assert.True(list.TranslatePoint(new Point(0, 0), review)!.Value.Y < raw.TranslatePoint(new Point(0, 0), review)!.Value.Y);
        window.Close();
    }

    [AvaloniaFact]
    public void Declining_on_the_card_marks_the_row_before_the_result()
    {
        var c = UpToTheRequest("question-declined");
        var (view, window) = Open(c);
        var call = Question(c);

        c.AnswerPermission(c.CurrentPermission!, PermissionDecision.Deny, "Not now");
        UiHelpers.Pump();

        Assert.Equal(ToolStatus.Running, call.Status); // the result has not come: the row is still the running call's
        Assert.True(call.QuestionDeclined);
        var row = RowOf(view, call);
        Assert.Contains(AskUserQuestion.ToolName, UiHelpers.Texts(row));

        // the result of a deny with the host's own message is no refusal sentence: the mark tells it was declined
        c.Apply(new UserBlock(null, new ToolResultBlock(call.ToolUseId, "Error: Not now", true), null, false, false));
        UiHelpers.Pump();
        var texts = UiHelpers.Texts(row);
        Assert.Contains("Declined · 1 question", texts);
        Assert.DoesNotContain("Error: Not now", texts);
        Assert.All(Options(row).Values, o => Assert.False(o.IsChecked));
        window.Close();
    }

    [AvaloniaFact]
    public void Answering_on_the_card_does_not_mark_the_row_declined()
    {
        var c = UpToTheRequest("question-answered");
        c.AnswerQuestions(c.CurrentPermission!, new[]
        {
            new QuestionAnswer("Which database should the demo use?", "PostgreSQL"),
            new QuestionAnswer("Which checks should run on each commit?", "Lint"),
        });
        Assert.False(Question(c).QuestionDeclined);

        // a deny for some other tool marks nothing either
        var other = new ChatConversation();
        other.Apply(new AssistantBlock("m1", null, new ToolUseBlock("toolu_b", "Bash", J("{\"command\":\"ls\"}"))));
        other.Apply(new PermissionRequested("req-b", "Bash", null, null, "toolu_b", J("{\"command\":\"ls\"}"), null));
        other.AnswerPermission(other.CurrentPermission!, PermissionDecision.Deny);
        Assert.False(other.Items.OfType<ToolCallItem>().Single().QuestionDeclined);
    }

    [AvaloniaFact]
    public void An_answer_that_cannot_be_read_shows_the_raw_text()
    {
        // the mark of the first question twice: the pairs cannot be told apart
        const string repeated =
            "Your questions have been answered: \"Which one?\"=\"A\", \"Which one?\"=\"B\". You can now continue with these answers in mind.";
        var c = Asked(TwoQuestions, repeated);
        var (view, window) = Open(c);
        var row = RowOf(view, Question(c));

        Assert.Contains("Answered · 2 questions", UiHelpers.Texts(row));
        var review = Review(row)!;
        Assert.Empty(review.GetVisualDescendants().OfType<ToggleButton>()); // the text takes the list's place
        Assert.Equal(repeated, review.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("ClaudeChatQuestionRaw")).Text);
        window.Close();
    }

    [AvaloniaFact]
    public void An_unknown_success_is_answered_with_the_text_under_the_list()
    {
        var c = Asked(OneQuestion, "Something the component does not know");
        var (view, window) = Open(c);
        var row = RowOf(view, Question(c));

        Assert.Contains("Answered · 1 question", UiHelpers.Texts(row));
        Assert.All(Options(row).Values, o => Assert.False(o.IsChecked));
        Assert.All(Options(row).Values, o => Assert.Equal(1.0, o.Opacity, 3));
        Assert.Contains("Something the component does not know", UiHelpers.Texts(Review(row)!));
        window.Close();
    }

    [AvaloniaFact]
    public void A_question_with_quotes_and_a_label_with_a_comma_are_marked()
    {
        const string input =
            "{\"questions\":[" +
            "{\"question\":\"Is \\\"main\\\" the branch?\",\"header\":\"Branch\",\"multiSelect\":false,\"options\":[{\"label\":\"Yes\"},{\"label\":\"No\"}]}," +
            "{\"question\":\"Which formats?\",\"header\":\"Formats\",\"multiSelect\":true,\"options\":[" +
            "{\"label\":\"CSV, with headers\"},{\"label\":\"JSON\"},{\"label\":\"XML\"}]}]}";
        var c = Asked(input,
            "Your questions have been answered: \"Is \"main\" the branch?\"=\"Yes\", " +
            "\"Which formats?\"=\"CSV, with headers, JSON\". You can now continue with these answers in mind.");
        var (view, window) = Open(c);
        var row = RowOf(view, Question(c));

        var options = Options(row);
        Assert.True(options["Yes"].IsChecked);
        Assert.True(options["CSV, with headers"].IsChecked);
        Assert.True(options["JSON"].IsChecked);
        Assert.False(options["XML"].IsChecked);
        Assert.False(options.ContainsKey("Other")); // the comma inside the label is not typed text
        Assert.Null(Review(row)!.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("ClaudeChatQuestionRaw")));
        window.Close();
    }

    [AvaloniaFact]
    public void The_state_line_starts_open_folds_and_keeps_its_state_when_the_row_is_reused()
    {
        var c = new ChatConversation();
        for (var i = 0; i < 30; i++)
        {
            c.Items.Add(new UserMessageItem("Message " + i));
            var result = "Your questions have been answered: \"Which one?\"=\"" + (i % 2 == 0 ? "A" : "B") + "\". You can now continue with these answers in mind.";
            c.Items.Add(new ToolCallItem
            {
                Name = AskUserQuestion.ToolName,
                ToolUseId = "q" + i,
                Input = J(OneQuestion),
                Status = ToolStatus.Succeeded,
                ResultText = result,
                FullResultText = result,
                QuestionsFolded = i % 3 == 0 && i > 0,
            });
        }
        var view = UiHelpers.TouchView(c);
        var window = UiHelpers.ShowPhone(view);
        var scroller = UiHelpers.Scroller(view);
        scroller.Offset = new Vector(0, 0); // the list opens at its end
        UiHelpers.Pump();

        // the first starts open; a click folds it, and the item keeps that
        var first = (ToolCallItem)c.Items[1];
        var row = RowOf(view, first);
        Assert.NotNull(Review(row));
        Assert.True(StateLine(row).IsChecked);
        UiHelpers.Click(window, StateLine(row));
        Assert.True(first.QuestionsFolded);
        Assert.Null(Review(row));
        Assert.False(StateLine(row).IsChecked);
        UiHelpers.Click(window, StateLine(row));
        Assert.False(first.QuestionsFolded);
        Assert.NotNull(Review(row));
        UiHelpers.Click(window, StateLine(row));
        Assert.True(first.QuestionsFolded);

        var rows = new HashSet<Control>();
        var checkedOpen = 0;
        var checkedFolded = 0;
        for (var pass = 0; pass < 2; pass++)
        {
            for (var y = 0.0; y <= 6000; y += 90)
            {
                scroller.Offset = new Vector(0, pass == 0 ? y : 6000 - y);
                UiHelpers.Pump();
                foreach (var shown in view.GetVisualDescendants().OfType<VirtualizingStackPanel>().First().Children.OfType<ContentPresenter>()
                             .Where(p => p.IsVisible && p.Child is ToolCallView && p.Content is ToolCallItem))
                {
                    var tool = (ToolCallItem)shown.Content!;
                    rows.Add(shown.Child!);
                    Assert.Same(tool, shown.Child!.DataContext);
                    Assert.Equal(!tool.QuestionsFolded, Review(shown.Child!) != null);
                    Assert.Equal(!tool.QuestionsFolded, StateLine(shown.Child!).IsChecked);
                    if (!tool.QuestionsFolded)
                    {
                        var chosen = int.Parse(tool.ToolUseId.Substring(1)) % 2 == 0 ? "A" : "B";
                        Assert.True(Options(shown.Child!)[chosen].IsChecked);
                        checkedOpen++;
                    }
                    else
                    {
                        checkedFolded++;
                    }
                }
            }
        }
        Assert.True(rows.Count < 30, "the rows were reused: " + rows.Count);
        Assert.True(checkedOpen > 0 && checkedFolded > 0);
        window.Close();
    }

    [AvaloniaFact]
    public void The_state_line_folds_with_the_keyboard_and_keeps_the_focus()
    {
        var c = Asked(OneQuestion, "Your questions have been answered: \"Which one?\"=\"A\". You can now continue with these answers in mind.");
        var (view, window) = Open(c);
        var call = Question(c);
        var row = RowOf(view, call);

        Assert.True(StateLine(row).Focus(Avalonia.Input.NavigationMethod.Tab));
        UiHelpers.Press(window, Avalonia.Input.Key.Space);
        Assert.True(call.QuestionsFolded);
        Assert.Null(Review(row));
        Assert.Same(StateLine(row), UiHelpers.Focused(window)); // the line drawn again keeps the keyboard

        UiHelpers.Press(window, Avalonia.Input.Key.Enter);
        Assert.False(call.QuestionsFolded);
        Assert.NotNull(Review(row));
        Assert.Same(StateLine(row), UiHelpers.Focused(window));
        window.Close();
    }

    [AvaloniaFact]
    public void While_the_card_is_open_the_row_is_the_running_tool_row()
    {
        var lines = FixtureFiles.StreamLines("question-answered").ToList();
        var c = new ChatConversation();
        var at = 0;
        for (; at < lines.Count; at++)
        {
            c.AppendLine(lines[at]);
            if (lines[at].Contains("\"can_use_tool\"")) break;
        }
        var (view, window) = Open(c);
        var call = Question(c);
        var row = RowOf(view, call);

        Assert.Equal(ToolStatus.Running, call.Status);
        Assert.NotNull(c.CurrentPermission); // the card is open
        Assert.Null(Review(row));
        Assert.DoesNotContain(row.GetVisualDescendants().OfType<ToggleButton>(), b => b.Classes.Contains("ClaudeChatQuestionState"));
        var texts = UiHelpers.Texts(row);
        Assert.Contains(AskUserQuestion.ToolName, texts); // the tool's name, as any call that runs
        Assert.DoesNotContain("Questions", texts);

        // the result comes: the row becomes the question's
        for (at++; at < lines.Count; at++) c.AppendLine(lines[at]);
        UiHelpers.Pump();
        texts = UiHelpers.Texts(row);
        Assert.Contains("Questions", texts);
        Assert.Contains("Answered · 2 questions", texts);
        Assert.DoesNotContain(AskUserQuestion.ToolName, texts);
        window.Close();
    }
}
