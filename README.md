# CodeMemory

> Local-first repository intelligence engine exposed via the Model Context Protocol (MCP).
> Build a persistent semantic memory layer over any codebase.

CodeMemory transforms repositories into queryable intelligence - extracting symbols, relationships, and semantic understanding - and exposing it through MCP tools designed for AI coding agents.

What's new in 0.8.x:
- **Simple symbol-name lookups** - symbols now expose `SimpleName` (bare identifier) in the symbol model, extractors, `sql_query`, and AspNet `DESCRIBE` schema, so agents can filter by short name (e.g. `SimpleName = 'ValidateOrder'`) without matching signature-qualified `Name` (#152, #154)
- **Self-healing npm MCP bootstrap** - the npm launcher hands off to the real MCP binary in the same session after a cold-start download (no client restart) and README examples default to `@uworx/code-memory@latest` (#145, #153)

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

All tools return structured JSON. No freeform prompts, no chat.

## Packages

- [![Npm](https://badgen.net/npm/v/@uworx/code-memory)](https://npmjs.com/package/@uworx/code-memory)

## Quick Start

### STDIO MCP

Define the MCP tool in your agent's configuration:

```json
  "CodeMemory": {
    "type": "stdio",
    "command": "dotnet",
    "args": ["run", "--project", "src/CodeMemory.Mcp/CodeMemory.Mcp.csproj"]
  }
```

> **Tip:** Prefer a zero-install option? Use the npm package (no .NET SDK required):
> `npx -y @uworx/code-memory`
>
> See the [package docs](packages/code-memory/README.md) for multi-repo configuration and all available options.

## Requirements

- .NET 11 SDK or newer

## Learn More

- [GETTING-STARTED](GETTING-STARTED.md) — install, configure, and query your first repo
- [ARCHITECTURE](ARCHITECTURE.md) — system architecture, data flow, dependency layering, storage providers

## License

MIT
