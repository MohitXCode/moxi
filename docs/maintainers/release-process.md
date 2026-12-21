# Release Process

Releases follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html) and are kept under maintainer control.

## Automated Draft Workflow

The `.github/workflows/release.yml` workflow triggers on tags matching `v*.*.*`:

1. Validates the semantic version tag and detects pre-release suffixes (e.g., `-alpha.1`, `-beta.1`).
2. Restores, builds in `Release`, and runs all automated tests.
3. Calls `scripts/package.ps1` to publish `win-x64` artifacts and generate a `.sha256` checksum.
4. Creates a **draft** GitHub Release with auto-generated release notes and attached ZIP + checksum files.

Maintainers manually review the draft, verify checksums and release notes, and click **Publish**.

## Pre-Release Checklist

- [ ] Confirm `main` CI and CodeQL checks are green.
- [ ] Update `CHANGELOG.md` (move `[Unreleased]` entries to the new version section).
- [ ] Test the packaged ZIP manually on Windows 10 and Windows 11.
- [ ] Tag the release commit (`git tag -a vX.Y.Z -m "vX.Y.Z"`) and push the tag when ready.

## Code Signing (Planned)

Unsigned Windows binaries may trigger SmartScreen warnings. Before public beta/1.0, maintainers should evaluate Authenticode code signing (e.g., via Azure Trusted Signing or an open-source signing program) stored exclusively in GitHub Actions secrets/environments. Never commit certificates or private keys to the repository.
