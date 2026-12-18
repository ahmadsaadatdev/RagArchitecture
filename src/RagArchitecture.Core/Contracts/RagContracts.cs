using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Models;

namespace RagArchitecture.Core.Contracts;

/// <summary>
/// A RAG architecture implementation (Classic, Graph or Agentic).
/// The tenant is resolved from <see cref="ITenantContext"/> inside the implementation, never from the query.
/// </summary>
public interface IRagPipeline
{
    RagArchitectureKind Architecture { get; }

    Task<RagAnswer> AskAsync(RagQuery query, CancellationToken cancellationToken = default);
}

/// <summary>
/// Picks the most appropriate architecture for a question and executes it.
/// </summary>
public interface IRagRouter
{
    Task<RagRouteInfo> RouteAsync(RagQuery query, CancellationToken cancellationToken = default);

    Task<RagAnswer> AnswerAsync(RagQuery query, CancellationToken cancellationToken = default);
}

/// <summary>
/// Indexes documents into a knowledge structure (vector store or knowledge graph).
/// </summary>
public interface IDocumentIndexer
{
    Task IndexAsync(
        string tenantId,
        IReadOnlyList<KnowledgeDocument> documents,
        bool replaceExisting = true,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Provides the source documents of a tenant.
/// </summary>
public interface IKnowledgeDocumentCatalog
{
    Task<IReadOnlyList<KnowledgeDocument>> GetDocumentsAsync(string tenantId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Tenant-scoped vector search used by Classic RAG and by the Agentic vector plugin.
/// </summary>
public interface IKnowledgeSearch
{
    Task<IReadOnlyList<RetrievedChunk>> SearchAsync(string question, int topK, CancellationToken cancellationToken = default);
}
