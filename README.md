<div align="center">
  <img src="assets/icons/ico.ico" alt="ThreadPilot app icon" width="128">
  <h1>ThreadPilot ✈️</h1>
  <p><strong>Free, open-source CPU scheduling control for Windows 11: CPU Sets, priorities and saved rules, with no limits or nags.</strong><br>Built for the CPUs where scheduling matters: Intel hybrid and AMD X3D / multi-CCD.</p>
  <p>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/commits/main"><img alt="Last commit" src="https://img.shields.io/github/last-commit/PrimeBuild-pc/ThreadPilot?style=plastic&amp;logo=git&amp;logoColor=white"></a>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/stargazers"><img alt="GitHub stars" src="https://img.shields.io/github/stars/PrimeBuild-pc/ThreadPilot?style=plastic&amp;logo=github"></a>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/issues"><img alt="Open issues" src="https://img.shields.io/github/issues/PrimeBuild-pc/ThreadPilot?style=plastic&amp;logo=github"></a>
  </p>
  <p>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/actions/workflows/ci-devsecops.yml"><img alt="Build" src="https://img.shields.io/github/actions/workflow/status/PrimeBuild-pc/ThreadPilot/ci-devsecops.yml?branch=main&amp;style=plastic&amp;logo=githubactions&amp;label=build"></a>
    <a href="https://app.codecov.io/gh/PrimeBuild-pc/ThreadPilot"><img alt="Coverage" src="https://img.shields.io/codecov/c/github/PrimeBuild-pc/ThreadPilot/main?style=plastic&amp;logo=codecov"></a>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/PrimeBuild-pc/ThreadPilot?style=plastic&amp;logo=github"></a>
    <a href="https://github.com/PrimeBuild-pc/ThreadPilot/releases"><img alt="Total downloads" src="https://img.shields.io/github/downloads/PrimeBuild-pc/ThreadPilot/total?style=plastic&amp;logo=github&amp;label=downloads&amp;color=2ea44f"></a>
    <a href="https://github.com/microsoft/winget-pkgs/tree/master/manifests/p/PrimeBuild/ThreadPilot"><img alt="WinGet version" src="https://img.shields.io/winget/v/PrimeBuild.ThreadPilot?style=plastic&amp;label=winget"></a>
    <a href="https://community.chocolatey.org/packages/threadpilot"><img alt="Chocolatey version" src="https://img.shields.io/chocolatey/v/threadpilot?style=plastic&amp;label=chocolatey"></a>
  </p>
  <p>
    <img alt="Windows 11" src="https://img.shields.io/badge/Windows-11-0078D4?style=plastic&amp;logo=windows&amp;logoColor=white">
    <img alt=".NET 8" src="https://img.shields.io/badge/.NET-8-512BD4?style=plastic&amp;logo=dotnet&amp;logoColor=white">
    <a href="Locales/"><img alt="Seven interface languages" src="https://img.shields.io/badge/UI%20languages-7-5B5FC7?style=plastic&amp;logo=googletranslate&amp;logoColor=white"></a>
    <a href="LICENSE"><img alt="AGPL v3 license" src="https://img.shields.io/badge/license-AGPLv3-2ea44f?style=plastic"></a>
  </p>
  <p><a href="#-install">Install</a> · <a href="#-features">Features</a> · <a href="#-how-it-compares">How it compares</a> · <a href="#-screenshots">Screenshots</a> · <a href="#-faq">FAQ</a> · <a href="#-build-from-source">Build</a> · <a href="#-support-the-project">Support</a></p>

</div>

<p align="center"><a href="assets/screenshots/overview-themes.png"><img src="assets/screenshots/overview-themes.png" alt="ThreadPilot v1.9.2: the Processes page in dark and light themes" width="900"></a></p>

<p align="center"><sub>ThreadPilot v1.9.2, real screenshot in dark and light themes. More in the <a href="#-screenshots">gallery</a>.</sub></p>

## What is ThreadPilot?

ThreadPilot is a modern Windows process control center for users who want predictable control over process behavior, CPU affinity, CPU Sets, priority, memory priority, power plans, and saved process rules.

It is designed as an open-source alternative for power users who need Process Lasso-style capabilities, automation support, system tray controls, and a Windows 11-first experience. ThreadPilot is not a performance overlay: its primary job is applying explicit process controls safely and making the result visible.

## ⚖️ How it compares

ThreadPilot started as an open-source alternative to [Process Lasso](https://bitsum.com/). Here is the honest version of how they differ. Check each product's own site for its current features and pricing.

**What ThreadPilot does**

- Open source (AGPL-3.0) and free, with no feature limits and no nag screens. The code is here, so you can check.
- CPU Sets support and topology-aware core selection, including processor groups and more than 64 logical processors; Intel hybrid handling comes from Windows topology (`EfficiencyClass`), not hardcoded CPU lists.
- Saved rules are shown in an editor you can read, and every change lands in an Activity log with filters and export.
- Windows 11 Fluent interface, seven UI languages, plus a Tweaks page for a few basic Windows performance settings.
- No telemetry ([`PRIVACY.md`](docs/PRIVACY.md)). Updated through WinGet and Chocolatey.

**What it does not do (yet)**

- It applies the rules you set. It has no automatic responsiveness management like Process Lasso's ProBalance.
- Saved rules apply only while ThreadPilot is running: no Windows service, no registry or IFEO persistence.
- Windows 11 only (build 22000 or newer), and it always asks for administrator rights.
- Releases are unsigned for now, so SmartScreen may warn ([details](#-faq)).
- Game Boost is still unvalidated on real dual-CCD Ryzen and Intel hybrid CPUs.
- Process Lasso is the older, more established tool with a much longer track record. ThreadPilot is younger and moves fast.

## ✨ Features

- Live process management with refresh, filtering, context-menu actions, and a selected-process summary.
- Topology-aware CPU affinity through `CpuSelection`, including CPU Sets support, processor groups, and safe handling for systems with more than 64 logical processors.
- Safer CPU indexing in new affinity paths: CPU64 no longer aliases CPU0.
- Intel hybrid CPU handling through Windows topology and `EfficiencyClass`, not hardcoded SKU lists.
- Reusable CPU mask presets and custom core selections for process and rule workflows.
- Three-state efficiency mode / EcoQoS for running processes and persistent rules, independently of CPU priority.
- Opt-in Game Boost (off by default) with topology-aware game/background CPU Sets, optional priority and restoration. Real dual-CCD Ryzen/X3D and supported Intel hybrid validation is still pending.
- CPU priority controls with guardrails: High priority warning and Realtime priority blocked.
- Process memory priority support.
- Persistent process rules with explicit Apply now and Save as rule flows.
- Apply saved rules automatically when matching processes start while ThreadPilot is running.
- Rule-based automation for power plan switching when selected processes start or stop.
- Optional Diagnostics view, hidden by default, plus tray controls and dashboard views.
- Administrator-aware Windows desktop workflow.
- CI-backed build validation and package-manager distribution.
- Windows 11 native visual refresh with neutral Fluent surfaces and refined card-based layouts.

### Performance footprint

The v1.7.8 optimization was measured in a Release build on a Ryzen 7 5800X3D, with about 200 running processes and the Processes page open where applicable. CPU percentages are **percentages of one logical CPU**, not of the whole processor. These are measurements from one system, not a guarantee for every workload.

| Measurement | Before optimization | v1.7.8 |
|---|---:|---:|
| Window open, idle | ~25–30% of one core | ~2.3% of one core (about **91–92% less**) |
| Minimized to tray | ~2% of one core | 0 ms CPU in 90 s (0–0.03% of one core) |
| Tray wake-ups (context switches/s) | ~275 | 0–10 |
| Startup CPU time (first 15–20 s) | ~8.4–9.9 s | ~6.0 s |
| Main window appearance | ~1.3 s | ~1.3 s |
| During a game, Game Boost Isolation in tray | ~0.42–0.62% of one core | ~0.10–0.15% of one core |
| Restore after the game closes | ~1.4–3 s | ~0.05–0.1 s |
| Steady-state private memory | ~225 MB | ~220–230 MB (roughly unchanged) |

See the [v1.7.8 performance notes](docs/releases/v1.7.8.md#performance-before-and-after) for details. These figures describe ThreadPilot's own footprint, not a claimed FPS improvement.

## 📦 Install

### Install with WinGet

ThreadPilot is available on WinGet as `PrimeBuild.ThreadPilot`.

From **Command Prompt** or **PowerShell**:

```cmd
winget install --id PrimeBuild.ThreadPilot -e
```

To refresh your local WinGet source first:

```cmd
winget source update
winget search ThreadPilot
```

### Install with Chocolatey

Install ThreadPilot from Chocolatey Community:

```powershell
choco install threadpilot
```

Upgrade an existing installation:

```powershell
choco upgrade threadpilot
```

### Download from GitHub Releases

[Code signing policy](docs/CODE_SIGNING_POLICY.md)

Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

Published ThreadPilot releases are currently unsigned. Production signing will start after the certificate is activated and the signing workflow is enabled.

[![Download Latest Stable](https://img.shields.io/badge/Download-Latest%20Stable-2ea44f?logo=github)](https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest)
**Stable releases include Game Boost** (off by default). CPU placement and restoration were validated on a real [Intel Core i9-12900K](docs/validation/intel-hybrid-12900k.md). [Testing on dual-CCD Ryzen and other Intel hybrid CPUs](https://github.com/PrimeBuild-pc/ThreadPilot/issues/133) is ongoing.

Both channels use the same application/settings location. Export a configuration backup before switching; they are not separate side-by-side installations.

| Package | Recommended use |
|---|---|
| `ThreadPilot_v<version>_Setup.exe` | Standard Windows installer for most users |
| `ThreadPilot_v<version>_Portable.zip` | Portable/no-install deployment |

Optional checksum verification:

```powershell
Get-FileHash .\ThreadPilot_v<version>_Setup.exe -Algorithm SHA256
Get-FileHash .\ThreadPilot_v<version>_Portable.zip -Algorithm SHA256
```

**Tray keyboard shortcut**. Edit **Open tray menu** under **Settings → Global shortcuts**. New installations use **Ctrl+Shift+F11**. In an existing shortcut configuration, enable the new action and choose a combination.

#### Uninstall

- **Setup EXE**. Use **Settings → Apps → Installed apps → ThreadPilot → Uninstall**. The confirmation offers data removal and restoration of tracked Windows settings. Both options start selected. In-place setup keeps your data.
- **Portable ZIP**. Run `uninstall.bat` in the extracted folder. The script checks the packaged file hashes and leaves exports and changed files in place. The containing folder is kept.
- **Microsoft Store**. In ThreadPilot, open **Settings → Clean up before uninstalling**. Then uninstall ThreadPilot in Windows Settings. The Store removal handles the package. The ThreadPilot cleanup handles external data, the startup task and eligible Windows changes.

For unattended EXE removal use the registered uninstaller with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`. It attempts Windows recovery and removes app data by default. Set `/PURGEDATA=0` to keep app data or `/RESTOREWINDOWS=0` to keep Windows changes. Silent cleanup warnings are written to `%WINDIR%\Temp\ThreadPilot-uninstall-*\cleanup.log`.

For unattended portable removal run `uninstall.bat -Silent` from an elevated shell. Use `-KeepData` to preserve app data and `-KeepWindowsChanges` to skip Windows recovery. Exit code 1 indicates residual files or changes. Exit code 2 means the app could not prepare for removal.

Cleanup retains shared data when it detects another distribution. It also retains user data when the elevated Windows account differs from the interactive account. Windows changes without reliable provenance and failed restore entries appear in the last cleanup report. Existing exports in user-chosen locations remain in place.

Compare the result with `SHA256SUMS.txt` from the same release.

## 🖼️ Screenshots

Real captures of ThreadPilot v1.7.9 (see [`assets/screenshots/README.md`](assets/screenshots/README.md)). They show the interface, not benchmarks. Click a thumbnail for the full-size image.

<table>
  <tr>
    <td align="center" width="33%"><a href="docs/media/threadpilot-demo.gif"><img src="docs/media/threadpilot-demo.gif" alt="Demo: masks, rules, activity and tweaks" width="260"></a><br><sub>Demo</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/processes-dark.png"><img src="assets/screenshots/processes-dark.png" alt="Processes in dark theme with priority, efficiency mode and core selection" width="260"></a><br><sub>Processes · Dark</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/processes-light.png"><img src="assets/screenshots/processes-light.png" alt="Processes in light theme" width="260"></a><br><sub>Processes · Light</sub></td>
  </tr>
  <tr>
    <td align="center" width="33%"><a href="assets/screenshots/cpu-masks-light.png"><img src="assets/screenshots/cpu-masks-light.png" alt="CPU masks: reusable core selections and the per-core editor" width="260"></a><br><sub>CPU masks</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/rules-dark.png"><img src="assets/screenshots/rules-dark.png" alt="Rules: a saved Notepad rule in the editor" width="260"></a><br><sub>Rules</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/power-plans-light.png"><img src="assets/screenshots/power-plans-light.png" alt="Power plans: Windows plans and custom .pow import" width="260"></a><br><sub>Power plans</sub></td>
  </tr>
  <tr>
    <td align="center" width="33%"><a href="assets/screenshots/activity-light.png"><img src="assets/screenshots/activity-light.png" alt="Activity: changes and results with filters and export" width="260"></a><br><sub>Activity</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/game-boost-dark.png"><img src="assets/screenshots/game-boost-dark.png" alt="Tweaks with the Game Boost card, off by default" width="260"></a><br><sub>Game Boost · off by default</sub></td>
    <td align="center" width="33%"><a href="assets/screenshots/settings-dark.png"><img src="assets/screenshots/settings-dark.png" alt="Settings: startup, language, theme and automation" width="260"></a><br><sub>Settings</sub></td>
  </tr>
</table>

## ❓ FAQ

<details>
<summary><strong>Windows SmartScreen warns me when I run the installer. Is it safe?</strong></summary>

Releases are currently unsigned, so SmartScreen may warn on first launch. A free code-signing application with SignPath Foundation is pending. Until then, compare the file's SHA-256 with `SHA256SUMS.txt` on the same release page (commands in [Install](#download-from-github-releases)), and only then use **More info → Run anyway**. The code is public and CI builds the releases. See [`docs/TROUBLESHOOTING.md`](docs/TROUBLESHOOTING.md).
</details>

<details>
<summary><strong>Why does it need administrator rights?</strong></summary>

The app manifest requests elevation so ThreadPilot can change settings of other processes. If you decline the UAC prompt, the app exits instead of running in a limited mode.
</details>

<details>
<summary><strong>Will it get me banned by an anti-cheat?</strong></summary>

ThreadPilot uses standard Windows APIs (CPU Sets, priority, EcoQoS) and does not inject into other processes. It does not bypass anti-cheat or protected-process restrictions, and we have not tested it against specific anti-cheat systems. If a game's rules forbid touching its process, leave that game alone: the Game Boost feature is off by default for this reason too.
</details>

<details>
<summary><strong>How do I undo a change?</strong></summary>

- **A process change:** on the Processes page, use **Undo last change**.
- **A saved rule:** disable or delete it on the Rules page.
- **Game Boost:** turn it off in Tweaks. It also restores its changes when the game closes.
- **Everything:** priority, CPU Sets and efficiency mode set on a running process do not survive the process exiting. Use **Settings → Export Configuration** before big changes to keep a backup.
</details>

<details>
<summary><strong>Does it keep working when ThreadPilot is closed?</strong></summary>

No. Saved rules apply only while ThreadPilot is running. It installs no Windows service and writes no registry or IFEO persistence. Use the tray icon and the `--start-minimized` / `--autostart` arguments to keep it in the background.
</details>

<details>
<summary><strong>Does it collect data?</strong></summary>

No analytics or telemetry. See [`docs/PRIVACY.md`](docs/PRIVACY.md).
</details>

## ⚙️ Requirements

- Windows 11, build 22000 or newer.
- Administrator privileges to launch and manage system-level process settings.
- .NET 8 SDK only if you want to build from source.

## 🚀 Usage Notes

ThreadPilot uses an administrator-required manifest and requests elevation at startup. If UAC elevation is declined, the application exits instead of continuing in a limited mode.

Persistent process rules are runtime-based. Apply at process start works only while ThreadPilot is running; it does not install a Windows Service, write registry or IFEO persistence, or use installer privilege tricks.

ThreadPilot does not bypass anti-cheat or protected-process restrictions. Running as administrator may help with normal access-denied cases, but it does not override protected-process or anti-cheat enforcement.

Useful startup arguments:

```text
--start-minimized
--autostart
--test
--smoke-test
```

In `Power Plans > Custom Power Plans`, use `Add .pow File` to import custom power plans directly from the app.

ThreadPilot does not bundle third-party `.pow` files. The Power Plans page can open the community Discord catalog on request; Settings also links to Discord support and GitHub Issues. Existing plans already imported into Windows are not removed by updates.

## 🧱 Build from Source

```powershell
git clone https://github.com/PrimeBuild-pc/ThreadPilot.git
cd ThreadPilot
dotnet restore ThreadPilot_1.sln
dotnet build ThreadPilot_1.sln --configuration Release
dotnet run --project ThreadPilot.csproj --configuration Release
```

Run integrated runtime tests:

```powershell
dotnet run --project ThreadPilot.csproj --configuration Release -- --test
```

Publish a self-contained Windows build:

```powershell
dotnet publish ThreadPilot.csproj --configuration Release --runtime win-x64 --self-contained true
```

Build release artifacts with the project script:

```powershell
./build/build-release.ps1
```

## 🔐 Quality and Security

- CI validates build, formatting, analyzers, vulnerability checks, and secret scanning.
- Security disclosures are handled through private GitHub advisories. See [`docs/SECURITY.md`](docs/SECURITY.md).
- ThreadPilot has no analytics or telemetry. See [`docs/PRIVACY.md`](docs/PRIVACY.md).
- Change history is tracked in [`docs/CHANGELOG.md`](docs/CHANGELOG.md).
- Coverage focuses on business/application code and excludes generated build artifacts.

## ❓ FAQ

### Why is ThreadPilot written in C# instead of Rust?

ThreadPilot uses C#/.NET and WPF for its Windows desktop interface and integrates with Windows APIs to manage processes. Windows still schedules the workloads: rewriting the app in Rust would not by itself make games faster or guarantee a measurable FPS gain. The [performance measurements above](#performance-footprint) show the app's measured overhead after the v1.7.8 optimization, although memory usage and other workloads can still be improved. A rewrite would also require rebuilding the interface, Windows integrations and their tests. The project therefore prioritizes profiling and targeted improvements; a different implementation can be considered if measurements reveal a concrete need.

## 🧭 Project Documentation

- [`docs/README.md`](docs/README.md)
- [`docs/CONTRIBUTING.md`](docs/CONTRIBUTING.md)
- [`docs/CODE_OF_CONDUCT.md`](docs/CODE_OF_CONDUCT.md)
- [`docs/RELEASE_SIGNING.md`](docs/RELEASE_SIGNING.md)
- [`docs/CODE_SIGNING_POLICY.md`](docs/CODE_SIGNING_POLICY.md)
- [`docs/PRIVACY.md`](docs/PRIVACY.md)
- [`docs/release/PACKAGING.md`](docs/release/PACKAGING.md)
- [`docs/TROUBLESHOOTING.md`](docs/TROUBLESHOOTING.md)
- [`docs/adr/`](docs/adr/)
- [`docs/releases/`](docs/releases/)

## 🗺️ Roadmap

- Expand unit and integration coverage for core services.
- Continue async reliability refactoring for long-running monitoring paths.
- Improve accessibility and localization readiness across major views.
- Formalize release signing and distribution hardening.

## ⭐ Star History

<a href="https://www.star-history.com/#PrimeBuild-pc/ThreadPilot&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=PrimeBuild-pc/ThreadPilot&type=date&legend=top-left&theme=dark" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=PrimeBuild-pc/ThreadPilot&type=date&legend=top-left" />
   <img alt="ThreadPilot star history chart" src="https://api.star-history.com/chart?repos=PrimeBuild-pc/ThreadPilot&type=date&legend=top-left" />
 </picture>
</a>

## 🤝 Contributing

Contributions are welcome. Before opening a pull request, please read [`docs/CONTRIBUTING.md`](docs/CONTRIBUTING.md) and [`docs/CODE_OF_CONDUCT.md`](docs/CODE_OF_CONDUCT.md).

For bugs, feature requests, or packaging issues, open a GitHub issue with reproduction steps and your Windows version.

Support: [primebuild.official@gmail.com](mailto:primebuild.official@gmail.com) · [primebuild.website](https://primebuild.website). What stays on the system after uninstalling is listed in [`docs/PRIVACY.md`](docs/PRIVACY.md).

## 📄 License

ThreadPilot is licensed under the **GNU Affero General Public License v3.0**. See [`LICENSE`](LICENSE).

## 💬 Support the Project

<div align="center">

**Built with care for Windows power users.**

[![GitHub Issues](https://img.shields.io/badge/Report%20a%20Bug-GitHub%20Issues-d73a49?logo=github)](https://github.com/PrimeBuild-pc/ThreadPilot/issues)
[![GitHub Discussions](https://img.shields.io/badge/Ask%20a%20Question-Discussions-6f42c1?logo=github)](https://github.com/PrimeBuild-pc/ThreadPilot/discussions)
[![Ko-fi](https://img.shields.io/badge/Support-Ko--fi-FF5E5B?style=plastic&logo=ko-fi&logoColor=white)](https://ko-fi.com/primebuild) [![PayPal](https://img.shields.io/badge/Support-PayPal-0070BA?style=plastic&logo=paypal&logoColor=white)](https://paypal.me/PrimeBuildOfficial?country.x=IT&locale.x=it_IT)

If ThreadPilot is useful to you, consider starring the repository, opening thoughtful issues, sharing feedback, or supporting development with a small donation.

</div>
