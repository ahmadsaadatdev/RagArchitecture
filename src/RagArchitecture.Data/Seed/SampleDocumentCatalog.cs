using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;

namespace RagArchitecture.Data.Seed;

/// <summary>
/// Serves the demo documents per tenant.
/// </summary>
public sealed class SampleDocumentCatalog : IKnowledgeDocumentCatalog
{
    public Task<IReadOnlyList<KnowledgeDocument>> GetDocumentsAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        IReadOnlyList<KnowledgeDocument> documents = SampleData.Documents
            .Where(d => string.Equals(d.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return Task.FromResult(documents);
    }
}
