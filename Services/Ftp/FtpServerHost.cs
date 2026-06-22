using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FubarDev.FtpServer;
using FubarDev.FtpServer.AccountManagement;
using FubarDev.FtpServer.FileSystem;
using FubarDev.FtpServer.FileSystem.DotNet;
using LiveImageDisplay.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LiveImageDisplay.Services.Ftp;

/// <summary>
/// Owns the embedded FubarDev FTP server: builds its DI container, points its
/// root at the locked session folder, wires the STOR-upload hook into the
/// <see cref="ImageIngestService"/>, and manages start/stop.
///
/// Plain FTP only — no FTPS/SFTP/TLS is configured. Passive mode is fully
/// handled by the library (optionally pinned to a port range / public address
/// from settings).
/// </summary>
public sealed class FtpServerHost : IAsyncDisposable
{
    private readonly AppSettings _settings;
    private readonly ImageIngestService _ingest;

    private ServiceProvider? _provider;
    private IFtpServerHost? _host;

    public FtpServerHost(AppSettings settings, ImageIngestService ingest)
    {
        _settings = settings;
        _ingest = ingest;
    }

    /// <summary>Human-readable description of what the camera should connect to.</summary>
    public string DisplayAddress =>
        _settings.BindIp is "0.0.0.0" or "" ? "(all interfaces)" : _settings.BindIp;

    public int Port => _settings.Port;
    public string Username => _settings.FtpUsername;
    public string Password => _settings.FtpPassword;

    /// <summary>
    /// Starts the FTP server. Throws <see cref="FtpStartException"/> with a
    /// clear message if the bind IP/port is unavailable or the server can't
    /// start — callers surface this to the user rather than crashing.
    /// </summary>
    public async Task StartAsync()
    {
        // --- Pre-flight: verify we can actually bind, for a clear error. ----
        // The library starts its listener on a background task, so a bind
        // failure (e.g. port 21 already in use) wouldn't surface cleanly.
        // Probing first lets us give an actionable message.
        PreflightBindCheck();

        var bindAddress = ResolveBindAddress(_settings.BindIp);

        var services = new ServiceCollection();

        // Capture the FubarDev command/response trace to a file so camera
        // connectivity can be diagnosed (the server is otherwise silent).
        var logPath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LiveImageDisplay", "ftp.log");
        services.AddLogging(b =>
        {
            b.SetMinimumLevel(LogLevel.Debug);
            b.AddProvider(new FileLoggerProvider(logPath));
        });

        // Register the FTP server with the on-disk file system provider.
        services.AddFtpServer(builder => builder.UseDotNetFileSystem());

        // The single camera account.
        services.AddSingleton<IMembershipProvider>(
            new CustomMembershipProvider(_settings.FtpUsername, _settings.FtpPassword));

        // The FTP root IS the locked session folder, so uploads land directly
        // in <base>\YYYY-MM-DD\<session>\ with their original filename.
        services.Configure<DotNetFileSystemOptions>(opt =>
        {
            opt.RootPath = _ingest.SessionFolder;
            opt.AllowNonEmptyDirectoryDelete = false;
        });

        // Control connection bind address + port.
        services.Configure<FtpServerOptions>(opt =>
        {
            opt.ServerAddress = _settings.BindIp;
            opt.Port = _settings.Port;
        });

        // Passive-mode data connection options (optional pinning).
        services.Configure<SimplePasvOptions>(opt =>
        {
            if (_settings.PassivePortMin is int min && _settings.PassivePortMax is int max)
            {
                opt.PasvMinPort = min;
                opt.PasvMaxPort = max;
            }
            if (!string.IsNullOrWhiteSpace(_settings.PassivePublicAddress) &&
                IPAddress.TryParse(_settings.PassivePublicAddress, out var pub))
            {
                opt.PublicAddress = pub;
            }
        });

        // --- Decorate the file system factory to catch uploads (STOR). ------
        // UseDotNetFileSystem() registered an IFileSystemClassFactory; wrap the
        // last such registration so every file system it creates notifies us.
        WrapFileSystemFactory(services);

        _provider = services.BuildServiceProvider();

        try
        {
            _host = _provider.GetRequiredService<IFtpServerHost>();
            await _host.StartAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new FtpStartException(
                $"The FTP server could not start on {DisplayAddress}:{_settings.Port}. {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Replaces the registered <see cref="IFileSystemClassFactory"/> with a
    /// decorator that re-creates the original (resolving its dependencies from
    /// DI) and wraps it. Works regardless of how UseDotNetFileSystem chose to
    /// register the factory (instance / factory / type).
    /// </summary>
    private void WrapFileSystemFactory(IServiceCollection services)
    {
        var original = services.Last(d => d.ServiceType == typeof(IFileSystemClassFactory));
        services.Remove(original);

        services.AddSingleton<IFileSystemClassFactory>(sp =>
        {
            IFileSystemClassFactory inner =
                original.ImplementationInstance as IFileSystemClassFactory
                ?? (original.ImplementationFactory is not null
                    ? (IFileSystemClassFactory)original.ImplementationFactory(sp)
                    : (IFileSystemClassFactory)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!));

            // OnFileStored runs on an FTP worker thread. Forward straight into
            // the FTP-agnostic ingest pipeline (alreadyInSessionFolder: true,
            // since the FTP root is the session folder). The UI marshals to its
            // own thread when it handles ImageReady.
            return new RecordingFileSystemClassFactory(
                inner,
                storedPath => _ingest.Ingest(storedPath, alreadyInSessionFolder: true));
        });
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_host is not null)
                await _host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort shutdown.
        }

        if (_provider is not null)
            await _provider.DisposeAsync().ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ //

    private void PreflightBindCheck()
    {
        var address = ResolveBindAddress(_settings.BindIp);
        TcpListener? probe = null;
        try
        {
            probe = new TcpListener(address, _settings.Port);
            probe.Start();
        }
        catch (SocketException ex)
        {
            throw new FtpStartException(
                $"Cannot bind FTP to {DisplayAddress}:{_settings.Port} — {ex.SocketErrorCode}. " +
                "The port may be in use (another FTP server / IIS) or the bind IP may not exist on this machine.",
                ex);
        }
        finally
        {
            probe?.Stop();
        }
    }

    /// <summary>Maps the configured bind string to an IPAddress (0.0.0.0 = Any).</summary>
    private static IPAddress ResolveBindAddress(string bindIp)
    {
        if (string.IsNullOrWhiteSpace(bindIp) || bindIp == "0.0.0.0")
            return IPAddress.Any;
        return IPAddress.TryParse(bindIp, out var addr) ? addr : IPAddress.Any;
    }
}

/// <summary>Thrown when the FTP server cannot start; carries a user-facing message.</summary>
public sealed class FtpStartException : Exception
{
    public FtpStartException(string message, Exception? inner = null) : base(message, inner) { }
}
