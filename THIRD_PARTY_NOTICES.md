# Third-party notices

ThreadPilot is licensed under the GNU Affero General Public License v3.0 (see [LICENSE](LICENSE)). It includes code adapted from the project below.

## Stutter Guard

- Source: https://github.com/Kareem-Shabaka/stutter-guard, commit 225a208, `src/DpcTweaker.Core/Interrupts/CoreBenchmark.cs`
- Copyright (C) 2026 Kareem Shabaka
- License: GNU General Public License, version 3 or (at your option) any later version. The license text is at https://www.gnu.org/licenses/gpl-3.0.html.
- Used in: `Services/CoreLatencyMeter.cs`, the measurement of how late a timer wakes a thread on each core. It was modified for ThreadPilot in December 2026.

GPL v3 section 13 allows combining this code with code under the AGPL v3. The adapted part stays under the GPL. The program is distributed without any warranty.
