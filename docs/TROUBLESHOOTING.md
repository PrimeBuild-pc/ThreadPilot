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

## PowerToys FancyZones Does Not Appear When Dragging ThreadPilot
FancyZones shows no zones for the ThreadPilot window while PowerToys runs without administrator rights. ThreadPilot runs as administrator, and Windows does not let a normal program move an administrator's window. The same happens with any elevated window, such as Task Manager.

What to do:
- In PowerToys Settings > General, select **Restart as administrator**, or turn on **Always run as administrator** to keep it that way. Then drag ThreadPilot again.
- This runs every PowerToys utility with administrator rights: decide whether you accept that. [Microsoft's page on PowerToys and administrator mode](https://learn.microsoft.com/windows/powertoys/administrator) explains the trade-off.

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

## Why Did a Frame Stutter?

Run **Diagnostics → Compare two captures → Arm for game**. After the 30 s segment, ThreadPilot reports the stutters: frames at least twice the typical frame time and at least 4 ms slower.

| The summary says | What happened | What you can try |
|---|---|---|
| A **process** was using the CPU while the game waited for it | A busy game thread was ready to run, and that process had its CPU | Add it to Game Boost's background apps, or review the game's rule (priority, CPU Set) |
| **Interrupts** of a driver on the game's CPU | The driver's interrupt work ran on the CPU the game was using | Move the device's interrupts on the Interrupts page |
| The game had its CPU | The game kept running; nothing took the CPU from it | The cause is not found: it may be the game's own work |
| The game itself was waiting | It was blocked (GPU, disk or a lock) | The cause is not found by this capture |

- Coinciding is not proof of cause. Change one thing, capture again and compare. Each line also says how often the same happened in normal frames.
- Shader compilation, video memory, disk, audio and SMI are not looked at.
- If Windows drops trace events, nothing is attributed.
- A process that started and ended during the capture can appear as `PID` and a number.
- It needs Intel PresentMon 2.6.0 or 2.6.1 and uses a kernel trace while the segment records (about 2% of one core on a Ryzen 7 5800X3D).

## Prevent Core Parking, C-States or USB Selective Suspend Is Not What I Set

These three switches are values of the **active power plan**, and Windows keeps one for mains and one for battery.

| What you see | Why | What you can do |
|---|---|---|
| The switch changed after another plan became active | Each plan has its own values; the card shows the plan in use | Set the switch again with that plan active |
| The card says **Plugged in: … · On battery: …** | The two values differ, for example because version 1.12.0 or earlier wrote only the plugged-in one | Use the switch once: it writes both |
| Prevent Core Parking goes back to Off within seconds | On some laptops a manufacturer or Intel platform component rewrites the value of the active plan ([measurements](validation/core-ultra-7-258v-1.12.md)). ThreadPilot does not fight or disable it | With the Windows power mode **Best performance** the value was kept on the laptop we measured |

C-States off keeps the processor awake all the time: on the laptop we measured it used 7 to 21 W more when idle. Turn it back on before you work on battery.

## Smoke Test Command
For CI or local validation:

```powershell
ThreadPilot.exe --smoke-test
```

Exit code 0 means startup wiring and DI resolution succeeded.

## Priorities Applied by Windows

A rule with **Let Windows apply the priority when ThreadPilot is closed** writes `CpuPriorityClass` and `IoPriority` under `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\<file name>\PerfOptions`. Windows reads them when the program starts.

- It matches by file name, so every program with that name gets the priority, from any folder.
- Only CPU priority (never Realtime) and I/O priority up to Normal. Affinity, CPU Sets, memory priority and efficiency mode still need ThreadPilot.
- While ThreadPilot runs, its rules are applied after Windows started the program, so the ThreadPilot rule wins.
- A value another program had already set is left as it is, and Activity says so.
- Some antivirus and anti-cheat software treats this registry location as suspicious. A game may also change its own priority afterwards.
- Turning the option or the rule off, removing the rule and uninstalling ThreadPilot (with Windows recovery) remove the values. If ThreadPilot was deleted without its uninstaller, or uninstalled keeping Windows changes, delete those two values by hand with Registry Editor. ThreadPilot lists the file names it wrote under `HKLM\SOFTWARE\ThreadPilot\WindowsPriorityRules`.

## Undo Interrupt Changes Without ThreadPilot

Every interrupt change (MSI, interrupt core, RSS) rewrites `%AppData%\ThreadPilot\undo-interrupts.ps1`, which holds the values found before ThreadPilot first changed them. The Interrupts page shows its path and the command to copy. It does not need ThreadPilot, so it also works after an uninstall that kept app data, or from Safe Mode.

From a terminal opened as administrator:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "$env:APPDATA\ThreadPilot\undo-interrupts.ps1" -DryRun
```

`-DryRun` lists what would be restored and writes nothing. Run the same command without it to restore, then restart Windows. The script reads every value back, prints PASS, SKIP or FAIL per device and exits with 1 when a value could not be restored. Running it twice is safe.

- The originals are kept in `interrupt_journal.json` next to the script. Only **Reset journal** on the Interrupts page drops them.
- Devices disabled from ThreadPilot are not part of the script: use **Restore all interrupt changes** on the Interrupts page, or Device Manager.
- The script is in your user folder and you run it as administrator: read it first if other programs or people can write there.
- Uninstalling ThreadPilot and removing app data removes the script too. Copy it elsewhere first if you want to keep it.

## Uninstall Details

- **Unattended Setup removal:** run the registered uninstaller with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`. It restores tracked Windows changes and removes app data by default. Add `/PURGEDATA=0` to keep app data or `/RESTOREWINDOWS=0` to keep Windows changes. Warnings are written to `%WINDIR%\Temp\ThreadPilot-uninstall-*\cleanup.log`.
- **Unattended portable removal:** run `uninstall.bat -Silent` from an elevated shell. Add `-KeepData` to keep app data or `-KeepWindowsChanges` to skip Windows recovery. Exit code 1 means files or changes were left behind; exit code 2 means the app could not prepare for removal.
- Cleanup keeps shared data when it finds another ThreadPilot distribution, and keeps user data when the elevated account differs from the signed-in account. Windows changes without reliable provenance and failed restores are listed in the last cleanup report. Exports saved in folders you chose stay in place.
