using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FastEdit.Helpers;
using FastEdit.Infrastructure;
using FastEdit.Services.Interfaces;
using FastEdit.Theming;

namespace FastEdit.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IFileService _fileService;
    private readonly IThemeService _themeService;
    private readonly ISettingsService _settingsService;
    private readonly IDialogService _dialogService;
    private readonly IFileSystemService _fileSystemService;
    private readonly IEditorTabFactory _tabFactory;
    private readonly IWorkspaceService _workspaceService;
    private readonly DocumentSessionCoordinator _sessionCoordinator;
    private bool _isInitializing = true;
    private int _gitBranchRequestVersion;

    [ObservableProperty]
    private ObservableCollection<EditorTabViewModel> _tabs = new();

    [ObservableProperty]
    private EditorTabViewModel? _selectedTab;

    [ObservableProperty]
    private FileTreeViewModel _fileTree;

    [ObservableProperty]
    private string _currentThemeName = "Dark";

    [ObservableProperty]
    private IReadOnlyList<ThemeDefinition> _availableThemes;

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    private ObservableCollection<string> _recentFiles = new();

    [ObservableProperty]
    private ObservableCollection<string> _savedSessions = new();

    [ObservableProperty]
    private bool _isWordWrapEnabled;

    [ObservableProperty]
    private bool _isWhitespaceVisible;

    [ObservableProperty]
    private double _editorFontSize = 14;

    [ObservableProperty]
    private bool _isFoldingEnabled = true;

    [ObservableProperty]
    private bool _isMinimapVisible;

    [ObservableProperty]
    private bool _isAutoReloadEnabled;

    [ObservableProperty]
    private string _lineEnding = "CRLF";

    [ObservableProperty]
    private bool _isIndentGuidesEnabled = true;

    [ObservableProperty]
    private bool _isBreadcrumbVisible = true;

    [ObservableProperty]
    private bool _isCommandRunnerVisible;

    [ObservableProperty]
    private bool _isExplorerVisible = true;

    [ObservableProperty]
    private bool _isZenMode;

    [ObservableProperty]
    private string _gitBranch = "";

    [ObservableProperty]
    private EditorTabViewModel? _secondaryTab;

    [ObservableProperty]
    private bool _isSideBySideMode;

    [ObservableProperty]
    private bool _isFilterPanelVisible;

    // Events for editor-specific actions
    public event Action? FindRequested;
    public event Action? ReplaceRequested;
    public event Action<int>? GoToLineRequested;
    public event Action? DuplicateLineRequested;
    public event Action<bool>? MoveLineRequested; // true = up
    public event Action? FormatDocumentRequested;
    public event Action? MinifyDocumentRequested;
    public event Action? ToggleBookmarkRequested;
    public event Action? NextBookmarkRequested;
    public event Action? PrevBookmarkRequested;
    public event Action? FindInFilesRequested;
    public event Action? CompareFilesRequested;
    public event Action? CommandPaletteRequested;
    public event Action? ShowCompletionRequested;
    public event Action? OpenSettingsRequested;
    public event Action? ToggleSplitViewRequested;
    public event Action<TextToolOperation>? TextToolRequested;
    public event Action? PrintRequested;
    public event Action? SelectNextOccurrenceRequested;
    public event Action? SelectAllOccurrencesRequested;
    public event Action? MacroStartRecordingRequested;
    public event Action? MacroStopRecordingRequested;
    public event Action<int>? MacroPlaybackRequested;
    public event Action? ToggleFilterPanelRequested;
    public event Action? EditorStateCaptureRequested;
    public event Action? CheckForUpdatesRequested;
    public bool HasUnresolvedSessionEntries =>
        _sessionCoordinator.ShutdownRestoreStatus.RequiresCarryForward;

    public MainViewModel(
        IFileService fileService,
        IThemeService themeService,
        ISettingsService settingsService,
        IDialogService dialogService,
        IFileSystemService fileSystemService,
        IEditorTabFactory tabFactory,
        IWorkspaceService workspaceService,
        DocumentSessionCoordinator sessionCoordinator,
        FileTreeViewModel fileTree)
    {
        _fileService = fileService;
        _themeService = themeService;
        _settingsService = settingsService;
        _dialogService = dialogService;
        _fileSystemService = fileSystemService;
        _tabFactory = tabFactory;
        _workspaceService = workspaceService;
        _sessionCoordinator = sessionCoordinator;
        _fileTree = fileTree;
        _availableThemes = themeService.AvailableThemes;
        _currentThemeName = themeService.CurrentTheme?.Name ?? "Dark";

        // Restore settings
        _isWordWrapEnabled = settingsService.WordWrapEnabled;
        _isWhitespaceVisible = settingsService.ShowWhitespace;
        _isFoldingEnabled = settingsService.FoldingEnabled ?? true;
        _isMinimapVisible = settingsService.MinimapVisible;
        _isAutoReloadEnabled = settingsService.AutoReloadEnabled;
        _isIndentGuidesEnabled = settingsService.IndentGuidesEnabled ?? true;
        _isBreadcrumbVisible = settingsService.BreadcrumbVisible ?? true;
        _editorFontSize = settingsService.EditorFontSize > 0 ? settingsService.EditorFontSize : 14;

        foreach (var path in settingsService.RecentFiles)
            _recentFiles.Add(path);

        RefreshSavedSessions();

        // Wire up file tree events
        FileTree.FileOpenRequested += OnFileOpenRequested;

        _isInitializing = false;
    }

    public void RefreshSavedSessions()
    {
        SavedSessions.Clear();
        var names = _workspaceService.GetSavedSessionNames();
        if (names == null) return;
        foreach (var name in names)
            SavedSessions.Add(name);
    }

    private async void OnFileOpenRequested(object? sender, string filePath)
    {
        await OpenFileAsync(filePath);
    }

    [RelayCommand]
    private async Task OpenFileAsync(string? filePath = null)
    {
        filePath ??= _dialogService.ShowOpenFileDialog(filter: EditorTabViewModel.FileDialogFilters);
        if (string.IsNullOrEmpty(filePath)) return;
        filePath = NormalizeFilePath(filePath);

        var existingTab = Tabs.FirstOrDefault(t =>
            !string.IsNullOrEmpty(t.FilePath) &&
            HasSameOpenIdentity(t.FilePath, filePath));
        if (existingTab != null)
        {
            SelectedTab = existingTab;
            return;
        }

        try
        {
            var tab = _tabFactory.Create();
            var fileName = Path.GetFileName(filePath);
            var indexProgress = new Progress<double>(progress =>
                StatusText = EditorStatusFormatter.FormatLargeFileIndexingStatus(fileName, progress));
            await tab.LoadFileAsync(filePath, indexProgress);

            Tabs.Add(tab);
            SelectedTab = tab;

            AddToRecentFiles(filePath);
            StatusText = tab.Mode == FileOpenMode.LargeText
                ? EditorStatusFormatter.FormatTabStatus(tab)
                : $"Opened: {fileName}";
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (SelectedTab == null) return;

        try
        {
            if (SelectedTab.Mode == FileOpenMode.LargeText)
            {
                StatusText = "Large file viewer is read-only; original file unchanged.";
                return;
            }

            if (await SelectedTab.SaveDocumentAsync())
                StatusText = $"Saved: {SelectedTab.FileName}";
        }
        catch (Exception ex)
        {
            StatusText = $"Error saving: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SaveAsAsync()
    {
        if (SelectedTab == null) return;

        try
        {
            if (await SelectedTab.SaveDocumentAsAsync())
                StatusText = $"Saved: {SelectedTab.FileName}";
        }
        catch (Exception ex)
        {
            StatusText = $"Error saving: {ex.Message}";
        }
    }

    [RelayCommand]
    private void Find() => FindRequested?.Invoke();

    [RelayCommand]
    private void Replace() => ReplaceRequested?.Invoke();

    [RelayCommand]
    private void Print() => PrintRequested?.Invoke();

    [RelayCommand]
    private void SelectNextOccurrence()
    {
        if (!IsSelectedTabFeatureEnabled(gate => gate.OccurrenceHighlightingEnabled))
            return;

        SelectNextOccurrenceRequested?.Invoke();
    }

    [RelayCommand]
    private void SelectAllOccurrences()
    {
        if (!IsSelectedTabFeatureEnabled(gate => gate.OccurrenceHighlightingEnabled))
            return;

        SelectAllOccurrencesRequested?.Invoke();
    }

    [RelayCommand]
    private void MacroStartRecording() => MacroStartRecordingRequested?.Invoke();

    [RelayCommand]
    private void MacroStopRecording() => MacroStopRecordingRequested?.Invoke();

    [RelayCommand]
    private void MacroPlayback() => MacroPlaybackRequested?.Invoke(1);

    [RelayCommand]
    private void MacroPlaybackMultiple() => MacroPlaybackRequested?.Invoke(0); // 0 = prompt for count

    [RelayCommand]
    private void GoToLine()
    {
        if (SelectedTab == null) return;
        if (SelectedTab.Mode == FileOpenMode.Binary || SelectedTab.Mode == FileOpenMode.LargeText)
        {
            GoToLineRequested?.Invoke(SelectedTab.Line);
            return;
        }
        if (!IsTextCommandAvailable()) return;
        GoToLineRequested?.Invoke(SelectedTab.Line);
    }

    [RelayCommand]
    private void ToggleWordWrap() => IsWordWrapEnabled = !IsWordWrapEnabled;

    partial void OnIsWordWrapEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _settingsService.WordWrapEnabled = value;
        StatusText = value ? "Word Wrap: On" : "Word Wrap: Off";
    }

    [RelayCommand]
    private void ToggleWhitespace() => IsWhitespaceVisible = !IsWhitespaceVisible;

    partial void OnIsWhitespaceVisibleChanged(bool value)
    {
        if (_isInitializing) return;
        _settingsService.ShowWhitespace = value;
        StatusText = value ? "Whitespace: Visible" : "Whitespace: Hidden";
    }

    [RelayCommand]
    private void ZoomIn()
    {
        EditorFontSize = Math.Min(EditorFontSize + 2, 72);
        _settingsService.EditorFontSize = EditorFontSize;
        StatusText = $"Zoom: {EditorFontSize:0}pt";
    }

    [RelayCommand]
    private void ZoomOut()
    {
        EditorFontSize = Math.Max(EditorFontSize - 2, 8);
        _settingsService.EditorFontSize = EditorFontSize;
        StatusText = $"Zoom: {EditorFontSize:0}pt";
    }

    [RelayCommand]
    private void ResetZoom()
    {
        EditorFontSize = 14;
        _settingsService.EditorFontSize = 14;
        StatusText = "Zoom: Reset";
    }

    [RelayCommand]
    private void DuplicateLine()
    {
        if (IsTextCommandAvailable())
            DuplicateLineRequested?.Invoke();
    }

    [RelayCommand]
    private void MoveLineUp()
    {
        if (IsTextCommandAvailable())
            MoveLineRequested?.Invoke(true);
    }

    [RelayCommand]
    private void MoveLineDown()
    {
        if (IsTextCommandAvailable())
            MoveLineRequested?.Invoke(false);
    }

    [RelayCommand]
    private void FormatDocument()
    {
        if (IsTextCommandAvailable())
            FormatDocumentRequested?.Invoke();
    }

    [RelayCommand]
    private void MinifyDocument()
    {
        if (IsTextCommandAvailable())
            MinifyDocumentRequested?.Invoke();
    }

    [RelayCommand] private void TextToUpperCase() => RequestTextTool(TextToolOperation.UpperCase);
    [RelayCommand] private void TextToLowerCase() => RequestTextTool(TextToolOperation.LowerCase);
    [RelayCommand] private void TextToTitleCase() => RequestTextTool(TextToolOperation.TitleCase);
    [RelayCommand] private void TextInvertCase() => RequestTextTool(TextToolOperation.InvertCase);
    [RelayCommand] private void TextRemoveDuplicateLines() => RequestTextTool(TextToolOperation.RemoveDuplicateLines);
    [RelayCommand] private void TextSortLinesAsc() => RequestTextTool(TextToolOperation.SortLinesAsc);
    [RelayCommand] private void TextSortLinesDesc() => RequestTextTool(TextToolOperation.SortLinesDesc);
    [RelayCommand] private void TextTrimTrailing() => RequestTextTool(TextToolOperation.TrimTrailing);
    [RelayCommand] private void TextTrimLeading() => RequestTextTool(TextToolOperation.TrimLeading);
    [RelayCommand] private void TextTrimAll() => RequestTextTool(TextToolOperation.TrimAll);
    [RelayCommand] private void TextTabsToSpaces() => RequestTextTool(TextToolOperation.TabsToSpaces);
    [RelayCommand] private void TextSpacesToTabs() => RequestTextTool(TextToolOperation.SpacesToTabs);
    [RelayCommand] private void TextBase64Encode() => RequestTextTool(TextToolOperation.Base64Encode);
    [RelayCommand] private void TextBase64Decode() => RequestTextTool(TextToolOperation.Base64Decode);
    [RelayCommand] private void TextUrlEncode() => RequestTextTool(TextToolOperation.UrlEncode);
    [RelayCommand] private void TextUrlDecode() => RequestTextTool(TextToolOperation.UrlDecode);
    [RelayCommand] private void TextChecksumMd5() => RequestTextTool(TextToolOperation.ComputeMd5);
    [RelayCommand] private void TextChecksumSha1() => RequestTextTool(TextToolOperation.ComputeSha1);
    [RelayCommand] private void TextChecksumSha256() => RequestTextTool(TextToolOperation.ComputeSha256);
    [RelayCommand] private void TextChecksumSha512() => RequestTextTool(TextToolOperation.ComputeSha512);

    [RelayCommand]
    private void ToggleFolding() => IsFoldingEnabled = !IsFoldingEnabled;

    partial void OnIsFoldingEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _settingsService.FoldingEnabled = value;
        StatusText = value ? "Code Folding: On" : "Code Folding: Off";
    }

    [RelayCommand]
    private void ToggleMinimap() => IsMinimapVisible = !IsMinimapVisible;

    partial void OnIsMinimapVisibleChanged(bool value)
    {
        if (_isInitializing) return;
        _settingsService.MinimapVisible = value;
        StatusText = value ? "Minimap: Visible" : "Minimap: Hidden";
    }

    [RelayCommand]
    private void ToggleAutoReload() => IsAutoReloadEnabled = !IsAutoReloadEnabled;

    partial void OnIsAutoReloadEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _settingsService.AutoReloadEnabled = value;
        StatusText = value ? "Auto-Reload: On" : "Auto-Reload: Off";
    }

    [RelayCommand]
    private void ToggleBookmark()
    {
        if (IsTextCommandAvailable())
            ToggleBookmarkRequested?.Invoke();
    }

    [RelayCommand]
    private void NextBookmark()
    {
        if (IsTextCommandAvailable())
            NextBookmarkRequested?.Invoke();
    }

    [RelayCommand]
    private void PrevBookmark()
    {
        if (IsTextCommandAvailable())
            PrevBookmarkRequested?.Invoke();
    }

    [RelayCommand]
    private void FindInFiles() => FindInFilesRequested?.Invoke();

    [RelayCommand]
    private void CompareFiles() => CompareFilesRequested?.Invoke();

    [RelayCommand]
    private void ToggleIndentGuides() => IsIndentGuidesEnabled = !IsIndentGuidesEnabled;

    partial void OnIsIndentGuidesEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _settingsService.IndentGuidesEnabled = value;
        StatusText = value ? "Indent Guides: On" : "Indent Guides: Off";
    }

    [RelayCommand]
    private void ToggleBreadcrumb() => IsBreadcrumbVisible = !IsBreadcrumbVisible;

    partial void OnIsBreadcrumbVisibleChanged(bool value)
    {
        if (_isInitializing) return;
        _settingsService.BreadcrumbVisible = value;
        StatusText = value ? "Breadcrumb Bar: Visible" : "Breadcrumb Bar: Hidden";
    }

    [RelayCommand]
    private void CommandPalette() => CommandPaletteRequested?.Invoke();

    [RelayCommand]
    private void ShowCompletion()
    {
        if (!IsSelectedTabFeatureEnabled(gate => gate.CompletionEnabled))
            return;

        ShowCompletionRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenSettings() => OpenSettingsRequested?.Invoke();

    [RelayCommand]
    private void CheckForUpdates() => CheckForUpdatesRequested?.Invoke();

    [RelayCommand]
    private void ToggleCommandRunner() => IsCommandRunnerVisible = !IsCommandRunnerVisible;

    [RelayCommand]
    private void ToggleZenMode() => IsZenMode = !IsZenMode;

    [RelayCommand]
    private void ToggleExplorer() => IsExplorerVisible = !IsExplorerVisible;

    [RelayCommand]
    private void ToggleFilterPanel() => IsFilterPanelVisible = !IsFilterPanelVisible;

    partial void OnIsFilterPanelVisibleChanged(bool value)
    {
        ToggleFilterPanelRequested?.Invoke();
    }

    partial void OnIsCommandRunnerVisibleChanged(bool value)
    {
        if (_isInitializing) return;
        StatusText = value ? "Terminal: Visible" : "Terminal: Hidden";
    }

    [RelayCommand]
    private void ToggleSplitView()
    {
        if (IsTextCommandAvailable())
            ToggleSplitViewRequested?.Invoke();
    }

    [RelayCommand]
    private void ToggleSideBySide()
    {
        if (IsSideBySideMode)
        {
            CloseSideBySide();
        }
        else if (Tabs.Count >= 2)
        {
            var selectedIndex = SelectedTab != null ? Tabs.IndexOf(SelectedTab) : 0;
            var secondaryIndex = (selectedIndex + 1) % Tabs.Count;
            SecondaryTab = Tabs[secondaryIndex];
            IsSideBySideMode = true;
        }
    }

    public void OpenInSplitView(EditorTabViewModel tab)
    {
        SecondaryTab = tab;
        IsSideBySideMode = true;
    }

    public void CloseSideBySide()
    {
        IsSideBySideMode = false;
        SecondaryTab = null;
    }

    [RelayCommand]
    private void ConvertLineEndings(string? target)
    {
        if (string.IsNullOrEmpty(target)) return;
        if (SelectedTab == null) return;
        if (!IsTextCommandAvailable()) return;

        var targetType = target switch
        {
            "CRLF" => LineEndingType.CRLF,
            "LF" => LineEndingType.LF,
            "CR" => LineEndingType.CR,
            _ => LineEndingType.CRLF
        };

        SelectedTab.Content = LineEndingHelper.Convert(SelectedTab.Content, targetType);
        LineEnding = LineEndingHelper.ToDisplayString(targetType);
        StatusText = $"Converted to {target}";
    }

    [RelayCommand]
    private async Task ChangeEncodingAsync(string? encodingName)
    {
        if (SelectedTab == null || string.IsNullOrEmpty(SelectedTab.FilePath) || string.IsNullOrEmpty(encodingName))
            return;

        if (SelectedTab.IsModified)
        {
            var confirm = _dialogService.ShowMessage(
                $"Re-reading '{SelectedTab.FileName}' with {encodingName} will discard unsaved changes. Continue?",
                "FastEdit - Change Encoding",
                DialogButtons.YesNo,
                DialogIcon.Warning);
            if (confirm != Services.Interfaces.DialogResult.Yes)
                return;
        }

        try
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            var encoding = System.Text.Encoding.GetEncoding(encodingName);
            await SelectedTab.ReloadWithEncodingAsync(encoding);
            StatusText = $"Re-read with {SelectedTab.Encoding}";
        }
        catch (Exception ex)
        {
            StatusText = $"Encoding error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task OpenRecentFileAsync(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        if (!_fileSystemService.FileExists(filePath))
        {
            RecentFiles.Remove(filePath);
            _settingsService.RecentFiles = RecentFiles.ToList();
            StatusText = "File not found — removed from recent list";
            return;
        }
        await OpenFileAsync(filePath);
    }

    [RelayCommand]
    private async Task CloseTabAsync(EditorTabViewModel? tab)
    {
        await CloseTabCoreAsync(tab);
    }

    public async Task CloseTabCoreAsync(EditorTabViewModel? tab)
    {
        tab ??= SelectedTab;
        if (tab == null) return;

        if (tab.IsModified)
        {
            var result = _dialogService.ShowMessage(
                $"Do you want to save changes to '{tab.FileName}'?",
                "FastEdit - Unsaved Changes",
                DialogButtons.YesNoCancel,
                DialogIcon.Warning);

            if (result == Services.Interfaces.DialogResult.Cancel)
                return;

            if (result == Services.Interfaces.DialogResult.Yes)
            {
                try
                {
                    await tab.SaveCommand.ExecuteAsync(null);
                    if (tab.IsModified)
                        return;
                }
                catch (Exception ex)
                {
                    StatusText = $"Error saving {tab.FileName}: {ex.Message}";
                    return;
                }
            }
        }

        var index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);
        tab.Dispose();

        if (SecondaryTab == tab)
            CloseSideBySide();

        if (Tabs.Count > 0)
        {
            SelectedTab = Tabs[Math.Min(index, Tabs.Count - 1)];
        }
        else
        {
            SelectedTab = null;
        }
    }

    [RelayCommand]
    private void ChangeTheme(string themeName)
    {
        _themeService.ApplyTheme(themeName);
        _settingsService.ThemeName = themeName;
        CurrentThemeName = themeName;
    }

    [RelayCommand]
    private void RefreshThemes()
    {
        _themeService.RefreshCustomThemes();
        AvailableThemes = _themeService.AvailableThemes;
        StatusText = "Themes refreshed";
    }

    [RelayCommand]
    private void OpenFolder()
    {
        FileTree.OpenFolderCommand.Execute(null);
    }

    [RelayCommand]
    private void AddFolder()
    {
        var folder = _dialogService.ShowFolderBrowserDialog();
        if (!string.IsNullOrEmpty(folder))
            FileTree.AddRootFolder(folder);
    }

    [RelayCommand]
    private void SaveSessionAs()
    {
        var name = _dialogService.ShowInputDialog("Save Session As", "Session name:");
        if (string.IsNullOrWhiteSpace(name)) return;

        EditorStateCaptureRequested?.Invoke();
        var session = _sessionCoordinator.CreateNamedSession(Tabs, SelectedTab);
        session.Name = name;
        try
        {
            _workspaceService.SaveNamedSession(name, session);
            RefreshSavedSessions();
            StatusText = $"Session saved: {name}";
        }
        catch (Exception ex)
        {
            StatusText = $"Failed to save session '{name}': {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task LoadSession(string? name)
    {
        if (string.IsNullOrEmpty(name)) return;
        SessionData? session;
        try
        {
            session = _workspaceService.LoadNamedSession(name);
        }
        catch (Exception ex)
        {
            StatusText = $"Failed to load session '{name}': {ex.Message}";
            return;
        }

        if (session == null)
        {
            StatusText = $"Session not found: {name}";
            return;
        }

        if (!await ConfirmExitAsync())
            return;

        var workspaceSnapshot = _sessionCoordinator.CaptureWorkspace(Tabs);
        try
        {
            using var stagedSession = await _sessionCoordinator.StageNamedSessionAsync(session);
            if (workspaceSnapshot.HasChanged(Tabs) && !await ConfirmExitAsync())
                return;

            ReplaceTabs(stagedSession.AdoptTabs(), stagedSession.ActiveTabIndex);
            StatusText = $"Session loaded: {name}";
        }
        catch (Exception ex)
        {
            StatusText = $"Failed to load session '{name}': {ex.Message}";
        }
    }

    [RelayCommand]
    private void SaveWorkspace()
    {
        var path = _dialogService.ShowSaveFileDialog("FastEdit Workspace|*.fastedit-workspace");
        if (string.IsNullOrEmpty(path)) return;

        var workspace = new WorkspaceData
        {
            Name = Path.GetFileNameWithoutExtension(path),
            RootFolders = FileTree.RootPaths.ToList()
        };
        try
        {
            _workspaceService.SaveWorkspace(path, workspace);
            StatusText = $"Workspace saved: {workspace.Name}";
        }
        catch (Exception ex)
        {
            StatusText = $"Failed to save workspace: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenWorkspace()
    {
        var path = _dialogService.ShowOpenFileDialog("FastEdit Workspace|*.fastedit-workspace");
        if (string.IsNullOrEmpty(path)) return;

        WorkspaceData? workspace;
        try
        {
            workspace = _workspaceService.LoadWorkspace(path);
        }
        catch (Exception ex)
        {
            StatusText = $"Failed to load workspace: {ex.Message}";
            return;
        }

        if (workspace == null)
        {
            StatusText = "Failed to load workspace";
            return;
        }

        FileTree.SetMultipleRoots(workspace.RootFolders);
        StatusText = $"Workspace loaded: {workspace.Name} ({workspace.RootFolders.Count} folders)";
    }

    private void ReplaceTabs(IReadOnlyList<EditorTabViewModel> replacementTabs, int activeTabIndex)
    {
        var previousTabs = Tabs.ToList();
        CloseSideBySide();
        SelectedTab = null;
        Tabs.Clear();
        foreach (var tab in replacementTabs)
            Tabs.Add(tab);

        if (Tabs.Count > 0)
            SelectedTab = Tabs[Math.Clamp(activeTabIndex, 0, Tabs.Count - 1)];

        foreach (var tab in previousTabs)
            tab.Dispose();
    }

    [RelayCommand]
    private void NewFile()
    {
        var tab = _tabFactory.CreateUntitled();
        tab.FileName = UntitledTabNameAllocator.Allocate(Tabs);

        Tabs.Add(tab);
        SelectedTab = tab;
    }

    public void OpenNewFileAtPath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        filePath = NormalizeFilePath(filePath);

        var existingTab = Tabs.FirstOrDefault(t =>
            !string.IsNullOrEmpty(t.FilePath) &&
            HasSameOpenIdentity(t.FilePath, filePath));
        if (existingTab != null)
        {
            SelectedTab = existingTab;
            return;
        }

        var tab = _tabFactory.CreateUntitled();
        tab.FilePath = filePath;
        tab.FileName = Path.GetFileName(filePath);
        tab.SyntaxLanguage = SyntaxLanguageResolver.Resolve(filePath);
        tab.SetContentBaseline(string.Empty, isModified: false);

        Tabs.Add(tab);
        SelectedTab = tab;
        StatusText = $"New file: {tab.FileName}";
    }

    public void SelectNextTab()
    {
        if (Tabs.Count <= 1 || SelectedTab == null) return;
        var index = Tabs.IndexOf(SelectedTab);
        SelectedTab = Tabs[(index + 1) % Tabs.Count];
    }

    public void SelectPreviousTab()
    {
        if (Tabs.Count <= 1 || SelectedTab == null) return;
        var index = Tabs.IndexOf(SelectedTab);
        SelectedTab = Tabs[(index - 1 + Tabs.Count) % Tabs.Count];
    }

    public void SelectTabByIndex(int zeroBasedIndex)
    {
        if (zeroBasedIndex < 0 || zeroBasedIndex >= Tabs.Count) return;
        SelectedTab = Tabs[zeroBasedIndex];
    }

    public async Task CloseOtherTabsAsync(EditorTabViewModel keepTab)
    {
        var toClose = Tabs.Where(t => !ReferenceEquals(t, keepTab)).ToList();
        foreach (var tab in toClose)
        {
            var countBefore = Tabs.Count;
            await CloseTabCoreAsync(tab);
            if (Tabs.Count == countBefore)
                break; // user cancelled
        }
    }

    public async Task CloseAllTabsAsync()
    {
        var toClose = Tabs.ToList();
        foreach (var tab in toClose)
        {
            var countBefore = Tabs.Count;
            await CloseTabCoreAsync(tab);
            if (Tabs.Count == countBefore)
                break; // user cancelled
        }
    }

    public void SetSelectedTabSyntaxLanguage(string language)
    {
        if (SelectedTab == null || SelectedTab.Mode != FileOpenMode.Text) return;
        SelectedTab.SyntaxLanguage = language;
        StatusText = string.IsNullOrEmpty(language)
            ? "Syntax: Plain Text"
            : $"Syntax: {language}";
    }

    public void SetIndentationPreference(bool useTabs, int tabSize)
    {
        _settingsService.UseTabs = useTabs;
        _settingsService.TabSize = tabSize;
        if (SelectedTab != null && SelectedTab.Mode == FileOpenMode.Text)
            SelectedTab.IndentInfo = useTabs ? "Tabs" : $"Spaces: {tabSize}";
        StatusText = useTabs ? "Indentation: Tabs" : $"Indentation: {tabSize} Spaces";
    }

    partial void OnSelectedTabChanged(EditorTabViewModel? oldValue, EditorTabViewModel? newValue)
    {
        if (oldValue != null)
        {
            oldValue.PropertyChanged -= OnSelectedTabPropertyChanged;
            oldValue.StatusMessageRequested -= OnTabStatusMessageRequested;
        }

        if (newValue != null)
        {
            newValue.PropertyChanged += OnSelectedTabPropertyChanged;
            newValue.StatusMessageRequested += OnTabStatusMessageRequested;
            UpdateStatusForTab(newValue);
            _ = UpdateGitBranchAsync(newValue.FilePath);
        }
        else
        {
            StatusText = "Ready";
            GitBranch = "";
        }
    }

    private void OnTabStatusMessageRequested(string message)
    {
        StatusText = message;
    }

    private void OnSelectedTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not EditorTabViewModel tab)
            return;

        if (e.PropertyName == nameof(EditorTabViewModel.Mode) ||
            e.PropertyName == nameof(EditorTabViewModel.FileSize))
        {
            UpdateStatusForTab(tab, refreshLineEnding: true);
        }
        else if (e.PropertyName == nameof(EditorTabViewModel.Line) ||
                 e.PropertyName == nameof(EditorTabViewModel.Column))
        {
            UpdateStatusForTab(tab, refreshLineEnding: false);
        }
    }

    private void UpdateStatusForTab(EditorTabViewModel tab, bool refreshLineEnding = true)
    {
        StatusText = EditorStatusFormatter.FormatTabStatus(tab);
        if (!refreshLineEnding)
            return;

        if (tab.Mode == FileOpenMode.Text)
        {
            LineEnding = LineEndingHelper.ToDisplayString(LineEndingHelper.Detect(tab.Content));
            return;
        }

        LineEnding = "";
    }

    private void RequestTextTool(TextToolOperation operation)
    {
        if (IsTextCommandAvailable())
            TextToolRequested?.Invoke(operation);
    }

    private bool IsTextCommandAvailable()
    {
        if (SelectedTab == null)
            return true;

        if (SelectedTab.Mode == FileOpenMode.Text)
            return true;

        StatusText = EditorStatusFormatter.FormatTextCommandUnavailable(SelectedTab.Mode);
        return false;
    }

    private bool IsSelectedTabFeatureEnabled(Func<EditorFeatureGate, bool> isEnabled)
    {
        if (SelectedTab == null)
            return false;

        var gate = EditorFeatureGatePolicy.Create(SelectedTab.Mode, SelectedTab.FileSize);
        if (isEnabled(gate))
            return true;

        if (gate.StatusMessage != null)
            StatusText = gate.StatusMessage;

        return false;
    }

    public async Task RestoreSessionAsync()
    {
        using var restoredSession =
            await _sessionCoordinator.RestoreShutdownSessionAsync();
        var adoption = _sessionCoordinator.AdoptRestoredTabs(
            restoredSession,
            Tabs,
            tab => Tabs.Add(tab));
        if (adoption.SelectedTab != null)
            SelectedTab = adoption.SelectedTab;
    }

    public void SaveSession()
    {
        EditorStateCaptureRequested?.Invoke();
        _sessionCoordinator.PersistShutdownSession(Tabs, SelectedTab);
    }

    private async Task UpdateGitBranchAsync(string? filePath)
    {
        var version = Interlocked.Increment(ref _gitBranchRequestVersion);
        try
        {
            var branch = await GitHelper.GetBranchNameAsync(filePath);
            if (version == Volatile.Read(ref _gitBranchRequestVersion))
                GitBranch = branch ?? "";
        }
        catch
        {
            if (version == Volatile.Read(ref _gitBranchRequestVersion))
                GitBranch = "";
        }
    }

    private void AddToRecentFiles(string filePath)
    {
        RecentFiles.Remove(filePath);
        RecentFiles.Insert(0, filePath);
        while (RecentFiles.Count > 10)
            RecentFiles.RemoveAt(RecentFiles.Count - 1);
        _settingsService.AddRecentFile(filePath);
    }

    public bool HasUnsavedChanges()
    {
        return _sessionCoordinator.HasUnsavedChanges(Tabs);
    }

    public async Task<bool> ConfirmExitAsync()
    {
        return await ConfirmUnsavedChangesAsync(recordShutdownDiscards: false);
    }

    public async Task<bool> PrepareForExitAsync()
    {
        _sessionCoordinator.BeginShutdownPreparation();
        return await ConfirmUnsavedChangesAsync(recordShutdownDiscards: true);
    }

    public void CancelExitPreparation()
    {
        _sessionCoordinator.CancelShutdownPreparation();
    }

    private async Task<bool> ConfirmUnsavedChangesAsync(bool recordShutdownDiscards)
    {
        var unsavedTabs = _sessionCoordinator.GetUnsavedTabs(Tabs);
        if (unsavedTabs.Count == 0)
            return true;

        var fileNames = string.Join(", ", unsavedTabs.Select(t => t.FileName));
        var result = _dialogService.ShowMessage(
            $"Do you want to save changes to the following files?\n\n{fileNames}",
            "FastEdit - Unsaved Changes",
            DialogButtons.YesNoCancel,
            DialogIcon.Warning);

        var decision = result switch
        {
            Services.Interfaces.DialogResult.Yes => UnsavedChangesDecision.Save,
            Services.Interfaces.DialogResult.No => UnsavedChangesDecision.Discard,
            _ => UnsavedChangesDecision.Cancel
        };
        var preparation = await _sessionCoordinator.PrepareUnsavedChangesAsync(
            Tabs,
            unsavedTabs,
            decision,
            recordShutdownDiscards);
        if (preparation.FailureMessage != null)
            StatusText = preparation.FailureMessage;
        return preparation.CanContinue;
    }

    public IReadOnlyList<AutoSaveEntry> GetAutoSaveEntries()
    {
        EditorStateCaptureRequested?.Invoke();
        return _sessionCoordinator.CreateAutoSaveEntries(Tabs);
    }

    internal static string NormalizeFilePath(string filePath) =>
        DocumentSessionCoordinator.NormalizeFilePath(filePath);

    internal static bool HasSameOpenIdentity(string firstPath, string secondPath) =>
        DocumentSessionCoordinator.HasSameOpenIdentity(firstPath, secondPath);

    public EditorTabViewModel RecoverTab(AutoSaveEntry entry)
    {
        return _sessionCoordinator.CreateRecoveryTab(entry);
    }

    public TabRecoveryResult RecoverTabs(IReadOnlyList<AutoSaveEntry> entries)
    {
        var recovery = _sessionCoordinator.RecoverTabs(entries, Tabs);
        foreach (var tab in recovery.RecoveredTabs ?? Array.Empty<EditorTabViewModel>())
            Tabs.Add(tab);

        if (recovery.RecoveredTabs?.Count > 0)
            SelectedTab = recovery.RecoveredTabs[0];

        if (!recovery.Success)
        {
            StatusText = $"Recovered {recovery.RecoveredEntryIds.Count} of {entries.Count} files; recovery files were retained.";
        }

        return recovery;
    }
}
