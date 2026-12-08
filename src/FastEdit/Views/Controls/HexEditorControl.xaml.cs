using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FastEdit.Core.HexEngine;
using FastEdit.Helpers;
using FastEdit.Infrastructure;
using FastEdit.ViewModels;

namespace FastEdit.Views.Controls;

public partial class HexEditorControl : UserControl
{
    private const int MaxCopyBytes = 1024 * 1024;
    private readonly Typeface _typeface;
    private double _hexFontSize = 14;
    private double _lineHeight;
    private double _charWidth;
    private readonly DrawingVisual _drawingVisual = new();
    private readonly VisualHost _visualHost;

    private EditorTabViewModel? _viewModel;
    private VirtualizedByteBuffer? _subscribedByteBuffer;
    private long _scrollPosition;
    private double _horizontalOffset;
    private int _visibleRows;
    private CancellationTokenSource? _searchCts;

    // Selection and editing
    private long _selectedOffset = -1;
    private long _selectionAnchorOffset = -1;
    private bool _editingHighNibble = true;
    private bool _focusAsciiColumn;
    private bool _isDraggingSelection;

    internal long SelectedOffset => _selectedOffset;
    internal bool CanEditSelection =>
        _viewModel?.ByteBuffer != null && _selectedOffset >= 0;

    // Cached brushes for performance
    private Brush? _offsetBrush;
    private Brush? _bytesBrush;
    private Brush? _asciiBrush;
    private Brush? _nullBrush;
    private Brush? _backgroundBrush;
    private Brush? _selectionBrush;
    private Brush? _modifiedBrush;
    private Brush? _selectedForegroundBrush;
    private Brush? _searchHighlightBrush;

    public HexEditorControl()
    {
        InitializeComponent();

        _typeface = new Typeface(new FontFamily("Cascadia Code, Consolas, Courier New"),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        RecalculateFontMetrics();

        _visualHost = new VisualHost(_drawingVisual);
        HexCanvas.Children.Add(_visualHost);

        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnSizeChanged;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void RecalculateFontMetrics()
    {
        var formattedText = new FormattedText(
            "W", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            _typeface, _hexFontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        _charWidth = formattedText.Width;
        _lineHeight = formattedText.Height + 4;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeToByteBuffer(_viewModel?.ByteBuffer);
        RefreshBrushes();
        RenderHex();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelSearch();
        SubscribeToByteBuffer(null);
    }

    private void RefreshBrushes()
    {
        _offsetBrush = FindBrush("HexOffsetForegroundBrush");
        _bytesBrush = FindBrush("HexBytesForegroundBrush");
        _asciiBrush = FindBrush("HexAsciiForegroundBrush");
        _nullBrush = FindBrush("HexNullByteForegroundBrush");
        _backgroundBrush = FindBrush("EditorBackgroundBrush");
        _selectionBrush = FindBrush("EditorSelectionBackgroundBrush");
        _modifiedBrush = FindBrush("HexModifiedBackgroundBrush");
        _selectedForegroundBrush = FindBrush("HexSelectedForegroundBrush");
        _searchHighlightBrush = FindBrush("EditorFindHighlightBrush");
        if (_searchHighlightBrush == null || _searchHighlightBrush == Brushes.Transparent)
            _searchHighlightBrush = new SolidColorBrush(Color.FromArgb(80, 255, 200, 0));
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        CancelSearch();
        ClearSearchResults();
        _selectedOffset = -1;
        _selectionAnchorOffset = -1;
        _focusAsciiColumn = false;
        _scrollPosition = 0;
        _horizontalOffset = 0;
        VerticalScrollBar.Value = 0;
        HorizontalScrollBar.Value = 0;
        _viewModel = e.NewValue as EditorTabViewModel;
        SubscribeToByteBuffer(IsLoaded ? _viewModel?.ByteBuffer : null);
        UpdateScrollBar();
        UpdateHorizontalScrollBar();
        RefreshBrushes();
        UpdateDataInspector();
        RenderHex();
    }

    internal void CaptureStateToViewModel(EditorTabViewModel viewModel)
    {
        if (!ReferenceEquals(_viewModel, viewModel))
            return;

        viewModel.HexOffset = _selectedOffset;
        viewModel.ScrollOffset = _scrollPosition;
    }

    internal void ApplyStateFromViewModel(
        EditorTabViewModel viewModel,
        long selectedOffset,
        double scrollOffset,
        int bytesPerRow)
    {
        if (!ReferenceEquals(_viewModel, viewModel) ||
            viewModel.ByteBuffer == null)
        {
            return;
        }

        viewModel.BytesPerRow = Math.Max(1, bytesPerRow);
        _selectedOffset =
            viewModel.ByteBuffer.Length == 0 || selectedOffset < 0
            ? -1
            : Math.Clamp(selectedOffset, 0, viewModel.ByteBuffer.Length - 1);
        _selectionAnchorOffset = _selectedOffset;
        UpdateScrollBar();
        UpdateHorizontalScrollBar();
        var scrollRow = double.IsFinite(scrollOffset)
            ? Math.Max(0, scrollOffset)
            : 0;
        VerticalScrollBar.Value = Math.Min(
            VerticalScrollBar.Maximum,
            scrollRow);
        _scrollPosition = (long)VerticalScrollBar.Value;
        UpdateDataInspector();
        RenderHex();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _visibleRows = Math.Max(1, (int)(HexCanvas.ActualHeight / _lineHeight) + 1);
        UpdateScrollBar();
        UpdateHorizontalScrollBar();
        RenderHex();
    }

    private void UpdateScrollBar()
    {
        if (_viewModel?.ByteBuffer == null) return;

        var totalRows = (_viewModel.ByteBuffer.Length + _viewModel.BytesPerRow - 1) / _viewModel.BytesPerRow;
        VerticalScrollBar.Maximum = Math.Max(0, totalRows - _visibleRows);
        VerticalScrollBar.ViewportSize = _visibleRows;
        VerticalScrollBar.LargeChange = _visibleRows;
    }

    private void UpdateHorizontalScrollBar()
    {
        var bytesPerRow = _viewModel?.BytesPerRow ?? 16;
        var contentWidth = ComputeContentWidth(bytesPerRow);
        var viewportWidth = Math.Max(1, HexCanvas.ActualWidth);
        var maxOffset = Math.Max(0, contentWidth - viewportWidth);
        HorizontalScrollBar.Maximum = maxOffset;
        HorizontalScrollBar.ViewportSize = viewportWidth;
        HorizontalScrollBar.LargeChange = Math.Max(20, viewportWidth / 2);
        _horizontalOffset = Math.Clamp(_horizontalOffset, 0, maxOffset);
        HorizontalScrollBar.Value = _horizontalOffset;
    }

    private double ComputeContentWidth(int bytesPerRow)
    {
        double offsetWidth = _charWidth * 10;
        int extraGroups = Math.Max(0, (bytesPerRow - 1) / 8);
        double hexWidth = _charWidth * (bytesPerRow * 3 + extraGroups + 1);
        double asciiStart = offsetWidth + hexWidth + 20;
        return asciiStart + _charWidth * bytesPerRow + 16;
    }

    private void ScrollBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _scrollPosition = (long)e.NewValue;
        RenderHex();
    }

    private void HorizontalScrollBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _horizontalOffset = e.NewValue;
        RenderHex();
    }

    private void HexCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            _hexFontSize = Math.Clamp(_hexFontSize + (e.Delta > 0 ? 1 : -1), 8, 36);
            RecalculateFontMetrics();
            _visibleRows = Math.Max(1, (int)(HexCanvas.ActualHeight / _lineHeight) + 1);
            UpdateScrollBar();
            UpdateHorizontalScrollBar();
            RenderHex();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Shift)
        {
            var hDelta = e.Delta > 0 ? -40 : 40;
            HorizontalScrollBar.Value = Math.Clamp(HorizontalScrollBar.Value + hDelta, 0, HorizontalScrollBar.Maximum);
            e.Handled = true;
            return;
        }

        // Scroll 3 lines per wheel notch
        var delta = e.Delta > 0 ? -3 : 3;
        var newValue = Math.Max(0, Math.Min(VerticalScrollBar.Maximum, VerticalScrollBar.Value + delta));
        VerticalScrollBar.Value = newValue;
        e.Handled = true;
    }

    private (long Offset, bool IsAscii)? HitTestByte(Point pos)
    {
        if (_viewModel?.ByteBuffer == null || _viewModel.ByteBuffer.Length == 0)
            return null;

        var bytesPerRow = _viewModel.BytesPerRow;
        double x = pos.X + _horizontalOffset;
        int row = Math.Max(0, (int)(pos.Y / _lineHeight));

        double offsetWidth = _charWidth * 10;
        double hexWidth = _charWidth * (bytesPerRow * 3 + 2);
        double asciiStart = offsetWidth + hexWidth + 20;

        int byteInRow;
        bool isAscii = false;

        if (x >= asciiStart)
        {
            byteInRow = (int)((x - asciiStart) / _charWidth);
            isAscii = true;
        }
        else if (x >= offsetWidth)
        {
            double hexAreaX = x - offsetWidth;
            byteInRow = (int)(hexAreaX / (_charWidth * 3));
            int groups = Math.Max(0, byteInRow / 8);
            byteInRow = (int)((hexAreaX - groups * _charWidth) / (_charWidth * 3));
        }
        else
        {
            return null;
        }

        if (byteInRow < 0 || byteInRow >= bytesPerRow)
            return null;

        long offset = (_scrollPosition + row) * bytesPerRow + byteInRow;
        if (offset < 0 || offset >= _viewModel.ByteBuffer.Length)
            return null;

        return (offset, isAscii);
    }

    private void HexCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();

        var hit = HitTestByte(e.GetPosition(HexCanvas));
        if (hit == null) return;

        _focusAsciiColumn = hit.Value.IsAscii;
        if (Keyboard.Modifiers == ModifierKeys.Shift && _selectionAnchorOffset >= 0)
        {
            _selectedOffset = hit.Value.Offset;
        }
        else
        {
            _selectedOffset = hit.Value.Offset;
            _selectionAnchorOffset = hit.Value.Offset;
            _isDraggingSelection = true;
            HexCanvas.CaptureMouse();
        }

        _editingHighNibble = true;
        UpdateDataInspector();
        RenderHex();
        e.Handled = true;
    }

    private void HexCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingSelection) return;
        var hit = HitTestByte(e.GetPosition(HexCanvas));
        if (hit == null || hit.Value.Offset == _selectedOffset) return;

        _selectedOffset = hit.Value.Offset;
        UpdateDataInspector();
        RenderHex();
    }

    private void HexCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingSelection)
        {
            _isDraggingSelection = false;
            HexCanvas.ReleaseMouseCapture();
        }
    }

    private (long Start, long End) GetSelectionRange()
    {
        if (_selectedOffset < 0) return (-1, -1);
        var anchor = _selectionAnchorOffset >= 0 ? _selectionAnchorOffset : _selectedOffset;
        return anchor <= _selectedOffset ? (anchor, _selectedOffset) : (_selectedOffset, anchor);
    }

    private void HexCanvas_KeyDown(object sender, KeyEventArgs e)
    {
        var buffer = _viewModel?.ByteBuffer;
        var isEditorSource = ReferenceEquals(e.OriginalSource, HexCanvas) || ReferenceEquals(e.OriginalSource, this);
        var decision = HexEditorKeyInputPolicy.Decide(
            e.Key,
            Keyboard.Modifiers,
            HexSearchBar.Visibility == Visibility.Visible,
            isEditorSource,
            CanEditSelection,
            _selectedOffset,
            buffer?.Length ?? 0,
            _viewModel?.BytesPerRow ?? 1,
            _visibleRows);

        switch (decision.Action)
        {
            case HexEditorKeyAction.ShowSearch:
                ShowSearch();
                e.Handled = true;
                return;
            case HexEditorKeyAction.ShowGoToOffset:
                ShowGoToOffset();
                e.Handled = true;
                return;
            case HexEditorKeyAction.HideSearch:
                HideSearch();
                e.Handled = true;
                return;
            case HexEditorKeyAction.Undo:
                if (buffer != null && buffer.Undo(out var undoOffset))
                {
                    _selectedOffset = undoOffset;
                    _selectionAnchorOffset = undoOffset;
                    _editingHighNibble = true;
                    EnsureOffsetVisible(undoOffset);
                    UpdateDataInspector();
                    RenderHex();
                }
                e.Handled = true;
                return;
            case HexEditorKeyAction.Redo:
                if (buffer != null && buffer.Redo(out var redoOffset))
                {
                    _selectedOffset = redoOffset;
                    _selectionAnchorOffset = redoOffset;
                    _editingHighNibble = true;
                    EnsureOffsetVisible(redoOffset);
                    UpdateDataInspector();
                    RenderHex();
                }
                e.Handled = true;
                return;
            case HexEditorKeyAction.TogglePane:
                _focusAsciiColumn = !_focusAsciiColumn;
                _editingHighNibble = true;
                UpdateDataInspector();
                RenderHex();
                e.Handled = true;
                return;
            case HexEditorKeyAction.CopyHex:
                CopySelection(asHex: true);
                e.Handled = true;
                return;
            case HexEditorKeyAction.CopyText:
                CopySelection(asHex: false);
                e.Handled = true;
                return;
            case HexEditorKeyAction.EditNibble:
                if (_focusAsciiColumn || buffer == null) return;
                ApplyHexNibble(buffer, decision.Nibble);
                e.Handled = true;
                return;
            case HexEditorKeyAction.MoveSelection:
                _selectedOffset = decision.Offset;
                if (!decision.ExtendSelection)
                    _selectionAnchorOffset = _selectedOffset;
                _editingHighNibble = true;
                EnsureOffsetVisible(_selectedOffset);
                UpdateDataInspector();
                RenderHex();
                e.Handled = true;
                return;
        }
    }

    private void HexCanvas_TextInput(object sender, TextCompositionEventArgs e)
    {
        if (!_focusAsciiColumn || !CanEditSelection || string.IsNullOrEmpty(e.Text))
            return;

        if (!(ReferenceEquals(e.OriginalSource, HexCanvas) || ReferenceEquals(e.OriginalSource, this)))
            return;

        var buffer = _viewModel?.ByteBuffer;
        if (buffer == null) return;

        var ch = e.Text[0];
        if (ch < 0x20 || ch > 0x7E)
            return;

        buffer.SetByte(_selectedOffset, (byte)ch);
        if (_selectedOffset < buffer.Length - 1)
            _selectedOffset++;
        _selectionAnchorOffset = _selectedOffset;
        EnsureOffsetVisible(_selectedOffset);
        UpdateDataInspector();
        RenderHex();
        e.Handled = true;
    }

    private void CopySelection(bool asHex)
    {
        var buffer = _viewModel?.ByteBuffer;
        var (start, end) = GetSelectionRange();
        if (buffer == null || start < 0 || end < start) return;

        var count = (int)Math.Min(MaxCopyBytes, end - start + 1);
        var bytes = buffer.GetBytes(start, count);
        var text = asHex
            ? string.Join(" ", bytes.ToArray().Select(b => b.ToString("X2")))
            : Encoding.UTF8.GetString(bytes);

        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            // Ignore clipboard contention
        }
    }

    private void ApplyHexNibble(VirtualizedByteBuffer buffer, int nibble)
    {
        var currentByte = buffer.GetByte(_selectedOffset);
        if (_editingHighNibble)
        {
            buffer.SetByte(_selectedOffset, (byte)((nibble << 4) | (currentByte & 0x0F)));
            _editingHighNibble = false;
        }
        else
        {
            buffer.SetByte(_selectedOffset, (byte)((currentByte & 0xF0) | nibble));
            _editingHighNibble = true;
            if (_selectedOffset < buffer.Length - 1)
                _selectedOffset++;
        }

        _selectionAnchorOffset = _selectedOffset;
        UpdateDataInspector();
        RenderHex();
    }

    public void ShowGoToOffset()
    {
        HexSearchBar.Visibility = Visibility.Visible;
        HexSearchBar.UpdateLayout();
        HexGotoOffsetBox.Focus();
        HexGotoOffsetBox.SelectAll();
    }

    private void HexGotoOffsetBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideSearch();
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter) return;

        var buffer = _viewModel?.ByteBuffer;
        if (buffer == null || buffer.Length == 0) return;

        var input = HexGotoOffsetBox.Text.Trim();
        long parsed;
        bool ok;
        if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            ok = long.TryParse(input.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out parsed);
        else
            ok = long.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed);

        if (!ok || parsed < 0 || parsed >= buffer.Length)
        {
            HexSearchStatus.Text = $"Offset out of range (0..0x{buffer.Length - 1:X})";
            e.Handled = true;
            return;
        }

        _selectedOffset = parsed;
        _selectionAnchorOffset = parsed;
        _editingHighNibble = true;
        EnsureOffsetVisible(parsed);
        UpdateDataInspector();
        RenderHex();
        HexSearchStatus.Text = $"Jumped to 0x{parsed:X}";
        Focus();
        e.Handled = true;
    }

    private void UpdateDataInspector()
    {
        if (DataInspectorText == null) return;
        var buffer = _viewModel?.ByteBuffer;
        if (buffer == null || _selectedOffset < 0 || _selectedOffset >= buffer.Length)
        {
            DataInspectorText.Text = "Select a byte to inspect values (Tab: Hex/ASCII, Ctrl+G: Offset, Ctrl+C: Copy Hex, Ctrl+Shift+C: Copy Text)";
            return;
        }

        var (selStart, selEnd) = GetSelectionRange();
        var selLen = (int)Math.Min(int.MaxValue, selEnd - selStart + 1);
        var sampleLen = (int)Math.Min(8, buffer.Length - _selectedOffset);
        var sample = buffer.GetBytes(_selectedOffset, sampleLen);
        var modeTag = _focusAsciiColumn ? "[ASCII] " : "[HEX] ";
        DataInspectorText.Text = modeTag + HexDataInspector.Format(_selectedOffset, sample, selLen);
    }

    private void EnsureOffsetVisible(long offset)
    {
        if (_viewModel == null) return;

        var bytesPerRow = _viewModel.BytesPerRow;
        long row = offset / bytesPerRow;

        if (row < _scrollPosition)
        {
            VerticalScrollBar.Value = row;
        }
        else if (row >= _scrollPosition + _visibleRows - 1)
        {
            VerticalScrollBar.Value = row - _visibleRows + 2;
        }
    }

    private void RenderHex()
    {
        if (_viewModel?.ByteBuffer == null)
        {
            using var clearDc = _drawingVisual.RenderOpen();
            return;
        }
        if (HexCanvas.ActualWidth <= 0 || HexCanvas.ActualHeight <= 0) return;

        // Ensure brushes are loaded
        if (_offsetBrush == null) RefreshBrushes();

        var bytesPerRow = _viewModel.BytesPerRow;
        var startOffset = _scrollPosition * bytesPerRow;
        var (selStart, selEnd) = GetSelectionRange();

        // Layout calculations
        double offsetWidth = _charWidth * 10;
        double hexWidth = _charWidth * (bytesPerRow * 3 + 2);
        double asciiStart = offsetWidth + hexWidth + 20;

        var rows = _viewModel.ByteBuffer.GetRows(startOffset, _visibleRows + 1, bytesPerRow);
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        using var dc = _drawingVisual.RenderOpen();
        // Draw background
        dc.DrawRectangle(_backgroundBrush, null, new Rect(0, 0, HexCanvas.ActualWidth, HexCanvas.ActualHeight));

        if (_horizontalOffset > 0)
            dc.PushTransform(new TranslateTransform(-_horizontalOffset, 0));

        double y = 0;
        foreach (var row in rows)
        {
            if (y > HexCanvas.ActualHeight) break;

            // Draw offset
            var offsetText = CreateFormattedText(row.OffsetText + ":", _offsetBrush!, pixelsPerDip);
            dc.DrawText(offsetText, new Point(4, y));

            // Draw hex bytes and ASCII highlights
            double x = offsetWidth;
            for (int i = 0; i < row.Bytes.Length; i++)
            {
                long byteOffset = row.Offset + i;
                var b = row.Bytes[i];

                bool isSelected = selStart >= 0 && byteOffset >= selStart && byteOffset <= selEnd;
                bool isModified = _viewModel?.ByteBuffer?.IsModified(byteOffset) ?? false;
                bool isSearchHit = IsInSearchResult(byteOffset);

                // Hex cell highlight
                if (isSelected)
                {
                    dc.DrawRectangle(_selectionBrush, null, new Rect(x - 1, y, _charWidth * 2 + 2, _lineHeight));
                    // Matching ASCII cell highlight
                    dc.DrawRectangle(_selectionBrush, null, new Rect(asciiStart + i * _charWidth, y, _charWidth, _lineHeight));
                }
                else if (isSearchHit)
                {
                    dc.DrawRectangle(_searchHighlightBrush, null, new Rect(x - 1, y, _charWidth * 2 + 2, _lineHeight));
                }
                else if (isModified)
                {
                    dc.DrawRectangle(_modifiedBrush, null, new Rect(x - 1, y, _charWidth * 2 + 2, _lineHeight));
                }

                var brush = b == 0x00 ? _nullBrush! : _bytesBrush!;
                if (isSelected)
                    brush = _selectedForegroundBrush!;

                var hexByte = CreateFormattedText(b.ToString("X2"), brush, pixelsPerDip);
                dc.DrawText(hexByte, new Point(x, y));

                x += _charWidth * 3;
                if ((i + 1) % 8 == 0)
                    x += _charWidth;
            }

            // Draw ASCII row
            var asciiText = CreateFormattedText(row.AsciiText, _asciiBrush!, pixelsPerDip);
            dc.DrawText(asciiText, new Point(asciiStart, y));

            y += _lineHeight;
        }

        if (_horizontalOffset > 0)
            dc.Pop();
    }

    private FormattedText CreateFormattedText(string text, Brush foreground, double pixelsPerDip)
    {
        return new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            _typeface,
            _hexFontSize,
            foreground,
            pixelsPerDip);
    }

    private Brush FindBrush(string resourceKey)
    {
        var resource = TryFindResource(resourceKey);
        return resource as Brush ?? Brushes.Transparent;
    }

    public void OnThemeChanged()
    {
        RefreshBrushes();
        RenderHex();
    }

    // --- Hex Search ---
    private List<long> _searchResults = new();
    private int _searchResultIndex = -1;
    private int _searchPatternLength = 0;
    private bool _searchResultsTruncated;

    private bool IsInSearchResult(long offset)
    {
        if (_searchResults.Count == 0 || _searchPatternLength == 0) return false;
        foreach (var start in _searchResults)
        {
            if (offset >= start && offset < start + _searchPatternLength)
                return true;
            if (start > offset) break; // sorted, no need to continue
        }
        return false;
    }

    public void ShowSearch()
    {
        HexSearchBar.Visibility = Visibility.Visible;
        HexSearchBox.TextChanged -= HexSearchBox_TextChanged;
        HexSearchBox.TextChanged += HexSearchBox_TextChanged;
        UpdateSearchModeIndicator();

        // Make the search bar exist in the visual tree so Focus() can succeed.
        HexSearchBar.UpdateLayout();

        // Focus is surprisingly fragile with a TextBox inside a toggled-visible
        // Border that's a sibling of the element that currently has keyboard
        // focus. Attempt focus synchronously AND at multiple dispatcher
        // priorities — whichever attempt runs after layout/input settles wins.
        void FocusSearchBox()
        {
            HexSearchBox.Focus();
            Keyboard.Focus(HexSearchBox);
            FocusManager.SetFocusedElement(this, HexSearchBox);
            if (!string.IsNullOrEmpty(HexSearchBox.Text))
                HexSearchBox.SelectAll();
        }

        FocusSearchBox();
        Dispatcher.BeginInvoke((Action)FocusSearchBox, System.Windows.Threading.DispatcherPriority.Input);
        Dispatcher.BeginInvoke((Action)FocusSearchBox, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    public void HideSearch()
    {
        CancelSearch();
        HexSearchBar.Visibility = Visibility.Collapsed;
        HexSearchBox.TextChanged -= HexSearchBox_TextChanged;
        ClearSearchResults();
        HexSearchStatus.Text = "";
        RenderHex();
    }

    private void HexSearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        CancelSearch();
        ClearSearchResults();
        _lastSearchQuery = "";
        HexSearchStatus.Text = "";
        UpdateSearchModeIndicator();
        RenderHex();
    }

    private void UpdateSearchModeIndicator()
    {
        var text = HexSearchBox.Text.Trim();
        if (text.StartsWith('"') && text.EndsWith('"') && text.Length >= 2)
            SearchModeText.Text = "TEXT";
        else
            SearchModeText.Text = "HEX";
    }

    private async void HexSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers == ModifierKeys.Shift)
                await SearchPreviousAsync();
            else
                await SearchNextAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            HideSearch();
            e.Handled = true;
        }
    }

    private async void HexSearchNext_Click(object sender, RoutedEventArgs e) => await SearchNextAsync();
    private async void HexSearchPrev_Click(object sender, RoutedEventArgs e) => await SearchPreviousAsync();
    private void HexSearchClose_Click(object sender, RoutedEventArgs e) => HideSearch();

    private byte[]? ParseSearchQuery(string query)
    {
        return HexSearchQueryParser.Parse(query);
    }

    private async Task<bool> PerformSearchAsync()
    {
        CancelSearch();
        ClearSearchResults();

        var query = HexSearchBox.Text;
        var pattern = ParseSearchQuery(query);
        if (pattern == null || pattern.Length == 0 || _viewModel?.ByteBuffer == null)
        {
            HexSearchStatus.Text = "No results";
            return false;
        }

        var searchCts = new CancellationTokenSource();
        _searchCts = searchCts;
        _lastSearchQuery = query;
        _searchPatternLength = pattern.Length;
        var buffer = _viewModel.ByteBuffer;
        HexSearchStatus.Text = "Searching…";
        try
        {
            var result = await buffer.SearchAsync(
                pattern,
                VirtualizedByteBuffer.DefaultSearchResultLimit,
                progress: null,
                searchCts.Token);
            if (!ReferenceEquals(_searchCts, searchCts) ||
                !string.Equals(HexSearchBox.Text, query, StringComparison.Ordinal))
                return false;

            _searchResults = result.Results.ToList();
            _searchResultsTruncated = result.IsTruncated;
            HexSearchStatus.Text = _searchResults.Count > 0
                ? _searchResultsTruncated
                    ? $"{_searchResults.Count:N0} matches (result limit reached)"
                    : $"{_searchResults.Count:N0} match(es)"
                : "No results";
            RenderHex();
            return _searchResults.Count > 0;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            HexSearchStatus.Text = "Search unavailable";
            return false;
        }
        catch (IOException)
        {
            HexSearchStatus.Text = "Search unavailable";
            return false;
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _searchCts, null, searchCts), searchCts))
                searchCts.Dispose();
        }
    }

    private async Task SearchNextAsync()
    {
        if (_searchResults.Count == 0 || HexSearchBox.Text != _lastSearchQuery)
        {
            if (!await PerformSearchAsync())
                return;
        }

        if (_searchResults.Count == 0) return;

        _searchResultIndex = (_searchResultIndex + 1) % _searchResults.Count;
        NavigateToResult();
    }

    private async Task SearchPreviousAsync()
    {
        if (_searchResults.Count == 0 || HexSearchBox.Text != _lastSearchQuery)
        {
            if (!await PerformSearchAsync())
                return;
        }

        if (_searchResults.Count == 0) return;

        _searchResultIndex--;
        if (_searchResultIndex < 0) _searchResultIndex = _searchResults.Count - 1;
        NavigateToResult();
    }

    private string _lastSearchQuery = "";

    private void NavigateToResult()
    {
        if (_searchResultIndex < 0 || _searchResultIndex >= _searchResults.Count) return;

        _selectedOffset = _searchResults[_searchResultIndex];
        _selectionAnchorOffset = _selectedOffset;
        EnsureOffsetVisible(_selectedOffset);
        UpdateDataInspector();
        HexSearchStatus.Text = _searchResultsTruncated
            ? $"{_searchResultIndex + 1} of {_searchResults.Count:N0} (truncated)"
            : $"{_searchResultIndex + 1} of {_searchResults.Count:N0}";
        RenderHex();
    }

    private void ClearSearchResults()
    {
        _searchResults.Clear();
        _searchResultIndex = -1;
        _searchPatternLength = 0;
        _searchResultsTruncated = false;
    }

    private void CancelSearch()
    {
        var searchCts = Interlocked.Exchange(ref _searchCts, null);
        searchCts?.Cancel();
        searchCts?.Dispose();
    }

    private void SubscribeToByteBuffer(VirtualizedByteBuffer? byteBuffer)
    {
        if (ReferenceEquals(_subscribedByteBuffer, byteBuffer))
            return;

        if (_subscribedByteBuffer != null)
            _subscribedByteBuffer.ModificationsChanged -= OnByteBufferModificationsChanged;

        _subscribedByteBuffer = byteBuffer;
        if (_subscribedByteBuffer != null)
            _subscribedByteBuffer.ModificationsChanged += OnByteBufferModificationsChanged;
    }

    private void OnByteBufferModificationsChanged(object? sender, EventArgs e)
    {
        CancelSearch();
        ClearSearchResults();
        _lastSearchQuery = "";
        HexSearchStatus.Text = "";
        RenderHex();
    }
}

// Helper class to host DrawingVisual in Canvas
public class VisualHost : FrameworkElement
{
    private readonly Visual _visual;

    public VisualHost(Visual visual)
    {
        _visual = visual;
        AddVisualChild(visual);
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index)
    {
        return _visual;
    }
}
