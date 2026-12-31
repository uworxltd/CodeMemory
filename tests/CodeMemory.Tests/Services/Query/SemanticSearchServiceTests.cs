using CodeMemory.Mcp.Storage;
using CodeMemory.Services.Query;
using CodeMemory.Storage;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeMemory.Tests.Services.Query;

public sealed class SemanticSearchServiceTests
{
    [Test]
    public async Task SearchAsync_MinimumSimilarity_KeepsHigherScores()
    {
        var dir = Path.Combine(Path.GetTempPath(), "CodeMemorySemanticSearchTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);

        try
        {
            var store = new InMemoryVectorStore();
            var storage = new StorageService(dir, NullLogger<StorageService>.Instance, store);
            await storage.InitializeAsync();

            var query = UnitVector(0, 1f);
            var weak = UnitVector(0, 0.2f, 1, MathF.Sqrt(1f - 0.04f));
            var opposite = UnitVector(0, -1f);

            await storage.StoreChunksAsync([
                Chunk("perfect", query),
                Chunk("weak", weak),
                Chunk("opposite", opposite)
            ]);

            var service = new SemanticSearchService(
                storage,
                NullLogger<SemanticSearchService>.Instance,
                new FixedVectorGenerator(query));

            var mid = await service.SearchAsync("query", maxResults: 10, minimumSimilarity: 0.5);
            Assert.That(mid.Select(r => r.Chunk.Id), Is.EqualTo(["perfect"]));
            Assert.That(mid[0].Score, Is.GreaterThanOrEqualTo(0.5));

            var raised = await service.SearchAsync("query", maxResults: 10, minimumSimilarity: 0.9);
            Assert.That(raised.Select(r => r.Chunk.Id), Is.EqualTo(["perfect"]));
            Assert.That(raised[0].Score, Is.GreaterThan(0.9));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    static float[] UnitVector(int index, float value, int secondIndex = -1, float secondValue = 0f)
    {
        var vector = new float[TestConstants.EmbeddingDimension];
        vector[index] = value;
        if (secondIndex >= 0)
            vector[secondIndex] = secondValue;
        return vector;
    }

    static ChunkRecord Chunk(string id, float[] embedding) => new()
    {
        Id = id,
        SymbolId = id,
        FilePath = $"/src/{id}.cs",
        Content = id,
        Language = "CSharp",
        LineStart = 1,
        LineEnd = 2,
        Embedding = embedding.AsMemory()
    };

    sealed class FixedVectorGenerator(float[] vector) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var results = new GeneratedEmbeddings<Embedding<float>>();
            foreach (var _ in values)
                results.Add(new Embedding<float>(vector));
            return Task.FromResult(results);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        { }
    }
}
