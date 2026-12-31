# Task: Nivara BFloat16 bits and loud cosine failures (#7 follow-up)

## Purpose

Two follow-ups on `khurram/7` / PR #18, before that PR merges. The human chose full Nivara narrowing and asked that a cosine or widen failure be an error, not a missing hit.

Reminder: if deferred work appears outside this plan, create a GitHub issue immediately (`gh issue create --repo uworxltd/CodeMemory`) and record it here. Do not start #8.

## Decisions already made

- Narrow float → `BFloat16` by dropping the low 16 bits: `(ushort)(BitConverter.SingleToUInt32Bits(value) >> 16)`. Not `(BFloat16)value` and not `CreateTruncating`. Those round midpoint-to-even. `0x3F818000` is the witness.
- Widen is the reverse shift: `<< 16`, then reinterpret as `float`. Batch it with `Vector128.Widen` + shift, scalar tail for the remainder. Then `TensorPrimitives.CosineSimilarity` on the two float spans. Do not score a `BFloat16` span.
- If `T` is `float`, scan the slice directly. No widen.
- No `Half` store, no `Half` kernel, no Nivara name in source, do not copy `NarrowFloatKernels.cs`.
- Any other non-float `T` keeps `CreateTruncating`. One `typeof(T) == typeof(BFloat16)` special case is the feature, not a kernel matrix.
- Remove the `catch { continue; }` around cosine. A scoring or widen failure must leave `SearchAsync`. Keep the NaN / score-threshold skip. A zero vector is NaN, not an exception.
- Stay on `khurram/7`. Update PR #18 when the work is done. Do not amend published commits.

## Blast radius

| Change | Affects | Downstream | Tests |
|---|---|---|---|
| Truncating narrow + shift widen in `InMemoryVectorStoreCollection` | Stored `BFloat16` bits, get, search | `StorageService.SearchChunksAsync`, `SemanticSearchService`, `SqlQueryService.queryVectorAsync` (still `SearchAsync<ReadOnlyMemory<float>>`) | Layout get/search/top-k. Float tests stay exact. |
| Remove cosine `catch` | Every vector search, including float | Same callers. A throw becomes a tool error instead of a short result list. | Layout search tests must still pass. NaN skip stays. |

Library files must still not mention `BFloat16` or `Half`: `StorageService`, `Models.cs`, `VectorSchema`, `IndexingEngine`, `SemanticSearchService`, `SqlQueryService`.

## Proposed changes

### 1. Bit helpers in the store file

File-local helpers in `src/CodeMemory.Mcp/Storage/InMemoryVectorStore.cs`. One comment: narrowing drops the low 16 bits; search must not run in `BFloat16`.

```csharp
static BFloat16 Narrow(float value)
{
    var bits = (ushort)(BitConverter.SingleToUInt32Bits(value) >> 16);
    return Unsafe.BitCast<ushort, BFloat16>(bits);
}

static void Widen(ReadOnlySpan<BFloat16> source, Span<float> dest)
{
    var bits = MemoryMarshal.Cast<BFloat16, ushort>(source);
    var i = 0;
    if (Vector128.IsHardwareAccelerated)
    {
        var limit = bits.Length & ~7;
        for (; i < limit; i += 8)
        {
            var packed = Vector128.Create(bits.Slice(i, 8));
            (Vector128<uint> lo, Vector128<uint> hi) = Vector128.Widen(packed);
            Vector128.ShiftLeft(lo, 16).AsSingle().CopyTo(dest.Slice(i, 4));
            Vector128.ShiftLeft(hi, 16).AsSingle().CopyTo(dest.Slice(i + 4, 4));
        }
    }

    for (; i < bits.Length; i++)
        dest[i] = BitConverter.UInt32BitsToSingle((uint)bits[i] << 16);
}
```

`storeVector`: `BFloat16` uses `Narrow`. `float` still copies. Other `T` stays `CreateTruncating`.

`materializeVector`: `BFloat16` uses `Widen` into the float copy.

`searchVectors`: `BFloat16` uses `Widen` into the existing stackalloc / `ArrayPool` span, then `TensorPrimitives.CosineSimilarity`. Delete `widenToFloat`.

### 2. Do not swallow cosine failures

Remove the `try/catch` in `scoreRows`. Leave the `double.IsNaN` and score-threshold skips. `SearchAsync` is already `IAsyncEnumerable`; an exception from `search` fails the enumeration. Do not catch it in the enumerator either.

### 3. Tests

In `InMemoryVectorStoreLayoutTests`:

- Get test asserts the shift round-trip, and that `0x3F818000` is not `(float)(BFloat16)original`.
- Magnitude above 65504 stays finite. Keep the `Half` contrast. No `Half` store.
- Search expectations, including the non-unit vector and the 1537 tail, use the truncated-then-widened row.
- Re-run top-k. If a query reorders, stop and name it. Do not lower a threshold and do not switch back to the cast.
- A zero stored vector is omitted (NaN), not thrown. A query whose length matches still returns the other rows.

`ARCHITECTURE.md`: one clause that narrowing drops the low 16 bits and read/search shift them back.

## Verification

- `dotnet build` before each implementation commit.
- Targeted layout tests and `VectorSearch_BFloat16Store_ReturnsScore` after the behavior change. This run already authorized testing this PR.
- `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore` before push.
- `dotnet test CodeMemory.slnx` before updating the PR body.
- G2 against this file and against #7, noting the human superseded the BCL-cast acceptance line.

## Planned commits

1. `docs: plan Nivara BFloat16 bits and loud cosine failures in TODO.md`
2. `Narrow BFloat16 by dropping the low 16 bits` — helpers, upsert, get, tests that pin truncation
3. `Widen BFloat16 with a shift before cosine similarity` — Vector128 widen, search expectations, top-k
4. `Surface cosine failures instead of skipping the row` — remove the catch, NaN test
5. `docs: remove TODO.md — plan executed` — only after G2

## Handoff

After push, update PR #18 so it no longer says the BCL cast is the narrow. Comment on #7 that the earlier handoff sentence about `CreateTruncating` is superseded: narrow is `>> 16`, widen is the `Vector128` shift, cosine exceptions propagate, top-k result, still 2 bytes per dimension.

## GitHub issues log

- #7 — STDIO `BFloat16` store (this follow-up amends the open PR; do not open a duplicate)
- #8 — int8 / LZ4 / mmap. Do not start.
