using CodeMemory.Mcp.Embeddings;

namespace CodeMemory.Tests.Embeddings;

public sealed class NgramEmbeddingGeneratorTests
{
    [Test]
    public async Task GenerateAsync_SameInput_IsDeterministicAnd1536()
    {
        var generator = new NgramEmbeddingGenerator();

        var first = await generator.GenerateAsync(["StorageService"]);
        var second = await generator.GenerateAsync(["StorageService"]);

        Assert.That(first[0].Vector.Length, Is.EqualTo(1536));
        Assert.That(second[0].Vector.Span.ToArray(), Is.EqualTo(first[0].Vector.Span.ToArray()));
    }

    [Test]
    public async Task GenerateAsync_ShorterThanTwoCharacters_IsZeroVector()
    {
        var generator = new NgramEmbeddingGenerator();

        var result = await generator.GenerateAsync(["a"]);

        Assert.That(result[0].Vector.Length, Is.EqualTo(1536));
        Assert.That(result[0].Vector.Span.ToArray(), Is.EqualTo(new float[1536]));
    }
}
