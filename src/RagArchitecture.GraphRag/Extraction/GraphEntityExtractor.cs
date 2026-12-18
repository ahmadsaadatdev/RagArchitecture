using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using RagArchitecture.Core.Models;
using RagArchitecture.GraphRag.Models;

namespace RagArchitecture.GraphRag.Extraction;

/// <summary>
/// Extracts entity triples from a document with a JSON-schema structured output request.
/// The prompt is executed through Semantic Kernel (Kernel + PromptExecutionSettings with
/// response_format json_schema) over the shared <see cref="IChatClient"/> abstraction.
/// </summary>
public sealed class GraphEntityExtractor
{
    private const string ExtractionPromptTemplate = """
        Extract the entities and relationship triples from the document below for a knowledge graph.
        Return JSON only, matching the schema: "entities" (name, type) and "triples" (subject, predicate, object, evidence).
        Use UPPER_SNAKE_CASE predicates such as PROVIDES, USES, DEPENDS_ON, LOCATED_IN, OPERATES_IN, HOSTS.
        Do not invent facts that are not stated in the document.

        <document>{{$document}}</document>
        """;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IChatClient _chatClient;
    private readonly ILogger<GraphEntityExtractor> _logger;

    public GraphEntityExtractor(IChatClient chatClient, ILogger<GraphEntityExtractor> logger)
    {
        _chatClient = chatClient;
        _logger = logger;
    }

    public async Task<GraphExtractionResult> ExtractAsync(KnowledgeDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (string.IsNullOrWhiteSpace(document.Content))
        {
            return new GraphExtractionResult();
        }

        var format = ChatResponseFormat.ForJsonSchema<GraphExtractionResult>(
            schemaName: "knowledge_graph_extraction",
            schemaDescription: "Entities and relationship triples extracted from a document.");

        // Invoke the prompt through Semantic Kernel (Kernel + prompt template + PromptExecutionSettings).
        // Semantic Kernel's IChatClient bridge does not forward a JSON schema response format from
        // PromptExecutionSettings.ExtensionData, so a thin adapter injects the structured-output format
        // on the ChatOptions passed to IChatClient. Real and fake providers both honour it.
        var settings = new PromptExecutionSettings();
        var arguments = new KernelArguments(settings)
        {
            ["document"] = document.Content
        };

        var kernelBuilder = Kernel.CreateBuilder();
        kernelBuilder.Services.AddSingleton<IChatClient>(new StructuredResponseFormatChatClient(_chatClient, format));
        var kernel = kernelBuilder.Build();

        var functionResult = await kernel
            .InvokePromptAsync(ExtractionPromptTemplate, arguments, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var response = functionResult.GetValue<ChatResponse>();
        var json = response?.Text;
        if (string.IsNullOrWhiteSpace(json))
        {
            json = functionResult.ToString();
        }

        return ParseExtraction(json, document.Id);
    }

    private GraphExtractionResult ParseExtraction(string? json, string documentId)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new GraphExtractionResult();
        }

        try
        {
            var extraction = JsonSerializer.Deserialize<GraphExtractionResult>(json, JsonOptions) ?? new GraphExtractionResult();
            extraction.Entities = extraction.Entities
                .Where(e => !string.IsNullOrWhiteSpace(e.Name))
                .GroupBy(e => e.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            var entities = extraction.Entities.ToDictionary(e => e.Name, e => e.Type, StringComparer.OrdinalIgnoreCase);
            extraction.Triples = extraction.Triples
                .Where(t => !string.IsNullOrWhiteSpace(t.Subject) &&
                            !string.IsNullOrWhiteSpace(t.Predicate) &&
                            !string.IsNullOrWhiteSpace(t.Object))
                .Select(t =>
                {
                    var subject = t.Subject.Trim();
                    var obj = t.Object.Trim();
                    return new ExtractedTriple
                    {
                        Subject = subject,
                        Predicate = NormalizePredicate(t.Predicate),
                        Object = obj,
                        Evidence = string.IsNullOrWhiteSpace(t.Evidence) ? t.Predicate : t.Evidence.Trim()
                    };
                })
                .Where(t => !string.Equals(t.Subject, t.Object, StringComparison.OrdinalIgnoreCase))
                .GroupBy(t => $"{t.Subject}|{t.Predicate}|{t.Object}", StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            // Ensure every triple endpoint exists as an entity even if the LLM omitted it.
            foreach (var triple in extraction.Triples)
            {
                entities.TryAdd(triple.Subject, "Entity");
                entities.TryAdd(triple.Object, "Entity");
            }

            extraction.Entities = entities
                .Select(kv => new ExtractedEntity { Name = kv.Key, Type = string.IsNullOrWhiteSpace(kv.Value) ? "Entity" : kv.Value })
                .ToList();

            _logger.LogDebug(
                "Extracted {TripleCount} triples and {EntityCount} entities from document {DocumentId}.",
                extraction.Triples.Count,
                extraction.Entities.Count,
                documentId);

            return extraction;
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Could not parse graph extraction for document {DocumentId}; treating it as an empty extraction.", documentId);
            return new GraphExtractionResult();
        }
    }

    public static string NormalizePredicate(string predicate)
    {
        var sanitized = new string(predicate
            .Trim()
            .ToUpperInvariant()
            .Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_')
            .ToArray())
            .Trim('_');

        while (sanitized.Contains("__", StringComparison.Ordinal))
        {
            sanitized = sanitized.Replace("__", "_", StringComparison.Ordinal);
        }

        if (sanitized.Length == 0 || !char.IsLetter(sanitized[0]))
        {
            return "RELATED_TO";
        }

        return sanitized.Length > 40 ? sanitized[..40].TrimEnd('_') : sanitized;
    }

    /// <summary>
    /// Delegating <see cref="IChatClient"/> registered inside the Semantic Kernel that injects the
    /// JSON-schema response format into the options forwarded to the real/fake chat client.
    /// </summary>
    private sealed class StructuredResponseFormatChatClient(IChatClient inner, ChatResponseFormatJson responseFormat) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var structuredOptions = options?.Clone() ?? new ChatOptions();
            structuredOptions.ResponseFormat = responseFormat;
            return inner.GetResponseAsync(messages, structuredOptions, cancellationToken);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var structuredOptions = options?.Clone() ?? new ChatOptions();
            structuredOptions.ResponseFormat = responseFormat;
            return inner.GetStreamingResponseAsync(messages, structuredOptions, cancellationToken);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);

        public void Dispose()
        {
            // The wrapped client is owned by the DI container; do not dispose it here.
        }
    }
}
