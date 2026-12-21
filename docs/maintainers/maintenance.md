# Maintenance Guide

## Dependencies

- Dependabot checks NuGet packages and GitHub Actions weekly (`.github/dependabot.yml`).
- Keep all NuGet versions in `Directory.Packages.props` and reflect additions/removals in `THIRD_PARTY_NOTICES.md`.
- Periodically review pinned GitHub Actions commit SHAs when Dependabot proposes updates.

## Issue & PR Triage

- Label incoming issues (`bug`, `enhancement`, `documentation`, `good first issue`, `help wanted`).
- Redirect security reports posted publicly to private reporting (see [SECURITY.md](../../SECURITY.md)).
- Keep PRs small and focused; close stale or out-of-scope proposals politely with a brief rationale.

## Documentation Hygiene

- Keep one authoritative location for each topic and use relative links.
- Verify that `README.md`, `ROADMAP.md`, and `CHANGELOG.md` accurately reflect implemented vs. planned state.
- Check for broken links and stale command examples when changing scripts or project layouts.
