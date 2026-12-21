using System;
using System.Collections.Generic;
using ClaudeCliProtocol;
using Xunit;

namespace ClaudeVisualChat.Tests;

/// <summary>The draft of a question card: the choices, the typed text and the tab, until the answers go out.</summary>
public class QuestionDraftTests
{
    private const string Checks = "Which checks should run?";
    private const string Branch = "Which branch?";

    private static AskedQuestion Asked(string question, bool multi, params string[] labels)
    {
        var options = new List<QuestionOption>();
        foreach (var label in labels)
            options.Add(new QuestionOption(label, null, null));
        return new AskedQuestion(question, "Header", multi, options);
    }

    private static QuestionDraft Two() => new(new[]
    {
        Asked(Checks, true, "Lint", "Unit tests", "Build"),
        Asked(Branch, false, "main", "dev"),
    });

    [Fact]
    public void A_single_choice_keeps_one_label_and_other_replaces_it()
    {
        var draft = Two();

        draft.Choose(1, "main");
        draft.Choose(1, "dev");
        Assert.Equal(new[] { "dev" }, draft.Chosen(1));

        draft.ChooseOther(1);
        Assert.True(draft.OtherChosen(1));
        Assert.Empty(draft.Chosen(1));

        draft.Choose(1, "main");
        Assert.False(draft.OtherChosen(1));
        Assert.Equal(new[] { "main" }, draft.Chosen(1));
    }

    [Fact]
    public void A_multiple_choice_keeps_the_click_order_and_toggles()
    {
        var draft = Two();

        draft.Choose(0, "Lint");
        draft.Choose(0, "Unit tests");
        Assert.Equal("Lint, Unit tests", draft.Answer(0));

        draft.Choose(0, "Lint");
        Assert.Equal("Unit tests", draft.Answer(0));

        draft.ChooseOther(0);
        Assert.True(draft.OtherChosen(0));
        draft.ChooseOther(0);
        Assert.False(draft.OtherChosen(0));
    }

    [Fact]
    public void The_typed_text_is_kept_when_other_is_unchosen_and_chosen_again()
    {
        var draft = Two();

        draft.ChooseOther(1);
        draft.SetTyped(1, "my own");
        draft.Choose(1, "main");
        Assert.False(draft.OtherChosen(1));
        Assert.Equal("my own", draft.Typed(1));
        Assert.Equal("main", draft.Answer(1));

        draft.ChooseOther(1);
        Assert.Equal("my own", draft.Typed(1));
        Assert.Equal("my own", draft.Answer(1));
    }

    [Fact]
    public void Other_with_blank_text_is_no_answer()
    {
        var draft = Two();

        draft.ChooseOther(1);
        draft.SetTyped(1, "   ");
        Assert.False(draft.IsAnswered(1));

        draft.SetTyped(1, "  x ");
        Assert.True(draft.IsAnswered(1));
        Assert.Equal("  x ", draft.Answer(1));
    }

    [Fact]
    public void The_answer_joins_labels_then_the_typed_text()
    {
        var draft = Two();

        draft.Choose(0, "Lint");
        draft.Choose(0, "Unit tests");
        draft.ChooseOther(0);
        draft.SetTyped(0, "my own");

        Assert.Equal("Lint, Unit tests, my own", draft.Answer(0));
    }

    [Fact]
    public void Answers_come_in_question_order_once_all_are_answered()
    {
        var draft = Two();
        Assert.False(draft.AllAnswered);
        Assert.Throws<InvalidOperationException>(() => draft.Answers());

        draft.Choose(1, "dev");
        Assert.Throws<InvalidOperationException>(() => draft.Answers());

        draft.Choose(0, "Build");
        Assert.True(draft.AllAnswered);
        var answers = draft.Answers();
        Assert.Equal(2, answers.Count);
        Assert.Equal(new QuestionAnswer(Checks, "Build"), answers[0]);
        Assert.Equal(new QuestionAnswer(Branch, "dev"), answers[1]);
    }

    [Fact]
    public void The_typed_text_is_cut_at_4000()
    {
        var draft = Two();

        draft.SetTyped(1, new string('a', QuestionDraft.MaxTyped + 25));

        Assert.Equal(QuestionDraft.MaxTyped, draft.Typed(1).Length);
    }

    [Fact]
    public void Typed_line_ends_become_line_feeds()
    {
        var draft = Two();
        draft.ChooseOther(0);

        draft.SetTyped(0, "a\r\nb\rc\n");

        Assert.Equal("a\nb\nc\n", draft.Typed(0));
        Assert.DoesNotContain('\r', draft.Answer(0));
    }

    [Fact]
    public void The_4000_cut_counts_after_the_line_ends_are_joined()
    {
        var draft = Two();

        draft.SetTyped(1, new string('a', 3999) + "\r\n");

        Assert.Equal(new string('a', 3999) + "\n", draft.Typed(1));
        Assert.Equal(QuestionDraft.MaxTyped, draft.Typed(1).Length);
    }

    [Fact]
    public void The_typed_text_never_keeps_half_a_character()
    {
        var draft = Two();

        // A pair that the cut would split: it goes whole, so the text ends one character short.
        draft.SetTyped(1, new string('a', 3999) + "\U0001F600");
        Assert.Equal(new string('a', 3999), draft.Typed(1));

        // A lone high half at the end, and a lone low half in the middle.
        draft.SetTyped(1, "a\uD83D");
        Assert.Equal("a", draft.Typed(1));
        draft.SetTyped(1, "x\uDE00y");
        Assert.Equal("xy", draft.Typed(1));

        // A whole pair is left alone.
        draft.SetTyped(1, "a\U0001F600b");
        Assert.Equal("a\U0001F600b", draft.Typed(1));
    }

    [Fact]
    public void Current_stays_within_the_questions()
    {
        var draft = Two();
        Assert.Equal(0, draft.Current);
        Assert.False(draft.IsLast);

        draft.Current = 9;
        Assert.Equal(1, draft.Current);
        Assert.True(draft.IsLast);

        draft.Current = -3;
        Assert.Equal(0, draft.Current);
        Assert.True(draft.AnyMultiSelect);
    }

    [Fact]
    public void Changed_is_raised_by_each_change()
    {
        var draft = Two();
        var raised = 0;
        draft.Changed += () => raised++;

        draft.Choose(0, "Lint");
        Assert.Equal(1, raised);
        draft.ChooseOther(0);
        Assert.Equal(2, raised);
        draft.SetTyped(0, "x");
        Assert.Equal(3, raised);
        draft.Current = 1;
        Assert.Equal(4, raised);

        // Nothing changed: nothing raised.
        draft.SetTyped(0, "x");
        draft.Current = 1;
        Assert.Equal(4, raised);
    }
}
