# CodeMemory.Mcp

MCP server adapter for [CodeMemory](https://github.com/uworxltd/CodeMemory) — exposes repository intelligence as Model Context Protocol tools over STDIO transport for AI coding agents.

One process indexes one repository. There is no multi-repo host.

## Installation

Via NPM (no .NET runtime required):

```bash
npx -y @uworx/code-memory@latest --help
```

The NPM package is a lightweight downloader. On first use it fetches a self-contained .NET binary for your platform. A cold MCP start keeps the handshake responsive while that download runs. Restart the client session once `ping` reports the download is ready. CLI flags (`--help`, `--init`, `--version`) download and then spawn in the same process.

## Usage

```bash
# Default — index current directory and serve MCP tools
npx -y @uworx/code-memory@latest

# Target a specific repository
npx -y @uworx/code-memory@latest --repo C:\Projects\MyApp

# Debug mode — index synchronously with verbose logging (no MCP server)
npx -y @uworx/code-memory@latest --repo ./my-project --debug

# All flags:
#   --repo, -r <path>    Repository root path (default: current directory)
#   --init, -i           Create .codememory.json and append any missing .gitignore lines
#   --debug              Index synchronously with verbose logging
#   --version            Show version
#   --help, -h           Show this help
```

`--init` creates `.codememory.json` and appends only these `.gitignore` lines when a nested directory of that name is not already decided, including by a nested `.gitignore`: `node_modules/`, `[Bb]in/`, `[Oo]bj/`, `dist/`, `target/`, `__pycache__/`, `artifacts/`. An explicit un-ignore is left alone. Already-tracked files stay tracked.

Indexing is non-blocking. Poll `ping` until `indexingCompleted` is true before calling other tools. `fileWatcherActive` becomes true after the first index finishes and the watcher starts.

## MCP Tools

| Tool | Description |
|------|-------------|
| `ping` | Health check — returns indexing status and progress |
| `semantic_search` | Search code semantically related to a natural language query |
| `sql_query` | Execute SELECT-only SQL against the indexed repository |
| `get_architecture_overview` | High-level repo structure overview |
| `get_component_clusters` | Component grouping by dependency density |
| `get_hotspots` | Most frequently changed files |
| `get_symbol_history` | Git commit history for a symbol |
| `trace_dependency` | Trace dependency chains for a symbol |
| `impact_analysis` | Analyze impact of changing a symbol |
| `get_edit_context` | Comprehensive edit context for a symbol |
| `find_related_code` | Find related symbols by relation type |
| `get_repository_root` | Active repository root path |
| `rescan_repository` | Trigger full re-index. Optional `excludePatterns` — gitignore-style, comma-separated, one-shot |
| `init_repository` | Create `.codememory.json` and append missing `.gitignore` lines (`node_modules/`, `[Bb]in/`, `[Oo]bj/`, `dist/`, `target/`, `__pycache__/`, `artifacts/`). Nested `.gitignore` files count. An explicit un-ignore is left alone. Already-tracked files stay tracked. |

SQL grammar, `SimpleName`, and query examples live in [GETTING-STARTED.md](../../GETTING-STARTED.md).

## Resources and prompts

Resources: `codememory://schema/tables`, `codememory://schema/SymbolRecord`, `codememory://schema/ChunkRecord`, `codememory://schema/RelationshipRecord`, `codememory://architecture/overview`, `codememory://hotspots`.

Prompts: `discover-schema`, `architecture-overview`, `analyze-symbol`, `impact-review`, `find-related-code`.

## MCP Client Registration

**Cursor / VS Code (Cline) / Claude Desktop:**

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

## License

MIT
