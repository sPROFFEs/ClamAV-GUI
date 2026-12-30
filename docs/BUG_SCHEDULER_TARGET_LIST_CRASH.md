# Scheduler crashes when a folder is selected

## Status

Fixed in commit b3d9d14 on the scan-targets-review branch.

## Environment

Windows, ClamAV-GUI v2.0.8, .NET 8, Avalonia 11.3.24. The crash was observed in the weekly scheduling review build.

## Steps to reproduce

1. Open Scan scheduler.
2. Select Browse and choose a folder, or add an absolute path.
3. The affected build can close as the selected target appears in the list.

Expected behavior is for the target to appear with a Remove button and for the schedule editor to remain usable.

## Observed error

The UI dispatcher logged an ArgumentException with the message:

    Unable to resolve type vm:SchedulerViewModel from any of the following locations:

The stack pointed to the deferred SchedulerView target-list template. Crash details are stored in the app data directory under Logs/crash.log. Review paths and personal information before sharing logs.

## Cause and resolution

The Remove button used a runtime binding that tried to resolve a view-model type alias inside the deferred template. The resolver could not find that alias when the target row was created.

The button now passes its target through Tag to a code-behind click handler, following the pattern used by the monitoring view. The handler invokes the scheduler view model's remove command.

## Verification

A headless Avalonia regression test renders a saved target and clicks Remove. The original template reproduced the same exception in the test, and the corrected template passed. The Release solution build succeeded and 87 selected tests passed. One existing quarantine test was excluded because Windows security blocked its fixture.

The native folder dialog and a live scheduled network scan were not manually verified by this test.