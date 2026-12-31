using CodeMemory.Indexing;
using CodeMemory.Indexing.Chunking;
using CodeMemory.Indexing.Extraction;
using CodeMemory.Indexing.Parsing;
using CodeMemory.Mcp.Embeddings;
using CodeMemory.Mcp.SqlQuery;
using CodeMemory.Mcp.Storage;
using CodeMemory.Services;
using CodeMemory.Services.Architecture;
using CodeMemory.Storage;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using System.Numerics.Tensors;

namespace CodeMemory.Tests.Embeddings;

public sealed class NormalizingEmbeddingGeneratorTests
{
    [Test]
    public async Task GenerateAsync_NonUnitVector_IsUnitLength()
    {
        var raw = new float[8];
        raw[0] = 3f;
        var generator = new NormalizingEmbeddingGenerator(new FixedGenerator(raw));

        var result = await generator.GenerateAsync(["same text"]);

        Assert.That(Norm(result[0].Vector), Is.EqualTo(1f).Within(1e-5));
        Assert.That(result[0].Vector.Span[0], Is.EqualTo(1f).Within(1e-5));
        Assert.That(result[0].Vector.Span.ToArray(), Is.Not.EqualTo(raw));
    }

    [Test]
    public async Task GenerateAsync_AlreadyUnitVector_IsUnchanged()
    {
        var unit = new float[8];
        unit[0] = 1f;
        var generator = new NormalizingEmbeddingGenerator(new FixedGenerator(unit));

        var result = await generator.GenerateAsync(["same text"]);

        Assert.That(result[0].Vector.Span.ToArray(), Is.EqualTo(unit));
    }

    [Test]
    public async Task GenerateAsync_ZeroVector_StaysZero()
    {
        var zero = new float[8];
        var generator = new NormalizingEmbeddingGenerator(new FixedGenerator(zero));

        var result = await generator.GenerateAsync(["x"]);

        Assert.That(result[0].Vector.Span.ToArray(), Is.EqualTo(zero));
    }

    [Test]
    public async Task GenerateAsync_SecondPassOnNgram_IsNoOp()
    {
        var inner = new NgramEmbeddingGenerator();
        var wrapped = new NormalizingEmbeddingGenerator(inner);

        var direct = await inner.GenerateAsync(["StorageService"]);
        var twice = await wrapped.GenerateAsync(["StorageService"]);

        Assert.That(twice[0].Vector.Span.ToArray(), Is.EqualTo(direct[0].Vector.Span.ToArray()));
        Assert.That(Norm(twice[0].Vector), Is.EqualTo(1f).Within(1e-5));
    }

    [Test]
    public async Task ProcessFileAsync_RawGenerator_StoresUnnormalizedVector()
    {
        var raw = NonUnitVector();
        var (dir, result) = await indexTextAsync(new FixedGenerator(raw));
        try
        {
            Assert.That(result.Chunks, Is.Not.Empty);
            var stored = result.Chunks[0].Embedding;
            Assert.That(stored.HasValue, Is.True);
            Assert.That(stored.GetValueOrDefault().Span.ToArray(), Is.EqualTo(raw));
            Assert.That(Norm(stored.GetValueOrDefault()), Is.GreaterThan(1.5));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ProcessFileAsync_WrappedGenerator_StoresDecoratorOutput()
    {
        var raw = new FixedGenerator(NonUnitVector());
        var wrapped = new NormalizingEmbeddingGenerator(raw);
        var (dir, result) = await indexTextAsync(wrapped);
        try
        {
            var stored = result.Chunks[0].Embedding;
            Assert.That(stored.HasValue, Is.True);
            var expected = await wrapped.GenerateAsync([result.Chunks[0].Content]);
            Assert.That(stored.GetValueOrDefault().Span.ToArray(), Is.EqualTo(expected[0].Vector.Span.ToArray()));
            Assert.That(Norm(stored.GetValueOrDefault()), Is.EqualTo(1f).Within(1e-5));
            Assert.That(stored.GetValueOrDefault().Span.ToArray(), Is.Not.EqualTo(NonUnitVector()));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task SqlQuery_WrappedGenerator_ComparesUnitVectorToStoredUnitVector()
    {
        var wrapped = new NormalizingEmbeddingGenerator(new FixedGenerator(NonUnitVector()));
        var expected = await wrapped.GenerateAsync(["probe text"]);
        var store = new InMemoryVectorStore();
        var coll = store.GetCollection<string, ChunkRecord>("chunks");
        await coll.EnsureCollectionExistsAsync();
        await coll.UpsertAsync(new ChunkRecord
        {
            Id = "c:probe",
            FilePath = "/src/probe.txt",
            Content = "probe text lives here",
            Language = "Text",
            LineStart = 1,
            LineEnd = 1,
            Embedding = expected[0].Vector
        });

        var service = new SqlQueryService(
            new CollectionRegistry(),
            wrapped,
            NullLogger<SqlQueryService>.Instance,
            new TableSchemaProvider());

        var result = await service.ExecuteAsync(store,
            "SELECT Id FROM ChunkRecord WHERE Content LIKE '%probe text%' ORDER BY Similarity DESC LIMIT 5");

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.Rows, Has.Count.EqualTo(1));
        Assert.That(Convert.ToDouble(result.Rows![0]["__score"]), Is.EqualTo(1d).Within(1e-5));

        var stored = await coll.GetAsync("c:probe");
        Assert.That(stored, Is.Not.Null);
        Assert.That(stored!.Embedding!.Value.Span.ToArray(), Is.EqualTo(expected[0].Vector.Span.ToArray()));
        Assert.That(Norm(stored.Embedding.Value), Is.EqualTo(1f).Within(1e-5));
    }

    static float[] NonUnitVector()
    {
        var raw = new float[TestConstants.EmbeddingDimension];
        raw[0] = 3f;
        raw[1] = 4f;
        return raw;
    }

    static float Norm(ReadOnlyMemory<float> vector) => TensorPrimitives.Norm(vector.Span);

    static async Task<(string Dir, FileIndexResult Result)> indexTextAsync(
        IEmbeddingGenerator<string, Embedding<float>> generator)
    {
        var dir = Path.Combine(Path.GetTempPath(), "CodeMemoryNormalizeTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var filePath = Path.Combine(dir, "probe.txt");
        await File.WriteAllTextAsync(filePath, "probe text");

        var storage = new StorageService(dir, NullLogger<StorageService>.Instance, new InMemoryVectorStore());
        var engine = new IndexingEngine(
            NullLogger<IndexingEngine>.Instance,
            new FileCrawler(NullLogger<FileCrawler>.Instance),
            new RoslynCSharpParser(NullLogger<RoslynCSharpParser>.Instance),
            new TreeSitterParser(NullLogger<TreeSitterParser>.Instance),
            new RoslynSymbolExtractor(NullLogger<RoslynSymbolExtractor>.Instance),
            new RoslynRelationshipExtractor(NullLogger<RoslynRelationshipExtractor>.Instance),
            new TreeSitterSymbolExtractor(NullLogger<TreeSitterSymbolExtractor>.Instance),
            new TreeSitterRelationshipExtractor(NullLogger<TreeSitterRelationshipExtractor>.Instance),
            new SemanticChunker(NullLogger<SemanticChunker>.Instance),
            storage,
            new ProjectFileDetector(NullLogger<ProjectFileDetector>.Instance),
            generator);

        var result = await engine.ProcessFileAsync(filePath, CancellationToken.None);
        return (dir, result);
    }

    sealed class FixedGenerator(float[] vector) : IEmbeddingGenerator<string, Embedding<float>>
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
