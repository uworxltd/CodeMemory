using CodeMemory.Mcp.Embeddings;
using CodeMemory.Mcp.Extensions;
using CodeMemory.Mcp.Storage;
using CodeMemory.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.VectorData;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;

namespace CodeMemory.Tests.Storage;

public sealed class InMemoryVectorStoreLayoutTests
{
    [Test]
    public async Task UpsertAsync_ManyChunkEmbeddings_OwnsOneBuffer()
    {
        var store = new InMemoryVectorStore();
        var collection = store.GetCollection<string, ChunkRecord>("chunks", VectorSchema.CreateChunkDefinition(4));
        for (var i = 0; i < 20; i++)
        {
            await collection.UpsertAsync(new ChunkRecord
            {
                Id = "c" + i,
                FilePath = "src/Same.cs",
                Language = "C#",
                Content = "body " + i,
                Embedding = new float[] { 1f, i, 0f, 0f }
            });
        }

        var buffer = store.EmbeddingBuffer("chunks");
        Assert.That(buffer, Is.Not.Null);
        Assert.That(store.EmbeddingBuffer("chunks"), Is.SameAs(buffer));
        Assert.That(store.EmbeddingDimension("chunks"), Is.EqualTo(4));
        Assert.That(store.LiveEmbeddingSlots("chunks"), Is.EqualTo(20));
        Assert.That(buffer.Length, Is.GreaterThanOrEqualTo(20 * 4));
        Assert.That(buffer.Length % 4, Is.EqualTo(0));
    }

    [Test]
    public async Task GetAsync_FloatStore_RoundTripsBitsAndText()
    {
        var store = new InMemoryVectorStore();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        var written = new float[] { 0.1f, -2f, 3.5f, 0f };
        var owned = written.ToArray();
        var chunk = new ChunkRecord
        {
            Id = "a",
            Content = "héllo 日本語",
            FilePath = "src/A.cs",
            SymbolId = null,
            Embedding = owned
        };

        await collection.UpsertAsync(chunk);
        chunk.Content = "changed";
        owned[0] = 99f;

        var got = await collection.GetAsync("a");
        Assert.That(got, Is.Not.Null);
        Assert.That(got!.Content, Is.EqualTo("héllo 日本語"));
        Assert.That(got.Embedding.HasValue, Is.True);
        Assert.That(got.Embedding!.Value.ToArray(), Is.EqualTo(written));
        Assert.That(store.EmbeddingDimension("chunks"), Is.EqualTo(written.Length));
        Assert.That(store.LiveEmbeddingSlots("chunks"), Is.EqualTo(1));
    }

    [Test]
    public async Task SearchAsync_FloatStore_MatchesTensorPrimitives()
    {
        var store = new InMemoryVectorStore();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        var near = new float[] { 1f, 0f, 0f };
        var far = new float[] { 0f, 1f, 0f };
        var query = new float[] { 0.9f, 0.1f, 0f };
        await collection.UpsertAsync(new ChunkRecord { Id = "near", Content = "near", Embedding = near });
        await collection.UpsertAsync(new ChunkRecord { Id = "far", Content = "far", Embedding = far });

        var results = new List<(string Id, double? Score)>();
        await foreach (var hit in collection.SearchAsync(new ReadOnlyMemory<float>(query), 2))
            results.Add((hit.Record.Id, hit.Score));

        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Id, Is.EqualTo("near"));
        var expected = (double)TensorPrimitives.CosineSimilarity(query, near);
        Assert.That(results[0].Score, Is.EqualTo(expected));
    }

    [Test]
    public async Task GetAsync_BFloat16Store_DropsLow16BitsNotBclCast()
    {
        var store = new InMemoryVectorStore<BFloat16>();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        var original = new float[]
        {
            0.1f,
            -2f,
            BitConverter.UInt32BitsToSingle(0x007F0001),
            BitConverter.UInt32BitsToSingle(0x3F818000)
        };
        await collection.UpsertAsync(new ChunkRecord { Id = "a", Content = "x", Embedding = original });

        var got = await collection.GetAsync("a");
        Assert.That(got, Is.Not.Null);
        var actual = got!.Embedding!.Value.ToArray();
        var midpoint = original[3];
        Assert.That(Truncated(midpoint), Is.Not.EqualTo((float)(BFloat16)midpoint));
        Assert.That(actual, Is.EqualTo(Widened(original)));
        Assert.That(actual[3], Is.EqualTo(Truncated(midpoint)));
        Assert.That(actual[3], Is.Not.EqualTo((float)(BFloat16)midpoint));
        Assert.That(actual, Is.Not.EqualTo(original));
    }

    [Test]
    public async Task GetAsync_BFloat16Store_MagnitudeAbove65504_StaysFiniteUnlikeHalf()
    {
        var store = new InMemoryVectorStore<BFloat16>();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        var original = new float[] { 100_000f, -70_000f, 1f };
        await collection.UpsertAsync(new ChunkRecord { Id = "a", Content = "x", Embedding = original });

        var got = await collection.GetAsync("a");
        Assert.That(got, Is.Not.Null);
        var actual = got!.Embedding!.Value.Span;
        Assert.That(float.IsFinite(actual[0]), Is.True);
        Assert.That(float.IsFinite(actual[1]), Is.True);
        Assert.That(actual[0], Is.EqualTo(Truncated(original[0])));
        Assert.That(actual[1], Is.EqualTo(Truncated(original[1])));
        Assert.That(float.IsFinite((float)(Half)original[0]), Is.False);
    }

    [Test]
    public async Task SearchAsync_BFloat16Store_MatchesWidenedCosineNotOriginal()
    {
        var store = new InMemoryVectorStore<BFloat16>();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        var near = new float[] { 0.1f, 3f, 0.25f };
        var far = new float[] { -4f, 0.5f, 2f };
        var query = new float[] { 0.1f, 1f, 0f };
        await collection.UpsertAsync(new ChunkRecord { Id = "near", Content = "near", Embedding = near });
        await collection.UpsertAsync(new ChunkRecord { Id = "far", Content = "far", Embedding = far });

        var results = new List<(string Id, double? Score)>();
        await foreach (var hit in collection.SearchAsync(new ReadOnlyMemory<float>(query), 2))
            results.Add((hit.Record.Id, hit.Score));

        var widenedNear = Widened(near);
        var expected = (double)TensorPrimitives.CosineSimilarity(query, widenedNear);
        var exact = (double)TensorPrimitives.CosineSimilarity(query, near);
        Assert.That(widenedNear, Is.Not.EqualTo(near));
        Assert.That(expected, Is.Not.EqualTo(exact));
        Assert.That(results, Has.Count.EqualTo(2));
        Assert.That(results[0].Id, Is.EqualTo("near"));
        Assert.That(results[0].Score, Is.EqualTo(expected));
    }

    [Test]
    public async Task SearchAsync_ZeroVector_OmitsNanAndKeepsOtherRow()
    {
        var query = new float[] { 1f, 0f, 0f };
        await AssertOmitsZero(new InMemoryVectorStore(), query);
        await AssertOmitsZero(new InMemoryVectorStore<BFloat16>(), query);
    }

    static async Task AssertOmitsZero<T>(InMemoryVectorStore<T> store, float[] query)
        where T : struct, IBinaryFloatingPointIeee754<T>
    {
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        await collection.UpsertAsync(new ChunkRecord { Id = "zero", Content = "z", Embedding = new float[] { 0f, 0f, 0f } });
        await collection.UpsertAsync(new ChunkRecord { Id = "near", Content = "n", Embedding = new float[] { 1f, 0f, 0f } });

        var results = new List<string>();
        await foreach (var hit in collection.SearchAsync(new ReadOnlyMemory<float>(query), 2))
            results.Add(hit.Record.Id);

        Assert.That(results, Is.EqualTo(new[] { "near" }));
    }

    [Test]
    public async Task SearchAsync_BFloat16Store_WideDimension_MatchesWidenedCosine()
    {
        const int dim = 1537;
        var store = new InMemoryVectorStore<BFloat16>();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        var stored = new float[dim];
        var query = new float[dim];
        stored[0] = 0.1f;
        stored[dim - 1] = 2f;
        query[0] = 0.1f;
        query[1] = 1f;
        await collection.UpsertAsync(new ChunkRecord { Id = "a", Content = "a", Embedding = stored });

        var results = new List<(string Id, double? Score)>();
        await foreach (var hit in collection.SearchAsync(new ReadOnlyMemory<float>(query), 1))
            results.Add((hit.Record.Id, hit.Score));

        var expected = (double)TensorPrimitives.CosineSimilarity(query, Widened(stored));
        Assert.That(results, Has.Count.EqualTo(1));
        Assert.That(results[0].Score, Is.EqualTo(expected));
    }

    [Test]
    public void AddCodeMemoryInMemoryStorage_Default_RegistersFloatStore()
    {
        var services = new ServiceCollection();
        services.AddCodeMemoryInMemoryStorage(Path.GetTempPath());
        using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<VectorStore>();

        Assert.That(store, Is.TypeOf<InMemoryVectorStore>());
    }

    [Test]
    public async Task UpsertAsync_BFloat16Store_StoresTwoBytesPerDimension()
    {
        const int count = 8;
        const int dim = 4;
        var narrow = new InMemoryVectorStore<BFloat16>();
        var wide = new InMemoryVectorStore();
        var narrowCollection = narrow.GetCollection<string, ChunkRecord>("chunks", VectorSchema.CreateChunkDefinition(dim));
        var wideCollection = wide.GetCollection<string, ChunkRecord>("chunks", VectorSchema.CreateChunkDefinition(dim));
        for (var i = 0; i < count; i++)
        {
            var embedding = new float[] { i, 1f, 0f, 0.5f };
            await narrowCollection.UpsertAsync(new ChunkRecord { Id = "c" + i, Content = "c", Embedding = embedding });
            await wideCollection.UpsertAsync(new ChunkRecord { Id = "c" + i, Content = "c", Embedding = embedding });
        }

        var narrowBuffer = narrow.EmbeddingBuffer("chunks");
        var wideBuffer = wide.EmbeddingBuffer("chunks");
        Assert.That(Unsafe.SizeOf<BFloat16>(), Is.EqualTo(2));
        Assert.That(narrowBuffer.Length, Is.EqualTo(wideBuffer.Length));
        Assert.That(narrowBuffer.Length * Unsafe.SizeOf<BFloat16>() * 2, Is.EqualTo(wideBuffer.Length * Unsafe.SizeOf<float>()));
    }

    [Test]
    public async Task SearchAsync_NgramEmbeddings_BFloat16TopKMatchesFloatBaseline()
    {
        var documents = new[]
        {
            "authentication service login password",
            "database connection pool timeout",
            "vector cosine similarity search",
            "file watcher indexing symbols",
            "http client retry policy",
            "json serializer camel case",
            "git commit history blame",
            "memory buffer float widening"
        };
        var queries = new[]
        {
            "authentication login",
            "database timeout",
            "cosine similarity",
            "file indexing",
            "unrelated zebra quilt"
        };

        var generator = new NgramEmbeddingGenerator();
        var floatStore = new InMemoryVectorStore();
        var narrowStore = new InMemoryVectorStore<BFloat16>();
        var floatChunks = floatStore.GetCollection<string, ChunkRecord>("chunks");
        var narrowChunks = narrowStore.GetCollection<string, ChunkRecord>("chunks");
        for (var i = 0; i < documents.Length; i++)
        {
            var embedding = (await generator.GenerateAsync([documents[i]])).Single().Vector;
            var id = "d" + i;
            await floatChunks.UpsertAsync(new ChunkRecord { Id = id, Content = documents[i], Embedding = embedding });
            await narrowChunks.UpsertAsync(new ChunkRecord { Id = id, Content = documents[i], Embedding = embedding });
        }

        foreach (var query in queries)
        {
            var vector = (await generator.GenerateAsync([query])).Single().Vector;
            var floatIds = await Ids(floatChunks, vector, documents.Length);
            var narrowIds = await Ids(narrowChunks, vector, documents.Length);
            Assert.That(narrowIds, Is.EqualTo(floatIds), $"query reordered: {query}");
        }
    }

    static async Task<List<string>> Ids(
        VectorStoreCollection<string, ChunkRecord> collection,
        ReadOnlyMemory<float> query,
        int top)
    {
        var ids = new List<string>();
        await foreach (var hit in collection.SearchAsync(query, top))
            ids.Add(hit.Record.Id);
        return ids;
    }

    static float Truncated(float value)
    {
        var bits = (ushort)(BitConverter.SingleToUInt32Bits(value) >> 16);
        return BitConverter.UInt32BitsToSingle((uint)bits << 16);
    }

    static float[] Widened(float[] original)
    {
        var widened = new float[original.Length];
        for (var i = 0; i < original.Length; i++)
            widened[i] = Truncated(original[i]);
        return widened;
    }

    [Test]
    public async Task UpsertAsync_RepeatedFilePath_PoolsOneUtf8Value()
    {
        var store = new InMemoryVectorStore();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        for (var i = 0; i < 12; i++)
        {
            await collection.UpsertAsync(new ChunkRecord
            {
                Id = i.ToString(),
                FilePath = "src/Same.cs",
                Language = "C#",
                Content = "row " + i + " 日本語",
                Embedding = new float[] { 1f, 0f }
            });
        }

        Assert.That(store.DistinctPooledStrings("chunks", "FilePath"), Is.EqualTo(1));
        Assert.That(store.DistinctPooledStrings("chunks", "Language"), Is.EqualTo(1));
        var got = await collection.GetAsync("3");
        Assert.That(got!.Content, Is.EqualTo("row 3 日本語"));
        Assert.That(got.FilePath, Is.EqualTo("src/Same.cs"));
    }

    [Test]
    public async Task UpsertAsync_AfterPublishedSearch_CopiesBuffer()
    {
        var store = new InMemoryVectorStore();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        var original = new float[] { 1f, 0f, 0f };
        await collection.UpsertAsync(new ChunkRecord { Id = "a", Content = "a", Embedding = original });
        var published = store.EmbeddingBuffer("chunks");

        var hits = new List<(string Id, double? Score)>();
        await foreach (var hit in collection.SearchAsync(new ReadOnlyMemory<float>(original), 1))
            hits.Add((hit.Record.Id, hit.Score));

        await collection.UpsertAsync(new ChunkRecord { Id = "a", Content = "a", Embedding = new float[] { 0f, 1f, 0f } });
        var copied = store.EmbeddingBuffer("chunks");
        Assert.That(copied, Is.Not.SameAs(published));

        await collection.UpsertAsync(new ChunkRecord { Id = "a", Content = "a", Embedding = new float[] { 0f, 0f, 1f } });
        Assert.That(store.EmbeddingBuffer("chunks"), Is.SameAs(copied));

        var expected = (double)TensorPrimitives.CosineSimilarity(original, original);
        Assert.That(hits[0].Score, Is.EqualTo(expected));
    }

    [Test]
    public async Task UpsertAsync_MismatchedDimension_Throws()
    {
        var store = new InMemoryVectorStore();
        var collection = store.GetCollection<string, ChunkRecord>("chunks", VectorSchema.CreateChunkDefinition(4));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await collection.UpsertAsync(new ChunkRecord
            {
                Id = "a",
                Embedding = new float[] { 1f, 2f }
            }));
    }
}
