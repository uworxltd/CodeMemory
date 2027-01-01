# Releasing CodeMemory

## Overview

CodeMemory is released in three channels that share the same version number:

1. **GitHub Release** — self-contained binaries for each platform (triggered by git tag)
2. **NuGet package** (`CodeMemory`) — the library, for `PackageReference` consumers (triggered by the same git tag)
3. **NPM package** (`@uworx/code-memory`) — CLI wrapper that downloads the platform-specific binary on first run

## Step-by-Step

### 1. Create a release branch

```bash
git checkout main
git pull
git checkout -b release/v1.1.0
```

### 2. Update versions

Bump the version in all three places (must match, no `v` prefix):

- `packages/code-memory/package.json` — `"version"` (semver, e.g. `1.1.0`)
- `src/CodeMemory/CodeMemory.csproj` — `<Version>`
- `src/CodeMemory.Mcp/CodeMemory.Mcp.csproj` — `<Version>`

```bash
# Example: 0.8.3
# packages/code-memory/package.json  -> "version": "0.8.3"
# src/CodeMemory/CodeMemory.csproj    -> <Version>0.8.3</Version>
# src/CodeMemory.Mcp/CodeMemory.Mcp.csproj -> <Version>0.8.3</Version>
```

### 3. Review public docs

Bump/refresh the public docs to describe what changed since the last release - they ship with the code:

```bash
# See what changed in code since the last tag
git log --oneline v<PREVIOUS_TAG>..HEAD
git diff --stat v<PREVIOUS_TAG>..HEAD
```

Review these files (they live at the repo root and publish with the repo):

- `README.md` - capabilities, feature highlights, quick start
- `ARCHITECTURE.md` - system architecture, data flow, layering
- `GETTING-STARTED.md` - install, configure, query a repo

Reflect user-facing changes only where they make sense against the existing structure - no filler, and each piece of info belongs in exactly one of these files, not repeated.

### 4. Commit, push branch, and open a PR

```bash
git add -A
git commit -m "chore: prepare v1.1.0 release"
git push -u origin release/v1.1.0
gh pr create --repo uworxltd/CodeMemory --base main --head release/v1.1.0 --title "chore: prepare v1.1.0 release" --body-file <body-file>
```

Get the PR reviewed and merged to `main`.

### 5. Tag and push (after PR is merged)

```bash
git checkout main
git pull
git tag v1.1.0
git push origin v1.1.0
```

The tag must be a semver greater than the latest `CodeMemory` version already on nuget.org (0.6.0 as of the first publish from this repo). The tag version is the NuGet package version. The csproj `<Version>` values must match the tag (the workflow also overrides the version for the NuGet pack, but the source should stay in sync).

This triggers `.github/workflows/cd.yml`, which runs two jobs:

- **Release** — builds each platform in the matrix (`win-x64` initially), zips the publish folder (including Tree-sitter native binaries) into `code-memory-{rid}.zip`, and creates a GitHub Release with the attached bundle.
- **NuGet** — builds and tests, packs `src/CodeMemory/CodeMemory.csproj` (not the MCP tool), and pushes `CodeMemory.{version}.nupkg` plus the `.snupkg` to nuget.org. The trusted-publishing policy must name this workflow file (`cd.yml`).

To publish a library package without a tag, run the **CD** workflow manually (`workflow_dispatch`) and pass the version without a `v` prefix (for example `0.8.3`). That run publishes NuGet only. It does not create the GitHub Release or the npm-consumed binaries.

### 6. Wait for the build to finish

Verify the release exists at:
`https://github.com/uworxltd/CodeMemory/releases/tag/v1.1.0`

The launcher downloads the matching binary from:
`https://github.com/uworxltd/CodeMemory/releases/download/v1.1.0/code-memory-win-x64.zip`

### 7. Confirm the NuGet publish

The **NuGet** job in `.github/workflows/cd.yml` pushes the library package. It does not publish `CodeMemory.Mcp`. Confirm `CodeMemory` at the tag version on nuget.org. The gallery readme is the packed `src/CodeMemory/README.md`; it does not change until that job publishes. The package is `net11.0` and includes `runtimes/win-x64/native/tree-sitter-kotlin.dll`.

Before the first tag from this repo, add a [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) policy on the `khurram-uworx` nuget.org account (the same account `NuGet/login` uses):

- Repository owner: `uworxltd`
- Repository: `CodeMemory`
- Workflow file: `cd.yml` (file name only)

That account must own the existing `CodeMemory` package. Without the policy, the NuGet job fails at login. The binary Release job does not depend on it.

### 8. Publish the NPM package

```bash
cd packages/code-memory
npm publish
```

> The NPM package must be published **after** the GitHub Release exists, because the launcher downloads the binary from the release on first run.

### 9. Verify

```bash
npx @uworx/code-memory --version
# or point at a repo:
npx @uworx/code-memory --repo /some/project
```

For the library package:

```bash
dotnet add package CodeMemory --version 1.1.0
```

## Important Notes

- **Version alignment**: The git tag (`v1.1.0`), NuGet package version (`1.1.0`), NPM version (`1.1.0`), and both csproj `<Version>` values (`src/CodeMemory/CodeMemory.csproj`, `src/CodeMemory.Mcp/CodeMemory.Mcp.csproj`) must match (tag has `v` prefix, others do not).
- **NuGet id**: Publish stays on the existing `CodeMemory` id. Do not pack the MCP project in this workflow; it remains a `PackAsTool` and is not pushed.
- **`@uworx` scope**: Requires `--access public` when publishing (set in `publishConfig`).
- **Platform support matrix**: Add new RIDs to the build matrix in `cd.yml` and the `ridMap` in `download-binary.js`.


