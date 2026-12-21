using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ClaudeVisualChat.Controls;
using ClaudeCliProtocol;
using Xunit;
using PermissionRequested = ClaudeCliProtocol.PermissionRequested;

namespace ClaudeVisualChat.Tests.Ui;

/// <summary>
/// The question card in the touch layout (<see cref="ChatLayout.Touch"/>): the same card with what the touch layout does to the
/// permission card (targets of 48 px, "Submit answers" in the accent without its "1", no fold, the 300 ms pause, no wait for the
/// typing), the preview of the option tapped last, "Other"'s field kept above the on-screen keyboard; and the strip of tabs, which
/// scrolls sideways in both layouts.
/// </summary>
public class QuestionCardTouchTests
{
    private const string FirstQuestion = "Which database should the demo use?";
    private const string SecondQuestion = "Which checks should run on each commit?";

    /// <summary>One single choice with no preview: a click only chooses (it is the last question).</summary>
    private const string OneQuestion =
        "{\"questions\":[{\"question\":\"Which database should the demo use?\",\"header\":\"Database\",\"options\":[" +
        "{\"label\":\"PostgreSQL\",\"description\":\"Relational, with JSON\"},{\"label\":\"SQLite\",\"description\":\"One file, no server\"}]," +
        "\"multiSelect\":false}]}";

    /// <summary>One question with four options, each with its description, then "Other": a list longer than a low view.</summary>
    private const string FourOptions =
        "{\"questions\":[{\"question\":\"Which framework should the web app use?\",\"header\":\"Framework\",\"options\":[" +
        "{\"label\":\"React\",\"description\":\"Components and a large ecosystem\"}," +
        "{\"label\":\"Vue\",\"description\":\"Templates close to plain HTML\"}," +
        "{\"label\":\"Svelte\",\"description\":\"Compiled away at build time\"}," +
        "{\"label\":\"Angular\",\"description\":\"Batteries included\"}],\"multiSelect\":false}]}";

    /// <summary>Four questions whose headers are all cut at 120 px: their tabs need more than a phone, or a narrow pane, has.</summary>
    private const string FourLongHeaders =
        "{\"questions\":[" +
        "{\"question\":\"First?\",\"header\":\"The first of four long headers\",\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]}," +
        "{\"question\":\"Second?\",\"header\":\"The second of four long headers\",\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]}," +
        "{\"question\":\"Third?\",\"header\":\"The third of four long headers\",\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]}," +
        "{\"question\":\"Fourth?\",\"header\":\"The fourth of four long headers\",\"options\":[{\"label\":\"A\"},{\"label\":\"B\"}]}]}";

    /// <summary>The input of the recording's request (question-answered): a single choice with previews, then a multiple one.</summary>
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

    private sealed class Opened
    {
        public Opened(ChatConversation conversation, IPromptClock? clock, ChatLayout layout, double width, double height)
        {
            Conversation = conversation;
            conversation.PermissionAnswered += (_, e) => Answers.Add(e);
            View = new ClaudeChatView { Conversation = conversation, Layout = layout };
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

        public Button Close => UiHelpers.ButtonWithText(Prompt, "Cancel");

        /// <summary>The fold buttons on screen: the frame's and the card's.</summary>
        public List<Button> Folds => Prompt.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("ClaudeChatPermissionFold") && b.IsEffectivelyVisible).ToList();

        /// <summary>The field of "Other", while it is on screen.</summary>
        public TextBox? Field => Prompt.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(t => t.IsEffectivelyVisible);

        private T Part<T>(string cls) where T : Control =>
            Prompt.GetVisualDescendants().OfType<T>().Single(c => c.Classes.Contains(cls));

        /// <summary>The block of the question and its options, which scrolls.</summary>
        public ScrollViewer Area => Part<ScrollViewer>("ClaudeChatQuestionArea");

        /// <summary>The strip the tabs scroll in.</summary>
        public ScrollViewer Strip => Part<ScrollViewer>("ClaudeChatQuestionTabStrip");

        public Border Box => Part<Border>("ClaudeChatQuestionPreview");

        public TextBlock Caption => Part<TextBlock>("ClaudeChatQuestionPreviewCaption");

        public Rect BoundsIn(Control control) => new Rect(control.TranslatePoint(default, Window)!.Value, control.Bounds.Size);

        /// <summary>The mouse over the middle of <paramref name="control"/>, without a click.</summary>
        public void Hover(Control control)
        {
            UiHelpers.DrawFrames(); // what the mouse finds is in the last frame drawn: one after everything before the call
            Window.MouseMove(BoundsIn(control).Center, RawInputModifiers.None);
            UiHelpers.Pump();
        }

        /// <summary><paramref name="inner"/> is whole inside <paramref name="outer"/>, on screen (half a pixel either way).</summary>
        public bool Inside(Control outer, Control inner)
        {
            var o = BoundsIn(outer);
            var i = BoundsIn(inner);
            return i.Left >= o.Left - 0.5 && i.Right <= o.Right + 0.5 && i.Top >= o.Top - 0.5 && i.Bottom <= o.Bottom + 0.5;
        }
    }

    private static Opened Open(ChatConversation conversation, IPromptClock? clock = null, ChatLayout layout = ChatLayout.Touch,
        double width = UiHelpers.PhoneWidth, double height = UiHelpers.PhoneHeight) =>
        new Opened(conversation, clock, layout, width, height);

    private static object Resource(Control view, string key) =>
        view.TryFindResource(key, out var value) && value != null ? value : throw new System.InvalidOperationException(key);

    /// <summary>The button drawn over the middle of <paramref name="control"/>: the one a tap there reaches.</summary>
    private static Button? ButtonAt(Window window, Control control)
    {
        UiHelpers.DrawFrames(); // what is under a point is found in the last frame drawn
        var middle = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        return (window.InputHitTest(middle) as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
    }

    // ---- the look ----

    [AvaloniaFact]
    public void The_touch_card_has_48_px_targets_and_submit_without_the_number()
    {
        TestLog.Instance.Clear();
        var c = new ChatConversation();
        c.Apply(Asked("q1", OneQuestion));
        c.Apply(Asked("q2"));
        var ui = Open(c);
        Assert.Empty(TestLog.Instance.Entries);                                         // no binding or property warnings

        Assert.True(ui.Prompt.ShowsQuestion);
        foreach (var tab in ui.Tabs)
            Assert.True(tab.Bounds.Width >= 48 && tab.Bounds.Height >= 48, "a tab is " + tab.Bounds.Size);
        Assert.NotEmpty(ui.Options);
        foreach (var option in ui.Options)
            Assert.True(option.Bounds.Height >= 48, UiHelpers.Texts(option)[0] + " is " + option.Bounds.Height + " high");
        Assert.True(ui.Close.Bounds.Width >= 48 && ui.Close.Bounds.Height >= 48, "the × is " + ui.Close.Bounds.Size);

        // "Submit answers" is the touch layout's first answer: 48 px, across the card, in the accent, and no "1"
        var submit = ui.Submit;
        Assert.True(submit.Bounds.Height >= 48, "the button is " + submit.Bounds.Height + " high");
        var frame = ui.Prompt.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("ClaudeChatPermission"));
        Assert.Equal(frame.Bounds.Width - frame.Padding.Left - frame.Padding.Right - frame.BorderThickness.Left - frame.BorderThickness.Right,
            submit.Bounds.Width, 1);
        Assert.Same(Resource(ui.View, "ClaudeChat.AccentFill"), submit.Background);
        Assert.Equal(new[] { "Submit answers" }, UiHelpers.Texts(submit));
        Assert.DoesNotContain("1", ui.Texts);
        Assert.DoesNotContain("Esc to cancel", ui.Texts);                                // as the permission card of the touch layout

        // the three sizes of the card, on the touch layout's 15 px: .95em, .9em and .85em
        var question = ui.Prompt.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == FirstQuestion);
        Assert.Equal(14.25, question.FontSize, 2);
        Assert.Equal(13.5, ui.Option("PostgreSQL").GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "PostgreSQL").FontSize, 2);
        Assert.Equal(12.75, ui.Option("PostgreSQL").GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Relational, with JSON").FontSize, 2);
        Assert.Equal(12.75, ui.TabOf("Database").GetVisualDescendants().OfType<TextBlock>().Single().FontSize, 2);
        Assert.Contains("+1 waiting", ui.Texts);                                         // the queue, as on the desktop
        Assert.Empty(TestLog.Instance.Entries);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_touch_card_does_not_fold_and_the_x_declines()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        c.Apply(Asked("q1"));
        var ui = Open(c, clock);

        Assert.Empty(ui.Folds);                                                          // no fold button, the card's or the frame's
        Assert.False(ui.Prompt.IsFolded);

        // Tab goes from the tabs to the × and on to the options
        ui.TabOf("Database").Focus(NavigationMethod.Tab);
        foreach (var (next, name) in new (Control, string)[]
                 {
                     (ui.TabOf("Checks"), "the second tab"), (ui.Close, "the ×"), (ui.Option("PostgreSQL"), "the first option"),
                 })
        {
            UiHelpers.Press(ui.Window, Key.Tab);
            Assert.True(ReferenceEquals(next, UiHelpers.Focused(ui.Window)), "Tab should reach " + name);
        }

        // the × declines after the touch layout's pause
        UiHelpers.Click(ui.Window, ui.Close);                                            // it just came under the finger
        Assert.Empty(ui.Answers);
        clock.Advance(299);
        ui.Prompt.Tick();
        UiHelpers.Click(ui.Window, ui.Close);
        Assert.Empty(ui.Answers);
        clock.Advance(1);
        ui.Prompt.Tick();
        UiHelpers.Click(ui.Window, ui.Close);
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(PermissionDecision.Deny, answer.Decision);
        Assert.Equal(AskUserQuestion.DeclineMessage, answer.Message);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_back_button_does_not_decline_a_question()
    {
        var c = new ChatConversation();
        c.Apply(Asked("q1", OneQuestion));
        var ui = Open(c);

        Assert.False(ui.View.CloseTopLayer());                                           // a request is no layer: nothing to close
        Assert.Empty(ui.Answers);
        Assert.True(ui.Card.IsEffectivelyVisible);

        // with "Other"'s field open and the keyboard in it, as much: the field is part of the card
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "Redis");
        Assert.True(ui.Field!.IsFocused);
        Assert.False(ui.View.CloseTopLayer());
        Assert.Empty(ui.Answers);
        Assert.Equal("Redis", ui.Field?.Text);
        Assert.True(ui.Card.IsEffectivelyVisible);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_touch_card_arms_after_300_ms_and_never_waits_for_typing()
    {
        var now = new System.DateTimeOffset(2026, 12, 5, 10, 0, 0, System.TimeSpan.Zero);
        var c = new ChatConversation { Clock = () => now };
        var clock = new ManualClock();
        var ui = Open(c, clock);
        var input = UiHelpers.Input(ui.View);
        input.Focus();
        UiHelpers.Type(ui.Window, "half a thought");

        now = now.AddMilliseconds(500);                                                  // the desktop would wait for the typing to pause
        c.Apply(Asked("q1", OneQuestion));
        UiHelpers.Pump();
        Assert.True(ui.Prompt.ShowsQuestion);
        Assert.True(ui.Card.IsEffectivelyVisible);
        Assert.DoesNotContain("Waiting for your answer…", UiHelpers.Texts(ui.View));

        UiHelpers.Click(ui.Window, ui.Option("SQLite"));                                 // a tap chooses at once...
        Assert.Equal(new[] { "SQLite" }, ui.Card.Draft!.Chosen(0));
        Assert.False(ui.Submit.IsEnabled);                                               // ...and the button waits for the pause
        clock.Advance(299);
        ui.Prompt.Tick();
        Assert.False(ui.Submit.IsEnabled);
        UiHelpers.Click(ui.Window, ui.Submit);
        Assert.Empty(ui.Answers);

        clock.Advance(1);                                                                // 300 ms after it came, not the desktop's 500
        ui.Prompt.Tick();
        Assert.True(ui.Submit.IsEnabled);
        UiHelpers.Click(ui.Window, ui.Submit);
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(PermissionDecision.Allow, answer.Decision);
        Assert.Equal(new[] { new QuestionAnswer(FirstQuestion, "SQLite") }, answer.Answers);
        ui.Window.Close();
    }

    // ---- the preview ----

    [AvaloniaFact]
    public void On_a_phone_the_preview_is_below_and_shows_the_last_tapped_option()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        c.Apply(Asked("q1"));
        var ui = Open(c, clock);

        Assert.True(ui.Box.IsEffectivelyVisible);
        Assert.Contains("under", ui.Box.Classes);                                        // a phone is narrower than 576 px
        Assert.True(ui.BoundsIn(ui.Box).Top >= ui.BoundsIn(ui.Area).Bottom - 0.5, "the preview is under the options");
        Assert.Equal("PostgreSQL", ui.Caption.Text);

        UiHelpers.Click(ui.Window, ui.Option("SQLite"));                                 // tapped
        Assert.Equal("SQLite", ui.Caption.Text);

        // the pointer resting on another option moves nothing: on a phone it is a finger, which rests only to scroll
        ui.Hover(ui.Option("MySQL"));
        clock.Advance(150);
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Assert.Equal("SQLite", ui.Caption.Text);

        // nor does a finger that comes down on an option to scroll the list, and so gives it the keyboard
        ui.Option("PostgreSQL").Focus(NavigationMethod.Pointer);
        UiHelpers.Pump();
        Assert.Equal("SQLite", ui.Caption.Text);

        UiHelpers.Click(ui.Window, ui.Option("MySQL"));                                  // the tap does
        Assert.Equal("MySQL", ui.Caption.Text);
        Assert.Contains("No preview for this option", ui.Texts);
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void On_a_phone_the_keyboard_comes_back_to_the_tapped_option_not_to_one_a_finger_scrolled_from()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        c.Apply(Asked("q1"));
        var ui = Open(c, clock);
        UiHelpers.Click(ui.Window, ui.Option("SQLite"));                                 // tapped
        Assert.Equal("SQLite", ui.Caption.Text);

        ui.Option("PostgreSQL").Focus(NavigationMethod.Pointer);                         // a finger came down there to scroll, and lifted with no tap
        UiHelpers.Pump();

        ui.View.IsReadOnly = true;                                                       // the view gives the keyboard back when it comes back
        UiHelpers.Pump();
        ui.View.IsReadOnly = false;
        UiHelpers.Pump();
        Assert.Equal("SQLite", ui.Caption.Text);
        Assert.Same(ui.Option("SQLite"), UiHelpers.Focused(ui.Window));
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    // ---- "Other"'s field and the on-screen keyboard ----

    [AvaloniaFact]
    public void With_the_field_open_the_list_scrolls_it_into_view()
    {
        // the on-screen keyboard is up: what is left of the phone's screen is some 400 px
        var c = new ChatConversation();
        c.Apply(Asked("q1", FourOptions));
        var ui = Open(c, height: 400);
        Assert.True(ui.Area.Extent.Height > ui.Area.Viewport.Height, "the list should scroll in a view this low");

        var other = ui.Option("Other");
        other.BringIntoView();                                                           // the finger scrolled down to it
        UiHelpers.Pump();
        UiHelpers.Click(ui.Window, other);

        var field = ui.Field;
        Assert.NotNull(field);
        Assert.True(field!.IsFocused);
        Assert.True(ui.Inside(ui.Area, field), $"the field ({ui.BoundsIn(field)}) is out of the list's view ({ui.BoundsIn(ui.Area)})");
        Assert.True(ui.Inside(ui.View, field), "the field is out of the view");

        // the keyboard came up after the tap: the view gets lower, and the field stays in sight
        ui.Area.Offset = default;
        ui.Window.Height = 360;
        UiHelpers.PumpUntil(() => ui.View.Bounds.Height < 361);
        UiHelpers.Pump();
        Assert.True(ui.Inside(ui.Area, field), $"the field ({ui.BoundsIn(field)}) is out of the list's view ({ui.BoundsIn(ui.Area)})");
        ui.Window.Close();
    }

    // ---- a change of layout ----

    [AvaloniaFact]
    public void The_draft_survives_a_change_of_layout()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        c.Apply(Asked("q1"));
        var ui = Open(c, clock, ChatLayout.Desktop, UiHelpers.Width, UiHelpers.Height);
        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));
        UiHelpers.Click(ui.Window, ui.Option("Build"));
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        UiHelpers.Type(ui.Window, "Docs");
        UiHelpers.Click(ui.Window, ui.TabOf("Database"));
        UiHelpers.Click(ui.Window, ui.Option("SQLite"));                                 // and an advance on its way
        Assert.True(ui.Card.NeedsTicks);
        var draft = ui.Card.Draft;

        void Kept(int tab, string when)
        {
            Assert.Same(draft, ui.Card.Draft);
            Assert.Equal(tab, ui.Tab);
            Assert.Equal(new[] { "SQLite" }, draft!.Chosen(0));
            Assert.Equal(new[] { "Build" }, draft.Chosen(1));
            Assert.True(draft.OtherChosen(1), when);
            Assert.Equal("Docs", draft.Typed(1));
            Assert.Contains(tab == 0 ? FirstQuestion : SecondQuestion, ui.Texts);
            if (tab == 0)
            {
                Assert.True(ui.Option("SQLite").IsChecked, when);
            }
            else
            {
                Assert.True(ui.Option("Build").IsChecked, when);
                Assert.True(ui.Option("Other").IsChecked, when);
                Assert.Equal("Docs", ui.Field?.Text);
            }
        }

        ui.View.Layout = ChatLayout.Touch;
        UiHelpers.Pump();
        Assert.False(ui.Card.NeedsTicks);                                                // the advance was the other layout's
        clock.Advance(300);
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Kept(0, "in the touch layout");
        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));
        Kept(1, "in the touch layout, on the second tab");

        ui.View.Layout = ChatLayout.Desktop;                                             // and back
        UiHelpers.Pump();
        Kept(1, "back on the desktop");
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    // ---- the strip of tabs, which scrolls in both layouts ----

    [AvaloniaFact]
    public void On_a_phone_a_tab_past_the_edge_is_tapped_once_the_strip_is_scrolled_to_it()
    {
        var c = new ChatConversation();
        c.Apply(Asked("q1", FourLongHeaders));
        var ui = Open(c);
        var strip = ui.Strip;
        var last = ui.Tabs[^1];
        Assert.False(ui.Inside(strip, last), "the tabs fit the strip: this is no test of a narrow one");

        strip.Offset = new Vector(strip.Extent.Width - strip.Viewport.Width, 0);        // the finger swiped the strip to its end
        UiHelpers.Pump();
        Assert.True(ui.Inside(strip, last));
        Assert.Same(last, ButtonAt(ui.Window, last));
        UiHelpers.Click(ui.Window, last);
        Assert.Equal(3, ui.Tab);
        Assert.Contains("Fourth?", ui.Texts);

        Assert.Same(ui.Close, ButtonAt(ui.Window, ui.Close));                            // the × stays where it is, out of the strip
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void In_a_narrow_pane_the_arrows_bring_the_current_tab_into_view()
    {
        var c = new ChatConversation();
        c.Apply(Asked("q1", FourLongHeaders));
        var ui = Open(c, layout: ChatLayout.Desktop, width: 420, height: UiHelpers.Height);
        var strip = ui.Strip;
        Assert.False(ui.Inside(strip, ui.Tabs[^1]), "the tabs fit the strip: this is no narrow pane");

        ui.Option("A").Focus(NavigationMethod.Tab);
        UiHelpers.Pump();
        for (var i = 1; i <= 3; i++)
        {
            UiHelpers.Press(ui.Window, Key.Right);
            Assert.Equal(i, ui.Tab);
            Assert.True(ui.Inside(strip, ui.Tabs[i]), $"tab {i} is out of the strip after →");
        }
        for (var i = 2; i >= 0; i--)
        {
            UiHelpers.Press(ui.Window, Key.Left);
            Assert.Equal(i, ui.Tab);
            Assert.True(ui.Inside(strip, ui.Tabs[i]), $"tab {i} is out of the strip after ←");
        }
        ui.Window.Close();
    }
}
