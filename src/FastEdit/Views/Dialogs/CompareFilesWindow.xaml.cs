using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DiffPlex.DiffBuilder.Model;
using FastEdit.Infrastructure;
using FastEdit.Services;
using FastEdit.Services.Interfaces;
using FastEdit.ViewModels;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using Wpf.Ui.Controls;

namespace FastEdit.Views.Dialogs;

public partial class CompareFilesWindow : FluentWindow
{
    private const long MaxCompareFileSizeBytes = 25L * 1024 * 1024;
    private readonly DiffService _diffService;
    private readonly IFileSystemService _fileSystemService;
    private readonly IFileService _fileService;
    private bool _isSyncingScroll;
    private bool _isUpdatingCombos;

    private string _leftText = string.Empty;
    private string _rightText = string.Empty;
    private string _leftName = "Left";
    private string _rightName = "Right";
    private string? _syntaxLanguage;
    private IReadOnlyList<int> _hunkLines = Array.Empty<int>();
    private int _currentHunkIndex = -1;

    private DiffBackgroundRenderer? _leftRenderer;
    private DiffBackgroundRenderer? _rightRenderer;
    private DiffSubPieceTransformer? _leftSubTransformer;
    private DiffSubPieceTransformer? _rightSubTransformer;

    public CompareFilesWindow(IFileSystemService fileSystemService, IFileService? fileService = null)
    {
        _fileSystemService = fileSystemService ?? throw new ArgumentNullException(nameof(fileSystemService));
        _fileService = fileService ?? new FileService();
        _diffService = new DiffService();

        InitializeComponent();

        // Wire scroll sync once so repeated comparisons never leak duplicate handlers.
        LeftEditor.TextArea.TextView.ScrollOffsetChanged += OnLeftScrollOffsetChanged;
        RightEditor.TextArea.TextView.ScrollOffsetChanged += OnRightScrollOffsetChanged;
    }

    public void ConfigureOpenTabs(IReadOnlyList<EditorTabViewModel> openTabs, EditorTabViewModel? initialLeft = null, EditorTabViewModel? initialRight = null)
    {
        var textTabs = openTabs.Where(t => t.Mode == FileOpenMode.Text).ToList();
        if (textTabs.Count < 2)
            return;

        _isUpdatingCombos = true;
        try
        {
            LeftTabCombo.ItemsSource = textTabs;
            RightTabCombo.ItemsSource = textTabs;
            LeftTabCombo.SelectedItem = initialLeft ?? textTabs[0];
            RightTabCombo.SelectedItem = initialRight ?? textTabs[1];
            OpenTabsComparePanel.Visibility = Visibility.Visible;
        }
        finally
        {
            _isUpdatingCombos = false;
        }
    }

    public async void CompareFiles(string leftPath, string rightPath)
    {
        await CompareFilesAsync(leftPath, rightPath);
    }

    public async Task CompareFilesAsync(string leftPath, string rightPath)
    {
        LeftLabel.Text = leftPath;
        RightLabel.Text = rightPath;

        try
        {
            if (File.Exists(leftPath) && new FileInfo(leftPath).Length > MaxCompareFileSizeBytes)
            {
                DiffStatus.Text = $"Left file exceeds {MaxCompareFileSizeBytes / (1024 * 1024)} MB compare limit.";
                return;
            }
            if (File.Exists(rightPath) && new FileInfo(rightPath).Length > MaxCompareFileSizeBytes)
            {
                DiffStatus.Text = $"Right file exceeds {MaxCompareFileSizeBytes / (1024 * 1024)} MB compare limit.";
                return;
            }

            string leftText;
            string rightText;
            if (File.Exists(leftPath) && File.Exists(rightPath))
            {
                var leftRead = await _fileService.ReadFileWithEncodingAsync(leftPath);
                var rightRead = await _fileService.ReadFileWithEncodingAsync(rightPath);
                leftText = leftRead.Content;
                rightText = rightRead.Content;
            }
            else
            {
                leftText = _fileSystemService.ReadAllText(leftPath);
                rightText = _fileSystemService.ReadAllText(rightPath);
            }

            var lang = SyntaxLanguageResolver.Resolve(leftPath);
            if (string.IsNullOrEmpty(lang))
                lang = SyntaxLanguageResolver.Resolve(rightPath);

            CompareTexts(leftText, rightText, Path.GetFileName(leftPath), Path.GetFileName(rightPath), lang);
        }
        catch (Exception ex)
        {
            DiffStatus.Text = $"Error reading files: {ex.Message}";
        }
    }

    public void CompareTexts(
        string leftText,
        string rightText,
        string leftName = "Left",
        string rightName = "Right",
        string? syntaxLanguage = null)
    {
        _leftText = leftText;
        _rightText = rightText;
        _leftName = leftName;
        _rightName = rightName;
        _syntaxLanguage = syntaxLanguage;

        RecomputeDiff();
    }

    private void RecomputeDiff()
    {
        LeftLabel.Text = _leftName;
        RightLabel.Text = _rightName;

        var ignoreWhitespace = IgnoreWhitespaceCheck?.IsChecked == true;
        var result = _diffService.ComputeDiff(_leftText, _rightText, ignoreWhitespace);

        LeftEditor.Document = new TextDocument(result.LeftText);
        RightEditor.Document = new TextDocument(result.RightText);

        var highlighting = ResolveHighlighting(_syntaxLanguage);
        LeftEditor.SyntaxHighlighting = highlighting;
        RightEditor.SyntaxHighlighting = highlighting;

        // Replace previous renderers/transformers cleanly (avoid duplicates across recomputes)
        if (_leftRenderer != null) LeftEditor.TextArea.TextView.BackgroundRenderers.Remove(_leftRenderer);
        if (_rightRenderer != null) RightEditor.TextArea.TextView.BackgroundRenderers.Remove(_rightRenderer);
        if (_leftSubTransformer != null) LeftEditor.TextArea.TextView.LineTransformers.Remove(_leftSubTransformer);
        if (_rightSubTransformer != null) RightEditor.TextArea.TextView.LineTransformers.Remove(_rightSubTransformer);

        _leftRenderer = new DiffBackgroundRenderer(result.LeftDiffLines);
        _rightRenderer = new DiffBackgroundRenderer(result.RightDiffLines);
        _leftSubTransformer = new DiffSubPieceTransformer(result.LeftLines);
        _rightSubTransformer = new DiffSubPieceTransformer(result.RightLines);

        LeftEditor.TextArea.TextView.BackgroundRenderers.Add(_leftRenderer);
        RightEditor.TextArea.TextView.BackgroundRenderers.Add(_rightRenderer);
        LeftEditor.TextArea.TextView.LineTransformers.Add(_leftSubTransformer);
        RightEditor.TextArea.TextView.LineTransformers.Add(_rightSubTransformer);

        _hunkLines = result.Hunks;
        _currentHunkIndex = _hunkLines.Count > 0 ? 0 : -1;
        UpdateHunkStatus(result.ChangeCount);

        LeftEditor.ScrollToHome();
        RightEditor.ScrollToHome();
        if (_hunkLines.Count > 0)
            NavigateToHunk(0);
    }

    private static IHighlightingDefinition? ResolveHighlighting(string? syntaxLanguage)
    {
        if (string.IsNullOrEmpty(syntaxLanguage))
            return null;

        var resolvedName = HighlightingDefinitionNameResolver.Resolve(syntaxLanguage);
        return string.IsNullOrEmpty(resolvedName)
            ? null
            : HighlightingManager.Instance.GetDefinition(resolvedName);
    }

    private void UpdateHunkStatus(int changeCount)
    {
        PrevDiffButton.IsEnabled = _hunkLines.Count > 0;
        NextDiffButton.IsEnabled = _hunkLines.Count > 0;
        HunkCounterText.Text = _hunkLines.Count > 0
            ? $"Diff {_currentHunkIndex + 1} of {_hunkLines.Count}"
            : "Identical";
        DiffStatus.Text = _hunkLines.Count > 0
            ? $"{changeCount} changed line(s) across {_hunkLines.Count} difference hunk(s)"
            : "No differences found";
    }

    private void NavigateToHunk(int index)
    {
        if (_hunkLines.Count == 0) return;
        _currentHunkIndex = ((index % _hunkLines.Count) + _hunkLines.Count) % _hunkLines.Count;
        var line = _hunkLines[_currentHunkIndex];
        LeftEditor.ScrollToLine(line);
        RightEditor.ScrollToLine(line);
        HunkCounterText.Text = $"Diff {_currentHunkIndex + 1} of {_hunkLines.Count}";
    }

    private void NextDiff_Click(object sender, RoutedEventArgs e) => NavigateToHunk(_currentHunkIndex + 1);
    private void PrevDiff_Click(object sender, RoutedEventArgs e) => NavigateToHunk(_currentHunkIndex - 1);

    private void IgnoreWhitespace_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
            RecomputeDiff();
    }

    private void TabCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingCombos) return;
        if (LeftTabCombo.SelectedItem is EditorTabViewModel left &&
            RightTabCombo.SelectedItem is EditorTabViewModel right)
        {
            CompareTexts(left.Content, right.Content, left.FileName, right.FileName,
                !string.IsNullOrEmpty(left.SyntaxLanguage) ? left.SyntaxLanguage : right.SyntaxLanguage);
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F7)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                NavigateToHunk(_currentHunkIndex - 1);
            else
                NavigateToHunk(_currentHunkIndex + 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void OnLeftScrollOffsetChanged(object? sender, EventArgs e)
    {
        if (_isSyncingScroll) return;
        _isSyncingScroll = true;
        RightEditor.ScrollToVerticalOffset(LeftEditor.TextArea.TextView.VerticalOffset);
        RightEditor.ScrollToHorizontalOffset(LeftEditor.TextArea.TextView.HorizontalOffset);
        Dispatcher.BeginInvoke(() => _isSyncingScroll = false, DispatcherPriority.Background);
    }

    private void OnRightScrollOffsetChanged(object? sender, EventArgs e)
    {
        if (_isSyncingScroll) return;
        _isSyncingScroll = true;
        LeftEditor.ScrollToVerticalOffset(RightEditor.TextArea.TextView.VerticalOffset);
        LeftEditor.ScrollToHorizontalOffset(RightEditor.TextArea.TextView.HorizontalOffset);
        Dispatcher.BeginInvoke(() => _isSyncingScroll = false, DispatcherPriority.Background);
    }
}

internal sealed class DiffBackgroundRenderer : IBackgroundRenderer
{
    private readonly Dictionary<int, ChangeType> _diffLines;

    private static readonly Brush DeletedBrush;
    private static readonly Brush InsertedBrush;
    private static readonly Brush ModifiedBrush;
    private static readonly Brush ImaginaryBrush;

    static DiffBackgroundRenderer()
    {
        DeletedBrush = new SolidColorBrush(Color.FromArgb(48, 235, 80, 80));
        DeletedBrush.Freeze();
        InsertedBrush = new SolidColorBrush(Color.FromArgb(48, 60, 200, 90));
        InsertedBrush.Freeze();
        ModifiedBrush = new SolidColorBrush(Color.FromArgb(42, 240, 185, 55));
        ModifiedBrush.Freeze();
        ImaginaryBrush = new SolidColorBrush(Color.FromArgb(24, 128, 128, 128));
        ImaginaryBrush.Freeze();
    }

    public DiffBackgroundRenderer(IReadOnlyList<(int LineNum, ChangeType Type)> diffLines)
    {
        _diffLines = diffLines.ToDictionary(d => d.LineNum, d => d.Type);
    }

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        foreach (var line in textView.VisualLines)
        {
            var lineNum = line.FirstDocumentLine.LineNumber;
            if (!_diffLines.TryGetValue(lineNum, out var changeType)) continue;

            var brush = changeType switch
            {
                ChangeType.Deleted => DeletedBrush,
                ChangeType.Inserted => InsertedBrush,
                ChangeType.Modified => ModifiedBrush,
                ChangeType.Imaginary => ImaginaryBrush,
                _ => null
            };

            if (brush == null) continue;

            var y = line.VisualTop - textView.ScrollOffset.Y;
            drawingContext.DrawRectangle(brush, null, new Rect(0, y, textView.ActualWidth, line.Height));
        }
    }
}

internal sealed class DiffSubPieceTransformer : DocumentColorizingTransformer
{
    private readonly Dictionary<int, IReadOnlyList<DiffSubPiece>> _subPiecesByLine;
    private static readonly Brush SubDeletedBrush;
    private static readonly Brush SubInsertedBrush;
    private static readonly Brush SubModifiedBrush;

    static DiffSubPieceTransformer()
    {
        SubDeletedBrush = new SolidColorBrush(Color.FromArgb(95, 235, 70, 70));
        SubDeletedBrush.Freeze();
        SubInsertedBrush = new SolidColorBrush(Color.FromArgb(95, 50, 195, 85));
        SubInsertedBrush.Freeze();
        SubModifiedBrush = new SolidColorBrush(Color.FromArgb(95, 245, 180, 45));
        SubModifiedBrush.Freeze();
    }

    public DiffSubPieceTransformer(IReadOnlyList<DiffLine> lines)
    {
        _subPiecesByLine = lines
            .Where(l => l.SubPieces is { Count: > 0 })
            .ToDictionary(l => l.LineNumber, l => l.SubPieces!);
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (!_subPiecesByLine.TryGetValue(line.LineNumber, out var pieces))
            return;

        foreach (var piece in pieces)
        {
            var start = line.Offset + piece.Offset;
            var end = Math.Min(line.EndOffset, start + piece.Length);
            if (start >= end || start < line.Offset)
                continue;

            var brush = piece.Type switch
            {
                ChangeType.Deleted => SubDeletedBrush,
                ChangeType.Inserted => SubInsertedBrush,
                _ => SubModifiedBrush
            };

            ChangeLinePart(start, end, element => element.TextRunProperties.SetBackgroundBrush(brush));
        }
    }
}
