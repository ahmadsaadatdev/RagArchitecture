using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;
using RagArchitecture.Core.Routing;

namespace RagArchitecture.Ai.Routing;

/// <summary>Structured-output DTO returned by the LLM router.</summary>
public sealed class RouterDecisionDto
{
    public string Route { get; set; } = "classic";

    public double Confidence { get; set; }

    public string Reasoning { get; set; } = string.Empty;
}

/// <summary>
/// LLM-based router implementing the "Architecture Rule of Thumb":
/// Classic by default, Graph when entity relationships drive the answer,
/// Router + Agentic for complex multi-step workflows. Falls back to deterministic heuristics if the LLM fails.
/// </summary>
public sealed class RagRouter : IRagRouter
{
    private const string RouterInstructions = """
        You are the query router of an enterprise RAG system. Choose the best RAG architecture for the user's question:
        - "classic": direct factual or document questions answerable from the knowledge base (policies, documentation, definitions, single-source Q&A). This is the default starting point.
        - "graph": questions where entity relationships drive the answer (who uses what, dependencies, connections, impact, supply chain, which companies/regions are connected).
        - "agentic": complex, multi-step workflows that need live systems (orders, shipments, invoices, accounts), calculations, or combining vector search with SQL and REST APIs.

        Return a JSON object with: route ("classic" | "graph" | "agentic"), confidence (0..1), reasoning (one short sentence).
        """;

    private readonly IChatClient _chatClient;
    private readonly Dictionary<RagArchitectureKind, IRagPipeline> _pipelines;
    private readonly ILogger<RagRouter> _logger;

    public RagRouter(IChatClient chatClient, IEnumerable<IRagPipeline> pipelines, ILogger<RagRouter> logger)
    {
        _chatClient = chatClient;
        _pipelines = pipelines.ToDictionary(p => p.Architecture);
        _logger = logger;
    }

    public async Task<RagRouteInfo> RouteAsync(RagQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, RouterInstructions),
            new(ChatRole.User, $"Question: {query.Question}")
        };

        var options = new ChatOptions
        {
            Temperature = 0f,
            ResponseFormat = ChatResponseFormat.ForJsonSchema<RouterDecisionDto>(
                schemaName: "rag_route_decision",
                schemaDescription: "Routing decision for the RAG architecture.")
        };

        try
        {
            var response = await _chatClient.GetResponseAsync<RouterDecisionDto>(messages, options, cancellationToken: cancellationToken).ConfigureAwait(false);
            var decision = response.Result;
            if (TryParseRoute(decision.Route, out var architecture))
            {
                return new RagRouteInfo(
                    architecture,
                    Math.Clamp(decision.Confidence, 0d, 1d),
                    string.IsNullOrWhiteSpace(decision.Reasoning) ? "Selected by the LLM router." : decision.Reasoning,
                    "llm-router");
            }

            _logger.LogWarning("LLM router returned an unknown route '{Route}'; falling back to deterministic heuristics.", decision.Route);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            _logger.LogWarning(ex, "LLM router failed; falling back to deterministic routing heuristics.");
        }

        var fallback = RoutingHeuristics.Classify(query.Question);
        return fallback with { Strategy = "heuristic-fallback" };
    }

    public async Task<RagAnswer> AnswerAsync(RagQuery query, CancellationToken cancellationToken = default)
    {
        var decision = await RouteAsync(query, cancellationToken).ConfigureAwait(false);

        if (!_pipelines.TryGetValue(decision.Selected, out var pipeline))
        {
            // Rule of thumb: when the chosen architecture is unavailable, start with Classic RAG.
            if (!_pipelines.TryGetValue(RagArchitectureKind.Classic, out pipeline))
            {
                throw new InvalidOperationException($"No RAG pipeline is registered for {decision.Selected} and no Classic RAG fallback is available.");
            }

            decision = decision with
            {
                Selected = RagArchitectureKind.Classic,
                Reasoning = decision.Reasoning + " (Classic RAG fallback was used because the selected architecture is not registered.)"
            };
        }

        var answer = await pipeline.AskAsync(query, cancellationToken).ConfigureAwait(false);
        return answer with { Routing = decision };
    }

    private static bool TryParseRoute(string? route, out RagArchitectureKind architecture)
    {
        var value = route?.Trim().ToLowerInvariant() ?? string.Empty;
        if (value.Contains("graph", StringComparison.Ordinal))
        {
            architecture = RagArchitectureKind.Graph;
            return true;
        }

        if (value.Contains("agent", StringComparison.Ordinal))
        {
            architecture = RagArchitectureKind.Agentic;
            return true;
        }

        if (value.Contains("classic", StringComparison.Ordinal))
        {
            architecture = RagArchitectureKind.Classic;
            return true;
        }

        architecture = default;
        return false;
    }
}

public static class RoutingServiceCollectionExtensions
{
    public static IServiceCollection AddRagRouting(this IServiceCollection services)
    {
        services.AddScoped<IRagRouter, RagRouter>();
        return services;
    }
}
