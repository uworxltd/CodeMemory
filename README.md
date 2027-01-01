# CodeMemory

> Local-first repository intelligence engine exposed via the Model Context Protocol (MCP).
> Build a persistent semantic memory layer over any codebase.

CodeMemory transforms repositories into queryable intelligence - extracting symbols, relationships, and semantic understanding - and exposing it through MCP tools designed for AI coding agents.

What's new in 0.8.x:
- **Lower-memory embeddings** - the STDIO host stores embeddings as `BFloat16` and widens on search, reducing embedding-buffer memory with the same ranking behavior (#7, #18)
- **Safer `init_repository` defaults** - `init` appends missing build-ignore lines only when not already decided (including nested `.gitignore` files) and never overrides an explicit un-ignore (#14, #19)
- **Simple symbol-name lookups** - symbols expose `SimpleName` (bare identifier) in the symbol model, extractors, and `sql_query` (including `DESCRIBE`), so agents can filter by short name (e.g. `SimpleName = 'ValidateOrder'`) without matching signature-qualified `Name` (#152, #154)
- **Cold-start npm bootstrap** - the launcher keeps the MCP handshake responsive while the native binary downloads. Restart the client session to launch the real server. CLI flags (`--help`, `--init`, `--version`) download and then spawn in the same process. Examples use `@uworx/code-memory@latest` (#145, #153)

## When to Use

For AI coding agents that need deep, persistent understanding of a codebase. Not a fit for human-focused search tools, CLI utilities, or standalone chat interfaces.

## Core Idea

```
User asks: "How does authentication work here?"
CodeMemory returns: structured, multi-file reasoning across symbols, dependencies, and semantics.
```

Instead of searching code, CodeMemory enables **understanding codebases**.

## Capabilities

- **Semantic code understanding** — query code in natural language, get symbol-aware results across files
- **Dependency & impact analysis** — trace what depends on what, upstream and downstream; analyze change impact before editing
- **SQL query engine over code** — SELECT, WHERE, GROUP BY, aggregates, CTEs, derived tables, even vector search via `ORDER BY Similarity DESC`
- **Git & architecture intelligence** — hotspots, symbol history, component clusters, architecture overviews
- **Edit context** — grab source code, dependencies, and tests for any symbol in one shot

All tools return structured JSON. No freeform prompts, no chat. One STDIO process indexes one repository.

## Packages

- [![Npm](https://badgen.net/npm/v/@uworx/code-memory)](https://npmjs.com/package/@uworx/code-memory)
- [![NuGet](https://badgen.net/nuget/v/CodeMemory)](https://www.nuget.org/packages/CodeMemory)

The npm package downloads and launches the MCP server. The NuGet package is the indexing library; it does not include the host, the in-memory store, or SQL.

## Quick Start

### STDIO MCP

No .NET SDK required. Add this to your agent's MCP configuration:

```json
{
  "mcpServers": {
    "code-memory": {
      "command": "npx",
      "args": ["-y", "@uworx/code-memory@latest"]
    }
  }
}
```

On a cold start the launcher keeps the handshake up while the binary downloads. Restart the MCP client session once `ping` reports the download is ready. One process indexes one repository. Pass `--repo` to point at a different folder.

See the [package docs](packages/code-memory/README.md) for flags, `.codememory.json`, and the cold-start behavior.

### From source

Requires the .NET 11 SDK. From this repository:

```json
{
  "mcpServers": {
    "code-memory": {
      "command": "dotnet",
      "args": ["run", "--project", "src/CodeMemory.Mcp/CodeMemory.Mcp.csproj"]
    }
  }
}
```

## Learn More

- [GETTING-STARTED](GETTING-STARTED.md) — install, configure, and query your first repo
- [ARCHITECTURE](ARCHITECTURE.md) — system architecture, data flow, dependency layering, storage providers

## License

MIT
