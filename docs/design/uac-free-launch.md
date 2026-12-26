# Opening the installed app without a UAC prompt

## Problem

ThreadPilot always works elevated. The installed copy already registers a scheduled task (`ThreadPilot_Launch`, highest
privileges) that can start it without a prompt, and `App.OnStartup` already tried that task when it was not elevated. The
code could never run: `app.manifest` said `requireAdministrator`, so Windows asked for UAC **before** the process existed.
In practice only `tp` used the task.

## Approaches considered

| Approach | For | Against |
|---|---|---|
| **Scheduled task + `asInvoker` manifest (chosen)** | Reuses the existing task; nothing new runs in the background; the app still runs elevated only while open | Weakens UAC against programs of the same user (see Limits); Windows can block the method |
| Windows service that starts or serves the app | Splits UI and privileged work | A permanent LocalSystem process and a new privileged interface to defend; much larger change |
| One UAC prompt per session, then a resident helper | No task | Still a prompt at every sign-in; the helper has the service's problems |

## How it works

The EXE and portable builds use `app.manifest` (`asInvoker`). A non-elevated `ThreadPilot.exe` only hands over and exits
(`Services/LaunchHandoff.cs`):

1. **Already running?** The app holds the mutex `Global\ThreadPilot_SingleInstance`, created only after its elevation check.
   If it is there, ask the running copy to show its window, also from the tray, and exit. No task, no prompt.
2. **Launch task.** Only when this exe is in Program Files **and** the task runs this same exe. A portable copy therefore
   never opens the installed one through its task.
3. **Check it.** `schtasks /Run` returning 0 only means the request was accepted. The start counts when the mutex appears:
   up to 15 seconds, or 5 when no new ThreadPilot process shows up at all.
4. **UAC prompt** otherwise. The new copy gets `--register-launch-task`; a non-elevated copy with that argument, or with
   the task's `--launched-via-task`, never tries again, so there is no relaunch loop. If the task's copy turns up late, the
   second one finds the mutex, shows the first one's window and exits.

**Show signal.** A named event, `Global\ThreadPilot_Show_<user SID>`, and not the control pipe, because the user can turn
the pipe off. The user may only signal it; Administrators and SYSTEM have full control; other users have no access. It
carries no data and can only make the window appear, which `app.show` on the pipe already allows. The pipe's rules are unchanged.

**Arguments.** The task takes none, because any program of the user can run it. `--start-minimized` goes through the marker
file `tp` already uses. `--autostart` from a non-elevated start (a leftover `HKCU\Run` entry) never causes a UAC prompt.
`--smoke-test` runs before the hand-over and needs no elevation. `--prepare-uninstall` inherits elevation from the Inno
uninstaller; from a normal prompt (portable `uninstall.bat`) it asks for UAC, waits and passes the exit code on.

**Store build.** `StorePackage=true` selects `app.store.manifest`, still `requireAdministrator`: a packaged exe restarted by
path can lose its package identity. `Build-Msix.ps1` checks the embedded level. The two files differ only in that level (tested).

**The task exists only while Start with Windows is on**, as before. Turning that off is how a user says "nothing of
ThreadPilot registered in Windows", and the task is a standing permission to open the app elevated. With it off, the
shortcut asks for UAC at each start. The Program Files check also stays: a highest-privilege task must never point at a
file that a normal program can replace.

## Limits

- Any program of the same user can run the task. It cannot drive the window (UIPI) or send write commands to the pipe
  (elevated clients only), but the elevated process starts with the user's own environment, which that program can change.
  So the task is not a barrier against a malicious program of the same user. This was already true of both tasks (launch
  and sign-in) before this change. **Open point, to settle before release:** start the app from the tasks with a clean environment.
- Windows Administrator Protection is reported to block this kind of task. Then the user waits 5 to 15 seconds and gets
  the normal prompt. Not tested.
- When an administrator approves UAC from another account, the running app belongs to that account: a second launch says
  that ThreadPilot is already running and does not show the window.
- An application compatibility setting "Run as administrator" on the exe still makes Windows prompt at every start.

## Manual checks (they need UAC, so no automated test covers them)

Installed copy, normal user session, UAC at its default level:

1. Setup: leave "Launch ThreadPilot" ticked on the last page. The window opens with no second prompt.
2. Settings: turn **Start with Windows** on, exit from the tray, open from the Start menu. No prompt, window in front.
3. Open the shortcut again with the window minimized, hidden in the tray, and behind another window: it comes to the front each time.
   Repeat with **Command line control (tp)** off.
4. Sign out and in: ThreadPilot is in the tray, no prompt. Open the shortcut right away: the window appears once the start ends.
5. Exit, then `tp app start` from a normal terminal: tray only, no prompt. `ThreadPilot.exe --start-minimized` gives the same.
6. Turn **Start with Windows** off, exit, open the shortcut: one prompt. Answer No: ThreadPilot closes with no other message.
7. Task that starts nothing: with autostart on, exit, then as administrator run
   `schtasks /Change /TN ThreadPilot_Launch /DISABLE`. The shortcut must ask for UAC; the next start restores the task.
8. Portable copy with the installed one closed and its autostart on: it asks for UAC and the portable copy opens.
   `schtasks /Query /TN ThreadPilot_Launch /XML` still names the Program Files exe.
9. In-app update: ThreadPilot opens again by itself with no extra prompt after the installer's.
10. Uninstall from Windows Settings with ThreadPilot in the tray: it closes, both tasks are gone. Portable `uninstall.bat`
    from a normal window: one prompt, then the cleanup dialog.
