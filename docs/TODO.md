# Plan: Remove Memori dependency (#4)

Issue: https://github.com/uworxltd/CodeMemory/issues/4
Branch: `khurram/4`

Reminder: if deferred work or a concern appears while executing, create a GitHub issue immediately (`gh issue create --repo uworxltd/CodeMemory`) and record it in the GitHub issues log. Do not hold it in memory.

## Problem

STDIO still depends on the `Memori` 0.3.0 package for two concrete types:

- `InMemoriVectorStore` — constructed only by `CodeMemory.Mcp.Extensions.ServiceCollectionExtensions` and by tests
- `NgramEmbeddingGenerator` — registered only in `CodeMemory.Mcp/Program.cs`, and constructed in SQL tests

The library already speaks only `VectorStore` and `IEmbeddingGenerator<string, Embedding<float>>`. The preliminary commit on this branch moved storage wiring into the MCP host and dropped the Memori package reference from `CodeMemory.csproj`. The package reference still sits on `CodeMemory.Mcp` and `CodeMemory.Tests`.

## Decisions already made

- Both concrete types live in `CodeMemory.Mcp` only. Do not put them back in `src/CodeMemory/`.
- Copy Memori's implementations. Do not redesign. Source: `E:\khurram-uworx\Memori` (owner's library; copying is allowed).
- Store stays a `ConcurrentDictionary<TKey, TRecord>` of caller objects. Search stays `TensorPrimitives.CosineSimilarity` on `ReadOnlyMemory<float>`. Higher score is better. Do not invert into a distance.
- Generator stays 1536-d, n-grams 2/3/4, 4 hashes, static `HashCode.Combine(int, int)`, L2 via `TensorPrimitives`. Do not "improve" the hash.
- Do not absorb #6 (generic flat buffer / UTF-8 / string pool), #7 (`BFloat16`), or #8 (int8 / LZ4 / MMF).
- Uncommitted-at-start work is already committed as the preliminary baseline. Do not revert the brace-style extractor / validator / join-test edits or the skills.

## Proposed changes

1. Copy `E:\khurram-uworx\Memori\src\Memori\Storage\InMemoriVectorStore.cs` to `src/CodeMemory.Mcp/Storage/InMemoryVectorStore.cs`.
   - Namespace `CodeMemory.Mcp.Storage`.
   - Type name `InMemoryVectorStore` (drop the Memori typo). Collection type can stay a file-local class.
   - `internal`. Tests already have `InternalsVisibleTo` from `CodeMemory.Mcp`.
   - Keep the string-search branch, `EnsureCollectionDeletedAsync(name)` dropping the collection (the #141 empty-after-clear invariant), and the `VectorStoreCollection` overrides SQL reflects (`GetAsync(filter, top, ...)` and `SearchAsync<TInput>` with 4 parameters).
   - Update `GetService` to the new type name.
2. Copy `E:\khurram-uworx\Memori\src\Memori\Embeddings\NgramEmbeddingGenerator.cs` to `src/CodeMemory.Mcp/Embeddings/NgramEmbeddingGenerator.cs`.
   - Namespace `CodeMemory.Mcp.Embeddings`.
   - `internal`. Algorithm unchanged, including `HashCode.Combine`.
3. Point `ServiceCollectionExtensions` at `InMemoryVectorStore`. It remains the only production constructor of the store.
4. Point `Program.cs` at the in-repo generator. It remains the only production reference to the concrete generator.
5. Remove `PackageReference Include="Memori"` from `CodeMemory.Mcp.csproj` and `tests/CodeMemory.Tests/CodeMemory.Tests.csproj`.
6. Switch test usings from `Memori.Storage` / `Memori.Embeddings` to the Mcp namespaces. Signatures that only call `GetCollection` may take `VectorStore`.
7. Update the `StorageService.ClearAllAsync` comment that still names `InMemoriVectorStore`. Do not change behavior.
8. Docs: stop saying Memori is the required/default package.
   - `README.md`, `src/CodeMemory/README.md`
   - `ARCHITECTURE.md` Memori-as-provider claims only. Do not rewrite AspNet chapters.
   - `AGENTS.md` lines that still say Memori is the embedding implementation or point agents at the Memori NuGet.
   - `docs/adr/Library-Embeddings-01.md`: implementation now lives in `CodeMemory.Mcp`; `Program.cs` is still the only production registration.

No file header on the copies. Provenance goes in the ADR.

## Version skew

The clone is Memori 0.3.1 (`net10.0`). This repo references package 0.3.0. Copy the two files from the clone. Existing tests are the parity check against 0.3.0 behavior. If a test fails because the clone diverged, reconcile toward current test behavior. Do not silently take a 0.3.1 behavior change.

## Verification

Ask before `dotnet test`.

- `dotnet build` the solution after the copy and after wiring.
- After tests are allowed: `dotnet test` (or the storage / SQL / indexing subset first if the full suite is long).
- Grep `src/` and `tests/` for `PackageReference Include="Memori"` and `using Memori.` — must be empty.
- Grep `src/CodeMemory/` for `InMemoryVectorStore` and `NgramEmbeddingGenerator` — must be empty (comment in `StorageService` may mention the old name only if rewritten not to).

## Planned commits

1. `cbfd821` — already landed: preliminary host split, skills, brace-style edits.
2. `docs: plan Memori removal in TODO.md` — this file.
3. Copy the in-memory vector store into `CodeMemory.Mcp`.
4. Copy the n-gram generator into `CodeMemory.Mcp` and rewire host + tests; drop the Memori package.
5. Update docs so Memori is no longer the required/default provider.

Fix commits may follow if review or tests find a gap. Do not squash.

## Blast radius

- New files under `src/CodeMemory.Mcp/Storage/` and `src/CodeMemory.Mcp/Embeddings/`. No library callers. Downstream is `ServiceCollectionExtensions`, `Program.cs`, and tests that `new` the store or generator.
- `StorageService` behavior must not change. Callers: indexing engine, semantic search, file watcher, MCP tools via `IStorageService`.
- `SqlQueryService` reflects `GetAsync` / `SearchAsync` on whatever `VectorStore` the host registered. Covered by `SqlQueryServiceTests`, `SqlQueryServiceJoinTests`, `SqlQueryServiceBenchmarkTests`.
- Storage tests (`StorageServiceTests`, delete, clear-all) and indexing tests go through `BaseServicesTests.CreateStorage`, which news the concrete store.
- Docs-only blast on the last commit.

## GitHub issues log

- [x] #4 — this work (pre-existing)
- [x] #6 — flat generic buffer, after this (pre-existing, do not absorb)
- [x] #7 — STDIO `BFloat16`, after #6 (pre-existing, do not absorb)
- [x] #8 — deferred int8 / LZ4 / MMF (pre-existing, do not start)

## Out of scope

#6, #7, #8. AspNet doc rewrite. Relationship-extractor behavior. SQL validator behavior.
