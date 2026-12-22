using System.Linq;
using System.Text.Json;
using ClaudeCliProtocol;
using Xunit;

namespace ClaudeVisualChat.Tests;

/// <summary>What the row an <c>AskUserQuestion</c> call leaves in the conversation says, read from the call alone.</summary>
public class QuestionRowTests
{
    private const string Database = "Which database should the demo use?";
    private const string Checks = "Which checks should run on each commit?";

    /// <summary>The recording's two questions: a single choice, then a multiple one.</summary>
    private const string TwoQuestions =
        "{\"questions\":[" +
        "{\"question\":\"Which database should the demo use?\",\"header\":\"Database\",\"multiSelect\":false,\"options\":[" +
        "{\"label\":\"PostgreSQL\"},{\"label\":\"SQLite\"},{\"label\":\"MySQL\"}]}," +
        "{\"question\":\"Which checks should run on each commit?\",\"header\":\"Checks\",\"multiSelect\":true,\"options\":[" +
        "{\"label\":\"Unit tests\"},{\"label\":\"Lint\"},{\"label\":\"Build\"}]}]}";

    private const string Answered =
        "Your questions have been answered: \"Which database should the demo use?\"=\"PostgreSQL\", " +
        "\"Which checks should run on each commit?\"=\"Lint, Unit tests\". You can now continue with these answers in mind.";

    private const string InWords =
        "The user answered: \"Which database should the demo use?\"=\"Something else\", " +
        "\"Which checks should run on each commit?\"=\"Lint\". Read the answers carefully.";

    private const string Responded = "The user responded: let us talk about it first";

    /// <summary>The mark of the first question twice: the text cannot be taken apart.</summary>
    private const string Repeated =
        "Your questions have been answered: \"Which database should the demo use?\"=\"PostgreSQL\", " +
        "\"Which database should the demo use?\"=\"SQLite\". You can now continue with these answers in mind.";

    private static JsonElement J(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static ToolCallItem Call(ToolStatus status, string? result = null, string input = TwoQuestions) =>
        new ToolCallItem
        {
            Name = AskUserQuestion.ToolName,
            ToolUseId = "toolu_q",
            Input = J(input),
            Status = status,
            ResultText = result,
            FullResultText = result,
        };

    [Theory]
    [InlineData("stream")]
    [InlineData("transcript")]
    public void A_note_with_quotes_stays_out_of_the_answer(string source)
    {
        var c = new ChatConversation();
        if (source == "stream")
            foreach (var line in FixtureFiles.StreamLines("question-noted")) c.AppendLine(line);
        else
            c.LoadTranscript(FixtureFiles.TranscriptLines("question-noted"));

        var row = QuestionRow.Of(c.Items.OfType<ToolCallItem>().Single(t => t.Name == AskUserQuestion.ToolName));

        Assert.Equal(QuestionState.Answered, row.State);
        Assert.Equal(new[] { new QuestionAnswer(Database, "PostgreSQL"), new QuestionAnswer(Checks, "Lint") }, row.Answers);
        Assert.Null(row.RawText);
    }

    [Fact]
    public void Parts_of_another_text_are_not_used()
    {
        var call = Call(ToolStatus.Succeeded, Answered);
        call.ResultParts = new[] { new ResultPart("wording", 5) };

        var row = QuestionRow.Of(call);

        Assert.Equal(QuestionState.Answered, row.State);
        Assert.Equal(new[] { new QuestionAnswer(Database, "PostgreSQL"), new QuestionAnswer(Checks, "Lint, Unit tests") }, row.Answers);
    }

    [Fact]
    public void The_states_of_a_question_call()
    {
        // 1. the history ended with the call open: whatever else it says
        var ended = QuestionRow.Of(new ToolCallItem
        {
            Name = AskUserQuestion.ToolName, Input = J(TwoQuestions), Status = ToolStatus.Running, SessionEnded = true, QuestionDeclined = true,
        });
        Assert.Equal(QuestionState.SessionEnded, ended.State);
        Assert.Equal(2, ended.Questions!.Count);
        Assert.Null(ended.Answers);
        Assert.Null(ended.RawText);

        // 2. no result yet: the call runs (the order of the brief: this comes before the card's decline)
        Assert.Equal(QuestionState.Running, QuestionRow.Of(Call(ToolStatus.Running)).State);
        var declinedRunning = Call(ToolStatus.Running);
        declinedRunning.QuestionDeclined = true;
        Assert.Equal(QuestionState.Running, QuestionRow.Of(declinedRunning).State);

        // 3. the card declined it: whatever its result says (a deny with a message of the host's, say)
        foreach (var (status, text) in new[] { (ToolStatus.Failed, "Error: not now"), (ToolStatus.Rejected, (string?)null), (ToolStatus.Succeeded, Answered) })
        {
            var declined = Call(status, text);
            declined.QuestionDeclined = true;
            var row = QuestionRow.Of(declined);
            Assert.Equal(QuestionState.Declined, row.State);
            Assert.Null(row.Answers);
            Assert.Null(row.RawText);
        }

        // 4. one of the three answer texts: the pairs, read with the call's own questions
        var withOptions = QuestionRow.Of(Call(ToolStatus.Succeeded, Answered));
        Assert.Equal(QuestionState.Answered, withOptions.State);
        Assert.Equal(new[] { new QuestionAnswer(Database, "PostgreSQL"), new QuestionAnswer(Checks, "Lint, Unit tests") }, withOptions.Answers);
        Assert.Null(withOptions.RawText);
        Assert.False(withOptions.RawInPlaceOfList);

        var inWords = QuestionRow.Of(Call(ToolStatus.Succeeded, InWords));
        Assert.Equal(QuestionState.Answered, inWords.State);
        Assert.Equal(new[] { new QuestionAnswer(Database, "Something else"), new QuestionAnswer(Checks, "Lint") }, inWords.Answers);
        Assert.Null(inWords.RawText);

        // the third text has no pairs: it shows raw, in the list's place
        var responded = QuestionRow.Of(Call(ToolStatus.Succeeded, Responded));
        Assert.Equal(QuestionState.Answered, responded.State);
        Assert.Null(responded.Answers);
        Assert.Equal(Responded, responded.RawText);
        Assert.True(responded.RawInPlaceOfList);

        // pairs that cannot be taken apart: raw, in the list's place
        var repeated = QuestionRow.Of(Call(ToolStatus.Succeeded, Repeated));
        Assert.Equal(QuestionState.Answered, repeated.State);
        Assert.Null(repeated.Answers);
        Assert.Equal(Repeated, repeated.RawText);
        Assert.True(repeated.RawInPlaceOfList);

        // the whole result is read, not the first lines the row keeps
        var cut = Call(ToolStatus.Succeeded, "Your questions have been answered: (cut)");
        cut.FullResultText = Answered;
        Assert.Equal(2, QuestionRow.Of(cut).Answers!.Count);

        // 5. the user did not answer
        var none = QuestionRow.Of(Call(ToolStatus.Succeeded, "The user did not answer the questions."));
        Assert.Equal(QuestionState.NoAnswer, none.State);
        Assert.Null(none.Answers);
        Assert.Null(none.RawText);

        // 6. a success with any other text is answered (C1), the text raw under the list
        var other = QuestionRow.Of(Call(ToolStatus.Succeeded, "Something the component does not know"));
        Assert.Equal(QuestionState.Answered, other.State);
        Assert.Null(other.Answers);
        Assert.Equal("Something the component does not know", other.RawText);
        Assert.False(other.RawInPlaceOfList);

        // 7. an error or a refusal without text: no answer (an interrupted turn, the 2.1.332 error)
        foreach (var status in new[] { ToolStatus.Failed, ToolStatus.Rejected })
        {
            foreach (var text in new[] { null, "", "  " })
            {
                var silent = QuestionRow.Of(Call(status, text));
                Assert.Equal(QuestionState.NoAnswer, silent.State);
                Assert.Null(silent.RawText);
            }
        }

        // 8. an error that starts with the refusal sentence: declined
        foreach (var status in new[] { ToolStatus.Failed, ToolStatus.Rejected })
        {
            var refused = QuestionRow.Of(Call(status, AskUserQuestion.DeclineMessage));
            Assert.Equal(QuestionState.Declined, refused.State);
            Assert.Null(refused.RawText);
        }

        // 9. any other error: no answer (C1), the text raw under the list
        foreach (var status in new[] { ToolStatus.Failed, ToolStatus.Rejected })
        {
            var failed = QuestionRow.Of(Call(status, "The permission flow closed"));
            Assert.Equal(QuestionState.NoAnswer, failed.State);
            Assert.Null(failed.Answers);
            Assert.Equal("The permission flow closed", failed.RawText);
            Assert.False(failed.RawInPlaceOfList);
        }
    }

    [Fact]
    public void A_question_interrupted_is_still_declined()
    {
        // the claude's words for a call stopped while it ran start with the refusal sentence, and the question had no answer
        var row = QuestionRow.Of(Call(ToolStatus.Stopped, AskUserQuestion.DeclineMessage +
            " Correction to the text above: this call was stopped while running, not refused before it ran."));
        Assert.Equal(QuestionState.Declined, row.State);
        Assert.Null(row.RawText);
    }

    [Fact]
    public void Unreadable_questions_leave_the_answers_raw()
    {
        var row = QuestionRow.Of(Call(ToolStatus.Succeeded, Answered, "{\"questions\":\"not a list\"}"));
        Assert.Equal(QuestionState.Answered, row.State);
        Assert.Null(row.Questions);
        Assert.Null(row.Answers);
        Assert.Equal(Answered, row.RawText);
        Assert.True(row.RawInPlaceOfList);
    }

    [Fact]
    public void A_question_with_quotes_and_a_label_with_a_comma_are_read()
    {
        // Plan Review Focus 1: the marks do not repeat, so a question with quotes is read; SplitAnswer keeps a label with ", " whole
        const string input =
            "{\"questions\":[" +
            "{\"question\":\"Is \\\"main\\\" the branch?\",\"header\":\"Branch\",\"multiSelect\":false,\"options\":[{\"label\":\"Yes\"},{\"label\":\"No\"}]}," +
            "{\"question\":\"Which formats?\",\"header\":\"Formats\",\"multiSelect\":true,\"options\":[" +
            "{\"label\":\"CSV, with headers\"},{\"label\":\"JSON\"}]}]}";
        const string result =
            "Your questions have been answered: \"Is \"main\" the branch?\"=\"Yes\", " +
            "\"Which formats?\"=\"CSV, with headers, JSON\". You can now continue with these answers in mind.";

        var row = QuestionRow.Of(Call(ToolStatus.Succeeded, result, input));

        Assert.Equal(QuestionState.Answered, row.State);
        Assert.Equal(new[] { new QuestionAnswer("Is \"main\" the branch?", "Yes"), new QuestionAnswer("Which formats?", "CSV, with headers, JSON") }, row.Answers);
        Assert.Equal(new[] { "CSV, with headers", "JSON" }, AskUserQuestion.SplitAnswer(row.Questions![1], row.Answers![1].Answer).Labels);
        Assert.Null(row.RawText);
    }
}
