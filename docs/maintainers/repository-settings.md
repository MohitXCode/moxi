# Recommended GitHub Repository Settings

These settings cannot be applied from inside the repository files and should be configured by the maintainer on GitHub after pushing:

## Branch Protection (`main`)

- Require a pull request before merging (at least 1 approval once multiple maintainers exist).
- Require status checks to pass before merging:
  - `Build, Format, Audit, and Test` (`.github/workflows/ci.yml`)
  - `Analyze (C#)` (`.github/workflows/codeql.yml`)
  - `Review dependency changes` (`.github/workflows/dependency-review.yml`)
- Require conversation resolution before merging.
- Block force pushes and branch deletion.
- Enable **Require review from Code Owners** only after replacing placeholder comments in `.github/CODEOWNERS` with verified GitHub handles.

## Security & Privacy

- Enable **Private vulnerability reporting** (`Security -> Code security`).
- Enable **Dependabot alerts** and **Dependabot security updates**.
- Enable **Dependency graph**.
- Enable **Secret scanning** and **Push protection** (if available for the repo).

## Community & Merge Settings

- Enable **GitHub Discussions** for community Q&A and feature ideas.
- Set repository topics (e.g., `windows`, `dotnet`, `wpf`, `desktop`, `productivity`, `open-source`, `notch`).
- Prefer **Squash and merge** for clean commit history aligned with Conventional Commits.
- Enable **Automatically delete head branches** after merge.
