# Releasing NEXUS

This guide is for publishing a new NEXUS version to GitHub Releases so users can download it and the in-app update check (on startup, in Settings, and in the command palette) can find it.

## Version naming and order

NEXUS uses `MAJOR.MINOR.PATCH` in release order, starting at `1.0.0`:

- **MAJOR** (`2.0.0`): breaking changes or a large redesign.
- **MINOR** (`1.1.0`): new features, backwards compatible.
- **PATCH** (`1.0.1`): bug fixes only.

Use these exact forms so every release sorts the same way:

| Item | Form | Example |
| --- | --- | --- |
| Release title | `NEXUS X.Y.Z` | `NEXUS 1.0.0` |
| Git tag | `vX.Y.Z` | `v1.0.0` |
| Installer file | `NEXUS-Setup-X.Y.Z.exe` | `NEXUS-Setup-1.0.0.exe` |
| Portable file | `NEXUS-win-x64.zip` | `NEXUS-win-x64.zip` |
| Workflow input | `X.Y.Z` (no `v`) | `1.0.0` |

Number releases in one line: `1.0.0`, `1.0.1`, `1.1.0`, `2.0.0`. Do not skip backwards, reuse a number, or put `v` in the release title or workflow input. Older `0.x` releases stay as they are so update checks and download links keep working.

## Before you publish

1. Make sure the changes are merged into the default branch (`main`) and the **Build NEXUS (Windows x64)** workflow passes on it.
2. Check that the repository allows release writes: **Settings → Actions → General → Workflow permissions** must allow **Read and write permissions** for the workflow token. Without this, the release step is denied.
3. Update `CHANGELOG.md` with a new section for the version.
4. Optional: update `<Version>` in `src/Nexus.App/Nexus.App.csproj` and the fallback version in `installer/NEXUS.iss`, `scripts/build-installer.ps1`, `src/Nexus.App/app.manifest` and the version fallback in `src/Nexus.App/wwwroot/js/views/settings.js`. The release workflow overrides the app and installer version with the number you enter, so this is not strictly required.

## Option A — One-click release from GitHub (recommended)

1. Open the repository on GitHub.
2. Go to **Actions → Publish NEXUS Release**.
3. Click **Run workflow**.
4. Select the branch `main`.
5. Enter the version **without** the `v` prefix, for example `1.0.0`.
6. Leave **Mark as a pre-release** off for a normal release.
7. Click **Run workflow**.

The workflow does all of the following:

- Validates the version number (`X.Y.Z`).
- Restores, builds and runs the unit tests.
- Publishes the self-contained Windows x64 app with the entered version.
- Creates `NEXUS-win-x64.zip`.
- Installs Inno Setup and builds `NEXUS-Setup-<version>.exe`.
- Creates the tag `v<version>` at the built commit and names the release `NEXUS <version>`.
- Publishes a GitHub Release with both files attached and generates release notes.

When it finishes, open the **Releases** page to check the assets and notes. Users can download the installer or portable ZIP. The in-app update check reads the latest non-prerelease release.

### Pre-releases

If you turn on **Mark as a pre-release**, GitHub marks the release as a pre-release. The release page works, but the in-app update check ignores it because `/releases/latest` skips pre-releases.

## Option B — Publish from a version tag

If you prefer git tags:

1. Update `<Version>` in `src/Nexus.App/Nexus.App.csproj` (and the fallback version in `installer/NEXUS.iss`, `scripts/build-installer.ps1`, `src/Nexus.App/app.manifest` and `src/Nexus.App/wwwroot/js/views/settings.js`) to the new version.
2. Commit and push the change.
3. Create and push the matching tag:

   ```powershell
   git tag v1.0.1
   git push origin v1.0.1
   ```

The **Build NEXUS (Windows x64)** workflow runs on the tag, builds the app, ZIP and installer, and publishes the GitHub Release for that tag.

Do not run both options for the same version. If you re-run the release workflow for a version whose tag and release already exist, the GitHub release action updates the existing release assets.

## Local check before publishing

Run these on Windows before you publish:

```powershell
dotnet test tests/Nexus.App.Tests/Nexus.App.Tests.csproj -c Release
```

Build the app, then run the UI smoke test against the published build. It uses a temporary data folder and never touches real NEXUS data:

```powershell
dotnet publish src/Nexus.App/Nexus.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false -o publish/NEXUS
bun scripts/ui-smoke.mjs publish/NEXUS/NEXUS.exe
```

The smoke test prints `<passed>/<total> checks passed` (the count grows as checks are added). All checks must pass.

## Troubleshooting

- **Release step fails with 403 / Resource not accessible by integration**: allow **Read and write permissions** under **Settings → Actions → General → Workflow permissions**.
- **Actions stays queued**: on a private repository, check billing and the Actions spending limit. Public repositories use standard GitHub-hosted Windows runners for free.
- **Installer step fails**: the workflow installs Inno Setup with Chocolatey on the Windows runner. Check the **Build installer** log for the failing step.
- **In-app update check says "No published release found"**: no non-prerelease GitHub Release exists yet, or all releases are marked as pre-releases.
- **Users see "Windows protected your PC"**: the installer and exe are not code-signed. This is expected. Users choose **More info → Run anyway**, or you can sign builds with a code-signing certificate in the future.
