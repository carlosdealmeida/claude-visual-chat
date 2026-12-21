using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ClaudeVisualChat.Controls;
using Xunit;
using ClaudeCliProtocol;
using PermissionRequested = ClaudeCliProtocol.PermissionRequested;

namespace ClaudeVisualChat.Tests.Ui;

/// <summary>
/// The question card's keyboard (the measurement's item 7): the keys of the options and of "Other"'s field, the guard that holds a
/// send from the keyboard while the user types, what a paste and a drop do, and what the screen reader hears.
/// </summary>
public class QuestionCardKeysTests
{
    private const string FirstQuestion = "Which database should the demo use?";
    private const string SecondQuestion = "Which checks should run on each commit?";
    private const string LanguageQuestion = "Which language should the docs use?";
    private const string NameQuestion = "What should the app be called?";

    /// <summary>One single choice, as the first question of the recording.</summary>
    private const string OneQuestion =
        "{\"questions\":[{\"question\":\"Which database should the demo use?\",\"header\":\"Database\",\"options\":[" +
        "{\"label\":\"PostgreSQL\",\"description\":\"Relational, with JSON\"},{\"label\":\"SQLite\",\"description\":\"One file, no server\"}]," +
        "\"multiSelect\":false}]}";

    /// <summary>Two single choices: no multiple choice, so the typing guard is on.</summary>
    private const string TwoSingle =
        "{\"questions\":[" +
        "{\"question\":\"Which database should the demo use?\",\"header\":\"Database\",\"options\":[{\"label\":\"PostgreSQL\"},{\"label\":\"SQLite\"}]," +
        "\"multiSelect\":false}," +
        "{\"question\":\"Which language should the docs use?\",\"header\":\"Language\",\"options\":[{\"label\":\"English\"},{\"label\":\"Portuguese\"}]," +
        "\"multiSelect\":false}]}";

    private const string NoOptions =
        "{\"questions\":[{\"question\":\"What should the app be called?\",\"header\":\"Name\",\"options\":[],\"multiSelect\":false}]}";

    /// <summary>The input of the recording's request (question-answered): a single choice, then a multiple one.</summary>
    private static readonly string Recorded = RecordedInput();

    private static readonly QuestionAnswer[] RecordedAnswers =
    {
        new QuestionAnswer(FirstQuestion, "PostgreSQL"),
        new QuestionAnswer(SecondQuestion, "Lint, Unit tests"),
    };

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

    /// <summary>A Bash request, to queue behind a question.</summary>
    private static PermissionRequested Bash(string id, string command) =>
        new PermissionRequested(id, "Bash", "Bash", null, "tool-" + id, J(JsonSerializer.Serialize(new { command })), null);

    private sealed class Opened
    {
        private readonly List<string> _said = new List<string>();

        public Opened(ChatConversation conversation, IPromptClock? clock)
        {
            Conversation = conversation;
            conversation.PermissionAnswered += (_, e) => Answers.Add(e);
            View = new ClaudeChatView { Conversation = conversation };
            View.Prompt.Clock = clock ?? new SlowClock();
            Window = UiHelpers.Show(View);
            Prompt = UiHelpers.Prompt(View);
            Announcer = View.GetVisualDescendants().OfType<LiveAnnouncer>().Single();
            // what the live region says, as it says it (its clock runs on its own)
            Announcer.PropertyChanged += (_, e) =>
            {
                if (e.Property == AutomationProperties.NameProperty && e.NewValue is string { Length: > 0 } said) _said.Add(said);
            };
        }

        public ChatConversation Conversation { get; }
        public ClaudeChatView View { get; }
        public Window Window { get; }
        public PermissionPrompt Prompt { get; }
        public LiveAnnouncer Announcer { get; }
        public QuestionCard Card => Prompt.Questions;
        public QuestionDraft Draft => Card.Draft!;
        public List<PermissionAnsweredEventArgs> Answers { get; } = new List<PermissionAnsweredEventArgs>();

        public List<string> Texts => UiHelpers.Texts(Prompt);

        /// <summary>What the screen reader heard, then what waits to be said.</summary>
        public List<string> Heard => _said.Concat(Announcer.Waiting).ToList();

        /// <summary>The tab on view.</summary>
        public int Tab => Draft.Current;

        /// <summary>The option rows on screen, "Other" last.</summary>
        public List<ToggleButton> Options => Prompt.GetVisualDescendants().OfType<ToggleButton>()
            .Where(t => t.Classes.Contains("ClaudeChatQuestionOption") && t.IsEffectivelyVisible).ToList();

        public ToggleButton Option(string label) => Options.Single(o => UiHelpers.Texts(o).Contains(label));

        public List<Button> Tabs => Prompt.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("ClaudeChatQuestionTab") && b.IsEffectivelyVisible).ToList();

        public Button TabOf(string header) => Tabs.Single(b => UiHelpers.Texts(b).Contains(header));

        public Button Submit => UiHelpers.ButtonWithText(Prompt, "Submit answers");

        public Button Next => UiHelpers.ButtonWithText(Prompt, "Next question");

        /// <summary>The card's fold button, in its bar of tabs.</summary>
        public Button Fold => Prompt.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Classes.Contains("ClaudeChatPermissionFold") && b.IsEffectivelyVisible);

        /// <summary>The field of "Other", while it is on screen.</summary>
        public TextBox? Field => Prompt.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(t => t.IsEffectivelyVisible);

        public IInputElement? Focused => UiHelpers.Focused(Window);

        public void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None) => UiHelpers.Press(Window, key, modifiers);
    }

    private static Opened Open(ChatConversation conversation, IPromptClock? clock = null) => new Opened(conversation, clock);

    /// <summary>The pause after the card came (500 ms) is over, and the frame's tick has armed the card.</summary>
    private static void PastThePause(Opened ui, ManualClock clock)
    {
        clock.Advance(500);
        ui.Prompt.Tick();
    }

    // ---- the arrows ----

    [AvaloniaFact]
    public void Arrows_up_and_down_go_round_the_options_and_other()
    {
        var c = new ChatConversation();
        var ui = Open(c, new ManualClock());
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        Assert.Same(ui.Option("PostgreSQL"), ui.Focused);                             // the keyboard starts on the first option

        foreach (var next in new[] { "SQLite", "MySQL", "Other", "PostgreSQL" })       // down, and round from "Other"
        {
            ui.Press(Key.Down);
            Assert.Same(ui.Option(next), ui.Focused);
        }
        foreach (var next in new[] { "Other", "MySQL" })                              // up, and round from the first
        {
            ui.Press(Key.Up);
            Assert.Same(ui.Option(next), ui.Focused);
        }
        Assert.Equal(0, ui.Tab);                                                       // they only move the keyboard
        Assert.Empty(ui.Draft.Chosen(0));
        Assert.False(ui.Draft.OtherChosen(0));

        // from the bar of tabs too: ↓ goes to the first option, ↑ to "Other"
        ui.TabOf("Database").Focus(NavigationMethod.Tab);
        ui.Press(Key.Down);
        Assert.Same(ui.Option("PostgreSQL"), ui.Focused);
        ui.Fold.Focus(NavigationMethod.Tab);
        ui.Press(Key.Up);
        Assert.Same(ui.Option("Other"), ui.Focused);

        // the check boxes of a multiple choice go round the same way
        ui.Press(Key.Right);
        Assert.Equal(1, ui.Tab);
        Assert.Same(ui.Option("Unit tests"), ui.Focused);
        ui.Press(Key.Up);
        Assert.Same(ui.Option("Other"), ui.Focused);
        ui.Press(Key.Down);
        Assert.Same(ui.Option("Unit tests"), ui.Focused);
        Assert.Empty(ui.Draft.Chosen(1));
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Arrows_left_and_right_change_question_without_going_round()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();

        ui.Press(Key.Left);                                                            // the first question: no going round to the last
        Assert.Equal(0, ui.Tab);
        Assert.Same(ui.Option("PostgreSQL"), ui.Focused);
        ui.Press(Key.Right);
        Assert.Equal(1, ui.Tab);
        Assert.Contains(SecondQuestion, ui.Texts);
        Assert.Same(ui.Option("Unit tests"), ui.Focused);                              // the keyboard on the new question's first option
        ui.Press(Key.Right);                                                           // the last: none after it
        Assert.Equal(1, ui.Tab);
        Assert.Same(ui.Option("Unit tests"), ui.Focused);
        ui.Press(Key.Left);
        Assert.Equal(0, ui.Tab);
        Assert.Same(ui.Option("PostgreSQL"), ui.Focused);

        // from a tab as from an option
        ui.TabOf("Database").Focus(NavigationMethod.Tab);
        ui.Press(Key.Right);
        Assert.Equal(1, ui.Tab);
        Assert.Same(ui.Option("Unit tests"), ui.Focused);

        // in "Other"'s field they move the caret
        ui.Press(Key.Left);
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "ab");
        var field = ui.Field!;
        ui.Press(Key.Left);
        Assert.Equal(0, ui.Tab);
        Assert.Same(field, ui.Focused);
        Assert.Equal(1, field.CaretIndex);
        ui.Press(Key.Right);
        Assert.Equal(0, ui.Tab);
        Assert.Equal(2, field.CaretIndex);

        // and on "Submit answers" they do nothing
        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));
        UiHelpers.Click(ui.Window, ui.Option("Lint"));
        PastThePause(ui, clock);
        ui.Submit.Focus(NavigationMethod.Tab);
        Assert.Same(ui.Submit, ui.Focused);
        foreach (var key in new[] { Key.Left, Key.Right, Key.Up, Key.Down })
        {
            ui.Press(key);
            Assert.Equal(1, ui.Tab);
            Assert.Same(ui.Submit, ui.Focused);
        }
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    // ---- Space and Enter on the options ----

    [AvaloniaFact]
    public void Space_and_enter_choose_and_enter_on_the_chosen_option_advances()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();

        ui.Press(Key.Enter);                                                           // too soon: Enter waits for the pause
        Assert.Empty(ui.Draft.Chosen(0));
        ui.Press(Key.Down);
        ui.Press(Key.Space);                                                           // Space chooses, before the pause too, as a click does
        Assert.Equal(new[] { "SQLite" }, ui.Draft.Chosen(0));
        Assert.True(ui.Option("SQLite").IsChecked);
        Assert.False(ui.Card.NeedsTicks);                                              // but stays: only a click moves on by itself

        PastThePause(ui, clock);
        ui.Press(Key.Down);
        ui.Press(Key.Enter);                                                           // Enter on an option not chosen chooses it
        Assert.Equal(new[] { "MySQL" }, ui.Draft.Chosen(0));
        Assert.False(ui.Card.NeedsTicks);
        Assert.Equal(0, ui.Tab);
        Assert.Same(ui.Option("MySQL"), ui.Focused);

        ui.Press(Key.Enter);                                                           // on the chosen one, with "Next question" active: on at once
        Assert.False(ui.Card.NeedsTicks);
        UiHelpers.Pump();
        Assert.Equal(1, ui.Tab);
        Assert.Contains(SecondQuestion, ui.Texts);
        Assert.Same(ui.Option("Unit tests"), ui.Focused);                              // the keyboard on its first option

        ui.Press(Key.Space);                                                           // a check box: Space ticks and unticks it
        Assert.Equal(new[] { "Unit tests" }, ui.Draft.Chosen(1));
        ui.Press(Key.Space);
        Assert.Empty(ui.Draft.Chosen(1));
        UiHelpers.KeyDown(ui.Window, Key.Space);                                       // held, once
        UiHelpers.KeyDown(ui.Window, Key.Space);
        UiHelpers.KeyUp(ui.Window, Key.Space);
        Assert.Equal(new[] { "Unit tests" }, ui.Draft.Chosen(1));
        Assert.Equal(new[] { "MySQL" }, ui.Draft.Chosen(0));
        Assert.Empty(ui.Answers);                                                      // nothing is sent along the way
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Enter_on_the_chosen_option_of_the_last_question_submits()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", TwoSingle));
        UiHelpers.Pump();
        PastThePause(ui, clock);

        ui.Press(Key.Right);                                                           // the last question first
        Assert.Same(ui.Option("English"), ui.Focused);
        ui.Press(Key.Enter);
        Assert.Equal(new[] { "English" }, ui.Draft.Chosen(1));
        Assert.False(ui.Card.NeedsTicks);                                              // the last question moves on to nothing
        ui.Press(Key.Enter);                                                           // chosen: it would send, but the database has no answer, so it moves on to it
        Assert.Empty(ui.Answers);
        Assert.Equal(0, ui.Tab);

        ui.Press(Key.Space);                                                           // PostgreSQL
        ui.Press(Key.Right);
        Assert.Same(ui.Option("English"), ui.Focused);                                 // back on its choice
        ui.Press(Key.Enter);

        var answer = Assert.Single(ui.Answers);
        Assert.Equal("q1", answer.Request.RequestId);
        Assert.Equal(PermissionDecision.Allow, answer.Decision);
        Assert.Equal(new[] { new QuestionAnswer(FirstQuestion, "PostgreSQL"), new QuestionAnswer(LanguageQuestion, "English") }, answer.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Enter_on_a_checked_box_unchecks_it_when_the_button_is_not_active_and_sends_nothing()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        ui.Press(Key.Space);                                                           // PostgreSQL
        ui.Press(Key.Right);
        ui.Press(Key.Space);                                                           // "Unit tests" ticked: every question answered
        ui.Press(Key.Space);                                                           // and unticked
        ui.Option("Other").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);                                                           // "Other" chosen, its field still blank: no answer
        Assert.True(ui.Draft.OtherChosen(1));
        Assert.False(ui.Submit.IsEnabled);

        ui.Option("Other").Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);                                                           // chosen, but the button cannot act: Enter unchooses it
        Assert.False(ui.Draft.OtherChosen(1));
        Assert.Empty(ui.Answers);
        Assert.Equal(1, ui.Tab);
        ui.Window.Close();
    }

    // ---- the digits ----

    /// <summary>A single choice of nine options (and "Other" after them).</summary>
    private const string NineOptions =
        "{\"questions\":[{\"question\":\"Which one of nine?\",\"header\":\"Nine\",\"options\":[" +
        "{\"label\":\"O1\"},{\"label\":\"O2\"},{\"label\":\"O3\"},{\"label\":\"O4\"},{\"label\":\"O5\"},{\"label\":\"O6\"},{\"label\":\"O7\"}," +
        "{\"label\":\"O8\"},{\"label\":\"O9\"}],\"multiSelect\":false}]}";

    /// <summary>The marks of the keys the card shows beside the options, as they read.</summary>
    private static List<TextBlock> KeyMarks(Opened ui) => ui.Prompt.GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.Classes.Contains("ClaudeChatQuestionKey")).ToList();

    /// <summary>The key of the number row that types "&amp;" on an AZERTY layout: no digit for its key, the first place for its physical key.</summary>
    private static void PressAzertyOne(Opened ui, RawInputModifiers modifiers = RawInputModifiers.None, string symbol = "&")
    {
        AzertyDown(ui, modifiers, symbol);
        ui.Window.KeyRelease(Key.None, modifiers, PhysicalKey.Digit1, symbol);
        UiHelpers.Pump();
    }

    private static void AzertyDown(Opened ui, RawInputModifiers modifiers = RawInputModifiers.None, string symbol = "&")
    {
        ui.Window.KeyPress(Key.None, modifiers, PhysicalKey.Digit1, symbol);
        UiHelpers.Pump();
    }

    [AvaloniaFact]
    public void Digits_choose_the_options_in_order_and_other_takes_the_next()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        var unhandled = UiHelpers.UnhandledKeys(ui.Window);
        PastThePause(ui, clock);

        ui.Press(Key.D2);
        Assert.Equal(new[] { "SQLite" }, ui.Draft.Chosen(0));
        Assert.Same(ui.Option("SQLite"), ui.Focused);                                  // the keyboard goes where the key chose
        ui.Press(Key.D1);
        Assert.Equal(new[] { "PostgreSQL" }, ui.Draft.Chosen(0));
        Assert.Same(ui.Option("PostgreSQL"), ui.Focused);
        ui.Press(Key.D3);                                                              // the option after the last is "Other"
        Assert.True(ui.Draft.OtherChosen(0));
        Assert.Same(ui.Field, ui.Focused);                                             // and its field takes the keyboard
        Assert.Empty(ui.Answers);                                                      // no digit sends
        Assert.Empty(unhandled);                                                       // each was taken: none types a character
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_digit_on_a_single_choice_that_is_not_the_last_moves_on()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", TwoSingle));
        UiHelpers.Pump();
        PastThePause(ui, clock);

        ui.Press(Key.D1);
        Assert.Equal(new[] { "PostgreSQL" }, ui.Draft.Chosen(0));
        Assert.True(ui.Card.NeedsTicks);                                               // as a click does: on to the next question
        Assert.Equal(0, ui.Tab);
        clock.Advance((int)QuestionCard.AdvanceTime.TotalMilliseconds);
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Assert.Equal(1, ui.Tab);
        Assert.Contains(LanguageQuestion, ui.Texts);
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_digit_unchecks_a_checked_box()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        ui.Press(Key.Right);                                                           // the multiple choice

        ui.Press(Key.D2);
        Assert.Equal(new[] { "Lint" }, ui.Draft.Chosen(1));
        Assert.True(ui.Option("Lint").IsChecked);
        ui.Press(Key.D2);
        Assert.Empty(ui.Draft.Chosen(1));
        Assert.False(ui.Option("Lint").IsChecked);
        Assert.False(ui.Card.NeedsTicks);                                              // a check box never moves on by itself
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_physical_key_chooses_on_azerty()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        var unhandled = UiHelpers.UnhandledKeys(ui.Window);
        PastThePause(ui, clock);

        PressAzertyOne(ui);                                                            // "&", on the first place of the number row

        Assert.Equal(new[] { "PostgreSQL" }, ui.Draft.Chosen(0));
        Assert.Empty(unhandled);
        Assert.Empty(ui.Answers);

        PressAzertyOne(ui, RawInputModifiers.Shift);                                   // Shift with a symbol that is no digit: nothing
        ui.Press(Key.Down);
        ui.Press(Key.Space);
        Assert.Equal(new[] { "SQLite" }, ui.Draft.Chosen(0));
        PressAzertyOne(ui, RawInputModifiers.Shift);
        Assert.Equal(new[] { "SQLite" }, ui.Draft.Chosen(0));
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Digits_with_modifiers_choose_nothing()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        PastThePause(ui, clock);

        foreach (var modifiers in new[]
                 {
                     RawInputModifiers.Control, RawInputModifiers.Control | RawInputModifiers.Alt, RawInputModifiers.Alt,
                     RawInputModifiers.Meta, RawInputModifiers.Shift | RawInputModifiers.Control,
                 })
        {
            ui.Press(Key.D1, modifiers);
            ui.Press(Key.D3, modifiers);
            PressAzertyOne(ui, modifiers, "1");                                        // even where the key types a digit
        }
        ui.Press(Key.D1, RawInputModifiers.Shift);                                     // Shift+1 of a QWERTY types "!": no choice
        ui.Press(Key.D3, RawInputModifiers.Shift);

        Assert.Empty(ui.Draft.Chosen(0));
        Assert.False(ui.Draft.OtherChosen(0));
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_numeric_keypad_chooses_too()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        PastThePause(ui, clock);

        ui.Press(Key.NumPad2);

        Assert.Equal(new[] { "SQLite" }, ui.Draft.Chosen(0));
        Assert.Same(ui.Option("SQLite"), ui.Focused);
        ui.Press(Key.NumPad1);
        Assert.Equal(new[] { "PostgreSQL" }, ui.Draft.Chosen(0));
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_digit_waits_for_the_pause_and_a_number_without_an_option_does_nothing()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        var unhandled = UiHelpers.UnhandledKeys(ui.Window);

        ui.Press(Key.D2);                                                              // too soon, as Enter is
        Assert.Empty(ui.Draft.Chosen(0));
        PastThePause(ui, clock);
        ui.Press(Key.D7);                                                              // two options and "Other": no seventh
        ui.Press(Key.D9);
        Assert.Empty(ui.Draft.Chosen(0));
        Assert.False(ui.Draft.OtherChosen(0));
        Assert.Empty(unhandled);                                                       // taken all the same
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Shift_with_a_digit_symbol_chooses_on_azerty()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        var unhandled = UiHelpers.UnhandledKeys(ui.Window);
        PastThePause(ui, clock);

        PressAzertyOne(ui, RawInputModifiers.Shift, "2");                              // Shift+é types "2" on an AZERTY: it is the second key
        Assert.Equal(new[] { "SQLite" }, ui.Draft.Chosen(0));
        Assert.Empty(unhandled);
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_held_physical_key_chooses_once()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        ui.Press(Key.Right);                                                           // the multiple choice

        AzertyDown(ui);                                                                // "&" held on the first check box
        Assert.Equal(new[] { "Unit tests" }, ui.Draft.Chosen(1));
        AzertyDown(ui);                                                                // the repeats: a toggle would untick it
        Assert.Equal(new[] { "Unit tests" }, ui.Draft.Chosen(1));
        AzertyDown(ui);
        Assert.Equal(new[] { "Unit tests" }, ui.Draft.Chosen(1));
        ui.Window.KeyRelease(Key.None, RawInputModifiers.None, PhysicalKey.Digit1, "&");
        UiHelpers.Pump();
        PressAzertyOne(ui);                                                            // pressed again: unticked
        Assert.Empty(ui.Draft.Chosen(1));
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void No_key_past_nine()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", NineOptions));
        UiHelpers.Pump();
        PastThePause(ui, clock);

        Assert.Equal("9", AutomationProperties.GetAcceleratorKey(ui.Option("O9")));
        Assert.Equal("1", AutomationProperties.GetAcceleratorKey(ui.Option("O1")));
        Assert.True(string.IsNullOrEmpty(AutomationProperties.GetAcceleratorKey(ui.Option("Other"))));   // it would be the tenth
        Assert.Equal(new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9" }, KeyMarks(ui).Select(t => t.Text));

        ui.Press(Key.D9);
        Assert.Equal(new[] { "O9" }, ui.Draft.Chosen(0));
        ui.Press(Key.D0);                                                              // no tenth key, and no zero
        Assert.Equal(new[] { "O9" }, ui.Draft.Chosen(0));
        Assert.False(ui.Draft.OtherChosen(0));
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void One_no_longer_submits()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        var unhandled = UiHelpers.UnhandledKeys(ui.Window);
        PastThePause(ui, clock);
        Assert.Null(AutomationProperties.GetAcceleratorKey(ui.Submit));
        Assert.DoesNotContain(UiHelpers.Texts(ui.Submit), t => t == "1");               // the button has no number any more

        ui.Press(Key.D1);                                                              // everything answered, and "1" marks the first option
        Assert.Equal(new[] { "PostgreSQL" }, ui.Draft.Chosen(0));
        Assert.True(ui.Draft.AllAnswered);
        Assert.Empty(ui.Answers);
        Assert.Empty(unhandled);

        UiHelpers.Click(ui.Window, ui.Option("Other"));
        var field = ui.Field!;
        ui.Press(Key.D1);                                                              // in the field it is text
        UiHelpers.Type(ui.Window, "1");                                                // (the character the key types)
        UiHelpers.KeyDown(ui.Window, Key.D2);                                          // and a digit held there repeats, as text does
        UiHelpers.KeyDown(ui.Window, Key.D2);
        UiHelpers.KeyUp(ui.Window, Key.D2);
        Assert.Equal(new[] { Key.D1, Key.D2, Key.D2 }, unhandled);
        Assert.Equal("1", field.Text);
        Assert.Same(field, ui.Focused);
        Assert.Empty(ui.Answers);

        ui.Press(Key.Tab, RawInputModifiers.Shift);                                    // back on "Other", out of the field
        Assert.Same(ui.Option("Other"), ui.Focused);
        clock.Advance(1500);                                                           // once the typing paused
        ui.Press(Key.D1);                                                              // still no send
        Assert.Empty(ui.Answers);
        Assert.Equal(new[] { "PostgreSQL" }, ui.Draft.Chosen(0));

        UiHelpers.Click(ui.Window, ui.Submit);                                         // the button sends, with the first option
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(new[] { new QuestionAnswer(FirstQuestion, "PostgreSQL") }, answer.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_key_marks_show_beside_the_labels_and_hide_in_other()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        PastThePause(ui, clock);

        // each option has its number beside the label; the keyboard is on the first option: they show
        Assert.Equal(new[] { "1", "2", "3" }, KeyMarks(ui).Select(t => t.Text));
        Assert.All(KeyMarks(ui), t => Assert.True(t.IsEffectivelyVisible));
        foreach (var label in new[] { "PostgreSQL", "SQLite", "Other" })
        {
            var texts = UiHelpers.Texts(ui.Option(label));
            Assert.Equal(label, texts[0]);
            Assert.Equal(label == "PostgreSQL" ? "1" : label == "SQLite" ? "2" : "3", texts[1]);
        }

        ui.Option("Other").Focus(NavigationMethod.Tab);                                // on the "Other" row: none
        UiHelpers.Pump();
        Assert.All(KeyMarks(ui), t => Assert.False(t.IsEffectivelyVisible));
        ui.Option("SQLite").Focus(NavigationMethod.Tab);                               // back on an option: they come back
        UiHelpers.Pump();
        Assert.All(KeyMarks(ui), t => Assert.True(t.IsEffectivelyVisible));

        ui.Press(Key.D3);                                                              // in the field: none
        Assert.Same(ui.Field, ui.Focused);
        UiHelpers.Pump();
        Assert.All(KeyMarks(ui), t => Assert.False(t.IsEffectivelyVisible));
        ui.Press(Key.Tab, RawInputModifiers.Shift);                                    // out of the field, on its row: still none
        UiHelpers.Pump();
        Assert.Same(ui.Option("Other"), ui.Focused);
        Assert.All(KeyMarks(ui), t => Assert.False(t.IsEffectivelyVisible));
        ui.Press(Key.Up);
        UiHelpers.Pump();
        Assert.All(KeyMarks(ui), t => Assert.True(t.IsEffectivelyVisible));

        UiHelpers.Input(ui.View).Focus();                                              // the card open and the keyboard elsewhere: none
        UiHelpers.Pump();
        Assert.All(KeyMarks(ui), t => Assert.False(t.IsEffectivelyVisible));
        ui.Window.Close();
    }

    // ---- Esc ----

    [AvaloniaFact]
    public void Esc_declines_but_not_in_the_field_not_folded_and_not_before_the_pause()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var stops = 0;
        c.StopRequested += (_, _) => stops++;
        var ui = Open(c, clock);
        FocusViewTests.SetBusy(c, true);                                               // the claude works: an Esc that reached the reply box would stop it
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        var unhandled = UiHelpers.UnhandledKeys(ui.Window);

        ui.Press(Key.Escape);                                                          // too soon: taken, and nothing declined
        Assert.Empty(ui.Answers);
        Assert.Empty(unhandled);

        PastThePause(ui, clock);
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "maybe");
        ui.Press(Key.Escape);                                                          // in the field: swallowed, the text stays
        Assert.Empty(ui.Answers);
        Assert.Empty(unhandled);
        Assert.Same(ui.Field, ui.Focused);
        Assert.Equal("maybe", ui.Field!.Text);

        UiHelpers.Click(ui.Window, ui.Fold);                                           // folded: Esc goes on to the page
        Assert.True(ui.Prompt.IsFolded);
        ui.Press(Key.Escape);
        Assert.Empty(ui.Answers);
        Assert.Equal(new[] { Key.Escape }, unhandled);

        UiHelpers.Click(ui.Window, ui.Fold);                                           // open again, the pause starts over
        Assert.False(ui.Prompt.IsFolded);
        ui.Press(Key.Escape);
        Assert.Empty(ui.Answers);
        PastThePause(ui, clock);
        ui.Press(Key.Escape);

        var answer = Assert.Single(ui.Answers);
        Assert.Equal("q1", answer.Request.RequestId);
        Assert.Equal(PermissionDecision.Deny, answer.Decision);
        Assert.Equal(AskUserQuestion.DeclineMessage, answer.Message);
        Assert.Equal(0, stops);
        ui.Window.Close();
    }

    // ---- "Other"'s field ----

    [AvaloniaFact]
    public void Enter_in_the_field_advances_when_answered_and_does_nothing_on_the_last()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        var field = ui.Field!;

        ui.Press(Key.Enter);                                                           // no answer yet: it stays, and says why
        Assert.Equal(0, ui.Tab);
        Assert.Same(field, ui.Focused);
        Assert.Equal("", field.Text ?? "");
        Assert.Contains("Answer needed before you continue", ui.Heard);

        UiHelpers.Type(ui.Window, "CockroachDB");
        ui.Press(Key.Enter);                                                           // answered: on to the next question, at once
        Assert.Equal(1, ui.Tab);
        Assert.Same(ui.Option("Unit tests"), ui.Focused);                              // the keyboard on its first option
        Assert.Equal("CockroachDB", ui.Draft.Typed(0));                                // no line break in the answer

        UiHelpers.Click(ui.Window, ui.Option("Other"));                                // the last question
        UiHelpers.Type(ui.Window, "Format");
        ui.Press(Key.Enter);                                                           // answered, but the last: nothing
        Assert.Equal(1, ui.Tab);
        Assert.Same(ui.Field, ui.Focused);
        Assert.Equal("Format", ui.Field!.Text);
        Assert.Empty(ui.Answers);                                                      // Enter in the field never sends
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Ctrl_enter_in_the_field_is_enter_and_keeps_the_text()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "CockroachDB");

        ui.Press(Key.Enter, RawInputModifiers.Control);                                // as Enter: on to the next question

        Assert.Equal(1, ui.Tab);
        Assert.Equal("CockroachDB", ui.Draft.Typed(0));                                // the text kept, with no line break
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "Format");
        ui.Press(Key.Enter, RawInputModifiers.Control);                                // on the last: nothing
        ui.Press(Key.Enter, RawInputModifiers.Meta);                                   // nor Cmd+Enter
        Assert.Equal(1, ui.Tab);
        Assert.Equal("Format", ui.Field!.Text);
        Assert.Empty(ui.Answers);                                                      // never a send

        UiHelpers.Click(ui.Window, ui.TabOf("Database"));                              // back: the text is there
        Assert.Equal("CockroachDB", ui.Field!.Text);
        ui.Field.Focus();
        ui.Press(Key.Enter, RawInputModifiers.Meta);                                   // Cmd+Enter moves on as Enter does
        Assert.Equal(1, ui.Tab);
        Assert.Equal("CockroachDB", ui.Draft.Typed(0));
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Shift_enter_breaks_the_line_and_the_field_stops_growing_at_120_px()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        c.Apply(Asked("q1", NoOptions));
        UiHelpers.Pump();
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        var field = ui.Field!;
        UiHelpers.Type(ui.Window, "one");
        UiHelpers.DrawFrames();
        var oneLine = field.Bounds.Height;

        ui.Press(Key.Enter, RawInputModifiers.Shift);
        UiHelpers.Type(ui.Window, "two");

        Assert.Equal("\n", field.NewLine);                                             // as a paste keeps it, on every platform
        Assert.Equal("one\ntwo", field.Text);
        Assert.Equal("one\ntwo", ui.Draft.Typed(0));
        Assert.Equal(0, ui.Tab);
        Assert.Empty(ui.Answers);
        UiHelpers.DrawFrames();
        Assert.True(field.Bounds.Height > oneLine, "two lines are higher than one");

        for (var i = 3; i <= 12; i++)
        {
            ui.Press(Key.Enter, RawInputModifiers.Shift);
            UiHelpers.Type(ui.Window, "line " + i);
        }
        UiHelpers.DrawFrames();
        Assert.Equal(120, field.Bounds.Height, 1);                                    // it stops growing...
        var scroller = field.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height);                // ...and scrolls
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    // ---- what is pasted ----

    [AvaloniaFact]
    public void The_typed_answer_keeps_its_line_breaks_and_stops_at_4000()
    {
        TopLevel? top = null;
        try
        {
            var c = new ChatConversation();
            var ui = Open(c);
            top = ui.Window;
            c.Apply(Asked("q1", NoOptions));
            c.Apply(Asked("q2", NoOptions));
            UiHelpers.Pump();
            UiHelpers.Click(ui.Window, ui.Option("Other"));
            var field = ui.Field!;

            // 4,001 characters with a line break, an accent and an emoji: one too many
            var start = "Café ☕ on the first line\nand the second ";
            var pasted = start + new string('x', 4001 - start.Length);
            Assert.Equal(4001, pasted.Length);
            ui.Window.Clipboard!.SetTextAsync(pasted).Wait();
            ui.Press(Key.V, RawInputModifiers.Control);
            UiHelpers.PumpUntil(() => (field.Text ?? "").Length > 0);

            var kept = pasted.Substring(0, 4000);
            Assert.Equal(kept, field.Text);
            Assert.Equal(kept, ui.Draft.Typed(0));
            UiHelpers.Click(ui.Window, ui.Submit);
            var answer = Assert.Single(ui.Answers);
            var sent = Assert.Single(answer.Answers);
            Assert.Equal(new QuestionAnswer(NameQuestion, kept), sent);                // the line break goes with it
            // the line to the claude is one line, in ASCII, and gives the text back as it was
            var line = ClaudeVisualChat.Protocol.StdinMessages.PermissionResponse(answer);
            Assert.DoesNotContain('\n', line);
            Assert.All(line, ch => Assert.True(ch < 128, "not ASCII: " + ch));
            using (var doc = JsonDocument.Parse(line))
            {
                var answers = doc.RootElement.GetProperty("response").GetProperty("response").GetProperty("updatedInput").GetProperty("answers");
                Assert.Equal(kept, answers.GetProperty(NameQuestion).GetString());
            }

            // a cut inside a pair: the half left alone is no answer, and the field shows what the draft keeps
            UiHelpers.Pump();
            Assert.Equal("q2", ui.Prompt.Request!.RequestId);
            UiHelpers.Click(ui.Window, ui.Option("Other"));
            field = ui.Field!;
            ui.Window.Clipboard!.SetTextAsync(new string('a', 3999) + "😀").Wait();
            ui.Press(Key.V, RawInputModifiers.Control);
            UiHelpers.PumpUntil(() => (field.Text ?? "").Length > 0);

            Assert.Equal(new string('a', 3999), ui.Draft.Typed(0));
            Assert.Equal(ui.Draft.Typed(0), field.Text);
            ui.Window.Close();
        }
        finally
        {
            try { top?.Clipboard?.ClearAsync().Wait(); } catch (Exception) { /* nothing left to clear */ }
        }
    }

    [AvaloniaFact]
    public void A_pasted_crlf_answer_reaches_the_claude_with_line_feeds_only()
    {
        TopLevel? top = null;
        try
        {
            var c = new ChatConversation();
            var ui = Open(c);
            top = ui.Window;
            c.Apply(Asked("q1", NoOptions));
            UiHelpers.Pump();
            UiHelpers.Click(ui.Window, ui.Option("Other"));
            var field = ui.Field!;

            ui.Window.Clipboard!.SetTextAsync("first\r\nsecond").Wait();
            ui.Press(Key.V, RawInputModifiers.Control);
            UiHelpers.PumpUntil(() => (field.Text ?? "").Length > 0);

            Assert.Equal("first\nsecond", field.Text);
            Assert.Equal("first\nsecond", ui.Draft.Typed(0));
            UiHelpers.Click(ui.Window, ui.Submit);
            var answer = Assert.Single(ui.Answers);
            var sent = Assert.Single(answer.Answers);
            Assert.Equal(new QuestionAnswer(NameQuestion, "first\nsecond"), sent);
            var line = ClaudeVisualChat.Protocol.StdinMessages.PermissionResponse(answer);
            Assert.DoesNotContain('\r', line);
            Assert.DoesNotContain('\n', line);
            Assert.Contains("first\\nsecond", line);
            ui.Window.Close();
        }
        finally
        {
            try { top?.Clipboard?.ClearAsync().Wait(); } catch (Exception) { /* nothing left to clear */ }
        }
    }

    [AvaloniaFact]
    public void Paste_outside_the_field_does_nothing()
    {
        TopLevel? top = null;
        try
        {
            var c = new ChatConversation();
            var ui = Open(c, new ManualClock());
            top = ui.Window;
            c.Apply(Asked("q1", OneQuestion));
            UiHelpers.Pump();
            UiHelpers.Click(ui.Window, ui.Option("Other"));
            UiHelpers.Type(ui.Window, "typed");
            ui.Window.Clipboard!.SetTextAsync("pasted").Wait();

            ui.Option("SQLite").Focus(NavigationMethod.Tab);                           // the keyboard on an option
            ui.Press(Key.V, RawInputModifiers.Control);
            ui.Option("Other").Focus(NavigationMethod.Tab);                            // and on "Other", whose field is open
            ui.Press(Key.V, RawInputModifiers.Control);
            UiHelpers.Settle();

            Assert.Equal("typed", ui.Field!.Text);
            Assert.Equal("typed", ui.Draft.Typed(0));
            Assert.Equal("", UiHelpers.Input(ui.View).Text ?? "");                     // nor in the reply box
            Assert.Empty(c.Attachments);
            Assert.Empty(ui.Answers);
            ui.Window.Close();
        }
        finally
        {
            try { top?.Clipboard?.ClearAsync().Wait(); } catch (Exception) { /* nothing left to clear */ }
        }
    }

    // ---- a key held down ----

    [AvaloniaFact]
    public void A_held_key_answers_once()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        c.Apply(Asked("q1"));
        c.Apply(Bash("r2", "ls"));
        c.Apply(Asked("q3", OneQuestion));
        c.Apply(Bash("r4", "pwd"));
        c.Apply(Asked("q5", OneQuestion));
        c.Apply(Bash("r6", "id"));
        var ui = Open(c, clock);
        UiHelpers.Pump();

        // a digit held on a check box ticks it once; pressed again it unticks it
        PastThePause(ui, clock);
        ui.Press(Key.Right);                                                           // the multiple choice
        UiHelpers.KeyDown(ui.Window, Key.D2);
        Assert.Equal(new[] { "Lint" }, ui.Draft.Chosen(1));
        UiHelpers.KeyDown(ui.Window, Key.D2);                                          // held: the keyboard repeats it
        Assert.Equal(new[] { "Lint" }, ui.Draft.Chosen(1));                            // a repeat that toggled would have unticked it
        UiHelpers.KeyDown(ui.Window, Key.D2);
        Assert.Equal(new[] { "Lint" }, ui.Draft.Chosen(1));
        UiHelpers.KeyUp(ui.Window, Key.D2);
        UiHelpers.Press(ui.Window, Key.D2);                                            // pressed again: unticked
        Assert.Empty(ui.Draft.Chosen(1));
        ui.Press(Key.Escape);                                                          // the question is declined
        Assert.Equal("q1", Assert.Single(ui.Answers).Request.RequestId);

        // the permission card's "1" held answers once, and its repeat does not choose on the question that comes next
        PastThePause(ui, clock);
        Assert.Equal("r2", ui.Prompt.Request!.RequestId);
        UiHelpers.KeyDown(ui.Window, Key.D1);
        Assert.Equal("r2", ui.Answers[1].Request.RequestId);
        PastThePause(ui, clock);
        Assert.Equal("q3", ui.Prompt.Request!.RequestId);
        UiHelpers.KeyDown(ui.Window, Key.D1);                                          // held: the keyboard repeats it
        UiHelpers.KeyDown(ui.Window, Key.D1);
        Assert.Equal(2, ui.Answers.Count);
        Assert.Empty(ui.Draft.Chosen(0));
        UiHelpers.KeyUp(ui.Window, Key.D1);
        UiHelpers.Press(ui.Window, Key.D1);                                            // pressed again: it chooses
        Assert.Equal(new[] { "PostgreSQL" }, ui.Draft.Chosen(0));

        // Enter on the chosen option of the last question, the same way
        PastThePause(ui, clock);
        Assert.Equal("q3", ui.Prompt.Request!.RequestId);
        ui.Press(Key.Space);
        UiHelpers.KeyDown(ui.Window, Key.Enter);
        Assert.Equal("q3", ui.Answers[2].Request.RequestId);
        Assert.Equal(PermissionDecision.Allow, ui.Answers[2].Decision);
        PastThePause(ui, clock);
        UiHelpers.KeyDown(ui.Window, Key.Enter);
        Assert.Equal(3, ui.Answers.Count);
        UiHelpers.KeyUp(ui.Window, Key.Enter);
        UiHelpers.Press(ui.Window, Key.Enter);
        Assert.Equal("r4", ui.Answers[3].Request.RequestId);

        // and Esc, which declines once
        PastThePause(ui, clock);
        Assert.Equal("q5", ui.Prompt.Request!.RequestId);
        UiHelpers.KeyDown(ui.Window, Key.Escape);
        Assert.Equal("q5", ui.Answers[4].Request.RequestId);
        Assert.Equal(AskUserQuestion.DeclineMessage, ui.Answers[4].Message);
        PastThePause(ui, clock);
        UiHelpers.KeyDown(ui.Window, Key.Escape);
        Assert.Equal(5, ui.Answers.Count);
        UiHelpers.KeyUp(ui.Window, Key.Escape);
        UiHelpers.Press(ui.Window, Key.Escape);
        Assert.Equal("r6", ui.Answers[5].Request.RequestId);
        Assert.Equal(PermissionDecision.Deny, ui.Answers[5].Decision);
        ui.Window.Close();
    }

    // ---- the typing guard ----

    [AvaloniaFact]
    public void Keyboard_submit_waits_for_the_typing_to_pause()
    {
        var now = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock();
        var c = new ChatConversation { Clock = () => now };
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        ui.Press(Key.Space);                                                           // PostgreSQL: every question answered
        var input = UiHelpers.Input(ui.View);

        // typed in the reply box half a second ago
        input.Focus();
        UiHelpers.Type(ui.Window, "half a thought");
        now = now.AddMilliseconds(500);
        ui.Option("PostgreSQL").Focus(NavigationMethod.Tab);

        ui.Press(Key.D1);                                                              // "1" chooses and never sends,
        ui.Press(Key.Enter);                                                           // Enter on the chosen option of the last question
        ui.Submit.Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);                                                           // and Enter on the button: all held
        ui.Press(Key.Space);                                                           // (and Space on it, a click of the keyboard)
        Assert.Empty(ui.Answers);
        Assert.Contains("Pause typing, then answer", ui.Texts);                        // the hint says why
        Assert.DoesNotContain("Esc to cancel", ui.Texts);
        Assert.Contains("Pause typing, then answer", ui.Heard);                        // and so does the screen reader
        Assert.True(ui.Prompt.IsTicking);                                              // until the typing pauses

        UiHelpers.Click(ui.Window, ui.Submit);                                         // a click is never held
        Assert.Equal("q1", Assert.Single(ui.Answers).Request.RequestId);

        // typed in "Other"'s field
        input.Clear();
        c.Apply(Asked("q2", OneQuestion));
        UiHelpers.Pump();
        Assert.Contains("Esc to cancel", ui.Texts);                                    // a new request has the hint as it was
        PastThePause(ui, clock);
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "CockroachDB");
        ui.Press(Key.Tab);                                                             // on to the button
        Assert.Same(ui.Submit, ui.Focused);
        clock.Advance(1000);
        ui.Press(Key.Enter);                                                           // 1 s after the typing: held
        Assert.Single(ui.Answers);
        Assert.Contains("Pause typing, then answer", ui.Texts);

        clock.Advance(500);                                                            // 1.5 s: the hint comes back with the next tick
        ui.Prompt.Tick();
        Assert.Contains("Enter to submit · Esc to cancel", ui.Texts);                  // the button has the keyboard
        Assert.False(ui.Prompt.IsTicking);
        ui.Press(Key.Enter);
        Assert.Equal("q2", ui.Answers[1].Request.RequestId);
        Assert.Equal(new[] { new QuestionAnswer(FirstQuestion, "CockroachDB") }, ui.Answers[1].Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_typing_guard_is_off_with_a_multiple_choice_question()
    {
        var now = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock();
        var c = new ChatConversation { Clock = () => now };
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));                                                          // the recording's: "Checks" is a multiple choice
        UiHelpers.Pump();
        PastThePause(ui, clock);
        ui.Press(Key.Space);                                                           // PostgreSQL
        ui.Press(Key.Right);
        ui.Press(Key.Down);
        ui.Press(Key.Space);                                                           // Lint
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "Format");                                           // typed in the field just now
        var input = UiHelpers.Input(ui.View);
        input.Focus();
        UiHelpers.Type(ui.Window, "half a thought");                                   // and in the reply box
        ui.Submit.Focus(NavigationMethod.Tab);

        ui.Press(Key.Enter);

        var answer = Assert.Single(ui.Answers);
        Assert.Equal(new[] { new QuestionAnswer(FirstQuestion, "PostgreSQL"), new QuestionAnswer(SecondQuestion, "Lint, Format") }, answer.Answers);
        Assert.DoesNotContain("Pause typing, then answer", ui.Heard);
        ui.Window.Close();
    }

    // ---- where the keyboard goes ----

    [AvaloniaFact]
    public void Going_back_to_an_answered_question_puts_the_keyboard_on_its_choice()
    {
        var c = new ChatConversation();
        var ui = Open(c, new ManualClock());
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        ui.Press(Key.Down);
        ui.Press(Key.Down);
        ui.Press(Key.Space);                                                           // MySQL
        ui.Press(Key.Right);
        Assert.Same(ui.Option("Unit tests"), ui.Focused);                              // nothing chosen there: the first
        ui.Press(Key.Down);
        ui.Press(Key.Down);
        ui.Press(Key.Space);                                                           // Build
        ui.Press(Key.Up);                                                              // the keyboard elsewhere

        ui.Press(Key.Left);
        Assert.Equal(0, ui.Tab);
        Assert.Same(ui.Option("MySQL"), ui.Focused);                                   // back on its choice
        ui.Press(Key.Right);
        Assert.Same(ui.Option("Build"), ui.Focused);

        UiHelpers.Click(ui.Window, ui.TabOf("Database"));                              // through its tab, the same
        Assert.Same(ui.Option("MySQL"), ui.Focused);

        // and when the question comes back on screen (the view out of read-only), on its choice too
        ui.View.IsReadOnly = true;
        UiHelpers.Pump();
        ui.View.IsReadOnly = false;
        UiHelpers.Pump();
        Assert.Same(ui.Option("MySQL"), ui.Focused);
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_card_hidden_while_the_frame_waits_for_the_typing_takes_no_key()
    {
        var now = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock();
        var c = new ChatConversation { Clock = () => now };
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        c.Apply(Asked("q2"));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        UiHelpers.Input(ui.View).Focus();
        UiHelpers.Type(ui.Window, "half a thought");                                   // typing in the reply box...
        var close = UiHelpers.ButtonWithText(ui.Prompt, "Cancel");
        close.Focus(NavigationMethod.Tab);                                             // ...and the keyboard on the card's ×
        c.AnswerPermission(c.CurrentPermission!, PermissionDecision.Deny, AskUserQuestion.DeclineMessage);
        UiHelpers.Pump();
        Assert.Equal("q2", ui.Prompt.Request!.RequestId);                              // the next question waits for the typing
        Assert.False(ui.Prompt.ShowsQuestion);
        Assert.False(ui.Card.IsEffectivelyVisible);
        Assert.Same(close, ui.Focused);                                                // Avalonia leaves the keyboard on it, hidden

        foreach (var key in new[] { Key.Right, Key.Down, Key.D1, Key.Enter, Key.Escape })
            ui.Press(key);                                                             // on the hidden ×: nothing moves, nothing answers

        Assert.Equal(0, ui.Tab);
        Assert.Empty(ui.Draft.Chosen(0));
        Assert.Single(ui.Answers);                                                     // the first question's only
        now = now.AddMilliseconds(1500);                                               // the typing paused: the card comes
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Assert.True(ui.Prompt.ShowsQuestion);
        Assert.Equal(0, ui.Tab);
        Assert.Same(ui.Option("PostgreSQL"), ui.Focused);                              // and the keyboard with it
        ui.Window.Close();
    }

    // ---- what the screen reader reads ----

    [AvaloniaFact]
    public void The_options_are_read_as_radio_buttons_or_check_boxes_with_their_state()
    {
        var c = new ChatConversation();
        var ui = Open(c, new ManualClock());                                           // no advance comes on its own
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        UiHelpers.Click(ui.Window, ui.Option("SQLite"));

        foreach (var (label, chosen) in new[] { ("PostgreSQL", false), ("SQLite", true), ("MySQL", false), ("Other", false) })
        {
            var peer = ControlAutomationPeer.CreatePeerForElement(ui.Option(label));
            Assert.Equal(AutomationControlType.RadioButton, peer.GetAutomationControlType());
            Assert.Equal(label, peer.GetName());
            Assert.Equal(chosen ? ToggleState.On : ToggleState.Off, Assert.IsAssignableFrom<IToggleProvider>(peer).ToggleState);
            Assert.Equal(chosen, Assert.IsAssignableFrom<ISelectionItemProvider>(peer).IsSelected);
        }

        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));
        UiHelpers.Click(ui.Window, ui.Option("Lint"));
        foreach (var (label, chosen) in new[] { ("Unit tests", false), ("Lint", true), ("Build", false), ("Other", false) })
        {
            var peer = ControlAutomationPeer.CreatePeerForElement(ui.Option(label));
            Assert.Equal(AutomationControlType.CheckBox, peer.GetAutomationControlType());
            Assert.Equal(label, peer.GetName());
            Assert.Equal(chosen ? ToggleState.On : ToggleState.Off, Assert.IsAssignableFrom<IToggleProvider>(peer).ToggleState);
        }
        ui.Window.Close();
    }

    /// <summary>The automation peer of an option row, as a screen reader reaches it.</summary>
    private static AutomationPeer PeerOf(ToggleButton row) => ControlAutomationPeer.CreatePeerForElement(row);

    [AvaloniaFact]
    public void A_single_choice_made_through_the_screen_reader_is_the_answer_sent()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        UiHelpers.Click(ui.Window, ui.Option("PostgreSQL"));                           // A by the mouse...

        Assert.IsAssignableFrom<ISelectionItemProvider>(PeerOf(ui.Option("SQLite"))).Select(); // ...then B by the screen reader

        Assert.Equal(new[] { "SQLite" }, ui.Draft.Chosen(0));
        Assert.True(ui.Option("SQLite").IsChecked);
        Assert.False(ui.Option("PostgreSQL").IsChecked);
        PastThePause(ui, clock);
        UiHelpers.Click(ui.Window, ui.Submit);
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(new[] { new QuestionAnswer(FirstQuestion, "SQLite") }, answer.Answers);

        // with nothing chosen yet, "Other" checked through the screen reader is chosen in the draft
        c.Apply(Asked("q2", OneQuestion));
        UiHelpers.Pump();
        Assert.Equal("q2", ui.Prompt.Request!.RequestId);
        Assert.IsAssignableFrom<ISelectionItemProvider>(PeerOf(ui.Option("Other"))).Select();
        Assert.True(ui.Draft.OtherChosen(0));
        Assert.Empty(ui.Draft.Chosen(0));
        Assert.NotNull(ui.Field);
        Assert.IsAssignableFrom<IToggleProvider>(PeerOf(ui.Option("PostgreSQL"))).Toggle();
        Assert.Equal(new[] { "PostgreSQL" }, ui.Draft.Chosen(0));
        Assert.False(ui.Draft.OtherChosen(0));
        Assert.False(ui.Option("Other").IsChecked);
        clock.Advance(1000);
        ui.Prompt.Tick();
        Assert.Equal(0, ui.Tab);                                                       // the only question: nothing to move on to
        Assert.True(ui.Submit.IsEnabled);                                              // the button follows what the reader checked
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_multiple_choice_toggled_through_the_screen_reader_is_in_the_draft_in_its_order()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));

        Assert.IsAssignableFrom<IToggleProvider>(PeerOf(ui.Option("Build"))).Toggle();
        Assert.IsAssignableFrom<IToggleProvider>(PeerOf(ui.Option("Unit tests"))).Toggle();
        Assert.Equal(new[] { "Build", "Unit tests" }, ui.Draft.Chosen(1));            // in the order checked
        Assert.True(ui.Option("Build").IsChecked);
        Assert.True(ui.Option("Unit tests").IsChecked);

        Assert.IsAssignableFrom<IToggleProvider>(PeerOf(ui.Option("Build"))).Toggle(); // off again
        Assert.Equal(new[] { "Unit tests" }, ui.Draft.Chosen(1));
        Assert.False(ui.Option("Build").IsChecked);

        Assert.IsAssignableFrom<IToggleProvider>(PeerOf(ui.Option("Other"))).Toggle(); // "Other" too, both ways
        Assert.True(ui.Draft.OtherChosen(1));
        Assert.IsAssignableFrom<IToggleProvider>(PeerOf(ui.Option("Other"))).Toggle();
        Assert.False(ui.Draft.OtherChosen(1));
        Assert.Equal(1, ui.Tab);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_click_on_an_option_still_chooses_once_and_moves_on_once()
    {
        const string threeSingle =
            "{\"questions\":[" +
            "{\"question\":\"Which database should the demo use?\",\"header\":\"Database\",\"options\":[{\"label\":\"PostgreSQL\"},{\"label\":\"SQLite\"}]," +
            "\"multiSelect\":false}," +
            "{\"question\":\"Which language should the docs use?\",\"header\":\"Language\",\"options\":[{\"label\":\"English\"},{\"label\":\"Portuguese\"}]," +
            "\"multiSelect\":false}," +
            "{\"question\":\"Which host should it run on?\",\"header\":\"Host\",\"options\":[{\"label\":\"Linux\"},{\"label\":\"Windows\"}]," +
            "\"multiSelect\":false}]}";
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", threeSingle));
        UiHelpers.Pump();
        var changes = 0;
        ui.Draft.Changed += () => changes++;

        UiHelpers.Click(ui.Window, ui.Option("SQLite"));

        Assert.Equal(1, changes);                                                      // chosen once
        Assert.Equal(new[] { "SQLite" }, ui.Draft.Chosen(0));
        clock.Advance(299);
        ui.Prompt.Tick();
        Assert.Equal(0, ui.Tab);
        clock.Advance(1);
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Assert.Equal(1, ui.Tab);                                                       // on to the next...
        clock.Advance(300);
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Assert.Equal(1, ui.Tab);                                                       // ...and only once
        Assert.False(ui.Card.NeedsTicks);
        Assert.Equal(2, changes);                                                      // the choice and the tab

        // a check box clicked is checked once, not checked and unchecked
        var m = new ChatConversation();
        var multi = Open(m, clock);
        m.Apply(Asked("m1"));
        UiHelpers.Pump();
        UiHelpers.Click(multi.Window, multi.TabOf("Checks"));
        UiHelpers.Click(multi.Window, multi.Option("Lint"));
        Assert.Equal(new[] { "Lint" }, multi.Draft.Chosen(1));
        Assert.True(multi.Option("Lint").IsChecked);
        UiHelpers.Click(multi.Window, multi.Option("Lint"));
        Assert.Empty(multi.Draft.Chosen(1));
        Assert.False(multi.Option("Lint").IsChecked);
        multi.Window.Close();
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void An_emoji_typed_in_other_reaches_the_line_to_the_claude_whole()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", NoOptions));
        UiHelpers.Pump();
        Assert.IsAssignableFrom<ISelectionItemProvider>(PeerOf(ui.Option("Other"))).Select(); // through the screen reader
        ui.Field!.Focus();
        const string typed = "Smile \U0001F600 app";
        UiHelpers.Type(ui.Window, typed);
        Assert.Equal(typed, ui.Draft.Typed(0));

        PastThePause(ui, clock);
        UiHelpers.Click(ui.Window, ui.Submit);

        var answer = Assert.Single(ui.Answers);
        Assert.Equal(new[] { new QuestionAnswer(NameQuestion, typed) }, answer.Answers);
        var line = ClaudeVisualChat.Protocol.StdinMessages.PermissionResponse(answer);
        Assert.DoesNotContain('\n', line);                                             // one line...
        Assert.All(line, ch => Assert.True(ch < 128, "not ASCII: " + ch));             // ...in ASCII, the emoji escaped...
        Assert.Contains("\\uD83D\\uDE00", line, StringComparison.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(line);                                      // ...and read back as it was typed
        var answers = doc.RootElement.GetProperty("response").GetProperty("response").GetProperty("updatedInput").GetProperty("answers");
        Assert.Equal(typed, answers.GetProperty(NameQuestion).GetString());
        ui.Window.Close();
    }

    // ---- a file dropped ----

    [AvaloniaFact]
    public void A_file_dropped_while_a_question_is_open_is_ignored()
    {
        var c = new ChatConversation();
        var ui = Open(c);
        var overlay = UiHelpers.DropOverlay(ui.View);
        var file = new AttachmentTests.FakeFile("one.png", UiHelpers.Png(8, 8));
        var files = UiHelpers.Dragged(file);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();

        foreach (var over in new Interactive[] { UiHelpers.ItemList(ui.View), ui.Card, UiHelpers.Input(ui.View) })
        {
            UiHelpers.Drag(DragDrop.DragEnterEvent, files, over);
            var step = UiHelpers.Drag(DragDrop.DragOverEvent, files, over);
            UiHelpers.Pump();
            Assert.False(overlay.IsVisible);                                           // no "Drop to attach as context"
            Assert.Equal(DragDropEffects.None, step.DragEffects);                      // nor does the view accept it
            UiHelpers.Drag(DragDrop.DropEvent, files, over);
        }
        UiHelpers.Settle();
        Assert.Empty(c.Attachments);
        Assert.Equal(0, file.Opens);                                                   // not even read
        Assert.DoesNotContain("Drop to attach as context", UiHelpers.Texts(ui.View));
        Assert.True(ui.Prompt.ShowsQuestion);
        Assert.Empty(ui.Answers);

        UiHelpers.Click(ui.Window, UiHelpers.ButtonWithText(ui.Prompt, "Cancel"));      // declined: a drop attaches again
        UiHelpers.Pump();
        Assert.Null(c.CurrentPermission);
        UiHelpers.Drag(DragDrop.DragEnterEvent, files, UiHelpers.ItemList(ui.View));
        Assert.True(overlay.IsVisible);
        UiHelpers.Drag(DragDrop.DropEvent, files, UiHelpers.ItemList(ui.View));
        UiHelpers.PumpUntil(() => c.Attachments.Count == 1);
        ui.Window.Close();
    }

    // ---- the recording ----

    [AvaloniaFact]
    public void The_recorded_question_is_answered_with_the_keyboard()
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
        Assert.Same(ui.Option("PostgreSQL"), ui.Focused);                              // the keyboard is on the card from the start

        ui.Press(Key.Space);                                                           // PostgreSQL
        ui.Press(Key.Right);                                                           // "Checks"
        ui.Press(Key.Down);
        ui.Press(Key.Space);                                                           // Lint
        ui.Press(Key.Up);
        ui.Press(Key.Enter);                                                           // Unit tests, after it
        ui.Submit.Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);                                                           // "Submit answers"

        var answer = Assert.Single(ui.Answers);
        Assert.Equal("77fde018-913a-467b-bbea-73675b40e7ab", answer.Request.RequestId);
        Assert.Equal(PermissionDecision.Allow, answer.Decision);
        Assert.Equal(RecordedAnswers, answer.Answers);                                 // as the mouse answers it
        ui.Window.Close();
    }

    // ---- "Next question", the hints and the cross ----

    private const string ThreeSingle =
        "{\"questions\":[" +
        "{\"question\":\"First?\",\"header\":\"One\",\"options\":[{\"label\":\"A1\"},{\"label\":\"A2\"}],\"multiSelect\":false}," +
        "{\"question\":\"Second?\",\"header\":\"Two\",\"options\":[{\"label\":\"B1\"},{\"label\":\"B2\"}],\"multiSelect\":false}," +
        "{\"question\":\"Third?\",\"header\":\"Three\",\"options\":[{\"label\":\"C1\"},{\"label\":\"C2\"}],\"multiSelect\":false}]}";

    [AvaloniaFact]
    public void The_button_says_next_question_until_every_question_is_answered()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", TwoSingle));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        Assert.Contains("Next question", ui.Texts);
        Assert.DoesNotContain("Submit answers", ui.Texts);
        Assert.False(ui.Next.IsEnabled);                                               // nothing is answered yet

        ui.Option("PostgreSQL").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        Assert.True(ui.Next.IsEnabled);
        UiHelpers.Click(ui.Window, ui.Next);
        Assert.Equal(1, ui.Tab);                                                       // on to the second question, nothing sent
        Assert.Empty(ui.Answers);
        Assert.Contains("Submit answers", ui.Texts);                                    // this is the only one left
        Assert.False(ui.Submit.IsEnabled);                                             // and it has no answer yet

        ui.Option("English").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        Assert.Contains("Submit answers", ui.Texts);
        Assert.DoesNotContain("Next question", ui.Texts);
        Assert.True(ui.Submit.IsEnabled);
        UiHelpers.Click(ui.Window, ui.Submit);
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(new[] { new QuestionAnswer(FirstQuestion, "PostgreSQL"), new QuestionAnswer(LanguageQuestion, "English") }, answer.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Next_question_goes_to_the_next_unanswered_and_round_to_the_first()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", ThreeSingle));
        UiHelpers.Pump();
        PastThePause(ui, clock);

        UiHelpers.Click(ui.Window, ui.TabOf("Three"));                                 // answer only the third
        ui.Option("C1").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        UiHelpers.Click(ui.Window, ui.TabOf("One"));                                   // back to the first, by its tab
        Assert.Equal(0, ui.Tab);
        ui.Option("A1").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        Assert.Contains("Next question", ui.Texts);
        UiHelpers.Click(ui.Window, ui.Next);
        Assert.Equal(1, ui.Tab);                                                       // the second, not the answered third

        ui.Option("B1").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        UiHelpers.Click(ui.Window, ui.TabOf("Three"));                                 // the third, already answered
        Assert.Equal(2, ui.Tab);
        Assert.Contains("Submit answers", ui.Texts);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Next_question_after_the_last_goes_round_to_the_first_without_an_answer()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", ThreeSingle));
        UiHelpers.Pump();
        PastThePause(ui, clock);

        UiHelpers.Click(ui.Window, ui.TabOf("Two"));                                   // answer the second and the third
        ui.Option("B1").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        UiHelpers.Click(ui.Window, ui.TabOf("Three"));
        ui.Option("C1").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        Assert.Equal(2, ui.Tab);
        UiHelpers.Click(ui.Window, ui.Next);
        Assert.Equal(0, ui.Tab);                                                       // round to the first, the only one left
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Enter_and_space_on_next_question_move_on()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", ThreeSingle));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        ui.Option("A1").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);

        ui.Next.Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);
        Assert.Equal(1, ui.Tab);                                                       // the next without an answer
        Assert.Empty(ui.Answers);
        Assert.Same(ui.Option("B1"), ui.Focused);                                     // the keyboard goes to the new question's options

        UiHelpers.Click(ui.Window, ui.TabOf("One"));
        ui.Next.Focus(NavigationMethod.Tab);
        UiHelpers.KeyDown(ui.Window, Key.Space);
        Assert.Equal(0, ui.Tab);                                                       // Space acts as it comes up
        UiHelpers.KeyUp(ui.Window, Key.Space);
        Assert.Equal(1, ui.Tab);
        Assert.Same(ui.Option("B1"), ui.Focused);
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_keyboard_follows_next_question_showing_its_ring_only_after_a_key()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", ThreeSingle));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        ui.Option("A1").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);

        UiHelpers.Click(ui.Window, ui.Next);                                           // a click: the option has the keyboard, with no ring
        Assert.Equal(1, ui.Tab);
        Assert.Same(ui.Option("B1"), ui.Focused);
        Assert.DoesNotContain(":focus-visible", ui.Option("B1").Classes);

        UiHelpers.Click(ui.Window, ui.TabOf("One"));
        ui.Next.Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);                                                           // a key: the ring shows
        UiHelpers.Pump();
        Assert.Equal(1, ui.Tab);
        Assert.Same(ui.Option("B1"), ui.Focused);
        Assert.Contains(":focus-visible", ui.Option("B1").Classes);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Enter_on_the_chosen_option_of_the_last_question_moves_on_while_one_is_unanswered()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", TwoSingle));
        UiHelpers.Pump();
        PastThePause(ui, clock);

        UiHelpers.Click(ui.Window, ui.TabOf("Language"));                              // straight to the second
        ui.Option("English").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        ui.Press(Key.Enter);                                                           // Enter on the chosen option of the last question
        Assert.Equal(0, ui.Tab);                                                       // on to the first, which has no answer
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Enter_on_any_checked_box_of_an_answered_multiple_choice_presses_the_button()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        ui.Press(Key.Space);                                                           // PostgreSQL
        ui.Press(Key.Right);
        ui.Press(Key.Space);                                                           // Unit tests, the first of the list
        ui.Press(Key.Down);
        ui.Press(Key.Space);                                                           // Lint, the second
        Assert.Contains("Submit answers", ui.Texts);

        ui.Option("Unit tests").Focus(NavigationMethod.Tab);
        Assert.Contains("Enter to submit · Esc to cancel", ui.Texts);
        ui.Press(Key.Enter);                                                           // not the last checked, and still what the button does
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(PermissionDecision.Allow, answer.Decision);
        Assert.Equal(2, answer.Answers[1].Answer.Split(',').Length);                   // with both boxes as they were
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Enter_on_any_checked_box_goes_on_while_next_question_is_ready()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        ui.Press(Key.Right);                                                           // the multiple choice, the first question unanswered
        ui.Press(Key.Space);                                                           // Unit tests
        ui.Press(Key.Down);
        ui.Press(Key.Space);                                                           // Lint
        Assert.Contains("Next question", ui.Texts);
        Assert.True(ui.Next.IsEnabled);

        ui.Option("Unit tests").Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);                                                           // any checked box leaves Enter to the button
        Assert.Equal(0, ui.Tab);
        Assert.Equal(2, ui.Draft.Chosen(1).Count);                                     // and none is unchecked
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void Enter_on_the_chosen_option_with_the_button_active_does_what_the_button_does()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1", ThreeSingle));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        UiHelpers.Click(ui.Window, ui.TabOf("Two"));                                   // answer only the second
        ui.Option("B1").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        UiHelpers.Click(ui.Window, ui.TabOf("One"));
        ui.Option("A1").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);
        Assert.Contains("Enter to continue · Esc to cancel", ui.Texts);
        ui.Press(Key.Enter);
        Assert.Equal(2, ui.Tab);                                                       // at once, and to the next one without an answer
        Assert.Empty(ui.Answers);

        ui.Option("C1").Focus(NavigationMethod.Tab);
        ui.Press(Key.Space);                                                           // every question answered
        UiHelpers.Click(ui.Window, ui.TabOf("One"));
        ui.Option("A1").Focus(NavigationMethod.Tab);
        Assert.Contains("Enter to submit · Esc to cancel", ui.Texts);
        ui.Press(Key.Enter);                                                           // sends, though it is not the last question
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(3, answer.Answers.Count);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_hint_says_enter_only_on_the_button_or_a_chosen_option()
    {
        var now = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock();
        var c = new ChatConversation { Clock = () => now };
        var ui = Open(c, clock);
        c.Apply(Asked("q1", TwoSingle));
        UiHelpers.Pump();
        PastThePause(ui, clock);
        const string esc = "Esc to cancel";
        const string cont = "Enter to continue · Esc to cancel";
        const string submit = "Enter to submit · Esc to cancel";

        ui.Option("PostgreSQL").Focus(NavigationMethod.Tab);
        Assert.Contains(esc, ui.Texts);                                                // an option not chosen
        ui.Press(Key.Space);
        Assert.Contains(cont, ui.Texts);                                               // chosen, and the button says "Next question"
        ui.Option("SQLite").Focus(NavigationMethod.Tab);
        Assert.Contains(esc, ui.Texts);                                                // another one, not chosen
        Assert.DoesNotContain(cont, ui.Texts);
        ui.Next.Focus(NavigationMethod.Tab);
        Assert.Contains(cont, ui.Texts);                                               // the button
        ui.TabOf("Language").Focus(NavigationMethod.Tab);
        Assert.Contains(esc, ui.Texts);                                                // a tab

        UiHelpers.Click(ui.Window, ui.TabOf("Language"));
        ui.Option("English").Focus(NavigationMethod.Tab);
        Assert.Contains(esc, ui.Texts);
        ui.Press(Key.Space);                                                           // every question answered
        Assert.Contains(submit, ui.Texts);                                             // on the chosen option of the last question
        ui.Submit.Focus(NavigationMethod.Tab);
        Assert.Contains(submit, ui.Texts);                                             // and on the button
        ui.Fold.Focus(NavigationMethod.Tab);
        Assert.Contains(esc, ui.Texts);

        // a send held for the typing keeps its own hint
        var input = UiHelpers.Input(ui.View);
        input.Focus();
        UiHelpers.Type(ui.Window, "half a thought");
        now = now.AddMilliseconds(500);
        ui.Submit.Focus(NavigationMethod.Tab);
        ui.Press(Key.Enter);
        Assert.Contains("Pause typing, then answer", ui.Texts);
        Assert.DoesNotContain(submit, ui.Texts);
        ui.Window.Close();
    }
}
