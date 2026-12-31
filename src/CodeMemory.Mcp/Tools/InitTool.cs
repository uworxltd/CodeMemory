using CodeMemory.Diagnostics;
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace CodeMemory.Mcp.Tools;

/// <summary>
/// MCP tool that initializes a repository for CodeMemory indexing by creating
/// <c>.codememory.json</c> and appending any missing <c>.gitignore</c> lines.
/// </summary>
[McpServerToolType]
public sealed class InitTool
{
    readonly CodeMemoryInitService initService;

    /// <summary>
    /// Initializes a new instance of <see cref="InitTool"/>.
    /// </summary>
    /// <param name="initService">The service that performs initialization.</param>
    public InitTool(CodeMemoryInitService initService)
    {
        this.initService = initService;
    }

    /// <summary>
    /// Creates <c>.codememory.json</c> with default settings and appends any missing
    /// <c>.gitignore</c> lines (<c>node_modules/</c>, <c>[Bb]in/</c>, <c>[Oo]bj/</c>,
    /// <c>dist/</c>, <c>target/</c>, <c>__pycache__/</c>, <c>artifacts/</c>). Nested
    /// <c>.gitignore</c> files count. An explicit un-ignore is left alone. Already-tracked files stay tracked.
    /// </summary>
    /// <param name="repoRoot">Repository root path (defaults to the currently indexed repo).</param>
    /// <param name="ct">Cancellation token.</param>
    [McpServerTool, Description("Creates .codememory.json with default settings and appends any missing .gitignore lines (node_modules/, [Bb]in/, [Oo]bj/, dist/, target/, __pycache__/, artifacts/). Nested .gitignore files count. An explicit un-ignore is left alone. Already-tracked files stay tracked.")]
    public InitResult InitRepository(
        [Description("Repository root path (defaults to the currently indexed repo)")] string? repoRoot = null,
        CancellationToken ct = default)
    {
        var resolvedRoot = repoRoot ?? Environment.CurrentDirectory;
        var initRepoName = Path.GetFileName(resolvedRoot.TrimEnd(Path.DirectorySeparatorChar));
        CodeMemoryMetrics.ToolInvocations.Add(1, new("tool", "init"), new("host", "mcp"), new(CodeMemoryMetrics.Tags.Repo, initRepoName));

        return initService.Run(resolvedRoot);
    }
}
