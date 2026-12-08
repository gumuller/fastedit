using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FastEdit.Infrastructure;
using FastEdit.Core.LargeFile;
using FastEdit.Models;
using FastEdit.Services.Interfaces;
using FastEdit.ViewModels;

namespace FastEdit.Views.Controls;

/// <summary>
/// Viewer control for multi-GB files backed by LargeFileDocument.
/// Uses custom rendering on a DrawingVisual to avoid ListView virtualization limits.
/// </summary>
public partial class LargeFileViewer : UserControl
{
    private LargeFileDocument? _doc;
    private RenderCanvas? _canvas;
    private readonly LargeFileViewerViewport _viewport = new();
    private double _lineHeight = 16;
    private double _charWidth = 8;
    private double _gutterWidth = 48;
    private int _horizontalOffsetChars;
    private int _maxObservedLineLength = 120;
    private List<LargeFileDocument.SearchMatch>? _searchMatches;
    private int _currentMatchIndex = -1;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _filterNavCts;
    private EditorTabViewModel? _currentViewModel;
    private EditorTabViewModel? _pendingRestoreViewModel;
    private int _stateRestoreVersion;
    private readonly Dictionary<string, (Brush Bg, Brush Fg)> _filterBrushCache = new(StringComparer.OrdinalIgnoreCase);

    // Selection state (logical 1-based line + 0-based character column)
    private (long Line, int Col)? _selectionAnchor;
    private (long Line, int Col)? _selectionEnd;
    private bool _isSelecting;
    private const int MaxCopyLines = 5000;

    public static readonly DependencyProperty FilterServiceProperty =
        DependencyProperty.Register(
            nameof(FilterService),
            typeof(ILineFilterService),
            typeof(LargeFileViewer),
            new PropertyMetadata(null, OnFilterServicePropertyChanged));

    private ILineFilterService? _subscribedFilterService;
    private bool _reportedMissingFilterService;

    // Filter support
    private IReadOnlyList<LineFilter>? _filters;
    private CancellationTokenSource? _filterScanCts;
    private bool _filterResultsTruncated;

    public LargeFileViewer()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public ILineFilterService? FilterService
    {
        get => (ILineFilterService?)GetValue(FilterServiceProperty);
        set => SetValue(FilterServiceProperty, value);
    }

    public void ShowFindBar(bool focusSearch)
    {
        ToggleFindBar(true);
        if (focusSearch)
        {
            FindBox.Focus();
            FindBox.SelectAll();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            ToggleFindBar(true);
            FindBox.Focus();
            FindBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && FindBar.Visibility == Visibility.Visible)
        {
            ToggleFindBar(false);
            e.Handled = true;
        }
        else if (e.Key == Key.G && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            ToggleFindBar(true);
            GotoBox.Focus();
            GotoBox.SelectAll();
            e.Handled = true;
        }
        else if (e.OriginalSource is TextBox)
        {
            return;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CopySelectionToClipboard();
            e.Handled = true;
        }
        else if ((e.Key == Key.OemPlus || e.Key == Key.Add) && Keyboard.Modifiers == ModifierKeys.Control)
        {
            AdjustZoom(1);
            e.Handled = true;
        }
        else if ((e.Key == Key.OemMinus || e.Key == Key.Subtract) && Keyboard.Modifiers == ModifierKeys.Control)
        {
            AdjustZoom(-1);
            e.Handled = true;
        }
        else if ((e.Key == Key.D0 || e.Key == Key.NumPad0) && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SetZoom(13);
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            ScrollHorizontalBy(-4);
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            ScrollHorizontalBy(4);
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            ScrollBy(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            ScrollBy(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.PageDown)
        {
            ScrollBy(_viewport.VisibleLineCount);
            e.Handled = true;
        }
        else if (e.Key == Key.PageUp)
        {
            ScrollBy(-_viewport.VisibleLineCount);
            e.Handled = true;
        }
        else if (e.Key == Key.Home)
        {
            _viewport.MoveToStart();
            UpdateScrollBar();
            Render();
            e.Handled = true;
        }
        else if (e.Key == Key.End)
        {
            _viewport.MoveToEnd();
            UpdateScrollBar();
            Render();
            e.Handled = true;
        }
    }

    private void ToggleFindBar(bool show)
    {
        FindBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) Focus();
    }

    private void CloseFindBar_Click(object sender, RoutedEventArgs e) => ToggleFindBar(false);

    private (int column, int length)? GetCurrentSearchMatchForLine(long lineNumber, string line)
    {
        if (_searchMatches == null ||
            _currentMatchIndex < 0 ||
            _currentMatchIndex >= _searchMatches.Count ||
            string.IsNullOrEmpty(FindBox.Text))
            return null;

        var match = _searchMatches[_currentMatchIndex];
        if (match.LineNumber != lineNumber)
            return null;

        var column = Math.Min(Math.Max(0, match.ColumnInLine), line.Length);
        var length = Math.Min(FindBox.Text.Length, line.Length - column);
        return length > 0 ? (column, length) : null;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_canvas == null)
        {
            _canvas = new RenderCanvas(this);
            RenderHost.Child = _canvas;
        }

        SubscribeToFilterService();

        UpdateMetrics();
        ScheduleStateRestore(_currentViewModel);
        Render();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CaptureStateToViewModel();
        _stateRestoreVersion++;
        _pendingRestoreViewModel = null;
        UnsubscribeFromFilterService();
        CancelFilterScan();
        CancelFilterNavigation();
        CancelSearch();
    }

    private static void OnFilterServicePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var viewer = (LargeFileViewer)d;
        viewer.UnsubscribeFromFilterService();
        viewer.SubscribeToFilterService();
    }

    private void SubscribeToFilterService()
    {
        if (_subscribedFilterService != null)
            return;

        if (FilterService == null)
        {
            if (!_reportedMissingFilterService)
            {
                Trace.TraceWarning("LargeFileViewer loaded without an ILineFilterService; line filters are unavailable.");
                _reportedMissingFilterService = true;
            }
            return;
        }

        _subscribedFilterService = FilterService;
        _subscribedFilterService.FiltersChanged += OnFilterServiceFiltersChanged;
        ApplyFilterServiceState();
    }

    private void UnsubscribeFromFilterService()
    {
        if (_subscribedFilterService == null)
            return;

        _subscribedFilterService.FiltersChanged -= OnFilterServiceFiltersChanged;
        _subscribedFilterService = null;
    }

    private void OnFilterServiceFiltersChanged()
    {
        Dispatcher.Invoke(() =>
        {
            ApplyFilterServiceState();
        });
    }

    private void ApplyFilterServiceState()
    {
        if (_subscribedFilterService == null) return;

        _filters = _subscribedFilterService.Filters.ToList();
        var activeFilters = LargeFileFilterPolicy.GetActiveFilters(_filters);

        if (_subscribedFilterService.ShowOnlyFilteredLines && activeFilters.Count > 0)
        {
            _ = ShowOnlyFilteredAsync(activeFilters);
        }
        else
        {
            ClearShowOnly();
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        CaptureStateToViewModel();
        _stateRestoreVersion++;
        _pendingRestoreViewModel = null;
        _currentViewModel = e.NewValue as EditorTabViewModel;
        SetDocument(_currentViewModel?.LargeFileDoc);
        ScheduleStateRestore(_currentViewModel);
    }

    internal void CaptureStateToViewModel()
    {
        if (_currentViewModel?.Mode == FileOpenMode.LargeText &&
            !ReferenceEquals(_pendingRestoreViewModel, _currentViewModel))
            _currentViewModel.LargeFileTopLine = _viewport.TopLine;
    }

    private void ScheduleStateRestore(EditorTabViewModel? viewModel)
    {
        if (viewModel?.Mode != FileOpenMode.LargeText)
            return;

        var topLine = viewModel.LargeFileTopLine;
        var restoreVersion = ++_stateRestoreVersion;
        _pendingRestoreViewModel = viewModel;
        _ = Dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (restoreVersion != _stateRestoreVersion ||
                    !ReferenceEquals(_currentViewModel, viewModel) ||
                    !ReferenceEquals(DataContext, viewModel))
                {
                    return;
                }

                _viewport.SetTopLine(Math.Max(1, topLine));
                if (ReferenceEquals(_pendingRestoreViewModel, viewModel))
                    _pendingRestoreViewModel = null;
                UpdateScrollBar();
                Render();
            }),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SetDocument(LargeFileDocument? document)
    {
        if (ReferenceEquals(_doc, document))
            return;

        CancelSearch();
        CancelFilterScan();
        CancelFilterNavigation();
        _doc = document;
        _searchMatches = null;
        _currentMatchIndex = -1;
        _filterResultsTruncated = false;
        _selectionAnchor = null;
        _selectionEnd = null;
        _horizontalOffsetChars = 0;
        _maxObservedLineLength = 120;
        _viewport.Configure(_doc?.TotalLines ?? 0, _viewport.VisibleLineCount);
        _viewport.SetTopLine(1);
        _viewport.ClearShowOnly();
        UpdateScrollBar();
        UpdateHorizontalScrollBar();
        UpdateFooter();
        Render();
    }

    private void UpdateMetrics()
    {
        var typeface = new Typeface(FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var ft = new FormattedText("Mg", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        _lineHeight = Math.Ceiling(ft.Height);
        var charFt = new FormattedText("M", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        _charWidth = Math.Max(4, charFt.WidthIncludingTrailingWhitespace);
        var visibleLines = Math.Max(1, (int)(RenderHost.ActualHeight / _lineHeight));
        _viewport.Configure(_doc?.TotalLines ?? 0, visibleLines);
        UpdateHorizontalScrollBar();
    }

    private void AdjustZoom(double delta) => SetZoom(FontSize + delta);

    private void SetZoom(double size)
    {
        FontSize = Math.Clamp(size, 8, 48);
        UpdateMetrics();
        UpdateScrollBar();
        Render();
    }

    private void UpdateHorizontalScrollBar()
    {
        var textAreaWidth = Math.Max(1, RenderHost.ActualWidth - _gutterWidth - 12);
        var visibleCols = Math.Max(10, (int)(textAreaWidth / _charWidth));
        var maxOffset = Math.Max(0, _maxObservedLineLength - visibleCols + 4);
        HScroll.Minimum = 0;
        HScroll.Maximum = maxOffset;
        HScroll.ViewportSize = visibleCols;
        HScroll.LargeChange = Math.Max(4, visibleCols / 2);
        _horizontalOffsetChars = Math.Clamp(_horizontalOffsetChars, 0, maxOffset);
        HScroll.Value = _horizontalOffsetChars;
    }

    private void HScroll_Scroll(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e)
    {
        _horizontalOffsetChars = Math.Max(0, (int)Math.Round(e.NewValue));
        Render();
    }

    private void ScrollHorizontalBy(int deltaChars)
    {
        _horizontalOffsetChars = Math.Clamp(_horizontalOffsetChars + deltaChars, 0, (int)HScroll.Maximum);
        HScroll.Value = _horizontalOffsetChars;
        Render();
    }

    private void UpdateScrollBar()
    {
        if (_doc == null)
        {
            VScroll.Minimum = 0;
            VScroll.Maximum = 0;
            VScroll.ViewportSize = 1;
            VScroll.LargeChange = 1;
            VScroll.Value = 0;
            return;
        }

        VScroll.Minimum = 1;
        VScroll.Maximum = _viewport.MaxTopLine;
        VScroll.ViewportSize = _viewport.VisibleLineCount;
        VScroll.LargeChange = Math.Max(1, _viewport.VisibleLineCount - 1);
        VScroll.Value = _viewport.TopLine;
    }

    private long EffectiveLineCount() => _viewport.EffectiveLineCount;

    private long ResolvePhysicalLine(long logicalIndex1Based) =>
        _viewport.ResolvePhysicalLine(logicalIndex1Based);

    private void UpdateFooter()
    {
        if (_doc == null) { FooterText.Text = ""; return; }
        string mode = _viewport.IsFiltered
            ? _filterResultsTruncated
                ? $"Filtered: {_viewport.FilteredLineCount:N0} matches (truncated at {LargeFileFilterPolicy.MaxShowOnlyLineResults:N0}) / "
                : $"Filtered: {_viewport.FilteredLineCount:N0} / "
            : "";
        FooterText.Text = $"{mode}{_doc.TotalLines:N0} lines • {ByteSizeFormatter.Format(_doc.FileSize)} • {_doc.EncodingDisplayName} • Read-only (large file viewer)";
    }

    internal void Render()
    {
        _canvas?.InvalidateVisual();
    }

    private void RenderHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateMetrics();
        UpdateScrollBar();
        Render();
    }

    private void RenderHost_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            AdjustZoom(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Shift)
        {
            ScrollHorizontalBy(e.Delta > 0 ? -8 : 8);
            e.Handled = true;
            return;
        }

        int delta = -e.Delta / 120 * 3;
        ScrollBy(delta);
        e.Handled = true;
    }

    private void RenderHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        RenderHost.Focus();
        if (_doc == null) return;

        var hit = HitTestPosition(e.GetPosition(RenderHost));
        if (hit == null) return;

        if (e.ClickCount == 3)
        {
            var lineText = GetLogicalLineText(hit.Value.Line);
            _selectionAnchor = (hit.Value.Line, 0);
            _selectionEnd = (hit.Value.Line, lineText.Length);
            _isSelecting = false;
        }
        else if (e.ClickCount == 2)
        {
            var lineText = GetLogicalLineText(hit.Value.Line);
            var (startCol, endCol) = FindWordBounds(lineText, hit.Value.Col);
            _selectionAnchor = (hit.Value.Line, startCol);
            _selectionEnd = (hit.Value.Line, endCol);
            _isSelecting = false;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Shift && _selectionAnchor != null)
        {
            _selectionEnd = hit.Value;
        }
        else
        {
            _selectionAnchor = hit.Value;
            _selectionEnd = hit.Value;
            _isSelecting = true;
            RenderHost.CaptureMouse();
        }

        Render();
    }

    private void RenderHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isSelecting || _doc == null) return;
        var hit = HitTestPosition(e.GetPosition(RenderHost));
        if (hit == null) return;
        _selectionEnd = hit.Value;
        Render();
    }

    private void RenderHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isSelecting)
        {
            _isSelecting = false;
            RenderHost.ReleaseMouseCapture();
        }
    }

    private (long Line, int Col)? HitTestPosition(Point p)
    {
        if (_doc == null || _lineHeight <= 0) return null;
        var totalEff = EffectiveLineCount();
        if (totalEff <= 0) return null;

        var rowOffset = Math.Max(0, (int)(p.Y / _lineHeight));
        var logicalLine = Math.Clamp(_viewport.TopLine + rowOffset, 1, totalEff);
        var lineText = GetLogicalLineText(logicalLine);
        var relX = p.X - (_gutterWidth + 6);
        var col = relX <= 0
            ? _horizontalOffsetChars
            : _horizontalOffsetChars + (int)Math.Round(relX / _charWidth);
        col = Math.Clamp(col, 0, lineText.Length);
        return (logicalLine, col);
    }

    private string GetLogicalLineText(long logicalLine)
    {
        if (_doc == null) return string.Empty;
        var physical = ResolvePhysicalLine(logicalLine);
        return physical > 0 ? _doc.GetLine(physical) : string.Empty;
    }

    private static (int Start, int End) FindWordBounds(string text, int col)
    {
        if (string.IsNullOrEmpty(text)) return (0, 0);
        var pos = Math.Clamp(col, 0, text.Length - 1);
        static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
        if (!IsWord(text[pos])) return (pos, Math.Min(text.Length, pos + 1));

        int start = pos, end = pos + 1;
        while (start > 0 && IsWord(text[start - 1])) start--;
        while (end < text.Length && IsWord(text[end])) end++;
        return (start, end);
    }

    private ((long Line, int Col) Start, (long Line, int Col) End)? GetNormalizedSelection()
    {
        if (_selectionAnchor == null || _selectionEnd == null) return null;
        var a = _selectionAnchor.Value;
        var b = _selectionEnd.Value;
        if (a == b) return null;
        if (a.Line < b.Line || (a.Line == b.Line && a.Col <= b.Col))
            return (a, b);
        return (b, a);
    }

    public string GetSelectedText()
    {
        var selection = GetNormalizedSelection();
        if (selection == null || _doc == null) return string.Empty;

        var (start, end) = selection.Value;
        if (start.Line == end.Line)
        {
            var text = GetLogicalLineText(start.Line);
            var s = Math.Clamp(start.Col, 0, text.Length);
            var e = Math.Clamp(end.Col, s, text.Length);
            return text.Substring(s, e - s);
        }

        var sb = new System.Text.StringBuilder();
        var maxLine = Math.Min(end.Line, start.Line + MaxCopyLines - 1);
        for (var line = start.Line; line <= maxLine; line++)
        {
            var text = GetLogicalLineText(line);
            if (line == start.Line)
                sb.Append(text.AsSpan(Math.Clamp(start.Col, 0, text.Length)));
            else if (line == end.Line)
                sb.Append(text.AsSpan(0, Math.Clamp(end.Col, 0, text.Length)));
            else
                sb.Append(text);

            if (line < maxLine)
                sb.AppendLine();
        }
        return sb.ToString();
    }

    private void CopySelectionToClipboard()
    {
        var text = GetSelectedText();
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Clipboard copy failed in LargeFileViewer: {0}", ex.Message);
        }
    }

    private void VScroll_Scroll(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e)
    {
        _viewport.SetTopLine((long)Math.Round(e.NewValue));
        UpdateScrollBar();
        Render();
    }

    private void ScrollBy(int deltaLines)
    {
        _viewport.ScrollBy(deltaLines);
        UpdateScrollBar();
        Render();
    }

    private void GotoBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && long.TryParse(GotoBox.Text, out var line))
        {
            GoToLine(line);
            e.Handled = true;
        }
    }

    public void GoToLine(long lineNumber)
    {
        if (_doc == null) return;
        _viewport.GoToPhysicalLine(lineNumber);
        UpdateScrollBar();
        Render();
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        InvalidateSearchResults();
    }

    private void SearchOption_Changed(object sender, RoutedEventArgs e)
    {
        InvalidateSearchResults();
    }

    private void InvalidateSearchResults()
    {
        CancelSearch();
        _searchMatches = null;
        _currentMatchIndex = -1;
        FindStatusText.Text = "";
        Render();
    }

    private async void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (_searchMatches == null || _searchMatches.Count == 0)
                await RunSearchAsync();
            if (_searchMatches != null && _searchMatches.Count > 0)
            {
                if (shift) FindPrev_Click(sender, e); else FindNext_Click(sender, e);
            }
            e.Handled = true;
        }
    }

    private async Task RunSearchAsync()
    {
        if (_doc == null || string.IsNullOrEmpty(FindBox.Text)) return;
        CancelSearch();
        var searchCts = new CancellationTokenSource();
        _searchCts = searchCts;
        FindStatusText.Text = "Searching… 0%";
        var progress = new Progress<double>(p =>
        {
            if (ReferenceEquals(_searchCts, searchCts))
                FindStatusText.Text = $"Searching… {p * 100:0}%";
        });
        try
        {
            var useRegex = RegexBox?.IsChecked == true;
            var caseSensitive = CaseSensitiveBox.IsChecked == true;
            var matches = useRegex
                ? await _doc.SearchRegexAsync(
                    FindBox.Text,
                    caseSensitive,
                    maxResults: 100_000,
                    onProgress: progress,
                    ct: searchCts.Token)
                : await _doc.SearchAsync(
                    FindBox.Text,
                    caseSensitive,
                    maxResults: 100_000,
                    onProgress: progress,
                    ct: searchCts.Token);
            if (!ReferenceEquals(_searchCts, searchCts))
                return;

            _searchMatches = matches;
            _currentMatchIndex = -1;
            FindStatusText.Text = $"{_searchMatches.Count:N0} matches";
        }
        catch (ArgumentException ex)
        {
            if (ReferenceEquals(_searchCts, searchCts))
                FindStatusText.Text = $"Invalid regex: {ex.Message}";
        }
        catch (OperationCanceledException) when (searchCts.IsCancellationRequested)
        {
            if (ReferenceEquals(_searchCts, searchCts))
                FindStatusText.Text = "";
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _searchCts, null, searchCts), searchCts))
                searchCts.Dispose();
        }
    }

    private async void FindNext_Click(object sender, RoutedEventArgs e)
    {
        if (_searchMatches == null) await RunSearchAsync();
        if (_searchMatches == null || _searchMatches.Count == 0) return;
        _currentMatchIndex = (_currentMatchIndex + 1) % _searchMatches.Count;
        GoToLine(_searchMatches[_currentMatchIndex].LineNumber);
        FindStatusText.Text = $"{_currentMatchIndex + 1} of {_searchMatches.Count:N0}";
    }

    private async void FindPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_searchMatches == null) await RunSearchAsync();
        if (_searchMatches == null || _searchMatches.Count == 0) return;
        _currentMatchIndex = (_currentMatchIndex - 1 + _searchMatches.Count) % _searchMatches.Count;
        GoToLine(_searchMatches[_currentMatchIndex].LineNumber);
        FindStatusText.Text = $"{_currentMatchIndex + 1} of {_searchMatches.Count:N0}";
    }

    public void NavigateToNextFilterMatch()
    {
        NavigateFilterMatch(forward: true);
    }

    public void NavigateToPreviousFilterMatch()
    {
        NavigateFilterMatch(forward: false);
    }

    private async void NavigateFilterMatch(bool forward)
    {
        if (_doc == null || _filters == null) return;
        var activeFilters = LargeFileFilterPolicy.GetActiveFilters(_filters);
        if (!LargeFileFilterPolicy.HasNavigationFilter(activeFilters)) return;

        var currentLine = _viewport.IsFiltered
            ? Math.Max(1, ResolvePhysicalLine(_viewport.TopLine))
            : _viewport.TopLine;

        if (_viewport.FilteredPhysicalLines != null)
        {
            if (LargeFileFilterPolicy.TryFindAdjacentMatch(
                    _viewport.FilteredPhysicalLines, currentLine, forward, out var cachedTarget))
            {
                GoToLine(cachedTarget);
            }
            return;
        }

        CancelFilterNavigation();
        var navCts = new CancellationTokenSource();
        _filterNavCts = navCts;
        var doc = _doc;
        var totalLines = doc.TotalLines;

        try
        {
            var targetLine = await Task.Run(() =>
            {
                var step = forward ? 1 : -1;
                for (var pass = 0; pass < 2; pass++)
                {
                    var from = pass == 0 ? currentLine + step : forward ? 1 : totalLines;
                    var to = pass == 0 ? forward ? totalLines : 1 : currentLine;
                    for (var ln = from; forward ? ln <= to : ln >= to; ln += step)
                    {
                        navCts.Token.ThrowIfCancellationRequested();
                        if (LargeFileFilterPolicy.MatchesNavigationFilter(doc.GetLine(ln), activeFilters))
                            return ln;
                    }
                }
                return 0L;
            }, navCts.Token);

            if (targetLine > 0 && ReferenceEquals(_filterNavCts, navCts))
                GoToLine(targetLine);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _filterNavCts, null, navCts), navCts))
                navCts.Dispose();
        }
    }

    private void CancelFilterNavigation()
    {
        var navCts = Interlocked.Exchange(ref _filterNavCts, null);
        navCts?.Cancel();
        navCts?.Dispose();
    }

    // Filter integration --------------------------------------------------
    public void ApplyFilters(IReadOnlyList<LineFilter>? filters)
    {
        _filters = filters;
        Render();
    }

    public async Task ShowOnlyFilteredAsync(IReadOnlyList<LineFilter> filters, IProgress<double>? progress = null)
    {
        if (_doc == null) return;
        var activeFilters = LargeFileFilterPolicy.GetActiveFilters(filters);
        if (activeFilters.Count == 0) { ClearShowOnly(); return; }

        CancelFilterScan();
        var scanCts = new CancellationTokenSource();
        _filterScanCts = scanCts;
        var ct = scanCts.Token;
        _filters = filters;

        FooterText.Text = "Scanning for filter matches… 0%";
        var footerProgress = new Progress<double>(p =>
        {
            if (!ReferenceEquals(_filterScanCts, scanCts))
                return;

            FooterText.Text = $"Scanning for filter matches… {p * 100:0}%";
            progress?.Report(p);
        });

        try
        {
            var result = await _doc.FindMatchingLinesBoundedAsync(
                predicate: line => LargeFileFilterPolicy.ShouldShowLine(line, activeFilters),
                maxResults: LargeFileFilterPolicy.MaxShowOnlyLineResults,
                onProgress: footerProgress,
                ct: ct);

            if (!ReferenceEquals(_filterScanCts, scanCts))
                return;

            _filterResultsTruncated = result.IsTruncated;
            _viewport.ShowOnly(result.Results);
            UpdateScrollBar();
            UpdateFooter();
            Render();
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_filterScanCts, scanCts))
                UpdateFooter();
        }
        finally
        {
            if (ReferenceEquals(
                    Interlocked.CompareExchange(ref _filterScanCts, null, scanCts),
                    scanCts))
                scanCts.Dispose();
        }
    }

    public void ClearShowOnly()
    {
        CancelFilterScan();
        _filterResultsTruncated = false;
        _viewport.ClearShowOnly();
        UpdateScrollBar();
        UpdateFooter();
        Render();
    }

    private void CancelSearch()
    {
        var searchCts = Interlocked.Exchange(ref _searchCts, null);
        searchCts?.Cancel();
        searchCts?.Dispose();
    }

    private void CancelFilterScan()
    {
        var filterScanCts = Interlocked.Exchange(ref _filterScanCts, null);
        filterScanCts?.Cancel();
        filterScanCts?.Dispose();
    }

    private (Brush bg, Brush fg)? GetFilterBrushesFor(string line)
    {
        var filter = LargeFileFilterPolicy.FirstVisibleLineFilter(line, _filters);
        if (filter == null) return null;

        if (_filterBrushCache.TryGetValue(filter.BackgroundColor, out var cached))
            return cached;

        try
        {
            if (ColorConverter.ConvertFromString(filter.BackgroundColor) is not Color color)
                return null;

            var bg = new SolidColorBrush(color);
            bg.Freeze();
            var pair = ((Brush)bg, ContrastingTextBrush(color));
            _filterBrushCache[filter.BackgroundColor] = pair;
            return pair;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static Brush ContrastingTextBrush(Color bg)
    {
        // WCAG-style relative luminance; pick white text on dark bg and near-black on light bg.
        double r = SRGBtoLinear(bg.R / 255.0);
        double g = SRGBtoLinear(bg.G / 255.0);
        double b = SRGBtoLinear(bg.B / 255.0);
        double L = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        return L > 0.45 ? Brushes.Black : Brushes.White;
    }

    private static double SRGBtoLinear(double c) =>
        c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    private sealed class RenderCanvas : FrameworkElement
    {
        private readonly LargeFileViewer _owner;
        public RenderCanvas(LargeFileViewer owner) { _owner = owner; }

        protected override void OnRender(DrawingContext dc)
        {
            var bg = TryGetBrush("EditorBackgroundBrush", Brushes.White);
            var fg = TryGetBrush("EditorForegroundBrush", Brushes.Black);
            var gutter = TryGetBrush("PanelBackgroundBrush", Brushes.LightGray);
            var gutterFg = TryGetBrush("EditorLineNumbersForegroundBrush", Brushes.Gray);

            dc.DrawRectangle(bg, null, new Rect(0, 0, ActualWidth, ActualHeight));

            if (_owner._doc == null) return;

            var typeface = new Typeface(_owner.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double lineH = _owner._lineHeight;
            long totalEff = _owner.EffectiveLineCount();
            long totalPhys = _owner._doc.TotalLines;

            // Gutter width based on max physical line number
            var maxFt = new FormattedText(totalPhys.ToString(), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, _owner.FontSize, gutterFg, dpi);
            double gutterW = maxFt.Width + 16;
            _owner._gutterWidth = gutterW;

            dc.DrawRectangle(gutter, null, new Rect(0, 0, gutterW, ActualHeight));

            var selection = _owner.GetNormalizedSelection();
            var selectionBrush = TryGetBrush("EditorSelectionBackgroundBrush", new SolidColorBrush(Color.FromArgb(100, 51, 153, 255)));
            var hOffset = _owner._horizontalOffsetChars;
            var maxLenSeen = _owner._maxObservedLineLength;

            int visible = (int)Math.Ceiling(ActualHeight / lineH) + 1;
            for (int i = 0; i < visible; i++)
            {
                long logical = _owner._viewport.TopLine + i;
                if (logical > totalEff) break;
                long physical = _owner.ResolvePhysicalLine(logical);
                if (physical == 0) break;

                string line = _owner._doc.GetLine(physical);
                if (line.Length > maxLenSeen) maxLenSeen = line.Length;
                double y = i * lineH;

                // Filter highlight: contrasting text color
                var brushes = _owner.GetFilterBrushesFor(line);
                Brush textBrush = fg;
                if (brushes != null)
                {
                    dc.DrawRectangle(brushes.Value.bg, null, new Rect(gutterW, y, Math.Max(0, ActualWidth - gutterW), lineH));
                    textBrush = brushes.Value.fg;
                }

                var numFt = new FormattedText(physical.ToString(), CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, _owner.FontSize, gutterFg, dpi);
                dc.DrawText(numFt, new Point(gutterW - numFt.Width - 6, y));

                string displayLine = hOffset < line.Length ? line.Substring(hOffset) : string.Empty;
                var textOrigin = new Point(gutterW + 6, y);

                if (selection != null && logical >= selection.Value.Start.Line && logical <= selection.Value.End.Line)
                {
                    int selStart = logical == selection.Value.Start.Line ? selection.Value.Start.Col : 0;
                    int selEnd = logical == selection.Value.End.Line ? selection.Value.End.Col : line.Length;
                    int visStart = Math.Max(0, selStart - hOffset);
                    int visEnd = Math.Max(visStart, Math.Min(displayLine.Length, selEnd - hOffset));
                    if (visEnd > visStart || (logical < selection.Value.End.Line && selEnd >= hOffset))
                    {
                        double x1 = textOrigin.X + visStart * _owner._charWidth;
                        double width = Math.Max(_owner._charWidth, (visEnd - visStart) * _owner._charWidth);
                        dc.DrawRectangle(selectionBrush, null, new Rect(x1, y, width, lineH));
                    }
                }

                DrawCurrentSearchMatch(dc, line, physical, hOffset, textOrigin, typeface, textBrush, dpi, lineH);
                var textFt = new FormattedText(displayLine, CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, _owner.FontSize, textBrush, dpi);
                dc.DrawText(textFt, textOrigin);
            }

            if (maxLenSeen > _owner._maxObservedLineLength)
            {
                _owner._maxObservedLineLength = maxLenSeen;
                _ = _owner.Dispatcher.BeginInvoke(_owner.UpdateHorizontalScrollBar);
            }
        }

        private void DrawCurrentSearchMatch(
            DrawingContext dc,
            string line,
            long lineNumber,
            int horizontalOffset,
            Point textOrigin,
            Typeface typeface,
            Brush textBrush,
            double dpi,
            double lineHeight)
        {
            var match = _owner.GetCurrentSearchMatchForLine(lineNumber, line);
            if (match == null)
                return;

            var visStart = match.Value.column - horizontalOffset;
            var visEnd = visStart + match.Value.length;
            if (visEnd <= 0)
                return;

            var clampedStart = Math.Max(0, visStart);
            var clampedLen = visEnd - clampedStart;
            var displayLine = horizontalOffset < line.Length ? line.Substring(horizontalOffset) : string.Empty;
            if (clampedStart >= displayLine.Length)
                return;

            clampedLen = Math.Min(clampedLen, displayLine.Length - clampedStart);
            var prefix = clampedStart == 0 ? string.Empty : displayLine.Substring(0, clampedStart);
            var matchText = displayLine.Substring(clampedStart, clampedLen);
            var prefixText = new FormattedText(prefix, CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, _owner.FontSize, textBrush, dpi);
            var matchFormattedText = new FormattedText(matchText, CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, _owner.FontSize, textBrush, dpi);
            var highlightBrush = TryGetBrush("EditorFindHighlightBrush", new SolidColorBrush(Color.FromArgb(120, 255, 200, 0)));
            var x = textOrigin.X + prefixText.WidthIncludingTrailingWhitespace;
            dc.DrawRectangle(highlightBrush, null, new Rect(x, textOrigin.Y, matchFormattedText.WidthIncludingTrailingWhitespace, lineHeight));
        }

        private Brush TryGetBrush(string key, Brush fallback)
        {
            try { return (Brush)(_owner.TryFindResource(key) ?? fallback); } catch { return fallback; }
        }
    }
}
