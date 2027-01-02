# Changelog

All notable changes to this project are documented in this file.

## Unreleased

- Interrupts: the comparison with the reference measurement is red only for a CPU that is now above the old busiest one. A CPU that received the moved work is grey and shows before and after, and a lower peak is reported as an improvement. A higher interrupt rate is no longer shown in red.
- Interrupts: **Restore all interrupt changes** is also at the top of the page.
- Interrupts: **Cross-check with LatencyMon** opens Resplendence LatencyMon, installing it with winget after you agree.
- Interrupts: the page names the devices that wait for a Windows restart. Two devices with the same name are told apart.
- Fixed Interrupts: restoring a device also undid the network RSS settings of the same adapter, and restoring RSS is now separate.
- Interrupts: every change now writes `%AppData%\ThreadPilot\undo-interrupts.ps1`, a PowerShell script that puts the MSI, interrupt core and RSS values back as they were before ThreadPilot, also without ThreadPilot. The page shows its path and command (#354).

## v1.13.0 - Rules, power plans and settings redesigned, slow frames explained

- The app is black, white and grey in the dark and the light theme: switches, checkboxes, buttons, selections and marks no longer take the Windows accent colour or blue. Colour stays where it carries information: warnings and errors, mask colours, the network and disk graphs and the two captures of a comparison.
- In the tray ThreadPilot no longer spends CPU on animations nobody sees, and it trims its working set again after 30 seconds and then every 5 minutes.
- Processes: network and disk rates and graphs update every second by default; the interval can be chosen in Settings.
- The tray menu uses the same colors as the main window in the dark and the light theme.
- `tp assoc` shows and sets the Windows power mode of a rule with `--power-mode`.
- The capture comparison window says that frame generation changes what its numbers mean: compare runs with the same frame generation setting.
- Activity lists the power plan changes made by rules: the plan set for a program, the plan put back when no rule asks for another one, and a change Windows refused.
- Activity and the Diagnostics timeline are now in your language, including the Severity column. Entries written before the language was changed keep their text. Technical details (process ID, rule ID, path) stay in English.
- Power plans: the power mode replaced by a rule comes back also after ThreadPilot or the PC restarts. When the charger was plugged in or unplugged during a rule, the mode of the other power source could stay changed.
- A screen reader reads the name of each row in the lists of Interrupts, Tweaks, CPU masks, Power plans, Diagnostics, Activity and the shortcuts in Settings. Before, it could read the name of a class in the code.
- Rules: a screen reader no longer says to choose a plan first when the rule already has one.
- Diagnostics: the filter, the sort order and the tables now have a name for screen readers.
- Fixed memory that kept growing while ThreadPilot was open, also in the tray. Each program started or closed on the PC left about 40 KB behind, so it grew fastest when many short-lived programs ran, such as scripts and builds.
- Processes: **Filters > Highlight processes to check** (off by default) marks processes worth a closer look, such as a Windows process name outside its folder or an invalid signature, and says why. It is not an antivirus and nothing is uploaded. A file can be trusted, and no longer trusted, from its menu (#328).
- Diagnostics: counting processes no longer logs a failed WMI query each time.
- Processes: coming back to the page keeps the last disk and network values on screen and refreshes them after about a second. Before, both columns stayed empty until the next refresh.
- Rules: the processor is now the header of one table. Each row shows its cores, CPU priority and plan at a glance, only what is in force right now stands out, and a row opens in place to be changed. Programs that change the power plan are listed in order of precedence, with the one that decides now and the next one; move them by dragging or with Alt+Up and Alt+Down. A program with both a plan rule and a process rule has one row. Changes wait for **Save**, except the switch and the order; a deleted rule can be put back.
- Power Plans: each plan has its own track of when it was in use since ThreadPilot was opened, and the page says what set the current plan and what happens next, for example which plan follows when a program closes. A plan changed outside ThreadPilot is shown as such. The track starts again each time the app is opened.
- Settings is one sheet without tabs, with a search box (Ctrl+F). Only what differs from the default stands out, next to its default value, and **Only changed** hides the rest. Changes wait for **Save**, and each one can be undone. No setting was removed or changed.
- When two plan rules have the same precedence, the one that applies is now always the same: the first by program name.
- The CPU Masks, Tweaks and Activity pages have a tidier look, Activity also shows its categories and states in your language, and text on switched-off controls is now visibly dimmed.
- When a rule ends and no default plan is set, the plan it replaced comes back. Moving between charger and battery applies the power mode of the running rule to the new source and never touches a plan you chose (#198).
- **Reset settings** goes back to the settings of a new installation: it no longer switches the app to English, turns off starting with Windows on an installed copy, or changes how saved rules assign CPUs. `tp settings reset` leaves the rules alone too.
- Shortcuts imported from a file work at once instead of after a restart.
- Changing the language with a saved rule open no longer empties its priorities.
- Activity: an app left open overnight shows the entries of the new day.
- CPU masks saved by ThreadPilot are no longer marked as made for another CPU on the PC that made them.
- Diagnostics: in a narrow window the search box of Process Hotspots no longer disappears and the process column stays readable; the table scrolls sideways instead.
- Interrupts: the USB controller with the mouse now has the USB core of the suggested layout to itself. Other USB controllers go to another core when enough cores are left; otherwise they share it as before. When the mouse and the default USB audio device are on the same controller, the layout says so and suggests another port.
- Interrupts: the driver list now points out drivers with a DPC longer than 100 µs or an ISR longer than 25 µs, the limits Microsoft recommends. Moving those to another core may not help.
- Interrupts: the suggested layout can now be ordered by a measurement. **Measure cores** in its window runs two rounds of about 12 seconds: the interrupt time of drivers that cannot be moved, and how late a timer wakes each core. The rules stay the same (never CPU 0 or the game's cores, P-cores on hybrids, the right cache group): the measurement only orders the cores they leave, and the numbers of each core are shown. If the rounds disagree, the order is the estimated one and says so. A device already on an equally good core is no longer moved.
- Interrupts: the percentages against the reference now show how the value changed: less driver work is "−" in green, more is "+" in red. Before, the signs were the other way round: a decrease was a green "+".
- Interrupts: a driver trace that lost events is now reported as failed instead of showing numbers that are too low.
- Interrupts: **Apply again** now writes back the exact values you had chosen: interrupt core, MSI and RSS. Before, it applied the suggested layout to the interrupt cores only, so MSI and RSS stayed reset and a core picked by hand could change. It also notices values replaced by another program, says which settings no longer fit this PC, and keeps the first original values for Restore.
- Modern Standby PCs: the Power Plans page now offers the Windows **power mode** (best power efficiency, balanced, best performance), and a rule can set one for its program. The mode is put back when no rule asks for it any more. Windows keeps one mode for AC and one for battery: only the one in use is changed (#198).
- If Windows keeps another plan after a switch, ThreadPilot now reports the switch as failed instead of as done (#198).
- Processes: choosing an order in **Sort by** now works after a column header was clicked. The header sort stayed in place and the choice did nothing (#244).
- When the anti-stutter power plan cannot be created, the message now includes the reason Windows gave (the rejected setting), in the app and in `tp`.
- Keyboard focus now stays inside the startup notices and the unsaved-settings dialog: Tab used to move to the controls behind them (#222).
- When Windows denies WMI events (usual without administrator rights), ThreadPilot tries them again after 10 seconds, then 30 seconds, 1 minute and 5 minutes. Before, it tried every 10 seconds and applied every saved rule again each time, filling Activity.
- Without WMI events, programs are looked for at the interval chosen in Settings. Before, the wait could grow to a minute while no program opened or closed.
- Turning off only the WMI events while polling is allowed now starts polling at once. Before, programs could go unnoticed until a restart.
- Settings, core masks and rules that cannot be read are copied aside before anything is written over them, and only once for each version of the file. A file held by another program is left alone. Uninstall removes those copies too.
- Saving settings, rules and the Game Boost journal now waits out a file held for a moment by another program, such as an antivirus scan, instead of failing at once.
- Rules and core masks can have a color (preset swatches or HEX, off by default). Processes they match show it in the Processes list, with a dot and a bold name while the rule is enabled and a ring while it is disabled. Also `tp rule add|edit --color` and `tp mask create|edit --color` (#307, [details](cpu-assignment.md#color-tags)).
- Rules: an optional, per-rule **CPU load condition**. The rule's CPU priority is applied only after the program has used at least a set share of all processors for a set time, and the previous priority comes back when the load stays lower for as long, when the rule changes or when ThreadPilot closes. One change per running instance; preview mode (the default) only records when it would act. Also `tp rule add|edit --cpu-above --cpu-seconds --cpu-preview` (#227, [details](cli.md#cpu-load-condition)).
- Game Boost can give the game network priority (off by default): a temporary Windows QoS policy marks the connections the game opens with DSCP 46 and is removed when the session ends, when ThreadPilot closes, after a crash and at uninstall. It only matters if your router or network honours DSCP; no latency gain has been measured. Also `tp settings set gameBoostNetworkPriority true` ([details](cpu-assignment.md#network-priority-optional), #199).
- Rules: an optional, per-rule **Let Windows apply the priority when ThreadPilot is closed** (IFEO `PerfOptions`; CPU priority and I/O priority up to Normal). Off by default. It applies to every program with that file name, never to protected or Windows executables, and is removed with the rule, the option or ThreadPilot. Also `tp rule add|edit --windows-priority` (#159, [details](TROUBLESHOOTING.md#priorities-applied-by-windows)).
- The per-process registry priority toggle follows the same rules as rule priorities applied by Windows: it never overwrites or deletes a value ThreadPilot did not set (turning it off restores what was there instead of deleting), leaves a value a saved rule manages, and refuses protected or Windows executables. No screen currently offers this toggle, so this changes nothing you can click today.
- Warnings and errors from all parts of ThreadPilot are now written to ThreadPilot.log, so the log attached to a bug report shows what failed.
- On a PC without a `Logs` folder yet, ThreadPilot no longer reports an error when the folder is read before the first log is written, and early errors are no longer lost.
- A power plan bound to a program is applied again when something else changed the plan in the meantime.
- Prevent Core Parking, C-States and USB Selective Suspend now also change the battery value on a PC with a battery. Before, they wrote only the plugged-in value, and both the page and `tp` showed the switch as applied on battery too. When the two values differ, the card and `tp tweak` say which one is on. C-States off on battery raises heat and drains it faster: the card says so.
- Turning Prevent Core Parking off no longer lowers a value that already lets Windows park cores and that ThreadPilot did not change.
- The power plan switches on the Tweaks page are read again when the power plan changes and each time the page is opened.
- Power plan names are read from Windows instead of the `powercfg` text: names with characters outside the console code page are no longer garbled, and `tp powerplan set` finds a manufacturer plan whose name ends with an invisible character.
- `tp process set --dry-run` says when a process is protected and the change would be refused, and a priority Windows does not let ThreadPilot read is left empty instead of shown as `0`.
- Changing the language also updates the texts that stayed in the old one until a restart: table headers, the administrator status, the count of selected cores, the reserved CPU Sets and update lines. CPU priorities in the tables and the background recording status are now translated.
- `tp` tables no longer cut names and IDs in the middle in an 80-column window.
- Deleting a power plan in ThreadPilot also removes what was recorded about it for uninstall.
- Uninstall also removes an Anti-stutter plan that was used on a laptop whose platform driver changes processor settings of the plan in use. Before, those changes looked like yours and the plan stayed. A plan you changed is still kept. Create the plan again once to update its record.
- Creating an Anti-stutter plan again while it is the active plan now applies the new values at once.
- Removed the **Prevent Duplicate Power Plan Changes** option: a plan that is already active was skipped with either setting, so it changed nothing. Existing configuration files keep working.
- Anti-stutter plans now also hold the P-cores of Intel CPUs with two core types at 100 %: create the plan again to update it (#217).
- On Intel CPUs with three core types (P, E and LP E-cores) the Anti-stutter plans also write the P-core settings of Windows (efficiency class 2). Not tried on such a CPU yet: please report (#217).
- Anti-stutter plans are now complete: they also turn off the plan's power saving (USB, PCI Express, disks, wireless, screen, sleep and hibernate), set the energy performance preference to performance and the cooling policy to active on every CPU. Settings a PC does not have are skipped. Create the plan again to update it ([details](anti-stutter.md)).
- Power plans page: **Turn off device power saving** stops Windows from switching off USB, network and other devices, and **Restore device power saving** puts back exactly what was changed. It is separate from the plans and applies until restored.
- Power plans page: an info button explains what the Anti-stutter plan does, what not to expect and when to try it.
- Power plans page: the result of an action, such as why nothing changed, is now shown under the title.
- A guided capture now looks at every stutter (a frame at least twice the typical one and 4 ms slower) and says what it coincides with: a process that had the CPU while the game waited for it, or a driver interrupt on the game's CPU. When neither did, it says whether the game was running or waiting and that the cause was not found. Coinciding is not proof of cause.
- Guided capture also accepts PresentMon 2.6.1, the version winget installs.
- Two optional global shortcuts apply the CPU mask chosen in Settings to the game or app in front, and clear it, without leaving it (Ctrl+Shift+F9 and F10, off by default). A sound and a Windows notification confirm the result; protected processes are left alone.
- Tweaks: **Accessibility shortcut popups** turns off the Sticky, Toggle and Filter keys shortcuts, so their popups do not interrupt a game. Features you use are not changed, and turning the switch back on restores the previous values.
- Removed four shortcut actions that did nothing and could not be chosen in Settings.
- Power plans page: **Anti-stutter** plan and a **C-States off** variant, made from a copy of the active plan, not activated, to bind to one game. Average FPS can be slightly lower; C-States off also raises idle temperature and power. Also `tp powerplan anti-stutter` (#217, [details](anti-stutter.md)).
- The sidebar now lists Tweaks and Interrupts after Rules, with Diagnostics and Activity last.
- Diagnostics no longer shows a half-filled page on the first visit: only the loading indicator is visible until everything is ready.
- Diagnostics links to [SCSKiller](https://github.com/BlueHeisenberg/SCSKiller), a separate app for shader compilation stutter.
- Small windows and high display scaling: the Interrupts, Diagnostics and Activity pages rearrange their cards instead of cutting texts, and the menu shrinks to icons until the window is wide again.
- Installer and portable executable are unsigned. [Full release notes](releases/v1.13.0.md).

## v1.12.0 - One rule for all games, contention ranking and 20 languages

- The CPU core and thread summary under the sidebar is no longer missing when ThreadPilot started in the tray.
- A Windows color or theme change (including turning High Contrast on and off) no longer replaces the light or dark theme chosen in Settings.
- A saved CPU affinity is checked once more after a process starts (90 seconds by default) and restored if the process changed it, as some games do while loading. On by default, also for existing rules; each rule can turn it off or change the delay (#257).
- ThreadPilot closes again when Windows or an installer asks it to (sign out, shutdown, update): the window went away but the process stayed running, so Setup could not update it.
- A guided capture now ranks the processes that made the game wait for the CPU, in milliseconds, and can move one to Game Boost's background apps with a click.
- A guided capture during which the PC went to sleep is now discarded with a message, instead of being saved with one huge frame.
- While the screen is off, an open window stops refreshing. Process monitoring, rules and Game Boost keep running.
- 13 new interface languages (20 in total): Vietnamese, Traditional Chinese, Hebrew, Korean, Japanese, Polish, Brazilian Portuguese, Turkish, Arabic, Indonesian, Persian, Hungarian and Ukrainian.
- Hebrew, Arabic and Persian use a right-to-left layout; paths, commands and graphs stay left to right.
- The Windows display language now selects the matching interface language, including Traditional or Simplified Chinese.
- Messages that were only in English are now translated in every language.
- Installed version: with Start with Windows on, opening ThreadPilot no longer shows a UAC prompt. If the launch task does not work, the normal prompt appears. The portable and Store versions still ask at every start.
- Security: with Start with Windows on, the scheduled tasks of versions up to 1.11.0 let a program of the same user gain administrator rights. The tasks now start ThreadPilot with a clean environment, only administrators can change them, and each user has their own. Setup replaces the old ones; turn Start with Windows off before going back to an older version.
- Opening ThreadPilot while it is running brings its window to the front, also from the tray, instead of showing a message.
- Setup opens ThreadPilot at the end without a second UAC prompt.
- Interrupts page: an optional view under the core load shows, per CPU, the devices configured on it next to the measured interrupt load (read-only).
- Intel hybrid CPUs: the built-in P-Cores mask selected the E-cores and the E-Cores mask was missing. Both are now correct, and a saved wrong P-Cores mask is repaired. Rules saved from that mask keep their old cores: save them again.
- Core Ultra CPUs with LP E-cores: the Interrupts page suggests a layout again, and the game diagnostic report shows the cores without L3. Tested on a Core Ultra 7 258V ([details](validation/core-ultra-7-258v.md)).
- Interrupts page: the suggested layout uses the cores Windows favours (CPPC2 / Turbo Boost Max ranking) last, and the RSS suggestion avoids them and the graphics, USB and audio cores. When the ranking is missing or equal, the layout is the same as before.
- Interrupts page: the suggested layout puts a USB controller that carries the default playback or recording device, and no mouse or keyboard, on the audio core instead of the USB core, and the preview says why. A headset's media keys do not count as a keyboard. If Windows does not report enough to be sure, the controller stays on the USB core.
- Interrupts page: the suggested layout preview shows device names in full, so two USB controllers with the same name can be told apart.
- Interrupts page: each device shows the interrupt types its hardware supports (line-based, MSI, MSI-X) and the maximum number of messages. MSI can no longer be turned on when the hardware does not support it, or when something other than ThreadPilot, usually the driver package, turned it off.
- Interrupts page: MSI can no longer be turned off on devices whose hardware has only MSI or MSI-X, because they would have no other interrupt type to use. Restore still puts back the original value.
- GPU MSI Mode now checks the hardware too. It does not turn MSI on for a GPU without MSI support, or off for a GPU that has only MSI, and it skips GPUs that are disabled or not working. It can still turn MSI on when the driver left it off. When nothing can be switched, the card says why.
- Prevent Core Parking now also works, and shows its real state, while the Windows power mode is Best performance or Best power efficiency. Before, the switch could show On while Windows kept parking cores.
- Guided captures also note, once per second, which other processes used the most CPU. The comparison shows the busiest ones and, when one rose during the seconds with slow frames, names it as the probable cause. Process names only, saved next to the capture; nothing is recorded outside a capture.
- Started straight to the tray (start with Windows), ThreadPilot now releases its memory and enters low-impact mode, as it already did when the window was hidden later.
- CPU usage, total and per core, is now read from processor cycle counters: short bursts that the previous Windows counter missed or doubled are measured correctly.
- Game Boost releases the background apps when you stay in another window for 10 seconds, and moves them again when you return to the game. On by default; turn it off in Tweaks.
- Process list: new optional Network (download and upload) and Disk (current rate with a short history) columns, measured only while the list is on screen.
- The app icon stays sharp on the desktop and in the tray.
- Processes page: app icons, full-width list, groups with one Apply, a rule flow, tray apps in "Active apps only", sorting and layout fixes. CPU Masks: correct counts and physical core labels.
- One saved rule for every recognized game, and a Status column with the last result of each saved rule.
- Tweaks show whether each one matches the suggested state, with Apply suggested and Undo apply.
- Guided captures save their context (settings and hardware) and can be compared A/B.
- The sidebar shows the CPU, and pages show live summaries; page headers are shorter.
- Diagnostics no longer freezes on first open and shows local times; accent buttons are readable.
- Processes and Rules work with the keyboard and a screen reader.
- Fixes to uninstall, power plan import, tool timeouts and the Interrupts page (disable, rollback and MSI type handling).
- Installer and portable executable are unsigned. [Full release notes](releases/v1.12.0.md).

## v1.11.0 - Interrupts and latency page

- New Interrupts page: measure on demand which core carries driver work (interrupts and DPCs, per driver like LatencyMon), compare against a reference, and move device interrupts away from it with a suggested layout, per-device core, MSI, enable/disable and RSS.
- Every value written can be restored per device or all at once; Restore all and uninstall enable again the devices ThreadPilot disabled.
- `tp latency` shows the per-CPU driver load from the command line.
- Installer and portable executable are unsigned. [Full release notes](releases/v1.11.0.md).
## v1.10.0 - Command line client (tp) and start with Windows by default

- New `tp` command line client: every window action, live views (`tp top`, `tp dashboard`, `tp log tail -f`) and JSON output, over a local pipe ([docs/cli.md](cli.md)).
- New installs start with Windows in the tray; opening ThreadPilot yourself always shows the window; the installer offers to open it.
- Settings, Start with Windows, Game Boost and Diagnostics fixes; themed dialogs everywhere.
- Installer and portable executable are unsigned. [Full release notes](releases/v1.10.0.md).
## v1.9.4 - Hardware-accelerated GPU scheduling switch

- Hardware-accelerated GPU scheduling is a switch that ThreadPilot tracks and restores, with a "Restart required" note (#171). The Store build keeps the link to Windows Settings.
- Updated test and release workflow dependencies.
- Installer and portable executable are unsigned. [Full release notes](releases/v1.9.4.md).
## v1.9.3 - Direct windowed-games switch and Game Boost fixes

- Optimizations for windowed games is a switch that ThreadPilot tracks and restores (#164). The Store build keeps the link to Windows Settings.
- The HAGS card shows only when a graphics driver supports HAGS (#171).
- Fixed Game Boost races at session start, stop and shutdown (#160).
- Documented the installer location and how to update the portable build (#166).
- Installer and portable executable are unsigned. [Full release notes](releases/v1.9.3.md).
## v1.9.2 - Game Boost diagnostics and Intel APO mode

v1.9.0 and v1.9.1 were tagged but never published; v1.9.2 replaces them.

- Added a game diagnostic report and guided PresentMon 2.6.0 capture comparison, validated with Cyberpunk 2077. The comparison window is localized in 7 languages. Ctrl+Alt+F9 starts the capture segment without leaving a fullscreen game. Results show in an A/B table with a smoothness score.
- Fixed Ctrl+Shift+M and Ctrl+Shift+H shortcuts that only showed a notification.
- ThreadPilot returns its working memory to Windows while in the tray.
- Added Intel APO mode for Game Boost: listed games keep every core, exclusions still win.
- App dialogs follow the app theme and language.
- Installer and portable executable are unsigned. [Full release notes](releases/v1.9.2.md).

## v1.8.0 - Game Boost, tray and uninstall improvements

- Validated Game Boost CPU placement and restoration on an Intel Core i9-12900K. Improved game detection, including Arma Reforger, and recorded session decisions in Activity and the diagnostic log.
- Added read-only CPU Set diagnostics for individual threads alongside the process default. Fixed Windows Game Mode status and reduced work during process-list refresh.
- Redesigned the Windows 11 tray menu and added a configurable shortcut and a persistent entry for detected updates.
- Added uninstall options for app data and tracked Windows changes. Existing user exports are preserved.
- Installer and portable executable are unsigned. [Full release notes](releases/v1.8.0.md).

## v1.7.11 - Start with Windows is opt-in

- Start with Windows is off for new installs; saved settings keep their value. A one-time notice offers to turn it on or open Settings (all seven languages).
- The sign-in task and the UAC-free launch task are created only while Start with Windows is on; turning it off removes both.
- At startup the sign-in task is re-registered when it points at an older install folder (Store updates change the package path).
- First Microsoft Store (MSIX) build. Its sign-in task is not elevated and starts the app through package activation (UAC prompt at sign-in); it has no UAC-free launch task.

## v1.7.9 - Saved rules recover after sleep

- Recreate process monitoring after sleep/hibernation resume and session unlock, then rescan running processes and apply saved rules.
- Recover stopped or silent WMI subscriptions automatically, with polling fallback and independent WMI retries when enabled.
- Use the same monitoring startup path for app startup and manual Start; record monitoring recovery in diagnostics.
- Retry path-based rule matching when a newly started process's executable path is temporarily unavailable.

## v1.7.8 - Game Boost, security hardening and a much lighter app

- Stable release with everything from v1.7.8-beta.1 and v1.7.8-beta.2.
- Game Boost (off by default): game/background CPU Sets, high QoS for the game, EcoQoS for listed background apps in Isolation, dynamic release under heavy load, a minimal-rights game handle and restoration on exit.
- Security and performance audit: window-open CPU ~25–30% → ~2.3% of a core, near-zero in the tray; elevated tasks only for Program Files installs, no native DLLs extracted to %TEMP%, updates require a trusted SHA256SUMS.txt.
- Installer always installs in Program Files and moves old installs without deleting settings; portable copies can install themselves for autostart.
- Game Boost is not yet validated on real dual-CCD Ryzen/X3D and Intel hybrid CPUs. No FPS improvement is claimed.
- [Full release notes](releases/v1.7.8.md).

## v1.7.8-beta.1 - Experimental Game Boost preview

- Includes stable v1.7.7 plus all local Game Boost work: game/background CPU Sets, optional priority, rule precedence, restoration, crash journal and Activity diagnostics.
- Correct Intel P/E classification and use real AMD L3/CCD groups, including 6+6 layouts; full-path background entries now match.
- Real dual-CCD Ryzen/X3D and supported Intel hybrid validation, gaming benchmarks and protected-game/anti-cheat tests remain pending. No FPS improvement is claimed.
- Pre-release only: v1.7.7 remains stable/latest; no beta publication to winget/Chocolatey.
- [Test procedure, limits and issue-reporting checklist](releases/v1.7.8-beta.1.md).

## v1.7.7 - Stable efficiency mode, rules reliability and UI refresh

- Three-state EcoQoS for running processes and saved rules, independent of CPU priority; hardware-verified in issue #66.
- Persistent-rule backups, validated imports with rollback, deterministic rule precedence and conflict reporting.
- Clearer process/rule editors, priority undo, non-blocking automation pause, Windows 11 settings rows and remembered layout.
- Updated localization and narrow-window/scaling fixes.
- CI/release native tests run on Server 2025; Server 2022 build 20348 rejects EcoQoS read-back with error 87.
- **No experimental Game Boost or its additional topology changes in this stable release.** Those are reserved for v1.7.8-beta.1.
- [Full release notes](releases/v1.7.7.md).

## v1.7.6 - Localized power plans and version-proof process rules

### Fixed

- Power plan discovery and active-plan detection no longer depend on the English `Power Scheme GUID` label, so localized Windows installations now populate the Power Plans page correctly.
- Localized parsing preserves active markers and display names containing parentheses.

### Added

- Executable-path rules now support case-insensitive `*` and `?` wildcards for versioned application directories such as WindowsApps packages.
- Wildcard matching applies to persistent process rules and power plan associations, normalizes path separators, and preserves exact-path behavior for existing rules.

### Validation

- 758 automated tests pass in Release configuration.
- CI DevSecOps and CodeQL pass for both included contributions.

## v1.7.5 - Trustworthy system tweak controls

### Fixed

- System tweak switches refresh their displayed state after every write attempt, so a failed or unconfirmed write no longer leaves the switch visually changed.
- The Core Parking control is now named **Prevent Core Parking**, with a description that explains its active power-plan and plugged-in scope.
- The renamed control and description are localized across all supported languages.

### Validation

- Issue #60 was verified on Windows 11 with the switch off at AC `CPMINCORES` 0% and on at 100% (`0x64`).
- 751 automated tests pass in Release configuration.

## v1.7.4 - Masks that follow the CPU, rules you can finish editing

### Fixed

- Custom CPU masks are resized when the logical-processor count changes instead of being left describing a machine that no longer exists. Growing a mask leaves the new CPUs unselected; shrinking one keeps the selected CPUs that still exist.
- A mask is deliberately **not** resized when the result would select no CPU at all, or when a power plan association is using it - a silent resize there would change what that automation does. Those masks are named in the Masks tab for manual review.
- Custom masks built on a different CPU with the same thread count are now detected by comparing the topology signature stored with the mask's selection, a case the logical-processor count alone cannot see.
- Saved rules are checked against the CPU they are running on. A rule whose cores came from a different chip is named in the **Saved process rules** tab instead of failing at apply time with a message about the process having exited.

### Removed

- `ReviewRequired`, a flag persisted in mask and preset metadata, written in three places and read in none. A stored "needs review" bit answers at save time a question that can only be answered at load time, against whatever CPU is present then; the check is now made live where it is shown.
- `CpuPresetGenerator`, `ICpuPresetGenerator`, `CpuPresetGenerationOptions` and `CpuPreset` - around 700 lines, including tests, that were registered in dependency injection and never resolved by anything.

### Added

- The cores a saved rule pins to can be set from the **Saved process rules** editor, using any saved CPU mask. Previously they could only be changed from the Process tab, which requires the process to be running - so a rule for an application that was not currently open could not be fully edited.
- The saved-rules editor shows the rule's current cores as readable ranges.

### Validation

- 758 automated tests pass.
- Windows 11 UI verification covered the saved-rules editor populating from a real rule, the mask picker listing the available masks, and the core ranges shown for an existing rule.

## v1.7.3 - Rule integrity and verifiable CPU assignment

### Fixed

- Saved rules created before v1.7.3 now receive the same one-time CPU assignment migration as profiles: rules that still use `ThreadPilot automatic` with a topology-aware CPU selection move to `Affinity Mask`. Deliberate assignment modes, legacy affinity masks, and rules without a CPU selection are left unchanged.
- Updating a rule through **Apply CPU Assignment and Save as Rule** preserves its memory priority, I/O priority, identity, creation time, and other settings instead of silently replacing the full rule with affinity-only data.
- CPU Sets and Ideal Processor assignments are read back from Windows and shown in the Advanced Affinity Picker. Explicit process CPU Sets are detected even when the global default or saved rule says `Affinity Mask`, so changing process selection or restarting ThreadPilot no longer makes a successful soft assignment appear to have disappeared.
- Successful CPU assignment messages remain visible in the process status instead of being cleared immediately after the operation.
- The Process Management polling interval now controls the actual process-list refresh timer and updates it when settings are saved.
- Changing **Start minimized** now refreshes the existing Windows autostart task, preventing a stale `--start-minimized` argument from overriding the new setting.
- Built-in CPU masks are regenerated when the detected logical-processor count changes. User-created masks are preserved.

### Added

- **Reset process changes on exit** is now exposed in Settings and localized in all seven supported languages. The existing safe default remains enabled, but users can now choose whether closing ThreadPilot restores applied CPU masks and priorities.
- A saved rule can now be removed from the selected process's **Rules** context submenu, with immediate status and summary feedback.

### Validation

- 739 automated tests pass in Release configuration.
- Elevated Windows 11 UI smoke testing covered startup, navigation, settings save and restore, polling persistence, process refresh, CPU Sets, Ideal Processor, rule creation and deletion, status feedback, and CPU Sets read-back after a full ThreadPilot restart.
- Test-created processes, rules, settings, and UI automation files were removed after verification.

## v1.7.2 - CPU assignment mode migration

### Fixed

- Upgrading now actually moves you off `ThreadPilot automatic`. v1.7.1 changed the shipped default to `Affinity Mask`, but a persisted setting always wins over a new default, so everyone upgrading kept the mode that made the affinity feature look like it did nothing. A one-time migration moves a stored `Automatic` to `Affinity Mask`.

### Added

- A one-time notice, in the app's own style and in the selected language, tells you that your CPU assignment mode was changed and why, with a shortcut to Settings if you want it back. It is shown only to profiles the migration actually moved, and only until you acknowledge it.

### Notes

- The migration runs once per profile and is recorded, so choosing `ThreadPilot automatic` again afterwards is respected and never overridden.
- Fresh installations are unaffected: they already ship with `Affinity Mask` and see no notice.

## v1.7.1 - CPU affinity apply fixes

### Fixed

- Applying a saved rule or a Rules-tab core mask now changes the CPU affinity Windows actually enforces. `SetProcessorAffinity` substituted a CPU Sets hint for the hard affinity write, so the caller's read-back never matched and every apply reported a verification failure while the affinity was left untouched.
- The default CPU assignment mode is now `Affinity Mask`. The previous `ThreadPilot automatic` default applied only CPU Sets, a soft scheduling preference that leaves the affinity mask in Task Manager unchanged, and reported it as "Affinity applied successfully".
- A CPU Sets result no longer claims an affinity was applied. It states that the assignment is a soft preference and that the Task Manager affinity mask is unchanged.
- "Save Current Settings as Rule" no longer saves a rule pinned to every CPU. It captured the core selection only while edits were staged, otherwise falling back to a process affinity that the soft modes never changed.
- `Automatic` mode no longer installs CPU Sets that a pre-existing hard affinity prevents Windows from honouring. It applies the hard affinity instead, which can actually replace the restriction.
- Saved rules resolve CPU Sets from the current topology instead of trusting the CPU Set IDs stored when the rule was created. A stale rule now reports an invalid topology rather than silently pinning the wrong CPUs.
- Affinity masks that include CPU 63 are no longer discarded. They are negative as signed 64-bit values and were rejected by magnitude comparisons.

### Changed

- The CPU assignment mode picker and the Apply CPU Assignment button are now on screen. They were added to a side panel that has been collapsed since v1.2.0, so neither had ever been reachable; the only way to apply affinity was the process context menu. Both now live in the Advanced Affinity Picker, which starts expanded.
- The per-CPU cells in the Advanced Affinity Picker are read-only chips rather than checkboxes, with a hint explaining that a selection is staged through the pending core mask. They were never clickable; they only looked it.
- System tweak toggles are larger and state ON or OFF inside the track, replacing the unlabelled 40x20 switch.
- Saving a rule from the process context menu explains that the rule is re-applied automatically on process start and is separate from the Rules tab.
- Removed the collapsed legacy side panel, an unreachable Process tab command, and an unused XML namespace.

### Localization

- Fixed "core mask" mistranslations in the Italian, Spanish, French and Russian locales, and German phrasing for the Rules tab and power plans.

## v1.7.0 - Gaming and device tuning

### Added

- Added Game Mode, USB selective suspend, pointer precision, Ethernet power saving, interrupt moderation, and supported GPU MSI Mode controls.
- Added guided links for Memory Integrity, hardware-accelerated GPU scheduling, and windowed-game optimizations so Windows retains control over security-sensitive settings.
- Added per-process I/O priority and persistent-rule support for memory priority, I/O priority, and preventing system sleep while a process is running.
- Added device-driver registry backups before supported Ethernet or GPU properties are changed.

### Changed

- Replaced the previous process idle-server action with a real Windows power request that is released automatically when the process exits or ThreadPilot closes.
- Game Mode is now an explicit system tweak and is no longer changed implicitly when affinity is applied.
- Removed unverified third-party `.pow` files from the repository and release packages while preserving local imports and previously installed Windows plans.
- Added user-initiated Discord links for community power plans and support, plus a direct GitHub Issues link.

### Safety and compatibility

- ThreadPilot changes only driver properties already exposed by the installed Ethernet or display driver; it does not create unsupported properties.
- Device-level tweaks require administrator privileges. Driver and firmware behavior varies, and some changes require a restart.
- Disabling Memory Integrity is intentionally left to the user in Windows Security because it reduces system protection.

## v1.6.0 - CPU assignment strategies

### Added

- Added four explicit CPU assignment modes: ThreadPilot automatic, Affinity Mask, Ideal Processor, and CPU Sets.
- Added a persistent global default and per-rule overrides. ThreadPilot automatic is the default and preserves the established CPU Sets with safe affinity fallback behavior.
- Added topology-aware, per-thread affinity for multi-group selections and processors above CPU 63.
- Added deterministic round-robin Ideal Processor assignment with per-thread verification.
- Added read-only visibility for reserved CPU Sets and availability checks scoped to the target process.
- Added localized mode descriptions and guidance in English, Italian, French, German, Spanish, Russian, and Simplified Chinese.

### Changed

- Process actions, notifications, and audit entries now report the requested and effective CPU assignment strategy.
- Explicit CPU Sets and Ideal Processor modes never use a hidden affinity fallback.
- Existing rules remain in ThreadPilot automatic mode and retain their historical behavior without rewriting stored data.

### Fixed

- Corrected the native `GetProcessDefaultCpuSets` call contract, preventing invalid memory access while verifying process CPU Sets.
- Thread enumeration now handles threads that exit during assignment without reporting a false success.

### Safety and compatibility

- ThreadPilot does not write the global Windows `ReservedCpuSets` registry configuration.
- Existing restrictive affinity is not broadened automatically when selecting a soft strategy; restarting the target process may be required.
- Ideal Processor and multi-group Affinity cover newly created threads through the existing automation monitor. With monitoring disabled, only threads present at apply time are affected.

### Validation

- 689 automated tests passed in both Debug and Release configurations.
- All four strategies passed hardware smoke tests on a Windows 11 Hyper-V guest with four logical processors.
- Multi-group and processor indexes above 63 are covered by synthetic topology tests pending access to suitable hardware.

## v1.5.3 - Reliability, lifecycle and threading hardening

### Fixed

- Saved process rules are no longer lost when the rules file cannot be read. A transient lock from antivirus, backup or a sync client used to pin an empty rule set for the rest of the session, so the next save overwrote every saved rule. A file that cannot be parsed is now preserved alongside the original for recovery.
- Pending edits in Settings are no longer discarded when something writes settings in the background, such as the startup update check recording its last-check time.
- Do Not Disturb now suppresses notifications during the configured quiet hours. The overnight comparison was inverted, so the default 22:00-08:00 window never suppressed anything while a daytime window suppressed everything. Turning Do Not Disturb on explicitly now takes effect regardless of the schedule, and the timed window raises its change notification when it expires.
- Default keyboard shortcuts are applied on a fresh installation. The fallback only ran when the stored shortcut list was null, which never happens, so no global hotkeys were registered.
- Closing the main window can no longer leave the window permanently unclosable when saving settings fails during shutdown.
- The last few seconds of diagnostics before exit are no longer lost. Application shutdown now releases the service container, which is what flushes buffered log entries and stops the WMI watchers and native performance counters.
- Stopping process monitoring during shutdown now actually stops it; disposal previously short-circuited itself and left the WMI watchers and the polling timer running.
- The tray Power Plans submenu now shows the active plan after a plan change instead of keeping the checkmark on whichever plan was active at startup.
- Per-core CPU readings work on systems with more than 64 logical processors by using the group-aware performance counter category, and a single unavailable core instance no longer clears the whole per-core view.
- Autostart no longer removes the existing startup entry before confirming the replacement was created, and updating autostart settings no longer disables it first.
- Notification delivery failures now retry as intended instead of being dropped.

### Changed

- Tray menu, tray tooltip and monitoring-status updates are marshalled to the UI thread. These are Windows Forms controls that were previously mutated from WMI and timer threads.
- Throttling, notification history, performance history and CPU counter state are guarded against concurrent access.
- View models owned by the main window are released on close, including the power plan refresh timer and subscriptions to long-lived services.
- Debug-logging state is cached instead of deep-cloning the settings model on every structured log call.
- A failed CPU Set topology probe is retried after a short delay instead of disabling CPU Sets for the rest of the session.

### Safety

- No change to the elevation model, the administrator-required manifest, the protected-process denylist, the Realtime priority block or the High priority warning.
- No change to how affinity, priority or memory priority are applied; the affinity apply pipeline and its fallback order are untouched.
- Power plan behaviour is unchanged. The tray now listens to the existing power-plan-changed notification rather than polling, so no additional `powercfg` calls are introduced.

### Notes

- Windows Management Instrumentation recovery still depends on fallback polling being enabled, which remains the default.

## v1.5.2 - Process monitoring configuration

### Fixed

- Consolidated process-monitoring configuration so application settings are the single runtime source for WMI, fallback polling, and fallback interval behavior.
- Removed ineffective duplicate WMI, fallback polling, and polling interval settings from Rules & Automation.
- Existing configuration JSON files remain compatible when they contain the removed legacy fields.

## v1.5.1 - Persistent automation monitoring preference

### Fixed

- Stopping Automation Monitoring now remains in effect after restarting ThreadPilot.
- Added a clear in-app confirmation explaining which automatic process rules pause while monitoring is disabled.
- Process Management now shows that monitoring is disabled instead of refreshing the process list.


## v1.5.0 - Languages, Windows 11 polish, and one-click updates

### Added

- Added complete Italian, French, German, Spanish, and Russian localization.
- Added Windows language detection with safe English fallback.
- Added one-click in-app updates: ThreadPilot checks on every enabled startup, asks for consent, verifies and installs the update, then relaunches automatically.

### Changed

- System tweak state is detected at every startup and verified again after changes.
- Core Parking and C-State detection now use native Windows power APIs instead of localized command output.
- Updated tweak controls, dialogs, and selected states with more neutral Windows 11 styling.
- Removed the unsupported HPET performance toggle and corrected the MMCSS Games scheduling tweak.

### Fixed

- Saving from the unsaved-settings dialog now persists language and other pending settings correctly.
- In-app upgrades preserve the user's `%AppData%` settings and no longer require a manual installer download or app restart.

## v1.4.4 - Runtime efficiency

### Performance

- Reduced background idle CPU by approximately 80-100% in measured tray scenarios.
- Reduced CPU overhead during short-lived process churn by approximately 8%.
- Reduced hidden working-set memory by approximately 4-5% and peak handle usage by approximately 12-13%.
- Reduced external command launches during visible startup by approximately 85% (27 to 4 in the measured scenario).
- Deferred inactive views, reused process snapshots and static metadata, and removed redundant `powercfg` calls.
- Suspended hidden Log Viewer updates, made log flushing event-driven, and added bounded WMI recovery backoff.

### Fixed

- Persistent rules are cached without weakening process-start matching or CPU-priority verification and retry behavior.
- Process handles and PID-scoped runtime state are consistently cleaned up.

## v1.4.3 - Expanded bundled power-plan catalog

### Added

- Added 30 new bundled Windows power plans.
- Added structural, discovery, duplicate, packaging, and invalid-file tests for bundled power plans.

### Changed

- Updated four existing bundled power plans and removed one redundant duplicate asset.
- Fixed parsing of power-plan display names containing parentheses.
- Confirmed automatic inclusion in build, publish, installer, and portable ZIP output.

## v1.4.2 - Persistent CPU-priority rule verification and retry

### Fixed

- Persistent CPU-priority rules now verify the applied priority.
- ThreadPilot detects when a process resets its CPU priority shortly after startup.
- A single bounded retry is performed when a verified priority is reverted.
- Retry state is cleared when the process exits.
- Improved activity logging distinguishes initial apply, reversion, retry, verification, and final failure.
- Added attribution for internal CPU-priority writes.
- Fixed misleading success reporting when the requested priority did not remain applied.
- Fixes #32.

## v1.4.0 - Safe in-app updater

### Added

- Added safe in-app updater support.
- Added manual update checks from Settings.
- Added optional background update checks with a default 7-day interval.
- Added latest/current version display in Settings.
- Added update download and install flow with explicit user confirmation.
- Added updater documentation.

### Security

- Update metadata is fetched only from the official PrimeBuild-pc/ThreadPilot GitHub repository.
- Prereleases are excluded by default.
- Installer assets are selected from GitHub HTTPS release assets.
- SHA256 checksums are verified when SHA256SUMS.txt is available.
- Checksum mismatches are rejected.
- Authenticode signature verification is performed on a best-effort basis, rejecting explicitly invalid signatures.
- Installer launch uses ProcessStartInfo without shell command construction.
- Concurrent update attempts are prevented.

### User data preservation

- Updates preserve AppData, settings, profiles, CPU masks, rules, custom/imported power plans, and logs.
- Only updater temporary files are cleaned by the update flow.
- Full uninstall behavior remains separate.

### Changed

- Project version updated to 1.4.0.
- Installer, packaging, Chocolatey, and release metadata updated to v1.4.0.

### Verification

- Build passed.
- Automated tests passed.

## v1.3.1 - Localization and installer metadata hotfix

### Fixed

- Completed Simplified Chinese localization coverage for primary WPF views, dialogs, context menus, tooltips, tray menu text, status text, and user-facing service messages.
- Changed Inno Setup display metadata so installed apps list ThreadPilot as `ThreadPilot` while keeping `1.3.1` in version metadata.
- Added guarded cleanup for obsolete `ThreadPilot 0.1.0-beta` uninstall registry metadata only when it clearly matches the old ThreadPilot display name and Program Files install path.

### Changed

- Project, package, installer, Chocolatey, Sonar, and app manifest metadata updated to 1.3.1.
- Full uninstall removes ThreadPilot-owned AppData/settings for the uninstalling user account and removes ThreadPilot startup entries; normal install/update preserves user data.

### Safety

- No automatic in-app updating was added.
- No elevation, affinity, process control, power plan, or system tweak behavior was changed.

## v1.3.0 - Localization support

### Added

- Added localization infrastructure.
- Added English and Simplified Chinese resource dictionaries.
- Added language selector in Settings.
- Added localized notification support for selected user-facing messages.
- Added tests for localization fallback, language persistence, Settings language selection, and localized notifications.

### Changed

- English remains the default application language.
- Simplified Chinese is available as an optional display language.
- Project version updated to 1.3.0.

### Safety

- Unsupported or invalid language settings now fall back to English.
- Missing translation keys fall back safely to English or the key.
- No changes to elevation, system tweaks, affinity, or privileged operation behavior.

## v1.2.0 - CPU topology, persistent rules, and process control update

### Added

- CPU topology v2 support with `CpuSelection` for topology-aware affinity.
- Group-aware CPU Sets support and safer handling for processor groups and systems with more than 64 logical processors.
- Memory priority controls and persistent process rules.
- Apply at process start for saved rules while ThreadPilot is running.
- Process tab context menu actions, explicit Apply now, and Save as rule flows.
- Selected process summary panel for current affinity, priority, memory priority, and last operation status.
- Optional Diagnostics experience hidden by default.

### Changed

- README and release documentation now describe ThreadPilot as a process control center rather than a performance overlay.
- Default presets are gaming-oriented and topology-aware.
- Intel hybrid handling uses topology and `EfficiencyClass` instead of hardcoded SKU lists.
- AMD preset generation is CCD/L3-aware and avoids hardcoded SKU lists.
- Project version updated to 1.2.0.

### Fixed

- Startup binding crash caused by a display-only selected-process summary message binding to a read-only property with a TwoWay-capable target.
- CPU64 no longer aliases CPU0 in the new safe affinity paths.
- Persistent rule auto-apply cancellation is handled as shutdown/cancellation instead of logged as a warning.

### Safety

- CPU priority guardrails warn for High priority and block Realtime priority.
- Anti-cheat/protected-process failures use safe user messaging and ThreadPilot does not bypass protected processes.
- Persistent rules reuse the existing affinity, priority, memory-priority, and Realtime guardrail backend instead of duplicating apply logic.

### Notes / limitations

- Apply at process start is runtime-based and works only while ThreadPilot is running.
- No Windows Service, registry autorun, IFEO persistence, installer privilege workaround, tag, GitHub release, or generated release artifact is included in this update.
- Administrator rights can help normal access-denied cases but do not bypass protected-process or anti-cheat restrictions.

## [1.1.6] - 2026-05-16

### Added

- Windows 11 native visual refresh: neutral Fluent surfaces, refined card styles, and reduced visual weight across Rules, Logs, Performance, Settings, Tweaks, Process, Power Plans, and CPU Masks views.
- Sidebar navigation separator polish: horizontal separator lines softened for a cleaner Windows 11 Settings-like sidebar appearance.
- Start minimized default clarification: `StartMinimized` now explicitly defaults to `false` for predictable manual-launch visibility.

### Changed

- Project version updated to 1.1.6.

### Fixed

- Older settings JSON without `startMinimized` field no longer risks unexpected minimized startup.

## [1.1.3] - 2026-05-09

### Added

- Expanded core service test coverage to 104 tests.

### Changed

- Hardened background refresh behavior while ThreadPilot is minimized or hidden to tray.
- Improved process enumeration resilience for access-denied, protected, and rapidly terminating processes.
- Added a verified affinity apply flow so UI state reflects the OS-confirmed affinity after explicit apply.
- Added duplicate and debounce protection for process-driven power plan switching.
- Redesigned Process Management into a clearer two-pane layout with selected-process actions on the right.
- Clarified terminology between Automation Monitoring and Live Metrics.

### Fixed

- Prevented passive process read failures from emptying the process table.
- Preserved explicit-only affinity changes so process selection and mask selection do not apply affinity automatically.

## [1.1.1] - 2026-04-15

### Added

- Global unobserved task exception handler with structured diagnostics.
- Domain exception hierarchy and ErrorCode registry (`ThreadPilotException` and derived types).
- Retry policy unit tests covering transient and non-retriable behaviors.
- Release readiness documentation set:
  - Exception handling policy
  - Quality gates
  - Release runbook
  - Release notes template
  - Test plan v1.1.1
- GitHub release automation script (`build/create-github-release.ps1`).

### Changed

- System tray periodic status updates now use adaptive backoff after failures.
- Tray update path reduces UI-thread load by collecting metrics off-dispatcher and applying UI updates on dispatcher only.
- `.gitignore` expanded for AI/workspace temporary artifact cleanup.

### Security

- Improved persistence of unhandled exception metadata for post-mortem diagnostics.
