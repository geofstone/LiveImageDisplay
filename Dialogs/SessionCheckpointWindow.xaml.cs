using System.IO;
using System.Windows;
using System.Windows.Input;
using LiveImageDisplay.Services;

namespace LiveImageDisplay.Dialogs;

/// <summary>
/// The launch checkpoint. Implements the three startup cases:
///
///   • A prior session exists and its folder is present  → offer "Continue
///     last session" (default / Enter) plus "New session".
///   • A prior session is recorded but its folder is gone → say so, offer to
///     recreate it or start a new one.
///   • No prior session (first run)                       → jump straight to
///     creating a new session.
///
/// On success, <see cref="ChosenSessionPath"/> holds the locked session folder
/// and DialogResult is true. Folder-creation failures are shown inline rather
/// than crashing.
/// </summary>
public partial class SessionCheckpointWindow : Window
{
    private readonly SessionManager _sessions;
    private readonly bool _forceNewSession;

    /// <summary>True when the prior session folder is missing (drives PrimaryButton meaning).</summary>
    private bool _recreateMode;

    /// <summary>The session folder chosen by the user (set on success).</summary>
    public string? ChosenSessionPath { get; private set; }

    /// <param name="forceNewSession">
    /// When true (used by the in-app "New session" button), skip the
    /// continue/recreate choice and go straight to creating a new session.
    /// </param>
    public SessionCheckpointWindow(SessionManager sessions, bool forceNewSession = false)
    {
        _sessions = sessions;
        _forceNewSession = forceNewSession;
        InitializeComponent();
        Loaded += (_, _) => { Services.DiagLog.Write("Checkpoint dialog Loaded"); Configure(); };
        ContentRendered += (_, _) =>
            Services.DiagLog.Write($"Checkpoint dialog ContentRendered (Left={Left}, Top={Top}, W={ActualWidth}, H={ActualHeight}, Vis={IsVisible})");
    }

    /// <summary>Pick which screen to show based on prior-session state.</summary>
    private void Configure()
    {
        if (_forceNewSession)
        {
            SubtitleText.Text = "Create a new session folder. Images will be filed here from now on.";
            ShowNewSessionScreen();
        }
        else if (_sessions.LastSessionExists)
        {
            // Case 1: continue or new.
            _recreateMode = false;
            SubtitleText.Text = "Resume your last session, or start a new one.";
            LastSessionLabel.Text = $"Last session:\n{_sessions.LastSessionPath}";
            PrimaryButton.Content = $"Continue last session  ({Path.GetFileName(_sessions.LastSessionPath)})";
            ShowChoiceScreen();
            PrimaryButton.Focus();
        }
        else if (_sessions.LastSessionMissing)
        {
            // Case 2: prior folder is gone.
            _recreateMode = true;
            SubtitleText.Text = "Your previous session folder can no longer be found " +
                                "(it may have been moved or deleted).";
            LastSessionLabel.Text = $"Missing folder:\n{_sessions.LastSessionPath}";
            PrimaryButton.Content = "Recreate that folder and continue";
            ShowChoiceScreen();
            PrimaryButton.Focus();
        }
        else
        {
            // Case 3: first run — go straight to creating a session.
            SubtitleText.Text = "Create a session folder for this shoot.";
            ShowNewSessionScreen();
        }
    }

    private void ShowChoiceScreen()
    {
        ChoiceScreen.Visibility = Visibility.Visible;
        NewSessionScreen.Visibility = Visibility.Collapsed;
    }

    private void ShowNewSessionScreen()
    {
        ChoiceScreen.Visibility = Visibility.Collapsed;
        NewSessionScreen.Visibility = Visibility.Visible;
        SessionNameBox.Focus();
    }

    private void OnShowNewSession(object sender, RoutedEventArgs e)
    {
        SubtitleText.Text = "Create a new session folder for this shoot.";
        ShowNewSessionScreen();
    }

    /// <summary>Continue (existing) or Recreate (missing), depending on state.</summary>
    private void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ChosenSessionPath = _recreateMode
                ? _sessions.RecreateSession(_sessions.LastSessionPath!)
                : _sessions.ContinueSession(_sessions.LastSessionPath!);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ShowError($"Could not open the session folder: {ex.Message}");
        }
    }

    private void OnCreateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ChosenSessionPath = _sessions.CreateSession(DateTime.Now, SessionNameBox.Text);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ShowError($"Could not create the session folder: {ex.Message}");
        }
    }

    private void OnSessionNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            OnCreateClick(sender, e);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
