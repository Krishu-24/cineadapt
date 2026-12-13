# Security policy

CineAdapt parses untrusted media files, so security reports are very welcome.

## Reporting a vulnerability

Please **do not open a public issue**. Use GitHub's [private vulnerability reporting](https://github.com/Krishu-24/cineadapt/security/advisories/new) and include:

- what an attacker could do (for example, a crafted MKV escaping the sandbox),
- steps or a minimal file to reproduce (generated test files only, never copyrighted media),
- the CineAdapt commit and Windows version.

You should get a first reply within 7 days. Fixes are released as soon as they are ready, and reporters are credited unless they prefer otherwise.

## Supported versions

Only the latest release and `main` receive fixes while CineAdapt is pre-1.0.

## Security design

- Media is decoded in a separate **AppContainer** process with no network capability, no file-system access beyond one read-only handle to the selected movie, job-object memory and process limits, and a heartbeat.
- mpv runs with configuration, scripts, external files and embedded fonts disabled; its IPC is a private, inherited pipe, never a socket.
- Third-party binaries are pinned by SHA-256, verified before launch and locked against replacement while running; an optional signed lock is supported.

Full threat model: [docs/SECURITY.md](docs/SECURITY.md) and [docs/WINDOWS-ARCHITECTURE.md](docs/WINDOWS-ARCHITECTURE.md).
