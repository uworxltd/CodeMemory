# TODO — PR 15 follow-ups

Branch: `khurram/13` (existing). Do not commit `opencode.json`.

## Problem

Two follow-ups from the issue #13 review.

1. `docs/adr/Observability-01.md` still describes `CodeMemory.AspNet`, `CodeMemory.ServiceDefaults`, Prometheus, Grafana, and Aspire. None of those are in this tree. An agent reading it will recreate that host.
2. The review claimed `semantic_search` can drop a qualifying hit by filtering after top-k. That claim is wrong for this store. `InMemoryVectorStore.SearchAsync` scores every row, sorts descending, then returns `top`. A chunk outside that prefix has a lower score than every chunk inside it. A minimum-score filter on a true top-k cannot recover an extra qualifier. Passing `ScoreThreshold` does not change which hits this store returns. Do not ship a no-op behavior change and call it a fill fix.

## Proposed changes

- Rewrite `docs/adr/Observability-01.md` so it describes this tree. Keep the decision that still matches the code: instruments are `System.Diagnostics.Metrics` on `CodeMemoryMetrics.Meter`. State that this repo registers no `MeterProvider`, no exporter, and no `/metrics` endpoint. STDIO calls the instruments; they emit nothing until a host listens. Name the instruments that are actually recorded, and say `CloneDuration` is declared and not recorded. Delete ServiceDefaults, AspNet, Prometheus, Grafana, Aspire, and `Web-LocalMetrics-01` (that ADR is not in this repo).
- Add one sentence to the search pipeline in `ARCHITECTURE.md`: the store returns a true top-k by score, so the post-filter cannot surface a qualifier that ranked outside that prefix. Do not change `SemanticSearchService`.

## Verification

Docs only. `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore` before updating the PR. No `dotnet test` — no runtime change.

## Planned commits

1. `docs: plan PR 15 follow-ups in TODO.md`
2. `Correct Observability-01 to this tree and drop the false top-k claim`
3. `docs: remove TODO.md — plan executed`

## GitHub issues log

- [x] khurram-uworx/CodeMemory#156 — already filed. Not this follow-up.

## Grounding

Code is the source of truth, checked before this plan:

- `CodeMemoryMetrics` declares indexing, search, SQL, tool, and clone histograms/counters. Record sites exist for indexing, search, SQL, and tool invocations. `CloneDuration` has no record site.
- No `OpenTelemetry`, `Prometheus`, `MeterProvider`, or `monitoring/` tree in this repo.
- Store search applies `ScoreThreshold` before the descending sort and `top`. `SemanticSearchService` does not pass it. For a true top-k the post-filter and an in-store threshold return the same set.
