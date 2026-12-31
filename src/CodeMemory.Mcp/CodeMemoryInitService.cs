using CodeMemory.Indexing;
using Microsoft.Extensions.Logging;

namespace CodeMemory.Mcp;

/// <summary>
/// Result of a <see cref="CodeMemoryInitService.Run"/> operation, indicating status and details about config/gitignore changes.
/// </summary>
public sealed record InitResult(
    string Status,
    string RepoRoot,
    string? ConfigPath,
    bool ConfigCreated,
    bool GitIgnoreUpdated,
    string Message
);

/// <summary>
/// Service that initializes a repository for CodeMemory indexing by creating a default
/// <c>.codememory.json</c> and appending any missing <c>.gitignore</c> lines for that file
/// and for common dependency and build directories.
/// </summary>
public sealed class CodeMemoryInitService(ILogger<CodeMemoryInitService>? logger = null)
{
    static readonly string DefaultConfigJson = $$"""
        {
            "exclude": [],
            "languageOverrides": {},
            "clusteringThreshold": null
        }
        """;

    static readonly (string Pattern, string Probe)[] DefaultIgnores =
    [
        ("node_modules/", "web/node_modules"),
        ("[Bb]in/", "src/App/bin"),
        ("[Oo]bj/", "src/App/obj"),
        ("dist/", "web/dist"),
        ("target/", "crate/target"),
        ("__pycache__/", "pkg/__pycache__"),
        ("artifacts/", "src/artifacts"),
    ];

    /// <summary>
    /// Creates or validates <c>.codememory.json</c> and appends any missing <c>.gitignore</c>
    /// lines for that file and for dependency and build directories whose nested probe is not
    /// already decided by a <c>.gitignore</c> from the root down to that directory. An explicit
    /// un-ignore is not overridden. Already-tracked paths are left tracked.
    /// </summary>
    /// <param name="repoRoot">Absolute path to the repository root directory.</param>
    /// <returns>An <see cref="InitResult"/> describing the outcome.</returns>
    public InitResult Run(string repoRoot)
    {
        var configPath = Path.Combine(repoRoot, ".codememory.json");
        var configCreated = false;
        var gitIgnoreUpdated = false;

        if (File.Exists(configPath))
        {
            logger?.LogInformation(".codememory.json already exists at {Path}, skipping creation", configPath);
        }
        else
        {
            try
            {
                Directory.CreateDirectory(repoRoot);
                File.WriteAllText(configPath, DefaultConfigJson);
                configCreated = true;
                logger?.LogInformation("Created .codememory.json at {Path}", configPath);
            }
            catch (Exception ex)
            {
                logger?.LogError(ex, "Failed to create .codememory.json at {Path}", configPath);
                return new InitResult("error", repoRoot, null, false, false,
                    $"Failed to create .codememory.json: {ex.Message}");
            }
        }

        var gitIgnorePath = Path.Combine(repoRoot, ".gitignore");
        var gitIgnoreExists = File.Exists(gitIgnorePath);
        var evaluator = new GitIgnoreEvaluator(repoRoot);
        var includeConfig = evaluator.TryGetGitIgnoreOutcome(".codememory.json", isDir: false) is null;
        var missingDefaults = missingDefaultPatterns(evaluator);

        if (includeConfig || missingDefaults.Count > 0)
        {
            try
            {
                var block = buildGitIgnoreAddition(includeConfig, missingDefaults);
                if (gitIgnoreExists)
                    File.AppendAllText(gitIgnorePath, Environment.NewLine + block);
                else
                    File.WriteAllText(gitIgnorePath, block);

                gitIgnoreUpdated = true;
                logger?.LogInformation("Updated .gitignore at {Path}", gitIgnorePath);
            }
            catch (Exception ex)
            {
                logger?.LogError(ex, "Failed to update .gitignore at {Path}", gitIgnorePath);
                return new InitResult("partial", repoRoot, configPath, configCreated, false,
                    gitIgnoreExists
                        ? $"Created .codememory.json but failed to update .gitignore: {ex.Message}"
                        : $"Created .codememory.json but failed to create .gitignore: {ex.Message}");
            }
        }
        else
        {
            logger?.LogInformation(".gitignore already covers .codememory.json and the default ignores, skipping update");
        }

        return new InitResult("ok", repoRoot, configPath, configCreated, gitIgnoreUpdated,
            configCreated
                ? gitIgnoreUpdated
                    ? "Created .codememory.json with default settings and updated .gitignore"
                    : "Created .codememory.json with default settings (.gitignore already covers it and the default ignores)"
                : gitIgnoreUpdated
                    ? ".codememory.json already exists; updated .gitignore"
                    : ".codememory.json already exists and .gitignore already covers it and the default ignores — nothing to do");
    }

    static List<string> missingDefaultPatterns(GitIgnoreEvaluator evaluator)
    {
        var missing = new List<string>();
        foreach (var (pattern, probe) in DefaultIgnores)
        {
            var outcome = evaluator.TryGetGitIgnoreOutcome(probe, isDir: true);
            if (outcome is false)
                continue; // last match is an explicit keep; appending would re-ignore it
            if (outcome is null)
                missing.Add(pattern);
        }

        return missing;
    }

    static string buildGitIgnoreAddition(bool includeConfig, IReadOnlyList<string> defaults)
    {
        var parts = new List<string>();
        if (includeConfig)
            parts.Add($"# CodeMemory repository config{Environment.NewLine}.codememory.json");
        if (defaults.Count > 0)
            parts.Add("# CodeMemory defaults" + Environment.NewLine + string.Join(Environment.NewLine, defaults));

        return string.Join(Environment.NewLine + Environment.NewLine, parts) + Environment.NewLine;
    }
}
