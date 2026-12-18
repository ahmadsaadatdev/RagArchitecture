using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RagArchitecture.AgenticRag.Verification;
using RagArchitecture.Ai.Fake;
using RagArchitecture.Ai.Providers;
using RagArchitecture.Ai.Routing;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;
using RagArchitecture.Core.Routing;
using RagArchitecture.Tests.Infrastructure;

namespace RagArchitecture.Tests;

public sealed class PipelineTests
{
    // ---------------------------------------------------------------- Classic RAG

    [Fact]
    public async Task Classic_rag_answers_from_tenant_documents_with_numbered_citations()
    {
        await using var host = await RagTestHost.CreateAsync();

        var answer = await host.AsTenantAsync("acme", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Classic).AskAsync(
                new RagQuery("How long does Acme Retail Premium Support take to respond to critical incidents?")));

        Assert.Equal(RagArchitectureKind.Classic, answer.Architecture);
        Assert.Contains("one hour", answer.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(answer.Citations);
        Assert.Contains(answer.Citations, c => c.SourceId == "doc-acme-support-policy" && c.Kind == "document");
        Assert.Equal(1, answer.Citations[0].Index);
        Assert.Contains(answer.Steps, s => s.Contains("Tenant 'acme'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Classic_rag_isolates_tenants_with_similar_vocabulary()
    {
        await using var host = await RagTestHost.CreateAsync();

        var acme = await host.AsTenantAsync("acme", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Classic).AskAsync(
                new RagQuery("How long are payment records retained in the EU region?")));

        var globex = await host.AsTenantAsync("globex", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Classic).AskAsync(
                new RagQuery("How long are payment records retained in the EU region?")));

        Assert.Contains("seven years", acme.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.All(acme.Citations, c => Assert.StartsWith("doc-acme-", c.SourceId));

        // Globex has no payment-retention document: zero citations and no leaked Acme facts.
        Assert.DoesNotContain(globex.Citations, c => c.SourceId.StartsWith("doc-acme-", StringComparison.Ordinal));
        Assert.DoesNotContain("seven years", globex.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("seven years", string.Join("\n", globex.Evidence), StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- Graph RAG

    [Fact]
    public async Task Graph_rag_answers_with_connected_facts_and_graph_citations()
    {
        await using var host = await RagTestHost.CreateAsync();

        var answer = await host.AsTenantAsync("acme", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Graph).AskAsync(
                new RagQuery("Which companies use Helios Database?")));

        Assert.Equal(RagArchitectureKind.Graph, answer.Architecture);
        Assert.NotEmpty(answer.Citations);
        Assert.All(answer.Citations, c => Assert.Equal("graph", c.Kind));
        Assert.Contains(answer.Citations, c => c.Snippet.Contains("Acme Retail", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Helios Database", answer.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(answer.Steps, s => s.Contains("Graph traversal returned", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Graph_rag_never_returns_another_tenants_facts()
    {
        await using var host = await RagTestHost.CreateAsync();

        var acme = await host.AsTenantAsync("acme", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Graph).AskAsync(
                new RagQuery("Which companies use Helios Database?")));

        var globex = await host.AsTenantAsync("globex", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Graph).AskAsync(
                new RagQuery("Which companies use Helios Database?")));

        Assert.Contains(acme.Citations, c => c.Snippet.Contains("Acme Retail", StringComparison.OrdinalIgnoreCase) || c.Title.Contains("Acme Retail", StringComparison.OrdinalIgnoreCase));

        Assert.NotEmpty(globex.Citations);
        Assert.All(globex.Citations, c => Assert.StartsWith("doc-globex-", c.SourceId));
        Assert.DoesNotContain(globex.Citations, c => c.Snippet.Contains("Acme Retail", StringComparison.OrdinalIgnoreCase) || c.Title.Contains("Acme Retail", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("Acme Retail", globex.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Globex", globex.Answer, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- Agentic RAG

    [Fact]
    public async Task Agentic_rag_calls_sql_and_rest_tools_and_self_verifies_the_answer()
    {
        await using var host = await RagTestHost.CreateAsync();

        var answer = await host.AsTenantAsync("acme", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Agentic).AskAsync(
                new RagQuery("What is the status of order 1001 and its shipment?")));

        Assert.Equal(RagArchitectureKind.Agentic, answer.Architecture);
        Assert.True(answer.Verified);
        Assert.InRange(answer.Confidence ?? 0, 0.85, 1.0);
        Assert.Contains("1001", answer.Answer, StringComparison.Ordinal);
        Assert.Contains("DHL", answer.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(answer.Citations, c => c.Kind == "sql" && c.SourceId.Contains("order", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(answer.Citations, c => c.Kind == "rest" && c.SourceId.Contains("shipment", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(answer.Steps, s => s.Contains("Automatic tool calling invoked", StringComparison.Ordinal));
        Assert.Contains(answer.Steps, s => s.Contains("Self-verification passed", StringComparison.Ordinal));
        Assert.DoesNotContain(answer.Citations, c => c.Snippet.Contains("Globex", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Agentic_rag_can_search_the_tenants_vector_knowledge_base_through_its_plugin()
    {
        await using var host = await RagTestHost.CreateAsync();

        var answer = await host.AsTenantAsync("globex", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Agentic).AskAsync(
                new RagQuery("What does the Globex security policy say about multi-factor authentication?")));

        Assert.True(answer.Verified);
        Assert.Contains(answer.Citations, c => c.Kind == "vector" && c.SourceId.Contains("knowledge", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("multi-factor", answer.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Acme", answer.Answer, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Self_verifier_rejects_an_unsupported_draft_and_proposes_an_evidence_grounded_answer()
    {
        await using var host = await RagTestHost.CreateAsync(seed: false);
        var chatClient = host.Services.GetRequiredService<IChatClient>();
        var verifier = new SelfVerifier(chatClient);

        var rejected = await verifier.VerifyAsync(
            "What is the status of order 1001?",
            "Order 1001 was cancelled and shipped by carrier Pigeon Express for $1,000,000.",
            ["get_orders: Order 1001 — Acme Retail: 5 x Helios Database Enterprise License, total $60,000, status Paid, ordered 2026-11-02."]);

        Assert.False(rejected.IsSupported);
        Assert.NotEmpty(rejected.Issues);
        Assert.Contains("1001", rejected.RefinedAnswer, StringComparison.Ordinal);
        Assert.DoesNotContain("Pigeon", rejected.RefinedAnswer, StringComparison.OrdinalIgnoreCase);

        var accepted = await verifier.VerifyAsync(
            "What is the status of order 1001?",
            "Order 1001 is Paid, total $60,000, for 5 x Helios Database Enterprise License.",
            ["get_orders: Order 1001 — Acme Retail: 5 x Helios Database Enterprise License, total $60,000, status Paid, ordered 2026-11-02."]);

        Assert.True(accepted.IsSupported);
    }

    [Fact]
    public async Task Agentic_rag_without_self_verification_skips_the_verification_stage()
    {
        await using var host = await RagTestHost.CreateAsync(new Dictionary<string, string?>
        {
            ["AgenticRag:EnableSelfVerification"] = "false"
        });

        var answer = await host.AsTenantAsync("acme", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Agentic).AskAsync(
                new RagQuery("Track shipment for order 1002")));

        Assert.Null(answer.Verified);
        Assert.Null(answer.VerificationNotes);
        Assert.Contains("UPS-ACME-1002", answer.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(answer.Steps, s => s.Contains("Self-verification is disabled", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- Router

    [Theory]
    [InlineData("How long does Acme Retail Premium Support take to respond to critical incidents?", RagArchitectureKind.Classic)]
    [InlineData("Which companies use Helios Database and how are they connected?", RagArchitectureKind.Graph)]
    [InlineData("What is the status of order 1001 and its shipment?", RagArchitectureKind.Agentic)]
    public async Task Router_selects_the_right_architecture_and_records_its_decision(string question, RagArchitectureKind expected)
    {
        await using var host = await RagTestHost.CreateAsync();

        var answer = await host.AsTenantAsync("acme", sp =>
            sp.GetRequiredService<IRagRouter>().AnswerAsync(new RagQuery(question)));

        Assert.Equal(expected, answer.Architecture);
        Assert.NotNull(answer.Routing);
        Assert.Equal(expected, answer.Routing!.Selected);
        Assert.Equal("llm-router", answer.Routing.Strategy);
        Assert.InRange(answer.Routing.Confidence, 0.5, 1.0);
        Assert.False(string.IsNullOrWhiteSpace(answer.Routing.Reasoning));
    }

    [Fact]
    public async Task Router_falls_back_to_deterministic_heuristics_when_the_llm_fails()
    {
        var pipelines = new IRagPipeline[]
        {
            new StubPipeline(RagArchitectureKind.Classic),
            new StubPipeline(RagArchitectureKind.Graph),
            new StubPipeline(RagArchitectureKind.Agentic)
        };
        var router = new RagRouter(new ThrowingChatClient(), pipelines, Microsoft.Extensions.Logging.Abstractions.NullLogger<RagRouter>.Instance);

        var decision = await router.RouteAsync(new RagQuery("Track shipment for order 1001"));

        Assert.Equal(RagArchitectureKind.Agentic, decision.Selected);
        Assert.Equal("heuristic-fallback", decision.Strategy);
        Assert.Equal(RoutingHeuristics.Classify("Track shipment for order 1001").Selected, decision.Selected);
    }

    [Fact]
    public void Heuristic_rules_cover_relationship_and_live_data_signals()
    {
        Assert.Equal(RagArchitectureKind.Graph, RoutingHeuristics.Classify("How is Acme Retail connected to Helios Database?").Selected);
        Assert.Equal(RagArchitectureKind.Graph, RoutingHeuristics.Classify("Show dependencies between Helios Database and other services").Selected);
        Assert.Equal(RagArchitectureKind.Agentic, RoutingHeuristics.Classify("List all orders for Acme Retail and their tracking status").Selected);
        Assert.Equal(RagArchitectureKind.Agentic, RoutingHeuristics.Classify("Reconcile invoices with shipments for last month").Selected);
        Assert.Equal(RagArchitectureKind.Classic, RoutingHeuristics.Classify("What is the retention policy for audit logs?").Selected);
    }

    // ---------------------------------------------------------------- Provider swap

    [Fact]
    public async Task Switching_to_the_OpenAI_provider_is_a_single_line_and_requires_an_api_key()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:Provider"] = "OpenAI",
                ["AI:ApiKey"] = null!,
                ["AI:EnableCaching"] = "false",
                ["AI:EnableOpenTelemetry"] = "false",
                ["AI:MaxRetries"] = "0"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRagAi(configuration);
        await using var provider = services.BuildServiceProvider();

        var exception = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IChatClient>());
        Assert.Contains("AI:ApiKey", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fake_provider_is_the_default_and_registers_chat_and_embedding_clients()
    {
        await using var host = await RagTestHost.CreateAsync(seed: false);

        Assert.NotNull(host.Services.GetRequiredService<IChatClient>());
        Assert.NotNull(host.Services.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>());
        Assert.NotNull(host.Services.GetRequiredService<FakeChatClient>());
    }

    private sealed class StubPipeline(RagArchitectureKind architecture) : IRagPipeline
    {
        public RagArchitectureKind Architecture => architecture;

        public Task<RagAnswer> AskAsync(RagQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RagAnswer { Answer = architecture.ToString(), Architecture = architecture });
    }

    private sealed class ThrowingChatClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("provider unavailable");

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("provider unavailable");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

internal static class PipelineTestExtensions
{
    public static IRagPipeline AsArchitecture(this IEnumerable<IRagPipeline> pipelines, RagArchitectureKind architecture) =>
        pipelines.First(p => p.Architecture == architecture);
}
