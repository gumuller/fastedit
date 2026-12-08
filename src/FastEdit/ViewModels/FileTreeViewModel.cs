using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FastEdit.Models;
using FastEdit.Services.Interfaces;

namespace FastEdit.ViewModels;

public partial class FileTreeViewModel : ObservableObject, IDisposable
{
    private readonly IFileService _fileService;
    private readonly ISettingsService _settingsService;
    private readonly IDialogService _dialogService;
    private readonly IFileSystemService _fileSystemService;
    private readonly IGitService? _gitService;
    private readonly IDispatcherService? _dispatcherService;
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly object _gitCacheLock = new();
    private Dictionary<string, GitFileStatus> _gitStatuses = new(StringComparer.OrdinalIgnoreCase);
    private string? _gitRepoRoot;
    private Timer? _watcherDebounceTimer;
    private int _gitRefreshGeneration;
    private bool _disposed;

    [ObservableProperty]
    private ObservableCollection<FileNodeViewModel> _rootNodes = new();

    [ObservableProperty]
    private FileNodeViewModel? _selectedNode;

    [ObservableProperty]
    private string? _rootPath;

    [ObservableProperty]
    private bool _showHiddenFiles;

    private readonly List<string> _rootPaths = new();

    public IReadOnlyList<string> RootPaths => _rootPaths;

    public event EventHandler<string>? FileOpenRequested;

    public FileTreeViewModel(
        IFileService fileService,
        ISettingsService settingsService,
        IDialogService dialogService,
        IFileSystemService fileSystemService,
        IGitService? gitService = null,
        IDispatcherService? dispatcherService = null)
    {
        _fileService = fileService;
        _settingsService = settingsService;
        _dialogService = dialogService;
        _fileSystemService = fileSystemService;
        _gitService = gitService;
        _dispatcherService = dispatcherService;
        _showHiddenFiles = settingsService.ShowHiddenFiles;

        var lastFolder = settingsService.LastOpenedFolder;
        if (!string.IsNullOrEmpty(lastFolder) && _fileSystemService.DirectoryExists(lastFolder))
        {
            SetRootFolder(lastFolder);
        }
        else
        {
            var homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            SetRootFolder(homeDir);
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var folder = _dialogService.ShowFolderBrowserDialog();
        if (!string.IsNullOrEmpty(folder))
        {
            SetRootFolder(folder);
        }
    }

    [RelayCommand]
    private void ToggleHiddenFiles()
    {
        ShowHiddenFiles = !ShowHiddenFiles;
    }

    partial void OnShowHiddenFilesChanged(bool value)
    {
        _settingsService.ShowHiddenFiles = value;
        RefreshTree();
    }

    [RelayCommand]
    public void RefreshTree()
    {
        foreach (var root in RootNodes)
            root.Refresh();
        _ = RefreshGitStatusesAsync();
    }

    [RelayCommand]
    private void SetRootFolder(string path)
    {
        if (!_fileSystemService.DirectoryExists(path)) return;

        RootPath = path;
        _settingsService.LastOpenedFolder = path;
        _rootPaths.Clear();
        _rootPaths.Add(path);

        RootNodes.Clear();
        RootNodes.Add(CreateRootNode(path));
        RebuildWatchers();
        _ = RefreshGitStatusesAsync();
    }

    public void AddRootFolder(string path)
    {
        if (!_fileSystemService.DirectoryExists(path)) return;
        if (_rootPaths.Contains(path)) return;

        _rootPaths.Add(path);
        if (RootPath == null) RootPath = path;
        RootNodes.Add(CreateRootNode(path));
        RebuildWatchers();
        _ = RefreshGitStatusesAsync();
    }

    public void SetMultipleRoots(IEnumerable<string> paths)
    {
        RootNodes.Clear();
        _rootPaths.Clear();

        foreach (var path in paths)
        {
            if (!_fileSystemService.DirectoryExists(path)) continue;
            _rootPaths.Add(path);
            RootNodes.Add(CreateRootNode(path));
        }

        RootPath = _rootPaths.FirstOrDefault();
        RebuildWatchers();
        _ = RefreshGitStatusesAsync();
    }

    private FileNodeViewModel CreateRootNode(string path) =>
        new(path, true, _fileSystemService, () => ShowHiddenFiles, ResolveGitStatus) { IsExpanded = true };

    private GitFileStatus ResolveGitStatus(string fullPath)
    {
        lock (_gitCacheLock)
        {
            if (string.IsNullOrEmpty(_gitRepoRoot) || _gitStatuses.Count == 0)
                return GitFileStatus.Unmodified;

            if (!fullPath.StartsWith(_gitRepoRoot, StringComparison.OrdinalIgnoreCase))
                return GitFileStatus.Unmodified;

            var rel = Path.GetRelativePath(_gitRepoRoot, fullPath).Replace('\\', '/');
            return _gitStatuses.TryGetValue(rel, out var status) ? status : GitFileStatus.Unmodified;
        }
    }

    public async Task RefreshGitStatusesAsync()
    {
        if (_gitService == null || string.IsNullOrEmpty(RootPath))
            return;

        var generation = Interlocked.Increment(ref _gitRefreshGeneration);
        var root = RootPath;
        try
        {
            var repoRoot = await Task.Run(() => _gitService.FindRepoRoot(root));
            if (generation != Volatile.Read(ref _gitRefreshGeneration))
                return;

            Dictionary<string, GitFileStatus> statuses;
            if (!string.IsNullOrEmpty(repoRoot))
                statuses = await _gitService.GetFileStatusesAsync(repoRoot);
            else
                statuses = new Dictionary<string, GitFileStatus>(StringComparer.OrdinalIgnoreCase);

            if (generation != Volatile.Read(ref _gitRefreshGeneration))
                return;

            lock (_gitCacheLock)
            {
                _gitRepoRoot = repoRoot;
                _gitStatuses = statuses;
            }

            void Apply()
            {
                foreach (var node in RootNodes)
                    node.ApplyGitStatuses(ResolveGitStatus);
            }

            if (_dispatcherService != null)
                _dispatcherService.Invoke(Apply);
            else
                Apply();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Git status refresh failed: {0}", ex.Message);
        }
    }

    public string? CreateNewFile(FileNodeViewModel? targetNode, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var parentDir = ResolveTargetDirectory(targetNode);
        if (string.IsNullOrEmpty(parentDir)) return null;

        var fullPath = Path.Combine(parentDir, fileName.Trim());
        if (_fileSystemService.FileExists(fullPath) || _fileSystemService.DirectoryExists(fullPath))
            return null;

        _fileSystemService.WriteAllText(fullPath, string.Empty);
        RefreshTree();
        return fullPath;
    }

    public string? CreateNewFolder(FileNodeViewModel? targetNode, string folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName)) return null;
        var parentDir = ResolveTargetDirectory(targetNode);
        if (string.IsNullOrEmpty(parentDir)) return null;

        var fullPath = Path.Combine(parentDir, folderName.Trim());
        if (_fileSystemService.DirectoryExists(fullPath) || _fileSystemService.FileExists(fullPath))
            return null;

        _fileSystemService.CreateDirectory(fullPath);
        RefreshTree();
        return fullPath;
    }

    public string? RenameNode(FileNodeViewModel node, string newName)
    {
        if (node == null || string.IsNullOrWhiteSpace(newName) || string.IsNullOrEmpty(node.FullPath))
            return null;

        var parent = Path.GetDirectoryName(node.FullPath);
        if (string.IsNullOrEmpty(parent)) return null;

        var newPath = Path.Combine(parent, newName.Trim());
        if (string.Equals(node.FullPath, newPath, StringComparison.OrdinalIgnoreCase))
            return null;

        if (node.IsDirectory)
            Directory.Move(node.FullPath, newPath);
        else
            File.Move(node.FullPath, newPath);

        RefreshTree();
        return newPath;
    }

    public bool DeleteNode(FileNodeViewModel node)
    {
        if (node == null || string.IsNullOrEmpty(node.FullPath)) return false;

        if (node.IsDirectory)
            Directory.Delete(node.FullPath, recursive: true);
        else
            _fileSystemService.DeleteFile(node.FullPath);

        RefreshTree();
        return true;
    }

    public string? ResolveTargetDirectory(FileNodeViewModel? node)
    {
        if (node == null || string.IsNullOrEmpty(node.FullPath))
            return RootPath;

        return node.IsDirectory ? node.FullPath : Path.GetDirectoryName(node.FullPath);
    }

    private void RebuildWatchers()
    {
        DisposeWatchers();

        foreach (var path in _rootPaths)
        {
            if (!Directory.Exists(path))
                continue;

            try
            {
                var watcher = new FileSystemWatcher(path)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                watcher.Created += OnDirectoryStructureChanged;
                watcher.Deleted += OnDirectoryStructureChanged;
                watcher.Renamed += OnDirectoryStructureChanged;
                _watchers.Add(watcher);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("Could not watch folder '{0}': {1}", path, ex.Message);
            }
        }
    }

    private void OnDirectoryStructureChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;

        // Ignore noisy internal .git object churn
        if (e.FullPath.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            return;

        _watcherDebounceTimer ??= new Timer(_ =>
        {
            if (_disposed) return;
            if (_dispatcherService != null)
                _dispatcherService.Invoke(RefreshTree);
        });
        _watcherDebounceTimer.Change(350, Timeout.Infinite);
    }

    private void DisposeWatchers()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= OnDirectoryStructureChanged;
            watcher.Deleted -= OnDirectoryStructureChanged;
            watcher.Renamed -= OnDirectoryStructureChanged;
            watcher.Dispose();
        }
        _watchers.Clear();
    }

    [RelayCommand]
    private void OpenSelectedFile()
    {
        if (SelectedNode?.IsDirectory == false)
        {
            FileOpenRequested?.Invoke(this, SelectedNode.FullPath);
        }
    }

    partial void OnSelectedNodeChanged(FileNodeViewModel? value)
    {
        if (value?.IsDirectory == false)
        {
            // Double-click behavior handled by view
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcherDebounceTimer?.Dispose();
        DisposeWatchers();
        GC.SuppressFinalize(this);
    }
}
