using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using FastEdit.Infrastructure;
using FastEdit.Services.Interfaces;
using FastEdit.ViewModels;
using FastEdit.Views.Controls;
using FastEdit.Views.Dialogs;
using Wpf.Ui.Controls;

namespace FastEdit.Views;

public partial class MainWindow : FluentWindow
{
    private MainViewModel? _viewModel;
    private FindInFilesViewModel? _findInFilesVm;
    private readonly ISettingsService _settingsService;
    private readonly IKeyBindingService _keyBindingService;
    private readonly IShellIntegrationService _shellIntegrationService;
    private readonly IAutoSaveService _autoSaveService;
    private readonly IDialogService _dialogService;
    private readonly IFileSystemService _fileSystemService;
    private readonly IUpdateService _updateService;
    private readonly MainWindowLifecycleCoordinator _lifecycleCoordinator;
    private CommandRegistry? _commandRegistry;
    private EditorHost? _activeEditorHost;

    internal EditorHost? ActiveEditorHost =>
        _activeEditorHost is { IsLoaded: true, Visibility: Visibility.Visible }
            ? _activeEditorHost
            : null;

    // Explorer panel state
    private const double DefaultExplorerWidth = 250;
    private const double MinExplorerWidth = 100;
    private const double MaxExplorerWidth = 400;

    // Zen mode state
    private WindowState _preZenWindowState;
    private WindowStyle _preZenWindowStyle;
    private GridLength _savedExplorerWidth = new GridLength(DefaultExplorerWidth);

    public MainViewModel MainViewModel { get; }
    public ISettingsService SettingsService => _settingsService;
    public IDialogService DialogService => _dialogService;
    public IFileSystemService FileSystemService => _fileSystemService;
    public ILineFilterService LineFilterService { get; }
    public IThemeService ThemeService { get; }
    public ITextToolsService TextToolsService { get; }
    public IMacroService MacroService { get; }

    public MainWindow(
        MainViewModel viewModel,
        FindInFilesViewModel findInFilesVm,
        ISettingsService settingsService,
        IKeyBindingService keyBindingService,
        IShellIntegrationService shellIntegrationService,
        IAutoSaveService autoSaveService,
        IDialogService dialogService,
        IFileSystemService fileSystemService,
        ILineFilterService lineFilterService,
        IThemeService themeService,
        ITextToolsService textToolsService,
        IMacroService macroService,
        ICommandRunnerFactory commandRunnerFactory,
        IUpdateService updateService)
    {
        _viewModel = MainViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _findInFilesVm = findInFilesVm ?? throw new ArgumentNullException(nameof(findInFilesVm));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _keyBindingService = keyBindingService ?? throw new ArgumentNullException(nameof(keyBindingService));
        _shellIntegrationService = shellIntegrationService ?? throw new ArgumentNullException(nameof(shellIntegrationService));
        _autoSaveService = autoSaveService ?? throw new ArgumentNullException(nameof(autoSaveService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _fileSystemService = fileSystemService ?? throw new ArgumentNullException(nameof(fileSystemService));
        _updateService = updateService ?? throw new ArgumentNullException(nameof(updateService));
        LineFilterService = lineFilterService ?? throw new ArgumentNullException(nameof(lineFilterService));
        ThemeService = themeService ?? throw new ArgumentNullException(nameof(themeService));
        TextToolsService = textToolsService ?? throw new ArgumentNullException(nameof(textToolsService));
        MacroService = macroService ?? throw new ArgumentNullException(nameof(macroService));

        InitializeComponent();
        CommandRunner.RunnerFactory =
            commandRunnerFactory ?? throw new ArgumentNullException(nameof(commandRunnerFactory));

        // Set window icon
        try
        {
            var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            var dir = System.IO.Path.GetDirectoryName(exePath) ?? ".";
            var icoPath = System.IO.Path.Combine(dir, "fastedit.ico");
            if (_fileSystemService.FileExists(icoPath))
            {
                // Force the window icon to decode from a SMALL frame of the
                // .ico. Without DecodePixelWidth, WPF picks the largest frame
                // (256x256 with its rounded-rect padding) and Windows then
                // scales that down for the taskbar — which looks tiny.
                // By requesting a 48px decode, WPF selects the 48x48 frame
                // (tight-cropped glyph) so the taskbar renders it densely.
                var windowIcon = new System.Windows.Media.Imaging.BitmapImage();
                windowIcon.BeginInit();
                windowIcon.UriSource = new Uri(icoPath, UriKind.Absolute);
                windowIcon.DecodePixelWidth = 48;
                windowIcon.DecodePixelHeight = 48;
                windowIcon.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                windowIcon.EndInit();
                Icon = windowIcon;

                // Load a separate decode for the title bar at higher resolution
                var titleIcon = new System.Windows.Media.Imaging.BitmapImage();
                titleIcon.BeginInit();
                titleIcon.UriSource = new Uri(icoPath, UriKind.Absolute);
                titleIcon.DecodePixelWidth = 48;
                titleIcon.DecodePixelHeight = 48;
                titleIcon.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                titleIcon.EndInit();
                AppIcon.Source = titleIcon;
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Optional app icon could not be loaded: {ex.Message}");
        }

        DataContext = _viewModel;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        AddHandler(Keyboard.PreviewGotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(MainWindow_PreviewGotKeyboardFocus), true);

        // Subscribe to events
        _viewModel.GoToLineRequested += OnGoToLineRequested;
        _viewModel.FindInFilesRequested += OnFindInFilesRequested;
        _viewModel.CompareFilesRequested += OnCompareFilesRequested;
        _viewModel.CommandPaletteRequested += OnCommandPaletteRequested;
        _viewModel.OpenSettingsRequested += OnOpenSettingsRequested;
        _viewModel.CheckForUpdatesRequested += OnCheckForUpdatesRequested;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.EditorStateCaptureRequested += CaptureEditorState;
        _viewModel.FindRequested += OnFindRequested;
        _viewModel.ReplaceRequested += OnReplaceRequested;

        // Setup Find in Files
        _findInFilesVm.NavigateToResult += OnNavigateToSearchResult;
        FindInFilesPanel.DataContext = _findInFilesVm;

        // Setup Line Filter Panel
        LineFilterPanel.SetServices(LineFilterService, DialogService);
        _viewModel.ToggleFilterPanelRequested += OnToggleFilterPanel;
        LineFilterPanel.CloseRequested += () =>
        {
            if (_viewModel != null) _viewModel.IsFilterPanelVisible = false;
            LineFilterPanel.Visibility = Visibility.Collapsed;
        };
        LineFilterPanel.NavigateNextRequested += () =>
        {
            var lfv = FindActiveLargeFileViewer();
            if (lfv != null) lfv.NavigateToNextFilterMatch();
            else FindActiveEditorHost()?.NavigateToNextFilterMatch();
        };
        LineFilterPanel.NavigatePrevRequested += () =>
        {
            var lfv = FindActiveLargeFileViewer();
            if (lfv != null) lfv.NavigateToPreviousFilterMatch();
            else FindActiveEditorHost()?.NavigateToPreviousFilterMatch();
        };
        // LargeFileViewer subscribes to the filter service itself;
        // no need for MainWindow to re-dispatch FiltersUpdated.

        _lifecycleCoordinator = new MainWindowLifecycleCoordinator(
            _autoSaveService,
            new MainWindowLifecycleOperations(
                _viewModel.RestoreSessionAsync,
                path => _viewModel.OpenFileCommand.ExecuteAsync(path),
                () => _viewModel.FileTree.RootPath,
                path => CommandRunner.SetWorkingDirectoryAsync(path),
                _viewModel.RecoverTabs,
                _viewModel.GetAutoSaveEntries,
                CommandRunner.ShutdownAsync,
                () => _viewModel.HasUnresolvedSessionEntries));

        BuildCommandRegistry();
    }

    private void BuildCommandRegistry()
    {
        if (_viewModel == null) return;
        _commandRegistry = MainWindowCommandRegistryFactory.Create(_viewModel, _keyBindingService.GetBindings());
    }

    internal void HandleExternalLaunchArguments(IReadOnlyList<string> rawArgs)
    {
        var parsed = StartupArgumentsParser.Parse(rawArgs);
        _ = Dispatcher.InvokeAsync(async () =>
        {
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();

            if (_viewModel == null) return;

            foreach (var dir in parsed.Directories)
            {
                _viewModel.FileTree.SetRootFolderCommand.Execute(dir);
                await CommandRunner.SetWorkingDirectoryAsync(dir);
            }

            foreach (var file in parsed.ExistingFiles)
                await _viewModel.OpenFileCommand.ExecuteAsync(file);

            foreach (var newFile in parsed.NewFiles)
                _viewModel.OpenNewFileAtPath(newFile);
        });
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // Restore window position and size clamped to active monitor bounds
        var settings = _settingsService;
        var clamped = WindowBoundsClamper.Clamp(
            settings.WindowLeft,
            settings.WindowTop,
            settings.WindowWidth,
            settings.WindowHeight,
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        if (!double.IsNaN(clamped.Left) && !double.IsNaN(clamped.Top))
        {
            Left = clamped.Left;
            Top = clamped.Top;
        }
        Width = clamped.Width;
        Height = clamped.Height;
        if (settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
            MaxRestoreIcon.Text = "\uE923";
            MaxRestoreButton.ToolTip = "Restore Down";
        }

        RestoreExplorerState();

        var startupResult = await _lifecycleCoordinator.StartAsync(
            App.StartupFiles,
            App.HasAnotherRunningInstance,
            RequestCrashRecovery);
        foreach (var issue in startupResult.Issues)
        {
            if (issue.Kind == MainWindowStartupIssueKind.Recovery)
            {
                ReportRecoveryFailure(issue.Message);
                continue;
            }

            Trace.TraceWarning("Main window startup was incomplete: {0}", issue.Exception);
            MainViewModel.StatusText = issue.Message;
        }

        // Handle startup directories and new-file paths
        if (_viewModel != null)
        {
            foreach (var dir in App.StartupArgs.Directories)
            {
                _viewModel.FileTree.SetRootFolderCommand.Execute(dir);
                await CommandRunner.SetWorkingDirectoryAsync(dir);
            }

            foreach (var newFile in App.StartupArgs.NewFiles)
                _viewModel.OpenNewFileAtPath(newFile);
        }

        // Apply custom key bindings
        ApplyKeyBindings();

        // Non-blocking startup update check (skipped in automated UI tests)
        if (_settingsService.CheckForUpdatesOnStartup &&
            !string.Equals(Environment.GetEnvironmentVariable("FASTEDIT_UI_TESTS"), "1", StringComparison.Ordinal))
        {
            _ = CheckForUpdatesOnStartupAsync();
        }
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            var update = await _updateService.CheckForUpdatesAsync();
            if (update != null && _viewModel != null)
            {
                _ = Dispatcher.BeginInvoke(() =>
                    _viewModel.StatusText = $"Update available: FastEdit {update.Version} (Help → Check for Updates)");
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Startup update check failed: {0}", ex.Message);
        }
    }

    private async void OnCheckForUpdatesRequested()
    {
        if (_viewModel == null) return;
        _viewModel.StatusText = "Checking for updates...";
        try
        {
            var update = await _updateService.CheckForUpdatesAsync();
            if (update == null)
            {
                _viewModel.StatusText = "FastEdit is up to date.";
                _dialogService.ShowMessage(
                    "You are running the latest version of FastEdit.",
                    "Check for Updates",
                    DialogButtons.Ok,
                    DialogIcon.Information);
                return;
            }

            _viewModel.StatusText = $"Update available: FastEdit {update.Version}";
            var answer = _dialogService.ShowMessage(
                $"FastEdit {update.Version} is available.\n\nOpen the release page in your browser?",
                "Update Available",
                DialogButtons.YesNo,
                DialogIcon.Information);
            if (answer == Services.Interfaces.DialogResult.Yes)
            {
                var targetUrl = !string.IsNullOrEmpty(update.HtmlUrl) ? update.HtmlUrl : update.DownloadUrl;
                if (!string.IsNullOrEmpty(targetUrl))
                {
                    Process.Start(new ProcessStartInfo(targetUrl) { UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Manual update check failed: {0}", ex.Message);
            _viewModel.StatusText = "Could not check for updates.";
        }
    }

    private void MainWindow_PreviewGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is not DependencyObject focused)
            return;

        var current = focused;
        while (current != null)
        {
            if (current is EditorHost host)
            {
                _activeEditorHost = host;
                return;
            }
            current = VisualTreeHelper.GetParent(current);
        }
    }

    private bool RequestCrashRecovery()
    {
        return _dialogService.ShowMessage(
            "FastEdit was not shut down cleanly. Would you like to recover unsaved files?",
            "Crash Recovery",
            DialogButtons.YesNo,
            DialogIcon.Warning) == Services.Interfaces.DialogResult.Yes;
    }

    private void ReportRecoveryFailure(string detail)
    {
        Trace.TraceWarning("Crash recovery did not complete: {0}", detail);
        if (_viewModel != null)
            _viewModel.StatusText = "Crash recovery incomplete; recovery files were retained.";
        _dialogService.ShowMessage(
            $"{detail}\n\nRecovery files were retained so you can try again.",
            "Crash Recovery",
            DialogButtons.Ok,
            DialogIcon.Warning);
    }

    private void RestoreExplorerState()
    {
        _savedExplorerWidth = new GridLength(
            Math.Clamp(_settingsService.ExplorerWidth, MinExplorerWidth, MaxExplorerWidth));

        if (_settingsService.ExplorerVisible)
        {
            // The panel already renders expanded, so only the width needs applying.
            FileTreeColumn.Width = _savedExplorerWidth;
        }
        else if (_viewModel != null)
        {
            // Raises PropertyChanged, which collapses the panel and shows the rail.
            _viewModel.IsExplorerVisible = false;
        }
    }

    private void SaveWindowState()
    {
        var settings = _settingsService;
        settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            settings.WindowLeft = Left;
            settings.WindowTop = Top;
            settings.WindowWidth = Width;
            settings.WindowHeight = Height;
        }

        settings.ExplorerVisible = _viewModel?.IsExplorerVisible ?? true;
        settings.ExplorerWidth = GetExplorerWidthForPersistence();
    }

    /// <summary>
    /// The live column width is only meaningful while the Explorer is expanded; when it is
    /// hidden (or Zen mode has zeroed the column) the last real width lives in the saved field.
    /// </summary>
    private double GetExplorerWidthForPersistence()
    {
        var width = _viewModel?.IsExplorerVisible == true && _viewModel?.IsZenMode != true
            ? FileTreeColumn.Width
            : _savedExplorerWidth;

        return width.IsAbsolute && width.Value > 0
            ? Math.Clamp(width.Value, MinExplorerWidth, MaxExplorerWidth)
            : DefaultExplorerWidth;
    }

    private async void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_viewModel == null) return;

        if (_lifecycleCoordinator.IsCloseComplete)
            return;

        e.Cancel = true;
        var result = await _lifecycleCoordinator.CloseAsync(
            () => IsEnabled = false,
            PersistSession,
            TimeSpan.FromSeconds(5),
            allowCloseBeforeStartup: !IsLoaded);

        switch (result.Outcome)
        {
            case MainWindowCloseOutcome.InProgress:
                return;
            case MainWindowCloseOutcome.StartupFailed:
                IsEnabled = true;
                Trace.TraceError("Startup did not complete before shutdown: {0}", result.Error);
                _viewModel.StatusText = "Startup did not complete; FastEdit remains open.";
                return;
            case MainWindowCloseOutcome.PersistenceFailed:
                IsEnabled = true;
                Trace.TraceError("Failed to persist the session during shutdown: {0}", result.Error);
                _viewModel.StatusText = "Unable to save the current session; FastEdit remains open.";
                _dialogService.ShowMessage(
                    $"FastEdit could not save the current session:\n\n{result.Error!.Message}",
                    "FastEdit - Save Failed",
                    DialogButtons.Ok,
                    DialogIcon.Error);
                return;
            case MainWindowCloseOutcome.ReadyToClose:
                if (result.TerminalShutdownTimedOut)
                    Trace.TraceWarning("Terminal shutdown exceeded 5000 ms while closing the main window.");
                else if (result.Error != null)
                    Trace.TraceWarning("Terminal shutdown failed while closing the main window: {0}", result.Error);
                _ = Dispatcher.BeginInvoke(
                    new Action(Close),
                    System.Windows.Threading.DispatcherPriority.Background);
                return;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private void PersistSession()
    {
        SaveWindowState();
        _viewModel!.SaveSession();
    }

    internal void CaptureEditorState() => CaptureEditorStates(this);

    internal static void CaptureEditorStates(DependencyObject root)
    {
        foreach (var editorHost in FindVisualChildren<EditorHost>(root)
                     .Where(host => host.Visibility == Visibility.Visible))
            editorHost.SaveStateToViewModel();
        foreach (var largeFileViewer in FindVisualChildren<LargeFileViewer>(root)
                     .Where(viewer => viewer.Visibility == Visibility.Visible))
            largeFileViewer.CaptureStateToViewModel();
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        ShowSettingsDialog();
    }

    private void ToggleExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
            _viewModel.IsExplorerVisible = !_viewModel.IsExplorerVisible;
    }

    private void OnToggleFilterPanel()
    {
        LineFilterPanel.Visibility = _viewModel?.IsFilterPanelVisible == true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnOpenSettingsRequested()
    {
        ShowSettingsDialog();
    }

    private void ShowSettingsDialog()
    {
        if (_viewModel == null) return;
        var dialog = new SettingsWindow(
            _viewModel, _settingsService, _keyBindingService, _dialogService, _shellIntegrationService)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && dialog.ShortcutsChanged)
        {
            ApplyKeyBindings();
            BuildCommandRegistry();
        }
    }

    private void ApplyKeyBindings()
    {
        if (_viewModel == null) return;
        var bindings = _keyBindingService.GetBindings();

        InputBindings.Clear();
        var commandMap = MainWindowKeyBindingFactory.CreateCommandMap(_viewModel);
        foreach (var keyBinding in MainWindowKeyBindingFactory.CreateKeyBindings(bindings, commandMap))
        {
            InputBindings.Add(keyBinding);
        }
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Views.Dialogs.AboutDialog { Owner = this };
        dlg.ShowDialog();
    }

    private void FileTreeView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FileTreeView.SelectedItem is FileNodeViewModel node && !node.IsDirectory)
        {
            _viewModel?.OpenFileCommand.Execute(node.FullPath);
        }
    }

    // --- Go To Line / Offset Dialog ---
    private void OnGoToLineRequested(int currentLine)
    {
        if (_viewModel?.SelectedTab?.Mode == FileOpenMode.Binary)
        {
            FindActiveHexEditor()?.ShowGoToOffset();
            return;
        }

        if (_viewModel?.SelectedTab?.Mode == FileOpenMode.LargeText)
        {
            FindActiveLargeFileViewer()?.ShowFindBar(focusSearch: false);
            return;
        }

        var dialog = new GoToLineDialog(currentLine, _dialogService);
        dialog.Owner = this;
        if (dialog.ShowDialog() == true && dialog.LineNumber > 0)
        {
            var editorHost = FindActiveEditorHost();
            editorHost?.GoToLine(dialog.LineNumber);
        }
    }

    // --- Command Palette ---
    private void OnCommandPaletteRequested()
    {
        BuildCommandRegistry();
        if (_commandRegistry == null) return;

        var palette = new CommandPaletteWindow(_commandRegistry)
        {
            Owner = this
        };

        if (palette.ShowDialog() == true && palette.SelectedCommand != null)
        {
            var cmd = palette.SelectedCommand;
            if (cmd.Command.CanExecute(cmd.CommandParameter))
                cmd.Command.Execute(cmd.CommandParameter);
        }
    }

    // --- Drag & Drop ---
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_viewModel == null) return;

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var paths = (string[])e.Data.GetData(DataFormats.FileDrop)!;
            foreach (var action in DroppedPathClassifier.Classify(paths, _fileSystemService))
            {
                switch (action.Kind)
                {
                    case DroppedPathKind.File:
                        await _viewModel.OpenFileCommand.ExecuteAsync(action.Path);
                        break;
                    case DroppedPathKind.Directory:
                        _viewModel.FileTree.OpenFolderCommand.Execute(action.Path);
                        await CommandRunner.SetWorkingDirectoryAsync(action.Path);
                        break;
                }
            }
        }
    }

    // --- Find in Files ---
    private void OnFindInFilesRequested()
    {
        if (_findInFilesVm != null && _viewModel != null)
        {
            _findInFilesVm.FolderPath = _viewModel.FileTree.RootPath;
            _findInFilesVm.RootFolders = _viewModel.FileTree.RootPaths.ToList();
        }
        FindInFilesPanel.Visibility = Visibility.Visible;
        FindInFilesPanel.FocusSearch();
    }

    private async void OnNavigateToSearchResult(object? sender, (string filePath, int line) result)
    {
        if (_viewModel == null) return;
        await _viewModel.OpenFileCommand.ExecuteAsync(result.filePath);

        // Wait deterministically for WPF layout to bind the tab before navigating
        await Dispatcher.InvokeAsync(() =>
        {
            var editorHost = FindActiveEditorHost();
            editorHost?.GoToLine(result.line);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // --- Terminal row visibility ---
    private GridLength _savedTerminalHeight = new(250);

    private async void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsCommandRunnerVisible))
        {
            if (_viewModel!.IsCommandRunnerVisible)
            {
                TerminalRow.Height = _savedTerminalHeight;
                TerminalRow.MinHeight = 80;
                await CommandRunner.EnsureStartedAsync();
                _ = Dispatcher.BeginInvoke(() => CommandRunner.FocusInput(),
                    System.Windows.Threading.DispatcherPriority.Input);
            }
            else
            {
                _savedTerminalHeight = TerminalRow.Height;
                TerminalRow.Height = new GridLength(0);
                TerminalRow.MinHeight = 0;
            }
        }
        else if (e.PropertyName == nameof(MainViewModel.IsZenMode))
        {
            if (_viewModel!.IsZenMode)
                EnterZenMode();
            else
                ExitZenMode();
        }
        else if (e.PropertyName == nameof(MainViewModel.IsSideBySideMode))
        {
            UpdateSideBySideColumns();
        }
        else if (e.PropertyName == nameof(MainViewModel.IsExplorerVisible))
        {
            ToggleExplorerPanel(_viewModel!.IsExplorerVisible);
        }
    }

    private void UpdateSideBySideColumns()
    {
        if (_viewModel == null) return;

        if (_viewModel.IsSideBySideMode)
        {
            SideBySideSplitterCol.Width = GridLength.Auto;
            SecondaryEditorCol.Width = new GridLength(1, GridUnitType.Star);
            SideBySideSplitter.Visibility = Visibility.Visible;
        }
        else
        {
            SideBySideSplitterCol.Width = new GridLength(0);
            SecondaryEditorCol.Width = new GridLength(0);
            SideBySideSplitter.Visibility = Visibility.Collapsed;
            _activeEditorHost = null;
        }
    }

    private void EnterZenMode()
    {
        _preZenWindowState = WindowState;
        _preZenWindowStyle = WindowStyle;
        if (_viewModel?.IsExplorerVisible == true)
            _savedExplorerWidth = FileTreeColumn.Width;

        // Hide chrome
        MenuBar.Visibility = Visibility.Collapsed;
        FileTreePanel.Visibility = Visibility.Collapsed;
        TreeSplitter.Visibility = Visibility.Collapsed;
        ExplorerRail.Visibility = Visibility.Collapsed;
        MainStatusBar.Visibility = Visibility.Collapsed;
        TitleBarGrid.Visibility = Visibility.Collapsed;
        FileTreeColumn.Width = new GridLength(0);
        FileTreeColumn.MinWidth = 0;
        FileTreeColumn.MaxWidth = 0;

        // Hide terminal if visible
        if (_viewModel!.IsCommandRunnerVisible)
            _viewModel.IsCommandRunnerVisible = false;

        // Fullscreen
        WindowStyle = WindowStyle.None;
        WindowState = WindowState.Maximized;
    }

    private void ExitZenMode()
    {
        // Restore chrome
        MenuBar.Visibility = Visibility.Visible;
        MainStatusBar.Visibility = Visibility.Visible;
        TitleBarGrid.Visibility = Visibility.Visible;
        FileTreeColumn.MinWidth = 0;

        // Return the Explorer to the state it was in before Zen mode instead of
        // force-showing it, which would leave it out of sync with IsExplorerVisible.
        ToggleExplorerPanel(_viewModel?.IsExplorerVisible ?? true);

        // Restore window state
        WindowStyle = _preZenWindowStyle;
        WindowState = _preZenWindowState;
    }

    private void ToggleExplorerPanel(bool visible)
    {
        if (visible)
        {
            FileTreePanel.Visibility = Visibility.Visible;
            TreeSplitter.Visibility = Visibility.Visible;
            ExplorerRail.Visibility = Visibility.Collapsed;
            FileTreeColumn.Width = _savedExplorerWidth;
            FileTreeColumn.MaxWidth = MaxExplorerWidth;
        }
        else
        {
            _savedExplorerWidth = FileTreeColumn.Width;
            FileTreePanel.Visibility = Visibility.Collapsed;
            TreeSplitter.Visibility = Visibility.Collapsed;
            ExplorerRail.Visibility = Visibility.Visible;
            FileTreeColumn.Width = new GridLength(0);
            FileTreeColumn.MaxWidth = 0;
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _viewModel?.IsZenMode == true)
        {
            _viewModel.IsZenMode = false;
            e.Handled = true;
            return;
        }

        if (_viewModel == null) return;

        if (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                _viewModel.SelectPreviousTab();
            else
                _viewModel.SelectNextTab();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key >= Key.D1 && e.Key <= Key.D9)
        {
            var index = e.Key - Key.D1;
            if (index < _viewModel.Tabs.Count)
            {
                _viewModel.SelectTabByIndex(index);
                e.Handled = true;
            }
        }
    }

    // --- Compare Files ---
    private void OnCompareFilesRequested()
    {
        var openTextTabs = _viewModel?.Tabs.Where(t => t.Mode == FileOpenMode.Text).ToList()
            ?? new List<EditorTabViewModel>();

        if (openTextTabs.Count >= 2)
        {
            var choice = _dialogService.ShowMessage(
                "Compare two currently open tabs?\n\nChoose Yes to compare open tabs, or No to browse files on disk.",
                "Compare Files",
                DialogButtons.YesNoCancel,
                DialogIcon.Question);

            if (choice == Services.Interfaces.DialogResult.Cancel)
                return;

            if (choice == Services.Interfaces.DialogResult.Yes)
            {
                var left = _viewModel?.SelectedTab is { Mode: FileOpenMode.Text } selected
                    ? selected
                    : openTextTabs[0];
                var right = openTextTabs.First(t => !ReferenceEquals(t, left));
                OpenCompareTabsWindow(openTextTabs, left, right);
                return;
            }
        }

        var fileNames = _dialogService.ShowOpenFilesDialog();
        if (fileNames.Length == 0) return;

        string? secondPath = null;
        if (CompareFileSelectionResolver.NeedsSecondFile(fileNames))
        {
            secondPath = _dialogService.ShowOpenFileDialog(initialDirectory: _fileSystemService.GetDirectoryName(fileNames[0]));
            if (secondPath == null) return;
        }

        if (!CompareFileSelectionResolver.TryResolve(fileNames, secondPath, out var selection))
            return;

        var compareWindow = new CompareFilesWindow(_fileSystemService)
        {
            Owner = this
        };
        if (openTextTabs.Count >= 2)
            compareWindow.ConfigureOpenTabs(openTextTabs);
        compareWindow.CompareFiles(selection.LeftPath, selection.RightPath);
        compareWindow.Show();
    }

    private void OpenCompareTabsWindow(
        IReadOnlyList<EditorTabViewModel> openTabs,
        EditorTabViewModel left,
        EditorTabViewModel right)
    {
        var compareWindow = new CompareFilesWindow(_fileSystemService)
        {
            Owner = this
        };
        compareWindow.ConfigureOpenTabs(openTabs, left, right);
        compareWindow.CompareTexts(
            left.Content,
            right.Content,
            left.FileName,
            right.FileName,
            !string.IsNullOrEmpty(left.SyntaxLanguage) ? left.SyntaxLanguage : right.SyntaxLanguage);
        compareWindow.Show();
    }

    // --- Helper: Find active EditorHost in visual tree ---
    private EditorHost? FindActiveEditorHost()
    {
        return ActiveEditorHost ?? FindVisualChild<EditorHost>(this);
    }

    private LargeFileViewer? FindActiveLargeFileViewer()
    {
        return FindVisualChild<LargeFileViewer>(this);
    }

    private HexEditorControl? FindActiveHexEditor()
    {
        return FindVisualChild<HexEditorControl>(this);
    }

    private void OnFindRequested()
    {
        // EditorHost subscribes to FindRequested on its own for normal text mode.
        // Route to the large-file viewer or hex editor when appropriate.
        var lfv = FindActiveLargeFileViewer();
        if (lfv != null) { lfv.ShowFindBar(focusSearch: true); return; }

        var hex = FindActiveHexEditor();
        if (hex != null) { hex.ShowSearch(); return; }
    }

    private void OnReplaceRequested()
    {
        // LargeFileViewer is read-only; nothing to do. EditorHost handles its own case.
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : UIElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T result && result.Visibility == Visibility.Visible)
                return result;
            var found = FindVisualChild<T>(child);
            if (found != null) return found;
        }
        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(
        DependencyObject parent)
        where T : UIElement
    {
        for (var index = 0;
             index < VisualTreeHelper.GetChildrenCount(parent);
             index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
                yield return match;

            foreach (var descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximizeRestore();
            e.Handled = true;
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
            return;

        if (WindowState == WindowState.Maximized)
        {
            var pointInWindow = e.GetPosition(this);
            var screenPoint = PointToScreen(pointInWindow);
            var ratioX = ActualWidth > 0 ? pointInWindow.X / ActualWidth : 0.5;

            WindowState = WindowState.Normal;
            UpdateMaximizeRestoreIcon();

            var targetWidth = RestoreBounds.Width > 0 ? RestoreBounds.Width : Width;
            Left = screenPoint.X - (targetWidth * ratioX);
            Top = screenPoint.Y - pointInWindow.Y;
        }

        DragMove();
    }

    private void TabStripScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Only treat clicks on empty ScrollViewer background (not on a tab border or button) as titlebar drag.
        if (e.OriginalSource is DependencyObject source &&
            (FindVisualAncestor<System.Windows.Controls.Button>(source) != null ||
             IsInsideTabHeader(source)))
        {
            return;
        }

        TitleBar_MouseLeftButtonDown(sender, e);
    }

    private static bool IsInsideTabHeader(DependencyObject? current)
    {
        while (current != null)
        {
            if (current is Border border && border.Tag is EditorTabViewModel)
                return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void ToggleMaximizeRestore()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateMaximizeRestoreIcon();
    }

    private void UpdateMaximizeRestoreIcon()
    {
        if (WindowState == WindowState.Maximized)
        {
            MaxRestoreIcon.Text = "\uE923";
            MaxRestoreButton.ToolTip = "Restore Down";
        }
        else
        {
            MaxRestoreIcon.Text = "\uE922";
            MaxRestoreButton.ToolTip = "Maximize";
        }
    }

    private void AppIcon_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SystemCommands.ShowSystemMenu(this, PointToScreen(new Point(0, TitleBarGrid.ActualHeight)));
    }

    private void TabStripScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (TabStripScrollViewer == null) return;
        TabStripScrollViewer.ScrollToHorizontalOffset(TabStripScrollViewer.HorizontalOffset - e.Delta * 0.5);
        e.Handled = true;
    }

    private void OpenTabsDropdown_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || _viewModel.Tabs.Count == 0 || sender is not FrameworkElement button)
            return;

        var menu = new ContextMenu();
        foreach (var tab in _viewModel.Tabs)
        {
            var label = tab.IsModified ? $"● {tab.FileName}" : tab.FileName;
            var item = new System.Windows.Controls.MenuItem
            {
                Header = label,
                IsChecked = ReferenceEquals(tab, _viewModel.SelectedTab)
            };
            var captured = tab;
            item.Click += (_, _) => _viewModel.SelectedTab = captured;
            menu.Items.Add(item);
        }

        button.ContextMenu = menu;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private void TabHeader_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle &&
            sender is FrameworkElement fe &&
            fe.Tag is EditorTabViewModel tab)
        {
            _viewModel?.CloseTabCommand.Execute(tab);
            e.Handled = true;
        }
    }

    private void TabHeader_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is EditorTabViewModel tab && _viewModel != null)
        {
            _viewModel.SelectedTab = tab;
            _dragStartPoint = e.GetPosition(null);
            _dragSourceTab = tab;
            e.Handled = true;
        }
    }

    private void TabHeader_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is EditorTabViewModel tab && _viewModel != null)
        {
            var contextMenu = new ContextMenu();

            var closeTabItem = new System.Windows.Controls.MenuItem { Header = "Close" };
            closeTabItem.Click += (_, _) => _viewModel.CloseTabCommand.Execute(tab);
            contextMenu.Items.Add(closeTabItem);

            var closeOthersItem = new System.Windows.Controls.MenuItem { Header = "Close Others", IsEnabled = _viewModel.Tabs.Count > 1 };
            closeOthersItem.Click += async (_, _) => await _viewModel.CloseOtherTabsAsync(tab);
            contextMenu.Items.Add(closeOthersItem);

            var closeAllItem = new System.Windows.Controls.MenuItem { Header = "Close All" };
            closeAllItem.Click += async (_, _) => await _viewModel.CloseAllTabsAsync();
            contextMenu.Items.Add(closeAllItem);

            contextMenu.Items.Add(new Separator());

            var hasPath = !string.IsNullOrEmpty(tab.FilePath);
            var copyPathItem = new System.Windows.Controls.MenuItem { Header = "Copy Full Path", IsEnabled = hasPath };
            copyPathItem.Click += (_, _) =>
            {
                try { Clipboard.SetText(tab.FilePath); _viewModel.StatusText = "Copied path to clipboard"; } catch { }
            };
            contextMenu.Items.Add(copyPathItem);

            var revealItem = new System.Windows.Controls.MenuItem { Header = "Reveal in Explorer", IsEnabled = hasPath && System.IO.File.Exists(tab.FilePath) };
            revealItem.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{tab.FilePath}\"") { UseShellExecute = true }); } catch { }
            };
            contextMenu.Items.Add(revealItem);

            if (_viewModel.SelectedTab != null &&
                !ReferenceEquals(_viewModel.SelectedTab, tab) &&
                tab.Mode == FileOpenMode.Text &&
                _viewModel.SelectedTab.Mode == FileOpenMode.Text)
            {
                var compareItem = new System.Windows.Controls.MenuItem { Header = "Compare with Active Tab" };
                compareItem.Click += (_, _) =>
                {
                    var textTabs = _viewModel.Tabs.Where(t => t.Mode == FileOpenMode.Text).ToList();
                    OpenCompareTabsWindow(textTabs, _viewModel.SelectedTab, tab);
                };
                contextMenu.Items.Add(compareItem);
            }

            contextMenu.Items.Add(new Separator());

            var splitItem = new System.Windows.Controls.MenuItem { Header = "Open in Split View" };
            splitItem.Click += (_, _) =>
            {
                _viewModel.OpenInSplitView(tab);
                UpdateSideBySideColumns();
            };
            contextMenu.Items.Add(splitItem);

            if (_viewModel.IsSideBySideMode)
            {
                var closeItem = new System.Windows.Controls.MenuItem { Header = "Close Split View" };
                closeItem.Click += (_, _) =>
                {
                    _viewModel.CloseSideBySide();
                    UpdateSideBySideColumns();
                };
                contextMenu.Items.Add(closeItem);
            }

            fe.ContextMenu = contextMenu;
            contextMenu.IsOpen = true;
            e.Handled = true;
        }
    }

    // --- File Explorer Context Menu ---
    private void FileTreeView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = FindVisualAncestor<System.Windows.Controls.TreeViewItem>(e.OriginalSource as DependencyObject);
        if (item != null)
            item.IsSelected = true;
    }

    private void FileTreeView_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel == null) return;
        var node = FileTreeView.SelectedItem as FileNodeViewModel;
        var menu = new ContextMenu();

        var newFileItem = new System.Windows.Controls.MenuItem { Header = "New File..." };
        newFileItem.Click += async (_, _) =>
        {
            var name = _dialogService.ShowInputDialog("New File", "File name:");
            if (string.IsNullOrWhiteSpace(name)) return;
            try
            {
                var created = _viewModel.FileTree.CreateNewFile(node, name);
                if (created != null)
                    await _viewModel.OpenFileCommand.ExecuteAsync(created);
                else
                    _viewModel.StatusText = $"Could not create '{name}' (file may already exist).";
            }
            catch (Exception ex) { _viewModel.StatusText = $"Error creating file: {ex.Message}"; }
        };
        menu.Items.Add(newFileItem);

        var newFolderItem = new System.Windows.Controls.MenuItem { Header = "New Folder..." };
        newFolderItem.Click += (_, _) =>
        {
            var name = _dialogService.ShowInputDialog("New Folder", "Folder name:");
            if (string.IsNullOrWhiteSpace(name)) return;
            try
            {
                if (_viewModel.FileTree.CreateNewFolder(node, name) == null)
                    _viewModel.StatusText = $"Could not create folder '{name}'.";
            }
            catch (Exception ex) { _viewModel.StatusText = $"Error creating folder: {ex.Message}"; }
        };
        menu.Items.Add(newFolderItem);

        if (node != null && !string.IsNullOrEmpty(node.FullPath))
        {
            menu.Items.Add(new Separator());

            var renameItem = new System.Windows.Controls.MenuItem { Header = "Rename..." };
            renameItem.Click += (_, _) =>
            {
                var newName = _dialogService.ShowInputDialog("Rename", "New name:", node.Name);
                if (string.IsNullOrWhiteSpace(newName)) return;
                try { _viewModel.FileTree.RenameNode(node, newName); }
                catch (Exception ex) { _viewModel.StatusText = $"Rename failed: {ex.Message}"; }
            };
            menu.Items.Add(renameItem);

            var deleteItem = new System.Windows.Controls.MenuItem { Header = "Delete..." };
            deleteItem.Click += (_, _) =>
            {
                var confirm = _dialogService.ShowMessage(
                    $"Delete '{node.Name}'?",
                    "Delete",
                    DialogButtons.YesNo,
                    DialogIcon.Warning);
                if (confirm != Services.Interfaces.DialogResult.Yes) return;
                try { _viewModel.FileTree.DeleteNode(node); }
                catch (Exception ex) { _viewModel.StatusText = $"Delete failed: {ex.Message}"; }
            };
            menu.Items.Add(deleteItem);

            menu.Items.Add(new Separator());

            var copyPathItem = new System.Windows.Controls.MenuItem { Header = "Copy Full Path" };
            copyPathItem.Click += (_, _) =>
            {
                try { Clipboard.SetText(node.FullPath); _viewModel.StatusText = "Copied path to clipboard"; } catch { }
            };
            menu.Items.Add(copyPathItem);

            var revealItem = new System.Windows.Controls.MenuItem { Header = "Reveal in Explorer" };
            revealItem.Click += (_, _) =>
            {
                try
                {
                    var args = node.IsDirectory ? $"\"{node.FullPath}\"" : $"/select,\"{node.FullPath}\"";
                    Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
                }
                catch { }
            };
            menu.Items.Add(revealItem);

            var openTermItem = new System.Windows.Controls.MenuItem { Header = "Open in Terminal" };
            openTermItem.Click += async (_, _) =>
            {
                var targetDir = _viewModel.FileTree.ResolveTargetDirectory(node);
                if (!string.IsNullOrEmpty(targetDir))
                {
                    _viewModel.IsCommandRunnerVisible = true;
                    await CommandRunner.SetWorkingDirectoryAsync(targetDir);
                }
            };
            menu.Items.Add(openTermItem);
        }

        menu.Items.Add(new Separator());
        var refreshItem = new System.Windows.Controls.MenuItem { Header = "Refresh" };
        refreshItem.Click += (_, _) => _viewModel.FileTree.RefreshTreeCommand.Execute(null);
        menu.Items.Add(refreshItem);

        FileTreeView.ContextMenu = menu;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static T? FindVisualAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    // --- Clickable Status Bar Pickers ---
    private void SyntaxLanguageStatus_Click(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel?.SelectedTab == null || _viewModel.SelectedTab.Mode != FileOpenMode.Text) return;
        if (sender is not FrameworkElement anchor) return;

        var menu = new ContextMenu { MaxHeight = 360 };
        foreach (var lang in SyntaxLanguageResolver.AvailableLanguages)
        {
            var display = string.IsNullOrEmpty(lang) ? "Plain Text" : lang;
            var item = new System.Windows.Controls.MenuItem
            {
                Header = display,
                IsChecked = string.Equals(_viewModel.SelectedTab.SyntaxLanguage ?? "", lang, StringComparison.OrdinalIgnoreCase)
            };
            var captured = lang;
            item.Click += (_, _) => _viewModel.SetSelectedTabSyntaxLanguage(captured);
            menu.Items.Add(item);
        }

        anchor.ContextMenu = menu;
        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void LineEndingStatus_Click(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel?.SelectedTab == null || _viewModel.SelectedTab.Mode != FileOpenMode.Text) return;
        if (sender is not FrameworkElement anchor) return;

        var menu = new ContextMenu();
        foreach (var (label, code) in new[] { ("Windows (CRLF)", "CRLF"), ("Unix (LF)", "LF"), ("Classic Mac (CR)", "CR") })
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = label,
                IsChecked = string.Equals(_viewModel.LineEnding, code, StringComparison.OrdinalIgnoreCase)
            };
            var captured = code;
            item.Click += (_, _) => _viewModel.ConvertLineEndingsCommand.Execute(captured);
            menu.Items.Add(item);
        }

        anchor.ContextMenu = menu;
        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void EncodingStatus_Click(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel?.SelectedTab == null || string.IsNullOrEmpty(_viewModel.SelectedTab.FilePath)) return;
        if (sender is not FrameworkElement anchor) return;

        var menu = new ContextMenu();
        var encodings = new[]
        {
            ("UTF-8", "utf-8"),
            ("UTF-16 LE", "utf-16"),
            ("UTF-16 BE", "utf-16BE"),
            ("ASCII", "us-ascii"),
            ("ISO 8859-1", "iso-8859-1"),
            ("Windows 1252", "windows-1252")
        };

        foreach (var (label, code) in encodings)
        {
            var item = new System.Windows.Controls.MenuItem { Header = label };
            var captured = code;
            item.Click += (_, _) => _viewModel.ChangeEncodingCommand.Execute(captured);
            menu.Items.Add(item);
        }

        anchor.ContextMenu = menu;
        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void IndentStatus_Click(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel?.SelectedTab == null || _viewModel.SelectedTab.Mode != FileOpenMode.Text) return;
        if (sender is not FrameworkElement anchor) return;

        var menu = new ContextMenu();
        foreach (var size in new[] { 2, 4, 8 })
        {
            var item = new System.Windows.Controls.MenuItem { Header = $"Spaces: {size}" };
            var capturedSize = size;
            item.Click += (_, _) => _viewModel.SetIndentationPreference(useTabs: false, capturedSize);
            menu.Items.Add(item);
        }

        var tabsItem = new System.Windows.Controls.MenuItem { Header = "Tabs" };
        tabsItem.Click += (_, _) => _viewModel.SetIndentationPreference(useTabs: true, _settingsService.TabSize > 0 ? _settingsService.TabSize : 4);
        menu.Items.Add(tabsItem);

        anchor.ContextMenu = menu;
        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void ThemeStatus_Click(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel == null || sender is not FrameworkElement anchor) return;

        var menu = new ContextMenu();
        foreach (var theme in _viewModel.AvailableThemes)
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = theme.DisplayName,
                IsChecked = string.Equals(_viewModel.CurrentThemeName, theme.Name, StringComparison.OrdinalIgnoreCase)
            };
            var captured = theme.Name;
            item.Click += (_, _) => _viewModel.ChangeThemeCommand.Execute(captured);
            menu.Items.Add(item);
        }

        anchor.ContextMenu = menu;
        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private Point? _dragStartPoint;
    private EditorTabViewModel? _dragSourceTab;
    private TabDropAdorner? _tabDropAdorner;

    private void TabHeader_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStartPoint == null || _dragSourceTab == null)
            return;

        var pos = e.GetPosition(null);
        var diff = pos - _dragStartPoint.Value;

        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var data = new DataObject("TabItem", _dragSourceTab);
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);
            RemoveTabDropAdorner();
            _dragStartPoint = null;
            _dragSourceTab = null;
        }
    }

    private void TabHeader_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("TabItem"))
        {
            e.Effects = DragDropEffects.Move;
            UpdateTabDropAdorner(sender as FrameworkElement, e);
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void UpdateTabDropAdorner(FrameworkElement? targetElement, DragEventArgs e)
    {
        if (targetElement == null) return;

        var adornerLayer = AdornerLayer.GetAdornerLayer(TabStrip);
        if (adornerLayer == null) return;

        if (_tabDropAdorner == null)
        {
            _tabDropAdorner = new TabDropAdorner(TabStrip);
            adornerLayer.Add(_tabDropAdorner);
        }

        var pos = e.GetPosition(TabStrip);
        var targetCenter = targetElement.TranslatePoint(
            new Point(targetElement.ActualWidth / 2, 0), TabStrip).X;

        double insertX;
        if (pos.X < targetCenter)
        {
            insertX = targetElement.TranslatePoint(new Point(0, 0), TabStrip).X;
        }
        else
        {
            insertX = targetElement.TranslatePoint(new Point(targetElement.ActualWidth, 0), TabStrip).X;
        }

        _tabDropAdorner.UpdatePosition(insertX);
    }

    private void RemoveTabDropAdorner()
    {
        if (_tabDropAdorner != null)
        {
            var adornerLayer = AdornerLayer.GetAdornerLayer(TabStrip);
            adornerLayer?.Remove(_tabDropAdorner);
            _tabDropAdorner = null;
        }
    }

    private void TabHeader_DragLeave(object sender, DragEventArgs e)
    {
        var pos = e.GetPosition(TabStrip);
        if (pos.X < 0 || pos.Y < 0 || pos.X > TabStrip.ActualWidth || pos.Y > TabStrip.ActualHeight)
        {
            RemoveTabDropAdorner();
        }
    }

    private void TabHeader_Drop(object sender, DragEventArgs e)
    {
        RemoveTabDropAdorner();

        if (_viewModel == null || !e.Data.GetDataPresent("TabItem")) return;

        var sourceTab = e.Data.GetData("TabItem") as EditorTabViewModel;
        var targetTab = (sender as FrameworkElement)?.Tag as EditorTabViewModel;

        if (sourceTab == null || targetTab == null || sourceTab == targetTab) return;

        var sourceIndex = _viewModel.Tabs.IndexOf(sourceTab);
        var targetIndex = _viewModel.Tabs.IndexOf(targetTab);

        if (TabReorderPlanner.TryCreateMove(sourceIndex, targetIndex, out var move))
        {
            _viewModel.Tabs.Move(move.SourceIndex, move.TargetIndex);
        }
    }

    private void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is EditorTabViewModel tab)
        {
            _viewModel?.CloseTabCommand.Execute(tab);
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
            MaxRestoreIcon.Text = "\uE922"; // Maximize icon
            MaxRestoreButton.ToolTip = "Maximize";
        }
        else
        {
            WindowState = WindowState.Maximized;
            MaxRestoreIcon.Text = "\uE923"; // Restore icon
            MaxRestoreButton.ToolTip = "Restore Down";
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
