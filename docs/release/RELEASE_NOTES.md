# ThreadPilot v1.9.3

## Tweaks

- **Optimizations for windowed games** is now a real switch: it changes the same setting Windows Settings does, and ThreadPilot tracks and restores it like its other registry tweaks. The Microsoft Store build still opens Windows Settings, because the package cannot write that setting.
- The **Hardware-accelerated GPU scheduling** card appears only when a graphics driver supports it, the same rule Windows uses to show the switch. All adapters are checked, so a laptop's dedicated GPU counts. The card still opens Windows Settings.

## Fixes

- Game Boost: fixed races at session start, stop and shutdown. Stopping while a session is starting no longer gets lost, closing the app while a session runs leaves no game handle open, and restore leaves alone a process that reused the game's PID.

## Documentation

- The README explains where the installer puts ThreadPilot and how to update the portable build.

The Windows installer and portable executable are unsigned in this release while code signing through SignPath is pending. SHA-256 checksums are provided with the downloads. [Code signing policy](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/CODE_SIGNING_POLICY.md)
