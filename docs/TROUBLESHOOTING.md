# Troubleshooting

## SmartScreen Warning
ThreadPilot releases are currently unsigned. Windows SmartScreen may warn before first launch.

What to do:
- Verify the installer hash using SHA256SUMS.txt from the release page.
- Open file Properties and check the downloaded path/source.
- Use "More info" then "Run anyway" only after verification.

## UAC Prompt and Elevation
ThreadPilot always runs with administrator privileges. When Windows asks depends on the version:

| Version | UAC prompt |
|---|---|
| Installed, **Start with Windows** on | None: a scheduled task (`ThreadPilot_Launch_<your SID>`) opens it |
| Installed, **Start with Windows** off | At every start. The task exists only while that setting is on |
| Portable, Microsoft Store | At every start |

What to do:
- If you decline the prompt, ThreadPilot closes. Open it again and approve.
- The installed version still asks with Start with Windows on: open it once and approve, which registers the task again, then try the shortcut. If it asks after a wait of 5 to 15 seconds, Windows accepted the task but did not start the app, for example because a policy or Administrator Protection blocks it.
- It asks every time, at once: check that **Run this program as an administrator** is off in Properties > Compatibility of `ThreadPilot.exe` and its shortcut.
- Before going back to version 1.11.0 or earlier, turn Start with Windows off: older versions cannot use the current tasks.

## WMI Errors or Delayed Process Detection
If WMI is unavailable or slow, process event monitoring can degrade.

What to do:
- Ensure the Windows Management Instrumentation service is running.
- Reboot if repository consistency is suspected to be corrupted.
- Keep fallback polling enabled (default behavior).

## Saved Rules and Unavailable Executable Paths
A path-based saved rule can wait for executable metadata when a process first appears. ThreadPilot retries metadata lookup up to three times, with delays totaling three seconds, independently of WMI or fallback polling. It stops when the path is available, the process exits, monitoring stops, or the relevant rule is removed or disabled. The refreshed path must still match the current rule.

Look for `PersistentRulePathRetry` events in `%LOCALAPPDATA%\ThreadPilot\Logs` for scheduling, recovery, cancellation, exhausted retries, and matching/application outcomes. If the path stays inaccessible, the rule remains unapplied; retries do not run indefinitely.

## Performance Counter Access Denied
Some performance counters may fail on restricted systems.

What to do:
- Run with elevated privileges.
- Ensure Performance Logs and Alerts services are healthy.
- Validate that perflib counters are enabled on the machine.

## Smoke Test Command
For CI or local validation:

```powershell
ThreadPilot.exe --smoke-test
```

Exit code 0 means startup wiring and DI resolution succeeded.

## Uninstall Details

- **Unattended Setup removal:** run the registered uninstaller with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`. It restores tracked Windows changes and removes app data by default. Add `/PURGEDATA=0` to keep app data or `/RESTOREWINDOWS=0` to keep Windows changes. Warnings are written to `%WINDIR%\Temp\ThreadPilot-uninstall-*\cleanup.log`.
- **Unattended portable removal:** run `uninstall.bat -Silent` from an elevated shell. Add `-KeepData` to keep app data or `-KeepWindowsChanges` to skip Windows recovery. Exit code 1 means files or changes were left behind; exit code 2 means the app could not prepare for removal.
- Cleanup keeps shared data when it finds another ThreadPilot distribution, and keeps user data when the elevated account differs from the signed-in account. Windows changes without reliable provenance and failed restores are listed in the last cleanup report. Exports saved in folders you chose stay in place.
