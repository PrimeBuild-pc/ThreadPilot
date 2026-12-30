# Anti-stutter power plans

The **Power plans** page can create two plans from a copy of the active one. Your active plan is not changed and the new
plan is not activated: bind it to one game on the **Rules** page, and Windows goes back to the default plan when the game
closes.

It is **not a general FPS boost**. In the case that led to it (a crowded lobby map in Fiesta Online) average FPS was not
higher, sometimes slightly lower, but frame pacing was much smoother. Test it per game: compare with and without it, and
judge by 1% lows and frame time rather than the average.

## The two variants

Both write these settings, for mains and battery, on the new plan only.

Processor:

| Setting | Anti-stutter | C-States off |
| --- | --- | --- |
| Minimum / maximum processor state | 100 % / 100 % | 100 % / 100 % |
| Core parking minimum / maximum cores | 100 % / 100 % | 100 % / 100 % |
| Processor idle disable | 0 (idle allowed) | 1 (idle disabled) |
| Energy performance preference | 0 (performance) | 0 (performance) |
| System cooling policy | Active | Active |
| AMD only: boost mode | Aggressive | Aggressive |
| Hybrid Intel only: minimum / maximum state, parking minimum and energy preference of efficiency class 1 (the P-cores on CPUs with two core types) | 100 %, 0 | 100 %, 0 |
| Intel with three core types only, where Windows has the settings: minimum / maximum state of efficiency class 2 (the P-cores there; not measured yet) | 100 % | 100 % |

Power saving, the same in both variants:

| Setting | Value |
| --- | --- |
| USB selective suspend, USB 3 link power management | Disabled, Off |
| PCI Express link state power management | Off |
| Wireless adapter power saving mode | Maximum performance |
| Device idle policy | Performance |
| Turn off hard disk, AHCI link power management (HIPM/DIPM) | Never, Active |
| Sleep after, hibernate after | Never |
| Dim the display, turn off the display | Never |
| Energy saver turns on at battery level | 0 % (never by itself) |

Windows hides some of these; `powercfg /qh <plan GUID>` lists them. A setting that a PC does not have is skipped and the
rest of the plan is still created: ThreadPilot says how many were skipped. The three processor state and idle settings are
required, and a setting that exists but refuses its value fails the whole plan.

The plan does not change what happens on critical battery, when the lid is closed or when a button is pressed, nor the
screen brightness.

## Device power saving

Device Manager's *Allow the computer to turn off this device to save power* (USB controllers and hubs, network adapters
and others) is not part of any power plan: it applies all the time and does not come back when a game closes. Creating a
plan never changes it. The separate **Turn off device power saving** button on the Power plans page does, after telling
you how many devices are affected. ThreadPilot records each device it changes, and **Restore device power saving** turns
it back on for those devices only; devices that already had it off are left alone. A device that is not connected keeps
its record until you restore again. Uninstalling ThreadPilot restores the connected ones too. Some drivers keep their own
power saving options in the adapter's *Advanced* tab: ThreadPilot does not change those.

In the same test, made before the plan also turned off power saving, **C-States off** idled at 60–66 °C and 33–38 W and lost maximum FPS; **Anti-stutter** idled at
52–60 °C and about 24 W with no stutter. With C-States off some processors keep their single-core boost and others lower
it, because Turbo Boost Max 3.0 and Precision Boost rely on idle cores. Avoid it on a laptop on battery.

Creating a variant again rewrites the same plan, so games already bound to it stay bound; if that plan is active, the new
values apply at once. Do it once to update a plan made by an earlier version. To undo the plan, delete the
plan on the Power plans page (it must not be the active one). Uninstalling ThreadPilot also removes it if you did not
change it.

The same from a terminal (administrator):

```powershell
tp powerplan anti-stutter
tp powerplan anti-stutter --cstates-off
```

## Limits

- The Windows power mode (Best performance, Best power efficiency) can override core parking on plans based on
  Balanced. The preset does not change the power mode, which applies to every plan (see the
  [Core Ultra 7 258V validation](validation/core-ultra-7-258v.md)).
- Modern Standby laptops may redirect or ignore power plan changes.
- On some laptops another component rewrites the active plan within seconds (core parking back to 25 or 50%), so the
  preset does not keep cores unparked at idle or under light load (see the
  [1.12 measurements](validation/core-ultra-7-258v-1.12.md)).
- Some tuning tools narrow the range Windows accepts for a setting (for example a maximum of 0% for *Minimum processor
  state*). Windows then rejects the value: ThreadPilot deletes the unfinished copy, creates nothing, and writes the
  rejected `powercfg` command to its log.
- **AMD Ryzen 5000:** BIOS fixes matter more than the plan: a current AGESA (fTPM stutter), XMP/EXPO with FCLK 1:1, and
  Power Supply Idle Control = Typical Current Idle. On a 5900X or 5950X, also try keeping the game on the first CCD with
  CPU Sets. For C-States off, the cleaner way is the BIOS option Global C-State Control = Disabled: the AMD idle driver
  handles "processor idle disable" differently.
- **Intel:** part of the improvement in the original test came from
  [ThrottleStop](https://www.techpowerup.com/download/techpowerup-throttlestop/) (C1E off, BD PROCHOT off, Speed Shift
  EPP off, SpeedStep on). ThreadPilot neither bundles nor changes these. Turning BD PROCHOT off removes the
  motherboard's thermal throttling: watch temperatures.
- No reboot is needed.
