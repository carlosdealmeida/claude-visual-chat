using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace ClaudeVisualChat.Controls;

/// <summary>
/// The conversation's list, with a footer under its items (the "Working…" line), inside its own padding. The list
/// stays the scroll viewer's content, with its padding inside: its virtualization needs both.
/// </summary>
internal sealed class ChatItemList : ItemsControl
{
    public static readonly StyledProperty<object?> FooterProperty =
        AvaloniaProperty.Register<ChatItemList, object?>(nameof(Footer));

    /// <summary>
    /// The list's width (<c>Bounds.Width</c>) as a property of its own, for the touch layout's user bubble to take its share
    /// of (<c>$parent[ChatItemList].ListWidth</c>). A binding through <c>Bounds.Width</c> holds the boxed <c>Rect</c> only
    /// by a weak reference, which a collection drops while the bubble's style is off (the layout going back and forth): the
    /// binding then starts again with a "Null value" error.
    /// </summary>
    public static readonly StyledProperty<double> ListWidthProperty =
        AvaloniaProperty.Register<ChatItemList, double>(nameof(ListWidth));

    /// <summary>
    /// Where the item a row of this list holds is in the list: set on the row's container as the list prepares it and moved with it,
    /// and inherited by what the row holds, so a row reads its place (to compare itself with the item before it) without looking for
    /// its item in the list. -1 outside a row.
    /// </summary>
    public static readonly AttachedProperty<int> IndexProperty =
        AvaloniaProperty.RegisterAttached<ChatItemList, Control, int>("Index", -1, inherits: true);

    private static readonly StyledProperty<ChatLayout> LayoutProperty =
        ClaudeChatView.LayoutProperty.AddOwner<ChatItemList>();

    /// <summary>What shows under the items, shown by the template's <c>PART_Footer</c>.</summary>
    public object? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }

    /// <summary>The list's width, 0 before its first layout.</summary>
    public double ListWidth => GetValue(ListWidthProperty);

    protected override Type StyleKeyOverride => typeof(ChatItemList);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) SetValue(ListWidthProperty, Bounds.Width);
    }

    /// <summary>
    /// In the touch layout a row that leaves the list keeps its control and waits for an item of its kind, so scrolling does not build
    /// rows again and again, which on a phone is what stops the list. The panel's pool has one stack per recycle key: one key per kind
    /// of item is what gives a row back the same kind. The desktop builds a row for each item, as it always did.
    /// </summary>
    private bool ReusesRows => GetValue(LayoutProperty) == ChatLayout.Touch;

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        var needs = base.NeedsContainerOverride(item, index, out recycleKey);
        if (needs && item != null && ReusesRows) recycleKey = item.GetType();
        return needs;
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        container.SetValue(IndexProperty, index); // before the base hands the item to the row: the row reads its new place with it
        // a kept row still has its old item, which the base would leave in place; the template gets the row to reuse from the presenter
        if (ReusesRows && container is ContentPresenter presenter) presenter.SetCurrentValue(ContentPresenter.ContentProperty, item);
        base.PrepareContainerForItemOverride(container, item, index);
        if (ReusesRows) MeasureAgainDownToWhatChanged(container);
    }

    /// <summary>
    /// A kept row given a new item still answers a measure with the old item's height: its texts took the new item and wait for a
    /// measure, but the row and the controls between them and the row did not change, so their measure still holds. The panel measures
    /// the row as soon as it hands it the item, and would place the rows above with the old height; the next pass, with the right
    /// height, moves them, the scroll viewer moves the list to keep its anchor where it was, and the panel takes another kept row, and
    /// so on: on a phone the list stalls and Avalonia gives up ("Infinite layout loop detected"). Every control between one that waits
    /// for a measure and the container waits for one too, so the measure goes down to what the new item changed.
    /// </summary>
    private static void MeasureAgainDownToWhatChanged(Control container)
    {
        foreach (var visual in container.GetVisualDescendants())
        {
            if (visual is not Layoutable { IsMeasureValid: false }) continue;
            for (var parent = visual.GetVisualParent(); parent != null; parent = parent.GetVisualParent())
            {
                if (parent is Layoutable layoutable) layoutable.InvalidateMeasure();
                if (ReferenceEquals(parent, container)) break;
            }
        }
    }

    protected override void ContainerIndexChangedOverride(Control container, int oldIndex, int newIndex)
    {
        base.ContainerIndexChangedOverride(container, oldIndex, newIndex);
        container.SetValue(IndexProperty, newIndex);
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        // the base empties the presenter, and that throws the row away: a kept row stays as it is, hidden, until its next item
        if (!ReusesRows || container is not ContentPresenter) base.ClearContainerForItemOverride(container);
        container.ClearValue(IndexProperty);
    }
}

/// <summary>
/// The items (first child) over the footer (second child), the footer right under the items. The items keep all the
/// room the list gets, less the footer's: the virtualizing panel sees only what lies inside its own bounds, so a
/// panel ending right at its last item would never show a last item without height, or settle at its end.
/// </summary>
internal sealed class ChatListBody : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 2) return base.MeasureOverride(availableSize);
        var items = Children[0];
        var footer = Children[1];
        items.Measure(availableSize);
        footer.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return new Size(Math.Max(items.DesiredSize.Width, footer.DesiredSize.Width),
            items.DesiredSize.Height + footer.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count < 2) return base.ArrangeOverride(finalSize);
        var items = Children[0];
        var footer = Children[1];
        var footerHeight = footer.DesiredSize.Height;
        items.Arrange(new Rect(0, 0, finalSize.Width, Math.Max(items.DesiredSize.Height, finalSize.Height - footerHeight)));
        footer.Arrange(new Rect(0, items.DesiredSize.Height, finalSize.Width, footerHeight));
        return finalSize;
    }
}
