using Microsoft.Extensions.AI;
using System.Numerics.Tensors;

namespace CodeMemory.Mcp.Embeddings;

/// <summary>
/// Host-owned L2 normalization. Indexing, semantic search, and SQL consume this
/// generator and do not normalize again.
/// </summary>
internal sealed class NormalizingEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    // A second pass on an already-unit vector must not drift the stored bytes.
    const float unitEpsilon = 1e-5f;

    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var generated = await base.GenerateAsync(values, options, cancellationToken).ConfigureAwait(false);
        var normalized = new GeneratedEmbeddings<Embedding<float>>();
        foreach (var embedding in generated)
            normalized.Add(new Embedding<float>(normalize(embedding.Vector)));
        return normalized;
    }

    static ReadOnlyMemory<float> normalize(ReadOnlyMemory<float> vector)
    {
        if (vector.Length == 0)
            return vector;

        var norm = TensorPrimitives.Norm(vector.Span);
        if (norm == 0 || MathF.Abs(norm - 1f) <= unitEpsilon)
            return vector;

        var unit = new float[vector.Length];
        TensorPrimitives.Divide(vector.Span, norm, unit);
        return unit;
    }
}
