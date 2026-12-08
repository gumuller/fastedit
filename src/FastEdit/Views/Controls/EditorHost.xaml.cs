using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FastEdit.Helpers;
using FastEdit.Infrastructure;
using FastEdit.Services;
using FastEdit.Services.Interfaces;
using FastEdit.Theming;
using FastEdit.ViewModels;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Search;

namespace FastEdit.Views.Controls;

public class BreadcrumbDisplayItem
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Separator { get; set; } = "›";
    public Visibility SeparatorVisibility { get; set; } = Visibility.Visible;
    public int Line { get; set; }
}

public partial class EditorHost : UserControl
{
    private EditorTabViewModel? _currentVm;
    private SearchPanel? _searchPanel;
    private System.Windows.Controls.TextBox? _replaceTextBox;
    private System.Windows.Controls.Primitives.ToggleButton? _replaceToggle;
    private FoldingManager? _foldingManager;
    private BracketHighlightRenderer? _bracketRenderer;
    private IndentGuideRenderer? _indentGuideRenderer;
    private OccurrenceHighlightRenderer? _occurrenceRenderer;
    private BookmarkMargin? _bookmarkMargin;
    private readonly FileWatcherService _fileWatcher = new();
    private System.Windows.Threading.DispatcherTimer? _foldingTimer;
    private CompletionWindow? _completionWindow;
    private System.Windows.Threading.DispatcherTimer? _breadcrumbTimer;
    private CaretStyleAdorner? _caretAdorner;
    private FilterBackgroundRenderer? _filterRenderer;
    private FilterDimTransformer? _filterDimTransformer;
    private ILineFilterService? _lineFilterService;
    private IThemeService? _themeService;
    private ISettingsService? _settingsService;
    private ITextToolsService? _textToolsService;
    private IMacroService? _macroService;
    private IDialogService? _dialogService;
    private IFileSystemService? _fileSystemService;
    private MainViewModel? _mainViewModel;
    private Dictionary<int, Models.LineFilterResult> _filterCache = new();
    private bool _isFilterFoldingActive;
    private EditorTabViewModel? _lastFoldedVm;
    private long _lastFoldedMutationVersion = -1;
    private readonly LineFilterRefreshCoordinator _filterRefreshCoordinator =
        new(TimeSpan.FromMilliseconds(150));
    private readonly EditorExternalReloadCoordinator _externalReloadCoordinator;
    private readonly DebouncedActionCoordinator _externalWarningDebouncer =
        new(TimeSpan.FromMilliseconds(250));
    private bool _isRuntimeAttached;
    private bool _isPlayingBackMacro;
    private EditorTabViewModel? _pendingStateRestoreVm;
    private int _stateRestoreVersion;

    private static readonly IReadOnlyDictionary<MacroAction, Action<EditorHost, MacroStep, ITextToolsService?>> MacroStepHandlers =
        new Dictionary<MacroAction, Action<EditorHost, MacroStep, ITextToolsService?>>
        {
            [MacroAction.TypeText] = static (host, step, _) => host.InsertMacroText(step.Parameter),
            [MacroAction.DeleteBackward] = static (host, _, _) => host.DeleteMacroTextBackward(),
            [MacroAction.DeleteForward] = static (host, _, _) => host.DeleteMacroTextForward(),
            [MacroAction.NewLine] = static (host, _, _) => host.InsertMacroText(Environment.NewLine),
            [MacroAction.DuplicateLine] = static (host, _, _) => host.OnDuplicateLineRequested(),
            [MacroAction.MoveLineUp] = static (host, _, _) => host.OnMoveLineRequested(true),
            [MacroAction.MoveLineDown] = static (host, _, _) => host.OnMoveLineRequested(false),
            [MacroAction.FormatDocument] = static (host, _, _) => host.OnFormatDocumentRequested(),
            [MacroAction.MinifyDocument] = static (host, _, _) => host.OnMinifyDocumentRequested(),
            [MacroAction.ToUpperCase] = static (host, _, _) => host.OnTextToolRequested(TextToolOperation.UpperCase),
            [MacroAction.ToLowerCase] = static (host, _, _) => host.OnTextToolRequested(TextToolOperation.LowerCase),
            [MacroAction.TrimTrailing] = static (host, _, _) => host.OnTextToolRequested(TextToolOperation.TrimTrailing),
            [MacroAction.RemoveDuplicateLines] = static (host, _, _) => host.OnTextToolRequested(TextToolOperation.RemoveDuplicateLines),
            [MacroAction.SortLinesAsc] = static (host, _, _) => host.OnTextToolRequested(TextToolOperation.SortLinesAsc),
            [MacroAction.SortLinesDesc] = static (host, _, _) => host.OnTextToolRequested(TextToolOperation.SortLinesDesc),
            [MacroAction.TabsToSpaces] = static (host, _, _) => host.OnTextToolRequested(TextToolOperation.TabsToSpaces),
            [MacroAction.SpacesToTabs] = static (host, _, _) => host.OnTextToolRequested(TextToolOperation.SpacesToTabs),
            [MacroAction.TextTool] = static (host, step, _) => host.RunMacroTextTool(step.Parameter),
        };

    public EditorHost()
    {
        InitializeComponent();
        _externalReloadCoordinator = new EditorExternalReloadCoordinator(
            TimeSpan.FromMilliseconds(200),
            filePath => _fileSystemService!.ReadAllTextAsync(filePath),
            action => Dispatcher.InvokeAsync(action).Task,
            ResolveAutoReloadTab,
            ConfirmExternalReload,
            vm => SetStatus($"Kept unsaved changes; external update not loaded: {vm.FileName}"),
            vm => SetStatus($"External update not loaded because the buffer changed: {vm.FileName}"),
            ApplyExternalReloadContent,
            filePath =>
            {
                SetStatus($"Auto-reloaded: {_fileSystemService!.GetFileName(filePath)}");
            },
            (filePath, exception) =>
            {
                var reason = exception is UnauthorizedAccessException
                    ? "access denied"
                    : "file is unavailable";
                SetStatus($"Auto-reload skipped; {reason}: {_fileSystemService!.GetFileName(filePath)}");
            },
            CanAutoReloadPath);
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public static readonly DependencyProperty LineFilterServiceProperty =
        DependencyProperty.Register(
            nameof(LineFilterService),
            typeof(ILineFilterService),
            typeof(EditorHost),
            new PropertyMetadata(null));

    public ILineFilterService? LineFilterService
    {
        get => (ILineFilterService?)GetValue(LineFilterServiceProperty);
        set => SetValue(LineFilterServiceProperty, value);
    }

    public static readonly DependencyProperty ThemeServiceProperty =
        DependencyProperty.Register(
            nameof(ThemeService),
            typeof(IThemeService),
            typeof(EditorHost),
            new PropertyMetadata(null));

    public IThemeService? ThemeService
    {
        get => (IThemeService?)GetValue(ThemeServiceProperty);
        set => SetValue(ThemeServiceProperty, value);
    }

    public static readonly DependencyProperty SettingsServiceProperty =
        DependencyProperty.Register(
            nameof(SettingsService),
            typeof(ISettingsService),
            typeof(EditorHost),
            new PropertyMetadata(null));

    public ISettingsService? SettingsService
    {
        get => (ISettingsService?)GetValue(SettingsServiceProperty);
        set => SetValue(SettingsServiceProperty, value);
    }

    public static readonly DependencyProperty TextToolsServiceProperty =
        DependencyProperty.Register(
            nameof(TextToolsService),
            typeof(ITextToolsService),
            typeof(EditorHost),
            new PropertyMetadata(null));

    public ITextToolsService? TextToolsService
    {
        get => (ITextToolsService?)GetValue(TextToolsServiceProperty);
        set => SetValue(TextToolsServiceProperty, value);
    }

    public static readonly DependencyProperty MacroServiceProperty =
        DependencyProperty.Register(
            nameof(MacroService),
            typeof(IMacroService),
            typeof(EditorHost),
            new PropertyMetadata(null));

    public IMacroService? MacroService
    {
        get => (IMacroService?)GetValue(MacroServiceProperty);
        set => SetValue(MacroServiceProperty, value);
    }

    public static readonly DependencyProperty DialogServiceProperty =
        DependencyProperty.Register(
            nameof(DialogService),
            typeof(IDialogService),
            typeof(EditorHost),
            new PropertyMetadata(null));

    public IDialogService? DialogService
    {
        get => (IDialogService?)GetValue(DialogServiceProperty);
        set => SetValue(DialogServiceProperty, value);
    }

    public static readonly DependencyProperty FileSystemServiceProperty =
        DependencyProperty.Register(
            nameof(FileSystemService),
            typeof(IFileSystemService),
            typeof(EditorHost),
            new PropertyMetadata(null));

    public IFileSystemService? FileSystemService
    {
        get => (IFileSystemService?)GetValue(FileSystemServiceProperty);
        set => SetValue(FileSystemServiceProperty, value);
    }

    public static readonly DependencyProperty MainViewModelProperty =
        DependencyProperty.Register(
            nameof(MainViewModel),
            typeof(MainViewModel),
            typeof(EditorHost),
            new PropertyMetadata(null));

    public MainViewModel? MainViewModel
    {
        get => (MainViewModel?)GetValue(MainViewModelProperty);
        set => SetValue(MainViewModelProperty, value);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ConfigureServices();
        if (_isRuntimeAttached)
            return;
        _isRuntimeAttached = true;

        // Install search panel with explicit style to bypass WPF UI's implicit TextBox style
        _searchPanel ??= SearchPanel.Install(TextEditor);
        _searchPanel.Style = (Style)FindResource("FastEditSearchPanelStyle");

        // Wire up replace buttons after template is applied
        _searchPanel.ApplyTemplate();
        WireReplaceControls();

        ApplySearchPanelMarkerBrush();
        ApplyEditorThemeBrushes();
        ApplyEditorSettings();

        // Install bookmark gutter margin
        if (_bookmarkMargin == null)
        {
            _bookmarkMargin = new BookmarkMargin();
            _bookmarkMargin.LineClicked += ToggleBookmarkAtLine;
            TextEditor.TextArea.LeftMargins.Insert(0, _bookmarkMargin);
        }

        // Install bracket highlight renderer
        _bracketRenderer ??= new BracketHighlightRenderer(TextEditor);
        if (!TextEditor.TextArea.TextView.BackgroundRenderers.Contains(_bracketRenderer))
            TextEditor.TextArea.TextView.BackgroundRenderers.Add(_bracketRenderer);
        TextEditor.TextArea.Caret.PositionChanged -= OnCaretPositionChangedForBrackets;
        TextEditor.TextArea.Caret.PositionChanged += OnCaretPositionChangedForBrackets;

        // Install breadcrumb debounce timer
        _breadcrumbTimer ??= new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _breadcrumbTimer.Tick -= BreadcrumbTimer_Tick;
        _breadcrumbTimer.Tick += BreadcrumbTimer_Tick;

        // Install indent guide renderer
        _indentGuideRenderer ??= new IndentGuideRenderer(TextEditor.TextArea.TextView);
        if (!TextEditor.TextArea.TextView.BackgroundRenderers.Contains(_indentGuideRenderer))
            TextEditor.TextArea.TextView.BackgroundRenderers.Add(_indentGuideRenderer);

        // Install occurrence highlight renderer
        _occurrenceRenderer ??= new OccurrenceHighlightRenderer(TextEditor.TextArea.TextView);
        if (!TextEditor.TextArea.TextView.BackgroundRenderers.Contains(_occurrenceRenderer))
            TextEditor.TextArea.TextView.BackgroundRenderers.Add(_occurrenceRenderer);
        TextEditor.TextArea.SelectionChanged -= OnSelectionChangedForOccurrences;
        TextEditor.TextArea.SelectionChanged += OnSelectionChangedForOccurrences;

        // Install filter renderers
        _filterRenderer ??= new FilterBackgroundRenderer(TextEditor.TextArea.TextView);
        if (!TextEditor.TextArea.TextView.BackgroundRenderers.Contains(_filterRenderer))
            TextEditor.TextArea.TextView.BackgroundRenderers.Add(_filterRenderer);
        _filterDimTransformer ??= new FilterDimTransformer();
        if (!TextEditor.TextArea.TextView.LineTransformers.Contains(_filterDimTransformer))
            TextEditor.TextArea.TextView.LineTransformers.Add(_filterDimTransformer);
        _lineFilterService!.FiltersChanged -= OnLineFiltersChanged;
        _lineFilterService!.FiltersChanged += OnLineFiltersChanged;

        // Folding update timer
        _foldingTimer ??= new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _foldingTimer.Tick -= FoldingTimer_Tick;
        _foldingTimer.Tick += FoldingTimer_Tick;
        _foldingTimer.Start();

        // File watcher for auto-reload
        _fileWatcher.FileChanged -= OnFileWatcherChanged;
        _fileWatcher.FileChanged += OnFileWatcherChanged;

        // Install custom caret style adorner
        if (_caretAdorner == null)
        {
            _caretAdorner = new CaretStyleAdorner(TextEditor.TextArea);
            var adornerLayer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(TextEditor.TextArea);
            adornerLayer?.Add(_caretAdorner);
        }
        ApplyCaretStyle();

        // Subscribe to theme changes
        if (_themeService != null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
            _themeService.ThemeChanged += OnThemeChanged;
        }

        // Subscribe to live editor settings changes (CursorStyle, TabSize, UseTabs)
        if (_settingsService != null)
        {
            _settingsService.EditorSettingsChanged -= OnEditorSettingsChanged;
            _settingsService.EditorSettingsChanged += OnEditorSettingsChanged;
        }

        // Subscribe to ViewModel events for editor actions
        if (_mainViewModel != null)
            SubscribeToMainViewModel(_mainViewModel);

        if (_currentVm != null)
        {
            UpdateEditor(_currentVm);
            ScheduleStateRestore(_currentVm);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_isRuntimeAttached)
        {
            InvalidatePendingStateRestore();
            return;
        }
        SaveStateToViewModel();
        InvalidatePendingStateRestore();
        _isRuntimeAttached = false;

        _filterRefreshCoordinator.Cancel();
        _externalReloadCoordinator.Cancel();
        _externalWarningDebouncer.Cancel();
        _fileWatcher.StopWatching();
        _fileWatcher.FileChanged -= OnFileWatcherChanged;
        if (_lineFilterService != null)
            _lineFilterService.FiltersChanged -= OnLineFiltersChanged;
        if (_themeService != null)
            _themeService.ThemeChanged -= OnThemeChanged;
        if (_settingsService != null)
            _settingsService.EditorSettingsChanged -= OnEditorSettingsChanged;
        if (_mainViewModel != null)
            UnsubscribeFromMainViewModel(_mainViewModel);

        TextEditor.TextArea.TextEntering -= OnMacroTextEntering;
        TextEditor.TextArea.PreviewKeyDown -= OnMacroPreviewKeyDown;
        TextEditor.TextArea.Caret.PositionChanged -= OnCaretPositionChangedForBrackets;
        TextEditor.TextArea.SelectionChanged -= OnSelectionChangedForOccurrences;
        TextEditor.TextChanged -= TextEditor_TextChanged;
        TextEditor.TextArea.Caret.PositionChanged -= Caret_PositionChanged;

        _breadcrumbTimer?.Stop();
        if (_breadcrumbTimer != null)
            _breadcrumbTimer.Tick -= BreadcrumbTimer_Tick;
        _foldingTimer?.Stop();
        if (_foldingTimer != null)
            _foldingTimer.Tick -= FoldingTimer_Tick;
    }

    private void BreadcrumbTimer_Tick(object? sender, EventArgs e)
    {
        _breadcrumbTimer?.Stop();
        UpdateBreadcrumbs();
    }

    private void FoldingTimer_Tick(object? sender, EventArgs e) => UpdateFoldings();

    private void SubscribeToMainViewModel(MainViewModel viewModel)
    {
        UnsubscribeFromMainViewModel(viewModel);
        viewModel.FindRequested += OnFindRequested;
        viewModel.ReplaceRequested += OnReplaceRequested;
        viewModel.GoToLineRequested += OnGoToLineRequested;
        viewModel.DuplicateLineRequested += OnDuplicateLineRequested;
        viewModel.MoveLineRequested += OnMoveLineRequested;
        viewModel.FormatDocumentRequested += OnFormatDocumentRequested;
        viewModel.MinifyDocumentRequested += OnMinifyDocumentRequested;
        viewModel.ToggleBookmarkRequested += OnToggleBookmark;
        viewModel.NextBookmarkRequested += OnNextBookmark;
        viewModel.PrevBookmarkRequested += OnPrevBookmark;
        viewModel.ShowCompletionRequested += OnShowCompletion;
        viewModel.ToggleSplitViewRequested += OnToggleSplitView;
        viewModel.TextToolRequested += OnTextToolRequested;
        viewModel.PrintRequested += OnPrintRequested;
        viewModel.SelectNextOccurrenceRequested += OnSelectNextOccurrence;
        viewModel.SelectAllOccurrencesRequested += OnSelectAllOccurrences;
        viewModel.MacroStartRecordingRequested += OnMacroStartRecording;
        viewModel.MacroStopRecordingRequested += OnMacroStopRecording;
        viewModel.MacroPlaybackRequested += OnMacroPlayback;
        viewModel.PropertyChanged += OnMainVmPropertyChanged;
    }

    private void UnsubscribeFromMainViewModel(MainViewModel viewModel)
    {
        viewModel.FindRequested -= OnFindRequested;
        viewModel.ReplaceRequested -= OnReplaceRequested;
        viewModel.GoToLineRequested -= OnGoToLineRequested;
        viewModel.DuplicateLineRequested -= OnDuplicateLineRequested;
        viewModel.MoveLineRequested -= OnMoveLineRequested;
        viewModel.FormatDocumentRequested -= OnFormatDocumentRequested;
        viewModel.MinifyDocumentRequested -= OnMinifyDocumentRequested;
        viewModel.ToggleBookmarkRequested -= OnToggleBookmark;
        viewModel.NextBookmarkRequested -= OnNextBookmark;
        viewModel.PrevBookmarkRequested -= OnPrevBookmark;
        viewModel.ShowCompletionRequested -= OnShowCompletion;
        viewModel.ToggleSplitViewRequested -= OnToggleSplitView;
        viewModel.TextToolRequested -= OnTextToolRequested;
        viewModel.PrintRequested -= OnPrintRequested;
        viewModel.SelectNextOccurrenceRequested -= OnSelectNextOccurrence;
        viewModel.SelectAllOccurrencesRequested -= OnSelectAllOccurrences;
        viewModel.MacroStartRecordingRequested -= OnMacroStartRecording;
        viewModel.MacroStopRecordingRequested -= OnMacroStopRecording;
        viewModel.MacroPlaybackRequested -= OnMacroPlayback;
        viewModel.PropertyChanged -= OnMainVmPropertyChanged;
    }

    private void ConfigureServices()
    {
        _lineFilterService = LineFilterService ?? throw MissingDependency(nameof(LineFilterService));
        _themeService = ThemeService ?? throw MissingDependency(nameof(ThemeService));
        _settingsService = SettingsService ?? throw MissingDependency(nameof(SettingsService));
        _textToolsService = TextToolsService ?? throw MissingDependency(nameof(TextToolsService));
        _macroService = MacroService ?? throw MissingDependency(nameof(MacroService));
        _dialogService = DialogService ?? throw MissingDependency(nameof(DialogService));
        _fileSystemService = FileSystemService ?? throw MissingDependency(nameof(FileSystemService));
        _mainViewModel = MainViewModel ?? throw MissingDependency(nameof(MainViewModel));
    }

    private static InvalidOperationException MissingDependency(string propertyName) =>
        new($"EditorHost requires {propertyName} before it is loaded.");

    private void SetStatus(string statusText)
    {
        if (_mainViewModel != null)
            _mainViewModel.StatusText = statusText;
    }

    private void OnMainVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm) return;
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsWordWrapEnabled):
                TextEditor.WordWrap = vm.IsWordWrapEnabled;
                if (SplitEditor != null) SplitEditor.WordWrap = vm.IsWordWrapEnabled;
                break;
            case nameof(MainViewModel.IsWhitespaceVisible):
                TextEditor.Options.ShowTabs = vm.IsWhitespaceVisible;
                TextEditor.Options.ShowSpaces = vm.IsWhitespaceVisible;
                TextEditor.Options.ShowEndOfLine = vm.IsWhitespaceVisible;
                if (SplitEditor != null)
                {
                    SplitEditor.Options.ShowTabs = vm.IsWhitespaceVisible;
                    SplitEditor.Options.ShowSpaces = vm.IsWhitespaceVisible;
                    SplitEditor.Options.ShowEndOfLine = vm.IsWhitespaceVisible;
                }
                break;
            case nameof(MainViewModel.EditorFontSize):
                TextEditor.FontSize = vm.EditorFontSize;
                if (SplitEditor != null) SplitEditor.FontSize = vm.EditorFontSize;
                break;
            case nameof(MainViewModel.IsFoldingEnabled):
                if (vm.IsFoldingEnabled && GetCurrentFeatureGate().FoldingEnabled)
                    InstallFolding();
                else
                    UninstallFolding();
                break;
            case nameof(MainViewModel.IsMinimapVisible):
                UpdateMinimapVisibility(vm.IsMinimapVisible);
                break;
            case nameof(MainViewModel.IsAutoReloadEnabled):
                UpdateAutoReload(vm.IsAutoReloadEnabled);
                break;
            case nameof(MainViewModel.IsIndentGuidesEnabled):
                UpdateIndentGuides(vm.IsIndentGuidesEnabled);
                break;
            case nameof(MainViewModel.IsBreadcrumbVisible):
                UpdateBreadcrumbVisibility(vm.IsBreadcrumbVisible);
                break;
        }
    }

    private void ApplyEditorSettings()
    {
        if (_mainViewModel == null) return;

        TextEditor.WordWrap = _mainViewModel.IsWordWrapEnabled;
        TextEditor.FontSize = _mainViewModel.EditorFontSize;
        TextEditor.Options.ShowTabs = _mainViewModel.IsWhitespaceVisible;
        TextEditor.Options.ShowSpaces = _mainViewModel.IsWhitespaceVisible;
        TextEditor.Options.ShowEndOfLine = _mainViewModel.IsWhitespaceVisible;
    }

    private void ApplyCaretStyle()
    {
        if (_caretAdorner == null) return;
        if (_settingsService != null)
            _caretAdorner.CaretStyle = _settingsService.CursorStyle;
    }

    private void OnEditorSettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            ApplyCaretStyle();
            if (_settingsService != null)
            {
                var tabSize = _settingsService.TabSize > 0 ? _settingsService.TabSize : 4;
                TextEditor.Options.IndentationSize = tabSize;
                TextEditor.Options.ConvertTabsToSpaces = !_settingsService.UseTabs;
                if (SplitEditor != null)
                {
                    SplitEditor.Options.IndentationSize = tabSize;
                    SplitEditor.Options.ConvertTabsToSpaces = !_settingsService.UseTabs;
                }
                if (_currentVm != null && IsTextMode(_currentVm))
                    _currentVm.IndentInfo = _settingsService.UseTabs ? "Tabs" : $"Spaces: {tabSize}";
            }
        });
    }

    // --- Find & Replace ---
    private void OnFindRequested()
    {
        if (!IsActiveEditorHost()) return;

        // Route to hex search when in binary mode
        var vm = DataContext as EditorTabViewModel;
        if (IsBinaryMode(vm))
        {
            HexEditor.ShowSearch();
            return;
        }

        _searchPanel?.Open();
    }

    private void OnReplaceRequested()
    {
        if (!IsActiveEditorHost()) return;
        _searchPanel?.Open();
        // Toggle replace row visible
        if (_replaceToggle != null)
            _replaceToggle.IsChecked = true;
    }

    private void WireReplaceControls()
    {
        if (_searchPanel == null) return;

        _replaceTextBox = _searchPanel.Template.FindName("PART_replaceTextBox", _searchPanel) as System.Windows.Controls.TextBox;
        _replaceToggle = _searchPanel.Template.FindName("PART_toggleReplace", _searchPanel) as System.Windows.Controls.Primitives.ToggleButton;

        if (_searchPanel.Template.FindName("PART_replaceButton", _searchPanel) is System.Windows.Controls.Button replaceBtn)
        {
            replaceBtn.Click -= ReplaceButton_Click;
            replaceBtn.Click += ReplaceButton_Click;
        }

        if (_searchPanel.Template.FindName("PART_replaceAllButton", _searchPanel) is System.Windows.Controls.Button replaceAllBtn)
        {
            replaceAllBtn.Click -= ReplaceAllButton_Click;
            replaceAllBtn.Click += ReplaceAllButton_Click;
        }
    }

    private void ReplaceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_searchPanel == null || _replaceTextBox == null) return;

        var searchPattern = _searchPanel.SearchPattern;
        var replaceText = _replaceTextBox.Text ?? "";
        if (string.IsNullOrEmpty(searchPattern)) return;

        var doc = TextEditor.Document;
        var selection = TextEditor.TextArea.Selection;

        // If current selection matches the search pattern, replace it (respecting Case, WholeWords, Regex)
        if (!selection.IsEmpty)
        {
            var segment = selection.SurroundingSegment;
            SearchReplaceHelper.TryReplaceSelection(
                doc,
                segment.Offset,
                segment.Length,
                searchPattern,
                replaceText,
                _searchPanel.MatchCase,
                _searchPanel.WholeWords,
                _searchPanel.UseRegex,
                out var error);
            if (error != null)
            {
                SetStatus(error);
                return;
            }
        }

        // Find next
        _searchPanel.FindNext();
    }

    private void ReplaceAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (_searchPanel == null || _replaceTextBox == null) return;

        var searchPattern = _searchPanel.SearchPattern;
        var replaceText = _replaceTextBox.Text ?? "";
        if (string.IsNullOrEmpty(searchPattern)) return;

        var count = SearchReplaceHelper.ReplaceAll(
            TextEditor.Document,
            searchPattern,
            replaceText,
            _searchPanel.MatchCase,
            _searchPanel.WholeWords,
            _searchPanel.UseRegex,
            out var error);

        if (error != null)
        {
            SetStatus(error);
            return;
        }

        SetStatus($"Replaced {count} occurrence(s)");
    }

    // --- Go To Line ---
    private void OnGoToLineRequested(int currentLine)
    {
        if (!IsActiveEditorHost()) return;
        // Handled by MainWindow dialog — just set caret
    }

    public void GoToLine(int lineNumber)
    {
        if (lineNumber < 1 || lineNumber > TextEditor.Document.LineCount) return;
        var line = TextEditor.Document.GetLineByNumber(lineNumber);
        TextEditor.CaretOffset = line.Offset;
        TextEditor.ScrollToLine(lineNumber);
        TextEditor.TextArea.Caret.BringCaretToView();
        TextEditor.Focus();
    }

    // --- Line Operations ---
    private void OnDuplicateLineRequested()
    {
        if (!IsActiveEditorHost() || !IsTextMode(_currentVm)) return;
        RecordMacroStepIfRecording(new MacroStep(MacroAction.DuplicateLine));
        DuplicateLine();
    }

    public void DuplicateLine()
    {
        var doc = TextEditor.Document;
        var caret = TextEditor.TextArea.Caret;
        var line = doc.GetLineByNumber(caret.Line);
        var lineText = doc.GetText(line.Offset, line.TotalLength);

        // If the line has no delimiter (last line), prepend a newline
        if (line.DelimiterLength == 0)
            lineText = Environment.NewLine + doc.GetText(line.Offset, line.Length);

        doc.Insert(line.Offset + line.TotalLength, lineText);
    }

    private void OnMoveLineRequested(bool moveUp)
    {
        if (!IsActiveEditorHost() || !IsTextMode(_currentVm)) return;
        RecordMacroStepIfRecording(new MacroStep(moveUp ? MacroAction.MoveLineUp : MacroAction.MoveLineDown));
        if (moveUp) MoveLineUp(); else MoveLineDown();
    }

    public void MoveLineUp()
    {
        var doc = TextEditor.Document;
        var caret = TextEditor.TextArea.Caret;
        if (caret.Line <= 1) return;

        var currentLine = doc.GetLineByNumber(caret.Line);
        var prevLine = doc.GetLineByNumber(caret.Line - 1);
        var col = caret.Column;

        var currentText = doc.GetText(currentLine.Offset, currentLine.Length);
        var prevText = doc.GetText(prevLine.Offset, prevLine.Length);

        doc.BeginUpdate();
        doc.Replace(prevLine.Offset, prevLine.Length, currentText);
        var newCurrentLine = doc.GetLineByNumber(caret.Line);
        doc.Replace(newCurrentLine.Offset, newCurrentLine.Length, prevText);
        doc.EndUpdate();

        caret.Line = caret.Line - 1;
        caret.Column = col;
    }

    public void MoveLineDown()
    {
        var doc = TextEditor.Document;
        var caret = TextEditor.TextArea.Caret;
        if (caret.Line >= doc.LineCount) return;

        var currentLine = doc.GetLineByNumber(caret.Line);
        var nextLine = doc.GetLineByNumber(caret.Line + 1);
        var col = caret.Column;

        var currentText = doc.GetText(currentLine.Offset, currentLine.Length);
        var nextText = doc.GetText(nextLine.Offset, nextLine.Length);

        doc.BeginUpdate();
        // Replace next line first (higher offset) to avoid offset shift
        doc.Replace(nextLine.Offset, nextLine.Length, currentText);
        doc.Replace(currentLine.Offset, currentLine.Length, nextText);
        doc.EndUpdate();

        caret.Line = caret.Line + 1;
        caret.Column = col;
    }

    // --- Format / Minify ---
    private void OnFormatDocumentRequested()
    {
        if (!IsActiveEditorHost() || !IsTextMode(_currentVm)) return;
        var lang = _currentVm?.SyntaxLanguage ?? "";

        (string result, string? error) output;
        if (FormatHelper.IsJsonLanguage(lang))
            output = FormatHelper.PrettyPrintJson(TextEditor.Text);
        else if (FormatHelper.IsXmlLanguage(lang))
            output = FormatHelper.PrettyPrintXml(TextEditor.Text);
        else
        {
            SetStatus("Format Document supports JSON and XML files.");
            return;
        }

        if (output.error != null)
        {
            SetStatus(output.error);
            return;
        }
        RecordMacroStepIfRecording(new MacroStep(MacroAction.FormatDocument));
        TextEditor.Document.Text = output.result;
    }

    private void OnMinifyDocumentRequested()
    {
        if (!IsActiveEditorHost() || !IsTextMode(_currentVm)) return;
        var lang = _currentVm?.SyntaxLanguage ?? "";

        (string result, string? error) output;
        if (FormatHelper.IsJsonLanguage(lang))
            output = FormatHelper.MinifyJson(TextEditor.Text);
        else if (FormatHelper.IsXmlLanguage(lang))
            output = FormatHelper.MinifyXml(TextEditor.Text);
        else
        {
            SetStatus("Minify Document supports JSON and XML files.");
            return;
        }

        if (output.error != null)
        {
            SetStatus(output.error);
            return;
        }
        RecordMacroStepIfRecording(new MacroStep(MacroAction.MinifyDocument));
        TextEditor.Document.Text = output.result;
    }

    // --- Text Tools ---
    private void OnTextToolRequested(TextToolOperation operation)
    {
        if (!IsActiveEditorHost() || !IsTextMode(_currentVm)) return;

        if (_textToolsService == null) return;

        RecordMacroStepIfRecording(new MacroStep(MacroAction.TextTool, operation.ToString()));

        bool hasSelection = TextEditor.SelectionLength > 0;
        string input = hasSelection ? TextEditor.SelectedText : TextEditor.Text;

        TextToolResult result = TextToolOperationRunner.Execute(_textToolsService, operation, input);
        var plan = TextToolApplicationPlanner.Create(operation, result, hasSelection);

        if (plan.Target == TextToolApplicationTarget.Selection)
        {
            TextEditor.Document.Replace(TextEditor.SelectionStart, TextEditor.SelectionLength, plan.ReplacementText ?? "");
        }
        else if (plan.Target == TextToolApplicationTarget.Document)
        {
            TextEditor.Document.Text = plan.ReplacementText ?? "";
        }

        if (plan.StatusText != null)
            SetStatus(plan.StatusText);
    }

    // --- Print ---
    private void OnPrintRequested()
    {
        if (!IsActiveEditorHost()) return;

        if (!IsTextMode(_currentVm))
        {
            SetStatus("Printing is only supported in Text mode.");
            return;
        }

        var printDialog = new System.Windows.Controls.PrintDialog();
        if (printDialog.ShowDialog() != true) return;

        var flowDoc = new System.Windows.Documents.FlowDocument(
            new System.Windows.Documents.Paragraph(
                new System.Windows.Documents.Run(TextEditor.Text)))
        {
            FontFamily = TextEditor.FontFamily,
            FontSize = TextEditor.FontSize,
            Foreground = Brushes.Black,
            Background = Brushes.White,
            PagePadding = new Thickness(50),
            PageWidth = printDialog.PrintableAreaWidth,
            ColumnWidth = printDialog.PrintableAreaWidth
        };

        var title = _currentVm?.FileName ?? "Untitled";
        printDialog.PrintDocument(
            ((System.Windows.Documents.IDocumentPaginatorSource)flowDoc).DocumentPaginator,
            $"FastEdit - {title}");

        SetStatus($"Printed: {title}");
    }

    // --- Occurrence Selection ---
    private int _lastSelectNextOffset = -1;

    private void OnSelectNextOccurrence()
    {
        if (!CanUseTextFeature(gate => gate.OccurrenceHighlightingEnabled)) return;

        var selectedText = TextEditor.SelectedText;
        if (string.IsNullOrEmpty(selectedText))
        {
            // Select current word
            var offset = TextEditor.CaretOffset;
            var doc = TextEditor.Document;
            int start = offset, end = offset;
            while (start > 0 && IsWordChar(doc.GetCharAt(start - 1))) start--;
            while (end < doc.TextLength && IsWordChar(doc.GetCharAt(end))) end++;
            if (start < end)
            {
                TextEditor.Select(start, end - start);
                _lastSelectNextOffset = start;
            }
            return;
        }

        // Find next occurrence after current selection
        var searchFrom = _lastSelectNextOffset >= 0
            ? TextEditor.SelectionStart + TextEditor.SelectionLength
            : TextEditor.SelectionStart + TextEditor.SelectionLength;

        var text = TextEditor.Text;
        var nextIndex = text.IndexOf(selectedText, searchFrom, StringComparison.Ordinal);

        // Wrap around if not found
        if (nextIndex < 0)
            nextIndex = text.IndexOf(selectedText, 0, StringComparison.Ordinal);

        if (nextIndex >= 0 && nextIndex != TextEditor.SelectionStart)
        {
            TextEditor.Select(nextIndex, selectedText.Length);
            TextEditor.ScrollTo(TextEditor.Document.GetLineByOffset(nextIndex).LineNumber, 0);
            _lastSelectNextOffset = nextIndex;

            SetStatus($"Selected occurrence at offset {nextIndex}");
        }
    }

    private void OnSelectAllOccurrences()
    {
        if (!CanUseTextFeature(gate => gate.OccurrenceHighlightingEnabled)) return;

        var selectedText = TextEditor.SelectedText;
        if (string.IsNullOrEmpty(selectedText))
        {
            // Select current word first
            OnSelectNextOccurrence();
            selectedText = TextEditor.SelectedText;
            if (string.IsNullOrEmpty(selectedText)) return;
        }

        // Count all occurrences
        var text = TextEditor.Text;
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(selectedText, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += selectedText.Length;
        }

        SetStatus($"Found {count} occurrences of \"{(selectedText.Length > 30 ? selectedText[..27] + "..." : selectedText)}\"");

        // Since AvalonEdit doesn't support true multi-cursor,
        // highlight all occurrences and open Find/Replace pre-filled for batch operations
        _occurrenceRenderer?.SetHighlightWord(selectedText, TextEditor.Document);
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    // --- Macro Recording/Playback ---
    private void RecordMacroStepIfRecording(MacroStep step)
    {
        if (!_isPlayingBackMacro && _macroService?.IsRecording == true)
            _macroService.RecordStep(step);
    }

    private void OnMacroStartRecording()
    {
        if (!IsActiveEditorHost()) return;
        if (_macroService == null) return;

        _macroService.StartRecording();

        // Hook into text input and editing keys for recording (avoid duplicate subscriptions)
        TextEditor.TextArea.TextEntering -= OnMacroTextEntering;
        TextEditor.TextArea.TextEntering += OnMacroTextEntering;
        TextEditor.TextArea.PreviewKeyDown -= OnMacroPreviewKeyDown;
        TextEditor.TextArea.PreviewKeyDown += OnMacroPreviewKeyDown;

        SetStatus("🔴 Recording macro...");
    }

    private void OnMacroStopRecording()
    {
        if (!IsActiveEditorHost()) return;
        if (_macroService == null) return;

        _macroService.StopRecording();
        TextEditor.TextArea.TextEntering -= OnMacroTextEntering;
        TextEditor.TextArea.PreviewKeyDown -= OnMacroPreviewKeyDown;

        SetStatus($"Macro recorded: {_macroService.RecordedStepCount} step(s)");
    }

    private void OnMacroTextEntering(object? sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        if (!_isPlayingBackMacro && _macroService?.IsRecording == true && !string.IsNullOrEmpty(e.Text))
        {
            if (e.Text == "\r" || e.Text == "\n" || e.Text == "\r\n")
                return; // Recorded via Key.Enter in OnMacroPreviewKeyDown

            _macroService.RecordStep(new MacroStep(MacroAction.TypeText, e.Text));
        }
    }

    private void OnMacroPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_isPlayingBackMacro || _macroService?.IsRecording != true)
            return;

        if (Keyboard.Modifiers != ModifierKeys.None && Keyboard.Modifiers != ModifierKeys.Shift)
            return;

        switch (e.Key)
        {
            case Key.Back:
                _macroService.RecordStep(new MacroStep(MacroAction.DeleteBackward));
                break;
            case Key.Delete:
                _macroService.RecordStep(new MacroStep(MacroAction.DeleteForward));
                break;
            case Key.Enter:
                _macroService.RecordStep(new MacroStep(MacroAction.NewLine));
                break;
        }
    }

    private void OnMacroPlayback(int count)
    {
        if (!IsActiveEditorHost()) return;
        if (_macroService == null || !_macroService.HasMacro) return;

        if (count == 0)
        {
            // Prompt for count
            var input = _dialogService?.ShowInputDialog("Playback Macro", "Number of times to play:", "1");
            if (string.IsNullOrEmpty(input) || !int.TryParse(input, out count) || count <= 0) return;
        }

        var steps = _macroService.GetRecordedSteps();

        _isPlayingBackMacro = true;
        TextEditor.Document.BeginUpdate();
        try
        {
            for (int i = 0; i < count; i++)
            {
                foreach (var step in steps)
                {
                    ExecuteMacroStep(step, _textToolsService);
                }
            }
        }
        finally
        {
            TextEditor.Document.EndUpdate();
            _isPlayingBackMacro = false;
        }

        SetStatus($"Macro played {count} time(s)");
    }

    private void ExecuteMacroStep(MacroStep step, ITextToolsService? textTools)
    {
        if (MacroStepHandlers.TryGetValue(step.Action, out var execute))
            execute(this, step, textTools);
    }

    private void InsertMacroText(string? text)
    {
        if (text != null)
            TextEditor.Document.Insert(TextEditor.CaretOffset, text);
    }

    private void DeleteMacroTextBackward()
    {
        if (TextEditor.CaretOffset > 0)
            TextEditor.Document.Remove(TextEditor.CaretOffset - 1, 1);
    }

    private void DeleteMacroTextForward()
    {
        if (TextEditor.CaretOffset < TextEditor.Document.TextLength)
            TextEditor.Document.Remove(TextEditor.CaretOffset, 1);
    }

    private void RunMacroTextTool(string? operationName)
    {
        if (operationName != null && TextToolOperationRunner.TryParseLegacyName(operationName, out var operation))
            OnTextToolRequested(operation);
    }

    // --- Code Folding ---
    private void InstallFolding()
    {
        var vm = _currentVm;
        if (!IsTextMode(vm) || !GetCurrentFeatureGate().FoldingEnabled) return;
        _foldingManager = FoldingHelper.Install(TextEditor, vm.SyntaxLanguage);
        RestoreCollapsedFolds(vm);
        _lastFoldedVm = vm;
        _lastFoldedMutationVersion = vm.UserMutationVersion;
    }

    private void UninstallFolding()
    {
        SaveCollapsedFolds(_currentVm);
        FoldingHelper.Uninstall(TextEditor);
        _foldingManager = null;
        _lastFoldedVm = null;
        _lastFoldedMutationVersion = -1;
    }

    private void UpdateFoldings()
    {
        if (_isFilterFoldingActive) return;
        if (_foldingManager == null || _currentVm == null) return;
        if (ReferenceEquals(_lastFoldedVm, _currentVm) &&
            _lastFoldedMutationVersion == _currentVm.UserMutationVersion)
        {
            return;
        }

        FoldingHelper.Update(_foldingManager, _currentVm.SyntaxLanguage, TextEditor.Document);
        _lastFoldedVm = _currentVm;
        _lastFoldedMutationVersion = _currentVm.UserMutationVersion;
    }

    private void SaveCollapsedFolds(EditorTabViewModel? vm)
    {
        if (vm == null || _foldingManager == null || _isFilterFoldingActive)
            return;

        vm.CollapsedFoldOffsets.Clear();
        foreach (var section in _foldingManager.AllFoldings)
        {
            if (section.IsFolded)
                vm.CollapsedFoldOffsets.Add(section.StartOffset);
        }
    }

    private void RestoreCollapsedFolds(EditorTabViewModel vm)
    {
        if (_foldingManager == null || vm.CollapsedFoldOffsets.Count == 0)
            return;

        foreach (var section in _foldingManager.AllFoldings)
        {
            if (vm.CollapsedFoldOffsets.Contains(section.StartOffset))
                section.IsFolded = true;
        }
    }

    // --- Line Filters ---
    private async void OnLineFiltersChanged()
    {
        await RefreshLineFiltersAsync();
    }

    private Task RefreshLineFiltersAsync()
    {
        return _filterRefreshCoordinator.RefreshAsync(
            CaptureLineFilterSnapshotAsync,
            async (result, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Dispatcher.InvokeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ApplyFilterRefresh(result);
            });
        });
    }

    private Task<LineFilterRefreshRequest> CaptureLineFilterSnapshotAsync(
        CancellationToken cancellationToken)
    {
        return Dispatcher.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var service = _lineFilterService!;
            var filterSnapshot = new LineFilterService();
            foreach (var filter in service.Filters)
            {
                cancellationToken.ThrowIfCancellationRequested();
                filterSnapshot.AddFilter(filter.CreateSnapshot());
            }

            var document = TextEditor.Document;
            var lines = new string[document?.LineCount ?? 0];
            if (document != null)
            {
                for (var lineNumber = 1; lineNumber <= document.LineCount; lineNumber++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var line = document.GetLineByNumber(lineNumber);
                    lines[lineNumber - 1] = document.GetText(line.Offset, line.Length);
                }
            }

            return new LineFilterRefreshRequest(
                lines,
                filterSnapshot.HasActiveFilters,
                service.ShowOnlyFilteredLines,
                filterSnapshot.EvaluateLine);
        }).Task;
    }

    private void ApplyFilterRefresh(LineFilterRefreshResult refresh)
    {
        _filterCache = refresh.Results;
        _filterRenderer?.UpdateResults(_filterCache);
        _filterDimTransformer?.UpdateResults(_filterCache, refresh.HasActiveFilters);
        TextEditor.TextArea.TextView.Redraw();
        UpdateFilterMatchCount();

        if (refresh.ShowOnlyFilteredLines && refresh.HasActiveFilters)
            EnterFilterFoldingMode();
        else if (_isFilterFoldingActive)
            ExitFilterFoldingMode();
    }

    private void EnterFilterFoldingMode()
    {
        _isFilterFoldingActive = true;
        _foldingTimer?.Stop();
        EnsureFilterFoldingManager();

        var doc = TextEditor.Document;
        if (doc == null || _foldingManager == null) return;

        _foldingManager.UpdateFoldings(FilterFoldingBuilder.Create(doc, _filterCache), -1);
    }

    private void EnsureFilterFoldingManager()
    {
        _foldingManager ??= FoldingHelper.Install(TextEditor, _currentVm?.SyntaxLanguage ?? "Text");
        _foldingManager ??= FoldingManager.Install(TextEditor.TextArea);
    }

    private void ExitFilterFoldingMode()
    {
        _isFilterFoldingActive = false;
        UninstallFolding();

        if (IsTextMode(_currentVm))
        {
            InstallFolding();
            UpdateFoldings();
        }

        _foldingTimer?.Start();
    }

    private void UpdateFilterMatchCount()
    {
        // Find the FilterPanel in the visual tree and update match count
        var mainWindow = Window.GetWindow(this) as MainWindow;
        if (mainWindow == null) return;

        var filterPanel = mainWindow.FindName("LineFilterPanel") as FilterPanel;
        if (filterPanel == null) return;

        int matched = _filterCache.Count(kv => kv.Value.IsVisible);
        int total = TextEditor.Document?.LineCount ?? 0;
        filterPanel.UpdateMatchCount(matched, total);
    }

    /// <summary>Jump to the next line matching any active filter (wraps around).</summary>
    public void NavigateToNextFilterMatch() => NavigateFilterMatch(forward: true);

    /// <summary>Jump to the previous line matching any active filter (wraps around).</summary>
    public void NavigateToPreviousFilterMatch() => NavigateFilterMatch(forward: false);

    private void NavigateFilterMatch(bool forward)
    {
        if (_filterCache.Count == 0 || TextEditor.Document == null) return;

        var matchingLines = _filterCache
            .Where(kv => kv.Value.IsVisible)
            .Select(kv => kv.Key)
            .OrderBy(n => n)
            .ToList();

        if (matchingLines.Count == 0) return;

        int currentLine = TextEditor.TextArea.Caret.Line;
        int target;

        if (forward)
        {
            target = matchingLines.FirstOrDefault(n => n > currentLine);
            if (target == 0) target = matchingLines[0]; // wrap to start
        }
        else
        {
            target = matchingLines.LastOrDefault(n => n < currentLine);
            if (target == 0) target = matchingLines[^1]; // wrap to end
        }

        var line = TextEditor.Document.GetLineByNumber(target);
        TextEditor.TextArea.Caret.Offset = line.Offset;
        TextEditor.TextArea.Caret.BringCaretToView();
        TextEditor.ScrollToLine(target);
        TextEditor.Focus();
    }

    // --- Bracket Matching ---
    private void OnCaretPositionChangedForBrackets(object? sender, EventArgs e)
    {
        if (_bracketRenderer == null) return;
        if (!GetCurrentFeatureGate().BracketMatchingEnabled)
        {
            _bracketRenderer.SetHighlight(null);
            return;
        }

        var result = BracketSearcher.FindMatchingBracket(TextEditor.Document, TextEditor.CaretOffset);
        _bracketRenderer.SetHighlight(result);
    }

    // --- Bookmarks ---
    private void OnToggleBookmark()
    {
        if (!IsActiveEditorHost() || !IsTextMode(_currentVm)) return;
        ToggleBookmarkAtLine(TextEditor.TextArea.Caret.Line);
    }

    private void ToggleBookmarkAtLine(int lineNumber)
    {
        var vm = _currentVm;
        if (!IsTextMode(vm) || TextEditor.Document == null) return;
        if (lineNumber < 1 || lineNumber > TextEditor.Document.LineCount) return;

        PruneDeletedBookmarks(vm);

        var existing = vm.BookmarkAnchors.FirstOrDefault(a => !a.IsDeleted && a.Line == lineNumber);
        if (existing != null)
        {
            vm.BookmarkAnchors.Remove(existing);
            SetStatus($"Bookmark removed from line {lineNumber}");
        }
        else
        {
            var docLine = TextEditor.Document.GetLineByNumber(lineNumber);
            var anchor = TextEditor.Document.CreateAnchor(docLine.Offset);
            anchor.SurviveDeletion = false;
            vm.BookmarkAnchors.Add(anchor);
            SetStatus($"Bookmark set at line {lineNumber}");
        }

        _bookmarkMargin?.SetBookmarks(vm.BookmarkAnchors.ToList());
    }

    private void OnNextBookmark()
    {
        if (!IsActiveEditorHost() || !IsTextMode(_currentVm)) return;
        var lines = GetBookmarkedLines(_currentVm);
        if (lines.Count == 0) return;

        int currentLine = TextEditor.TextArea.Caret.Line;
        var next = lines.FirstOrDefault(b => b > currentLine);
        if (next == 0) next = lines[0]; // wrap around
        GoToLine(next);
    }

    private void OnPrevBookmark()
    {
        if (!IsActiveEditorHost() || !IsTextMode(_currentVm)) return;
        var lines = GetBookmarkedLines(_currentVm);
        if (lines.Count == 0) return;

        int currentLine = TextEditor.TextArea.Caret.Line;
        var prev = lines.LastOrDefault(b => b < currentLine);
        if (prev == 0) prev = lines[^1]; // wrap around
        GoToLine(prev);
    }

    private static List<int> GetBookmarkedLines(EditorTabViewModel vm)
    {
        PruneDeletedBookmarks(vm);
        return vm.BookmarkAnchors
            .Where(a => !a.IsDeleted)
            .Select(a => a.Line)
            .Distinct()
            .OrderBy(l => l)
            .ToList();
    }

    private static void PruneDeletedBookmarks(EditorTabViewModel vm)
    {
        for (var i = vm.BookmarkAnchors.Count - 1; i >= 0; i--)
        {
            if (vm.BookmarkAnchors[i].IsDeleted)
                vm.BookmarkAnchors.RemoveAt(i);
        }
    }

    // --- Minimap ---
    private void UpdateMinimapVisibility(bool visible)
    {
        if (visible && IsTextMode(_currentVm) && GetCurrentFeatureGate().MinimapEnabled)
        {
            MinimapColumn.Width = new GridLength(100);
            DocumentMap.Visibility = Visibility.Visible;
            DocumentMap.AttachEditor(TextEditor);
        }
        else
        {
            MinimapColumn.Width = new GridLength(0);
            DocumentMap.Visibility = Visibility.Collapsed;
            DocumentMap.DetachEditor();
        }
    }

    // --- Auto-Reload / Log Tailing & External Change Notification ---
    private void UpdateAutoReload(bool enabled)
    {
        if (!IsActiveEditorHost()) return;
        if (!enabled)
            _externalReloadCoordinator.Cancel();

        if (!string.IsNullOrEmpty(_currentVm?.FilePath) && IsTextMode(_currentVm))
            _fileWatcher.StartWatching(_currentVm.FilePath);
        else
            _fileWatcher.StopWatching();
    }

    private async void OnFileWatcherChanged(object? sender, string filePath)
    {
        if (_mainViewModel?.IsAutoReloadEnabled == true)
        {
            await _externalReloadCoordinator.NotifyAsync(filePath);
            return;
        }

        await NotifyExternalFileChangeAsync(filePath);
    }

    private Task NotifyExternalFileChangeAsync(string filePath)
    {
        return _externalWarningDebouncer.RunAsync(async cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Dispatcher.InvokeAsync(async () =>
            {
                var vm = _currentVm;
                if (!_isRuntimeAttached ||
                    vm == null ||
                    !IsTextMode(vm) ||
                    vm.IsSaving ||
                    string.IsNullOrEmpty(vm.FilePath) ||
                    !string.Equals(vm.FilePath, filePath, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(filePath))
                {
                    return;
                }

                DateTime diskWriteTime;
                try
                {
                    diskWriteTime = File.GetLastWriteTimeUtc(filePath);
                }
                catch
                {
                    return;
                }

                if (vm.LastKnownDiskWriteTimeUtc.HasValue && diskWriteTime <= vm.LastKnownDiskWriteTimeUtc.Value)
                    return;

                if (vm.LastNotifiedExternalWriteTimeUtc.HasValue && diskWriteTime <= vm.LastNotifiedExternalWriteTimeUtc.Value)
                    return;

                vm.LastNotifiedExternalWriteTimeUtc = diskWriteTime;
                var message = vm.IsModified
                    ? $"'{vm.FileName}' was modified outside FastEdit.\n\nReload from disk and discard your unsaved changes?"
                    : $"'{vm.FileName}' was modified outside FastEdit.\n\nReload from disk?";

                var choice = _dialogService?.ShowMessage(
                    message,
                    "File Changed Externally",
                    DialogButtons.YesNo,
                    DialogIcon.Warning);

                if (choice == Services.Interfaces.DialogResult.Yes && _fileSystemService != null)
                {
                    try
                    {
                        var content = await _fileSystemService.ReadAllTextAsync(filePath);
                        if (ReferenceEquals(_currentVm, vm))
                        {
                            vm.ReplaceContentFromDisk(content);
                            SetStatus($"Reloaded: {vm.FileName}");
                        }
                    }
                    catch (Exception ex)
                    {
                        SetStatus($"Could not reload {vm.FileName}: {ex.Message}");
                    }
                }
                else
                {
                    SetStatus($"External change ignored: {vm.FileName}");
                }
            });
        });
    }

    private EditorTabViewModel? ResolveAutoReloadTab(string filePath)
    {
        var vm = _currentVm;
        if (vm == null ||
            !IsTextMode(vm) ||
            !string.Equals(vm.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
            return null;
        return vm;
    }

    private bool ConfirmExternalReload(EditorTabViewModel vm)
    {
        var result = _dialogService!.ShowMessage(
            $"{vm.FileName} changed on disk. Reload it and discard your unsaved changes?",
            "File Changed",
            DialogButtons.YesNo,
            DialogIcon.Warning);
        return result == Services.Interfaces.DialogResult.Yes;
    }

    private bool CanAutoReloadPath(string filePath) =>
        _isRuntimeAttached &&
        _mainViewModel?.IsAutoReloadEnabled == true &&
        IsTextMode(_currentVm) &&
        string.Equals(_currentVm.FilePath, filePath, StringComparison.OrdinalIgnoreCase);

    private bool IsActiveEditorHost()
    {
        if (Window.GetWindow(this) is MainWindow mainWindow &&
            mainWindow.ActiveEditorHost is { } activeHost)
        {
            return ReferenceEquals(activeHost, this);
        }

        return _mainViewModel?.SelectedTab != null && _mainViewModel.SelectedTab == _currentVm;
    }

    private static bool IsBinaryMode([NotNullWhen(true)] EditorTabViewModel? vm) => vm?.Mode == FileOpenMode.Binary;

    private static bool IsTextMode([NotNullWhen(true)] EditorTabViewModel? vm) => vm?.Mode == FileOpenMode.Text;

    private EditorFeatureGate GetCurrentFeatureGate()
    {
        return _currentVm == null
            ? EditorFeatureGatePolicy.Create(FileOpenMode.Text, fileSize: 0)
            : EditorFeatureGatePolicy.Create(_currentVm.Mode, _currentVm.FileSize);
    }

    private bool CanUseTextFeature(Func<EditorFeatureGate, bool> isEnabled)
    {
        return IsActiveEditorHost() &&
               IsTextMode(_currentVm) &&
               isEnabled(GetCurrentFeatureGate());
    }

    private void OnThemeChanged(object? sender, ThemeDefinition theme)
    {
        Dispatcher.Invoke(() =>
        {
            ApplyEditorThemeBrushes();
            ApplySearchPanelMarkerBrush();
            ApplySyntaxThemeColors(theme);
            DocumentMap.RefreshTheme();
            _bookmarkMargin?.InvalidateVisual();
            HexEditor.OnThemeChanged();
        });
    }

    private void ApplySyntaxThemeColors(ThemeDefinition theme)
    {
        if (TextEditor.SyntaxHighlighting == null) return;

        var syntax = theme.SyntaxColors;
        var colorMap = BuildSyntaxColorMap(syntax);

        foreach (var namedColor in TextEditor.SyntaxHighlighting.NamedHighlightingColors)
        {
            if (colorMap.TryGetValue(namedColor.Name, out var hex))
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                namedColor.Foreground = new ICSharpCode.AvalonEdit.Highlighting.SimpleHighlightingBrush(color);
            }
        }

        // Force refresh
        TextEditor.SyntaxHighlighting = TextEditor.SyntaxHighlighting;
    }

    private static Dictionary<string, string> BuildSyntaxColorMap(SyntaxTheme syntax)
    {
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Universal
            ["Comment"] = syntax.Comment,
            ["String"] = syntax.String,
            ["Char"] = syntax.String,
            ["Character"] = syntax.String,
            ["NumberLiteral"] = syntax.Number,
            ["Digits"] = syntax.Number,
            ["Number"] = syntax.Number,
            ["Preprocessor"] = syntax.Preprocessor,
            ["MethodCall"] = syntax.Function,

            // C#
            ["ValueTypeKeywords"] = syntax.Keyword,
            ["ReferenceTypeKeywords"] = syntax.Type,
            ["Keywords"] = syntax.Keyword,
            ["GotoKeywords"] = syntax.Keyword,
            ["ContextKeywords"] = syntax.Keyword,
            ["ExceptionKeywords"] = syntax.Keyword,
            ["CheckedKeyword"] = syntax.Keyword,
            ["UnsafeKeywords"] = syntax.Keyword,
            ["OperatorKeywords"] = syntax.Operator,
            ["ParameterModifiers"] = syntax.Keyword,
            ["Modifiers"] = syntax.Keyword,
            ["Visibility"] = syntax.Keyword,
            ["NamespaceKeywords"] = syntax.Keyword,
            ["GetSetAddRemove"] = syntax.Keyword,
            ["TrueFalse"] = syntax.Constant,
            ["TypeKeywords"] = syntax.Type,
            ["SemanticKeywords"] = syntax.Keyword,
            ["NullOrValueKeywords"] = syntax.Constant,
            ["ThisOrBaseReference"] = syntax.Keyword,
            ["StringInterpolation"] = syntax.String,
            ["Punctuation"] = syntax.Operator,

            // JavaScript
            ["JavaScriptKeyWords"] = syntax.Keyword,
            ["JavaScriptIntrinsics"] = syntax.Type,
            ["JavaScriptLiterals"] = syntax.Constant,
            ["JavaScriptGlobalFunctions"] = syntax.Function,
            ["Regex"] = syntax.String,

            // JSON
            ["FieldName"] = syntax.Variable,
            ["Bool"] = syntax.Constant,
            ["Null"] = syntax.Constant,

            // Python
            // (Comment, String, MethodCall, NumberLiteral, Keywords already mapped)

            // XML / HTML
            ["XmlTag"] = syntax.Tag,
            ["HtmlTag"] = syntax.Tag,
            ["Tags"] = syntax.Tag,
            ["AttributeName"] = syntax.AttributeName,
            ["Attributes"] = syntax.AttributeName,
            ["AttributeValue"] = syntax.AttributeValue,
            ["CData"] = syntax.String,
            ["DocType"] = syntax.Preprocessor,
            ["XmlDeclaration"] = syntax.Preprocessor,
            ["Entity"] = syntax.Constant,
            ["BrokenEntity"] = syntax.Constant,
            ["EntityReference"] = syntax.Constant,
            ["Entities"] = syntax.Constant,
            ["ScriptTag"] = syntax.Tag,
            ["JavaScriptTag"] = syntax.Tag,
            ["JScriptTag"] = syntax.Tag,
            ["VBScriptTag"] = syntax.Tag,
            ["UnknownScriptTag"] = syntax.Tag,
            ["Slash"] = syntax.Tag,
            ["Assignment"] = syntax.Operator,
            ["UnknownAttribute"] = syntax.AttributeName,

            // PowerShell
            ["Variable"] = syntax.Variable,
            ["Command"] = syntax.Function,
            ["Operators"] = syntax.Operator,

            // C++
            ["BooleanConstants"] = syntax.Constant,
            ["CompoundKeywords"] = syntax.Keyword,
            ["ControlFlow"] = syntax.Keyword,
            ["ExceptionHandling"] = syntax.Keyword,
            ["Friend"] = syntax.Keyword,
            ["JumpKeywords"] = syntax.Keyword,
            ["LoopKeywords"] = syntax.Keyword,
            ["Namespace"] = syntax.Type,
            ["This"] = syntax.Keyword,

            // Java
            ["AccessKeywords"] = syntax.Keyword,
            ["AccessModifiers"] = syntax.Keyword,
            ["CommentTags"] = syntax.Comment,
            ["ExceptionHandlingStatements"] = syntax.Keyword,
            ["IterationStatements"] = syntax.Keyword,
            ["JavaDocTags"] = syntax.Comment,
            ["JumpStatements"] = syntax.Keyword,
            ["Literals"] = syntax.Constant,
            ["Package"] = syntax.Type,
            ["SelectionStatements"] = syntax.Keyword,
            ["ValueTypes"] = syntax.Type,
            ["Void"] = syntax.Type,

            // CSS
            ["Selector"] = syntax.Tag,
            ["Class"] = syntax.Type,
            ["Property"] = syntax.AttributeName,
            ["Value"] = syntax.AttributeValue,
            ["Colon"] = syntax.Operator,
            ["CurlyBraces"] = syntax.Operator,

            // Shared across languages
            ["MethodName"] = syntax.Function,   // C++, Java
            ["ReferenceTypes"] = syntax.Type,   // PowerShell, Java
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _externalReloadCoordinator.Cancel();
        _externalWarningDebouncer.Cancel();
        SaveCollapsedFolds(e.OldValue as EditorTabViewModel);
        var incomingVm = e.NewValue as EditorTabViewModel;
        EditorStateTransitionCoordinator.Transition(
            e.OldValue as EditorTabViewModel,
            incomingVm,
            SaveStateToViewModel,
            vm =>
            {
                vm.PropertyChanged -= OnViewModelPropertyChanged;
                InvalidatePendingStateRestore();
            },
            vm =>
            {
                _currentVm = vm;
                vm.PropertyChanged += OnViewModelPropertyChanged;
                UpdateEditor(vm);
            },
            ScheduleStateRestore);
        if (incomingVm == null)
            _currentVm = null;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not EditorTabViewModel vm) return;

        if (e.PropertyName == nameof(EditorTabViewModel.Content))
        {
            InvalidatePendingStateRestore();
        }
        else if (e.PropertyName == nameof(EditorTabViewModel.Mode))
        {
            InvalidatePendingStateRestore();
            UpdateEditor(vm);
        }
        else if (e.PropertyName == nameof(EditorTabViewModel.SyntaxLanguage) && IsTextMode(vm))
        {
            var featureGate = EditorFeatureGatePolicy.Create(vm.Mode, vm.FileSize);
            ApplyTextFeatureGate(vm, featureGate);
        }
    }

    private void ApplyEditorThemeBrushes()
    {
        ApplyBrushesToEditor(TextEditor);
        if (SplitEditor != null)
            ApplyBrushesToEditor(SplitEditor);
    }

    private void ApplyBrushesToEditor(ICSharpCode.AvalonEdit.TextEditor editor)
    {
        if (TryFindResource("EditorSelectionBackgroundBrush") is Brush selBg)
            editor.TextArea.SelectionBrush = selBg;
        if (TryFindResource("EditorSelectionForegroundBrush") is Brush selFg)
            editor.TextArea.SelectionForeground = selFg;

        if (TryFindResource("EditorCurrentLineBackgroundBrush") is Brush lineBg)
        {
            editor.TextArea.TextView.CurrentLineBackground = lineBg;
            editor.TextArea.TextView.CurrentLineBorder = new Pen(lineBg, 0);
        }
    }

    private void ApplySearchPanelMarkerBrush()
    {
        if (_searchPanel == null) return;
        if (TryFindResource("AccentBrush") is SolidColorBrush accent)
        {
            var markerBrush = new SolidColorBrush(accent.Color) { Opacity = 0.3 };
            markerBrush.Freeze();
            _searchPanel.MarkerBrush = markerBrush;
        }
    }

    private void TextEditor_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            if (_mainViewModel == null) return;

            if (e.Delta > 0)
                _mainViewModel.ZoomInCommand.Execute(null);
            else
                _mainViewModel.ZoomOutCommand.Execute(null);

            e.Handled = true;
        }
    }

    private void UpdateEditor(EditorTabViewModel vm)
    {
        if (IsBinaryMode(vm))
            ShowBinaryEditor(vm);
        else if (!IsTextMode(vm))
            ShowNoEditor();
        else
            ShowTextEditor(vm);
    }

    internal void ApplyExternalReloadContent(
        EditorTabViewModel vm,
        string content)
    {
        if (!ReferenceEquals(_currentVm, vm) || !IsTextMode(vm))
            return;

        InvalidatePendingStateRestore();
        vm.ReplaceContentFromDisk(content);
        TextEditor.ScrollToEnd();
    }

    private void ShowBinaryEditor(EditorTabViewModel vm)
    {
        TextEditor.Visibility = Visibility.Collapsed;
        HexEditor.Visibility = Visibility.Visible;
        HexEditor.DataContext = vm;

        Panel.SetZIndex(HexEditor, 1);
        Panel.SetZIndex(TextEditor, 0);
        DisableTextEditorFeatures();
    }

    private void ShowNoEditor()
    {
        TextEditor.Visibility = Visibility.Collapsed;
        HexEditor.Visibility = Visibility.Collapsed;

        Panel.SetZIndex(TextEditor, 0);
        Panel.SetZIndex(HexEditor, 0);
        DisableTextEditorFeatures();
    }

    private void DisableTextEditorFeatures()
    {
        UninstallFolding();
        DocumentMap.DetachEditor();
        _externalReloadCoordinator.Cancel();
        _fileWatcher.StopWatching();
    }

    private void ShowTextEditor(EditorTabViewModel vm)
    {
        HexEditor.Visibility = Visibility.Collapsed;
        TextEditor.Visibility = Visibility.Visible;

        Panel.SetZIndex(TextEditor, 1);
        Panel.SetZIndex(HexEditor, 0);

        // Swap per-tab TextDocument in O(1) to preserve Undo/Redo, bookmarks, and avoid copying text
        var doc = vm.GetOrCreateTextDocument();
        if (!ReferenceEquals(TextEditor.Document, doc))
        {
            TextEditor.TextChanged -= TextEditor_TextChanged;
            TextEditor.Document = doc;
        }

        if (SplitEditor != null && SplitEditor.Visibility == Visibility.Visible)
            SyncSplitEditorFromPrimary();

        ApplyIndentSettings(vm);
        AttachTextEditorHandlers();

        var featureGate = EditorFeatureGatePolicy.Create(vm.Mode, vm.FileSize);
        ApplyTextFeatureGate(vm, featureGate);
        UpdateAutoReloadForTab(vm);
        _bookmarkMargin?.SetBookmarks(vm.BookmarkAnchors.ToList());
    }

    private void ApplyIndentSettings(EditorTabViewModel vm)
    {
        var defaultUseTabs = _settingsService?.UseTabs ?? false;
        var defaultTabSize = _settingsService?.TabSize is > 0 and <= 16 ? _settingsService.TabSize : 4;
        var indentResult = IndentDetector.Detect(TextEditor.Document, defaultUseTabs, defaultTabSize);
        TextEditor.Options.ConvertTabsToSpaces = !indentResult.UseTabs;
        TextEditor.Options.IndentationSize = indentResult.IndentSize;
        vm.IndentInfo = indentResult.UseTabs ? "Tabs" : $"Spaces: {indentResult.IndentSize}";
    }

    private void AttachTextEditorHandlers()
    {
        TextEditor.TextChanged -= TextEditor_TextChanged;
        TextEditor.TextChanged += TextEditor_TextChanged;
        TextEditor.TextArea.Caret.PositionChanged -= Caret_PositionChanged;
        TextEditor.TextArea.Caret.PositionChanged += Caret_PositionChanged;
    }

    private void ApplyTextFeatureGate(EditorTabViewModel vm, EditorFeatureGate featureGate)
    {
        TextEditor.SyntaxHighlighting = featureGate.SyntaxHighlightingEnabled
            ? GetHighlightingForLanguage(vm.SyntaxLanguage)
            : null;

        if (featureGate.SyntaxHighlightingEnabled && _themeService?.CurrentTheme != null)
            ApplySyntaxThemeColors(_themeService.CurrentTheme);

        if (SplitEditor != null && SplitEditor.Visibility == Visibility.Visible)
            SplitEditor.SyntaxHighlighting = TextEditor.SyntaxHighlighting;

        ApplyEditorThemeBrushes();
        UpdateIndentGuides(_mainViewModel?.IsIndentGuidesEnabled == true);
        UpdateCodeFolding(featureGate);
        UpdateMinimapVisibility(_mainViewModel?.IsMinimapVisible == true && featureGate.MinimapEnabled);
        ClearDisabledFeatureRenderers(featureGate);
    }

    private void UpdateCodeFolding(EditorFeatureGate featureGate)
    {
        if (_mainViewModel?.IsFoldingEnabled == true && featureGate.FoldingEnabled)
            InstallFolding();
    }

    private void ClearDisabledFeatureRenderers(EditorFeatureGate featureGate)
    {
        if (!featureGate.OccurrenceHighlightingEnabled)
            _occurrenceRenderer?.Clear();

        if (!featureGate.BracketMatchingEnabled)
            _bracketRenderer?.SetHighlight(null);
    }

    private void UpdateAutoReloadForTab(EditorTabViewModel vm)
    {
        _externalReloadCoordinator.Cancel();
        _externalWarningDebouncer.Cancel();
        if (!string.IsNullOrEmpty(vm.FilePath))
            _fileWatcher.StartWatching(vm.FilePath);
        else
            _fileWatcher.StopWatching();
    }

    private async void TextEditor_TextChanged(object? sender, EventArgs e)
    {
        var vm = _currentVm;
        if (IsTextMode(vm) && !vm.IsUpdatingDocumentFromContent)
        {
            vm.NotifyDocumentEdited();

            // Refresh filter cache if filters are active
            if (_isRuntimeAttached && _lineFilterService?.HasActiveFilters == true)
                await RefreshLineFiltersAsync();
        }
    }

    private void Caret_PositionChanged(object? sender, EventArgs e)
    {
        if (_currentVm != null)
        {
            _currentVm.Line = TextEditor.TextArea.Caret.Line;
            _currentVm.Column = TextEditor.TextArea.Caret.Column;
        }

        // Debounce breadcrumb update
        _breadcrumbTimer?.Stop();
        _breadcrumbTimer?.Start();
    }

    // --- Occurrence Highlight ---
    private void OnSelectionChangedForOccurrences(object? sender, EventArgs e)
    {
        if (_occurrenceRenderer == null || !IsActiveEditorHost()) return;
        if (!GetCurrentFeatureGate().OccurrenceHighlightingEnabled)
        {
            _occurrenceRenderer.Clear();
            return;
        }

        var selectedText = TextEditor.SelectedText?.Trim();
        if (!string.IsNullOrEmpty(selectedText) && !selectedText.Contains('\n'))
        {
            _occurrenceRenderer.SetHighlightWord(selectedText, TextEditor.Document);
        }
        else
        {
            _occurrenceRenderer.Clear();
        }
    }

    // --- Auto-Complete ---
    private void OnShowCompletion()
    {
        var vm = _currentVm;
        if (vm == null || !CanUseTextFeature(gate => gate.CompletionEnabled)) return;

        var completions = CompletionHelper.GetCompletions(
            vm.SyntaxLanguage,
            TextEditor.Document,
            TextEditor.CaretOffset);

        if (completions.Count == 0) return;

        var wordStart = CompletionHelper.FindWordStart(TextEditor.Document, TextEditor.CaretOffset);
        _completionWindow = new CompletionWindow(TextEditor.TextArea)
        {
            StartOffset = wordStart
        };
        foreach (var item in completions)
            _completionWindow.CompletionList.CompletionData.Add(item);

        _completionWindow.Show();
        _completionWindow.Closed += (s, e) => _completionWindow = null;
    }

    // --- Split View ---
    private void OnToggleSplitView()
    {
        if (!IsActiveEditorHost()) return;

        if (SplitEditor != null && SplitEditor.Visibility == Visibility.Visible)
        {
            SplitEditor.Visibility = Visibility.Collapsed;
            SplitSplitter.Visibility = Visibility.Collapsed;
            SplitRow.Height = new GridLength(0);
        }
        else if (SplitEditor != null)
        {
            SyncSplitEditorFromPrimary();
            SplitEditor.Visibility = Visibility.Visible;
            SplitSplitter.Visibility = Visibility.Visible;
            SplitRow.Height = new GridLength(1, GridUnitType.Star);
        }
    }

    private void SyncSplitEditorFromPrimary()
    {
        if (SplitEditor == null) return;
        SplitEditor.Document = TextEditor.Document;
        SplitEditor.SyntaxHighlighting = TextEditor.SyntaxHighlighting;
        SplitEditor.FontSize = TextEditor.FontSize;
        SplitEditor.FontFamily = TextEditor.FontFamily;
        SplitEditor.ShowLineNumbers = true;
        SplitEditor.WordWrap = TextEditor.WordWrap;
        SplitEditor.Options.ShowTabs = TextEditor.Options.ShowTabs;
        SplitEditor.Options.ShowSpaces = TextEditor.Options.ShowSpaces;
        SplitEditor.Options.ShowEndOfLine = TextEditor.Options.ShowEndOfLine;
        SplitEditor.Options.IndentationSize = TextEditor.Options.IndentationSize;
        SplitEditor.Options.ConvertTabsToSpaces = TextEditor.Options.ConvertTabsToSpaces;
        ApplyBrushesToEditor(SplitEditor);
    }

    // --- Indent Guides ---
    private void UpdateIndentGuides(bool enabled)
    {
        if (_indentGuideRenderer == null) return;
        var effectiveEnabled = enabled && IsTextMode(_currentVm) && GetCurrentFeatureGate().IndentGuidesEnabled;

        if (effectiveEnabled)
        {
            if (!TextEditor.TextArea.TextView.BackgroundRenderers.Contains(_indentGuideRenderer))
                TextEditor.TextArea.TextView.BackgroundRenderers.Add(_indentGuideRenderer);
        }
        else
        {
            TextEditor.TextArea.TextView.BackgroundRenderers.Remove(_indentGuideRenderer);
        }
        TextEditor.TextArea.TextView.InvalidateLayer(_indentGuideRenderer.Layer);
    }

    // --- Breadcrumb Bar ---
    private void UpdateBreadcrumbs()
    {
        var vm = _currentVm;
        if (_mainViewModel?.IsBreadcrumbVisible != true || !IsTextMode(vm))
        {
            BreadcrumbBar.Visibility = Visibility.Collapsed;
            return;
        }

        var caretLine = TextEditor.TextArea.Caret.Line;
        var language = vm.SyntaxLanguage;

        var items = BreadcrumbHelper.GetBreadcrumbs(TextEditor.Document, caretLine, language);

        if (items.Count == 0)
        {
            BreadcrumbBar.Visibility = Visibility.Collapsed;
            return;
        }

        var displayItems = new List<BreadcrumbDisplayItem>();
        for (int i = 0; i < items.Count; i++)
        {
            displayItems.Add(new BreadcrumbDisplayItem
            {
                Name = items[i].Name,
                Kind = items[i].Kind,
                Separator = "›",
                SeparatorVisibility = i == 0 ? Visibility.Collapsed : Visibility.Visible,
                Line = items[i].Line
            });
        }

        BreadcrumbItems.ItemsSource = displayItems;
        BreadcrumbBar.Visibility = Visibility.Visible;
    }

    private void UpdateBreadcrumbVisibility(bool visible)
    {
        if (visible)
            UpdateBreadcrumbs();
        else
            BreadcrumbBar.Visibility = Visibility.Collapsed;
    }

    private void Breadcrumb_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is TextBlock tb && tb.DataContext is BreadcrumbDisplayItem item)
        {
            GoToLine(item.Line);
        }
    }

    // --- Session State Save ---
    public void SaveStateToViewModel()
    {
        if (_currentVm != null)
            SaveStateToViewModel(_currentVm);
    }

    public void RestoreStateFromViewModel()
    {
        if (_currentVm != null)
            RestoreStateFromViewModel(_currentVm);
    }

    private void SaveStateToViewModel(EditorTabViewModel vm)
    {
        if (!ReferenceEquals(_currentVm, vm) ||
            ReferenceEquals(_pendingStateRestoreVm, vm))
            return;

        if (IsBinaryMode(vm))
        {
            HexEditor.CaptureStateToViewModel(vm);
        }
        else if (IsTextMode(vm))
        {
            vm.CursorOffset = TextEditor.CaretOffset;
            vm.ScrollOffset = TextEditor.VerticalOffset;
        }
    }

    private void ScheduleStateRestore(EditorTabViewModel vm)
    {
        if (!IsTextMode(vm) && !IsBinaryMode(vm))
            return;

        var cursorOffset = vm.CursorOffset;
        var scrollOffset = vm.ScrollOffset;
        var hexOffset = vm.HexOffset;
        var bytesPerRow = vm.BytesPerRow;
        var restoreVersion = ++_stateRestoreVersion;
        _pendingStateRestoreVm = vm;
        _ = Dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (restoreVersion != _stateRestoreVersion ||
                    !ReferenceEquals(_pendingStateRestoreVm, vm) ||
                    !ReferenceEquals(_currentVm, vm))
                {
                    return;
                }

                try
                {
                    RestoreStateFromViewModel(
                        vm,
                        cursorOffset,
                        scrollOffset,
                        hexOffset,
                        bytesPerRow);
                }
                finally
                {
                    if (restoreVersion == _stateRestoreVersion)
                        _pendingStateRestoreVm = null;
                }
            }),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void InvalidatePendingStateRestore()
    {
        _stateRestoreVersion++;
        _pendingStateRestoreVm = null;
    }

    private void RestoreStateFromViewModel(EditorTabViewModel vm)
    {
        RestoreStateFromViewModel(
            vm,
            vm.CursorOffset,
            vm.ScrollOffset,
            vm.HexOffset,
            vm.BytesPerRow);
    }

    private void RestoreStateFromViewModel(
        EditorTabViewModel vm,
        int cursorOffset,
        double scrollOffset,
        long hexOffset,
        int bytesPerRow)
    {
        if (!ReferenceEquals(_currentVm, vm))
            return;

        if (IsBinaryMode(vm))
        {
            HexEditor.ApplyStateFromViewModel(
                vm,
                hexOffset,
                scrollOffset,
                bytesPerRow);
        }
        else if (IsTextMode(vm))
        {
            TextEditor.CaretOffset =
                EditorStateTransitionCoordinator.ClampCursorOffset(
                    cursorOffset,
                    TextEditor.Document.TextLength);
            TextEditor.ScrollToVerticalOffset(
                EditorStateTransitionCoordinator.ClampScrollOffset(
                    scrollOffset));
        }
    }

    private static IHighlightingDefinition? GetHighlightingForLanguage(string language)
    {
        var definitionName = HighlightingDefinitionNameResolver.Resolve(language);
        return definitionName == null ? null : HighlightingManager.Instance.GetDefinition(definitionName);
    }
}
