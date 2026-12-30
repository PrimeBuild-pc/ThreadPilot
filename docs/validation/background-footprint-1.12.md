# Background footprint, 1.12.0

Release builds on a Ryzen 7 5800X3D (8C/16T), Windows 11 26200, elevated. "Before" is `main` at `0b5e796`.
CPU is the share of one core over 60 s, after a 45 s settle.

## Idle cost before the changes

| Window | CPU | Megacycles/s | Wakes/s | Working set | Private bytes | Threads |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Open | 0.59% | 20.2 | 28.7 | 313 MB | 228 MB | 21 |
| Minimized | 0.08% | 2.8 | 8.0 | 326 MB | 246 MB | 20 |
| Hidden to the tray | 0.00% | 0.7 | 3.2 | 24 MB | 228 MB | 18 |

No I/O was recorded while the window was open. These three states were not changed.

## Started straight to the tray (`--start-minimized`), three runs each

| | Before | After |
| --- | ---: | ---: |
| Working set at 40 s | 218-223 MB | 61-91 MB |
| Working set at 100 s | 240-284 MB | 118-131 MB |
| Private bytes | 126-136 MB | 128-141 MB |
| Priority class | Normal | BelowNormal |

The window was recorded as hidden before the hide logic ran, so the working-set release and the
low-impact mode never ran at autostart. Private bytes do not change: resident pages go back to
Windows, nothing is allocated less. Other builds were running, so CPU time is not compared.

Tried and not adopted: `DOTNET_gcConcurrent=0`, `GCConserveMemory=7` (no gain) and `GCgen0size=4MB`
(7-16 MB, within the noise).

## CPU usage from cycle counters

One logical processor, ten 1 s windows per case, short busy bursts 1 ms apart, measured with the
PC below 15% load. Error is the mean absolute difference, in percentage points, from the time the
worker itself measured. It includes whatever else ran on that processor.

| Load | `% Processor Time` (before) | Idle cycles (after) |
| --- | ---: | ---: |
| None | 8.8 | 9.3 |
| 2 ms bursts | 14.9 | 2.1 |
| 5 ms bursts | 24.8 | 10.6 |
| One read of all 16 processors | 820 µs | 7 µs |

Bursts of 1 ms and shorter stay inaccurate with both sources.
