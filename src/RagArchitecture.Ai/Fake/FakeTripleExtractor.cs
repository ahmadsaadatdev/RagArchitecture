using System.Text.RegularExpressions;

namespace RagArchitecture.Ai.Fake;

/// <summary>
/// Deterministic, rule-based entity/triple extractor used by the Fake chat client when a JSON-schema
/// structured output is requested for graph extraction. Real providers use the LLM with the same schema.
/// </summary>
public static partial class FakeTripleExtractor
{
    public sealed record ExtractedEntityData(string Name, string Type);

    public sealed record ExtractedTripleData(string Subject, string Predicate, string Object, string Evidence);

    public sealed record ExtractionData(IReadOnlyList<ExtractedEntityData> Entities, IReadOnlyList<ExtractedTripleData> Triples);

    private static readonly (Regex Pattern, string[] Predicates)[] Rules = BuildRules();

    private static (Regex Pattern, string[] Predicates)[] BuildRules() =>
    [
        (new Regex(@"^(?<s>.+?) hosts (?<o>.+?) in (?<extra>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["HOSTS", "LOCATED_IN"]),
        (new Regex(@"^(?<s>.+?) (?:provides|offers|delivers) (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["PROVIDES"]),
        (new Regex(@"^(?<s>.+?) uses (?<o>.+?) for (?<extra>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["USES", "USES_FOR"]),
        (new Regex(@"^(?<s>.+?) uses (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["USES"]),
        (new Regex(@"^(?<s>.+?) (?:is|are) (?:hosted|located|stored) in (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["LOCATED_IN"]),
        (new Regex(@"^(?<s>.+?) (?:operates|operating) in (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["OPERATES_IN"]),
        (new Regex(@"^(?<s>.+?) (?:is|are) (?:a|an) (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["IS_A"]),
        (new Regex(@"^(?<s>.+?) stores (?<o>.+?) in (?<extra>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["STORES", "STORES_IN"]),
        (new Regex(@"^(?<s>.+?) hosts (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["HOSTS"]),
        (new Regex(@"^(?<s>.+?) (?:depends on|relies on) (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["DEPENDS_ON"]),
        (new Regex(@"^(?<s>.+?) (?:acquired|owns) (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["OWNS"]),
        (new Regex(@"^(?<s>.+?) connects to (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["CONNECTS_TO"]),
        (new Regex(@"^(?<s>.+?) integrates with (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["INTEGRATES_WITH"]),
        (new Regex(@"^(?<s>.+?) (processes|retains|encrypts|requires|reviews|handles|reads|writes|receives|responds to|supports|sends|runs) (?<o>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), ["VERB"]),
    ];

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"[^A-Z0-9]+")]
    private static partial Regex PredicateSanitizerRegex();

    public static ExtractionData Extract(string? text)
    {
        var triples = new List<ExtractedTripleData>();
        var entities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(text))
        {
            return new ExtractionData([], []);
        }

        foreach (var sentence in TextAnalysis.SplitSentences(text))
        {
            var normalized = WhitespaceRegex().Replace(sentence, " ").Trim();
            var withoutTerminator = normalized.TrimEnd('.', '!', '?', ';', ':');
            if (withoutTerminator.Length < 8)
            {
                continue;
            }

            foreach (var (pattern, predicates) in Rules)
            {
                var match = pattern.Match(withoutTerminator);
                if (!match.Success)
                {
                    continue;
                }

                var subject = CleanEntity(match.Groups["s"].Value);
                var obj = CleanEntity(match.Groups["o"].Value);
                if (subject is null || obj is null)
                {
                    break;
                }

                if (predicates.Length == 2 && match.Groups["extra"].Success)
                {
                    var extra = CleanEntity(match.Groups["extra"].Value);
                    if (extra is not null)
                    {
                        AddTriple(subject, predicates[0], obj, sentence, triples, entities);
                        AddTriple(subject, predicates[1], extra, sentence, triples, entities);
                        break;
                    }
                }

                var predicate = predicates[0];
                if (predicate == "VERB")
                {
                    var verbGroup = match.Groups[2];
                    predicate = SanitizePredicate(verbGroup.Value);
                }

                AddTriple(subject, predicate, obj, sentence, triples, entities);
                break;
            }
        }

        return new ExtractionData(
            entities.Select(kv => new ExtractedEntityData(kv.Key, kv.Value)).ToList(),
            triples);
    }

    private static void AddTriple(
        string subject,
        string predicate,
        string obj,
        string evidence,
        List<ExtractedTripleData> triples,
        Dictionary<string, string> entities)
    {
        if (string.Equals(subject, obj, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        EnsureEntity(entities, subject);
        EnsureEntity(entities, obj);

        var sanitized = SanitizePredicate(predicate);
        if (!triples.Any(t =>
                string.Equals(t.Subject, subject, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.Predicate, sanitized, StringComparison.Ordinal) &&
                string.Equals(t.Object, obj, StringComparison.OrdinalIgnoreCase)))
        {
            triples.Add(new ExtractedTripleData(subject, sanitized, obj, evidence.Trim()));
        }
    }

    private static void EnsureEntity(Dictionary<string, string> entities, string name)
    {
        var inferred = InferType(name);
        if (!entities.TryGetValue(name, out var existing) || (existing == "Entity" && inferred != "Entity"))
        {
            entities[name] = inferred;
        }
    }

    private static string? CleanEntity(string raw)
    {
        var value = raw.Trim().Trim('"', '\'', ',', ';', ':', '.', '(', ')');
        if (value.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
        {
            value = value[4..].Trim();
        }
        else if (value.StartsWith("a ", StringComparison.OrdinalIgnoreCase) || value.StartsWith("an ", StringComparison.OrdinalIgnoreCase))
        {
            value = value[(value.IndexOf(' ') + 1)..].Trim();
        }

        if (value.Length is 0 or > 80 || !value.Any(char.IsLetter))
        {
            return null;
        }

        var lower = value.ToLowerInvariant();
        if (lower is "it" or "they" or "this" or "that" or "these" or "those" or "we" or "you")
        {
            return null;
        }

        return value;
    }

    public static string SanitizePredicate(string predicate)
    {
        var sanitized = PredicateSanitizerRegex().Replace(predicate.Trim().ToUpperInvariant(), "_").Trim('_');
        if (sanitized.Length == 0)
        {
            return "RELATED_TO";
        }

        return sanitized.Length > 40 ? sanitized[..40].TrimEnd('_') : sanitized;
    }

    public static string InferType(string entityName)
    {
        var name = entityName.Trim();
        var lower = name.ToLowerInvariant();

        if (lower.EndsWith(" region", StringComparison.Ordinal) || lower is "eu" or "us" or "usa" or "europe" or "united states" or "uk")
        {
            return "Region";
        }

        if (lower.Contains(" team", StringComparison.Ordinal) || lower.EndsWith(" team", StringComparison.Ordinal) || lower.EndsWith("support", StringComparison.Ordinal))
        {
            return "Team";
        }

        if (lower.EndsWith(" database", StringComparison.Ordinal) || lower.EndsWith(" platform", StringComparison.Ordinal) ||
            lower.EndsWith(" api", StringComparison.Ordinal) || lower.EndsWith(" service", StringComparison.Ordinal) ||
            lower.EndsWith(" server", StringComparison.Ordinal) || lower.EndsWith(" engine", StringComparison.Ordinal) ||
            lower.EndsWith(" product", StringComparison.Ordinal) || lower.EndsWith(" license", StringComparison.Ordinal) ||
            lower.Contains(" database ", StringComparison.Ordinal))
        {
            return "Product";
        }

        if (lower.EndsWith(" cloud", StringComparison.Ordinal) || lower.EndsWith(" corp", StringComparison.Ordinal) ||
            lower.EndsWith(" corp.", StringComparison.Ordinal) || lower.EndsWith(" retail", StringComparison.Ordinal) ||
            lower.EndsWith(" inc", StringComparison.Ordinal) || lower.EndsWith(" ltd", StringComparison.Ordinal) ||
            lower.EndsWith(" group", StringComparison.Ordinal) || lower.EndsWith(" company", StringComparison.Ordinal) ||
            lower.EndsWith(" bank", StringComparison.Ordinal) || lower.EndsWith(" university", StringComparison.Ordinal))
        {
            return "Organization";
        }

        if (lower.Contains("payments", StringComparison.Ordinal) || lower.Contains("records", StringComparison.Ordinal) ||
            lower.Contains("telemetry", StringComparison.Ordinal) || lower.Contains("data", StringComparison.Ordinal) ||
            lower.Contains("logs", StringComparison.Ordinal) || lower.Contains("incidents", StringComparison.Ordinal) ||
            lower.Contains("access", StringComparison.Ordinal) || lower.Contains("authentication", StringComparison.Ordinal))
        {
            return "Data";
        }

        return "Entity";
    }
}
