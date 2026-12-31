# CodeMemory

> Local-first repository intelligence engine exposed via the Model Context Protocol (MCP).
> Build a persistent semantic memory layer over any codebase.

Build architecture-aware AI agents that understand symbols, dependencies, semantics, and git history — without coupling to a specific database, LLM, or embedding provider.

## Installation

```bash
dotnet add package CodeMemory
```

## What You Get

- **Semantic code search** — natural language queries over indexed code via `IEmbeddingGenerator<string, Embedding<float>>`
- **Dependency graph** — upstream/downstream symbol relationships (calls, references, inheritance, implementation)
- **Architecture overview** — component structure, language breakdown, file and symbol counts
- **Impact analysis** — change impact with downstream dependencies, affected files, components, and test coverage
- **Component clustering** — logical groupings based on inter-component coupling density
- **Symbol history** — per-symbol git commit history with authors and timestamps
- **Hotspot detection** — most frequently changed files ranked by commit count
- **Edit context** — comprehensive context for a symbol: source code, dependency chains, related symbols, and test coverage
- **Storage abstraction** — `IStorageService` over a caller-supplied `VectorStore`. The STDIO host supplies the in-memory store; this package does not
- **SQL queries** — the STDIO host (`CodeMemory.Mcp`) parses SQL and runs it over that in-memory store. Not part of this library package
- **File watcher** — post-indexing `FileWatcherService` auto-reindexes changed/created/deleted files via `FileSystemWatcher` with debounce coalescing
- **Multi-language parsing** — Roslyn (C#) + Tree-sitter (TS/JS/Java/Python/Go/Rust/C/C++) for symbol extraction and relationships; .txt/.md indexed as text chunks

## Dependency Injection

```csharp
// Library: you supply the vector store and, if you want chunk embeddings, a generator.
services.AddSingleton<IStorageService>(sp => new StorageService(
    repoRoot,
    sp.GetRequiredService<ILogger<StorageService>>(),
    sp.GetRequiredService<VectorStore>(),
    sp.GetService<IEmbeddingGenerator<string, Embedding<float>>>()));
```

The STDIO host wires the in-memory store and the default n-gram generator. That registration lives in `CodeMemory.Mcp`, not in this package. This library only sees `VectorStore` and `IEmbeddingGenerator<string, Embedding<float>>`.

## Key Dependencies

| Package | Role |
|---|---|
| **CodeMemory.Mcp** | Default `NgramEmbeddingGenerator` and `InMemoryVectorStore` — no API keys, no model downloads |
| **SqlParserCS** | SQL parsing (SELECT, WHERE, ORDER BY, GROUP BY, HAVING, CTEs, aggregates) |
| **Microsoft.Extensions.AI.Abstractions** | `IEmbeddingGenerator`, `IChatClient` abstractions |
| **Microsoft.Extensions.VectorData.Abstractions** | Vector store abstractions |
| **ModelContextProtocol** | MCP server types and tool attributes |
| **Microsoft.CodeAnalysis.CSharp** | Roslyn-based C# parsing |
| **TreeSitter.DotNet** | Multi-language parsing (TS, JS, Java, Python, Go, Rust, C/C++) — optional |
| **System.Numerics.Tensors** | `TensorPrimitives` for embedding math |

## Targets

- Repository indexing, semantic analysis, and MCP tool exposure
- AI coding agents and IDE assistants needing architecture-aware context
- Multi-repo deployments with per-repository storage isolation

## Learn More

- Full documentation and architecture: [ARCHITECTURE.md](https://github.com/uworxltd/CodeMemory/blob/main/ARCHITECTURE.md)
- AI agent engineering guidelines: [AGENTS.md](https://github.com/uworxltd/CodeMemory/blob/main/AGENTS.md)

## License

MIT
