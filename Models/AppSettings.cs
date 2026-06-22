using System.IO;

namespace LiveImageDisplay.Models;

/// <summary>
/// The full, human-editable configuration for the app. Serialized as indented
/// JSON to <c>%APPDATA%\LiveImageDisplay\settings.json</c>. Created with the
/// defaults below on first run; the user can then edit the file by hand.
/// </summary>
public sealed class AppSettings
{
    // ---- Storage -----------------------------------------------------------

    /// <summary>
    /// Root folder under which dated session folders are created:
    /// <c>{BaseFolder}\YYYY-MM-DD\{session-name}\</c>.
    /// Defaults to <c>...\Pictures\StudioSessions</c>.
    /// </summary>
    public string BaseFolder { get; set; } =
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "StudioSessions");

    // ---- FTP server --------------------------------------------------------

    /// <summary>
    /// IP address the FTP server binds to. Use "0.0.0.0" to listen on every
    /// network interface, or a specific LAN address (e.g. "192.168.1.50") to
    /// match exactly what the camera is configured to connect to.
    /// </summary>
    public string BindIp { get; set; } = "0.0.0.0";

    /// <summary>FTP control port. Standard FTP is 21.</summary>
    public int Port { get; set; } = 21;

    /// <summary>Username the camera logs in with.</summary>
    public string FtpUsername { get; set; } = "camera";

    /// <summary>Password the camera logs in with.</summary>
    public string FtpPassword { get; set; } = "camera";

    /// <summary>
    /// Optional public/LAN address advertised to the client for PASV data
    /// connections. Leave null to let the server derive it from the control
    /// connection (correct for a plain LAN). Set only if there is NAT in play.
    /// </summary>
    public string? PassivePublicAddress { get; set; }

    /// <summary>
    /// Optional inclusive passive-mode data port range, e.g. 50000-50100.
    /// Leave both null to let the OS pick ephemeral ports automatically.
    /// Set a fixed range only if you need to open specific firewall ports.
    /// </summary>
    public int? PassivePortMin { get; set; }
    public int? PassivePortMax { get; set; }

    // ---- Session checkpoint ------------------------------------------------

    /// <summary>
    /// Full path of the session folder used last run. The startup checkpoint
    /// dialog offers to continue this; updated whenever a new session starts.
    /// </summary>
    public string? LastSessionPath { get; set; }

    // ---- Display preferences ----------------------------------------------

    /// <summary>Whether the current image's filename is shown by default.</summary>
    public bool ShowFilename { get; set; } = true;

    /// <summary>
    /// Whether the camera-info overlay (model, lens, ISO, aperture, shutter,
    /// focal length) is shown by default.
    /// </summary>
    public bool ShowCameraInfo { get; set; } = false;

    /// <summary>Crossfade duration in milliseconds when a new image arrives.</summary>
    public int CrossfadeMs { get; set; } = 450;

    /// <summary>Idle time (ms) before the controls overlay auto-hides.</summary>
    public int ControlsHideDelayMs { get; set; } = 3000;
}
