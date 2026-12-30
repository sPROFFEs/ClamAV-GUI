<h1>
  <img
    src="/assets_readme/icon.png"
    alt="ClamAV-GUI Icon"
    width="50"
    height="50"
    style="vertical-align: middle; margin-right: 10px;"
  />
  ClamAV-GUI
</h1>

> **Modified review build** — This copy adds concurrent scan targets, network paths,
> saved targets, filename truncation and optional portable Windows storage.
> See [the scan guide](docs/SCAN_TARGETS.md) and [the change summary](CHANGE_SUMMARY.md).
> The upstream install links below install upstream releases and do not include these changes.

[![CI](https://github.com/sPROFFEs/ClamAV-GUI/actions/workflows/ci.yml/badge.svg)](https://github.com/sPROFFEs/ClamAV-GUI/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/sPROFFEs/ClamAV-GUI?include_prereleases)](https://github.com/sPROFFEs/ClamAV-GUI/releases)
[![License: CC BY-NC 4.0](https://img.shields.io/badge/License-CC%20BY--NC%204.0-lightgrey.svg)](LICENSE.md)

### Crash recovery on Windows

The folder picker crash and its fix are documented in the [bug report](docs/BUG_FOLDER_PICKER_CRASH.md).

GUI-owned ClamAV processes are stopped when the GUI exits, including after a crash. Scans started by an older version or another application may remain running. The Scan page lists untracked scan process IDs when detected. Let those scans finish before starting another scan. Their previous progress cannot be recovered.

Crash details are written to Data/Logs/crash.log in portable mode or %LOCALAPPDATA%\ClamAVGui\Logs\crash.log in the standard Windows build. Some native crashes may only appear in Windows Event Viewer.
## Description

**ClamAV-GUI** is a cross-platform desktop application written in C# and powered by **Avalonia UI** that provides a modern graphical interface for the open-source **ClamAV** antivirus engine.

Available natively on:
- **Linux** (`x64`, `ARM64`)
- **macOS** (Apple Silicon `ARM64` & Intel `x64`)
- **Windows** (`x64`, `ARM64`)

## Screenshots

![ClamAV GUI protection overview](assets_readme/dashboard.png)

![ClamAV GUI settings](assets_readme/settings.png)

---

## Quick Install (One-Liners)

### Linux & macOS

Run the universal installer script in your terminal:

```bash
curl -sSL https://raw.githubusercontent.com/sPROFFEs/ClamAV-GUI/main/install.sh | bash
```

*This automatically detects your OS and architecture (`x86_64` or `arm64`), downloads the latest release, installs it to `~/.local/share/clamav-gui`, creates the `clamav-gui` command, and registers the app in your desktop launcher.*

---

### Windows (PowerShell)

Run the PowerShell installer:

```powershell
irm https://raw.githubusercontent.com/sPROFFEs/ClamAV-GUI/main/install.ps1 | iex
```

*This installs ClamAV GUI to `%LOCALAPPDATA%\ClamAV-GUI`, creates a Start Menu shortcut, and adds it to your user `PATH`.*

---

## Features

- **Manual Scanning**: Scan files and recursive directories with live progress tracking, threat highlighting, and 1-click quarantine. Add multiple targets to run scans concurrently with a memory-based limit.
- **Quick Scan Preset**: Scan your User / Downloads directory with one click.
- **Virus Definitions Updater**: Integrated `freshclam` updates with live logs, status metrics, and cancellation support.
- **Quarantine Vault**: Isolated threat storage with SHA-256 integrity checks, file size reporting, and safe restore/delete actions.
- **Daemon Control (`clamd`)**: Start, stop, and reload the ClamAV daemon using secure local loopback sockets without risking external system daemons.
- **Real-Time Monitoring**: Debounced filesystem watcher for user-defined folders with inclusion filters and exclusion lists.
- **Scheduled Scans**: Configure daily scans with Windows Task Scheduler or the built-in timer on Linux and macOS.
- **Diagnostics & Health Check**: Automatic validation of engine components, socket connections, and privacy-redacted diagnostic export.
- **Auto-Detection**: Auto-detects system ClamAV binaries across `$PATH` and standard platform directories in one click.

### Scanning and folder monitoring

The scan list accepts up to 10 targets. The **Progress** table shows per-target status, estimated completion, file counts and detections. Use **Pop out** on the compact results panel for full paths and optional auto-scroll. Directory counting adds a traversal before scanning, including for network folders. See [the scan guide](docs/SCAN_TARGETS.md).

Open **Scan** to add files, folders, mapped drives or UNC paths such as `\\server\share`. Select **Scan all targets** to scan the list, with up to four targets running concurrently below 32 GB of system memory, or up to ten with 32 GB or more. Enable **Settings → Threat Scanning Preferences → Bypass memory limit for concurrent scans** to allow ten on any system. Ten scanner processes can use substantial memory. Use **Remove** to remove an entry. The list is saved automatically and restored at startup, including disconnected shares. Network access requires permissions for the scanner's account. A daemon must also be able to access the paths on its host. Long paths are shortened in the scan view and show in full on hover.

Use **Settings → Threat Scanning Preferences** to set defaults. The scanner shows the options for the current session. Clearing a checkbox there overrides its saved default. Heuristic alerts are enabled for new configurations. Existing saved values are respected, including an explicit `false`.

To scan multiple paths from a terminal, run `clamav-gui --scan "file 1.txt" "folder name"`. Relative paths use the directory where you started the command.

Under **Real-time protection**, add folders, exclusions and optional patterns such as `*.pdf` or `.zip`. Stop monitoring to edit these rules. With no filters, all file types are included. The watcher groups recent changes and skips the app data folder and managed vault files. Monitoring reacts to changes while the GUI runs. It does not block access or scan existing files on startup. The activity panel and its export cover the latest 500 entries.

In **Settings → Appearance and startup**, choose Dark, Light or System, and optionally start monitoring on normal app launches. Scheduled and command-line scans do not start an extra watcher. With minimize on close enabled, Windows and macOS use the tray or menu bar. Linux keeps the window in the taskbar. Use **Exit** to quit.

### Daily scans

Open **Scan scheduler**, choose a folder and enter the local time in 24-hour format. Windows uses Task Scheduler. On Linux and macOS, keep the GUI open or minimized. If you open it after the scheduled time, it catches up once that day. Saving a new schedule with a time that has already passed starts it tomorrow. Launching the GUI just to scan files from the command line does not start the timer.

The built-in timer records each attempt before starting it, so two open windows cannot repeat the same task. Choose **Cancel this scan** to stop the current attempt, or **Disable schedule** to stop future runs. Failed or cancelled attempts are not retried that day. You can start a manual scan at any time.

### Diagnostics and troubleshooting

Open **System diagnostics** to check the selected scanner version, signature files, daemon and monitoring status. **Copy redacted** and **Save redacted** omit paths, service addresses and raw error messages. Review **Copy full report** output before sharing it.

When you exit, the GUI cancels active work and stops the daemon it launched. A system daemon remains running. If access to a service configuration file is restricted, the GUI can still use the other readable configuration files.

If two windows edit different preferences, the GUI keeps both changes. If they edit the same preference differently, use **Reload settings** and reapply your change. If the GUI reports invalid JSON, back up the indicated file and repair it or move it aside before restarting. The GUI preserves unreadable settings.

### Scan reports and retention

Completed, failed, and cancelled scans appear in **Protection history**. Select **View** to inspect a report, use the **Detections** filter, or search for a path, threat name or error. Reports include automatic quarantine outcomes. Choose **Export report** on a scan to save JSON with the scan type, targets, verdict, statistics, detections, and errors. Reports may contain local file paths.

In **Settings → History and quarantine retention**, choose separate periods for the history and quarantined files. The default is **Keep everything**. Cleanup runs at startup and periodically while the app is open. Expired quarantined files are permanently deleted. Files moved by an older release without a quarantine entry cannot be matched to their original paths or expired automatically.

### Signature updates and proxy

In **Settings → Network and signature updates**, you can check for definitions at startup, every two days, and before scheduled scans. On Windows, the two-day option also registers a Task Scheduler job that can run while the GUI is closed if you are signed in. On Linux and macOS, the in-app interval runs while the GUI is open. A system-managed FreshClam service keeps its own schedule. Offline signature folders are maintained manually.

The proxy field accepts an HTTP(S) or SOCKS5 URL with host and port, for example `socks5h://127.0.0.1:1080`. Leave it blank to use the defaults. The setting applies to the GUI's update checks and downloads, the Windows engine catalog and installer, and FreshClam runs started directly by the GUI. Configure externally managed services or package managers separately. The proxy field does not store credentials.

### Windows Event Viewer

Enable **Log threat detections in the Application log** in Settings and save. Windows requests administrator authorization to register the **ClamAV GUI** event source. Subsequent detections are logged as event **1001** without elevating the app. File paths remain in the scan report.

### Offline signatures

Copy your ClamAV definition files into a folder readable by your account. On Linux, the GUI checks standard locations including `/usr/local/share/clamav`. For another location, enter the path under **Settings → Signature database folder** and select **Save settings**. In JSON, the optional setting is `CustomDatabaseDirectory`.

On-demand scans and the daemon started by the GUI use this folder. Copy new definitions into the folder when you update offline. An external daemon continues to use its own configuration.

### Installing or updating the engine on Windows

Open **Settings → ClamAV engine** to see the version and path of the active engine. Choose the latest patch of **ClamAV 1.4 LTS** or the latest **stable** release, then select **Install ClamAV engine**. The GUI queries Cisco Talos again before installing, uses the native x64 or ARM64 ZIP, and verifies the published SHA-256. Upgrading the GUI itself leaves the engine version as shown in Settings. Linux and macOS use their package managers for the engine.

To switch between copies the GUI already downloaded, choose one under **Downloaded engines** and select **Use this engine**. This works offline and keeps the managed signature database. For a portable engine you unpacked yourself, set **ClamAV binary directory** and save settings.

---

## Manual Download & Building

Standalone portable binaries are available on the [Releases](https://github.com/sPROFFEs/ClamAV-GUI/releases) page.

### Build from Source

Requirements: [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

```bash
git clone https://github.com/sPROFFEs/ClamAV-GUI.git
cd ClamAV-GUI

# Build and run tests
dotnet build
dotnet test

# Run the GUI
dotnet run --project src/ClamAVGui.App/ClamAVGui.App.csproj
```

---

The solution builds Avalonia and its test suites on all supported platforms. The original Windows WPF project remains available separately in `ClamAVGui/ClamAVGui.csproj`.

To run the Linux desktop integration test, install `clamav`, `xvfb` and `xauth`, then run `dotnet build -c Release` followed by `xvfb-run -a python3 tests/linux-desktop-smoke.py`. The test uses an isolated folder and a temporary signature for a harmless text file.

## Contributing

Contributions are welcome! Please open an issue for bugs or feature suggestions, and submit pull requests targeting the `main` branch.

## License

This project is licensed under the Creative Commons Attribution-NonCommercial 4.0 International License. See [LICENSE.md](LICENSE.md) for details.

## Credits

This project interfaces with the ClamAV antivirus engine developed by Cisco Systems, licensed under GPL v2. See [clamav.net](https://www.clamav.net) for more information.
