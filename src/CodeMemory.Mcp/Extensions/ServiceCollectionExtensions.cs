using CodeMemory.Mcp.Storage;
using CodeMemory.Storage;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.VectorData;
using System.Numerics;

namespace CodeMemory.Mcp.Extensions;

static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCodeMemoryInMemoryStorage(this IServiceCollection services,
        string repoRoot,
        int configuredDimension = 1536)
        => services.AddInMemoryStorage(repoRoot, new InMemoryVectorStore(), configuredDimension);

    public static IServiceCollection AddCodeMemoryInMemoryStorage<T>(this IServiceCollection services,
        string repoRoot,
        int configuredDimension = 1536)
        where T : struct, IBinaryFloatingPointIeee754<T>
        => services.AddInMemoryStorage(repoRoot, new InMemoryVectorStore<T>(), configuredDimension);

    static IServiceCollection AddInMemoryStorage(this IServiceCollection services,
        string repoRoot,
        VectorStore memoryStore,
        int configuredDimension)
    {
        services.AddSingleton<VectorStore>(sp => memoryStore);
        services.AddSingleton<IStorageService>(sp =>
        {
            var embeddingGenerator = sp.GetService<IEmbeddingGenerator<string, Embedding<float>>>();
            var logger = sp.GetRequiredService<ILogger<StorageService>>();

            return new StorageService(repoRoot, logger, memoryStore, embeddingGenerator, configuredDimension);
        });

        return services;
    }

    public static IStorageService CreateInMemoryStorage(this IServiceProvider provider,
        string repoRoot,
        ILogger<StorageService> logger,
        IEmbeddingGenerator<string, Embedding<float>>? embeddingGenerator = null,
        int configuredDimension = 1536)
    {
        var store = new InMemoryVectorStore();
        return new StorageService(repoRoot, logger, store, embeddingGenerator, configuredDimension);
    }
}
