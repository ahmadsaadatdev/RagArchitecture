using System.Text.RegularExpressions;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Models;

namespace RagArchitecture.Core.Routing;

/// <summary>
/// Deterministic routing rules derived from the "Architecture Rule of Thumb":
/// start with Classic RAG; add Graph RAG when entity relationships drive the answer;
/// use Agentic RAG (and its router) for complex, multi-step workflows that need live systems.
/// Used by the offline Fake provider and as a safe fallback when the LLM router fails.
/// </summary>
public static partial class RoutingHeuristics
{
    private static readonly string[] AgenticKeywords =
    [
        "order", "orders", "shipment", "shipments", "shipping", "shipped", "delivery", "deliveries",
        "tracking", "track ", "invoice", "invoices", "refund", "refunds", "account", "accounts",
        "how many", "how much", "total ", "calculate", "revenue", "billing", "status",
        "workflow", "step by step", "update", "cancel", "list ", "check ", "report"
    ];

    private static readonly string[] GraphKeywords =
    [
        "relationship", "relationships", "related", "connected", "connection", "connections",
        "depends on", "dependency", "dependencies", "supply chain", "who uses", "which companies",
        "which organizations", "which vendors", "which suppliers", "ecosystem", "linked",
        "impact", "affects", "affected", "risk", "network", "graph", "operates in", "operating in",
        "between "
    ];

    private static readonly string[] ClassicKeywords =
    [
        "policy", "policies", "document", "documents", "documentation", "docs", "runbook",
        "explain", "summarize", "summary", "what is", "how does", "how do", "which database",
        "support", "retention", "sla", "definition"
    ];

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    public static RagRouteInfo Classify(string question)
    {
        var normalized = WhitespaceRegex().Replace((question ?? string.Empty).ToLowerInvariant(), " ");

        var agenticMatches = MatchKeywords(normalized, AgenticKeywords);
        if (agenticMatches.Count > 0)
        {
            return new RagRouteInfo(
                RagArchitectureKind.Agentic,
                Math.Min(0.95, 0.72 + 0.07 * agenticMatches.Count),
                $"The question needs live/multi-step data ({string.Join(", ", agenticMatches)}), so a router-led Agentic RAG workflow with SQL, vector and REST tools is the best fit.",
                "heuristic");
        }

        var graphMatches = MatchKeywords(normalized, GraphKeywords);
        if (graphMatches.Count > 0)
        {
            return new RagRouteInfo(
                RagArchitectureKind.Graph,
                0.9,
                $"The question is relationship-centric ({string.Join(", ", graphMatches)}); Graph RAG traverses connected entities to answer it.",
                "heuristic");
        }

        var classicMatches = MatchKeywords(normalized, ClassicKeywords);
        var reasoning = classicMatches.Count > 0
            ? $"The question is a direct factual/document question ({string.Join(", ", classicMatches)}); Classic RAG is the recommended starting point."
            : "No relationship or multi-step workflow signals detected; following the rule of thumb, the router starts with Classic RAG.";

        return new RagRouteInfo(
            RagArchitectureKind.Classic,
            classicMatches.Count > 0 ? 0.88 : 0.76,
            reasoning,
            "heuristic");
    }

    private static List<string> MatchKeywords(string normalizedQuestion, string[] keywords)
    {
        var matches = new List<string>();
        foreach (var keyword in keywords)
        {
            var trimmed = keyword.Trim();
            if (normalizedQuestion.Contains(keyword, StringComparison.Ordinal))
            {
                matches.Add(trimmed);
            }
        }

        return matches.Distinct(StringComparer.Ordinal).ToList();
    }
}
