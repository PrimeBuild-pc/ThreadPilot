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
6. If `UPDATE_EXPECTED_PUBLISHER` is configured in the installed application, the status must be `Valid` and the signer subject must match that value; otherwise download fails and cleanup runs. If it is unset or empty, legacy behavior is preserved: `Invalid` signatures are rejected, while `Unknown` is permitted.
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
- A SHA-256 manifest downloaded from the same release is not itself an authenticity mechanism: an attacker able to replace both the installer and manifest can make their hashes agree. When configured, the Authenticode image digest, trusted chain, and pinned signer subject authenticate the installer independently of that manifest.
- The expected publisher is embedded in the application assembly at build time from the `UPDATE_EXPECTED_PUBLISHER` environment variable. Downloaded metadata cannot change the configured publisher. The release workflow requires a publisher when production signing is selected and refuses to publish unsigned artifacts while a publisher is configured.

## Verification failure and rollout status

Missing or malformed checksum data, duplicate manifest entries, and a mismatched installer hash stop the update before the elevated installer launch. A signature status of `Invalid` also stops installation. When the publisher is configured, missing, unknown, untrusted, revoked, expired, mismatched, or unverifiable signatures stop installation. When it is unset, `Unknown` remains allowed to preserve the unsigned legacy path; it is not proof of authenticity.

The updater independently refuses to install any version not newer than the installed app. The initial bootstrap remains a migration boundary: an older client without this verifier cannot authenticate its first upgrade, so the bootstrap must be obtained through the existing trusted distribution path. Until that client is installed, unsigned legacy compatibility necessarily trusts the official GitHub release metadata over TLS; a compromised older client cannot gain a new trust anchor retroactively. The expected production publisher must be supplied by maintainers; enforcement remains disabled while it is unset.

## Known Limitation

If Windows keeps the elevated installer file locked after launch, immediate temp cleanup can fail. ThreadPilot logs the cleanup failure and leaves only the ThreadPilot update temp directory behind.
