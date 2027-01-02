# ThreadPilot v1.13.0

Version 1.12.0 was prepared but not published. Coming from 1.11.0 you also get everything in the [1.12.0 notes](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/releases/v1.12.0.md); the main points are under "Also new since 1.11.0".

## Highlights

- **Rules, Power Plans and Settings redesigned** around what is in force now and what changes next.
- **Anti-stutter power plan**, complete and made to bind to one game.
- **Slow frames explained**: a guided capture says which process or driver each stutter coincides with.
- **Interrupt layout ordered by a measurement** of your cores.
- **Power mode for Modern Standby laptops**, also per rule.
- **Processes worth checking** can be marked in the list. Off by default, nothing leaves your PC.
- **A new black, white and grey look** in both themes, tray menu included. Colour stays where it carries information.
- **Lighter in the tray:** no CPU spent on animations nobody sees, and a much smaller working set.
- **Memory no longer grows** while ThreadPilot stays open. Each program started or closed on the PC used to leave about 40 KB behind.

## Security

- With Start with Windows on, the scheduled tasks of versions up to 1.11.0 let a program running as the same user gain administrator rights. The tasks now start ThreadPilot with a clean environment, only administrators can change them, and each user has their own. Setup replaces the old ones. **Turn Start with Windows off before going back to an older version.**

## Before you update

- Intel hybrid CPUs: up to 1.11.0 the built-in P-Cores mask selected the E-cores. It is fixed, but rules saved from it keep their old cores, so save them again.
- Create your Anti-stutter plans again to get the new values.
- Settings and rules now wait for **Save**, except a rule's switch and order.

## Rules

- One table under a processor header: cores, CPU priority and plan at a glance. Only what is in force now stands out.
- Programs that change the power plan are listed in order of precedence. Move them by dragging or with Alt+Up and Alt+Down.
- Optional, per rule:
  - **CPU load condition**: the CPU priority applies only under sustained load. Preview mode, the default, only records when it would act ([details](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/cli.md#cpu-load-condition)).
  - **Let Windows apply the priority when ThreadPilot is closed** ([details](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/TROUBLESHOOTING.md#priorities-applied-by-windows)).
  - **Color tags** for rules and core masks, shown in the process list ([details](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/cpu-assignment.md#color-tags)).
- A plan bound to a program is applied again when something else changes it, and the plan it replaced comes back when the rule ends.

## Power plans

- Each plan shows when it was in use, what set the current one and what happens next.
- **Anti-stutter** plan and a **C-States off** variant, made from your active plan and not activated. Average FPS can be slightly lower; C-States off also raises idle temperature and power ([details](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/anti-stutter.md)).
- **Turn off device power saving**, with a restore that puts back exactly what was changed.
- Modern Standby PCs: choose the Windows power mode on the page or in a rule.
- If Windows keeps another plan after a switch, ThreadPilot says it failed.
- Prevent Core Parking, C-States and USB Selective Suspend now also change the battery value.

## Processes

- **Filters > Highlight processes to check** marks, for example, a Windows process name outside its folder or an invalid signature, and says why. It is not an antivirus: it does not stop, delete or upload anything. You can trust a file, and stop trusting it.
- Network and disk rates and graphs update every second by default, and the interval can be chosen in Settings.
- **Sort by** works after a column header was clicked ([#244](https://github.com/PrimeBuild-pc/ThreadPilot/issues/244)).

## Interrupts

- **Measure cores** orders the cores of the suggested layout by two rounds of measurement. If the rounds disagree, it says so and keeps the estimate.
- The USB controller with the mouse gets its own core when enough cores are left.
- Drivers above the DPC and ISR limits Microsoft recommends are pointed out.
- **Apply again** writes back the exact values you had chosen, including MSI and RSS.
- Percentages against the reference show how the value changed: less driver work is "−" in green, more is "+" in red. The signs were the other way round.

## Guided captures

- Every stutter is checked against the processes and driver interrupts on the game's CPU. When neither explains it, the capture says so. Coinciding is not proof of cause.
- PresentMon 2.6.1 is accepted.

## Games and tweaks

- Two optional global shortcuts apply and clear a CPU mask on the game in front (off by default).
- Optional network priority for the game through a temporary Windows QoS policy. It matters only if your router honours DSCP; no latency gain has been measured.
- **Accessibility shortcut popups**: stop the Sticky, Toggle and Filter keys popups from interrupting a game.

## Also new since 1.11.0

- No UAC prompt when you open the installed app with Start with Windows on.
- One rule for all games, and a status for each saved rule.
- Guided captures rank the processes that made the game wait for the CPU.
- Network and disk columns and app icons in the process list.
- Game Boost steps back when you leave the game window.
- Tweaks show whether each one matches the suggested state, with Apply suggested and Undo apply.
- 13 new interface languages, 20 in total.

## Settings

- One sheet with a search box (Ctrl+F). What differs from the default stands out, and each change can be undone.
- **Reset settings** no longer changes the language, Start with Windows or how saved rules assign CPUs.

## Reliability

- Settings, masks and rules that cannot be read are copied aside before anything is written over them.
- When Windows denies WMI events, rules are no longer applied again every 10 seconds.
- Warnings and errors from every part of the app are written to ThreadPilot.log.

## Languages and accessibility

- `tp assoc` shows and sets the Windows power mode of a rule with `--power-mode`.
- The capture comparison window says that frame generation changes what its numbers mean.
- Changing the language updates the texts that used to wait for a restart. Activity and the Diagnostics timeline are translated too.
- Screen readers read the name of each row in the lists, and keyboard focus stays inside dialogs.
- Interrupts, Diagnostics and Activity rearrange in small windows and at high display scaling.

All changes: [changelog](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/CHANGELOG.md).

## Known limits

- The new translations have not been reviewed by native speakers, and the installer is in English only.
- Anti-stutter plans write the settings for Intel CPUs with three core types, but have not been tried on one.
- Prevent Core Parking does not cover the second core type of hybrid CPUs yet ([#197](https://github.com/PrimeBuild-pc/ThreadPilot/issues/197)).
- The portable executable, run as administrator, loads DLLs placed next to it: run it from a folder that only you can write to. The installed version is not affected.

## Thanks

To **Careless** for the color tags idea ([#307](https://github.com/PrimeBuild-pc/ThreadPilot/issues/307)) and the FancyZones report ([#306](https://github.com/PrimeBuild-pc/ThreadPilot/issues/306)), and to **kajusnau** for the many reports behind 1.12.0, for [#244](https://github.com/PrimeBuild-pc/ThreadPilot/issues/244) and for the link to SCSKiller ([#259](https://github.com/PrimeBuild-pc/ThreadPilot/issues/259)).

The Windows installer and portable executable are unsigned in this release while code signing through SignPath is pending. SHA-256 checksums are provided with the downloads.

[Code signing policy](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/CODE_SIGNING_POLICY.md)
