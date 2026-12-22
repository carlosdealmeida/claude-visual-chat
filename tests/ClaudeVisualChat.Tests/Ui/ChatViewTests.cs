using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Automation;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using ClaudeVisualChat.Controls;
using Xunit;
using Xunit.Abstractions;
using ClaudeCliProtocol;
using AssistantBlock = ClaudeCliProtocol.AssistantBlock;
using TextContentBlock = ClaudeCliProtocol.TextContentBlock;
using ThinkingBlock = ClaudeCliProtocol.ThinkingBlock;
using ToolResultBlock = ClaudeCliProtocol.ToolResultBlock;
using ToolUseBlock = ClaudeCliProtocol.ToolUseBlock;
using UserBlock = ClaudeCliProtocol.UserBlock;

namespace ClaudeVisualChat.Tests.Ui;

public class ChatViewTests
{
    private readonly ITestOutputHelper _output;

    public ChatViewTests(ITestOutputHelper output)
    {
        _output = output;
    }

    public static IEnumerable<object[]> Recordings =>
        FixtureFiles.Scenarios.SelectMany(s => new[] { new object[] { s, "stream" }, new object[] { s, "transcript" } });

    private static JsonElement J(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static (ClaudeChatView View, Window Window) Open(ChatConversation conversation, ChatStrings? strings = null)
    {
        var view = new ClaudeChatView { Conversation = conversation };
        if (strings != null) view.Strings = strings;
        return (view, UiHelpers.Show(view));
    }

    private static ToolCallView ViewOf(Visual root, ToolCallItem item) =>
        root.GetVisualDescendants().OfType<ToolCallView>().Single(v => ReferenceEquals(v.DataContext, item));

    [AvaloniaTheory]
    [InlineData("stream")]
    [InlineData("transcript")]
    public void A_command_stopped_while_it_ran_says_Stopped_and_none_of_the_claudes_words(string source)
    {
        var c = UiHelpers.Recording("stopped-while-running", source);
        var tool = c.Items.OfType<ToolCallItem>().Single(t => t.Name == "Bash");
        var (view, window) = Open(c);

        var row = ViewOf(view, tool);
        var texts = UiHelpers.Texts(row);
        Assert.Single(texts, view.Strings.ToolStopped);
        Assert.DoesNotContain(texts, t => t.Contains("doesn't want to proceed") || t.Contains("Correction to the text"));
        var carrier = row.GetVisualDescendants().OfType<ChatTimelineRow>().First();
        Assert.Contains("stopped", carrier.Classes);
        Assert.DoesNotContain("rejected", carrier.Classes);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("Edit", "{\"file_path\":\"a.cs\",\"old_string\":\"a\",\"new_string\":\"a\\nb\"}", true)]
    [InlineData("MultiEdit", "{\"file_path\":\"a.cs\",\"edits\":[{\"old_string\":\"a\",\"new_string\":\"a\\nb\"}]}", true)]
    [InlineData("Write", "{\"file_path\":\"a.cs\",\"content\":\"a\\nb\"}", false)]
    public void A_stopped_edit_says_stopped_and_no_line_count(string name, string input, bool diff)
    {
        var c = new ChatConversation();
        foreach (var id in new[] { "stopped", "done" }) c.Apply(new AssistantBlock("m1", null, new ToolUseBlock(id, name, J(input))));
        c.Apply(new UserBlock(null, new ToolResultBlock("stopped", "[skipped]", true) { NonExecutionKind = "cancelled" }, null, false, false));
        c.Apply(new UserBlock(null, new ToolResultBlock("done", "ok", false), null, false, false));
        var tools = c.Items.OfType<ToolCallItem>().ToList();
        var (view, window) = Open(c);

        static bool Counts(string text) => text.StartsWith("Added ") || text.StartsWith("Removed ") || text.StartsWith("Modified") || text == "2 lines";
        var stopped = UiHelpers.Texts(ViewOf(view, tools[0]));
        Assert.Single(stopped, view.Strings.ToolStopped);
        Assert.DoesNotContain(stopped, Counts);
        Assert.Contains(UiHelpers.Texts(ViewOf(view, tools[1])), Counts); // the same call, done, still says it
        // what it was going to write stays on screen
        if (diff) Assert.Single(ViewOf(view, tools[0]).GetVisualDescendants().OfType<DiffView>());
        window.Close();
    }

    private static IBrush? DotFill(Visual root, ToolCallItem item) =>
        ViewOf(root, item).GetVisualDescendants().OfType<Ellipse>().First().Fill;

    private static object? Resource(Control view, string key) =>
        view.TryFindResource(key, out var value) ? value : null;

    private static ChatConversation BashWithOutput(string output)
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", "Bash", J("{\"command\":\"seq 10000\"}"))));
        c.Apply(new UserBlock(null, new ToolResultBlock("t1", output, false), null, false, false));
        return c;
    }

    // ---- the recordings ----

    [AvaloniaTheory]
    [MemberData(nameof(Recordings))]
    public void Renders_every_fixture(string scenario, string source)
    {
        TestLog.Instance.Clear();
        var conversation = UiHelpers.Recording(scenario, source);
        var (view, window) = Open(conversation);

        // Recordings without a tool call (commands, effort) only have to open without logging errors.
        var first = conversation.Items.OfType<ToolCallItem>().FirstOrDefault();
        if (first is { Name: AskUserQuestion.ToolName })
        {
            // a question's row has no summary: its title and its state line ("Answered · 2 questions") say what it was
            UiHelpers.ItemList(view).ScrollIntoView(first);
            UiHelpers.Pump();
            var row = QuestionRow.Of(first);
            var strings = ChatStrings.English;
            var state = row.State switch
            {
                QuestionState.Answered => strings.QuestionAnswered,
                QuestionState.Declined => strings.QuestionDeclined,
                QuestionState.NoAnswer => strings.QuestionNoAnswer,
                QuestionState.SessionEnded => strings.QuestionSessionEnded,
                _ => null, // every recording ends with its question over
            };
            Assert.NotNull(state);
            var count = Assert.IsAssignableFrom<IReadOnlyList<AskedQuestion>>(row.Questions).Count;
            var texts = UiHelpers.Texts(view);
            Assert.Contains(count == 1 ? strings.QuestionTitle : strings.QuestionsTitle, texts);
            Assert.Contains(state + " · " + strings.FormatQuestionCount(count), texts);
        }
        else if (first != null)
        {
            Assert.NotEqual("", first.Summary);
            UiHelpers.ItemList(view).ScrollIntoView(first);
            UiHelpers.Pump();

            // as the row shows it: a summary that fits is unchanged, a long one (a Workflow script) is clipped like the row's
            Assert.Contains(ChatText.ClipLines(first.Summary, ToolCallView.BoxLines, ToolCallView.MaxLineChars), UiHelpers.Texts(view));
        }
        else
        {
            UiHelpers.Pump();
        }

        Assert.Empty(TestLog.Instance.Entries);
        window.Close();
    }

    // ---- texts ----

    [AvaloniaFact]
    public void Strings_switch_language()
    {
        var c = new ChatConversation();
        c.Items.Add(new NoticeItem(NoticeKind.Interrupted));
        c.Items.Add(new ThinkingItem());
        c.Items.Add(new ToolCallItem { Name = "Write", Summary = "a.txt", Status = ToolStatus.Rejected });
        var (view, window) = Open(c, ChatStrings.PortugueseBrazil);

        var texts = UiHelpers.Texts(view);
        Assert.Contains("Interrompido", texts);
        Assert.Contains("Pensando", texts);
        Assert.DoesNotContain("Recusado", texts); // a refused tool says it with its dot, not with a word

        view.Strings = ChatStrings.English;
        UiHelpers.Pump();

        texts = UiHelpers.Texts(view);
        Assert.Contains("Interrupted", texts);
        Assert.Contains("Thinking", texts);
        Assert.DoesNotContain("Rejected", texts);
        Assert.DoesNotContain("Interrompido", texts);
        window.Close();
    }

    [AvaloniaFact]
    public void Notices_use_their_texts_and_a_failed_turn_is_red()
    {
        var c = new ChatConversation();
        foreach (NoticeKind kind in Enum.GetValues(typeof(NoticeKind))) c.Items.Add(new NoticeItem(kind));
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(view);
        Assert.Contains("Interrupted", texts);
        Assert.Contains("Tool interrupted", texts);
        Assert.Contains("Conversation compacted", texts);
        Assert.Contains("Retrying the API request…", texts);
        var failed = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "The turn ended with an error");
        Assert.Same(Resource(view, "ClaudeChat.Error"), failed.Foreground);
        var compacted = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Conversation compacted");
        Assert.Same(Resource(view, "ClaudeChat.ForegroundMuted"), compacted.Foreground);
        window.Close();
    }

    // ---- the scroll bar ----

    /// <summary>A list long enough to scroll, in a window that may bring its own theme for the standard controls.</summary>
    private static (ClaudeChatView View, Window Window, ScrollBar Bar) OpenLongList(Avalonia.Styling.IStyle? theme = null, bool allowAutoHide = true)
    {
        var c = new ChatConversation();
        for (var i = 0; i < 80; i++) c.Items.Add(new NoticeItem(NoticeKind.Compacted));
        var view = new ClaudeChatView { Conversation = c };
        var window = new Window { Width = UiHelpers.Width, Height = UiHelpers.Height };
        if (theme != null) window.Styles.Add(theme); // before the view comes in, which takes its controls' themes then
        window.Content = view;
        UiHelpers.Scroller(view).AllowAutoHide = allowAutoHide;
        window.Show();
        UiHelpers.Pump();
        var scroller = UiHelpers.Scroller(view);
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height, "the list scrolls");
        var bar = scroller.GetVisualDescendants().OfType<ScrollBar>()
            .Single(b => b.Orientation == Avalonia.Layout.Orientation.Vertical && ReferenceEquals(b.TemplatedParent, scroller));
        Assert.True(bar.IsVisible);
        return (view, window, bar);
    }

    private static double Left(Visual visual, Visual root) => visual.TranslatePoint(default, root)!.Value.X;

    private static double Right(Visual visual, Visual root) => visual.TranslatePoint(new Point(visual.Bounds.Width, 0), root)!.Value.X;

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_scroll_bar_drawn_over_the_list_gets_its_room(bool allowAutoHide)
    {
        // Fluent draws its bar over the content, hiding itself or not (11.0 keeps the content under it either way):
        // the list leaves it ClaudeChat.ScrollBarGutter
        var (view, window, bar) = OpenLongList(allowAutoHide: allowAutoHide);
        var list = UiHelpers.ItemList(view);
        Assert.Equal(16, list.Margin.Right);
        Assert.True(Right(list, view) <= Left(bar, view) + 0.5, $"the list ends at {Right(list, view)}, the bar starts at {Left(bar, view)}");
        window.Close();
    }

    [AvaloniaFact]
    public void The_conversations_scroll_bar_stays_wide_without_the_pointer_over_it()
    {
        // the extension's bar is always there to grab; Fluent's would shrink to a thread until the pointer comes over it
        var c = new ChatConversation();
        for (var i = 0; i < 80; i++) c.Items.Add(new NoticeItem(NoticeKind.Compacted));
        var view = new ClaudeChatView { Conversation = c };
        var window = UiHelpers.Show(view);
        var scroller = UiHelpers.Scroller(view);
        var bar = scroller.GetVisualDescendants().OfType<ScrollBar>()
            .Single(b => b.Orientation == Avalonia.Layout.Orientation.Vertical && ReferenceEquals(b.TemplatedParent, scroller));

        Assert.False(scroller.AllowAutoHide);
        Assert.True(bar.IsExpanded);
        Assert.Equal(16, UiHelpers.ItemList(view).Margin.Right); // and the list still leaves it its room
        window.Close();
    }

    [AvaloniaFact]
    public void A_style_of_the_app_on_the_view_brings_the_thin_scroll_bar_back()
    {
        var c = new ChatConversation();
        for (var i = 0; i < 80; i++) c.Items.Add(new NoticeItem(NoticeKind.Compacted));
        var view = new ClaudeChatView { Conversation = c };
        view.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.Name(Avalonia.Styling.Selectors.OfType<ScrollViewer>(x), "Scroller"))
        {
            Setters = { new Avalonia.Styling.Setter(ScrollViewer.AllowAutoHideProperty, true) },
        });
        var window = UiHelpers.Show(view);

        Assert.True(UiHelpers.Scroller(view).AllowAutoHide);
        window.Close();
    }

    [AvaloniaFact]
    public void The_scroll_bar_of_the_touch_layout_still_hides_itself()
    {
        var c = new ChatConversation();
        for (var i = 0; i < 80; i++) c.Items.Add(new NoticeItem(NoticeKind.Compacted));
        var view = UiHelpers.TouchView(c);
        var window = UiHelpers.ShowPhone(view);

        Assert.True(UiHelpers.Scroller(view).AllowAutoHide);
        window.Close();
    }

    [AvaloniaFact]
    public void A_scroll_bar_beside_the_list_takes_its_room_once()
    {
        // Simple's bar has a column of its own: the list goes up to it, with no room kept twice
        var (view, window, bar) = OpenLongList(new Avalonia.Themes.Simple.SimpleTheme());
        var list = UiHelpers.ItemList(view);
        Assert.Equal(0, list.Margin.Right);
        Assert.Equal(Left(bar, view), Right(list, view), 1);
        window.Close();
    }

    // ---- tool calls ----

    [AvaloniaFact]
    public void Huge_tool_output_opens_fast_and_shows_its_first_lines_cut()
    {
        var output = string.Join("\n", Enumerable.Range(1, 10000).Select(i => "line " + i));
        Open(BashWithOutput("warm\nup")).Window.Close();

        var c = BashWithOutput(output);
        var view = new ClaudeChatView { Conversation = c };
        var window = new Window { Width = UiHelpers.Width, Height = UiHelpers.Height, Content = view };
        var watch = Stopwatch.StartNew();
        window.Show();
        UiHelpers.Pump();
        watch.Stop();
        _output.WriteLine($"10,000 lines of output: {watch.ElapsedMilliseconds} ms");

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"took {watch.ElapsedMilliseconds} ms");
        var texts = UiHelpers.Texts(view);
        Assert.Contains(texts, t => t.EndsWith("line 8", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => t.Contains("line 9"));
        Assert.DoesNotContain(texts, t => t.StartsWith("+", StringComparison.Ordinal) && t.Contains("lines")); // no "+N lines": the cut is the 60 px
        window.Close();
    }

    [AvaloniaFact]
    public void Very_long_lines_are_clipped()
    {
        var c = BashWithOutput(new string('x', 200_000));
        c.Items.Add(new ToolCallItem
        {
            Name = "Edit", Summary = "min.js", Status = ToolStatus.Succeeded,
            Diff = new[] { new DiffLine(DiffKind.Added, new string('y', 200_000)) },
        });
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(view);
        var output = Assert.Single(texts, t => t.StartsWith("xxx", StringComparison.Ordinal));
        Assert.InRange(output.Length, 100, ToolCallView.MaxLineChars + 1);
        var added = Assert.Single(texts, t => t.StartsWith("yyy", StringComparison.Ordinal)); // the diff's colors tell it was added
        Assert.InRange(added.Length, 100, ToolCallView.MaxLineChars + 1);
        window.Close();
    }

    [Theory]
    [InlineData("", 8, 4, "")]
    [InlineData("a\r\nb\r\nc", 8, 4, "a\nb\nc")]
    [InlineData("a\nb\n", 8, 4, "a\nb\n")]
    [InlineData("1\n2\n3\n4", 2, 4, "1\n2")]
    [InlineData("abcdef\nxy", 8, 4, "abcd…\nxy")]
    [InlineData("abc😀z", 1, 4, "abc…")] // never half of a surrogate pair
    public void Clip_lines_keeps_the_first_lines_each_cut(string text, int lines, int chars, string expected) =>
        Assert.Equal(expected, ChatText.ClipLines(text, lines, chars));

    [AvaloniaFact]
    public void Tool_rows_show_status_diff_todos_and_mcp_name()
    {
        var edit = new ToolCallItem
        {
            Name = "MultiEdit", Summary = "src/a.cs", Status = ToolStatus.Succeeded, ResultText = "updated",
            Diff = new[]
            {
                new DiffLine(DiffKind.Gap, "+4"),
                new DiffLine(DiffKind.Context, "ctx"),
                new DiffLine(DiffKind.Removed, "old"),
                new DiffLine(DiffKind.Added, "new"),
                new DiffLine(DiffKind.Gap, ""),
                new DiffLine(DiffKind.Added, "more"),
            },
        };
        var todos = new ToolCallItem
        {
            Name = "TodoWrite", Status = ToolStatus.Running,
            Todos = new[]
            {
                new TodoEntry("plan", TodoStatus.Completed),
                new TodoEntry("build", TodoStatus.InProgress),
                new TodoEntry("ship", TodoStatus.Pending),
            },
        };
        var mcp = new ToolCallItem
        {
            Name = "mcp__github__search_issues", Summary = "crash", Status = ToolStatus.Failed, ResultText = "boom",
        };
        var rejected = new ToolCallItem
        {
            Name = "Write", Summary = "b.txt", Status = ToolStatus.Rejected, ResultText = "The user doesn't want to proceed",
        };
        var c = new ChatConversation();
        foreach (var item in new[] { edit, todos, mcp, rejected }) c.Items.Add(item);
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(ViewOf(view, edit));
        Assert.Contains("MultiEdit", texts);
        Assert.Contains("src/a.cs", texts);
        Assert.Contains("+4 lines", texts);
        Assert.Contains("ctx", texts); // the diff's text as written; the colors tell old and new
        Assert.Contains("old", texts);
        Assert.Contains("new", texts);
        Assert.Contains("more", texts);
        Assert.Contains("⋯", texts);
        Assert.DoesNotContain("updated", texts); // a diff stands for the output
        Border Tint(string kind) => ViewOf(view, edit).GetVisualDescendants().OfType<Border>()
            .First(b => b.Classes.Contains("ClaudeChatDiffLine") && b.Classes.Contains(kind));
        Assert.Same(Resource(view, "ClaudeChat.DiffRemoved"), Tint("removed").Background);
        Assert.Same(Resource(view, "ClaudeChat.DiffAdded"), Tint("added").Background);

        // the extension's to-do boxes: checked when done, a star while doing, empty before
        texts = UiHelpers.Texts(ViewOf(view, todos));
        foreach (var expected in new[] { "✓", "plan", "✽", "build", "ship" }) Assert.Contains(expected, texts);

        texts = UiHelpers.Texts(ViewOf(view, mcp));
        Assert.Contains("GitHub [search_issues]", texts);
        Assert.Contains("boom", texts);

        texts = UiHelpers.Texts(ViewOf(view, rejected));
        Assert.DoesNotContain("Rejected", texts); // the extension never writes it
        Assert.DoesNotContain(texts, t => t.StartsWith("The user", StringComparison.Ordinal));

        // the extension's dot colors
        Assert.Same(Resource(view, "ClaudeChat.DotSucceeded"), DotFill(view, edit));
        Assert.Same(Resource(view, "ClaudeChat.Dot"), DotFill(view, todos));
        Assert.Same(Resource(view, "ClaudeChat.DotFailed"), DotFill(view, mcp));
        Assert.Same(Resource(view, "ClaudeChat.DotFailed"), DotFill(view, rejected)); // red, like an error

        mcp.Status = ToolStatus.Succeeded; // the dot follows the item
        UiHelpers.Pump();
        Assert.Same(Resource(view, "ClaudeChat.DotSucceeded"), DotFill(view, mcp));
        window.Close();
    }

    private static ClaudeChatView OpenIn(ChatConversation c, bool touch)
    {
        var view = touch ? UiHelpers.TouchView(c) : new ClaudeChatView { Conversation = c };
        if (touch) UiHelpers.ShowPhone(view);
        else UiHelpers.Show(view);
        return view;
    }

    /// <summary>The dot of a tool call that the layout draws: the timeline's on the desktop, the header's in the touch layout.</summary>
    private static Ellipse VisibleDot(Visual root, ToolCallItem item) =>
        ViewOf(root, item).GetVisualDescendants().OfType<Ellipse>().First(e => e.IsEffectivelyVisible);

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_stopped_tool_has_the_stopped_class_and_says_Stopped(bool touch)
    {
        var stopped = new ToolCallItem
        {
            Name = "Read", Summary = "a.txt", Status = ToolStatus.Stopped,
            ResultText = "[Tool call skipped: the turn paused before this call ran. Nothing refused it and it had no effects; re-run it if still needed.]",
        };
        var c = new ChatConversation();
        c.Items.Add(stopped);
        var view = OpenIn(c, touch);

        var row = ViewOf(view, stopped);
        // the timeline's row carries the state on the desktop, the header's own dot in the touch layout
        var dot = VisibleDot(view, stopped);
        var carrier = touch ? (StyledElement)dot : row.GetVisualDescendants().OfType<ChatTimelineRow>().First();
        Assert.Contains("stopped", carrier.Classes);
        Assert.DoesNotContain("failed", carrier.Classes);
        Assert.DoesNotContain("rejected", carrier.Classes);
        var texts = UiHelpers.Texts(row);
        Assert.Contains(view.Strings.ToolStopped, texts);
        Assert.DoesNotContain(texts, t => t.Contains("[Tool call skipped"));
    }

    [AvaloniaFact]
    public void A_stopped_notebook_edit_says_only_Stopped()
    {
        var stopped = new ToolCallItem { Name = "NotebookEdit", Summary = "n.ipynb", Status = ToolStatus.Stopped };
        var c = new ChatConversation();
        c.Items.Add(stopped);
        var view = OpenIn(c, false);

        var texts = UiHelpers.Texts(ViewOf(view, stopped));
        Assert.Single(texts, view.Strings.ToolStopped);
        Assert.DoesNotContain(view.Strings.NotebookPending, texts);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_rejected_tool_has_a_red_dot_and_no_rejected_label(bool touch)
    {
        var rejected = new ToolCallItem
        {
            Name = "Write", Summary = "b.txt", Status = ToolStatus.Rejected, ResultText = "The user doesn't want to proceed",
        };
        var failed = new ToolCallItem { Name = "Write", Summary = "c.txt", Status = ToolStatus.Failed, ResultText = "boom" };
        var c = new ChatConversation();
        c.Items.Add(rejected);
        c.Items.Add(failed);
        var view = OpenIn(c, touch);

        var texts = UiHelpers.Texts(ViewOf(view, rejected));
        Assert.DoesNotContain(ChatStrings.English.ToolRejected, texts);
        Assert.DoesNotContain(ChatStrings.PortugueseBrazil.ToolRejected, texts);
        var red = Resource(view, "ClaudeChat.DotFailed");
        Assert.Same(red, VisibleDot(view, rejected).Fill);
        Assert.Same(VisibleDot(view, failed).Fill, VisibleDot(view, rejected).Fill); // red like an error
        Assert.NotSame(Resource(view, "ClaudeChat.DotRejected"), VisibleDot(view, rejected).Fill);
        Assert.Equal(ToolStatus.Rejected, rejected.Status); // the model still tells them apart
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_tool_cut_by_stop_turns_red_when_the_session_stops(bool touch)
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", "Bash", J("{\"command\":\"sleep 60\"}"))));
        var tool = c.Items.OfType<ToolCallItem>().Single();
        var view = OpenIn(c, touch);
        Assert.NotSame(Resource(view, "ClaudeChat.DotFailed"), VisibleDot(view, tool).Fill); // still running: not red

        c.Apply(new UserBlock(null, new ClaudeCliProtocol.TextContentBlock("[Request interrupted by user for tool use]"), null, false, false));
        c.Apply(new ClaudeCliProtocol.TurnCompleted("error_during_execution", true, 1, null, null, null));
        UiHelpers.Pump();

        Assert.Equal(ToolStatus.Rejected, tool.Status);
        Assert.Same(Resource(view, "ClaudeChat.DotFailed"), VisibleDot(view, tool).Fill);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_interrupted_line_reads_interrupted_without_a_dot(bool touch)
    {
        var c = new ChatConversation();
        c.Items.Add(new UserMessageItem("do it"));
        c.Items.Add(new NoticeItem(NoticeKind.Interrupted));
        c.Items.Add(new NoticeItem(NoticeKind.ToolInterrupted));
        var view = OpenIn(c, touch);
        var strings = touch ? ChatStrings.PortugueseBrazil : ChatStrings.English;

        foreach (var (kind, text) in new[] { (NoticeKind.Interrupted, strings.Interrupted), (NoticeKind.ToolInterrupted, strings.ToolInterrupted) })
        {
            var line = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == text);
            Assert.Equal(text, strings.Notice(kind));
            Assert.Equal(FontStyle.Italic, line.FontStyle);
            Assert.Same(Resource(view, "ClaudeChat.ForegroundMuted"), line.Foreground);
            Assert.Equal(new Thickness(0, 8), line.Margin);                                  // 8 px over and under, no indent
            Assert.Equal(Avalonia.Layout.HorizontalAlignment.Stretch, line.HorizontalAlignment);
            // a plain line: no timeline row (so no dot), no bubble around it
            Assert.DoesNotContain(line.GetVisualAncestors(), a => a is ChatTimelineRow || a is Border b && b.Classes.Contains("ClaudeChatUser"));
            var holder = line.GetVisualAncestors().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First();
            Assert.Equal(0, line.TranslatePoint(default, holder)!.Value.X, 1);              // starts at the column's edge
            Assert.Equal(holder.Bounds.Width, line.Bounds.Width, 1);                        // and spans it
            Assert.DoesNotContain(holder.GetVisualDescendants(), d => d is Ellipse);
        }
    }

    [AvaloniaFact]
    public void Read_and_agent_output_shows_only_when_something_went_wrong()
    {
        // like the extension: a Read that worked does not echo the file, nor a subagent its launch details
        var edit = UiHelpers.Recording("edit", "stream");
        var read = edit.Items.OfType<ToolCallItem>().First(t => t.Name == "Read");
        Assert.Contains("line one", read.ResultText);
        var (view, window) = Open(edit);
        var texts = UiHelpers.Texts(ViewOf(view, read));
        Assert.Contains("notes.md", texts);
        Assert.DoesNotContain(texts, t => t.Contains("line one"));
        window.Close();

        var subagent = UiHelpers.Recording("subagent", "stream");
        var agent = subagent.Items.OfType<ToolCallItem>().Single();
        Assert.False(string.IsNullOrEmpty(agent.ResultText));
        (view, window) = Open(subagent);
        UiHelpers.ItemList(view).ScrollIntoView(agent);
        UiHelpers.Pump();
        Assert.DoesNotContain(UiHelpers.Texts(ViewOf(view, agent)), t => t.Contains(agent.ResultText!.Split('\n')[0]));
        window.Close();

        var error = UiHelpers.Recording("error", "stream");
        var failed = error.Items.OfType<ToolCallItem>().Single(t => t.Name == "Read");
        Assert.Equal(ToolStatus.Failed, failed.Status);
        (view, window) = Open(error);
        UiHelpers.ItemList(view).ScrollIntoView(failed);
        UiHelpers.Pump();
        Assert.Contains(UiHelpers.Texts(ViewOf(view, failed)), t => t.StartsWith("File does not exist", StringComparison.Ordinal));
        window.Close();

        // a subagent call never has an OUT row, even when it failed: like the extension's (a background one says why on its line)
        var c = new ChatConversation();
        c.Items.Add(new ToolCallItem { Name = "Task", Summary = "dig", Status = ToolStatus.Failed, ResultText = "agent crashed" });
        c.Items.Add(new ToolCallItem { Name = "Agent", Summary = "dig", Status = ToolStatus.Succeeded, ResultText = "agentId: 42", HiddenResultLines = 5 });
        (view, window) = Open(c);
        texts = UiHelpers.Texts(view);
        Assert.DoesNotContain("agent crashed", texts);
        Assert.DoesNotContain(view.Strings.ToolOutput, texts);
        Assert.DoesNotContain("agentId: 42", texts);
        Assert.DoesNotContain("+5 lines", texts);
        window.Close();
    }

    [AvaloniaFact]
    public void Subagent_children_expand()
    {
        // a foreground agent keeps its steps behind the arrow (the background one of the recording shows none, see below)
        var c = new ChatConversation();
        foreach (var line in new[]
        {
            AgentMapTests.AgentCall("toolu_fg", "Look around", background: false), AgentMapTests.BashCall("toolu_c1", parent: "toolu_fg"),
        })
        {
            c.AppendLine(line);
        }
        var agent = c.Items.OfType<ToolCallItem>().Single();
        var childSummaries = agent.Children.OfType<ToolCallItem>().Select(t => t.Summary).ToList();
        Assert.NotEmpty(childSummaries);
        var (view, window) = Open(c);
        UiHelpers.ItemList(view).ScrollIntoView(agent);
        UiHelpers.Pump();

        Assert.DoesNotContain(childSummaries[0], UiHelpers.Texts(view));

        agent.IsExpanded = true;
        UiHelpers.Pump();
        var texts = UiHelpers.Texts(ViewOf(view, agent));
        Assert.All(childSummaries, s => Assert.Contains(s, texts));

        // the arrow is a toggle bound both ways
        var header = ViewOf(view, agent).GetVisualDescendants().OfType<ToggleButton>().First();
        header.IsChecked = false;
        UiHelpers.Pump();
        Assert.False(agent.IsExpanded);
        Assert.DoesNotContain(childSummaries[0], UiHelpers.Texts(view));
        window.Close();
    }

    // ---- the Agent row: "Agent:", the prompt in the IN row, the background line (0.6.0) ----

    private static ChatConversation Playing(params string[] lines)
    {
        var c = new ChatConversation();
        foreach (var line in lines) c.AppendLine(line);
        return c;
    }

    /// <summary>The line under a background agent's row, or null when the row has none.</summary>
    private static Panel? AgentLine(Visual root, ToolCallItem item) =>
        ViewOf(root, item).GetVisualDescendants().OfType<Panel>().SingleOrDefault(p => p.Classes.Contains("ClaudeChatAgentLine"));

    private static string AgentLineText(Visual root, ToolCallItem item) =>
        AgentLine(root, item)!.GetVisualDescendants().OfType<TextBlock>().Single().Text ?? "";

    private static Ellipse AgentDot(Visual root, ToolCallItem item) =>
        AgentLine(root, item)!.GetVisualDescendants().OfType<Ellipse>().Single();

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_agent_row_reads_agent_colon_and_shows_its_prompt_in_the_in_row(bool touch)
    {
        // eight lines (the JSON's line breaks): past three lines, it opens whole
        var prompt = "Read the three files and summarize them." + string.Concat(Enumerable.Range(2, 7).Select(i => "\\nStep " + i + ": check it again."));
        var c = Playing(AgentMapTests.AgentCall("toolu_fg", "Summarize files", prompt: prompt, background: false));
        c.Items.Add(new ToolCallItem { Name = "Task", Summary = "dig", Status = ToolStatus.Succeeded, Input = J("{\"description\":\"dig\",\"prompt\":\"Dig.\"}") });
        var agent = c.Items.OfType<ToolCallItem>().First();
        var task = c.Items.OfType<ToolCallItem>().Last();
        var view = OpenIn(c, touch);
        var strings = view.Strings;
        var row = ViewOf(view, agent);

        // "Agent:" in bold, with the colon, then the description in the editor's font at .85em
        var name = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ToolName");
        var detail = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "DetailText");
        Assert.Equal("Agent:", name.Text);
        Assert.Equal(FontWeight.Bold, name.FontWeight);
        Assert.Equal("Summarize files", detail.Text);
        Assert.Same(Resource(view, "ClaudeChat.MonoFontFamily"), detail.FontFamily);
        Assert.Equal(0.85, detail.FontSize / name.FontSize, 2);
        Assert.True(Left(detail, row) > Right(name, row));                          // after the name, on its line
        // a Task call has the same header
        Assert.Equal("Agent:", ViewOf(view, task).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ToolName").Text);

        // one box, one IN row with the prompt, cut at 60 px; a long prompt opens whole in place
        var contents = Contents(view, agent);
        var content = Assert.Single(contents);
        Assert.Contains(strings.ToolInput, UiHelpers.Texts(row));
        Assert.DoesNotContain(strings.ToolOutput, UiHelpers.Texts(row));
        Assert.StartsWith("Read the three files", content.GetVisualDescendants().OfType<TextBlock>().Single().Text);
        Assert.True(content.Bounds.Height <= 68.5);
        Assert.Contains("expandable", content.Classes);
        Assert.Null(AgentLine(view, agent));                                       // a foreground agent has no line under it
        Assert.DoesNotContain(row.GetVisualDescendants().OfType<TextBlock>(), t => t.Classes.Contains("ClaudeChatSecondary"));
        agent.IsInputExpanded = true;
        UiHelpers.Pump();
        content = Assert.Single(Contents(view, agent));
        Assert.True(content.Bounds.Height > 68.5);
        Assert.Single(Contents(view, task));                                        // the Task's prompt too

        // its result, even a failure, never makes an OUT row
        c.AppendLine(
            "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":[{\"tool_use_id\":\"toolu_fg\",\"type\":\"tool_result\"," +
            "\"content\":\"The agent crashed\",\"is_error\":true}]},\"parent_tool_use_id\":null,\"session_id\":\"s1\"}");
        UiHelpers.Pump();
        Assert.Equal(ToolStatus.Failed, agent.Status);
        Assert.Single(Contents(view, agent));
        Assert.DoesNotContain(UiHelpers.Texts(ViewOf(view, agent)), t => t.Contains("The agent crashed"));
        WindowOf(view).Close();
    }

    [AvaloniaFact]
    public void The_agent_row_takes_the_prompt_of_the_task_line_when_the_call_has_none()
    {
        var c = Playing(
            AgentMapTests.TaskStarted("ta1", "toolu_a1", "Look", prompt: "Look around the repo."),
            "{\"type\":\"assistant\",\"message\":{\"id\":\"msg_a1\",\"type\":\"message\",\"role\":\"assistant\",\"content\":[{\"type\":\"tool_use\"," +
            "\"id\":\"toolu_a1\",\"name\":\"Agent\",\"input\":{\"description\":\"Look\"}}]},\"parent_tool_use_id\":null,\"session_id\":\"s1\"}");
        var agent = c.Items.OfType<ToolCallItem>().Single();
        var (view, window) = Open(c);
        Assert.Contains("Look around the repo.", UiHelpers.Texts(ViewOf(view, agent)));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_background_agent_keeps_its_row_and_adds_working_in_the_background(bool touch)
    {
        var c = Playing(AgentMapTests.AgentCall("toolu_a1", "Read the logs"), AgentMapTests.TaskStarted("ta1", "toolu_a1", "Read the logs"));
        var agent = c.Items.OfType<ToolCallItem>().Single();
        var view = OpenIn(c, touch);
        var strings = view.Strings;
        string Line(string head) => head + " · " + strings.AgentTasksHint;

        // the row stays (its prompt in the IN row), and the line comes under it: an 8 px green dot, .85em muted at 70 %
        Assert.Single(Contents(view, agent));
        var line = AgentLine(view, agent);
        Assert.NotNull(line);
        Assert.Equal(Line(strings.AgentWorkingInBackground), AgentLineText(view, agent));
        Assert.Equal(touch ? "Trabalhando em segundo plano · digite /tasks para ver a transcrição dele" : "Working in the background · type /tasks to see its transcript",
            AgentLineText(view, agent));
        var dot = AgentDot(view, agent);
        Assert.Equal((8.0, 8.0), (dot.Bounds.Width, dot.Bounds.Height));
        Assert.Same(Resource(view, "ClaudeChat.AgentRunning"), dot.Fill);
        Assert.Equal(1, dot.Opacity);
        Assert.Equal(0.7, line!.Opacity, 2);
        var text = line.GetVisualDescendants().OfType<TextBlock>().Single();
        Assert.Same(Resource(view, "ClaudeChat.ForegroundMuted"), text.Foreground);
        Assert.Equal(0.85, text.FontSize / ViewOf(view, agent).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ToolName").FontSize, 2);
        Assert.True(Left(text, line) > Right(dot, line));                           // the dot first, then the text
        var box = ViewOf(view, agent).GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("ClaudeChatToolBody"));
        Assert.True(line.TranslatePoint(default, view)!.Value.Y >= box.TranslatePoint(new Point(0, box.Bounds.Height), view)!.Value.Y); // under the box

        // its activity, cut at 120 characters; left out when it is the description
        c.AppendLine(AgentMapTests.TaskProgress("ta1", "toolu_a1", "Reading a.txt"));
        UiHelpers.Pump();
        Assert.Equal(Line(strings.AgentWorkingInBackgroundOn.Replace("{0}", "Reading a.txt")), AgentLineText(view, agent));
        var longActivity = new string('x', 130);
        c.AppendLine(AgentMapTests.TaskProgress("ta1", "toolu_a1", longActivity));
        UiHelpers.Pump();
        Assert.Equal(Line(strings.AgentWorkingInBackgroundOn.Replace("{0}", new string('x', 119) + "…")), AgentLineText(view, agent));
        c.AppendLine(AgentMapTests.TaskProgress("ta1", "toolu_a1", "Read the logs"));
        UiHelpers.Pump();
        Assert.Equal(Line(strings.AgentWorkingInBackground), AgentLineText(view, agent));

        // an agent it started fails, then it finishes: the gray dot at 40 %, with the suffix (and the dot of the failure)
        c.AppendLine(AgentMapTests.AgentCall("toolu_kid", "Kid", parent: "toolu_a1"));
        c.AppendLine(AgentMapTests.TaskStarted("tkid", "toolu_kid", "Kid", depth: 2));
        c.AppendLine(AgentMapTests.TaskFinished("tkid", "toolu_kid", "failed", "Boom"));
        c.AppendLine(AgentMapTests.TaskFinished("ta1", "toolu_a1", "completed", "All read"));
        UiHelpers.Pump();
        Assert.Equal(strings.AgentFinished + " · " + strings.AgentNestedFailed + " · " + strings.AgentTasksHint, AgentLineText(view, agent));
        Assert.Same(Resource(view, "ClaudeChat.Error"), AgentDot(view, agent).Fill);
        WindowOf(view).Close();

        // the states one by one: finished, failed (with what it said), stopped
        foreach (var (status, summary, head, brush, opacity) in new[]
        {
            ("completed", "All read", strings.AgentFinished, "ClaudeChat.ForegroundMuted", 0.4),
            ("failed", "Disk full", strings.AgentFailedWith.Replace("{0}", "Disk full"), "ClaudeChat.Error", 1.0),
            ("killed", "Stopped", strings.AgentStopped, "ClaudeChat.Error", 1.0),
        })
        {
            c = Playing(
                AgentMapTests.AgentCall("toolu_a1", "Read the logs"), AgentMapTests.TaskStarted("ta1", "toolu_a1", "Read the logs"),
                AgentMapTests.TaskFinished("ta1", "toolu_a1", status, summary));
            agent = c.Items.OfType<ToolCallItem>().Single();
            view = OpenIn(c, touch);
            Assert.Equal(Line(head), AgentLineText(view, agent));
            Assert.Same(Resource(view, brush), AgentDot(view, agent).Fill);
            Assert.Equal(opacity, AgentDot(view, agent).Opacity, 2);
            WindowOf(view).Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void A_waiting_background_agent_reads_waiting_for_your_permission(bool touch, bool withAgentId)
    {
        // the request of its step: with agent_id (2.1.310), or without it, by the step that asks
        var c = Playing(
            AgentMapTests.AgentCall("toolu_a1", "Write a file"), AgentMapTests.TaskStarted("ta1", "toolu_a1", "Write a file"),
            AgentMapTests.BashCall("toolu_b1", parent: "toolu_a1"));
        var agent = c.Items.OfType<ToolCallItem>().Single();
        var view = OpenIn(c, touch);
        var strings = view.Strings;
        Assert.Equal(strings.AgentWorkingInBackground + " · " + strings.AgentTasksHint, AgentLineText(view, agent));

        c.AppendLine(AgentMapTests.BashRequest("r1", "toolu_b1", withAgentId ? "ta1" : null));
        UiHelpers.Pump();
        Assert.Equal(strings.AgentWaitingForPermission + " · " + strings.AgentTasksHint, AgentLineText(view, agent));
        Assert.Equal(touch ? "Aguardando sua permissão: veja o pedido abaixo · digite /tasks para ver a transcrição dele"
            : "Waiting for your permission: see the request below · type /tasks to see its transcript", AgentLineText(view, agent));
        Assert.Same(Resource(view, "ClaudeChat.AgentWaiting"), AgentDot(view, agent).Fill);
        Assert.Equal(Color.Parse("#3B82F6"), ((ISolidColorBrush)AgentDot(view, agent).Fill!).Color);
        Assert.True(UiHelpers.Prompt(view).IsEffectivelyVisible);                   // the request is below, in the usual card

        // an agent it started waits too: both in one sentence
        c.AppendLine(AgentMapTests.AgentCall("toolu_kid", "Kid", parent: "toolu_a1"));
        c.AppendLine(AgentMapTests.TaskStarted("tkid", "toolu_kid", "Kid", depth: 2));
        c.AppendLine(AgentMapTests.BashRequest("r2", "toolu_kb", "tkid"));
        UiHelpers.Pump();
        Assert.Equal(strings.AgentWaitingAlongWithNested + " · " + strings.AgentTasksHint, AgentLineText(view, agent));

        // answered, it works again, and only the agent it started waits
        c.AnswerPermission(c.PendingPermissions.Single(p => p.RequestId == "r1"), PermissionDecision.Allow);
        UiHelpers.Pump();
        Assert.Equal(strings.AgentWorkingInBackground + " · " + strings.AgentNestedWaiting + " · " + strings.AgentTasksHint, AgentLineText(view, agent));
        Assert.Same(Resource(view, "ClaudeChat.AgentWaiting"), AgentDot(view, agent).Fill);
        c.DismissPermission("r2");
        UiHelpers.Pump();
        Assert.Equal(strings.AgentWorkingInBackground + " · " + strings.AgentTasksHint, AgentLineText(view, agent)); // both work: nothing to add
        Assert.Same(Resource(view, "ClaudeChat.AgentRunning"), AgentDot(view, agent).Fill);

        // it ends while the agent it started still works
        c.AppendLine(AgentMapTests.TaskFinished("ta1", "toolu_a1", "completed", "Done"));
        UiHelpers.Pump();
        Assert.Equal(strings.AgentFinished + " · " + strings.AgentNestedWorking + " · " + strings.AgentTasksHint, AgentLineText(view, agent));
        Assert.Same(Resource(view, "ClaudeChat.AgentRunning"), AgentDot(view, agent).Fill);
        WindowOf(view).Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_background_agents_steps_do_not_show_in_the_conversation(bool touch)
    {
        // the recorded agent runs in the background: its steps are in the item, for the map, but not on the list
        var c = UiHelpers.Recording("subagent", "stream");
        var agent = c.Items.OfType<ToolCallItem>().Single();
        Assert.True(Assert.Single(c.Agents).IsBackground);
        var steps = agent.Children.OfType<ToolCallItem>().Select(t => t.Summary).ToList();
        Assert.NotEmpty(steps);
        var view = OpenIn(c, touch);
        UiHelpers.ItemList(view).ScrollIntoView(agent);
        UiHelpers.Pump();
        var row = ViewOf(view, agent);
        var header = row.GetVisualDescendants().OfType<ToggleButton>().First();
        Assert.False(header.Focusable);                                             // nothing to open
        Assert.False(row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(p => p.Name == "Arrow").IsVisible);
        Assert.NotNull(AgentLine(view, agent));
        Assert.StartsWith(view.Strings.AgentFinished, AgentLineText(view, agent));

        agent.IsExpanded = true;                                                    // even an item set open shows none
        UiHelpers.Pump();
        var texts = UiHelpers.Texts(row);
        Assert.All(steps, s => Assert.DoesNotContain(s, texts));
        Assert.DoesNotContain(row.GetVisualDescendants().OfType<ToolCallView>(), v => v != row && v.IsEffectivelyVisible);
        WindowOf(view).Close();
    }

    // ---- the dot of a running call, the output, a command in the background ----

    /// <summary>The dot's opacity over about 0.6 s of the animation clock, which runs on real time.</summary>
    private static List<double> DotOpacities(Ellipse dot)
    {
        var seen = new List<double>();
        for (var i = 0; i < 6; i++)
        {
            System.Threading.Thread.Sleep(100);
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            UiHelpers.Pump();
            seen.Add(dot.Opacity);
        }
        return seen;
    }

    [AvaloniaFact]
    public void A_running_call_blinks_only_while_the_conversation_works()
    {
        // a history with a call that never got its result: nothing works, the dot stays still and gray
        var c = new ChatConversation();
        c.LoadTranscript(new[]
        {
            "{\"type\":\"assistant\",\"message\":{\"id\":\"m1\",\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"Bash\",\"input\":{\"command\":\"ls\"}}]}}",
        });
        var tool = Assert.Single(c.Items.OfType<ToolCallItem>());
        Assert.Equal(ToolStatus.Running, tool.Status);
        Assert.False(c.IsBusy);
        var (view, window) = Open(c);
        var row = ViewOf(view, tool).GetVisualDescendants().OfType<ChatTimelineRow>().Single();
        var dot = ViewOf(view, tool).GetVisualDescendants().OfType<Ellipse>().First();
        Assert.DoesNotContain("running", row.Classes);
        Assert.All(DotOpacities(dot), o => Assert.Equal(1, o));
        Assert.Same(Resource(view, "ClaudeChat.Dot"), dot.Fill);

        // the same call while the conversation works: it blinks
        c.Submit("again");
        UiHelpers.Pump();
        Assert.Contains("running", row.Classes);
        Assert.Contains(DotOpacities(dot), o => o < 0.9);

        // the turn ends with the call still without a result (a subagent's, say): still again
        c.Apply(new ClaudeCliProtocol.TurnCompleted("success", false, 10, 0, 1, 1));
        UiHelpers.Pump();
        Assert.DoesNotContain("running", row.Classes);
        var after = DotOpacities(dot);
        Assert.Equal(1, after[after.Count - 1]);
        window.Close();
    }

    [AvaloniaFact]
    public void An_output_and_a_command_do_not_wrap_they_scroll_sideways()
    {
        var error = "error: " + string.Join(" ", Enumerable.Range(1, 80).Select(i => "word" + i));
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", "Bash", J("{\"command\":\"" + new string('x', 300) + "\"}"))));
        c.Apply(new UserBlock(null, new ToolResultBlock("t1", error, false), null, false, false));
        var (view, window) = Open(c);
        var tool = c.Items.OfType<ToolCallItem>().Single();

        var output = ViewOf(view, tool).GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => (t.Text ?? "").StartsWith("error: word1 ", StringComparison.Ordinal));
        Assert.Equal(TextWrapping.NoWrap, output.TextWrapping);
        Assert.True(output.Bounds.Height < 2 * 16, $"{output.Bounds.Height} px: more than one line"); // one line, as long as it is
        var scroller = output.GetVisualAncestors().OfType<ScrollViewer>().First();
        Assert.Equal(ScrollBarVisibility.Auto, scroller.HorizontalScrollBarVisibility);
        Assert.Equal(ScrollBarVisibility.Disabled, scroller.VerticalScrollBarVisibility);
        Assert.True(scroller.Extent.Width > scroller.Viewport.Width, "the long line scrolls sideways");

        var command = ViewOf(view, tool).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == new string('x', 300));
        Assert.Equal(TextWrapping.NoWrap, command.TextWrapping); // cut at the box's edge, like the extension
        window.Close();
    }

    [AvaloniaFact]
    public void A_command_in_the_background_says_so()
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", "PowerShell", J("{\"command\":\"Start-Sleep 60\",\"run_in_background\":true}"))));
        c.Apply(new AssistantBlock("m2", null, new ToolUseBlock("t2", "Bash", J("{\"command\":\"sleep 60\",\"run_in_background\":false}"))));
        c.Apply(new AssistantBlock("m3", null, new ToolUseBlock("t3", "Bash", J("{\"command\":\"ls\"}"))));
        var (view, window) = Open(c, ChatStrings.PortugueseBrazil);
        var tools = c.Items.OfType<ToolCallItem>().ToList();

        Assert.Contains("Rodando em segundo plano", UiHelpers.Texts(ViewOf(view, tools[0])));
        Assert.DoesNotContain("Rodando em segundo plano", UiHelpers.Texts(ViewOf(view, tools[1])));
        Assert.DoesNotContain("Rodando em segundo plano", UiHelpers.Texts(ViewOf(view, tools[2])));
        var line = ViewOf(view, tools[0]).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Rodando em segundo plano");
        Assert.Contains("ClaudeChatSecondary", line.Classes); // the muted line under the box
        var box = ViewOf(view, tools[0]).GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("ClaudeChatToolBody"));
        Assert.True(line.TranslatePoint(default, view)!.Value.Y > box.TranslatePoint(new Point(0, box.Bounds.Height), view)!.Value.Y);

        view.Strings = ChatStrings.English;
        UiHelpers.Pump();
        Assert.Contains("Run in background", UiHelpers.Texts(ViewOf(view, tools[0])));
        window.Close();
    }

    // ---- the 60 px cut, the click that opens it, and the reason of a refusal ----

    private static string Lines(int count) => string.Join("\n", Enumerable.Range(1, count).Select(i => "line " + i));

    private const string StandardRefusal = "The user doesn't want to proceed with this tool use. The tool use was rejected.";

    /// <summary>A click near the top of a content, where its first line is: a scroll bar may cover the bottom of a wide one.</summary>
    private static void ClickTop(Window window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, 6), window)!.Value;
        window.MouseMove(at, RawInputModifiers.None);
        window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();
    }

    private static Window WindowOf(Visual visual) => (Window)TopLevel.GetTopLevel(visual)!;

    /// <summary>The contents of the box's rows (IN, then OUT), in the order they are drawn.</summary>
    private static List<Border> Contents(Visual root, ToolCallItem item) =>
        ViewOf(root, item).GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("ClaudeChatToolContent")).ToList();

    private static string ResultOf(Visual root, ToolCallItem item) =>
        ViewOf(root, item).GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text ?? "";

    private static (ChatConversation C, ToolCallItem Tool) Answered(string output, bool error = false, string command = "seq 20")
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", "Bash", J(JsonSerializer.Serialize(new { command })))));
        c.Apply(new UserBlock(null, new ToolResultBlock("t1", output, error), null, false, false));
        return (c, c.Items.OfType<ToolCallItem>().Single());
    }

    private static UserBlock Refused(string id, string text) =>
        new UserBlock(null, new ToolResultBlock(id, text, true) { NonExecutionKind = "user-rejected" }, null, false, false);

    private static ChatConversation Refusing(string tool, object input, string text)
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", tool, J(JsonSerializer.Serialize(input)))));
        c.Apply(Refused("t1", text));
        return c;
    }

    [AvaloniaFact]
    public void A_long_output_is_cut_at_sixty_pixels_with_a_fade()
    {
        var (c, tool) = Answered(Lines(20));
        var (view, window) = Open(c);

        var content = Contents(view, tool)[1];
        Assert.Equal(60, content.Bounds.Height - content.Padding.Top - content.Padding.Bottom, 1); // 60 px of text, however long it is
        var mask = Assert.IsType<LinearGradientBrush>(content.OpacityMask);
        Assert.Equal(60, mask.EndPoint.Point.Y, 3);                                              // opaque down to 50, gone at 60
        Assert.Equal(RelativeUnit.Absolute, mask.EndPoint.Unit);
        Assert.Equal(3, mask.GradientStops.Count);
        Assert.Equal(0, mask.GradientStops[0].Offset, 3);
        Assert.Equal(50.0 / 60, mask.GradientStops[1].Offset, 3);
        Assert.Equal(1, mask.GradientStops[2].Offset, 3);
        Assert.Equal(Colors.Black, mask.GradientStops[1].Color);
        Assert.Equal(Colors.Transparent, mask.GradientStops[2].Color);
        Assert.DoesNotContain(UiHelpers.Texts(view), t => t.Contains(" lines")); // no "+N lines": the cut is the 60 px
        window.Close();
    }

    [AvaloniaFact]
    public void A_click_shows_the_whole_output_and_another_cuts_it_again()
    {
        var (c, tool) = Answered(Lines(20));
        var (view, window) = Open(c);
        var cut = Contents(view, tool)[1].Bounds.Height;
        Assert.False(tool.IsOutputExpanded);
        Assert.DoesNotContain("line 20", ResultOf(view, tool));

        UiHelpers.Click(window, Contents(view, tool)[1]);

        Assert.True(tool.IsOutputExpanded);
        Assert.Equal(Lines(20), ResultOf(view, tool));
        var open = Contents(view, tool)[1];
        Assert.True(open.Bounds.Height > cut + 100, $"{open.Bounds.Height} px open, {cut} px cut");
        Assert.Null(open.OpacityMask); // nothing fades once it is whole

        UiHelpers.Click(window, open);

        Assert.False(tool.IsOutputExpanded);
        Assert.DoesNotContain("line 20", ResultOf(view, tool));
        Assert.Equal(cut, Contents(view, tool)[1].Bounds.Height, 1);
        window.Close();
    }

    [AvaloniaFact]
    public void Enter_and_Space_open_and_cut_the_output_and_the_focus_stays()
    {
        var (c, tool) = Answered(Lines(20));
        var (view, window) = Open(c);
        Assert.True(Contents(view, tool)[1].Focus());

        UiHelpers.Press(window, Key.Enter);
        Assert.True(tool.IsOutputExpanded);
        Assert.Same(Contents(view, tool)[1], UiHelpers.Focused(window)); // the row is drawn again, and keeps the keyboard

        UiHelpers.Press(window, Key.Space);
        Assert.False(tool.IsOutputExpanded);
        Assert.Same(Contents(view, tool)[1], UiHelpers.Focused(window));
        window.Close();
    }

    [AvaloniaFact]
    public void A_double_click_toggles_once_and_a_redraw_gives_the_focus_back_the_way_it_was_taken()
    {
        var (c, tool) = Answered(Lines(20));
        var (view, window) = Open(c);

        // the second click of a double click is the text's (it selects a word): only the first one toggles
        ClickTop(window, Contents(view, tool)[1]);
        ClickTop(window, Contents(view, tool)[1]);
        Assert.True(tool.IsOutputExpanded);
        System.Threading.Thread.Sleep(600);           // a click after the double-click time is a first click again
        ClickTop(window, Contents(view, tool)[1]);
        Assert.False(tool.IsOutputExpanded);

        // taken with the keyboard, the focus comes back with its ring after the redraw; taken with the pointer, without
        Assert.True(UiHelpers.Input(view).Focus()); // (the pointer's clicks left the focus on the text: take it away first)
        Assert.True(Contents(view, tool)[1].Focus(NavigationMethod.Tab));
        Assert.Contains(":focus-visible", Contents(view, tool)[1].Classes); // (the premise: Tab gives the ring)
        UiHelpers.Press(window, Key.Enter);
        Assert.True(tool.IsOutputExpanded);
        Assert.Contains(":focus-visible", Contents(view, tool)[1].Classes);
        Assert.True(UiHelpers.Input(view).Focus());
        Assert.True(Contents(view, tool)[1].Focus(NavigationMethod.Pointer));
        UiHelpers.Press(window, Key.Enter);
        Assert.False(tool.IsOutputExpanded);
        Assert.DoesNotContain(":focus-visible", Contents(view, tool)[1].Classes);
        Assert.Same(Contents(view, tool)[1], UiHelpers.Focused(window));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("a\nb\nc", false, false)]
    [InlineData("a\nb\nc\nd", true, true)]
    [InlineData("one line of forty characters, give or take", false, false)]
    [InlineData("250", false, true)] // short, but wider than its row: it opens wrapped (0.11.0)
    [InlineData("251", true, true)]
    public void Only_a_text_past_250_characters_or_3_lines_is_long_and_a_short_one_is_clickable_when_cut(string text, bool isLong, bool clickable)
    {
        if (text == "250") text = new string('x', ToolCallView.ExpandableChars);
        if (text == "251") text = new string('x', ToolCallView.ExpandableChars + 1);
        Assert.Equal(3, ToolCallView.ExpandableLines);
        Assert.Equal(isLong, ToolCallView.IsExpandable(text));
        var (c, tool) = Answered(text);
        var (view, window) = Open(c);

        var content = Contents(view, tool)[1];
        Assert.Equal(clickable, content.Focusable);
        Assert.Equal(clickable, content.Cursor != null);
        Assert.Equal(clickable, !string.IsNullOrEmpty(AutomationProperties.GetName(content)));
        ClickTop(window, content);
        Assert.Equal(clickable, tool.IsOutputExpanded);
        if (clickable)
        {
            var open = Contents(view, tool)[1].GetVisualDescendants().OfType<SelectableTextBlock>().Single();
            Assert.Equal(isLong ? TextWrapping.NoWrap : TextWrapping.Wrap, open.TextWrapping); // a long text opens whole, a short one wrapped
        }
        Assert.False(Contents(view, tool)[0].Focusable); // the short command (IN) that fits is not one
        window.Close();
    }

    [AvaloniaFact]
    public void A_command_opens_on_its_own_and_the_output_stays_cut()
    {
        var command = string.Join("\n", Enumerable.Range(1, 12).Select(i => "echo " + i));
        var (c, tool) = Answered(Lines(20), command: command);
        var (view, window) = Open(c);
        TextBlock CommandText() => ViewOf(view, tool).GetVisualDescendants().OfType<TextBlock>().Single(t => (t.Text ?? "").StartsWith("echo 1\n", StringComparison.Ordinal));
        Assert.DoesNotContain("echo 12", CommandText().Text); // the box shows the first lines

        UiHelpers.Click(window, Contents(view, tool)[0]);

        Assert.True(tool.IsInputExpanded);
        Assert.False(tool.IsOutputExpanded);
        Assert.EndsWith("echo 12", CommandText().Text);
        Assert.DoesNotContain("line 20", ResultOf(view, tool));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cut_text_is_a_finger_tall_target_in_the_touch_layout(bool touch)
    {
        var (c, tool) = Answered(new string('x', 300)); // one line, past 250 characters
        var view = OpenIn(c, touch);

        var content = Contents(view, tool)[1];
        Assert.True(content.Focusable);
        if (touch) Assert.True(content.Bounds.Height >= 44 - 0.5, $"{content.Bounds.Height} px: under a finger");
        else Assert.True(content.Bounds.Height < 44, $"{content.Bounds.Height} px: the touch height on the desktop");
        ClickTop(WindowOf(view), content);
        Assert.True(tool.IsOutputExpanded); // and a tap on it opens it
    }

    [AvaloniaFact]
    public void The_screen_reader_hears_how_to_open_and_how_to_cut_in_the_language_of_the_view()
    {
        var (c, tool) = Answered(Lines(5));
        var (view, window) = Open(c);
        var strings = ChatStrings.English;
        Assert.Equal("Press Enter to show the full text", strings.ToolShowFullText);
        Assert.Equal(strings.ToolShowFullText, AutomationProperties.GetName(Contents(view, tool)[1]));

        tool.IsOutputExpanded = true;
        UiHelpers.Pump();
        Assert.Equal(strings.ToolCutText, AutomationProperties.GetName(Contents(view, tool)[1]));

        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Equal(ChatStrings.PortugueseBrazil.ToolCutText, AutomationProperties.GetName(Contents(view, tool)[1]));
        tool.IsOutputExpanded = false;
        UiHelpers.Pump();
        Assert.Equal(ChatStrings.PortugueseBrazil.ToolShowFullText, AutomationProperties.GetName(Contents(view, tool)[1]));
        Assert.NotEqual(strings.ToolShowFullText, ChatStrings.PortugueseBrazil.ToolShowFullText);
        window.Close();
    }

    [AvaloniaFact]
    public void The_open_state_lives_in_the_item_so_a_recycled_row_shows_it()
    {
        var (c, tool) = Answered(Lines(20));
        tool.IsOutputExpanded = true; // before any row exists
        var (view, window) = Open(c);
        Assert.Equal(Lines(20), ResultOf(view, tool));

        window.Close();
        var (again, other) = Open(c);
        Assert.Equal(Lines(20), ResultOf(again, tool)); // another row for the same item
        tool.IsOutputExpanded = false;                  // and the code can cut it
        UiHelpers.Pump();
        Assert.DoesNotContain("line 20", ResultOf(again, tool));
        other.Close();
    }

    [AvaloniaFact]
    public void A_text_past_the_cap_ends_with_an_ellipsis_when_open()
    {
        var text = string.Join("\n", Enumerable.Repeat(new string('z', 49), 3100)); // about 155,000 characters
        var (c, tool) = Answered(text);
        tool.IsOutputExpanded = true;
        var (view, window) = Open(c);

        var shown = ResultOf(view, tool);
        Assert.Equal(ToolCallView.MaxExpandedChars + 1, shown.Length);
        Assert.EndsWith("…", shown, StringComparison.Ordinal);
        Assert.StartsWith(text.Substring(0, 1000), shown, StringComparison.Ordinal);
        window.Close();

        var (c2, whole) = Answered(Lines(2000)); // under the cap: untouched
        whole.IsOutputExpanded = true;
        (view, window) = Open(c2);
        Assert.Equal(Lines(2000), ResultOf(view, whole));
        window.Close();
    }

    // ---- a short text cut by its row (0.11.0) ----

    /// <summary>The view in a window 400 px wide: a line of 200 characters does not fit in a row.</summary>
    private static (ClaudeChatView View, Window Window) OpenNarrow(ChatConversation conversation)
    {
        var view = new ClaudeChatView { Conversation = conversation };
        return (view, UiHelpers.Show(view, 400));
    }

    /// <summary>
    /// A point of the window on the letters of <paramref name="text"/>, <paramref name="x"/> px from its left. A text takes a press
    /// only where its letters are drawn, and how high they sit in the line changes with the font, which is not the same on every
    /// system: the point is in the middle of the rows that reach the text.
    /// </summary>
    private static Point OnTheLetters(Window window, TextBlock text, double x)
    {
        UiHelpers.DrawFrames();
        var top = text.TranslatePoint(new Point(x, 0), window)!.Value;
        var rows = Enumerable.Range(0, (int)Math.Ceiling(text.Bounds.Height) + 1)
            .Where(y => ReferenceEquals(window.InputHitTest(top + new Point(0, y)), text)).ToList();
        Assert.True(rows.Count > 0, "no row of the text takes a press");
        return top + new Point(0, rows[rows.Count / 2]);
    }

    /// <summary>The text block of a row's content (the command's, or the output's).</summary>
    private static TextBlock TextOf(Border content) => content.GetVisualDescendants().OfType<TextBlock>().First();

    /// <summary>The room inside a row's content, without its padding.</summary>
    private static Size RoomOf(Border content) => content.Bounds.Size.Deflate(content.Padding);

    private static readonly string WideCommand = "echo " + new string('a', 195);

    private static readonly string WideOutput = string.Join(" ", Enumerable.Repeat("word", 40));

    [AvaloniaFact]
    public void A_short_command_wider_than_its_row_takes_the_keyboard_and_opens_in_place()
    {
        var (c, tool) = Answered("ok", command: WideCommand);
        var (view, window) = OpenNarrow(c);
        Assert.False(ToolCallView.IsExpandable(WideCommand)); // (the premise: a short text)

        var cell = Contents(view, tool)[0];
        Assert.True(TextOf(cell).TextLayout.Width > RoomOf(cell).Width + 0.5, "the command is wider than its row");
        Assert.Contains("expandable", cell.Classes);
        Assert.True(cell.Focusable);
        Assert.NotNull(cell.Cursor);
        Assert.Equal(ChatStrings.English.ToolShowFullText, AutomationProperties.GetName(cell));
        Assert.Equal(TextWrapping.NoWrap, TextOf(cell).TextWrapping);
        Assert.True(cell.Focus());

        UiHelpers.Press(window, Key.Enter);

        Assert.True(tool.IsInputExpanded);
        cell = Contents(view, tool)[0];
        Assert.Same(cell, UiHelpers.Focused(window)); // drawn again, it keeps the keyboard
        Assert.Contains("whole", cell.Classes);
        Assert.Contains("expandable", cell.Classes);
        Assert.Equal(ChatStrings.English.ToolCutText, AutomationProperties.GetName(cell));
        var text = TextOf(cell);
        Assert.Equal(WideCommand, text.Text);
        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        Assert.True(text.TextLayout.Width <= RoomOf(cell).Width + 0.5, $"{text.TextLayout.Width} px of text in {RoomOf(cell).Width} px");
        Assert.True(text.TextLayout.Height <= RoomOf(cell).Height + 0.5, "the whole command shows");
        Assert.True(text.TextLayout.TextLines.Count > 1);

        UiHelpers.Press(window, Key.Enter);

        Assert.False(tool.IsInputExpanded);
        cell = Contents(view, tool)[0];
        Assert.Same(cell, UiHelpers.Focused(window));
        Assert.DoesNotContain("whole", cell.Classes);
        Assert.Contains("expandable", cell.Classes);
        Assert.Equal(TextWrapping.NoWrap, TextOf(cell).TextWrapping);
        window.Close();
    }

    [AvaloniaFact]
    public void A_short_command_drawn_again_does_not_take_back_the_keyboard_another_control_took()
    {
        var (c, tool) = Answered("ok", command: WideCommand);
        var (view, window) = OpenNarrow(c);
        Assert.True(Contents(view, tool)[0].Focus());
        UiHelpers.Press(window, Key.Enter);
        Assert.True(tool.IsInputExpanded);
        Assert.Same(Contents(view, tool)[0], UiHelpers.Focused(window));

        // closed again under the keyboard: the cut cell waits for its first measure to take the keyboard back, and the reply box
        // takes it before the layout comes
        tool.IsInputExpanded = false;
        var input = UiHelpers.Input(view);
        Assert.True(input.Focus());
        UiHelpers.Pump();
        var cell = Contents(view, tool)[0];
        Assert.Contains("expandable", cell.Classes); // (the premise: the closed command is cut, a stop)
        Assert.Same(input, UiHelpers.Focused(window)); // the cell does not take it back
        window.Close();
    }

    [AvaloniaFact]
    public void Space_and_a_click_open_it_too()
    {
        var (c, tool) = Answered("ok", command: WideCommand);
        var (view, window) = OpenNarrow(c);
        Assert.True(Contents(view, tool)[0].Focus());

        UiHelpers.Press(window, Key.Space);
        Assert.True(tool.IsInputExpanded);
        UiHelpers.Press(window, Key.Space);
        Assert.False(tool.IsInputExpanded);

        ClickTop(window, Contents(view, tool)[0]);
        Assert.True(tool.IsInputExpanded);
        System.Threading.Thread.Sleep(600); // a click after the double-click time is a first click again
        ClickTop(window, Contents(view, tool)[0]);
        Assert.False(tool.IsInputExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public void A_short_command_that_fits_takes_no_keyboard()
    {
        var (c, tool) = Answered("ok", command: "ls -la");
        var (view, window) = OpenNarrow(c);

        var cell = Contents(view, tool)[0];
        Assert.False(cell.Focusable);
        Assert.Null(cell.Cursor);
        Assert.DoesNotContain("expandable", cell.Classes);
        Assert.True(string.IsNullOrEmpty(AutomationProperties.GetName(cell)));
        ClickTop(window, cell);
        Assert.False(tool.IsInputExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public void A_short_output_wider_than_its_row_opens_wrapped()
    {
        var (c, tool) = Answered(WideOutput);
        var (view, window) = OpenNarrow(c);
        Assert.False(ToolCallView.IsExpandable(WideOutput));
        var cell = Contents(view, tool)[1];
        var scroller = cell.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.True(scroller.Extent.Width > scroller.Viewport.Width + 0.5, "closed, it scrolls sideways");
        Assert.True(cell.Focusable);
        Assert.Contains("expandable", cell.Classes);

        ClickTop(window, cell);

        Assert.True(tool.IsOutputExpanded);
        cell = Contents(view, tool)[1];
        Assert.Contains("whole", cell.Classes);
        Assert.True(cell.Focusable);
        Assert.Equal(ChatStrings.English.ToolCutText, AutomationProperties.GetName(cell));
        Assert.Equal(WideOutput, ResultOf(view, tool));
        var text = cell.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        scroller = cell.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.Equal(ScrollBarVisibility.Disabled, scroller.HorizontalScrollBarVisibility); // no bar to the side
        Assert.True(scroller.Extent.Width <= scroller.Viewport.Width + 0.5, $"{scroller.Extent.Width} px in {scroller.Viewport.Width} px");
        window.Close();
    }

    [AvaloniaFact]
    public void A_short_output_taller_than_its_row_opens_too()
    {
        // one line for the count of lines, five drawn: a lone carriage return breaks the line where it is drawn
        var output = "one\rtwo\rthree\rfour\rfive";
        var (c, tool) = Answered(output);
        var (view, window) = Open(c);
        Assert.False(ToolCallView.IsExpandable(output));
        var cell = Contents(view, tool)[1];
        var text = cell.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
        Assert.True(text.TextLayout.Width <= RoomOf(cell).Width, "as wide as the row allows");
        Assert.True(text.TextLayout.Height > RoomOf(cell).Height + 0.5, $"{text.TextLayout.Height} px of text in {RoomOf(cell).Height} px");
        Assert.True(cell.Focusable);
        Assert.Contains("expandable", cell.Classes);

        ClickTop(window, cell);

        Assert.True(tool.IsOutputExpanded);
        cell = Contents(view, tool)[1];
        Assert.True(cell.GetVisualDescendants().OfType<SelectableTextBlock>().Single().TextLayout.Height <= RoomOf(cell).Height + 0.5, "the whole output shows");
        window.Close();
    }

    [AvaloniaFact]
    public void A_short_output_with_symbols_that_fits_takes_no_keyboard()
    {
        var (c, tool) = Answered("ok \u001b[2J");
        var (view, window) = OpenNarrow(c);
        Assert.Equal("ok ␛[2J", ResultOf(view, tool)); // (the premise: what the terminal hides shows as a symbol)

        var cell = Contents(view, tool)[1];
        Assert.False(cell.Focusable);
        Assert.Null(cell.Cursor);
        Assert.DoesNotContain("expandable", cell.Classes);
        window.Close();
    }

    [AvaloniaFact]
    public void Three_lines_that_fit_take_no_keyboard()
    {
        var (c, tool) = Answered("a\nb\nc", command: "ls\npwd\nwhoami");
        var (view, window) = OpenNarrow(c);

        foreach (var cell in Contents(view, tool))
        {
            Assert.False(cell.Focusable);
            Assert.DoesNotContain("expandable", cell.Classes);
        }
        window.Close();
    }

    [AvaloniaFact]
    public void The_copy_button_does_not_open_the_command()
    {
        var (c, tool) = Answered("ok", command: WideCommand);
        var (view, window) = OpenNarrow(c);
        Assert.True(Contents(view, tool)[0].Focusable); // (the premise: the command is cut, and opens)
        var copy = ViewOf(view, tool).GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("ClaudeChatCopyCode"));

        UiHelpers.Click(window, copy);

        Assert.False(tool.IsInputExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public void A_click_with_text_selected_does_not_open()
    {
        var (c, tool) = Answered(WideOutput);
        var (view, window) = OpenNarrow(c);
        var text = Contents(view, tool)[1].GetVisualDescendants().OfType<SelectableTextBlock>().Single();
        text.SelectionStart = 0;
        text.SelectionEnd = 4;

        ClickTop(window, Contents(view, tool)[1]); // the click takes the selection away, on the text or on the row around it

        Assert.False(tool.IsOutputExpanded);
        Assert.Equal(text.SelectionStart, text.SelectionEnd);
        System.Threading.Thread.Sleep(600);
        ClickTop(window, Contents(view, tool)[1]); // with nothing selected, a click opens it
        Assert.True(tool.IsOutputExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public void Dragging_over_a_short_output_to_select_does_not_open()
    {
        var (c, tool) = Answered(WideOutput);
        var (view, window) = OpenNarrow(c);
        var cell = Contents(view, tool)[1];
        Assert.True(cell.Focusable); // (the premise: the output is cut, and opens)
        var from = OnTheLetters(window, cell.GetVisualDescendants().OfType<SelectableTextBlock>().Single(), 16);
        var to = from + new Point(40, 0);

        window.MouseMove(from, RawInputModifiers.None);
        window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();

        Assert.False(tool.IsOutputExpanded);
        var text = Contents(view, tool)[1].GetVisualDescendants().OfType<SelectableTextBlock>().Single();
        Assert.True(text.SelectionEnd > text.SelectionStart, "the drag selected a piece of the output");
        window.Close();
    }

    [AvaloniaFact]
    public void Widening_the_view_until_it_fits_takes_the_stop_away_and_an_open_row_stays_open()
    {
        var command = "echo " + new string('a', 75);
        var output = string.Join(" ", Enumerable.Repeat("word", 16));
        var (c, tool) = Answered(output, command: command);
        tool.IsOutputExpanded = true;
        var (view, window) = OpenNarrow(c);
        var cell = Contents(view, tool)[0];
        Assert.True(cell.Focusable);                                // cut at 400 px
        Assert.Contains("whole", Contents(view, tool)[1].Classes); // and the output open
        Assert.True(cell.Focus(NavigationMethod.Tab));

        window.Width = 1000;
        UiHelpers.Pump();

        cell = Contents(view, tool)[0];
        Assert.True(TextOf(cell).TextLayout.Width <= RoomOf(cell).Width + 0.5, "the command fits");
        Assert.False(cell.Focusable);
        Assert.Null(cell.Cursor);
        Assert.DoesNotContain("expandable", cell.Classes);
        Assert.True(string.IsNullOrEmpty(AutomationProperties.GetName(cell)));
        Assert.Null(UiHelpers.Focused(window)); // the focus goes, as it goes when the content that had it leaves
        var open = Contents(view, tool)[1];
        Assert.True(tool.IsOutputExpanded);
        Assert.Contains("whole", open.Classes);
        Assert.True(open.Focusable);
        Assert.Equal(ChatStrings.English.ToolCutText, AutomationProperties.GetName(open));

        ClickTop(window, open); // cut again, the output fits: no stop
        Assert.False(tool.IsOutputExpanded);
        Assert.False(Contents(view, tool)[1].Focusable);

        window.Width = 400; // narrow again: the stop comes back
        UiHelpers.Pump();
        Assert.True(Contents(view, tool)[0].Focusable);
        Assert.True(Contents(view, tool)[1].Focusable);
        window.Close();
    }

    [AvaloniaFact]
    public void A_long_text_opens_as_before()
    {
        var (c, tool) = Answered(Lines(20));
        var (view, window) = OpenNarrow(c);
        var cell = Contents(view, tool)[1];
        Assert.True(cell.Focusable);
        Assert.Contains("expandable", cell.Classes);
        Assert.Equal(ChatStrings.English.ToolShowFullText, AutomationProperties.GetName(cell));

        ClickTop(window, cell);

        Assert.True(tool.IsOutputExpanded);
        cell = Contents(view, tool)[1];
        Assert.Contains("whole", cell.Classes);
        Assert.Equal(Lines(20), ResultOf(view, tool));
        Assert.Equal(TextWrapping.NoWrap, cell.GetVisualDescendants().OfType<SelectableTextBlock>().Single().TextWrapping); // whole, not wrapped
        Assert.Equal(ScrollBarVisibility.Auto, cell.GetVisualDescendants().OfType<ScrollViewer>().Single().HorizontalScrollBarVisibility);
        Assert.True(cell.Focus());
        UiHelpers.Press(window, Key.Enter);
        Assert.False(tool.IsOutputExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public void Result_strings_sit_on_the_code_background_and_error_text_is_not_colored()
    {
        var (c, tool) = Answered("error: " + Lines(5), error: true);
        var (view, window) = Open(c);

        var contents = Contents(view, tool);
        Assert.DoesNotContain(contents[0].GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("ClaudeChatToolResult")); // the command (IN) has none
        Assert.DoesNotContain(contents[1].GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("ClaudeChatToolResult")); // the error has none either
        var text = contents[1].GetVisualDescendants().OfType<SelectableTextBlock>().Single();
        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        Assert.NotSame(Resource(view, "ClaudeChat.Error"), text.Foreground);
        Assert.Equal(ToolStatus.Failed, tool.Status); // the red dot says it failed, not the text
        window.Close();
    }

    [AvaloniaFact]
    public void A_short_error_wraps_whole_and_takes_no_focus()
    {
        var (c, tool) = Answered("Exit code 2\nthe file could not be parsed", error: true);
        var (view, window) = Open(c);

        var content = Contents(view, tool)[1];
        Assert.False(content.Focusable);
        Assert.Null(content.Cursor);
        Assert.DoesNotContain("expandable", content.Classes);
        Assert.Equal(double.PositiveInfinity, content.MaxHeight);
        Assert.Null(content.OpacityMask);
        Assert.Equal("Exit code 2\nthe file could not be parsed", ResultOf(view, tool));
        window.Close();
    }

    [AvaloniaFact]
    public void A_long_error_stops_at_ten_lines_fades_and_opens_in_place()
    {
        var c = new ChatConversation();
        c.LoadTranscript(FixtureFiles.TranscriptLines("error-long"));
        var tool = c.Items.OfType<ToolCallItem>().Single();
        Assert.Equal(ToolStatus.Failed, tool.Status);
        var (view, window) = Open(c);

        var content = Contents(view, tool)[1];
        var text = content.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        Assert.Contains("error line 20", text.Text); // the whole text up to the cap is there; the frame cuts it at ten lines
        Assert.EndsWith("…", text.Text);
        Assert.True(content.Focusable);
        Assert.NotNull(content.Cursor);
        Assert.NotNull(content.OpacityMask);
        var clip = 10 * Convert.ToDouble(Resource(view, "ClaudeChat.FontSize")) + 8; // 10em of the content font (13 px), with the 4 + 4 padding
        Assert.Equal(138, clip, 3);
        Assert.Equal(clip, content.MaxHeight, 3);
        var mask = Assert.IsType<LinearGradientBrush>(content.OpacityMask);
        Assert.Equal(clip, mask.EndPoint.Point.Y, 3);
        Assert.Equal((clip - 10) / clip, mask.GradientStops[1].Offset, 3); // the fade is the last 10 px
        Assert.True(content.Bounds.Height <= content.MaxHeight + 0.5);

        ClickTop(window, content);
        content = Contents(view, tool)[1];
        Assert.True(tool.IsOutputExpanded);
        Assert.Null(content.OpacityMask);
        Assert.True(content.Bounds.Height > clip);

        content.Focus();
        UiHelpers.Press(window, Key.Enter);
        Assert.False(tool.IsOutputExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public void A_wrapped_error_shows_its_text_without_the_wrapper()
    {
        var c = new ChatConversation();
        c.LoadTranscript(FixtureFiles.TranscriptLines("error-wrapped"));
        var tool = c.Items.OfType<ToolCallItem>().Single();
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(ViewOf(view, tool));
        Assert.Contains(texts, t => t.StartsWith("String to replace not found in file.", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => t.Contains("tool_use_error"));
        window.Close();
    }

    [AvaloniaFact]
    public void A_refusal_reason_shows_for_any_tool()
    {
        var c = Refusing("Read", new { file_path = "a.txt" }, StandardRefusal + " The user provided the following reason for the rejection: Not that file.");
        var tool = c.Items.OfType<ToolCallItem>().Single();
        Assert.Equal("Not that file.", tool.RejectionReason);
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(ViewOf(view, tool));
        Assert.Contains("Reason: Not that file.", texts);
        Assert.DoesNotContain("OUT", texts);
        window.Close();
    }

    [AvaloniaFact]
    public void A_reason_over_2000_goes_to_the_error_row()
    {
        var reason = new string('r', 2100);
        var c = Refusing("Read", new { file_path = "a.txt" }, StandardRefusal + " The user provided the following reason for the rejection: " + reason);
        var tool = c.Items.OfType<ToolCallItem>().Single();
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(ViewOf(view, tool));
        Assert.DoesNotContain(texts, t => t.StartsWith("Reason:", StringComparison.Ordinal));
        Assert.Contains("OUT", texts);
        Assert.Equal(new string('r', 2000) + "…", ResultOf(view, tool));
        window.Close();
    }

    [AvaloniaFact]
    public void A_long_typed_reason_of_four_lines_shows_on_the_reason_line()
    {
        var c = new ChatConversation();
        c.LoadTranscript(FixtureFiles.TranscriptLines("denied-long"));
        var tool = c.Items.OfType<ToolCallItem>().Single();
        Assert.Equal(ToolStatus.Rejected, tool.Status);
        Assert.Equal(4, tool.RejectionReason!.Split('\n').Length);
        var (view, window) = Open(c);

        var line = ViewOf(view, tool).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Inlines?.Text?.StartsWith("Reason:", StringComparison.Ordinal) == true);
        Assert.Contains("checksum step", line.Inlines!.Text!);
        window.Close();
    }

    [AvaloniaFact]
    public void A_refused_bash_with_a_reason_shows_reason_instead_of_the_output()
    {
        var c = Refusing("Bash", new { command = "rm -rf build" }, "Use rg instead");
        var tool = c.Items.OfType<ToolCallItem>().Single();
        Assert.Equal(ToolStatus.Rejected, tool.Status);
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(ViewOf(view, tool));
        Assert.Contains("Reason: Use rg instead", texts);
        Assert.DoesNotContain("Use rg instead", texts);       // the reason is not also the output
        Assert.DoesNotContain("OUT", texts);
        Assert.Contains("IN", texts);                         // the command still shows
        Assert.Contains("rm -rf build", texts);
        var line = ViewOf(view, tool).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Inlines?.Text == "Reason: Use rg instead");
        Assert.Contains("ClaudeChatSecondary", line.Classes);
        Assert.Equal("Reason:", Assert.IsType<Run>(line.Inlines![0]).Text);
        Assert.Equal(FontWeight.Bold, Assert.IsType<Run>(line.Inlines[0]).FontWeight);
        Assert.NotEqual(FontWeight.Bold, Assert.IsType<Run>(line.Inlines[1]).FontWeight);

        var pt = ChatStrings.PortugueseBrazil;
        view.Strings = pt;
        UiHelpers.Pump();
        Assert.Contains("Motivo: Use rg instead", UiHelpers.Texts(ViewOf(view, tool)));
        Assert.NotEqual(ChatStrings.English.ToolReason, pt.ToolReason);
        window.Close();
    }

    [AvaloniaFact]
    public void A_refused_edit_keeps_edit_failed_and_adds_the_reason()
    {
        var c = Refusing("Edit", new { file_path = "src/a.cs", old_string = "x", new_string = "y" }, "Too risky");
        var tool = c.Items.OfType<ToolCallItem>().Single();
        var (view, window) = Open(c);

        var edit = ViewOf(view, tool);
        var texts = UiHelpers.Texts(edit);
        Assert.Contains("Edit failed", texts);
        Assert.Contains("Reason: Too risky", texts);
        var diff = edit.GetVisualDescendants().OfType<DiffView>().Single(); // and the diff
        double Y(Visual v) => v.TranslatePoint(default, view)!.Value.Y;
        var failed = edit.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Edit failed");
        var reason = edit.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Inlines?.Text == "Reason: Too risky");
        Assert.True(Y(failed) < Y(reason) && Y(reason) < Y(diff), "Edit failed, then the reason, then the diff");

        var write = Refusing("Write", new { file_path = "b.txt", content = "hello" }, "Not now");
        var writeTool = write.Items.OfType<ToolCallItem>().Single();
        var (view2, window2) = Open(write);
        var writeTexts = UiHelpers.Texts(ViewOf(view2, writeTool));
        Assert.Contains("Write failed", writeTexts);
        Assert.Contains("Reason: Not now", writeTexts);
        Assert.Contains("hello", writeTexts); // the written text stays
        window2.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void A_plain_refusal_shows_only_the_dot_and_failed_for_edit_and_write()
    {
        var edit = Refusing("Edit", new { file_path = "src/a.cs", old_string = "x", new_string = "y" }, StandardRefusal);
        var bash = Refusing("Bash", new { command = "ls" }, StandardRefusal);
        var grep = Refusing("Grep", new { pattern = "needle" }, StandardRefusal);
        foreach (var c in new[] { edit, bash, grep })
        {
            var tool = c.Items.OfType<ToolCallItem>().Single();
            Assert.Null(tool.RejectionReason);
            var (view, window) = Open(c);
            var texts = UiHelpers.Texts(ViewOf(view, tool));
            Assert.DoesNotContain(texts, t => t.StartsWith("Reason:", StringComparison.Ordinal));
            Assert.Same(Resource(view, "ClaudeChat.DotFailed"), VisibleDot(view, tool).Fill);
            if (tool.Name == "Edit") Assert.Contains("Edit failed", texts);
            if (tool.Name == "Bash") Assert.DoesNotContain(texts, t => t.StartsWith("The user", StringComparison.Ordinal)); // only the dot
            if (tool.Name == "Grep") Assert.DoesNotContain(texts, t => t.StartsWith("The user", StringComparison.Ordinal)); // the standard sentence says nothing
            window.Close();
        }
    }

    // ---- the working line ----

    private static WorkingIndicator WorkingRow(ClaudeChatView view) =>
        view.GetVisualDescendants().OfType<WorkingIndicator>().Single(p => p.Classes.Contains("ClaudeChatWorking"));

    private static TextBlock WorkingGlyph(ClaudeChatView view) =>
        WorkingRow(view).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("ClaudeChatWorkingGlyph"));

    [AvaloniaFact]
    public void The_working_star_moves_only_while_its_line_shows()
    {
        var c = new ChatConversation();
        var (view, window) = Open(c);

        // hidden before anything is sent: still
        Assert.False(WorkingRow(view).IsEffectivelyVisible);
        Assert.False(WorkingRow(view).IsGlyphMoving);
        Assert.False(WorkingRow(view).IsTicking);

        // shown while Claude works: it moves
        c.Submit("go");
        UiHelpers.Pump();
        Assert.True(WorkingRow(view).IsEffectivelyVisible);
        Assert.True(WorkingRow(view).IsGlyphMoving);
        Assert.True(WorkingRow(view).IsTicking);

        // hidden while a text arrives: still
        c.AppendLine("{\"type\":\"stream_event\",\"parent_tool_use_id\":null,\"event\":{\"type\":\"message_start\",\"message\":{\"id\":\"m1\"}}}");
        c.AppendLine("{\"type\":\"stream_event\",\"parent_tool_use_id\":null,\"event\":{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}}");
        UiHelpers.Pump();
        Assert.False(WorkingRow(view).IsEffectivelyVisible);
        Assert.False(WorkingRow(view).IsGlyphMoving);

        // after the turn: still
        c.Apply(new ClaudeCliProtocol.TurnCompleted("success", false, 10, 0, 1, 1));
        UiHelpers.Pump();
        Assert.False(WorkingRow(view).IsEffectivelyVisible);
        Assert.False(WorkingRow(view).IsGlyphMoving);
        Assert.False(WorkingRow(view).IsTicking);
        window.Close();
    }

    [AvaloniaFact]
    public void Working_shows_at_the_end_while_claude_works_and_nothing_arrives()
    {
        var c = new ChatConversation();
        var (view, window) = Open(c);
        Assert.False(WorkingRow(view).IsEffectivelyVisible); // idle

        c.Submit("go");
        UiHelpers.Pump();
        Assert.True(WorkingRow(view).IsEffectivelyVisible);
        Assert.EndsWith("...", WorkingRow(view).FullText);
        var user = view.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("ClaudeChatUser"));
        Assert.True(WorkingRow(view).TranslatePoint(default, view)!.Value.Y > user.TranslatePoint(new Point(0, user.Bounds.Height), view)!.Value.Y);

        // a text arriving: the text itself shows the work
        c.AppendLine("{\"type\":\"stream_event\",\"parent_tool_use_id\":null,\"event\":{\"type\":\"message_start\",\"message\":{\"id\":\"m1\"}}}");
        c.AppendLine("{\"type\":\"stream_event\",\"parent_tool_use_id\":null,\"event\":{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}}");
        UiHelpers.Pump();
        Assert.False(WorkingRow(view).IsEffectivelyVisible);

        // the text is whole and a tool runs: working again, under the last entry
        c.AppendLine("{\"type\":\"assistant\",\"message\":{\"id\":\"m1\",\"content\":[{\"type\":\"text\",\"text\":\"Let me look.\"}]}}");
        c.AppendLine("{\"type\":\"assistant\",\"message\":{\"id\":\"m2\",\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"Bash\",\"input\":{\"command\":\"ls\"}}]}}");
        UiHelpers.Pump();
        Assert.True(WorkingRow(view).IsEffectivelyVisible);
        var tool = view.GetVisualDescendants().OfType<ToolCallView>().Single();
        Assert.True(WorkingRow(view).TranslatePoint(default, view)!.Value.Y >= tool.TranslatePoint(new Point(0, tool.Bounds.Height), view)!.Value.Y);

        // the star moves, in the color of the mode; the verb in Portuguese
        var glyph = WorkingGlyph(view);
        Assert.Same(Resource(view, "ClaudeChat.Spinner"), glyph.Foreground);
        Assert.True(WorkingRow(view).IsGlyphMoving);
        c.Apply(new ClaudeCliProtocol.StatusChanged(null, "acceptEdits"));
        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Same(Resource(view, "ClaudeChat.Foreground"), glyph.Foreground);
        Assert.Contains(WorkingRow(view).Verb, ChatStrings.PortugueseBrazil.WorkingVerbs);

        c.Apply(new ClaudeCliProtocol.TurnCompleted("success", false, 10, 0, 1, 1));
        UiHelpers.Pump();
        Assert.False(WorkingRow(view).IsEffectivelyVisible); // the turn is over
        window.Close();
    }

    // ---- thinking, footer and notices ----

    [AvaloniaFact]
    public void A_whole_thought_tells_how_long_it_took()
    {
        var now = new DateTimeOffset(2026, 10, 19, 22, 0, 0, TimeSpan.Zero);
        var c = new ChatConversation { Clock = () => now };
        var (view, window) = Open(c);
        c.AppendLine("{\"type\":\"stream_event\",\"parent_tool_use_id\":null,\"event\":{\"type\":\"message_start\",\"message\":{\"id\":\"m1\"}}}");
        c.AppendLine("{\"type\":\"stream_event\",\"parent_tool_use_id\":null,\"event\":{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"thinking\",\"thinking\":\"\"}}}");
        UiHelpers.Pump();
        var row = view.GetVisualDescendants().OfType<ChatTimelineRow>().Single();
        Assert.Contains("Thinking...", UiHelpers.Texts(row)); // still arriving

        now = now.AddMilliseconds(2600);
        c.AppendLine("{\"type\":\"assistant\",\"message\":{\"id\":\"m1\",\"content\":[{\"type\":\"thinking\",\"thinking\":\"hm\"}]}}");
        UiHelpers.Pump();
        Assert.Contains("Thought for 3s", UiHelpers.Texts(row));

        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Contains("Pensou por 3 s", UiHelpers.Texts(row));
        window.Close();

        // from the history: the recorded time; without one, "Thinking"
        var h = new ChatConversation();
        h.LoadTranscript(new[]
        {
            "{\"type\":\"assistant\",\"thinkingDurationMs\":400,\"message\":{\"id\":\"m1\",\"content\":[{\"type\":\"thinking\",\"thinking\":\"\"}]}}",
            "{\"type\":\"assistant\",\"message\":{\"id\":\"m2\",\"content\":[{\"type\":\"thinking\",\"thinking\":\"\"}]}}",
        });
        (view, window) = Open(h);
        var texts = UiHelpers.Texts(view);
        Assert.Contains("Thought for 0s", texts); // the print's line
        Assert.Contains("Thinking", texts);
        window.Close();
    }

    [AvaloniaFact]
    public void Thinking_expands_only_with_text()
    {
        var empty = new ThinkingItem();
        var deep = new ThinkingItem { Text = "a deep thought" };
        var c = new ChatConversation();
        c.Items.Add(empty);
        c.Items.Add(deep);
        var (view, window) = Open(c);

        var emptyView = UiHelpers.ItemList(view).ContainerFromIndex(0)!;
        Assert.Equal(new[] { "Thinking" }, UiHelpers.Texts(emptyView));
        Assert.DoesNotContain(emptyView.GetVisualDescendants().OfType<Path>(), p => p.IsEffectivelyVisible);
        Assert.False(emptyView.GetVisualDescendants().OfType<ToggleButton>().Single().IsHitTestVisible);

        var deepView = UiHelpers.ItemList(view).ContainerFromIndex(1)!;
        Assert.Contains(deepView.GetVisualDescendants().OfType<Path>(), p => p.IsEffectivelyVisible);
        Assert.DoesNotContain("a deep thought", UiHelpers.Texts(deepView));

        deep.IsExpanded = true;
        UiHelpers.Pump();
        var thought = deepView.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "a deep thought");
        Assert.True(thought.IsEffectivelyVisible);
        Assert.Equal(FontStyle.Normal, thought.FontStyle); // the extension's thinking, upright and muted
        Assert.Same(Resource(view, "ClaudeChat.ForegroundMuted"), thought.Foreground);
        window.Close();
    }

    // ---- the advisor ----

    private static StackPanel AdvisorSummary(Visual row) =>
        row.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("ClaudeChatThinkingSummary"));

    private static MarkdownBlock AdvisorText(Visual row) =>
        row.GetVisualDescendants().OfType<MarkdownBlock>().Single(m => m.Classes.Contains("ClaudeChatAdvisorText"));

    private static IEnumerable<string> BoldWords(Visual root)
    {
        var words = new List<string>();
        void Collect(IEnumerable<ColorTextBlock.Avalonia.CInline> inlines, bool bold)
        {
            foreach (var inline in inlines)
            {
                if (inline is ColorTextBlock.Avalonia.CRun run && bold && !string.IsNullOrEmpty(run.Text)) words.Add(run.Text);
                else if (inline is ColorTextBlock.Avalonia.CSpan span) Collect(span.Content, bold || span is ColorTextBlock.Avalonia.CBold);
            }
        }
        foreach (var text in root.GetVisualDescendants().OfType<ColorTextBlock.Avalonia.CTextBlock>().Where(t => t.IsEffectivelyVisible))
            Collect(text.Content, false);
        return words;
    }

    [AvaloniaFact]
    public void The_advisor_call_is_bold_and_its_result_reads_as_a_thought()
    {
        var c = new ChatConversation();
        c.Items.Add(new AdvisorCallItem("srvtoolu_1"));
        c.Items.Add(new AdvisorResultItem("srvtoolu_1"));
        var (view, window) = Open(c);
        var list = UiHelpers.ItemList(view);

        var callRow = list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<ChatTimelineRow>().First();
        var name = callRow.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && t.Text == "Advisor");
        Assert.Contains("ClaudeChatAdvisorCall", name.Classes);
        Assert.Equal(FontWeight.Bold, name.FontWeight);
        Assert.Equal(Resource(view, "ClaudeChat.LineHeight"), name.LineHeight);
        Assert.Equal("Advisor", AutomationProperties.GetName(callRow));
        // the dot is the neutral one, still: no state, no blinking
        Assert.Same(Resource(view, "ClaudeChat.Dot"), callRow.GetVisualDescendants().OfType<Ellipse>().First().Fill);
        Assert.DoesNotContain(callRow.Classes, k => k is "running" or "succeeded" or "failed" or "rejected");

        var resultRow = list.ContainerFromIndex(1)!.GetVisualDescendants().OfType<ChatTimelineRow>().First();
        Assert.Equal(new[] { "Advisor has reviewed the conversation" }, UiHelpers.Texts(resultRow));
        Assert.Equal("Advisor has reviewed the conversation", AutomationProperties.GetName(resultRow));
        var label = resultRow.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("ClaudeChatThinkingLabel"));
        Assert.Equal(FontStyle.Normal, label.FontStyle);
        Assert.Same(Resource(view, "ClaudeChat.ForegroundMuted"), label.Foreground);
        Assert.Equal(0.8, AdvisorSummary(resultRow).Opacity);
        Assert.Same(Resource(view, "ClaudeChat.Dot"), resultRow.GetVisualDescendants().OfType<Ellipse>().First().Fill);
        // nothing to open: no chevron, and the line takes neither the pointer nor the keyboard
        Assert.DoesNotContain(resultRow.GetVisualDescendants().OfType<Path>(), p => p.IsEffectivelyVisible);
        var toggle = resultRow.GetVisualDescendants().OfType<ToggleButton>().Single();
        Assert.False(toggle.Focusable);
        Assert.False(toggle.IsHitTestVisible);
        Assert.False(AdvisorText(resultRow).IsEffectivelyVisible);

        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Equal(new[] { "O Advisor revisou a conversa" }, UiHelpers.Texts(resultRow));
        Assert.Equal("O Advisor revisou a conversa", AutomationProperties.GetName(resultRow));
        Assert.Equal("Advisor", AutomationProperties.GetName(callRow));
        window.Close();
    }

    [AvaloniaFact]
    public void A_result_with_text_opens_its_markdown()
    {
        var c = new ChatConversation();
        var result = new AdvisorResultItem("srvtoolu_1") { Text = "**ok**" };
        c.Items.Add(result);
        var (view, window) = Open(c);
        var row = UiHelpers.ItemList(view).ContainerFromIndex(0)!.GetVisualDescendants().OfType<ChatTimelineRow>().First();

        Assert.Contains(row.GetVisualDescendants().OfType<Path>(), p => p.IsEffectivelyVisible && p.Classes.Contains("ClaudeChatChevron"));
        Assert.False(AdvisorText(row).IsEffectivelyVisible);
        var toggle = row.GetVisualDescendants().OfType<ToggleButton>().Single();
        Assert.True(toggle.Focusable);
        Assert.True(toggle.IsHitTestVisible);

        toggle.Focus();
        UiHelpers.Press(window, Key.Enter);

        Assert.True(result.IsExpanded);
        var text = AdvisorText(row);
        Assert.True(text.IsEffectivelyVisible);
        Assert.Equal(4, text.Margin.Top);
        Assert.Equal(new[] { "ok" }, BoldWords(text));
        Assert.Equal(new[] { "Advisor has reviewed the conversation" }, UiHelpers.Texts(AdvisorSummary(row)));

        UiHelpers.Press(window, Key.Enter);
        Assert.False(result.IsExpanded);
        Assert.False(AdvisorText(row).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_declined_and_an_unavailable_result_say_so()
    {
        var c = new ChatConversation();
        var declined = new AdvisorResultItem("srvtoolu_1") { Outcome = AdvisorOutcome.Declined, Text = "Not this one." };
        var unavailable = new AdvisorResultItem("srvtoolu_2") { Outcome = AdvisorOutcome.Unavailable, ErrorCode = "overloaded", Text = "never shown" };
        var bare = new AdvisorResultItem("srvtoolu_3") { Outcome = AdvisorOutcome.Unavailable };
        c.Items.Add(declined);
        c.Items.Add(unavailable);
        c.Items.Add(bare);
        var (view, window) = Open(c);
        var list = UiHelpers.ItemList(view);
        ChatTimelineRow Row(int i) => list.ContainerFromIndex(i)!.GetVisualDescendants().OfType<ChatTimelineRow>().First();

        Assert.Equal(new[] { "Advisor declined to advise on this request" }, UiHelpers.Texts(Row(0)));
        Assert.True(declined.CanExpand); // a refusal with its words opens to them
        Assert.Contains(Row(0).GetVisualDescendants().OfType<Path>(), p => p.IsEffectivelyVisible);

        Assert.Equal(new[] { "Advisor unavailable (overloaded)" }, UiHelpers.Texts(Row(1)));
        Assert.Equal("Advisor unavailable (overloaded)", AutomationProperties.GetName(Row(1)));
        Assert.Equal(new[] { "Advisor unavailable" }, UiHelpers.Texts(Row(2)));
        // unavailable never opens, even with a text and the item told to
        Assert.False(unavailable.CanExpand);
        Assert.DoesNotContain(Row(1).GetVisualDescendants().OfType<Path>(), p => p.IsEffectivelyVisible);
        Assert.False(Row(1).GetVisualDescendants().OfType<ToggleButton>().Single().Focusable);
        unavailable.IsExpanded = true;
        UiHelpers.Pump();
        Assert.False(AdvisorText(Row(1)).IsEffectivelyVisible);

        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Equal(new[] { "O Advisor não quis opinar sobre este pedido" }, UiHelpers.Texts(Row(0)));
        Assert.Equal(new[] { "Advisor indisponível (overloaded)" }, UiHelpers.Texts(Row(1)));
        window.Close();
    }

    [AvaloniaFact]
    public void Footer_formats()
    {
        var c = new ChatConversation();
        c.Items.Add(new TurnFooterItem(4200, 38557, 502, 0.0839, false));
        c.Items.Add(new TurnFooterItem(125000, 1200, 3, 1.5, false));
        c.Items.Add(new TurnFooterItem(null, null, null, null, true));
        var (view, window) = Open(c);
        var list = UiHelpers.ItemList(view);

        Assert.Equal(new[] { "4.2 s · 38,557 in · 502 out · $0.08" }, UiHelpers.Texts(list.ContainerFromIndex(0)!));
        Assert.Equal(new[] { "2:05 · 1,200 in · 3 out · $1.50" }, UiHelpers.Texts(list.ContainerFromIndex(1)!));
        Assert.Empty(UiHelpers.Texts(list.ContainerFromIndex(2)!)); // nothing to tell: the footer is gone

        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Equal(new[] { "4,2 s · 38.557 entrada · 502 saída · US$ 0,08" }, UiHelpers.Texts(list.ContainerFromIndex(0)!));
        window.Close();
    }

    // ---- the list ----

    [AvaloniaFact]
    public void Sticks_to_the_end_until_the_user_scrolls_up()
    {
        var c = new ChatConversation();
        for (var i = 0; i < 100; i++) c.Items.Add(new UserMessageItem("message " + i));
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        Assert.True(UiHelpers.AtEnd(scroller));
        Assert.True(scroller.Offset.Y > 0);

        c.Items.Add(new UserMessageItem("new one"));
        UiHelpers.Pump();
        Assert.True(UiHelpers.AtEnd(scroller));
        Assert.Contains("new one", UiHelpers.Texts(view));

        scroller.Offset = new Vector(0, 100); // the user scrolls up to read
        UiHelpers.Pump();
        c.Items.Add(new UserMessageItem("while reading"));
        UiHelpers.Pump();
        Assert.Equal(100, scroller.Offset.Y);

        scroller.ScrollToEnd(); // back at the end, it sticks again
        UiHelpers.Pump();
        c.Items.Add(new UserMessageItem("last"));
        UiHelpers.Pump();
        Assert.True(UiHelpers.AtEnd(scroller));
        Assert.Contains("last", UiHelpers.Texts(view));
        window.Close();
    }

    [AvaloniaFact]
    public void Keeps_following_when_the_request_closes_as_the_next_lines_arrive()
    {
        // the request under the list goes (the list gets taller) in the same layout pass as the claude's next lines
        // come: the scroll viewer brings the offset down to keep it in range, and that is not the user scrolling up
        var lines = FixtureFiles.StreamLines("mode-and-model");
        var c = new ChatConversation();
        var next = 0;
        while (c.CurrentPermission == null) c.AppendLine(lines[next++]);
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        Assert.True(UiHelpers.AtEnd(scroller));
        Assert.True(scroller.Offset.Y > 0);

        c.AnswerPermission(c.CurrentPermission!, PermissionDecision.Allow);
        while (next < lines.Length) c.AppendLine(lines[next++]);
        UiHelpers.Pump();

        Assert.True(UiHelpers.AtEnd(scroller), $"offset {scroller.Offset.Y} of {scroller.Extent.Height - scroller.Viewport.Height}");
        c.Items.Add(new UserMessageItem("and the next one"));
        UiHelpers.Pump();
        Assert.True(UiHelpers.AtEnd(scroller));
        Assert.Contains("and the next one", UiHelpers.Texts(view));
        window.Close();
    }

    [AvaloniaFact]
    public void Reading_above_stays_when_the_request_closes_as_the_next_lines_arrive()
    {
        // the other side of the test above: the user went up to read before the request closed
        var lines = FixtureFiles.StreamLines("mode-and-model");
        var c = new ChatConversation();
        for (var i = 0; i < 60; i++) c.Items.Add(new UserMessageItem("earlier " + i));
        var next = 0;
        while (c.CurrentPermission == null) c.AppendLine(lines[next++]);
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        Assert.True(UiHelpers.AtEnd(scroller));
        scroller.Offset = new Vector(0, 50); // the user goes up to read
        UiHelpers.Pump();
        Assert.Equal(50, scroller.Offset.Y);

        c.AnswerPermission(c.CurrentPermission!, PermissionDecision.Allow);
        while (next < lines.Length) c.AppendLine(lines[next++]);
        UiHelpers.Pump();

        Assert.Equal(50, scroller.Offset.Y); // the list stays where the user is
        Assert.False(UiHelpers.AtEnd(scroller));
        window.Close();
    }

    // ---- scrolling on send, and what counts as the end ----

    /// <summary>A hundred messages, the list at its end, then the user up at 100 px from the top.</summary>
    private static (ChatConversation C, ClaudeChatView View, Window Window, ScrollViewer Scroller) ReadingAbove()
    {
        var c = new ChatConversation();
        for (var i = 0; i < 100; i++) c.Items.Add(new UserMessageItem("message " + i));
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        Assert.True(UiHelpers.AtEnd(scroller));
        scroller.Offset = new Vector(0, 100); // the user scrolls up to read
        UiHelpers.Pump();
        c.Items.Add(new AssistantTextItem { Text = "while reading" });
        UiHelpers.Pump();
        Assert.Equal(100, scroller.Offset.Y); // it no longer follows
        return (c, view, window, scroller);
    }

    [AvaloniaFact]
    public void Sending_scrolls_to_the_end_even_after_scrolling_up()
    {
        var (c, view, window, scroller) = ReadingAbove();
        Assert.True(view.ScrollToEndOnSend); // the default

        c.Submit("go on");
        UiHelpers.Pump();
        Assert.True(UiHelpers.AtEnd(scroller), $"offset {scroller.Offset.Y} of {scroller.Extent.Height - scroller.Viewport.Height}");
        Assert.Contains("go on", UiHelpers.Texts(view));

        c.Items.Add(new UserMessageItem("the next one")); // and it follows the end again
        UiHelpers.Pump();
        Assert.True(UiHelpers.AtEnd(scroller));
        Assert.Contains("the next one", UiHelpers.Texts(view));
        window.Close();

        // typed in the reply box and sent with Enter, the same
        (c, view, window, scroller) = ReadingAbove();
        UiHelpers.Input(view).Text = "typed";
        UiHelpers.Input(view).Focus();
        UiHelpers.Press(window, Key.Enter);
        UiHelpers.Pump();
        Assert.Contains(c.Items, i => i is UserMessageItem { Text: "typed" });
        Assert.True(UiHelpers.AtEnd(scroller));
        window.Close();
    }

    [AvaloniaFact]
    public void With_scroll_to_end_on_send_off_the_list_stays_put()
    {
        var (c, view, window, scroller) = ReadingAbove();
        view.ScrollToEndOnSend = false;

        c.Submit("go on");
        UiHelpers.Pump();
        Assert.Equal(100, scroller.Offset.Y); // where the user left it
        Assert.False(UiHelpers.AtEnd(scroller));
        window.Close();

        // at the end, it follows the new message as ever
        var at = new ChatConversation();
        for (var i = 0; i < 100; i++) at.Items.Add(new UserMessageItem("message " + i));
        (view, window) = Open(at);
        view.ScrollToEndOnSend = false;
        scroller = UiHelpers.Scroller(view);
        at.Submit("go on");
        UiHelpers.Pump();
        Assert.True(UiHelpers.AtEnd(scroller));
        window.Close();
    }

    [AvaloniaFact]
    public void Fifty_pixels_from_the_end_still_counts_as_the_end()
    {
        var c = new ChatConversation();
        for (var i = 0; i < 100; i++) c.Items.Add(new UserMessageItem("message " + i));
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        double End() => scroller.Extent.Height - scroller.Viewport.Height;

        scroller.Offset = new Vector(0, 0); // up to read: it stops following
        UiHelpers.Pump();
        scroller.Offset = new Vector(0, End() - 50); // back down to 50 px from the end: that is the end, it follows again
        UiHelpers.Pump();
        c.Items.Add(new UserMessageItem("new one"));
        UiHelpers.Pump();
        Assert.True(UiHelpers.AtEnd(scroller), $"offset {scroller.Offset.Y} of {End()}");

        scroller.Offset = new Vector(0, 0);
        UiHelpers.Pump();
        var away = End() - 80; // 80 px is not the end
        scroller.Offset = new Vector(0, away);
        UiHelpers.Pump();
        c.Items.Add(new UserMessageItem("another"));
        UiHelpers.Pump();
        Assert.Equal(away, scroller.Offset.Y);

        scroller.ScrollToEnd();
        UiHelpers.Pump();
        var up = End() - 30; // and going up from the end, even by less than 50 px, stops following
        scroller.Offset = new Vector(0, up);
        UiHelpers.Pump();
        c.Items.Add(new UserMessageItem("one more"));
        UiHelpers.Pump();
        Assert.Equal(up, scroller.Offset.Y);
        window.Close();
    }

    [AvaloniaFact]
    public void Coming_back_within_fifty_pixels_of_the_end_follows_again_without_a_jump()
    {
        var c = new ChatConversation();
        for (var i = 0; i < 100; i++) c.Items.Add(new UserMessageItem("message " + i));
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        double End() => scroller.Extent.Height - scroller.Viewport.Height;

        scroller.Offset = new Vector(0, 0); // up to read: it stops following
        UiHelpers.Pump();
        var back = End() - 40;
        scroller.Offset = new Vector(0, back); // the user's own move down to 40 px from the end: it follows again, from there
        UiHelpers.Pump();
        Assert.Equal(back, scroller.Offset.Y, 0.5);

        c.Items.Add(new UserMessageItem("new one")); // the content grew: now it goes to the end
        UiHelpers.Pump();
        Assert.True(UiHelpers.AtEnd(scroller), $"offset {scroller.Offset.Y} of {End()}");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(300)]
    [InlineData(1500)]
    public void Coming_back_near_the_end_over_rows_of_unlike_heights_does_not_jump(double from)
    {
        // rows of 1 to 9 lines: a move that draws rows not drawn before makes the list estimate its height again
        var c = new ChatConversation();
        for (var i = 0; i < 300; i++)
            c.Items.Add(new UserMessageItem(string.Join("\n", Enumerable.Range(0, 1 + i % 9).Select(l => "message " + i + " line " + l))));
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        double End() => scroller.Extent.Height - scroller.Viewport.Height;

        scroller.Offset = new Vector(0, End() - from); // up, as the scroll bar or Page Up go
        UiHelpers.Pump();
        var back = End() - 40;
        scroller.Offset = new Vector(0, back);          // and back down to 40 px from the end, in one move
        UiHelpers.Pump();
        Assert.Equal(back, scroller.Offset.Y, 0.5);     // where the user put it, whatever the estimate did

        // within 50 px of the end the list now has, it follows, and the next row takes it to the end; when the new estimate put
        // the end farther (from far above, the rows drawn were taller than the guess), it is not near the end and stays
        var follows = End() - scroller.Offset.Y <= 50;
        c.Items.Add(new UserMessageItem("new one"));
        UiHelpers.Pump();
        if (follows) Assert.True(UiHelpers.AtEnd(scroller), $"offset {scroller.Offset.Y} of {End()}");
        else Assert.Equal(back, scroller.Offset.Y, 0.5);
        window.Close();
    }

    [AvaloniaFact]
    public void Keeping_the_row_on_screen_in_place_is_not_the_user_scrolling_down()
    {
        var c = new ChatConversation();
        for (var i = 0; i < 100; i++) c.Items.Add(new UserMessageItem("message " + i));
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        var list = UiHelpers.ItemList(view);
        double End() => scroller.Extent.Height - scroller.Viewport.Height;
        double? Top(Control row) => row.TranslatePoint(default, scroller)?.Y;

        var up = End() - 30; // up from the end by 30 px: it stops following, within 50 px of the end
        scroller.Offset = new Vector(0, up);
        UiHelpers.Pump();
        var first = list.GetRealizedContainers().Where(r => r.IsVisible && Top(r) + r.Bounds.Height > 0.5).OrderBy(r => Top(r)).First();
        var item = first.DataContext!;
        var top = Top(first)!.Value;

        c.Items.Insert(0, new UserMessageItem("put in at the top\nover\nthree lines")); // the list moves down to keep the row in place
        UiHelpers.Pump();
        Assert.True(scroller.Offset.Y > up);
        Assert.Equal(top, Top(list.ContainerFromItem(item)!)!.Value, 0.5);

        // that move was the view's, not the user's: the list still does not follow
        c.Items.Add(new UserMessageItem("at the end"));
        UiHelpers.Pump();
        Assert.False(UiHelpers.AtEnd(scroller), $"offset {scroller.Offset.Y} of {End()}");
        Assert.Equal(top, Top(list.ContainerFromItem(item)!)!.Value, 0.5);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_following_the_first_message_on_screen_stays_in_place()
    {
        var c = new ChatConversation();
        for (var i = 0; i < 100; i++) c.Items.Add(new UserMessageItem("message " + i));
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        var list = UiHelpers.ItemList(view);
        double? Top(Control row) => row.TranslatePoint(default, scroller)?.Y;
        scroller.Offset = new Vector(0, 1500); // up, reading
        UiHelpers.Pump();
        var first = list.GetRealizedContainers().Where(r => r.IsVisible && Top(r) + r.Bounds.Height > 0.5).OrderBy(r => Top(r)).First();
        var item = first.DataContext!;
        var top = Top(first)!.Value;

        c.Items.Insert(0, new UserMessageItem("put in at the top\nover\nthree lines")); // a row comes above it
        UiHelpers.Pump();
        var row = list.ContainerFromItem(item)!;
        Assert.Equal(top, Top(row)!.Value, 0.5); // what the user reads did not move
        Assert.True(scroller.Offset.Y > 1500);  // the list did

        // following the end, the end is what stays
        scroller.ScrollToEnd();
        UiHelpers.Pump();
        c.Items.Insert(0, new UserMessageItem("another at the top"));
        c.Items.Add(new UserMessageItem("and one at the end"));
        UiHelpers.Pump();
        Assert.True(UiHelpers.AtEnd(scroller));
        Assert.Contains("and one at the end", UiHelpers.Texts(view));
        window.Close();
    }

    /// <summary>A time of a given local day.</summary>
    private static DateTimeOffset LocalTime(int year, int month, int day, int hour, int minute)
    {
        var time = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(time, TimeZoneInfo.Local.GetUtcOffset(time));
    }

    /// <summary>The date lines on screen, top to bottom.</summary>
    private static List<string?> DateLines(Visual root) =>
        root.GetVisualDescendants().OfType<DateSeparator>().Where(d => d.IsEffectivelyVisible)
            .OrderBy(d => d.TranslatePoint(default, root)!.Value.Y).Select(d => d.Date).ToList();

    [AvaloniaTheory]
    [InlineData(ChatLayout.Desktop)]
    [InlineData(ChatLayout.Touch)]
    public void A_date_line_marks_the_first_turn_and_each_day_change(ChatLayout layout)
    {
        // a turn sent before midnight, answered after it: "Sat, Oct 25" over the prompt, "Sun, Oct 26" over the answer of the next day
        var c = new ChatConversation { Clock = () => LocalTime(2025, 10, 26, 10, 0) };
        var prompt = new UserMessageItem("late question") { Timestamp = LocalTime(2025, 10, 25, 23, 50) };
        var before = new AssistantTextItem { Text = "before midnight", Timestamp = LocalTime(2025, 10, 25, 23, 55) };
        var after = new AssistantTextItem { Text = "after midnight", Timestamp = LocalTime(2025, 10, 26, 0, 5) };
        c.Items.Add(prompt);
        c.Items.Add(before);
        c.Items.Add(new ThinkingItem { Text = "no time of its own" });
        c.Items.Add(after);
        c.Items.Add(new TurnFooterItem(1000, 1, 1, null, false));
        c.Items.Add(new UserMessageItem("next morning") { Timestamp = LocalTime(2025, 10, 26, 9, 0) }); // the same day: no line
        var view = new ClaudeChatView { Conversation = c, Layout = layout };
        var window = layout == ChatLayout.Touch ? UiHelpers.ShowPhone(view) : UiHelpers.Show(view);
        UiHelpers.Scroller(view).ScrollToHome();
        UiHelpers.Pump();

        Assert.Equal(new[] { "Sat, Oct 25", "Sun, Oct 26" }, DateLines(view));
        // each at the top of its row: over the prompt's box, over the answer's text
        DateSeparator LineOf(ChatItem item) =>
            view.GetVisualDescendants().OfType<DateSeparator>().Single(d => d.IsEffectivelyVisible && ReferenceEquals(d.DataContext, item));
        var box = view.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("ClaudeChatUser") && ReferenceEquals(b.DataContext, prompt));
        Assert.True(LineOf(prompt).TranslatePoint(new Point(0, LineOf(prompt).Bounds.Height), view)!.Value.Y <= box.TranslatePoint(default, view)!.Value.Y + 0.5);
        var answer = view.GetVisualDescendants().OfType<MarkdownBlock>().Single(m => ReferenceEquals(m.DataContext, after));
        Assert.True(LineOf(after).TranslatePoint(new Point(0, LineOf(after).Bounds.Height), view)!.Value.Y <= answer.TranslatePoint(default, view)!.Value.Y + 0.5);

        // a message of a new day at the end gets its own; one of the same day none
        c.Items.Add(new UserMessageItem("a day later") { Timestamp = LocalTime(2025, 10, 27, 8, 0) });
        c.Items.Add(new AssistantTextItem { Text = "same day", Timestamp = LocalTime(2025, 10, 27, 8, 1) });
        UiHelpers.Pump();
        UiHelpers.Scroller(view).ScrollToEnd();
        UiHelpers.Pump();
        Assert.Contains("Mon, Oct 27", DateLines(view));
        Assert.Single(DateLines(view), d => d == "Mon, Oct 27");

        // in the view's language
        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Contains("seg, 27 de out", DateLines(view));

        // a message put in before the first takes the first line, when it is of another day
        UiHelpers.Scroller(view).ScrollToHome();
        UiHelpers.Pump();
        c.Items.Insert(0, new UserMessageItem("days before") { Timestamp = LocalTime(2025, 10, 20, 9, 0) });
        UiHelpers.Pump();
        UiHelpers.Scroller(view).ScrollToHome(); // the list kept what was on screen in place: the new one is above it
        UiHelpers.Pump();
        Assert.Equal(new[] { "seg, 20 de out", "sáb, 25 de out", "dom, 26 de out" }, DateLines(view).Take(3));
        window.Close();
    }

    [AvaloniaFact]
    public void A_date_line_moves_when_a_message_of_its_day_comes_before_or_the_first_of_its_day_goes()
    {
        var c = new ChatConversation { Clock = () => LocalTime(2025, 10, 27, 12, 0) };
        var u1 = new UserMessageItem("first day") { Timestamp = LocalTime(2025, 10, 25, 9, 0) };
        var a1 = new AssistantTextItem { Text = "answer of the first day", Timestamp = LocalTime(2025, 10, 25, 9, 1) };
        var u2 = new UserMessageItem("second day") { Timestamp = LocalTime(2025, 10, 26, 9, 0) };
        var a2 = new AssistantTextItem { Text = "answer of the second day", Timestamp = LocalTime(2025, 10, 26, 9, 1) };
        c.Items.Add(u1);
        c.Items.Add(a1);
        c.Items.Add(u2);
        c.Items.Add(a2);
        var (view, window) = Open(c);
        // the items under the date lines on screen, top to bottom
        List<object?> Marked() => view.GetVisualDescendants().OfType<DateSeparator>().Where(d => d.IsEffectivelyVisible)
            .OrderBy(d => d.TranslatePoint(default, view)!.Value.Y).Select(d => d.DataContext).ToList();
        Assert.Equal(new object[] { u1, u2 }, Marked());

        // a message of the second day put in before its first: the line goes to it
        var early = new UserMessageItem("earlier the same day") { Timestamp = LocalTime(2025, 10, 26, 8, 0) };
        c.Items.Insert(2, early);
        UiHelpers.Pump();
        Assert.Equal(new object[] { u1, early }, Marked());
        Assert.Equal(new[] { "Sat, Oct 25", "Sun, Oct 26" }, DateLines(view));

        // and before the first of the list
        var earliest = new UserMessageItem("earliest") { Timestamp = LocalTime(2025, 10, 25, 8, 0) };
        c.Items.Insert(0, earliest);
        UiHelpers.Pump();
        Assert.Equal(new object[] { earliest, early }, Marked());

        // the first of a day goes: the next of that day takes the line
        c.Items.Remove(early);
        UiHelpers.Pump();
        Assert.Equal(new object[] { earliest, u2 }, Marked());
        c.Items.Remove(earliest);
        UiHelpers.Pump();
        Assert.Equal(new object[] { u1, u2 }, Marked());
        Assert.Equal(new[] { "Sat, Oct 25", "Sun, Oct 26" }, DateLines(view));
        window.Close();
    }

    [AvaloniaFact]
    public void A_date_outside_this_year_adds_the_year()
    {
        var c = new ChatConversation { Clock = () => LocalTime(2026, 10, 28, 12, 0) };
        c.Items.Add(new UserMessageItem("last year") { Timestamp = LocalTime(2025, 10, 25, 15, 45) });
        c.Items.Add(new UserMessageItem("this year") { Timestamp = LocalTime(2026, 1, 2, 9, 0) });
        var (view, window) = Open(c);
        Assert.Equal(new[] { "Sat, Oct 25, 2025", "Fri, Jan 2" }, DateLines(view));
        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Equal(new[] { "sáb, 25 de out de 2025", "sex, 2 de jan" }, DateLines(view));
        window.Close();
    }

    [AvaloniaFact]
    public void Show_timestamps_off_hides_times_and_date_lines()
    {
        var sent = LocalTime(2026, 10, 25, 15, 45).AddSeconds(12);
        var c = new ChatConversation { Clock = () => sent };
        var prompt = new UserMessageItem("a question") { Timestamp = sent };
        var answer = new AssistantTextItem { Text = "an answer", Timestamp = sent.AddMinutes(1) };
        c.Items.Add(prompt);
        c.Items.Add(answer);
        var (view, window) = Open(c);
        Assert.True(view.ShowTimestamps); // the default
        TextBlock[] Stamps() => view.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.Classes.Contains("ClaudeChatStamp") && t.IsEffectivelyVisible).ToArray();
        var row = view.GetVisualDescendants().OfType<ChatTimelineRow>().Single(r => ReferenceEquals(r.DataContext, answer));

        Assert.Equal(new[] { "3:45 PM", "3:46 PM" }, Stamps().Select(t => t.Text));
        Assert.Equal(new[] { "Sun, Oct 25" }, DateLines(view));
        // the time's tooltip: the whole date and time, and its offset from UTC
        Assert.Equal(ChatStrings.FormatFullTime(sent), ToolTip.GetTip(Stamps()[0]));
        Assert.Equal(ChatStrings.FormatFullTime(sent.AddMinutes(1)), ToolTip.GetTip(Stamps()[1]));
        Assert.StartsWith("2026-10-25 15:45:12 GMT", ChatStrings.FormatFullTime(sent));
        Assert.Contains(":stamped", row.Classes);

        view.ShowTimestamps = false;
        UiHelpers.Pump();
        Assert.Empty(Stamps());
        Assert.Empty(DateLines(view));
        Assert.DoesNotContain(":stamped", row.Classes); // the answer takes the room of an answer without a time

        view.ShowTimestamps = true;
        UiHelpers.Pump();
        Assert.Equal(2, Stamps().Length);
        Assert.Equal(new[] { "Sun, Oct 25" }, DateLines(view));
        window.Close();

        // in the touch layout too, where the date line is all there is of the times
        var touch = UiHelpers.TouchView(c);
        window = UiHelpers.ShowPhone(touch);
        Assert.Equal(new[] { "dom, 25 de out" }, DateLines(touch));
        touch.ShowTimestamps = false;
        UiHelpers.Pump();
        Assert.Empty(DateLines(touch));
        window.Close();
    }

    [AvaloniaFact]
    public void A_subagents_steps_have_no_date_line()
    {
        var c = new ChatConversation { Clock = () => LocalTime(2026, 10, 25, 12, 0) };
        c.Items.Add(new UserMessageItem("look around") { Timestamp = LocalTime(2026, 10, 25, 11, 0) });
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("toolu_a", "Agent", J("{\"description\":\"Look around\",\"prompt\":\"go\"}"))));
        var agent = c.Items.OfType<ToolCallItem>().Single();
        // the agent's own first message and step, of another day even: the first of their list, yet not the conversation's
        var asked = new UserMessageItem("asked of the agent") { Timestamp = LocalTime(2026, 10, 26, 0, 5) };
        var step = new AssistantTextItem { Text = "a step of the agent", Timestamp = LocalTime(2026, 10, 26, 0, 6) };
        agent.Children.Add(asked);
        agent.Children.Add(step);
        agent.IsExpanded = true;
        var (view, window) = Open(c);
        Assert.Contains("asked of the agent", UiHelpers.Texts(view)); // the steps are drawn
        Assert.Contains(view.GetVisualDescendants().OfType<DateSeparator>(), d => ReferenceEquals(d.DataContext, step));
        Assert.Equal(new[] { "Sun, Oct 25" }, DateLines(view)); // the prompt's only
        window.Close();
    }

    // ---- the prompt pinned at the top ----

    /// <summary>Two turns, each a prompt and a long reply in 40 paragraphs, so the rows above the screen are not drawn.</summary>
    private static (ChatConversation C, UserMessageItem First, UserMessageItem Second) TwoLongTurns(string? firstText = null)
    {
        var c = new ChatConversation();
        var first = new UserMessageItem(firstText ?? "First question");
        var second = new UserMessageItem("Second question");
        foreach (var prompt in new[] { first, second })
        {
            c.Items.Add(prompt);
            for (var i = 0; i < 40; i++) c.Items.Add(new AssistantTextItem { Text = "Paragraph " + i + " of the answer to " + prompt.Text });
            c.Items.Add(new TurnFooterItem(1000, 1, 1, null, false));
        }
        return (c, first, second);
    }

    private static StickyPrompt Sticky(ClaudeChatView view) => view.GetVisualDescendants().OfType<StickyPrompt>().Single();

    /// <summary>The top of <paramref name="item"/>'s row in the view, bringing it into the list's drawn rows first.</summary>
    private static double RowTop(ClaudeChatView view, ChatItem item)
    {
        var list = UiHelpers.ItemList(view);
        var row = list.ContainerFromItem(item)!;
        return row.TranslatePoint(default, view)!.Value.Y;
    }

    /// <summary>Scrolls the list so the top of <paramref name="item"/>'s row is <paramref name="y"/> px under the top of the view.</summary>
    private static void ScrollRowTo(ClaudeChatView view, ChatItem item, double y)
    {
        var list = UiHelpers.ItemList(view);
        var scroller = UiHelpers.Scroller(view);
        list.ScrollIntoView(item);
        UiHelpers.Pump();
        var inList = list.ContainerFromItem(item)!.TranslatePoint(default, list)!.Value.Y;
        scroller.Offset = new Vector(0, inList - y);
        UiHelpers.Pump();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Scrolling_a_long_reply_pins_its_prompt_at_the_top(bool touch)
    {
        var (c, first, _) = TwoLongTurns();
        var view = touch ? UiHelpers.TouchView(c) : new ClaudeChatView { Conversation = c };
        var window = touch ? UiHelpers.ShowPhone(view) : UiHelpers.Show(view);
        var scroller = UiHelpers.Scroller(view);
        var sticky = Sticky(view);

        ScrollRowTo(view, c.Items[20], 0);                                // in the middle of the first reply
        Assert.True(sticky.IsVisible);
        Assert.Same(first, sticky.Item);
        Assert.Contains("First question", UiHelpers.Texts(sticky));
        Assert.Null(UiHelpers.ItemList(view).ContainerFromItem(first));   // its own row is far above, not drawn
        // a band of the side bar's color from the top of the view: 14 px over the bubble and 12 px under it, the last 12 px fading out
        var band = sticky.Band;
        Assert.Equal(0, band.TranslatePoint(default, view)!.Value.Y, 0.5);
        var bubble = sticky.Bubble;
        Assert.Contains("ClaudeChatStickyBubble", bubble.Classes);
        Assert.Equal(14, bubble.TranslatePoint(default, band)!.Value.Y, 0.5);
        Assert.Equal(band.Bounds.Height - 12, bubble.TranslatePoint(new Point(0, bubble.Bounds.Height), band)!.Value.Y, 0.5);
        Assert.Same(view.FindResource("ClaudeChat.Background"), sticky.Fill.Fill);
        Assert.Equal(12, sticky.Fade.Bounds.Height, 0.5);
        Assert.Equal(band.Bounds.Height, sticky.Fade.TranslatePoint(new Point(0, 12), band)!.Value.Y, 0.5);
        Assert.IsType<LinearGradientBrush>(sticky.Fade.OpacityMask);
        // as wide as the list's text, the bubble across all of it (in the touch layout too, where a row's bubble is at the right)
        var list = UiHelpers.ItemList(view);
        var text = list.TranslatePoint(new Point(list.Padding.Left, 0), view)!.Value.X;
        Assert.Equal(text, bubble.TranslatePoint(default, view)!.Value.X, 0.5);
        Assert.Equal(list.Bounds.Width - list.Padding.Left - list.Padding.Right, bubble.Bounds.Width, 0.5);
        Assert.NotNull(bubble.Cursor);                                    // a hand: a click goes to the turn

        scroller.Offset = new Vector(0, 0);                               // its row is on screen again: nothing pinned
        UiHelpers.Pump();
        Assert.False(sticky.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void With_pin_prompt_off_the_prompt_scrolls_away()
    {
        var (c, _, _) = TwoLongTurns();
        var view = new ClaudeChatView { Conversation = c, PinPrompt = false };
        var window = UiHelpers.Show(view);
        var sticky = Sticky(view);

        ScrollRowTo(view, c.Items[20], 0); // in the middle of the first reply: it would be pinned
        Assert.False(sticky.IsVisible);
        Assert.DoesNotContain("First question", UiHelpers.Texts(sticky));
        window.Close();
    }

    [AvaloniaFact]
    public void Turning_pin_prompt_off_hides_the_pinned_prompt_at_once_and_on_pins_it_again()
    {
        var (c, first, _) = TwoLongTurns();
        var view = new ClaudeChatView { Conversation = c };
        var window = UiHelpers.Show(view);
        var scroller = UiHelpers.Scroller(view);
        var sticky = Sticky(view);
        ScrollRowTo(view, c.Items[20], 0);
        Assert.True(sticky.IsVisible);
        var offset = scroller.Offset.Y;

        view.PinPrompt = false;
        UiHelpers.Pump();
        Assert.False(sticky.IsVisible);
        Assert.Equal(offset, scroller.Offset.Y, 0.5); // the list stays where it was

        view.PinPrompt = true;
        UiHelpers.Pump();
        Assert.True(sticky.IsVisible);
        Assert.Same(first, sticky.Item);
        Assert.Equal(offset, scroller.Offset.Y, 0.5);
        window.Close();
    }

    [AvaloniaFact]
    public void The_turn_header_keeps_its_spacing_with_pin_prompt_off()
    {
        Thickness Margin(bool pin)
        {
            var (c, _, _) = TwoLongTurns();
            var view = new ClaudeChatView { Conversation = c, PinPrompt = pin };
            var window = UiHelpers.Show(view);
            UiHelpers.Pump();
            var list = UiHelpers.ItemList(view);
            list.ScrollIntoView(c.Items[0]);
            UiHelpers.Pump();
            var margin = list.ContainerFromItem(c.Items[0])!.Margin;
            window.Close();
            return margin;
        }

        Assert.Equal(Margin(true), Margin(false));
    }

    [AvaloniaFact]
    public void The_pinned_prompt_waits_for_the_bubble_not_for_the_date_line_and_time()
    {
        var (c, first, _) = TwoLongTurns();
        first.Timestamp = new DateTimeOffset(2026, 10, 25, 9, 30, 0, TimeSpan.Zero);
        var (view, window) = Open(c);
        var sticky = Sticky(view);
        ScrollRowTo(view, first, 0);
        var row = UiHelpers.ItemList(view).ContainerFromItem(first)!;
        var bubble = row.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("ClaudeChatUser"));
        var offset = bubble.TranslatePoint(default, row)!.Value.Y;
        Assert.True(offset > 20);                                         // the date line and the time are over it

        ScrollRowTo(view, first, -(offset - 10));                         // the row's top is gone; the bubble is still in sight
        Assert.False(sticky.IsVisible);
        ScrollRowTo(view, first, -(offset + 5));                          // the bubble left the top: the band takes its place
        Assert.True(sticky.IsVisible);
        Assert.Same(first, sticky.Item);
        window.Close();
    }

    [AvaloniaFact]
    public void Show_in_conversation_puts_the_reply_under_the_pinned_prompt_not_behind_it()
    {
        var (c, first, _) = TwoLongTurns();
        var (view, window) = Open(c);
        var sticky = Sticky(view);
        var reply = (AssistantTextItem)c.Items[20];

        Assert.True(view.ShowInConversation(reply));
        UiHelpers.Pump();

        Assert.True(sticky.IsVisible);                                    // the turn's prompt is pinned over the top
        Assert.Same(first, sticky.Item);
        var bandBottom = sticky.Band.TranslatePoint(new Point(0, sticky.Band.Bounds.Height), view)!.Value.Y;
        Assert.True(RowTop(view, reply) >= bandBottom - 0.5, "the reply begins at " + RowTop(view, reply) + ", the band ends at " + bandBottom);
        window.Close();
    }

    [AvaloniaFact]
    public void The_next_prompt_pushes_the_pinned_one_out()
    {
        var (c, first, second) = TwoLongTurns();
        var (view, window) = Open(c);
        var sticky = Sticky(view);

        ScrollRowTo(view, second, 30);                                    // the next prompt's row 30 px under the top
        Assert.True(sticky.IsVisible);
        Assert.Same(first, sticky.Item);
        var band = sticky.Band;
        Assert.True(band.Bounds.Height > 30);
        var bottom = band.TranslatePoint(new Point(0, band.Bounds.Height), view)!.Value.Y;
        Assert.Equal(RowTop(view, second), bottom, 0.5);                  // pushed up by it: its bottom on the next row's top
        Assert.True(band.TranslatePoint(default, view)!.Value.Y < 0);

        ScrollRowTo(view, second, 120);                                   // further down, nothing pushes it
        Assert.Same(first, sticky.Item);
        Assert.Equal(0, band.TranslatePoint(default, view)!.Value.Y, 0.5);

        ScrollRowTo(view, c.Items[c.Items.IndexOf(second) + 20], 0);      // into the second reply: its prompt
        Assert.True(sticky.IsVisible);
        Assert.Same(second, sticky.Item);
        Assert.Contains("Second question", UiHelpers.Texts(sticky));
        window.Close();
    }

    [AvaloniaFact]
    public void Prompts_without_text_and_turns_before_any_prompt_pin_nothing()
    {
        var c = new ChatConversation();
        for (var i = 0; i < 40; i++) c.Items.Add(new AssistantTextItem { Text = "Resumed paragraph " + i });
        var image = new UserMessageItem("", new[] { ChatImage.FromBytes(Png(8, 8), "image/png") });
        c.Items.Add(image);
        for (var i = 0; i < 40; i++) c.Items.Add(new AssistantTextItem { Text = "About the image, paragraph " + i });
        var (view, window) = Open(c);
        var sticky = Sticky(view);

        ScrollRowTo(view, c.Items[20], 0);                                // a reply with no prompt before it
        Assert.False(sticky.IsVisible);
        ScrollRowTo(view, c.Items[c.Items.IndexOf(image) + 20], 0);       // the reply to an image sent without text
        Assert.False(sticky.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void The_pinned_prompt_is_at_most_forty_percent_of_the_view()
    {
        var (c, first, _) = TwoLongTurns(string.Join("\n", Enumerable.Range(1, 60).Select(i => "requirement " + i)));
        first.IsTextExpanded = true;                                      // opened: the whole 60 lines
        var (view, window) = Open(c);
        var sticky = Sticky(view);

        ScrollRowTo(view, c.Items[20], 0);
        Assert.Same(first, sticky.Item);
        var bubble = sticky.Bubble;
        Assert.Equal(0.4 * view.Bounds.Height, bubble.Bounds.Height, 0.5);  // 40 % of the view's height
        var inner = bubble.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is not null && s is not MessageAttachments);
        Assert.True(inner.Extent.Height > inner.Viewport.Height + 100);   // and it scrolls inside
        inner.Offset = new Vector(0, 200);
        UiHelpers.Pump();
        Assert.Equal(200, inner.Offset.Y, 0.5);

        window.Height = 500;                                              // a shorter view, a shorter cap
        UiHelpers.Pump();
        Assert.Equal(0.4 * view.Bounds.Height, sticky.Bubble.Bounds.Height, 0.5);
        window.Close();
    }

    [AvaloniaFact]
    public void A_click_on_the_pinned_prompt_scrolls_to_the_start_of_its_turn()
    {
        var (c, first, _) = TwoLongTurns();
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        var sticky = Sticky(view);
        ScrollRowTo(view, c.Items[20], 0);
        Assert.Same(first, sticky.Item);
        var before = scroller.Offset.Y;
        var text = sticky.Bubble.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text == "First question");

        UiHelpers.Click(window, text);
        Assert.True(sticky.IsWaiting);                                    // it waits 300 ms (a double click selects a word instead)
        Assert.Equal(TimeSpan.FromMilliseconds(300), StickyPrompt.ClickDelay);
        Assert.Equal(before, scroller.Offset.Y);
        sticky.Tick();                                                    // the timer's tick
        UiHelpers.Pump();
        Assert.False(sticky.IsWaiting);
        Assert.Equal(0, RowTop(view, first), 1);                          // the start of the turn at the top
        Assert.False(sticky.IsVisible);                                   // and its row is there, so nothing is pinned

        ScrollRowTo(view, c.Items[20], 0);                                // with text selected, a click does not scroll
        Assert.True(sticky.IsVisible);
        text = sticky.Bubble.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text == "First question");
        UiHelpers.Click(window, text);
        Assert.True(sticky.IsWaiting);
        text.SelectAll();                                                 // a word picked by a double click, before the 300 ms are up
        before = scroller.Offset.Y;
        sticky.Tick();
        UiHelpers.Pump();
        Assert.Equal(before, scroller.Offset.Y);
        Assert.True(sticky.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Show_more_in_the_pinned_prompt_opens_the_prompt_and_waits_for_no_scroll()
    {
        var (c, first, _) = TwoLongTurns(string.Join("\n", Enumerable.Range(1, 10).Select(i => "requirement " + i)));
        var (view, window) = Open(c);
        var sticky = Sticky(view);
        ScrollRowTo(view, c.Items[20], 0);
        Assert.Same(first, sticky.Item);
        var fold = sticky.Bubble.GetVisualDescendants().OfType<FoldedText>().Single();
        Assert.True(fold.IsFolded);                                       // folded as its row is
        Assert.Equal(60, fold.Bounds.Height, 0.5);

        UiHelpers.Click(window, fold.ShowMoreButton);
        Assert.False(sticky.IsWaiting);                                   // a button, not a click on the prompt
        Assert.True(first.IsTextExpanded);                                // the prompt's state: its row opens too
        Assert.True(fold.IsExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public void A_drag_on_the_pinned_prompt_is_no_click()
    {
        var (c, first, _) = TwoLongTurns();
        var (view, window) = Open(c);
        var sticky = Sticky(view);
        ScrollRowTo(view, c.Items[20], 0);
        Assert.Same(first, sticky.Item);
        var bubble = sticky.Bubble;

        // pressed on the bubble's padding, moved 30 px, let go on the bubble: a drag, nothing waits to scroll
        var from = bubble.TranslatePoint(new Point(3, 2), window)!.Value;
        var to = from + new Vector(30, 0);
        window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();
        Assert.False(sticky.IsWaiting);

        // so is a move of 8 px, past the desktop's slop (a tap of the touch layout may move that much)
        window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(from + new Vector(0, 8), RawInputModifiers.LeftMouseButton);
        window.MouseUp(from + new Vector(0, 8), MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();
        Assert.False(sticky.IsWaiting);

        // the same press let go where it was (or a pixel or two off) is a click
        window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(from + new Vector(2, 1), RawInputModifiers.LeftMouseButton);
        window.MouseUp(from + new Vector(2, 1), MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();
        Assert.True(sticky.IsWaiting);
        window.Close();
    }

    [AvaloniaFact]
    public void A_tap_on_the_pinned_prompt_in_the_touch_layout_may_move_more_than_a_mouse_click()
    {
        var (c, first, _) = TwoLongTurns();
        var view = UiHelpers.TouchView(c);
        var window = UiHelpers.ShowPhone(view);
        var sticky = Sticky(view);
        ScrollRowTo(view, c.Items[20], 0);
        Assert.Same(first, sticky.Item);
        var from = sticky.Bubble.TranslatePoint(new Point(24, 3), window)!.Value; // the bubble's padding, past its round corner
        Assert.Same(sticky.Bubble, UiHelpers.HitTest(window, from));

        // past the touch slop it is a drag
        window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(from + new Vector(0, StickyPrompt.TouchClickSlop + 4), RawInputModifiers.LeftMouseButton);
        window.MouseUp(from + new Vector(0, StickyPrompt.TouchClickSlop + 4), MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();
        Assert.False(sticky.IsWaiting);

        // a finger rolls a little as it taps: 8 px, a drag with a mouse, is still a tap there
        window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(from + new Vector(0, 8), RawInputModifiers.LeftMouseButton);
        window.MouseUp(from + new Vector(0, 8), MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();
        Assert.True(sticky.IsWaiting);
        window.Close();
    }

    [AvaloniaFact]
    public void A_finger_dragged_over_the_pinned_prompt_scrolls_the_list_once_its_own_text_does_not()
    {
        var (c, first, _) = TwoLongTurns(string.Join("\n", Enumerable.Range(1, 60).Select(i => "requirement " + i)));
        first.IsTextExpanded = true;                                      // a bubble that scrolls inside
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        var sticky = Sticky(view);
        ScrollRowTo(view, c.Items[20], 0);
        Assert.Same(first, sticky.Item);
        var inner = sticky.Bubble.GetVisualDescendants().OfType<ScrollViewer>().First(s => s is not MessageAttachments);
        var before = scroller.Offset.Y;

        sticky.TouchPressed();                                            // (the headless window has no fingers: the band's own steps)
        inner.Offset = new Vector(0, 50);                                 // the bubble's text took this move
        sticky.TouchMoved(-30);
        UiHelpers.Pump();
        Assert.Equal(before, scroller.Offset.Y);
        sticky.TouchMoved(-30);                                           // this one it did not take: the list scrolls with the finger
        UiHelpers.Pump();
        Assert.Equal(before + 30, scroller.Offset.Y, 0.5);
        sticky.TouchMoved(10);                                            // and back down
        UiHelpers.Pump();
        Assert.Equal(before + 20, scroller.Offset.Y, 0.5);

        view.ScrollListBy(-1e6);                                          // never past its ends
        Assert.Equal(0, scroller.Offset.Y);
        view.ScrollListBy(1e7);
        Assert.Equal(scroller.Extent.Height - scroller.Viewport.Height, scroller.Offset.Y, 0.5);
        window.Close();
    }

    [AvaloniaFact]
    public void Show_more_in_the_pinned_prompt_is_a_44_px_target_always_shown_in_the_touch_layout()
    {
        var (c, first, _) = TwoLongTurns(string.Join("\n", Enumerable.Range(1, 10).Select(i => "requirement " + i)));
        var view = UiHelpers.TouchView(c);
        var window = UiHelpers.ShowPhone(view);
        var sticky = Sticky(view);
        ScrollRowTo(view, c.Items[20], 0);
        Assert.Same(first, sticky.Item);
        var fold = sticky.Bubble.GetVisualDescendants().OfType<FoldedText>().Single();
        var more = fold.ShowMoreButton;
        Assert.True(more.IsEffectivelyVisible);
        Assert.Equal(1, more.Opacity);
        Assert.True(more.Bounds.Width >= 44 && more.Bounds.Height >= 44, more.Bounds.ToString());
        var corner = more.TranslatePoint(new Point(2, 2), window)!.Value;  // a tap near the corner of its target
        window.MouseDown(corner, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(corner, MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();
        Assert.True(first.IsTextExpanded);
        Assert.False(sticky.IsWaiting);
        window.Close();
    }

    [AvaloniaFact]
    public void The_wheel_over_the_pinned_prompt_scrolls_the_list()
    {
        var (c, first, _) = TwoLongTurns();
        var (view, window) = Open(c);
        var scroller = UiHelpers.Scroller(view);
        var sticky = Sticky(view);
        ScrollRowTo(view, c.Items[20], 0);
        Assert.Same(first, sticky.Item);
        var before = scroller.Offset.Y;
        var at = sticky.Bubble.TranslatePoint(new Point(20, 10), window)!.Value;
        window.MouseWheel(at, new Vector(0, -1), RawInputModifiers.None);  // down
        UiHelpers.Pump();
        Assert.True(scroller.Offset.Y > before, $"{scroller.Offset.Y} after {before}");
        window.Close();
    }

    // ---- images in a message, and what a command printed ----

    private static byte[] Png(int w, int h)
    {
        using var bmp = new SkiaSharp.SKBitmap(w, h, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul);
        bmp.Erase(new SkiaSharp.SKColor(30, 120, 200));
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static List<Button> Thumbnails(Visual root) =>
        root.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("ClaudeChatMessageImage")).ToList();

    [AvaloniaFact]
    public void User_message_shows_thumbnails()
    {
        var c = new ChatConversation();
        c.Items.Add(new UserMessageItem("look at these", new[]
        {
            ChatImage.FromBytes(Png(96, 48), "image/png"),
            ChatImage.FromBytes(Png(1000, 500), "image/jpeg"),
        }));
        c.Items.Add(new UserMessageItem("", new[] { ChatImage.FromBytes(Png(20, 30), "image/png") }));
        var (view, window) = Open(c);

        var boxes = view.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("ClaudeChatUser")).ToList();
        Assert.Equal(2, boxes.Count);
        var thumbs = Thumbnails(boxes[0]);
        Assert.Equal(2, thumbs.Count);

        // above the text, as the extension's message attachments (0.4.0), 6 px over it; as the extension's 2.1.309
        // thumbnails, the picture 48 px high and in proportion up to 120 px wide, in a 1 px frame; 4 px apart, in one row
        var text = boxes[0].GetVisualDescendants().OfType<SelectableTextBlock>().Single();
        Assert.Equal("look at these", text.Text);
        var first = thumbs[0].TranslatePoint(default, boxes[0])!.Value;
        var row = boxes[0].GetVisualDescendants().OfType<MessageAttachments>().Single();
        Assert.Equal(6, text.FindAncestorOfType<FoldedText>()!.Bounds.Top - row.Bounds.Bottom, 1); // the text's box, which folds a long one
        Assert.Equal(50, row.Bounds.Height, 1); // 48 and the frame
        Assert.Equal(first.Y, thumbs[1].TranslatePoint(default, boxes[0])!.Value.Y, 1);
        Assert.True(first.Y + 50 <= text.TranslatePoint(default, boxes[0])!.Value.Y);
        Assert.Equal(new Size(98, 50), thumbs[0].Bounds.Size);
        Assert.Equal(new Size(98, 50), thumbs[1].Bounds.Size);
        Assert.Equal(first.X + 98 + 4, thumbs[1].TranslatePoint(default, boxes[0])!.Value.X, 1);
        var frame = thumbs[0].GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_ChatButton");
        Assert.Equal(new CornerRadius(8), frame.CornerRadius);
        Assert.Equal(new Thickness(1), frame.BorderThickness);
        Assert.Equal(new CornerRadius(7), thumbs[0].GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("ClaudeChatMessageImageClip")).CornerRadius);
        Assert.Equal("image.png", Avalonia.Automation.AutomationProperties.GetName(thumbs[0]));
        Assert.Equal("image-2.jpg", Avalonia.Automation.AutomationProperties.GetName(thumbs[1]));

        // a message with only an image: no empty line of text over it
        Assert.False(boxes[1].GetVisualDescendants().OfType<FoldedText>().Single().IsVisible); // the text's box (0.6.0)
        Assert.Equal(new Size(34, 50), Thumbnails(boxes[1])[0].Bounds.Size); // a small image is drawn 48 px high too

        // a click opens the preview, the one of the reply box's images
        var preview = view.GetVisualDescendants().OfType<ImagePreview>().Single();
        UiHelpers.Click(window, thumbs[1]);
        Assert.True(preview.IsEffectivelyVisible);
        Assert.Equal("image-2.jpg", Avalonia.Automation.AutomationProperties.GetName(preview));
        Assert.Equal(1000, ((Avalonia.Media.Imaging.Bitmap)preview.GetVisualDescendants().OfType<Image>().Single().Source!).PixelSize.Width);
        UiHelpers.Press(window, Avalonia.Input.Key.Escape);
        Assert.False(preview.IsVisible);

        // read-only: the thumbnails stay, and still open the preview
        view.IsReadOnly = true;
        UiHelpers.Pump();
        thumbs = Thumbnails(view);
        Assert.Equal(3, thumbs.Count);
        Assert.All(thumbs, t => Assert.True(t.IsEffectivelyVisible));
        UiHelpers.Click(window, thumbs[0]);
        Assert.True(preview.IsEffectivelyVisible);
        Assert.Equal("image.png", Avalonia.Automation.AutomationProperties.GetName(preview));
        UiHelpers.Click(window, UiHelpers.ButtonWithText(preview, "Close"));
        Assert.False(preview.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Thumbnails_decode_small()
    {
        var c = new ChatConversation();
        c.Items.Add(new UserMessageItem("", new[]
        {
            ChatImage.FromBytes(Png(1000, 500), "image/png"),
            ChatImage.FromBytes(Png(2000, 50), "image/png"), // so wide that the width is what limits it
        }));
        c.Attachments.Add(ChatImage.FromBytes(Png(1568, 39), "image/png"));
        var (view, window) = Open(c);

        var images = Thumbnails(view).Select(t => t.GetVisualDescendants().OfType<Image>().Single()).ToList();
        Assert.Equal(2, images.Count);
        UiHelpers.PumpUntil(() => images.All(i => i.Source != null)); // decoded off the UI thread
        // twice the 48 px it is drawn at; the long one, cut at its sides, held to four times twice its 120 px
        Assert.Equal(new Size(96, 48), images[0].Bounds.Size);
        Assert.Equal(new PixelSize(192, 96), ((Avalonia.Media.Imaging.Bitmap)images[0].Source!).PixelSize);
        Assert.Equal(new Size(120, 48), images[1].Bounds.Size);
        Assert.Equal(new PixelSize(960, 24), ((Avalonia.Media.Imaging.Bitmap)images[1].Source!).PixelSize);

        // the reply box's 12 px thumbnail: both sides at 24 px at most, however long the image
        var strip = view.GetVisualDescendants().OfType<AttachmentStrip>().Single();
        var pill = ((Avalonia.Media.Imaging.Bitmap)strip.GetVisualDescendants().OfType<Image>().Single().Source!).PixelSize;
        Assert.True(pill.Width <= 24 && pill.Height <= 24, pill.ToString());
        window.Close();
    }

    [AvaloniaFact]
    public void Thumbnails_decode_off_the_ui_thread()
    {
        var cache = MessageImages.Thumbnails;
        var run = cache.Run;
        var pending = new List<(Func<Avalonia.Media.Imaging.Bitmap?> Work, System.Threading.Tasks.TaskCompletionSource<Avalonia.Media.Imaging.Bitmap?> Done)>();
        cache.Run = work =>
        {
            var done = new System.Threading.Tasks.TaskCompletionSource<Avalonia.Media.Imaging.Bitmap?>();
            pending.Add((work, done));
            return done.Task;
        };
        // the decode ends on another thread, as Task.Run's does
        void Finish(int i) => System.Threading.Tasks.Task.Run(() => pending[i].Done.SetResult(pending[i].Work()));
        try
        {
            var c = new ChatConversation();
            c.Items.Add(new UserMessageItem("", new[] { ChatImage.FromBytes(Png(100, 50), "image/png") }));
            var (view, window) = Open(c);
            Image Shown() => Thumbnails(view).Single().GetVisualDescendants().OfType<Image>().Single();

            // realized without its picture, at its size already; the picture comes when the decode ends
            var first = Shown();
            Assert.Null(first.Source);
            Assert.Equal(new Size(98, 50), Thumbnails(view).Single().Bounds.Size); // its place is kept
            Assert.Single(pending);
            Finish(0);
            UiHelpers.PumpUntil(() => first.Source != null);
            Assert.Equal(new PixelSize(100, 50), ((Avalonia.Media.Imaging.Bitmap)first.Source!).PixelSize);

            // the control taken for other messages (the list recycles it) while their decodes run: the one that ends
            // for a message no longer shown does not reach it
            var images = view.GetVisualDescendants().OfType<MessageImages>().Single();
            images.Images = new[] { ChatImage.FromBytes(Png(60, 30), "image/png") };
            UiHelpers.Pump();
            var stale = Shown();
            images.Images = new[] { ChatImage.FromBytes(Png(30, 60), "image/png") };
            UiHelpers.Pump();
            var current = Shown();
            Assert.Equal(3, pending.Count);
            Finish(1);
            UiHelpers.Settle();
            Assert.Null(current.Source);
            Assert.Null(stale.Source);
            Finish(2);
            UiHelpers.PumpUntil(() => current.Source != null);
            Assert.Equal(new PixelSize(30, 60), ((Avalonia.Media.Imaging.Bitmap)current.Source!).PixelSize);

            // decoded once: shown again, it is there at once
            images.Images = new[] { c.Items.OfType<UserMessageItem>().Single().Images[0] };
            UiHelpers.Pump();
            Assert.NotNull(Shown().Source);
            Assert.Equal(3, pending.Count);
            window.Close();
        }
        finally
        {
            cache.Run = run;
        }
    }

    [AvaloniaFact]
    public void Command_output_is_text()
    {
        var c = new ChatConversation();
        c.Items.Add(new UserMessageItem("/hello Ana"));
        c.Items.Add(new CommandOutputItem("Hello, Ana!\n  two spaces in"));
        c.Items.Add(new AssistantTextItem { Text = "after" });
        var (view, window) = Open(c);

        var output = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Classes.Contains("ClaudeChatCommandOutput"));
        Assert.Equal("Hello, Ana!\n  two spaces in", output.Text);
        Assert.Equal(Resource(view, "ClaudeChat.MonoFontFamily"), output.FontFamily);
        Assert.Equal(Resource(view, "ClaudeChat.CodeFontSize"), output.FontSize);
        Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(Resource(view, "ClaudeChat.ForegroundMuted")).Color,
            Assert.IsAssignableFrom<ISolidColorBrush>(output.Foreground).Color);

        // in the timeline like an answer, without a dot
        var row = output.FindAncestorOfType<ChatTimelineRow>()!;
        Assert.Equal(30, output.TranslatePoint(default, row)!.Value.X, 0);
        Assert.False(row.GetVisualDescendants().OfType<Ellipse>().Single(e => e.Name == "PART_Dot").IsEffectivelyVisible);

        // the line of the run starts where its dot would be and goes on, unbroken, into the answer after it
        var line = row.GetVisualDescendants().OfType<Rectangle>().Single(r => r.Name == "PART_Line");
        Assert.True(line.IsEffectivelyVisible);
        Assert.Equal(18, line.TranslatePoint(default, row)!.Value.Y, 0);
        Assert.Equal(row.Bounds.Height, line.TranslatePoint(default, row)!.Value.Y + line.Bounds.Height, 0);
        var next = view.GetVisualDescendants().OfType<ChatTimelineRow>().Single(r => r.DataContext is AssistantTextItem);
        Assert.Equal(row.TranslatePoint(new Point(0, row.Bounds.Height), view)!.Value.Y, next.TranslatePoint(default, view)!.Value.Y, 0);
        var nextLine = next.GetVisualDescendants().OfType<Rectangle>().Single(r => r.Name == "PART_Line");
        Assert.True(nextLine.IsEffectivelyVisible);
        Assert.Equal(0, nextLine.TranslatePoint(default, next)!.Value.Y, 0);

        // alone between the user's messages: no line at all
        c.Items.RemoveAt(2);
        c.Items.Add(new UserMessageItem("thanks"));
        UiHelpers.Pump();
        Assert.False(line.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Command_output_of_the_recording_shows_as_a_divider()
    {
        var c = UiHelpers.Recording("commands", "transcript");
        var item = c.Items.OfType<DividerItem>().First();
        var (view, window) = Open(c);
        UiHelpers.ItemList(view).ScrollIntoView(item);
        UiHelpers.Pump();
        Assert.Contains(view.GetVisualDescendants().OfType<DividerLine>(),
            d => ReferenceEquals(d.DataContext, item) && d.Label.Text == "Compacted" && d.IsEffectivelyVisible);
        window.Close();
    }

    // ---- the divider of a command that printed one line ----

    private static DividerLine DividerOf(ClaudeChatView view, DividerItem item) =>
        view.GetVisualDescendants().OfType<DividerLine>().Single(d => ReferenceEquals(d.DataContext, item));

    private static (ClaudeChatView View, Window Window) OpenWith(ChatConversation c, bool touch)
    {
        if (!touch) return Open(c);
        var view = UiHelpers.TouchView(c);
        return (view, UiHelpers.ShowPhone(view));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_divider_is_its_text_between_two_wavy_rules(bool touch)
    {
        var item = new DividerItem("Compacted");
        var c = new ChatConversation();
        c.Items.Add(item);
        var (view, window) = OpenWith(c, touch);
        var line = DividerOf(view, item);
        var label = line.Label;

        Assert.Equal("Compacted", label.Text);
        Assert.Equal(Resource(view, "ClaudeChat.CodeFontSize"), label.FontSize);                       // .9em
        var muted = Assert.IsAssignableFrom<ISolidColorBrush>(Resource(view, "ClaudeChat.DisabledForeground")).Color;
        Assert.Equal(muted, Assert.IsAssignableFrom<ISolidColorBrush>(label.Foreground).Color);
        Assert.Equal(muted, Assert.IsAssignableFrom<ISolidColorBrush>(line.Foreground).Color);

        // the rules of the date line: 7 px tall, 10 px from the text, as wide as each other, and 32 px at least
        Assert.Equal(DateSeparator.WaveHeight, line.LeftRule.Height);
        Assert.InRange(line.RightRule.Width, line.LeftRule.Width - 1, line.LeftRule.Width + 1);
        Assert.True(line.LeftRule.Width >= DateSeparator.MinRuleWidth);
        Assert.InRange(label.Bounds.Left - line.LeftRule.Right, DateSeparator.Gap - 1, DateSeparator.Gap + 1);
        Assert.InRange(line.RightRule.Left - label.Bounds.Right, DateSeparator.Gap - 1, DateSeparator.Gap + 1);
        Assert.InRange(label.Bounds.Top + label.Bounds.Height / 2, line.Bounds.Height / 2 - 1, line.Bounds.Height / 2 + 1);
        Assert.InRange(line.LeftRule.Top + line.LeftRule.Height / 2, line.Bounds.Height / 2 - 1, line.Bounds.Height / 2 + 1);
        Assert.True(line.Bounds.Height >= label.Bounds.Height + 2 * DateSeparator.VerticalPadding - 1);  // 8 px over and under
        if (touch) Assert.True(line.Bounds.Height >= 44);                                              // a finger tall
        Assert.False(line.IsOpenable);                                                                  // it fits: nothing to open

        UiHelpers.Click(window, line);
        Assert.False(item.IsOpen);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cut_divider_shows_the_whole_text_on_click(bool touch)
    {
        var text = string.Join(" ", Enumerable.Repeat("a long line that a command printed", 12));
        var item = new DividerItem(text);
        var c = new ChatConversation();
        c.Items.Add(item);
        var (view, window) = OpenWith(c, touch);
        var line = DividerOf(view, item);
        var label = line.Label;

        Assert.True(line.IsOpenable);                                                                   // the label is cut
        Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
        var oneLine = label.Bounds.Height;
        Assert.True(label.Bounds.Width <= line.Bounds.Width - 2 * (DateSeparator.MinRuleWidth + DateSeparator.Gap) + 1);

        UiHelpers.Click(window, line);                                                                  // opened: every line of it
        Assert.True(item.IsOpen);
        Assert.Equal(text, label.Text);
        Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
        Assert.True(label.Bounds.Height > oneLine * 2, "the text takes as many lines as it needs");
        Assert.True(label.Bounds.Width <= line.Bounds.Width - 2 * (DateSeparator.MinRuleWidth + DateSeparator.Gap) + 1);
        Assert.True(line.LeftRule.Width >= DateSeparator.MinRuleWidth - 1);                              // and the rules stay on both sides
        Assert.True(line.RightRule.Width >= DateSeparator.MinRuleWidth - 1);

        UiHelpers.Click(window, line);                                                                  // closed
        Assert.False(item.IsOpen);
        Assert.InRange(label.Bounds.Height, oneLine - 1, oneLine + 1);
        window.Close();
    }

    [AvaloniaFact]
    public void A_view_of_330_px_or_less_shows_the_short_label_until_it_is_opened()
    {
        var item = new DividerItem("Switched to Opus 5.5", "Switched model");
        var c = new ChatConversation();
        c.Items.Add(item);
        var view = new ClaudeChatView { Conversation = c };
        var window = UiHelpers.Show(view, 320, 600);
        var line = DividerOf(view, item);

        Assert.Equal("Switched model", line.Label.Text);
        Assert.True(line.IsOpenable);                                                                   // there is a longer text to show
        UiHelpers.Click(window, line);
        Assert.True(item.IsOpen);
        Assert.Equal("Switched to Opus 5.5", line.Label.Text);
        UiHelpers.Click(window, line);
        Assert.Equal("Switched model", line.Label.Text);

        line.Focus();                                                                                   // the keyboard opens it too
        UiHelpers.Press(window, Key.Enter);
        Assert.True(item.IsOpen);
        UiHelpers.Press(window, Key.Space);
        Assert.False(item.IsOpen);

        window.Width = 600;                                                                             // wider: the whole text fits
        UiHelpers.Pump();
        UiHelpers.Pump();
        Assert.Equal("Switched to Opus 5.5", line.Label.Text);
        Assert.False(line.IsOpenable);
        window.Close();
    }

    // ---- /copy: the meta line ----

    private static ChatConversation WithOneReply(string reply)
    {
        var c = new ChatConversation();
        c.Items.Add(new UserMessageItem("question"));
        c.Items.Add(new AssistantTextItem { Text = reply });
        c.Items.Add(new TurnFooterItem(null, null, null, null, false));
        return c;
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Copy_reports_characters_and_lines_in_a_meta_line(bool touch)
    {
        var copied = new List<string>();
        ChatClipboard.Override = text => { copied.Add(text); return System.Threading.Tasks.Task.CompletedTask; };
        try
        {
            var c = WithOneReply("line one\nline two");
            var view = touch ? UiHelpers.TouchView(c) : new ClaudeChatView { Conversation = c };
            var window = touch ? UiHelpers.ShowPhone(view) : UiHelpers.Show(view);

            c.Submit("/copy");
            UiHelpers.Pump();

            Assert.Equal(new[] { "line one\nline two" }, copied);
            var item = Assert.IsType<MetaLineItem>(c.Items.Last());
            Assert.Equal(touch ? "Copiado para a área de transferência (17 caracteres, 2 linhas)" : "Copied to clipboard (17 characters, 2 lines)", item.Text);

            // the line: italic, the secondary color at 80%, 8 px of padding, 4 px over and under, and selectable
            var line = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Classes.Contains("ClaudeChatMetaLine"));
            Assert.Equal(item.Text, line.Text);
            Assert.Equal(FontStyle.Italic, line.FontStyle);
            Assert.Equal(0.8, line.Opacity);
            Assert.Equal(new Thickness(8), line.Padding);
            Assert.Equal(new Thickness(0, 4), line.Margin);
            Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(Resource(view, "ClaudeChat.ForegroundMuted")).Color,
                Assert.IsAssignableFrom<ISolidColorBrush>(line.Foreground).Color);

            // not in the timeline: no row with a dot and a line, and it breaks no run
            Assert.Null(line.FindAncestorOfType<ChatTimelineRow>());
            Assert.False(ChatTimelineRow.IsTimeline(item));
            var answer = view.GetVisualDescendants().OfType<ChatTimelineRow>().Single(r => r.DataContext is AssistantTextItem);
            Assert.True(line.TranslatePoint(default, view)!.Value.Y > answer.TranslatePoint(default, view)!.Value.Y, "it comes after the answer");
            window.Close();
        }
        finally { ChatClipboard.Override = null; }
    }

    [AvaloniaFact]
    public void Copy_says_so_when_the_clipboard_refuses_and_the_line_is_text_of_the_list()
    {
        ChatClipboard.Override = _ => throw new InvalidOperationException("refused");
        try
        {
            var c = WithOneReply("hello");
            var (view, window) = Open(c);
            c.Submit("/copy");
            UiHelpers.Pump();
            Assert.Equal("Could not copy to clipboard", Assert.IsType<MetaLineItem>(c.Items.Last()).Text);
            Assert.Contains(view.GetVisualDescendants().OfType<SelectableTextBlock>(),
                t => t.Classes.Contains("ClaudeChatMetaLine") && t.Text == "Could not copy to clipboard" && t.IsEffectivelyVisible);
            window.Close();
        }
        finally { ChatClipboard.Override = null; }
    }

    [AvaloniaFact]
    public void Copy_lines_follow_the_language_of_the_view_when_it_changes()
    {
        var copied = new List<string>();
        ChatClipboard.Override = text => { copied.Add(text); return System.Threading.Tasks.Task.CompletedTask; };
        try
        {
            var c = WithOneReply("hello");
            var (view, window) = Open(c);
            c.Submit("/copy 2");
            Assert.Equal("Only 1 assistant messages available to copy", Assert.IsType<MetaLineItem>(c.Items.Last()).Text);
            view.Strings = ChatStrings.PortugueseBrazil;
            c.Submit("/copy");
            UiHelpers.Pump();
            Assert.Equal("Copiado para a área de transferência (5 caracteres, 1 linha)", Assert.IsType<MetaLineItem>(c.Items.Last()).Text);
            Assert.Single(copied);
            window.Close();
        }
        finally { ChatClipboard.Override = null; }
    }

    // ---- Bash and PowerShell: the copy button on the command's row ----

    private const string LongCommand = "cd build\nmake -j8 && echo 'built'\necho done # a long comment to cut the line";

    private static (ChatConversation C, ToolCallItem Tool) Command(string tool, string command, string? output = null)
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", tool, J(JsonSerializer.Serialize(new { command, description = "Builds it" })))));
        if (output != null) c.Apply(new UserBlock(null, new ToolResultBlock("t1", output, false), null, false, false));
        return (c, c.Items.OfType<ToolCallItem>().Single());
    }

    private static Button CopyButton(Visual root, ToolCallItem tool) =>
        ViewOf(root, tool).GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("ClaudeChatCopyCode"));

    private static Path CopyIcon(Button button) => button.GetVisualDescendants().OfType<Path>().Single();

    /// <summary>Runs frames until <paramref name="done"/>, for what a transition of 0.15 s brings (5 s at most).</summary>
    private static void FadeUntil(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(5))
        {
            System.Threading.Thread.Sleep(20);
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            UiHelpers.Pump();
        }
        Assert.True(done());
    }

    private static void MoveTo(Window window, Control control, double x, double y)
    {
        window.MouseMove(control.TranslatePoint(new Point(x, y), window)!.Value, RawInputModifiers.None);
        UiHelpers.Pump();
    }

    [AvaloniaTheory]
    [InlineData("Bash")]
    [InlineData("PowerShell")]
    public void The_copy_button_copies_the_whole_command_and_turns_into_a_check(string name)
    {
        var copied = new List<string>();
        ChatClipboard.Override = text => { copied.Add(text); return System.Threading.Tasks.Task.CompletedTask; };
        try
        {
            var (c, tool) = Command(name, LongCommand, "built");
            var (view, window) = Open(c, ChatStrings.English);
            var button = CopyButton(view, tool);
            var icon = CopyIcon(button);

            // like the extension's: a 14 px icon, 4 px inside, the editor's background, a 1 px border, 4 px corners
            Assert.Equal(new Thickness(4), button.Padding);
            Assert.Equal(new Thickness(1), button.BorderThickness);
            Assert.Equal(new CornerRadius(4), button.CornerRadius);
            Assert.Same(Resource(view, "ClaudeChat.ToolBackground"), button.Background);
            Assert.Same(Resource(view, "ClaudeChat.BorderStrong"), button.BorderBrush);
            Assert.Same(Resource(view, "ClaudeChat.ForegroundMuted"), button.Foreground);
            var box = Assert.IsType<Viewbox>(button.Content);
            Assert.Equal(new Size(14, 14), box.Bounds.Size);
            Assert.Equal("Copy code", ToolTip.GetTip(button));
            Assert.Equal("Copy code to clipboard", AutomationProperties.GetName(button));
            Assert.Equal(icon.FindResource("ClaudeChat.Icon.Copy"), icon.Data);

            // at the top right of the IN row, 4 px in
            var row = button.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("ClaudeChatToolRow"));
            var corner = button.TranslatePoint(new Point(button.Bounds.Width, 0), row)!.Value;
            Assert.Equal(row.Bounds.Width - 4, corner.X, 1);
            Assert.Equal(4, corner.Y, 1);

            UiHelpers.Click(window, button);
            Assert.Equal(new[] { LongCommand }, copied); // the whole command, not the 60 px that show
            Assert.True(ViewOf(view, tool).IsCopied);
            Assert.Equal(icon.FindResource("ClaudeChat.Icon.Check"), icon.Data);
            Assert.Equal("Copied", AutomationProperties.GetName(button));
            Assert.True(ViewOf(view, tool).IsCopyTicking); // a timer of 2 s takes the check away

            ViewOf(view, tool).EndCopied();                // 2 s later
            UiHelpers.Pump();
            Assert.False(ViewOf(view, tool).IsCopyTicking);
            Assert.Equal(icon.FindResource("ClaudeChat.Icon.Copy"), icon.Data);
            Assert.Equal("Copy code to clipboard", AutomationProperties.GetName(button));

            view.Strings = ChatStrings.PortugueseBrazil;   // the texts follow the language
            UiHelpers.Pump();
            button = CopyButton(view, tool);
            Assert.Equal("Copiar código", ToolTip.GetTip(button));
            Assert.Equal("Copiar código para a área de transferência", AutomationProperties.GetName(button));
            window.Close();
        }
        finally { ChatClipboard.Override = null; }
    }

    [AvaloniaFact]
    public void The_check_survives_a_redraw_of_the_row_and_a_refused_copy_confirms_nothing()
    {
        var accept = true;
        ChatClipboard.Override = _ => accept ? System.Threading.Tasks.Task.CompletedTask : throw new InvalidOperationException("refused");
        try
        {
            var (c, tool) = Command("Bash", "ls");
            var (view, window) = Open(c);
            accept = false;
            UiHelpers.Click(window, CopyButton(view, tool));
            Assert.False(ViewOf(view, tool).IsCopied);       // the clipboard said no: no check, and nothing thrown
            Assert.False(ViewOf(view, tool).IsCopyTicking);

            accept = true;
            UiHelpers.Click(window, CopyButton(view, tool));
            Assert.True(ViewOf(view, tool).IsCopied);
            c.Apply(new UserBlock(null, new ToolResultBlock("t1", "a\nb", false), null, false, false)); // the result redraws the box
            UiHelpers.Pump();
            var icon = CopyIcon(CopyButton(view, tool));
            Assert.Equal(icon.FindResource("ClaudeChat.Icon.Check"), icon.Data); // and the new button still shows the check
            Assert.Equal("Copied", AutomationProperties.GetName(CopyButton(view, tool)));
            window.Close();
        }
        finally { ChatClipboard.Override = null; }
    }

    [AvaloniaFact]
    public void The_copy_button_shows_only_while_the_pointer_is_over_the_in_row()
    {
        var (c, tool) = Command("Bash", "ls -la", "a\nb");
        var (view, window) = Open(c);
        var button = CopyButton(view, tool);
        var rows = ViewOf(view, tool).GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("ClaudeChatToolRow")).ToList();
        Assert.Equal(2, rows.Count);                          // IN and OUT
        Assert.Equal(0, button.Opacity);                      // clear until the pointer comes
        Assert.Contains(button.Transitions!, t => t is Avalonia.Animation.DoubleTransition d
            && d.Property == Visual.OpacityProperty && d.Duration == TimeSpan.FromSeconds(0.15));

        MoveTo(window, rows[0], rows[0].Bounds.Width / 2, 3);  // over the IN row, away from the button
        FadeUntil(() => button.Opacity == 1);

        MoveTo(window, rows[1], rows[1].Bounds.Width / 2, 3);  // over the OUT row
        FadeUntil(() => button.Opacity == 0);

        MoveTo(window, rows[0], 20, 3);                        // and back over IN
        FadeUntil(() => button.Opacity == 1);
        window.MouseMove(new Point(window.Width - 2, window.Height - 2), RawInputModifiers.None); // away from the whole call
        FadeUntil(() => button.Opacity == 0);
        window.Close();
    }

    [AvaloniaFact]
    public void The_copy_button_has_a_hover_background_and_the_keyboard_shows_it()
    {
        var (c, tool) = Command("Bash", "ls");
        var (view, window) = Open(c);
        var button = CopyButton(view, tool);
        Assert.Equal(0, button.Opacity);
        button.Focus(NavigationMethod.Tab);                    // reached with Tab: it shows, without the pointer
        FadeUntil(() => button.Opacity == 1);
        var face = button.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_ChatButton");
        MoveTo(window, button, 5, 5);
        Assert.Same(Resource(view, "ClaudeChat.HoverBackground"), face.Background); // its own hover: toolbar.hoverBackground
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_copy_button_is_a_target_that_copies_in_both_layouts(bool touch)
    {
        var copied = new List<string>();
        var command = "echo " + new string('x', 200);
        ChatClipboard.Override = text => { copied.Add(text); return System.Threading.Tasks.Task.CompletedTask; };
        try
        {
            var (c, tool) = Command("Bash", command, "ok");
            var view = touch ? UiHelpers.TouchView(c) : new ClaudeChatView { Conversation = c };
            var window = touch ? UiHelpers.ShowPhone(view) : UiHelpers.Show(view);
            var button = CopyButton(view, tool);
            if (touch)
            {
                Assert.Equal(1, button.Opacity);               // no pointer to hover with: always shown
                Assert.True(button.Bounds.Width >= 44 && button.Bounds.Height >= 44, button.Bounds.ToString());
                var content = ViewOf(view, tool).GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("ClaudeChatToolContent"));
                Assert.True(content.TranslatePoint(new Point(content.Bounds.Width, 0), view)!.Value.X
                    <= button.TranslatePoint(default, view)!.Value.X + 0.5, "the command stops short of the button");
                var face = button.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_ChatButton");
                Assert.Equal(new Size(24, 24), face.Bounds.Size); // the face is the icon's (14, 4 inside, a 1 px border), the target a finger's
            }
            else
            {
                Assert.Equal(0, button.Opacity);
                Assert.True(button.Bounds.Height < 44);
            }
            // a tap on the middle of its target, and (touch) near its corners, which the face does not reach
            var taps = touch
                ? new[] { (22.0, 22.0), (2.0, 2.0), (42.0, 2.0), (2.0, 42.0), (42.0, 42.0) }
                : new[] { (button.Bounds.Width / 2, button.Bounds.Height / 2) };
            foreach (var (x, y) in taps)
            {
                var before = copied.Count;
                var at = button.TranslatePoint(new Point(x, y), window)!.Value;
                window.MouseMove(at, RawInputModifiers.None);
                window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
                UiHelpers.Pump();
                Assert.True(copied.Count == before + 1, "a tap " + x + ", " + y);
            }
            Assert.All(copied, t => Assert.Equal(command, t));
            window.Close();
        }
        finally { ChatClipboard.Override = null; }
    }

    [AvaloniaFact]
    public void Only_a_command_has_the_copy_button_and_the_title_reads_the_tool_and_its_description()
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", "PowerShell", J("{\"command\":\"Get-Date\",\"description\":\"Shows the date\"}"))));
        c.Apply(new AssistantBlock("m2", null, new ToolUseBlock("t2", "Read", J("{\"file_path\":\"a.txt\"}"))));
        c.Apply(new AssistantBlock("m3", null, new ToolUseBlock("t3", "Grep", J("{\"pattern\":\"x\"}"))));
        var (view, window) = Open(c);
        var tools = c.Items.OfType<ToolCallItem>().ToList();
        Assert.Single(view.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("ClaudeChatCopyCode"));
        Assert.DoesNotContain(ViewOf(view, tools[1]).GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("ClaudeChatCopyCode"));
        var power = ViewOf(view, tools[0]);
        var title = power.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ToolName");
        var detail = power.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "DetailText");
        Assert.Equal("PowerShell", title.Text);
        Assert.Equal(FontWeight.Bold, title.FontWeight);
        Assert.Equal("Shows the date", detail.Text);
        Assert.Contains("plain", detail.Classes);             // the body font, not the monospace one
        Assert.NotEqual(FontWeight.Bold, detail.FontWeight);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("Bash")]
    [InlineData("PowerShell")]
    public void Bash_output_shows_without_its_plain_colors_and_with_the_other_codes_as_symbols(string name)
    {
        var (c, tool) = Command(name, "ls", "\u001b[32mgreen\u001b[0m \u001b]0;title\u0007plain \u009b1;31mred\u001b(B end");
        var (view, window) = Open(c);
        const string shown = "green \u241B]0;title\u2407plain \\u{9B}1;31mred\u241B(B end";
        Assert.Equal(shown, ResultOf(view, tool));
        Assert.Equal(shown, tool.FullResultText);
        window.Close();
    }

    [AvaloniaFact]
    public void A_lone_carriage_return_in_a_result_draws_no_missing_glyph()
    {
        var (c, tool) = Command("Bash", "ls", "a\rb");
        var (view, window) = Open(c);
        Assert.Equal("a\rb", tool.FullResultText); // the item keeps it
        var block = ViewOf(view, tool).GetVisualDescendants().OfType<SelectableTextBlock>().Single();
        var glyphs = block.TextLayout.TextLines
            .SelectMany(l => l.TextRuns).OfType<ShapedTextRun>()
            .SelectMany(r => r.GlyphRun.GlyphInfos).ToList();
        Assert.NotEmpty(glyphs);
        // Avalonia 11.0.10 breaks the line there, as at a line feed; a character the font lacks would be glyph 0, its box
        Assert.DoesNotContain(glyphs, g => g.GlyphIndex == 0);
        window.Close();
    }

    // ---- Bash and PowerShell: what a running command has printed so far ----

    /// <summary>
    /// A Bash call that runs as the task k1, and a host that asks for its output with the ids r1, r2…; the claude answers each request on
    /// the next UI job with what the command has printed by then. The conversation's clock stands still (so only <see cref="Prints"/>
    /// lets a new request through) unless <c>realClock</c>.
    /// </summary>
    private sealed class LiveHost
    {
        public DateTimeOffset Now = new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);
        public readonly List<TaskOutputRequestedEventArgs> Asked = new List<TaskOutputRequestedEventArgs>();
        public readonly ChatConversation C;
        public readonly ToolCallItem Tool;
        private string _output = "";
        private long _bytes;
        private bool _truncated;

        public LiveHost(bool realClock = false, bool listens = true)
        {
            C = realClock ? new ChatConversation() : new ChatConversation { Clock = () => Now };
            Tool = Start(C, "t1", "k1");
            if (listens) Listen();
        }

        /// <summary>A Bash call <paramref name="toolUseId"/> that the claude runs in the foreground as the task <paramref name="taskId"/>.</summary>
        public static ToolCallItem Start(ChatConversation c, string toolUseId, string taskId)
        {
            c.Apply(new AssistantBlock("m_" + toolUseId, null, new ToolUseBlock(toolUseId, "Bash",
                J("{\"command\":\"npm test\",\"description\":\"Runs the tests\"}"))));
            c.Apply(new ClaudeCliProtocol.AgentTaskStarted(taskId, toolUseId, "", null, false, 0, "local_bash"));
            return c.Items.OfType<ToolCallItem>().Single(t => t.ToolUseId == toolUseId);
        }

        public void Listen() => C.TaskOutputRequested += OnRequested;

        public void StopListening() => C.TaskOutputRequested -= OnRequested;

        private void OnRequested(object? sender, TaskOutputRequestedEventArgs e)
        {
            Asked.Add(e);
            var id = e.RequestId = "r" + Asked.Count;
            // after the handler: an answer written inside it would come before the conversation knows the request
            Avalonia.Threading.Dispatcher.UIThread.Post(() => C.AppendLine(JsonSerializer.Serialize(new
            {
                type = "control_response",
                response = new { subtype = "success", request_id = id, response = new { output = _output, total_bytes = _bytes, truncated = _truncated } },
            })));
        }

        /// <summary>The command has printed <paramref name="output"/>: a second later the claude is asked again, and tells it.</summary>
        public void Prints(string output, long bytes = 0, bool truncated = false)
        {
            _output = output;
            _bytes = bytes == 0 ? System.Text.Encoding.UTF8.GetByteCount(output) : bytes;
            _truncated = truncated;
            Now = Now.AddSeconds(1);
            C.RequestTaskOutput(Tool); // false while a request waits: its answer, still to come, tells the same
            UiHelpers.Pump();
            // the claude kept only the end: the cut first line goes
            Assert.Equal(truncated && output.Contains('\n') ? output.Substring(output.IndexOf('\n') + 1) : output, Tool.LiveOutput);
        }

        /// <summary>The call's result: the command ended.</summary>
        public void Ends(string output) =>
            C.Apply(new UserBlock(null, new ToolResultBlock(Tool.ToolUseId, output, false), null, false, false));
    }

    /// <summary>The box under a command's card, or null while it is not in the tree.</summary>
    private static Border? LiveBox(Visual root, ToolCallItem tool) =>
        ViewOf(root, tool).GetVisualDescendants().OfType<Border>().SingleOrDefault(b => b.Classes.Contains("ClaudeChatLiveOutput"));

    private static TextBlock LiveLabel(Border box) =>
        box.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("ClaudeChatToolLabel"));

    private static Border LiveFrame(Border box) =>
        box.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("ClaudeChatLiveOutputFrame"));

    private static SelectableTextBlock LiveText(Border box) =>
        box.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Classes.Contains("ClaudeChatLiveOutputText"));

    private static TextBlock? LiveEnd(Border box) =>
        box.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t => t.Classes.Contains("ClaudeChatLiveOutputEnd") && t.IsEffectivelyVisible);

    private static double TopIn(Visual child, Visual ancestor) => child.TranslatePoint(default, ancestor)!.Value.Y;

    [AvaloniaFact]
    public void Live_output_is_an_out_row_under_the_command_card()
    {
        var host = new LiveHost();
        var (view, window) = Open(host.C);
        Assert.Single(host.Asked);                              // asked on entering the window
        Assert.Null(LiveBox(view, host.Tool));                  // nothing printed yet: no box

        host.Prints("line 1\nline 2");
        var box = LiveBox(view, host.Tool)!;
        Assert.NotNull(box);
        // a second tool body under the command's, with one row labelled OUT and nothing that folds
        Assert.Contains("ClaudeChatToolBody", box.Classes);
        Assert.Empty(box.GetVisualDescendants().OfType<ToggleButton>());
        var bodies = ViewOf(view, host.Tool).GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("ClaudeChatToolBody")).ToList();
        Assert.Equal(2, bodies.Count);
        var card = bodies[0];
        Assert.Same(box, bodies[1]);
        Assert.Single(box.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("ClaudeChatToolRow"));
        var label = LiveLabel(box);
        var frame = LiveFrame(box);
        var text = LiveText(box);
        Assert.Equal("OUT", label.Text);
        Assert.Equal("line 1\nline 2", text.Text);

        // under the card, as wide as it, 8 px under it; a 0.5 px border of the input's, the tool's background, 5 px corners
        Assert.True(TopIn(box, view) >= card.TranslatePoint(new Point(0, card.Bounds.Height), view)!.Value.Y - 0.5, "under the card");
        Assert.Equal(card.Bounds.Width, box.Bounds.Width, 1);
        Assert.Equal(new Thickness(0, 0, 0, 8), box.Margin);
        Assert.Equal(new Thickness(0.5), box.BorderThickness);
        Assert.Same(Resource(view, "ClaudeChat.InputBorder"), box.BorderBrush);
        Assert.Same(Resource(view, "ClaudeChat.ToolBackground"), box.Background);
        Assert.Equal(new CornerRadius(5), box.CornerRadius);
        // the label: secondary color at half opacity, the editor's font at .85, 4,4,8,4 inside
        Assert.Same(Resource(view, "ClaudeChat.ForegroundMuted"), label.Foreground);
        Assert.Equal(0.5, label.Opacity, 2);
        Assert.Equal(Resource(view, "ClaudeChat.MonoFontFamily"), label.FontFamily);
        Assert.Equal(11.05, label.FontSize, 2);
        Assert.Equal(new Thickness(4, 4, 8, 4), label.Margin);
        // the text: the editor's font at .85, wrapping, on the code background, 240 px at most, scrolling down
        Assert.Equal(Resource(view, "ClaudeChat.MonoFontFamily"), text.FontFamily);
        Assert.Equal(11.05, text.FontSize, 2);
        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        Assert.Same(Resource(view, "ClaudeChat.CodeBackground"), frame.Background);
        Assert.Equal(240, frame.MaxHeight);
        var scroller = frame.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.Equal(ScrollBarVisibility.Auto, scroller.VerticalScrollBarVisibility);
        Assert.Equal(ScrollBarVisibility.Disabled, scroller.HorizontalScrollBarVisibility);
        Assert.Equal("Command output", AutomationProperties.GetName(text));
        Assert.True(text.Focusable, "takes the focus");
        Assert.Null(LiveEnd(box));                              // the whole output: no line about its end

        // a long word breaks inside the box instead of running out of it
        host.Prints(new string('x', 2000));
        Assert.True(text.Bounds.Width <= frame.Bounds.Width, text.Bounds.ToString());
        Assert.True(text.Bounds.Height > 3 * 11.05, "several lines");
        window.Close();
    }

    [AvaloniaFact]
    public void Live_output_text_scrolls_at_240_and_keeps_to_the_end()
    {
        var host = new LiveHost();
        var (view, window) = Open(host.C);
        host.Prints(string.Join("\n", Enumerable.Range(1, 80).Select(i => "line " + i)));
        var frame = LiveFrame(LiveBox(view, host.Tool)!);
        var scroller = frame.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.Equal(240, frame.Bounds.Height, 1);
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height, "it scrolls");
        Assert.True(UiHelpers.AtEnd(scroller), "at the end from the start");

        scroller.Offset = new Vector(0, 40);                    // up to read: it stays there
        UiHelpers.Pump();
        host.Prints(string.Join("\n", Enumerable.Range(1, 100).Select(i => "line " + i)));
        Assert.Equal(40, scroller.Offset.Y, 1);

        scroller.Offset = new Vector(0, scroller.Extent.Height - scroller.Viewport.Height - 3); // within 4 px of the end: follows again
        UiHelpers.Pump();
        host.Prints(string.Join("\n", Enumerable.Range(1, 120).Select(i => "line " + i)));
        Assert.True(UiHelpers.AtEnd(scroller), "follows again");
        window.Close();
    }

    [AvaloniaFact]
    public void The_box_goes_when_the_result_arrives()
    {
        var host = new LiveHost();
        var (view, window) = Open(host.C);
        host.Prints("compiling…");
        Assert.NotNull(LiveBox(view, host.Tool));

        host.Ends("compiling…\ndone");
        UiHelpers.Pump();
        Assert.Null(host.Tool.LiveOutput);
        Assert.Null(LiveBox(view, host.Tool));
        Assert.Equal("compiling…\ndone", ResultOf(view, host.Tool)); // the result's OUT says it all now
        window.Close();
    }

    [AvaloniaFact]
    public void The_box_goes_when_the_command_stops_running_without_a_result()
    {
        var host = new LiveHost();
        var (view, window) = Open(host.C);
        host.Prints("compiling…");
        Assert.NotNull(LiveBox(view, host.Tool));

        // the turn is cut short with no result line: the call is rejected, and what it printed goes with it
        host.C.Apply(new ClaudeCliProtocol.TurnCompleted("error_during_execution", true, 1, null, null, null));
        UiHelpers.Pump();
        Assert.Equal(ToolStatus.Rejected, host.Tool.Status);
        Assert.Null(host.Tool.LiveOutput);
        Assert.Null(LiveBox(view, host.Tool));
        Assert.False(ViewOf(view, host.Tool).IsAskingForOutput);
        window.Close();
    }

    [AvaloniaFact]
    public void The_box_shows_only_while_the_call_runs()
    {
        var host = new LiveHost();
        var (view, window) = Open(host.C);
        host.Prints("compiling…");
        Assert.NotNull(LiveBox(view, host.Tool));

        host.Tool.Status = ToolStatus.Failed; // a host's own item: the text is still there, the call no longer runs
        UiHelpers.Pump();
        Assert.Equal("compiling…", host.Tool.LiveOutput);
        Assert.Null(LiveBox(view, host.Tool));
        window.Close();
    }

    [AvaloniaFact]
    public void A_truncated_output_says_how_much_there_is()
    {
        var host = new LiveHost();
        var (view, window) = Open(host.C);
        host.Prints("the end of it", 1_572_864, truncated: true);
        var box = LiveBox(view, host.Tool)!;
        var end = LiveEnd(box)!;
        Assert.NotNull(end);
        Assert.Equal("Showing the end of 1.5MB of output.", end.Text);

        host.Prints("the whole of it", 15, truncated: false);  // the claude has it all again: no line
        Assert.Null(LiveEnd(box));
        window.Close();
    }

    [AvaloniaFact]
    public void Live_output_says_where_the_cut_end_starts()
    {
        var host = new LiveHost();
        var (view, window) = Open(host.C);
        host.Prints("the end of it", 2048, truncated: true);
        var box = LiveBox(view, host.Tool)!;
        var end = LiveEnd(box)!;
        Assert.Equal("Showing the end of 2KB of output.", end.Text);
        // 4 px under the text, in the secondary color at .85
        var frame = LiveFrame(box);
        Assert.Equal(4, TopIn(end, box) - (TopIn(frame, box) + frame.Bounds.Height), 1);
        Assert.Same(Resource(view, "ClaudeChat.ForegroundMuted"), end.Foreground);
        Assert.Equal(11.05, end.FontSize, 2);
        window.Close();
    }

    [AvaloniaFact]
    public void A_truncated_output_of_unknown_size_says_nothing_of_its_size()
    {
        var host = new LiveHost();
        var (view, window) = Open(host.C);
        host.Prints("the end of it", truncated: true);
        host.Tool.LiveOutputBytes = 0;                          // an answer without its total_bytes
        UiHelpers.Pump();
        var box = LiveBox(view, host.Tool)!;
        Assert.Equal("the end of it", LiveText(box).Text);
        Assert.Null(LiveEnd(box));                              // it would say "0 bytes"
        window.Close();
    }

    [AvaloniaFact]
    public void The_box_stays_at_the_end_unless_the_person_scrolled_up()
    {
        string Lines(int count) => string.Join("\n", Enumerable.Range(1, count).Select(i => "line " + i));
        var host = new LiveHost();
        var (view, window) = Open(host.C);
        host.Prints(Lines(60));
        var scroller = LiveFrame(LiveBox(view, host.Tool)!).GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height, "it scrolls");
        Assert.True(UiHelpers.AtEnd(scroller), "at the end from the start");

        host.Prints(Lines(80));
        Assert.True(UiHelpers.AtEnd(scroller), "each update brings it to the end");

        scroller.Offset = new Vector(0, 40);                    // the person scrolls up to read
        UiHelpers.Pump();
        host.Prints(Lines(100));
        Assert.Equal(40, scroller.Offset.Y, 1);                 // and it stays there

        scroller.Offset = new Vector(0, scroller.Extent.Height - scroller.Viewport.Height - 3); // back to 3 px from the end
        UiHelpers.Pump();
        host.Prints(Lines(120));
        Assert.True(UiHelpers.AtEnd(scroller), "follows again");
        window.Close();
    }

    [AvaloniaFact]
    public void The_view_asks_once_a_second_while_the_command_runs()
    {
        // the real clocks: the view's timer and the conversation's. The view's timer is pinned to one second (the conversation would
        // hide a faster one by refusing the extra requests, and a loaded machine makes any wall-clock bound unreliable); the real loop
        // shows only that it does tick, with a long wait for a slow machine
        var host = new LiveHost(realClock: true);
        var (view, window) = Open(host.C);
        Assert.Single(host.Asked);                              // on entering the window
        Assert.True(ViewOf(view, host.Tool).IsAskingForOutput);
        Assert.Equal(TimeSpan.FromSeconds(1), ViewOf(view, host.Tool).OutputAskInterval); // then once a second
        WaitFor(() => host.Asked.Count >= 2);                   // and the timer does tick
        Assert.All(host.Asked, e => Assert.Equal(("k1", "t1"), (e.TaskId, e.ToolUseId)));

        // the host stops listening: the timer stops; it listens again: the asking goes on
        host.StopListening();
        UiHelpers.Pump();
        Assert.False(ViewOf(view, host.Tool).IsAskingForOutput);
        var asked = host.Asked.Count;
        host.Listen();
        UiHelpers.Pump();
        Assert.True(ViewOf(view, host.Tool).IsAskingForOutput);
        WaitFor(() => host.Asked.Count > asked);

        // none after the result
        host.Ends("ok");
        UiHelpers.Pump();
        Assert.False(ViewOf(view, host.Tool).IsAskingForOutput);
        asked = host.Asked.Count;
        RunLoop(TimeSpan.FromSeconds(2.5));
        Assert.Equal(asked, host.Asked.Count);

        // none without a handler: another command, with the host no longer listening
        host.StopListening();
        var other = LiveHost.Start(host.C, "t2", "k2");
        UiHelpers.Pump();
        Assert.False(ViewOf(view, other).IsAskingForOutput);
        RunLoop(TimeSpan.FromSeconds(2.5));
        Assert.Equal(asked, host.Asked.Count);
        window.Close();
    }

    /// <summary>
    /// Runs the dispatcher on the real clock until <paramref name="done"/> (60 s at most: the machine may be slow). Its loop, not only
    /// its jobs: <see cref="UiHelpers.Pump"/> runs what is queued, and a timer ticks only while the loop runs.
    /// </summary>
    private static void WaitFor(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(60)) RunLoop(TimeSpan.FromMilliseconds(100));
        UiHelpers.Pump();
        Assert.True(done());
    }

    /// <summary>Runs the dispatcher's loop, timers and all, for <paramref name="time"/> on the real clock.</summary>
    private static void RunLoop(TimeSpan time)
    {
        using var stop = new System.Threading.CancellationTokenSource(time);
        Avalonia.Threading.Dispatcher.UIThread.MainLoop(stop.Token);
    }

    [AvaloniaFact]
    public void The_box_follows_the_language()
    {
        var host = new LiveHost();
        var (view, window) = Open(host.C);
        host.Prints("the end of it", 1_572_864, truncated: true);
        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        var box = LiveBox(view, host.Tool)!;
        Assert.Equal("OUT", LiveLabel(box).Text);
        Assert.Equal("Mostrando o fim de 1.5MB de saída.", LiveEnd(box)!.Text);
        Assert.Equal("Saída do comando", AutomationProperties.GetName(LiveText(box)));
        window.Close();
    }

    [AvaloniaFact]
    public void In_touch_the_live_output_body_takes_the_styles_of_the_command_cards_body()
    {
        var host = new LiveHost();
        var view = UiHelpers.TouchView(host.C);
        var window = UiHelpers.ShowPhone(view);
        host.Prints("line 1\nline 2");
        var box = LiveBox(view, host.Tool)!;
        var card = ViewOf(view, host.Tool).GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("ClaudeChatToolBody"));
        Assert.NotSame(card, box);
        Assert.Equal(card.CornerRadius, box.CornerRadius);
        Assert.Same(card.BorderBrush, box.BorderBrush);
        Assert.Same(card.Background, box.Background);
        window.Close();
    }

    // ---- Glob, Grep, Web Fetch and Web Search ----

    private static (ChatConversation C, ToolCallItem Tool) SearchCall(string name, object input, string? result, bool isError = false)
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", name, J(JsonSerializer.Serialize(input)))));
        if (result != null) c.Apply(new UserBlock(null, new ToolResultBlock("t1", result, isError), null, false, false));
        return (c, c.Items.OfType<ToolCallItem>().Single());
    }

    private static TextBlock ToolTitle(Visual root, ToolCallItem tool, string name) =>
        ViewOf(root, tool).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == name);

    private static bool HasBox(Visual root, ToolCallItem tool) =>
        ViewOf(root, tool).GetVisualDescendants().OfType<Border>().Any(b => b.Classes.Contains("ClaudeChatToolBody"));

    private static Border OutputLine(Visual root, ToolCallItem tool) =>
        ViewOf(root, tool).GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("ClaudeChatOutputLine"));

    private static string LineText(Border line) => Assert.IsType<TextBlock>(line.Child).Text!;

    [AvaloniaFact]
    public void Glob_counts_the_files_found()
    {
        var cases = new[]
        {
            ("src/a.cs\nsrc/b.cs\n\nsrc/c.cs\n", "Found 3 files"),
            ("src/a.cs", "Found 1 file"),
            ("No files found", "No files found"),
            ("", "No files found"),
        };
        foreach (var (output, expected) in cases)
        {
            var (c, tool) = SearchCall("Glob", new { pattern = "**/*.cs", path = @"C:\demo\app" }, output);
            var (view, window) = Open(c);
            var title = ToolTitle(view, tool, "ToolName");
            var detail = ToolTitle(view, tool, "DetailText");
            Assert.Equal("Glob", title.Text);
            Assert.Equal("pattern: \"**/*.cs\"", detail.Text); // no folder
            Assert.DoesNotContain("plain", detail.Classes);     // the editor's font
            Assert.DoesNotContain("file", detail.Classes);
            Assert.False(HasBox(view, tool), output);          // only the secondary line, no box
            var texts = UiHelpers.Texts(ViewOf(view, tool));
            Assert.Contains(expected, texts);
            Assert.DoesNotContain("OUT", texts);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Grep_counts_the_lines_of_output()
    {
        var cases = new[]
        {
            ("Found 2 files\nsrc/a.cs\nsrc/b.cs\n", "3 lines of output"),
            ("src/a.cs:4:Foo", "1 line of output"),
            ("", "No matches found"),
        };
        foreach (var (output, expected) in cases)
        {
            var (c, tool) = SearchCall("Grep", new { pattern = "Foo", path = "src", glob = "*.cs", type = "cs", output_mode = "content" }, output);
            var (view, window) = Open(c);
            Assert.Equal("Grep", ToolTitle(view, tool, "ToolName").Text);
            Assert.Equal("\"Foo\" (in src, glob: *.cs, type: cs)", ToolTitle(view, tool, "DetailText").Text);
            Assert.False(HasBox(view, tool));
            Assert.Contains(expected, UiHelpers.Texts(ViewOf(view, tool)));
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("Glob")]
    [InlineData("Grep")]
    public void The_line_of_a_search_opens_and_cuts_its_whole_output_in_place(string tool)
    {
        var output = string.Join("\n", Enumerable.Range(1, 30).Select(i => "src/file" + i + ".cs"));
        var (c, call) = SearchCall(tool, new { pattern = "x" }, output);
        var (view, window) = Open(c);
        Assert.False(HasBox(view, call));
        Assert.False(call.IsOutputExpanded);
        Assert.True(OutputLine(view, call).Focusable);

        UiHelpers.Click(window, OutputLine(view, call));      // a click opens it
        Assert.True(call.IsOutputExpanded);
        Assert.True(HasBox(view, call));
        var texts = UiHelpers.Texts(ViewOf(view, call));
        Assert.Contains(texts, t => t.Contains("src/file30.cs", StringComparison.Ordinal)); // the whole output, not its first lines
        var box = ViewOf(view, call).GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("ClaudeChatToolContent"));
        Assert.Contains("whole", box.Classes);
        Assert.DoesNotContain("expandable", box.Classes);     // the line cuts it, not the box

        System.Threading.Thread.Sleep(600);                   // past the double-click time
        UiHelpers.DrawFrames();
        OutputLine(view, call).BringIntoView();                // the list stayed at the end, below the line
        UiHelpers.DrawFrames();
        UiHelpers.Click(window, OutputLine(view, call));      // and another cuts it
        Assert.False(call.IsOutputExpanded);
        Assert.False(HasBox(view, call));

        OutputLine(view, call).Focus(NavigationMethod.Tab);   // the keyboard too
        UiHelpers.Pump();
        UiHelpers.Press(window, Key.Enter);
        Assert.True(call.IsOutputExpanded);
        Assert.True(OutputLine(view, call).IsFocused);        // the redraw keeps the focus
        UiHelpers.Press(window, Key.Space);
        Assert.False(call.IsOutputExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public void A_search_without_output_has_a_plain_line_and_an_error_shows_its_text()
    {
        var (c, none) = SearchCall("Glob", new { pattern = "*.xyz" }, "No files found");
        var (view, window) = Open(c);
        Assert.Contains("No files found", UiHelpers.Texts(ViewOf(view, none)));
        UiHelpers.Click(window, OutputLine(view, none));      // there is output (the tool's own sentence): it opens
        Assert.True(none.IsOutputExpanded);
        window.Close();

        var (empty, grep) = SearchCall("Grep", new { pattern = "x" }, "");
        (view, window) = Open(empty);
        Assert.DoesNotContain(ViewOf(view, grep).GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("ClaudeChatOutputLine"));
        Assert.Contains("No matches found", UiHelpers.Texts(ViewOf(view, grep)));
        window.Close();

        var (failed, glob) = SearchCall("Glob", new { pattern = "[" }, "Invalid pattern", isError: true);
        (view, window) = Open(failed);
        var texts = UiHelpers.Texts(ViewOf(view, glob));
        Assert.Contains("OUT", texts);                         // an error is the raw text in OUT
        Assert.Contains("Invalid pattern", texts);
        Assert.DoesNotContain(texts, t => t.StartsWith("Found", StringComparison.Ordinal) || t.StartsWith("No files", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_line_of_a_search_is_a_finger_tall_in_the_touch_layout(bool touch)
    {
        var (c, tool) = SearchCall("Glob", new { pattern = "*.cs" }, "a.cs\nb.cs");
        var view = touch ? UiHelpers.TouchView(c) : new ClaudeChatView { Conversation = c };
        var window = touch ? UiHelpers.ShowPhone(view) : UiHelpers.Show(view);
        var line = OutputLine(view, tool);
        if (touch) Assert.True(line.Bounds.Height >= 44, line.Bounds.ToString());
        else Assert.True(line.Bounds.Height < 44, line.Bounds.ToString());
        UiHelpers.Click(window, line);
        Assert.True(tool.IsOutputExpanded);                    // a tap opens it in both
        window.Close();
    }

    [AvaloniaFact]
    public void Web_fetch_shows_fetched_from_the_url()
    {
        const string url = "https://example.com/docs/intro";
        var (c, tool) = SearchCall("WebFetch", new { url, prompt = "Summarize" }, "A long page about intro that must not show.");
        var (view, window) = Open(c);
        Assert.Equal("Web Fetch", ToolTitle(view, tool, "ToolName").Text);
        Assert.Equal(url, ToolTitle(view, tool, "DetailText").Text);
        var texts = UiHelpers.Texts(ViewOf(view, tool));
        Assert.DoesNotContain("IN", texts);                    // no IN row
        Assert.DoesNotContain("OUT", texts);
        Assert.DoesNotContain(texts, t => t.Contains("must not show", StringComparison.Ordinal)); // what it fetched stays out
        Assert.DoesNotContain("Summarize", texts);
        var note = ViewOf(view, tool).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Fetched from " + url);
        Assert.Equal(0.5, note.Opacity);
        Assert.Equal(new Thickness(8), note.Margin);
        Assert.True(HasBox(view, tool));
        window.Close();
    }

    [AvaloniaFact]
    public void Web_fetch_that_failed_shows_the_error_in_out_and_one_that_runs_shows_nothing()
    {
        var (c, failed) = SearchCall("WebFetch", new { url = "https://nope.invalid" }, "getaddrinfo ENOTFOUND nope.invalid", isError: true);
        var (view, window) = Open(c);
        var texts = UiHelpers.Texts(ViewOf(view, failed));
        Assert.Contains("OUT", texts);
        Assert.Contains("getaddrinfo ENOTFOUND nope.invalid", texts);
        Assert.DoesNotContain(texts, t => t.StartsWith("Fetched from", StringComparison.Ordinal));
        window.Close();

        var (waiting, running) = SearchCall("WebFetch", new { url = "https://example.com" }, null);
        (view, window) = Open(waiting);
        Assert.False(HasBox(view, running));
        window.Close();
    }

    [AvaloniaFact]
    public void Web_search_lists_allowed_and_blocked_domains()
    {
        var cases = new (object Input, string? Line)[]
        {
            (new { query = "avalonia headless", allowed_domains = new[] { "a.com", "b.com" }, blocked_domains = new[] { "c.com" } },
                "Allowed: a.com, b.com · Blocked: c.com"),
            (new { query = "avalonia headless", allowed_domains = new[] { "a.com" }, blocked_domains = new string[0] }, "Allowed: a.com"),
            (new { query = "avalonia headless", blocked_domains = new[] { "c.com", "d.com" } }, "Blocked: c.com, d.com"),
            (new { query = "avalonia headless", allowed_domains = new string[0] }, null),
        };
        foreach (var (input, line) in cases)
        {
            var (c, tool) = SearchCall("WebSearch", input, "Links:\n- Avalonia docs");
            var (view, window) = Open(c);
            Assert.Equal("Web Search", ToolTitle(view, tool, "ToolName").Text);
            Assert.Equal("avalonia headless", ToolTitle(view, tool, "DetailText").Text);
            var texts = UiHelpers.Texts(ViewOf(view, tool));
            Assert.DoesNotContain("IN", texts);
            Assert.Contains("OUT", texts);                     // the result is an OUT row
            Assert.Contains(texts, t => t.Contains("Avalonia docs", StringComparison.Ordinal));
            if (line != null) Assert.Contains(line, texts);
            else Assert.DoesNotContain(texts, t => t.StartsWith("Allowed", StringComparison.Ordinal) || t.StartsWith("Blocked", StringComparison.Ordinal));
            window.Close();
        }
    }

    // ---- TaskOutput, Skill and the call that is still arriving ----

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Task_output_reads_its_task_id_and_has_no_in_row(bool touch)
    {
        const string colored = "\u001b[32mbuild ok\u001b[0m\nsecond line";
        var (c, tool) = SearchCall("TaskOutput", new { task_id = "bq1x7", block = true, timeout = 30000 }, colored);
        var view = OpenIn(c, touch);
        Assert.Equal("TaskOutput", ToolTitle(view, tool, "ToolName").Text);          // the raw name
        var detail = ToolTitle(view, tool, "DetailText");
        Assert.Equal("task: \"bq1x7\"", detail.Text);                                // in mono, like the other patterns
        Assert.DoesNotContain("plain", detail.Classes);
        Assert.DoesNotContain("file", detail.Classes);
        var texts = UiHelpers.Texts(ViewOf(view, tool));
        Assert.DoesNotContain("IN", texts);
        Assert.Contains("OUT", texts);
        Assert.Contains(texts, t => t.Contains("build ok", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => t.IndexOf('\u001b') >= 0);                 // no ANSI
        Assert.DoesNotContain(texts, t => t.Contains("bq1x7", StringComparison.Ordinal) && t != detail.Text); // the id is only on the header
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_skill_row_reads_name_skill_and_has_no_body(bool touch)
    {
        var (c, tool) = SearchCall("Skill", new { skill = "/commit", args = "-m fix" }, "Launching skill: commit");
        var view = OpenIn(c, touch);
        var name = ToolTitle(view, tool, "ToolName");
        Assert.Equal("commit", name.Text);                                           // without the leading "/"
        Assert.Equal(FontWeight.Bold, name.FontWeight);
        var detail = ToolTitle(view, tool, "DetailText");
        Assert.Equal("skill", detail.Text);                                          // mono, .85em, after the name's gap
        Assert.Equal(name.FontSize * 0.85, detail.FontSize, 1);
        Assert.NotEqual(name.FontFamily, detail.FontFamily);
        Assert.False(HasBox(view, tool));                                            // no arguments, no output
        var texts = UiHelpers.Texts(ViewOf(view, tool));
        Assert.DoesNotContain("IN", texts);
        Assert.DoesNotContain("OUT", texts);
        Assert.DoesNotContain(texts, t => t.Contains("Launching", StringComparison.Ordinal) || t.Contains("-m fix", StringComparison.Ordinal));
        Assert.True(detail.TranslatePoint(default, view)!.Value.X > name.TranslatePoint(default, view)!.Value.X); // it follows the name

        // a skill that failed has no body either
        var (c2, failed) = SearchCall("Skill", new { skill = "gone" }, "Unknown skill: gone", isError: true);
        var view2 = OpenIn(c2, touch);
        Assert.Equal("gone", ToolTitle(view2, failed, "ToolName").Text);
        Assert.False(HasBox(view2, failed));
        Assert.DoesNotContain("OUT", UiHelpers.Texts(ViewOf(view2, failed)));
    }

    // ---- MCP and Claude in Chrome ----

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_mcp_row_reads_server_and_tool_in_brackets(bool touch)
    {
        var (c, tool) = SearchCall("mcp__claude_ai_Gmail__search_threads", new { query = "from:boss", maxResults = 5 }, "3 threads");
        var view = OpenIn(c, touch);
        var name = ToolTitle(view, tool, "ToolName");
        Assert.Equal("Claude AI Gmail [search_threads]", name.Text);                  // the server made readable, the tool raw
        Assert.Equal(FontWeight.Bold, name.FontWeight);
        Assert.Equal("from:boss", ToolTitle(view, tool, "DetailText").Text);          // the first known field
        var texts = UiHelpers.Texts(ViewOf(view, tool));
        Assert.DoesNotContain("IN", texts);                                           // no IN row, an OUT row with the result
        Assert.Contains("OUT", texts);
        Assert.Contains("3 threads", texts);

        // a channel reads "#name", a long url its host, and a field of no known name is left out
        var (c2, slack) = SearchCall("mcp__github__post", new { owner = "x", channel = "dev", url = "https://example.com/a" }, "ok");
        var view2 = OpenIn(c2, touch);
        Assert.Equal("GitHub [post]", ToolTitle(view2, slack, "ToolName").Text);
        Assert.Equal("#dev", ToolTitle(view2, slack, "DetailText").Text);
        var (c3, bare) = SearchCall("mcp__my-server__ping", new { owner = "x" }, "pong");
        var view3 = OpenIn(c3, touch);
        Assert.Equal("My-server [ping]", ToolTitle(view3, bare, "ToolName").Text);
        Assert.False(ToolTitle(view3, bare, "DetailText").IsVisible);
    }

    /// <summary>The view in the desktop or touch layout (which starts in Portuguese), reading English.</summary>
    private static ClaudeChatView EnglishIn(ChatConversation c, bool touch)
    {
        var view = OpenIn(c, touch);
        view.Strings = ChatStrings.English;
        UiHelpers.Pump();
        return view;
    }

    private static (ChatConversation C, ToolCallItem Tool) ChromeCall(string action, object input, string? result, bool isError = false,
        params (int W, int H)[] images)
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", "mcp__claude-in-chrome__" + action, J(JsonSerializer.Serialize(input)))));
        if (result != null)
        {
            var block = new ToolResultBlock("t1", result, isError)
            {
                Images = images.Select(i => new ClaudeCliProtocol.ImageBlock("image/png", Convert.ToBase64String(Png(i.W, i.H)))).ToList(),
            };
            c.Apply(new UserBlock(null, block, null, false, false));
        }
        return (c, c.Items.OfType<ToolCallItem>().Single());
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Chrome_navigate_reads_navigation_completed(bool touch)
    {
        var (c, tool) = ChromeCall("navigate", new { url = "https://www.example.com/page?q=1", tabId = 7 },
            "Navigated to https://www.example.com/page?q=1\n\nTab Context:\n- tabId 7: Example");
        var view = EnglishIn(c, touch);
        var name = ToolTitle(view, tool, "ToolName");
        Assert.Equal("Claude in Chrome [navigate]", name.Text);
        Assert.Equal(FontWeight.Bold, name.FontWeight);
        var detail = ToolTitle(view, tool, "DetailText");
        Assert.Equal("www.example.com", detail.Text);                                // the host, in mono
        Assert.DoesNotContain("plain", detail.Classes);
        var texts = UiHelpers.Texts(ViewOf(view, tool));
        Assert.Contains("Navigation completed", texts);                              // only the table's line
        Assert.DoesNotContain("OUT", texts);
        Assert.DoesNotContain("IN", texts);
        Assert.DoesNotContain(texts, t => t.Contains("Tab Context", StringComparison.Ordinal) || t.Contains("Show Tab", StringComparison.Ordinal));
        Assert.False(HasBox(view, tool));

        // another language, another line
        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Contains("Navegação concluída", UiHelpers.Texts(ViewOf(view, tool)));
        Assert.Equal("Claude in Chrome [navigate]", ToolTitle(view, tool, "ToolName").Text); // a product's name stays
    }

    [AvaloniaFact]
    public void Chrome_actions_with_an_out_box_drop_the_tab_context_and_the_others_show_one_line()
    {
        // the page text goes in OUT, without the section the tool appends
        var (c, read) = ChromeCall("get_page_text", new { tabId = 1 }, "Hello world\nsecond line\n\nTab Context:\n- tabId 1: Home");
        var (view, window) = Open(c);
        var texts = UiHelpers.Texts(ViewOf(view, read));
        Assert.Contains("OUT", texts);
        Assert.Contains(texts, t => t.Contains("Hello world", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => t.Contains("Tab Context", StringComparison.Ordinal));
        Assert.DoesNotContain("Text retrieved", texts);                               // the line is for an empty result
        window.Close();

        // nothing but the section: the summary line takes its place
        var (c2, empty) = ChromeCall("read_page", new { filter = "all" }, "Tab Context:\n- tabId 1: Home");
        (view, window) = Open(c2);
        texts = UiHelpers.Texts(ViewOf(view, empty));
        Assert.Contains("Page read", texts);
        Assert.DoesNotContain("OUT", texts);
        window.Close();

        // a find: its pattern on the header, and an OUT box
        var (c3, find) = ChromeCall("find", new { query = "the login button" }, "ref_3 button \"Log in\"");
        (view, window) = Open(c3);
        Assert.Equal("pattern: the login button", ToolTitle(view, find, "DetailText").Text);
        Assert.Contains("OUT", UiHelpers.Texts(ViewOf(view, find)));
        window.Close();

        // the other actions: only their line; the technical "_mcp" of the tab tools is not shown
        var cases = new (string Action, string Shown, string Line)[]
        {
            ("tabs_create_mcp", "tabs_create", "Tab created"),
            ("tabs_context_mcp", "tabs_context", "Tabs read"),
            ("form_input", "form_input", "Input completed"),
            ("resize_window", "resize_window", "Window resized"),
            ("upload_image", "upload_image", "Image uploaded"),
        };
        foreach (var (action, shown, line) in cases)
        {
            var (cc, call) = ChromeCall(action, new { width = 800, height = 600 }, "done\n\nTab Context:\n- tabId 1");
            (view, window) = Open(cc);
            Assert.Equal("Claude in Chrome [" + shown + "]", ToolTitle(view, call, "ToolName").Text);
            texts = UiHelpers.Texts(ViewOf(view, call));
            Assert.Contains(line, texts);
            Assert.DoesNotContain("OUT", texts);
            Assert.DoesNotContain("done", texts);
            window.Close();
        }
        var (c4, resize) = ChromeCall("resize_window", new { width = 800, height = 600 }, "ok");
        (view, window) = Open(c4);
        Assert.Equal("800x600", ToolTitle(view, resize, "DetailText").Text);
        window.Close();
    }

    [AvaloniaFact]
    public void A_chrome_error_and_a_script_show_the_generic_body_and_a_call_without_result_shows_nothing()
    {
        var (c, failed) = ChromeCall("navigate", new { url = "https://nope.invalid" }, "net::ERR_NAME_NOT_RESOLVED", isError: true);
        var (view, window) = Open(c);
        var texts = UiHelpers.Texts(ViewOf(view, failed));
        Assert.Contains("IN", texts);                                                // the input as JSON
        Assert.Contains(texts, t => t.Contains("\"url\": \"https://nope.invalid\"", StringComparison.Ordinal));
        Assert.Contains("OUT", texts);
        Assert.Contains("net::ERR_NAME_NOT_RESOLVED", texts);                         // the raw text
        Assert.DoesNotContain("Navigation completed", texts);
        window.Close();

        var (c2, script) = ChromeCall("javascript_tool", new { action = "javascript_exec", text = "1+1" }, "2\n\nTab Context:\n- x");
        (view, window) = Open(c2);
        Assert.Equal("execute", ToolTitle(view, script, "DetailText").Text);
        texts = UiHelpers.Texts(ViewOf(view, script));
        Assert.Contains("IN", texts);
        Assert.Contains("OUT", texts);
        Assert.DoesNotContain("Script executed", texts);
        window.Close();

        var (c3, running) = ChromeCall("computer", new { action = "screenshot" }, null);
        (view, window) = Open(c3);
        Assert.False(HasBox(view, running));
        Assert.DoesNotContain("Action completed", UiHelpers.Texts(ViewOf(view, running)));
        Assert.Equal("screenshot", ToolTitle(view, running, "DetailText").Text);
        window.Close();
    }

    private static IReadOnlyList<Button> Screenshots(Visual root, ToolCallItem tool) =>
        ViewOf(root, tool).GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("ClaudeChatMessageImage")).ToList();

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_chrome_screenshot_shows_a_thumbnail_that_opens_the_preview(bool touch)
    {
        var (c, tool) = ChromeCall("computer", new { action = "left_click", coordinate = new[] { 120, 340 } }, "Clicked at (120, 340)", false, (400, 100));
        var view = EnglishIn(c, touch);
        var window = (Window)view.GetVisualRoot()!;
        Assert.Equal("left_click at (120, 340)", ToolTitle(view, tool, "DetailText").Text);
        var line = ViewOf(view, tool).GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Action completed");
        var thumb = Assert.Single(Screenshots(view, tool));
        Assert.Equal("Screenshot", AutomationProperties.GetName(thumb));

        // 80 px high and at most 160 wide (a long image is cut at its sides), 1 px frame and 8 px corners; the frame adds 2
        Assert.Equal(new Size(162, 82), thumb.Bounds.Size);
        var frame = thumb.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_ChatButton");
        Assert.Equal(new CornerRadius(8), frame.CornerRadius);
        Assert.Equal(new Thickness(1), frame.BorderThickness);
        Assert.Same(Resource(view, "ClaudeChat.InputBorder"), frame.BorderBrush);
        var below = thumb.TranslatePoint(default, view)!.Value.Y - (line.TranslatePoint(default, view)!.Value.Y + line.Bounds.Height);
        Assert.InRange(below, 8, 8 + 8);                                              // 8 px under the line (the line's own margin may add)
        UiHelpers.DrawFrames();
        Assert.NotNull(thumb.GetVisualDescendants().OfType<Image>().Single().Source ?? WaitForPicture(thumb));

        // a click shows the image over the view; Esc closes it
        var preview = view.GetVisualDescendants().OfType<ImagePreview>().Single();
        UiHelpers.Click(window, thumb);
        Assert.True(preview.IsEffectivelyVisible);
        Assert.Equal("Screenshot", AutomationProperties.GetName(preview));
        Assert.Equal(400, ((Avalonia.Media.Imaging.Bitmap)preview.GetVisualDescendants().OfType<Image>().Single().Source!).PixelSize.Width);
        UiHelpers.Press(window, Key.Escape);
        Assert.False(preview.IsVisible);

        // a narrow image keeps its proportion: 40 x 80 is 40 wide
        var (c2, narrow) = ChromeCall("computer", new { action = "screenshot" }, "ok", false, (40, 80));
        var view2 = EnglishIn(c2, touch);
        Assert.Equal(new Size(42, 82), Assert.Single(Screenshots(view2, narrow)).Bounds.Size);
    }

    private static Avalonia.Media.IImage? WaitForPicture(Button thumb)
    {
        var image = thumb.GetVisualDescendants().OfType<Image>().Single();
        UiHelpers.PumpUntil(() => image.Source != null);
        return image.Source;
    }

    [AvaloniaFact]
    public void A_chrome_computer_action_without_an_image_has_only_its_line()
    {
        var (c, tool) = ChromeCall("computer", new { action = "key", text = "ctrl+a" }, "Pressed ctrl+a");
        var (view, window) = Open(c);
        Assert.Equal("key ctrl+a", ToolTitle(view, tool, "DetailText").Text);
        Assert.Contains("Action completed", UiHelpers.Texts(ViewOf(view, tool)));
        Assert.Empty(Screenshots(view, tool));
        Assert.DoesNotContain("OUT", UiHelpers.Texts(ViewOf(view, tool)));
        window.Close();
    }

    [AvaloniaFact]
    public void A_call_still_arriving_has_no_row_and_the_working_line_shows()
    {
        var c = new ChatConversation();
        var (view, window) = Open(c);
        c.Submit("go");
        c.AppendLine("{\"type\":\"stream_event\",\"parent_tool_use_id\":null,\"event\":{\"type\":\"message_start\",\"message\":{\"id\":\"m1\"}}}");
        c.AppendLine("{\"type\":\"stream_event\",\"parent_tool_use_id\":null,\"event\":{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"Bash\",\"input\":{}}}}");
        c.AppendLine("{\"type\":\"stream_event\",\"parent_tool_use_id\":null,\"event\":{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"comm\"}}}");
        UiHelpers.Pump();
        Assert.Empty(view.GetVisualDescendants().OfType<ToolCallView>()); // no row until the input is whole
        Assert.True(WorkingRow(view).IsEffectivelyVisible);              // the working line is all that shows the work meanwhile

        c.AppendLine("{\"type\":\"stream_event\",\"parent_tool_use_id\":null,\"event\":{\"type\":\"content_block_stop\",\"index\":0}}");
        UiHelpers.Pump();
        Assert.Single(view.GetVisualDescendants().OfType<ToolCallView>());
        window.Close();
    }

    [AvaloniaFact]
    public void The_new_lines_read_in_portuguese()
    {
        var pt = ChatStrings.PortugueseBrazil;
        var (c, glob) = SearchCall("Glob", new { pattern = "*.cs" }, "a.cs\nb.cs");
        var (view, window) = Open(c, pt);
        Assert.Contains("2 arquivos encontrados", UiHelpers.Texts(ViewOf(view, glob)));
        window.Close();

        // the other counts of Glob and the lines of Grep
        foreach (var (name, output, expected) in new[]
        {
            ("Glob", "a.cs", "1 arquivo encontrado"), ("Glob", "", "Nenhum arquivo encontrado"),
            ("Grep", "a.cs:4:x\nb.cs:2:x\nc.cs:9:x", "3 linhas de saída"), ("Grep", "a.cs:4:x", "1 linha de saída"),
            ("Grep", "", "Nenhuma correspondência encontrada"),
        })
        {
            var (searched, call) = SearchCall(name, new { pattern = "x" }, output);
            (view, window) = Open(searched, pt);
            Assert.Contains(expected, UiHelpers.Texts(ViewOf(view, call)));
            window.Close();
        }

        (c, var web) = SearchCall("WebSearch", new { query = "q", allowed_domains = new[] { "a.com" }, blocked_domains = new[] { "c.com" } }, "ok");
        (view, window) = Open(c, pt);
        Assert.Contains("Permitidos: a.com · Bloqueados: c.com", UiHelpers.Texts(ViewOf(view, web)));
        window.Close();

        (c, var fetch) = SearchCall("WebFetch", new { url = "https://x.y" }, "ok");
        (view, window) = Open(c, pt);
        Assert.Contains("Buscado em https://x.y", UiHelpers.Texts(ViewOf(view, fetch)));
        window.Close();
    }

    // ---- theme ----

    [AvaloniaFact]
    public void Theme_resources_can_be_overridden()
    {
        var c = new ChatConversation();
        c.Items.Add(new UserMessageItem("hello"));
        var view = new ClaudeChatView { Conversation = c };
        var window = UiHelpers.Show(view);
        var root = Assert.IsAssignableFrom<Border>(view.Content);
        Assert.Equal(Color.Parse("#191A1B"), Assert.IsAssignableFrom<ISolidColorBrush>(root.Background).Color); // Dark 2026
        // the diff's line colors, those of the extension's editor
        Assert.Equal(Color.Parse("#339BB955"), Assert.IsAssignableFrom<ISolidColorBrush>(Resource(view, "ClaudeChat.DiffAdded")).Color);
        Assert.Equal(Color.Parse("#33FF0000"), Assert.IsAssignableFrom<ISolidColorBrush>(Resource(view, "ClaudeChat.DiffRemoved")).Color);

        view.Resources["ClaudeChat.Background"] = new SolidColorBrush(Colors.DarkRed);
        view.Resources["ClaudeChat.Foreground"] = new SolidColorBrush(Colors.Gold);
        UiHelpers.Pump();

        Assert.Equal(Colors.DarkRed, Assert.IsAssignableFrom<ISolidColorBrush>(root.Background).Color);
        var hello = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "hello");
        Assert.Equal(Colors.Gold, Assert.IsAssignableFrom<ISolidColorBrush>(hello.Foreground).Color);
        window.Close();
    }

    // ---- the queue (0.6.0) ----

    private const string Requesting =
        "{\"type\":\"system\",\"subtype\":\"status\",\"status\":\"requesting\",\"session_id\":\"s\"}";

    /// <summary>A message sent from idle and Claude at work on it, with the time the messages get.</summary>
    private static ChatConversation Working()
    {
        var c = new ChatConversation { Clock = () => new DateTimeOffset(2026, 10, 28, 9, 41, 0, TimeSpan.Zero) };
        c.Submit("first");
        c.Apply(new AssistantBlock("m1", null, new ToolUseBlock("t1", "Bash", JsonDocument.Parse("{\"command\":\"sleep 5\"}").RootElement.Clone())));
        return c;
    }

    private static StackPanel FooterPanel(ClaudeChatView view) =>
        view.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "FooterPanel");

    private static QueuedMessageList QueuedList(ClaudeChatView view) =>
        view.GetVisualDescendants().OfType<QueuedMessageList>().Single();

    [AvaloniaFact]
    public void Queued_messages_are_drawn_below_the_working_row_without_a_time()
    {
        var c = Working();
        var (view, window) = Open(c);
        c.Submit("a queued question");
        c.Submit("and another");
        UiHelpers.Pump();

        var queued = QueuedList(view);
        var working = WorkingRow(view);
        Assert.True(working.IsEffectivelyVisible);
        Assert.True(queued.IsEffectivelyVisible);
        Assert.Equal(new[] { "a queued question", "and another" }, UiHelpers.Texts(queued));          // in the order sent
        Assert.True(queued.TranslatePoint(default, view)!.Value.Y >= working.TranslatePoint(default, view)!.Value.Y + working.Bounds.Height - 1);
        // the bubble of a message, without its time and without a date line; not in the list (so never pinned at the top)
        Assert.Equal(2, queued.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("ClaudeChatUser")));
        Assert.DoesNotContain(queued.GetVisualDescendants().OfType<TextBlock>(), t => t.Classes.Contains("ClaudeChatStamp"));
        Assert.Empty(queued.GetVisualDescendants().OfType<DateSeparator>());
        Assert.DoesNotContain("a queued question", UiHelpers.Texts(view.GetVisualDescendants().OfType<VirtualizingStackPanel>().First()));
        // what a screen reader hears
        Assert.All(queued.Children, row => Assert.Equal("You, queued", AutomationProperties.GetName(row)));
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(queued));
        Assert.Equal("Message queued.", AutomationProperties.GetName(queued));

        // the first request to the API after them takes them into the list, in the order sent
        c.AppendLine(Requesting);
        UiHelpers.Pump();
        Assert.False(queued.IsVisible);
        Assert.Empty(queued.Children);
        var list = UiHelpers.Texts(view.GetVisualDescendants().OfType<VirtualizingStackPanel>().First());
        Assert.True(list.IndexOf("a queued question") > list.IndexOf("first"));
        Assert.True(list.IndexOf("and another") > list.IndexOf("a queued question"));
        window.Close();
    }

    [AvaloniaFact]
    public void A_queued_message_says_when_it_ran_at_once()
    {
        var sent = new List<MessageSubmittedEventArgs>();
        var c = Working();
        c.MessageSubmitted += (_, e) => sent.Add(e);
        var (view, window) = Open(c, ChatStrings.PortugueseBrazil);
        c.Submit("/status");
        c.AppendLine("{\"type\":\"command_lifecycle\",\"command_uuid\":\"" + sent[0].Uuid + "\",\"state\":\"queued\",\"ran_ahead\":true}");
        UiHelpers.Pump();

        var queued = QueuedList(view);
        var meta = queued.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Classes.Contains("ClaudeChatMetaLine"));
        Assert.True(meta.IsEffectivelyVisible);
        Assert.Equal("Rodou na hora, enquanto o Claude trabalhava.", meta.Text);
        Assert.Equal("Você, na fila", AutomationProperties.GetName(Assert.Single(queued.Children)));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(ChatLayout.Desktop)]
    [InlineData(ChatLayout.Touch)]
    public void Queued_messages_keep_their_place_between_the_working_row_and_the_agents_chip_when_the_layout_changes(ChatLayout start)
    {
        var c = Working();
        c.Apply(new AssistantBlock("m2", null, new ToolUseBlock("toolu_a", "Agent", JsonDocument.Parse("{\"description\":\"Look around\"}").RootElement.Clone())));
        c.Submit("held");
        var view = new ClaudeChatView { Conversation = c, Layout = start };
        var window = start == ChatLayout.Touch ? UiHelpers.ShowPhone(view) : UiHelpers.Show(view);
        var queued = QueuedList(view);

        void Check(ChatLayout layout)
        {
            UiHelpers.Pump();
            var footer = FooterPanel(view).Children;
            Assert.Same(WorkingRow(view), footer[0]);
            Assert.Same(queued, footer[1]);
            if (layout == ChatLayout.Touch)
            {
                Assert.Equal(3, footer.Count);
                Assert.IsType<AgentsChip>(footer[2]);
            }
            else
            {
                Assert.Equal(2, footer.Count);
            }
            Assert.Equal(new[] { "held" }, UiHelpers.Texts(queued));
            Assert.True(queued.IsEffectivelyVisible);
        }

        Check(start);
        var other = start == ChatLayout.Touch ? ChatLayout.Desktop : ChatLayout.Touch;
        view.Layout = other;
        Check(other);
        view.Layout = start;
        Check(start);
        c.Submit("held too");                                            // and what comes after goes in the same place
        UiHelpers.Pump();
        Assert.Same(queued, FooterPanel(view).Children[1]);
        Assert.Equal(new[] { "held", "held too" }, UiHelpers.Texts(queued));
        window.Close();
    }

    // ---- the thinking line with its tokens, and the compaction card (0.6.0) ----

    [AvaloniaFact]
    public void The_thinking_row_reads_thinking_dots_and_the_token_estimate()
    {
        long now = 5000;
        TokenCountUp.ClockOverride = () => now;
        try
        {
            var c = new ChatConversation();
            c.Apply(new ClaudeCliProtocol.BlockStarted("m1", 0, null, new ClaudeCliProtocol.ThinkingBlock("")));
            var (view, window) = Open(c);
            var row = view.GetVisualDescendants().OfType<ChatTimelineRow>().Single();
            var label = row.GetVisualDescendants().OfType<ThinkingLabel>().Single();
            Assert.Equal(new[] { "Thinking..." }, UiHelpers.Texts(row));       // no count yet: no tokens

            c.Apply(new ClaudeCliProtocol.ThinkingTokens(1234));
            UiHelpers.Pump();
            Assert.Equal(new[] { "Thinking..." }, UiHelpers.Texts(row));       // it starts at 0 and climbs
            Assert.True(label.IsTicking);

            now += 600;                                                        // half of the first 1200 ms
            label.Tick();
            Assert.Equal(new[] { "Thinking... · 617 tokens" }, UiHelpers.Texts(row));
            Assert.True(label.IsTicking);

            now += 700;                                                        // settled: 1.2k, and the timer rests
            label.Tick();
            Assert.Equal(new[] { "Thinking... · 1.2k tokens" }, UiHelpers.Texts(row));
            Assert.False(label.IsTicking);

            view.Strings = ChatStrings.PortugueseBrazil;
            UiHelpers.Pump();
            Assert.Equal(new[] { "Pensando... · 1,2k tokens" }, UiHelpers.Texts(row));

            // a lower count shows at once; the whole thought says how long it took, and no tokens
            c.Apply(new ClaudeCliProtocol.ThinkingTokens(900));
            UiHelpers.Pump();
            Assert.Equal(new[] { "Pensando... · 900 tokens" }, UiHelpers.Texts(row));
            c.Apply(new AssistantBlock("m1", null, new ClaudeCliProtocol.ThinkingBlock("hm")) { ThinkingDurationMs = 2600 });
            UiHelpers.Pump();
            Assert.Equal(new[] { "Pensou por 3 s" }, UiHelpers.Texts(row));
            Assert.False(label.IsTicking);
            window.Close();
        }
        finally { TokenCountUp.ClockOverride = null; }
    }

    [AvaloniaFact]
    public void A_reused_thinking_row_shows_the_count_of_the_item_it_is_given()
    {
        long now = 0;
        TokenCountUp.ClockOverride = () => now;
        try
        {
            var first = new ThinkingItem { IsStreaming = true };
            var second = new ThinkingItem { IsStreaming = true };
            var c = new ChatConversation();
            c.Items.Add(first);
            c.Items.Add(second);
            first.EstimatedTokens = 340;
            now = 5000;
            second.EstimatedTokens = 48_700;
            now = 10_000;
            var (view, window) = Open(c);
            var label = UiHelpers.ItemList(view).ContainerFromIndex(0)!.GetVisualDescendants().OfType<ThinkingLabel>().Single();
            Assert.Equal("Thinking... · 340 tokens", label.Text);
            label.DataContext = second;                                        // the list reuses the row for another item
            UiHelpers.Pump();
            Assert.Equal("Thinking... · 48.7k tokens", label.Text);
            Assert.Equal("Thinking...", ThinkingLabel.TextOf(new ThinkingItem { IsStreaming = true }, ChatStrings.English, now));
            window.Close();
        }
        finally { TokenCountUp.ClockOverride = null; }
    }

    private static CompactionItem Compaction(string? summary = "**What was done**\n\nthe summary text") =>
        new CompactionItem { Trigger = "manual", TokensBefore = 36326, Summary = summary };

    private static CompactionCard CardOf(ClaudeChatView view, CompactionItem item) =>
        view.GetVisualDescendants().OfType<CompactionCard>().Single(card => ReferenceEquals(card.DataContext, item));

    [AvaloniaFact]
    public void The_compaction_card_opens_to_the_summary()
    {
        var item = Compaction();
        var c = new ChatConversation();
        c.Items.Add(item);
        var (view, window) = Open(c);
        var card = CardOf(view, item);

        Assert.Equal("Compacted chat · manual · 36k tokens freed", card.Label.Text);
        Assert.False(item.IsExpanded);                                         // closed to begin with
        Assert.False(card.Summary.IsVisible);
        Assert.DoesNotContain("the summary text", UiHelpers.MarkdownText(card));

        UiHelpers.Click(window, card.Head);                                    // opened to the summary, in Markdown
        Assert.True(item.IsExpanded);
        Assert.True(card.Summary.IsVisible);
        Assert.Contains("the summary text", UiHelpers.MarkdownText(card));
        Assert.DoesNotContain("**", UiHelpers.MarkdownText(card));             // rendered, not as typed
        Assert.True(card.Summary.TranslatePoint(default, card)!.Value.Y >= card.Head.Bounds.Bottom + 8 - 1);

        UiHelpers.Click(window, card.Head);
        Assert.False(item.IsExpanded);
        Assert.False(card.Summary.IsVisible);

        item.IsExpanded = true;                                                // the item says it: the card follows
        UiHelpers.Pump();
        Assert.True(card.Head.IsChecked);
        Assert.True(card.Summary.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_compaction_without_a_summary_says_so_when_opened()
    {
        var item = Compaction(summary: null);
        var c = new ChatConversation();
        c.Items.Add(item);
        var (view, window) = Open(c);
        var card = CardOf(view, item);
        item.IsExpanded = true;
        UiHelpers.Pump();
        Assert.Contains("Conversation was compacted to free up context.", UiHelpers.MarkdownText(card));

        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Equal("Conversa compactada · manual · 36k tokens liberados", card.Label.Text);
        Assert.Contains("A conversa foi compactada para liberar contexto.", UiHelpers.MarkdownText(card));
        window.Close();
    }

    [AvaloniaFact]
    public void The_compaction_card_is_drawn_as_measured()
    {
        var item = Compaction();
        var c = new ChatConversation();
        c.Items.Add(item);
        var (view, window) = Open(c);
        var card = CardOf(view, item);
        Assert.Equal(new Thickness(0, 4), card.Margin);                        // 4 px over and under
        Assert.Equal(new Thickness(8), card.Padding);
        Assert.Equal(FontStyle.Italic, card.Label.FontStyle);
        Assert.Same(Resource(view, "ClaudeChat.ForegroundMuted"), card.Label.Foreground);
        var line = card.Head.GetVisualDescendants().OfType<StackPanel>().First();
        Assert.Equal(0.8, line.Opacity);
        var chevron = card.Head.GetVisualDescendants().OfType<Path>().Single();
        Assert.Equal(12, chevron.Width);
        Assert.Equal(12, chevron.Height);
        Assert.Equal(8, card.Summary.Margin.Top);
        window.Close();
    }

    [AvaloniaFact]
    public void The_compaction_head_is_a_finger_tall_in_the_touch_layout_only()
    {
        var item = Compaction();
        var desktopConversation = new ChatConversation();
        desktopConversation.Items.Add(item);
        var (desktop, desktopWindow) = Open(desktopConversation);
        var desktopCard = CardOf(desktop, item);
        Assert.True(desktopCard.Head.Bounds.Height < 44);
        desktopWindow.Close();

        var other = Compaction();
        var touchConversation = new ChatConversation();
        touchConversation.Items.Add(other);
        var touch = UiHelpers.TouchView(touchConversation);
        var touchWindow = UiHelpers.ShowPhone(touch);
        var touchCard = CardOf(touch, other);
        Assert.True(touchCard.Head.Bounds.Height >= 44);
        Assert.Equal("Conversa compactada · manual · 36k tokens liberados", touchCard.Label.Text);
        UiHelpers.Click(touchWindow, touchCard.Head);                          // and a tap opens it
        Assert.True(other.IsExpanded);
        Assert.True(touchCard.Summary.IsVisible);
        touchWindow.Close();
    }

    [AvaloniaFact]
    public void A_reused_compaction_card_shows_the_state_of_the_item_it_is_given()
    {
        var open = Compaction();
        open.IsExpanded = true;
        var closed = new CompactionItem { Trigger = "auto", TokensBefore = 160_000, Summary = "other summary" };
        var c = new ChatConversation();
        c.Items.Add(open);
        c.Items.Add(closed);
        var (view, window) = Open(c);
        var card = CardOf(view, open);
        Assert.True(card.Summary.IsVisible);
        card.DataContext = closed;                                             // the list reuses the card for another item
        UiHelpers.Pump();
        Assert.Equal("Compacted chat · auto · 160k tokens freed", card.Label.Text);
        Assert.False(card.Summary.IsVisible);
        Assert.False(card.Head.IsChecked);
        card.DataContext = open;
        UiHelpers.Pump();
        Assert.True(card.Summary.IsVisible);
        window.Close();
    }

    // ---- a message from another session, an agent or a channel ----

    private const string PeerText =
        "<cross-session-message from=\"sess-a\" from-session=\"abc123\">\nrun the tests\nplease\n</cross-session-message>";

    private const string TaskText =
        "<task-notification>\n<task-id>adb1f0b70b0f95ff6</task-id>\n<status>completed</status>\n" +
        "<summary>Agent \"Read three files\" finished</summary>\n<result>a.txt: a cat</result>\n" +
        "<usage><subagent_tokens>26316</subagent_tokens><tool_uses>3</tool_uses><duration_ms>5850</duration_ms></usage>\n</task-notification>";

    private static ExternalMessageItem ExternalItem(ChatConversation c, string text, string? origin = null)
    {
        c.AppendLine(
            "{\"type\":\"user\"," + (origin == null ? "" : "\"origin\":" + origin + ",") +
            "\"message\":{\"role\":\"user\",\"content\":" + JsonSerializer.Serialize(text) + "},\"parent_tool_use_id\":null}");
        return c.Items.OfType<ExternalMessageItem>().Last();
    }

    private static ExternalMessageCard ExternalOf(ClaudeChatView view, ExternalMessageItem item) =>
        view.GetVisualDescendants().OfType<ExternalMessageCard>().Single(card => ReferenceEquals(card.DataContext, item));

    [AvaloniaFact]
    public void Without_origin_the_card_reads_sender_not_recorded()
    {
        var c = new ChatConversation();
        var item = ExternalItem(c, PeerText);
        var (view, window) = Open(c);
        var card = ExternalOf(view, item);

        Assert.Equal("Sender not recorded: run the tests", card.Label.Text);
        Assert.False(card.PreviewText.IsVisible);                              // the text is in the label
        Assert.False(item.IsExpanded);
        Assert.DoesNotContain(UiHelpers.Texts(card), t => t.Contains("sess-a"));   // closed: nothing but the line

        UiHelpers.Click(window, card.Head);                                    // open: the raw attributes, then the text
        Assert.True(item.IsExpanded);
        var texts = UiHelpers.Texts(card);
        Assert.Contains("from=\"sess-a\" from-session=\"abc123\"", texts);
        Assert.Contains("run the tests\nplease", texts);

        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Equal("Remetente não registrado: run the tests", card.Label.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void A_card_with_a_sender_says_message_from_and_opens_to_the_name_and_the_body()
    {
        var c = new ChatConversation();
        var item = ExternalItem(c, PeerText, "{\"kind\":\"peer\",\"name\":\"Maria Souza\"}");
        var (view, window) = Open(c);
        var card = ExternalOf(view, item);

        Assert.Equal("Message from @Maria-Souza:", card.Label.Text);
        Assert.True(card.PreviewText.IsVisible);
        Assert.Equal("run the tests", card.PreviewText.Text);          // one line
        Assert.DoesNotContain("From Maria Souza", UiHelpers.Texts(card));      // closed

        UiHelpers.Click(window, card.Head);
        var texts = UiHelpers.Texts(card);
        Assert.Contains("From Maria Souza", texts);                            // the full name, since it differs
        Assert.Contains("run the tests\nplease", texts);                       // the line breaks stay
        // the line reads label, preview, chevron from left to right, and the body is under it
        var chevron = card.Head.GetVisualDescendants().OfType<Path>().Single();
        double X(Visual v) => v.TranslatePoint(default, card)!.Value.X;
        Assert.True(X(card.Label) < X(card.PreviewText) && X(card.PreviewText) < X(chevron));
        var body = card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "run the tests\nplease");
        Assert.True(body.TranslatePoint(default, card)!.Value.Y >= card.Head.Bounds.Bottom);
        Assert.Equal(FontStyle.Normal, body.FontStyle);                        // only the line is italic

        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Equal("Mensagem de @Maria-Souza:", card.Label.Text);
        Assert.Contains("De Maria Souza", UiHelpers.Texts(card));
        window.Close();
    }

    [AvaloniaFact]
    public void A_channel_card_says_the_channel_and_a_sender_with_no_other_name_has_no_from_line()
    {
        var c = new ChatConversation();
        var channel = ExternalItem(
            c, "A message arrived from slack:\n<channel source=\"slack\" chat_id=\"7\">\nhi\n</channel>\n\nIMPORTANT: This is NOT from your user — it came from an external channel.",
            "{\"kind\":\"channel\"}");
        var agent = ExternalItem(c, "<agent-message from=\"reviewer\">\nlooks good\n</agent-message>", "{\"kind\":\"peer\",\"senderTaskId\":\"a1\"}");
        var (view, window) = Open(c);
        var channelCard = ExternalOf(view, channel);
        var agentCard = ExternalOf(view, agent);

        Assert.Equal("Message from channel @slack:", channelCard.Label.Text);
        Assert.Equal("Message from @reviewer:", agentCard.Label.Text);
        channel.IsExpanded = true;
        agent.IsExpanded = true;
        UiHelpers.Pump();
        Assert.Contains("chat_id=\"7\"", UiHelpers.Texts(channelCard));        // the attributes beyond the source
        Assert.DoesNotContain(UiHelpers.Texts(channelCard), t => t.Contains("source="));
        Assert.DoesNotContain(UiHelpers.Texts(agentCard), t => t.StartsWith("From ", StringComparison.Ordinal));
        Assert.Contains("looks good", UiHelpers.Texts(agentCard));
        window.Close();
    }

    [AvaloniaFact]
    public void A_task_notice_opens_to_a_list_of_two_columns_with_italic_names()
    {
        var c = new ChatConversation();
        var item = ExternalItem(c, TaskText);
        var (view, window) = Open(c);
        var card = ExternalOf(view, item);
        Assert.Equal("Sender not recorded: Agent \"Read three files\" finished", card.Label.Text);

        UiHelpers.Click(window, card.Head);
        var grid = card.GetVisualDescendants().OfType<Grid>().First(g => g.Classes.Contains("ClaudeChatExternalColumns"));
        Assert.Equal(12, grid.ColumnDefinitions[1].Width.Value);               // gaps of 4 × 12: 12 between the columns
        var texts = UiHelpers.Texts(card);
        foreach (var expected in new[] { "Task ID:", "adb1f0b70b0f95ff6", "Status:", "completed", "Result:", "a.txt: a cat", "Usage:", "Tokens:", "26316", "Tool uses:" })
            Assert.Contains(expected, texts);
        var names = card.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text == "Task ID:" || t.Text == "Tokens:").ToList();
        Assert.Equal(2, names.Count);
        Assert.All(names, n => Assert.Equal(FontStyle.Italic, n.FontStyle));
        var value = card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "adb1f0b70b0f95ff6");
        Assert.Equal(FontStyle.Normal, value.FontStyle);
        // the names are in one column, the values in another
        double X(Visual v) => v.TranslatePoint(default, card)!.Value.X;
        Assert.True(X(names[0]) < X(value));
        Assert.True(X(value) - (X(names[0]) + names[0].Bounds.Width) >= 12 - 1);
        // and 4 between the rows
        double Y(Visual v) => v.TranslatePoint(default, card)!.Value.Y;
        var status = card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Status:");
        Assert.True(Y(status) - (Y(names[0]) + names[0].Bounds.Height) >= 4 - 1);

        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Contains("ID da tarefa:", UiHelpers.Texts(card));
        window.Close();
    }

    [AvaloniaFact]
    public void A_live_background_task_notification_adds_a_meta_line_with_its_summary()
    {
        var c = UiHelpers.Recording("subagent", "stream");
        var item = Assert.Single(c.Items.OfType<MetaLineItem>());
        var (view, window) = Open(c);

        // drawn: in the list, italic like every meta line, and only the first line of the summary
        var drawn = UiHelpers.ItemList(view).GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text == item.Text);
        Assert.True(drawn.IsEffectivelyVisible);
        Assert.Equal("a.txt: Simple sentence describing a cat resting on a mat.…", drawn.Text);
        Assert.Equal(FontStyle.Italic, drawn.FontStyle);
        Assert.DoesNotContain("\n", drawn.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void A_wrapped_notice_says_what_it_is_in_the_line()
    {
        var c = new ChatConversation();
        var item = ExternalItem(c, "<teammate-message teammate_id=\"alice\">\nplease review\n</teammate-message>");
        var (view, window) = Open(c);
        var card = ExternalOf(view, item);

        Assert.Equal("Teammate message", card.Label.Text);
        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();
        Assert.Equal("Mensagem de colega", card.Label.Text);
        UiHelpers.Click(window, card.Head);
        Assert.Contains("teammate_id=\"alice\"", UiHelpers.Texts(card));
        Assert.Contains("please review", string.Join("\n", UiHelpers.Texts(card)));
        window.Close();
    }

    [AvaloniaFact]
    public void The_external_card_is_drawn_as_measured()
    {
        var c = new ChatConversation();
        var item = ExternalItem(c, PeerText, "{\"kind\":\"peer\",\"name\":\"Maria Souza\"}");
        var (view, window) = Open(c);
        var card = ExternalOf(view, item);

        Assert.Equal(new Thickness(0, 4), card.Margin);                        // 4 px over and under
        Assert.Equal(new Thickness(8), card.Padding);
        Assert.Equal(FontStyle.Italic, card.Label.FontStyle);
        Assert.Equal(FontStyle.Italic, card.PreviewText.FontStyle);
        Assert.Same(Resource(view, "ClaudeChat.ForegroundMuted"), card.Label.Foreground);
        Assert.Equal(TextWrapping.NoWrap, card.Label.TextWrapping);
        Assert.Equal(TextTrimming.CharacterEllipsis, card.PreviewText.TextTrimming);   // the preview is cut by the width, not wrapped
        Assert.Equal(TextWrapping.NoWrap, card.PreviewText.TextWrapping);
        var chevron = card.Head.GetVisualDescendants().OfType<Path>().Single();
        Assert.Equal(16, chevron.Width);
        Assert.Equal(16, chevron.Height);
        var line = card.Head.GetVisualDescendants().OfType<Grid>().First();
        Assert.Equal(0.8, line.Opacity);                                       // 1 when open or hovered
        var other = ExternalItem(c, PeerText, "{\"kind\":\"peer\",\"name\":\"Ana\"}");
        other.IsExpanded = true;
        UiHelpers.Pump();
        Assert.Equal(1, ExternalOf(view, other).Head.GetVisualDescendants().OfType<Grid>().First().Opacity);
        item.IsExpanded = true;
        UiHelpers.Pump();
        // 4 px between the line and what opens under it, and between its parts
        var from = card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "From Maria Souza");
        var body = card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "run the tests\nplease");
        Assert.Equal(4, from.Margin.Top);
        Assert.Equal(4, body.Margin.Top);
        window.Close();
    }

    [AvaloniaFact]
    public void A_long_preview_is_cut_at_the_width_of_a_narrow_view()
    {
        var c = new ChatConversation();
        var item = ExternalItem(c, "<agent-message from=\"a\">\n" + new string('w', 400) + "\n</agent-message>", "{\"kind\":\"peer\",\"senderTaskId\":\"t\"}");
        var (view, window) = Open(c);
        var card = ExternalOf(view, item);
        Assert.True(card.Head.Bounds.Width <= card.Bounds.Width);              // nothing pushes the card wider than its row
        var chevron = card.Head.GetVisualDescendants().OfType<Path>().Single();
        Assert.True(chevron.TranslatePoint(new Point(chevron.Bounds.Width, 0), card)!.Value.X <= card.Bounds.Width + 1);   // the chevron stays in view
        window.Close();
    }

    [AvaloniaFact]
    public void The_external_head_is_a_finger_tall_in_the_touch_layout_only()
    {
        var desktopConversation = new ChatConversation();
        var desktopItem = ExternalItem(desktopConversation, PeerText, "{\"kind\":\"peer\",\"name\":\"Maria\"}");
        var (desktop, desktopWindow) = Open(desktopConversation);
        var desktopCard = ExternalOf(desktop, desktopItem);
        Assert.True(desktopCard.Head.Bounds.Height < 44);
        Assert.Equal("Message from @Maria:", desktopCard.Label.Text);
        desktopWindow.Close();

        var touchConversation = new ChatConversation();
        var touchItem = ExternalItem(touchConversation, PeerText, "{\"kind\":\"peer\",\"name\":\"Maria\"}");
        var touch = UiHelpers.TouchView(touchConversation);
        var touchWindow = UiHelpers.ShowPhone(touch);
        var touchCard = ExternalOf(touch, touchItem);
        Assert.True(touchCard.Head.Bounds.Height >= 44);
        Assert.Equal("Mensagem de @Maria:", touchCard.Label.Text);
        UiHelpers.Click(touchWindow, touchCard.Head);                          // and a tap opens it
        Assert.True(touchItem.IsExpanded);
        Assert.Contains("run the tests\nplease", UiHelpers.Texts(touchCard));
        touchWindow.Close();
    }

    [AvaloniaFact]
    public void A_reused_external_card_shows_the_state_of_the_item_it_is_given()
    {
        var c = new ChatConversation();
        var open = ExternalItem(c, PeerText, "{\"kind\":\"peer\",\"name\":\"Maria\"}");
        var closed = ExternalItem(c, "<agent-message from=\"bob\">\nhello\n</agent-message>", "{\"kind\":\"peer\",\"senderTaskId\":\"t\"}");
        open.IsExpanded = true;
        var (view, window) = Open(c);
        var card = ExternalOf(view, open);
        Assert.Contains("run the tests\nplease", UiHelpers.Texts(card));

        card.DataContext = closed;                                             // the list reuses the card for another item
        UiHelpers.Pump();
        Assert.Equal("Message from @bob:", card.Label.Text);
        Assert.False(card.Head.IsChecked);
        Assert.DoesNotContain("run the tests\nplease", UiHelpers.Texts(card));
        card.DataContext = open;
        UiHelpers.Pump();
        Assert.True(card.Head.IsChecked);
        Assert.Contains("run the tests\nplease", UiHelpers.Texts(card));
        window.Close();
    }

    // ---- the rare rows: Artifact and the notebook edit ----

    private static ToolCallItem ArtifactCall(string result, ToolStatus status = ToolStatus.Succeeded) => new ToolCallItem
    {
        Name = "Artifact", Summary = "out/report.html", Status = status, ResultText = result,
        Input = J("{\"file_path\":\"out/report.html\",\"title\":\"Report\"}"),
    };

    [AvaloniaFact]
    public void An_artifact_row_reads_created_and_opens_the_link_through_the_host()
    {
        var c = new ChatConversation();
        var links = new List<string>();
        c.LinkRequested += (_, e) => links.Add(e.Url);
        c.Items.Add(ArtifactCall("Created a new Artifact at https://claude.ai/artifact/abc"));
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(view);
        Assert.Contains("Artifact", texts);
        Assert.Contains("out/report.html", texts);
        Assert.Contains(texts, t => t.StartsWith("Created", StringComparison.Ordinal));
        Assert.DoesNotContain("IN", texts);
        Assert.DoesNotContain("OUT", texts);
        var title = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Artifact");
        Assert.Equal(FontWeight.Bold, title.FontWeight);
        var path = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "out/report.html");
        Assert.Equal(Resource(view, "ClaudeChat.MonoFontFamily"), path.FontFamily);

        var link = UiHelpers.ButtonWithText(view, "Open artifact ↗");
        UiHelpers.Click(window, link);
        Assert.Equal(new[] { "https://claude.ai/artifact/abc" }, links);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("Opened the Artifact at https://claude.ai/artifact/abc", "Opened")]
    [InlineData("Published https://x.example at https://claude.ai/artifact/abc", "Published")]
    public void An_artifact_row_reads_opened_or_published_by_how_the_result_starts(string result, string word)
    {
        var c = new ChatConversation();
        c.LinkRequested += (_, _) => { };
        c.Items.Add(ArtifactCall(result));
        var (view, window) = Open(c);

        Assert.Contains(UiHelpers.Texts(view), t => t.StartsWith(word, StringComparison.Ordinal));
        Assert.DoesNotContain(UiHelpers.Texts(view), t => t.StartsWith("Created", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public void Without_a_link_subscriber_the_artifact_has_no_open_link()
    {
        var c = new ChatConversation();
        c.Items.Add(ArtifactCall("Created a new Artifact at https://claude.ai/artifact/abc"));
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(view);
        Assert.Contains(texts, t => t.StartsWith("Created", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => t.Contains("Open artifact"));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("ClaudeChatArtifactLink"));
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("Created a new Artifact at https://a.example/1 and again at https://b.example/2", ToolStatus.Succeeded)]
    [InlineData("Created a new Artifact at https://a.example/1", ToolStatus.Failed)]
    [InlineData("Something else entirely", ToolStatus.Succeeded)]
    public void An_artifact_without_one_link_in_a_good_result_shows_the_generic_out_row(string result, ToolStatus status)
    {
        var c = new ChatConversation();
        c.LinkRequested += (_, _) => { };
        c.Items.Add(ArtifactCall(result, status));
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(view);
        Assert.Contains("OUT", texts);
        Assert.Contains(result, texts);
        Assert.DoesNotContain(texts, t => t.Contains("Open artifact"));
        window.Close();
    }

    private static ToolCallItem NotebookCall(string json, ToolStatus status, string? result = null) => new ToolCallItem
    {
        Name = "NotebookEdit", Summary = "n.ipynb", Status = status, ResultText = result, Input = J(json),
    };

    [AvaloniaFact]
    public void A_notebook_edit_reads_edit_notebook_cell_with_the_file_and_cell()
    {
        var c = new ChatConversation();
        c.Items.Add(NotebookCall("{\"notebook_path\":\"C:\\\\demo\\\\work\\\\n.ipynb\",\"cell_id\":\"c7\",\"new_source\":\"x = 1\\nprint(x)\"}",
            ToolStatus.Succeeded, "Updated cell c7"));
        var (view, window) = Open(c);

        var blocks = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToList();
        var title = blocks.Single(t => t.Text == "Edit Notebook Cell");
        Assert.Equal(FontWeight.Bold, title.FontWeight);
        var file = blocks.Single(t => t.Text == "n.ipynb:c7");
        Assert.Same(Resource(view, "ClaudeChat.Accent"), file.Foreground);
        Assert.Equal(Resource(view, "ClaudeChat.MonoFontFamily"), file.FontFamily);
        Assert.Contains(blocks, t => t.Text == "Success");
        Assert.Contains(blocks, t => t.Text == "x = 1\nprint(x)");   // the whole source, in the box
        var texts = UiHelpers.Texts(view);
        Assert.DoesNotContain("IN", texts);
        Assert.DoesNotContain("OUT", texts);
        Assert.DoesNotContain("Updated cell c7", texts);              // no generic OUT row
        var box = view.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("ClaudeChatNotebookBox"));
        Assert.Equal(new Thickness(0.5), box.BorderThickness);
        Assert.Same(Resource(view, "ClaudeChat.InputBorder"), box.BorderBrush);
        Assert.Same(Resource(view, "ClaudeChat.ToolBackground"), box.Background);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(ToolStatus.Running, "Pending")]
    [InlineData(ToolStatus.Failed, "Failed")]
    [InlineData(ToolStatus.Rejected, "Failed")]
    public void A_notebook_edit_reads_pending_or_failed(ToolStatus status, string word)
    {
        var c = new ChatConversation();
        c.Items.Add(NotebookCall("{\"notebook_path\":\"/a/n.ipynb\",\"cell_id\":\"c1\",\"new_source\":\"y\"}", status, status == ToolStatus.Running ? null : "boom"));
        var (view, window) = Open(c);

        Assert.Contains(UiHelpers.Texts(view), t => t == word);
        Assert.Contains(UiHelpers.Texts(view), t => t == "y");
        window.Close();
    }

    [AvaloniaFact]
    public void A_notebook_edit_without_a_source_reads_no_content_and_an_empty_one_is_an_empty_box()
    {
        var c = new ChatConversation();
        c.Items.Add(NotebookCall("{\"notebook_path\":\"/a/n.ipynb\"}", ToolStatus.Succeeded, "ok"));
        c.Items.Add(NotebookCall("{\"notebook_path\":\"/a/m.ipynb\",\"new_source\":\"\"}", ToolStatus.Succeeded, "ok"));
        var (view, window) = Open(c);

        var texts = UiHelpers.Texts(view);
        Assert.Single(texts, t => t == "[No content]");               // only the call without the field
        Assert.Contains("n.ipynb", texts);                            // no cell id: no colon
        Assert.Contains("m.ipynb", texts);
        var boxes = view.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("ClaudeChatNotebookBox")).ToList();
        Assert.Equal(2, boxes.Count);
        Assert.DoesNotContain(boxes.SelectMany(b => b.GetVisualDescendants()), v => v is ScrollViewer); // unclipped, no scroll bar
        window.Close();
    }

    [AvaloniaFact]
    public void The_artifact_link_follows_the_host_that_listens_and_is_a_common_links_height()
    {
        var c = new ChatConversation();
        c.Items.Add(ArtifactCall("Created a new Artifact at https://claude.ai/artifact/abc"));
        var (view, window) = Open(c);
        Assert.DoesNotContain(UiHelpers.Texts(view), t => t.Contains("Open artifact"));

        EventHandler<LinkRequestedEventArgs> onLink = (_, _) => { };
        c.LinkRequested += onLink;                                        // the host began to listen: no redraw of the list needed
        UiHelpers.Pump();
        var link = UiHelpers.ButtonWithText(view, "Open artifact ↗");
        Assert.True(link.Bounds.Height < 44, link.Bounds.ToString());     // 44 px is the touch layout's

        c.LinkRequested -= onLink;                                        // and stopped
        UiHelpers.Pump();
        Assert.DoesNotContain(UiHelpers.Texts(view), t => t.Contains("Open artifact"));
        Assert.Contains(UiHelpers.Texts(view), t => t.StartsWith("Created", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public void The_rare_rows_speak_portuguese_and_keep_the_touch_link_a_finger_tall()
    {
        var c = new ChatConversation();
        c.LinkRequested += (_, _) => { };
        c.Items.Add(new UserMessageItem("q"));
        c.Items.Add(ArtifactCall("Created a new Artifact at https://claude.ai/artifact/abc"));
        c.Items.Add(NotebookCall("{\"notebook_path\":\"/a/n.ipynb\",\"cell_id\":\"c1\"}", ToolStatus.Succeeded, "ok"));
        c.Items.Add(new TurnFooterItem(null, null, null, null, false));
        var view = UiHelpers.TouchView(c);
        UiHelpers.ShowPhone(view);
        view.Strings = ChatStrings.PortugueseBrazil;
        UiHelpers.Pump();

        var texts = UiHelpers.Texts(view);
        Assert.Contains("Editar célula do notebook", texts);
        Assert.Contains("[Sem conteúdo]", texts);
        Assert.Contains("Sucesso", texts);
        Assert.Contains(texts, t => t.StartsWith("Criado", StringComparison.Ordinal));
        var link = UiHelpers.ButtonWithText(view, "Abrir artefato ↗");
        Assert.True(link.Bounds.Height >= 44, link.Bounds.ToString());
    }

    // ---- the lines under a message for what the IDE sent along ----

    private static UserMessageItem WithContext(string text, params MessageContext[] lines) =>
        new UserMessageItem(text) { Context = lines };

    private static List<ToggleButton> ContextHeads(Visual root) =>
        root.GetVisualDescendants().OfType<ToggleButton>().Where(b => b.Classes.Contains("ClaudeChatContextHead")).ToList();

    [AvaloniaTheory]
    [InlineData(ChatLayout.Desktop)]
    [InlineData(ChatLayout.Touch)]
    public void Context_lines_expand_to_their_content_and_hide_in_focus_view(ChatLayout layout)
    {
        var terminal = new MessageContext("terminal", "Terminal output: build", "error CS1002");
        var browser = new MessageContext("browser-tab", "Browser tab", "");
        var c = new ChatConversation();
        c.Items.Add(WithContext("why?", terminal, browser));
        c.Items.Add(new AssistantTextItem { Text = "Because." });
        c.Items.Add(new TurnFooterItem(null, null, null, null, false));
        var view = new ClaudeChatView { Conversation = c, Layout = layout };
        var window = layout == ChatLayout.Touch ? UiHelpers.ShowPhone(view) : UiHelpers.Show(view);

        // two closed lines, in the order of the message, under the bubble, labelled and named for a screen reader
        var heads = ContextHeads(view);
        Assert.Equal(2, heads.Count);
        Assert.Equal(new[] { "Terminal output: build", "Browser tab" }, heads.Select(h => AutomationProperties.GetName(h)).ToArray());
        Assert.DoesNotContain("error CS1002", UiHelpers.Texts(view));
        var bubble = view.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("ClaudeChatUser"));
        Assert.True(heads[0].TranslatePoint(default, view)!.Value.Y >= bubble.TranslatePoint(new Point(0, bubble.Bounds.Height), view)!.Value.Y - 1);
        Assert.True(heads[0].TranslatePoint(default, view)!.Value.Y < heads[1].TranslatePoint(default, view)!.Value.Y);
        if (layout == ChatLayout.Touch) Assert.All(heads, h => Assert.True(h.Bounds.Height >= 44, h.Bounds.ToString()));
        else Assert.All(heads, h => Assert.Equal(16, h.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single().Bounds.Width));

        // a click opens one: the italic label, then what the block held; the state is the line's own
        UiHelpers.Click(window, heads[0]);
        Assert.True(terminal.IsExpanded);
        var texts = UiHelpers.Texts(view);
        Assert.Contains("Output", texts);
        Assert.Contains("error CS1002", texts);
        var caption = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Output");
        Assert.Equal(FontStyle.Italic, caption.FontStyle);
        Assert.False(browser.IsExpanded);

        // an empty block reads "(none)"
        UiHelpers.Click(window, heads[1]);
        Assert.Contains("Address", UiHelpers.Texts(view));
        Assert.Contains("(none)", UiHelpers.Texts(view));

        // another message's row takes the state of its own message: the view drawn again shows the lines as they are
        view.Conversation = null;
        UiHelpers.Pump();
        view.Conversation = c;
        UiHelpers.Pump();
        Assert.Contains("error CS1002", UiHelpers.Texts(view));

        // closed again
        UiHelpers.Click(window, ContextHeads(view)[0]);
        Assert.False(terminal.IsExpanded);
        Assert.DoesNotContain("error CS1002", UiHelpers.Texts(view));

        // in the Focus view they are gone
        view.FocusView = true;
        UiHelpers.Pump();
        Assert.DoesNotContain(ContextHeads(view), h => h.IsEffectivelyVisible);
        view.FocusView = false;
        UiHelpers.Pump();
        Assert.Contains(ContextHeads(view), h => h.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Context_lines_are_labelled_in_portuguese_when_the_view_is()
    {
        var c = new ChatConversation();
        c.Items.Add(WithContext("oi", new MessageContext("terminal", "Saída do terminal: build", ""), new MessageContext("selection", "Código selecionado: a.cs#1-2", "x")));
        var (view, window) = Open(c, ChatStrings.PortugueseBrazil);

        var heads = ContextHeads(view);
        UiHelpers.Click(window, heads[0]);
        UiHelpers.Click(window, heads[1]);
        var texts = UiHelpers.Texts(view);
        Assert.Contains("Saída", texts);
        Assert.Contains("(nenhum)", texts);
        Assert.Contains("Código", texts);
        window.Close();
    }

    [AvaloniaFact]
    public void A_context_line_opens_and_closes_from_the_keyboard()
    {
        var line = new MessageContext("terminal", "Terminal output: build", "error CS1002");
        var c = new ChatConversation();
        c.Items.Add(WithContext("why?", line));
        var (view, window) = Open(c);
        var head = ContextHeads(view).Single();

        Assert.True(head.Focusable);
        head.Focus(NavigationMethod.Tab);
        UiHelpers.Press(window, Key.Space);
        Assert.True(line.IsExpanded);
        Assert.Contains("error CS1002", UiHelpers.Texts(view));
        UiHelpers.Press(window, Key.Space);
        Assert.False(line.IsExpanded);
        window.Close();
    }

    // ---- the sandbox network access row ----

    [AvaloniaFact]
    public void The_network_access_row_reads_network_access_and_the_host()
    {
        var (c, tool) = SearchCall("SandboxNetworkAccess", new { host = "api.example.com" }, null);
        var (view, window) = Open(c);

        var title = ToolTitle(view, tool, "ToolName");
        var detail = ToolTitle(view, tool, "DetailText");
        Assert.Equal("Network Access", title.Text);
        Assert.Equal("api.example.com", detail.Text);
        Assert.DoesNotContain("file", detail.Classes);                           // the host is in the editor's font, not a link
        Assert.DoesNotContain("plain", detail.Classes);
        window.Close();
    }

    [AvaloniaFact]
    public void The_network_access_row_with_an_empty_host_reads_only_the_name()
    {
        var (c, tool) = SearchCall("SandboxNetworkAccess", new { host = "" }, null);
        var (view, window) = Open(c);

        Assert.Equal("Network Access", ToolTitle(view, tool, "ToolName").Text);
        Assert.False(ToolTitle(view, tool, "DetailText").IsVisible);
        window.Close();
    }

    // ---- a reply the claude discards ----

    [AvaloniaTheory]
    [InlineData("desktop")]
    [InlineData("touch")]
    [InlineData("focus")]
    public void A_retired_reply_leaves_the_view(string mode)
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("m1", null, new TextContentBlock("first reply")) { Uuid = "u1" });
        c.Apply(new AssistantBlock("m2", null, new TextContentBlock("middle reply")) { Uuid = "u2" });
        c.Apply(new AssistantBlock("m3", null, new TextContentBlock("third reply")) { Uuid = "u3" });
        var middle = c.Items[1];
        var view = OpenIn(c, mode == "touch");
        if (mode == "focus")
        {
            view.FocusView = true;
            UiHelpers.Pump();
        }
        Assert.Contains("middle reply", UiHelpers.MarkdownText(view));

        // a later line replaces the middle one: it leaves from between the other two
        c.Apply(new AssistantBlock("m4", null, new ThinkingBlock("thinking again")) { Uuid = "u4", Supersedes = new[] { "u2" } });
        UiHelpers.Pump();

        var replies = view.GetVisualDescendants().OfType<MarkdownBlock>()
            .Where(m => m.IsEffectivelyVisible && m.DataContext is AssistantTextItem)
            .OrderBy(m => m.TranslatePoint(default, view)!.Value.Y)
            .Select(m => ((AssistantTextItem)m.DataContext!).Text)
            .ToList();
        Assert.Equal(new[] { "first reply", "third reply" }, replies);
        // (the touch layout keeps the row it no longer uses, hidden, for the next reply: what counts is what is shown)
        Assert.DoesNotContain("middle reply", UiHelpers.MarkdownText(view));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Control>(), v => v.IsEffectivelyVisible && ReferenceEquals(v.DataContext, middle));
        // no blank row: each row shown holds a row of the list, in its order
        var list = UiHelpers.ItemList(view);
        var shown = list.GetRealizedContainers().Where(r => r.IsVisible).OrderBy(r => r.TranslatePoint(default, list)!.Value.Y)
            .Select(r => r is Avalonia.Controls.Presenters.ContentPresenter p ? p.Content : r.DataContext).ToList();
        Assert.Equal(list.ItemsSource!.Cast<object>(), shown);
        WindowOf(view).Close();
    }

    // ---- the notice of a held message from another session ----

    private static ChatConversation HeldWith(string cause, bool listen, List<string>? requests = null)
    {
        var c = new ChatConversation();
        if (listen) c.UserSettingsFileRequested += (_, _) => requests?.Add("open");
        c.AppendLine("{\"type\":\"system\",\"subtype\":\"peer_message_hold\",\"state\":\"held\",\"message_uuid\":\"m-1\",\"lane\":\"socket\",\"from\":\"sess-a\",\"cause\":\"" + cause + "\"}");
        return c;
    }

    private static List<PeerHoldLine> HoldLinesOf(Visual root) => root.GetVisualDescendants().OfType<PeerHoldLine>().ToList();

    [AvaloniaFact]
    public void The_settings_link_shows_only_while_the_host_listens()
    {
        var c = HeldWith("explicit-setting", listen: false);
        var (view, window) = Open(c);
        var line = Assert.Single(HoldLinesOf(view));
        Assert.Equal(((PeerHoldItem)c.Items[0]).Text, line.Body);
        Assert.False(line.IsLinkShown);

        EventHandler handler = (_, _) => { };
        c.UserSettingsFileRequested += handler;
        UiHelpers.Pump();
        Assert.True(line.IsLinkShown);
        Assert.Equal("Open user settings file", line.Link.Text);
        Assert.Equal(TextDecorations.Underline, line.Link.TextDecorations);
        Assert.NotNull(line.Link.Cursor);

        c.UserSettingsFileRequested -= handler;
        UiHelpers.Pump();
        Assert.False(line.IsLinkShown);
        window.Close();
    }

    [AvaloniaFact]
    public void Clicking_the_link_asks_the_host()
    {
        var requests = new List<string>();
        var c = HeldWith("explicit-setting", listen: true, requests);
        var (view, window) = Open(c);
        var line = Assert.Single(HoldLinesOf(view));
        Assert.True(line.IsLinkShown);

        var point = line.Link.TranslatePoint(new Point(line.Link.Bounds.Width / 2, line.Link.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point, RawInputModifiers.None);
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        UiHelpers.Pump();

        Assert.Equal(new[] { "open" }, requests);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("managed-setting")]
    [InlineData("mode-unknown")]
    public void A_managed_setting_has_no_link(string cause)
    {
        var c = HeldWith(cause, listen: true);
        var (view, window) = Open(c);
        Assert.False(Assert.Single(HoldLinesOf(view)).IsLinkShown);
        window.Close();
    }

    [AvaloniaFact]
    public void The_hold_notice_draws_as_a_meta_line_and_a_release_has_no_link()
    {
        var c = HeldWith("explicit-setting", listen: true);
        c.AppendLine("{\"type\":\"system\",\"subtype\":\"peer_message_hold\",\"state\":\"released\",\"message_uuid\":\"m-1\",\"lane\":\"socket\",\"from\":\"sess-a\"}");
        var (view, window) = Open(c);
        var lines = HoldLinesOf(view);
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Contains("ClaudeChatMetaLine", l.Classes));
        Assert.True(lines[0].IsLinkShown);
        Assert.False(lines[1].IsLinkShown);
        Assert.Equal("Released the held message from sess-a to Claude.", lines[1].Body);
        window.Close();
    }
}
