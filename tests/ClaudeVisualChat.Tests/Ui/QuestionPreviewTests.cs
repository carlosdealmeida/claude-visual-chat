using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using ClaudeVisualChat.Controls;
using Xunit;
using ClaudeCliProtocol;
using PermissionRequested = ClaudeCliProtocol.PermissionRequested;

namespace ClaudeVisualChat.Tests.Ui;

/// <summary>
/// The preview of the question card (the measurement's item 6): the option highlighted shows its <c>preview</c> beside the options in a
/// view of 576 px or more, and under them below that, raw in the editor's font or drawn as markdown when it has a fence.
/// </summary>
public class QuestionPreviewTests
{
    private const string FirstQuestion = "Which database should the demo use?";

    /// <summary>A single choice whose options have no preview.</summary>
    private const string NoPreviews =
        "{\"questions\":[{\"question\":\"Which database should the demo use?\",\"header\":\"Database\",\"options\":[" +
        "{\"label\":\"PostgreSQL\"},{\"label\":\"SQLite\"}],\"multiSelect\":false}]}";

    /// <summary>A single choice whose only preview is blank: it counts as none.</summary>
    private const string BlankPreview =
        "{\"questions\":[{\"question\":\"Which one?\",\"header\":\"Pick\",\"options\":[" +
        "{\"label\":\"A\",\"preview\":\"   \\n  \"},{\"label\":\"B\"}],\"multiSelect\":false}]}";

    /// <summary>A multiple choice with previews: never shown.</summary>
    private const string MultipleWithPreviews =
        "{\"questions\":[{\"question\":\"Which ones?\",\"header\":\"Pick\",\"options\":[" +
        "{\"label\":\"A\",\"preview\":\"a\"},{\"label\":\"B\",\"preview\":\"b\"}],\"multiSelect\":true}]}";

    /// <summary>One single choice: the raw one, with HTML in it, and one with a fence, drawn as markdown.</summary>
    private const string RawAndFenced =
        "{\"questions\":[{\"question\":\"Which one?\",\"header\":\"Pick\",\"options\":[" +
        "{\"label\":\"Raw\",\"preview\":\"<b>x</b>\\n# not a heading\"}," +
        "{\"label\":\"Fenced\",\"preview\":\"Intro line\\n```sql\\nselect 1;\\n```\"}],\"multiSelect\":false}]}";

    /// <summary>A single question (the last, so a click does not move on), with a preview of five lines.</summary>
    private const string FiveLines =
        "{\"questions\":[{\"question\":\"Which database should the demo use?\",\"header\":\"Database\",\"options\":[" +
        "{\"label\":\"PostgreSQL\",\"preview\":\"one\\ntwo\\nthree\\nfour\\nfive\"}," +
        "{\"label\":\"SQLite\",\"preview\":\"DATABASE_URL=sqlite:///demo.db\"}],\"multiSelect\":false}]}";

    /// <summary>The input of the recording's request (question-answered): a single choice with previews, then a multiple one.</summary>
    private static readonly string Recorded = RecordedInput();

    private static string RecordedInput()
    {
        var line = FixtureFiles.StreamLines("question-answered").First(l => l.Contains("\"can_use_tool\""));
        using var doc = JsonDocument.Parse(line);
        return doc.RootElement.GetProperty("request").GetProperty("input").GetRawText();
    }

    /// <summary>Two options with previews of forty long lines: more than the box shows, both ways.</summary>
    private static string LongPreviews()
    {
        var lines = string.Join("\\n", Enumerable.Range(1, 40).Select(i => "line " + i + " " + new string('x', 200)));
        return "{\"questions\":[{\"question\":\"Which one?\",\"header\":\"Pick\",\"options\":[" +
               "{\"label\":\"First\",\"preview\":\"" + lines + "\"},{\"label\":\"Second\",\"preview\":\"" + lines + "\"}]," +
               "\"multiSelect\":false}]}";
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
        public Opened(ChatConversation conversation, IPromptClock? clock, double width, double height)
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

        public List<ToggleButton> Options => Prompt.GetVisualDescendants().OfType<ToggleButton>()
            .Where(t => t.Classes.Contains("ClaudeChatQuestionOption") && t.IsEffectivelyVisible).ToList();

        public ToggleButton Option(string label) => Options.Single(o => UiHelpers.Texts(o).Contains(label));

        public Button TabOf(string header) => Prompt.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Classes.Contains("ClaudeChatQuestionTab") && b.IsEffectivelyVisible && UiHelpers.Texts(b).Contains(header));

        /// <summary>The card's button, whichever it says: "Next question" or "Submit answers".</summary>
        public Button Submit => Prompt.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary") && b.IsEffectivelyVisible);

        private T Part<T>(string cls) where T : Control =>
            Prompt.GetVisualDescendants().OfType<T>().Single(c => c.Classes.Contains(cls));

        /// <summary>The preview's box, on screen or not.</summary>
        public Border Box => Part<Border>("ClaudeChatQuestionPreview");

        public bool HasPreview => Box.IsEffectivelyVisible;

        public TextBlock Caption => Part<TextBlock>("ClaudeChatQuestionPreviewCaption");

        /// <summary>The region the screen reader knows the preview by, which scrolls.</summary>
        public ScrollViewer Region => Part<ScrollViewer>("ClaudeChatQuestionPreviewScroller");

        public SelectableTextBlock Raw => Part<SelectableTextBlock>("ClaudeChatQuestionPreviewText");

        public MarkdownBlock Markdown => Part<MarkdownBlock>("ClaudeChatQuestionPreviewMarkdown");

        public TextBlock None => Part<TextBlock>("ClaudeChatQuestionNoPreview");

        /// <summary>The block of the options and the preview.</summary>
        public Control Block => Part<Panel>("ClaudeChatQuestionLayout");

        public ScrollViewer Area => Part<ScrollViewer>("ClaudeChatQuestionArea");

        public Border Bar => Part<Border>("ClaudeChatQuestionBar");

        /// <summary>The 2 px bar inside the row's left edge: on the option highlighted only.</summary>
        public static Border HighlightBar(ToggleButton row) =>
            row.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_QuestionHighlight");

        /// <summary>The rows with the highlight's bar on screen.</summary>
        public List<string> Highlighted => Options.Where(o => HighlightBar(o).IsEffectivelyVisible)
            .Select(o => UiHelpers.Texts(o)[0]).ToList();

        public Rect BoundsIn(Control control) =>
            new Rect(control.TranslatePoint(default, Window)!.Value, control.Bounds.Size);

        /// <summary>The mouse over the middle of <paramref name="control"/>, without a click.</summary>
        public void Hover(Control control)
        {
            var bounds = BoundsIn(control);
            var under = UiHelpers.HitTest(Window, bounds.Center); // a frame drawn after the card came back: what the mouse finds is on screen now
            Assert.True(under is Visual v && (v == control || v.GetVisualAncestors().Contains(control)),
                $"the mouse would land on {under?.GetType().Name ?? "nothing"}, not on the row");
            Window.MouseMove(bounds.Center, RawInputModifiers.None);
            UiHelpers.Pump();
        }

        /// <summary>The mouse away from the card, over the conversation.</summary>
        public void MouseAway()
        {
            Window.MouseMove(new Point(5, 5), RawInputModifiers.None);
            UiHelpers.Pump();
        }
    }

    private static Opened Open(ChatConversation conversation, IPromptClock? clock = null, double width = UiHelpers.Width,
        double height = UiHelpers.Height) =>
        new Opened(conversation, clock, width, height);

    private static Opened Opening(string? input = null, IPromptClock? clock = null, double width = UiHelpers.Width,
        double height = UiHelpers.Height)
    {
        var c = new ChatConversation();
        var ui = Open(c, clock, width, height);
        c.Apply(Asked("q1", input));
        UiHelpers.Pump();
        return ui;
    }

    private static Color BrushColor(Control view, string key) =>
        view.TryFindResource(key, out var value) && value is ISolidColorBrush brush ? brush.Color : throw new System.InvalidOperationException(key);

    /// <summary>Equal to the layout's whole pixels (it rounds what it lays out).</summary>
    private static void Near(double expected, double actual) =>
        Assert.True(System.Math.Abs(expected - actual) <= 1, $"expected {expected}, got {actual}");

    private static object Resource(Control view, string key) =>
        view.TryFindResource(key, out var value) && value != null ? value : throw new System.InvalidOperationException(key);

    // ---- when it shows ----

    [AvaloniaFact]
    public void Only_a_single_choice_question_with_a_preview_has_one()
    {
        var ui = Opening();
        Assert.True(ui.HasPreview);                                                    // the recording's first question
        Assert.Equal("PostgreSQL", ui.Caption.Text);
        Assert.Equal(new[] { "PostgreSQL" }, ui.Highlighted);

        UiHelpers.Click(ui.Window, ui.TabOf("Checks"));                                // a multiple choice: none
        Assert.False(ui.HasPreview);
        Assert.Empty(ui.Highlighted);
        UiHelpers.Click(ui.Window, ui.TabOf("Database"));
        Assert.True(ui.HasPreview);
        ui.Window.Close();

        foreach (var (input, why) in new[]
                 {
                     (NoPreviews, "no option has a preview"), (BlankPreview, "a blank preview is none"),
                     (MultipleWithPreviews, "a multiple choice never shows one"),
                 })
        {
            var other = Opening(input);
            Assert.True(other.Card.Draft != null, why);
            Assert.False(other.HasPreview, why);
            Assert.Empty(other.Highlighted);
            other.Window.Close();
        }
    }

    // ---- where it goes ----

    [AvaloniaFact]
    public void The_preview_is_beside_the_options_from_576_px_and_below_under_it()
    {
        foreach (var width in new[] { 1000.0, 576.0 })
        {
            var ui = Opening(width: width);
            Assert.Equal(width, ui.View.Bounds.Width, 1);
            var block = ui.BoundsIn(ui.Block);
            var box = ui.BoundsIn(ui.Box);
            var area = ui.BoundsIn(ui.Area);
            var columns = block.Width - 12;
            Near(columns * 3 / 5, box.Width);                                          // 2* and 3*, 12 px between them
            Near(block.X + columns * 2 / 5 + 12, box.X);
            Assert.True(box.X >= area.Right - 8.5, $"at {width} px the preview starts at {box.X}, the options end at {area.Right}");
            Assert.True(box.Y < area.Bottom && area.Y < box.Bottom, $"at {width} px they are not side by side");
            Assert.True(ui.BoundsIn(ui.Bar).Bottom <= box.Y + 0.5);                    // the bar over both
            Assert.True(ui.BoundsIn(ui.Bar).Width >= block.Width - 0.5);
            ui.Window.Close();
        }

        var narrow = Opening(width: 575);
        Assert.Equal(575, narrow.View.Bounds.Width, 1);
        var under = narrow.BoundsIn(narrow.Box);
        var options = narrow.BoundsIn(narrow.Area);
        var whole = narrow.BoundsIn(narrow.Block);
        Assert.True(under.Y >= options.Bottom - 0.5, $"the preview starts at {under.Y}, the options end at {options.Bottom}");
        Near(whole.Width, under.Width);                                                // the whole width under them
        Near(whole.X, under.X);
        Assert.Equal(8, narrow.Box.Margin.Bottom);                                     // 8 px under it
        Assert.True(narrow.BoundsIn(narrow.Submit).Y >= under.Bottom + 8 - 0.5);
        narrow.Window.Close();
    }

    // ---- which option it shows ----

    [AvaloniaFact]
    public void The_preview_follows_the_keyboard_at_once_and_the_mouse_after_150_ms()
    {
        var clock = new ManualClock();
        var ui = Opening(clock: clock);
        Assert.Equal("PostgreSQL", ui.Caption.Text);                                   // the first, on opening

        var bar = Opened.HighlightBar(ui.Option("PostgreSQL"));
        Assert.Equal(2, bar.Width);                                                    // the 2 px bar inside, at the left
        Assert.Equal(HorizontalAlignment.Left, bar.HorizontalAlignment);
        Assert.Equal(BrushColor(ui.View, "ClaudeChat.AccentFill"), ((ISolidColorBrush)bar.Background!).Color);

        // the keyboard: at once
        ui.Option("PostgreSQL").Focus(NavigationMethod.Tab);
        UiHelpers.Press(ui.Window, Key.Down);
        Assert.Equal("SQLite", ui.Caption.Text);
        Assert.Equal(new[] { "SQLite" }, ui.Highlighted);
        Assert.Contains("DATABASE_URL=sqlite:///demo.db", ui.Texts);
        Assert.False(ui.Card.NeedsTicks);

        // the mouse: 150 ms after it rests on an option
        ui.Hover(ui.Option("MySQL"));
        Assert.True(ui.Card.NeedsTicks);
        Assert.True(ui.Prompt.IsTicking);
        clock.Advance(149);
        ui.Prompt.Tick();
        Assert.Equal("SQLite", ui.Caption.Text);
        clock.Advance(1);
        ui.Prompt.Tick();
        Assert.Equal("MySQL", ui.Caption.Text);
        Assert.Equal(new[] { "MySQL" }, ui.Highlighted);
        Assert.False(ui.Card.NeedsTicks);

        // leaving before then cancels it
        ui.Hover(ui.Option("PostgreSQL"));
        clock.Advance(100);
        ui.Prompt.Tick();
        ui.MouseAway();
        clock.Advance(100);
        ui.Prompt.Tick();
        Assert.Equal("MySQL", ui.Caption.Text);
        Assert.False(ui.Card.NeedsTicks);

        // a click focuses the option: at once too
        UiHelpers.Click(ui.Window, ui.Option("Other"));
        Assert.Equal("Other", ui.Caption.Text);
        Assert.Equal(new[] { "Other" }, ui.Highlighted);
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void An_option_without_a_preview_says_so()
    {
        var ui = Opening();
        ui.Option("MySQL").Focus(NavigationMethod.Tab);
        UiHelpers.Pump();

        Assert.Equal("MySQL", ui.Caption.Text);
        var none = ui.None;
        Assert.True(none.IsEffectivelyVisible);
        Assert.Equal("No preview for this option", none.Text);
        Assert.Equal(FontStyle.Italic, none.FontStyle);
        Assert.Equal(BrushColor(ui.View, "ClaudeChat.ForegroundMuted"), ((ISolidColorBrush)none.Foreground!).Color);
        Assert.False(ui.Raw.IsEffectivelyVisible);
        Assert.False(ui.Markdown.IsEffectivelyVisible);

        ui.Option("Other").Focus(NavigationMethod.Tab);                                // "Other" has none either
        UiHelpers.Pump();
        Assert.Equal("Other", ui.Caption.Text);
        Assert.True(ui.None.IsEffectivelyVisible);

        ui.Option("PostgreSQL").Focus(NavigationMethod.Tab);
        UiHelpers.Pump();
        Assert.False(ui.None.IsEffectivelyVisible);
        Assert.True(ui.Raw.IsEffectivelyVisible);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_preview_without_a_fence_is_raw_mono_text_and_with_one_is_markdown()
    {
        var ui = Opening(RawAndFenced);

        var raw = ui.Raw;
        Assert.True(raw.IsEffectivelyVisible);
        Assert.Equal("<b>x</b>\n# not a heading", raw.Text);                            // the HTML as text, no markdown either
        Assert.Equal(Resource(ui.View, "ClaudeChat.MonoFontFamily"), raw.FontFamily);
        Assert.Equal((double)Resource(ui.View, "ClaudeChat.EditorFontSize"), raw.FontSize);
        Assert.Equal(TextWrapping.NoWrap, raw.TextWrapping);
        Assert.False(raw.IsTabStop);
        Assert.False(ui.Markdown.IsEffectivelyVisible);

        ui.Option("Fenced").Focus(NavigationMethod.Tab);
        UiHelpers.Pump();
        var markdown = ui.Markdown;
        Assert.True(markdown.IsEffectivelyVisible);
        Assert.Equal("Intro line\n```sql\nselect 1;\n```", markdown.Markdown);
        Assert.Contains("Intro line", UiHelpers.MarkdownText(markdown));                // drawn as the replies are
        Assert.DoesNotContain("```sql", UiHelpers.MarkdownText(markdown));
        Assert.False(ui.Raw.IsEffectivelyVisible);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_caption_is_the_highlighted_label_and_the_region_is_named()
    {
        var ui = Opening();
        var view = ui.View;

        var caption = ui.Caption;
        Assert.Equal("PostgreSQL", caption.Text);
        Assert.Equal((double)Resource(view, "ClaudeChat.QuestionSmallFontSize"), caption.FontSize);
        Assert.Equal(BrushColor(view, "ClaudeChat.ForegroundMuted"), ((ISolidColorBrush)caption.Foreground!).Color);
        Assert.Equal(new Thickness(8, 4), caption.Padding);                            // 4 px 8 px

        var box = ui.Box;
        Assert.Equal(new Thickness(1), box.BorderThickness);
        Assert.Equal(BrushColor(view, "ClaudeChat.InputBorder"), ((ISolidColorBrush)box.BorderBrush!).Color);
        Assert.Equal(BrushColor(view, "ClaudeChat.CodeBlockBackground"), ((ISolidColorBrush)box.Background!).Color);
        Assert.Equal(new CornerRadius(4), box.CornerRadius);
        Assert.Equal(new Thickness(8, 0, 8, 8), box.Padding);                          // 0 8 px 8 px
        Assert.True(ui.BoundsIn(caption).Y <= ui.BoundsIn(ui.Region).Y);              // over the content, out of its scroll

        ui.Option("SQLite").Focus(NavigationMethod.Tab);
        UiHelpers.Pump();
        var region = ui.Region;
        Assert.Equal("SQLite", ui.Caption.Text);
        Assert.Equal("Preview: SQLite", AutomationProperties.GetName(region));
        Assert.True(region.Focusable);                                                 // by code only
        Assert.False(region.IsTabStop);
        Assert.True(region.Focus());
        Assert.Same(region, UiHelpers.Focused(ui.Window));

        ui.Option("Other").Focus(NavigationMethod.Tab);
        UiHelpers.Pump();
        Assert.Equal("Preview: Other", AutomationProperties.GetName(ui.Region));
        ui.Window.Close();

        // Tab goes from the last option to "Submit answers" (which can send: the only question has its answer), over the preview
        var one = Opening(FiveLines);
        UiHelpers.Click(one.Window, one.Option("SQLite"));
        Assert.True(one.Submit.IsEnabled);
        one.Option("Other").Focus(NavigationMethod.Tab);
        UiHelpers.Press(one.Window, Key.Tab);
        Assert.Same(one.Submit, UiHelpers.Focused(one.Window));
        one.Window.Close();
    }

    [AvaloniaFact]
    public void A_new_highlight_scrolls_the_preview_back_to_the_top()
    {
        var ui = Opening(LongPreviews());
        var region = ui.Region;
        Assert.True(region.Extent.Height > region.Viewport.Height + 40, "the preview should scroll down");
        Assert.True(region.Extent.Width > region.Viewport.Width + 40, "the preview should scroll sideways");
        region.Offset = new Vector(30, 40);
        UiHelpers.Pump();
        Assert.Equal(new Vector(30, 40), region.Offset);

        ui.Option("Second").Focus(NavigationMethod.Tab);
        UiHelpers.Pump();

        Assert.Equal("Second", ui.Caption.Text);
        Assert.Equal(default, ui.Region.Offset);                                       // at the top and the left
        ui.Window.Close();
    }

    // ---- its heights ----

    [AvaloniaFact]
    public void The_heights_follow_the_view()
    {
        // lines = 5 + 1 = 6; the em is the card's 14.3 px: 6 × 1.3em + 3em = 154.44
        var wide = Opening(FiveLines, height: 1000);
        Assert.Equal(1000, wide.View.Bounds.Height, 1);
        Assert.Equal(154.44, wide.Box.MinHeight, 2);                                   // min(lines × 1.3em + 3em, 40 % of the view)
        Assert.Equal(400, wide.Area.MaxHeight, 2);                                     // the options up to 40 % of the view
        Assert.Equal(0, wide.Area.MinHeight);
        Assert.True(wide.Box.Bounds.Height >= 154.44 - 0.01);
        wide.Window.Close();

        var narrow = Opening(FiveLines, width: 500, height: 1000);
        Assert.Equal(1000, narrow.View.Bounds.Height, 1);
        Assert.Equal(585.6, narrow.Block.MaxHeight, 2);                                // 70 % of the view less 8em
        Assert.Equal(100.1, narrow.Area.MinHeight, 2);                                 // min(7em, 13 %)
        Assert.Equal(300, narrow.Area.MaxHeight, 2);                                   // 30 %
        Assert.Equal(114.4, narrow.Box.MinHeight, 2);                                  // min(8em, 13 %)
        Near(154.44, narrow.Box.Bounds.Height);                                        // its base: min(lines × 1.3em + 3em, 35 %)
        narrow.Window.Close();

        // in a low view, the block gives way: the options and the preview down to their least
        var low = Opening(FiveLines, width: 500, height: 400);
        var block = low.Block;
        Assert.Equal(400 * 0.7 - 8 * 14.3, block.MaxHeight, 2);
        Assert.True(block.Bounds.Height <= block.MaxHeight + 0.5, $"the block is {block.Bounds.Height} px");
        Assert.True(low.Box.Bounds.Height >= low.Box.MinHeight - 0.5);
        Assert.True(low.Area.Bounds.Height >= low.Area.MinHeight - 0.5);
        low.Window.Close();
    }

    [AvaloniaFact]
    public void The_preview_moves_when_the_view_crosses_576_px()
    {
        var ui = Opening(FiveLines, width: 1000);
        UiHelpers.Click(ui.Window, ui.Option("SQLite"));
        var draft = ui.Card.Draft;
        Assert.Equal("SQLite", ui.Caption.Text);

        void Kept(string when)
        {
            Assert.Same(draft, ui.Card.Draft);
            Assert.Equal(new[] { "SQLite" }, ui.Card.Draft!.Chosen(0));
            Assert.True(ui.Option("SQLite").IsChecked, when);
            Assert.Equal("SQLite", ui.Caption.Text);
            Assert.Equal(new[] { "SQLite" }, ui.Highlighted);
        }

        ui.Window.Width = 500;
        UiHelpers.Pump();
        Assert.Equal(500, ui.View.Bounds.Width, 1);
        Assert.True(ui.BoundsIn(ui.Box).Y >= ui.BoundsIn(ui.Area).Bottom - 0.5, "under the options");
        Kept("under");

        ui.Window.Width = 1000;
        UiHelpers.Pump();
        Assert.True(ui.BoundsIn(ui.Box).X >= ui.BoundsIn(ui.Area).Right - 8.5, "beside them again");
        Kept("beside");
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }

    // ---- what is on its way ----

    [AvaloniaFact]
    public void A_withdrawn_request_leaves_no_preview_change_behind()
    {
        var clock = new ManualClock();
        var c = new ChatConversation();
        var ui = Open(c, clock);
        c.Apply(Asked("q1"));
        UiHelpers.Pump();
        ui.Hover(ui.Option("SQLite"));                                                 // the change is on its way
        Assert.True(ui.Card.NeedsTicks);

        c.AppendLine("{\"type\":\"control_cancel_request\",\"request_id\":\"q1\"}");
        c.Apply(Asked("q2"));
        UiHelpers.Pump();
        Assert.Equal("q2", ui.Prompt.Request!.RequestId);
        Assert.False(ui.Card.NeedsTicks);                                              // nor does its row, under the mouse at rest

        clock.Advance(150);
        ui.Prompt.Tick();
        UiHelpers.Pump();
        Assert.Equal("PostgreSQL", ui.Caption.Text);                                   // the next request opens on its first
        Assert.Equal(new[] { "PostgreSQL" }, ui.Highlighted);
        Assert.False(ui.Card.NeedsTicks);
        Assert.Contains(FirstQuestion, ui.Texts);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void The_mouse_moves_only_the_preview_and_the_keyboard_comes_back_on_the_choice()
    {
        var clock = new ManualClock();
        var ui = Opening(FiveLines, clock);
        clock.Advance(500);                                                            // after the pause: Enter counts
        ui.Prompt.Tick();
        UiHelpers.Click(ui.Window, ui.Option("SQLite"));                               // chosen, with the keyboard on it
        Assert.Same(ui.Option("SQLite"), UiHelpers.Focused(ui.Window));

        ui.Hover(ui.Option("PostgreSQL"));                                             // the mouse rests on another option
        clock.Advance(150);
        ui.Prompt.Tick();
        Assert.Equal("PostgreSQL", ui.Caption.Text);                                   // the preview follows it...
        Assert.Same(ui.Option("SQLite"), UiHelpers.Focused(ui.Window));               // ...and nothing else

        ui.Window.Content = null;                                                      // the keyboard given back
        UiHelpers.Pump();
        ui.Window.Content = ui.View;
        UiHelpers.Pump();
        Assert.Same(ui.Option("SQLite"), UiHelpers.Focused(ui.Window));               // on the choice, not where the mouse was
        Assert.Equal("SQLite", ui.Caption.Text);                                       // and the preview with it

        clock.Advance(500);                                                            // the pause of the card come back
        ui.Prompt.Tick();
        UiHelpers.Press(ui.Window, Key.Enter);                                         // Enter on the chosen option of the last question
        Assert.Equal(new[] { "SQLite" }, ui.Card.Draft!.Chosen(0));
        var answer = Assert.Single(ui.Answers);
        Assert.Equal(new[] { new QuestionAnswer(FirstQuestion, "SQLite") }, answer.Answers);
        ui.Window.Close();
    }

    [AvaloniaFact]
    public void A_change_on_its_way_is_dropped_when_the_view_goes_away_and_the_highlight_stays()
    {
        var clock = new ManualClock();
        var ui = Opening(clock: clock);
        ui.Option("SQLite").Focus(NavigationMethod.Tab);                               // the keyboard moved off the first option
        UiHelpers.Pump();
        Assert.Equal("SQLite", ui.Caption.Text);

        void Stayed(string when)
        {
            clock.Advance(150);                                                        // the change would be due by now
            ui.Prompt.Tick();
            UiHelpers.Pump();
            Assert.Equal("SQLite", ui.Caption.Text);
            Assert.Equal(new[] { "SQLite" }, ui.Highlighted);
            Assert.False(ui.Card.NeedsTicks, when);
        }

        ui.Hover(ui.Option("MySQL"));                                                  // on its way...
        Assert.True(ui.Card.NeedsTicks);
        ui.View.IsReadOnly = true;                                                     // ...when the view goes read-only
        UiHelpers.Pump();
        ui.View.IsReadOnly = false;
        UiHelpers.Pump();
        Stayed("after read-only");

        ui.Hover(ui.Option("MySQL"));                                                  // on its way...
        Assert.True(ui.Card.NeedsTicks);
        ui.Window.Content = null;                                                      // ...when the view leaves the window
        UiHelpers.Pump();
        ui.Window.Content = ui.View;
        UiHelpers.Pump();
        Stayed("after leaving the window");
        Assert.Same(ui.Option("SQLite"), UiHelpers.Focused(ui.Window));               // the keyboard comes back where it was
        Assert.Empty(ui.Answers);
        ui.Window.Close();
    }
}
