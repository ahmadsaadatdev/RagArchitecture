using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RagArchitecture.ClassicRag.Options;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;

namespace RagArchitecture.ClassicRag.Pipelines;

/// <summary>
/// Classic RAG pipeline:
/// IEmbeddingGenerator → IChatClient (query embedding) → VectorData/Qdrant search
/// (tenant-filtered) → numbered context prompt → IChatClient → grounded answer with citations.
/// </summary>
public sealed class ClassicRagPipeline : IRagPipeline
{
    private const string SystemInstructions = """
        You are an enterprise knowledge assistant. Answer the user's question using ONLY the provided context.
        If the provided context does not contain the answer, say that you do not have enough information.
        Cite the context blocks you used with their bracketed number, for example [1].
        Be concise, factual and never invent details.
        """;

    private readonly IKnowledgeSearch _knowledgeSearch;
    private readonly IChatClient _chatClient;
    private readonly ITenantContext _tenantContext;
    private readonly ClassicRagOptions _options;
    private readonly ILogger<ClassicRagPipeline> _logger;

    public ClassicRagPipeline(
        IKnowledgeSearch knowledgeSearch,
        IChatClient chatClient,
        ITenantContext tenantContext,
        IOptions<ClassicRagOptions> options,
        ILogger<ClassicRagPipeline> logger)
    {
        _knowledgeSearch = knowledgeSearch;
        _chatClient = chatClient;
        _tenantContext = tenantContext;
        _options = options.Value;
        _logger = logger;
    }

    public RagArchitectureKind Architecture => RagArchitectureKind.Classic;

    public async Task<RagAnswer> AskAsync(RagQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Question);

        var tenantId = _tenantContext.TenantId;
        var topK = query.TopK is > 0 ? query.TopK.Value : _options.DefaultTopK;

        var steps = new List<string>
        {
            $"Tenant '{tenantId}' resolved server-side (never from the request body).",
            $"Embedding the question with {typeof(IEmbeddingGenerator<,>).Name}.",
        };

        // Step 1: embed the query and retrieve the tenant's most relevant chunks.
        var chunks = await _knowledgeSearch.SearchAsync(query.Question, topK, cancellationToken).ConfigureAwait(false);
        steps.Add(chunks.Count == 0
            ? "Vector search returned no chunks for this tenant."
            : $"Vector search returned {chunks.Count} chunks (topK={topK}) filtered by TenantId.");

        if (chunks.Count == 0)
        {
            return new RagAnswer
            {
                Answer = "I don't have enough information in the indexed documents to answer that question.",
                Architecture = RagArchitectureKind.Classic,
                Steps = steps,
                Evidence = [],
                Confidence = 0.1
            };
        }

        // Step 2: build the grounded prompt with numbered context blocks.
        var context = BuildContext(chunks);
        var userPrompt = $"Answer the question using only the provided context.\n\n{context}\nQuestion: {query.Question}";

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, SystemInstructions),
            new(ChatRole.User, userPrompt)
        };

        var chatOptions = new ChatOptions { Temperature = 0.1f };
        var response = await _chatClient.GetResponseAsync(messages, chatOptions, cancellationToken).ConfigureAwait(false);
        steps.Add($"Generated a grounded answer with {nameof(IChatClient)}.");

        var citations = chunks
            .Select((chunk, index) => new Citation(
                SourceId: chunk.DocumentId,
                Title: chunk.Title,
                Snippet: Truncate(chunk.Content, _options.CitationSnippetLength),
                Score: chunk.Score,
                Kind: "document")
            {
                // Number matches the [n] marker used in the prompt so readers can map answer → source.
                Index = index + 1
            })
            .ToList();

        var topScore = chunks.Max(c => c.Score ?? 0d);
        var confidence = Math.Clamp(topScore, 0d, 1d);

        _logger.LogInformation(
            "Classic RAG answered for tenant {TenantId} using {ChunkCount} chunks (topScore={TopScore:F3}).",
            tenantId,
            chunks.Count,
            topScore);

        return new RagAnswer
        {
            Answer = response.Text,
            Architecture = RagArchitectureKind.Classic,
            Citations = citations,
            Steps = steps,
            Evidence = chunks.Select(c => $"{c.Title}: {c.Content}").ToList(),
            Confidence = confidence
        };
    }

    private static string BuildContext(IReadOnlyList<RetrievedChunk> chunks)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            builder
                .Append('[').Append(i + 1).Append("] (Title: ").Append(chunk.Title).Append(')')
                .Append('\n')
                .Append(chunk.Content)
                .Append("\n\n");
        }

        return builder.ToString().TrimEnd();
    }

    private static string Truncate(string value, int maxLength) =>
        string.IsNullOrEmpty(value) || value.Length <= maxLength ? value : value[..maxLength].TrimEnd() + "…";
}
