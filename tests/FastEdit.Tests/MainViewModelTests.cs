using System.Collections.ObjectModel;
using System.IO;
using FastEdit.Helpers;
using FastEdit.Infrastructure;
using FastEdit.Services.Interfaces;
using FastEdit.Theming;
using FastEdit.ViewModels;
using Moq;
using Xunit;

namespace FastEdit.Tests;

public class MainViewModelTests
{
    private readonly Mock<IFileService> _fileService = new();
    private readonly Mock<IThemeService> _themeService = new();
    private readonly Mock<ISettingsService> _settingsService = new();
    private readonly Mock<IDialogService> _dialogService = new();
    private readonly Mock<IFileSystemService> _fileSystemService = new();
    private readonly Mock<IEditorTabFactory> _tabFactory = new();
    private readonly Mock<IWorkspaceService> _workspaceService = new();
    private readonly Mock<IShutdownSessionStore> _shutdownSessionStore = new();
    private ShutdownSessionState _shutdownSession = new(
        Array.Empty<SessionFile>(),
        0);
    private readonly DocumentSessionCoordinator _sessionCoordinator;
    private readonly FileTreeViewModel _fileTree;
    private readonly MainViewModel _sut;

    public MainViewModelTests()
    {
        _themeService.Setup(t => t.AvailableThemes).Returns(new List<ThemeDefinition>());
        _themeService.Setup(t => t.CurrentTheme).Returns((ThemeDefinition)null!);
        _settingsService.Setup(s => s.RecentFiles).Returns(new List<string>());
        _settingsService.Setup(s => s.WordWrapEnabled).Returns(false);
        _settingsService.Setup(s => s.ShowWhitespace).Returns(false);
        _settingsService.Setup(s => s.EditorFontSize).Returns(14);
        _fileSystemService.Setup(f => f.DirectoryExists(It.IsAny<string>())).Returns(true);
        _fileSystemService.Setup(f => f.GetDirectories(It.IsAny<string>())).Returns(Array.Empty<string>());
        _fileSystemService.Setup(f => f.GetFiles(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>())).Returns(Array.Empty<string>());
        _shutdownSessionStore.Setup(store => store.ReadShutdownSession(
                It.IsAny<Action<ShutdownSessionState>?>()))
            .Returns((Action<ShutdownSessionState>? whileLocked) =>
            {
                var configuredFiles = _settingsService.Object.OpenFiles;
                var session = configuredFiles is { Count: > 0 }
                    ? new ShutdownSessionState(
                        configuredFiles,
                        _settingsService.Object.ActiveTabIndex)
                    : _shutdownSession;
                whileLocked?.Invoke(session);
                return session;
            });
        _shutdownSessionStore.Setup(store => store.PublishShutdownSession(
                It.IsAny<ShutdownSessionState>(),
                It.IsAny<Action<ShutdownSessionPublication>?>()))
            .Returns((
                ShutdownSessionState session,
                Action<ShutdownSessionPublication>? whileLocked) =>
            {
                var publication = new ShutdownSessionPublication(
                    _shutdownSession,
                    session);
                _shutdownSession = session;
                whileLocked?.Invoke(publication);
                return publication;
            });

        _fileTree = new FileTreeViewModel(
            _fileService.Object,
            _settingsService.Object,
            new Mock<IDialogService>().Object,
            _fileSystemService.Object);
        _sessionCoordinator = new DocumentSessionCoordinator(
            _settingsService.Object,
            _fileSystemService.Object,
            _tabFactory.Object,
            _shutdownSessionStore.Object);

        _sut = new MainViewModel(
            _fileService.Object,
            _themeService.Object,
            _settingsService.Object,
            _dialogService.Object,
            _fileSystemService.Object,
            _tabFactory.Object,
            _workspaceService.Object,
            _sessionCoordinator,
            _fileTree);
    }

    private EditorTabViewModel CreateMockTab(
        string fileName = "test.txt",
        string filePath = "",
        bool isModified = false,
        FileOpenMode mode = FileOpenMode.Text)
    {
        var tab = new EditorTabViewModel(_fileService.Object, _fileSystemService.Object, _dialogService.Object)
        {
            FileName = fileName,
            FilePath = filePath,
            IsModified = isModified,
            Mode = mode
        };
        return tab;
    }

    private static string ChangeFileNameCase(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        var fileName = Path.GetFileName(filePath);
        var firstLetter = fileName.First(char.IsLetter);
        var replacement = char.IsUpper(firstLetter)
            ? char.ToLowerInvariant(firstLetter)
            : char.ToUpperInvariant(firstLetter);
        return Path.Combine(
            directory,
            fileName.Replace(firstLetter, replacement));
    }

    [Fact]
    public void TextToUpperCaseCommand_RaisesTextToolOperation()
    {
        TextToolOperation? operation = null;
        _sut.TextToolRequested += requestedOperation => operation = requestedOperation;

        _sut.TextToUpperCaseCommand.Execute(null);

        Assert.Equal(TextToolOperation.UpperCase, operation);
    }

    [Fact]
    public void TextToUpperCaseCommand_LargeTextMode_DoesNotRaiseTextToolOperation()
    {
        _sut.SelectedTab = CreateMockTab(mode: FileOpenMode.LargeText);
        var wasRaised = false;
        _sut.TextToolRequested += _ => wasRaised = true;

        _sut.TextToUpperCaseCommand.Execute(null);

        Assert.False(wasRaised);
        Assert.Contains("Large file viewer", _sut.StatusText);
        Assert.Contains("read-only", _sut.StatusText);
    }

    [Fact]
    public async Task SaveCommand_LargeTextMode_ReportsReadOnlyStatus()
    {
        _sut.SelectedTab = CreateMockTab(mode: FileOpenMode.LargeText);

        await _sut.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Large file viewer is read-only; original file unchanged.", _sut.StatusText);
    }

    [Fact]
    public void TextChecksumMd5Command_RaisesChecksumOperation()
    {
        TextToolOperation? operation = null;
        _sut.TextToolRequested += requestedOperation => operation = requestedOperation;

        _sut.TextChecksumMd5Command.Execute(null);

        Assert.Equal(TextToolOperation.ComputeMd5, operation);
    }

    [Fact]
    public void ShowCompletionCommand_SmallTextFile_RaisesCompletionEvent()
    {
        var tab = CreateMockTab();
        tab.FileSize = 1024;
        _sut.SelectedTab = tab;
        var wasRaised = false;
        _sut.ShowCompletionRequested += () => wasRaised = true;

        _sut.ShowCompletionCommand.Execute(null);

        Assert.True(wasRaised);
    }

    [Fact]
    public void ShowCompletionCommand_LargeTextFile_IsBlockedByFeatureGate()
    {
        var tab = CreateMockTab();
        tab.FileSize = EditorFeatureGatePolicy.DisableAdvancedFeaturesThresholdBytes;
        _sut.SelectedTab = tab;
        var wasRaised = false;
        _sut.ShowCompletionRequested += () => wasRaised = true;

        _sut.ShowCompletionCommand.Execute(null);

        Assert.False(wasRaised);
        Assert.Contains("disabled for performance", _sut.StatusText);
    }

    [Fact]
    public void ToggleFilterPanelCommand_RaisesToggleEventOnce()
    {
        var raisedCount = 0;
        _sut.ToggleFilterPanelRequested += () => raisedCount++;

        _sut.ToggleFilterPanelCommand.Execute(null);

        Assert.True(_sut.IsFilterPanelVisible);
        Assert.Equal(1, raisedCount);
    }

    [Fact]
    public void IsFilterPanelVisibleChanged_RaisesToggleEvent()
    {
        var wasRaised = false;
        _sut.ToggleFilterPanelRequested += () => wasRaised = true;

        _sut.IsFilterPanelVisible = true;

        Assert.True(wasRaised);
    }

    [Fact]
    public void SelectedTab_LargeTextMode_Shows_LargeFileViewer_Status()
    {
        var tab = CreateMockTab(mode: FileOpenMode.LargeText);
        tab.FileSize = 123L * 1024 * 1024;
        tab.Encoding = "UTF-8";

        _sut.SelectedTab = tab;

        Assert.Equal("Large file viewer: indexing lines, read-only | 123 MB | UTF-8", _sut.StatusText);
    }

    // --- NewFile ---

    [Fact]
    public void NewFile_AddsUntitledTab()
    {
        var tab = CreateMockTab("Untitled");
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);

        _sut.NewFileCommand.Execute(null);

        Assert.Single(_sut.Tabs);
        Assert.Equal(_sut.Tabs[0], _sut.SelectedTab);
    }

    [Fact]
    public void NewFile_IncrementsTabNumber()
    {
        var tab1 = CreateMockTab("Untitled");
        var tab2 = CreateMockTab("Untitled");
        _tabFactory.SetupSequence(f => f.CreateUntitled(null)).Returns(tab1).Returns(tab2);

        _sut.NewFileCommand.Execute(null);
        _sut.NewFileCommand.Execute(null);

        Assert.Equal(2, _sut.Tabs.Count);
        Assert.Equal("Untitled-2", _sut.Tabs[1].FileName);
    }

    // --- OpenFile ---

    [Fact]
    public async Task OpenFile_WithPath_AddsTab()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, "hello");
            var tab = CreateMockTab("hello.txt", tempFile);
            _tabFactory.Setup(f => f.Create()).Returns(tab);
            _fileService.Setup(f => f.ReadFileWithEncodingAsync(tempFile))
                .ReturnsAsync(new FileReadResult("hello", System.Text.Encoding.UTF8, false));

            await _sut.OpenFileCommand.ExecuteAsync(tempFile);

            Assert.Single(_sut.Tabs);
            Assert.Equal(tab, _sut.SelectedTab);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task OpenFile_NoPath_ShowsDialog()
    {
        _dialogService.Setup(d => d.ShowOpenFileDialog(It.IsAny<string>(), null)).Returns((string?)null);

        await _sut.OpenFileCommand.ExecuteAsync(null);

        _dialogService.Verify(d => d.ShowOpenFileDialog(It.IsAny<string>(), null), Times.Once);
        Assert.Empty(_sut.Tabs);
    }

    [Fact]
    public async Task OpenFile_AlreadyOpen_SelectsExistingTab()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, "hello");
            var tab = CreateMockTab("hello.txt", tempFile);
            _tabFactory.Setup(f => f.Create()).Returns(tab);
            _fileService.Setup(f => f.ReadFileWithEncodingAsync(tempFile))
                .ReturnsAsync(new FileReadResult("hello", System.Text.Encoding.UTF8, false));

            await _sut.OpenFileCommand.ExecuteAsync(tempFile);
            await _sut.OpenFileCommand.ExecuteAsync(tempFile);

            Assert.Single(_sut.Tabs);
            _tabFactory.Verify(f => f.Create(), Times.Once);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    // --- CloseTab ---

    [Fact]
    public async Task CloseTab_UnmodifiedTab_RemovesImmediately()
    {
        var tab = CreateMockTab("test.txt");
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);

        await _sut.CloseTabCoreAsync(tab);

        Assert.Empty(_sut.Tabs);
        Assert.Null(_sut.SelectedTab);
    }

    [Fact]
    public async Task CloseTab_ModifiedTab_Cancel_KeepsTab()
    {
        var tab = CreateMockTab("test.txt", isModified: true);
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        tab.IsModified = true;

        _dialogService.Setup(d => d.ShowMessage(
            It.IsAny<string>(), It.IsAny<string>(),
            DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.Cancel);

        await _sut.CloseTabCoreAsync(tab);

        Assert.Single(_sut.Tabs);
    }

    [Fact]
    public async Task CloseTab_EditedUntitledTab_PromptsAndKeepsTabOnCancel()
    {
        var tab = CreateMockTab("Untitled-1");
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        tab.Content = "unsaved";
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(),
                DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.Cancel);

        await _sut.CloseTabCoreAsync(tab);

        Assert.True(tab.IsModified);
        Assert.Single(_sut.Tabs);
        _dialogService.Verify(d => d.ShowMessage(
            It.Is<string>(message => message.Contains("Untitled-1")),
            It.IsAny<string>(),
            DialogButtons.YesNoCancel,
            DialogIcon.Warning), Times.Once);
    }

    [Fact]
    public async Task CloseTab_ModifiedTab_No_RemovesWithoutSaving()
    {
        var tab = CreateMockTab("test.txt", isModified: true);
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        tab.IsModified = true;

        _dialogService.Setup(d => d.ShowMessage(
            It.IsAny<string>(), It.IsAny<string>(),
            DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.No);

        await _sut.CloseTabCoreAsync(tab);

        Assert.Empty(_sut.Tabs);
    }

    [Fact]
    public async Task CloseTab_SelectsAdjacentTab()
    {
        var tab1 = CreateMockTab("a.txt");
        var tab2 = CreateMockTab("b.txt");
        _tabFactory.SetupSequence(f => f.CreateUntitled(null)).Returns(tab1).Returns(tab2);

        _sut.NewFileCommand.Execute(null);
        _sut.NewFileCommand.Execute(null);
        _sut.SelectedTab = tab1;

        await _sut.CloseTabCoreAsync(tab1);

        Assert.Single(_sut.Tabs);
        Assert.Equal(tab2, _sut.SelectedTab);
    }

    // --- ToggleWordWrap ---

    [Fact]
    public void ToggleWordWrap_TogglesProperty()
    {
        Assert.False(_sut.IsWordWrapEnabled);

        _sut.ToggleWordWrapCommand.Execute(null);

        Assert.True(_sut.IsWordWrapEnabled);
        _settingsService.VerifySet(s => s.WordWrapEnabled = true);
    }

    [Fact]
    public void ToggleWordWrap_UpdatesStatusText()
    {
        _sut.ToggleWordWrapCommand.Execute(null);
        Assert.Contains("On", _sut.StatusText);

        _sut.ToggleWordWrapCommand.Execute(null);
        Assert.Contains("Off", _sut.StatusText);
    }

    // --- ToggleWhitespace ---

    [Fact]
    public void ToggleWhitespace_TogglesProperty()
    {
        _sut.ToggleWhitespaceCommand.Execute(null);
        Assert.True(_sut.IsWhitespaceVisible);
        _settingsService.VerifySet(s => s.ShowWhitespace = true);
    }

    // --- Zoom ---

    [Fact]
    public void ZoomIn_IncreasesFontSize()
    {
        var initial = _sut.EditorFontSize;
        _sut.ZoomInCommand.Execute(null);
        Assert.Equal(initial + 2, _sut.EditorFontSize);
    }

    [Fact]
    public void ZoomOut_DecreasesFontSize()
    {
        var initial = _sut.EditorFontSize;
        _sut.ZoomOutCommand.Execute(null);
        Assert.Equal(initial - 2, _sut.EditorFontSize);
    }

    [Fact]
    public void ZoomIn_CapsAt72()
    {
        _sut.EditorFontSize = 72;
        _sut.ZoomInCommand.Execute(null);
        Assert.Equal(72, _sut.EditorFontSize);
    }

    [Fact]
    public void ZoomOut_CapsAt8()
    {
        _sut.EditorFontSize = 8;
        _sut.ZoomOutCommand.Execute(null);
        Assert.Equal(8, _sut.EditorFontSize);
    }

    [Fact]
    public void ResetZoom_SetsTo14()
    {
        _sut.EditorFontSize = 30;
        _sut.ResetZoomCommand.Execute(null);
        Assert.Equal(14, _sut.EditorFontSize);
    }

    // --- ChangeTheme ---

    [Fact]
    public void ChangeTheme_AppliesAndPersists()
    {
        _sut.ChangeThemeCommand.Execute("Monokai");

        _themeService.Verify(t => t.ApplyTheme("Monokai"), Times.Once);
        _settingsService.VerifySet(s => s.ThemeName = "Monokai");
        Assert.Equal("Monokai", _sut.CurrentThemeName);
    }

    // --- ConvertLineEndings ---

    [Fact]
    public void ConvertLineEndings_ConvertsContent()
    {
        var tab = CreateMockTab("test.txt");
        tab.Content = "line1\r\nline2\r\n";
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);

        _sut.ConvertLineEndingsCommand.Execute("LF");

        Assert.Equal("line1\nline2\n", _sut.SelectedTab!.Content);
        Assert.Equal("LF", _sut.LineEnding);
    }

    [Fact]
    public void ConvertLineEndings_NoTab_DoesNothing()
    {
        _sut.ConvertLineEndingsCommand.Execute("LF");
        // Should not throw
    }

    // --- OpenRecentFile ---

    [Fact]
    public async Task OpenRecentFile_FileNotFound_RemovesFromRecent()
    {
        _fileSystemService.Setup(f => f.FileExists(@"C:\gone.txt")).Returns(false);
        _sut.RecentFiles.Add(@"C:\gone.txt");

        await _sut.OpenRecentFileCommand.ExecuteAsync(@"C:\gone.txt");

        Assert.DoesNotContain(@"C:\gone.txt", _sut.RecentFiles);
    }

    // --- HasUnsavedChanges ---

    [Fact]
    public void HasUnsavedChanges_NoTabs_ReturnsFalse()
    {
        Assert.False(_sut.HasUnsavedChanges());
    }

    [Fact]
    public void HasUnsavedChanges_WithModifiedTab_ReturnsTrue()
    {
        var tab = CreateMockTab("test.txt", isModified: true);
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        tab.IsModified = true;

        Assert.True(_sut.HasUnsavedChanges());
    }

    // --- ConfirmExit ---

    [Fact]
    public async Task ConfirmExit_NoUnsaved_ReturnsTrue()
    {
        Assert.True(await _sut.ConfirmExitAsync());
    }

    [Fact]
    public async Task ConfirmExit_Cancelled_ReturnsFalse()
    {
        var tab = CreateMockTab("test.txt", isModified: true);
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        tab.IsModified = true;

        _dialogService.Setup(d => d.ShowMessage(
            It.IsAny<string>(), It.IsAny<string>(),
            DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.Cancel);

        Assert.False(await _sut.ConfirmExitAsync());
    }

    [Fact]
    public async Task ConfirmExit_EditedUntitledTab_PromptsAndCanCancel()
    {
        var tab = CreateMockTab("Untitled-1");
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        tab.Content = "unsaved";
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(),
                DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.Cancel);

        var canExit = await _sut.ConfirmExitAsync();

        Assert.False(canExit);
        Assert.True(tab.IsModified);
    }

    [Fact]
    public async Task ConfirmExit_No_ReturnsTrue()
    {
        var tab = CreateMockTab("test.txt", isModified: true);
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        tab.IsModified = true;

        _dialogService.Setup(d => d.ShowMessage(
            It.IsAny<string>(), It.IsAny<string>(),
            DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.No);

        Assert.True(await _sut.ConfirmExitAsync());
    }

    [Fact]
    public async Task PrepareForExit_NoThenShutdownSession_ExcludesOnlyDiscardedUntitledContent()
    {
        var discarded = CreateMockTab("Untitled-discarded");
        var retained = CreateMockTab("Untitled-retained");
        _tabFactory.SetupSequence(f => f.CreateUntitled(null))
            .Returns(discarded)
            .Returns(retained);
        _sut.NewFileCommand.Execute(null);
        _sut.NewFileCommand.Execute(null);
        discarded.Content = "discard me";
        retained.SetContentBaseline("restore me", isModified: false);
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(),
                DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.No);

        Assert.True(await _sut.PrepareForExitAsync());
        _sut.SaveSession();

        var persisted = Assert.Single(_shutdownSession.Files);
        Assert.Equal(retained.FileName, persisted.FilePath);
        Assert.True(persisted.IsUntitled);
        _fileSystemService.Verify(
            f => f.WriteAllTextAtomic(It.IsAny<string>(), "discard me"),
            Times.Never);
        _fileSystemService.Verify(
            f => f.WriteStreamAtomic(
                It.Is<string>(path => path.EndsWith(".txt")),
                It.IsAny<Action<Stream>>()),
            Times.Once);
    }

    [Fact]
    public async Task ConfirmExit_EditDuringSave_ReturnsFalse()
    {
        var tab = CreateMockTab("test.txt", @"C:\test.txt");
        tab.Content = "snapshot";
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        tab.IsModified = true;
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(),
                DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.Yes);
        var writeStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var writeCompletion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _fileService.Setup(f => f.WriteFileWithEncodingAsync(
                tab.FilePath,
                "snapshot",
                It.IsAny<System.Text.Encoding>(),
                It.IsAny<bool>()))
            .Returns(() =>
            {
                writeStarted.SetResult();
                return writeCompletion.Task;
            });

        var confirmTask = _sut.ConfirmExitAsync();
        await writeStarted.Task;
        tab.Content = "newer edit";
        writeCompletion.SetResult();

        Assert.False(await confirmTask);
        Assert.True(tab.IsModified);
    }

    [Fact]
    public async Task ConfirmExit_SuccessfulBinarySaveDoesNotLookLikeConcurrentEdit()
    {
        var tempFile = Path.GetTempFileName();
        EditorTabViewModel? tab = null;
        try
        {
            await File.WriteAllBytesAsync(
                tempFile,
                new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            tab = CreateMockTab(Path.GetFileName(tempFile), tempFile);
            await tab.LoadFileAsync(tempFile);
            tab.ByteBuffer!.SetByte(7, 0x0B);
            _sut.Tabs.Add(tab);
            _sut.SelectedTab = tab;
            _dialogService.Setup(d => d.ShowMessage(
                    It.IsAny<string>(), It.IsAny<string>(),
                    DialogButtons.YesNoCancel, DialogIcon.Warning))
                    .Returns(Services.Interfaces.DialogResult.Yes);

            Assert.True(await _sut.ConfirmExitAsync());
            Assert.False(tab.IsModified);
            Assert.Equal(0x0B, (await File.ReadAllBytesAsync(tempFile))[7]);
        }
        finally
        {
            tab?.Dispose();
            File.Delete(tempFile);
        }
    }

    // --- SaveSession ---

    [Fact]
    public void SaveSession_PersistsOpenTabs()
    {
        var tab = CreateMockTab("test.txt", @"C:\test.txt");
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        tab.FilePath = @"C:\test.txt";

        _sut.SaveSession();

        Assert.Equal(
            @"C:\test.txt",
            Assert.Single(_shutdownSession.Files).FilePath);
        _workspaceService.Verify(
            service => service.SaveNamedSession(
                It.IsAny<string>(),
                It.IsAny<SessionData>()),
            Times.Never);
    }

    [Fact]
    public void SaveSession_UntitledTab_WritesToTempFile()
    {
        var tab = CreateMockTab("Untitled-1");
        tab.Content = "hello world";
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);

        _sut.SaveSession();

        _fileSystemService.Verify(
            f => f.WriteStreamAtomic(
                It.Is<string>(path => path.EndsWith(".txt")),
                It.IsAny<Action<Stream>>()),
            Times.Once);
    }

    [Fact]
    public void SaveSession_SettingsFailure_DoesNotCleanPreviousSessionFiles()
    {
        var tab = CreateMockTab("Untitled-1");
        tab.Content = "hello world";
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        _shutdownSessionStore.Setup(store => store.PublishShutdownSession(
                It.IsAny<ShutdownSessionState>(),
                It.IsAny<Action<ShutdownSessionPublication>?>()))
            .Throws(new IOException("disk full"));

        Assert.Throws<IOException>(() => _sut.SaveSession());

        _fileSystemService.Verify(
            f => f.GetFiles(It.IsAny<string>(), "*.tmp", false),
            Times.Never);
    }

    [Fact]
    public async Task SaveSession_ExplicitlyDiscardedUntitledTab_IsExcluded()
    {
        var tab = CreateMockTab("Untitled-1");
        tab.Content = "discard me";
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(),
                DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.No);

        Assert.True(await _sut.PrepareForExitAsync());
        _sut.SaveSession();

        Assert.Empty(_shutdownSession.Files);
        _fileSystemService.Verify(
            f => f.WriteAllTextAtomic(It.IsAny<string>(), "discard me"),
            Times.Never);
    }

    [Fact]
    public async Task CancelExitPreparation_RestoresUntitledSessionPersistence()
    {
        var tab = CreateMockTab("Untitled-1");
        tab.Content = "keep me";
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(),
                DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.No);

        Assert.True(await _sut.PrepareForExitAsync());
        _sut.CancelExitPreparation();
        _sut.SaveSession();

        Assert.True(Assert.Single(_shutdownSession.Files).IsUntitled);
    }

    [Fact]
    public async Task SaveSession_DiscardedTabDoesNotShiftPersistedActiveIndex()
    {
        var discarded = CreateMockTab("Untitled-1");
        var selected = CreateMockTab("selected.txt", @"C:\selected.txt");
        var other = CreateMockTab("other.txt", @"C:\other.txt");
        discarded.Content = "discard";
        _sut.Tabs.Add(discarded);
        _sut.Tabs.Add(selected);
        _sut.Tabs.Add(other);
        _sut.SelectedTab = selected;
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(),
                DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.No);

        Assert.True(await _sut.PrepareForExitAsync());
        _sut.SaveSession();

        Assert.Equal(0, _shutdownSession.ActiveTabIndex);
    }

    [Fact]
    public async Task LoadSession_RestoresFileTab_Asynchronously()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, "content");
            var session = new SessionData
            {
                ActiveTabIndex = 0,
                Files =
                {
                    new SessionFileEntry { FilePath = tempFile, IsUntitled = false }
                }
            };
            _workspaceService.Setup(w => w.LoadNamedSession("saved")).Returns(session);
            _fileSystemService.Setup(f => f.FileExists(tempFile)).Returns(true);

            var tab = CreateMockTab("test.txt", tempFile);
            _tabFactory.Setup(f => f.Create()).Returns(tab);
            _fileService.Setup(f => f.ReadFileWithEncodingAsync(tempFile))
                .ReturnsAsync(new FileReadResult("content", System.Text.Encoding.UTF8, false));

            await _sut.LoadSessionCommand.ExecuteAsync("saved");

            Assert.Single(_sut.Tabs);
            Assert.Equal(tab, _sut.SelectedTab);
            Assert.Equal("Session loaded: saved", _sut.StatusText);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task LoadSession_CancelledReplacement_KeepsCurrentWorkspace()
    {
        var current = CreateMockTab("current.txt", isModified: true);
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(current);
        _sut.NewFileCommand.Execute(null);
        current.IsModified = true;
        _workspaceService.Setup(w => w.LoadNamedSession("saved"))
            .Returns(new SessionData());
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(),
                DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.Cancel);

        await _sut.LoadSessionCommand.ExecuteAsync("saved");

        Assert.Same(current, Assert.Single(_sut.Tabs));
        Assert.Same(current, _sut.SelectedTab);
        _tabFactory.Verify(f => f.Create(), Times.Never);
    }

    [Fact]
    public async Task LoadSession_SaveFailure_KeepsCurrentWorkspace()
    {
        var current = CreateMockTab("current.txt", @"C:\current.txt");
        current.Content = "unsaved";
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(current);
        _sut.NewFileCommand.Execute(null);
        current.IsModified = true;
        _workspaceService.Setup(w => w.LoadNamedSession("saved"))
            .Returns(new SessionData());
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(),
                DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.Yes);
        _fileService.Setup(f => f.WriteFileWithEncodingAsync(
                current.FilePath,
                current.Content,
                It.IsAny<System.Text.Encoding>(),
                It.IsAny<bool>()))
            .ThrowsAsync(new IOException("disk full"));

        await _sut.LoadSessionCommand.ExecuteAsync("saved");

        Assert.Same(current, Assert.Single(_sut.Tabs));
        Assert.Same(current, _sut.SelectedTab);
        Assert.Contains("Error saving", _sut.StatusText);
    }

    [Fact]
    public async Task LoadSession_DiscardChoiceIsNotPromptedTwiceWithoutNewEdits()
    {
        var current = CreateMockTab("current.txt", isModified: true);
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(current);
        _sut.NewFileCommand.Execute(null);
        current.IsModified = true;
        _workspaceService.Setup(w => w.LoadNamedSession("saved"))
            .Returns(new SessionData());
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(),
                DialogButtons.YesNoCancel, DialogIcon.Warning))
            .Returns(Services.Interfaces.DialogResult.No);

        await _sut.LoadSessionCommand.ExecuteAsync("saved");

        Assert.Empty(_sut.Tabs);
        _dialogService.Verify(d => d.ShowMessage(
            It.IsAny<string>(), It.IsAny<string>(),
            DialogButtons.YesNoCancel, DialogIcon.Warning), Times.Once);
    }

    [Fact]
    public async Task LoadSession_StagingFailure_KeepsCurrentWorkspace()
    {
        var current = CreateMockTab("current.txt");
        current.SetContentBaseline("keep", isModified: false);
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(current);
        _sut.NewFileCommand.Execute(null);
        var tempFile = Path.GetTempFileName();
        try
        {
            var session = new SessionData
            {
                Files = { new SessionFileEntry { FilePath = tempFile } }
            };
            _workspaceService.Setup(w => w.LoadNamedSession("saved")).Returns(session);
            _fileSystemService.Setup(f => f.FileExists(tempFile)).Returns(true);
            var staged = CreateMockTab("staged.txt");
            _tabFactory.Setup(f => f.Create()).Returns(staged);
            _fileService.Setup(f => f.ReadFileWithEncodingAsync(tempFile))
                .ThrowsAsync(new IOException("read failed"));

            await _sut.LoadSessionCommand.ExecuteAsync("saved");

            Assert.Same(current, Assert.Single(_sut.Tabs));
            Assert.Same(current, _sut.SelectedTab);
            Assert.Equal("keep", current.Content);
            Assert.Contains("Failed to load session", _sut.StatusText);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task LoadSession_EditDuringStaging_ReconfirmsBeforeReplacement()
    {
        var current = CreateMockTab("current.txt");
        current.SetContentBaseline("original", isModified: false);
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(current);
        _sut.NewFileCommand.Execute(null);
        var tempFile = Path.GetTempFileName();
        try
        {
            var loadStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var loadCompletion = new TaskCompletionSource<FileReadResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _workspaceService.Setup(w => w.LoadNamedSession("saved"))
                .Returns(new SessionData
                {
                    Files = { new SessionFileEntry { FilePath = tempFile } }
                });
            _fileSystemService.Setup(f => f.FileExists(tempFile)).Returns(true);
            _tabFactory.Setup(f => f.Create()).Returns(CreateMockTab("staged.txt"));
            _fileService.Setup(f => f.ReadFileWithEncodingAsync(tempFile))
                .Returns(() =>
                {
                    loadStarted.SetResult();
                    return loadCompletion.Task;
                });
            _dialogService.Setup(d => d.ShowMessage(
                    It.IsAny<string>(), It.IsAny<string>(),
                    DialogButtons.YesNoCancel, DialogIcon.Warning))
                .Returns(Services.Interfaces.DialogResult.Cancel);

            var loadTask = _sut.LoadSessionCommand.ExecuteAsync("saved");
            await loadStarted.Task;
            current.Content = "edited while loading";
            loadCompletion.SetResult(new FileReadResult(
                "replacement",
                System.Text.Encoding.UTF8,
                false));
            await loadTask;

            Assert.Same(current, Assert.Single(_sut.Tabs));
            Assert.Equal("edited while loading", current.Content);
            Assert.True(current.IsModified);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void OpenFileIdentity_NormalizesPathsButPreservesCaseVariants()
    {
        Assert.True(MainViewModel.HasSameOpenIdentity(
            @".\folder\..\file.txt",
            @".\file.txt"));
        Assert.False(MainViewModel.HasSameOpenIdentity(
            @"C:\CaseSensitive\File.txt",
            @"C:\CaseSensitive\file.txt"));
    }

    [Fact]
    public void AutoSaveIds_SavedCaseVariantsUseStableCollisionFreeTabIdentity()
    {
        var first = CreateMockTab("File.txt", @"C:\CaseSensitive\File.txt", isModified: true);
        var second = CreateMockTab("file.txt", @"C:\CaseSensitive\file.txt", isModified: true);
        _sut.Tabs.Add(first);
        _sut.Tabs.Add(second);

        var entriesBefore = _sut.GetAutoSaveEntries();
        var entriesAfter = _sut.GetAutoSaveEntries();

        Assert.Equal(2, entriesBefore.Count);
        Assert.Equal(2, entriesBefore.Select(entry => entry.Id).Distinct().Count());
        Assert.Equal(
            entriesBefore.Select(entry => entry.Id),
            entriesAfter.Select(entry => entry.Id));
        Assert.Contains(entriesBefore, entry =>
            entry.FilePath == MainViewModel.NormalizeFilePath(first.FilePath));
        Assert.Contains(entriesBefore, entry =>
            entry.FilePath == MainViewModel.NormalizeFilePath(second.FilePath));
    }

    [Fact]
    public void GetAutoSaveEntries_CapturesActiveEditorStateBeforeComposition()
    {
        var tab = CreateMockTab("Untitled-1", isModified: true);
        tab.Content = "draft";
        _sut.Tabs.Add(tab);
        _sut.SelectedTab = tab;
        var captureCalls = 0;
        _sut.EditorStateCaptureRequested += () =>
        {
            captureCalls++;
            tab.CursorOffset = 23;
            tab.ScrollOffset = 4.5;
        };

        var entry = Assert.Single(_sut.GetAutoSaveEntries());

        Assert.Equal(1, captureCalls);
        Assert.Equal(23, entry.CursorOffset);
        Assert.Equal(4.5, entry.ScrollOffset);
    }

    [Fact]
    public void SaveSessionAs_CapturesActiveEditorStateBeforeComposition()
    {
        var tab = CreateMockTab("Untitled-1", isModified: true);
        tab.Content = "draft";
        _sut.Tabs.Add(tab);
        _sut.SelectedTab = tab;
        _dialogService.Setup(service => service.ShowInputDialog(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string?>()))
            .Returns("captured");
        _sut.EditorStateCaptureRequested += () =>
        {
            tab.CursorOffset = 31;
            tab.ScrollOffset = 6.5;
        };
        SessionData? savedSession = null;
        _workspaceService.Setup(service => service.SaveNamedSession(
                "captured",
                It.IsAny<SessionData>()))
            .Callback<string, SessionData>((_, session) => savedSession = session);

        _sut.SaveSessionAsCommand.Execute(null);

        var savedFile = Assert.Single(savedSession!.Files);
        Assert.Equal(31, savedFile.CursorOffset);
        Assert.Equal(6.5, savedFile.ScrollOffset);
    }

    [Fact]
    public void AutoSaveIds_UntitledTabsRemainStableAcrossReordering()
    {
        var first = CreateMockTab("first");
        var second = CreateMockTab("second");
        _tabFactory.SetupSequence(f => f.CreateUntitled(null))
            .Returns(first)
            .Returns(second);
        _sut.NewFileCommand.Execute(null);
        _sut.NewFileCommand.Execute(null);
        first.Content = "one";
        second.Content = "two";
        var idsBefore = _sut.GetAutoSaveEntries()
            .ToDictionary(entry => entry.Content, entry => entry.Id);

        _sut.Tabs.Move(0, 1);
        var idsAfter = _sut.GetAutoSaveEntries()
            .ToDictionary(entry => entry.Content, entry => entry.Id);

        Assert.Equal(idsBefore["one"], idsAfter["one"]);
        Assert.Equal(idsBefore["two"], idsAfter["two"]);
        Assert.NotEqual(idsBefore["one"], idsBefore["two"]);
    }

    [Fact]
    public void RecoverTab_MarksRecoveredContentModified()
    {
        var tab = CreateMockTab("recovered.txt");
        _tabFactory.Setup(f => f.CreateUntitled("recovered")).Returns(tab);

        var recovered = _sut.RecoverTab(new AutoSaveEntry(
            "id", "recovered.txt", @"C:\recovered.txt", "recovered", false));

        Assert.True(recovered.IsModified);
        Assert.Equal(@"C:\recovered.txt", recovered.FilePath);
    }

    [Fact]
    public void RecoverTabs_PartialFailureReportsFailureAndKeepsRecoveredTabs()
    {
        var first = CreateMockTab("one.txt");
        _tabFactory.Setup(f => f.CreateUntitled("one")).Returns(first);
        _tabFactory.Setup(f => f.CreateUntitled("two"))
            .Throws(new InvalidOperationException("restore failed"));
        var entries = new[]
        {
            new AutoSaveEntry("one", "one.txt", null, "one", true),
            new AutoSaveEntry("two", "two.txt", null, "two", true)
        };

        var recovery = _sut.RecoverTabs(entries);

        Assert.False(recovery.Success);
        Assert.Equal(new[] { "one" }, recovery.RecoveredEntryIds);
        Assert.Same(first, Assert.Single(_sut.Tabs));
        Assert.Contains("recovery files were retained", _sut.StatusText);
    }

    // --- RestoreSession ---

    [Fact]
    public async Task RestoreSession_RestoresFileTab()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempFile, "content");
            var sessionFiles = new List<SessionFile>
            {
                new() { FilePath = tempFile, IsUntitled = false }
            };
            _settingsService.Setup(s => s.OpenFiles).Returns(sessionFiles);
            _settingsService.Setup(s => s.ActiveTabIndex).Returns(0);
            _fileSystemService.Setup(f => f.FileExists(tempFile)).Returns(true);

            var tab = CreateMockTab("test.txt", tempFile);
            _tabFactory.Setup(f => f.Create()).Returns(tab);
            _fileService.Setup(f => f.ReadFileWithEncodingAsync(tempFile))
                .ReturnsAsync(new FileReadResult("content", System.Text.Encoding.UTF8, false));

            await _sut.RestoreSessionAsync();

            Assert.Single(_sut.Tabs);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task RestoreSession_RestoresUntitledTab()
    {
        var sessionFiles = new List<SessionFile>
        {
            new() { FilePath = "Untitled-1", IsUntitled = true, Content = "saved content" }
        };
        _settingsService.Setup(s => s.OpenFiles).Returns(sessionFiles);
        _settingsService.Setup(s => s.ActiveTabIndex).Returns(0);

        var tab = CreateMockTab("Untitled-1");
        _tabFactory.Setup(f => f.CreateUntitled("saved content")).Returns(tab);

        await _sut.RestoreSessionAsync();

        Assert.Single(_sut.Tabs);
    }

    [Fact]
    public async Task RestoreSession_SkipsUntitledBinaryTabs()
    {
        var sessionFiles = new List<SessionFile>
        {
            new() { FilePath = "Untitled-1", IsUntitled = true, IsBinaryMode = true }
        };
        _settingsService.Setup(s => s.OpenFiles).Returns(sessionFiles);

        await _sut.RestoreSessionAsync();

        Assert.Empty(_sut.Tabs);
    }

    [Fact]
    public async Task RestoreSession_SkipsMissingFiles()
    {
        var sessionFiles = new List<SessionFile>
        {
            new() { FilePath = @"C:\missing.txt", IsUntitled = false }
        };
        _settingsService.Setup(s => s.OpenFiles).Returns(sessionFiles);
        _fileSystemService.Setup(f => f.FileExists(@"C:\missing.txt")).Returns(false);

        await _sut.RestoreSessionAsync();

        Assert.Empty(_sut.Tabs);
    }

    [Fact]
    public async Task RestoreSession_PartialFailureThenSaveCarriesUnresolvedEntryForward()
    {
        var unresolved = new SessionFile
        {
            FilePath = @"C:\missing.txt",
            FileName = "missing.txt",
            TabIdentity = "missing",
            SnapshotOwner = "previous-owner",
            IsModified = true,
            SnapshotGeneration = "missing-generation",
            SnapshotFile = "tab-missing.txt"
        };
        var restoredEntry = new SessionFile
        {
            FilePath = "Untitled-1",
            FileName = "Untitled-1",
            TabIdentity = "restored",
            IsUntitled = true,
            Content = "draft",
            IsActive = true
        };
        _settingsService.Setup(service => service.OpenFiles)
            .Returns(new List<SessionFile> { unresolved, restoredEntry });
        _settingsService.Setup(service => service.ActiveTabIndex).Returns(1);
        var restoredTab = CreateMockTab("Untitled-1");
        _tabFactory.Setup(factory => factory.CreateUntitled("draft"))
            .Returns(restoredTab);

        await _sut.RestoreSessionAsync();
        _sut.SaveSession();

        Assert.Same(restoredTab, Assert.Single(_sut.Tabs));
        Assert.Same(restoredTab, _sut.SelectedTab);
        Assert.Equal(2, _shutdownSession.Files.Count);
        Assert.Contains(_shutdownSession.Files, file =>
            file.TabIdentity == "missing" &&
            file.SnapshotGeneration == "missing-generation");
        Assert.Contains(_shutdownSession.Files, file =>
            file.TabIdentity == restoredTab.AutoSaveIdentity &&
            file.Content == null);
    }

    [Fact]
    public async Task RestoreSession_LoadFailure_LogsWarningAndSkipsTab()
    {
        using var trace = new TraceCapture();
        const string filePath = @"C:\broken.txt";
        var sessionFiles = new List<SessionFile>
        {
            new() { FilePath = filePath, IsUntitled = false }
        };
        _settingsService.Setup(s => s.OpenFiles).Returns(sessionFiles);
        _fileSystemService.Setup(f => f.FileExists(filePath)).Returns(true);

        var tab = CreateMockTab("broken.txt", filePath);
        _tabFactory.Setup(f => f.Create()).Returns(tab);
        _fileService.Setup(f => f.ReadFileWithEncodingAsync(filePath))
            .ThrowsAsync(new IOException("read failed"));

        await _sut.RestoreSessionAsync();
        System.Diagnostics.Trace.Flush();

        Assert.Empty(_sut.Tabs);
        Assert.Contains("Failed to restore session file", trace.Messages);
        Assert.Contains(filePath, trace.Messages);
    }

    [Fact]
    public async Task RestoreSession_SamePathWithoutStableIdentityRetainsStagedPayload()
    {
        var firstPath = Path.GetTempFileName();
        var secondPath = Path.GetTempFileName();
        try
        {
            var stagedFirst = CreateMockTab();
            var stagedSecond = CreateMockTab();
            var liveFirst = CreateMockTab(Path.GetFileName(firstPath), firstPath);
            liveFirst.SetContentBaseline("staged", isModified: false);
            var secondLoadStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var secondLoadCompletion = new TaskCompletionSource<FileReadResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _settingsService.Setup(service => service.OpenFiles).Returns(
                new List<SessionFile>
                {
                    new() { FilePath = firstPath },
                    new() { FilePath = secondPath }
                });
            _settingsService.Setup(service => service.ActiveTabIndex).Returns(0);
            _fileSystemService.Setup(service => service.FileExists(firstPath)).Returns(true);
            _fileSystemService.Setup(service => service.FileExists(secondPath)).Returns(true);
            _tabFactory.SetupSequence(factory => factory.Create())
                .Returns(stagedFirst)
                .Returns(stagedSecond);
            _fileService.Setup(service => service.ReadFileWithEncodingAsync(firstPath))
                .ReturnsAsync(new FileReadResult("staged", System.Text.Encoding.UTF8, false));
            _fileService.Setup(service => service.ReadFileWithEncodingAsync(secondPath))
                .Returns(() =>
                {
                    secondLoadStarted.SetResult();
                    return secondLoadCompletion.Task;
                });

            var restoreTask = _sut.RestoreSessionAsync();
            await secondLoadStarted.Task;
            Assert.Equal("staged", stagedFirst.Content);
            _sut.Tabs.Add(liveFirst);
            secondLoadCompletion.SetResult(
                new FileReadResult("second", System.Text.Encoding.UTF8, false));
            await restoreTask;

            Assert.Equal(
                2,
                _sut.Tabs.Count(tab =>
                    !string.IsNullOrEmpty(tab.FilePath) &&
                    MainViewModel.HasSameOpenIdentity(tab.FilePath, firstPath)));
            Assert.Contains(stagedFirst, _sut.Tabs);
            Assert.Equal("staged", stagedFirst.Content);
            Assert.Same(stagedFirst, _sut.SelectedTab);
        }
        finally
        {
            foreach (var tab in _sut.Tabs)
                tab.Dispose();
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }

    [Fact]
    public async Task RestoreSession_CaseVariantOpenedWhileLaterTabLoads_RetainsBothTabs()
    {
        var firstPath = Path.GetTempFileName();
        var secondPath = Path.GetTempFileName();
        try
        {
            var stagedFirst = CreateMockTab();
            var stagedSecond = CreateMockTab();
            var caseVariantPath = ChangeFileNameCase(firstPath);
            var liveVariant = CreateMockTab(Path.GetFileName(caseVariantPath), caseVariantPath);
            var secondLoadStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var secondLoadCompletion = new TaskCompletionSource<FileReadResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _settingsService.Setup(service => service.OpenFiles).Returns(
                new List<SessionFile>
                {
                    new() { FilePath = firstPath },
                    new() { FilePath = secondPath }
                });
            _settingsService.Setup(service => service.ActiveTabIndex).Returns(0);
            _fileSystemService.Setup(service => service.FileExists(firstPath)).Returns(true);
            _fileSystemService.Setup(service => service.FileExists(secondPath)).Returns(true);
            _tabFactory.SetupSequence(factory => factory.Create())
                .Returns(stagedFirst)
                .Returns(stagedSecond);
            _fileService.Setup(service => service.ReadFileWithEncodingAsync(firstPath))
                .ReturnsAsync(new FileReadResult("staged", System.Text.Encoding.UTF8, false));
            _fileService.Setup(service => service.ReadFileWithEncodingAsync(secondPath))
                .Returns(() =>
                {
                    secondLoadStarted.SetResult();
                    return secondLoadCompletion.Task;
                });

            var restoreTask = _sut.RestoreSessionAsync();
            await secondLoadStarted.Task;
            _sut.Tabs.Add(liveVariant);
            secondLoadCompletion.SetResult(
                new FileReadResult("second", System.Text.Encoding.UTF8, false));
            await restoreTask;

            Assert.Contains(liveVariant, _sut.Tabs);
            Assert.Contains(stagedFirst, _sut.Tabs);
            Assert.False(MainViewModel.HasSameOpenIdentity(firstPath, caseVariantPath));
            Assert.Equal("staged", stagedFirst.Content);
            Assert.Same(stagedFirst, _sut.SelectedTab);
        }
        finally
        {
            foreach (var tab in _sut.Tabs)
                tab.Dispose();
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }

    [Fact]
    public async Task RestoreSession_NewSameNameUntitledDuringLaterLoad_RetainsBothDocuments()
    {
        var laterPath = Path.GetTempFileName();
        try
        {
            var restoredUntitled = CreateMockTab();
            restoredUntitled.SetContentBaseline("restored content", isModified: true);
            var restoredLater = CreateMockTab();
            var newUntitled = CreateMockTab();
            var laterLoadStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var laterLoadCompletion = new TaskCompletionSource<FileReadResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _settingsService.Setup(service => service.OpenFiles).Returns(
                new List<SessionFile>
                {
                    new()
                    {
                        FilePath = "Untitled-1",
                        TabIdentity = "restored-identity",
                        IsUntitled = true,
                        Content = "restored content"
                    },
                    new() { FilePath = laterPath }
                });
            _settingsService.Setup(service => service.ActiveTabIndex).Returns(0);
            _fileSystemService.Setup(service => service.FileExists(laterPath)).Returns(true);
            _tabFactory.Setup(factory => factory.CreateUntitled("restored content"))
                .Returns(restoredUntitled);
            _tabFactory.Setup(factory => factory.CreateUntitled(null))
                .Returns(newUntitled);
            _tabFactory.Setup(factory => factory.Create()).Returns(restoredLater);
            _fileService.Setup(service => service.ReadFileWithEncodingAsync(laterPath))
                .Returns(() =>
                {
                    laterLoadStarted.SetResult();
                    return laterLoadCompletion.Task;
                });

            var restoreTask = _sut.RestoreSessionAsync();
            await laterLoadStarted.Task;
            _sut.NewFileCommand.Execute(null);
            newUntitled.Content = "new content";
            laterLoadCompletion.SetResult(
                new FileReadResult("later", System.Text.Encoding.UTF8, false));
            await restoreTask;

            var untitledTabs = _sut.Tabs
                .Where(tab => string.IsNullOrEmpty(tab.FilePath))
                .ToList();
            Assert.Equal(2, untitledTabs.Count);
            Assert.Equal(
                new[] { "Untitled-1", "Untitled-2" },
                untitledTabs.Select(tab => tab.FileName).Order().ToArray());
            Assert.Contains(untitledTabs, tab => tab.Content == "new content");
            Assert.Contains(untitledTabs, tab => tab.Content == "restored content");
            Assert.Equal("restored-identity", restoredUntitled.AutoSaveIdentity);
            Assert.Same(restoredUntitled, _sut.SelectedTab);
        }
        finally
        {
            foreach (var tab in _sut.Tabs)
                tab.Dispose();
            File.Delete(laterPath);
        }
    }

    [Fact]
    public async Task RestoreSession_DivergentUntitledIdentityDuringLaterLoad_RekeysForNextAutoSave()
    {
        var laterPath = Path.GetTempFileName();
        try
        {
            var stagedUntitled = CreateMockTab();
            stagedUntitled.SetContentBaseline("staged content", isModified: true);
            var restoredLater = CreateMockTab();
            var liveUntitled = CreateMockTab("Untitled-1");
            liveUntitled.RestoreAutoSaveIdentity("shared-identity");
            liveUntitled.SetContentBaseline("live content", isModified: true);
            var laterLoadStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var laterLoadCompletion = new TaskCompletionSource<FileReadResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _settingsService.Setup(service => service.OpenFiles).Returns(
                new List<SessionFile>
                {
                    new()
                    {
                        FilePath = "Untitled-1",
                        TabIdentity = "SHARED-IDENTITY",
                        IsUntitled = true,
                        Content = "staged content"
                    },
                    new() { FilePath = laterPath }
                });
            _settingsService.Setup(service => service.ActiveTabIndex).Returns(0);
            _fileSystemService.Setup(service => service.FileExists(laterPath)).Returns(true);
            _tabFactory.Setup(factory => factory.CreateUntitled("staged content"))
                .Returns(stagedUntitled);
            _tabFactory.Setup(factory => factory.Create()).Returns(restoredLater);
            _fileService.Setup(service => service.ReadFileWithEncodingAsync(laterPath))
                .Returns(() =>
                {
                    laterLoadStarted.SetResult();
                    return laterLoadCompletion.Task;
                });

            var restoreTask = _sut.RestoreSessionAsync();
            await laterLoadStarted.Task;
            _sut.Tabs.Add(liveUntitled);
            laterLoadCompletion.SetResult(
                new FileReadResult("later", System.Text.Encoding.UTF8, false));
            await restoreTask;

            var untitledTabs = _sut.Tabs
                .Where(tab => string.IsNullOrEmpty(tab.FilePath))
                .ToList();
            Assert.Equal(2, untitledTabs.Count);
            Assert.Contains(liveUntitled, _sut.Tabs);
            Assert.Contains(stagedUntitled, _sut.Tabs);
            Assert.Equal("staged content", stagedUntitled.Content);
            Assert.Equal("live content", liveUntitled.Content);
            Assert.NotEqual(
                liveUntitled.AutoSaveIdentity,
                stagedUntitled.AutoSaveIdentity,
                StringComparer.OrdinalIgnoreCase);
            var autoSaveEntries = _sut.GetAutoSaveEntries()
                .Where(entry =>
                    entry.Content is "live content" or "staged content")
                .ToList();
            Assert.Equal(2, autoSaveEntries.Count);
            Assert.Equal(
                2,
                autoSaveEntries
                    .Select(entry => entry.Id)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count());
            Assert.Equal(
                new[] { "live content", "staged content" },
                autoSaveEntries
                    .Select(entry => entry.Content)
                    .Order()
                    .ToArray());
            Assert.Same(stagedUntitled, _sut.SelectedTab);
        }
        finally
        {
            foreach (var tab in _sut.Tabs)
                tab.Dispose();
            File.Delete(laterPath);
        }
    }

    // --- Toggle commands ---

    [Fact]
    public void ToggleFolding_TogglesProperty()
    {
        Assert.True(_sut.IsFoldingEnabled);
        _sut.ToggleFoldingCommand.Execute(null);
        Assert.False(_sut.IsFoldingEnabled);
    }

    [Fact]
    public void ToggleMinimap_TogglesProperty()
    {
        Assert.False(_sut.IsMinimapVisible);
        _sut.ToggleMinimapCommand.Execute(null);
        Assert.True(_sut.IsMinimapVisible);
    }

    [Fact]
    public void ToggleAutoReload_TogglesProperty()
    {
        Assert.False(_sut.IsAutoReloadEnabled);
        _sut.ToggleAutoReloadCommand.Execute(null);
        Assert.True(_sut.IsAutoReloadEnabled);
    }

    [Fact]
    public void ToggleIndentGuides_TogglesProperty()
    {
        Assert.True(_sut.IsIndentGuidesEnabled);
        _sut.ToggleIndentGuidesCommand.Execute(null);
        Assert.False(_sut.IsIndentGuidesEnabled);
    }

    [Fact]
    public void ToggleCommandRunner_TogglesProperty()
    {
        Assert.False(_sut.IsCommandRunnerVisible);
        _sut.ToggleCommandRunnerCommand.Execute(null);
        Assert.True(_sut.IsCommandRunnerVisible);
    }

    // --- Event-raising commands ---

    [Fact]
    public void FindCommand_RaisesEvent()
    {
        bool raised = false;
        _sut.FindRequested += () => raised = true;
        _sut.FindCommand.Execute(null);
        Assert.True(raised);
    }

    [Fact]
    public void ReplaceCommand_RaisesEvent()
    {
        bool raised = false;
        _sut.ReplaceRequested += () => raised = true;
        _sut.ReplaceCommand.Execute(null);
        Assert.True(raised);
    }

    [Fact]
    public void DuplicateLineCommand_RaisesEvent()
    {
        bool raised = false;
        _sut.DuplicateLineRequested += () => raised = true;
        _sut.DuplicateLineCommand.Execute(null);
        Assert.True(raised);
    }

    [Fact]
    public void FormatDocumentCommand_RaisesEvent()
    {
        bool raised = false;
        _sut.FormatDocumentRequested += () => raised = true;
        _sut.FormatDocumentCommand.Execute(null);
        Assert.True(raised);
    }

    [Fact]
    public void FormatDocumentCommand_BinaryMode_DoesNotRaiseEvent()
    {
        _sut.SelectedTab = CreateMockTab(mode: FileOpenMode.Binary);
        bool raised = false;
        _sut.FormatDocumentRequested += () => raised = true;

        _sut.FormatDocumentCommand.Execute(null);

        Assert.False(raised);
        Assert.Contains("Hex mode", _sut.StatusText);
    }

    [Fact]
    public void CommandPaletteCommand_RaisesEvent()
    {
        bool raised = false;
        _sut.CommandPaletteRequested += () => raised = true;
        _sut.CommandPaletteCommand.Execute(null);
        Assert.True(raised);
    }

    // --- RefreshThemes ---

    [Fact]
    public void RefreshThemes_CallsServiceAndUpdates()
    {
        var newThemes = new List<ThemeDefinition> { new() { Name = "Test" } };
        _themeService.Setup(t => t.AvailableThemes).Returns(newThemes);

        _sut.RefreshThemesCommand.Execute(null);

        _themeService.Verify(t => t.RefreshCustomThemes(), Times.Once);
        Assert.Equal(newThemes, _sut.AvailableThemes);
    }

    // --- ChangeEncoding ---

    [Fact]
    public async Task ChangeEncoding_ReadsWithNewEncoding()
    {
        var tab = CreateMockTab("test.txt", @"C:\test.txt");
        _tabFactory.Setup(f => f.CreateUntitled(null)).Returns(tab);
        _sut.NewFileCommand.Execute(null);
        tab.FilePath = @"C:\test.txt";

        var bytes = System.Text.Encoding.ASCII.GetBytes("hello");
        _fileSystemService.Setup(f => f.ReadAllBytesAsync(@"C:\test.txt")).ReturnsAsync(bytes);

        await _sut.ChangeEncodingCommand.ExecuteAsync("us-ascii");

        Assert.Equal("hello", _sut.SelectedTab!.Content);
        Assert.False(_sut.SelectedTab.IsModified);
        Assert.Equal("us-ascii", _sut.SelectedTab.FileEncoding.WebName);
    }

    [Fact]
    public async Task ChangeEncoding_DirtyTab_DecliningPromptPreservesEdits()
    {
        var tab = CreateMockTab("test.txt", @"C:\test.txt");
        tab.Content = "unsaved edits";
        _sut.Tabs.Add(tab);
        _sut.SelectedTab = tab;
        _dialogService.Setup(d => d.ShowMessage(
                It.IsAny<string>(), It.IsAny<string>(), DialogButtons.YesNo, DialogIcon.Warning))
            .Returns(DialogResult.No);

        await _sut.ChangeEncodingCommand.ExecuteAsync("us-ascii");

        Assert.Equal("unsaved edits", tab.Content);
        Assert.True(tab.IsModified);
    }

    [Fact]
    public async Task Save_CancelledDialog_DoesNotReportSaved()
    {
        var tab = CreateMockTab("Untitled-1", "");
        tab.Content = "draft";
        _sut.Tabs.Add(tab);
        _sut.SelectedTab = tab;
        _sut.StatusText = "Ready";
        _dialogService.Setup(d => d.ShowSaveFileDialog(It.IsAny<string>(), "Untitled-1", null))
            .Returns((string?)null);

        await _sut.SaveCommand.ExecuteAsync(null);

        Assert.DoesNotContain("Saved:", _sut.StatusText);
        Assert.True(tab.IsModified);
    }

    [Fact]
    public void UpdateService_SelectDownloadUrl_PicksMatchingArchitectureInstaller()
    {
        var json = System.Text.Json.JsonDocument.Parse("""
        {
            "html_url": "https://github.com/gumuller/fastedit/releases/tag/v1.2.0",
            "assets": [
                { "name": "FastEdit-SelfSigned.cer", "browser_download_url": "https://example/cert.cer" },
                { "name": "FastEdit-1.2.0-arm64-setup.exe", "browser_download_url": "https://example/arm64-setup.exe" },
                { "name": "FastEdit-1.2.0-x64-setup.exe", "browser_download_url": "https://example/x64-setup.exe" }
            ]
        }
        """).RootElement;

        var x64Url = FastEdit.Services.UpdateService.SelectDownloadUrl(
            json, System.Runtime.InteropServices.Architecture.X64, "fallback");
        var arm64Url = FastEdit.Services.UpdateService.SelectDownloadUrl(
            json, System.Runtime.InteropServices.Architecture.Arm64, "fallback");

        Assert.Equal("https://example/x64-setup.exe", x64Url);
        Assert.Equal("https://example/arm64-setup.exe", arm64Url);
    }

    [Fact]
    public async Task ChangeEncoding_NoTab_DoesNothing()
    {
        await _sut.ChangeEncodingCommand.ExecuteAsync("utf-8");
        // Should not throw
    }
}
