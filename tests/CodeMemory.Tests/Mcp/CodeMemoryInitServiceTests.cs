using CodeMemory.Mcp;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeMemory.Tests.Mcp;

public sealed class CodeMemoryInitServiceTests
{
    static readonly string[] AllDefaults =
    [
        "node_modules/",
        "[Bb]in/",
        "[Oo]bj/",
        "dist/",
        "target/",
        "__pycache__/",
        "artifacts/",
    ];

    static string createTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "CodeMemoryInitTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string gitIgnorePath(string repoRoot) => Path.Combine(repoRoot, ".gitignore");

    static void writeNestedGitIgnore(string repoRoot, string relDir, string content)
    {
        var dir = Path.Combine(repoRoot, relDir.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, ".gitignore"), content);
    }

    static string[] linesOf(string repoRoot) => File.ReadAllLines(gitIgnorePath(repoRoot));

    static string[] defaultsBlock(string repoRoot)
    {
        var lines = linesOf(repoRoot);
        var start = Array.IndexOf(lines, "# CodeMemory defaults");
        Assert.That(start, Is.GreaterThanOrEqualTo(0));

        var block = new List<string>();
        for (var i = start + 1; i < lines.Length; i++)
        {
            if (lines[i].Length == 0 || lines[i].StartsWith("#", StringComparison.Ordinal))
                break;
            block.Add(lines[i]);
        }

        return [.. block];
    }

    [Test]
    public void Run_NoExistingFiles_CreatesConfigAndGitIgnore()
    {
        var repoRoot = createTempDir();
        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);

        var result = service.Run(repoRoot);

        Assert.That(result.Status, Is.EqualTo("ok"));
        Assert.That(result.ConfigCreated, Is.True);
        Assert.That(result.GitIgnoreUpdated, Is.True);
        Assert.That(File.Exists(Path.Combine(repoRoot, ".codememory.json")), Is.True);
        Assert.That(File.Exists(gitIgnorePath(repoRoot)), Is.True);
        Assert.That(File.ReadAllText(gitIgnorePath(repoRoot)).Replace("\r\n", "\n"), Is.EqualTo(
            "# CodeMemory repository config\n.codememory.json\n\n# CodeMemory defaults\nnode_modules/\n[Bb]in/\n[Oo]bj/\ndist/\ntarget/\n__pycache__/\nartifacts/\n"));
        Assert.That(defaultsBlock(repoRoot), Is.EqualTo(AllDefaults));
    }

    [Test]
    public void Run_ExistingConfig_SkipsCreation()
    {
        var repoRoot = createTempDir();
        var configPath = Path.Combine(repoRoot, ".codememory.json");
        File.WriteAllText(configPath, """{"exclude": ["custom"]}""");
        var originalContent = File.ReadAllText(configPath);

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        var result = service.Run(repoRoot);

        Assert.That(result.Status, Is.EqualTo("ok"));
        Assert.That(result.ConfigCreated, Is.False);
        Assert.That(result.ConfigPath, Is.EqualTo(configPath));
        Assert.That(result.GitIgnoreUpdated, Is.True);
        Assert.That(result.Message, Does.Not.Contain("nothing to do"));
        Assert.That(result.Message, Does.Not.Contain("added .codememory.json to .gitignore"));
        Assert.That(File.ReadAllText(configPath), Is.EqualTo(originalContent));
        Assert.That(defaultsBlock(repoRoot), Is.EqualTo(AllDefaults));
    }

    [Test]
    public void Run_ConfigLineAlreadyPresent_AppendsMissingDefaults()
    {
        var repoRoot = createTempDir();
        File.WriteAllText(gitIgnorePath(repoRoot), ".codememory.json");

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        var result = service.Run(repoRoot);

        Assert.That(result.Status, Is.EqualTo("ok"));
        Assert.That(result.ConfigCreated, Is.True);
        Assert.That(result.GitIgnoreUpdated, Is.True);
        Assert.That(result.Message, Does.Not.Contain("nothing to do"));

        var lines = linesOf(repoRoot);
        Assert.That(lines.Count(line => line == ".codememory.json"), Is.EqualTo(1));
        Assert.That(lines[0], Is.EqualTo(".codememory.json"));
        Assert.That(defaultsBlock(repoRoot), Is.EqualTo(AllDefaults));
    }

    [Test]
    public void Run_NestedBinAndObjAlreadyIgnored_AppendsOnlyUncoveredDefaults()
    {
        var repoRoot = createTempDir();
        File.WriteAllText(gitIgnorePath(repoRoot), "bin/\nobj/");

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        var result = service.Run(repoRoot);

        Assert.That(result.Status, Is.EqualTo("ok"));
        Assert.That(result.ConfigCreated, Is.True);
        Assert.That(result.GitIgnoreUpdated, Is.True);

        var lines = linesOf(repoRoot);
        Assert.That(lines.Count(line => line == "bin/"), Is.EqualTo(1));
        Assert.That(lines.Count(line => line == "obj/"), Is.EqualTo(1));
        Assert.That(lines, Does.Not.Contain("[Bb]in/"));
        Assert.That(lines, Does.Not.Contain("[Oo]bj/"));
        Assert.That(lines, Does.Contain(".codememory.json"));
        Assert.That(defaultsBlock(repoRoot), Is.EqualTo(new[] { "node_modules/", "dist/", "target/", "__pycache__/", "artifacts/" }));
    }

    [Test]
    public void Run_AnchoredRootPatterns_StillAppendsUnanchoredDefaults()
    {
        var repoRoot = createTempDir();
        File.WriteAllText(gitIgnorePath(repoRoot), "/bin/\n/obj/\n/artifacts/");

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        var result = service.Run(repoRoot);

        Assert.That(result.Status, Is.EqualTo("ok"));
        Assert.That(result.GitIgnoreUpdated, Is.True);
        Assert.That(defaultsBlock(repoRoot), Is.EqualTo(AllDefaults));
    }

    [Test]
    public void Run_ExplicitUnignore_DoesNotAppendOverridingPattern()
    {
        var repoRoot = createTempDir();
        File.WriteAllText(gitIgnorePath(repoRoot), "[Bb]in/\n![Bb]in/");

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        var result = service.Run(repoRoot);

        Assert.That(result.Status, Is.EqualTo("ok"));
        Assert.That(result.GitIgnoreUpdated, Is.True);

        var lines = linesOf(repoRoot);
        Assert.That(lines.Count(line => line == "[Bb]in/"), Is.EqualTo(1));
        Assert.That(lines.Count(line => line == "![Bb]in/"), Is.EqualTo(1));
        Assert.That(defaultsBlock(repoRoot), Is.EqualTo(new[]
        {
            "node_modules/",
            "[Oo]bj/",
            "dist/",
            "target/",
            "__pycache__/",
            "artifacts/",
        }));
    }

    [Test]
    public void Run_ConfigCreatedWithDefaultTemplate()
    {
        var repoRoot = createTempDir();
        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);

        service.Run(repoRoot);

        var configJson = File.ReadAllText(Path.Combine(repoRoot, ".codememory.json"));
        Assert.That(configJson, Does.Contain("\"exclude\""));
        Assert.That(configJson, Does.Contain("\"languageOverrides\""));
        Assert.That(configJson, Does.Contain("\"clusteringThreshold\""));
    }

    [Test]
    public void Run_ConfigAndGitIgnoreAlreadyExist_ReportsNothingToDo()
    {
        var repoRoot = createTempDir();
        File.WriteAllText(Path.Combine(repoRoot, ".codememory.json"), "{}");
        var gitIgnore = gitIgnorePath(repoRoot);
        File.WriteAllText(gitIgnore, ".codememory.json\nnode_modules/\nbin/\nobj/\ndist/\ntarget/\n__pycache__/\nartifacts/\n");
        var before = File.ReadAllText(gitIgnore);

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        var result = service.Run(repoRoot);

        Assert.That(result.Status, Is.EqualTo("ok"));
        Assert.That(result.ConfigCreated, Is.False);
        Assert.That(result.GitIgnoreUpdated, Is.False);
        Assert.That(result.Message, Does.Contain("nothing to do"));
        Assert.That(File.ReadAllText(gitIgnore), Is.EqualTo(before));
    }

    [Test]
    public void Run_CreatesGitIgnoreWhenMissing()
    {
        var repoRoot = createTempDir();
        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);

        var result = service.Run(repoRoot);

        Assert.That(result.Status, Is.EqualTo("ok"));
        Assert.That(result.GitIgnoreUpdated, Is.True);
        Assert.That(File.Exists(gitIgnorePath(repoRoot)), Is.True);
        Assert.That(defaultsBlock(repoRoot), Is.EqualTo(AllDefaults));
    }

    [Test]
    public void Run_WildcardPatternInGitIgnore_DetectsCoverage()
    {
        var repoRoot = createTempDir();
        File.WriteAllText(gitIgnorePath(repoRoot), "*.json");

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        var result = service.Run(repoRoot);

        Assert.That(result.GitIgnoreUpdated, Is.True);
        Assert.That(linesOf(repoRoot).Count(line => line == ".codememory.json"), Is.EqualTo(0));
        Assert.That(defaultsBlock(repoRoot), Is.EqualTo(AllDefaults));
    }

    [Test]
    public void Run_ReturnsError_WhenConfigPathIsFile()
    {
        var repoRoot = createTempDir();
        var configPath = Path.Combine(repoRoot, ".codememory.json");
        File.WriteAllText(configPath, "not valid json but that's not the point");

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        var result = service.Run(repoRoot);

        Assert.That(result.ConfigCreated, Is.False);
        Assert.That(result.Status, Is.EqualTo("ok"));
    }

    [Test]
    public void Run_WithoutLogger_DoesNotThrow()
    {
        var repoRoot = createTempDir();
        var service = new CodeMemoryInitService(null);

        Assert.DoesNotThrow(() => service.Run(repoRoot));

        Assert.That(File.Exists(Path.Combine(repoRoot, ".codememory.json")), Is.True);
    }

    [Test]
    public void Run_ExplicitConfigUnignore_DoesNotAppendConfigLine()
    {
        var repoRoot = createTempDir();
        File.WriteAllText(gitIgnorePath(repoRoot), "*.json\n!.codememory.json");

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        var result = service.Run(repoRoot);

        Assert.That(result.GitIgnoreUpdated, Is.True);
        var lines = linesOf(repoRoot);
        Assert.That(lines.Count(line => line == ".codememory.json"), Is.EqualTo(0));
        Assert.That(lines.Count(line => line == "!.codememory.json"), Is.EqualTo(1));
        Assert.That(defaultsBlock(repoRoot), Is.EqualTo(AllDefaults));
    }

    [Test]
    public void Run_NestedGitIgnoreCoversBin_DoesNotAppendBin()
    {
        var repoRoot = createTempDir();
        writeNestedGitIgnore(repoRoot, "src/App", "bin/");

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        var result = service.Run(repoRoot);

        Assert.That(result.GitIgnoreUpdated, Is.True);
        Assert.That(linesOf(repoRoot), Does.Not.Contain("[Bb]in/"));
        Assert.That(linesOf(repoRoot), Does.Not.Contain("bin/"));
        Assert.That(defaultsBlock(repoRoot), Is.EqualTo(new[]
        {
            "node_modules/",
            "[Oo]bj/",
            "dist/",
            "target/",
            "__pycache__/",
            "artifacts/",
        }));
        Assert.That(File.ReadAllText(Path.Combine(repoRoot, "src", "App", ".gitignore")), Is.EqualTo("bin/"));
    }

    [Test]
    public void Run_NestedGitIgnoreUnignoresBin_DoesNotAppendBin()
    {
        var repoRoot = createTempDir();
        writeNestedGitIgnore(repoRoot, "src/App", "!bin/");

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        service.Run(repoRoot);

        Assert.That(linesOf(repoRoot), Does.Not.Contain("[Bb]in/"));
        Assert.That(defaultsBlock(repoRoot), Does.Contain("[Oo]bj/"));
    }

    [Test]
    public void Run_NestedGitIgnoreInOtherDir_DoesNotCoverProbe()
    {
        var repoRoot = createTempDir();
        writeNestedGitIgnore(repoRoot, "other", "bin/");

        var service = new CodeMemoryInitService(NullLogger<CodeMemoryInitService>.Instance);
        service.Run(repoRoot);

        Assert.That(defaultsBlock(repoRoot), Does.Contain("[Bb]in/"));
    }
}
