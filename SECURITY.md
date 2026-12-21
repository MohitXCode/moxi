# Security Policy

## Supported Versions

Moxi is currently in **Pre-Alpha (`0.1.0-dev`)**. There are no stable public releases yet.

| Version | Supported |
| --- | --- |
| `0.1.0-dev` (main branch) | Best-effort fixes during pre-alpha development |

Once stable releases begin, this table will be updated to reflect the supported release lines.

## Reporting a Vulnerability

**Do not report security vulnerabilities through public GitHub issues, pull requests, or discussions.**

To report a vulnerability privately:

1. Open a private draft advisory using GitHub's **Private Vulnerability Reporting** feature on the repository's **Security** tab (`Security -> Report a vulnerability`).
2. Include a clear description of the issue, affected version/commit, steps to reproduce, and potential impact.
3. Attach a minimal proof of concept if available.

> **Maintainer note:** Enable **Private vulnerability reporting** in GitHub repository settings (see [docs/maintainers/repository-settings.md](docs/maintainers/repository-settings.md)) before making the repository public.

## Handling Sensitive Information

When sharing logs, screenshots, or reproduction details:

- Redact personal file paths, usernames, environment variables, tokens, and credentials.
- Never include private clipboard contents or unrelated personal files.

## Security Update Policy

- Confirmed vulnerabilities affecting supported versions will be fixed in a dedicated patch commit and documented in `CHANGELOG.md` once a fix is available.
- Credit will be given to reporters who wish to be acknowledged after remediation.
- Specific response-time SLAs are not guaranteed during pre-alpha development, as maintenance is performed on a best-effort basis.
