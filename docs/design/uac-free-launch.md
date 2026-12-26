# Opening the installed app without a UAC prompt

## Problem

ThreadPilot always works elevated. The installed copy already registered a scheduled task (`ThreadPilot_Launch`, highest
privileges) that could start it without a prompt, and `App.OnStartup` already tried that task when it was not elevated. The
code could never run: `app.manifest` said `requireAdministrator`, so Windows asked for UAC **before** the process existed.
In practice only `tp` used the task.

The tasks also had a weakness of their own. They ran the app **as the user** with highest privileges, so it started with
the user's environment variables. Any program of the user can change those, and the .NET runtime reads some of them before
the app's first line of code. With Start with Windows on, such a program could gain administrator rights without a prompt.
This is true of every version up to 1.11.0, for the launch task and the sign-in task.

## Approaches considered

| Approach | For | Against |
|---|---|---|
| **Task that runs a short SYSTEM broker + `asInvoker` manifest (chosen, same as TweakHub)** | The app starts with an environment the user cannot influence; the broker ends at once, so nothing stays in the background | A small piece of code runs as SYSTEM: it must take nothing from outside |
| Task that runs the app as the user with highest privileges | No broker | The weakness above; cleaning the variables inside the app is too late |
| Windows service that starts or serves the app | Splits UI and privileged work | A permanent LocalSystem process and a new privileged interface to defend; much larger change |
| One UAC prompt per session, then a resident helper | No task | Still a prompt at every sign-in; the helper has the service's problems |

## How it works

The EXE and portable builds use `app.manifest` (`asInvoker`). A non-elevated `ThreadPilot.exe` only hands over and exits
(`Services/LaunchHandoff.cs`):

1. **Already running?** The app holds the mutex `Global\ThreadPilot_SingleInstance`, created only after its elevation check.
   If it is there, ask the running copy to show its window, also from the tray, and exit. No task, no prompt.
2. **Launch task.** Only when this exe is in Program Files **and** the task is the broker task for this same exe and user. A
   portable copy therefore never opens the installed one through its task, and a task of an earlier version is never run.
3. **Check it.** Task Scheduler only says that it accepted the request. The start counts when the mutex appears:
   up to 15 seconds, or 5 when no new ThreadPilot process shows up at all.
4. **UAC prompt** otherwise. The new copy gets `--register-launch-task`; a non-elevated copy with that argument, or with
   the task's `--launched-via-task`, never tries again, so there is no relaunch loop. If the task's copy turns up late, the
   second one finds the mutex, shows the first one's window and exits.

**Show signal.** A named event, `Global\ThreadPilot_Show_<user SID>`, and not the control pipe, because the user can turn
the pipe off. The user may only signal it; Administrators and SYSTEM have full control; other users have no access. It
carries no data and can only make the window appear, which `app.show` on the pipe already allows. The pipe's rules are unchanged.

**Arguments.** The task takes none from outside, because any program of the user can run it. `--start-minimized` goes through the marker
file `tp` already uses. `--autostart` from a non-elevated start (a leftover `HKCU\Run` entry) never causes a UAC prompt.
`--smoke-test` runs before the hand-over and needs no elevation. `--prepare-uninstall` inherits elevation from the Inno
uninstaller; from a normal prompt (portable `uninstall.bat`) it asks for UAC, waits and passes the exit code on.

**Store build.** `StorePackage=true` selects `app.store.manifest`, still `requireAdministrator`: a packaged exe restarted by
path can lose its package identity. `Build-Msix.ps1` checks the embedded level. The two files differ only in that level (tested).

**The tasks exist only while Start with Windows is on**, as before. Turning that off is how a user says "nothing of
ThreadPilot registered in Windows", and the launch task is a standing permission to open the app elevated. With it off, the
shortcut asks for UAC at each start. The Program Files check also stays, and no folder on the way
may be a junction: these tasks must never point at a file that a normal program can replace.

## The tasks and the broker

| Task | Runs | Who may start it |
|---|---|---|
| `ThreadPilot_Launch_<user SID>` | `ThreadPilot.exe --elevated-broker launch <user SID>` as SYSTEM | The user: read and run, not change |
| `ThreadPilot_Startup_<user SID>` | the same with `sign-in` or `sign-in-tray`, when that user signs in | Windows only; the user may read it |

One pair per user: with the old shared names, the last user to turn the setting on took the tasks from the others.

**Registering** (`Services/LaunchTaskService.cs`, `Services/TaskStore.cs`). Any task already under the name is deleted, not
updated, because it would keep its owner and permissions. Then the new one is created and read back: the definition must be
exactly ours, the owner must be Administrators or SYSTEM, and nobody else may hold more than read and run. Otherwise it is
deleted. The same check runs at every elevated start.

**Broker** (`Services/ElevatedBroker.cs`). `Program.Main` runs it before WPF, the services or any setting is loaded. It:

1. accepts only the fixed arguments above, and refuses unless it is SYSTEM, in Program Files, with no junction on the way;
2. finds the active session of that user and takes the elevated half of the user's own token. It refuses if the token belongs
   to another account or not to an administrator. With UAC off there is one token, already elevated, and it uses that;
3. builds the environment from the machine's variables, without the settings of the .NET runtime (`DOTNET_`, `CORECLR_`,
   `COR_`, `COMPlus_`, `COREHOST_`), and from the folders Windows gives for that user;
4. starts the app on the user's desktop with `--launched-via-task`, plus `--autostart` and `--start-minimized` at sign-in, and ends.

At sign-in the session may not be ready yet, so it tries again every second for up to 60 seconds. For a click it tries once,
because the UAC prompt is the fallback.

**Upgrading.** Setup runs `ThreadPilot.exe --migrate-tasks` right after copying the files, because the app might not be
opened for days. Each old task is deleted first and then registered in the new form for the user it was made for, tray or
window as before. If registering fails, the old one is gone all the same: Start with Windows works again after the next start
with a UAC prompt. The app does the same at every elevated start. `--prepare-uninstall` removes the tasks of all users, old
and new. The Microsoft Store build is unchanged: its sign-in task is not elevated.

## Limits

- Any program of the same user can still run the launch task. All it gets is ThreadPilot open: it cannot drive the window (UIPI),
  send write commands to the pipe (elevated clients only) or change the environment the app starts with.
- UAC is not a security boundary for Windows itself. The broker closes the way through the environment variables; it does not
  make the user's session safe from a malicious program that already runs in it.
- Variables set only for the user are not visible to the app when a task starts it. ThreadPilot uses none.
- **Going back to 1.11.0 or earlier:** turn Start with Windows off first. An older exe does not know the broker's arguments and
  would run as SYSTEM, out of sight, each time a new task starts it.
- Someone who opens an old portable copy as administrator with Start with Windows on does not bring the old tasks back: they
  are registered only from Program Files.
- With Windows Administrator Protection the elevated token belongs to another account and the broker refuses. Then the
  user waits 5 to 15 seconds and gets the normal prompt. Not tested.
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
   `schtasks /Change /TN ThreadPilot_Launch_<SID> /DISABLE`. The shortcut must ask for UAC; that start restores the task.
8. Portable copy with the installed one closed and its autostart on: it asks for UAC and the portable copy opens.
   The `ThreadPilot_*` tasks in Task Scheduler still name the Program Files exe.
9. In-app update: ThreadPilot opens again by itself with no extra prompt after the installer's.
10. Uninstall from Windows Settings with ThreadPilot in the tray: it closes, all `ThreadPilot_*` tasks are gone. Portable `uninstall.bat`
    from a normal window: one prompt, then the cleanup dialog.
11. **Upgrade.** Install 1.11.0, turn Start with Windows on, start minimized, close it. Task Scheduler shows
    `ThreadPilot_Launch` and `ThreadPilot_Startup`. Run the new Setup without opening the app at the end: both are gone, the
    two `..._<SID>` tasks are there and run as SYSTEM. Sign out and in: ThreadPilot is in the tray, no prompt.
12. **Clean environment.** Set a harmless user variable (`setx TP_TEST 1`), sign out and in. In Process Explorer, run as
    administrator, ThreadPilot runs as you and not as SYSTEM, with High integrity, and its environment has no `TP_TEST`: check it
    after the sign-in start and after opening the shortcut. Then `reg delete HKCU\Environment /v TP_TEST /f`.
13. **Permissions.** From a normal prompt, `schtasks /Change /TN ThreadPilot_Launch_<SID> /DISABLE` and
    `schtasks /Run /TN ThreadPilot_Startup_<SID>` are both denied.
14. **Two users**, if there are two administrators: with the setting on for both, each finds ThreadPilot after signing in.
