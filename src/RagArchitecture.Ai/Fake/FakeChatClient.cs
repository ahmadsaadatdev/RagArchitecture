using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using RagArchitecture.Ai.Options;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Routing;

namespace RagArchitecture.Ai.Fake;

/// <summary>
/// Records every call made to the Fake provider so tests and diagnostics can assert on modes/tools.
/// </summary>
public sealed record FakeInvocation(
    string Mode,
    string SystemPrompt,
    string UserPrompt,
    string? Schema,
    IReadOnlyList<string> ToolNames,
    IReadOnlyList<string> ToolsCalled);

/// <summary>
/// Deterministic, offline fake of a large language model. It understands the prompts used by this
/// solution (classic Q&amp;A, graph Q&amp;A, routing, triple extraction, agent tool calling,
/// self-verification, refinement and Microsoft.Extensions.AI evaluation judges).
/// </summary>
public sealed partial class FakeChatClient : IChatClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ChatClientMetadata _metadata;
    private readonly List<FakeInvocation> _bounded = [];
    private readonly Lock _invocationLock = new();
    private int _callCounter;

    public FakeChatClient(string modelName = "fake-rag-model")
    {
        _metadata = new ChatClientMetadata("Fake", null, modelName);
    }

    public IReadOnlyList<FakeInvocation> Invocations
    {
        get
        {
            lock (_invocationLock)
            {
                return _bounded.ToList();
            }
        }
    }

    public void ClearInvocations()
    {
        lock (_invocationLock)
        {
            _bounded.Clear();
        }
    }

    [GeneratedRegex(@"<(S\d+)>")]
    private static partial Regex JudgeTagRegex();

    [GeneratedRegex(@"<document>(?<body>.*?)</document>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex DocumentTagRegex();

    [GeneratedRegex(@"(?:^|\n)Question:\s*(?<q>[^\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionLineRegex();

    [GeneratedRegex(@"\[(?<n>\d+)\] \(Title: (?<title>[^\r\n]*)\)\r?\n(?<body>.*?)(?=\r?\n\[\d+\] \(Title: |\r?\nQuestion: |\z)", RegexOptions.Singleline)]
    private static partial Regex ContextBlockRegex();

    [GeneratedRegex(@"^-\s*\((?<s>.+?)\)-\[(?<p>[A-Z0-9_]+)\]->\((?<o>.+?)\)(?:\s*\[source: (?<src>[^\]]+)\])?", RegexOptions.Multiline)]
    private static partial Regex GraphFactRegex();

    [GeneratedRegex(@"\b(?:order(?:\s+number|\s+#|\s+id)?\s*#?\s*)(?<n>\d{3,6})\b", RegexOptions.IgnoreCase)]
    private static partial Regex OrderNumberAfterOrderRegex();

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        cancellationToken.ThrowIfCancellationRequested();
        await Task.CompletedTask.ConfigureAwait(false);

        var list = messages.ToList();
        var system = string.Join("\n", list.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        if (!string.IsNullOrWhiteSpace(options?.Instructions))
        {
            system = string.IsNullOrWhiteSpace(system) ? options.Instructions : system + "\n" + options.Instructions;
        }

        var lastUser = list.LastOrDefault(m => m.Role == ChatRole.User);
        var user = lastUser?.Text ?? string.Empty;
        var toolNames = options?.Tools?.OfType<AIFunction>().Select(t => t.Name).ToList() ?? [];

        // 1) Microsoft.Extensions.AI evaluation judges (Groundedness/Relevance/Retrieval/Completeness/Fluency/Coherence).
        if (IsJudgePrompt(system, user))
        {
            Record("judge", system, user, null, toolNames, []);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, BuildJudgeResponse(user)));
        }

        // 2) Structured output requested with a JSON schema.
        if (options?.ResponseFormat is ChatResponseFormatJson jsonFormat)
        {
            return BuildStructuredResponse(jsonFormat, system, user, toolNames);
        }

        // 3) Agent Framework automatic tool calling.
        if (options?.Tools is { Count: > 0 } && toolNames.Count > 0)
        {
            return BuildToolResponse(list, user, options, toolNames);
        }

        // 4) Graph RAG connected answer.
        if (system.Contains("knowledge graph", StringComparison.OrdinalIgnoreCase) ||
            user.Contains("Graph facts", StringComparison.OrdinalIgnoreCase))
        {
            Record("graph-answer", system, user, null, toolNames, []);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, BuildGraphAnswer(user)));
        }

        // 5) Refinement pass (Agentic RAG self-verify).
        if (system.Contains("[[REFINE]]", StringComparison.OrdinalIgnoreCase))
        {
            Record("refine", system, user, null, toolNames, []);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, BuildRefinedAnswer(user)));
        }

        // 6) Classic RAG grounded answer.
        if (system.Contains("provided context", StringComparison.OrdinalIgnoreCase) ||
            user.Contains("Context:", StringComparison.OrdinalIgnoreCase))
        {
            Record("classic-answer", system, user, null, toolNames, []);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, BuildGroundedAnswer(user)));
        }

        Record("generic", system, user, null, toolNames, []);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, "I don't have enough information to answer that question."));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        var text = response.Text;
        if (!string.IsNullOrEmpty(text))
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, text);
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceKey is not null)
        {
            return null;
        }

        if (serviceType.IsInstanceOfType(this))
        {
            return this;
        }

        if (serviceType == typeof(ChatClientMetadata))
        {
            return _metadata;
        }

        return null;
    }

    public void Dispose()
    {
    }

    private void Record(
        string mode,
        string system,
        string user,
        string? schema,
        IReadOnlyList<string> toolNames,
        IReadOnlyList<string> toolsCalled)
    {
        var invocation = new FakeInvocation(mode, system, user, schema, toolNames, toolsCalled);
        lock (_invocationLock)
        {
            _bounded.Add(invocation);
            if (_bounded.Count > 200)
            {
                _bounded.RemoveAt(0);
            }
        }
    }

    private static bool IsJudgePrompt(string system, string user) =>
        system.Contains("expert in evaluating", StringComparison.OrdinalIgnoreCase) &&
        JudgeTagRegex().IsMatch(user);

    private static string BuildJudgeResponse(string user)
    {
        var tags = JudgeTagRegex().Matches(user)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .Select(t => (Tag: t, Number: int.Parse(t[1..], System.Globalization.CultureInfo.InvariantCulture)))
            .OrderBy(t => t.Number)
            .ToList();

        if (tags.Count == 0)
        {
            tags = [("S0", 0), ("S1", 1), ("S2", 2)];
        }

        var max = tags[^1].Number;
        var parts = new List<string>();
        for (var i = 0; i <= max; i++)
        {
            var content = i == max
                ? "4"
                : i == 0
                    ? "Let's think step by step: The response directly addresses the query and is consistent with the supplied data."
                    : "The response is accurate, relevant and well supported by the provided data.";
            parts.Add($"<S{i}>{content}</S{i}>");
        }

        return string.Join("\n", parts);
    }

    private ChatResponse BuildStructuredResponse(
        ChatResponseFormatJson format,
        string system,
        string user,
        IReadOnlyList<string> toolNames)
    {
        var schema = format.Schema?.GetRawText() ?? string.Empty;

        if (schema.Contains("\"triples\"", StringComparison.OrdinalIgnoreCase) ||
            (schema.Contains("\"subject\"", StringComparison.OrdinalIgnoreCase) && schema.Contains("\"predicate\"", StringComparison.OrdinalIgnoreCase)))
        {
            var documentMatch = DocumentTagRegex().Match(user);
            var document = documentMatch.Success ? documentMatch.Groups["body"].Value : user;
            var extraction = FakeTripleExtractor.Extract(document);
            var payload = new
            {
                entities = extraction.Entities.Select(e => new { name = e.Name, type = e.Type }).ToList(),
                triples = extraction.Triples.Select(t => new { subject = t.Subject, predicate = t.Predicate, @object = t.Object, evidence = t.Evidence }).ToList()
            };
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            Record("structured:extract", system, user, schema, toolNames, []);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, json));
        }

        if (schema.Contains("\"route\"", StringComparison.OrdinalIgnoreCase))
        {
            var question = ExtractQuestion(user);
            var decision = RoutingHeuristics.Classify(question);
            var payload = new
            {
                route = decision.Selected.ToString().ToLowerInvariant(),
                confidence = Math.Round(decision.Confidence, 2),
                reasoning = decision.Reasoning
            };
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            Record("structured:route", system, user, schema, toolNames, []);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, json));
        }

        if (schema.Contains("\"isSupported\"", StringComparison.OrdinalIgnoreCase))
        {
            var verification = BuildVerificationResult(user);
            var json = JsonSerializer.Serialize(verification, JsonOptions);
            Record("structured:verify", system, user, schema, toolNames, []);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, json));
        }

        Record("structured:other", system, user, schema, toolNames, []);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, "{}"));
    }

    private static object BuildVerificationResult(string user)
    {
        var question = ExtractQuestion(user);
        var draft = ExtractSection(user, "Draft answer:", "Evidence:");
        var evidence = ExtractSection(user, "Evidence:", null);

        var draftTokens = TextAnalysis.Tokenize(draft);
        var evidenceTokens = TextAnalysis.Tokenize(evidence).ToHashSet(StringComparer.Ordinal);
        var combinedQueryTokens = TextAnalysis.Tokenize(question).Concat(draftTokens).Where(t => t.Length > 2).Distinct().ToList();

        var evidenceCoverage = combinedQueryTokens.Count == 0
            ? 0
            : (double)combinedQueryTokens.Count(evidenceTokens.Contains) / combinedQueryTokens.Count;
        var draftSupport = draftTokens.Count == 0
            ? 0
            : (double)draftTokens.Distinct().Count(evidenceTokens.Contains) / draftTokens.Distinct().Count();

        var isSupported = !string.IsNullOrWhiteSpace(evidence) &&
                          (draftSupport >= 0.6 || (evidenceCoverage >= 0.5 && draftSupport >= 0.45));

        if (isSupported)
        {
            return new
            {
                isSupported = true,
                confidence = 0.93,
                issues = Array.Empty<string>(),
                refinedAnswer = draft.Trim()
            };
        }

        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(evidence))
        {
            issues.Add("No supporting evidence was collected.");
        }
        else
        {
            issues.Add("Parts of the draft answer are not directly supported by the collected evidence.");
        }

        var refined = BuildRefinedAnswerFromEvidence(evidence);
        return new
        {
            isSupported = false,
            confidence = 0.35,
            issues = issues.ToArray(),
            refinedAnswer = refined
        };
    }

    private static string ExtractSection(string text, string startMarker, string? endMarker)
    {
        var start = text.IndexOf(startMarker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return string.Empty;
        }

        start += startMarker.Length;
        var end = endMarker is null ? text.Length : text.IndexOf(endMarker, start, StringComparison.OrdinalIgnoreCase);
        if (end < 0)
        {
            end = text.Length;
        }

        return text[start..end].Trim();
    }

    private static string ExtractQuestion(string userPrompt)
    {
        var match = QuestionLineRegex().Match(userPrompt);
        return match.Success ? match.Groups["q"].Value.Trim() : userPrompt.Trim();
    }

    private ChatResponse BuildToolResponse(
        List<ChatMessage> messages,
        string user,
        ChatOptions options,
        IReadOnlyList<string> toolNames)
    {
        var functions = options.Tools!.OfType<AIFunction>().ToList();
        var toolResults = messages
            .SelectMany(m => m.Contents)
            .OfType<FunctionResultContent>()
            .ToList();

        if (toolResults.Count > 0)
        {
            var callNames = messages
                .SelectMany(m => m.Contents)
                .OfType<FunctionCallContent>()
                .GroupBy(c => c.CallId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);

            var sections = new List<string>();
            foreach (var result in toolResults)
            {
                var callName = callNames.TryGetValue(result.CallId, out var name) ? name : "tool";
                var text = ResultToString(result.Result);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var label = callName.Contains("shipment", StringComparison.OrdinalIgnoreCase)
                    ? "Shipment information"
                    : callName.Contains("order", StringComparison.OrdinalIgnoreCase)
                        ? "Orders"
                        : callName.Contains("knowledge", StringComparison.OrdinalIgnoreCase)
                            ? "Knowledge base"
                            : callName;
                sections.Add($"{label}: {text.Trim()}");
            }

            var finalAnswer = sections.Count > 0
                ? string.Join("\n", sections)
                : "I could not retrieve any data for this request.";

            Record("tool-final", string.Empty, user, null, toolNames, []);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, finalAnswer));
        }

        var lower = user.ToLowerInvariant();
        var wantsShipment = ContainsAny(lower, "shipment", "shipping", "shipped", "delivery", "delivered", "tracking", "track ", "carrier", "package", "parcel");
        var orderNumber = ExtractOrderNumber(user);
        var wantsOrders = ContainsAny(lower, "order", "orders", "invoice", "invoices", "purchase", "purchased", "account", "how many", "list ", "total", "revenue", "billing", "status", "customer");
        var wantsKnowledge = ContainsAny(lower, "policy", "policies", "document", "documents", "docs", "documentation", "database", "platform", "runbook", "support", "retention", "sla", "security", "explain", "what is", "how does", "which database", "region", "knowledge");

        if (wantsShipment)
        {
            wantsOrders = true;
        }

        if (!wantsShipment && !wantsOrders && !wantsKnowledge)
        {
            wantsKnowledge = true;
        }

        var selected = new List<AIFunction>();
        if (wantsOrders)
        {
            var orderTool = functions.FirstOrDefault(f => f.Name.Contains("order", StringComparison.OrdinalIgnoreCase) && !f.Name.Contains("shipment", StringComparison.OrdinalIgnoreCase));
            if (orderTool is not null)
            {
                selected.Add(orderTool);
            }
        }

        if (wantsShipment)
        {
            var shipmentTool = functions.FirstOrDefault(f => f.Name.Contains("shipment", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("shipping", StringComparison.OrdinalIgnoreCase));
            if (shipmentTool is not null)
            {
                selected.Add(shipmentTool);
            }
        }

        if (wantsKnowledge)
        {
            var knowledgeTool = functions.FirstOrDefault(f => f.Name.Contains("knowledge", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("vector", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("search_documents", StringComparison.OrdinalIgnoreCase));
            if (knowledgeTool is not null)
            {
                selected.Add(knowledgeTool);
            }
        }

        if (selected.Count == 0)
        {
            selected.Add(functions[0]);
        }

        var customerName = TextAnalysis.ExtractCustomerName(user);
        var contents = new List<AIContent>();
        var calledNames = new List<string>();
        foreach (var function in selected)
        {
            var arguments = BuildArguments(function, user, customerName, orderNumber);
            var callId = $"call_{Interlocked.Increment(ref _callCounter)}_{Guid.NewGuid():N}"[..20];
            contents.Add(new FunctionCallContent(callId, function.Name, arguments));
            calledNames.Add(function.Name);
        }

        Record("tool-call", string.Empty, user, null, toolNames, calledNames);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents))
        {
            FinishReason = ChatFinishReason.ToolCalls
        };
    }

    private static Dictionary<string, object?> BuildArguments(
        AIFunction function,
        string question,
        string? customerName,
        string? orderNumber)
    {
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (!function.JsonSchema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
        {
            return arguments;
        }

        foreach (var property in properties.EnumerateObject())
        {
            var parameterName = property.Name;
            var lowerName = parameterName.ToLowerInvariant();
            object? value;
            if (lowerName.Contains("customer"))
            {
                value = customerName ?? string.Empty;
            }
            else if (lowerName.Contains("order"))
            {
                value = orderNumber ?? ExtractAnyNumber(question) ?? string.Empty;
            }
            else if (lowerName.Contains("topk") || lowerName.Contains("top"))
            {
                value = 3;
            }
            else if (lowerName.Contains("query") || lowerName.Contains("question") || lowerName.Contains("search"))
            {
                value = question;
            }
            else
            {
                value = property.Value.TryGetProperty("type", out var typeProperty) && typeProperty.GetString() == "integer" ? 3 : question;
            }

            arguments[parameterName] = value;
        }

        return arguments;
    }

    private static string? ExtractOrderNumber(string question)
    {
        var explicitMatch = OrderNumberAfterOrderRegex().Match(question);
        return explicitMatch.Success ? explicitMatch.Groups["n"].Value : ExtractAnyNumber(question);
    }

    private static string? ExtractAnyNumber(string question)
    {
        var match = Regex.Match(question, @"\b(\d{3,6})\b");
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string ResultToString(object? result) => result switch
    {
        null => string.Empty,
        string s => s,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString() ?? string.Empty,
        JsonElement element => element.GetRawText(),
        _ => result.ToString() ?? string.Empty
    };

    private static bool ContainsAny(string text, params string[] keywords) =>
        keywords.Any(k => text.Contains(k, StringComparison.Ordinal));

    private static string BuildGroundedAnswer(string userPrompt)
    {
        var blocks = new List<(int Index, string Title, string Body)>();
        foreach (Match match in ContextBlockRegex().Matches(userPrompt))
        {
            blocks.Add((int.Parse(match.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture), match.Groups["title"].Value, match.Groups["body"].Value.Trim()));
        }

        var question = ExtractQuestion(userPrompt);
        var questionTokens = TextAnalysis.Tokenize(question);
        if (blocks.Count == 0)
        {
            return "I don't have enough information in the provided context to answer that question.";
        }

        var rankedBlocks = blocks
            .Select(b => new
            {
                Block = b,
                Score = TextAnalysis.OverlapScore(questionTokens, b.Title + " " + b.Body)
            })
            .Where(b => b.Score > 0)
            .OrderByDescending(b => b.Score)
            .Take(2)
            .ToList();

        if (rankedBlocks.Count == 0)
        {
            return "I don't have enough information in the provided context to answer that question.";
        }

        var sentenceCandidates = new List<(string Sentence, int BlockIndex, double Score)>();
        foreach (var ranked in rankedBlocks)
        {
            foreach (var sentence in TextAnalysis.SplitSentences(ranked.Block.Body))
            {
                var score = TextAnalysis.OverlapScore(questionTokens, sentence);
                if (score > 0)
                {
                    sentenceCandidates.Add((sentence, ranked.Block.Index, score));
                }
            }
        }

        if (sentenceCandidates.Count == 0)
        {
            var best = rankedBlocks[0];
            return $"Based on the provided context: {TextAnalysis.Truncate(best.Block.Body, 400)} [{best.Block.Index}].";
        }

        var chosen = sentenceCandidates
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.BlockIndex)
            .Take(2)
            .OrderBy(s => s.BlockIndex)
            .ToList();

        var parts = chosen.Select(c => $"{c.Sentence.TrimEnd('.', '!', '?')} [{c.BlockIndex}].");
        return "Based on the provided context: " + string.Join(" ", parts);
    }

    private static string BuildGraphAnswer(string userPrompt)
    {
        var facts = new List<(string Subject, string Predicate, string Object, string? Source)>();
        foreach (Match match in GraphFactRegex().Matches(userPrompt))
        {
            facts.Add((
                match.Groups["s"].Value.Trim(),
                match.Groups["p"].Value.Trim(),
                match.Groups["o"].Value.Trim(),
                match.Groups["src"].Success ? match.Groups["src"].Value.Trim() : null));
        }

        if (facts.Count == 0)
        {
            return "I don't have enough connected information in the knowledge graph to answer that question.";
        }

        var question = ExtractQuestion(userPrompt);
        var questionTokens = TextAnalysis.Tokenize(question);
        var ranked = facts
            .Select(f => new
            {
                Fact = f,
                Score = TextAnalysis.OverlapScore(questionTokens, $"{f.Subject} {f.Object}")
            })
            .Where(f => f.Score > 0)
            .OrderByDescending(f => f.Score)
            .Take(6)
            .ToList();

        if (ranked.Count == 0)
        {
            return "I don't have enough connected information in the knowledge graph to answer that question.";
        }

        var statements = ranked.Select(f =>
            $"{f.Fact.Subject} {f.Fact.Predicate.Replace('_', ' ').ToLowerInvariant()} {f.Fact.Object}");
        return "According to the knowledge graph: " + string.Join("; ", statements) + ".";
    }

    private static string BuildRefinedAnswer(string userPrompt)
    {
        var evidence = ExtractSection(userPrompt, "Evidence:", null);
        return BuildRefinedAnswerFromEvidence(evidence);
    }

    private static string BuildRefinedAnswerFromEvidence(string evidence)
    {
        if (string.IsNullOrWhiteSpace(evidence))
        {
            return "I don't have enough verified information to answer that question.";
        }

        var lines = evidence
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.TrimStart('-', '*', ' ').Trim())
            .Where(l => l.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return "Verified answer based on the evidence: " + TextAnalysis.Truncate(string.Join("; ", lines), 700);
    }
}
