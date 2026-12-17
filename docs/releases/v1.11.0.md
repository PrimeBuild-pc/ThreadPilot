# ThreadPilot v1.11.0

## Interrupts and latency

A new **Interrupts** page shows which core carries the work of your drivers (interrupts and DPCs) and lets you move device interrupts away from it. Moving processes cannot fix a core that is busy with driver work; device interrupt affinity can.

- **Measure on demand**: nothing runs until you press **Measure**. For 5 seconds ThreadPilot samples every CPU and traces the drivers, the way LatencyMon does, with a private kernel trace that does not disturb LatencyMon or xperf.
- **Summary at a glance**: the CPU busiest with driver work (red when it is more than twice the average), the average driver time, interrupts per second, and the driver with the most interrupt time.
- **Before and after**: the first measurement becomes the reference. Every later one shows the change per CPU and in the summary: green when better, blue when unchanged, red when worse. **Use as reference** starts over.
- **CPU list** sortable by CPU number, driver time, program time or interrupts per second; **Drivers** list with ISR and DPC rates, the longest run and the CPU they use most.
- **Suggested layout**: one core per role (graphics, USB, network, audio), never CPU 0, away from the cores Game Boost gives to the running game, P-cores on hybrid CPUs and the non-V-Cache CCD on X3D parts. A preview shows each device's current and new core; Apply can restart the changed devices so the change works at once, then measures again.
- **Per device**: choose the interrupt core, switch MSI on or off, enable or disable the device, restore. After each change ThreadPilot offers to restart the device, so it works without restarting Windows, and measures again. Devices with the same name show their PCI location. Disabled devices are shown in red with an Enable button; storage controllers are shown but their interrupts are never moved, and they cannot be disabled here.
- **Network RSS**: moves the first receive core of each adapter away from CPU 0 and the game's cores, within the range the driver accepts.
- **Safety**: every value ThreadPilot writes is recorded and can be restored per device or all at once (also in Safe Mode, steps on the page). Restore all also enables again the devices ThreadPilot disabled, and so does uninstalling. ThreadPilot warns when a driver update removed its settings, and asks before replacing a value another tool wrote.
- `tp latency [--seconds N] [--json]` shows the per-CPU driver load from the command line.

## Performance

| Measure | Value |
|---|---|
| Background work of the page when not measuring | none (no timer, no trace) |
| Device list read when the page opens (52 PCI devices) | 100-185 ms |
| Measurement | 5 s, about 0.7 s more for the driver trace |
| Kernel trace sessions left after a measurement | 0 |

The Windows installer and portable executable are unsigned in this release while code signing through SignPath is pending. SHA-256 checksums are provided with the downloads.

[Code signing policy](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/CODE_SIGNING_POLICY.md)
