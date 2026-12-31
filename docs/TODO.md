# Plan: PR follow-ups on khurram/4

Branch: `khurram/4` (continue; do not open a new branch).
PR: https://github.com/uworxltd/CodeMemory/pull/9

Keep commit `68e2e08` (`opencode`, execute-plan command). Do not revert it.

Reminder: if deferred work appears, create a GitHub issue immediately (`gh issue create --repo uworxltd/CodeMemory`) and record it here. Do not hold it in memory.

## Problem

Four leftovers from the Memori removal review. The human asked to fix them on this branch and update the existing PR.

1. `src/CodeMemory/README.md` shows a DI sample that references `NgramEmbeddingGenerator` and `SqlQueryService`. Those types are internal to `CodeMemory.Mcp`. A library consumer cannot compile the sample.
2. `ARCHITECTURE.md` draws `CodeMemory.AspNet`, `CodeMemory.Storage`, and `CodeMemory.AspNet.Extensions` as if they are in this tree, and the rules say tests reference all three projects. This tree is `CodeMemory` + `CodeMemory.Mcp` + tests.
3. `AGENTS.md` requires `dotnet format CodeMemory.slnx whitespace --verify-no-changes` and nothing in CI runs it.
4. Copied skills still say `gh ... --repo khurram-uworx/CodeMemory` and "never push" / "Do NOT use git push at any point", which overrides `execute-plan` after the human has already said to push.

## Decisions

- Do not bring AspNet back. Correct the project tree and the rules that name missing projects. Leave the longer AspNet design chapters, with a one-line note that those hosts are not in this repository. Do not rewrite them.
- CI is whitespace-only. Do not add a test or pack workflow (#5 owns publishing).
- Local SDK is `11.0.101`. The workflow asks `setup-dotnet` for `11.0.x`. If the hosted feed only has a preview, set `dotnet-quality: preview` in the same commit if the first syntax is known to fail; do not invent a second workflow.
- Skill default stays "do not push until the human confirms." An explicit instruction to push or update the PR, including via `execute-plan`, is that confirmation. Do not ask again.

## Proposed changes

1. Library README: replace the DI sample with library-legal setup (`StorageService` + a caller-supplied `VectorStore` and optional `IEmbeddingGenerator<string, Embedding<float>>`). Point STDIO registration at `CodeMemory.Mcp`. Do not name internal MCP types in the sample.
2. `ARCHITECTURE.md`: replace the project-structure tree with the projects that exist. Fix the rules bullets that claim `CodeMemory.Storage` holds providers and that tests reference three projects. Banner the AspNet sections.
3. Add `.github/workflows/whitespace.yml`: checkout, `actions/setup-dotnet` with `11.0.x`, then `dotnet format CodeMemory.slnx whitespace --verify-no-changes`. On pull_request and push to `main`.
4. Skills: replace `khurram-uworx/CodeMemory` with `uworxltd/CodeMemory` in `iterative-work` and `plan-issue`. Align the push rules with the confirmation rule above. Keep the user's `execute-plan.md` commit.

## Verification

- `dotnet format CodeMemory.slnx whitespace --verify-no-changes --no-restore` after edits.
- No `khurram-uworx/CodeMemory` left under `.agents/`.
- Do not run `dotnet test` unless the human asks; these edits do not change production code.

## Planned commits

1. `docs: plan PR follow-ups in TODO.md`
2. Fix the library README sample.
3. Correct the architecture tree and rules.
4. Add the whitespace workflow.
5. Point skills at `uworxltd/CodeMemory` and honor an explicit push instruction.

## Blast radius

Docs, one workflow file, and agent skill text. No storage, search, or generator behavior. PR #9 description and a short comment after push.

## GitHub issues log

- [x] #4 — Memori removal (this PR)
- [x] #6 #7 #8 — still later; do not absorb
- [x] #5 — NuGet publish; do not absorb
