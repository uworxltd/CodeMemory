# Plan: Publish the CodeMemory library to NuGet

Branch: `khurram/5`

Reminder: as each task executes, if you find deferred work or a concern outside this plan, do not hold it only in memory. This session's instruction is to share follow-up suggestions with the human before opening issues. Record each item in the GitHub issues log below (proposed, not filed) until the human oks filing.

## Problem

Downstream consumers currently vendor a copy of the CodeMemory library instead of taking a package. This repo (`uworxltd/CodeMemory`) has no NuGet publish path. `.github/workflows/cd.yml` only builds self-contained `CodeMemory.Mcp` binaries and creates a GitHub Release. `RELEASING.md` documents that binary channel plus the `@uworx/code-memory` npm wrapper. It does not document a library package.

The library project `src/CodeMemory/CodeMemory.csproj` is already packable in principle (SDK library, package metadata, packed `src/CodeMemory/README.md`, SourceLink, native `runtimes/win-x64/native/tree-sitter-kotlin.dll`). It is not published.

## Grounding (G1)

Official docs used:

- [Trusted Publishing on nuget.org](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) — GitHub Actions requests an OIDC token (`id-token: write`), `NuGet/login@v1` exchanges it for a one-hour API key, then `dotnet nuget push` to `https://api.nuget.org/v3/index.json`. The trusted-publishing policy matches **repository owner**, **repository**, and **workflow file name only** (not the `.github/workflows/` path). Docs recommend `user: ${{ secrets.NUGET_USER }}` (nuget.org profile name, not email).
- [Creating symbol packages (.snupkg)](https://learn.microsoft.com/nuget/create-packages/symbol-packages-snupkg) — `IncludeSymbols` + `SymbolPackageFormat=snupkg`. NuGet.org's symbol server does not accept legacy `.symbols.nupkg`.
- [dotnet pack](https://learn.microsoft.com/dotnet/core/tools/dotnet-pack) — `-p:PackageVersion=X.Y.Z` sets the package version. `PackageVersion` overwrites `Version` / `VersionPrefix` for the package identity.
- [Package validation baseline](https://learn.microsoft.com/dotnet/fundamentals/apicompat/package-validation/baseline-version-validator) — a baseline version also fails the pack if a previously shipped TFM was dropped.
- [PackageReadmeFile](https://learn.microsoft.com/nuget/reference/msbuild-targets#packagereadmefile) — already wired in the library csproj (`README.md` packed at package root).

NuGet.org already has package id `CodeMemory`:

| Version | Published | TFM | Repository metadata |
|---|---|---|---|
| 0.1.0, 0.2.0, 0.5.0, 0.6.0 | latest 2026-05-31 | `net10.0` | `https://github.com/khurram-uworx/CodeMemory` @ `12f28b5` |

0.6.0 authors are `CodeMemory Contributors`, license `MIT`, same tags and description as this library. **0.8.2 is not on NuGet.** This repo's library targets `net11.0` only and sets `RepositoryUrl` to `https://github.com/uworxltd/CodeMemory`.

`khurram-uworx/CodeMemory`'s `cd.yml` does not push NuGet (binaries + GHCR only). The existing 0.6.0 publish was not from that workflow. Owners are not in the catalog API. Nivara's workflow hardcodes NuGet user `khurram-uworx`; that does not prove that account owns `CodeMemory`.

## Decisions — cleared

Cleared by the human after G1. Do not reopen these during implementation.

1. **Publish onto the existing id `CodeMemory` from this repo.** Yes. Next version must be greater than `0.6.0`. Local fallback `0.8.2` is unused and valid. The published package will be `net11.0` only (drops `net10.0`) and its repository URL will be `uworxltd/CodeMemory`. Do not set `PackageValidationBaselineVersion` to `0.6.0` — baseline validation fails when a shipped TFM is dropped.
2. **NuGet login user.** Follow the Nivara workflow: hardcode `user: khurram-uworx` in `NuGet/login@v1`. No `NUGET_USER` secret. The human will add the nuget.org trusted-publishing policy for that account, repository owner `uworxltd`, repository `CodeMemory`, workflow file `nuget.yml`.
3. **Workflow file name `nuget.yml`.** Yes. Keep the existing tag-triggered binary `cd.yml` unchanged so one `v*` tag still produces the GitHub Release and, separately, the library package.
4. **Scope is the library only.** Yes. Do not pack or push `CodeMemory.Mcp` (it is `PackAsTool`). Do not change MCP `Version` / `FileVersion`, `packages/code-memory/package.json`, or the npm release order in `RELEASING.md`.
5. **No icon, no API baseline, no new `Directory.Build.props`.** Yes. There is no icon asset. A shared props file would change versioning for the MCP host and tests for no second library package. Icon and a post-first-publish validation baseline are follow-ups, not this change.

Out of scope even after clearance: switching `khurram-uworx/CodeMemory` off its vendored copy. That repo is not in this workspace. It can `PackageReference` `CodeMemory` only after a version from this pipeline exists on nuget.org.

## Proposed changes

### 1. Library pack metadata — `src/CodeMemory/CodeMemory.csproj`

Add only pack settings the publish workflow depends on. Leave `<Version>0.8.2</Version>`, authors, license, readme, SourceLink, and the native runtime item as they are.

```xml
<GeneratePackageOnBuild>false</GeneratePackageOnBuild>
<IncludeSymbols>true</IncludeSymbols>
<SymbolPackageFormat>snupkg</SymbolPackageFormat>
<PackageId>CodeMemory</PackageId>
```

`PackageId` is explicit so a rename of the assembly cannot silently change the NuGet id. Do not enable `PackageValidationBaselineVersion`. `EnablePackageValidation` without a baseline is on: a local pack with it set stayed clean, and it only checks the package being produced.

Do not turn on `GenerateDocumentationFile` unless a local pack shows we already emit `CodeMemory.xml` without new warnings. The content check must not require an XML doc file this project does not generate.

### 2. Workflow — `.github/workflows/nuget.yml`

Separate from `cd.yml`. Same tag trigger, plus manual dispatch, matching the Nivara shape but using this repo's SDK setup (`actions/setup-dotnet@v4`, `dotnet-version: 11.0.x`, no `global.json`, no `packages.lock.json`, so no `--locked-mode`).

```yaml
name: NuGet

on:
  push:
    tags: [ 'v*' ]
  workflow_dispatch:
    inputs:
      version:
        description: 'NuGet package version (e.g., 0.8.3)'
        required: true

permissions:
  contents: read
  id-token: write

jobs:
  publish:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: '11.0.x'
      - name: Set version
        run: |
          if [[ -n "${{ github.event.inputs.version }}" ]]; then
            echo "VERSION=${{ github.event.inputs.version }}" >> $GITHUB_ENV
          else
            echo "VERSION=${GITHUB_REF_NAME#v}" >> $GITHUB_ENV
          fi
      - run: dotnet restore
      - run: dotnet build --no-restore --configuration Release -p:GeneratePackageOnBuild=false
      - run: dotnet test --no-build --configuration Release --verbosity normal --filter "Category!=Integration"
      - run: dotnet pack src/CodeMemory/CodeMemory.csproj --no-build --configuration Release -p:PackageVersion=${{ env.VERSION }} -o ./artifacts
      - name: Verify package contents
        run: |
          python - <<'PY'
          import glob, sys, zipfile
          packages = glob.glob("artifacts/CodeMemory.*.nupkg")
          packages = [p for p in packages if not p.endswith(".snupkg")]
          if len(packages) != 1:
              sys.exit(f"expected one nupkg, found {packages}")
          required = [
              "lib/net11.0/CodeMemory.dll",
              "README.md",
              "runtimes/win-x64/native/tree-sitter-kotlin.dll",
          ]
          with zipfile.ZipFile(packages[0]) as z:
              names = set(z.namelist())
          missing = [r for r in required if r not in names]
          if missing:
              sys.exit(f"{packages[0]} missing {missing}")
          print(f"OK {packages[0]}")
          PY
      - name: NuGet login (OIDC to temp API key)
        uses: NuGet/login@v1
        id: login
        with:
          user: khurram-uworx
      - name: Push CodeMemory to NuGet
        run: |
          dotnet nuget push artifacts/CodeMemory.${{ env.VERSION }}.nupkg --api-key ${{ steps.login.outputs.NUGET_API_KEY }} --source https://api.nuget.org/v3/index.json --skip-duplicate
          dotnet nuget push artifacts/CodeMemory.${{ env.VERSION }}.snupkg --api-key ${{ steps.login.outputs.NUGET_API_KEY }} --source https://api.nuget.org/v3/index.json --skip-duplicate
```

Request the API key immediately before push (keys last 1 hour and are single-use). `contents: read` is enough; this workflow does not create a GitHub Release.

Pass `-p:Version` on build and pack, not only `-p:PackageVersion` at pack time. Pack runs `--no-build`, so a package-only override would publish a nuspec version that does not match the already-compiled assembly version. The csproj `<Version>` stays the local fallback.

Login user is hardcoded `khurram-uworx`, matching Nivara. Do not add a `NUGET_USER` secret.

Register `nuget.yml` in `CodeMemory.slnx` next to the other workflow files.

### 3. Release docs — `RELEASING.md`

Add a NuGet channel that shares the git tag version with the existing binary and npm channels:

- Tag `vX.Y.Z` runs `cd.yml` (binaries) and `nuget.yml` (library package `CodeMemory` version `X.Y.Z`).
- Manual dispatch can publish a version without a tag; it must still be greater than the latest nuget.org version (`0.6.0` today).
- Prerequisite, outside this repo: on the `khurram-uworx` nuget.org account, a trusted-publishing policy for repository owner `uworxltd`, repository `CodeMemory`, workflow file `nuget.yml`. That account must own package `CodeMemory`.
- npm publish order is unchanged: still after the GitHub Release exists, because the launcher downloads binaries from that release.

## Blast radius

- `src/CodeMemory/CodeMemory.csproj` — pack properties only. No public API, no dependency, no TFM change. Downstream compile of this repo is unaffected. The packed nupkg is a new artifact, not a runtime behavior change.
- `.github/workflows/nuget.yml` — new. Does not run on pull requests or on `main`. Runs on `v*` tags (alongside `cd.yml`) and on manual dispatch. A tag push will fail at NuGet login until the external policy and secret exist. Binary release in `cd.yml` is independent and keeps working.
- `CodeMemory.slnx` — solution-folder listing of the new workflow file. No project references change.
- `RELEASING.md` — docs only.
- Not touched: `CodeMemory.Mcp.csproj`, `packages/code-memory/package.json`, `cd.yml`, `ci.yml`, tests, native runtime set (still win-x64 only; that is existing package content, not a new gap to fix here).
- Callers: no in-repo project consumes the packed nupkg. `CodeMemory.Mcp` keeps its `ProjectReference`. Tests keep their project reference. Impact is publish-time only.
- External: the next successful run publishes a new `CodeMemory` version whose repository metadata points at this repo and which no longer contains a `net10.0` asset. Consumers of 0.6.0 are not overwritten; they opt in by version.

## Verification

1. `dotnet build src/CodeMemory/CodeMemory.csproj --configuration Release` before the pack commit.
2. `dotnet pack src/CodeMemory/CodeMemory.csproj --configuration Release -p:PackageVersion=0.8.2 -o <temp>` and inspect the nupkg: `lib/net11.0/CodeMemory.dll`, `README.md`, `runtimes/win-x64/native/tree-sitter-kotlin.dll`, plus a sibling `.snupkg`. The old `PackagePath` (`runtimes/%(RecursiveDir)native`) packed the native DLL at `runtimes/win-x64/native/native/win-x64/native/`, which the runtime probe will not find. The pack commit sets `PackagePath` to the project-relative file path so the nupkg entry matches `runtimes/<rid>/native/<file>`.
3. `dotnet format CodeMemory.slnx whitespace` before each commit that touches formatted files. Before push, `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore`.
4. Do not run `dotnet test` during implementation until the human confirms. The workflow runs the CI filter (`Category!=Integration`) on the publish job. After the PR exists, the session instruction is to execute the PR test plan.
5. Do not push to nuget.org from this machine. Live publish stays on the workflow, and it cannot succeed until the human creates the trusted-publishing policy on the `khurram-uworx` nuget.org account for workflow file `nuget.yml`.

## Planned commits

1. `docs: plan NuGet library publish in TODO.md` — this file.
2. `Pack CodeMemory with symbols and an explicit package id` — library csproj only, after a local pack proves the nupkg layout.
3. `Publish the CodeMemory library to NuGet on tag` — `nuget.yml` and `CodeMemory.slnx`.
4. `Document the NuGet release channel` — `RELEASING.md`.
5. Review fixes, if G2 finds any, as extra commits.
6. `docs: remove TODO.md — plan executed` — only after both G2 reviews clear.

## GitHub issues log

- [ ] (not filed) Trusted publishing for `khurram-uworx` / `uworxltd/CodeMemory` / `nuget.yml` is external setup; track only if the human wants an issue for that one-time nuget.org policy.
- [ ] (not filed) After the first version from this repo is on nuget.org, consider `PackageValidationBaselineVersion` against that version. Do not baseline against 0.6.0 (`net10.0` drop).
- [ ] (not filed) `khurram-uworx/CodeMemory` still vendors library source. Switch it to `PackageReference` only after a package from this pipeline exists.
- [ ] (not filed) Library package ships `tree-sitter-kotlin` for `win-x64` only. Other RIDs are an existing content gap, not introduced here.
- [ ] (not filed) No package icon. Microsoft guidance considers one; this repo has no icon asset.
