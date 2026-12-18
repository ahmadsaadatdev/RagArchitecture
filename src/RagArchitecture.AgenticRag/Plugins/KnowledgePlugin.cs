using System.ComponentModel;
using Microsoft.SemanticKernel;
using RagArchitecture.Core.Contracts;

namespace RagArchitecture.AgenticRag.Plugins;

/// <summary>
/// Semantic Kernel plugin exposing the tenant-scoped vector search as an AI function.
/// The plugin has no tenant parameter: tenancy comes from the injected server-side ITenantContext.
/// </summary>
public sealed class KnowledgePlugin
{
    private readonly IKnowledgeSearch _knowledgeSearch;

    public KnowledgePlugin(IKnowledgeSearch knowledgeSearch)
    {
        _knowledgeSearch = knowledgeSearch;
    }

    [KernelFunction("search_documents")]
    [Description("Semantic search over the current tenant's indexed knowledge documents (policies, runbooks, platform documentation).")]
    public async Task<string> SearchDocumentsAsync(
        [Description("The natural-language question or topic to search for in the knowledge base.")] string query,
        [Description("How many chunks to return (1-10).")] int topK = 3,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return "No search query was provided.";
        }

        var chunks = await _knowledgeSearch
            .SearchAsync(query, Math.Clamp(topK, 1, 10), cancellationToken)
            .ConfigureAwait(false);

        if (chunks.Count == 0)
        {
            return "The knowledge base has no matching documents for the current tenant.";
        }

        return string.Join(
            "\n",
            chunks.Select((chunk, index) =>
                $"[{index + 1}] {chunk.Title}: {chunk.Content} (score: {chunk.Score:F2})"));
    }
}
