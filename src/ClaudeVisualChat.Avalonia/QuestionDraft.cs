using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClaudeCliProtocol;

namespace ClaudeVisualChat;

/// <summary>
/// What the user has done on a question card so far: the options chosen, the text typed for "Other" and the tab on view. It lives
/// as long as the card does, so the choices survive a read-only view, a layout change or a window that leaves and comes back, and
/// it builds the answers that go to <see cref="ChatConversation.AnswerQuestions"/>. No screen here.
/// </summary>
internal sealed class QuestionDraft
{
    /// <summary>The most characters of free text kept for one question.</summary>
    internal const int MaxTyped = 4000;

    private readonly List<string>[] _chosen;
    private readonly bool[] _other;
    private readonly string[] _typed;
    private int _current;

    internal QuestionDraft(IReadOnlyList<AskedQuestion> questions)
    {
        Questions = questions ?? throw new ArgumentNullException(nameof(questions));
        _chosen = new List<string>[questions.Count];
        for (var i = 0; i < _chosen.Length; i++)
            _chosen[i] = new List<string>();
        _other = new bool[questions.Count];
        _typed = Enumerable.Repeat(string.Empty, questions.Count).ToArray();
    }

    /// <summary>Raised after any change of the choices, the typed text or the tab.</summary>
    internal event Action? Changed;

    internal IReadOnlyList<AskedQuestion> Questions { get; }

    /// <summary>The tab on view; kept between 0 and the last question.</summary>
    internal int Current
    {
        get => _current;
        set
        {
            var clamped = Math.Max(0, Math.Min(value, Questions.Count - 1));
            if (clamped == _current)
                return;
            _current = clamped;
            Changed?.Invoke();
        }
    }

    internal bool IsLast => Current == Questions.Count - 1;

    internal bool AnyMultiSelect => Questions.Any(q => q.MultiSelect);

    /// <summary>The labels chosen, in the order they were ticked.</summary>
    internal IReadOnlyList<string> Chosen(int question) => _chosen[question];

    internal bool OtherChosen(int question) => _other[question];

    /// <summary>The text typed for "Other"; it stays while the card lives, even when "Other" is unchosen.</summary>
    internal string Typed(int question) => _typed[question];

    /// <summary>A single choice swaps the label (and unchooses "Other"); a multiple one ticks or unticks it.</summary>
    internal void Choose(int question, string label)
    {
        var chosen = _chosen[question];
        if (Questions[question].MultiSelect)
        {
            if (!chosen.Remove(label))
                chosen.Add(label);
        }
        else
        {
            if (chosen.Count == 1 && chosen[0] == label && !_other[question])
                return;
            chosen.Clear();
            chosen.Add(label);
            _other[question] = false;
        }
        Changed?.Invoke();
    }

    /// <summary>A single choice chooses "Other" (and unchooses the label); a multiple one ticks or unticks it.</summary>
    internal void ChooseOther(int question)
    {
        if (Questions[question].MultiSelect)
        {
            _other[question] = !_other[question];
        }
        else
        {
            if (_other[question])
                return;
            _chosen[question].Clear();
            _other[question] = true;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Keeps the text as given, not trimmed, except that every line end becomes a single <c>\n</c> (<c>\r\n</c> and a lone <c>\r</c> too,
    /// so the answer never carries a <c>\r</c>), and that it is cut at <see cref="MaxTyped"/> (counted after the line ends are joined)
    /// and loses every half of a surrogate pair left alone (a text box's length limit or a broken paste can leave one, and the lib refuses it). A whole pair is never split.
    /// </summary>
    internal void SetTyped(int question, string text)
    {
        var normalized = Normalize(text ?? string.Empty);
        if (normalized == _typed[question])
            return;
        _typed[question] = normalized;
        Changed?.Invoke();
    }

    /// <summary>The answer to a question: the labels in the order chosen, then the typed text when "Other" is chosen.</summary>
    internal string Answer(int question) =>
        AskUserQuestion.JoinAnswer(_chosen[question], _other[question] ? _typed[question] : null);

    internal bool IsAnswered(int question) => !string.IsNullOrWhiteSpace(Answer(question));

    /// <summary>False with no questions: there is nothing to send.</summary>
    internal bool AllAnswered => Questions.Count > 0 && Enumerable.Range(0, Questions.Count).All(IsAnswered);

    /// <summary>The answers, in the order of the questions; throws when one is missing.</summary>
    internal IReadOnlyList<QuestionAnswer> Answers()
    {
        if (!AllAnswered)
            throw new InvalidOperationException("Not every question has an answer.");
        return Questions.Select((q, i) => new QuestionAnswer(q.Question, Answer(i))).ToList();
    }

    private static string Normalize(string text)
    {
        // Pairs are checked first, so the cut below can only split a whole pair, never leave a half behind.
        var kept = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                kept.Append('\n');
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
            }
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                kept.Append(c).Append(text[i + 1]);
                i++;
            }
            else if (!char.IsSurrogate(c))
            {
                kept.Append(c);
            }
        }

        var length = kept.Length;
        if (length > MaxTyped)
        {
            length = MaxTyped;
            if (char.IsHighSurrogate(kept[length - 1]))
                length--;
        }
        return kept.ToString(0, length);
    }
}
