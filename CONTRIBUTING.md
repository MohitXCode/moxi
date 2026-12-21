# Contributing to Moxi

Thank you for your interest in contributing to Moxi. Contributions of code, tests, documentation, bug reports, and design feedback are welcome.

By participating in this project, you agree to abide by the [Code of Conduct](CODE_OF_CONDUCT.md).

## Before You Start

- Search existing issues and pull requests to avoid duplicate work.
- For significant features or architectural changes, open an issue first to discuss scope and alignment with Moxi's lightweight, local-first philosophy.
- Never open a public issue for a security vulnerability. See [SECURITY.md](SECURITY.md).

## Local Development Setup

Follow [docs/development/setup.md](docs/development/setup.md) to install prerequisites and restore packages.

Quick check:

```powershell
./scripts/setup.ps1
./scripts/build.ps1 -Configuration Debug
./scripts/test.ps1 -Configuration Debug
```

## Contribution Workflow

1. Fork the repository and create a branch from `main`.
2. Make focused, minimal changes that solve one clear problem.
3. Add or update unit/integration tests for new or changed behavior.
4. Update documentation and `CHANGELOG.md` (under `[Unreleased]`) when relevant.
5. Verify formatting, build, and tests locally.
6. Open a pull request using the PR template.

## Branch Naming Conventions

Use short, lowercase, hyphen-separated names with a clear prefix:

- `feat/<short-description>` — new features or widgets
- `fix/<short-description>` — bug fixes
- `docs/<short-description>` — documentation changes
- `refactor/<short-description>` — internal refactoring without behavior changes
- `chore/<short-description>` — CI, dependencies, tooling, or maintenance

## Commit Message Guidelines

Follow [Conventional Commits](https://www.conventionalcommits.org/):

```text
<type>(<optional-scope>): <imperative summary>
```

Examples:

- `feat(widgets): add focus timer descriptor`
- `fix(app): collapse notch on Escape key`
- `docs(architecture): clarify multi-monitor coordinate handling`
- `chore(deps): update CommunityToolkit.Mvvm`

## Coding Standards

- Follow the repository `.editorconfig` and [docs/development/coding-standards.md](docs/development/coding-standards.md).
- Keep `Moxi.Core` platform-agnostic (no WPF or Win32 dependencies).
- Manage NuGet package versions centrally in `Directory.Packages.props`.
- Avoid suppressing compiler or analyzer warnings without a brief inline justification.

## Testing Expectations

- New non-trivial logic in `Moxi.Core` should include unit tests in `tests/Moxi.UnitTests`.
- Persistence, widget registration, or platform integration changes should include tests in `tests/Moxi.IntegrationTests`.
- Tests must be deterministic and runnable independently.
- State clearly in your PR which commands you ran and if any checks could not be executed locally.

## Documentation Requirements

- Keep links relative and verify they resolve inside the repository.
- Clearly distinguish implemented features from planned ones.
- Follow a single authoritative location for each topic; link instead of duplicating.

## Bug Reports and Feature Proposals

- Use the structured issue forms in `.github/ISSUE_TEMPLATE/`.
- For bug reports, remove private clipboard content, personal file paths, and sensitive information before posting logs or screenshots.

## Review Expectations

Maintainers review pull requests for correctness, scope, architecture boundaries, privacy impact, accessibility, and test coverage. Reviews are done on a best-effort basis by maintainers.
