# Task: Scaffold default .gitignore entries from init (#14)

## Purpose

`code-memory --init` / `init_repository` creates `.codememory.json` and makes sure that one file is listed in `.gitignore`. It does not scaffold ignore entries for common dependency and build directories. A repo that does not already ignore those directories still gets them indexed.

Verified against the running STDIO server `0.8.2+f7dfc635451599d95f73a70e89770dc92392dd68` and against this tree before the branch.

Reminder: if deferred work appears outside this plan, create a GitHub issue immediately (`gh issue create --repo uworxltd/CodeMemory`) and record it here. Do not hold it in memory. Improvement suggestions at the end of the PR are shared with the human before any extra issues are opened.

## Decisions already made

Do not reopen these. They are the spec from #14.

- Append only the missing lines, in a `# CodeMemory defaults` block. Do not rewrite or reorder existing user lines.
- Emit exactly these patterns, unanchored, trailing slash, `/` separators:

  ```gitignore
  # CodeMemory defaults
  node_modules/
  [Bb]in/
  [Oo]bj/
  dist/
  target/
  __pycache__/
  ```

  `[Bb]in/` and `[Oo]bj/` are the portable git form. `GitIgnoreParser` compiles with `RegexOptions.IgnoreCase`, so `bin/` already covers `Bin` in our checker. Git on a case-sensitive filesystem does not. Emit the character class anyway.
- Coverage is per pattern, against a nested directory probe, `isDir: true`:

  | Pattern | Probe |
  | --- | --- |
  | `node_modules/` | `web/node_modules` |
  | `[Bb]in/` | `src/App/bin` |
  | `[Oo]bj/` | `src/App/obj` |
  | `dist/` | `web/dist` |
  | `target/` | `crate/target` |
  | `__pycache__/` | `pkg/__pycache__` |

  An anchored `/bin/` or `/obj/` covers only the repo root. It must not suppress the unanchored default.
- `IsIgnored` is the wrong signal by itself. It returns false both when no rule matches and when a negation wins. Appending `[Bb]in/` after `![Bb]in/` would re-ignore the directory, because the last match wins. `tryGetOutcome` already distinguishes those cases and is `internal`. `InternalsVisibleTo` on `CodeMemory` is `CodeMemory.Tests` only. Add a public method that returns the last outcome (`true` ignored, `false` explicitly kept, `null` no match). Append only when the nested probe's outcome is `null`. Do not append when it is `true` or `false`.
- Keep the existing `.codememory.json` coverage check. `*.json` must still count as covering that file and must not count as covering the directories.
- Do not call `dotnet new gitignore`. Do not add these names to `AlwaysIgnored`. Do not put them in `.codememory.json` `exclude`.
- No `git rm --cached`. Already-tracked files stay tracked. Say that in the help text.
- One comment only, on the "do not append when the last outcome is an explicit keep" branch. No other new comments.
- NUnit, `Assert.That`, `Method_Scenario_ExpectedBehavior`, no `[TestCase]`. No new packages. No process launch of `dotnet` or `git`.

## Blast radius

| Change | Affects | Downstream | Tests |
|---|---|---|---|
| Public `TryGetOutcome` on `GitIgnoreParser` (promote `tryGetOutcome`) | Last-match query used by init coverage | `IsIgnored` stays the bool wrapper. `GitIgnoreEvaluator.IsIgnored` is the only other caller (line 74). Crawler and file watcher keep calling `GitIgnoreEvaluator.IsIgnored`. | Existing `GitIgnoreParserTests` / `GitIgnoreEvaluatorTests` must stay green. No new parser test unless the init tests cannot pin the contract. |
| `CodeMemoryInitService.Run` appends missing defaults | `--init` and `init_repository` gitignore writes, `InitResult.GitIgnoreUpdated`, success `Message` | `InitTool.InitRepository` is the only production caller. Ten tests in `CodeMemoryInitServiceTests` call `Run`. | Three fixtures that treat "`.codememory.json` is listed" as "nothing to do" go red and must be updated, not weakened. |
| Help / docs | User-visible init contract | `--help`, MCP tool description, two READMEs, `AGENTS.md` Init Tool paragraph | No automated help-text test today. Review the five sites against the acceptance list. |

Out of blast radius: `AlwaysIgnored`, `FileCrawler`, file watcher, `.codememory.json` `exclude`, indexing. `packages/code-memory/bin/code-memory.js` only detects the `--init` flag; it does not own help text.

## Proposed changes

### 1. Public last-outcome query

`src/CodeMemory/Indexing/GitIgnoreParser.cs`

Promote `internal bool? tryGetOutcome` to `public bool? TryGetOutcome`. Same body. `IsIgnored` remains `TryGetOutcome(...) ?? false`. Update the call in `GitIgnoreEvaluator` (line 74). Move the existing XML doc onto the public method and state the three outcomes: `true` ignored, `false` explicit keep, `null` no match.

Do not add `InternalsVisibleTo` for `CodeMemory.Mcp`.

### 2. Scaffold missing lines from `Run`

`src/CodeMemory.Mcp/CodeMemoryInitService.cs`

After the existing config write, one gitignore pass:

- Load the parser once when `.gitignore` exists.
- Config line: keep `IsIgnored(".codememory.json")`.
- Defaults: probe each nested path with `TryGetOutcome(probe, isDir: true)`. Append a pattern only when the outcome is `null`.
- The `false` branch gets the one allowed comment: last match is an explicit keep, and appending would re-ignore it.
- Write once. Missing file: config block, then the defaults block with all six patterns. Existing file: leading newline plus only the blocks that are actually missing. Do not rewrite user lines.
- `GitIgnoreUpdated` is true if the config line or any default pattern was written.

Success messages must not claim the config line was added when only defaults were appended. Keep the substring `nothing to do` only when the config already exists, `.codememory.json` is already covered, and every probe is `true` or `false`. Leave the existing `partial` / `error` catch text alone.

Pattern table (locked):

```csharp
static readonly (string Pattern, string Probe)[] DefaultIgnores =
[
    ("node_modules/", "web/node_modules"),
    ("[Bb]in/", "src/App/bin"),
    ("[Oo]bj/", "src/App/obj"),
    ("dist/", "web/dist"),
    ("target/", "crate/target"),
    ("__pycache__/", "pkg/__pycache__"),
];
```

### 3. Tests

`tests/CodeMemory.Tests/Mcp/CodeMemoryInitServiceTests.cs`

Assert the `# CodeMemory defaults` section, not `Does.Contain` on the whole file. A fixture that already has `bin/` would false-pass.

Update, do not weaken:

- `Run_ExistingGitIgnoreWithCoverage_SkipsUpdate` — fixture is only `.codememory.json` and expects `GitIgnoreUpdated == false`. Keep that line untouched and expect the defaults block. Rename to match the new behavior.
- `Run_ConfigAndGitIgnoreAlreadyExist_ReportsNothingToDo` — same fixture. Move the "nothing to do" fixture to a gitignore that already covers `.codememory.json` and all six probes.
- `Run_WildcardPatternInGitIgnore_DetectsCoverage` — `*.json` still suppresses a `.codememory.json` line and does not suppress the defaults block (`GitIgnoreUpdated == true`).

Tighten `Run_ExistingGitIgnoreWithoutCoverage_AppendsEntry` (`bin/` and `obj/`): no second bin/obj line; `node_modules/`, `dist/`, `target/`, `__pycache__/`, and the config line are appended.

New cases:

- Partial coverage: `bin/` and `obj/` already cover `src/App/bin` and `src/App/obj`. Uncovered patterns, including `node_modules/`, are still appended.
- Anchored root only: `/bin/` and `/obj/` still get `[Bb]in/` and `[Oo]bj/`.
- Explicit un-ignore: `[Bb]in/` then `![Bb]in/` does not get a third `[Bb]in/` line. Other missing patterns are still appended.

`Run_NoExistingFiles_CreatesConfigAndGitIgnore` asserts both blocks, trailing slashes, and `[Bb]in/` / `[Oo]bj/` rather than `bin/` / `obj/`.

### 4. Help text

Name the six patterns, say only missing lines are appended, and say already-tracked paths stay tracked.

- `src/CodeMemory.Mcp/Program.cs` — keep the `--init` flag line short; add a short paragraph under it. The flag column cannot hold the list.
- `src/CodeMemory.Mcp/Tools/InitTool.cs` — `[Description]` and the XML summary must agree.
- `src/CodeMemory.Mcp/README.md` — flag comment and the `init_repository` row.
- `packages/code-memory/README.md` — init paragraph and the tool row.
- `AGENTS.md` — Init Tool paragraph.

## Acceptance criteria

- A repo with no `.gitignore` gets both blocks, six patterns, trailing slashes, and `[Bb]in/` / `[Oo]bj/`.
- A repo whose `.gitignore` is only `.codememory.json` keeps that line and gains the defaults block. `GitIgnoreUpdated` is true.
- A repo that already ignores nested `src/App/bin` and `src/App/obj` does not get a second bin or obj line. It still gets uncovered patterns, including `node_modules/`.
- A repo whose `.gitignore` is only `/bin/` and `/obj/` still gets `[Bb]in/` and `[Oo]bj/`.
- A repo that explicitly un-ignores the probed path does not get that pattern appended after the negation.
- `*.json` still suppresses a duplicate `.codememory.json` line and does not suppress the directory block.
- "nothing to do" and `GitIgnoreUpdated == false` happen only when `.codememory.json` exists, the config entry is covered, and every probe is already ignored or explicitly kept.
- The five help/doc sites name the added lines and state that already-tracked files stay tracked.
- `dotnet test` for `CodeMemoryInitServiceTests` passes. Init starts no `dotnet` or `git` process.

## Out of scope

- Shelling out to `dotnet new gitignore` or copying the Visual Studio template.
- Legacy NuGet `packages/` rules, `*.nupkg`, or `project.assets.json` as their own lines.
- Adding `bin` / `obj` / `dist` / `target` / `__pycache__` to `AlwaysIgnored`.
- `.codememory.json` `exclude` defaults.
- `git rm --cached`, or any edit to files Git already tracks.
- Changing crawler or file-watcher semantics.
- Root `README.md` (it mentions `--init` only as a cold-start flag, not the behavior contract).

## Verification

- `dotnet build` before each implementation commit. This run already authorized testing this issue.
- `dotnet test --filter CodeMemoryInitServiceTests` after the init change.
- Existing parser / evaluator tests stay green (`dotnet test --filter "FullyQualifiedName~GitIgnore"`).
- `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore` before push.
- G2 against this file and against #14 before deleting `docs/TODO.md`.

## Planned commits

1. `docs: plan init gitignore defaults in TODO.md`
2. `Expose GitIgnoreParser last-match outcome` — public `TryGetOutcome`, evaluator call site
3. `Scaffold missing build ignores from init` — service, tests, and the five help/doc sites (same contract, one change)
4. `docs: remove TODO.md — plan executed` — only after G2

## GitHub issues log

- #14 — init should scaffold default `.gitignore` entries (this branch; do not open a duplicate)
