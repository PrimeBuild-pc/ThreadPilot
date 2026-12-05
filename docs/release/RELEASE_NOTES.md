# ThreadPilot v1.9.2

## Game Boost diagnostics

- **Inspect game settings** (Tweaks → Game Boost) builds an editable report: L3 groups and parked cores, the CPUs Game Boost would use, HAGS and dedicated VRAM per display, refresh rate, Game Mode, the AMD V-Cache optimizer driver and an Intel microcode hint.
- **Compare two captures** (Diagnostics) records 30-second segments with Intel PresentMon 2.6.0 and compares them: median, P99, spikes per minute and a peak-interval chart, side by side in a table with green and red differences and a 0–100 smoothness score. A rule is suggested only after three independent pairs with separated P99 ranges. Validated with Cyberpunk 2077: the capture waits up to 10 minutes for intros and loading, and leaves no PresentMon process or ETW session behind. Ctrl+Alt+F9 starts the segment without leaving a fullscreen game.
- The comparison window is available in all 7 languages. App dialogs now follow the app theme and language.

## Intel APO mode

- On CPUs that Intel lists for Application Optimization, Game Boost offers an Intel APO mode. Games you list for APO keep every core: Game Boost, rule affinity and process associations leave their CPU Sets and affinity to APO. Priority, power settings and the rest still apply. Other games get Automatic mode. Game Boost exclusions always win.
- Not yet tested on APO-capable hardware. If you have one, see [#149](https://github.com/PrimeBuild-pc/ThreadPilot/issues/149).

## Fixes

- The global shortcuts Ctrl+Shift+M and Ctrl+Shift+H only showed a notification. They now turn automation monitoring on or off and switch to the High Performance power plan (with a warning if this PC does not have it).
- Capture status and error messages follow the app language.
- The Diagnostics page uses one background color.
- When ThreadPilot goes to the tray it returns its working memory to Windows (about 300 MB to 35 MB in Task Manager); it reloads when the window opens.

PresentMon is not bundled: install Intel PresentMon 2.6.0 to use guided capture. ThreadPilot checks its SHA-256 hash before starting it with administrator rights.

The Windows installer and portable executable are unsigned in this release while code signing through SignPath is pending. SHA-256 checksums are provided with the downloads. [Code signing policy](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/CODE_SIGNING_POLICY.md)
