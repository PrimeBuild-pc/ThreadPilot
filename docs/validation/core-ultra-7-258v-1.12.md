# ThreadPilot 1.12 on a Core Ultra 7 258V (Lunar Lake): anti-stutter plans, battery and power modes

Follow-up to the 1.11 session (`docs/validation/core-ultra-7-258v.md`) on the same CPU, 2026-12-30, for #217, #197, #198, #133, #144 and #149.
It covers what that session did not: the anti-stutter plans of PR 292, **battery** power, and the 1.12 items that depend on the
topology. Tags: **HW** read from Windows on the real CPU, **Code** read in the source only, **Test** automated test only,
**Not run** not executed.

## Test system

| | |
|---|---|
| Laptop | HP EliteBook X Flip G1i 14 inch Notebook Next Gen AI PC, BIOS X90 Ver. 01.05.01 (14 July 2026), 32 GB |
| CPU | Intel Core Ultra 7 258V: 4 P-cores (CPU 0-3, class 1), 0 standard E-cores, 4 LP E-cores (CPU 4-7, class 0, no L3), no SMT, 8 logical processors |
| GPU | Intel Arc 140V, driver 32.0.101.8974 |
| OS | Windows 11 Pro 25H2, build 26200.10251, Italian |
| Standby | Modern Standby: `AoAc` of `GetPwrCapabilities` = 1 |
| Plans | Balanced (`381b4222-…`) and "HP Optimized (Modern Standby)" (`fb5220ff-…`, active) |
| Power modes | Best power efficiency, Balanced (selected), Best performance |
| Power source | battery and mains, stated for each result |
| ThreadPilot | 1.12.0 sources, `main` at `f2fafb60a13e0c1cce1a1ad6d4fc0723585383e8`, Release build, elevated |

No real game was used. "FakeGame" is the stand-in of the previous session: a window with 4 busy threads.

## Summary

| Question | Answer |
|---|---|
| Are the two plans created correctly, from the page and from `tp`? | Yes, on AC and DC, no duplicates, active plan unchanged (HW) |
| Does the plan bound to a program switch on and off? | Yes, but **not again after something else changed the plan**. Bug, fixed (HW + Test) |
| Does the preset hold every core at 100 %? | **No, only the LP E-cores**: the P-cores have their own setting. Gap, fixed (HW + Test) |
| Does the preset stop core parking on this laptop? | **Not at idle or under a light load.** The value is rewritten to 25 or 50, on mains and on battery. With 4 busy threads, on mains, the P-cores were not parked with either plan, so the preset changed nothing for them there; not run on battery (HW) |
| Does Windows redirect the plan? | No: 21 of 21 plan / power mode / power source combinations still active after about 8 s (HW) |

## 1. Anti-stutter plans (#217, PR 292)

| Check | Result | How |
|---|---|---|
| `tp powerplan anti-stutter`, `--cstates-off` | Both plans created; `--dry-run` creates nothing | HW |
| Power plans page, both buttons | A confirmation with the warnings appears first (no general FPS boost, bind it to one game; C-States off: more heat and power, avoid on battery), then both plans are created | HW |
| Created again (page and `tp`) | Same two plans rewritten, no duplicates | HW |
| Active plan | Unchanged, neither plan is activated | HW |
| Created again while the preset is the active plan | Reported as applied, but the value in use was 25 again after 1 s (section 2), so it is not possible to say whether Windows applied the new values | HW, inconclusive |
| Deleted with `tp powerplan delete` | Both gone | HW |

Values read with `powercfg /qh`, AC / DC, right after creation. The two presets were not active; the source plan was active, on battery:

| Setting | Source plan | Anti-stutter | C-States off |
|---|---|---|---|
| `IDLEDISABLE` | 0 / 0 | 0 / 0 | **1 / 1** |
| `PROCTHROTTLEMIN` | 5 / 5 | 100 / 100 | 100 / 100 |
| `PROCTHROTTLEMAX` | 100 / 100 | 100 / 100 | 100 / 100 |
| `CPMINCORES` | 100 / 25 (25 is a rewritten value, see section 2; 100 / 100 when the plan is not active) | 100 / 100 | 100 / 100 |
| `CPMINCORES1` | 0 / 0 | 100 / 100 | 100 / 100 |
| `CPMAXCORES` | 100 / 100 | 100 / 100 | 100 / 100 |
| `SYSCOOLPOL` (AMD only) | 1 / 0 | 1 / 0, as the source | 1 / 0, as the source |
| `PERFBOOSTMODE` (AMD only) | 2 / 2 | 2 / 2, as the source | 2 / 2, as the source |
| `PROCTHROTTLEMIN1` (P-cores) | 5 / 5 | **5 / 5** | **5 / 5** |

Small remarks (HW):

- After a delete, the `ImportedPlans` record of the plan stays in `HKLM\SOFTWARE\ThreadPilot`.
- `tp powerplan set "HP Optimized (Modern Standby)"` answers NotFound: the OEM name ends with an invisible left-to-right mark (U+200E).
  The GUID works. The page and `tp` show that character as `?`.

### Bug 1: a bound plan is not activated again after an outside change

Sequence: a program bound to the preset starts, something else activates another plan while it runs (Windows Settings, a vendor tool,
`powercfg /setactive`), the program closes and starts again.

| | First start | After the outside change | Second start |
|---|---|---|---|
| `f2fafb6`, mains | preset | OEM plan | **OEM plan, the preset is skipped** |
| With the fix, mains | preset | OEM plan | preset, then OEM plan again on close |

Why: `PowerPlanService.IsPowerPlanChangeNeededAsync` compares the target with the active plan, and then also with the last plan
*ThreadPilot* had set. That memory has no time limit and an outside change does not update it, so the switch was skipped as a repeat even
though ThreadPilot had just read that another plan was active. The log shows only "change scheduled". The skipped switch is also returned
as a success, so with notifications on ThreadPilot would announce the preset (Code). The bug was first seen on battery, after one normal
start and close.

The check runs only with "Prevent Duplicate Power Plan Changes" on, which is the default. Turning it off should avoid the bug in 1.12 (Code, not
run).

The fix compares only with the plan active now. Two consequences (Code):

- ThreadPilot now puts the bound or default plan back at the next evaluation (another start, unlock, resume, a rule change), also when
  the user had changed it by hand. It does not react to the plan change itself, so there is no loop.
- "Prevent Duplicate Power Plan Changes" no longer changes any result, because `PowerPlanTransitionGate` already skips a plan that is active.

### Bug 2: the P-cores are not held at 100 %

On this CPU `PROCTHROTTLEMIN` drives the LP E-cores (class 0); the P-cores (class 1) use `PROCTHROTTLEMIN1`, which the preset leaves at 5.
One light thread (5 ms of work every 20 ms) on P-core CPU 1 and one on LP E-core CPU 5, counter `% Processor Performance`
(100 % = nominal clock), range over all rounds:

| | Rounds | P-core, source plan | P-core, preset | P-core, preset + `PROCTHROTTLEMIN1` = 100 | LP E-core: source / preset / + `MIN1` |
|---|---|---|---|---|---|
| Battery | 3 | 66-69 % | 66-71 % | **91-94 %** | 73-75 / 100-103 / 100 % |
| Mains, rotated order | 9 | 71-97 % | 67-76 % | **94-102 %** | 75-92 / 100-105 / 100-105 % |

On mains the source plan varied a lot (average 81 %): above the preset (71 %) in these rounds, below it in the earlier 3. So nothing can be said
about source plan against preset for the P-cores; only the step to `PROCTHROTTLEMIN1` = 100 is clear.

That earlier mains run of 3 rounds, right after the C-States off measurement, was noisy: 73-89 %, 85-101 % and 94-101 %, so preset and
patch overlapped there. That is why the 9 rounds were run. Package power was the same with and without the extra value (1.4 W on
battery, 1.6 W on mains, averages).

The fix writes `PROCTHROTTLEMIN1` and `PROCTHROTTLEMAX1` = 100 on hybrid Intel, next to
`CPMINCORES1`. In the plan written by the fixed build both values read 100 / 100 (HW). This is a clock measurement under a light load, **not a
frame-pacing claim**. With 4 busy threads, on mains, the P-cores were at full boost (188 % of nominal) with the preset and
with the source plan, so the extra value has nothing to add there (HW).

Not covered by the fix: CPUs with **three** efficiency classes (P, E and LP E-cores). There class 1 is the E-cores and the P-cores are class 2,
with their own `PROCTHROTTLEMIN2` / `PROCTHROTTLEMAX2` (both exist on this Windows build). `CPMINCORES1` in 1.12 has the same limit (Code).
Plans already created keep the old values until the preset is created again.

## 2. Real effect: core parking and power modes (#197, #198)

ThreadPilot was closed. Each plan was activated with each power mode, then idle and a light two-thread load (5 ms every 20 ms) were sampled for
3 s each. `CPMINCORES` is the effective value, from power setting notifications. Result at idle, the same on battery and on mains:

| Plan | Best power efficiency | Balanced | Best performance |
|---|---|---|---|
| OEM plan | 25: P-cores and two LP E-cores parked | 25: P-cores and two LP E-cores parked | 50: LP E-cores parked |
| Anti-stutter | 25: P-cores and two LP E-cores parked | 25: P-cores and two LP E-cores parked | 50: LP E-cores parked |
| C-States off | 25: none | 50: none | 50: none |

Both presets store 100 / 100 when created, so the preset and the OEM plan end up the same. Under the light load on mains with 25, the parked
group moved: LP E-cores were parked more than the P-cores in three of the four cases, and less with the OEM plan in Balanced (60 % against 78 % on
average).

Windows Balanced plan, mains only: the same pattern, 25 with Best power efficiency and 50 with Best performance. In Balanced the value moved from
25 to 50 during the sample and the P-cores were parked 77 % of the time at idle. Not run on battery.

### With 4 busy threads (stand-in game in front)

| Power source, mode | Plan | Effective | P-cores parked | P-core clock | LP E-cores parked |
|---|---|---|---|---|---|
| Mains, Balanced | OEM | 50 | 0 % | 188 % | 10-86 % |
| | Anti-stutter | 50 | 0 % | 188 % | 0-88 % |
| Mains, Best performance | OEM | 50 | 0 % | 188 % | 0-93 % |
| | Anti-stutter | 50 | 0 % | 188 % | 0-57 % |
| Battery | both | | | Not run | |

Two samples of 3 s per row, one run; clock in % of nominal. Package power was 15.5-16.7 W with the OEM plan and 16.5-19.4 W with the preset. So parking the P-cores is an idle and light-load effect here: with as many busy threads as
P-cores, the plan made no difference to them on mains.

### Idle power

| Plan | Battery: efficiency / balanced / performance | Mains: efficiency / balanced / performance | Time in C3 |
|---|---|---|---|
| OEM plan | 1.0 / 1.0 / 1.1 W | 1.2 / 1.1 / 1.3 W | 91-100 % |
| Anti-stutter | 1.0 / 0.9 / 1.0 W | 1.1 / 1.1 / 1.6 W | 93-100 % |
| C-States off | **7.6 / 17.8 / 20.1 W** | **21.0 / 19.5 / 21.9 W** | 0 % |

Package power, one 3 s sample per cell. C-States off costs about 7 to 21 W at idle here, which confirms the "avoid it on battery" warning.

### What overrides the value

1. **The power mode**, as in the 1.11 session: Best performance has its own 50, Best efficiency its own 25.
2. **Something rewrites the stored values** (HW). In a 45 minute log of every plan value, `CPMINCORES` of the active plan goes from 100 to 25 or 50,
   usually within 2 s of the activation, together with energy preference and heterogeneous scheduling values. With Best performance it is 50. In
   Balanced it is mostly 25, but it also moves between 25 and 50 while the plan stays active, and it was 50 with C-States off. Under
   the 4-thread load it was 50 in the four Balanced samples on mains, with short returns to 25 in the log; on battery the stored value was 25 for most
   of a 100 s run with the same load (OEM plan). When a plan is no longer active it gets its original values back. The stored values of the Windows Balanced plan
   change too, even while another plan is active. This corrects the 1.11 record: its "25 / 0 (original)" for the OEM plan was the rewritten value, the
   plan itself stores 100 / 0 (there the pair is `CPMINCORES` / `CPMINCORES1`).

The writer was not examined again. ThreadPilot was closed during these measurements, so it is not ThreadPilot. The 1.11 session points to the Intel
platform driver (`ipf_umdf2.dll`): a strong inference, not a proof.

It is not constant: twice, once on battery and once on mains, the preset still had 100 effective about 3 s after activation.

### Prevent Core Parking on top of the preset

| | Stored / effective | Parked |
|---|---|---|
| Mains, Balanced, switch on, 1-4 s | 100 / 100 | none |
| Mains, Balanced, switch on, 9-12 s | 25 / 25 | P-cores, two LP E-cores |
| Mains, Best performance, switch on, 1-4 s and 9-12 s | 100 / 100 | none |
| **Battery**, Best performance, switch on, 1 s | AC 100, DC 50 / **50** | not sampled |

- On mains the switch holds with **Best performance**, at least for 12 s: nothing rewrote the power mode's own value in that time. With Balanced it
  does not. Best power efficiency was not tested.
- **On battery the switch changes nothing in the effective value and still reports success**: it writes and reads only the AC value, so `tp`
  answers `applied` and shows it on while the effective value stays 50 (HW, Best performance; Balanced not run). The card does say "while plugged in"; `tp` does
  not. The C-States switch also writes only AC, and its card does not mention it (Code; not run on battery). This is the "known gap" of #217.
- Off can write **10** to the AC value of the preset (HW, mains, one of two runs): it restores the recorded original only when that is below 100,
  and here it was 100. A test pins this case. In the other run the recorded original was lower and Off left 50. Here the 10 was replaced by
  25 about 2 s later, when the test switched the power mode back to Balanced; where nothing rewrites the plan, the preset would keep 10 until it is created again (Code).

### Redirect

`PowerSetActiveScheme` returned 0 and the plan and power mode were still active after 7.7-8.7 s in all 21
combinations: the OEM plan and the two presets with three power modes on battery and on mains, and Windows Balanced with three power modes on mains (HW). ThreadPilot
itself does not read the plan back after a switch: success is the exit code of `powercfg` (Code).

## 3. Game Boost and placement (#133, #144)

On battery unless stated, one short run per state.

| Check | Result | How |
|---|---|---|
| Topology | `Unsupported`, no CPU Sets, affinity `0xFF`: expected, 4 P-cores are below the minimum of 6 | HW |
| High QoS | Throttling control `0x1`, state `0x0` in the session, kept when minimized, `0x0` after Off | HW |
| Work on the P-cores, Game Boost on | 98-99 % in front, 98-99 % minimized | HW |
| Work on the P-cores, Game Boost off | 98 % in front, **0 %** minimized | HW |
| Above Normal | Applied to the game | HW |
| Isolation, listed background app | EcoQoS on in the session, still on 10 s after leaving the game, off at 15 s, on again 5 s after returning, off after the game closed. No CPU Sets, as expected here | HW |
| Game Boost together with a saved rule for the same game (mains) | Rule: CPU Sets 256-259 and Above Normal. Game Boost added only high QoS; after Off the rule's values were still there | HW |
| `tp gameboost inspect` | "L3 0 (12 MiB)" and "CPUs 4, 5, 6, 7 (no L3)". Parked count (mains, Best performance): P-cores 0/4, LP E-cores 2/4 in one snapshot, while a direct reading just before and after had them parked 90-100 % of the time. It is a single instant, not an average | HW |
| Placement, frame times, A/B with PresentMon, anti-cheat | Needs at least 6 P-cores and a real game | Not run |

## 4. Intel APO (#149)

The mode is not testable: 4 P-cores. The Game Boost card offers only Automatic and Isolation, as intended. No app package with `Optimization` in its name is
installed, so the package name could not be checked. Devices for the DTT detection; the present ones all have status OK:

- "Intel(R) Innovation Platform Framework Manager", "... Processor Participant", "... Extensible Framework", "... Generic Participant" (2.4.10400.27); one of the four Generic Participant entries is an old one, not present
- "Intel(R) Dynamic Tuning Technology Device Extension Component"; driver "Intel(R) Dynamic Tuning Technology" 9.1.10501.3322

Both names match what ThreadPilot searches for, "Innovation Platform Framework" or "Dynamic Tuning" (Code). The detection itself does not run on this CPU.

## 5. Other 1.12 items that depend on the topology

| Item | Result | How |
|---|---|---|
| Built-in masks | All `0xFF`, No Core 0 `0xFE`, P-Cores `0xF`, E-Cores `0xF0` | HW |
| Core summary under the sidebar | "Cores: 8 · Threads: 8 · SMT off" | HW |
| Affinity checked again after 90 s | A program that was changed to `0xFF` was back to `0xF` at 104 s; it was still `0xFF` at 80 s | HW |
| One rule for all games | Applied to FakeGame: Above Normal, P-cores through CPU Sets 256-259 | HW |
| Interrupts, suggested layout (preview only) | GPU on CPU 3, USB and USB4 on CPU 2, Wi-Fi on CPU 1, never an LP E-core | HW |
| GPU MSI Mode | Not switchable, "hardware supports only MSI": expected for the Arc 140V | HW |
| Interrupts, devices per CPU | The optional view opens; all devices are on the driver default, none tied to a CPU | HW |
| Per-core usage from cycle counters | One pinned thread reads 99-100 % on LP E-core CPU 5 and 100 % on P-core CPU 2, with the other P-cores at 0-6 % | HW |
| Tweaks page | The core parking card still showed Off after a plan change while `tp` reported on. The page updates on Refresh or when a tweak is set (Code) | HW |
| Interrupt layout applied, RSS suggestion, sleep during a capture, guided capture, USB audio placement | | Not run |

## Automated tests

- Both fixes: the new tests fail without the fix and pass with it.
- Full suite with the fixes, **not elevated**: 1,738 passed, 3 failed. The same 3 fail on the untouched `f2fafb6`, in every run:
  `Stream_AfterIt_ANewConnectionServesNormalRequests` and two cases of `PipeServer_MalformedRequest_GetsAnErrorAndTheServerKeepsServing`.
- Why they fail: `ControlPipeServer.CreateSecurity` gives the user `PipeAccessRights.ReadWrite`, and its comment says that this includes
  `CreateNewInstance`. It does not (`0x2019B` has no `0x4`), so a second pipe instance is refused with "access denied" unless the process
  is elevated. ThreadPilot always runs elevated, so users are not affected; contributors who run the tests from a normal terminal are.
  Not changed: it is a decision about the security of the pipe.

## Follow-up: what was corrected afterwards

Same laptop, same day, on mains, starting from `4570126` (`main` with PR 298). Each row was tried with the untouched build and with the corrected one.

| Point above | Untouched build (HW) | Corrected build (HW) |
|---|---|---|
| Bug 1 and Bug 2, as merged in PR 298 | The bound plan came back after an outside change and on the second start; both P-core values stay at 100 / 100 in the preset | Same |
| The switches write only AC | C-States off stored 1 / 0, USB suspend off 0 / 1, both shown as applied | 1 / 1 and 0 / 0. When the two values differ, the card and `tp` say which one is on |
| Core parking and the power mode | Only the mode in use now was written | Windows keeps one mode for mains and one for battery; each value goes to the mode selected for its power source |
| Off writes 10 | Also to a value that already let cores park | Only where the recorded original and the present value would keep them unparked |
| Tweaks page after a plan change | C-States still "Disabled" after switching to a plan where they are on | Follows the plan |
| OEM plan with U+200E | `?` in the name, NotFound by name | Clean name, found by name |
| `ImportedPlans` after a delete | Record left behind | Removed, with the plan's `PowerSettings` records |
| "Prevent Duplicate Power Plan Changes" | Same sequence of plans with the option on and off | Option removed |
| Preset created again while active | Depends on the platform driver: a value written to the plan in use was applied at once in one run and not within 3 s in another | The plan is set active again, so the values apply |
| Uninstall after the preset was used | **The plan stayed**, "a later change was preserved": the driver leaves other energy preference, frequency limit, heterogeneous policy and parking times in it | Removed, also while in use; kept when a screen timeout was changed by hand |
| CPUs with three core types | P-core values not written | `PROCTHROTTLEMIN2` / `PROCTHROTTLEMAX2` written where Windows has them (Test only: no such CPU here) |
| Tests from a normal terminal | 3 failed | All pass. The permissions of the pipe are unchanged; only its comment and the tests were wrong |

An **imported** `.pow` plan that was used is still kept at uninstall on this laptop, for the same reason: ThreadPilot does not know which of its
processor values were the user's, so it does not delete it.

Not checked: the effective value on battery, because the laptop stayed plugged in. The stored battery values were read back from Windows.

## Who rewrites the values

Same laptop, on mains, read only: nothing was changed and nothing was stopped.

- The last-write times of the settings under `HKLM\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes` show them being written every few seconds,
  each time in the plan in use **and** in Windows Balanced. Seen changing: `PROCFREQMAX` / `PROCFREQMAX1` (0 and 4400 MHz, back and forth), the
  heterogeneous increase and decrease times and thresholds; written in the same way: `CPMINCORES`, `SOFTPARKLATENCY`, `PERFEPP`, `HETEROPOLICY`.
- Windows, the driver store, both Program Files folders, the HP and Intel data folders and the running programs and services were searched for a
  binary that holds the identifiers of seven of these settings and imports `PowerWriteACValueIndex` / `PowerWriteDCValueIndex`. Two match: Windows' own
  `powercfg.exe`, a command line tool that only writes when something runs it, and `ipf_uf.exe`, the **Intel Innovation Platform Framework Service**
  (`ipfsvc`, 2.4.10400.27), which is running all the time. It is the service of Intel Dynamic Tuning that the PC maker configures.
- So the rewrite is very likely this platform tuning, not a leftover or an unknown program. **Not proven by a trace**: naming the writing process
  needs an elevated ETW or Process Monitor capture.
- ThreadPilot should not fight it or stop the service: it also manages power and temperature of the laptop.

## Still open

| Point | Needs |
|---|---|
| Is Bug 2 also there, and the fix right, on other hybrid CPUs? | 12th-14th gen, Core Ultra 200; a CPU with three core types for class 2 |
| Effective `SYSCOOLPOL` reads 1 on battery and 0 on mains, the opposite of the stored 1 (AC) / 0 (DC) | Not explained; it does not involve ThreadPilot, which leaves the value alone on Intel |
| Does the preset help frame pacing on a hybrid CPU? | A CPU-bound game and PresentMon, 3 + 3 runs |
| P-core placement, Isolation with CPU Sets | At least 6 P-cores |
| Should the preset warn when its values are rewritten? | Product decision |
