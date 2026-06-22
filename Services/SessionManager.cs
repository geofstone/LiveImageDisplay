using System.IO;
using LiveImageDisplay.Models;

namespace LiveImageDisplay.Services;

/// <summary>
/// Owns the session-folder concept: creating <c>{base}\YYYY-MM-DD\{name}\</c>
/// folders, auto-naming them, and persisting the chosen one to settings.
///
/// The startup checkpoint (see SessionCheckpointWindow) drives the decision of
/// which session to use; this class is the mechanism that builds/validates the
/// folders and records the choice. Once a session is chosen for a run, the app
/// stays locked to it — nothing here switches sessions automatically.
/// </summary>
public sealed class SessionManager
{
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;

    public SessionManager(SettingsService settingsService, AppSettings settings)
    {
        _settingsService = settingsService;
        _settings = settings;
    }

    /// <summary>Today's date folder name, e.g. "2026-06-22".</summary>
    public static string TodayFolderName(DateTime now) => now.ToString("yyyy-MM-dd");

    /// <summary>
    /// Creates (or reuses if already present) a session folder
    /// <c>{base}\YYYY-MM-DD\{name}\</c>. If <paramref name="sessionName"/> is
    /// blank, an auto name "session-N" is chosen — the lowest N whose folder
    /// does not already exist under today's date folder.
    /// </summary>
    /// <returns>The full path of the created session folder.</returns>
    /// <exception cref="IOException">If the folder cannot be created.</exception>
    public string CreateSession(DateTime now, string? sessionName)
    {
        var dateDir = Path.Combine(_settings.BaseFolder, TodayFolderName(now));
        Directory.CreateDirectory(dateDir);

        sessionName = SanitizeName(sessionName);
        if (string.IsNullOrWhiteSpace(sessionName))
            sessionName = NextAutoName(dateDir);

        var sessionPath = Path.Combine(dateDir, sessionName);
        Directory.CreateDirectory(sessionPath);

        Persist(sessionPath);
        return sessionPath;
    }

    /// <summary>
    /// Re-creates a previously-known session folder that has gone missing
    /// (moved/deleted), at its original path, and persists it.
    /// </summary>
    public string RecreateSession(string sessionPath)
    {
        Directory.CreateDirectory(sessionPath);
        Persist(sessionPath);
        return sessionPath;
    }

    /// <summary>
    /// Marks an existing folder as the active session and persists it. Used by
    /// "Continue last session".
    /// </summary>
    public string ContinueSession(string sessionPath)
    {
        Directory.CreateDirectory(sessionPath); // no-op if it exists
        Persist(sessionPath);
        return sessionPath;
    }

    /// <summary>The last session path recorded in settings (may be null/missing).</summary>
    public string? LastSessionPath => _settings.LastSessionPath;

    /// <summary>True if a last session is recorded AND its folder still exists.</summary>
    public bool LastSessionExists =>
        !string.IsNullOrWhiteSpace(_settings.LastSessionPath) &&
        Directory.Exists(_settings.LastSessionPath);

    /// <summary>True if a last session is recorded but its folder is gone.</summary>
    public bool LastSessionMissing =>
        !string.IsNullOrWhiteSpace(_settings.LastSessionPath) &&
        !Directory.Exists(_settings.LastSessionPath);

    // ------------------------------------------------------------------ //

    /// <summary>
    /// Persist the active session path back to settings.json. This is the
    /// "launch checkpoint" record: next run we offer to continue from here.
    /// </summary>
    private void Persist(string sessionPath)
    {
        _settings.LastSessionPath = sessionPath;
        _settingsService.Save(_settings);
    }

    /// <summary>Finds the lowest "session-N" not yet present under <paramref name="dateDir"/>.</summary>
    private static string NextAutoName(string dateDir)
    {
        for (var i = 1; ; i++)
        {
            var name = $"session-{i}";
            if (!Directory.Exists(Path.Combine(dateDir, name)))
                return name;
        }
    }

    /// <summary>Strips characters that are illegal in Windows folder names.</summary>
    private static string SanitizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim()
            .Select(c => invalid.Contains(c) ? '_' : c)
            .ToArray());
        return cleaned;
    }
}
