---
name: threadpilot-cli
description: Read and change Windows process priority, CPU affinity, power plans, Game Boost, tweaks and ThreadPilot rules through the `tp` command line of a running ThreadPilot. Use when the user asks to tune a process or game, switch power plan, inspect CPU usage or manage ThreadPilot settings from a terminal.
---

# ThreadPilot command line (`tp`)

`tp` is the command line client of ThreadPilot (Windows). It talks to the running app over a local pipe. Full reference: `docs/cli.md`, or `tp --help` / `tp <command> --help`.

## Rules

- Always add `--json` and parse the output; never scrape the tables.
- Read first (`list`, `show`, `status`), then change. For every change run it once with `--dry-run`, show the user the `before`/`after` rows, and apply only after they agree.
- Changes need an elevated terminal. Exit code 4 means the terminal is not elevated: tell the user to run the command in an administrator terminal (or with `sudo tp ...`); do not try to elevate yourself.
- Destructive commands (`delete`, `remove`, `clear`, `settings import`, `settings reset`, `update install`) need `--yes`; use it only after the user confirmed that exact action.
- A process name targets every instance; prefer a PID when the user means one process. `process set` is temporary; `--save-rule` makes it permanent: ask which one the user wants.
- Never set Realtime priority (refused anyway).

## Useful commands

```text
tp status --json                                   # running? version, channel
tp process list --sort cpu --top 15 --json
tp process show <pid|name> --json
tp process set <pid|name> --priority high --affinity "P-cores" --dry-run --json
tp process undo <pid|name>
tp topology show --json                            # cores and affinity presets
tp powerplan list --json ; tp powerplan set "<name>" --dry-run
tp gameboost status --json ; tp gameboost on
tp tweak list --json ; tp tweak set <name> on --dry-run
tp rule list --json ; tp rule add --from-pid <pid> --priority high --dry-run
tp rule add --all-games --priority high --dry-run  # one rule for every recognized game
tp perf snapshot --json
tp log show --level warning --since 1h --json
```

## Exit codes

0 ok · 1 error or a change failed · 2 usage · 3 ThreadPilot not reachable (not running or command line control off in Settings) · 4 needs elevation · 5 not found · 6 version mismatch · 7 could not start ThreadPilot · 8 updates handled by the Microsoft Store.

Change results are a JSON array of `{target, setting, before, after, status, message}` with status `applied`, `unchanged`, `would-change` or `failed`.
