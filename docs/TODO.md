# TODO: Float vs BFloat16 InMemoryVectorStore probe (issue #22)

> Plan-first artifact for `khurram/22` / issue #22. Remove this file only after the G2 pre-deletion review clears (branch-as-a-whole + branch-vs-plan).

## Reminder (from iterative-work skill)

As each task executes, if you find deferred work or a concern (known limitations, follow-ups, refactors) that is outside this plan, create a tracked issue immediately via `gh issue create --repo uworxltd/CodeMemory` and record its number in the **GitHub issues log** below. Do not rely on memory or wait until the plan finishes.

## Problem

The in-memory vector store default was switched to `BFloat16` (`AddCodeMemoryInMemoryStorage<BFloat16>` in `src/CodeMemory.Mcp/Program.cs`) but the actual gain/hit vs `float` was never measured. `InMemoryVectorStore<T>` has type-specific hot paths:

- **Write (`storeVector`)**: `float` copies the source span directly (`MemoryMarshal.Cast` + `Span.CopyTo`); `BFloat16` narrows element-wise (`BFloat16Bits.Narrow` loop).
- **Search (`searchVectors`)**: `float` computes cosine similarity directly over the stored float span; `BFloat16` widens each candidate row (`BFloat16Bits.Widen`) into a stack/rented `float[dim]` buffer, then computes cosine similarity via `TensorPrimitives.CosineSimilarity`.
- **Materialize / Get (`materializeVector`)**: `float` copies/casts; `BFloat16` widens (SIMD vectorized path in `BFloat16Bits.Widen`).
- **Memory**: embedding buffer is a contiguous `T[]` (`slotCount * dimension` elements). `BFloat16` is 2 bytes/element vs `float` 4 bytes/element => ~50% smaller embedding payload.

We need numbers (memory + latency + alloc + precision delta) on a realistic corpus to confirm the tradeoff.

## Proposed changes

### 1. New probe: `tests/CodeMemory.Probes/VectorStoreFloatVsBFloat16Probe.cs`

Manual, explicit probe (not in default `all` run; timing-sensitive). Registered as `float-vs-bf16`.

Design (A/B, same data, same queries):
- **Corpus (real repo content, deterministic):** walk the repo root for source/text files (skip `.git`, `.codememory`, `bin`, `obj`, `node_modules`, `artifacts`, `dist`, `target`, `__pycache__`), read text, split into simple line-window chunks (e.g. ~80 lines, overlap 0) to produce realistic `ChunkRecord`s. Embed chunk content with the real in-repo generator: `new NormalizingEmbeddingGenerator(new NgramEmbeddingGenerator())` (matches production host; deterministic, 1536-dim, L2-normalized).
- **Two stores, identical load:** `new InMemoryVectorStore<float>()` and `new InMemoryVectorStore<BFloat16>()`; for each, `GetCollection<string, ChunkRecord>("chunks")`, then upsert the same record set (same ids/content/embeddings). Report load counts.
- **Fixed query harness (literal codebase terms, n-gram-friendly):** hardcoded curated default list, e.g. `"InMemoryVectorStore"`, `"SemanticSearchService"`, `"IndexingEngine RunIndexingAsync"`, `"BFloat16 Narrow Widen"`, `"sql_query VECTOR_SEARCH"`, `"FileWatcherService"`, `"NgramEmbeddingGenerator"`, `"ChunkRecord Embedding"`, `"SymbolRecord FullName"`, `"TreeSitterSymbolExtractor"`. Embed each query with the same generator. (Optional args may override sizes/counts; default list stays curated for comparability.)
- **Metrics reported (A/B):**
  - Memory: dimension, live slots, element size, packed bytes (`liveSlots * dim * sizeof(T)`), actual buffer bytes/capacity (`buffer.Length * sizeof(T)`), buffer headroom.
  - Upsert: warmup + N measured iterations; median/min/max ms, ops/sec, allocated bytes/op (`GC.GetAllocatedBytesForCurrentThread` delta).
  - Search: warmup + N measured iterations over fixed query set (`top=10`); median/min/max, queries/sec, allocated bytes/op.
  - Get/materialize: warmup + N measured iterations over all ids; median/min/max, records/sec, allocated bytes/op.
  - Quality delta (BFloat16 precision hit): per-query top-10 id overlap count and mean/max absolute score delta vs float; aggregate mean/max.
- **Correctness guard:** assert/sanity-print that both stores return results for the same queries (non-empty where float is non-empty) and that score deltas are small (informational; not a failing test).
- Print `DEBUG` build warning (numbers only meaningful in `-c Release`). Print environment/runtime header.

Code sketch (shape):
```csharp
internal static class VectorStoreFloatVsBFloat16Probe
{
    public static int Run(string[] args)
    {
        // resolve repo root, build corpus + embeddings, build query vectors
        // RunCase<float>("float", corpus, queries)
        // RunCase<BFloat16>("BFloat16", corpus, queries)
        // print A/B comparison + quality delta
    }
}
```

### 2. `tests/CodeMemory.Probes/Program.cs`
- Add `"float-vs-bf16" => VectorStoreFloatVsBFloat16Probe.Run(args)` dispatch.
- Do **not** include in `all` (timing-sensitive / slower). Add Usage line.

### 3. `tests/CodeMemory.Probes/README.md`
- Document the new probe (what it measures, run command, notes/caveats, observed results to be filled after running).

### 4. `tests/CodeMemory.Probes/CodeMemory.Probes.csproj`
- Add `ProjectReference` to `..\..\src\CodeMemory.Mcp\CodeMemory.Mcp.csproj` (genuinely needed for real store + `NgramEmbeddingGenerator` + `NormalizingEmbeddingGenerator` + `ChunkRecord` transitively). Exception to the usual "no library reference" rule; note build-contention caveat.

### 5. `src/CodeMemory.Mcp/CodeMemory.Mcp.csproj`
- ~~Add `<InternalsVisibleTo Include="CodeMemory.Probes" />`~~ **Deviated (G1 decision, trivial blast radius):** no product-code change. The probe references `CodeMemory.Mcp` and uses reflection to construct the internal store/generator types and read internal buffer/slot counters. This avoids rebuilding `CodeMemory.Mcp` (which would contend with the running MCP server's locked DLLs on Windows) and keeps the change probe-only.

## Non-goals / decisions

- No new NuGet packages, no new probe project.
- No public API changes; `InternalsVisibleTo` is the minimal access path.
- No changes to store behavior/production defaults.
- Query set is hardcoded curated defaults (literal codebase terms) for reproducible A/B; sizes overridable by arg only if trivial.
- Not added to `all` (explicit-only perf probe).

## Probe lifecycle (iterative-work skill)

- Origin: implemented directly in `tests/CodeMemory.Probes/` (not temp-first) because the target location is already known/reusable per issue #22 and it must reference the real store.
- Reusability: **reusable** (regression/comparison gate for future vector-store storage changes). Final location: `tests/CodeMemory.Probes/`.
- Temp copy: none.

## Blast radius

- `tests/CodeMemory.Probes/*` (new probe + dispatch + README + csproj ref) — isolated manual probe project; not built by `dotnet test` / CI (no NUnit SDK, `IsTestProject=false`).
- `src/CodeMemory.Mcp/*` — **no changes** (deviation from original plan: no `InternalsVisibleTo` added; probe uses reflection to avoid rebuilding the running server's project).
- No changes to `src/CodeMemory/*`, no changes to store/runtime logic, no changes to indexing/search behavior.

Risk: building the probe references `CodeMemory.Mcp`. If `CodeMemory.Mcp` is already built/up-to-date it should not rebuild; but any forced rebuild would contend with a running MCP server's locked DLLs on Windows. Mitigation: no product source changes, so rebuild should not be required; do not kill the server.

## Verification

- `dotnet build tests/CodeMemory.Probes/CodeMemory.Probes.csproj -c Release` (may need server not locking outputs; note if blocked).
- `dotnet run -c Release --project tests/CodeMemory.Probes -- float-vs-bf16` (manual; capture observed results into README).
- Sanity: `dotnet build CodeMemory.slnx -c Release` (or at least the solution builds) unaffected; `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore` before push.
- Existing tests: not expected to be affected (no production code changes). Ask before running `dotnet test`.

## Planned commits

1. `docs: plan float vs BFloat16 vector store probe in TODO.md` (this file)
2. `test: add float-vs-bf16 in-memory vector store probe` (probe + csproj + InternalsVisibleTo + Program/README)
3. `docs: remove TODO.md — plan executed` (only after G2 clears)

(If review finds gaps, fix commits are added before step 3 and both G2 reviews re-run.)

## GitHub issues log

- [ ] #22 — Probe: measure InMemoryVectorStore float vs BFloat16 (memory/perf/quality A/B) (this plan)



