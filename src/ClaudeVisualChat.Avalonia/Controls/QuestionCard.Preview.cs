using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

namespace ClaudeVisualChat.Controls;

/// <summary>
/// The question card's preview, as the measurement's item 6 has it: on a single choice where some option has a <c>preview</c>, the
/// option highlighted (the first on opening and on another question; the one that takes the keyboard, at once; the one the mouse rests
/// on, <see cref="HoverTime"/> later) shows its preview in a box, under a caption with its label. In a view of
/// <see cref="BesideWidth"/> or more the box is beside the options, below that it is under them, each way with its own heights
/// (<see cref="SizeAroundPreview"/>). A preview without a line that starts with three backticks is raw text in the editor's font; with
/// one it is markdown, drawn as the replies are.
/// </summary>
internal sealed partial class QuestionCard
{
    /// <summary>How long the mouse rests on an option before the preview shows it.</summary>
    internal static readonly TimeSpan HoverTime = TimeSpan.FromMilliseconds(150);

    /// <summary>From this width of the view the preview is beside the options; below it, under them.</summary>
    internal const double BesideWidth = 576;

    /// <summary>The preview's reference height is its lines (the longest preview's, and one more, at least 3) of 1.3em, and 3em more.</summary>
    private const double PreviewLineEm = 1.3, PreviewMoreEm = 3;

    private const int PreviewLeastLines = 3;

    /// <summary>Beside: the options up to 40 % of the view, the preview at least its reference height, up to 40 % too.</summary>
    private const double BesideShare = 0.4;

    /// <summary>Under: the block of both up to 70 % of the view less 8em...</summary>
    private const double UnderBlockShare = 0.7, UnderBlockLessEm = 8;

    /// <summary>...the options between min(7em, 13 % of the view) and 30 % of it...</summary>
    private const double UnderOptionsLeastEm = 7, UnderLeastShare = 0.13, UnderOptionsShare = 0.3;

    /// <summary>...and the preview min(its reference height, 35 % of the view) high, giving way down to min(8em, 13 % of the view).</summary>
    private const double UnderPreviewShare = 0.35, UnderPreviewLeastEm = 8;

    private readonly PreviewLayout _layout = new PreviewLayout();
    private readonly Border _preview = new Border();
    private readonly TextBlock _previewCaption = new TextBlock();
    private readonly ScrollViewer _previewScroller = new ScrollViewer();
    private readonly SelectableTextBlock _previewText = new SelectableTextBlock();
    private readonly MarkdownBlock _previewMarkdown = new MarkdownBlock();
    private readonly TextBlock _previewNone = new TextBlock();

    /// <summary>The question on view shows a preview.</summary>
    private bool _previewOn;

    /// <summary>The lines of the reference height of the question on view's preview.</summary>
    private int _previewLines = PreviewLeastLines;

    /// <summary>The row highlighted: the one the preview shows.</summary>
    private int _highlight;

    /// <summary>The row that last took the keyboard since the question was drawn; -1 before any.</summary>
    private int _keyboardRow = -1;

    /// <summary>The row the mouse rests on, and when the preview moves to it; null when no change is on its way.</summary>
    private int _hoverRow = -1;

    private TimeSpan? _hoverAt;

    private double _viewWidth;

    /// <summary>The width of the view the card is in, which puts the preview beside the options or under them; 0 while unknown (beside).</summary>
    internal double ViewWidth
    {
        get => _viewWidth;
        set
        {
            if (value == _viewWidth) return;
            _viewWidth = value;
            PlacePreview();
        }
    }

    /// <summary>The block of the options and the preview, which the card's second row holds; folded, it hides.</summary>
    private void BuildPreview()
    {
        _previewCaption.Classes.Add("ClaudeChatQuestionPreviewCaption");
        DockPanel.SetDock(_previewCaption, Dock.Top);
        _previewText.Classes.Add("ClaudeChatQuestionPreviewText");
        _previewText.IsTabStop = false;
        _previewMarkdown.Classes.Add("ClaudeChatQuestionPreviewMarkdown");
        _previewNone.Classes.Add("ClaudeChatQuestionNoPreview");
        // the content scrolls both ways under the caption; it takes the keyboard from code only, with its name, and Tab goes over it
        _previewScroller.Classes.Add("ClaudeChatQuestionPreviewScroller");
        _previewScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _previewScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _previewScroller.Focusable = true;
        _previewScroller.IsTabStop = false;
        _previewScroller.Content = new Panel { Children = { _previewText, _previewMarkdown, _previewNone } };
        _preview.Classes.Add("ClaudeChatQuestionPreview");
        _preview.Child = new DockPanel { Children = { _previewCaption, _previewScroller } };
        _preview.IsVisible = false;
        KeyboardNavigation.SetTabNavigation(_preview, KeyboardNavigationMode.None);
        _layout.Classes.Add("ClaudeChatQuestionLayout");
        _layout.Children.Add(_body);
        _layout.Children.Add(_preview);
        _layout.Options = _area;
    }

    /// <summary>
    /// A row of the question follows the keyboard and the mouse for the preview. The mouse counts when it moves on the row (it rests there
    /// once it stops): a row that comes under a mouse at rest, as the next question's do after an advance, does not take the preview.
    /// Only the keyboard is remembered for where it comes back (<see cref="KeyboardRow"/>): the mouse moves the preview and nothing else.
    /// A click or a tap highlights its row. In the touch layout only the tap and the keyboard do: the pointer is a finger, which
    /// rests on a row, or comes down on it (and so gives it the keyboard), to scroll the list; there the tap, not the finger coming
    /// down, is also what the keyboard comes back to.
    /// </summary>
    private void WatchHighlight(ToggleButton row)
    {
        row.GotFocus += (_, e) =>
        {
            if (IsTouch && e.NavigationMethod == NavigationMethod.Pointer) return; // the tap, if it comes, is the click
            var index = RowOf(row);
            if (index >= 0) _keyboardRow = index;
            Highlight(index);
        };
        row.Click += (_, _) =>
        {
            var index = RowOf(row);
            if (IsTouch && index >= 0) _keyboardRow = index;
            Highlight(index);
        };
        row.PointerMoved += (_, _) => StartHover(row);
        row.PointerExited += (_, _) =>
        {
            if (_hoverRow >= 0 && _hoverRow == RowOf(row)) CancelHover(); // gone before the change came
        };
    }

    /// <summary>
    /// The question on view was just drawn (or none): whether it shows a preview, of how many lines, on its first option, with no change
    /// of the mouse on its way.
    /// </summary>
    private void UpdatePreview()
    {
        CancelHover();
        _highlight = 0;
        _keyboardRow = -1;
        var asked = _draft is { } draft && _shown >= 0 ? draft.Questions[_shown] : null;
        _previewOn = asked is { MultiSelect: false } && asked.Options.Any(o => HasText(o.Preview));
        _previewLines = PreviewLeastLines;
        if (_previewOn)
        {
            var longest = asked!.Options.Where(o => HasText(o.Preview)).Max(o => o.Preview!.Split('\n').Length);
            _previewLines = Math.Max(PreviewLeastLines, longest + 1);
        }
        PlacePreview();
        ShowHighlight();
    }

    private static bool HasText(string? preview) => !string.IsNullOrWhiteSpace(preview);

    /// <summary>The preview beside the options or under them, by the view's width; or none.</summary>
    private void PlacePreview()
    {
        var place = !_previewOn ? PreviewPlace.None
            : _viewWidth <= 0 || _viewWidth >= BesideWidth ? PreviewPlace.Beside : PreviewPlace.Under;
        _layout.Place = place;
        _preview.IsVisible = place != PreviewPlace.None;
        _preview.Classes.Set("beside", place == PreviewPlace.Beside);
        _preview.Classes.Set("under", place == PreviewPlace.Under);
        UpdateAreaHeight();
    }

    /// <summary>
    /// The heights the preview's place sets (item 6 of the measurement, the em being the card's font): beside, the options up to 40 % of
    /// the view (and within the area's own <paramref name="cap"/>, which is no more than that but in a view of a few lines) and the
    /// preview at least min(lines × 1.3em + 3em, 40 % of the view); under, the whole block up to 70 % of the view less 8em, the options
    /// between min(7em, 13 % of the view) and 30 % of it, the preview min(lines × 1.3em + 3em, 35 % of the view) high and down to
    /// min(8em, 13 % of the view) when the block gives way. False with no preview: the area then has its own cap.
    /// </summary>
    private bool SizeAroundPreview(double em, double cap)
    {
        var place = _layout.Place;
        var reference = _previewLines * PreviewLineEm * em + PreviewMoreEm * em;
        _area.MinHeight = place == PreviewPlace.Under ? Math.Min(UnderOptionsLeastEm * em, ViewShare(UnderLeastShare)) : 0;
        _layout.MaxHeight = place == PreviewPlace.Under ? Math.Max(0, ViewShare(UnderBlockShare) - UnderBlockLessEm * em) : double.PositiveInfinity;
        switch (place)
        {
            case PreviewPlace.Beside:
                _area.MaxHeight = Math.Min(cap, ViewShare(BesideShare));
                _preview.MinHeight = Math.Min(reference, ViewShare(BesideShare));
                _layout.PreviewHeight = 0;
                return true;
            case PreviewPlace.Under:
                _area.MaxHeight = ViewShare(UnderOptionsShare);
                _preview.MinHeight = Math.Min(UnderPreviewLeastEm * em, ViewShare(UnderLeastShare));
                _layout.PreviewHeight = Math.Min(reference, ViewShare(UnderPreviewShare));
                return true;
            default:
                _preview.MinHeight = 0;
                _layout.PreviewHeight = 0;
                return false;
        }
    }

    /// <summary>A share of the view's height; no limit while the height is unknown.</summary>
    private double ViewShare(double share) => _viewHeight > 0 ? share * _viewHeight : double.PositiveInfinity;

    /// <summary>The row the keyboard went to, or the mouse rested on: the preview shows it, at once, and a change of the mouse is dropped.</summary>
    private void Highlight(int row)
    {
        CancelHover();
        if (!_previewOn || row < 0 || row >= _rows.Count || row == _highlight) return;
        _highlight = row;
        ShowHighlight();
    }

    /// <summary>
    /// The option the keyboard was last on, on a question that shows a preview: the keyboard comes back to it when the card comes back
    /// (<see cref="StartControl"/>), so neither it nor the preview jumps to the first option. Never where the mouse rested: a hover moves
    /// only the preview, and once the keyboard is back the preview follows it. Null before the keyboard came to an option of the
    /// question on view.
    /// </summary>
    private ToggleButton? KeyboardRow => _previewOn && _keyboardRow >= 0 && _keyboardRow < _rows.Count ? _rows[_keyboardRow].Row : null;

    /// <summary>
    /// The mouse came to a row, or moved on it: the preview shows it <see cref="HoverTime"/> later, unless it is the one shown. Not in
    /// the touch layout, where the preview follows the tap.
    /// </summary>
    private void StartHover(ToggleButton row)
    {
        if (!_previewOn || IsTouch) return;
        var index = RowOf(row);
        if (index < 0 || index == _highlight)
        {
            CancelHover();
            return;
        }
        _hoverRow = index;
        _hoverAt = Clock.Now + HoverTime;
        TicksNeeded?.Invoke();
    }

    /// <summary>On the frame's tick: the mouse rested long enough on its row.</summary>
    private void TickHover()
    {
        if (_hoverAt is not { } at || Clock.Now < at) return;
        Highlight(_hoverRow);
    }

    private void CancelHover()
    {
        _hoverAt = null;
        _hoverRow = -1;
    }

    /// <summary>
    /// The row highlighted has the bar, and the preview its caption, its name for the screen reader and its content (raw, markdown, or
    /// "No preview for this option"), from the top and the left.
    /// </summary>
    private void ShowHighlight()
    {
        for (var i = 0; i < _rows.Count; i++) _rows[i].Row.Classes.Set("highlighted", _previewOn && i == _highlight);
        if (!_previewOn || _draft is not { } draft || _highlight >= _rows.Count) return;
        var strings = Strings;
        var label = _rows[_highlight].Label;
        var preview = label == null ? null : draft.Questions[_shown].Options[_highlight].Preview;
        var caption = label ?? strings.QuestionOther;
        _previewCaption.Text = caption;
        AutomationProperties.SetName(_previewScroller, strings.FormatQuestionPreview(caption));
        _previewNone.Text = strings.QuestionNoPreview;
        var has = HasText(preview);
        var fenced = has && preview!.Split('\n').Any(line => line.StartsWith("```", StringComparison.Ordinal));
        _previewText.IsVisible = has && !fenced;
        _previewMarkdown.IsVisible = fenced;
        _previewNone.IsVisible = !has;
        _previewText.Text = has && !fenced ? preview : null;
        _previewMarkdown.Markdown = fenced ? preview : null;
        _previewScroller.SetCurrentValue(ScrollViewer.OffsetProperty, default(Vector));
    }

    private enum PreviewPlace
    {
        None,
        Beside,
        Under,
    }

    /// <summary>
    /// The block of the options (<c>Children[0]</c>) and the preview (<c>Children[1]</c>). With no preview, the options alone. Beside: two
    /// columns of 2 and 3 parts, <see cref="Gap"/> between them, as high as the options or the preview's least height, whichever is more.
    /// Under: the options, then the preview <see cref="PreviewHeight"/> high; where the two come to more than the block's height (its
    /// <c>MaxHeight</c>), each gives way by what it can give, the options down to their <c>MinHeight</c> and the preview to its own.
    /// </summary>
    private sealed class PreviewLayout : Panel
    {
        internal const double Gap = 12;

        private PreviewPlace _place;
        private double _previewHeight;

        /// <summary>The heights the last measure left the options and the preview.</summary>
        private double _optionsShare, _previewShare;

        /// <summary>The scrolling part of the options, whose least height is the options' when they give way.</summary>
        internal Control? Options { get; set; }

        internal PreviewPlace Place
        {
            get => _place;
            set
            {
                if (value == _place) return;
                _place = value;
                InvalidateMeasure();
            }
        }

        /// <summary>Under the options, how high the preview is when there is room.</summary>
        internal double PreviewHeight
        {
            get => _previewHeight;
            set
            {
                if (value == _previewHeight) return;
                _previewHeight = value;
                InvalidateMeasure();
            }
        }

        private Control Body => Children[0];

        private Control Preview => Children[1];

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Children.Count < 2) return base.MeasureOverride(availableSize);
            switch (_place)
            {
                case PreviewPlace.Beside:
                    return MeasureBeside(availableSize);
                case PreviewPlace.Under:
                    return MeasureUnder(availableSize);
                default:
                    Preview.Measure(availableSize);
                    Body.Measure(availableSize);
                    return Body.DesiredSize;
            }
        }

        private Size MeasureBeside(Size available)
        {
            var (left, right) = Columns(available.Width);
            Body.Measure(new Size(left, available.Height));
            var margin = Preview.Margin.Top + Preview.Margin.Bottom;
            var height = Math.Min(Math.Max(Body.DesiredSize.Height, Preview.MinHeight + margin), available.Height);
            Preview.Measure(new Size(right, height));
            _optionsShare = Math.Min(Body.DesiredSize.Height, height);
            _previewShare = height;
            var width = double.IsInfinity(available.Width) ? Body.DesiredSize.Width + Gap + Preview.DesiredSize.Width : available.Width;
            return new Size(width, height);
        }

        private Size MeasureUnder(Size available)
        {
            var width = available.Width;
            Body.Measure(new Size(width, double.PositiveInfinity));
            var options = Body.DesiredSize.Height;
            var optionsLeast = Options is { } part ? options - Math.Max(0, part.DesiredSize.Height - part.MinHeight) : options;
            var margin = Preview.Margin.Top + Preview.Margin.Bottom;
            var previewLeast = Preview.MinHeight + margin;
            var preview = Math.Max(_previewHeight, Preview.MinHeight) + margin;
            var excess = options + preview - available.Height;
            if (excess > 0)
            {
                var optionsCan = Math.Max(0, options - optionsLeast);
                var previewCan = Math.Max(0, preview - previewLeast);
                var can = optionsCan + previewCan;
                if (can > 0)
                {
                    var taken = Math.Min(excess, can);
                    options -= optionsCan * taken / can;
                    preview -= previewCan * taken / can;
                }
                Body.Measure(new Size(width, options)); // the options scroll in what they were left
            }
            Preview.Measure(new Size(width, preview));
            _optionsShare = options;
            _previewShare = preview;
            return new Size(Math.Max(Body.DesiredSize.Width, Preview.DesiredSize.Width), options + preview);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Children.Count < 2) return base.ArrangeOverride(finalSize);
            switch (_place)
            {
                case PreviewPlace.Beside:
                    var (left, right) = Columns(finalSize.Width);
                    Body.Arrange(new Rect(0, 0, left, Math.Min(_optionsShare, finalSize.Height)));
                    Preview.Arrange(new Rect(left + Gap, 0, right, finalSize.Height));
                    break;
                case PreviewPlace.Under:
                    Body.Arrange(new Rect(0, 0, finalSize.Width, _optionsShare));
                    Preview.Arrange(new Rect(0, _optionsShare, finalSize.Width, _previewShare));
                    break;
                default:
                    Body.Arrange(new Rect(finalSize));
                    Preview.Arrange(default);
                    break;
            }
            return finalSize;
        }

        /// <summary>The widths of the two columns, 2 and 3 parts of what the gap leaves.</summary>
        private static (double Left, double Right) Columns(double width)
        {
            if (double.IsInfinity(width)) return (width, width);
            var parts = Math.Max(0, width - Gap) / 5;
            return (2 * parts, 3 * parts);
        }
    }
}
