# TODO — Issue #13 STDIO VectorData backlog

Branch: `khurram/13`
Issue: https://github.com/uworxltd/CodeMemory/issues/13
Ping at planning: `0.8.2+f7dfc635451599d95f73a70e89770dc92392dd68`

As each task executes, if deferred work or a concern appears that is outside this plan, record it in the GitHub issues log below. Do not open a follow-up issue until the human confirms — this session's instruction is to share suggestions and open issues only after an OK. Do not rely on memory; compaction can drop items that are only in chat.

## Problem

Three verified gaps in the STDIO VectorData path. Checked against this tree and issue #13.

1. **Score filter is inverted.** `SemanticSearchService.SearchByTextAsync` keeps `Score <= 1.0 - minimumSimilarity`. The store returns `TensorPrimitives.CosineSimilarity` (higher = more similar) and sorts descending. `sql_query` publishes the same value as `__score`. The tool text already says a higher `minimumSimilarity` keeps only highly relevant hits. With similarity scores, `minimumSimilarity: 0.5` drops a perfect match (`~1.0`) and keeps weaker hits.
2. **Declared distance does not match the computed score.** `ChunkRecord` and `VectorSchema.CreateChunkDefinition` declare `DistanceFunction.CosineDistance`. `InMemoryVectorStore.SearchAsync` ignores that and always computes cosine similarity. `GetCollection` drops the `VectorStoreCollectionDefinition` argument, so the schema distance is not consulted at search time.
3. **L2 normalization has no single owner.** `NgramEmbeddingGenerator.generate` already L2-normalizes. `IndexingEngine` normalizes again in the full-index, text-file, and single-file loops. `SemanticSearchService` normalizes the query. `SqlQueryService.queryVectorAsync` and `reRankBySimilarityAsync` pass the generator vector through raw. A swapped generator that does not normalize makes stored vectors and SQL query vectors disagree.
4. **Architecture docs describe a host that is not in this tree.** `ARCHITECTURE.md` still has a 10.1.0 pin, a Semantic Kernel connector table, a hybrid EF store, an `IndexingHostedService` flow, and ONNX/Ollama providers. `docs/adr/Library-Embeddings-01.md` still lists an HTTP host and an extensions project that is not in this repo.

Out of scope (do not do these): DataIngestion package, store-owned auto-embedding, durable backend, swapping `InMemoryVectorStore` for `CommunityToolkit.VectorData.InMemory`, replacing `NgramEmbeddingGenerator`, issue #7 BFloat16 storage width. Any vector must stay readable as `ReadOnlyMemory<float>`.

## Decisions (do not reopen)

From issue #13. Record 1–6 in docs. Implement 7 as the normalization owner.

1. Manual embedding stays. `ChunkRecord.Embedding` remains a retrievable float vector. Callers keep calling `IEmbeddingGenerator`. Do not switch the property to a string source type.
2. DataIngestion is watch-only. No package reference.
3. This host keeps three `InMemoryVectorStore` collections: `symbols`, `relationships` (no vector), `chunks` (vector). A future durable split is not this task.
4. In-memory is the STDIO store, not a stand-in for another engine. String `SearchAsync` stays lexical token overlap.
5. Store limits stay until a task changes them: `GetCollection` ignores the definition, no store/collection `EmbeddingGenerator`, `GetDynamicCollection` throws, string search stays lexical.
6. Published score is cosine similarity. Higher is more similar. Not `Score <= 1 - minimumSimilarity`.
7. **Normalization owner (Task 3):** callers do not normalize. The STDIO host wraps the registered `IEmbeddingGenerator` so indexing, `semantic_search`, and `sql_query` all see a unit vector. `NgramEmbeddingGenerator` stays the default and keeps its own normalize. A second pass on an already-unit vector is a no-op. The `CodeMemory` library still must not construct a generator.

The alternative (every caller normalizes, including both SQL paths) was rejected for this branch: a new call site can forget it again.

## Proposed changes

### Task 2 — score direction

- `src/CodeMemory/Storage/Models.cs`: `ChunkRecord.Embedding` attribute `DistanceFunction.CosineSimilarity`.
- `src/CodeMemory/Storage/VectorSchema.cs`: same on `CreateChunkDefinition`.
- `src/CodeMemory/Services/Query/SemanticSearchService.cs`: when `minimumSimilarity > 0`, keep `Score >= minimumSimilarity`. Leave the `top`-then-filter shape. Do not pass `ScoreThreshold` into the store (wider behavior change: would fill `maxResults` from the qualifying set instead of filtering an already truncated top).
- Do not edit `SemanticSearchTool` unless the description still disagrees after the filter fix. It already says higher values return only highly relevant results.
- Do not change `SearchByVectorAsync`. It has no indexed callers and does not take a threshold.
- Do not change `InMemoryVectorStore.SearchAsync` score direction.

Sketch:

```csharp
if (minimumSimilarity > 0)
    results = results.Where(r => r.Score >= minimumSimilarity).ToList();
```

Test: `tests/CodeMemory.Tests/Services/Query/SemanticSearchServiceTests.cs`. NUnit 4, `Assert.That`, no `[TestCase]`. Fake `IEmbeddingGenerator` returns controlled 1536-d vectors (`TestConstants.EmbeddingDimension`). Store two chunks, search with a mid-range threshold:

- a near-identical chunk survives
- an opposite chunk does not
- raising the threshold cannot drop the perfect match while keeping the weaker one

`SearchChunksAsync_ReturnsResultsOrderedByScore` must still pass without reversing score order. That test is not edited.

### Task 3 — one L2 owner

- New `src/CodeMemory.Mcp/Embeddings/NormalizingEmbeddingGenerator.cs`: decorator over `IEmbeddingGenerator<string, Embedding<float>>`. L2-normalizes each returned vector. Zero-norm vectors stay zero. Forwards `GetService` / `Dispose` to the inner generator.
- `src/CodeMemory.Mcp/Program.cs`: register the concrete `NgramEmbeddingGenerator`, and register `IEmbeddingGenerator<string, Embedding<float>>` as the decorator around it. Do not register the n-gram type as the interface directly.
- Remove the four caller-side normalize loops:
  - `IndexingEngine` full-index, text-file, and single-file loops
  - `SemanticSearchService` query normalize
- `SqlQueryService` stays a pass-through. It receives the wrapped generator from DI. Do not add a second normalize there.

`SqlQueryServiceTests.createServices()` and other tests that `new NgramEmbeddingGenerator()` stay valid because the default generator already normalizes.

**Test trap:** `CosineSimilarity(raw, L2(raw))` is already 1 for any non-zero vector. Asserting only "cosine of stored vs query is 1" passes on today's split and does not prove a single owner. The regression test must assert both sides are unit length and element-wise equal to the decorator output.

Test shape:

- Decorator unit test: a non-unit vector becomes unit length; an already-unit vector is unchanged (second pass is a no-op); a zero vector stays zero.
- Index path: `IndexingEngine` constructed with the decorator around a non-normalized fake stores a unit vector equal to `decorator.Generate(text)`, not the raw fake output. `ProcessFileAsync` on a `.cs` or `.txt` file is enough; do not require a full repo index.
- SQL path: `SqlQueryService` constructed with the same decorator. After storing that unit vector, a same-text `ORDER BY SIMILARITY` / vector search returns `__score` of 1, and the stored embedding equals the decorator output (norm 1, element-wise). Do not treat cosine-alone as proof.

`GenerateAsync_SameInput_IsDeterministicAnd1536` must still pass. Do not change `NgramEmbeddingGenerator` except if a comment would be required — it should not.

### Task 1 — docs, after the code lands

Record decisions 1–6, and decision 7's owner, in a short section of `ARCHITECTURE.md`. No new ADR. Do not pin method signatures.

Delete, do not warn over:

- 10.1.0 pin
- Semantic Kernel Sqlite / Postgres / SQL Server connector table
- hybrid EF store / `HybridStorageService`
- `IndexingHostedService` flow that names `CodeMemory.AspNet`
- ONNX / Ollama provider table and `CodeMemory.AspNet.Extensions`
- the existing "later sections describe a host that is not here" warning, once those sections are gone

Keep the STDIO three-collection schema. Published score wording must say cosine similarity, higher is more similar. String search stays lexical.

In `docs/adr/Library-Embeddings-01.md`:

- Keep the n-gram default and "`IEmbeddingGenerator` is the only embedding interface."
- Remove the HTTP host row and the extensions-project ONNX generators.
- Replace "swap the generator and callers stay correct" with a sentence that names the host decorator as the L2 owner. Callers do not normalize.
- Remove "both hosts" / "all storage providers (inmemory, sqlite, pgvector, sqlserver)" claims that describe projects not in this tree.

Name `CommunityToolkit.VectorData.*` only if a future durable store is mentioned. Do not document `Microsoft.SemanticKernel.Connectors.InMemory`, `Sqlite`, or `Postgres` as current names.

No package reference changes. No runtime change in the docs commit.

## Blast radius

| Change | Symbols / files | Downstream | Tests that cover it |
|---|---|---|---|
| Filter `Score >= minimumSimilarity` | `SemanticSearchService.SearchByTextAsync` | `SemanticSearchTool.SemanticSearchAsync` → `ISemanticSearchService.SearchAsync`. No other indexed caller. | New service test. No existing `SemanticSearchService` test. |
| `DistanceFunction.CosineSimilarity` | `ChunkRecord`, `VectorSchema.CreateChunkDefinition` | `StorageService.InitializeAsync` calls `CreateChunkDefinition`, but `InMemoryVectorStore.GetCollection` ignores the definition. Search score direction does not change. | `SearchChunksAsync_ReturnsResultsOrderedByScore` must stay green and must not be reversed. |
| Remove caller normalize | `IndexingEngine` (3 loops), `SemanticSearchService` | File watcher and full index call `IndexingEngine`. `ProcessFileAsync` callers in tests construct the engine without a generator today, so those paths store chunks without embeddings and are unaffected. | New decorator + index test. Existing `IndexingEngineProcessFileTests` pass no generator. |
| Host decorator | `Program.cs` registration, new type | `IndexingEngine`, `SemanticSearchService`, `SqlQueryService`, `StorageService` all resolve `IEmbeddingGenerator` from DI in the STDIO host. Tests that `new NgramEmbeddingGenerator()` bypass `Program.cs` and stay on the self-normalizing default. | New decorator test. `NgramEmbeddingGeneratorTests`. `SqlQueryServiceTests` unchanged. |
| Docs | `ARCHITECTURE.md`, `Library-Embeddings-01.md` | Agents reading those files. No runtime. | None. |

`SearchByVectorAsync` is public and unfiltered. No indexed caller. Left alone on purpose.

## Verification

Ask before `dotnet test`. Build is allowed before each commit.

1. After Task 2: `dotnet build CodeMemory.slnx` and, once confirmed, the new `SemanticSearchService` test plus `SearchChunksAsync_ReturnsResultsOrderedByScore`.
2. After Task 3: build, then the decorator / index / SQL normalization tests plus `GenerateAsync_SameInput_IsDeterministicAnd1536`.
3. Before push: `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore` (after a whitespace format if needed). Full `dotnet test` only after the human confirms, including the post-PR test pass requested in this session.
4. G2 review of the branch against this file before deleting it.

## Planned commits

1. `docs: plan issue 13 VectorData backlog in TODO.md` (this file)
2. `Fix semantic_search minimumSimilarity to keep higher cosine scores` (Task 2 code + regression test)
3. `Give L2 normalization a single host-owned wrapper` (Task 3 decorator, registration, remove caller loops, tests)
4. `Record STDIO VectorData decisions and drop stale host docs` (Task 1)
5. Any G2 fix commits, then `docs: remove TODO.md — plan executed`

## GitHub issues log

- [x] khurram-uworx/CodeMemory#156 — downstream: SQL Server still publishes distance; L2 owner is not in the library package AspNet will consume. Created while writing Task 1 docs, at the human's request.

## Grounding (filled at G1, before implementation)

Microsoft Learn (2026-12-31), package surface 11.1.0:

- `DistanceFunction.CosineSimilarity` is a `const string`. Remarks: similarity = 1 - distance; -1 opposite, 0 orthogonal, 1 identical. Official samples declare it on a readable `ReadOnlyMemory<float>?` vector property. Changing the attribute and `VectorSchema` to `CosineSimilarity` matches that contract and the value `SearchAsync` already computes. Do not flip the store to distance.
- Manual embedding is `ReadOnlyMemory<float>` generated by the caller and readable back. Automatic embedding (string source type + store `IEmbeddingGenerator`) is what Learn calls recommended, and those properties do not return the stored vector. Issue #13 decision 1 already rejects that. No new decision. Do not add an `EmbeddingGenerator` to the store.
- `DelegatingEmbeddingGenerator<TInput,TEmbedding>` lives in `Microsoft.Extensions.AI.Abstractions` 11.1.0, already referenced by `CodeMemory.Mcp`. `GenerateAsync` is virtual; `InnerGenerator` and the constructor are protected. The Task 3 decorator subclasses that type instead of hand-rolling `IEmbeddingGenerator`. Same owner, same registration. Not a plan change.
- Learn's how-to uses `CommunityToolkit.VectorData.InMemory` as a sample and says replace it for production. Decision 4 stands: this tree's store stays the in-repo one. String search stays lexical.
- `ScoreThreshold` is not used. The store treats it as a floor (`score < threshold` dropped). Passing it would change top-k fill. Left out, as planned.

Code-memory blast radius matches the table above. `SearchByTextAsync` is only called by `SearchAsync`. `CreateChunkDefinition` is only called by `StorageService.InitializeAsync`. No indexed caller of `SearchByVectorAsync`.

No grounding red flag. The discussed plan stands. Implementation follows the user's "implement the plan" clearance.
