# Task: Init coverage follow-ups on #14

## Purpose

Three follow-ups on `khurram/14` / PR #19, before that PR merges. The human asked to land them on this branch, not as separate issues.

1. Scaffold `artifacts/` so the .NET 8 artifacts output layout is not indexed when it is untracked.
2. Do not append `.codememory.json` when the last gitignore outcome explicitly keeps that file.
3. A nested `.gitignore` that already decides a probe must count. Init currently loads only the root file.

Reminder: if deferred work appears outside this plan, create a GitHub issue immediately (`gh issue create --repo uworxltd/CodeMemory`) and record it here. Do not hold it in memory.

## Decisions already made

- Stay on `khurram/14`. Update PR #19 when the work is done. Do not amend published commits.
- `artifacts/` joins the defaults block, unanchored, trailing slash, after the existing six. Probe is `src/artifacts`. Anchored `/artifacts/` must not suppress it. Same policy as `dist/`: ignore an untracked directory, do not override an explicit un-ignore, do not untrack an already-tracked path. Do not read `Directory.Build.props` or `ArtifactsPath`. Do not shell out to MSBuild.
- Config coverage uses the same last-outcome rule as the directories. Append `.codememory.json` only when the outcome is `null`. `true` and `false` both skip. `*.json` still suppresses the line.
- Probe coverage walks `.gitignore` files from the repo root down to the probe's parent, last match wins, same layering as `GitIgnoreEvaluator`. A directory's own `.gitignore` does not govern itself.
- Do not use `IsIgnored` or `AlwaysIgnored` for this decision. `node_modules` and `.codememory.json` are always skipped by the indexer; git is not. A fresh repo must still get both lines.
- Do not apply `.codememory.json` `exclude`. That layer cannot be negated.
- One probe still decides the pattern. A nested rule that covers `src/App/bin` suppresses `[Bb]in/` even if `web/bin` is uncovered. That is the existing one-probe contract, applied to more rule files. A `bin/` in `other/.gitignore` does not cover `src/App/bin`.
- One comment only, on the explicit-keep skip. No other new comments.
- NUnit, `Assert.That`, `Method_Scenario_ExpectedBehavior`, no `[TestCase]`. No new packages. No `dotnet` or `git` process.

## Blast radius

| Change | Affects | Downstream | Tests |
|---|---|---|---|
| `artifacts/` in the defaults block and the five help sites | Lines init writes, `--help`, tool description, two READMEs, `AGENTS.md` | `InitTool.InitRepository` only. Existing init tests that pin the six-line block go red and must be updated. | `CodeMemoryInitServiceTests` |
| `GitIgnoreEvaluator.TryGetGitIgnoreOutcome` | New public query. `IsIgnored` should call it so the layer walk is not copied. | Crawler and file watcher stay on `IsIgnored`. Always-ignored and `exclude` behavior must not change. | `GitIgnoreEvaluatorTests` must stay green. |
| Init coverage uses that query for the config file and every probe | Root-only `IsIgnored(".codememory.json")` and root-only probe checks | A nested ignore or un-ignore of the probe changes whether the root line is appended. A root `!.codememory.json` no longer gets a later ignore line. | New init tests. Existing root-only fixtures keep their results except the new `artifacts/` line. |

Out of blast radius: `AlwaysIgnored`, `FileCrawler`, file watcher, `.codememory.json` `exclude`, indexing.

## Proposed changes

### 1. Scaffold `artifacts/`

Add `("artifacts/", "src/artifacts")` at the end of `DefaultIgnores`. Update the fresh-file exact text, `AllDefaults`, partial and un-ignore expectations, and the nothing-to-do fixture so a covered `artifacts/` still means nothing to do.

The anchored-root test fixture gains `/artifacts/` and must still receive `artifacts/`, because the probe is nested.

Name the pattern on the five help sites, next to the existing six. Already-tracked files stay tracked.

### 2. Layered last-outcome query

`src/CodeMemory/Indexing/GitIgnoreEvaluator.cs`

```csharp
public bool? TryGetGitIgnoreOutcome(string relPath, bool isDir)
```

Normalize, walk `getLayers(parentDir(path))`, and return the last non-null `TryGetOutcome`. Do not consult `AlwaysIgnored` or `extraLayers`. `IsIgnored` keeps its current result: always-ignored first, then this outcome, then extra excludes force true.

`CodeMemoryInitService.Run` builds one `GitIgnoreEvaluator` for `repoRoot`. Config line and each probe use `TryGetGitIgnoreOutcome`. Append only on `null`. The `false` branch keeps the one comment.

Missing root `.gitignore` still means write the file. Nested files still count when deciding which lines to put in it.

### 3. Tests

- `Run_ExplicitConfigUnignore_DoesNotAppendConfigLine` — `*.json` then `!.codememory.json`. No line equal to `.codememory.json`. Defaults block is still appended.
- `Run_NestedGitIgnoreCoversBin_DoesNotAppendBin` — `src/App/.gitignore` is `bin/`. Root file does not gain `[Bb]in/`. Other patterns, including `artifacts/`, are still appended. The nested file is unchanged.
- `Run_NestedGitIgnoreUnignoresBin_DoesNotAppendBin` — `src/App/.gitignore` is `!bin/`. No `[Bb]in/` appended.
- `Run_NestedGitIgnoreInOtherDir_DoesNotCoverProbe` — `other/.gitignore` is `bin/`. `[Bb]in/` is still appended.

`Run_NoExistingFiles_CreatesConfigAndGitIgnore` still expects `node_modules/` and `.codememory.json` on a repo with no gitignore, which fails if coverage accidentally uses `IsIgnored`.

## Acceptance criteria

- A new `.gitignore` includes `artifacts/` after `__pycache__/`, trailing slash, no backslash.
- `/artifacts/` does not suppress `artifacts/`.
- `!.codememory.json` as the winning rule does not get a `.codememory.json` line after it. `*.json` alone still suppresses that line.
- `src/App/.gitignore` containing `bin/` suppresses `[Bb]in/` and does not suppress `[Oo]bj/` or `artifacts/`.
- `src/App/.gitignore` containing `!bin/` does not get `[Bb]in/` appended.
- `other/.gitignore` containing `bin/` does not cover `src/App/bin`.
- A repo with no `.gitignore` still receives `.codememory.json` and `node_modules/`.
- Help text names `artifacts/` and still says already-tracked files stay tracked.
- `dotnet test` for `CodeMemoryInitServiceTests` and `GitIgnoreEvaluatorTests` passes. Init starts no `dotnet` or `git` process.

## Out of scope

- Reading `ArtifactsPath` or `Directory.Build.props`.
- Emitting a separate pattern per project.
- Changing `AlwaysIgnored` or crawler semantics.
- `git rm --cached`.

## Verification

- `dotnet build` before each implementation commit. This run already authorized testing this PR.
- `dotnet test --filter FullyQualifiedName~CodeMemoryInitServiceTests` after each behavior commit.
- `dotnet test --filter FullyQualifiedName~GitIgnoreEvaluator` after the evaluator change.
- `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore` before push.
- `dotnet test CodeMemory.slnx` before updating the PR body.
- G2 against this file and against the three follow-ups before deleting `docs/TODO.md`.

## Planned commits

1. `docs: plan init coverage follow-ups in TODO.md`
2. `Scaffold artifacts/ from init` — pattern, tests, help text
3. `Count nested gitignore rules when init decides coverage` — evaluator query, config un-ignore, nested tests
4. `docs: remove TODO.md — plan executed` — only after G2

## GitHub issues log

- #14 — init defaults (this branch; do not open a duplicate)
- PR #19 — these follow-ups land here; do not open separate issues for them
