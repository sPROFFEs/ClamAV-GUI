# Change summary for upstream review

Based on sPROFFEs/ClamAV-GUI commit `c367db0d2682888427bf6425ff0e395aa4dfdd34`. This is an unofficial review build.

## Changes

- Added a target list to the Avalonia Scan page. Users can add files, folders, mapped drives and UNC paths, remove entries, and start the whole list.
- Added a bounded parallel runner for multiple targets. It aggregates progress, statistics, detections and errors and handles cancellation. Automatic quarantine is skipped for a cancelled batch.
- Added automatic persistence of the on-demand target list in `scan-targets.json`. Saved network paths are retained while disconnected.
- Constrained scan paths and status text to the available width with ellipses and hover tooltips.
- Added optional Windows portable storage through `CLAMAV_GUI_PORTABLE_ROOT` and a launcher and publishing instructions.
- Updated the README and added the scan guide and portable packaging instructions.

## Scan readability update

- Increased scan text size and spacing, with separate columns for target, completion, files, infections and status.
- Added a stacked progress layout for narrow panels and tooltips for truncated paths.
- Separated result status from paths, improved pop-out wrapping and formatted large file counts.

## Crash and process cleanup update

- Updated Avalonia 11 dependencies and selected the Windows redirection-surface renderer with UI-thread rendering as a stability mitigation.
- Added local crash logging in the application data Logs/crash.log directory.
- Attached GUI-owned Windows scan, update and managed daemon processes to jobs that close when the GUI exits.
- Added a warning with process IDs for scans outside the current GUI session. Their old progress cannot be recovered.
- Added a Windows job lifetime test and verified cleanup by terminating an isolated test host.

## Memory-based scan concurrency

- Detects physical memory and permits up to ten concurrent targets at 32 GiB or higher. Defaults to four below the threshold or when detection fails.
- Added a persistent bypass in Threat Scanning Preferences and a display of detected memory and the effective limit.
- Added boundary and concurrent-run tests, including the bypass.

## Portable FreshClam configuration fix

- When no FreshClam configuration exists, generate a temporary configuration pointing to the scanner database. Existing configurations are preserved and the temporary file is removed after the update.
- Added tests for missing and existing configurations and cleanup on failure.

## Folder picker crash fix

- Handle fully qualified filesystem paths returned as relative URIs in all file and folder pickers. Reject unsupported paths with a visible notification.
- Added tests for local paths, network paths and unsupported URIs.

## Real-time scan batching

- Routes monitoring file batches to the backend together, avoiding a separate clamscan process and signature load per changed file.
- Preserves manual target parallelism and the shared scan coordinator. Added routing tests and verified multi-file results with the bundled engine and a harmless local test signature.

## Weekly and multi-target scheduling

- Added daily or weekly schedules with a selectable weekday and up to 10 local or network folders and drives.
- Windows tasks load the saved target list at launch and exit after the scheduled scan. Linux and macOS use the in-app timer.
- Existing single-target daily schedules remain supported. Offline network paths can be saved and are checked when scanning.
- Added tests for weekly recurrence, duplicate prevention, legacy schedules and target validation.

## Scheduler target-list crash fix

See the [scheduler crash report](docs/BUG_SCHEDULER_TARGET_LIST_CRASH.md) for reproduction, cause and verification.

- Fixed a runtime type-resolution exception when the scheduler renders a selected folder. The remove button now uses a code-behind handler.
- Added a headless Avalonia test that renders a saved target and removes it. The original template fails this test with the same exception seen in the crash log.

## Main files

| Area | Files |
| --- | --- |
| Scan UI | `src/ClamAVGui.App/Views/ScanView.axaml`, `.axaml.cs` |
| View models | `src/ClamAVGui.App/ViewModels/ScanViewModel.cs`, `MainViewModel.cs` |
| Scanning | `src/ClamAVGui.Core/Scanning/ScanServices.cs`, `MultiTargetScan.cs` |
| Persistence | `src/ClamAVGui.Core/Services/ScanTargetStore.cs` |
| Portable mode | `src/ClamAVGui.Platform.Windows/WindowsPlatformServices.cs`, `packaging/windows-portable/` |
| Tests | `tests/ClamAVGui.Core.Tests/MultiTargetScanTests.cs`, `ScanTargetStoreTests.cs` |
| Documentation | `README.md`, `docs/SCAN_TARGETS.md`, this file |

## Verification

The Avalonia application built successfully. The new concurrency, cancellation and target persistence tests passed. An earlier full-suite run passed 38 tests and failed one existing quarantine test when Windows blocked its test file as potentially unwanted software. Live network-share scanning and interactive layout behavior have not been verified on a network share or by manual UI testing.

The Windows x64 portable build was published with the .NET runtime and Avalonia dependencies. It includes ClamAV 1.5.5 runtime files and matching upstream source archive. ClamAV engine archives were checked against GitHub release SHA-256 digests. Signature databases were copied from the locally installed ClamAV database. Review and update signatures before use.

The legacy WPF project remains unchanged. Portable mode is Windows-only. The portable package is unsigned.
