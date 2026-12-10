# Repository

[All projects](README.md) · [Reading guide](../repository-guide.md)

## .config

| File | How to read it |
|---|---|
| [dotnet-tools.json](../../.config/dotnet-tools.json) | Pins command-line tools restored by dotnet tool restore. |

## Repository root

| File | How to read it |
|---|---|
| [.editorconfig](../../.editorconfig) | Editor formatting and style suggestions shared across the solution. |
| [.gitignore](../../.gitignore) | Names and paths Git should leave out of the working tree index. |
| [CONTRIBUTING.md](../../CONTRIBUTING.md) | Contributing to Stream Studio |
| [Directory.Build.props](../../Directory.Build.props) | Shared build settings, product version and dependency-audit policy. |
| [Directory.Packages.props](../../Directory.Packages.props) | Central versions for NuGet dependencies across projects. |
| [LICENSE](../../LICENSE) | Full license text for Stream Studio. |
| [MANUAL.md](../../MANUAL.md) | Stream Studio manual |
| [NuGet.Config](../../NuGet.Config) | Configures the package sources used by restore. |
| [PRIVACY.md](../../PRIVACY.md) | Privacy notice |
| [PRODUCT.md](../../PRODUCT.md) | Product |
| [README.md](../../README.md) | Stream Studio |
| [SECURITY.md](../../SECURITY.md) | Security |
| [StreamStudio.slnx](../../StreamStudio.slnx) | Solution manifest: lists projects opened and built together. |
| [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md) | Third-party notices |
| [global.json](../../global.json) | Selects the solution test runner. |

## .github

| File | How to read it |
|---|---|
| [CODEOWNERS](../../.github/CODEOWNERS) | Maps repository paths to reviewers. |
| [PULL_REQUEST_TEMPLATE.md](../../.github/PULL_REQUEST_TEMPLATE.md) | Checklist for explaining a change and supplying validation and screenshots for review. |
| [dependabot.yml](../../.github/dependabot.yml) | Dependency update schedules and package ecosystems. |

## .github/ISSUE_TEMPLATE

| File | How to read it |
|---|---|
| [bug_report.yml](../../.github/ISSUE_TEMPLATE/bug_report.yml) | GitHub issue form: Bug report. |
| [config.yml](../../.github/ISSUE_TEMPLATE/config.yml) | Configures the GitHub issue chooser. |
| [feature_request.yml](../../.github/ISSUE_TEMPLATE/feature_request.yml) | GitHub issue form: Feature request. |

## .github/workflows

| File | How to read it |
|---|---|
| [ci.yml](../../.github/workflows/ci.yml) | GitHub workflow: Build and test. |
| [codeql.yml](../../.github/workflows/codeql.yml) | GitHub workflow: CodeQL. |
| [dependency-review.yml](../../.github/workflows/dependency-review.yml) | GitHub workflow: Dependency review. |
| [install-latest.yml](../../.github/workflows/install-latest.yml) | GitHub workflow: Install Stream Studio. |
| [main_streamstudiowebhook.yml](../../.github/workflows/main_streamstudiowebhook.yml) | GitHub workflow: Build and deploy dotnet core project to Azure Function App - streamstudiowebhook. |
| [release.yml](../../.github/workflows/release.yml) | GitHub workflow: Release. |

## .impeccable/surfaces

| File | How to read it |
|---|---|
| [eamstudio-app-components-pages-news-razor.md](../../.impeccable/surfaces/eamstudio-app-components-pages-news-razor.md) | Design record; see the target and decisions in the file. |

## build

| File | How to read it |
|---|---|
| [ReelForgeBridge.ts](../../build/ReelForgeBridge.ts) | Start with: importRecording; importSounds; applyPlan. |
| [ReelForgeCaptionGuards.ts](../../build/ReelForgeCaptionGuards.ts) | Added to ReelForge's captions engine by build\\reelforge.ps1; it isn't part of the editor's own source. |
| [ReelForgeEntry.ts](../../build/ReelForgeEntry.ts) | Loads the editor entry point and the Stream Studio bridge in the bundled video editor. |
| [azure-cloud-library.ps1](../../build/azure-cloud-library.ps1) | Provisions the optional cloud library in the operator’s Azure subscription. |
| [github-security.ps1](../../build/github-security.ps1) | Checks and configures repository security settings; intended for the repository owner. |
| [install-latest.ps1](../../build/install-latest.ps1) | Downloads, verifies and installs a published Stream Studio release for the current Windows user. |
| [make-icon.ps1](../../build/make-icon.ps1) | Generates the Windows app and tray icon assets. |
| [package.ps1](../../build/package.ps1) | Publishes and packages the desktop app and engine as a Windows installer and portable archive. |
| [reelforge.ps1](../../build/reelforge.ps1) | Prepares the pinned ReelForge editor and builds the assets bundled with Stream Studio. |
| [repository-atlas.mjs](../../build/repository-atlas.mjs) | Builds these pages from tracked files; --check detects stale output. |

## contracts/creator-library

| File | How to read it |
|---|---|
| [README.md](../../contracts/creator-library/README.md) | Creator library contract |

## contracts/creator-library/v1

| File | How to read it |
|---|---|
| [asset.v1.schema.json](../../contracts/creator-library/v1/asset.v1.schema.json) | JSON Schema: creator-library Asset v1; defines permitted fields and validation rules. |
| [project-revision.v1.fixture.json](../../contracts/creator-library/v1/project-revision.v1.fixture.json) | Example creator-library revision for contract validation. |
| [project-revision.v1.schema.json](../../contracts/creator-library/v1/project-revision.v1.schema.json) | JSON Schema: ReelForge ProjectRevision v1; defines permitted fields and validation rules. |

## docs

| File | How to read it |
|---|---|
| [repository-guide.md](../../docs/repository-guide.md) | How to read Stream Studio |

## docs/shared-library

| File | How to read it |
|---|---|
| [slice-0.md](../../docs/shared-library/slice-0.md) | Slice 0: shared creator library |

## docs/storage-buddy

| File | How to read it |
|---|---|
| [DESIGN.md](../../docs/storage-buddy/DESIGN.md) | StorageBuddy visual system |
| [README.md](../../docs/storage-buddy/README.md) | StorageBuddy |
