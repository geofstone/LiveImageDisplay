using System.Threading.Tasks;
using FubarDev.FtpServer;
using FubarDev.FtpServer.FileSystem;

namespace LiveImageDisplay.Services.Ftp;

/// <summary>
/// Decorates the library's <see cref="IFileSystemClassFactory"/> (the DotNet
/// one registered by <c>UseDotNetFileSystem()</c>) so that every per-user
/// <see cref="IUnixFileSystem"/> it hands out is wrapped in a
/// <see cref="RecordingFileSystem"/>. That wrapper is what notices uploads.
/// </summary>
internal sealed class RecordingFileSystemClassFactory : IFileSystemClassFactory
{
    private readonly IFileSystemClassFactory _inner;
    private readonly Action<string> _onFileStored;

    public RecordingFileSystemClassFactory(IFileSystemClassFactory inner, Action<string> onFileStored)
    {
        _inner = inner;
        _onFileStored = onFileStored;
    }

    public async Task<IUnixFileSystem> Create(IAccountInformation accountInformation)
    {
        var inner = await _inner.Create(accountInformation).ConfigureAwait(false);
        return new RecordingFileSystem(inner, _onFileStored);
    }
}
