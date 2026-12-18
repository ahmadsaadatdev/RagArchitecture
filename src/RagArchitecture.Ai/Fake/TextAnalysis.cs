using System.Text.RegularExpressions;

namespace RagArchitecture.Ai.Fake;

/// <summary>
/// Deterministic tokenization / scoring helpers shared by the offline Fake provider.
/// </summary>
internal static partial class TextAnalysis
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "and", "or", "of", "to", "in", "on", "for", "with", "by", "is", "are", "was", "were",
        "be", "been", "being", "it", "its", "this", "that", "these", "those", "as", "at", "from", "has", "have",
        "had", "do", "does", "did", "what", "which", "who", "whom", "whose", "when", "where", "why", "how", "can",
        "could", "should", "would", "will", "shall", "may", "might", "must", "i", "we", "you", "he", "she", "they",
        "them", "their", "our", "your", "my", "me", "us", "about", "into", "over", "under", "between", "after",
        "before", "during", "not", "no", "yes", "using", "use", "used", "there", "here", "if", "then", "than",
        "also", "any", "all", "each", "more", "most", "some", "such", "only", "own", "same", "so", "too", "very",
        "just", "please", "tell", "show", "list", "give", "get", "find", "check"
    };

    private static readonly HashSet<string> SentenceAbbreviations = new(StringComparer.OrdinalIgnoreCase) { "e.g", "i.e", "etc", "vs", "mr", "ms", "dr" };

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonAlphaNumericRegex();

    [GeneratedRegex(@"(?<=[.!?])\s+|\r?\n+")]
    private static partial Regex SentenceSplitRegex();

    [GeneratedRegex(@"\b(\d{3,6})\b")]
    private static partial Regex OrderNumberRegex();

    [GeneratedRegex(@"^(?:please\s+|kindly\s+)?(?:can\s+you\s+|could\s+you\s+|would\s+you\s+)?(?:show|list|get|find|check|tell\s+me|give|what\s+are|what\s+is|which\s+are|which\s+is)\s+(?:me\s+)?(?:all\s+)?(?:the\s+)?", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingVerbRegex();

    [GeneratedRegex(@"(?:for|of|by|customer|client|company|does|do|has|have|with)\s+([A-Z][A-Za-z0-9&.\-]+(?:\s+[A-Z][A-Za-z0-9&.\-]+)*)")]
    private static partial Regex CustomerAfterPrepositionRegex();

    [GeneratedRegex(@"^([A-Z][A-Za-z0-9&.\-]+(?:\s+[A-Z][A-Za-z0-9&.\-]+)+)")]
    private static partial Regex CustomerAtStartRegex();

    public static IReadOnlyList<string> Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var result = new List<string>();
        foreach (var raw in NonAlphaNumericRegex().Split(text.ToLowerInvariant()))
        {
            if (raw.Length < 2)
            {
                continue;
            }

            var stem = Stem(raw);
            if (stem.Length >= 2 && !StopWords.Contains(stem) && !StopWords.Contains(raw))
            {
                result.Add(stem);
            }
        }

        return result;
    }

    public static string Stem(string token)
    {
        if (token.EndsWith("'s", StringComparison.Ordinal))
        {
            token = token[..^2];
        }

        if (token.Length > 4 && token.EndsWith("ies", StringComparison.Ordinal))
        {
            return token[..^3] + "y";
        }

        if (token.Length > 4 && (token.EndsWith("ses", StringComparison.Ordinal) || token.EndsWith("xes", StringComparison.Ordinal) ||
                                 token.EndsWith("zes", StringComparison.Ordinal) || token.EndsWith("ches", StringComparison.Ordinal) ||
                                 token.EndsWith("shes", StringComparison.Ordinal)))
        {
            return token[..^2];
        }

        if (token.Length > 3 && token.EndsWith('s') && !token.EndsWith("ss", StringComparison.Ordinal))
        {
            return token[..^1];
        }

        return token;
    }

    public static IReadOnlyList<string> SplitSentences(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var sentences = new List<string>();
        foreach (var part in SentenceSplitRegex().Split(text))
        {
            var trimmed = part.Trim();
            if (trimmed.Length > 0)
            {
                sentences.Add(trimmed);
            }
        }

        return sentences;
    }

    /// <summary>Fraction of distinct query tokens that appear in the candidate text (0..1).</summary>
    public static double OverlapScore(IReadOnlyCollection<string> queryTokens, string candidate)
    {
        if (queryTokens.Count == 0)
        {
            return 0;
        }

        var candidateTokens = Tokenize(candidate).ToHashSet(StringComparer.Ordinal);
        if (candidateTokens.Count == 0)
        {
            return 0;
        }

        var matched = queryTokens.Count(candidateTokens.Contains);
        return (double)matched / queryTokens.Count;
    }

    public static string? ExtractCustomerName(string question)
    {
        var afterPreposition = CustomerAfterPrepositionRegex().Match(question);
        if (afterPreposition.Success)
        {
            return CleanName(afterPreposition.Groups[1].Value);
        }

        var stripped = LeadingVerbRegex().Replace(question, string.Empty).TrimStart();
        var atStart = CustomerAtStartRegex().Match(stripped);
        if (atStart.Success)
        {
            return CleanName(atStart.Groups[1].Value);
        }

        return null;
    }

    public static string? ExtractOrderNumber(string question)
    {
        var match = OrderNumberRegex().Match(question);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string CleanName(string value)
    {
        var cleaned = value.Trim().TrimEnd('\'', 's', 'S');
        return cleaned.EndsWith("'s", StringComparison.OrdinalIgnoreCase) ? cleaned[..^2] : cleaned;
    }

    public static string Truncate(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.Length <= maxLength ? text : text[..maxLength].TrimEnd() + "…";
    }
}
