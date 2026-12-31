# Sync public docs to the current tree

Branch: `khurram/docs`

## Problem

The consumer docs describe an older product. `src/CodeMemory/README.md` is packed as the NuGet readme (`PackageReadmeFile`) and still links `AGENTS.md` and lists a dependency table NuGet already shows. Other public docs over-claim: same-session npm handoff, multi-repo configuration, a published `CodeMemory.Mcp` global tool, and `IChatClient`. Language lists omit Kotlin and would wrongly add HTML if copied from the parser registration alone.

## Facts the docs must match

Indexed tree at planning time: `0.8.2`. One STDIO process indexes one repo. CD publishes the `CodeMemory` library and the npm launcher binary. It does not publish `CodeMemory.Mcp`.

| Piece | Lives in | Ships as |
|---|---|---|
| Indexing, extractors, `IStorageService` / `StorageService`, file watcher, architecture / git / search services, most MCP tool types | `CodeMemory` | NuGet `CodeMemory` |
| In-memory store, n-gram embeddings, `sql_query`, `init_repository`, STDIO host | `CodeMemory.Mcp` | Not a published NuGet package. `PackAsTool` is set; CD only packs the library |
| What agents run | npm launcher | `@uworx/code-memory` downloads the self-contained binary |

The library does not construct a vector store or an embedding generator. Callers pass `VectorStore` and an optional `IEmbeddingGenerator`. `AddCodeMemoryInMemoryStorage` is internal to the host. There is no `AddCodeMemory()` on the library. `StorageService` takes an optional `configuredDimension` that defaults to `1536`, so the four-argument sample still compiles. `InitializeAsync` is required before use.

Languages with symbol extraction: C#, TypeScript/TSX, JavaScript/JSX, Java, Python, Go, Rust, C/C++, Kotlin (`.kt`/`.kts`). The Kotlin grammar is packed in the library nupkg for `win-x64`; if it fails to load, those files are skipped. `.txt` and `.md` are text chunks with no symbols. HTML is detected and a parser is registered, but `TreeSitterSymbolExtractor` has no HTML query (`getLanguageConfig` returns null) and `IndexingEngine.ProcessFileAsync` drops a file when extraction returns nothing. Do not list HTML as indexed.

`IChatClient` is not used in `src/`.

npm cold start (`packages/code-memory/bin/code-memory.js`): the MCP handshake stays up while the binary downloads, then the client must restart to run the real server. CLI `--help` / `--init` / `--version` download and then spawn in the same process. There is no same-session MCP handoff.

## Locked decisions

- Drop `dotnet tool install -g CodeMemory.Mcp`.
- Edit the consumer docs together. Leave `RELEASING.md`, ADRs, and `AGENTS.md` alone.
- `GETTING-STARTED.md` keeps its `AGENTS.md` link. Only the NuGet page loses it.
- Do not paste a tool table into the root README. The MCP README owns that list. No SQL grammar dump in the MCP README; `GETTING-STARTED.md` owns that.

## Proposed changes

### 1. `src/CodeMemory/README.md` (NuGet readme)

- Remove the AGENTS link and the Key Dependencies table.
- State what the package is: indexing and query library. The caller supplies `VectorStore` and an optional `IEmbeddingGenerator`. This package does not ship a store, a generator, SQL, or the STDIO host.
- Keep the capability list only for types that live here: indexing, dependency graph, architecture, clustering, git history, hotspots, edit context, file watcher, multi-language extraction.
- Keep the four-argument `StorageService` sample. Note that `configuredDimension` defaults to `1536`, there is no `AddCodeMemory()` in this package, and `InitializeAsync` is required.
- Learn More: GitHub `ARCHITECTURE.md` only.

### 2. Root `README.md`

- Rewrite the 0.8.x bootstrap bullet to match the launcher. Keep the `SimpleName` bullet.
- Lead with `npx -y @uworx/code-memory@latest`. Keep `dotnet run --project src/CodeMemory.Mcp/...` as from-source, and scope ".NET 11 SDK" to that path.
- Replace "multi-repo configuration" with a pointer to the npm README for `--repo`, flags, and cold start. One repo per process.
- Add a NuGet badge for `CodeMemory` only. No tool table.

### 3. `src/CodeMemory.Mcp/README.md`

- Delete the global-tool section.
- Add `init_repository` to the tool table.
- One short note for resources (`codememory://schema/tables`, `SymbolRecord`, `ChunkRecord`, `RelationshipRecord`, `codememory://architecture/overview`, `codememory://hotspots`) and prompts (`discover-schema`, `architecture-overview`, `analyze-symbol`, `impact-review`, `find-related-code`).
- Client JSON uses `@latest`, plus the restart-after-cold-start note.
- One repo per process. Poll `ping` until `indexingCompleted` is true; `fileWatcherActive` follows the first index.

### 4. `packages/code-memory/README.md`

- Add `init_repository` to the tool table. Leave the restart wording as it is; it already matches the launcher.

### 5. `GETTING-STARTED.md`

- Change the install snippet to `@uworx/code-memory@latest`. Keep the `AGENTS.md` link.

### 6. `ARCHITECTURE.md`

- Dependency line: `IEmbeddingGenerator` only. Drop `IChatClient`.
- Tree-sitter line and the limitations list: add Kotlin, not HTML.
- Chunking bullet: Roslyn for C#, Tree-sitter for the symbol languages above, not "TS/JS/Java" only.

## Verification

Docs-only. No `dotnet test` unless a later review finds a code claim that needs a test. After each edit, re-read the changed file against the facts above. Before G2, grep the edited files for the stale claims: `AGENTS.md` in the NuGet readme, `IChatClient`, `dotnet tool install`, `multi-repo`, `no client restart`, HTML listed as an indexed language.

## Planned commits

1. `docs: plan README sync in TODO.md`
2. `docs: rewrite CodeMemory NuGet README for the library surface`
3. `docs: correct root README install path and 0.8.x claims`
4. `docs: sync CodeMemory.Mcp README with the published host`
5. `docs: add init_repository to the npm package README`
6. `docs: pin @latest in GETTING-STARTED`
7. `docs: drop IChatClient and add Kotlin in ARCHITECTURE`
8. `docs: remove TODO.md — plan executed` (only after G2 clears)

## Blast radius

Markdown only. No public API, no tests, no runtime behavior. The NuGet readme change is invisible on nuget.org until the next library publish (live package is still 0.6.0). Downstream readers: agents that follow root README / GETTING-STARTED / ARCHITECTURE, and NuGet consumers of the next `CodeMemory` pack.

## GitHub issues log

As each task executes, if deferred work or a concern appears, create a GitHub issue immediately (`gh issue create --repo uworxltd/CodeMemory`) and record it here. Do not hold it in memory.

- (none yet)

## Reminder

Create issues at discovery time. Compaction can lose items that were only kept in the conversation.
