using System.IO;

namespace LiveImageDisplay.Services;

/// <summary>
/// Minimal append-only trace log to %APPDATA%\LiveImageDisplay\startup.log,
/// used to diagnose startup/visibility issues. Safe to call from any thread.
/// </summary>
public static class DiagLog
{
    private static readonly object Gate = new();
    private static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LiveImageDisplay", "startup.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                File.AppendAllText(Path, $"[{DateTime.Now:HH:mm:ss.fff}] {message}\n");
            }
        }
        catch
        {
            // diagnostics must never throw
        }
    }
}
