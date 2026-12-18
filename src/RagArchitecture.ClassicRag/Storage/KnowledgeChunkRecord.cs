using Microsoft.Extensions.VectorData;
using RagArchitecture.Ai.Options;

namespace RagArchitecture.ClassicRag.Storage;

/// <summary>
/// A chunk of a knowledge document stored through Microsoft.Extensions.VectorData abstractions.
/// It can live in Qdrant (production) or in the in-memory vector store (tests / offline dev).
/// </summary>
public sealed class KnowledgeChunkRecord
{
    [VectorStoreKey]
    public Guid Key { get; set; }

    [VectorStoreData(IsIndexed = true)]
    public string TenantId { get; set; } = string.Empty;

    [VectorStoreData]
    public string DocumentId { get; set; } = string.Empty;

    [VectorStoreData]
    public string Title { get; set; } = string.Empty;

    [VectorStoreData]
    public string Content { get; set; } = string.Empty;

    [VectorStoreData]
    public int ChunkIndex { get; set; }

    [VectorStoreData]
    public string Source { get; set; } = string.Empty;

    [VectorStoreVector(AiOptions.DefaultEmbeddingDimensions)]
    public ReadOnlyMemory<float> Embedding { get; set; }
}
