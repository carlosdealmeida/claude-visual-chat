using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using ClaudeVisualChat.Controls;
using Xunit;
using ClaudeCliProtocol;
using PermissionRequested = ClaudeCliProtocol.PermissionRequested;

namespace ClaudeVisualChat.Tests.Ui;

/// <summary>The desktop's question card: the card an <c>AskUserQuestion</c> request gets in the frame, in the permission card's place.</summary>
public class QuestionCardTests
{
    private const string FirstQuestion = "Which database should the demo use?";
    private const string SecondQuestion = "Which checks should run on each commit?";

    /// <summary>One single choice, as the first question of the recording.</summary>
    private const string OneQuestion =
        "{\"questions\":[{\"question\":\"Which database should the demo use?\",\"header\":\"Database\",\"options\":[" +
        "{\"label\":\"PostgreSQL\",\"description\":\"Relational, with JSON\"},{\"label\":\"SQLite\",\"description\":\"One file, no server\"}]," +
        "\"multiSelect\":false}]}";

    private const string NoOptions =
        "{\"questions\":[{\"question\":\"What should the app be called?\",\"header\":\"Name\",\"options\":[],\"multiSelect\":false}]}";

    private const string LongHeader =
        "{\"questions\":[{\"question\":\"Which one?\",\"header\":\"A header much too long for the tab of a question card\"," +
        "\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}],\"multiSelect\":false}]}";

    /// <summary>Four questions whose headers are all cut at 120 px: their tabs need some 530 px.</summary>
    private const string FourLongHeaders =
        "{\"questions\":[" +
        "{\"question\":\"First?\",\"header\":\"The first of four long headers\",\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]}," +
        "{\"question\":\"Second?\",\"header\":\"The second of four long headers\",\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]}," +
        "{\"question\":\"Third?\",\"header\":\"The third of four long headers\",\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]}," +
        "{\"question\":\"Fourth?\",\"header\":\"The fourth of four long headers\",\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]}]}";

    /// <summary>Readable questions, but an input that already has its answers: the claude would not take others.</summary>
    private const string WithAnswers =
        "{\"questions\":[{\"question\":\"Which one?\",\"header\":\"Pick\",\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}],\"multiSelect\":false}]," +
        "\"answers\":{\"Which one?\":\"A\"}}";

    /// <summary>The input of the recording's request (question-answered): a single choice, then a multiple one.</summary>
    private static readonly string Recorded = RecordedInput();

    private static string RecordedInput()
    {
        var line = FixtureFiles.StreamLines("question-answered").First(l => l.Contains("\"can_use_tool\""));
        using var doc = JsonDocument.Parse(line);
        return doc.RootElement.GetProperty("request").GetProperty("input").GetRawText();
    }

    private static JsonElement J(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static PermissionRequested Asked(string id, string? input = null) =>
        new PermissionRequested(id, AskUserQuestion.ToolName, AskUserQuestion.ToolName, null, "tool-" + id, J(input ?? Recorded), null);

    private static readonly QuestionAnswer[] RecordedAnswers =
    {
        new QuestionAnswer(FirstQuestion, "PostgreSQL"),
        new QuestionAnswer(SecondQuestion, "Lint, Unit tests"),
    };

    private sealed class Opened
    {
        public Opened(ChatConversation conversation, IPromptClock? clock, double height, double width)
        {
            Conversation = conversation;
            conversation.PermissionAnswered += (_, e) => Answers.Add(e);
            View = new ClaudeChatView { Conversation = conversation };
            View.Prompt.Clock = clock ?? new SlowClock();
            Window = UiHelpers.Show(View, width, height);
            Prompt = UiHelpers.Prompt(View);
        }

        public ChatConversation Conversation { get; }
        public ClaudeChatView View { get; }
        public Window Window { get; }
        public PermissionPrompt Prompt { get; }
        public QuestionCard Card => Prompt.Questions;
        public List<PermissionAnsweredEventArgs> Answers { get; } = new List<PermissionAnsweredEventArgs>();

        public List<string> Texts => UiHelpers.Texts(Prompt);

        /// <summary>The tab on view.</summary>
        public int Tab => Card.Draft!.Current;

        /// <summary>The option rows on screen, "Other" last.</summary>
        public List<ToggleButton> Options => Prompt.GetVisualDescendants().OfType<ToggleButton>()
            .Where(t => t.Classes.Contains("ClaudeChatQuestionOption") && t.IsEffectivelyVisible).ToList();

        public ToggleButton Option(string label) => Options.Single(o => UiHelpers.Texts(o).Contains(label));

        public List<Button> Tabs => Prompt.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("ClaudeChatQuestionTab") && b.IsEffectivelyVisible).ToList();

        public Button TabOf(string header) => Tabs.Single(b => UiHelpers.Texts(b).Contains(header));

        public Button Submit => UiHelpers.ButtonWithText(Prompt, "Submit answers");

        public Button Next => UiHelpers.ButtonWithText(Prompt, "Next question");

        public Button Close => UiHelpers.ButtonWithText(Prompt, "Cancel");

        /// <summary>The fold button on screen: the card's own, in its bar of tabs (the frame's hides with a question).</summary>
        public Button Fold => Prompt.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Classes.Contains("ClaudeChatPermissionFold") && b.IsEffectivelyVisible);

        /// <summary>The field of "Other", while it is on screen.</summary>
        public TextBox? Field => Prompt.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(t => t.IsEffectivelyVisible);

        /// <summary>The block of the question and its options, which scrolls.</summary>
        public ScrollViewer Area => Prompt.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Classes.Contains("ClaudeChatQuestionArea"));
    }

    private static Opened Open(ChatConversation conversation, IPromptClock? clock = null, double height = UiHelpers.Height,
        double width = UiHelpers.Width) =>
        new Opened(conversation, clock, height, width);

    private static ISolidColorBrush Brush(Control view, string key) =>
        view.TryFindResource(key, out var value) && value is ISolidColorBrush brush ? brush : throw new System.InvalidOperationException(key);

    /// <summary>A Bash request, to queue behind a question.</summary>
    private static PermissionRequested Bash(string id, string command) =>
        new PermissionRequested(id, "Bash", "Bash", null, "tool-" + id, J(JsonSerializer.Serialize(new { command })), null);

    /// <summary>The button drawn over the middle of <paramref name="control"/>: the one a click there reaches.</summary>
    private static Button? ButtonAt(Window window, Control control)
    {
        UiHelpers.DrawFrames(); // what is under a point is found in the last frame drawn
        var middle = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        return (window.InputHitTest(middle) as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
    }

    // ---- the card ----

    [AvaloniaFact]
    public void A_question_request_shows_the_question_card_instead_of_the_permission_card()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        TestLog.Instance.Clear();
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        Assert.Empty(TestLog.Instance.Entries);                                        // no binding or property warnings

        Assert.True(ui.Prompt.ShowsQuestion);
        Assert.True(ui.Card.IsEffectivelyVisible);
        var texts = ui.Texts;
        foreach (var expected in new[]
                 {
                     "Database", "Checks", FirstQuestion, "PostgreSQL", "Relational, with JSON", "SQLite", "One file, no server", "MySQL",
                     "Relational, widely hosted", "Other", "1", "Next question", "Esc to cancel",
                 })
            Assert.Contains(expected, texts);
        Assert.DoesNotContain("Yes", texts);                                           // none of the permission card
        Assert.DoesNotContain("No", texts);
        Assert.DoesNotContain(SecondQuestion, texts);                                  // one question at a time
        Assert.Null(ui.Field);                                                         // and no field before "Other"
        Assert.Equal(new[] { "PostgreSQL", "SQLite", "MySQL", "Other" }, ui.Options.Select(o => UiHelpers.Texts(o)[0]));
        Assert.All(ui.Options, o => Assert.IsType<RadioButton>(o));                    // a single choice
        Assert.Equal("Collapse", AutomationProperties.GetName(ui.Fold));
        Assert.Equal("Cancel", AutomationProperties.GetName(ui.Close));

        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));
        Assert.Contains(SecondQuestion, ui.Texts);
        Assert.Equal(new[] { "Unit tests", "Lint", "Build", "Other" }, ui.Options.Select(o => UiHelpers.Texts(o)[0]));
        Assert.All(ui.Options, o => Assert.IsType<CheckBox>(o));                       // a multiple one
        Assert.Empty(ui.Answers);
        Assert.Empty(TestLog.Instance.Entries);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_single_question_still_has_its_tab()
    {
        var c = new ChatConversation();
        c.Apply(Asked("q1", OneQuestion));
        var ui = Open(c);

        var tab = Assert.Single(ui.Tabs);
        Assert.Contains("Database", UiHelpers.Texts(tab));
        Assert.Contains("current", tab.Classes);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Clicking_a_single_choice_that_is_not_the_last_advances_after_300_ms()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();

        UiHelpers.Click(ui.Window, ui.Option("SQLite"));                               // before the pause, a click still chooses
        Assert.Equal(new[] { "SQLite" }, ui.Card.Draft!.Chosen(0));
        Assert.True(ui.Option("SQLite").IsChecked);
        Assert.True(ui.Card.NeedsTicks);
        Assert.True(ui.Prompt.IsTicking);

        clock.Advance(299);
        ui.Prompt.Tick();
        Assert.Equal(0, ui.Tab);
        Assert.Contains(FirstQuestion, ui.Texts);

        clock.Advance(1);
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Assert.Equal(1, ui.Tab);
        Assert.Contains(SecondQuestion, ui.Texts);
        Assert.False(ui.Card.NeedsTicks);
        Assert.Empty(ui.Answers);                                                      // it never sends by itself

        UiHelpers.Click(ui.Window, ui.TabOf("Database"));                              // back, the choice is there
        Assert.True(ui.Option("SQLite").IsChecked);

        // after the pause the timer runs only for an advance: a click on a single choice starts it...
        clock.Advance(500);
        ui.Prompt.Tick();
        Assert.False(ui.Prompt.IsTicking);
        UiHelpers.Click(ui.Window, ui.Option("MySQL"));
        Assert.True(ui.Card.NeedsTicks);
        Assert.True(ui.Prompt.IsTicking);
        clock.Advance(300);
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Assert.Equal(1, ui.Tab);
        Assert.False(ui.Prompt.IsTicking);

        // ...and Enter on the chosen option goes on to the next question at once, as the button does
        UiHelpers.Click(ui.Window, ui.TabOf("Database"));
        ui.Option("MySQL").Focus(NavigationMethod.Tab);
        UiHelpers.Press(ui.Window, Key.Enter);                                         // the button is active: what it does, at once
        UiHelpers.Pump();
        Assert.False(ui.Card.NeedsTicks);
        Assert.Equal(1, ui.Tab);
        Assert.False(ui.Prompt.IsTicking);
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void An_advance_on_its_way_is_dropped_when_the_view_goes_read_only_or_leaves_the_window()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();

        void Stayed(string label, string when)
        {
            clock.Advance(300);                                                        // the advance would be due by now
            ui.Prompt.Tick();
            UiHelpers.Pump();
            Assert.Equal(0, ui.Tab);                                                   // the card is back on the tab it showed
            Assert.Contains(FirstQuestion, ui.Texts);
            Assert.True(ui.Option(label).IsChecked, when);                             // with the choice
            Assert.False(ui.Card.NeedsTicks, when);
        }

        UiHelpers.Click(ui.Window, ui.Option("SQLite"));                               // on its way...
        Assert.True(ui.Card.NeedsTicks);
        ui.View.IsReadOnly = true;                                                     // ...when the view goes read-only
        UiHelpers.Pump();
        clock.Advance(300);
        ui.Prompt.Tick();                                                              // the frame's timer runs on, the card hidden
        ui.View.IsReadOnly = false;
        UiHelpers.Pump();
        Stayed("SQLite", "after read-only");

        UiHelpers.Click(ui.Window, ui.Option("MySQL"));                                // on its way...
        Assert.True(ui.Card.NeedsTicks);
        ui.Window.Content = null;                                                      // ...when the view leaves the window
        UiHelpers.Pump();
        ui.Window.Content = ui.View;
        UiHelpers.Pump();
        Stayed("MySQL", "after leaving the window");
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Clicking_on_the_last_question_only_chooses()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();

        UiHelpers.Click(ui.Window, ui.Option("PostgreSQL"));                           // the only question is the last
        Assert.False(ui.Card.NeedsTicks);
        clock.Advance(1000);
        ui.Prompt.Tick();
        Assert.Equal(0, ui.Tab);
        Assert.True(ui.Option("PostgreSQL").IsChecked);
        UiHelpers.Click(ui.Window, ui.Option("SQLite"));                               // another choice takes its place
        Assert.False(ui.Option("PostgreSQL").IsChecked);
        Assert.Equal(new[] { "SQLite" }, ui.Card.Draft!.Chosen(0));
        Assert.Empty(ui.Answers);

        // nor does the recording's last question, a multiple one, move
        var other = new ChatConversation();
        var second = Open(other, clock);
        other.Apply(Asked("q2"));
        UiHelpers.Pump();
        UiHelpers.Click(second.Window, second.TabOf("Checks"));
        UiHelpers.Click(second.Window, second.Option("Lint"));
        clock.Advance(1000);
        second.Prompt.Tick();
        Assert.Equal(1, second.Tab);
        Assert.Equal(new[] { "Lint" }, second.Card.Draft!.Chosen(1));
        Assert.Empty(second.Answers);
        second.Window.Close();
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Choosing_other_opens_the_field_with_the_keyboard_and_does_not_advance()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();

        UiHelpers.Click(ui.Window, ui.Option("Other"));

        var field = ui.Field;
        Assert.NotNull(field);
        Assert.Same(field, UiHelpers.Focused(ui.Window));
        Assert.Equal("Type your answer…", field!.Watermark);
        Assert.True(field.AcceptsReturn);
        Assert.Equal(4000, field.MaxLength);
        Assert.Equal(120, field.MaxHeight);
        Assert.Contains("ClaudeChatField", field.Classes);
        var other = ui.Option("Other");
        Assert.True(other.IsChecked);
        Assert.True(field.TranslatePoint(default, ui.Prompt)!.Value.Y >= other.TranslatePoint(default, ui.Prompt)!.Value.Y + other.Bounds.Height);
        Assert.False(ui.Card.NeedsTicks);

        UiHelpers.Type(ui.Window, "CockroachDB");
        Assert.Equal("CockroachDB", ui.Card.Draft!.Typed(0));
        Assert.True(ui.Card.Draft.IsAnswered(0));
        clock.Advance(1000);
        ui.Prompt.Tick();
        Assert.Equal(0, ui.Tab);                                                       // "Other" does not advance
        Assert.Same(field, UiHelpers.Focused(ui.Window));
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_field_keeps_what_the_draft_keeps()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1", NoOptions));
        UiHelpers.Pump();
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        var field = ui.Field!;

        field.Text = "cut \uD83D";                                                    // half a pair left alone (a broken paste)

        Assert.Equal("cut ", ui.Card.Draft!.Typed(0));
        Assert.Equal("cut ", field.Text);                                              // written back, with the caret at the end
        Assert.Equal(4, field.CaretIndex);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Submit_waits_for_every_answer_and_the_pause()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        var submit = ui.Next;                                                          // the same button, which says "Submit answers" from the last question on
        Assert.False(submit.IsEnabled);                                                // nothing answered, and too soon
        Assert.Equal(0.5, submit.Opacity, 2);

        UiHelpers.Click(ui.Window, ui.Option("PostgreSQL"));
        clock.Advance(300);
        ui.Prompt.Tick();                                                              // on to "Checks"
        UiHelpers.Pump();
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "   ");                                              // blank text is no answer
        Assert.False(submit.IsEnabled);
        UiHelpers.Click(ui.Window, ui.Option("Lint"));
        Assert.True(ui.Card.Draft!.AllAnswered);
        Assert.False(submit.IsEnabled);                                                // every answer, but 300 ms after the card came
        UiHelpers.Click(ui.Window, submit);
        Assert.Empty(ui.Answers);

        clock.Advance(200);                                                            // 500 ms
        ui.Prompt.Tick();
        Assert.True(submit.IsEnabled);
        Assert.Equal(1, submit.Opacity, 2);
        UiHelpers.Click(ui.Window, ui.Option("Lint"));                                 // unticked: "Checks" has no answer again
        Assert.False(submit.IsEnabled);
        UiHelpers.Click(ui.Window, ui.Option("Lint"));
        Assert.True(submit.IsEnabled);

        UiHelpers.Click(ui.Window, submit);
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(PermissionDecision.Allow, answer.Decision);
        Assert.Equal(new[] { new QuestionAnswer(FirstQuestion, "PostgreSQL"), new QuestionAnswer(SecondQuestion, "Lint") }, answer.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Answers_too_long_for_the_claude_are_not_sent()
    {
        // eleven questions answered with 3,000 characters each: more than the claude takes in all (32,768)
        var questions = string.Join(",", Enumerable.Range(1, 11).Select(i =>
            "{\"question\":\"Question " + i + "?\",\"header\":\"Q" + i + "\",\"options\":[],\"multiSelect\":false}"));
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1", "{\"questions\":[" + questions + "]}"));
        UiHelpers.Pump();
        var draft = ui.Card.Draft!;
        for (var i = 0; i < 11; i++)
        {
            draft.ChooseOther(i);
            draft.SetTyped(i, new string('a', 3000));
        }
        UiHelpers.Pump();

        Assert.True(draft.AllAnswered);
        Assert.False(ui.Submit.IsEnabled);
        UiHelpers.Click(ui.Window, ui.Submit);
        Assert.Empty(ui.Answers);
        Assert.NotNull(c.CurrentPermission);

        draft.SetTyped(10, "short");                                                   // back under the limit
        UiHelpers.Pump();
        Assert.True(ui.Submit.IsEnabled);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Submit_sends_the_answers_in_question_order()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();

        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));                                // the second question first
        UiHelpers.Click(ui.Window, ui.Option("Lint"));                                 // and "Lint" before "Unit tests"
        UiHelpers.Click(ui.Window, ui.Option("Unit tests"));
        UiHelpers.Click(ui.Window, ui.TabOf("Database"));
        UiHelpers.Click(ui.Window, ui.Option("PostgreSQL"));
        UiHelpers.Click(ui.Window, ui.Submit);

        var answer = Assert.Single(ui.Answers);
        Assert.Equal("q1", answer.Request.RequestId);
        Assert.Equal(PermissionDecision.Allow, answer.Decision);
        Assert.Null(answer.Message);
        Assert.Equal(RecordedAnswers, answer.Answers);
        using var line = JsonDocument.Parse(ClaudeVisualChat.Protocol.StdinMessages.PermissionResponse(answer));
        var body = line.RootElement.GetProperty("response").GetProperty("response");
        Assert.Equal("allow", body.GetProperty("behavior").GetString());
        var answers = body.GetProperty("updatedInput").GetProperty("answers");
        Assert.Equal(new[] { FirstQuestion, SecondQuestion }, answers.EnumerateObject().Select(p => p.Name));
        Assert.Equal("PostgreSQL", answers.GetProperty(FirstQuestion).GetString());
        Assert.Equal("Lint, Unit tests", answers.GetProperty(SecondQuestion).GetString());
        Assert.False(ui.Prompt.IsEffectivelyVisible);                                  // nothing left to ask
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_x_declines_with_the_extension_sentence()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        var close = ui.Close;
        Assert.Equal("Cancel", ToolTip.GetTip(close));

        UiHelpers.Click(ui.Window, close);                                             // it just appeared under the pointer
        Assert.Empty(ui.Answers);
        Assert.True(ui.Prompt.ShowsQuestion);

        clock.Advance(500);
        ui.Prompt.Tick();
        UiHelpers.Click(ui.Window, close);
        var answer = Assert.Single(ui.Answers);
        Assert.Equal("q1", answer.Request.RequestId);
        Assert.Equal(PermissionDecision.Deny, answer.Decision);
        Assert.Equal(AskUserQuestion.DeclineMessage, answer.Message);
        Assert.Empty(answer.Answers);
        ui.Window.Close();
    }

    [AvaloniaTheory]
    [InlineData("{}")]                                                                 // no questions
    [InlineData("{\"questions\":[]}")]                                                 // an empty list
    [InlineData("{\"questions\":[{\"header\":\"Pick\",\"options\":[{\"label\":\"A\"}]}]}")] // a question without its text
    [InlineData("{\"questions\":[{\"question\":\"Which one?\",\"options\":[]},{\"question\":\"Which one?\",\"options\":[]}]}")] // the same twice
    [InlineData("{\"questions\":[{\"question\":\"Which one?\",\"options\":[{\"label\":\"A\"},{\"description\":\"No label\"}]}]}")] // an option without its label
    [InlineData("{\"questions\":[{\"question\":\"Which one?\",\"options\":[{\"label\":\"A\"},{\"label\":\"  \"}]}]}")] // and one whose label is blank
    [InlineData(WithAnswers)]                                                         // readable, but answered already
    public void A_request_without_readable_questions_says_so_and_only_declines(string input)
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", input));
        UiHelpers.Pump();

        Assert.True(ui.Prompt.ShowsQuestion);
        Assert.Contains("No questions provided", ui.Texts);
        Assert.Null(ui.Card.Draft);
        Assert.Empty(ui.Tabs);
        Assert.Empty(ui.Options);
        Assert.Null(ui.Field);
        var submit = ui.Submit;
        Assert.False(submit.IsEnabled);
        clock.Advance(500);
        ui.Prompt.Tick();
        Assert.False(submit.IsEnabled);                                                // nothing can be sent, ever
        UiHelpers.Click(ui.Window, submit);
        Assert.Empty(ui.Answers);

        UiHelpers.Click(ui.Window, ui.Close);
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(PermissionDecision.Deny, answer.Decision);
        Assert.Equal(AskUserQuestion.DeclineMessage, answer.Message);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_question_without_options_has_only_other()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1", NoOptions));
        UiHelpers.Pump();

        Assert.Contains("What should the app be called?", ui.Texts);
        var only = Assert.Single(ui.Options);
        Assert.Equal("Other", UiHelpers.Texts(only)[0]);
        UiHelpers.Click(ui.Window, only);
        UiHelpers.Type(ui.Window, "Kestrel");
        UiHelpers.Click(ui.Window, ui.Submit);

        var answer = Assert.Single(ui.Answers);
        Assert.Equal(new[] { new QuestionAnswer("What should the app be called?", "Kestrel") }, answer.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void An_answered_tab_is_muted_and_the_current_one_is_underlined()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        var database = ui.TabOf("Database");
        var checks = ui.TabOf("Checks");
        var accent = Brush(ui.View, "ClaudeChat.AccentFill").Color;
        var muted = Brush(ui.View, "ClaudeChat.ForegroundMuted").Color;

        Assert.Contains("current", database.Classes);
        Assert.DoesNotContain("answered", database.Classes);
        Assert.DoesNotContain("current", checks.Classes);
        Assert.Equal(2, database.BorderThickness.Bottom);                              // the underline, 2 px
        Assert.Equal(accent, ((ISolidColorBrush)database.BorderBrush!).Color);
        Assert.Equal(Colors.Transparent, ((ISolidColorBrush)checks.BorderBrush!).Color);
        Assert.Equal(FontWeight.Medium, database.FontWeight);

        UiHelpers.Click(ui.Window, ui.Option("PostgreSQL"));
        Assert.Contains("answered", database.Classes);
        Assert.Equal(muted, ((ISolidColorBrush)database.Foreground!).Color);
        Assert.Equal(FontWeight.Normal, database.FontWeight);

        UiHelpers.Click(ui.Window, checks);
        Assert.Contains("current", checks.Classes);
        Assert.DoesNotContain("current", database.Classes);
        Assert.Contains("answered", database.Classes);
        Assert.DoesNotContain("answered", checks.Classes);
        Assert.Equal(accent, ((ISolidColorBrush)checks.BorderBrush!).Color);
        Assert.Equal(FontWeight.Medium, checks.FontWeight);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_long_header_is_cut_at_120_px()
    {
        var c = new ChatConversation();
        c.Apply(Asked("q1", LongHeader));
        var ui = Open(c);
        UiHelpers.Pump();

        var label = Assert.Single(ui.Tabs).GetVisualDescendants().OfType<TextBlock>().Single();
        Assert.Equal("A header much too long for the tab of a question card", label.Text);
        Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
        Assert.Equal(TextWrapping.NoWrap, label.TextWrapping);
        Assert.Equal(120, label.MaxWidth);
        Assert.True(label.Bounds.Width <= 120, $"the label is {label.Bounds.Width} px");
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Folding_leaves_only_the_tabs_and_a_tab_unfolds_on_its_question()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        var fold = ui.Fold;
        var open = ui.Prompt.Bounds.Height;

        UiHelpers.Click(ui.Window, fold);

        Assert.True(ui.Prompt.IsFolded);
        Assert.Equal("Expand", AutomationProperties.GetName(fold));
        Assert.Contains("Database", ui.Texts);
        Assert.Contains("Checks", ui.Texts);
        foreach (var gone in new[] { FirstQuestion, "PostgreSQL", "Other", "Next question", "Esc to cancel" })
            Assert.DoesNotContain(gone, ui.Texts);
        Assert.Empty(ui.Options);
        Assert.True(ui.Prompt.Bounds.Height < open / 2);

        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));                                // a tab opens the card on its question
        Assert.False(ui.Prompt.IsFolded);
        Assert.Equal("Collapse", AutomationProperties.GetName(fold));
        Assert.Equal(1, ui.Tab);
        Assert.Contains(SecondQuestion, ui.Texts);
        Assert.Contains("Next question", ui.Texts);

        UiHelpers.Click(ui.Window, ui.TabOf("Database"));                              // and open, a tab only changes the question
        Assert.False(ui.Prompt.IsFolded);
        Assert.Equal(0, ui.Tab);
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    // ---- the bar: the order of Tab, a narrow pane, the queue behind the question ----

    [AvaloniaFact]
    public void Tab_goes_through_the_tabs_then_the_fold_button_the_x_and_the_options()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1"));
        c.Apply(Bash("r2", "ls"));                                                      // "+1 waiting" in the bar, which is no stop
        UiHelpers.Pump();
        ui.TabOf("Database").Focus(NavigationMethod.Tab);

        foreach (var (next, name) in new (Control, string)[]
                 {
                     (ui.TabOf("Checks"), "the second tab"), (ui.Fold, "the fold button"), (ui.Close, "the ×"),
                     (ui.Option("PostgreSQL"), "the first option"),
                 })
        {
            UiHelpers.Press(ui.Window, Key.Tab);
            var focused = UiHelpers.Focused(ui.Window) as Control;
            Assert.True(ReferenceEquals(next, focused),
                "Tab should reach " + name + ", not " + focused?.GetType().Name + " " + string.Join("/", focused == null ? new List<string>() : UiHelpers.Texts(focused)));
        }
        Assert.Contains("+1 waiting", ui.Texts);
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void In_a_narrow_pane_the_tabs_leave_the_fold_button_and_the_x_alone()
    {
        var c = new ChatConversation();
        var ui = Open(c, width: 420);
        c.Apply(Asked("q1", FourLongHeaders));
        UiHelpers.Pump();
        var fold = ui.Fold;
        var close = ui.Close;
        var last = ui.Tabs[^1];
        var lastEnd = last.TranslatePoint(new Point(last.Bounds.Width, 0), ui.Window)!.Value.X;
        var foldStart = fold.TranslatePoint(default, ui.Window)!.Value.X;
        Assert.True(lastEnd > foldStart, "the tabs fit the bar: this is no narrow pane");  // they need more than the bar leaves them

        Assert.Same(fold, ButtonAt(ui.Window, fold));                                  // drawn over by nothing
        Assert.Same(close, ButtonAt(ui.Window, close));
        UiHelpers.Click(ui.Window, close);                                             // after the pause (the slow clock): it declines
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(PermissionDecision.Deny, answer.Decision);
        Assert.Equal(AskUserQuestion.DeclineMessage, answer.Message);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_question_counts_the_requests_queued_behind_it()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1"));
        c.Apply(Bash("r2", "ls"));
        c.Apply(Bash("r3", "pwd"));
        UiHelpers.Pump();

        Assert.True(ui.Prompt.ShowsQuestion);
        Assert.Contains("+2 waiting", ui.Texts);                                       // as the permission card says it
        var more = ui.Card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "+2 waiting");
        Assert.True(more.IsEffectivelyVisible);
        Assert.Contains("ClaudeChatPermissionMore", more.Classes);                      // in its muted look
        Assert.False(more.Focusable);

        c.AppendLine("{\"type\":\"control_cancel_request\",\"request_id\":\"r3\"}");      // one withdrawn
        UiHelpers.Pump();
        Assert.Contains("+1 waiting", ui.Texts);
        Assert.DoesNotContain("+2 waiting", ui.Texts);

        c.AnswerPermission(c.PendingPermissions.Single(p => p.RequestId == "r2"), PermissionDecision.Allow, null); // one answered
        UiHelpers.Pump();
        Assert.Equal("q1", c.CurrentPermission!.RequestId);
        Assert.DoesNotContain(ui.Texts, t => t.EndsWith("waiting", System.StringComparison.Ordinal)); // none left behind it
        Assert.DoesNotContain(ui.Answers, a => a.Request.RequestId == "q1");
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_question_area_is_capped_by_the_view()
    {
        // max(4em, min(70% of the view - 8.5em, 40% of the view)), the em being the card's 14.3 px
        var c = new ChatConversation();
        c.Apply(Asked("q1"));
        var tall = Open(c, height: 1000);
        UiHelpers.Pump();
        Assert.Equal(1000, tall.View.Bounds.Height, 1);
        Assert.Equal(400, tall.Area.MaxHeight, 2);
        tall.Window.Close();

        var other = new ChatConversation();
        other.Apply(Asked("q2"));
        var low = Open(other, height: 300);
        UiHelpers.Pump();
        Assert.Equal(300, low.View.Bounds.Height, 1);
        Assert.Equal(88.45, low.Area.MaxHeight, 2);
        Assert.True(low.Area.Extent.Height > low.Area.Viewport.Height);                // the options scroll inside it
        low.Window.Close();
    }

    [AvaloniaFact]
    public void A_withdrawn_request_leaves_no_advance_behind()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        UiHelpers.Click(ui.Window, ui.Option("SQLite"));                               // the advance is on its way
        Assert.True(ui.Card.NeedsTicks);

        c.AppendLine("{\"type\":\"control_cancel_request\",\"request_id\":\"q1\"}");
        c.Apply(Asked("q2"));
        UiHelpers.Pump();
        Assert.Equal("q2", ui.Prompt.Request!.RequestId);

        clock.Advance(300);
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Assert.Equal(0, ui.Tab);
        Assert.Empty(ui.Card.Draft!.Chosen(0));
        Assert.False(ui.Card.NeedsTicks);
        Assert.Contains(FirstQuestion, ui.Texts);
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_next_queued_question_starts_fresh()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1"));
        c.Apply(Asked("q2"));
        UiHelpers.Pump();
        var first = ui.Card.Draft;

        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));
        UiHelpers.Click(ui.Window, ui.Option("Lint"));
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "Format");
        UiHelpers.Click(ui.Window, ui.TabOf("Database"));
        UiHelpers.Click(ui.Window, ui.Option("MySQL"));
        UiHelpers.Click(ui.Window, ui.Submit);
        var answer = Assert.Single(ui.Answers);
        Assert.Equal("q1", answer.Request.RequestId);
        Assert.Equal(new[] { new QuestionAnswer(FirstQuestion, "MySQL"), new QuestionAnswer(SecondQuestion, "Lint, Format") }, answer.Answers);
        UiHelpers.Pump();

        Assert.Equal("q2", ui.Prompt.Request!.RequestId);
        var draft = ui.Card.Draft!;
        Assert.NotSame(first, draft);
        Assert.Equal(0, draft.Current);
        Assert.Empty(draft.Chosen(0));
        Assert.Empty(draft.Chosen(1));
        Assert.False(draft.OtherChosen(1));
        Assert.Equal("", draft.Typed(1));
        Assert.All(ui.Options, o => Assert.False(o.IsChecked));
        Assert.Null(ui.Field);
        Assert.All(ui.Tabs, t => Assert.DoesNotContain("answered", t.Classes));
        Assert.False(ui.Next.IsEnabled);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_draft_survives_the_view_going_read_only_and_back()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));
        UiHelpers.Click(ui.Window, ui.Option("Build"));
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "Docs");
        var draft = ui.Card.Draft;

        void Kept(string when)
        {
            Assert.Same(draft, ui.Card.Draft);
            Assert.Equal(1, ui.Tab);
            Assert.Contains(SecondQuestion, ui.Texts);
            Assert.True(ui.Option("Build").IsChecked, when);
            Assert.True(ui.Option("Other").IsChecked, when);
            Assert.Equal("Docs", ui.Field?.Text);
        }

        ui.View.IsReadOnly = true;
        UiHelpers.Pump();
        Assert.False(ui.Prompt.IsEffectivelyVisible);
        ui.View.IsReadOnly = false;
        UiHelpers.Pump();
        Kept("after read-only");

        ui.Window.Content = null;                                                      // out of the window, and back
        UiHelpers.Pump();
        ui.Window.Content = ui.View;
        UiHelpers.Pump();
        Kept("after leaving the window");
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void While_typing_it_says_waiting_for_your_answer()
    {
        var now = new System.DateTimeOffset(2026, 12, 5, 10, 0, 0, System.TimeSpan.Zero);
        var c = new ChatConversation { Clock = () => now };
        var ui = Open(c);
        var input = UiHelpers.Input(ui.View);
        input.Focus();
        UiHelpers.Type(ui.Window, "half a thought");

        now = now.AddMilliseconds(500);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();

        Assert.Contains("Waiting for your answer…", UiHelpers.Texts(ui.View));
        Assert.DoesNotContain("Waiting for permission…", UiHelpers.Texts(ui.View));
        Assert.False(ui.Prompt.ShowsQuestion);
        Assert.False(ui.Card.IsEffectivelyVisible);
        Assert.True(input.IsFocused);

        now = now.AddMilliseconds(1000);                                               // 1.5 s after the typing
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Assert.True(ui.Prompt.ShowsQuestion);
        Assert.DoesNotContain("Waiting for your answer…", UiHelpers.Texts(ui.View));
        Assert.Contains(FirstQuestion, ui.Texts);
        Assert.True(input.IsFocused);                                                  // the keyboard stays with the typing
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_recorded_question_is_answered_with_the_mouse()
    {
        // the recording played up to the line that asks (its tool result would take the request away)
        var c = new ChatConversation();
        foreach (var line in FixtureFiles.StreamLines("question-answered"))
        {
            c.AppendLine(line);
            if (line.Contains("\"can_use_tool\"")) break;
        }
        var ui = Open(c);
        UiHelpers.Pump();

        UiHelpers.Click(ui.Window, ui.Option("PostgreSQL"));
        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));
        UiHelpers.Click(ui.Window, ui.Option("Lint"));
        UiHelpers.Click(ui.Window, ui.Option("Unit tests"));
        UiHelpers.Click(ui.Window, ui.Submit);

        var answer = Assert.Single(ui.Answers);
        Assert.Equal("77fde018-913a-467b-bbea-73675b40e7ab", answer.Request.RequestId);
        Assert.Equal(PermissionDecision.Allow, answer.Decision);
        Assert.Equal(RecordedAnswers, answer.Answers);
        ui.Window.Close();
    }

    // ---- the permission card's answers stay its own ----

    [AvaloniaFact]
    public void The_permission_card_keys_do_not_answer_a_question()
    {
        var clock = new ManualClock();                                                  // the clock stands still between the keys, so no advance of 300 ms comes due
        var c = new ChatConversation();
        c.Apply(new PermissionRequested("r1", "Bash", "Bash", null, "tool-r1", J("{\"command\":\"ls\"}"), null));
        c.Apply(Asked("q1"));
        var ui = Open(c, clock);
        UiHelpers.Pump();
        var yes = UiHelpers.ButtonWithText(ui.Prompt, "Yes");
        yes.Focus();
        c.AnswerPermission(c.CurrentPermission!, PermissionDecision.Deny, null);       // the question comes on screen
        UiHelpers.Pump();
        Assert.True(ui.Prompt.ShowsQuestion);
        Assert.Same(ui.Option("PostgreSQL"), UiHelpers.Focused(ui.Window));            // the keyboard leaves the hidden "Yes" for the card
        clock.Advance(500);                                                            // the pause after the card came is over
        ui.Prompt.Tick();
        ui.Answers.Clear();

        // the digits of the permission card answer nothing: here they choose the options they number, and none sends; Enter chooses the option it is on
        UiHelpers.Press(ui.Window, Key.D2);
        UiHelpers.Press(ui.Window, Key.D3);
        UiHelpers.Press(ui.Window, Key.D1);
        UiHelpers.Press(ui.Window, Key.Enter);
        Assert.Empty(ui.Answers);
        Assert.Equal(new[] { "PostgreSQL" }, ui.Card.Draft!.Chosen(0));
        Assert.Equal("q1", c.CurrentPermission!.RequestId);

        // and Esc declines the question as its × does, not with the permission card's "No"
        UiHelpers.Press(ui.Window, Key.Escape);
        var answer = Assert.Single(ui.Answers);
        Assert.Equal("q1", answer.Request.RequestId);
        Assert.Equal(PermissionDecision.Deny, answer.Decision);
        Assert.Equal(AskUserQuestion.DeclineMessage, answer.Message);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_cross_is_named_cancel()
    {
        var c = new ChatConversation();
        c.Apply(Asked("q1"));
        var ui = Open(c);
        UiHelpers.Pump();
        Assert.Equal("Cancel", AutomationProperties.GetName(ui.Close));
        Assert.Equal("Cancel", ToolTip.GetTip(ui.Close));

        var close = ui.Close;
        ui.View.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Equal("Cancelar", AutomationProperties.GetName(close));
        Assert.Contains("Próxima pergunta", ui.Texts);                                 // the button follows the language too
        Assert.Contains("Esc para cancelar", ui.Texts);
        ui.Window.Close();
    }
}
