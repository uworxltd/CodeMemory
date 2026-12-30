using CodeMemory.Storage;
using Memori.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeMemory.Tests.Services;

public abstract class BaseServicesTests
{
    protected (string, string) GetTempDbPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "CodeMemoryTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        return (dir, Path.Combine(dir, "test.db"));
    }

    protected IStorageService CreateStorage(string repoRoot, string dbPath)
    {
        _ = dbPath; // in-memory storage; path kept for test signature compatibility
        var logger = NullLogger<StorageService>.Instance;
        var store = new InMemoriVectorStore();
        return new StorageService(repoRoot, logger, store);
    }
}
