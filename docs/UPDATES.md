# ThreadPilot In-App Updates

ThreadPilot checks the official `PrimeBuild-pc/ThreadPilot` GitHub Releases feed for stable releases.

## Check Behavior

- Manual checks run from Settings.
- Startup checks run in the background only when automatic checks are enabled and the last check was more than the configured interval ago.
- The default interval is 7 days.
- Prereleases are excluded by default.
- Startup checks do not block app startup and never install updates.

## Install Flow

1. ThreadPilot reads release metadata from `PrimeBuild-pc/ThreadPilot`.
2. The updater requires exactly one eligible ThreadPilot installer asset and one safe `SHA256SUMS.txt` release asset; ambiguous assets are rejected.
3. The installer downloads into a ThreadPilot-owned, administrator-owned temp update directory.
4. ThreadPilot requires `SHA256SUMS.txt`, requires every non-comment manifest line to be well-formed and unique, requires exactly one installer entry, and computes SHA-256 over the downloaded installer bytes.
5. Windows calls `WinVerifyTrust` with the generic Authenticode policy, no UI, whole-chain revocation checking, and chain-revocation checks excluding the root. Only after trust succeeds does the updater extract the signer certificate for exact subject comparison against the configured production publisher. Image-integrity failures, trust-chain failures (including expiration without a valid trusted timestamp), revoked certificates, and unexpected publishers are invalid. Missing signatures and unavailable revocation/platform verification are `Unknown`.
6. If either the installed app version or the installer release version is at or beyond the locally embedded `UpdateSignatureRequiredFromVersion` cutoff, the expected publisher must also be configured and the status must be `Valid`; otherwise download fails and cleanup runs. Below the cutoff, `Unknown` is permitted for unsigned legacy installers, while an `Invalid` signature is still rejected. If a publisher is configured before the cutoff, any present, verifiable signature must match it.
7. The user must confirm the update from Settings before download/install starts.
8. The update version must be newer than the installed version, preventing an installer downgrade.
9. Windows shows the normal UAC prompt when the installer is launched elevated.
10. ThreadPilot requests shutdown after the installer starts so the installer can replace app files.

## Data Preservation

Updates do not delete ThreadPilot user data. The updater only cleans its own temporary download directory.

The following user-owned ThreadPilot data is preserved during update:

- settings;
- profiles;
- CPU masks;
- rules;
- imported or custom power plans;
- logs, subject to the app's normal log retention policy.

Full uninstall remains the path that removes ThreadPilot-owned AppData/settings. Update code must not call uninstall cleanup or remove `%AppData%\ThreadPilot`.

## Security Notes

- Update metadata is fetched only for the official `PrimeBuild-pc/ThreadPilot` repository.
- Asset URLs must be HTTPS GitHub release asset URLs.
- Installer file names must be safe file names and must match ThreadPilot installer naming.
- The updater does not invoke a shell command line to download files.
- The installer is launched with `ProcessStartInfo.ArgumentList` and `UseShellExecute=true` for UAC elevation.
- Concurrent update installation attempts are rejected.
- A SHA-256 manifest downloaded from the same release is not itself an authenticity mechanism: an attacker able to replace both the installer and manifest can make their hashes agree. The Authenticode image digest and trusted chain, plus the pinned signer subject at/after cutoff, authenticate the installer independently of that manifest.
- The cutoff and publisher are embedded in the application assembly at build time. They are configured by `UPDATE_SIGNATURE_REQUIRED_FROM_VERSION` and `UPDATE_EXPECTED_PUBLISHER` GitHub repository variables and corresponding MSBuild properties. Downloaded metadata cannot change these values; the release tag version is used only to compare against the embedded cutoff. Once an installation reaches the cutoff, a reported lower target is rejected by the independent no-downgrade check and cannot turn signature enforcement off.

## Verification failure and rollout status

Missing or malformed checksum data, duplicate manifest entries, and a mismatched installer hash stop the update before the elevated installer launch. A signature status of `Invalid` also stops installation. At/after the embedded cutoff, missing, unknown, untrusted, revoked, expired, or unverifiable signatures and an absent publisher setting all stop installation. Before cutoff, `Unknown` remains allowed solely to preserve the unsigned legacy path; it is not proof of authenticity.

The installed updater compares its embedded cutoff with the version parsed from the official release tag and independently refuses to install any version not newer than the installed app. This prevents a downgrade from an already-cutoff installation to a pre-cutoff release. The initial bootstrap remains a migration boundary: an older client without this verifier cannot authenticate its first upgrade, so the bootstrap must be obtained through the existing trusted distribution path. Until that client is installed, unsigned legacy compatibility necessarily trusts the official GitHub release metadata over TLS; a compromised older client cannot gain a new trust anchor retroactively. The exact cutoff and publisher must be supplied by maintainers, and production enforcement remains disabled when the cutoff is unset.

## Known Limitation

If Windows keeps the elevated installer file locked after launch, immediate temp cleanup can fail. ThreadPilot logs the cleanup failure and leaves only the ThreadPilot update temp directory behind.
