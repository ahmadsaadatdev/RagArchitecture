namespace RagArchitecture.Core.Models;

/// <summary>
/// A document stored in the tenant knowledge base before chunking/indexing.
/// </summary>
public sealed record KnowledgeDocument(
    string Id,
    string TenantId,
    string Title,
    string Content,
    string Source,
    DateTimeOffset UpdatedAt);
