using System.IO;

namespace LiveImageDisplay.Services;

/// <summary>How (or whether) an arrived file can be shown on the gallery.</summary>
public enum DisplayKind
{
    /// <summary>Not displayable (e.g. an unknown type) — saved only.</summary>
    None,
    /// <summary>A JPEG — decode the file directly.</summary>
    Jpeg,
    /// <summary>A camera RAW — extract and decode its embedded JPEG preview.</summary>
    RawPreview,
}

/// <summary>Describes an image that has been filed into the current session.</summary>
public sealed class ImageReadyEventArgs : EventArgs
{
    public required string FullPath { get; init; }
    public required string FileName { get; init; }

    /// <summary>How the viewer should decode this file (or None to skip display).</summary>
    public required DisplayKind Kind { get; init; }

    /// <summary>Convenience: true when the file can be shown.</summary>
    public bool IsDisplayable => Kind != DisplayKind.None;
}

/// <summary>
/// THE decoupling seam of the app.
///
/// Every image, no matter how it arrives, flows through <see cref="Ingest"/>.
/// Today the only caller is the embedded FTP server (on STOR completion). The
/// design intentionally keeps this independent of FTP so a future input — e.g.
/// a <c>FileSystemWatcher</c> on an EOS-Utility tether folder — can call the
/// exact same method and reuse the save+display pipeline unchanged.
///
/// Responsibilities:
///   1. Ensure the file lives inside the locked session folder (copy it in if
///      it arrived elsewhere, e.g. a watched tether folder).
///   2. Classify it: JPEGs decode directly; camera RAW files are shown via
///      their embedded JPEG preview; anything else is saved but not displayed.
///   3. De-duplicate rapid repeats (some upload flows STOR-then-rename, which
///      would otherwise fire twice for one photo).
///   4. Raise <see cref="ImageReady"/> so the UI can crossfade to it.
///
/// This class does NOT touch WPF — it raises a plain event. The UI subscriber
/// is responsible for marshalling to the dispatcher thread.
/// </summary>
public sealed class ImageIngestService
{
    private static readonly string[] JpegExtensions = { ".jpg", ".jpeg" };

    /// <summary>
    /// Camera RAW formats we display via their embedded JPEG preview. All of
    /// these store one or more full JPEG streams inside the file; the viewer
    /// extracts the largest and decodes it natively. (Canon .cr3/.cr2, Nikon
    /// .nef, Sony .arw, Fuji .raf, Olympus .orf, Panasonic .rw2, Pentax .pef,
    /// and Adobe .dng all carry a JPEG preview.)
    /// </summary>
    private static readonly string[] RawExtensions =
        { ".cr3", ".cr2", ".nef", ".arw", ".raf", ".orf", ".rw2", ".pef", ".dng", ".raw" };

    private readonly object _gate = new();
    private string? _lastKey;
    private DateTime _lastKeyTimeUtc;

    /// <summary>The session folder this run is locked to. Set once at startup.</summary>
    public string SessionFolder { get; }

    /// <summary>Raised when a file has been filed into the session folder.</summary>
    public event EventHandler<ImageReadyEventArgs>? ImageReady;

    /// <summary>Raised when a file could not be ingested (surfaced as a status message).</summary>
    public event EventHandler<string>? IngestError;

    public ImageIngestService(string sessionFolder)
    {
        SessionFolder = sessionFolder;
    }

    /// <summary>
    /// Handle an image that has arrived at <paramref name="incomingPath"/>.
    /// </summary>
    /// <param name="incomingPath">Full path of the freshly-arrived file.</param>
    /// <param name="alreadyInSessionFolder">
    /// True when the caller already wrote the file inside the session folder
    /// (the FTP server does this — its root IS the session folder). False for
    /// external sources, in which case the file is copied into the session
    /// folder, preserving its original filename.
    /// </param>
    public void Ingest(string incomingPath, bool alreadyInSessionFolder)
    {
        try
        {
            if (!File.Exists(incomingPath))
                return; // vanished (e.g. partial/aborted upload) — nothing to do

            var fileName = Path.GetFileName(incomingPath);

            // 1. Make sure it's in the session folder.
            string finalPath;
            if (alreadyInSessionFolder)
            {
                finalPath = incomingPath;
            }
            else
            {
                finalPath = Path.Combine(SessionFolder, fileName);
                Directory.CreateDirectory(SessionFolder);
                // CopyTo (not move) so the original tether folder is left intact.
                File.Copy(incomingPath, finalPath, overwrite: true);
            }

            // 2. Classify: JPEG (decode directly), RAW (decode embedded
            //    preview), or other (save only).
            var kind = Classify(fileName);

            // 3. De-dupe rapid repeats for the same file.
            if (kind != DisplayKind.None && IsDuplicate(finalPath))
                return;

            // 4. Notify.
            ImageReady?.Invoke(this, new ImageReadyEventArgs
            {
                FullPath = finalPath,
                FileName = fileName,
                Kind = kind,
            });
        }
        catch (Exception ex)
        {
            IngestError?.Invoke(this, $"Could not process '{Path.GetFileName(incomingPath)}': {ex.Message}");
        }
    }

    /// <summary>
    /// Classifies a file by extension into how it should be displayed. Shared
    /// by the live ingest path and the "show oldest existing image" startup scan
    /// so both agree on what counts as displayable.
    /// </summary>
    public static DisplayKind Classify(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (JpegExtensions.Contains(ext)) return DisplayKind.Jpeg;
        if (RawExtensions.Contains(ext)) return DisplayKind.RawPreview;
        return DisplayKind.None;
    }

    /// <summary>
    /// Suppresses a second notification for the same path+size within a short
    /// window (handles STOR-then-rename and double events). Uses size rather
    /// than content hashing to stay cheap on the hot path.
    /// </summary>
    private bool IsDuplicate(string finalPath)
    {
        long size;
        try { size = new FileInfo(finalPath).Length; }
        catch { size = -1; }

        var key = $"{finalPath}|{size}";
        var nowUtc = DateTime.UtcNow;

        lock (_gate)
        {
            if (key == _lastKey && (nowUtc - _lastKeyTimeUtc).TotalMilliseconds < 1500)
                return true;

            _lastKey = key;
            _lastKeyTimeUtc = nowUtc;
            return false;
        }
    }
}
