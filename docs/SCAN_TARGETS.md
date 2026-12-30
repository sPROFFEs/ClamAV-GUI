# Scan targets

Open **Scan**. Enter a file or folder path and select **Add path**, or use **Add files** and **Add folder**. Select **Scan all targets** to run the list. Remove an entry with **Remove**. **Quick scan** still runs the user's Downloads folder (or home if Downloads is unavailable).

The list accepts up to 10 targets. The **Progress** table shows each target's state, estimated completion, file count and detections. Directory files are counted before scanning, excluding reparse points. Counts can change as files change, and inaccessible directories may have an unknown total. Counting network folders adds a directory traversal.

The scan results panel scrolls within a compact area. Select **Pop out** for a larger view with full paths and an auto-scroll toggle. The expanded view retains all alerts and the latest 1,000 clean file entries.

Local paths, mapped drives and Windows UNC paths such as `\\server\share` are supported. Connect to the share first. The account running the GUI and scanner needs read access. If using a daemon backend, the daemon must be able to access the supplied paths on its own host. Use the local clamscan backend when a remote daemon cannot see the same paths.

By default, systems with at least 32 GiB of physical memory can run up to 10 targets concurrently. Systems below that threshold, or where memory cannot be detected, run up to 4. In **Settings → Threat Scanning Preferences**, enable **Bypass memory limit for concurrent scans** and save to allow up to 10 regardless of memory. The setting applies to the next scan. Ten scanner processes can use substantial memory, particularly when each loads its own signatures. Scans can be cancelled. Results and errors are combined, and the scan report records the targets. Overlapping folders can cause repeated scanning. Automatic quarantine is skipped for cancelled batches.

The list is saved in `scan-targets.json` in the app's user data directory. It is restored on startup without checking network availability. Removing an entry updates the saved list. The list contains paths and may be sensitive.

Long paths in the target list, progress display and results are shortened with an ellipsis. Hover to see the full text.

## Real-time monitoring and scan performance

Monitoring coalesces changed files into batches of up to 64. Process-backed scanners receive the paths together so clamscan can load signatures once per batch. Manual multi-target scans retain their configured parallel limit. The scan coordinator serializes monitoring batches and manual scan requests, so pending monitoring work may wait while a manual scan runs. File changes continue to be collected during the scan.

## Scheduled scans

Use Scan scheduler to save up to 10 folders, drives or network shares and choose a daily or weekly local time. Weekly scans run on the selected day. Prefer UNC paths for network shares and ensure the signed-in account has access. See the README for platform scheduling behavior.
