using CodeMemory.Storage;
using CodeMemory.Mcp.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeMemory.Tests.Services;

public abstract class BaseServicesTests
{
    readonly Dictionary<string, InMemoryVectorStore> storesByPath = new();

    protected (string, string) GetTempDbPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "CodeMemoryTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        return (dir, Path.Combine(dir, "test.db"));
    }

    protected IStorageService CreateStorage(string repoRoot, string dbPath)
    {
        // In-memory store (no on-disk persistence in this repo's test harness).
        // Reuse the same store per dbPath so multi-instance tests exercise the same backing store.
        if (!storesByPath.TryGetValue(dbPath, out var store))
        {
            store = new InMemoryVectorStore();
            storesByPath[dbPath] = store;
        }

        var logger = NullLogger<StorageService>.Instance;
        return new StorageService(repoRoot, logger, store);
    }
}
