# ThreadPilot v1.10.0

## Command line: `tp`

ThreadPilot now has a command line client, `tp`. It talks to the running app over a local named pipe, so everything it changes shows up in the window at once, and the app stays the only process that touches priorities, affinity, power plans and tweaks.

- **Reads and changes**: processes (`tp process list|show|set|undo`), process rules and power plan associations, core masks, power plans (set, import a `.pow`, delete), Game Boost and its lists, system tweaks, settings (get, set, export, import), updates, logs and diagnostics. Every change prints before → after; `--dry-run` shows it without applying, `--json` gives machine-readable output.
- **Live views**: `tp top`, `tp log tail -f`, `tp perf live`, and a full-screen `tp dashboard` with keys for priority, affinity, undo, Game Boost and power plan.
- **`tp shell`**: a prompt for several commands in a row.
- **Tab completion** for PowerShell: `tp completion powershell >> $PROFILE`.
- **Safety**: reading works from any terminal. Changes need an administrator terminal (or `sudo tp` on Windows 11 with sudo on); a normal terminal gets a clear refusal. Destructive commands ask for confirmation unless you pass `--yes`. The pipe only accepts your user and Administrators, never the network.
- **Settings > Rules & automation > Command line control (tp)** turns the pipe on or off, live, without a restart. It is on by default; with it off, `tp` says where to turn it back on.
- **Where you get it**: the installer copies `tp.exe` next to ThreadPilot and adds it to the PATH (a task you can untick); the portable zip includes it; the Microsoft Store/MSIX build registers the `tp` alias; Chocolatey adds a `tp` shim.
- Full reference: [docs/cli.md](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/cli.md). There is also an agent skill in `docs/skills/threadpilot-cli`.

## Start-up and install

- **Starts with Windows, in the tray**, on new installs (installer, winget, Chocolatey). The Store build and the portable zip keep it opt-in. Existing settings are kept.
- **Start minimized** now only applies to the start with Windows (on by default): opening ThreadPilot yourself always shows the window.
- The installer offers to **open ThreadPilot** on its last page, and creates the desktop shortcut also on upgrades from older versions (it was skipped before 1.9.5).
- winget tells how to start it after install: Start menu, desktop, or `threadpilot` in a new terminal.
- All alerts and confirmations now use ThreadPilot's own themed dialogs.
- Diagnostics no longer shows 100% CPU on the first reading.

## Fixes

- Settings: an unreadable settings file is kept as `settings.json.corrupt-<time>` instead of being replaced with defaults; settings are written durably, and export no longer overwrites a `.bak` file next to the target.
- Start with Windows: turning it off no longer reports success when the scheduled task could not be removed.
- Game Boost: a stop that arrives before the session starts is final, and a process that reused the game's PID is never changed.
- `tp dashboard` marks the selected row with an arrow, so it shows even with colors off.

## Performance

| Measure | Value |
|---|---|
| `tp.exe` size (Native AOT, self-contained) | 7.1 MB |
| `tp --version` start-up (median of 10) | 15 ms |
| ThreadPilot CPU while `tp top` streams | 0.3-0.7 % |
| `tp perf live` interval | ~1.6 s (was ~3 s before the fixed-beat timer) |
| `tp top` events | 1 per second |
| ThreadPilot.exe size | unchanged (181 MB single file) |

The Windows installer and portable executable are unsigned in this release while code signing through SignPath is pending. SHA-256 checksums are provided with the downloads.

[Code signing policy](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/CODE_SIGNING_POLICY.md)
