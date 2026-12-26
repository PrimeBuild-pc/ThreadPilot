# ThreadPilot on a real Core Ultra 7 258V (Lunar Lake)

Validation session for [#133](https://github.com/PrimeBuild-pc/ThreadPilot/issues/133), 2026-12-26. Tags as in
[the 12900K record](intel-hybrid-12900k.md): **HW** read from Windows on the real CPU, **Test** automated test only,
**Not run** not executed.

## Test system

| | |
|---|---|
| CPU | Intel Core Ultra 7 258V: 4 P-cores + 4 LP E-cores, no SMT, 8 logical processors |
| GPU | Intel Arc 140V, driver 32.0.101.8974 |
| OS | Windows 11 Pro 25H2, build 26200.10251 |
| Power | Modern Standby laptop (S0), on AC, OEM plan "HP Optimized (Modern Standby)", heterogeneous scheduling policy 5 (automatic) |
| ThreadPilot | 1.11.0 sources, `main` at `5395840`, plus this branch; Italian UI |
| Intel APO | app not installed; Intel DTT / Innovation Platform Framework devices present |

CPU Set table (HW), now used by the regression tests:

| CPU | CPU Set ID | CoreIndex | EfficiencyClass | Cache index | L3 |
|---|---|---|---|---|---|
| 0-3 (P) | 256-259 | 0-3 | 1 | 0 | 12 MB, shared by CPUs 0-3 only |
| 4-7 (LP E) | 260-263 | 4-7 | 0 | 4 | none (4 MB L2 shared by CPUs 4-7) |

The LP E-cores have no L3, but Windows still reports a "last level cache index" for them. That is what the 12900K,
with one L3 for every core, could not show.

## Bugs found and fixed

| Bug | Before | After | How |
|---|---|---|---|
| The built-in **P-Cores** mask selected the **E-cores**, and the E-Cores mask was missing. Affects every Intel hybrid CPU, not only this one: the generator looked for class 1/0 while its helper returned 2/1. | `P-Cores = 0xF0` | `P-Cores = 0x0F`, `E-Cores = 0xF0` | HW + Test |
| A mask file already saved with the wrong content stayed wrong. | `0xF0` | Repaired at start, same ID. Only that exact content is replaced, so an edited mask is kept. | HW topology, file written by the old code + Test |
| Interrupts page: no suggested layout, because the LP E-cores looked like a second CCD and every P-core was discarded. By the same rule it also hits CPUs with P, E and LP E-cores (Test, synthetic 155H). | 0 rows | GPU CPU 3, USB CPU 2, network and audio CPU 1 | HW topology + Test |
| Game diagnostic report: LP E-cores shown as "L3 4 (unknown size)". | | "CPUs 4, 5, 6, 7 (no L3)" | HW |
| `tp perf`: core type guessed from the CPU number (P-cores assumed first). | | Read from the topology | Test |

With the fixed build, `tp process set <game> --affinity P-Cores` gave affinity `0xF` and all the work ran on CPUs 0-3;
`E-Cores` gave `0xF0` and CPUs 4-7; `undo` restored `0xFF` (HW).

**Rules saved from the wrong P-Cores mask are not changed**: a rule stores its own CPU list, and ThreadPilot cannot tell
a wrong one from a wanted one. Save them again.

## Game Boost

Stand-in game: a window with 4 busy threads under `...\steamapps\common\FakeGame\`, recording the CPU each thread runs on.
One run per state, a few seconds each.

| Check from #133 | Result | How |
|---|---|---|
| Topology decision | `Unsupported`: CPU Sets unchanged, Windows picks the cores. Expected, 4 P-cores are below the minimum of 6. | HW |
| Detection | Session started with the game in the foreground; no session while it was never in the foreground | HW |
| What is applied | High QoS on the game (power throttling control `0x1`, state `0x0`), no CPU Sets, affinity `0xFF` | HW |
| Minimized and back | Session stayed active, high QoS kept | HW |
| Turn off | Throttling control back to `0x0`, 1 change restored | HW |
| Isolation, Above Normal, real games, frame times | | Not run |

Share of the game's work on the P-cores:

| State | On P-cores |
|---|---|
| Game Boost off, game not in the foreground | 0 % once settled |
| Game Boost on, minimized | 95-99 % |
| Game Boost on, foreground | 76-96 % |
| Game Boost off, foreground | 44-95 % |

So on this CPU the high QoS request matters even without CPU Sets: without it Windows moved a busy game that lost the
foreground entirely to the LP E-cores. In the foreground the ranges overlap and one short run does not show a benefit.
No frame-rate claim is made.

## Data for other issues

- **#197 (core parking):** the active plan has `CPMINCORES` = 50 % and `CPMINCORES1` = 0 % on AC. P-cores do park: in one
  reading CPUs 0 and 3 had the parked flag, together with all four LP E-cores. Nothing was written, so the effect of
  setting only `CPMINCORES` is still unknown.
- **#198 (Modern Standby):** `HKLM\SYSTEM\CurrentControlSet\Control\Power\CsEnabled` does **not exist** on this Modern
  Standby laptop, so it cannot be the detection. Only Balanced and the OEM plan are listed.
