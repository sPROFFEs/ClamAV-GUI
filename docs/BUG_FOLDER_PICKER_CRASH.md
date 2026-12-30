# Folder picker crash on Windows

## Status

Fixed in commit 30a4799 on the scan-targets-review branch.

## Symptoms

Selecting a folder under Real-time protection could close the entire GUI. The crash log recorded an InvalidOperationException with the message “This operation is not supported for a relative URI.”

## Reproduction

1. Open Real-time protection.
2. Select Add folder and choose a folder in the Windows picker.
3. On an affected picker response, the GUI closes when it reads the selected path.

Expected behavior is for the folder to appear in the monitoring list. The same picker service is also used by scan targets, exclusions, settings, scheduling and file dialogs.

## Cause and fix

The shared Avalonia picker service accessed Uri.LocalPath without checking whether the URI was absolute. A picker can return a fully qualified filesystem path as a relative URI. The conversion now accepts absolute file URIs and fully qualified filesystem paths returned as relative URIs. Unsupported paths produce a selection error notification.

## Verification

The Release build succeeded. Automated tests cover local paths, Windows UNC paths and unsupported URIs. The regression suite passed 78 tests with one existing quarantine test excluded because Windows security blocked its fixture. The interactive Windows picker was not manually verified after the fix.

## Diagnostics

The GUI writes crash details to Logs/crash.log in its application data directory. Portable mode uses the Data folder beside the launcher. Review paths and other personal information before sharing a log.