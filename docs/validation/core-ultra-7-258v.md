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

Read from the running app (HW): the CPU masks page lists P-Cores and E-Cores with 4 CPUs each
([screenshot](core-ultra-7-258v/cpu-masks-page.png)); the Tweaks page says that Windows decides the cores on this CPU and
does not offer Intel APO, as intended below 6 P-cores; the Interrupts page lists the devices.

## Core parking (#197)

Parked flag read from `GetSystemCpuSetInformation`, on AC, idle and with a light two-thread load. Only samples taken while
the effective value was the wanted one are counted.

| `CPMINCORES` / `CPMINCORES1` | Samples | Result (HW) |
|---|---|---|
| 25 / 0 (original) | about 1,575 | P-cores and E-cores parked |
| 100 / 0 (what the switch writes) | 1,465 | no core parked |
| 25 / 100 (control) | 743 | P-cores still parked |
| 100 / 100 (proposal in #197) | 678 | no core parked, same as 100 / 0 |

On this CPU `CPMINCORES` alone covers both classes, so `CPMINCORES1` is not written. Not tested on 12th-14th gen or with SMT.

### Bug found and fixed: the Windows power mode replaces the plan's value

The power mode (Settings > Power: Best performance, Best power efficiency) has its own `CPMINCORES`, 50 and 25 here. While
one of them is on, Windows uses that value and ignores the plan's.

| With Best performance on, plan `CPMINCORES` = 100 | Before | After |
|---|---|---|
| Effective value | 50 | 100 with the switch on |
| Parked | the four LP E-cores, 85-100 % of samples | none |
| Prevent Core Parking shows | On, because it read the plan (from the code) | the value in use (HW, through `tp`) |

The switch now also writes the active power mode, with its own entry in the restore history. Off put 50 back (HW).
Restoring that entry on uninstall uses the existing code and was not run on this PC. C-States and USB selective suspend
are not affected: the power modes do not define them here. Any laptop with these power modes can be affected, not only
Intel ones; only this one was measured.

### Something else rewrites the value: the Intel platform driver

`CPMINCORES` sometimes goes back to 25 between 0.3 s and a few seconds after a write, and at other times stays put for a
minute. An RPC trace of one rewrite shows `WUDFHost.exe` (a user-mode driver host) making more than 20 write calls to the
Windows power service and then activating the plan, within 5 ms. Of the user-mode, Intel platform and HP drivers searched, only
`ipf_umdf2.dll` (Intel Innovation Platform Framework, processor participant, 2.4.10400.27) contains
`PowerWriteACValueIndex`. The modules of that process could not be listed, so the driver name is a strong inference, not a proof.

Consequence: on such laptops the switch can turn itself off. ThreadPilot shows it as off and does not write again: a loop
would fight the vendor's thermal management. Changing that is a product decision.

## Favoured cores and MSI capability

`SchedulingClass` of `SYSTEM_CPU_SET_INFORMATION` (one byte at offset 20) read here (HW):

| CPU | 0 | 1 | 2 | 3 | 4-7 |
|---|---|---|---|---|---|
| EfficiencyClass | 1 | 1 | 1 | 1 | 0 |
| SchedulingClass | 1 | 2 | 2 | 1 | 0 |

Microsoft documents this field only as a tag. Community measurements read it as the CPPC2 / Turbo Boost Max preferred-core
ranking, higher = favoured. ThreadPilot uses it only to order cores that already pass every other rule, and makes no
performance claim. On this CPU the layout is unchanged (GPU 3, USB 2, network and audio 1): only three cores can take interrupts.

MSI capability comes from the PCI bus driver, `DEVPKEY_PciDevice_InterruptSupport` and `DEVPKEY_PciDevice_InterruptMessageMaximum`
(`pciprop.h`, property IDs 14 and 15). For all 30 PCI devices the values match `Get-PnpDeviceProperty` (HW). GPU, network, USB and
NVMe support MSI and have it on, so nothing changes for them. The Arc 140V reports MSI only, without line-based interrupts.

## Modern Standby (#198)

- `CsEnabled` does **not exist** on this Modern Standby laptop, so it cannot be the detection. The `AoAc` field of
  `GetPwrCapabilities` is 1 here and is the documented way.
- `PowerGetEffectiveOverlayScheme` and `PowerSetActiveOverlayScheme` work without administrator rights, on both plans.
  Best performance is `ded574b5-45a0-4f42-8737-46345c09c238`, Best power efficiency `961cc777-2547-4f9d-8174-7d86181b8a7a`,
  Balanced the empty GUID.
- No silent redirect here: Balanced, the OEM plan and a copy of High performance were all activated, and the copy was still
  active after 6 s. High performance is not listed, but `powercfg /duplicatescheme` creates it. A read-back after a switch
  is still sensible for other laptops.

## Intel APO (#149)

Not testable here (4 P-cores). DTT device names, for the detection: "Intel(R) Innovation Platform Framework Manager",
"... Processor Participant", "... Extensible Framework", "... Generic Participant" and "Intel(R) Dynamic Tuning Technology
Device Extension Component".

## Still open, and what it needs

| Open point | Needs |
|---|---|
| #133, #144: P-core placement, Isolation, frame times | Intel hybrid with at least 6 P-cores, or a dual-CCD Ryzen, and a real game |
| #197: is `CPMINCORES` enough everywhere? | 12th-14th gen, ideally with SMT: run the script below |
| #149: Intel APO mode | An APO-capable CPU with the app installed |
| #198: plan redirect | Another Modern Standby laptop |

## Repeat the measurements

In [`core-ultra-7-258v/`](core-ultra-7-258v):

- `parking-and-power-mode.ps1` (uses `parking-lib.ps1`): the parking table and the power mode effect, about 45 seconds, no
  administrator. It restores the plan. Written for up to 64 CPUs; run only on this one.
- `FakeGame.cs.txt`: the stand-in game (`.txt` keeps it out of the app build). Rename it to `.cs`, compile it with `csc /target:winexe`, put it under a `steamapps\common\...` folder
  and pass a log file path.

Where the hybrid code is: topology `Services/WindowsCpuTopologyProvider.cs` and `Services/CpuTopologyService.cs`, masks
`Services/CoreMaskService.cs`, Game Boost `Services/GameBoostPolicy.cs`, interrupts `Services/InterruptPolicy.cs`
(`PlanCores`), core parking `Services/SystemTweaksService.cs` (`GetCoreParkingSchemes`).
