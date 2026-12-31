# CodeMemory Architecture — repository intelligence substrate exposed via MCP

---

## Project Structure

```
CodeMemory/
├── src/
│   ├── CodeMemory/               # Core library (no ASP.NET dependency)
│   │   ├── Indexing/
│   │   │   ├── Architecture/     # IArchitectureService, IComponentClusteringService
│   │   │   ├── Chunking/         # Semantic chunking (type-level + member-level)
│   │   │   ├── Extraction/       # Roslyn + Tree-sitter symbol & relationship extraction
│   │   │   ├── Git/              # IGitHistoryService interface
│   │   │   ├── Graph/            # IDependencyGraphService interface
│   │   │   ├── Parsing/          # Language detection + Roslyn C# + Tree-sitter parsers
│   │   │   └── Search/           # ISemanticSearchService interface
│   │   ├── Mcp/                  # MCP tool definitions + models + services
│   │   │   ├── Models/
│   │   │   └── Services/
│   │   ├── Services/
│   │   │   ├── Architecture/     # ArchitectureService, ComponentClusteringService
│   │   │   ├── Git/              # GitHistoryService
│   │   │   ├── Graph/            # DependencyGraphService
│   │   │   └── Query/            # SymbolQueryService, RelationshipQueryService, SemanticSearchService
│   │   └── Storage/              # IStorageService, StorageService, record types
│   └── CodeMemory.Mcp/           # STDIO MCP host (the only host in this repo)
│       ├── Embeddings/           # NgramEmbeddingGenerator, NormalizingEmbeddingGenerator
│       ├── Extensions/           # in-memory storage wiring
│       ├── SqlQuery/             # SQL query: SqlParserCS → LINQ over the in-memory store
│       └── Storage/              # InMemoryVectorStore
├── tests/
│   ├── CodeMemory.Tests/         # NUnit; references the library and the MCP host
│   └── CodeMemory.Probes/        # manual console probes, not part of dotnet test
├── packages/
│   └── code-memory/              # @uworx/code-memory npm package
│       ├── bin/code-memory.js    # self-contained .NET binary downloader + launch
│       └── README.md
├── docs/                         # Architecture docs, SQL JOINs, TreeSitter, Vectors, releasing
├── AGENTS.md                     # Agent engineering guidelines
└── ARCHITECTURE.md               # This file
```

---

## Dependency Layering

```
CodeMemory (library — no ASP.NET dep)
  ├── Microsoft.Extensions.AI.Abstractions       (IEmbeddingGenerator)
  ├── System.Numerics.Tensors                    (TensorPrimitives.Norm for normalization)
  ├── ModelContextProtocol                       (MCP server types + tool attributes)
  ├── Microsoft.CodeAnalysis.CSharp              (Roslyn parsing for C#)
  ├── TreeSitter.DotNet                          (Tree-sitter parsing for TS/JS/Java/Python/Go/Rust/C/C++/Kotlin)
  ├── SqlParserCS                                (SQL parsing for the STDIO sql_query path)
  └── Microsoft.Extensions.VectorData.Abstractions (VectorStore; STDIO in-memory store is in CodeMemory.Mcp)

CodeMemory.Mcp (stdio MCP host — the only host in this repo)
  ├── CodeMemory                                 (core library)
  ├── Microsoft.Extensions.AI.Abstractions       (registers IEmbeddingGenerator)
  ├── Microsoft.Extensions.VectorData.Abstractions
  └── System.Numerics.Tensors                    (cosine similarity, n-gram normalization)
```

Rules:
- `CodeMemory` is a pure library (`Microsoft.NET.Sdk`, `OutputType Library`) with zero ASP.NET dependency. It does not construct a vector store or an embedding generator.
- `CodeMemory.Mcp` is the only host in this repository. It owns the in-memory `VectorStore`, the default n-gram generator, STDIO transport, and `sql_query`.
- `IEmbeddingGenerator<string, Embedding<float>>` is optional on `StorageService` (null means no chunk embeddings). The STDIO host registers `NgramEmbeddingGenerator` and exposes the interface as a normalizing wrapper around it. Callers do not normalize again.
- This repository is `CodeMemory`, `CodeMemory.Mcp`, tests, and probes. It does not contain an HTTP host, an extensions project, or a second storage project.
- `CodeMemory.Tests` references `CodeMemory` and `CodeMemory.Mcp`.

---

## Data Flow

### Indexing Pipeline (non-blocking on startup)

```
Startup (CodeMemory.Mcp)
  ├─ Task.Run starts indexing before host.RunAsync()
  │    └─ IndexingEngine.RunIndexingAsync (logic in CodeMemory)
  │         ├─ storage.InitializeAsync()
  │         ├─ crawler.WalkAsync() — walks repo, honors nested .gitignore (git-compliant semantics)
  │         │
  │         └─ for each supported file (routed by language):
  │              ├─ ILanguageParser.ParseAsync() → ParseResult (Roslyn or Tree-sitter)
  │              ├─ ISymbolExtractor.Extract() → List<Symbol>
  │              ├─ IRelationshipExtractor.ExtractRelationships() → List<Relationship>
  │              ├─ SemanticChunker.ChunkAll() → List<DocumentChunk>
  │              └─ accumulate symbols + relationships + chunks
  │         │
  │         │  Language routing:
  │         │    .cs             → RoslynCSharpParser + RoslynSymbolExtractor + ...
  │         │    .ts/.tsx/.js    → TreeSitterParser + TreeSitterSymbolExtractor + ...
  │         │    .java           → TreeSitterParser + TreeSitterSymbolExtractor + ...
  │         │    .py             → TreeSitterParser + TreeSitterSymbolExtractor + ...
  │         │    .go             → TreeSitterParser + TreeSitterSymbolExtractor + ...
  │         │    .rs             → TreeSitterParser + TreeSitterSymbolExtractor + ...
  │         │    .c/.h/.cpp/...  → TreeSitterParser + TreeSitterSymbolExtractor + ...
  │         │    .txt/.md        → text chunk only — no symbol extraction
  │         │
  │         ├─ storage.StoreSymbolsAsync(allSymbols)
  │         ├─ storage.StoreRelationshipsAsync(allRelationships)
  │         └─ if IEmbeddingGenerator registered:
  │              ├─ generator.GenerateAsync(chunkContents) — host wrapper already L2-normalized
  │              └─ storage.StoreChunksAsync(chunks with those vectors)
  │
  └─ MCP server accepts requests immediately
       └─ IndexingState.MarkCompleted(repoRoot) when the background index finishes
       └─ ping reports indexingCompleted
```

The STDIO store is the in-repo `InMemoryVectorStore`. There is no provider switch and no relational backend in this tree.

Notes:
- Relationship extraction is syntax-only (no SemanticModel) — sufficient for MVP cross-file references
- External/BCL type references are omitted; only intra-repo relationships recorded
- Full re-index on each startup (incremental planned); indexing is non-blocking
- SQL queries run through `SqlQueryService` against the in-memory collections

### Search Pipeline

```
SemanticSearchService.SearchByTextAsync(query)
  ├─ embeddingGenerator.GenerateAsync([query]) → Embedding<float> (already L2-normalized by the host wrapper)
  ├─ storage.SearchChunksAsync(vector, top) → cosine similarity, higher is more similar
  ├─ if minimumSimilarity > 0: keep Score >= minimumSimilarity
  └─ return ranked List<ScoredChunk>
```

The store returns a true top-k: it scores the collection, sorts descending, then truncates. A minimum-score filter on that prefix cannot recover a hit that ranked outside it, because every excluded hit has a lower score. `ScoreThreshold` on this store drops low scores before that sort. It does not change which hits a true top-k filter would keep.

### SQL Query Engine

```
SqlQueryTool.SqlQueryAsync("SELECT Name FROM SymbolRecord WHERE Kind = 'Class' LIMIT 10")
  └─ SqlQueryService.ExecuteAsync(store, sql)
       ├─ SqlParserCS.Parse(sql) → AST
       ├─ detect: single SELECT, known table(s), JOINs, UNION, subqueries
       ├─ UNION/INTERSECT/EXCEPT path (SetExpression.SetOperation):
       │    └─ executeSetOperationAsync()
       │         ├─ Materialize CTEs (if present)
       │         ├─ evaluateSetExpressionForUnionAsync(left) + (right)
       │         └─ applySetOperation() → concat/intersect/except with dedup
       │
       ├─ Multi-table path (detectMultiTable):
       │    └─ executeJoinQueryAsync(from, cteResults, whereExpr)
       │         ├─ evaluateGroupAsync() per TableWithJoins:
       │         │    ├─ evaluate relation (Table/Derived/NestedJoin)
       │         │    ├─ for each JOIN step: extractJoinInfo → (JoinType, ON)
       │         │    ├─ generateUsingCondition() for USING(col)
       │         │    └─ mergeWithJoinType(INNER/LEFT/RIGHT/FULL/CROSS)
       │         ├─ cross-join groups (comma-separated items)
       │         └─ materializeSubqueriesAsync() → filterCteRows()
       │
       ├─ Single-table path:
       │    ├─ Resolve table source (Table/Derived/CTE)
       │    ├─ Fetch data:
       │    │    ├─ CTE/derived: filterCteRows(cteResults[name], whereExpr)
       │    │    ├─ Standard: collection.GetAsync(filter, top) → IAsyncEnumerable<TRecord>
       │    │    │    └─ SqlExpressionBuilder.BuildFilter<TRecord>(where) → Expression
       │    │    └─ Vector search (ORDER BY Similarity DESC):
       │    │         ├─ extract text from Content LIKE '%pattern%'
       │    │         ├─ registered generator → embedding vector (host wrapper, already unit length)
       │    │         ├─ collection.SearchAsync(vector, top, options)
       │    │         └─ return rows with __score (cosine similarity; higher is more similar)
       │    └─ materializeSubqueriesAsync() in WHERE for all paths
       │
       ├─ Client-side post-processing (shared):
       │    ├─ GROUP BY / aggregates (COUNT/SUM/AVG/MIN/MAX)
       │    ├─ DISTINCT dedup
       │    ├─ HAVING filter
       │    ├─ ORDER BY (column names, aliases, numeric positions, multiple expressions)
       │    ├─ LIMIT truncation
       │    └─ column projection (explicit SELECT list or wildcard)
       │
       └─ return SqlQueryResult(success, rowCount, executionTimeMs, columns, rows)

Storage schema metadata via TableSchemaProvider:
  └─ GetColumns<T>() → ColumnInfo[] (name, type, nullable, key, vector flag)
  └─ GetJoinKeys() → JoinKeyInfo[] (7 known foreign-key pairs)
  └─ DescribeAll() → formatted text including join keys
```

JOIN execution: equality `ON` conditions (incl. `USING(cols)`) run as **hash equi-joins** — a composite-key index is built over one side instead of an O(n·m) nested loop, with RIGHT (reverse probe) and FULL (right-unmatched append) variants. Non-equi predicates fall back to the nested loop, but unbounded loops estimated above `MaxNestedLoopPairs` (1M) row pairs fail fast with a `SqlQueryJoinTooLargeException` diagnostic rather than hanging; `LIMIT` supplies an early-exit budget for prefix-valid results. Columns are validated against `TableSchemaProvider` schemas before execution, so unknown identifiers fail fast with available-column diagnostics.

### File Watcher (Post-Indexing Auto-Reindex)

After initial indexing completes, `FileWatcherService` monitors the repo directory via `FileSystemWatcher`:

```
Indexing completes
  └─ FileWatcherService.StartAsync()
       ├─ FileSystemWatcher on repo root (NotifyFilter: LastWrite, FileName)
       ├─ debounceTimer (1s) — coalesces rapid file change events
       └─ on debounce tick:
            ├─ batch-reindex changed files:
            │    ├─ for each modified file: delete old symbol+chunk, parse, extract, store
            │    └─ for each created file: parse, extract, store symbols + chunks
            ├─ for each deleted file: remove symbols + chunks from storage
            └─ batch complete → next debounce cycle
```

The `ping` tool includes `"fileWatcherActive":true` once the watcher is running.

### Architecture Intelligence Queries

```
get_architecture_overview
  └─ ArchitectureService.GetOverviewAsync()
       ├─ storage.GetSymbolsByKindAsync(kind) per known kind
       ├─ group by top-level directory → ComponentInfo[]
       ├─ classify by file extension → language breakdown
       └─ return ArchitectureOverview(components, languages, totals)

trace_dependency / find_related_code / impact_analysis
  └─ DependencyGraphService
       ├─ TraceAsync(symbol, direction, depth) — BFS with visited-set, depth ≤ 3
       ├─ FindRelatedAsync(symbol, type) — flat filtered query
        └─ FindTestCoverageAsync(symbol) — component-based (inbound rels from Test components)

get_component_clusters
  └─ ComponentClusteringService.GetClustersAsync(threshold)
       ├─ load symbols + build symbol→component map
       ├─ per-symbol: GetRelationshipsBySourceAsync → component coupling matrix
       └─ BFS on thresholded adjacency graph → ComponentCluster[]

get_symbol_history / get_hotspots
  └─ GitHistoryService
       ├─ GetSymbolHistoryAsync(symbol) — git log --follow on symbol's file
       ├─ GetHotspotsAsync(top) — git log --diff-filter=AM → rank by commit count
       └─ in-memory cache with 5-min TTL; shell git commands
```

---

## Storage

This tree is the STDIO host plus the in-repo `InMemoryVectorStore`, on `Microsoft.Extensions.VectorData.Abstractions` 11.1.0. There is no provider switch, no Semantic Kernel connector, and no hybrid relational store. Data is ephemeral (lost on restart), which is what agent sessions and CI need.

### STDIO VectorData decisions

These are decided. Do not reopen them in a docs pass.

1. **Manual embedding stays.** Chunk embeddings remain a retrievable float vector. Indexing, semantic search, and SQL keep calling `IEmbeddingGenerator`. Do not switch the property to a string source type, and do not add store-owned embedding generation. Automatic embedding does not return the stored vector, and search, SQL re-rank, and storage tests need that vector back.
2. **DataIngestion is watch-only.** Revisit only after a stable (non-preview) release, and only if a custom reader and chunker can emit symbol and relationship records without a language model on the indexing path. Do not add the package. Its readers are document converters, its chunkers are header or token splits, and its enrichers call a model. That is not a replacement for symbol-aware indexing.
3. **Symbols and relationships stay in `InMemoryVectorStore` for this host.** Three collections: `symbols`, `relationships` (no vector), `chunks` (vector). `sql_query` scans them. If a durable backend is added later, symbols and relationships are relational data and only chunks need a vector collection. That split is not this host.
4. **In-memory is the STDIO store, not a stand-in for another database.** Tests against this store are correct. Do not swap in `CommunityToolkit.VectorData.InMemory` without a behavior comparison. String search here is lexical token overlap; the toolkit store embeds a string when a generator is configured.
5. **Store limits are intentional until a task changes them.** `GetCollection` ignores a supplied collection definition. There is no store or collection embedding generator. Dynamic collections are not supported. String search stays lexical. Do not add auto-embedding to "complete" the store.
6. **Published search score is cosine similarity. Higher is more similar.** Identical direction is 1. `semantic_search` `minimumSimilarity` keeps scores at or above the threshold. `sql_query` `__score` uses the same direction. Do not filter with `Score <= 1 - minimumSimilarity`.

A future durable store, if one is ever added, would use `CommunityToolkit.VectorData.*` connectors (InMemory, SqliteVec, SqlServer, Qdrant, Azure AI Search, Cosmos). A few connectors still ship under `Microsoft.SemanticKernel.Connectors.*` or `Elastic.SemanticKernel.Connectors.*` and still implement the VectorData abstractions. Do not treat `Microsoft.SemanticKernel.Connectors.InMemory`, `Sqlite`, or `Postgres` as current names.

### Why the STDIO host owns embeddings and in-memory storage

The STDIO host keeps both defaults in-repo so the library stays on the `VectorData` and `IEmbeddingGenerator` abstractions:

1. **`NgramEmbeddingGenerator`** (`CodeMemory.Mcp.Embeddings`) — character n-gram hashing with random projection. Works fully offline: no API keys, no model downloads, no network calls. Embeddings are deterministic and L2-normalized.
2. **`InMemoryVectorStore`** (`CodeMemory.Mcp.Storage`) — zero-configuration vector storage. No database setup, no native binaries, no connection strings. Data is ephemeral (lost on restart), which is fine for agent sessions and CI. Embeddings are stored as the host's `T`; STDIO uses `BFloat16`, drops the low 16 bits on write, and shifts them back on read and search.

Neither type is part of the `CodeMemory` library. The MCP composition root is the only production registration.

## Storage Schema

Three collections in `InMemoryVectorStore`:

| Collection | Record Type | Has Vector? | Key |
|---|---|---|---|
| `symbols` | `SymbolRecord` | No | GUID |
| `chunks` | `ChunkRecord` | Yes (float32[1536], cosine similarity) | SHA256 hash |
| `relationships` | `RelationshipRecord` | No | `sourceId->targetId:type` composite |

### SymbolRecord
- Id (GUID), Name, Kind (Class/Method/Property/etc.), FilePath, LineStart/End, FullName, Modifiers, Documentation

### ChunkRecord
- Id (SHA256 hash), SymbolId, FilePath, Content, Language, LineStart/End, MetadataJson, Embedding

### RelationshipRecord
- Id (`sourceId->targetId:type`), SourceSymbolId, TargetSymbolId, RelationshipType (Inherits/Implements/Calls/References)

Query methods on `IStorageService`:
- `GetRelationshipsBySourceAsync(sourceId)` — what this symbol references
- `GetRelationshipsByTargetAsync(targetId)` — what references this symbol
- `GetSymbolsByKindAsync(kind)` — all symbols of a kind (for architecture overview)
- `GetSymbolByFullNameAsync(fullName)` — resolve a single symbol by its FullName (returns GUID Id)
- `GetSymbolAsync(id)` — resolve a single symbol by GUID Id

---

## Key Abstractions

| Abstraction | Source | Purpose |
|---|---|---|
| `IEmbeddingGenerator<string, Embedding<float>>` | `Microsoft.Extensions.AI.Abstractions` | Generate text embeddings |
| `VectorStore` (via `IVectorStore`) | `Microsoft.Extensions.VectorData` | Abstract vector storage |
| `IStorageService` | `CodeMemory.Storage` | CRUD over symbols, chunks, relationships |
| `ISemanticSearchService` | `CodeMemory` | Text/vector-based semantic search |
| `ILanguageParser` | `CodeMemory` | Parse source files to parse results (Roslyn or Tree-sitter) |
| `ISymbolExtractor` | `CodeMemory` | Extract symbols from parse results |
| `IRelationshipExtractor` | `CodeMemory` | Extract relationships (inherits, calls, references) from symbols |
| `IDependencyGraphService` | `CodeMemory.Indexing.Graph` | Dependency tracing, related symbols, test coverage |
| `IArchitectureService` | `CodeMemory.Indexing.Architecture` | Component grouping, language breakdown, file/symbol counts |
| `IComponentClusteringService` | `CodeMemory.Indexing.Architecture` | Threshold-based component coupling clustering |
| `IGitHistoryService` | `CodeMemory.Indexing.Git` | Symbol git history, hotspot analysis |
| `SqlQueryService` | `CodeMemory.Mcp.SqlQuery` | SQL parsing + execution: SqlParserCS → LINQ → InMemoryVectorStore |
| `CollectionRegistry` | `CodeMemory.Mcp.SqlQuery` | Table name → VectorStore collection mapping (SymbolRecord, ChunkRecord, RelationshipRecord) |
| `SqlExpressionBuilder` | `CodeMemory.Mcp.SqlQuery` | SQL WHERE AST → `Expression<Func<TRecord, bool>>` via `System.Linq.Expressions` |
| `TableSchemaProvider` | `CodeMemory.Mcp.SqlQuery` | Reflective column metadata for MCP tool descriptions |

---

## Embedding

The only production generator is the STDIO host's n-gram default, behind one L2 wrapper.

- **Default**: `NgramEmbeddingGenerator` in `CodeMemory.Mcp.Embeddings` — character n-gram hashing (2-, 3-, and 4-grams) into 1536 dimensions. Deterministic, offline, no API keys, and already L2-normalized.
- **Owner**: the host registers that generator and exposes `IEmbeddingGenerator` as a normalizing wrapper. Indexing, semantic search, and SQL do not normalize again. A second pass on an already-unit vector is a no-op.
- **Swap**: replace the inner generator at the composition root and keep the wrapper. Callers stay correct because they all see the same unit vector. Do not move generation into the vector store.

---

## Semantic Chunking

- AST-based (Roslyn for C#, Tree-sitter for TypeScript/TSX, JavaScript/JSX, Java, Python, Go, Rust, C/C++, and Kotlin), not fixed-token-window
- Two chunk types per file:
  - **Type chunks**: class/interface/struct/enum/record — includes file context (usings/namespace for C#, import or package headers for the Tree-sitter languages)
  - **Member chunks**: method/property/field/event — includes parent type reference
- Chunks identified by SHA256 hash of (symbolId + content + filePath)
- Deterministic: same input → same chunk IDs

---

## Architecture Intelligence Services

### Dependency Graph (`DependencyGraphService`)
- BFS traversal with depth limit (capped at 3) and visited-set for cycle safety
- Three query modes: `TraceAsync` (chain), `FindRelatedAsync` (flat), `FindTestCoverageAsync` (component-based)
- Used by: `trace_dependency`, `find_related_code`, `impact_analysis`, `get_edit_context`

### Architecture Overview (`ArchitectureService`)
- Per-kind symbol queries (avoids loading all symbols at once)
- Groups by top-level directory, detects language from file extension
- Used by: `get_architecture_overview`, `impact_analysis`

### Component Clustering (`ComponentClusteringService`)
- Builds component-to-component dependency matrix from stored relationships
- Coupling = inter-component edges / total edges; threshold-based adjacency
- BFS on thresholded graph forms clusters with cohesion scores
- Used by: `get_component_clusters`

### Git History (`GitHistoryService`)
- Shell `git` commands with `--no-pager` (no libgit2sharp dependency)
- In-memory `ConcurrentDictionary` cache with 5-minute TTL and periodic cleanup
- Graceful degradation in non-git repos or when git is unavailable
- Used by: `get_symbol_history`, `get_hotspots`

## Current Constraints & Limitations

- Indexing: full re-index on each startup (incremental planned); non-blocking — `ping` reports `indexingCompleted`. The STDIO host then file-watches for incremental reindexing.
- C#, TypeScript/TSX, JavaScript/JSX, Java, Python, Go, Rust, C/C++, and Kotlin (`.kt`/`.kts`; the `win-x64` grammar is packed, and files are skipped if it fails to load) for symbol extraction and relationships. HTML has no symbol query; a parsed HTML file is stored as a file-level chunk with no symbols. Text and markdown files are indexed as ChunkRecord with Language='Text' (no symbol extraction)
- Embedding dimension is auto-detected from the registered `IEmbeddingGenerator` metadata (default 1536, provided by `CodeMemory.Mcp.Embeddings.NgramEmbeddingGenerator`)
- Relationship extraction is syntax-only — overloaded method references may be imprecise
- Git analysis uses shell commands (acceptable per design, but slower than native library)
- In-memory storage: all data lost on restart; intended for CI/agent sessions, not production persistence

---

## Performance

- Batched embedding generation (all chunks at once)
- Batched vector store writes
- L2 normalization via `TensorPrimitives` in the host wrapper and the default generator
- Dependency graph uses filtered queries per hop (not full collection scans)

## Metrics & Observability

### Custom Instruments

Defined on the `CodeMemory` meter (`src/CodeMemory/Diagnostics/CodeMemoryMetrics.cs`):

| Instrument | Type | Description |
|---|---|---|
| `codememory.indexing.duration` | Histogram (ms) | Full indexing pass per repo |
| `codememory.indexing.files_count` | Counter | Files indexed per repo |
| `codememory.indexing.symbols_count` | Counter | Symbols stored per repo |
| `codememory.git.clone.duration` | Histogram (ms) | Git clone operations |
| `codememory.search.query_duration` | Histogram (ms) | Semantic search queries |
| `codememory.sql.query_duration` | Histogram (ms) | Custom SQL queries |
| `codememory.tools.invocations` | Counter | MCP tool invocations (tagged by tool, host) |


### Observability

- Structured logging at every pipeline stage (indexing, search, embedding, graph, git)
- Trace IDs propagated through pipeline
- Indexing emits file counts, symbol counts, chunk counts, relationship counts, embedding stats
- The STDIO host uses `CodeMemoryFileLogger` (writes `Log.*.txt` to `.codememory/`) plus a stderr logger. Informational MCP traffic stays off stdout.

