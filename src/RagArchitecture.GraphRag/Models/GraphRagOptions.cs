using System.Text.RegularExpressions;

namespace RagArchitecture.GraphRag.Models;

/// <summary>Graph RAG configuration ("GraphRag" section).</summary>
public sealed class GraphRagOptions
{
    public const string SectionName = "GraphRag";

    public int DefaultMaxFacts { get; set; } = 8;

    /// <summary>Maximum number of facts fetched from the store before re-ranking.</summary>
    public int FetchMultiplier { get; set; } = 6;
}

/// <summary>
/// Extracts meaningful keywords from a question for graph fact search.
/// Shared by the pipeline and the deterministic heuristics.
/// </summary>
public static partial class GraphKeywordExtractor
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "of", "to", "in", "on", "for", "with", "by", "from", "at", "as", "is", "are",
        "was", "were", "be", "been", "being", "it", "its", "this", "that", "these", "those", "which", "who", "whom",
        "whose", "what", "when", "where", "why", "how", "does", "do", "did", "has", "have", "had", "can", "could",
        "should", "would", "will", "explain", "tell", "me", "show", "give", "please", "between", "relationship",
        "relationships", "related", "connected", "connection", "connections", "uses", "use", "using", "used",
        "there", "their", "them", "they", "about", "into", "over", "under", "all", "any", "each", "both"
    };

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonAlphaNumericRegex();

    public static IReadOnlyList<string> Extract(string? question)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return [];
        }

        return NonAlphaNumericRegex()
            .Split(question.ToLowerInvariant())
            .Where(token => token.Length >= 2 && !StopWords.Contains(token))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
