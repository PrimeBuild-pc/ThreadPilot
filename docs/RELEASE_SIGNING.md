# Release Signing Guide

The repository's release-signing strategy is Authenticode through SignPath, not a detached signature over `SHA256SUMS.txt`. The release workflow signs the application executables and installer, then generates `SHA256SUMS.txt` from the final release package and installer bytes. The checksum manifest itself is not signed; Authenticode authenticates the installer independently of the manifest.

## Current status

Production releases remain unsigned while SignPath Foundation's production certificate and release policy are not activated. The release workflow uses `SIGNPATH_SIGNING_POLICY_SLUG`; `unsigned` explicitly skips signing, while an unset or unsupported policy fails. A workflow-dispatch dry run can use the separate test-signing policy.

The updater now calls Windows `WinVerifyTrust` with the generic Authenticode policy and revocation checking enabled, then compares the verified signer's exact certificate subject to the configured publisher. Certificate extraction is used only to identify the signer after Windows has accepted the image signature and chain. The checksum parser rejects malformed, duplicate, missing, or unsafe installer entries. When `UPDATE_EXPECTED_PUBLISHER` is configured, the updater requires a valid signature from that publisher; missing, invalid, unknown, and unverifiable signatures fail closed. When the setting is empty, the updater preserves legacy behavior: invalid signatures are rejected, while unknown signatures remain allowed. On non-Windows platforms, signature verification reports `Unknown`, so updates fail when publisher enforcement is enabled.

## Intended release flow

1. Build the release with the production publisher subject configured in `UPDATE_EXPECTED_PUBLISHER`.
2. Package the release.
3. Submit application binaries and the installer to SignPath through the protected release workflow.
4. Verify signed output and exact publisher before building the public portable archive.
5. Generate `SHA256SUMS.txt` after signing and packaging, from the final installer and portable ZIP bytes.
6. Upload the installer, portable ZIP, and checksum manifest; validate the uploaded assets before publishing.

The workflow keeps signing credentials in GitHub secrets and the signing key in SignPath. It does not store a private certificate or PFX in the repository or runner.

## Maintainer prerequisites for enforcement

Before claiming production signing is operational, maintainers must:

1. Complete SignPath Foundation enrollment and activate the production certificate.
2. Configure and protect the SignPath project, production policy, and token.
3. Set the repository variable `UPDATE_EXPECTED_PUBLISHER` to the exact production certificate subject reported by SignPath. Do not use the test certificate subject.
4. Ensure the release uses the configured production signing policy. The workflow rejects an unsigned release when a publisher is configured.
5. Publish a bootstrap update containing this verifier through the existing trusted distribution path. Older installed clients do not retroactively gain Authenticode verification.
6. Validate signing and update verification on Windows before publishing the signed release.

The production publisher and production SignPath activation are not confirmed/configured in this repository. The release workflow refuses a production signing policy without `UPDATE_EXPECTED_PUBLISHER` and refuses an unsigned publication while that value is set. Until maintainers configure the publisher and activate SignPath, `SIGNPATH_SIGNING_POLICY_SLUG` must be explicitly set to `unsigned` to publish legacy unsigned releases; an unset value fails the workflow. Existing installed releases do not contain this verifier or publisher policy, so the first bootstrap upgrade remains dependent on the existing GitHub/TLS trust path; no client-side change can retroactively authenticate those legacy binaries.

## Manual checks

```powershell
Get-AuthenticodeSignature .\ThreadPilot.exe
Get-FileHash .\ThreadPilot.exe -Algorithm SHA256
```

See the [code-signing policy](CODE_SIGNING_POLICY.md) for scope, approvals, and incident handling.
