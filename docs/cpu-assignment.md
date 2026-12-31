# CPU placement recipes

How to choose which CPUs a game or program runs on, check the result, and put it back. Every recipe uses [`tp`](cli.md); the Processes and Rules pages do the same with the mouse.

Windows already schedules well on most systems. Try a selection only to fix something you can measure, and drop it if the measurement does not improve.

## Before you start

- **Administrator:** commands that change something need an elevated terminal, **also with `--dry-run`** (otherwise exit code 4). With Windows sudo turned on you can write `sudo tp ...`. Commands that only read work from a normal terminal.
- **Names:** replace `game` with the process name shown by `tp process list`.
- **Anti-cheat:** some games refuse changes from other programs. ThreadPilot reports the failure and does not work around it.

## 1. Look at your CPU

```powershell
tp topology show
tp gameboost status
```

`topology show` lists each logical CPU with its type (P or E), CCD and SMT sibling, then the presets you can pass to `--affinity`:

| Preset | Available on |
|---|---|
| `All CPUs` | every system |
| `No HT` | CPUs with Hyper-Threading / SMT: one logical CPU per core |
| `Performance CPUs`, `Efficiency CPUs` | Intel hybrid |
| `CCD 0`, `CCD 1`... | AMD with more than one L3 group |

`--affinity` also takes a CPU list (`0-7,16`), a hex mask (`0xFF`) or a saved mask (`tp mask list`).

`gameboost status` says which topology Game Boost recognized and which CPUs it would use:

| Topology | Meaning |
|---|---|
| `Unsupported` | Nothing useful to split, for example a single L3 group of equal cores. Leave the game free. |
| `IntelHybrid` | P-cores for the game, E-cores for the background. |
| `AmdAsymmetricCache` | One L3 group is at least twice as large as the others (3D V-Cache on one CCD): that group is for the game. |
| `AmdSymmetricMultiL3` | Several L3 groups without a clearly larger one. The game stays free in Automatic mode and gets the first group in Isolation mode. |

Game Boost never confines a game to fewer than 6 physical cores.

## 2. Know the assignment types

`tp process set` and `tp rule add` use the type chosen in **Settings → Rules and CPU → Default CPU assignment**. Read it with `tp settings get defaultCpuAssignmentMode`.

| Type | What it does |
|---|---|
| **Affinity Mask** (default) | Hard limit: threads cannot run anywhere else, even when the selected CPUs are full. |
| **CPU Sets** | Soft, for the whole process, inherited by new threads: Windows prefers those CPUs. Never falls back to affinity. |
| **Ideal Processor** | Soft preference per thread, spread over the selection. The weakest of the three. |
| **ThreadPilot automatic** | CPU Sets, with affinity as a fallback only when it is safe. |

A hard affinity already set on the process wins over CPU Sets. Game Boost uses CPU Sets.

## 3. Is Game Boost enough?

Usually, when `gameboost status` shows anything other than `Unsupported`. It finds the running game, applies the split and removes it when the game closes, with no rule to maintain:

```powershell
tp gameboost on --dry-run
tp gameboost on
tp gameboost status
```

Undo with `tp gameboost off`. Use a manual recipe when you want different CPUs, or a program that is not a game. Game Boost leaves the CPUs of a game alone when one of your rules already sets them.

### Network priority (optional)

Off by default: Tweaks > Game Boost, or `tp settings set gameBoostNetworkPriority true`. While a Game Boost session runs, ThreadPilot adds a temporary Windows QoS policy for the game's executable that marks its outgoing packets with DSCP 46 (expedited forwarding).

- It changes nothing unless your router or network honours DSCP. Many home routers and internet providers ignore or clear the mark, and it never affects incoming traffic. No latency or ping gain has been measured.
- Only connections opened after ThreadPilot detects the game are marked. A connection that was already open stays unmarked until the game reconnects.
- The policy is removed when the game closes, when you turn the option or Game Boost off, when ThreadPilot exits, at the next start after a crash, and at uninstall. It is kept in memory only, so a restart of Windows removes it too.
- If a QoS policy already targets the same program, ThreadPilot adds none. It never changes or deletes policies it did not create.

Checked with a packet capture on one Windows 11 PC outside a domain: the packets left the network adapter with DSCP 46. It was not checked on your network or with a real game.

## Recipe: Intel P-cores and E-cores

Example: Core i9-12900K, where CPUs 0-15 are the P-cores and 16-23 the E-cores.

```powershell
# Preview, then apply to the running game
tp process set game --affinity "Performance CPUs" --dry-run
tp process set game --affinity "Performance CPUs"

# Verify: read the affinity and CPU Sets back from Windows
tp process show game

# Roll back
tp process undo game
```

To move a background program instead, use `--affinity "Efficiency CPUs"` on that program. Do this **or** confine the game first, not both at once, so you know which one helped.

Tested on a real i9-12900K for topology, Game Boost and restore: [results](validation/intel-hybrid-12900k.md). That run measured **no frame-rate gain**, because its scenes were not limited by the CPU. Other hybrid generations are covered by simulated topologies only.

## Recipe: AMD Ryzen, one CCD

Examples: Ryzen 7 5800X3D, 7800X3D, 9800X3D. All cores share one L3, so there is no better group to choose: `tp topology show` lists no CCD and Game Boost says `Unsupported`. **Leave the game free.**

The one selection worth measuring is one thread per core, for games that dislike SMT:

```powershell
tp process set game --affinity "No HT" --dry-run
tp process set game --affinity "No HT"
tp process show game
tp process undo game
```

The topology output and the preview were checked on a real Ryzen 7 5800X3D. No gain is claimed.

## Recipe: AMD Ryzen, two CCDs

> **Not verified on hardware.** ThreadPilot's dual-CCD behavior is covered only by simulated topologies. If you have one of these CPUs, please report your results in [#133](https://github.com/PrimeBuild-pc/ThreadPilot/issues/133) or [#144](https://github.com/PrimeBuild-pc/ThreadPilot/issues/144).

Examples: 7950X3D and 9950X3D (V-Cache on one CCD), 7950X and 9950X (equal CCDs).

First find the right L3 group. Do not assume it is CCD 0:

```powershell
tp gameboost inspect
tp gameboost status
tp topology show
```

1. `inspect` prints the size of each L3 group. One clearly larger group is the V-Cache CCD. Equal sizes mean there is no "cache CCD" to prefer.
2. With V-Cache on one CCD, `status` lists the CPUs of the larger group as the game's CPUs.
3. In `topology show`, find which CCD contains those CPUs.

On these X3D CPUs the AMD chipset driver may already park the other CCD while a game runs, so measure against that first. Then, if CCD 0 is the group you found:

```powershell
tp process set game --affinity "CCD 0" --dry-run
tp process set game --affinity "CCD 0"
tp process show game
tp process undo game
```

## Without leaving the game: shortcuts

In **Settings**, under the keyboard shortcuts, pick the **CPU mask for the shortcut** and turn on the two shortcuts, then save:

- **Apply CPU mask to the foreground game** (Ctrl+Shift+F9): applies that mask to the window in front, with the default assignment type from Settings.
- **Clear CPU mask from the foreground game** (Ctrl+Shift+F10): puts back what the process had before the shortcut. If ThreadPilot does not remember it, for example after a restart, it releases the process to every CPU.

You hear a sound and get a Windows notification (silent while Game Boost is active). Protected processes are refused, and a game whose anti-cheat blocks the change reports the failure and stays as it was.

## Keep it with a rule

`process set` changes only the running process. A rule applies the same choice every time the program starts:

```powershell
tp rule add --process game.exe --affinity "Performance CPUs" --dry-run
tp rule add --process game.exe --affinity "Performance CPUs"
tp rule list
```

Roll back by turning the rule off or deleting it, using the name or ID from `tp rule list`:

```powershell
tp rule edit "RULE NAME" --enabled false
tp rule remove "RULE NAME"
```

Then restart the program: changing a rule does not promise to reset a process that is already running.

### Color tags

To spot managed programs in the Processes list, give a rule or a core mask a color: pick a swatch or type a HEX value in the rule editor or in the Masks tab. A rule without its own color takes the color of a mask with the same CPUs.

- Enabled rule: filled dot and bold name. Disabled rule: ring and normal name.
- With several matching rules, the most specific enabled one wins.
- The color is lightened or darkened as needed to stay readable on the theme. In High Contrast the name keeps the system color; the dot, ring and weight remain.
- A mask applied by hand, without a rule, is not tagged.

From `tp`: `--color "#30A46C"` or `--color none` on `rule add`, `rule edit`, `mask create` and `mask edit`. With `rule add`, give it together with at least one setting.

## Undo, in detail

- `tp process undo` restores what the process had before your first `tp process set`. It works while that process and ThreadPilot are both still running.
- `--affinity clear` removes CPU Sets only. To lift a hard affinity by hand, use `--affinity "All CPUs"` with the Affinity Mask type.
- Closing the program always clears a live change.

## Measure it

One run proves nothing. Compare repeated runs of the same scene:

1. Pick a scene you can repeat, ideally a built-in benchmark, that is limited by the CPU: lower the resolution until GPU usage stays clearly below 95%.
2. Open **Diagnostics → Compare two captures** and choose the game. It needs Intel PresentMon.
3. Warm up, then record 30 seconds without the selection (A) and 30 seconds with it (B).
4. Record at least three pairs, alternating the order: A B, B A, A B.
5. Compare 1% low and P99, not only average FPS. Keep the selection only if the pairs agree.

"No difference" is a normal result, and then the simplest setup wins: no rule. Intel APO testers are wanted in [#149](https://github.com/PrimeBuild-pc/ThreadPilot/issues/149).
