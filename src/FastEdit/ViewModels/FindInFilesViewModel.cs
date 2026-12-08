using System.Collections.ObjectModel;
using System.IO;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FastEdit.Services.Interfaces;

namespace FastEdit.ViewModels;

public partial class FindInFilesViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// Maximum results retained in the UI collection for one search.
    /// </summary>
    public const int ResultLimit = 5_000;
    public const long MaxSearchFileSizeBytes = 20L * 1024 * 1024;
    private const int UiBatchSize = 50;

    private static readonly HashSet<string> DefaultExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "bin", "obj", "node_modules", "packages", ".hg", ".svn", "__pycache__"
    };

    private readonly IFileSystemService _fileSystemService;
    private readonly IDispatcherService _dispatcherService;
    private readonly IDialogService? _dialogService;
    private CancellationTokenSource? _searchCts;
    private int _searchVersion;
    private bool _disposed;

    public FindInFilesViewModel(
        IFileSystemService fileSystemService,
        IDispatcherService dispatcherService,
        IDialogService? dialogService = null)
    {
        _fileSystemService = fileSystemService;
        _dispatcherService = dispatcherService;
        _dialogService = dialogService;
    }

    [ObservableProperty]
    private string _searchPattern = string.Empty;

    [ObservableProperty]
    private string _replacePattern = string.Empty;

    [ObservableProperty]
    private bool _matchCase;

    [ObservableProperty]
    private bool _wholeWord;

    [ObservableProperty]
    private bool _useRegex;

    [ObservableProperty]
    private string _fileFilter = "*.*";

    [ObservableProperty]
    private string _excludeFilter = string.Empty;

    [ObservableProperty]
    private bool _isSearching;

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    private ObservableCollection<SearchResult> _results = new();

    public event EventHandler<(string filePath, int line)>? NavigateToResult;

    private string? _folderPath;
    public string? FolderPath
    {
        get => _folderPath;
        set
        {
            if (SetProperty(ref _folderPath, value))
                OnPropertyChanged(nameof(FolderDisplay));
        }
    }

    private IReadOnlyList<string>? _rootFolders;
    public IReadOnlyList<string>? RootFolders
    {
        get => _rootFolders;
        set
        {
            _rootFolders = value;
            OnPropertyChanged(nameof(FolderDisplay));
        }
    }

    public string FolderDisplay
    {
        get
        {
            var roots = GetEffectiveRoots();
            if (roots.Count == 0) return "(no folder selected)";
            return roots.Count == 1 ? roots[0] : $"{roots[0]} (+{roots.Count - 1} more)";
        }
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (_dialogService == null) return;
        var chosen = _dialogService.ShowFolderBrowserDialog(FolderPath);
        if (!string.IsNullOrEmpty(chosen))
        {
            FolderPath = chosen;
            RootFolders = [chosen];
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SearchAsync()
    {
        if (!CanSearch())
            return;

        var request = CreateSearchRequest();
        var version = Interlocked.Increment(ref _searchVersion);
        var searchCts = new CancellationTokenSource();
        var token = searchCts.Token;
        var previous = Interlocked.Exchange(ref _searchCts, searchCts);
        previous?.Cancel();
        BeginSearch();

        try
        {
            var summary = await Task.Run(
                () => RunSearch(request, version, searchCts, token),
                token);

            if (!IsCurrentSearch(version, searchCts))
                return;

            StatusText = summary.LimitReached
                ? $"Found {summary.MatchCount:N0} match(es) in {summary.FileCount:N0} file(s) (result limit reached)"
                : $"Found {summary.MatchCount:N0} match(es) in {summary.FileCount:N0} file(s)";
        }
        catch (OperationCanceledException) when (searchCts.IsCancellationRequested)
        {
            if (IsCurrentSearch(version, searchCts))
                StatusText = "Search cancelled";
        }
        catch (Exception ex)
        {
            if (IsCurrentSearch(version, searchCts))
                StatusText = $"Error: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(
                    Interlocked.CompareExchange(ref _searchCts, null, searchCts),
                    searchCts))
            {
                IsSearching = false;
            }

            searchCts.Dispose();
        }
    }

    [RelayCommand]
    private async Task ReplaceInFilesAsync()
    {
        if (!CanSearch() || IsSearching)
            return;

        var request = CreateSearchRequest();
        var replaceText = ReplacePattern ?? string.Empty;

        Regex regex;
        try
        {
            regex = BuildSearchRegex(request);
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
            return;
        }

        var candidateFiles = await Task.Run(() => CollectMatchingFilesForReplace(request, regex));
        if (candidateFiles.Count == 0)
        {
            StatusText = "No matches found to replace.";
            return;
        }

        if (_dialogService != null)
        {
            var confirm = _dialogService.ShowMessage(
                $"Replace all occurrences of \"{request.SearchPattern}\" with \"{replaceText}\" across {candidateFiles.Count} file(s)?",
                "Replace in Files",
                DialogButtons.YesNo,
                DialogIcon.Warning);
            if (confirm != DialogResult.Yes)
                return;
        }

        IsSearching = true;
        StatusText = "Replacing...";
        try
        {
            var (filesChanged, totalReplacements) = await Task.Run(() =>
            {
                int changed = 0;
                int replacements = 0;
                foreach (var file in candidateFiles)
                {
                    try
                    {
                        var original = _fileSystemService.ReadAllText(file);
                        var count = 0;
                        var updated = regex.Replace(original, match =>
                        {
                            count++;
                            return request.UseRegex ? match.Result(replaceText) : replaceText;
                        });
                        if (count > 0 && !string.Equals(original, updated, StringComparison.Ordinal))
                        {
                            _fileSystemService.WriteAllTextAtomic(file, updated);
                            changed++;
                            replacements += count;
                        }
                    }
                    catch (Exception ex) when (IsSkippableFileAccessException(ex))
                    {
                    }
                }
                return (changed, replacements);
            });

            StatusText = $"Replaced {totalReplacements:N0} occurrence(s) in {filesChanged:N0} file(s)";
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
        finally
        {
            IsSearching = false;
        }
    }

    private List<string> CollectMatchingFilesForReplace(SearchRequest request, Regex regex)
    {
        var files = new List<string>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (root, file) in EnumerateCandidateFiles(request))
        {
            if (!seenFiles.Add(file))
                continue;
            if (ShouldSkipFile(file, root, request))
                continue;

            try
            {
                foreach (var line in _fileSystemService.ReadLines(file))
                {
                    if (regex.IsMatch(line))
                    {
                        files.Add(file);
                        break;
                    }
                }
            }
            catch (Exception ex) when (IsSkippableFileAccessException(ex))
            {
            }
        }

        return files;
    }

    private IReadOnlyList<string> GetEffectiveRoots()
    {
        var roots = new List<string>();
        if (RootFolders is { Count: > 0 })
        {
            foreach (var r in RootFolders)
            {
                if (!string.IsNullOrEmpty(r) && _fileSystemService.DirectoryExists(r) &&
                    !roots.Contains(r, StringComparer.OrdinalIgnoreCase))
                {
                    roots.Add(r);
                }
            }
        }

        if (roots.Count == 0 && !string.IsNullOrEmpty(FolderPath) && _fileSystemService.DirectoryExists(FolderPath))
            roots.Add(FolderPath);

        return roots;
    }

    private bool CanSearch() =>
        !string.IsNullOrEmpty(SearchPattern) &&
        GetEffectiveRoots().Count > 0;

    private SearchRequest CreateSearchRequest() => new(
        GetEffectiveRoots(),
        SearchPattern,
        MatchCase,
        WholeWord,
        UseRegex,
        FileFilter,
        ExcludeFilter);

    private void BeginSearch()
    {
        IsSearching = true;
        Results.Clear();
        StatusText = "Searching...";
    }

    private SearchSummary RunSearch(
        SearchRequest request,
        int version,
        CancellationTokenSource searchCts,
        CancellationToken token)
    {
        var matcher = CreateLineMatcher(request);
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batch = new List<SearchResult>(UiBatchSize);
        var matchCount = 0;
        var fileCount = 0;

        foreach (var (root, file) in EnumerateCandidateFiles(request))
        {
            token.ThrowIfCancellationRequested();
            if (!seenFiles.Add(file))
                continue;

            if (IsPathExcluded(file, root, request))
                continue;

            fileCount++;
            if (ShouldSkipFile(file, root, request))
                continue;

            if (AddFileMatches(
                    file,
                    root,
                    matcher,
                    version,
                    searchCts,
                    token,
                    batch,
                    ref matchCount))
            {
                FlushBatch(batch, version, searchCts);
                return new SearchSummary(matchCount, fileCount, true);
            }
        }

        FlushBatch(batch, version, searchCts);
        return new SearchSummary(matchCount, fileCount, false);
    }

    private static Regex BuildSearchRegex(SearchRequest request)
    {
        var pattern = request.UseRegex ? request.SearchPattern : Regex.Escape(request.SearchPattern);
        if (request.WholeWord)
            pattern = $@"\b(?:{pattern})\b";

        var options = (request.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.Compiled;
        return new Regex(pattern, options, TimeSpan.FromSeconds(5));
    }

    private Func<string, bool> CreateLineMatcher(SearchRequest request)
    {
        if (request.UseRegex || request.WholeWord)
        {
            var regex = BuildSearchRegex(request);
            return regex.IsMatch;
        }

        var comparison = request.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return line => line.Contains(request.SearchPattern, comparison);
    }

    private IEnumerable<(string Root, string File)> EnumerateCandidateFiles(SearchRequest request)
    {
        var filters = SplitFileFilters(request.FileFilter);
        foreach (var root in request.RootFolders)
        {
            foreach (var filter in filters)
            {
                foreach (var file in EnumerateFilesSafely(root, filter))
                    yield return (root, file);
            }
        }
    }

    private bool IsPathExcluded(string file, string root, SearchRequest request)
    {
        var relative = Path.GetRelativePath(root, file);
        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Skip noisy build/VCS directories unless it's a single top-level file
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (DefaultExcludedDirectories.Contains(segments[i]))
                return true;
        }

        // User-specified exclude globs (e.g. *.min.js;dist;*.generated.cs)
        foreach (var pattern in request.ExcludePatterns)
        {
            if (MatchesSimpleGlob(relative, pattern) || MatchesSimpleGlob(Path.GetFileName(file), pattern))
                return true;
        }

        // Root .gitignore simple patterns
        foreach (var pattern in request.GetGitIgnorePatterns(root, _fileSystemService))
        {
            if (MatchesSimpleGlob(relative, pattern) || MatchesSimpleGlob(Path.GetFileName(file), pattern))
                return true;
        }

        return false;
    }

    private static bool MatchesSimpleGlob(string path, string pattern)
    {
        var normalizedPath = path.Replace('\\', '/');
        var normalizedPattern = pattern.Replace('\\', '/').Trim();
        if (string.IsNullOrEmpty(normalizedPattern)) return false;

        // Directory pattern ending in '/'
        if (normalizedPattern.EndsWith('/'))
        {
            var dirToken = normalizedPattern.TrimEnd('/');
            return normalizedPath.StartsWith(dirToken + "/", StringComparison.OrdinalIgnoreCase) ||
                   normalizedPath.Contains("/" + dirToken + "/", StringComparison.OrdinalIgnoreCase);
        }

        if (!normalizedPattern.Contains('*') && !normalizedPattern.Contains('?'))
        {
            return normalizedPath.Equals(normalizedPattern, StringComparison.OrdinalIgnoreCase) ||
                   normalizedPath.StartsWith(normalizedPattern + "/", StringComparison.OrdinalIgnoreCase) ||
                   normalizedPath.Contains("/" + normalizedPattern + "/", StringComparison.OrdinalIgnoreCase);
        }

        var regexPattern = "^" + Regex.Escape(normalizedPattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
        return Regex.IsMatch(normalizedPath, regexPattern, RegexOptions.IgnoreCase);
    }

    private static string[] SplitFileFilters(string fileFilter)
    {
        var filters = fileFilter.Split(';', '|', ',')
            .Select(f => f.Trim())
            .Where(f => !string.IsNullOrEmpty(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return filters.Length == 0 ? ["*.*"] : filters;
    }

    private IEnumerable<string> EnumerateFilesSafely(string folderPath, string filter)
    {
        IEnumerable<string> files;
        try
        {
            files = _fileSystemService.EnumerateFiles(folderPath, filter, recursive: true);
        }
        catch (Exception ex) when (IsSkippableFileAccessException(ex))
        {
            return [];
        }

        return EnumerateSafely(files);
    }

    private static IEnumerable<string> EnumerateSafely(IEnumerable<string> files)
    {
        if (!TryGetEnumerator(files, out var enumerator))
            yield break;

        using (enumerator)
        {
            while (TryMoveNext(enumerator, out var file))
                yield return file;
        }
    }

    private static bool TryGetEnumerator(
        IEnumerable<string> files,
        out IEnumerator<string> enumerator)
    {
        try
        {
            enumerator = files.GetEnumerator();
            return true;
        }
        catch (Exception ex) when (IsSkippableFileAccessException(ex))
        {
            enumerator = null!;
            return false;
        }
    }

    private static bool TryMoveNext(
        IEnumerator<string> enumerator,
        out string file)
    {
        try
        {
            if (enumerator.MoveNext())
            {
                file = enumerator.Current;
                return true;
            }
        }
        catch (Exception ex) when (IsSkippableFileAccessException(ex))
        {
        }

        file = string.Empty;
        return false;
    }

    private bool ShouldSkipFile(string file, string root, SearchRequest request)
    {
        try
        {
            using var checkStream = _fileSystemService.OpenRead(file);
            if (checkStream.CanSeek && checkStream.Length > MaxSearchFileSizeBytes)
                return true;

            var buffer = new byte[Math.Min(8192, checkStream.Length)];
            var bytesRead = checkStream.Read(buffer, 0, buffer.Length);
            return IsBinary(buffer, bytesRead);
        }
        catch (Exception ex) when (IsSkippableFileAccessException(ex))
        {
            return true;
        }
    }

    private bool AddFileMatches(
        string file,
        string root,
        Func<string, bool> matcher,
        int version,
        CancellationTokenSource searchCts,
        CancellationToken token,
        List<SearchResult> batch,
        ref int matchCount)
    {
        try
        {
            var lineNumber = 0;
            foreach (var line in _fileSystemService.ReadLines(file))
            {
                token.ThrowIfCancellationRequested();
                lineNumber++;
                if (!matcher(line))
                    continue;

                batch.Add(CreateSearchResult(file, root, line, lineNumber));
                matchCount++;
                if (batch.Count >= UiBatchSize)
                    FlushBatch(batch, version, searchCts);

                if (matchCount >= ResultLimit)
                    return true;
            }

            return false;
        }
        catch (Exception ex) when (IsSkippableFileAccessException(ex))
        {
            return false;
        }
    }

    private static SearchResult CreateSearchResult(
        string file,
        string root,
        string line,
        int lineNumber)
    {
        return new SearchResult
        {
            FilePath = file,
            RelativePath = Path.GetRelativePath(root, file),
            LineNumber = lineNumber,
            LineText = line.TrimStart(),
            FileName = Path.GetFileName(file)
        };
    }

    private void FlushBatch(
        List<SearchResult> batch,
        int version,
        CancellationTokenSource searchCts)
    {
        if (batch.Count == 0)
            return;

        var pending = batch.ToArray();
        batch.Clear();
        _dispatcherService.Invoke(() =>
        {
            if (!IsCurrentSearch(version, searchCts))
                return;

            foreach (var result in pending)
                Results.Add(result);
        });
    }

    private static bool IsSkippableFileAccessException(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException;

    [RelayCommand]
    private void NavigateTo(SearchResult? result)
    {
        if (result == null) return;
        NavigateToResult?.Invoke(this, (result.FilePath, result.LineNumber));
    }

    [RelayCommand]
    private void ClearResults()
    {
        CancelAndInvalidateSearch();
        Results.Clear();
        StatusText = "Ready";
        IsSearching = false;
    }

    [RelayCommand]
    private void CancelSearch()
    {
        Volatile.Read(ref _searchCts)?.Cancel();
    }

    private bool IsCurrentSearch(
        int version,
        CancellationTokenSource searchCts) =>
        version == Volatile.Read(ref _searchVersion) &&
        ReferenceEquals(Volatile.Read(ref _searchCts), searchCts);

    private void CancelAndInvalidateSearch()
    {
        Interlocked.Increment(ref _searchVersion);
        var searchCts = Interlocked.Exchange(ref _searchCts, null);
        searchCts?.Cancel();
    }

    private static bool IsBinary(byte[] buffer, int length)
    {
        if (length >= 2 &&
            ((buffer[0] == 0xFF && buffer[1] == 0xFE) || (buffer[0] == 0xFE && buffer[1] == 0xFF)))
        {
            return false; // UTF-16 BOM text file
        }

        int nullCount = 0;
        for (int i = 0; i < length; i++)
        {
            byte b = buffer[i];
            if (b == 0) nullCount++;
            else if (b < 8) return true;
        }

        if (nullCount == 0)
            return false;

        // Allow BOM-less UTF-16 text files
        if (length >= 4)
        {
            int le = 0, be = 0;
            for (int i = 0; i < length - 1; i += 2)
            {
                if (buffer[i] >= 0x20 && buffer[i] < 0x7F && buffer[i + 1] == 0) le++;
                if (buffer[i] == 0 && buffer[i + 1] >= 0x20 && buffer[i + 1] < 0x7F) be++;
            }
            int pairs = length / 2;
            if (le > pairs * 0.5 || be > pairs * 0.5)
                return false;
        }

        return true;
    }

    private sealed class SearchRequest
    {
        private readonly Dictionary<string, string[]> _gitIgnoreCache = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<string> RootFolders { get; }
        public string SearchPattern { get; }
        public bool MatchCase { get; }
        public bool WholeWord { get; }
        public bool UseRegex { get; }
        public string FileFilter { get; }
        public string[] ExcludePatterns { get; }

        public SearchRequest(
            IReadOnlyList<string> rootFolders,
            string searchPattern,
            bool matchCase,
            bool wholeWord,
            bool useRegex,
            string fileFilter,
            string excludeFilter)
        {
            RootFolders = rootFolders;
            SearchPattern = searchPattern;
            MatchCase = matchCase;
            WholeWord = wholeWord;
            UseRegex = useRegex;
            FileFilter = fileFilter;
            ExcludePatterns = string.IsNullOrWhiteSpace(excludeFilter)
                ? Array.Empty<string>()
                : excludeFilter.Split(';', '|', ',')
                    .Select(p => p.Trim())
                    .Where(p => !string.IsNullOrEmpty(p))
                    .ToArray();
        }

        public string[] GetGitIgnorePatterns(string root, IFileSystemService fileSystem)
        {
            if (_gitIgnoreCache.TryGetValue(root, out var cached))
                return cached;

            var gitIgnorePath = Path.Combine(root, ".gitignore");
            var patterns = Array.Empty<string>();
            try
            {
                if (fileSystem.FileExists(gitIgnorePath))
                {
                    patterns = fileSystem.ReadLines(gitIgnorePath)
                        .Select(l => l.Trim())
                        .Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith('#') && !l.StartsWith('!'))
                        .ToArray();
                }
            }
            catch
            {
                patterns = Array.Empty<string>();
            }

            _gitIgnoreCache[root] = patterns;
            return patterns;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        CancelAndInvalidateSearch();
        GC.SuppressFinalize(this);
    }

    private readonly record struct SearchSummary(
        int MatchCount,
        int FileCount,
        bool LimitReached);
}

public class SearchResult
{
    public string FilePath { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public int LineNumber { get; set; }
    public string LineText { get; set; } = string.Empty;

    public string Display => $"{RelativePath}:{LineNumber}  {LineText}";
}
