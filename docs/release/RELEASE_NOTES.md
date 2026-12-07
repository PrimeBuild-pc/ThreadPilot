# ThreadPilot v1.9.4

## Tweaks

- **Hardware-accelerated GPU scheduling** is now a real switch outside the Microsoft Store build. It writes the same setting Windows Settings does (`HwSchMode`), and ThreadPilot tracks and restores the original value like its other registry tweaks. Until you restart, the card says **Restart required**. It needs administrator rights and a graphics driver that supports HAGS. Validated on an RTX 5060 Ti with driver 616.64: switch, restart, dxdiag check and restore (#171).
- The Microsoft Store build still opens Windows Settings, because the package cannot write that setting.

## Maintenance

- Updated test and release workflow dependencies.

The Windows installer and portable executable are unsigned in this release while code signing through SignPath is pending. SHA-256 checksums are provided with the downloads. [Code signing policy](https://github.com/PrimeBuild-pc/ThreadPilot/blob/main/docs/CODE_SIGNING_POLICY.md)
