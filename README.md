# Live Image Display

A Windows (WPF / .NET 8) live image display tool for studio photography.

Your camera transfers JPEGs to this PC over **plain FTP**; the app shows the
newest shot **fullscreen on a TV** (letterboxed, crossfaded) while filing every
image into **dated session folders** for later review in Lightroom.

* Embedded FTP server (FubarDev FtpServer) — passive mode handled by the library.
* STOR (upload) is the trigger — **no folder polling**.
* Files saved to `…\<base>\YYYY-MM-DD\<session>\` with the camera's original filename.
* Displays **JPEGs** directly, and **camera RAW** files (CR3/CR2/NEF/ARW/RAF/ORF/RW2/PEF/DNG)
  via their embedded JPEG preview — so RAW-only shooting still drives the TV.
* Session checkpoint on launch (continue / recreate / new).
* Auto-hiding controls with a connection/status panel.

---

## First run

1. Launch `LiveImageDisplay.exe`.
2. A **settings file** is created at
   `%APPDATA%\LiveImageDisplay\settings.json` with sensible defaults.
   The default base folder is `…\Pictures\StudioSessions`.
3. The **session checkpoint** dialog appears:
   * **First run** → it goes straight to creating a session. Type a name or
     leave it blank to auto-name `session-1`, `session-2`, …
   * **Later runs** → *Continue last session* (press **Enter**) or *New session*.
   * If the previous session folder was moved/deleted, it offers to **recreate**
     it or start a new one.
4. The fullscreen viewer opens and the FTP server starts listening.

After the checkpoint the app stays **locked to that session** for the whole run.
Use **New session (N)** to switch deliberately — it never auto-switches.

---

## Configure your camera

Point the camera's FTP transfer at this PC using the values shown in the
on-screen **FTP SERVER** panel (top-left; move the mouse to reveal it):

| Setting   | Default   | Notes                                                   |
|-----------|-----------|---------------------------------------------------------|
| Address   | `0.0.0.0` | Listens on all interfaces; the panel lists your LAN IPs |
| Port      | `21`      | Standard FTP                                            |
| Username  | `camera`  | Edit in `settings.json`                                 |
| Password  | `camera`  | Edit in `settings.json`                                 |
| Mode      | Passive   | Use **PASV / passive** on the camera                    |

> Plain FTP only — **no FTPS/SFTP/TLS**. Use it on a trusted studio LAN.

### `settings.json` reference

```jsonc
{
  "BaseFolder": "C:\\Users\\you\\Pictures\\StudioSessions",
  "BindIp": "0.0.0.0",          // or a specific LAN IP, e.g. "192.168.1.50"
  "Port": 21,
  "FtpUsername": "camera",
  "FtpPassword": "camera",
  "PassivePublicAddress": null, // only needed behind NAT
  "PassivePortMin": null,       // optional fixed PASV data-port range…
  "PassivePortMax": null,       // …e.g. 50000 / 50100 for firewall rules
  "LastSessionPath": null,      // managed automatically (the launch checkpoint)
  "ShowFilename": true,
  "CrossfadeMs": 450,
  "ControlsHideDelayMs": 3000
}
```

Edit it while the app is closed.

### What gets displayed

* **JPEG** (`.jpg`/`.jpeg`) — decoded and shown directly.
* **Camera RAW** (`.cr3 .cr2 .nef .arw .raf .orf .rw2 .pef .dng`) — the app
  extracts the largest embedded JPEG *preview* from inside the RAW file and
  shows that. (It deliberately skips the lossless-compressed sensor data that
  also lives in a RAW file.) The RAW itself is still filed for Lightroom.
* **Anything else** — saved to the session folder, but not shown.

Images larger than 3840 px on the long edge are downscaled during decode to
keep memory in check; smaller images are shown at native size. All decoding
uses WPF's native `BitmapImage` — no image-processing libraries.

### Logs

For troubleshooting, the app writes to `%APPDATA%\LiveImageDisplay\`:
`ftp.log` (every FTP command/response — invaluable for camera connectivity),
`crash.log` (unexpected errors), and `startup.log` (startup trace).

---

## Controls

Controls fade out after a few idle seconds and reappear on mouse movement.

| Key / Button     | Action                                            |
|------------------|---------------------------------------------------|
| **← / →**        | Step back / forward through the session in time order |
| **Home / End**   | Jump to the oldest / newest (End resumes live)    |
| **F**            | Toggle fullscreen / windowed                      |
| **I**            | Toggle the filename caption                       |
| **E**            | Toggle the camera-info overlay                    |
| **N**            | Start a new session (switches the lock)           |
| **Esc**          | Exit                                              |

The **camera-info overlay** (left side) shows the current shot's camera model,
lens, focal length, aperture, shutter speed, and ISO, read from EXIF.

Use **← / →** to review earlier shots in time order. A newly-uploaded photo
always jumps straight to the screen (even mid-review), so the TV shows the
latest shot; the previous images stay in the timeline and remain reachable with
**←**. The filename caption shows your position (e.g. `3/17`) and a **• LIVE**
tag when you're on the newest image.

Images are auto-rotated to the correct **orientation** using their EXIF
orientation tag (works for JPEGs and for the embedded RAW preview).

On startup, if the session folder already contains photos, the **newest** one is
shown immediately instead of a blank screen; new uploads then take over.

---

## Build & run (development)

Requires the .NET 8 SDK.

```powershell
dotnet run
```

## Publish a double-clickable, self-contained .exe

No separate .NET install required on the target PC:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true
```

Output: `bin\Release\net8.0-windows\win-x64\publish\LiveImageDisplay.exe`
**≈ 70 MB** (single file, compressed). Drop the `EnableCompressionInSingleFile`
flag for a faster-starting **≈ 150 MB** build.

## Build the Windows installer (Inno Setup)

Produces a single `Setup.exe` that installs the app into Program Files, adds
Start-Menu (and optional desktop) shortcuts, and optionally adds a Windows
Firewall rule so the camera can connect.

1. Publish the single-file EXE (step above).
2. Install Inno Setup 6 (e.g. `winget install JRSoftware.InnoSetup`).
3. Compile the script:

   ```powershell
   & "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer\LiveImageDisplay.iss
   ```

   (or the path may be `C:\Program Files (x86)\Inno Setup 6\ISCC.exe` for a
   machine-wide install.)

Output: `installer\Output\LiveImageDisplay-Setup-<version>.exe` (**≈ 65 MB**).

The installer requires admin (Program Files + firewall rule). Uninstalling
removes the app and the firewall rule but **leaves your settings**
(`%APPDATA%\LiveImageDisplay`) and **your photos** untouched. Bump
`MyAppVersion` in `installer\LiveImageDisplay.iss` for new releases.

---

## Troubleshooting

* **"Cannot bind FTP to … port 21"** — another FTP server / IIS is using the
  port, or the bind IP isn't on this machine. Change `Port`/`BindIp` in
  `settings.json`, or stop the conflicting service. (Windows does *not* require
  admin to bind port 21.)
* **Windows Firewall prompt on first launch** — allow inbound on **Private**
  networks so the camera can connect.
* **Camera connects but transfers stall** — ensure the camera uses **passive**
  mode. If there's NAT between camera and PC, set `PassivePublicAddress` and a
  `PassivePortMin`/`PassivePortMax` range and open those ports.

---

## Architecture & extending it

```
FTP STOR ─► RecordingFileSystem ─► ImageIngestService.Ingest(path) ─► ImageReady event ─► MainWindow crossfade
                (Services/Ftp)            (Services)        decoupled seam        (UI, BitmapImage)
```

* **`Services/Ftp/RecordingFileSystem.cs`** decorates the FubarDev DotNet file
  system; `CreateAsync`/`ReplaceAsync` are the STOR completion hooks. The FTP
  root *is* the session folder, so uploads land directly with their original name.
* **`Services/ImageIngestService.cs`** is the **decoupling seam**. Everything,
  regardless of source, flows through `Ingest(path, alreadyInSessionFolder)` and
  raises `ImageReady`. It is independent of FTP and touches no WPF.
* **`Services/SessionManager.cs` + `SettingsService.cs`** own the dated-folder
  creation and the launch-checkpoint persistence.

### Planned: a second input (USB tether)

To add an EOS-Utility watched folder later, add a `FileSystemWatcher` whose
handler simply calls:

```csharp
ingest.Ingest(newFilePath, alreadyInSessionFolder: false);
```

`alreadyInSessionFolder: false` makes the ingest service copy the file into the
current session folder first. No changes to the display pipeline are needed.
```
