# CodeMemory

[![NuGet](https://badgen.net/nuget/v/CodeMemory)](https://www.nuget.org/packages/CodeMemory)

Library for indexing a repository into a caller-supplied vector store and querying symbols, relationships, and chunks.

The STDIO MCP host, the in-memory store, the default n-gram embedding generator, and SQL over the index are not in this package. They live in the `CodeMemory.Mcp` host. The `@uworx/code-memory` npm package downloads and runs that host.

## Installation

```bash
dotnet add package CodeMemory
```

## What you supply

- A `VectorStore` (`Microsoft.Extensions.VectorData`).
- Optionally an `IEmbeddingGenerator<string, Embedding<float>>`. Null means chunks are stored without embeddings.

There is no `AddCodeMemory()` extension in this package. Construct `StorageService` yourself and call `InitializeAsync` before use. `configuredDimension` defaults to `1536`.

```csharp
services.AddSingleton<IStorageService>(sp => new StorageService(
    repoRoot,
    sp.GetRequiredService<ILogger<StorageService>>(),
    sp.GetRequiredService<VectorStore>(),
    sp.GetService<IEmbeddingGenerator<string, Embedding<float>>>()));
```

## What you get

- **Indexing** — `IndexingEngine` crawls the repo, extracts symbols and relationships, and stores chunks
- **Multi-language extraction** — Roslyn for C#; Tree-sitter for TypeScript/TSX, JavaScript/JSX, Java, Python, Go, Rust, C/C++, and Kotlin (`.kt`/`.kts`). The `win-x64` Kotlin grammar is packed with this package; files are skipped if it fails to load. HTML is a file-level chunk with no symbols. `.txt` and `.md` are text chunks with no symbols
- **Dependency graph** — upstream and downstream calls, references, inheritance, and implementation
- **Architecture overview and component clustering**
- **Git history and hotspots** — per-symbol history, and files ranked by commit count
- **Edit context** — source, dependency chains, related symbols, and test coverage for a symbol
- **Semantic search** — over indexed chunks when an embedding generator is supplied
- **File watcher** — debounced reindex of changed, created, and deleted files after the initial index
- **Storage abstraction** — `IStorageService` over the vector store you supply

## Learn More

- Architecture: [ARCHITECTURE.md](https://github.com/uworxltd/CodeMemory/blob/main/ARCHITECTURE.md)

## License

MIT
