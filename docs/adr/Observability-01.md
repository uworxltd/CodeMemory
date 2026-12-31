# ADR-Observability-01: System.Diagnostics.Metrics as the instrument surface

---

## Context

This repository is the STDIO host (`CodeMemory.Mcp`) and the `CodeMemory` library. It has no HTTP host, no `CodeMemory.ServiceDefaults`, no Prometheus scrape endpoint, and no Grafana or Aspire dashboard.

Indexing, search, SQL, and MCP tools still need a stable place to record durations and counts. Those calls must not require an exporter to be configured, and they must not add startup cost to the STDIO process.

## Decision

**Record runtime measurements with `System.Diagnostics.Metrics` on one meter, `CodeMemoryMetrics.Meter` (`"CodeMemory"`, version `1.0`).** This repo does not register a `MeterProvider` or an exporter. The instruments are the contract. A listener, if a future host adds one, discovers them by that meter name. Until then the record calls emit nothing.

Traces use `CodeMemoryActivitySources` the same way: sources exist, no exporter is registered here.

Do not add OpenTelemetry, Prometheus, or an HTTP `/metrics` endpoint to this host to "complete" the ADR. STDIO has nowhere to serve a scrape and no dashboard to refresh.

## What this tree records

Declared and recorded:

| Instrument | Type | Recorded from |
|---|---|---|
| `codememory.indexing.duration` | Histogram (ms) | `IndexingEngine` |
| `codememory.indexing.files_count` | Histogram | `IndexingEngine` |
| `codememory.indexing.symbols_count` | Histogram | `IndexingEngine` |
| `codememory.search.query_duration` | Histogram (ms) | `SemanticSearchService` |
| `codememory.sql.query_duration` | Histogram (ms) | `SqlQueryService` |
| `codememory.tools.invocations` | Counter | MCP tools, tagged `tool` and `host` |

Declared and not recorded: `codememory.git.clone.duration`. Nothing in this tree clones a repo during indexing.

Not in this tree: `codememory.repo.*` gauges, `RepoMetricsRecorder`, `IMetricsStore`, a local metrics dashboard, or auto-instrumented ASP.NET / HttpClient / runtime meters.

## Rationale

`Meter`, `Counter<T>`, and `Histogram<T>` are in the BCL. Creating them does not pull an exporter or delay `ping`. The STDIO host can keep calling them so a later listener sees the same names without a second instrumentation pass.

Export (OTLP, Prometheus, a scrape endpoint) is a host concern. This host has no HTTP surface, so export stays out. Putting a `MeterProvider` in the library would force every consumer to take that pipeline.

## Consequences

- Tool and query code can record without checking whether anyone is listening.
- Operators of this STDIO process do not get a dashboard from this repo. File logs under `.codememory/` are the local record.
- A future host that wants export registers a listener for the `CodeMemory` meter. It does not add a second meter and it does not move instrument declarations out of `CodeMemoryMetrics`.
- Names stay `codememory.<domain>.<name>`. Tag keys stay lowercase (`tool`, `host`, `repo`).

## Compliance

- Custom instruments use `CodeMemoryMetrics.Meter`.
- Push instruments are `static readonly` fields on that class.
- This STDIO host does not register an exporter.

## Alternatives considered

| Alternative | Rejected because |
|---|---|
| OpenTelemetry SDK plus Prometheus in this repo | Needs an HTTP endpoint and a scraper. Not in this tree. Adds startup cost for no listener. |
| App.Metrics or Prometheus-net | Third-party meters. The BCL `Meter` is enough for the calls this host makes. |
| Drop the instruments until an exporter exists | Call sites would be rewritten later, and the names would drift. |
