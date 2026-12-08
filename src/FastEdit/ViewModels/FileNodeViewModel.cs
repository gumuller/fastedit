using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using FastEdit.Models;
using FastEdit.Services.Interfaces;

namespace FastEdit.ViewModels;

public partial class FileNodeViewModel : ObservableObject
{
    private readonly IFileSystemService _fileSystemService;
    private readonly Func<bool> _showHiddenFilesProvider;
    private readonly Func<string, GitFileStatus>? _gitStatusProvider;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _fullPath = string.Empty;

    [ObservableProperty]
    private bool _isDirectory;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isLoaded;

    [ObservableProperty]
    private GitFileStatus _gitStatus = GitFileStatus.Unmodified;

    [ObservableProperty]
    private ObservableCollection<FileNodeViewModel> _children = new();

    public ObservableCollection<string> LoadErrors { get; } = new();

    public string Icon => Helpers.FileIconHelper.GetIcon(Name, IsDirectory);

    public string? IconColor => IsDirectory ? null : Helpers.FileIconHelper.GetIconColor(Name);

    public string GitStatusBadge => GitStatus switch
    {
        GitFileStatus.Modified => "M",
        GitFileStatus.Added => "A",
        GitFileStatus.Untracked => "U",
        GitFileStatus.Deleted => "D",
        GitFileStatus.Renamed => "R",
        _ => string.Empty
    };

    public string? GitStatusColor => GitStatus switch
    {
        GitFileStatus.Modified => "#E2C08D",
        GitFileStatus.Added => "#73C991",
        GitFileStatus.Untracked => "#73C991",
        GitFileStatus.Deleted => "#F14C4C",
        GitFileStatus.Renamed => "#4EC9B0",
        _ => null
    };

    partial void OnGitStatusChanged(GitFileStatus value)
    {
        OnPropertyChanged(nameof(GitStatusBadge));
        OnPropertyChanged(nameof(GitStatusColor));
    }

    public FileNodeViewModel(
        string path,
        bool isDirectory,
        IFileSystemService fileSystemService,
        Func<bool>? showHiddenFilesProvider = null,
        Func<string, GitFileStatus>? gitStatusProvider = null)
    {
        _fileSystemService = fileSystemService ?? throw new ArgumentNullException(nameof(fileSystemService));
        _showHiddenFilesProvider = showHiddenFilesProvider ?? (() => false);
        _gitStatusProvider = gitStatusProvider;
        FullPath = path;
        Name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(Name))
            Name = path;

        IsDirectory = isDirectory;
        if (!isDirectory && !string.IsNullOrEmpty(path) && _gitStatusProvider != null)
            GitStatus = _gitStatusProvider(path);

        if (isDirectory)
        {
            Children.Add(new FileNodeViewModel("", false, fileSystemService) { Name = "Loading..." });
        }
    }

    public void Refresh()
    {
        if (!IsDirectory) return;

        var expandedPaths = CollectExpandedPaths();
        IsLoaded = false;
        LoadChildren();
        RestoreExpandedPaths(expandedPaths);
    }

    public void ApplyGitStatuses(Func<string, GitFileStatus> statusProvider)
    {
        if (!IsDirectory && !string.IsNullOrEmpty(FullPath))
            GitStatus = statusProvider(FullPath);

        foreach (var child in Children)
        {
            if (!string.IsNullOrEmpty(child.FullPath))
                child.ApplyGitStatuses(statusProvider);
        }
    }

    private HashSet<string> CollectExpandedPaths()
    {
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectExpandedPaths(this, expanded);
        return expanded;
    }

    private static void CollectExpandedPaths(FileNodeViewModel node, HashSet<string> expanded)
    {
        foreach (var child in node.Children)
        {
            if (child.IsDirectory && child.IsExpanded && !string.IsNullOrEmpty(child.FullPath))
            {
                expanded.Add(child.FullPath);
                CollectExpandedPaths(child, expanded);
            }
        }
    }

    private void RestoreExpandedPaths(HashSet<string> expandedPaths)
    {
        if (expandedPaths.Count == 0) return;

        foreach (var child in Children)
        {
            if (child.IsDirectory && expandedPaths.Contains(child.FullPath))
            {
                child.IsExpanded = true;
                child.RestoreExpandedPaths(expandedPaths);
            }
        }
    }

    public void LoadChildren()
    {
        if (IsLoaded || !IsDirectory) return;

        Children.Clear();
        LoadErrors.Clear();

        LoadDirectoryChildren();
        LoadFileChildren();

        IsLoaded = true;
    }

    private void LoadDirectoryChildren()
    {
        try
        {
            var directories = _fileSystemService.GetDirectories(FullPath)
                .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);

            foreach (var directory in directories)
            {
                AddChildIfVisible(directory, isDirectory: true);
            }
        }
        catch (Exception ex)
        {
            RecordLoadError($"Failed to load directories under '{FullPath}': {ex.Message}");
        }
    }

    private void LoadFileChildren()
    {
        try
        {
            var files = _fileSystemService.GetFiles(FullPath)
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                AddChildIfVisible(file, isDirectory: false);
            }
        }
        catch (Exception ex)
        {
            RecordLoadError($"Failed to load files under '{FullPath}': {ex.Message}");
        }
    }

    private void AddChildIfVisible(string path, bool isDirectory)
    {
        try
        {
            var name = Path.GetFileName(path);
            if (ShouldSkip(name, isDirectory, _showHiddenFilesProvider()))
                return;

            Children.Add(new FileNodeViewModel(
                path,
                isDirectory,
                _fileSystemService,
                _showHiddenFilesProvider,
                _gitStatusProvider));
        }
        catch (Exception ex)
        {
            RecordLoadError($"Failed to add file tree item '{path}': {ex.Message}");
        }
    }

    private static bool ShouldSkip(string name, bool isDirectory, bool showHiddenFiles)
    {
        if (string.IsNullOrEmpty(name))
            return true;

        if (isDirectory && name.StartsWith('$'))
            return true;

        if (!showHiddenFiles && name.StartsWith('.'))
            return true;

        return false;
    }

    private void RecordLoadError(string message)
    {
        LoadErrors.Add(message);
        Trace.TraceWarning(message);
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && !IsLoaded)
        {
            LoadChildren();
        }
    }
}
