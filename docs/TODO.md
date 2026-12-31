# Follow-ups on khurram/docs

Branch: `khurram/docs` (existing PR #17). Do not publish to nuget.org from this branch.

## Problem

1. `RunIndexingAsync` already calls `SemanticChunker.ChunkAll` when a parsed file has no symbols, so a full index stores HTML as a file-level chunk. `ProcessFileAsync` returns empty when `symbols.Count == 0`. The file watcher deletes the file's chunks, then calls `ProcessFileAsync`, so an HTML edit wipes the chunk and does not restore it. The chunker fallback is never reached on that path.
2. `RELEASING.md` says the npm package downloads the binary on install. The launcher downloads on first run, not during `npm install`.
3. nuget.org is still `CodeMemory` 0.6.0. This branch cannot update the gallery. The next library publish does. Do not run the NuGet push.
4. The root README already has a NuGet version badge next to the npm one. The packed library readme (`src/CodeMemory/README.md`) does not, so the gallery page has no matching ticker.

## Proposed changes

### ProcessFileAsync

Do not return before chunking when extraction yields no symbols. Keep the debug log. Build empty symbol and relationship lists, then run the existing `ChunkAll` and embedding path. That matches `RunIndexingAsync`. Do not special-case HTML, and do not change the parser-null skip (Kotlin grammar missing still returns no result and is not stored).

Update `ProcessFileAsync_Html_ReturnsSymbols` to assert a file-level chunk: no symbols, no relationships, `Language == "HTML"`, relative path `index.html`, content contains `Hello`. Rename it to `ProcessFileAsync_Html_StoresFileChunk`.

### Docs that this fix makes stale

- `ARCHITECTURE.md` limitations: HTML is stored as a file-level chunk with no symbols, not "not stored".
- `src/CodeMemory/README.md` language line: HTML is a file-level chunk, not a symbol language.

### RELEASING.md

Change "on install" to "on first run". Leave the existing "after the GitHub Release exists" note. Add one sentence that nuget.org shows the packed `src/CodeMemory/README.md` only after the NuGet job publishes. No publish from this PR.

### NuGet ticker

Add the same badge the root README already uses to the top of `src/CodeMemory/README.md`:

```markdown
[![NuGet](https://badgen.net/nuget/v/CodeMemory)](https://www.nuget.org/packages/CodeMemory)
```

`https://badgen.net/nuget/v/CodeMemory` already returns `image/svg+xml`. It will show 0.6.0 until the next publish. Do not add a second badge to the root README.

## Verification

- Targeted test: `dotnet test tests/CodeMemory.Tests --filter "FullyQualifiedName~IndexingEngineProcessFileTests"` — ask is already covered by the request to finish and update the PR.
- `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore`
- Do not run the full suite unless the targeted test fails for a reason that needs it.

## Planned commits

1. `docs: plan HTML chunk parity and release notes in TODO.md`
2. `fix: keep file chunks when a parsed file has no symbols`
3. `docs: say the npm binary downloads on first run`
4. `docs: add the NuGet version badge to the library readme`
5. `docs: remove TODO.md — plan executed`

## Blast radius

- `IndexingEngine.ProcessFileAsync` — file watcher reindex (`FileWatcherService.processBatchAsync`) is the only production caller. A parsed file with zero symbols now returns the same file-level chunk `RunIndexingAsync` already stores. Code files that already extract symbols are unchanged. Parser-null files stay empty.
- Tests: `IndexingEngineProcessFileTests` only.
- Docs: `ARCHITECTURE.md`, both library/root claims about HTML, `RELEASING.md`, packed readme badge.
- nuget.org is unchanged until a human publishes.

## GitHub issues log

These follow-ups are in this branch, not new issues. Do not open duplicates.

- (none)

## Reminder

Create an issue only if a new out-of-scope concern appears. Do not publish the library.
