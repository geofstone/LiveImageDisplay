using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using LiveImageDisplay.Dialogs;
using LiveImageDisplay.Models;
using LiveImageDisplay.Services;

namespace LiveImageDisplay;

/// <summary>
/// Startup orchestration. The order matters:
///   1. Load settings (creating defaults on first run).
///   2. Run the session checkpoint dialog to decide which session folder this
///      run is locked to.
///   3. Build the FTP-agnostic ingest pipeline pointed at that folder.
///   4. Open the fullscreen viewer, which starts the FTP server on load.
/// </summary>
public partial class App : Application
{
    public SettingsService SettingsService { get; } = new();
    public AppSettings Settings { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Global exception handling. Everything is written to crash.log; only
        // genuinely unexpected, fatal errors are shown to the user. Background
        // task cancellations (the FTP server cancels per-connection tasks when a
        // client disconnects) are benign and logged silently — never as a popup
        // over the gallery.
        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            LogToFile("AppDomain", ex);
            if (!IsBenign(ex)) ShowError("AppDomain", ex);
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            // Always observe + log, but never interrupt the display for these.
            LogToFile("UnobservedTask", args.Exception);
            args.SetObserved();
        };

        try
        {
            RunStartup();
        }
        catch (Exception ex)
        {
            LogToFile("OnStartup", ex);
            ShowError("OnStartup", ex);
            Shutdown();
        }
    }

    private void RunStartup()
    {
        DiagLog.Write("Startup() begin");

        // 1. Settings.
        Settings = SettingsService.Load();
        DiagLog.Write("Settings loaded");

        // 2. Session checkpoint. The dialog returns the chosen session folder,
        //    or null if the user cancelled — in which case we exit cleanly.
        var sessionManager = new SessionManager(SettingsService, Settings);
        var checkpoint = new SessionCheckpointWindow(sessionManager);
        DiagLog.Write("Showing checkpoint dialog (ShowDialog)…");
        var ok = checkpoint.ShowDialog();
        DiagLog.Write($"ShowDialog returned: {ok}, ChosenSessionPath='{checkpoint.ChosenSessionPath}'");
        if (ok != true || string.IsNullOrEmpty(checkpoint.ChosenSessionPath))
        {
            DiagLog.Write("No session chosen → Shutdown()");
            Shutdown();
            return;
        }

        // 3. Hand the chosen session to the main window, which owns the ingest
        //    pipeline + FTP server for that session (and can switch sessions
        //    on demand without an auto-switch while running).
        var main = new MainWindow(Settings, SettingsService, sessionManager, checkpoint.ChosenSessionPath);
        MainWindow = main;
        main.Show();
        DiagLog.Write("MainWindow shown");
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogToFile("Dispatcher", e.Exception);
        e.Handled = true; // keep the app (and the display) alive
        if (!IsBenign(e.Exception))
            ShowError("Dispatcher", e.Exception);
    }

    /// <summary>
    /// True for exceptions that are normal during operation and should never
    /// interrupt the display — chiefly task/operation cancellations raised when
    /// FTP connections close.
    /// </summary>
    private static bool IsBenign(Exception? ex)
    {
        if (ex is null) return true;
        if (ex is OperationCanceledException) return true;
        if (ex is AggregateException agg)
            return agg.Flatten().InnerExceptions.All(i => i is OperationCanceledException);
        return false;
    }

    private static void LogToFile(string source, Exception? ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LiveImageDisplay");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:O}] {source}: {ex}\n\n");
        }
        catch
        {
            // logging must never throw
        }
    }

    private static void ShowError(string source, Exception? ex)
    {
        try
        {
            MessageBox.Show(ex?.Message ?? "(unknown error)",
                $"Live Image Display — {source} error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // nothing more we can do
        }
    }
}
