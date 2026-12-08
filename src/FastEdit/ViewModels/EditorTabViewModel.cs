using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FastEdit.Core.FileAnalysis;
using FastEdit.Core.HexEngine;
using FastEdit.Core.LargeFile;
using FastEdit.Infrastructure;
using FastEdit.Services.Interfaces;
using ICSharpCode.AvalonEdit.Document;

namespace FastEdit.ViewModels;

public partial class EditorTabViewModel : ObservableObject, IDisposable
{
    /// <summary>Files at or above this size open in LargeText mode (MMF-backed read-only viewer).</summary>
    public const long LargeFileThresholdBytes = 100L * 1024 * 1024;

    private readonly IFileService _fileService;
    private readonly IFileSystemService _fileSystemService;
    private readonly IDialogService _dialogService;
    private VirtualizedByteBuffer? _byteBuffer;
    private string? _binaryBackingPath;
    private bool _binaryBackingRequiresAutoSaveHandoff;
    private LargeFileDocument? _largeFileDoc;
    private TextDocument? _textDocument;
    private bool _isContentDirtyFromDocument;
    private bool _isUpdatingDocumentFromContent;
    private readonly List<TextAnchor> _bookmarkAnchors = new();
    private readonly HashSet<int> _collapsedFoldOffsets = new();
    private bool _disposed;
    private bool _isSettingContentBaseline;
    private bool _isApplyingBinaryBaseline;

    private Encoding _fileEncoding = new UTF8Encoding(false);
    private bool _hasBom;

    internal const string FileDialogFilters =
        "All Files (*.*)|*.*|" +
        "Text Files (*.txt)|*.txt|" +
        "C# Files (*.cs)|*.cs|" +
        "XML Files (*.xml)|*.xml|" +
        "JSON Files (*.json)|*.json|" +
        "JavaScript (*.js)|*.js|" +
        "TypeScript (*.ts;*.tsx)|*.ts;*.tsx|" +
        "HTML Files (*.html;*.htm)|*.html;*.htm|" +
        "CSS Files (*.css)|*.css|" +
        "Python Files (*.py)|*.py|" +
        "Markdown (*.md)|*.md|" +
        "YAML (*.yml;*.yaml)|*.yml;*.yaml|" +
        "SQL Files (*.sql)|*.sql|" +
        "PowerShell (*.ps1)|*.ps1|" +
        "Batch Files (*.bat;*.cmd)|*.bat;*.cmd|" +
        "Log Files (*.log)|*.log|" +
        "INI Files (*.ini;*.cfg)|*.ini;*.cfg|" +
        "CSV Files (*.csv)|*.csv";

    [ObservableProperty]
    private string _filePath = string.Empty;

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private FileOpenMode _mode = FileOpenMode.Text;

    public bool IsBinaryMode => Mode == FileOpenMode.Binary;
    public bool IsLargeFileMode => Mode == FileOpenMode.LargeText;

    partial void OnModeChanged(FileOpenMode value)
    {
        OnPropertyChanged(nameof(IsBinaryMode));
        OnPropertyChanged(nameof(IsLargeFileMode));
    }

    [ObservableProperty]
    private bool _isModified;

    private string _content = string.Empty;

    public string Content
    {
        get
        {
            if (_isContentDirtyFromDocument && _textDocument != null)
            {
                _content = _textDocument.Text;
                _isContentDirtyFromDocument = false;
            }

            return _content;
        }
        set
        {
            var normalized = value ?? string.Empty;
            if (_isContentDirtyFromDocument && _textDocument != null)
            {
                _content = _textDocument.Text;
                _isContentDirtyFromDocument = false;
            }

            if (string.Equals(_content, normalized, StringComparison.Ordinal) &&
                (_textDocument == null || string.Equals(_textDocument.Text, normalized, StringComparison.Ordinal)))
            {
                return;
            }

            _content = normalized;
            if (_textDocument != null && !string.Equals(_textDocument.Text, normalized, StringComparison.Ordinal))
            {
                _isUpdatingDocumentFromContent = true;
                try
                {
                    _textDocument.Text = normalized;
                }
                finally
                {
                    _isUpdatingDocumentFromContent = false;
                }
            }

            if (!_isSettingContentBaseline)
            {
                UserMutationVersion++;
                IsModified = true;
            }

            OnPropertyChanged();
        }
    }

    internal bool IsUpdatingDocumentFromContent => _isUpdatingDocumentFromContent;
    internal IList<TextAnchor> BookmarkAnchors => _bookmarkAnchors;
    internal HashSet<int> CollapsedFoldOffsets => _collapsedFoldOffsets;
    internal DateTime? LastKnownDiskWriteTimeUtc { get; set; }
    internal DateTime? LastNotifiedExternalWriteTimeUtc { get; set; }
    internal bool IsSaving { get; private set; }

    public TextDocument GetOrCreateTextDocument()
    {
        if (_textDocument == null)
        {
            _textDocument = new TextDocument(_content);
            _textDocument.UndoStack.ClearAll();
            _isContentDirtyFromDocument = false;
        }

        return _textDocument;
    }

    internal void NotifyDocumentEdited()
    {
        if (_isUpdatingDocumentFromContent)
            return;

        _isContentDirtyFromDocument = true;
        if (!_isSettingContentBaseline)
        {
            UserMutationVersion++;
            IsModified = true;
        }
    }

    [ObservableProperty]
    private long _fileSize;

    [ObservableProperty]
    private string _encoding = "UTF-8";

    [ObservableProperty]
    private int _line = 1;

    [ObservableProperty]
    private int _column = 1;

    [ObservableProperty]
    private string _syntaxLanguage = string.Empty;

    [ObservableProperty]
    private string _indentInfo = "Spaces: 4";

    // Hex editor properties
    [ObservableProperty]
    private long _hexOffset;

    [ObservableProperty]
    private int _bytesPerRow = 16;

    [ObservableProperty]
    private long _largeFileTopLine = 1;

    // Session restore state
    [ObservableProperty]
    private int _cursorOffset;

    [ObservableProperty]
    private double _scrollOffset;

    public VirtualizedByteBuffer? ByteBuffer => _byteBuffer;
    public LargeFileDocument? LargeFileDoc => _largeFileDoc;

    public Encoding FileEncoding => _fileEncoding;
    public bool HasBom => _hasBom;
    public string AutoSaveIdentity { get; private set; } = Guid.NewGuid().ToString("N");
    public long UserMutationVersion { get; private set; }
    public long ChangeVersion => UserMutationVersion;

    public EditorTabViewModel(IFileService fileService, IFileSystemService fileSystemService, IDialogService dialogService)
    {
        _fileService = fileService;
        _fileSystemService = fileSystemService;
        _dialogService = dialogService;
    }

    internal void RestoreAutoSaveIdentity(string identity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        AutoSaveIdentity = identity;
    }

    public async Task LoadFileAsync(string filePath, IProgress<double>? indexProgress = null)
    {
        ReleaseLoadedResources();

        FilePath = filePath;
        FileName = Path.GetFileName(filePath);
        Content = string.Empty;
        SyntaxLanguage = string.Empty;

        var fileInfo = new FileInfo(filePath);
        FileSize = fileInfo.Length;

        // Detect if binary
        var detector = new BinaryDetector();
        var analysis = await detector.AnalyzeFileAsync(filePath);

        Mode = FileOpenModeRouter.SelectOpenMode(FileSize, analysis);

        if (Mode == FileOpenMode.Binary)
        {
            Encoding = analysis.DetectedEncoding ?? "Binary";
            _byteBuffer = new VirtualizedByteBuffer(filePath);
            _binaryBackingPath = filePath;
            _byteBuffer.ModificationsChanged += OnByteBufferModificationsChanged;
        }
        else if (Mode == FileOpenMode.LargeText)
        {
            await RestoreLargeTextViewAsync(
                filePath,
                Path.GetFileName(filePath),
                filePath,
                indexProgress);
        }
        else
        {
            Mode = FileOpenMode.Text;
            var result = await _fileService.ReadFileWithEncodingAsync(filePath);
            SetContentBaseline(result.Content, isModified: false);
            _fileEncoding = result.Encoding;
            _hasBom = result.HasBom;
            Encoding = GetEncodingDisplayName(result.Encoding, result.HasBom);
            SyntaxLanguage = SyntaxLanguageResolver.Resolve(filePath);
            CaptureDiskWriteTime(filePath);
        }

        IsModified = false;
    }

    internal void CaptureDiskWriteTime(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;

        try
        {
            if (File.Exists(path))
            {
                var writeTime = File.GetLastWriteTimeUtc(path);
                LastKnownDiskWriteTimeUtc = writeTime;
                LastNotifiedExternalWriteTimeUtc = null;
            }
        }
        catch
        {
            // Ignore transient metadata failures
        }
    }

    internal async Task RestoreLargeTextViewAsync(
        string filePath,
        string fileName,
        string backingPath,
        IProgress<double>? indexProgress = null)
    {
        ReleaseLoadedResources();
        FilePath = filePath;
        FileName = fileName;
        Mode = FileOpenMode.LargeText;
        FileSize = new FileInfo(backingPath).Length;
        SetContentBaseline(string.Empty, isModified: false);
        SyntaxLanguage = string.Empty;
        _largeFileDoc = new LargeFileDocument(backingPath);
        Encoding = _largeFileDoc.EncodingDisplayName;
        await _largeFileDoc.BuildIndexAsync(indexProgress, CancellationToken.None);
    }

    private static string GetEncodingDisplayName(System.Text.Encoding encoding, bool hasBom)
    {
        var name = encoding.WebName.ToUpperInvariant() switch
        {
            "UTF-8" => "UTF-8",
            "UTF-16" => "UTF-16 LE",
            "UTF-16BE" => "UTF-16 BE",
            "US-ASCII" => "ASCII",
            "ISO-8859-1" => "ISO 8859-1",
            "WINDOWS-1252" => "Windows-1252",
            _ => encoding.EncodingName
        };
        return hasBom ? $"{name} with BOM" : name;
    }

    [RelayCommand]
    private async Task<bool> SaveAsync()
    {
        if (Mode == FileOpenMode.Binary)
        {
            if (_byteBuffer != null)
            {
                SaveBinaryBuffer();
                IsModified = false;
                return true;
            }
            return false;
        }

        if (Mode == FileOpenMode.LargeText)
        {
            return true;
        }

        var savePath = FilePath;

        // If untitled (no file path), prompt for Save As
        if (string.IsNullOrEmpty(savePath))
        {
            savePath = _dialogService.ShowSaveFileDialog(
                filter: FileDialogFilters,
                defaultFileName: FileName);
            if (string.IsNullOrEmpty(savePath))
                return false; // User cancelled
        }

        var changeVersion = UserMutationVersion;
        var content = Content;
        IsSaving = true;
        try
        {
            await _fileService.WriteFileWithEncodingAsync(savePath, content, _fileEncoding, _hasBom);
            CaptureDiskWriteTime(savePath);
        }
        finally
        {
            IsSaving = false;
        }

        // Update metadata after successful save
        FilePath = savePath;
        FileName = Path.GetFileName(savePath);
        FileSize = ComputeTextByteSize(content, _fileEncoding, _hasBom);
        SyntaxLanguage = Mode == FileOpenMode.Text ? SyntaxLanguageResolver.Resolve(savePath) : string.Empty;
        IsModified = UserMutationVersion != changeVersion;
        return !IsModified;
    }

    [RelayCommand]
    private async Task<bool> SaveAsAsync()
    {
        var defaultName = string.IsNullOrEmpty(FilePath) ? FileName : Path.GetFileName(FilePath);
        var savePath = _dialogService.ShowSaveFileDialog(
            filter: FileDialogFilters,
            defaultFileName: defaultName);
        if (string.IsNullOrEmpty(savePath))
            return false;

        if (Mode == FileOpenMode.Binary)
        {
            if (_byteBuffer != null)
            {
                if (AreSameFilePath(savePath, FilePath))
                {
                    SaveBinaryBuffer();
                }
                else
                {
                    _fileSystemService.WriteStreamAtomic(
                        savePath,
                        _byteBuffer.WriteSnapshot);
                    ReplaceBinaryBuffer(savePath);
                    _binaryBackingRequiresAutoSaveHandoff = false;
                }
                FileSize = _byteBuffer.Length;
            }
            else
            {
                return false;
            }
        }
        else if (Mode == FileOpenMode.LargeText)
        {
            if (string.IsNullOrEmpty(FilePath))
                return false;

            if (!string.Equals(savePath, FilePath, StringComparison.Ordinal))
            {
                _fileSystemService.CopyFile(FilePath, savePath, overwrite: true);

                _largeFileDoc?.Dispose();
                _largeFileDoc = new LargeFileDocument(savePath);
                FileSize = _largeFileDoc.FileSize;
                Encoding = _largeFileDoc.EncodingDisplayName;
                await _largeFileDoc.BuildIndexAsync(null, CancellationToken.None);
            }
        }
        else
        {
            var changeVersion = UserMutationVersion;
            var content = Content;
            IsSaving = true;
            try
            {
                await _fileService.WriteFileWithEncodingAsync(savePath, content, _fileEncoding, _hasBom);
                CaptureDiskWriteTime(savePath);
            }
            finally
            {
                IsSaving = false;
            }
            FileSize = ComputeTextByteSize(content, _fileEncoding, _hasBom);
            IsModified = UserMutationVersion != changeVersion;
        }

        FilePath = savePath;
        FileName = Path.GetFileName(savePath);
        SyntaxLanguage = SyntaxLanguageResolver.Resolve(savePath);
        if (Mode != FileOpenMode.Text)
            IsModified = false;
        return !IsModified;
    }

    public async Task<bool> SaveDocumentAsync() => await SaveAsync();

    public async Task<bool> SaveDocumentAsAsync() => await SaveAsAsync();

    public async Task ReloadWithEncodingAsync(Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        if (string.IsNullOrEmpty(FilePath))
            return;

        var bytes = await _fileSystemService.ReadAllBytesAsync(FilePath);
        var preamble = encoding.GetPreamble();
        var hasBom = preamble.Length > 0 &&
                     bytes.Length >= preamble.Length &&
                     bytes.AsSpan(0, preamble.Length).SequenceEqual(preamble);
        var offset = hasBom ? preamble.Length : 0;
        var content = encoding.GetString(bytes, offset, bytes.Length - offset);

        _fileEncoding = encoding;
        _hasBom = hasBom;
        FileSize = bytes.Length;
        Encoding = GetEncodingDisplayName(encoding, hasBom);
        SetContentBaseline(content, isModified: false);
        CaptureDiskWriteTime(FilePath);
    }

    private static long ComputeTextByteSize(string content, Encoding encoding, bool hasBom)
    {
        var preambleLength = hasBom ? encoding.GetPreamble().Length : 0;
        return preambleLength + encoding.GetByteCount(content);
    }

    public event Action<string>? StatusMessageRequested;

    [RelayCommand]
    private async Task ToggleModeAsync()
    {
        // Only allow toggle for saved files
        if (string.IsNullOrEmpty(FilePath))
        {
            StatusMessageRequested?.Invoke("Save the file first before switching between Text and Hex mode.");
            return;
        }

        // Block toggle when there are unsaved edits
        if (IsModified)
        {
            StatusMessageRequested?.Invoke("Save or discard unsaved changes before switching between Text and Hex mode.");
            return;
        }

        if (Mode == FileOpenMode.Binary)
        {
            // Binary → Text: dispose buffer, reload as text
            _byteBuffer?.Dispose();
            _byteBuffer = null;

            _largeFileDoc?.Dispose();
            _largeFileDoc = null;

            Mode = FileOpenModeRouter.SelectTextMode(FileSize);
            if (Mode == FileOpenMode.LargeText)
            {
                _largeFileDoc = new LargeFileDocument(FilePath);
                Encoding = _largeFileDoc.EncodingDisplayName;
                SyntaxLanguage = string.Empty;
                await _largeFileDoc.BuildIndexAsync(null, CancellationToken.None);
                return;
            }

            var result = await _fileService.ReadFileWithEncodingAsync(FilePath);
            SetContentBaseline(result.Content, isModified: false);
            _fileEncoding = result.Encoding;
            _hasBom = result.HasBom;
            Encoding = GetEncodingDisplayName(result.Encoding, result.HasBom);
            SyntaxLanguage = SyntaxLanguageResolver.Resolve(FilePath);
        }
        else if (Mode == FileOpenMode.Text || Mode == FileOpenMode.LargeText)
        {
            // Text → Binary: create byte buffer
            _largeFileDoc?.Dispose();
            _largeFileDoc = null;
            Mode = FileOpenMode.Binary;
            SetContentBaseline(string.Empty, isModified: false);
            Encoding = "Binary";
            SyntaxLanguage = string.Empty;
            ReplaceBinaryBuffer(FilePath);
        }
    }

    private void OnByteBufferModificationsChanged(object? sender, EventArgs e)
    {
        if (!_isApplyingBinaryBaseline && _byteBuffer?.HasModifications == true)
            UserMutationVersion++;
        IsModified = _byteBuffer?.HasModifications == true;
    }

    private void SaveBinaryBuffer()
    {
        if (_byteBuffer == null || string.IsNullOrEmpty(FilePath))
            throw new InvalidOperationException("Binary content is not available for saving.");

        _isApplyingBinaryBaseline = true;
        try
        {
            if (AreSameFilePath(_binaryBackingPath, FilePath))
            {
                _byteBuffer.Save();
            }
            else
            {
                if (_fileSystemService.FileExists(FilePath))
                {
                    throw new IOException(
                        "The original binary file may have changed since recovery. Use Save As to preserve both versions.");
                }
                _fileSystemService.WriteStreamAtomic(
                    FilePath,
                    _byteBuffer.WriteSnapshot);
                ReplaceBinaryBuffer(FilePath);
            }
            _binaryBackingRequiresAutoSaveHandoff = false;
        }
        finally
        {
            _isApplyingBinaryBaseline = false;
        }
    }

    internal void RestoreTextSnapshot(
            string filePath,
            string fileName,
            string content,
            bool isModified,
            int encodingCodePage,
            bool hasBom)
        {
            ReleaseLoadedResources();
            System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _fileEncoding = System.Text.Encoding.GetEncoding(encodingCodePage);
            _hasBom = hasBom;
            FilePath = filePath;
            FileName = fileName;
            Mode = FileOpenMode.Text;
            FileSize = _fileEncoding.GetByteCount(content);
            SetContentBaseline(content, isModified);
            Encoding = GetEncodingDisplayName(_fileEncoding, _hasBom);
            SyntaxLanguage = string.IsNullOrEmpty(filePath)
                ? string.Empty
                : SyntaxLanguageResolver.Resolve(filePath);
        }

    internal void RestoreBinarySnapshot(
            string filePath,
            string fileName,
            string snapshotPath,
            bool isModified,
            long hexOffset,
            int bytesPerRow)
        {
            ReleaseLoadedResources();
            FilePath = filePath;
            FileName = fileName;
            Mode = FileOpenMode.Binary;
            Encoding = "Binary";
            SyntaxLanguage = string.Empty;
            HexOffset = hexOffset;
            BytesPerRow = bytesPerRow;
            ReplaceBinaryBuffer(snapshotPath);
            _binaryBackingRequiresAutoSaveHandoff = false;
            FileSize = _byteBuffer!.Length;
            IsModified = isModified;
        }

        internal void RestoreAutoSaveBinarySnapshot(
            string filePath,
            string fileName,
            string snapshotPath,
            bool isModified,
            long hexOffset,
            int bytesPerRow)
        {
            RestoreBinarySnapshot(
                filePath,
                fileName,
                snapshotPath,
                isModified,
                hexOffset,
                bytesPerRow);
            _binaryBackingRequiresAutoSaveHandoff = true;
        }

    internal void WriteBinarySnapshot(Stream destination)
        {
            if (_byteBuffer == null)
                throw new InvalidOperationException("Binary content is not available.");
            _byteBuffer.WriteSnapshot(destination);
        }

        internal void ReleaseBinarySnapshotForShutdown()
        {
            if (Mode != FileOpenMode.Binary || _byteBuffer == null)
                return;

            _byteBuffer.ModificationsChanged -= OnByteBufferModificationsChanged;
            _byteBuffer.Dispose();
            _byteBuffer = null;
            _binaryBackingPath = null;
        }

        internal VirtualizedByteBuffer PrepareBinarySnapshot(string snapshotPath) =>
            new(snapshotPath);

        internal bool RequiresAutoSaveBinaryHandoff =>
            _binaryBackingRequiresAutoSaveHandoff;

        internal bool TryAdoptAutoSaveBinarySnapshot(
            string snapshotPath,
            long expectedMutationVersion,
            bool isModified)
        {
            if (!_binaryBackingRequiresAutoSaveHandoff)
                return true;
            if (UserMutationVersion != expectedMutationVersion)
                return false;

            var preparedBuffer = PrepareBinarySnapshot(snapshotPath);
            if (UserMutationVersion != expectedMutationVersion)
            {
                preparedBuffer.Dispose();
                return false;
            }

            RebaseBinarySnapshot(
                preparedBuffer,
                snapshotPath,
                isModified);
            _binaryBackingRequiresAutoSaveHandoff = true;
            return true;
        }

        internal void RebaseBinarySnapshot(
            VirtualizedByteBuffer preparedBuffer,
            string snapshotPath,
            bool isModified)
        {
            if (Mode != FileOpenMode.Binary)
            {
                preparedBuffer.Dispose();
                return;
            }

            ReplaceBinaryBuffer(preparedBuffer, snapshotPath);
            _binaryBackingRequiresAutoSaveHandoff = false;
            IsModified = isModified;
        }

    private void ReplaceBinaryBuffer(string backingPath)
        {
            ReplaceBinaryBuffer(new VirtualizedByteBuffer(backingPath), backingPath);
        }

        private void ReplaceBinaryBuffer(
            VirtualizedByteBuffer replacement,
            string backingPath)
        {
            if (_byteBuffer != null)
            {
                _byteBuffer.ModificationsChanged -= OnByteBufferModificationsChanged;
                _byteBuffer.Dispose();
            }

            _byteBuffer = replacement;
            _binaryBackingPath = backingPath;
            _byteBuffer.ModificationsChanged += OnByteBufferModificationsChanged;
    }

    public void SetContentBaseline(string content, bool isModified)
    {
        _isSettingContentBaseline = true;
        try
        {
            Content = content;
            IsModified = isModified;
        }
        finally
        {
            _isSettingContentBaseline = false;
        }
    }

    public void ReplaceContentFromDisk(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        SetContentBaseline(content, isModified: false);
        CaptureDiskWriteTime(FilePath);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ReleaseLoadedResources();
        SetContentBaseline(string.Empty, isModified: false);

        GC.SuppressFinalize(this);
    }

    private void ReleaseLoadedResources()
    {
        _byteBuffer?.Dispose();
        _byteBuffer = null;
        _binaryBackingPath = null;
        _binaryBackingRequiresAutoSaveHandoff = false;

        _largeFileDoc?.Dispose();
        _largeFileDoc = null;

        _textDocument = null;
        _isContentDirtyFromDocument = false;
        _bookmarkAnchors.Clear();
        _collapsedFoldOffsets.Clear();
    }

    internal static bool AreSameFilePath(string? firstPath, string? secondPath)
    {
        if (string.IsNullOrEmpty(firstPath) || string.IsNullOrEmpty(secondPath))
            return false;

        var firstFullPath = Path.GetFullPath(firstPath);
        var secondFullPath = Path.GetFullPath(secondPath);
        if (string.Equals(
                firstFullPath,
                secondFullPath,
                StringComparison.Ordinal))
        {
            return true;
        }
        if (!OperatingSystem.IsWindows() ||
            !string.Equals(
                firstFullPath,
                secondFullPath,
                StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(firstFullPath) ||
            !File.Exists(secondFullPath))
        {
            return false;
        }

        try
        {
            using var firstHandle = File.OpenHandle(
                firstFullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var secondHandle = File.OpenHandle(
                secondFullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(
                       firstHandle,
                       out var firstInformation) &&
                   GetFileInformationByHandle(
                       secondHandle,
                       out var secondInformation) &&
                   firstInformation.VolumeSerialNumber ==
                       secondInformation.VolumeSerialNumber &&
                   firstInformation.FileIndexHigh ==
                       secondInformation.FileIndexHigh &&
                   firstInformation.FileIndexLow ==
                       secondInformation.FileIndexLow;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        Microsoft.Win32.SafeHandles.SafeFileHandle fileHandle,
        out ByHandleFileInformation fileInformation);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
