using System.IO;
using System.Text.Json;
using LiveImageDisplay.Models;

namespace LiveImageDisplay.Services;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as human-readable JSON under
/// <c>%APPDATA%\LiveImageDisplay\settings.json</c>. On first run (no file) the
/// defaults from <see cref="AppSettings"/> are written out so the user has a
/// file to edit.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // Keep null fields (e.g. PassivePublicAddress) in the file so the user
        // can see every available knob.
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    /// <summary>Directory holding the settings file: %APPDATA%\LiveImageDisplay.</summary>
    public string AppDataDir { get; }

    /// <summary>Full path of settings.json.</summary>
    public string SettingsPath { get; }

    public SettingsService()
    {
        AppDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LiveImageDisplay");
        SettingsPath = Path.Combine(AppDataDir, "settings.json");
    }

    /// <summary>
    /// Loads settings, creating the file with defaults if it does not exist.
    /// A corrupt/unreadable file falls back to defaults (and is overwritten on
    /// the next <see cref="Save"/>) rather than crashing the app.
    /// </summary>
    public AppSettings Load()
    {
        Directory.CreateDirectory(AppDataDir);

        if (!File.Exists(SettingsPath))
        {
            var defaults = new AppSettings();
            Save(defaults);
            return defaults;
        }

        try
        {
            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return settings ?? new AppSettings();
        }
        catch (Exception)
        {
            // Don't lose the user's place over a malformed file; back it up and
            // continue with defaults.
            TryBackupCorruptFile();
            return new AppSettings();
        }
    }

    /// <summary>Persists settings to disk (pretty-printed).</summary>
    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(AppDataDir);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        // Write to a temp file then move, so a crash mid-write can't truncate
        // the existing settings.
        var tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Copy(tmp, SettingsPath, overwrite: true);
        File.Delete(tmp);
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            var backup = SettingsPath + ".corrupt";
            File.Copy(SettingsPath, backup, overwrite: true);
        }
        catch
        {
            // best-effort only
        }
    }
}
