# ADR-Library-Embeddings-01: NgramEmbeddingGenerator as Default Embedding Strategy

---

## Context

CodeMemory uses `IEmbeddingGenerator<string, Embedding<float>>` from `Microsoft.Extensions.AI` for all vector embedding needs — indexing source code chunks and embedding search queries for semantic search. The interface is injectable and swappable via DI registration in `Program.cs`.

The STDIO host is the only host in this repo. `Program.cs` registers `NgramEmbeddingGenerator` and exposes `IEmbeddingGenerator` as a normalizing wrapper around it. That wrapper is the L2 owner. Callers do not normalize again.

The implementation lives at `src/CodeMemory.Mcp/Embeddings/NgramEmbeddingGenerator.cs` (`CodeMemory.Mcp.Embeddings`). It is not a library type. The algorithm was copied from Memori so existing indexes stay comparable; Memori is not a package dependency.

### How it works

The generator is a purely algorithmic, deterministic character n-gram embedding:

1. Collapse whitespace, guard for text < 2 chars
2. Extract all character n-grams of lengths [2, 3, 4]
3. Hash each n-gram via `hash * 31 + char` (polynomial rolling hash)
4. Multi-hash (4 hashes per n-gram, combined with `HashCode.Combine`) into 1536 buckets with ±1 contribution
5. L2-normalize the resulting vector

Key properties:

| Property | Value |
|---|---|
| **Vector dimension** | 1536 (fixed) |
| **Determinism** | Yes — same input → same vector across processes, sessions, and machines |
| **External state** | None — no model files, network, random seeds, or configuration |
| **Computational cost** | O(n) in text length, pure CPU |
| **Implementation** | `CodeMemory.Mcp.Embeddings.NgramEmbeddingGenerator` (in-repo) |

---

## Decision

**Keep NgramEmbeddingGenerator as the default embedding implementation.** Do not require a real ML-based embedding model (OpenAI, Azure AI, local ONNX, etc.) as a prerequisite for running CodeMemory.

---

## Rationale

### 1. Deterministic cross-session consistency (fatal if violated)

Indexing starts in the background before the STDIO host accepts requests, and a later process may query an index built earlier. An embedding generator with external state (model file on disk, network service, random seed) would risk:

- Different vectors for the same text when loaded in a different process
- Model-load failures blocking search while indexing succeeded
- Version skew between the model used at index-time vs query-time

`NgramEmbeddingGenerator` is a pure function — it has none of these failure modes. The same text always produces the same 1536-dimensional vector, regardless of when or where `GenerateAsync` is called.

### 2. Zero startup cost

ML embedding models add 1–10 seconds of startup time (model loading, GPU warmup, auth handshake). CodeMemory's MCP servers must respond to `ping` immediately — blocking startup on model loading is unacceptable. The n-gram approach adds ~0ms.

### 3. No external dependencies

No API keys, no network connectivity, no model files to distribute, no GPU required. This keeps the project self-contained and easy to run in CI/dev/test environments.

### 4. Adequate for code search

Code search is fundamentally a **lexical** problem, not a semantic one:

- Developers search for identifiers, type names, keywords — terms that literally appear in the code
- Identifiers follow naming conventions (`camelCase`, `PascalCase`, `snake_case`) that produce high n-gram overlap for related names (`getUserById` / `getUserByName`)
- Language keywords are shared across all files
- Comments and documentation use project-specific terminology

For this domain, n-gram similarity approximates meaningful relatedness surprisingly well — much better than random vectors, and often good enough for top-10 retrieval in a codebase.

### 5. Swappable via DI

Users who need true semantic understanding can replace the inner generator at registration time and keep the normalizing wrapper. Callers do not normalize. The wrapper is the L2 owner, so indexing, semantic search, and SQL still see one unit vector. Registering a generator without that wrapper is not a safe swap.

---

## Consequences

### Positive

- Zero-friction onboarding — no model setup needed
- Fast startup — no model load before `ping`
- Cross-process/session consistency guaranteed
- One in-memory store; no second backend to keep in sync
- Easy to swap the inner generator later, provided the host wrapper stays in front of it

### Negative (limitations)

The library-embedding approach has **real, measurable quality gaps** compared to ML-based embeddings:

| Scenario | Ngram behavior | Practical impact |
|---|---|---|
| **Synonyms** | `"delete"` vs `"remove"` → no n-gram overlap → low similarity | Searching for "delete user" won't find `RemoveUser()` |
| **Concept matching** | `"authentication"` vs `"login"` → no common trigrams | Natural-language queries fail if vocabulary differs from identifiers |
| **Abstract queries** | `"find slow code"` → doesn't match `PerformantQuery` or comments about complexity | Only matches literal terms |
| **Cross-language concepts** | C# `List` and JS `Array` → no shared n-grams | No cross-language semantic bridging |
| **Short queries** | `< 2 chars` → zero vector → no results | Very short queries are invisible |

### Trade-off accepted

The simplicity and robustness of algorithmic embeddings outweigh the quality loss for the default case. Power users who need synonym-aware, concept-level search should configure an ML embedding generator.

### Agent expectation management

Coding agents that consume CodeMemory's MCP tools must understand that `semantic_search` and `sql_query` with `ORDER BY SIMILARITY` / `VECTOR_SEARCH` are **lexical-overlap searches**, not true semantic searches. The following expectations must be set in `AGENTS.md`:

- Results are biased toward literal text matches — queries should use terminology that appears in the codebase
- Synonym-based queries will miss relevant code
- `minimumSimilarity` thresholds may need to be lower (e.g., 0.3–0.5) compared to ML embeddings
- The tool works best when query terms are drawn from observed identifiers, types, and comments

---

## Compliance

- The `IEmbeddingGenerator` abstraction MUST remain the sole embedding interface — no production code outside `CodeMemory.Mcp/Program.cs` should reference `NgramEmbeddingGenerator` directly.
- Default DI registration MUST remain `NgramEmbeddingGenerator` behind the normalizing wrapper, unless a specific embedding model is configured as the inner generator.
- All embedding quality documentation (`AGENTS.md`, tool descriptions) MUST reference these limitations.
- A future ADR may revisit defaults if a lightweight, zero-dependency ML embedding becomes feasible (e.g., ONNX-based BERT distilled to < 10MB).

---

## Alternatives considered

| Alternative | Rejected because |
|---|---|
| **OpenAI / Azure OpenAI embeddings** | Requires API key, network, billing; adds startup latency; breaks offline/dev scenarios; DI-swappable so not a replacement for the default |
| **ONNX local model (BERT-mini/LaBSE)** | Adds 5–50MB binary + ~2s load time; overkill for default; can be added via DI later |
| **Raw ONNX Runtime custom implementation** | Educational but heavier; not in this repo. A future generator can be registered behind the host wrapper without a new project |
| **DeterministicEmbeddingGenerator** (64-dim, word-hash based) | Lower quality than n-gram; 64-dim limits downstream vector-store compatibility; 1536 maintains compatibility with standard embedding dimensions |
| **Skip embeddings entirely (keyword-only search)** | Rejected — even crude vector search (n-gram) outperforms bag-of-words for ranking; dimension reduction would lose too much signal |
