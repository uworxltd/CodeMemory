# Task: STDIO stores embeddings as BFloat16 (#7)

## Purpose

STDIO closes the generic embedding buffer on `BFloat16` and searches in `float`. The library stays on `ReadOnlyMemory<float>`. This is step 2 of the closed sequence (#4 store, #6 layout, **#7 this**, #8 int8/LZ4/mmap — do not start).

Issue: https://github.com/uworxltd/CodeMemory/issues/7
#6 handoff (read): layout is on `main` (`d6d6764` / PR #16). Search is float-only and throws for every other `T`. Narrow on upsert and widen on get already use `T.CreateTruncating` / `float.CreateTruncating`.

Reminder: as each task executes, if deferred work or a concern appears that is outside this plan, create a GitHub issue immediately (`gh issue create --repo uworxltd/CodeMemory`) and record the number in the GitHub issues log. Do not hold it in memory. Suggestions for improvement that are not defects wait for human OK before an issue is opened (human instruction on this run).

## Priority

High. Immediately after #6. Preconditions are met: no Memori package, flat generic buffer exists, host is still `float`.

## Goal

STDIO stores embeddings as `BFloat16` in the generic buffer and searches them in `float`, without the library knowing that STDIO made that choice.

## Decisions already made (do not re-litigate)

- Who chooses `T`: the STDIO composition root only. Library default stays `float`.
- Why `BFloat16`, not `Half`: same exponent range as `float`; truncation cannot overflow. `Half` can (magnitude > 65504).
- Search computes in `float` via `TensorPrimitives.CosineSimilarity`. Do not call `TensorPrimitives` on a `BFloat16` or `Half` span.
- No `Vector128` shift unless a benchmark in this repo shows the scalar widen dominates. It will not be added in this pass.
- Narrowing must match the BCL cast `(BFloat16)value` (truncation of the low 16 bits). Keep `T.CreateTruncating` only if a test proves it equals that cast, including a subnormal and a component with magnitude > 65504. If it does not, fix the narrow loop to that cast. Do not invent a second rounding mode. Do not build a `typeof(T)` kernel matrix.
- `ChunkRecord.Embedding` stays `ReadOnlyMemory<float>?`. Get materializes widened float. Lossy: low 16 bits are gone.
- Generator untouched. Score direction unchanged (higher cosine is better).
- No new packages. `System.Numerics.BFloat16` is in the `net11.0` shared framework.
- No int8, LZ4, memory-mapped files, AspNet, or change to `vector(float)` in `TableSchemaProvider`.
- Do not move the buffer. #6 put it in `src/CodeMemory.Mcp/Storage/InMemoryVectorStore.cs`, not `src/CodeMemory/Storage/`.

## Blast radius

| Change | Affects | Downstream | Tests |
|---|---|---|---|
| `search` / `searchVectors` widen path in `InMemoryVectorStoreCollection<TKey,TRecord,T>` | Vector search for every `T` | `StorageService.SearchChunksAsync`, `SemanticSearchService`, `SqlQueryService.queryVectorAsync` (reflection `SearchAsync<ReadOnlyMemory<float>>`) | Layout tests; SQL vector tests if they opt into `BFloat16`. Float callers keep the direct-slice path. |
| `AddCodeMemoryInMemoryStorage<T>` + `Program.cs` closer | STDIO process store element type only | MCP host indexing and search at runtime. Tests that call `new InMemoryVectorStore()` or the non-generic extension stay `float`. | No existing test constructs the host via `Program.cs`. |
| Doc sentence in `ARCHITECTURE.md` | Readers of the STDIO store paragraph | None | None |

Library files that must not mention `BFloat16` or `Half`: `StorageService`, `Models.cs`, `VectorSchema.cs`, `IndexingEngine`, `SemanticSearchService`, `SqlQueryService`. Confirmed clean via code-memory / grep before this plan.

`SqlQueryService` does not need a code change. It embeds LIKE text to `float` and calls `SearchAsync<ReadOnlyMemory<float>>`. Once search widens, a `BFloat16` store works without the service knowing `T`.

## Proposed changes

### 1. Search widens; float scans the slice

In `InMemoryVectorStore.cs`, remove the `typeof(T) != typeof(float)` throw in `search`. In `searchVectors`:

- `T == float`: keep `MemoryMarshal.Cast<T, float>` and `TensorPrimitives.CosineSimilarity` on that slice. The default closure must not pay a widen.
- otherwise: widen the published snapshot slice once per search (not per row) into a float span, then `TensorPrimitives.CosineSimilarity(query, widened)`. `stackalloc` when dimension ≤ 1536 (n-gram size, 6 KB). `ArrayPool<float>.Shared` above that, returned in `finally`. Score outside the lock, from the snapshot #6 already publishes.

One- or two-line comment at the widen helper: truncation matches `(BFloat16)float`, and search must not run in `BFloat16`. No other new comments.

Sketch:

```csharp
static void widenToFloat(ReadOnlySpan<T> source, Span<float> dest)
{
    // Truncation matches (BFloat16)float. Search must not run in BFloat16.
    for (var i = 0; i < source.Length; i++)
        dest[i] = float.CreateTruncating(source[i]);
}
```

Call site rents or stackallocs `dim` floats once, then for each candidate copies `snapshot.AsSpan(slot * dim, dim)` through `widenToFloat` and scores. Do not `MemoryMarshal.Cast<BFloat16, float>`.

`storeVector` / `materializeVector` stay on `CreateTruncating` unless the cast-agreement test fails.

### 2. Composition root closes `BFloat16`

`ServiceCollectionExtensions`:

- Existing `AddCodeMemoryInMemoryStorage(...)` stays the float default and forwards to the generic method (or still constructs `InMemoryVectorStore`, which subclasses `InMemoryVectorStore<float>`).
- Add internal `AddCodeMemoryInMemoryStorage<T>(...) where T : struct, IBinaryFloatingPointIeee754<T>` that does `new InMemoryVectorStore<T>()`.
- `CreateInMemoryStorage` stays `new InMemoryVectorStore()` (float).

`Program.cs` only production closer:

```csharp
builder.Services.AddCodeMemoryInMemoryStorage<BFloat16>(repoRoot);
```

Needs `using System.Numerics;`. No config file, codec enum, or quantization type.

### 3. Tests

NUnit, `Assert.That`, `Method_Scenario_ExpectedBehavior`, no `[TestCase]`. Leave every `new InMemoryVectorStore()` test exact.

In `tests/CodeMemory.Tests/Storage/InMemoryVectorStoreLayoutTests.cs`:

- Replace `SearchAsync_BFloat16Store_Throws`. Search returns `TensorPrimitives.CosineSimilarity` of the query against the widened stored row.
- Tighten get: retrieved floats equal `(float)(BFloat16)original[i]`, not the original low bits. Also assert `T.CreateTruncating(f)` / stored round-trip equals `(BFloat16)f` for a subnormal and for a value with magnitude > 65504.
- Test name documents the `Half` overflow case: magnitude > 65504 is finite after the `BFloat16` round-trip. No `Half` store.
- Include a non-unit vector so search is not only the L2-normalized path.
- Top-k: synthetic n-gram fixture (not this repo), float store vs `BFloat16` store, orders must match. If a query reorders, the assertion names that query. Do not lower a threshold.
- Element size: small N × dimension upsert; `EmbeddingBuffer` on `InMemoryVectorStore<BFloat16>` is `BFloat16[]`; `Unsafe.SizeOf<BFloat16>() == 2`. Do not allocate 50,000 × 1536 in NUnit. Measure that once outside the suite for the issue handoff if cheap (about 307 MB float vs 154 MB `BFloat16`).

SQL: a new test (layout file or `SqlQueryServiceTests`) constructs `InMemoryVectorStore<BFloat16>`, `CollectionRegistry`, `SqlQueryService` + `NgramEmbeddingGenerator`, upserts a chunk, runs `SELECT ... FROM ChunkRecord WHERE Content LIKE '%...%' ORDER BY Similarity DESC`, asserts success and `__score`. Do not change `seedChunksAsync(InMemoryVectorStore)` or the float SQL suite. `SqlQueryService` must not gain a `BFloat16` mention.

### 4. Doc

One sentence in `ARCHITECTURE.md` under "Why the STDIO host owns embeddings and in-memory storage", on the `InMemoryVectorStore` bullet: embeddings are stored as the host's `T`; STDIO uses `BFloat16` and widens on read and search. Do not rewrite other storage sections. Do not edit the README table or `docs/adr/Library-Embeddings-01.md`.

## Acceptance criteria (from #7)

- STDIO host store is closed on `BFloat16`. Library services and record types do not mention `BFloat16` or `Half`.
- A library-default (float) test still round-trips embeddings exactly and keeps cosine scores.
- A STDIO-shaped test: retrieved floats equal `(float)(BFloat16)original`, not the original low bits.
- A value with magnitude > 65504 is finite after a `BFloat16` round-trip. Test name documents the `Half` overflow case. No `Half` store.
- Top-k order on a fixture of n-gram embeddings matches the float baseline. If any query reorders, stop and report the query. Do not silently lower a threshold.
- Search does not call `TensorPrimitives` on a `BFloat16` span (obvious code path is enough; no source analyzer).
- `sql_query` vector search works against the `BFloat16` store.
- No new `Memori` reference. No Nivara reference.

## Verification

- `dotnet build CodeMemory.slnx` before each implementation commit.
- Ask before `dotnet test` unless the human already authorized it. This run authorized testing the branch / PR test plan; run the layout tests and a SQL vector test before G2, and the suite the PR test plan names after the PR exists.
- `dotnet format CodeMemory.slnx whitespace` before the commit that should be format-clean. Before push: `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore`.
- G2: re-read #7 acceptance criteria against the diff; review the branch against this file; only then `git rm docs/TODO.md`.

## Planned commits

1. `docs: plan BFloat16 STDIO store in TODO.md` (this file)
2. `Widen vector search to float before cosine similarity` — search path only, plus layout tests that replace the throw and pin cast / overflow / non-unit / element size
3. `Close the STDIO store on BFloat16` — generic extension + `Program.cs` + ARCHITECTURE sentence
4. `Pin BFloat16 top-k order and sql_query vector search` — n-gram fixture top-k and SQL test
5. `docs: remove TODO.md — plan executed` — only after G2 clears

Additive fix commits are allowed. Do not squash.

## Handoff (after the PR exists)

Comment on #7 with:

- the composition-root line that closes `BFloat16` (file + type)
- confirmation library default is still `float`
- whether widen is scalar-then-`TensorPrimitives` or a `Vector128` shift
- top-k result (matched / which query reordered)
- bytes per stored dimension (must be 2)
- rough resident size of a synthetic 50,000 × 1536 buffer before and after, if measured

Do not open an int8 issue. #8 already exists.

## Out of scope

int8, LZ4, memory-mapped files, `Half` as the STDIO format, changing `ChunkRecord.Embedding`, changing the generator, changing `vector(float)`, AspNet, symbol-name pooling, scoring outside the collection lock beyond the widen buffer, a `Vector128` kernel.

## Grounding (G1)

Microsoft Learn ([choose a type](https://learn.microsoft.com/dotnet/standard/floating-point#choose-a-type)) documents `BFloat16` as an 8-bit exponent with 7 explicit significand bits, same range class as `float`, introduced in .NET 11. `Half` tops out near 65504. `TensorPrimitives.CosineSimilarity` is `ReadOnlySpan<float>` only (`System.Numerics.Tensors` v11).

The Learn-cited BCL source (`BFloat16.cs` explicit `float` operator) rounds midpoint-to-even; it does not shift-truncate. `BFloat16.CreateTruncating(float)` calls that cast. `float.CreateTruncating(BFloat16)` is `(float)value`, which is the `<< 16` widen. The issue parenthetical "truncation of the low 16 bits" is stale relative to that source. The acceptance criterion is `(float)(BFloat16)original`, so the store keeps `CreateTruncating` and the test pins the cast, including a midpoint value (`0x3F818000`) where round-to-even differs from a raw shift. No human decision: implementing a bit-shift narrow would fail the acceptance criterion.

Code-memory impact: `searchVectors` is called only from `search` in the same file. Downstream of chunk search is `SemanticSearchService` → `StorageService.SearchChunksAsync`, plus `SqlQueryService.queryVectorAsync` via reflection. None of those name `T`. Float tests stay on `InMemoryVectorStore`.

## GitHub issues log

- (none yet)
