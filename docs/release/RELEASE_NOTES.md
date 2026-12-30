# ThreadPilot v1.12.0

Thank you to **kajusnau** for the clear reports and ideas behind much of this release.

## Highlights

- **No UAC prompt** when you open the installed app with Start with Windows on.
- **Who made the game wait**: guided captures rank the processes that took the CPU from the game.
- **Network and disk rates** in the process list.
- **Anti-stutter power plan** to bind to one game: processor at 100% with core parking off. It can cost a little average FPS.
- **Game Boost steps back** when you leave the game window.
- One rule for all games, suggested tweaks and 20 languages.

## Security

- With Start with Windows on, the scheduled tasks of versions up to 1.11.0 let a program running as the same user gain administrator rights. The tasks now start ThreadPilot with a clean environment, only administrators can change them, and each user has their own. Setup replaces the old ones. **Turn Start with Windows off before going back to an older version.**

## Opening the app

- Installed version with Start with Windows on: no UAC prompt. If the launch task does not work, the normal prompt appears. The portable and Store versions still ask at every start.
- Opening ThreadPilot while it is running brings its window to the front, also from the tray.
- Setup opens ThreadPilot at the end without a second UAC prompt.

## Guided captures

- The processes that made the game wait for the CPU are ranked in milliseconds, and one click moves a process to Game Boost's background apps.
- The busiest processes are noted once per second; the comparison names a probable cause when one rose during slow frames. Process names only, saved next to the capture.
- Each capture saves its context, for A/B comparison.
- A capture during which the PC went to sleep is discarded with a message.

## Game Boost and rules

- Background apps are released after 10 seconds in another window and moved again when you return to the game. On by default; turn it off in Tweaks.
- A saved CPU affinity is checked once more after a process starts (90 seconds by default) and restored if the process changed it, as some games do while loading. On by default, also for existing rules.

## Interrupts page

- A per-CPU view of the devices configured next to the measured load.
- The suggested layout uses the cores Windows favours last, can put the USB controller of your default audio device on the audio core, and shows device names in full.
- MSI is offered only when the hardware supports it, and can no longer be turned off where there is no other interrupt type. GPU MSI Mode checks this too.
- Intel hybrid CPUs: the built-in P-Cores mask selected the E-cores. Fixed; rules saved from the wrong mask keep their old cores, so save them again.
- Core Ultra CPUs with LP E-cores get a suggested layout again.

## Rules

- **One rule for all games**: on the Rules page, add a single saved rule that applies to every game ThreadPilot recognizes. A rule for a specific game wins, setting by setting. To leave a game out, add it to "Games never boosted" in Tweaks > Game Boost. From the command line: `tp rule add --all-games`. After enabling it from the command line or importing it, use `tp rule apply-now` for games already running.
- **Status of each rule**: the saved rules table now shows "Not applied yet", "Applied" or "Failed", with the reason. Hover to see which process and when. A priority that Windows or the program changes back shows as failed.

## Tweaks

- Each tweak now shows whether it matches the suggested state (`✓`), differs from it (`!`) or has no suggestion (`●`).
- **Apply suggested** shows how many settings differ, lists exactly what will change and applies it only after you confirm.
- **Undo apply** puts back what you had before the last apply.

## Processes page

- App icons next to process names.
- The list uses the full width until you select a process.
- The sort list has a "Sort by:" label, and the CPU buttons line up in columns.
- "Active apps only" also lists apps with a notification area (tray) icon, on Windows 11.
- A sort by column header now stays correct while the values refresh.

- New optional Network and Disk columns, measured only while the list is on screen.
- Processes are grouped, with one Apply and a flow to save a rule.

## CPU Masks

- The CPU count in the mask list and "x of y cores selected" now follow the mask you select or edit.
- Each CPU shows which physical core it belongs to, with the same labels as the Processes page, in even columns.

## Diagnostics and appearance

- Opening Diagnostics for the first time no longer freezes the app; it shows a loading indicator.
- Metric times are shown in local time instead of UTC.
- Text on the accent (blue) buttons is readable in light and dark themes.
- Page headers are shorter; long explanations moved to info icons.

- The app icon is sharp on the desktop and in the tray.
- A Windows colour or theme change no longer replaces the theme chosen in Settings.
- The sidebar shows the CPU, also after starting in the tray.

## Languages

- 13 new interface languages, 20 in total: Vietnamese, Traditional Chinese, Hebrew, Korean, Japanese, Polish, Brazilian Portuguese, Turkish, Arabic, Indonesian, Persian, Hungarian and Ukrainian.
- Hebrew, Arabic and Persian use a right-to-left layout.
- The Windows display language now selects the matching interface language.
- Many messages that were only in English are now translated.

## Keyboard and screen readers

- On the Processes page you can reach the table, select a process and edit it without a mouse.
- In Rules, Tab no longer selects every saved rule on the way, so an edit cannot end up in another rule. Unsaved changes are kept when you leave the page and come back.

## Reliability and uninstall

- Uninstall now removes ThreadPilot's user data, also with UAC turned off.
- A failed power plan import no longer leaves a plan behind.
- A Windows tool that hangs can no longer block ThreadPilot past its time limit.
- Interrupts page: a device you disable is now recorded first, so "Restore all" and uninstall can still enable it when the disable times out or waits for a restart; a write that fails its check is rolled back; the list refreshes after a failed device restart; the RSS button is off when the driver does not support it.
- New guide: [CPU placement on Intel P/E-cores and AMD X3D](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/cpu-assignment.md).

- ThreadPilot closes again when Windows or an installer asks it to (sign out, shutdown, update).
- Prevent Core Parking works, and shows its real state, in the Best performance and Best power efficiency power modes.

## Performance

- CPU usage comes from processor cycle counters. Difference from the measured load on one processor: 2 ms bursts 14.9 to 2.1 points, 5 ms bursts 24.8 to 10.6; reading 16 processors 820 to 7 µs. Bursts of 1 ms or less remain inaccurate.
- While the screen is off, an open window stops refreshing; rules and Game Boost keep running.
- Started to the tray (Ryzen 7 5800X3D, Windows 11, elevated):

| | 1.11.0 behaviour | 1.12.0 |
| --- | ---: | ---: |
| Working set at 40 s | 218-223 MB | 61-91 MB |
| Working set at 100 s | 240-284 MB | 118-131 MB |
| Private bytes | 126-136 MB | 128-141 MB |
| Priority class | Normal | BelowNormal |

  Private bytes do not change: memory is returned to Windows, not allocated less. Method and other states: [background footprint](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/validation/background-footprint-1.12.md).

## Known limits

- A rule shows only its last result. The status is not saved: it starts again each time ThreadPilot starts, and also after you edit the rule.
- The "Undo apply" list on the Tweaks page is kept only until ThreadPilot closes.
- If you change language while ThreadPilot is open, some texts and table headers stay in the previous language until you restart.
- Built-in mask names and log level filter values stay in English, and the installer is still in English only.
- The new translations have not been reviewed by native speakers.

- The portable executable, run as administrator, loads DLLs placed next to it: run it from a folder that only you can write to. The installed version is not affected.
- In a High Contrast theme the window turns light without using the contrast colours.
- Not tested: Narrator audio, a display really set to 150% scaling, the CPU Sets split while switching windows, two administrator accounts on one PC, and the effect of interrupt changes after a restart on AMD multi-CCD, USB audio, MSI-only hardware and RSS.

## Thanks

Closed reports from kajusnau: [#237](https://github.com/PrimeBuild-pc/ThreadPilot/issues/237), [#238](https://github.com/PrimeBuild-pc/ThreadPilot/issues/238), [#239](https://github.com/PrimeBuild-pc/ThreadPilot/issues/239), [#240](https://github.com/PrimeBuild-pc/ThreadPilot/issues/240), [#241](https://github.com/PrimeBuild-pc/ThreadPilot/issues/241), [#242](https://github.com/PrimeBuild-pc/ThreadPilot/issues/242), [#243](https://github.com/PrimeBuild-pc/ThreadPilot/issues/243), [#245](https://github.com/PrimeBuild-pc/ThreadPilot/issues/245), [#246](https://github.com/PrimeBuild-pc/ThreadPilot/issues/246), [#247](https://github.com/PrimeBuild-pc/ThreadPilot/issues/247), [#248](https://github.com/PrimeBuild-pc/ThreadPilot/issues/248), [#249](https://github.com/PrimeBuild-pc/ThreadPilot/issues/249) and [#250](https://github.com/PrimeBuild-pc/ThreadPilot/issues/250).

The Windows installer and portable executable are unsigned in this release while code signing through SignPath is pending. SHA-256 checksums are provided with the downloads.

[Code signing policy](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/CODE_SIGNING_POLICY.md)
