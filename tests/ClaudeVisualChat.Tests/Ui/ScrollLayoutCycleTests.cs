using System.Linq;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.VisualTree;
using ClaudeVisualChat.Protocol;
using Xunit;

namespace ClaudeVisualChat.Tests.Ui;

/// <summary>
/// In the touch layout the list's panel hands a kept row the next item of its kind and measures it at once, to place the rows above it.
/// The row answers with the new item's height: with the old one's, the next pass moved the rows, the scroll viewer moved the list to keep
/// its anchor, the panel took another kept row, and a phone scrolling up a long conversation stalled until Avalonia gave up ("Infinite
/// layout loop detected").
/// </summary>
public class ScrollLayoutCycleTests
{
    private static JsonElement J(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    /// <summary>Gives the row of <paramref name="tall"/> to <paramref name="shortItem"/> as the panel does, and measures it at once.</summary>
    private static void AssertKeptRowMeasuresItsNewItem(ChatConversation c, ChatItem tall, ChatItem shortItem)
    {
        var view = UiHelpers.TouchView(c);
        UiHelpers.Show(view, 384, 832);
        UiHelpers.Scroller(view).Offset = default;
        UiHelpers.DrawFrames();
        var list = UiHelpers.ItemList(view);
        var container = list.ContainerFromItem(tall)!;
        var constraint = LayoutInformation.GetPreviousMeasureConstraint(container)!.Value;
        var tallHeight = container.DesiredSize.Height;
        var index = c.Items.IndexOf(shortItem);

        list.ItemContainerGenerator.ClearItemContainer(container);
        list.ItemContainerGenerator.PrepareItemContainer(container, shortItem, index);
        list.ItemContainerGenerator.ItemContainerPrepared(container, shortItem, index);
        container.Measure(constraint);
        var rightAway = container.DesiredSize.Height;

        // the height the short item's row has once every control in it is measured again
        foreach (var visual in container.GetVisualDescendants())
            if (visual is Layoutable layoutable) layoutable.InvalidateMeasure();
        container.InvalidateMeasure();
        container.Measure(constraint);
        var settled = container.DesiredSize.Height;

        Assert.True(settled < tallHeight - 40, "the premise: the short item's row is shorter (" + settled + " vs " + tallHeight + ")");
        Assert.Equal(settled, rightAway);
    }

    [AvaloniaFact]
    public void A_kept_reply_row_measures_its_new_reply_at_once()
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("a", null, new TextContentBlock(string.Join("\n\n",
            Enumerable.Repeat("A paragraph of text long enough to wrap over several lines on the narrow screen of a phone.", 6)))));
        c.Apply(new AssistantBlock("b", null, new TextContentBlock("Short.")));
        var replies = c.Items.OfType<AssistantTextItem>().ToList();
        AssertKeptRowMeasuresItsNewItem(c, replies[0], replies[1]);
    }

    [AvaloniaFact]
    public void A_kept_call_row_measures_its_new_call_at_once()
    {
        var c = new ChatConversation();
        c.Apply(new AssistantBlock("a", null, new ToolUseBlock("t1", "Bash",
            J("{\"command\":\"" + string.Join("\\n", Enumerable.Range(0, 12).Select(l => "echo line " + l)) + "\"}"))));
        c.Apply(new AssistantBlock("b", null, new ToolUseBlock("t2", "Read", J("{\"file_path\":\"a.cs\"}"))));
        var calls = c.Items.OfType<ToolCallItem>().ToList();
        calls[0].IsInputExpanded = true;
        AssertKeptRowMeasuresItsNewItem(c, calls[0], calls[1]);
    }
}
