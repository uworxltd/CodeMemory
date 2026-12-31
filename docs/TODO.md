# TODO — #6 follow-ups on khurram/6

Branch: `khurram/6` (existing). PR: https://github.com/uworxltd/CodeMemory/pull/16

As each task executes, if deferred work appears that is outside this plan, create a GitHub issue immediately (`gh issue create --repo uworxltd/CodeMemory`) and record it here. Do not start #7 or #8.

## Problem

Two follow-ups from the #6 review, both to land on this branch.

1. `searchVectors` holds the collection lock for the whole cosine scan. An upsert during a large scan waits. The #6 plan said to snapshot the buffer and the slot map, then score outside the lock. That was skipped because an in-place slot write would race with a search holding the same `T[]`.
2. The IDE keeps resorting `using` directives. `dotnet format whitespace` does not own import order, and `.editorconfig` has no import rule, so a save dirties the tree.

## Proposed changes

### 1. Snapshot, then score, with copy-on-write

Do not copy every embedding into a second array on each search. At the size this issue cares about that is another ~300 MB transient allocation.

- Under the lock, publish the current `buffer` reference and copy the candidate list: slot, and a materialized `TRecord` so filters and returned text match the snapshot.
- Release the lock. Score the snapshotted slices with `TensorPrimitives.CosineSimilarity` on `float` only. Sort and apply skip/top outside the lock.
- A published buffer must not be mutated in place. The next vector write that would overwrite that array allocates a new `T[]`, copies, writes there, and swaps the field. The in-flight search keeps the old array. Growth already allocates a new array; that is a new generation and must not copy twice.
- Writes into unused capacity of an unpublished generation stay in place.
- Text search snapshots materialized records under the lock and tokenizes outside it. It does not touch the embedding buffer.
- One comment if the generation rule is non-obvious. Do not call `TensorPrimitives` on `Half` or `BFloat16`. Do not change score direction.

Pin it with a test, not a thread race: after a search has published the buffer, an overwrite of an existing slot returns a different `T[]` from `EmbeddingBuffer`. A later overwrite with no intervening search may reuse that array. Scores of the search that already ran still match the vectors it snapshotted.

### 2. Import order in `.editorconfig`

Add the official `dotnet_sort_system_directives_first` / `dotnet_separate_import_directive_groups` preferences so the IDE and `dotnet format style` agree. Do not fold import order into the whitespace gate. That gate stays whitespace-only.

Organize usings once so committed files match the rule. Do not run a full `dotnet format` or `dotnet format analyzers` pass.

## Blast radius

- **Edited:** `src/CodeMemory.Mcp/Storage/InMemoryVectorStore.cs`, `tests/CodeMemory.Tests/Storage/InMemoryVectorStoreLayoutTests.cs`, `.editorconfig`, and whatever files the one-time using organize touches.
- **Not edited:** `StorageService`, `Program.cs` behavior, n-gram generator, `vector(float)`, the `float` facade.
- **Callers:** every `SearchAsync` and `UpsertAsync` on the in-memory collection. Existing layout, storage, SQL, and semantic-search tests cover scores and filters.
- **Behavior:** search results stay the same. An upsert that overlaps a published search no longer waits for cosine and no longer mutates the array that search is reading.

## Verification

Ask before `dotnet test`. Build is allowed.

1. `dotnet build CodeMemory.slnx --nologo` after the search change and after the tests.
2. After confirmation: layout tests, plus storage, SQL, and semantic-search filters.
3. Before updating the PR: `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore`.

## Planned commits

1. `docs: plan #6 follow-ups in TODO.md`
2. `Score vector search outside the collection lock`
3. `Pin copy-on-write after a published search`
4. `Record import order in editorconfig`
5. `docs: remove TODO.md — plan executed`

Fix commits are additive. Do not amend.

## GitHub issues log

- [x] #6 — layout. This branch. These follow-ups stay here, not new issues.
- [ ] #7 — widen to float, then `TensorPrimitives`. Do not start.
- [ ] #8 — int8, LZ4, memory-mapped files. Do not implement.

## Grounding

Resistance G1. Microsoft Learn [.NET formatting options](https://learn.microsoft.com/dotnet/fundamentals/code-analysis/style-rules/dotnet-formatting-options): using order is `dotnet_sort_system_directives_first` and `dotnet_separate_import_directive_groups`, applied by IDE0055 / `dotnet format style`, not by `dotnet format whitespace`. Default is System directives first, groups not separated. IDE0065 is placement inside or outside the namespace, not sort order.

The using commit already on this branch sorts `CodeMemory.Mcp` before `CodeMemory.Storage` and leaves `System` ungrouped at the end. That is `dotnet_sort_system_directives_first = false` and `dotnet_separate_import_directive_groups = false`. Use those values so the rule matches the sort the IDE already applied. Do not run a full style format; organize usings only.

Code-memory: `SearchAsync` on the in-memory collection is the scan that holds `sync`. Callers are `StorageService.SearchChunksAsync` and `SqlQueryService.queryVectorAsync`. Scores stay `TensorPrimitives.CosineSimilarity` on a float slice. No new decision beyond the import-order values above, which follow the committed sort. Waiting on human clearance before implementation.
