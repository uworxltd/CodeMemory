# TODO: Probe follow-ups (PR #23 / branch khurram/22)

> Plan-first artifact. Remove only after G2 clears.

## Reminder (iterative-work skill)
As each task executes, if you find deferred work or a concern outside this plan, create a tracked issue immediately via `gh issue create --repo uworxltd/CodeMemory` and record it in the GitHub issues log. Do not rely on memory.

## Problem

PR #23 probe surfaced two gaps:

1. **Search materializes every candidate record before scoring (production).** `InMemoryVectorStoreCollection.searchVectors` takes the lock, materializes every embedding-bearing row (and evaluates filter) into candidates, releases lock, then scores. Materialization copies strings/UTF8/embedding (`materializeVector` copies float[dim]) per candidate per query. The probe showed ~61 MB alloc/run for 12 queries over 458 chunks (dominates search cost; identical for float/BFloat16). For the common no-filter path we only need the embedding slot to score; only top-k winners need materialization.
2. **Probe lacks a pure-scan mode / larger-N confirmation.** The BFloat16 search win was counterintuitive (widen step) and likely cache/variance-sensitive on a small corpus; need a mode that isolates cosine-scan cost (no record materialization) and supports larger N.

## Proposed changes

### 1. Optimize no-filter vector search path (src/CodeMemory.Mcp/Storage/InMemoryVectorStore.cs)

No behavior/contract change. Keep filter path semantics identical.

- In `searchVectors`, split by `filterFunc is null`:
  - **No filter (common):** under lock collect lightweight candidates `(TKey Key, int Slot)` (no materialization). Snapshot buffer+dim as today. Score outside lock (unchanged scoring loop, but no record in hand). Select top-k. Then re-lock briefly to materialize only winning records by key lookup (skip if deleted). Return results.
  - **Filter present:** keep existing behavior (materialize under lock to evaluate filter, score outside lock).
- This removes per-candidate record+embedding-copy allocation on the no-filter path and reduces lock-held work.

Code sketch:
```csharp
if (filterFunc is null)
{
    List<(TKey Key, int Slot)> slots;
    lock (sync) { ... collect key+slot only ... }
    // score slots -> top (key, score)
    lock (sync) { materialize only winners by key }
}
else { existing path }
```

### 2. Probe: add pure-scan mode + larger-N support

- Add a "pure scan" measurement that scores vectors without record materialization by using a thin reflection-based scan harness? Or simpler: measure search on the store but also report a scan-only figure by timing cosine over the raw buffer snapshot (accessed via internal probe members) for the same query vectors. This isolates widen-vs-float cosine cost.
- Accept args for sizes / query count (already partially supported: `[repoRoot] [maxChunks]`); extend to `[repoRoot] [maxChunks] [queries]` or keep simple. Add a second run at larger N if corpus allows.
- Print pure-scan (buffer cosine only) median for float vs BFloat16 alongside existing end-to-end search.

### 3. Update README/PR with new numbers

## Blast radius

- `src/CodeMemory.Mcp/Storage/InMemoryVectorStore.cs` — `searchVectors` no-filter path only. Filter path unchanged. Public behavior unchanged (same results, same ordering rules). All existing vector-search callers use no filter or filter; semantic search passes no filter.
- `tests/CodeMemory.Probes/*` — probe-only.
- Risk: subtle concurrency/materialization bug. Mitigated by existing tests + targeted reasoning (re-lock to materialize winners; skip deleted keys).

## Verification

- `dotnet build tests/CodeMemory.Probes/CodeMemory.Probes.csproj -c Release`
- `dotnet run -c Release --project tests/CodeMemory.Probes --no-build -- float-vs-bf16 . 3000`
- Ask before running `dotnet test` (product code touched).
- `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore`

## Planned commits

1. `docs: plan search allocation probe follow-ups in TODO.md`
2. `perf: materialize only top-k winners in no-filter vector search`
3. `test: add pure-scan measurement to float-vs-bf16 probe`
4. `docs: record updated probe numbers`
5. `docs: remove TODO.md - plan executed`

## GitHub issues log

- [ ] PR #23 follow-up gaps (user requested to address on-branch instead of opening issues)
