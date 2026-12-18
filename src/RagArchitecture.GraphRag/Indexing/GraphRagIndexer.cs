using Microsoft.Extensions.Logging;
using RagArchitecture.Core.Models;
using RagArchitecture.GraphRag.Extraction;
using RagArchitecture.GraphRag.Stores;

namespace RagArchitecture.GraphRag.Indexing;

/// <summary>Indexes knowledge documents into the tenant's knowledge graph.</summary>
public interface IGraphIndexer
{
    Task IndexAsync(
        string tenantId,
        IReadOnlyList<KnowledgeDocument> documents,
        bool replaceExisting = true,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Graph RAG indexing pipeline: Structured Output (Semantic Kernel + JSON schema)
/// → entity/triple extraction → Neo4j (or in-memory graph store).
/// </summary>
public sealed class GraphRagIndexer : IGraphIndexer
{
    private readonly GraphEntityExtractor _extractor;
    private readonly IGraphStore _graphStore;
    private readonly ILogger<GraphRagIndexer> _logger;

    public GraphRagIndexer(
        GraphEntityExtractor extractor,
        IGraphStore graphStore,
        ILogger<GraphRagIndexer> logger)
    {
        _extractor = extractor;
        _graphStore = graphStore;
        _logger = logger;
    }

    public async Task IndexAsync(
        string tenantId,
        IReadOnlyList<KnowledgeDocument> documents,
        bool replaceExisting = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(documents);

        await _graphStore.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        if (replaceExisting)
        {
            await _graphStore.DeleteTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
        }

        var totalTriples = 0;
        foreach (var document in documents)
        {
            if (!string.Equals(document.TenantId, tenantId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Document '{document.Id}' belongs to tenant '{document.TenantId}' and cannot be indexed for tenant '{tenantId}'.");
            }

            var extraction = await _extractor.ExtractAsync(document, cancellationToken).ConfigureAwait(false);
            await _graphStore
                .UpsertExtractionAsync(tenantId, document.Id, extraction, cancellationToken)
                .ConfigureAwait(false);
            totalTriples += extraction.Triples.Count;
        }

        _logger.LogInformation(
            "Indexed {DocumentCount} documents into {TripleCount} graph triples for tenant {TenantId} using {Backend}.",
            documents.Count,
            totalTriples,
            tenantId,
            _graphStore.Backend);
    }
}
