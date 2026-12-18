using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;
using RagArchitecture.GraphRag.Models;
using RagArchitecture.GraphRag.Stores;

namespace RagArchitecture.GraphRag.Pipelines;

/// <summary>
/// Graph RAG pipeline:
/// question → keywords → Cypher/graph traversal (tenant-filtered) → graph facts prompt
/// → IChatClient → connected answer with triple citations.
/// </summary>
public sealed class GraphRagPipeline : IRagPipeline
{
    private const string SystemInstructions = """
        You are an enterprise knowledge-graph assistant. Answer the question using ONLY the connected graph facts below.
        Explain relationships between entities clearly and never invent connections that are not present in the facts.
        If the facts do not contain the answer, say that you do not have enough connected information.
        """;

    private readonly IGraphStore _graphStore;
    private readonly IChatClient _chatClient;
    private readonly ITenantContext _tenantContext;
    private readonly GraphRagOptions _options;
    private readonly ILogger<GraphRagPipeline> _logger;

    public GraphRagPipeline(
        IGraphStore graphStore,
        IChatClient chatClient,
        ITenantContext tenantContext,
        IOptions<GraphRagOptions> options,
        ILogger<GraphRagPipeline> logger)
    {
        _graphStore = graphStore;
        _chatClient = chatClient;
        _tenantContext = tenantContext;
        _options = options.Value;
        _logger = logger;
    }

    public RagArchitectureKind Architecture => RagArchitectureKind.Graph;

    public async Task<RagAnswer> AskAsync(RagQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Question);

        var tenantId = _tenantContext.TenantId;
        var maxFacts = query.TopK is > 0 ? query.TopK.Value : _options.DefaultMaxFacts;
        var keywords = GraphKeywordExtractor.Extract(query.Question);

        var steps = new List<string>
        {
            $"Tenant '{tenantId}' resolved server-side (never from the request body).",
            $"Extracted graph keywords: {(keywords.Count == 0 ? "(none)" : string.Join(", ", keywords))}.",
        };

        var facts = await _graphStore
            .SearchFactsAsync(tenantId, keywords, maxFacts, cancellationToken)
            .ConfigureAwait(false);

        steps.Add(facts.Count == 0
            ? $"Graph traversal returned no facts for tenant '{tenantId}' (backend={_graphStore.Backend})."
            : $"Graph traversal returned {facts.Count} connected facts (maxFacts={maxFacts}, backend={_graphStore.Backend}, tenant-filtered).");

        if (facts.Count == 0)
        {
            return new RagAnswer
            {
                Answer = "I don't have enough connected information in the knowledge graph to answer that question.",
                Architecture = RagArchitectureKind.Graph,
                Steps = steps,
                Evidence = [],
                Confidence = 0.1
            };
        }

        var factsBlock = BuildFactsBlock(facts);
        var userPrompt = $"Graph facts (triples extracted from tenant documents):\n{factsBlock}\n\nQuestion: {query.Question}";

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, SystemInstructions),
            new(ChatRole.User, userPrompt)
        };

        var response = await _chatClient
            .GetResponseAsync(messages, new ChatOptions { Temperature = 0.1f }, cancellationToken)
            .ConfigureAwait(false);
        steps.Add($"Generated a connected answer with {nameof(IChatClient)}.");

        var citations = facts
            .Select(f => new Citation(
                SourceId: f.DocumentId ?? "knowledge-graph",
                Title: $"{f.Subject} — {f.Object}",
                Snippet: string.IsNullOrWhiteSpace(f.Evidence)
                    ? $"({f.Subject})-[:{f.Predicate}]->({f.Object})"
                    : f.Evidence,
                Score: null,
                Kind: "graph"))
            .ToList();

        var evidence = facts
            .Select(f => $"({f.Subject})-[:{f.Predicate}]->({f.Object}) {f.Evidence}".Trim())
            .ToList();

        _logger.LogInformation(
            "Graph RAG answered for tenant {TenantId} using {FactCount} facts (backend={Backend}).",
            tenantId,
            facts.Count,
            _graphStore.Backend);

        return new RagAnswer
        {
            Answer = response.Text,
            Architecture = RagArchitectureKind.Graph,
            Citations = citations,
            Steps = steps,
            Evidence = evidence,
            Confidence = Math.Clamp(0.5 + 0.08 * facts.Count, 0d, 0.95)
        };
    }

    private static string BuildFactsBlock(IReadOnlyList<GraphFact> facts)
    {
        var builder = new StringBuilder();
        foreach (var fact in facts)
        {
            builder
                .Append("- (").Append(fact.Subject).Append(")-[")
                .Append(fact.Predicate).Append("]->(")
                .Append(fact.Object).Append(')');
            if (!string.IsNullOrWhiteSpace(fact.DocumentId))
            {
                builder.Append(" [source: ").Append(fact.DocumentId).Append(']');
            }

            builder.Append('\n');
        }

        return builder.ToString().TrimEnd();
    }
}
