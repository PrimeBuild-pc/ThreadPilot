# ThreadPilot command line (`tp`)

`tp` controls the running ThreadPilot app from any terminal: everything the window does, plus live views and JSON output for scripts and AI agents. It ships with ThreadPilot 1.10.0 and later in every channel.

| Channel | How `tp` gets on the PATH |
|---|---|
| Installer | "Add the tp command to the PATH" (on by default). Open a new terminal after installing. |
| Microsoft Store | The `tp` app execution alias, added by Windows with the package. |
| Chocolatey | A `tp` shim, available at once. |
| Portable zip | `tp.exe` sits next to `ThreadPilot.exe`: run it from that folder or add the folder to your PATH. |

## How it works

`tp` is a small client. It talks to the ThreadPilot app over a local named pipe; the app does the work with the same services the window uses, so a change from `tp` shows up in the window and the other way round.

- If ThreadPilot is not running, commands that need it start it in the tray first (through the UAC-free launch task when Start with Windows is on, otherwise, or if that task starts nothing within 15 seconds, with a UAC prompt). `tp status` never starts it.
- Reading works from any terminal. **Changing** something (priority, power plan, rules, settings...) needs an administrator terminal, or `sudo tp ...` where Windows sudo is enabled in inline mode. A normal terminal gets exit code 4 and this hint.
- Every change made with `tp` is recorded in the activity log with source `CLI`. `tp` changes do not show notifications.
- The pipe is local only: no network access, and only your user account and Administrators can open it.
- **Settings > Advanced > tp command in the terminal** turns the pipe off. `tp` then says so.
- Files (`settings export/import`, `powerplan import`, `log export`) are read and written by `tp` itself, with your permissions; the elevated app only receives or returns their content.

## Commands

Run `tp --help` or `tp <command> --help` for every option.

| Group | Commands |
|---|---|
| `app` | `status`, `start`, `stop`, `show` (`tp status` is a shortcut) |
| `process` | `list [--filter --sort --top --all]`, `show <pid\|name>`, `set <pid\|name> --priority --affinity --io --memory --efficiency [--save-rule]`, `undo <pid\|name>` |
| `topology` | `show` |
| `mask` | `list`, `show`, `create`, `edit`, `duplicate`, `delete` |
| `rule` | `list`, `show`, `add [--from-pid N \| --process name]`, `edit` (both accept `--windows-priority true\|false` and `--color #RRGGBB\|none`, as do `mask create` and `mask edit`; `--cpu-above`, `--cpu-seconds`, `--cpu-preview`: [CPU load condition](#cpu-load-condition)), `remove`, `apply-now` |
| `assoc` | `list`, `add <exe> --plan`, `edit`, `remove` (process → power plan; `--power-mode` also sets the Windows power mode, Modern Standby PCs only) |
| `powerplan` | `list`, `active`, `set`, `default`, `import <file.pow>`, `delete`, `anti-stutter [--cstates-off]` |
| `monitor` | `status`, `start`, `stop` |
| `tweak` | `list`, `get <name>`, `set <name> on\|off` |
| `gameboost` | `status`, `inspect`, `on`, `off`, `lists show\|add\|remove` |
| `perf` | `snapshot`, `history`, `live`, `clear-history` |
| `latency` | per-CPU interrupt + DPC load and hot core, PCI device interrupt settings (MSI, affinity), network RSS `[--seconds N]` (read only) |
| `log` | `show [--level --since --count]`, `tail [-f]`, `path`, `clear [--older-than]`, `export <file>` |
| `settings` | `get [key]`, `set <key> <value>`, `export <file>`, `import <file>`, `reset` |
| `update` | `check`, `install` (Store builds: updates come from the Store) |
| `top` | live process view, about once a second |
| `dashboard` | full-screen view with keys for priority, affinity, undo, Game Boost and power plan |
| `shell` | interactive prompt: type commands without `tp` |
| `completion` | `powershell`: tab completion script |

A process given by name means every running instance with that name; use a PID for one, `--path` to tell apart executables with the same name. `process set` changes only the running process; add `--save-rule` to keep the change for future starts.

### Common options

- `--json` on any command: machine-readable output. Live views (`top`, `perf live`, `log tail -f`) print one JSON object per line.
- `--dry-run` on every change: shows what would change (`before`, `after`, `would-change`) and changes nothing. A priority or affinity change on a protected process is reported as `failed`, as the real command does.
- `--yes` on commands that delete or replace data. Without it `tp` asks; when input is redirected it stops with exit code 2.

Changes report one row per setting with a `status` of `applied`, `unchanged`, `would-change` or `failed`.

`powerplan` finds a plan by GUID or by the name `powerplan list` prints. `tweak set core-parking`, `c-states` and `usb-selective-suspend` write the active plan for mains and for battery; when the two values differ, `tweak list` and `tweak get` add for example `on while plugged in, off on battery`.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Done |
| 1 | Error, or at least one change failed |
| 2 | Wrong usage (unknown option, missing `--yes` without a console...) |
| 3 | ThreadPilot not reachable (not running, command line control off, or busy: all its connections in use) |
| 4 | Needs an administrator terminal |
| 5 | Not found (process, rule, mask, plan...) |
| 6 | `tp` and ThreadPilot versions do not match |
| 7 | ThreadPilot could not be started |
| 8 | Updates are handled by the Microsoft Store |

## Examples

```powershell
tp status
tp process list --sort cpu --top 10
tp process set cyberpunk2077 --priority high --affinity "P-cores" --dry-run
sudo tp process set cyberpunk2077 --priority high --save-rule
tp powerplan set "Ultimate Performance"
tp tweak set hags on
tp process list --json | ConvertFrom-Json | Where-Object cpu -gt 10
tp top --sort mem
tp log tail -f --level warning
tp settings export .\threadpilot-backup.json
```

Choosing CPUs for a game, step by step: [CPU placement recipes](cpu-assignment.md).

## CPU load condition

A saved rule for one program can hold back its CPU priority until that program has been busy for a while. Off unless you set it, per rule.

```powershell
sudo tp rule add --process blender --priority below-normal --cpu-above 50 --cpu-seconds 60
tp log show --since 1h
sudo tp rule edit "blender rule" --cpu-preview false
sudo tp rule edit "blender rule" --cpu-above 0
```

- **Unit:** `--cpu-above` is the share of **all** logical processors, 1–100. One fully busy thread on a 16-thread CPU is about 6%.
- **Window:** `--cpu-seconds` (10–3600, default 60) is how long the load must stay at or above the threshold before the priority changes, and then below it before the previous priority comes back.
- **Preview** is the default: ThreadPilot only records in the log and activity history when it would have acted. `--cpu-preview false` makes it change the priority.
- **Sampling:** every 10 seconds, on the monitoring ThreadPilot already runs. A missed sample (sleep, a stall) restarts the window.
- **Once per process:** one change and one restore for each running instance.
- **Restore:** when the load drops, the rule is changed, disabled or removed, or ThreadPilot stops monitoring or closes. A priority changed by anything else after the rule set it is left alone. If ThreadPilot is killed, the process keeps the priority until it exits.
- **Precedence:** the other settings of the rule apply at start as usual. While the load lasts, the condition overrides the priority set by another saved rule or before it; a change you make afterwards wins. Game Boost does not set the priority of a program whose load rule is not in preview. With several matching load rules, the most specific one applies.
- **Limits:** protected and Windows processes are never changed; not available for the all-games rule or together with `--windows-priority`.

## Tab completion (PowerShell)

```powershell
tp completion powershell >> $PROFILE
```

Open a new terminal; `tp pow<Tab>` then completes commands, options and values.

## For AI agents

[`docs/skills/threadpilot-cli/SKILL.md`](skills/threadpilot-cli/SKILL.md) tells coding agents (Claude Code, Codex...) how to drive ThreadPilot through `tp` safely.
