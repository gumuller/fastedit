using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace FastEdit.Helpers;

/// <summary>
/// Left editor margin that displays bookmark indicators and lets users toggle bookmarks by clicking.
/// </summary>
public sealed class BookmarkMargin : AbstractMargin
{
    private const double MarginWidth = 14;
    private IReadOnlyList<TextAnchor> _bookmarks = Array.Empty<TextAnchor>();

    public event Action<int>? LineClicked;

    public BookmarkMargin()
    {
        Cursor = Cursors.Hand;
    }

    public void SetBookmarks(IReadOnlyList<TextAnchor> bookmarks)
    {
        _bookmarks = bookmarks ?? Array.Empty<TextAnchor>();
        InvalidateVisual();
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

    protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
    {
        if (oldTextView != null)
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;

        base.OnTextViewChanged(oldTextView, newTextView);

        if (newTextView != null)
            newTextView.VisualLinesChanged += OnVisualLinesChanged;

        InvalidateVisual();
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (TextView == null || !TextView.VisualLinesValid)
            return;

        var pos = e.GetPosition(this);
        var visualLine = TextView.GetVisualLineFromVisualTop(pos.Y + TextView.VerticalOffset);
        if (visualLine != null)
        {
            LineClicked?.Invoke(visualLine.FirstDocumentLine.LineNumber);
            e.Handled = true;
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var textView = TextView;
        if (textView == null || !textView.VisualLinesValid || _bookmarks.Count == 0)
            return;

        var bookmarkedLines = new HashSet<int>();
        foreach (var anchor in _bookmarks)
        {
            if (!anchor.IsDeleted)
                bookmarkedLines.Add(anchor.Line);
        }

        if (bookmarkedLines.Count == 0)
            return;

        var accentBrush = TryFindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue;
        var centerX = MarginWidth / 2.0;

        foreach (var visualLine in textView.VisualLines)
        {
            var lineNumber = visualLine.FirstDocumentLine.LineNumber;
            if (!bookmarkedLines.Contains(lineNumber))
                continue;

            var y = visualLine.VisualTop - textView.VerticalOffset + (visualLine.Height / 2.0);
            drawingContext.DrawEllipse(accentBrush, null, new Point(centerX, y), 4.0, 4.0);
        }
    }
}
