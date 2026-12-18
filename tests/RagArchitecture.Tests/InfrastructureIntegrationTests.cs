using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using RagArchitecture.ClassicRag.Storage;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;
using RagArchitecture.GraphRag.Stores;
using RagArchitecture.Tests.Infrastructure;

namespace RagArchitecture.Tests;

/// <summary>Runs only when a real Qdrant gRPC endpoint is reachable (otherwise the test is skipped).</summary>
public sealed class QdrantFactAttribute : FactAttribute
{
    public QdrantFactAttribute()
    {
        if (!InfrastructureProbe.IsQdrantReachable())
        {
            Skip = $"Qdrant is not reachable at {InfrastructureProbe.QdrantHost}:{InfrastructureProbe.QdrantPort}. Run 'docker compose up -d qdrant' and re-run the tests.";
        }
    }
}

/// <summary>Runs only when a real Neo4j Bolt endpoint is reachable (otherwise the test is skipped).</summary>
public sealed class Neo4jFactAttribute : FactAttribute
{
    public Neo4jFactAttribute()
    {
        if (!InfrastructureProbe.IsNeo4jReachable())
        {
            Skip = $"Neo4j is not reachable at {InfrastructureProbe.Neo4jUri}. Run 'docker compose up -d neo4j' and re-run the tests.";
        }
    }
}

internal static class InfrastructureProbe
{
    public static string QdrantHost => Environment.GetEnvironmentVariable("RAG_QDRANT_HOST") ?? "127.0.0.1";

    public static int QdrantPort => int.TryParse(Environment.GetEnvironmentVariable("RAG_QDRANT_PORT"), out var port) ? port : 6334;

    public static string Neo4jUri => Environment.GetEnvironmentVariable("RAG_NEO4J_URI") ?? "bolt://127.0.0.1:7687";

    public static bool IsQdrantReachable() => TcpProbe(QdrantHost, QdrantPort);

    public static bool IsNeo4jReachable()
    {
        var uri = new Uri(Neo4jUri);
        return TcpProbe(uri.Host, uri.Port > 0 ? uri.Port : 7687);
    }

    private static bool TcpProbe(string host, int port)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("RAG_SKIP_INTEGRATION_TESTS"), "1", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using var client = new TcpClient();
            var connect = client.ConnectAsync(host, port);
            return connect.Wait(TimeSpan.FromMilliseconds(500)) && client.Connected;
        }
        catch (Exception ex) when (ex is SocketException or AggregateException or TimeoutException)
        {
            return false;
        }
    }
}

public sealed class InfrastructureIntegrationTests
{
    private static Dictionary<string, string?> QdrantOverrides(string collectionName) => new()
    {
        ["Storage:VectorStore"] = "Qdrant",
        ["Storage:GraphStore"] = "InMemory",
        ["Storage:QdrantHost"] = InfrastructureProbe.QdrantHost,
        ["Storage:QdrantPort"] = InfrastructureProbe.QdrantPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Storage:CollectionName"] = collectionName,
        ["Storage:AllowInMemoryFallback"] = "false",
        ["Storage:ProbeTimeoutSeconds"] = "5"
    };

    private static Dictionary<string, string?> Neo4jOverrides() => new()
    {
        ["Storage:VectorStore"] = "InMemory",
        ["Storage:GraphStore"] = "Neo4j",
        ["Storage:Neo4jUri"] = InfrastructureProbe.Neo4jUri,
        ["Storage:Neo4jUser"] = Environment.GetEnvironmentVariable("RAG_NEO4J_USER") ?? "neo4j",
        ["Storage:Neo4jPassword"] = Environment.GetEnvironmentVariable("RAG_NEO4J_PASSWORD") ?? "rag-password",
        ["Storage:AllowInMemoryFallback"] = "false",
        ["Storage:ProbeTimeoutSeconds"] = "10"
    };

    [QdrantFact]
    public async Task Real_Qdrant_backend_stores_embeddings_and_enforces_tenant_filtering()
    {
        const string collectionName = "rag_integration_chunks";
        await using var host = await RagTestHost.CreateAsync(QdrantOverrides(collectionName));

        using (var scope = host.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IKnowledgeChunkStore>();
            Assert.Equal("Qdrant", store.Backend);
            Assert.Equal(3, await store.CountAsync("acme"));
            Assert.Equal(2, await store.CountAsync("globex"));
        }

        var acme = await host.AsTenantAsync("acme", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Classic).AskAsync(
                new RagQuery("How long does Acme Retail Premium Support take to respond to critical incidents?")));
        Assert.Contains("one hour", acme.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(acme.Citations, c => c.SourceId == "doc-acme-support-policy");

        var globex = await host.AsTenantAsync("globex", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Classic).AskAsync(
                new RagQuery("How long are payment records retained in the EU region?")));
        Assert.DoesNotContain(globex.Citations, c => c.SourceId.StartsWith("doc-acme-", StringComparison.Ordinal));
        Assert.DoesNotContain("seven years", globex.Answer, StringComparison.OrdinalIgnoreCase);

        // Clean up the integration points so repeated runs stay deterministic.
        using (var scope = host.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IKnowledgeChunkStore>();
            await store.DeleteTenantAsync("acme");
            await store.DeleteTenantAsync("globex");
            Assert.Equal(0, await store.CountAsync("acme"));
        }
    }

    [Neo4jFact]
    public async Task Real_Neo4j_backend_stores_cypher_graph_and_enforces_tenant_filtering()
    {
        await using var host = await RagTestHost.CreateAsync(Neo4jOverrides());

        using (var scope = host.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IGraphStore>();
            Assert.Equal("Neo4j", store.Backend);
            Assert.True(await store.CountFactsAsync("acme") > 0);
            Assert.True(await store.CountFactsAsync("globex") > 0);
        }

        var acme = await host.AsTenantAsync("acme", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Graph).AskAsync(
                new RagQuery("Which companies use Helios Database?")));
        Assert.NotEmpty(acme.Citations);
        Assert.All(acme.Citations, c => Assert.Equal("graph", c.Kind));
        Assert.Contains(acme.Citations, c =>
            c.Snippet.Contains("Acme Retail", StringComparison.OrdinalIgnoreCase) ||
            c.Title.Contains("Acme Retail", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Helios Database", acme.Answer, StringComparison.OrdinalIgnoreCase);

        var globex = await host.AsTenantAsync("globex", sp =>
            sp.GetServices<IRagPipeline>().AsArchitecture(RagArchitectureKind.Graph).AskAsync(
                new RagQuery("Which companies use Helios Database?")));
        Assert.NotEmpty(globex.Citations);
        Assert.All(globex.Citations, c => Assert.StartsWith("doc-globex-", c.SourceId));
        Assert.DoesNotContain("Acme Retail", globex.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Globex", globex.Answer, StringComparison.OrdinalIgnoreCase);

        using (var scope = host.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IGraphStore>();
            await store.DeleteTenantAsync("acme");
            await store.DeleteTenantAsync("globex");
            Assert.Equal(0, await store.CountFactsAsync("acme"));
            Assert.Equal(0, await store.CountFactsAsync("globex"));
        }
    }
}
