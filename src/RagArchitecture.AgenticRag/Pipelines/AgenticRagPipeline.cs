using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using RagArchitecture.AgenticRag.Options;
using RagArchitecture.AgenticRag.Plugins;
using RagArchitecture.AgenticRag.Verification;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;

namespace RagArchitecture.AgenticRag.Pipelines;

/// <summary>
/// Agentic RAG pipeline:
/// Microsoft Agent Framework (ChatClientAgent) → automatic tool calling over Semantic Kernel
/// plugins (SQL/EF Core + Vector search + REST shipments) → self-verification → refined answer.
/// </summary>
public sealed class AgenticRagPipeline : IRagPipeline
{
    private const string AgentInstructions = """
        You are an enterprise copilot that answers questions for the current tenant.
        Use the available tools to gather facts before answering:
        - Inventory tools query the tenant's orders and customers in SQL.
        - Shipments tools query delivery status through the shipments API.
        - Knowledge tools search the tenant's indexed documents (policies, runbooks, platform docs).
        Call every tool you need, combine the results and answer concisely with concrete values.
        Never guess tenant data; if tools return nothing, say so.
        """;

    private const string RefinementInstructions = """
        [[REFINE]] You refine an enterprise assistant's draft answer using ONLY the collected evidence.
        Remove any claim that is not supported by the evidence and keep all concrete facts (order numbers,
        shipment statuses, tracking numbers, monetary amounts, policy statements). Be concise.
        """;

    private readonly IChatClient _chatClient;
    private readonly ITenantContext _tenantContext;
    private readonly KnowledgePlugin _knowledgePlugin;
    private readonly InventoryPlugin _inventoryPlugin;
    private readonly ShipmentsPlugin _shipmentsPlugin;
    private readonly SelfVerifier _selfVerifier;
    private readonly AgenticRagOptions _options;
    private readonly ILogger<AgenticRagPipeline> _logger;

    public AgenticRagPipeline(
        IChatClient chatClient,
        ITenantContext tenantContext,
        KnowledgePlugin knowledgePlugin,
        InventoryPlugin inventoryPlugin,
        ShipmentsPlugin shipmentsPlugin,
        SelfVerifier selfVerifier,
        IOptions<AgenticRagOptions> options,
        ILogger<AgenticRagPipeline> logger)
    {
        _chatClient = chatClient;
        _tenantContext = tenantContext;
        _knowledgePlugin = knowledgePlugin;
        _inventoryPlugin = inventoryPlugin;
        _shipmentsPlugin = shipmentsPlugin;
        _selfVerifier = selfVerifier;
        _options = options.Value;
        _logger = logger;
    }

    public RagArchitectureKind Architecture => RagArchitectureKind.Agentic;

    public async Task<RagAnswer> AskAsync(RagQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Question);

        var tenantId = _tenantContext.TenantId;
        var tools = BuildTools();
        var toolNames = tools.OfType<AIFunction>().Select(t => t.Name).ToList();

        var steps = new List<string>
        {
            $"Tenant '{tenantId}' resolved server-side (never from the request body).",
            $"Created Agent Framework agent '{_options.AgentName}' with {tools.Count} tools: {string.Join(", ", toolNames)}."
        };

        var agent = _chatClient.AsAIAgent(
            instructions: AgentInstructions,
            name: _options.AgentName,
            description: "Agentic RAG enterprise copilot with SQL, vector and REST plugins.",
            tools: tools);

        var session = await agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false);
        var response = await agent
            .RunAsync(query.Question, session, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var draftAnswer = response.Text;
        var messages = response.Messages;
        var toolCalls = messages
            .SelectMany(m => m.Contents)
            .OfType<Microsoft.Extensions.AI.FunctionCallContent>()
            .ToList();
        var toolResults = messages
            .SelectMany(m => m.Contents)
            .OfType<Microsoft.Extensions.AI.FunctionResultContent>()
            .ToList();

        var callNamesById = toolCalls
            .GroupBy(c => c.CallId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);

        var calledNames = toolCalls.Select(c => c.Name).Distinct(StringComparer.Ordinal).ToList();
        steps.Add(calledNames.Count == 0
            ? "The agent answered without invoking any tool."
            : $"Automatic tool calling invoked: {string.Join(", ", calledNames)}.");

        var evidence = new List<string>();
        var citations = new List<Citation>();
        foreach (var result in toolResults)
        {
            var callName = callNamesById.GetValueOrDefault(result.CallId, "tool");
            var text = ResultToString(result.Result);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            evidence.Add($"{callName}: {text}");
            citations.Add(new Citation(
                SourceId: callName,
                Title: DescribeTool(callName),
                Snippet: Truncate(text, _options.CitationSnippetLength),
                Score: null,
                Kind: ClassifyTool(callName)));
        }

        var finalAnswer = draftAnswer;
        bool? verified = null;
        string? verificationNotes = null;
        double? confidence = null;

        if (_options.EnableSelfVerification)
        {
            var verification = await _selfVerifier
                .VerifyAsync(query.Question, draftAnswer, evidence, cancellationToken)
                .ConfigureAwait(false);

            verified = verification.IsSupported;
            confidence = Math.Clamp(verification.Confidence, 0d, 1d);

            if (verification.IsSupported)
            {
                finalAnswer = string.IsNullOrWhiteSpace(verification.RefinedAnswer)
                    ? draftAnswer
                    : verification.RefinedAnswer;
                verificationNotes = verification.Issues.Count == 0
                    ? $"Self-verification passed (confidence {confidence:P0})."
                    : $"Self-verification passed with notes: {string.Join(" ", verification.Issues)}";
                steps.Add($"Self-verification passed (confidence {confidence:P0}); answer accepted.");
            }
            else
            {
                steps.Add("Self-verification flagged unsupported claims; refining the answer from collected evidence.");

                var refinementMessages = new List<ChatMessage>
                {
                    new(ChatRole.System, RefinementInstructions),
                    new(ChatRole.User, BuildRefinementPrompt(query.Question, draftAnswer, evidence))
                };

                var refinedResponse = await _chatClient
                    .GetResponseAsync(refinementMessages, new ChatOptions { Temperature = 0f }, cancellationToken)
                    .ConfigureAwait(false);

                var refinedText = refinedResponse.Text;
                finalAnswer = !string.IsNullOrWhiteSpace(refinedText)
                    ? refinedText
                    : !string.IsNullOrWhiteSpace(verification.RefinedAnswer)
                        ? verification.RefinedAnswer!
                        : draftAnswer;

                verificationNotes = verification.Issues.Count > 0
                    ? string.Join(" ", verification.Issues) + " The answer was refined using only the collected evidence."
                    : "The draft answer was refined using only the collected evidence.";
                steps.Add("Refined answer generated from collected evidence.");
            }
        }
        else
        {
            steps.Add("Self-verification is disabled in configuration.");
        }

        steps.Add("Final answer produced.");

        _logger.LogInformation(
            "Agentic RAG answered for tenant {TenantId}: tools={ToolCount}, verified={Verified}.",
            tenantId,
            calledNames.Count,
            verified);

        return new RagAnswer
        {
            Answer = finalAnswer,
            Architecture = RagArchitectureKind.Agentic,
            Citations = citations,
            Steps = steps,
            Evidence = evidence,
            Confidence = confidence,
            Verified = verified,
            VerificationNotes = verificationNotes
        };
    }

    private List<AITool> BuildTools()
    {
        var kernelBuilder = Kernel.CreateBuilder();
        kernelBuilder.Services.AddLogging();
        var kernel = kernelBuilder.Build();

        var plugins = new[]
        {
            KernelPluginFactory.CreateFromObject(_knowledgePlugin, "Knowledge"),
            KernelPluginFactory.CreateFromObject(_inventoryPlugin, "Inventory"),
            KernelPluginFactory.CreateFromObject(_shipmentsPlugin, "Shipments")
        };

        return plugins
            .SelectMany(plugin => plugin.AsAIFunctions(kernel))
            .Cast<AITool>()
            .ToList();
    }

    private static string BuildRefinementPrompt(string question, string draftAnswer, List<string> evidence)
    {
        var evidenceBlock = evidence.Count == 0
            ? "(no evidence collected)"
            : string.Join("\n", evidence.Select(e => $"- {e}"));

        return $"Question: {question}\nDraft answer: {draftAnswer}\nEvidence:\n{evidenceBlock}";
    }

    private static string ResultToString(object? result) => result switch
    {
        null => string.Empty,
        string s => s,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString() ?? string.Empty,
        JsonElement element => element.GetRawText(),
        _ => result.ToString() ?? string.Empty
    };

    private static string DescribeTool(string callName)
    {
        if (callName.Contains("shipment", StringComparison.OrdinalIgnoreCase))
        {
            return "Shipments API (REST)";
        }

        if (callName.Contains("order", StringComparison.OrdinalIgnoreCase) ||
            callName.Contains("customer", StringComparison.OrdinalIgnoreCase))
        {
            return "Operations database (EF Core / SQL)";
        }

        if (callName.Contains("knowledge", StringComparison.OrdinalIgnoreCase) ||
            callName.Contains("search_documents", StringComparison.OrdinalIgnoreCase))
        {
            return "Knowledge base (VectorData / Qdrant)";
        }

        return callName;
    }

    private static string ClassifyTool(string callName)
    {
        if (callName.Contains("shipment", StringComparison.OrdinalIgnoreCase))
        {
            return "rest";
        }

        if (callName.Contains("order", StringComparison.OrdinalIgnoreCase) ||
            callName.Contains("customer", StringComparison.OrdinalIgnoreCase))
        {
            return "sql";
        }

        return "vector";
    }

    private static string Truncate(string value, int maxLength) =>
        string.IsNullOrEmpty(value) || value.Length <= maxLength ? value : value[..maxLength].TrimEnd() + "…";
}
