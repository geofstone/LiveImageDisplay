using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiveImageDisplay.Dialogs;
using LiveImageDisplay.Models;
using LiveImageDisplay.Services;
using LiveImageDisplay.Services.Ftp;

namespace LiveImageDisplay;

/// <summary>
/// The fullscreen gallery viewer plus auto-hiding controls. It owns the ingest
/// pipeline and FTP server for the currently-active session, and wires
/// <see cref="ImageIngestService.ImageReady"/> → crossfade.
/// </summary>
public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly SessionManager _sessions;
    private string _sessionPath;

    // Per-session services (rebuilt when switching sessions).
    private ImageIngestService? _ingest;
    private FtpServerHost? _ftpHost;

    // Crossfade: two stacked Image elements; we fade a new one in over the old.
    private Image _front;
    private Image _back;

    // Drops stale decodes during burst shooting (only the newest image wins).
    private int _displaySeq;

    // Auto-hide controls.
    private readonly DispatcherTimer _hideTimer = new();
    private DispatcherTimer? _toastTimer;
    private bool _controlsVisible = true;

    private bool _isFullscreen = true;
    private bool _showFilename;
    private bool _showCameraInfo;

    /// <summary>EXIF of the image currently on screen (for the info overlay).</summary>
    private ImageInfo? _currentInfo;

    public MainWindow(AppSettings settings, SettingsService settingsService,
        SessionManager sessions, string sessionPath)
    {
        _settings = settings;
        _settingsService = settingsService;
        _sessions = sessions;
        _sessionPath = sessionPath;

        InitializeComponent();

        _front = ImageA;
        _back = ImageB;
        _showFilename = _settings.ShowFilename;
        _showCameraInfo = _settings.ShowCameraInfo;

        _hideTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, _settings.ControlsHideDelayMs));
        _hideTimer.Tick += (_, _) => HideControls();

        Loaded += OnLoaded;
        Closed += OnClosedHandler;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        WaitingHint.Text =
            $"The TV will show photos as your camera uploads them over FTP.";
        ApplyFilenameVisibility();
        UpdateCameraInfoPanel();
        await StartSessionAsync(_sessionPath);
        ResetHideTimer();
    }

    // ====================================================================== //
    //  Session + FTP lifecycle
    // ====================================================================== //

    /// <summary>
    /// Builds the ingest pipeline + FTP server for <paramref name="sessionPath"/>
    /// and starts listening. Surfaces a sticky error toast if the server can't
    /// bind, rather than crashing.
    /// </summary>
    private async Task StartSessionAsync(string sessionPath)
    {
        _sessionPath = sessionPath;

        _ingest = new ImageIngestService(sessionPath);
        _ingest.ImageReady += OnImageReady;
        _ingest.IngestError += OnIngestError;

        _ftpHost = new FtpServerHost(_settings, _ingest);

        UpdateStatusPanel();

        // Build the image timeline from photos already in the session and show
        // the newest, rather than a blank "waiting" screen. Done before the
        // server starts so any freshly-uploaded image supersedes it.
        LoadSessionImages(sessionPath);

        StatState.Text = "Starting…";

        try
        {
            await _ftpHost.StartAsync();
            StatState.Text = "Listening";
            StatState.Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0xD6, 0x6B));
        }
        catch (FtpStartException ex)
        {
            StatState.Text = "FTP failed";
            StatState.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
            ShowToast(ex.Message, sticky: true);
        }
    }

    /// <summary>Tears down the current session's server and starts a new one.</summary>
    private async Task SwitchSessionAsync(string newSessionPath)
    {
        if (_ingest is not null)
        {
            _ingest.ImageReady -= OnImageReady;
            _ingest.IngestError -= OnIngestError;
        }
        if (_ftpHost is not null)
            await _ftpHost.DisposeAsync();

        await StartSessionAsync(newSessionPath);
        ShowToast($"Switched to session: {Path.GetFileName(newSessionPath)}");
    }

    private void UpdateStatusPanel()
    {
        StatAddress.Text = DescribeBindAddress();
        StatPort.Text = _settings.Port.ToString();
        StatUser.Text = _settings.FtpUsername;
        StatPass.Text = _settings.FtpPassword;
        StatSession.Text = _sessionPath;
    }

    /// <summary>
    /// Describes the listening address. When bound to all interfaces we also
    /// list the machine's LAN IPv4 addresses, so the user can confirm the
    /// camera is pointed at the right one.
    /// </summary>
    private string DescribeBindAddress()
    {
        if (_settings.BindIp is not ("0.0.0.0" or ""))
            return _settings.BindIp;

        var locals = GetLocalIPv4Addresses();
        return locals.Count > 0
            ? $"0.0.0.0  →  {string.Join(", ", locals)}"
            : "0.0.0.0 (all interfaces)";
    }

    private static List<string> GetLocalIPv4Addresses()
    {
        var result = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ua.Address))
                        result.Add(ua.Address.ToString());
                }
            }
        }
        catch
        {
            // best-effort — status panel still shows the bind string
        }
        return result.Distinct().ToList();
    }

    // ====================================================================== //
    //  Receive → display wiring
    // ====================================================================== //

    // --- Image timeline + navigation ------------------------------------- //
    // _images is the session's displayable photos in time order (oldest→newest).
    // _index points at the one on screen. _followLive means "auto-jump to new
    // arrivals"; it turns off when the user navigates back, and on again when
    // they return to the newest. Left/Right arrows step through time.

    private readonly List<string> _images = new();
    private int _index = -1;
    private bool _followLive = true;

    /// <summary>
    /// Fired (on an FTP worker thread) when a file has been filed into the
    /// session folder. Marshals onto the UI thread, appends to the timeline, and
    /// immediately jumps to and displays the new photo — even if the user was
    /// reviewing older shots (the newest shot always wins on the live TV). The
    /// previous images stay in the timeline and remain reachable with ← .
    /// </summary>
    private void OnImageReady(object? sender, ImageReadyEventArgs e)
    {
        if (e.Kind == DisplayKind.None)
        {
            // Unknown type: saved to the session folder, but nothing to show.
            Dispatcher.InvokeAsync(() => ShowToast($"Saved {e.FileName} (type not displayable)"));
            return;
        }

        Dispatcher.InvokeAsync(() =>
        {
            var idx = _images.IndexOf(e.FullPath);
            if (idx < 0) { _images.Add(e.FullPath); idx = _images.Count - 1; }

            _index = idx;
            _followLive = true;
            DisplayCurrent();
        });
    }

    private void OnIngestError(object? sender, string message)
        => Dispatcher.InvokeAsync(() => ShowToast(message, sticky: false));

    /// <summary>
    /// On (re)joining a session, builds the timeline from images already in the
    /// folder (time order) and shows the newest, so the screen isn't blank.
    /// Stays in "follow live" mode so the next upload still takes over, and the
    /// earlier shots remain reachable with ← .
    /// </summary>
    private void LoadSessionImages(string sessionFolder)
    {
        _images.Clear();
        _index = -1;
        _followLive = true;

        try
        {
            _images.AddRange(Directory.EnumerateFiles(sessionFolder)
                .Where(p => ImageIngestService.Classify(Path.GetFileName(p)) != DisplayKind.None)
                .Select(p => new { Path = p, Time = File.GetLastWriteTimeUtc(p) })
                .OrderBy(x => x.Time).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Path));
        }
        catch
        {
            // best-effort — a scan failure just leaves the "waiting" screen
        }

        if (_images.Count > 0)
        {
            _index = _images.Count - 1; // newest
            DisplayCurrent();
        }
    }

    /// <summary>Steps the timeline by <paramref name="delta"/> (−1 older, +1 newer).</summary>
    private void Navigate(int delta)
    {
        if (_images.Count == 0) return;
        NavigateTo(Math.Clamp(_index + delta, 0, _images.Count - 1));
    }

    /// <summary>Jumps to an absolute timeline index and displays it.</summary>
    private void NavigateTo(int target)
    {
        if (_images.Count == 0) return;
        target = Math.Clamp(target, 0, _images.Count - 1);
        if (target == _index) return;
        _index = target;
        // Re-enable live-follow only when parked on the newest image.
        _followLive = _index == _images.Count - 1;
        DisplayCurrent();
    }

    /// <summary>Decodes + shows whatever <see cref="_index"/> points at.</summary>
    private void DisplayCurrent()
    {
        if (_index < 0 || _index >= _images.Count) return;
        var path = _images[_index];
        var name = Path.GetFileName(path);
        _ = DisplayImageAsync(path, name, ImageIngestService.Classify(name));
    }

    /// <summary>A decoded, display-ready image plus its EXIF metadata.</summary>
    private readonly record struct DecodeResult(BitmapSource Image, ImageInfo Info);

    private async Task DisplayImageAsync(string fullPath, string fileName, DisplayKind kind)
    {
        var seq = ++_displaySeq;
        try
        {
            // Decode off the UI thread. JPEGs decode directly; RAW files are
            // shown via their largest embedded JPEG preview. Both read EXIF and
            // apply the orientation tag so portrait shots display upright.
            var result = await Task.Run(() => kind == DisplayKind.RawPreview
                ? DecodeRawPreview(fullPath)
                : (DecodeResult?)DecodeJpeg(fullPath));

            if (result is null)
            {
                await Dispatcher.InvokeAsync(() =>
                    ShowToast($"Saved {fileName} (no embedded preview found to display)"));
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                // During a burst, only show the newest decode.
                if (seq != _displaySeq) return;
                Crossfade(result.Value.Image);
                _currentInfo = result.Value.Info;
                // Show the filename, plus a position counter when navigating a
                // timeline of more than one image (and a LIVE tag at the edge).
                var atLiveEdge = _followLive && _index == _images.Count - 1;
                FilenameText.Text = _images.Count > 1
                    ? $"{fileName}    {_index + 1}/{_images.Count}{(atLiveEdge ? "  • LIVE" : "")}"
                    : fileName;
                UpdateCameraInfoPanel();
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() =>
                ShowToast($"Could not display '{fileName}': {ex.Message}"));
        }
    }

    /// <summary>
    /// Decodes a JPEG file into a frozen <see cref="BitmapImage"/> on a
    /// background thread. We read the bytes ourselves (the file is already fully
    /// written by the time STOR completes), peek the JPEG dimensions so large
    /// camera JPEGs can be downscaled during decode, then decode + freeze so the
    /// result is safe to hand to the UI thread.
    /// </summary>
    private static DecodeResult DecodeJpeg(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var sourceWidth = TryReadJpegSof(bytes, 0, bytes.Length, out var w, out _) ? w : 0;
        var info = ExifReader.ReadForDisplay(bytes, DisplayKind.Jpeg, ext);
        var img = DecodeFrozenFromBytes(bytes, 0, bytes.Length, sourceWidth);
        return new DecodeResult(ApplyOrientation(img, info.Orientation), info);
    }

    /// <summary>Largest dimension we decode to — caps memory while staying crisp on 4K TVs.</summary>
    private const int MaxDecodePixels = 3840;

    /// <summary>
    /// Decodes the embedded JPEG preview from a camera RAW file. RAW formats
    /// (CR3/CR2/NEF/ARW/…) embed one or more complete JPEG streams — typically a
    /// thumbnail plus one or more full previews. We scan for JPEG SOI…EOI
    /// (FF D8 … FF D9) segments and, for each, read its Start-Of-Frame header.
    ///
    /// IMPORTANT: a RAW file's actual sensor data is itself stored as a
    /// *lossless* JPEG (marker SOF3 = 0xC3) and contains its own SOI/EOI, which
    /// naively looks like a giant image (e.g. 21104x40338). We therefore accept
    /// ONLY baseline/extended/progressive frames (SOF0/1/2 = C0/C1/C2) with sane
    /// dimensions — those are the real display previews — and pick the largest.
    ///
    /// This stays within "native BitmapImage only": we only parse the container
    /// to locate the preview; the decode itself is WPF's JPEG decoder. Returns
    /// null if no usable preview is found.
    /// </summary>
    private static DecodeResult? DecodeRawPreview(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var length = bytes.Length;
        var ext = Path.GetExtension(path).ToLowerInvariant();

        // Collect valid preview candidates, largest first.
        var candidates = new List<(int offset, int count, int width, long area)>();

        var i = 0;
        while (i < length - 1)
        {
            if (bytes[i] != 0xFF || bytes[i + 1] != 0xD8) { i++; continue; }

            var end = FindEoi(bytes, i + 2, length);
            if (end < 0) break;

            if (TryReadJpegSof(bytes, i, end, out var w, out var h))
                candidates.Add((i, end - i, w, (long)w * h));

            i = end;
        }

        // Try the largest valid preview first; fall back to smaller ones if a
        // decode unexpectedly fails.
        foreach (var c in candidates.OrderByDescending(c => c.area))
        {
            try
            {
                var img = DecodeFrozenFromBytes(bytes, c.offset, c.count, c.width);
                // EXIF: prefer the RAW container (CR3 CMT boxes / TIFF IFD), and
                // fall back to the chosen preview's own EXIF for anything missing.
                var info = ExifReader.ReadForDisplay(bytes, DisplayKind.RawPreview, ext, c.offset, c.count);
                return new DecodeResult(ApplyOrientation(img, info.Orientation), info);
            }
            catch
            {
                // try the next-largest candidate
            }
        }

        return null;
    }

    /// <summary>
    /// Applies the EXIF orientation (1..8) as a lossless rotate/flip. Returns the
    /// source unchanged for orientation 1 (normal) or unknown values.
    /// TransformedBitmap supports rotate + scale (incl. groups), covering all 8.
    /// </summary>
    private static BitmapSource ApplyOrientation(BitmapSource src, int orientation)
    {
        if (orientation is <= 1 or > 8) return src;

        var tg = new TransformGroup();
        switch (orientation)
        {
            case 2: tg.Children.Add(new ScaleTransform(-1, 1)); break;                                   // mirror H
            case 3: tg.Children.Add(new RotateTransform(180)); break;                                    // 180°
            case 4: tg.Children.Add(new ScaleTransform(1, -1)); break;                                   // mirror V
            case 5: tg.Children.Add(new RotateTransform(90)); tg.Children.Add(new ScaleTransform(-1, 1)); break; // transpose
            case 6: tg.Children.Add(new RotateTransform(90)); break;                                     // 90° CW
            case 7: tg.Children.Add(new RotateTransform(270)); tg.Children.Add(new ScaleTransform(-1, 1)); break; // transverse
            case 8: tg.Children.Add(new RotateTransform(270)); break;                                    // 90° CCW
        }

        var tb = new TransformedBitmap(src, tg);
        tb.Freeze();
        return tb;
    }

    private static int FindEoi(byte[] bytes, int from, int length)
    {
        for (var j = from; j < length - 1; j++)
            if (bytes[j] == 0xFF && bytes[j + 1] == 0xD9)
                return j + 2;
        return -1;
    }

    /// <summary>
    /// Walks the JPEG marker segments in [start,end) to find a Start-Of-Frame.
    /// Returns true only for standard photographic frames (SOF0/1/2) with
    /// plausible dimensions, yielding their width/height. Rejects lossless
    /// (SOF3) frames — that's how we skip the RAW sensor stream.
    /// </summary>
    private static bool TryReadJpegSof(byte[] b, int start, int end, out int width, out int height)
    {
        width = height = 0;
        var p = start + 2; // skip SOI
        while (p < end - 3)
        {
            if (b[p] != 0xFF) { p++; continue; }
            var marker = b[p + 1];

            // Standalone markers (no length): padding, RSTn, SOI/EOI, TEM.
            if (marker == 0xFF) { p++; continue; }
            if (marker == 0xD8 || marker == 0xD9 || marker == 0x01 ||
                (marker >= 0xD0 && marker <= 0xD7)) { p += 2; continue; }

            var segLen = (b[p + 2] << 8) | b[p + 3];
            if (segLen < 2) return false;

            // SOF markers C0..CF except DHT(C4), JPG(C8), DAC(CC).
            var isSof = marker >= 0xC0 && marker <= 0xCF &&
                        marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isSof)
            {
                // Accept only baseline/extended/progressive Huffman frames.
                if (marker != 0xC0 && marker != 0xC1 && marker != 0xC2)
                    return false; // e.g. SOF3 lossless = the RAW data — skip
                if (p + 8 >= end) return false;
                height = (b[p + 5] << 8) | b[p + 6];
                width = (b[p + 7] << 8) | b[p + 8];
                // Sanity bounds: rejects absurd sizes from misparsed data.
                return width is > 0 and <= 30000 && height is > 0 and <= 30000;
            }

            if (marker == 0xDA) return false; // hit start-of-scan without an SOF
            p += 2 + segLen;
        }
        return false;
    }

    /// <summary>
    /// Shared decode: byte range → frozen, cross-thread-safe BitmapImage.
    /// When <paramref name="sourceWidth"/> exceeds <see cref="MaxDecodePixels"/>
    /// the image is downscaled during decode to bound memory; otherwise it
    /// decodes at native size (DecodePixelWidth is left unset so we never
    /// upscale).
    /// </summary>
    private static BitmapImage DecodeFrozenFromBytes(byte[] buffer, int offset, int count, int sourceWidth)
    {
        using var source = new MemoryStream(buffer, offset, count, writable: false);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (sourceWidth > MaxDecodePixels)
            bmp.DecodePixelWidth = MaxDecodePixels;
        bmp.StreamSource = source;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    /// <summary>
    /// Crossfades to <paramref name="bmp"/>: load it into the hidden (back)
    /// image, bring it to front, fade it in, then swap the front/back roles.
    /// </summary>
    private void Crossfade(BitmapSource bmp)
    {
        WaitingPanel.Visibility = Visibility.Collapsed;

        _back.Source = bmp;
        _back.Opacity = 0;
        Panel.SetZIndex(_back, 1);
        Panel.SetZIndex(_front, 0);

        var fade = new DoubleAnimation(0, 1,
            TimeSpan.FromMilliseconds(Math.Max(0, _settings.CrossfadeMs)))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };

        // After the fade, the back image is the visible one — swap roles so the
        // next image fades in over it.
        fade.Completed += (_, _) => (_front, _back) = (_back, _front);

        _back.BeginAnimation(OpacityProperty, fade);
    }

    // ====================================================================== //
    //  Controls: auto-hide + input
    // ====================================================================== //

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        ShowControls();
        ResetHideTimer();
    }

    private void ResetHideTimer()
    {
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void ShowControls()
    {
        if (_controlsVisible) return;
        _controlsVisible = true;
        Mouse.OverrideCursor = null;
        ControlsLayer.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));
    }

    private void HideControls()
    {
        _hideTimer.Stop();
        if (!_controlsVisible) return;
        _controlsVisible = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(400));
        // Hide the cursor once the controls are gone, for a clean gallery look.
        fade.Completed += (_, _) => { if (!_controlsVisible) Mouse.OverrideCursor = Cursors.None; };
        ControlsLayer.BeginAnimation(OpacityProperty, fade);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F:
                ToggleFullscreen();
                break;
            case Key.I:
                ToggleFilename();
                break;
            case Key.E:
                ToggleCameraInfo();
                break;
            case Key.Left:
                Navigate(-1);   // older
                break;
            case Key.Right:
                Navigate(+1);   // newer
                break;
            case Key.Home:
                NavigateTo(0);                  // oldest
                break;
            case Key.End:
                NavigateTo(_images.Count - 1);  // newest (resumes live-follow)
                break;
            case Key.N:
                _ = PromptNewSessionAsync();
                break;
            case Key.Escape:
                Close();
                break;
        }
    }

    // ---- Button handlers -------------------------------------------------- //

    private void OnToggleFullscreen(object sender, RoutedEventArgs e) => ToggleFullscreen();
    private void OnToggleFilename(object sender, RoutedEventArgs e) => ToggleFilename();
    private void OnToggleCameraInfo(object sender, RoutedEventArgs e) => ToggleCameraInfo();
    private async void OnNewSession(object sender, RoutedEventArgs e) => await PromptNewSessionAsync();
    private void OnExit(object sender, RoutedEventArgs e) => Close();

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        if (_isFullscreen)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
        }
    }

    private void ToggleFilename()
    {
        _showFilename = !_showFilename;
        _settings.ShowFilename = _showFilename;
        ApplyFilenameVisibility();
        TrySaveSettings();
    }

    private void ApplyFilenameVisibility()
        => FilenameBar.Visibility = _showFilename ? Visibility.Visible : Visibility.Collapsed;

    private void ToggleCameraInfo()
    {
        _showCameraInfo = !_showCameraInfo;
        _settings.ShowCameraInfo = _showCameraInfo;
        UpdateCameraInfoPanel();
        TrySaveSettings();
    }

    /// <summary>
    /// Populates and shows/hides the camera-info overlay from the current
    /// image's EXIF. Hidden entirely when the toggle is off; shows a short
    /// "no camera info" note when on but the photo carries no EXIF.
    /// </summary>
    private void UpdateCameraInfoPanel()
    {
        if (!_showCameraInfo)
        {
            CameraInfoBar.Visibility = Visibility.Collapsed;
            return;
        }

        var info = _currentInfo;
        if (info is null || !info.HasAny)
        {
            // Toggle is on but there's nothing to show yet.
            SetInfoLine(InfoModel, info is null ? null : "No camera info");
            InfoModel.Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A));
            foreach (var tb in new[] { InfoLens, InfoFocal, InfoAperture, InfoShutter, InfoIso })
                tb.Visibility = Visibility.Collapsed;
            CameraInfoBar.Visibility = info is null ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        InfoModel.Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xEA, 0xEA));
        SetInfoLine(InfoModel, info.CameraModel);
        SetInfoLine(InfoLens, info.LensModel);
        SetInfoLine(InfoFocal, info.FocalLength);
        SetInfoLine(InfoAperture, info.Aperture);
        SetInfoLine(InfoShutter, info.Shutter);
        SetInfoLine(InfoIso, info.Iso);
        CameraInfoBar.Visibility = Visibility.Visible;
    }

    private static void SetInfoLine(System.Windows.Controls.TextBlock tb, string? text)
    {
        tb.Text = text ?? string.Empty;
        tb.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Manually start a new session from within the app. This is the ONLY way
    /// the active session changes mid-run — there is no automatic switching.
    /// </summary>
    private async Task PromptNewSessionAsync()
    {
        var dlg = new SessionCheckpointWindow(_sessions, forceNewSession: true) { Owner = this };
        var ok = dlg.ShowDialog();
        if (ok == true && !string.IsNullOrEmpty(dlg.ChosenSessionPath))
            await SwitchSessionAsync(dlg.ChosenSessionPath);
    }

    // ====================================================================== //
    //  Toast + shutdown
    // ====================================================================== //

    private void ShowToast(string message, bool sticky = false)
    {
        ToastText.Text = message;
        ToastBar.Visibility = Visibility.Visible;

        _toastTimer?.Stop();
        if (sticky) return;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer!.Stop();
            ToastBar.Visibility = Visibility.Collapsed;
        };
        _toastTimer.Start();
    }

    private void TrySaveSettings()
    {
        try { _settingsService.Save(_settings); }
        catch { /* non-fatal */ }
    }

    private void OnClosedHandler(object? sender, EventArgs e)
    {
        // Release the FTP port before the process exits.
        try { _ftpHost?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        catch { /* best-effort */ }
        Application.Current.Shutdown();
    }
}
