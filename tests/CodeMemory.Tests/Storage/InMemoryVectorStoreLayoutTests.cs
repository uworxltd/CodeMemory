using CodeMemory.Mcp.Storage;
using CodeMemory.Storage;
using System.Numerics;
using System.Numerics.Tensors;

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
    public async Task GetAsync_BFloat16Store_ReadsFiniteFloat()
    {
        var store = new InMemoryVectorStore<BFloat16>();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        await collection.UpsertAsync(new ChunkRecord
        {
            Id = "a",
            Content = "x",
            Embedding = new float[] { 1f, -0.5f, 0.25f }
        });

        var got = await collection.GetAsync("a");
        Assert.That(got, Is.Not.Null);
        Assert.That(got!.Embedding.HasValue, Is.True);
        Assert.That(float.IsFinite(got.Embedding!.Value.Span[0]), Is.True);
        Assert.That(float.IsFinite(got.Embedding.Value.Span[1]), Is.True);
        Assert.That(float.IsFinite(got.Embedding.Value.Span[2]), Is.True);
    }

    [Test]
    public async Task SearchAsync_BFloat16Store_Throws()
    {
        var store = new InMemoryVectorStore<BFloat16>();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        await collection.UpsertAsync(new ChunkRecord
        {
            Id = "a",
            Content = "x",
            Embedding = new float[] { 1f, 0f, 0f }
        });

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
        {
            await foreach (var unused in collection.SearchAsync<ReadOnlyMemory<float>>(new float[] { 1f, 0f, 0f }, 1))
                _ = unused;
        });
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
