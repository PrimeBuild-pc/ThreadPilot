# Contributing to ThreadPilot

Thanks for helping improve ThreadPilot.

## Before You Start
- Search existing issues before opening a new one.
- Keep pull requests scoped to a single concern.
- For security issues, do not open a public issue. Follow the process in [SECURITY.md](SECURITY.md).

## Development Setup
You need Windows 11, Git and the **.NET 8 SDK, 8.0.400 or a later 8.0 version** ([global.json](../global.json) selects it even when newer major versions are installed). No secrets or credentials are needed.

Restore, build and test a clean checkout, with the same solution and test project as CI:

```powershell
git clone https://github.com/PrimeBuild-pc/ThreadPilot.git
cd ThreadPilot
dotnet restore ThreadPilot_1.sln
dotnet build ThreadPilot_1.sln --configuration Release
dotnet test Tests/ThreadPilot.Core.Tests/ThreadPilot.Core.Tests.csproj --configuration Release
```

It worked when the build ends with 0 errors and no test fails. CI also builds Debug.

The tests pass in a normal terminal and in an administrator one, and do not change the power plans or settings of the PC.

The formatting check is only advisory in CI, because older files still have differences. Check just the files you changed:

```powershell
dotnet format ThreadPilot_1.sln --verify-no-changes --include path/to/YourFile.cs
```

Run the application (it asks for administrator rights):

```powershell
dotnet run --project ThreadPilot.csproj --configuration Release
```

Changing the installer, the portable ZIP or a package? See [Validating packages](release/PACKAGING.md#validating-packages).

## Branch and Commit Guidelines
- Use short-lived feature branches.
- Use clear commit messages in imperative mood.
- Keep history clean and avoid unrelated formatting churn.

## Branch Policy
- `main` is protected: no direct pushes.
- Pull requests into `main` require at least 1 approval.
- All required CI checks must pass before merge.
- Branch naming must follow one of these prefixes:
   - `feat/`
   - `fix/`
   - `perf/`
   - `chore/`
   - `release/`
- Commit messages should follow Conventional Commits:
   - `feat: ...`
   - `fix: ...`
   - `perf: ...`
   - `docs: ...`
   - `chore: ...`

## Pull Request Checklist
- I built the solution successfully in Debug and Release.
- I ran tests and validated impacted features.
- I updated documentation for any user-facing or architectural changes.
- I validated no credentials or secrets were introduced.
- I included risk notes for any changes touching elevation, process control, or power plans.
- I did not vendor scanner binaries/docs (for example `gitleaks-bin`); security tools must run from CI runtime downloads.

## Coding Standards
- Follow existing MVVM and DI patterns.
- Prefer async APIs and avoid blocking calls on UI paths.
- Add XML documentation comments for public APIs.
- Keep classes cohesive and avoid mixing UI logic with system logic.

## Testing Expectations
- Add unit tests for new logic when feasible.
- Add or update integration checks for process and power plan workflows.
- Validate behavior on Windows 11; Windows 10 is best effort.

## Artifact Cleanup Policy

Before committing, ensure local/generated artifacts are not staged.

- AI workspace artifacts: `.kilo/`, `.roo/`, `.cursor/`, `.continue/`, `.aider*/`
- Build artifacts: `bin/`, `obj/`, `artifacts/` generated outputs
- Logs/temp: `*.log`, `*.tmp`, `checkpoint*/`

If an artifact is accidentally tracked, remove it from index without deleting local copy:

- `git rm --cached <path>`

Then update `.gitignore` when needed.

Optional local enforcement:

- `./build/install-git-hooks.ps1`

This enables the repository pre-commit hook (`.githooks/pre-commit.ps1`) that blocks common artifact patterns and large files.

## Security Tooling Policy

- Do not commit third-party security scanner binaries, archives, or copied upstream documentation.
- Secret scanning and dependency/security tools must be installed at CI runtime from trusted release sources.
- If scanner test vectors trigger GitHub Secret Scanning alerts, remove vendored artifacts and close alerts with documented rationale.
