using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ClaudeCliProtocol;
using Xunit;

namespace ClaudeVisualChat.Tests;

public class QuestionAnswerTests
{
    private const string TwoQuestions =
        "{\"questions\":[" +
        "{\"question\":\"Which one?\",\"header\":\"Pick\",\"options\":[{\"label\":\"A\",\"description\":\"first\"},{\"label\":\"B\",\"description\":\"second\"}],\"multiSelect\":false}," +
        "{\"question\":\"Which more?\",\"header\":\"Extra\",\"options\":[{\"label\":\"X\"},{\"label\":\"Y\"}],\"multiSelect\":true}]}";

    private static JsonElement J(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static ChatConversation Asked(string tool = "AskUserQuestion", string input = TwoQuestions)
    {
        var c = new ChatConversation();
        c.Apply(new PermissionRequested("req-q", tool, null, null, "toolu_q", J(input), null));
        return c;
    }

    private static QuestionAnswer[] Both() =>
        new[] { new QuestionAnswer("Which one?", "B"), new QuestionAnswer("Which more?", "X, Y") };

    [Fact]
    public void A_question_request_has_its_questions()
    {
        var questions = Asked().CurrentPermission!.Questions!;

        Assert.Equal(new[] { "Which one?", "Which more?" }, questions.Select(q => q.Question));
        Assert.Equal(new[] { false, true }, questions.Select(q => q.MultiSelect));
        Assert.Equal(new[] { "A", "B" }, questions[0].Options.Select(o => o.Label));
        Assert.Null(Asked("Bash", "{\"command\":\"ls\"}").CurrentPermission!.Questions);
        Assert.Null(Asked("AskUserQuestion", "{}").CurrentPermission!.Questions);
    }

    [Fact]
    public void Answering_the_questions_raises_the_event_with_the_answers()
    {
        var c = Asked();
        var request = c.CurrentPermission!;
        var raised = new List<PermissionAnsweredEventArgs>();
        c.PermissionAnswered += (_, e) => raised.Add(e);

        c.AnswerQuestions(request, Both());

        var e = Assert.Single(raised);
        Assert.Same(request, e.Request);
        Assert.Equal(PermissionDecision.Allow, e.Decision);
        Assert.Null(e.Message);
        Assert.Equal(Both(), e.Answers);
        Assert.Empty(c.PendingPermissions);
    }

    public static TheoryData<string> Refused => new TheoryData<string>
    {
        "unknown-question", "empty", "blank", "same-question-twice", "does-not-cover", "no-answers", "bash", "no-questions",
        "lone-high-surrogate", "lone-low-surrogate", "too-long", "input-with-answers",
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Answers_that_do_not_fit_the_request_are_refused(string which)
    {
        var c = Asked();
        var answers = Both();
        switch (which)
        {
            case "unknown-question": answers = new[] { new QuestionAnswer("Which one?", "B"), new QuestionAnswer("Another?", "X") }; break;
            case "empty": answers[1] = new QuestionAnswer("Which more?", ""); break;
            case "blank": answers[1] = new QuestionAnswer("Which more?", " \t\n"); break;
            case "same-question-twice": answers = new[] { new QuestionAnswer("Which one?", "A"), new QuestionAnswer("Which one?", "B") }; break;
            case "does-not-cover": answers = new[] { new QuestionAnswer("Which one?", "B") }; break;
            case "no-answers": answers = Array.Empty<QuestionAnswer>(); break;
            case "bash": c = Asked("Bash", "{\"command\":\"ls\"}"); break;
            case "no-questions": c = Asked("AskUserQuestion", "{}"); break;
            case "lone-high-surrogate": answers[1] = new QuestionAnswer("Which more?", "cut \uD83D"); break;
            case "lone-low-surrogate": answers[1] = new QuestionAnswer("Which more?", "\uDE42 cut"); break;
            case "too-long": answers[1] = new QuestionAnswer("Which more?", new string('a', AskUserQuestion.MaxAnswersLength)); break;
            case "input-with-answers":
                c = Asked("AskUserQuestion", TwoQuestions.Substring(0, TwoQuestions.Length - 1) + ",\"answers\":{\"Which one?\":\"A\"}}");
                break;
        }
        var request = c.CurrentPermission!;
        var raised = 0;
        c.PermissionAnswered += (_, _) => raised++;

        Assert.Throws<ArgumentException>(() => c.AnswerQuestions(request, answers));

        Assert.Equal(0, raised);
        Assert.Same(request, Assert.Single(c.PendingPermissions));
    }

    [Fact]
    public void A_pair_in_an_answer_is_not_a_lone_surrogate()
    {
        var c = Asked();
        var request = c.CurrentPermission!;

        c.AnswerQuestions(request, new[] { new QuestionAnswer("Which one?", "A 🙂"), new QuestionAnswer("Which more?", "X") });

        Assert.Empty(c.PendingPermissions);
    }

    [Fact]
    public void A_request_with_answers_in_its_input_says_so()
    {
        var c = Asked("AskUserQuestion", TwoQuestions.Substring(0, TwoQuestions.Length - 1) + ",\"answers\":{}}");
        Assert.True(c.CurrentPermission!.InputHasAnswers);
        Assert.False(Asked().CurrentPermission!.InputHasAnswers);
        Assert.False(Asked("Bash", "{\"command\":\"ls\",\"answers\":{}}").CurrentPermission!.InputHasAnswers);
    }

    [Fact]
    public void Nulls_are_refused_as_nulls()
    {
        var c = Asked();
        var request = c.CurrentPermission!;

        Assert.Throws<ArgumentNullException>(() => c.AnswerQuestions(null!, Both()));
        Assert.Throws<ArgumentNullException>(() => c.AnswerQuestions(request, null!));
        Assert.Throws<ArgumentNullException>(() => c.AnswerQuestions(request, new QuestionAnswer?[] { null, null }!));
        Assert.Throws<ArgumentNullException>(() => c.AnswerQuestions(request, new[] { new QuestionAnswer(null!, "B"), new QuestionAnswer("Which more?", "X") }));
        Assert.Throws<ArgumentNullException>(() => c.AnswerQuestions(request, new[] { new QuestionAnswer("Which one?", null!), new QuestionAnswer("Which more?", "X") }));
        Assert.Same(request, Assert.Single(c.PendingPermissions));
    }

    [Fact]
    public void A_request_no_longer_queued_gets_no_answer()
    {
        var c = Asked();
        var request = c.CurrentPermission!;
        var raised = 0;
        c.PermissionAnswered += (_, _) => raised++;

        c.AnswerQuestions(request, Both());
        c.AnswerQuestions(request, Both());

        Assert.Equal(1, raised);
    }
}
