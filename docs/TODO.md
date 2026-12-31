# TODO — #6 flat embedding buffer, UTF-8 text, string pool

Branch: `khurram/6` off `main`. Issue: https://github.com/uworxltd/CodeMemory/issues/6

As each task executes, if deferred work or a concern appears that is outside this plan, create a GitHub issue immediately (`gh issue create --repo uworxltd/CodeMemory`) and record its number in the GitHub issues log. Do not hold it in memory. Do not start #7 or #8. Do not open issues for int8, LZ4, or memory-mapped files — those already live in #8.

## Problem

#4 replaced Memori with an in-repo store, but the store is still a dictionary of caller objects.

`InMemoryVectorStoreCollection<TKey, TRecord>` (`src/CodeMemory.Mcp/Storage/InMemoryVectorStore.cs`) does `records[key] = record` into a `ConcurrentDictionary<TKey, TRecord>`. Search reflects `ReadOnlyMemory<float>` off that object and calls `TensorPrimitives.CosineSimilarity`. Chunk text stays a UTF-16 `string`. There is no element type, no flat buffer, and no string pool.

That layout forces the #7 `BFloat16` change to be a second rewrite. This issue owns the layout while the element type is still `float`, so scores stay exactly comparable and #7 is a type-argument change plus a widen.

Stop check already passed: no `PackageReference` to `Memori` and no `using Memori.` in `src/` or `tests/`.

## Decisions already made (do not re-litigate)

- Library stays neutral. `StorageService`, `ChunkRecord`, `IndexingEngine`, `SemanticSearchService`, and `SqlQueryService` stay on `float` and on `Microsoft.Extensions.VectorData` / `Microsoft.Extensions.AI`. Do not move the store into `src/CodeMemory`. #4 put it in `src/CodeMemory.Mcp/Storage/`, which is the composition-root side. Leave it there.
- Constraint is `where T : struct, IBinaryFloatingPointIeee754<T>`, not `IFloatingPointIeee754<T>`. On .NET 11, `Decimal32` / `Decimal64` / `Decimal128` implement the wider interface and must not be accepted. `float`, `double`, `Half`, and `System.Numerics.BFloat16` implement the binary one. `NFloat` also does; do not add a `typeof(T)` allow-list to exclude it.
- Host stays closed on `float`. A non-generic `InMemoryVectorStore : InMemoryVectorStore<float>` keeps every existing `new InMemoryVectorStore()` and `Program.cs` unchanged. `Program.cs` and `StorageService` must contain no `BFloat16`, `Half`, or quantization type.
- Public VectorData surface stays `ReadOnlyMemory<float>`. Materialize float on Get/Search by converting `T` → `float`. Do not make `ChunkRecord<T>`.
- Generator stays the existing n-gram. Do not edit it. Do not change the dimension contract. Stride is the collection dimension, not a hard-coded 1536.
- Score direction stays higher-cosine-is-better. Do not change `vector(float)`.
- Search in this issue runs only for `T = float`, directly on the buffer slice. Any other `T` throws. Do not call `TensorPrimitives` on `Half` or `BFloat16`. #7 owns the widen.
- Not in this issue: int8, LZ4, memory-mapped files, SIMD-over-narrow-type, AspNet, switching STDIO to `BFloat16`, recall study.

## Proposed changes

### 1. Generic store, float facade

In `src/CodeMemory.Mcp/Storage/InMemoryVectorStore.cs`:

```csharp
internal class InMemoryVectorStore<T> : VectorStore
    where T : struct, IBinaryFloatingPointIeee754<T>
{
}

internal sealed class InMemoryVectorStore : InMemoryVectorStore<float>
{
}
```

`GetCollection<TKey, TRecord>` returns `InMemoryVectorStoreCollection<TKey, TRecord, T>`. Public method signatures that `SqlQueryService` reflects stay:

- `GetAsync(Expression<Func<TRecord, bool>> filter, int top, FilteredRecordRetrievalOptions<TRecord>? options, CancellationToken)`
- `SearchAsync<TInput>(TInput searchValue, int top, VectorSearchOptions<TRecord>? options, CancellationToken)`

`GetService` recognizes `InMemoryVectorStore`, `InMemoryVectorStore<T>`, and `VectorStore`.

One comment only: the buffer is generic so #7 can close `T`, while search in this issue runs only for `float` because `TensorPrimitives` on `Half` / `BFloat16` is a scalar loop.

### 2. Flat embedding buffer (chunk collections only)

Replace `ConcurrentDictionary<TKey, TRecord>` with a key→slot map plus compact rows. Do not retain the caller's `TRecord` or its `float[]`.

- One `T[]` per collection that has a `ReadOnlyMemory<float>` / `ReadOnlyMemory<float>?` vector property. Symbols and relationships get no buffer.
- Vector `i` is `buffer.AsMemory(slot * dimension, dimension)`.
- Stride: vector `Dimensions` from the `VectorStoreCollectionDefinition` passed to `GetCollection` when that definition names a vector property; otherwise the length of the first stored non-empty embedding. A later vector of a different length fails the upsert. Null embedding stores no slot. Empty `ReadOnlyMemory<float>` is distinct from null and is also not a buffer slot (search already skips length 0).
- Grow by allocating a new `T[]` and copying. One live array after growth. Reuse freed slots. A collection lock covers slot allocation and buffer replacement. Search snapshots buffer + slot map under the lock, then scores outside it.
- Write: `T.CreateTruncating(floatValue)`. Read for `T = float`: bit copy via `MemoryMarshal.Cast<T, float>`, not `CreateTruncating`, so scores and retrieved values match the previous store exactly. Read for any other `T`: `float.CreateTruncating`.
- Materialized `ChunkRecord.Embedding` is a new `float[]` (a copy, not a slice of the owned buffer) so callers cannot mutate the store.

### 3. UTF-8 text and string pool

- Every string property is UTF-8 at rest. Null stays null, distinct from empty. Materialize with `Encoding.UTF8.GetString` before any filter and before return. Valid .NET strings, including non-ASCII, round-trip. Unpaired surrogates are not a goal.
- Pool `FilePath`, `Language`, `Kind`, and `RelationshipType` in a per-collection pool keyed by UTF-8 bytes (`ByteArrayComparer`), not `string.Intern`. Rows store a pool id. The pool dies with the collection (`EnsureCollectionDeletedAsync` / dispose).
- Do not pool `Content`, ids, symbol names, `Documentation`, or `MetadataJson`. Those are per-row `byte[]`.
- Scalars stay on the row. Skip get-only properties (`IsPublic`, `IsStatic`, `IsSealed`); they keep working because `Modifiers` is materialized.
- Construct `TRecord` with `Activator.CreateInstance<TRecord>()` and set writable properties. Do not hand back the caller's instance.

### 4. Search

When `typeof(T) == typeof(float)`, score the buffer slice with `TensorPrimitives.CosineSimilarity` via `MemoryMarshal.Cast<T, float>`. Keep the existing string-query branch; it tokenizes materialized text. When `T` is not `float`, `SearchAsync` throws `NotSupportedException` and does not call `TensorPrimitives`. Filters still compile against materialized `ChunkRecord` / `SymbolRecord` / `RelationshipRecord`.

### 5. Internal probes, not a public stats API

The collection stays file-local. `InMemoryVectorStore<T>` exposes internal probes that tests reach through `InternalsVisibleTo` (already on `CodeMemory.Mcp` for `CodeMemory.Tests`):

- the one live embedding `T[]`, its stride, and the live slot count for a collection name
- the distinct pooled UTF-8 count for a property name

No public memory-stats API.

### 6. Tests

New `tests/CodeMemory.Tests/Storage/InMemoryVectorStoreLayoutTests.cs`. NUnit, `Assert.That`, `Method_Scenario_ExpectedBehavior`, no `[TestCase]`.

- N chunk upserts leave one `T[]`. Stride is the collection dimension. Live slots equal N.
- `T = float`: retrieved embeddings match the written floats exactly. Cosine top-k matches a local `TensorPrimitives.CosineSimilarity` with zero tolerance.
- `new InMemoryVectorStore<BFloat16>()`: write a short float vector, read a finite float. Not bit-exact. `SearchAsync` on that store throws.
- Content round-trips non-ASCII (`日本語`, accented text). Many rows with one `FilePath` produce one pooled UTF-8 value.
- Existing storage, SQL, and semantic-search tests stay green. Do not edit them unless a contract we intentionally changed makes an assertion stale (copy-on-upsert instead of retaining the caller object). If that happens, diagnose first; do not weaken a test to hide a bug.

## Blast radius

- **Edited:** `src/CodeMemory.Mcp/Storage/InMemoryVectorStore.cs`. New test file under `tests/CodeMemory.Tests/Storage/`.
- **Not edited:** `StorageService`, `Models.cs`, `VectorSchema`, `SqlQueryService`, `TableSchemaProvider`, `Program.cs`, `ServiceCollectionExtensions`, n-gram generator. They keep compiling against `VectorStore` / `VectorStoreCollection<TKey, TRecord>` / `ReadOnlyMemory<float>`.
- **Downstream callers of the concrete type:** 12 `new InMemoryVectorStore()` sites (tests + `ServiceCollectionExtensions`). The non-generic facade keeps those source-compatible. They all flow through `GetCollection` + `UpsertAsync` / `GetAsync` / `SearchAsync` / `DeleteAsync` / `EnsureCollectionDeletedAsync`.
- **Reflection:** `SqlQueryService.findGetAsyncFilterMethod` and `queryVectorAsync` bind by method name and parameter count on the runtime collection type. Signatures must not change. Error string `InMemoryVectorStore backend required` stays.
- **Behavior change:** upsert no longer retains the caller object. Mutating a record after upsert must not change the store. Get returns a new instance. Enumeration order may follow slot order instead of `ConcurrentDictionary` order. Unordered SQL/tests that assert exact row sequence are the risk. Ordered queries are not.
- **Tests that cover the surface:** `StorageServiceTests`, `StorageServiceDeleteTests`, `StorageServiceClearAllTests`, `SqlQueryServiceTests`, `SqlQueryServiceJoinTests`, `SemanticSearchServiceTests`, `NormalizingEmbeddingGeneratorTests`, indexing and file-watcher tests that construct `InMemoryVectorStore`.

## Verification

Ask before `dotnet test`. Build is allowed as step verification.

1. `dotnet build CodeMemory.slnx --nologo` after the store change and after the tests.
2. After human confirmation: targeted `dotnet test` for `CodeMemory.Tests` storage, SQL, and semantic-search filters, then the layout tests.
3. Before push: `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore`.

## Planned commits

1. `docs: plan #6 flat embedding buffer in TODO.md`
2. `Store chunk embeddings in one generic buffer` — generic store, flat `T[]`, copy-on-upsert, float-only search, UTF-8 + pool, internal probes.
3. `Test flat buffer, UTF-8 round-trip, and BFloat16 smoke` — layout tests.
4. `docs: remove TODO.md — plan executed` — only after G2 clears.

Fix commits, if a review finds a gap, are additive. Do not amend.

## GitHub issues log

- [x] #4 — Memori replacement. Done. Prerequisite for this issue. Not reopened.
- [ ] #7 — next issue. STDIO closes `T` as `BFloat16` and widens before `TensorPrimitives`. Do not start it here.
- [ ] #8 — parking lot for int8, LZ4, memory-mapped files. Do not implement. Do not file duplicates.

## Grounding

Resistance G1, after the plan commit, before implementation. Implementation does not start until the human clears this plan.

Microsoft Learn ([floating-point](https://learn.microsoft.com/dotnet/standard/floating-point), [IBinaryFloatingPointIeee754](https://learn.microsoft.com/dotnet/api/system.numerics.ibinaryfloatingpointieee754-1?view=net-11.0), [BFloat16](https://learn.microsoft.com/dotnet/api/system.numerics.bfloat16?view=net-11.0), [TensorPrimitives.CosineSimilarity](https://learn.microsoft.com/dotnet/api/system.numerics.tensors.tensorprimitives.cosinesimilarity?view=net-11.0-pp)):

- `IBinaryFloatingPointIeee754<T>` is the binary (radix-2) constraint. `IFloatingPointIeee754<T>` does not restrict the radix, so it admits `Decimal32`. The binary constraint is the one that rejects the decimal types. `BFloat16` implements it. `NFloat` also does; no allow-list, per the issue.
- `BFloat16.CreateTruncating<TOther>` and `float.CreateTruncating<TOther>` exist. A throwaway probe (`C:\Users\khurram.aziz\AppData\Local\Temp\opencode\bfloat-probe`, not incorporated) confirmed `BFloat16.CreateTruncating(1.25f)` round-trips through `float.CreateTruncating` as a finite `1.25`, and `float.CreateTruncating(1.25f)` is identity. Not a reusable probe.
- `TensorPrimitives.CosineSimilarity(ReadOnlySpan<float>, ReadOnlySpan<float>)` returns `float`. There is also `CosineSimilarity<T>` where `T : IRootFunctions<T>`. That generic overload would compile for `BFloat16` and is the slow path this issue must not call. Search must use the `float` overload only, behind `typeof(T) == typeof(float)`. Assign the `float` score to `double` the way the current store does, so scores match.
- VectorData 11.1.0: `VectorStoreCollectionDefinition.Properties` includes `VectorStoreVectorProperty.Dimensions`. That is the collection dimension when `StorageService` passes `VectorSchema.CreateChunkDefinition`.

Code-memory: the only production constructor of `InMemoryVectorStore` is `ServiceCollectionExtensions`. Twelve test sites construct it. `SqlQueryService` binds `GetAsync` (4 parameters, first is `Expression<>`) and generic `SearchAsync` (4 parameters) by reflection. Those signatures stay. Blast radius in the section above still matches.

No new decision. The plan stands as written. Waiting on human clearance before implementation.
