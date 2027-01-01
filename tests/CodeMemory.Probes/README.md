# CodeMemory.Probes

Standalone, run-manually console app that accumulates diagnostic **probes** for
CodeMemory — grammar shapes, parser/extractor behavior, indexing output. It is
**not** a test project (no NUnit SDK), so `dotnet test` and CI runs skip it
entirely. Mirrors the probe pattern used in `Nivara` (`tests/Nivara.SimdProbe`).

## Build & Run

```bash
dotnet run --project tests/CodeMemory.Probes                        # all probes (excludes timing-sensitive probes)
dotnet run --project tests/CodeMemory.Probes -- tree-sitter          # one probe
dotnet run -c Release --project tests/CodeMemory.Probes -- float-vs-bf16  # perf A/B (Release!)
```

Run from the repo root. Most probes reference only small packages (e.g.
`TreeSitter.DotNet`) and not the `CodeMemory` library. The `float-vs-bf16`
probe is an exception: it references `CodeMemory.Mcp` to exercise the real
`InMemoryVectorStore<T>` and n-gram embedding generator, so building it may
rebuild `CodeMemory.Mcp`. On Windows that can contend with a running MCP
server's locked DLLs — run it when the server is not locking outputs (do not
force-kill the server; restart/resume the harness if needed).

## Adding a probe

1. Create `internal static class <Name>Probe { public static int Run() }` at the
   project root (or `Run(string[] args)` when args are needed).
2. Register it in `Program.cs` (add a `"<name>" => <Name>Probe.Run()` case to the
   switch, and a line in `Usage()`).
3. Document what it measures and the last observed results in this README.
4. If the probe was first prototyped in a temp directory, delete the temp copy —
   this project is the single home for probes (see the probe lifecycle rule in
   `AGENTS.md`).

## Probes

### `tree-sitter` — grammar shape dump

Dumps the named-node parse tree (with field values) for the shapes
`TreeSitterSymbolExtractor` indexes, plus the qualification chain `buildFullName`
walks and the program-level package it now reads. Grounding for language work
(issue #131): verifies the concrete node types and field names a grammar version
actually emits, without guessing.

Observed on `TreeSitter.DotNet` 1.3.0 (see probe output for the full trees):

- **Java** — `package_declaration` is a *sibling* of classes under `program`
  (never an ancestor); it has **no** `name` field; the dotted package is its
  `scoped_identifier` named child (`uk.co.uworx.…`). Default-package files emit
  no `package_declaration`.
- **TypeScript** — `namespace Foo {}` produces a concrete `internal_module` node
  (with `name` field) wrapped by `expression_statement`; `module Foo {}` produces
  a `module` node. The `module` query supertype matches both in extraction.
- **C++** — `namespace MyNs {}` is `namespace_definition` (a direct ancestor of
  classes), qualified names already work for C++.
- **Java `import_declaration`** (grounding for Change 4, relationship resolution) —
  the dotted path is the named `scoped_identifier` child (never a `name` field);
  wildcard imports add a second named `asterisk` child (`import a.b.field.*;` →
  `scoped_identifier` `a.b.field` + `asterisk` `*`); token fields all have empty
  keys, so the named children (not fields) are the reliable read.
- **TypeScript `import_statement`** (Change 4) — named children are `import_clause`
  (`{ A, B }` / `DefaultThing` / `* as Alias`) and `string` (the module specifier).
  `'./relative/module'` cannot be expanded to index FullNames without module
  resolution ⇒ TS imports add no qualifier; same-file/uniqueness rules only.

### `float-vs-bf16` — InMemoryVectorStore float vs BFloat16 A/B

Manual, explicit-only (timing-sensitive; not in `all`). Measures the
memory/latency/alloc/precision tradeoff of `InMemoryVectorStore<float>` vs
`InMemoryVectorStore<BFloat16>` (issue #22) using the real store and the real
deterministic n-gram embedding generator.

What it does:
- Builds a realistic corpus from this repo's source/text files (line-window chunks),
  embedded with `NgramEmbeddingGenerator` + `NormalizingEmbeddingGenerator` (1536-dim,
  L2-normalized, deterministic — same as production).
- Loads identical `ChunkRecord` data into both store variants.
- Runs a fixed literal-term query harness against both (n-gram-friendly codebase terms).
- Reports: embedding buffer memory (packed + actual capacity), upsert/search/get median
  latency + alloc/run, and BFloat16 precision hit (top-k overlap + mean/max abs score delta).

Run (Release matters):

```bash
dotnet run -c Release --project tests/CodeMemory.Probes -- float-vs-bf16 [repoRoot] [maxChunks]
```

Notes:
- `BFloat16` stores embeddings at 2 bytes/element vs 4 bytes for `float` (~50% smaller buffer).
- `float` search/materialize reads the stored float span directly; `BFloat16` widens to float
  per candidate row before cosine similarity (extra work, smaller memory footprint).
- The probe references `CodeMemory.Mcp` (genuinely needed) and uses reflection to access the
  internal store/generator types so no product API/InternalsVisibleTo change is required.
- Observed results (this machine, Windows 11, .NET 11.0.1, Release, 458 chunks / 12 queries):

  | Metric | float | BFloat16 | Delta |
  |---|---:|---:|---:|
  | Packed embedding memory | 2.68 MB | 1.34 MB | -50.0% |
  | Buffer capacity | 3.00 MB | 1.50 MB | -50.0% |
  | Upsert median | 5.09 ms (90k rec/s) | 15.64 ms (29k rec/s) | +207.4% |
  | Search median (12 q) | 109.61 ms (109 q/s) | 51.34 ms (234 q/s) | -53.2% |
  | Get/materialize median | 2.61 ms (176k rec/s) | 2.30 ms (199k rec/s) | -11.8% |
  | Top-k overlap | 10/10 avg | 10/10 avg | same |
  | Score delta | baseline | max 0.000198 / mean 0.000053 | negligible |

  Takeaway: BFloat16 halves embedding buffer memory with negligible ranking/score drift on this
  corpus. Upsert is slower (per-element narrow). Search was faster on this run despite the widen
  step (likely cache/variance effects) - treat as machine/corpus-specific; re-run to confirm.

## Files

- `Program.cs` — CLI dispatch (`tree-sitter` / `float-vs-bf16` / `all`).
- `TreeSitterGrammarProbe.cs` — the grammar-shape dumper.
- `VectorStoreFloatVsBFloat16Probe.cs` — float vs BFloat16 in-memory vector store A/B probe.
