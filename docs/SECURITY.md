# Security Policy

## Supported Versions
| Version | Supported |
| --- | --- |
| Latest stable (1.7.x) | Yes |
| Older versions | No, please update |

## Reporting a Vulnerability
If you discover a security issue, do not disclose it publicly before a fix is available.

1. Open a private security advisory in GitHub Security tab.
2. Include reproduction steps, impact assessment, and affected versions.
3. If possible, include logs, stack traces, and a minimal proof of concept.

## Response Targets
- Initial acknowledgment: within 72 hours.
- Triage decision: within 7 days.
- Fix timeline: based on severity and exploitability.

## Scope Notes
ThreadPilot includes privileged operations for process and power management.
Please prioritize reports involving:
- elevation and privilege boundaries,
- process manipulation safety,
- command execution and input validation,
- configuration parsing and path handling.

## Privilege Model

- The application works only with administrator privileges. The Store build asks Windows for them in its manifest (`requireAdministrator`). In the installed and portable builds (`asInvoker`) a non-elevated copy only hands over to an elevated one and exits.
- Elevated operations are still validated through security checks before execution.

## UAC Elevation Strategy

- UAC prompt is startup-scoped.
- Installed build with Start with Windows on: two scheduled tasks per user, `ThreadPilot_Launch_<SID>` and `ThreadPilot_Startup_<SID>`, open the app elevated without a prompt. They run a short broker in `ThreadPilot.exe` as SYSTEM, which starts the app with the user's own elevated token and an environment the user cannot change, then ends. Only administrators can change the tasks. They are registered only for an exe inside Program Files, take no arguments from the caller, and are removed when Start with Windows is turned off.
- Any program of the same user can run the launch task, but it only opens ThreadPilot. See [the design note](design/uac-free-launch.md).
- **Versions up to 1.11.0 (installed build) with Start with Windows on** have a weakness: their tasks start the app with the user's own environment, so a malicious program already running as that user could gain administrator rights without a prompt. Update, which replaces the tasks, or turn Start with Windows off, which removes them.
- Portable builds never get a task and always show the UAC prompt.
- Elevated operations are validated before execution through security checks.
- Security audit entries are emitted for allowed and denied elevated actions.

## Process Manipulation Safeguards

- Critical process denylist enforcement blocks protected targets (`System`, `csrss`, `lsass`, `wininit`).
- Security validation is enforced in process mutation paths (priority/affinity/registry-priority operations).
- Logging inputs are sanitized to reduce log-injection risk.

## Known Limitations

- Some legacy interop paths still require incremental hardening of error-code diagnostics.
- Compatibility smoke validation remains a release-candidate activity across supported Windows versions.
- Dependency updates are managed in controlled waves to reduce regression risk.

## Disclosure Process
We follow coordinated disclosure:
- confirm report,
- reproduce and triage,
- fix and validate,
- publish release notes and mitigation guidance.
