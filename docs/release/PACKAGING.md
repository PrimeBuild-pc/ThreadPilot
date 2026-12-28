# Packaging and Distribution Guide

This document describes the current production packaging and distribution contract for ThreadPilot releases.

## Prerequisites

- Windows 11 build machine (or GitHub Actions `windows-latest`)
- .NET SDK 8.0.400 or a later 8.0 version (`global.json`)
- Visual Studio C++ build tools, for `tp.exe` (Native AOT)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) with `iscc.exe` in the PATH, for the installer
- SignPath production access and protected workflow configuration when signing a public release

## Validating packages

None of the local checks needs a tag, a secret or a publication.

### On your PC

Replace `<version>` with the version in `ThreadPilot.csproj`.

| Check | Command | It worked when |
|---|---|---|
| Installer | `build/build-installer.ps1 -Version <version>` | `artifacts/release/installer/ThreadPilot_v<version>_Setup.exe` exists |
| Portable ZIP | `build/build-release.ps1 -Version <version>` | `Installer/Output/v<version>/ThreadPilot_v<version>_Portable.zip` contains `ThreadPilot.exe`, `tp.exe` and `uninstall.bat` |
| WinGet manifests | [below](#winget-manifest-generation) | three YAML files with the right version, URL and SHA-256 |
| Chocolatey package | [below](#chocolatey-validation-and-publish), with `-DryRun` | `threadpilot.<version>.nupkg` exists and the output says "without push" |
| Store MSIX | [`packaging/msix/README.md`](../../packaging/msix/README.md) | the script ends without errors; needs the exact SDK versions in `packaging/msix/identity.json` |

Test the installer in Windows Sandbox or a virtual machine, not on your everyday system.

### On GitHub

| Workflow | Who | How |
|---|---|---|
| [`ci-devsecops.yml`](../../.github/workflows/ci-devsecops.yml) | everyone | runs on each pull request: formatting, build, tests, dependency audit, secret scan |
| [`release.yml`](../../.github/workflows/release.yml), dry run | maintainer | **Run workflow** with `dry_run_publish` = `true` (the default). It publishes nothing, but it signs with the SignPath test certificate and stops without the `SIGNPATH_API_TOKEN` secret, so it does not work on a fork |
| [`store-package-preview.yml`](../../.github/workflows/store-package-preview.yml) | maintainer | runs only for the owner, on `main` of this repository |
| Release tag, SignPath production signing, WinGet, Chocolatey push, Store submission | maintainer | need protected credentials |

After a `release.yml` dry run, inspect these **CI artifacts** on the run page:

- `release-installer`, `release-portable` and `release-checksums`: the hashes in `SHA256SUMS.txt` must match the two files.
- `winget-manifests`: version, URL and SHA-256.
- `release-packages` and `sbom`: internal build output and dependency list.

The run is good when `build` and `smoke-test` are green and the `release` job is skipped. For the Store preview, the artifact `store-preview-<commit>` holds one `*-Store.msix` and its matching `SHA256SUMS.txt`.

CI artifacts expire and are for checking only. What users download is listed in [Release Asset Contract](#release-asset-contract).

Checks that need a person (Store installation, updates, uninstall) are tracked in [#163](https://github.com/PrimeBuild-pc/ThreadPilot/issues/163).

## Publish Profiles

The repository provides two publish profiles under `Properties/PublishProfiles`:

- `WinX64-SingleFile.pubxml`
- `WinX64-ReadyToRun.pubxml`

Shared packaging defaults are in `Directory.Publish.props`.

## Build Variants

Release baseline requirements:

- Executable manifest: `app.manifest` (`asInvoker`) for installed and portable builds, which elevate themselves at startup; `app.store.manifest` (`requireAdministrator`) for the Store build. See [the design note](../design/uac-free-launch.md).
- Inno Setup compile warnings target: 0.
- Build and test stages must pass before packaging.

### 1) Self-contained Single-file

```powershell
dotnet publish ThreadPilot.csproj -c Release -p:PublishProfile=WinX64-SingleFile
```

Output folder:

- `artifacts/release/singlefile/`

### 2) Inno Setup Installer (primary)

```powershell
powershell -ExecutionPolicy Bypass -File build/build-installer.ps1 -Version <version>
```

The script publishes `ThreadPilot.exe` and `tp.exe` again before it calls ISCC, so the installer never contains stale files.

The installer now uses Inno Setup native dynamic theming (`WizardStyle=modern dynamic windows11`) and follows the current Windows light/dark preference at startup.

Optional override for QA/troubleshooting (run the script above first: ISCC needs both executables in `singlefile`):

```powershell
iscc /DMyWizardStyle="modern dark windows11" /DMyAppVersion=<version> /DMyAppSourceDir="..\\artifacts\\release\\singlefile" Installer/setup.iss
```

Output folder:

- `artifacts/release/installer/`

### 3) ReadyToRun (folder deployment)

```powershell
dotnet publish ThreadPilot.csproj -c Release -p:PublishProfile=WinX64-ReadyToRun
```

Output folder:

- `artifacts/release/readytorun/`

## Code Signing

The release workflow submits application executables and the installer to SignPath when `SIGNPATH_SIGNING_POLICY_SLUG` selects a signing policy. The signing key remains with SignPath; do not add PFX files or private signing keys to the repository or runner. The explicit `unsigned` policy skips signing and labels the release accordingly. Production signing is not considered active until the production certificate and policy have been configured and tested.

The workflow generates the public portable archive and `SHA256SUMS.txt` after the signing stage. The manifest contains hashes for the final public installer and portable ZIP, but it is not detached-signed. See the [release signing guide](../RELEASE_SIGNING.md) for the updater's current limitations and the maintainer prerequisites for enforcing the production publisher identity.

## Recommended Release Sequence

1. `dotnet restore`
2. `dotnet build ThreadPilot_1.sln --configuration Release`
3. `dotnet test Tests/ThreadPilot.Core.Tests/ThreadPilot.Core.Tests.csproj --configuration Release --collect:"XPlat Code Coverage" --settings "Tests/ThreadPilot.Core.Tests/coverlet.runsettings" --results-directory TestResults`
4. Publish Single-file and ReadyToRun profiles, and `tp.exe` (`build/publish-tp.ps1`)
5. Build Inno Setup installer from Single-file output
6. Sign the application executables and installer through SignPath when the release policy requires it
7. Build the public portable archive from the final signed executable
8. Generate SHA-256 checksums from the final installer and portable archive
9. Generate winget manifests and upload release artifacts

## Release Asset Contract

The release workflow publishes these public GitHub release assets:

- `ThreadPilot_v<version>_Setup.exe` (Inno Setup installer)
- `ThreadPilot_v<version>_Portable.zip` (portable deployment)
- `SHA256SUMS.txt` (checksums for public assets)

ReadyToRun and single-file build outputs are internal CI validation artifacts only. They are not uploaded as public GitHub release assets.

Generated winget manifest YAML files and `manifest.spdx.json` are internal workflow artifacts only. They are retained for channel submission and release provenance, but they are not uploaded as public GitHub release assets.

Prefer the release page over hardcoded asset URLs:

- `https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest`

## Package Channel Alignment

Use GitHub release as the source of truth for version alignment:

- Publish GitHub release `vX.Y.Z` first.
- Ensure winget/chocolatey metadata references the same `X.Y.Z`.
- Ensure package URLs point to assets under the same GitHub tag.

Channel behavior:

- Chocolatey packages can be temporarily hidden from normal search while moderation/verification is pending or failed.
- Winget packages are discoverable only after the manifest is accepted in microsoft/winget-pkgs and clients refresh sources.

Current workflow scope:

- `.github/workflows/release.yml` builds release artifacts, generates winget manifests from the version/tag/installer URL/SHA, and uploads those manifests as artifacts.
- It automatically submits a PR to `microsoft/winget-pkgs` when release succeeds and winget secrets are configured.
- `.github/workflows/publish-chocolatey.yml` validates Chocolatey packaging and can publish to the Chocolatey community feed, but it only runs through manual `workflow_dispatch`.
- Tagged public releases fail if winget publication secrets are missing; only manual `workflow_dispatch` dry-runs may skip winget publication.
- Chocolatey publication is intentionally decoupled from tagged public releases because older package versions can remain in Chocolatey moderation. Run it manually only after previous ThreadPilot versions clear moderation.

## winget Manifest Generation

The release workflow no longer depends on a precommitted folder under `winget/manifests/.../<version>`.

Generate manifests locally with:

```powershell
./build/generate-winget-manifests.ps1 `
  -Version "1.4.0" `
  -Tag "v1.4.0" `
  -InstallerUrl "https://github.com/PrimeBuild-pc/ThreadPilot/releases/download/v1.4.0/ThreadPilot_v1.4.0_Setup.exe" `
  -InstallerSha256 "<sha256>" `
  -OutputRoot "winget-manifests"
```

Expected output:

- `winget-manifests/PrimeBuild.ThreadPilot.yaml`
- `winget-manifests/PrimeBuild.ThreadPilot.locale.en-US.yaml`
- `winget-manifests/PrimeBuild.ThreadPilot.installer.yaml`

Validation checklist:

- files exist
- `PackageIdentifier` is `PrimeBuild.ThreadPilot`
- `PackageVersion` matches the release version
- installer URL and SHA are populated

Required repository secrets for full channel automation:

- `WINGET_GITHUB_TOKEN`: PAT with permission to push to your `winget-pkgs` fork and create PRs.
- `WINGET_FORK_OWNER`: GitHub username/org that owns your `winget-pkgs` fork.
- `CHOCOLATEY_API_KEY`: API key for `https://push.chocolatey.org/`. Required only by the manual Chocolatey workflow when `publish=true`.

If winget secrets are missing on a tagged public release, the release workflow fails by policy instead of staying ambiguously green. Missing Chocolatey credentials do not block GitHub release creation.

## Chocolatey Validation and Publish

Chocolatey publishing is manual. Use it after the GitHub release exists and after previous ThreadPilot package versions have cleared Chocolatey moderation.

Manual workflow:

1. Open GitHub Actions.
2. Select `Publish Chocolatey`.
3. Run workflow with `tag=vX.Y.Z`.
4. Use `publish=false` to validate/package only.
5. Use `publish=true` to push to Chocolatey, with `CHOCOLATEY_API_KEY` configured.

The workflow downloads `ThreadPilot_vX.Y.Z_Setup.exe` from the existing GitHub release, runs `build/publish-chocolatey.ps1` in dry-run mode first, and uploads `.nupkg`, metadata JSON, and logs as workflow artifacts.

Local packaging-only validation:

```powershell
./build/publish-chocolatey.ps1 `
  -Version "1.4.0" `
  -Tag "v1.4.0" `
  -InstallerPath ".\artifacts\release\installer\ThreadPilot_v1.4.0_Setup.exe" `
  -DryRun `
  -PackageOutputDirectory ".\artifacts\choco-dryrun" `
  -MetadataOutputPath ".\artifacts\choco-dryrun\chocolatey-package-metadata.json"
```

Expected outputs:

- `threadpilot.<version>.nupkg`
- `chocolatey-package-metadata.json`

The metadata JSON captures:

- resolved installer URL
- installer SHA256
- package path
- release notes URL
- whether publication was attempted
- dry-run / no-push result

Public publish path:

```powershell
./build/publish-chocolatey.ps1 `
  -Version "1.4.0" `
  -Tag "v1.4.0" `
  -InstallerPath ".\artifacts\release\installer\ThreadPilot_v1.4.0_Setup.exe" `
  -ApiKey "<chocolatey-api-key>"
```

Moderation note:

- A successful `choco push` means the package was submitted to Chocolatey.
- It does not guarantee immediate discoverability in search results.
- Moderation delay is an external queue, not automatically evidence of a repo or workflow failure.
- Do not run the manual publish workflow for a new version while prior ThreadPilot versions are still blocked or pending in Chocolatey moderation.

## CI/CD

The release workflow (`.github/workflows/release.yml`) now builds:

- Inno Setup installer (`.exe`) as primary installer artifact
- Portable package (ZIP) as public distribution
- ReadyToRun build output for internal CI validation only
- SHA-256 checksum manifest for public assets
- SignPath signing of release executables and installer when a signing policy is configured
