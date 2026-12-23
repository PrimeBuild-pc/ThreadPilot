# ThreadPilot v1.12.0

Thank you to **kajusnau** for the clear reports and ideas behind much of this release.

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

## CPU Masks

- The CPU count in the mask list and "x of y cores selected" now follow the mask you select or edit.
- Each CPU shows which physical core it belongs to, with the same labels as the Processes page, in even columns.

## Diagnostics and appearance

- Opening Diagnostics for the first time no longer freezes the app; it shows a loading indicator.
- Metric times are shown in local time instead of UTC.
- Text on the accent (blue) buttons is readable in light and dark themes.
- Page headers are shorter; long explanations moved to info icons.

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

## Known limits

- A rule shows only its last result. The status is not saved: it starts again each time ThreadPilot starts, and also after you edit the rule.
- The "Undo apply" list on the Tweaks page is kept only until ThreadPilot closes.
- If you change language while ThreadPilot is open, some texts and table headers stay in the previous language until you restart.
- Built-in mask names and log level filter values stay in English, and the installer is still in English only.
- The new translations have not been reviewed by native speakers.

## Thanks

Closed reports from kajusnau: [#237](https://github.com/PrimeBuild-pc/ThreadPilot/issues/237), [#238](https://github.com/PrimeBuild-pc/ThreadPilot/issues/238), [#239](https://github.com/PrimeBuild-pc/ThreadPilot/issues/239), [#240](https://github.com/PrimeBuild-pc/ThreadPilot/issues/240), [#241](https://github.com/PrimeBuild-pc/ThreadPilot/issues/241), [#242](https://github.com/PrimeBuild-pc/ThreadPilot/issues/242), [#243](https://github.com/PrimeBuild-pc/ThreadPilot/issues/243), [#245](https://github.com/PrimeBuild-pc/ThreadPilot/issues/245), [#246](https://github.com/PrimeBuild-pc/ThreadPilot/issues/246), [#247](https://github.com/PrimeBuild-pc/ThreadPilot/issues/247), [#248](https://github.com/PrimeBuild-pc/ThreadPilot/issues/248), [#249](https://github.com/PrimeBuild-pc/ThreadPilot/issues/249) and [#250](https://github.com/PrimeBuild-pc/ThreadPilot/issues/250).

The Windows installer and portable executable are unsigned in this release while code signing through SignPath is pending. SHA-256 checksums are provided with the downloads.

[Code signing policy](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/CODE_SIGNING_POLICY.md)
