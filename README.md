<div align="center">
  <img src="assets/icons/ico.ico" alt="ThreadPilot app icon" width="128">
  <h1>ThreadPilot ✈️</h1>
  <p><strong>Free, open-source CPU scheduling control for Windows 11: CPU Sets, priorities and saved rules, with no limits or nags.</strong><br>Built for the CPUs where scheduling matters: Intel hybrid and AMD X3D / multi-CCD.</p>
  <p>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest"><img src="assets/download.svg" alt="Download ThreadPilot for Windows (latest release)" width="300" height="60"></a><br>
    <sub><a href="https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest">Portable ZIP, release notes and SHA-256 checksums</a></sub>
  </p>
  <p>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/commits/main"><img alt="Last commit" src="https://img.shields.io/github/last-commit/PrimeBuild-pc/ThreadPilot?logo=git&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a&amp;logoColor=white"></a>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/stargazers"><img alt="GitHub stars" src="https://img.shields.io/github/stars/PrimeBuild-pc/ThreadPilot?logo=github&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a&amp;logoColor=white"></a>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/issues"><img alt="Open issues" src="https://img.shields.io/github/issues/PrimeBuild-pc/ThreadPilot?logo=github&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a&amp;logoColor=white"></a>
    <a href="https://discord.gg/FCKQz3yXA4"><img alt="Join the Prime Build Discord" src="https://img.shields.io/badge/dynamic/json?url=https%3A%2F%2Fdiscord.com%2Fapi%2Fv10%2Finvites%2FFCKQz3yXA4%3Fwith_counts%3Dtrue&amp;query=%24.approximate_presence_count&amp;suffix=%20online&amp;label=Discord&amp;logo=discord&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a&amp;logoColor=white"></a>
  </p>
  <p>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/actions/workflows/ci-devsecops.yml"><img alt="Build" src="https://img.shields.io/github/actions/workflow/status/PrimeBuild-pc/ThreadPilot/ci-devsecops.yml?branch=main&amp;logo=githubactions&amp;label=build&amp;style=flat-square&amp;labelColor=24292f&amp;logoColor=white"></a>
    <a href="https://app.codecov.io/gh/PrimeBuild-pc/ThreadPilot"><img alt="Coverage" src="https://img.shields.io/codecov/c/github/PrimeBuild-pc/ThreadPilot/main?logo=codecov&amp;style=flat-square&amp;labelColor=24292f&amp;logoColor=white"></a>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/PrimeBuild-pc/ThreadPilot?logo=github&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a&amp;logoColor=white"></a>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/releases"><img alt="Total downloads" src="https://img.shields.io/github/downloads/PrimeBuild-pc/ThreadPilot/total?logo=github&amp;label=downloads&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a&amp;logoColor=white"></a>
    <a href="https://github.com/microsoft/winget-pkgs/tree/master/manifests/p/PrimeBuild/ThreadPilot"><img alt="WinGet version" src="https://img.shields.io/winget/v/PrimeBuild.ThreadPilot?label=winget&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a"></a>
    <a href="https://community.chocolatey.org/packages/threadpilot"><img alt="Chocolatey version" src="https://img.shields.io/chocolatey/v/threadpilot?label=chocolatey&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a"></a>
  </p>
  <p>
    <img alt="Windows 11" src="https://img.shields.io/badge/Windows-11-0078D4?logo=windows&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a&amp;logoColor=white">
    <img alt=".NET 8" src="https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a&amp;logoColor=white">
    <a href="Locales/"><img alt="20 interface languages" src="https://img.shields.io/badge/UI%20languages-20-5B5FC7?logo=googletranslate&amp;style=flat-square&amp;labelColor=24292f&amp;color=57606a&amp;logoColor=white"></a>
    <a href="LICENSE"><img alt="AGPL v3 license" src="https://img.shields.io/badge/license-AGPLv3-2ea44f?style=flat-square&labelColor=24292f&color=57606a"></a>
  </p>
  <p><a href="#-install">Install</a> · <a href="#-features">Features</a> · <a href="#-how-it-compares">How it compares</a> · <a href="#-screenshots">Screenshots</a> · <a href="#-faq">FAQ</a> · <a href="#-build-from-source">Build</a> · <a href="#-support-the-project">Support</a></p>
  <p><strong>English</strong> · <a href="README.it.md">Italiano</a> · <a href="README.de.md">Deutsch</a> · <a href="README.es.md">Español</a> · <a href="README.pt-BR.md">Português (Brasil)</a></p>

</div>

<p align="center"><a href="assets/screenshots/overview-themes.png"><img src="assets/screenshots/overview-themes.png" alt="ThreadPilot v1.13.0: the Processes page in dark and light themes" width="900"></a></p>

<p align="center"><sub>ThreadPilot v1.13.0, real screenshot in dark and light themes. More in the <a href="#-screenshots">gallery</a>.</sub></p>

## What is ThreadPilot?

A Windows 11 process control center: CPU Sets and affinity, CPU/memory/I/O priority, efficiency mode, power plans, device interrupt placement and saved rules that apply when a process starts. It applies the controls you choose and shows the result; it is not a performance overlay.

## ⚖️ How it compares

ThreadPilot started as an open-source alternative to [Process Lasso](https://bitsum.com/), a mature tool with a much longer track record. Check each product's site for current features and pricing.

**Where ThreadPilot stands out**

- Free and open source (AGPL-3.0): no paid tier, limits or nag screens.
- Built for modern CPUs: CPU Sets from the real topology (Intel P/E-cores, AMD CCDs and L3 groups), processor groups and more than 64 CPUs.
- Measure, don't guess: record two runs with Intel PresentMon and compare FPS, 1% low and P99 before you keep a change.
- Every change is visible and reversible: Activity log, **Undo last change**, and Game Boost restores everything when the game closes.
- Light: in the tray, less than 0.1% of one core and up to 22 MB of working set on average (peaks up to 45 MB). No telemetry ([privacy](docs/PRIVACY.md)), 20 languages, updates through WinGet and Chocolatey.

**Different by design**

| Process Lasso | ThreadPilot | Why |
|---|---|---|
| ProBalance adjusts any busy process automatically | Changes only what you choose; Game Boost handles the game in the foreground | Nothing changes without showing up in Activity, and everything can be undone |
| Can run its engine as a separate background service | Runs in the tray; rules apply while it is running | No service with system privileges and no permanent registry changes: closing or uninstalling leaves nothing behind |
| Supports older Windows versions | Windows 11 only, with administrator rights | Relies on Windows 11 scheduling for hybrid CPUs and EcoQoS, and needs elevation to change other processes |

Releases are not code-signed yet: signing through SignPath Foundation is in progress.

## ✨ Features

- **Processes:** live list with filters; priority, memory and I/O priority, efficiency mode (EcoQoS) and core selection, with **Undo last change**. High priority warns, Realtime is blocked.
- **Processes to check** (off by default): marks a process with an icon and its reasons, such as a system name outside its folder or an unsigned file running from Temp. Checked on your PC only; it is not an antivirus and does not block anything.
- **CPU masks:** reusable core selections built from the real topology (Intel P/E-cores, AMD CCDs and L3 groups), also applied to the game in front with a global shortcut.
- **Rules:** save a process setup and apply it automatically when the process starts; switch power plans when chosen apps start or stop.
- **Anti-stutter power plans:** one click copies the active plan and keeps the processor at 100% with core parking off, for one game. See [docs/anti-stutter.md](docs/anti-stutter.md) for the trade-offs.
- **Game Boost** (off by default): keeps the game on the best cores, moves background apps away, and restores everything when the game closes. It can also [mark the game's traffic with DSCP](docs/cpu-assignment.md#network-priority-optional) for routers that honour it. Validated on an [Intel i9-12900K](docs/validation/intel-hybrid-12900k.md); dual-CCD Ryzen testing is [ongoing](https://github.com/PrimeBuild-pc/ThreadPilot/issues/133). An **Intel APO mode** leaves listed games to Intel Application Optimization (not yet tested on APO hardware, [#149](https://github.com/PrimeBuild-pc/ThreadPilot/issues/149)).
- **Interrupts and latency:** press **Measure** to see which core carries driver work (interrupts and DPCs, the "busy core" LatencyMon reports) and which driver causes it, then compare every later run with the first one. Move a device's interrupts to another core, switch MSI (when the hardware supports it), enable or disable a device, or set the network RSS base; the **suggested layout** previews one core per role (graphics, USB, network, audio), away from CPU 0 and the game's cores and with the cores Windows favours used last, and can restart the changed devices so it works without restarting Windows. Storage is never moved, and every change is tracked and restorable (also from Safe Mode). `tp latency` gives the same reading.
- **Diagnostics:** a game settings report and **Compare two captures**, which records two 30 s runs with Intel PresentMon and compares FPS, 1% low, P99 and a smoothness score. A capture also looks at each stutter and names the process or driver that had the game's CPU at that moment, or says that the cause was not found ([how to read it](docs/TROUBLESHOOTING.md#why-did-a-frame-stutter)).
- **Tray and shortcuts:** starts with Windows in the tray (installed copies, can be turned off), tray menu, global shortcuts; Activity log with export.
- **Command line:** `tp` does everything the window does from any terminal, with `--json` for scripts and AI agents, a live `tp top` and a full-screen `tp dashboard`. Changes need an administrator terminal. See [docs/cli.md](docs/cli.md).

### Performance footprint

ThreadPilot v1.13.0 on a Ryzen 7 5800X3D with about 200 processes, measured over 5-minute intervals. Percentages are of **one logical CPU**.

| State | CPU | Memory |
|---|---:|---:|
| Window open, Processes page | ~1.0% | ~270 MB private, ~370 MB working set |
| Minimized to the tray | 0.00–0.02% (0.07% in the first minutes after starting in the tray) | 14–22 MB working set on average, peaks up to 45 MB; ~105 MB private after starting in the tray, ~215 MB after the window has been open. Windows is asked to trim the working set every 5 minutes |
| Game Boost session, in the tray (v1.7.x measurement) | ~0.1% | – |

This is ThreadPilot's own cost, not an FPS claim. History: [v1.7.8 performance notes](docs/releases/v1.7.8.md#performance-before-and-after).

## 📦 Install

| Channel | Command or link |
|---|---|
| WinGet | `winget install --id PrimeBuild.ThreadPilot -e` |
| Chocolatey | `choco install threadpilot` |
| GitHub | [![Download Latest](https://img.shields.io/badge/Download-Latest%20Stable-2ea44f?logo=github)](https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest): `Setup.exe` (installer) or `Portable.zip` |

Releases are unsigned for now: compare the file with `SHA256SUMS.txt` from the same release (`Get-FileHash <file> -Algorithm SHA256`). Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org) ([code signing policy](docs/CODE_SIGNING_POLICY.md)). All channels share the same settings: export a backup before switching.

**Where it installs:** `Setup.exe` always installs into Program Files; the folder cannot be changed. An older install in another folder has its ThreadPilot program files removed, and the new copy goes to Program Files. Settings in `%AppData%\ThreadPilot` are kept.

**Updating the portable build:** extract `Portable.zip` and replace the whole folder, not only `ThreadPilot.exe`. The native `*_cor3.dll` files next to it must match the new exe. Settings stay in `%AppData%\ThreadPilot`.

**Requirements:** Windows 11 (build 22000+), administrator rights. The .NET 8 SDK only to build from source.

#### Uninstall

- **Setup:** Settings → Apps → Installed apps → ThreadPilot → Uninstall. It offers to remove app data and restore tracked Windows settings.
- **Portable:** run `uninstall.bat` in the extracted folder.

Silent options and what cleanup keeps: [Uninstall details](docs/TROUBLESHOOTING.md#uninstall-details).

## ⌨️ Command line (`tp`)

Since v1.10.0 every channel ships `tp`, a small client that controls the running app from any terminal (the installer adds it to the PATH, the Store registers the alias, Chocolatey adds a shim). Changes made with `tp` show up in the window and in the Activity log, and the other way round.

```powershell
tp status                                   # is ThreadPilot running?
tp process list --sort cpu --top 10         # busiest processes
tp process set cyberpunk2077 --priority high --affinity "P-cores" --dry-run
sudo tp process set cyberpunk2077 --priority high --save-rule
tp powerplan set "Ultimate Performance"
tp gameboost on
tp top                                      # live process view
tp dashboard                                # full-screen view with keys
```

- Reading works from any terminal; **changes need an administrator terminal** (or `sudo tp` where Windows sudo is on).
- `--json` on every command for scripts and AI agents, `--dry-run` on every change.
- The pipe is local only (your user and Administrators). **Settings → Advanced → tp command in the terminal** turns it off.
- `threadpilot` in a terminal opens the window. Full reference: [docs/cli.md](docs/cli.md).

## 🖼️ Screenshots

Real captures of ThreadPilot v1.13.0 ([details](assets/screenshots/README.md)). Click a thumbnail for the full-size image.

<table>
  <tr>
    <td align="center" width="33%"><a href="assets/screenshots/interrupts-dark.png"><img src="assets/screenshots/interrupts-dark.png" alt="Interrupts and latency: driver load per CPU compared with the reference measurement, and the drivers list" width="260"></a><br><sub>Interrupts and latency</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/processes-dark.png"><img src="assets/screenshots/processes-dark.png" alt="Processes in dark theme with priority, efficiency mode and core selection" width="260"></a><br><sub>Processes · Dark</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/processes-light.png"><img src="assets/screenshots/processes-light.png" alt="Processes in light theme" width="260"></a><br><sub>Processes · Light</sub></td>
  </tr>
  <tr>
    <td align="center" width="33%"><a href="assets/screenshots/cpu-masks-light.png"><img src="assets/screenshots/cpu-masks-light.png" alt="CPU masks: reusable core selections and the per-core editor" width="260"></a><br><sub>CPU masks</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/rules-dark.png"><img src="assets/screenshots/rules-dark.png" alt="Rules: the cores each saved rule uses, with the Notepad rule applied" width="260"></a><br><sub>Rules</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/power-plans-light.png"><img src="assets/screenshots/power-plans-light.png" alt="Power plans: the Windows plans, which one is in use and custom .pow import" width="260"></a><br><sub>Power plans</sub></td>
  </tr>
  <tr>
    <td align="center" width="33%"><a href="assets/screenshots/activity-light.png"><img src="assets/screenshots/activity-light.png" alt="Activity: changes and results with filters and export" width="260"></a><br><sub>Activity</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/game-boost-dark.png"><img src="assets/screenshots/game-boost-dark.png" alt="Tweaks with the Game Boost card, off by default" width="260"></a><br><sub>Game Boost · off by default</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/settings-dark.png"><img src="assets/screenshots/settings-dark.png" alt="Settings: startup, language, theme and automation" width="260"></a><br><sub>Settings</sub></td>
  </tr>
  <tr>
    <td align="center" width="33%"><a href="assets/screenshots/interrupts-layout-dark.png"><img src="assets/screenshots/interrupts-layout-dark.png" alt="Suggested layout: preview of each device's current and new interrupt core before applying" width="260"></a><br><sub>Suggested layout</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/interrupts-devices-dark.png"><img src="assets/screenshots/interrupts-devices-dark.png" alt="Devices: interrupt core, MSI, enable or disable per device; storage in yellow, disabled devices in red" width="260"></a><br><sub>Devices</sub></td>
    <td align="center" width="33%"></td>
  </tr>
</table>

## ❓ FAQ

<details>
<summary><strong>SmartScreen warns me when I run the installer. Is it safe?</strong></summary>

Releases are unsigned until SignPath code signing is active. Compare the file's SHA-256 with `SHA256SUMS.txt` on the release page, then use **More info → Run anyway**. CI builds every release from this public code. See [`docs/TROUBLESHOOTING.md`](docs/TROUBLESHOOTING.md).
</details>

<details>
<summary><strong>Why does it need administrator rights?</strong></summary>

To change settings of other processes. If you decline the UAC prompt, the app exits.

The installed version opens without a UAC prompt while **Start with Windows** is on: it uses a scheduled task that exists only then. With it off, and always for the portable and Microsoft Store versions, Windows asks at every start. See [Troubleshooting](docs/TROUBLESHOOTING.md#uac-prompt-and-elevation).
</details>

<details>
<summary><strong>Will it get me banned by an anti-cheat?</strong></summary>

It uses standard Windows APIs (CPU Sets, priority, EcoQoS) and injects nothing. It does not bypass anti-cheat or protected processes, and it is not tested against specific anti-cheat systems. If a game's rules forbid touching its process, leave it alone.
</details>

<details>
<summary><strong>How do I undo a change?</strong></summary>

**Undo last change** on the Processes page; disable or delete a rule on the Rules page; turn off Game Boost in Tweaks (it also restores when the game closes). Changes on a running process end when it exits. Use **Settings → Advanced → Export configuration** for a backup.
</details>

<details>
<summary><strong>What if a game resets its CPU affinity while loading?</strong></summary>

After a saved **Affinity Mask** rule applies at startup, ThreadPilot checks the mask once, by default 90 seconds after the process started. If it changed, ThreadPilot tries to restore it once. A change made with another tool during startup is undone too; changing the cores from ThreadPilot (Processes page or `tp`) cancels the check. If the restore fails, the rule's Status shows **Failed** with the reason. In **Rules → Process rules**, turn off **Recheck CPU affinity once after launch** for that rule or choose a delay of 1–3600 seconds.

This is enabled by default for existing and new hard affinity rules that fit in a single process mask in processor group 0. It skips CPU Sets, Automatic and Ideal Processor. Stopping monitoring or exiting the process cancels the check.
</details>

<details>
<summary><strong>Does it keep working when ThreadPilot is closed?</strong></summary>

No. Rules apply only while ThreadPilot runs. Keep it in the tray with autostart, or start it with `--start-minimized`.
</details>

<details>
<summary><strong>Why C# and not Rust?</strong></summary>

Windows schedules the workloads, so a rewrite would not make games faster by itself. The app's own cost is measured above; the project improves it with profiling instead of a rewrite.
</details>

## 🧱 Build from Source

```powershell
git clone https://github.com/PrimeBuild-pc/ThreadPilot.git
cd ThreadPilot
dotnet build ThreadPilot_1.sln --configuration Release
dotnet run --project ThreadPilot.csproj --configuration Release
```

Release packages: `./build/build-release.ps1`.

## 🧩 How it works

The window, the tray and the `tp` command line are separate front ends over the same services. `tp` reaches the running app through a local named pipe, so both apply changes the same way. When a process starts, persistent rules apply its CPU set and memory priority. Power plans follow separate per-process associations. All of it goes through Windows APIs.

```mermaid
flowchart LR
    subgraph Front["Front ends"]
        UI["WPF window and tray"]
        CLI["tp command line"]
    end
    CLI -- "local named pipe" --> Disp["Command dispatcher"]
    UI --> Svc
    Disp --> Svc
    subgraph Svc["Services"]
        Mon["Process monitor"]
        Rules["Persistent rules engine"]
        Aff["Affinity and CPU sets"]
        Pow["Power plans"]
        Mem["Memory priority"]
        Topo["CPU topology"]
    end
    Mon -- "process started" --> Rules
    Mon -- "process started" --> Assoc["Power plan associations"]
    Rules --> Aff
    Assoc --> Pow
    Rules --> Mem
    Topo --> Aff
    Rules <--> Store[("Rules and settings on disk")]
    Aff --> Win["Windows APIs"]
    Pow --> Win
    Mem --> Win
```

### Lifecycle of a managed process

While automation monitoring runs, each process instance goes through these states. A restart is a new instance and starts again from the top.

```mermaid
stateDiagram-v2
    state "Not managed" as Unmanaged
    state "Still running, no longer watched" as Unwatched
    state "Plan of the next associated process" as NextPlan
    state "Default plan, if one is set" as DefaultPlan

    [*] --> Detected : process start or rescan
    Detected --> Unmanaged : nothing matches
    Detected --> Applied : rule or power plan association matches
    Unmanaged --> Applied : later rescan or Apply now matches
    Applied --> Applied : rescan, resume or Apply now
    Applied --> Exited : process exits
    Applied --> Unwatched : monitoring stops
    Exited --> NextPlan : had an association, others still running
    Exited --> DefaultPlan : had an association, none left
    Exited --> [*] : rules only, no plan change
```

- "Applied" means ThreadPilot tried: Windows or the game can refuse a setting.
- CPU set, priorities and efficiency mode end with the process, so there is nothing to restore. A sleep block set by a rule is released on exit, and the power mode follows the power plan association.
- Editing a saved rule does not by itself reapply it to a running process (all-games rules are the exception). The next rescan or **Apply now** picks up the new version.
- Stopping monitoring restores priorities raised by CPU load rules and returns to the default plan. Other settings stay on running processes. On app exit, tracked CPU masks and priorities are reset only if clearing masks on close is enabled.

## 🧭 Documentation

[Changelog](docs/CHANGELOG.md) · [Command line](docs/cli.md) · [Troubleshooting](docs/TROUBLESHOOTING.md) · [Security](docs/SECURITY.md) · [Privacy](docs/PRIVACY.md) · [Contributing](docs/CONTRIBUTING.md) · [Code of conduct](docs/CODE_OF_CONDUCT.md) · [All docs](docs/README.md)

## ⭐ Star History

<a href="https://www.star-history.com/#PrimeBuild-pc/ThreadPilot&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=PrimeBuild-pc/ThreadPilot&type=date&legend=top-left&theme=dark" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=PrimeBuild-pc/ThreadPilot&type=date&legend=top-left" />
   <img alt="ThreadPilot star history chart" src="https://api.star-history.com/chart?repos=PrimeBuild-pc/ThreadPilot&type=date&legend=top-left" />
 </picture>
</a>

## 🤝 Contributing

Contributions are welcome: read [`docs/CONTRIBUTING.md`](docs/CONTRIBUTING.md) first. For bugs or requests, open an issue with steps and your Windows version. Contact: [primebuild.official@gmail.com](mailto:primebuild.official@gmail.com) · [primebuild.website](https://primebuild.website).

Licensed under the **GNU Affero General Public License v3.0** ([`LICENSE`](LICENSE)). Code adapted from other projects is listed in [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

## 💬 Support the Project

<div align="center">

**Built with care for Windows power users.**

[![GitHub Issues](https://img.shields.io/badge/Report%20a%20Bug-GitHub%20Issues-d73a49?logo=github)](https://github.com/PrimeBuild-pc/ThreadPilot/issues)
[![Discord](https://img.shields.io/badge/Ask%20a%20Question-Discord-5865F2?logo=discord&logoColor=white)](https://discord.gg/FCKQz3yXA4)
[![Ko-fi](https://img.shields.io/badge/Support-Ko--fi-FF5E5B?logo=ko-fi&style=flat-square&labelColor=24292f&color=57606a&logoColor=white)](https://ko-fi.com/primebuild) [![PayPal](https://img.shields.io/badge/Support-PayPal-0070BA?logo=paypal&style=flat-square&labelColor=24292f&color=57606a&logoColor=white)](https://paypal.me/PrimeBuildOfficial?country.x=IT&locale.x=it_IT)

If ThreadPilot is useful to you, a star, an issue or a small donation helps.

</div>
