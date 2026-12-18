using System.Numerics;
using Microsoft.Extensions.AI;

namespace RagArchitecture.Ai.Fake;

/// <summary>
/// Offline, deterministic embedding generator based on feature hashing.
/// Allows the whole solution (and its tests) to run without an external LLM provider.
/// </summary>
public sealed class FakeEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly int _defaultDimensions;

    public FakeEmbeddingGenerator(int defaultDimensions = 384)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(defaultDimensions, 8);
        _defaultDimensions = defaultDimensions;
    }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        var dimensions = options?.Dimensions ?? _defaultDimensions;
        ArgumentOutOfRangeException.ThrowIfLessThan(dimensions, 8);

        var embeddings = new List<Embedding<float>>();
        foreach (var value in values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            embeddings.Add(new Embedding<float>(Embed(value, dimensions)));
        }

        return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(embeddings));
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    public void Dispose()
    {
    }

    internal static float[] Embed(string? text, int dimensions)
    {
        var vector = new float[dimensions];
        var tokens = TextAnalysis.Tokenize(text);

        foreach (var token in tokens)
        {
            AddHashedFeature(vector, token, 1.0f);

            // Character trigrams add fuzzy matching for morphological variants.
            if (token.Length >= 5)
            {
                for (var i = 0; i <= token.Length - 3; i++)
                {
                    AddHashedFeature(vector, string.Concat("tri:".AsSpan(), token.AsSpan(i, 3)), 0.25f);
                }
            }
        }

        // L2 normalize so cosine similarity == dot product.
        var normSquared = 0f;
        for (var i = 0; i < vector.Length; i++)
        {
            normSquared += vector[i] * vector[i];
        }

        if (normSquared <= float.Epsilon)
        {
            vector[0] = 1f;
            return vector;
        }

        var inverseNorm = 1f / MathF.Sqrt(normSquared);
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] *= inverseNorm;
        }

        return vector;
    }

    private static void AddHashedFeature(float[] vector, string feature, float weight)
    {
        var hash = StableHash(feature);
        var index = (int)(hash % (uint)vector.Length);
        var sign = (hash & 0x80000000) == 0 ? 1f : -1f;
        vector[index] += sign * weight;
    }

    internal static float CosineSimilarity(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        var length = Math.Min(left.Length, right.Length);
        var dot = 0f;
        var leftNorm = 0f;
        var rightNorm = 0f;
        for (var i = 0; i < length; i++)
        {
            dot += left[i] * right[i];
            leftNorm += left[i] * left[i];
            rightNorm += right[i] * right[i];
        }

        if (leftNorm <= float.Epsilon || rightNorm <= float.Epsilon)
        {
            return 0f;
        }

        return dot / (MathF.Sqrt(leftNorm) * MathF.Sqrt(rightNorm));
    }

    private static uint StableHash(string value)
    {
        // FNV-1a 32-bit: deterministic across processes (unlike string.GetHashCode).
        const uint offset = 2166136261;
        const uint prime = 16777619;
        var hash = offset;
        foreach (var c in value)
        {
            hash ^= c;
            hash *= prime;
        }

        return hash;
    }
}
