using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FubarDev.FtpServer.BackgroundTransfer;
using FubarDev.FtpServer.FileSystem;
using FubarDev.FtpServer.FileSystem.DotNet;

namespace LiveImageDisplay.Services.Ftp;

/// <summary>
/// A thin decorator around the library's on-disk <see cref="IUnixFileSystem"/>.
/// Every method just delegates to the inner DotNet file system, EXCEPT the
/// write operations (<see cref="CreateAsync"/> / <see cref="ReplaceAsync"/>),
/// which are the FTP STOR completion points.
///
/// THIS IS THE FTP → DISPLAY TRIGGER. When the camera finishes uploading a
/// file (STOR), the library calls CreateAsync (new file) or ReplaceAsync
/// (overwrite). We let the inner file system fully write the bytes to disk,
/// then fire <see cref="FileStored"/> with the file's real on-disk path. The
/// FtpServerHost forwards that into the (FTP-agnostic) ImageIngestService.
///
/// No folder polling is involved — the write itself is the event.
/// </summary>
internal sealed class RecordingFileSystem : IUnixFileSystem
{
    private readonly IUnixFileSystem _inner;
    private readonly Action<string> _onFileStored;

    public RecordingFileSystem(IUnixFileSystem inner, Action<string> onFileStored)
    {
        _inner = inner;
        _onFileStored = onFileStored;
    }

    // ---- The two write paths we hook ------------------------------------- //

    public async Task<IBackgroundTransfer?> CreateAsync(
        IUnixDirectoryEntry targetDirectory, string fileName, Stream data, CancellationToken cancellationToken)
    {
        // Await the real write: when this returns, the bytes are on disk.
        var result = await _inner.CreateAsync(targetDirectory, fileName, data, cancellationToken)
            .ConfigureAwait(false);

        var path = CombinePath(targetDirectory, fileName);
        if (path is not null)
            _onFileStored(path);

        return result;
    }

    public async Task<IBackgroundTransfer?> ReplaceAsync(
        IUnixFileEntry fileEntry, Stream data, CancellationToken cancellationToken)
    {
        var result = await _inner.ReplaceAsync(fileEntry, data, cancellationToken)
            .ConfigureAwait(false);

        var path = LocalPath(fileEntry);
        if (path is not null)
            _onFileStored(path);

        return result;
    }

    // ---- Everything else: straight delegation ---------------------------- //

    public bool SupportsAppend => _inner.SupportsAppend;
    public bool SupportsNonEmptyDirectoryDelete => _inner.SupportsNonEmptyDirectoryDelete;
    public StringComparer FileSystemEntryComparer => _inner.FileSystemEntryComparer;
    public IUnixDirectoryEntry Root => _inner.Root;

    public Task<IReadOnlyList<IUnixFileSystemEntry>> GetEntriesAsync(IUnixDirectoryEntry directoryEntry, CancellationToken cancellationToken)
        => _inner.GetEntriesAsync(directoryEntry, cancellationToken);

    public Task<IUnixFileSystemEntry?> GetEntryByNameAsync(IUnixDirectoryEntry directoryEntry, string name, CancellationToken cancellationToken)
        => _inner.GetEntryByNameAsync(directoryEntry, name, cancellationToken);

    public Task<IUnixFileSystemEntry> MoveAsync(IUnixDirectoryEntry parent, IUnixFileSystemEntry source, IUnixDirectoryEntry target, string fileName, CancellationToken cancellationToken)
        => _inner.MoveAsync(parent, source, target, fileName, cancellationToken);

    public Task UnlinkAsync(IUnixFileSystemEntry entry, CancellationToken cancellationToken)
        => _inner.UnlinkAsync(entry, cancellationToken);

    public Task<IUnixDirectoryEntry> CreateDirectoryAsync(IUnixDirectoryEntry targetDirectory, string directoryName, CancellationToken cancellationToken)
        => _inner.CreateDirectoryAsync(targetDirectory, directoryName, cancellationToken);

    public Task<Stream> OpenReadAsync(IUnixFileEntry fileEntry, long startPosition, CancellationToken cancellationToken)
        => _inner.OpenReadAsync(fileEntry, startPosition, cancellationToken);

    public Task<IBackgroundTransfer?> AppendAsync(IUnixFileEntry fileEntry, long? startPosition, Stream data, CancellationToken cancellationToken)
        => _inner.AppendAsync(fileEntry, startPosition, data, cancellationToken);

    public Task<IUnixFileSystemEntry> SetMacTimeAsync(IUnixFileSystemEntry entry, DateTimeOffset? modify, DateTimeOffset? access, DateTimeOffset? create, CancellationToken cancellationToken)
        => _inner.SetMacTimeAsync(entry, modify, access, create, cancellationToken);

    // ---- Path helpers ---------------------------------------------------- //

    /// <summary>Full on-disk path of a created file = its parent dir + filename.</summary>
    private static string? CombinePath(IUnixDirectoryEntry targetDirectory, string fileName)
    {
        var dir = LocalPath(targetDirectory);
        return dir is null ? null : Path.Combine(dir, fileName);
    }

    /// <summary>
    /// Resolves the real filesystem path of a DotNet entry. The concrete
    /// DotNet entries expose an <c>Info</c> (FileSystemInfo) with the full
    /// path; we read it defensively so an unexpected entry type can't crash
    /// the upload.
    /// </summary>
    private static string? LocalPath(IUnixFileSystemEntry entry)
    {
        if (entry is DotNetFileSystemEntry dn)
            return dn.Info.FullName;
        return null;
    }
}
