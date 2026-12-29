# Scan targets

Open **Scan**. Enter a file or folder path and select **Add path**, or use **Add files** and **Add folder**. Select **Scan all targets** to run the list. Remove an entry with **Remove**. **Quick scan** still runs the user's Downloads folder (or home if Downloads is unavailable).

Local paths, mapped drives and Windows UNC paths such as `\\server\share` are supported. Connect to the share first. The account running the GUI and scanner needs read access. If using a daemon backend, the daemon must be able to access the supplied paths on its own host. Use the local clamscan backend when a remote daemon cannot see the same paths.

Up to four targets run concurrently. Scans can be cancelled. Results and errors are combined, and the scan report records the targets. Overlapping folders can cause repeated scanning. Automatic quarantine is skipped for cancelled batches.

The list is saved in `scan-targets.json` in the app's user data directory. It is restored on startup without checking network availability. Removing an entry updates the saved list. The list contains paths and may be sensitive.

Long paths in the target list, progress display and results are shortened with an ellipsis. Hover to see the full text.
