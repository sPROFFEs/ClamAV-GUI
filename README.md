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

- **Manual Scanning**: Scan files and recursive directories with live progress tracking, threat highlighting, and 1-click quarantine. Add multiple targets to run up to four scans concurrently.
- **Quick Scan Preset**: Scan your User / Downloads directory with one click.
- **Virus Definitions Updater**: Integrated `freshclam` updates with live logs, status metrics, and cancellation support.
- **Quarantine Vault**: Isolated threat storage with SHA-256 integrity checks, file size reporting, and safe restore/delete actions.
- **Daemon Control (`clamd`)**: Start, stop, and reload the ClamAV daemon using secure local loopback sockets without risking external system daemons.
- **Real-Time Monitoring**: Debounced filesystem watcher for user-defined folders with inclusion filters and exclusion lists.
- **Scheduled Scans**: Configure daily scans with Windows Task Scheduler.
- **Diagnostics & Health Check**: Automatic validation of engine components, socket connections, and privacy-redacted diagnostic export.
- **Auto-Detection**: Auto-detects system ClamAV binaries across `$PATH` and standard platform directories in one click.

### Scanning network drives

Open **Scan**, add local files or folders, mapped drives, or UNC paths such as `\\server\share`, then select **Scan all targets**. Use **Remove** to take a target off the list. The scanner uses the access available to the account running the app. Connect to the share first and ensure that account has read permission. A daemon backend must also be able to access the paths on its own host. Network access failures are included in the scan report.

The target list is saved automatically and restored at startup, including disconnected shares. Long paths are shortened with an ellipsis; hover over a path to see it in full. Use the Windows portable launcher to keep application data beside the portable app.

### Scan reports and retention

Completed, failed, and cancelled scans appear in **Protection history**. Choose **Export report** on a scan to save JSON with the scan type, targets, verdict, statistics, detections, and errors. Reports may contain local file paths.

In **Settings → History and quarantine retention**, choose separate periods for the history and quarantined files. The default is **Keep everything**. Cleanup runs at startup and periodically while the app is open. Expired quarantined files are permanently deleted. Files moved by an older release without a quarantine entry cannot be matched to their original paths or expired automatically.

### Signature updates and proxy

In **Settings → Network and signature updates**, you can check for definitions at startup, every two days, and before scheduled scans on Windows. On Windows, the two-day option also registers a Task Scheduler job that can run while the GUI is closed if you are signed in. On Linux and macOS, the in-app interval runs while the GUI is open. A system-managed FreshClam service keeps its own schedule. Offline signature folders are maintained manually.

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

## Contributing

Contributions are welcome! Please open an issue for bugs or feature suggestions, and submit pull requests targeting the `main` branch.

## License

This project is licensed under the Creative Commons Attribution-NonCommercial 4.0 International License. See [LICENSE.md](LICENSE.md) for details.

## Credits

This project interfaces with the ClamAV antivirus engine developed by Cisco Systems, licensed under GPL v2. See [clamav.net](https://www.clamav.net) for more information.
