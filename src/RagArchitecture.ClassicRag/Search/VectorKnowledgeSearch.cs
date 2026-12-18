using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using RagArchitecture.ClassicRag.Storage;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;

namespace RagArchitecture.ClassicRag.Search;

/// <summary>
/// Embedding-based semantic search over a tenant's chunks. The tenant comes exclusively
/// from the server-resolved <see cref="ITenantContext"/>, never from the caller's query.
/// </summary>
public sealed class VectorKnowledgeSearch : IKnowledgeSearch
{
    private readonly IKnowledgeChunkStore _store;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly ITenantContext _tenantContext;
    private readonly ILogger<VectorKnowledgeSearch> _logger;

    public VectorKnowledgeSearch(
        IKnowledgeChunkStore store,
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        ITenantContext tenantContext,
        ILogger<VectorKnowledgeSearch> logger)
    {
        _store = store;
        _embeddingGenerator = embeddingGenerator;
        _tenantContext = tenantContext;
        _logger = logger;
    }

    public async Task<IReadOnlyList<RetrievedChunk>> SearchAsync(
        string question,
        int topK,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);

        var tenantId = _tenantContext.TenantId;

        var embeddings = await _embeddingGenerator
            .GenerateAsync([question], cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var queryEmbedding = embeddings[0].Vector;

        var results = await _store
            .SearchAsync(tenantId, queryEmbedding, topK, cancellationToken)
            .ConfigureAwait(false);

        _logger.LogDebug(
            "Vector search for tenant {TenantId} returned {Count} chunks (backend={Backend}).",
            tenantId,
            results.Count,
            _store.Backend);

        return results
            .Select(r => new RetrievedChunk(
                r.Record.Key.ToString(),
                r.Record.DocumentId,
                r.Record.Title,
                r.Record.Content,
                r.Score))
            .ToList();
    }
}
