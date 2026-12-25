using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using RagArchitecture.Evaluation.Scenarios;

namespace RagArchitecture.Tests;

public sealed class RagApiFactory : WebApplicationFactory<Program>
{
    public string RootDirectory { get; } = Path.Combine(Path.GetTempPath(), "rag-api-tests", Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(RootDirectory);
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Operations"] = $"Data Source={Path.Combine(RootDirectory, "operations.db")}",
                ["AI:Provider"] = "Fake",
                ["AI:EnableCaching"] = "false",
                ["AI:EnableOpenTelemetry"] = "false",
                ["AI:MaxRetries"] = "0",
                ["AI:BaseDelayMilliseconds"] = "1",
                ["Storage:VectorStore"] = "InMemory",
                ["Storage:GraphStore"] = "InMemory",
                ["Storage:AllowInMemoryFallback"] = "true",
                ["Evaluation:ReportsDirectory"] = Path.Combine(RootDirectory, "evaluation-reports"),
                ["Evaluation:ExecutionName"] = "api-evaluation",
                ["Tenants:Items:0:TenantId"] = "acme",
                ["Tenants:Items:0:DisplayName"] = "Acme Retail",
                ["Tenants:Items:0:ApiKey"] = "acme-demo-key",
                ["Tenants:Items:1:TenantId"] = "globex",
                ["Tenants:Items:1:DisplayName"] = "Globex Corp",
                ["Tenants:Items:1:ApiKey"] = "globex-demo-key",
                ["Admin:ApiKey"] = "rag-admin-key",
                ["Observability:EnableConsoleExporter"] = "false",
                ["Startup:SeedOnStart"] = "true",
                ["Logging:LogLevel:Default"] = "Warning",
                ["Logging:LogLevel:Microsoft.AspNetCore"] = "Warning",
                ["Logging:LogLevel:Microsoft.EntityFrameworkCore"] = "Warning"
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
        {
            return;
        }

        try
        {
            if (Directory.Exists(RootDirectory))
            {
                Directory.Delete(RootDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temp directory.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of the temp directory.
        }
    }
}

public sealed class ApiTests
{
    private const string AcmeKey = "acme-demo-key";
    private const string GlobexKey = "globex-demo-key";
    private const string AdminKey = "rag-admin-key";

    private static HttpRequestMessage PostJson(string path, object body, string? apiKey = null, string? adminKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        if (apiKey is not null)
        {
            request.Headers.Add("X-Api-Key", apiKey);
        }

        if (adminKey is not null)
        {
            request.Headers.Add("X-Admin-Key", adminKey);
        }

        return request;
    }

    [Fact]
    public async Task Health_endpoint_reports_fake_provider_and_in_memory_backends_after_startup_seeding()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        var health = await client.GetFromJsonAsync<JsonElement>("/health");

        Assert.Equal("ok", health.GetProperty("status").GetString());
        Assert.Equal("Fake", health.GetProperty("aiProvider").GetString());
        Assert.Equal("InMemory", health.GetProperty("vectorBackend").GetString());
        Assert.Equal("InMemory", health.GetProperty("graphBackend").GetString());
    }

    [Fact]
    public async Task Health_live_and_ready_endpoints_report_ok_for_working_service()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        var live = await client.GetFromJsonAsync<JsonElement>("/health/live");
        Assert.Equal("alive", live.GetProperty("status").GetString());

        var readyResponse = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);
        var ready = await readyResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(ready.GetProperty("ready").GetBoolean());
        Assert.Equal("ok", ready.GetProperty("status").GetString());
        Assert.Equal("ok", ready.GetProperty("database").GetString());
        Assert.Equal("Fake", ready.GetProperty("aiProvider").GetString());
        Assert.Equal("InMemory", ready.GetProperty("vectorBackend").GetString());
        Assert.Equal("InMemory", ready.GetProperty("graphBackend").GetString());
        Assert.Equal(0, ready.GetProperty("warnings").GetArrayLength());
    }

    [Fact]
    public async Task Health_reports_degraded_when_storage_falls_back_to_in_memory()
    {
        await using var baseFactory = new RagApiFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:VectorStore"] = "Qdrant",
                    ["Storage:QdrantHost"] = "127.0.0.1",
                    ["Storage:QdrantPort"] = "1",
                    ["Storage:GraphStore"] = "Neo4j",
                    ["Storage:Neo4jUri"] = "bolt://127.0.0.1:1",
                    ["Storage:AllowInMemoryFallback"] = "true",
                    ["Storage:ProbeTimeoutSeconds"] = "1",
                    ["Logging:LogLevel:RagArchitecture.ClassicRag.Storage.VectorDataKnowledgeChunkStore"] = "Critical",
                    ["Logging:LogLevel:RagArchitecture.GraphRag.Stores.Neo4jGraphStore"] = "Critical",
                    ["Logging:LogLevel:RagArchitecture.Api.Startup.RagStartupSeeder"] = "Critical"
                });
            });
        });
        using var client = factory.CreateClient();

        var health = await client.GetFromJsonAsync<JsonElement>("/health");
        Assert.Equal("degraded", health.GetProperty("status").GetString());
        Assert.Equal("Qdrant", health.GetProperty("vectorStore").GetString());
        Assert.Equal("Neo4j", health.GetProperty("graphStore").GetString());
        Assert.Equal("InMemory", health.GetProperty("vectorBackend").GetString());
        Assert.Equal("InMemory", health.GetProperty("graphBackend").GetString());
        Assert.True(health.GetProperty("warnings").GetArrayLength() >= 2);

        var readyResponse = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);
        var ready = await readyResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(ready.GetProperty("ready").GetBoolean());
        Assert.Equal("degraded", ready.GetProperty("status").GetString());
        Assert.True(ready.GetProperty("warnings").GetArrayLength() >= 2);
    }

    [Fact]
    public async Task Ask_endpoint_requires_a_valid_api_key_and_never_accepts_tenant_from_the_body()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        var unauthorized = await client.PostAsync(
            "/api/rag/ask",
            new StringContent("""{"question":"How long are payment records retained?"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        var wrongKey = await client.SendAsync(PostJson(
            "/api/rag/ask",
            new { question = "How long are payment records retained?" },
            apiKey: "not-a-real-key"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKey.StatusCode);

        // A malicious body tries to override TenantId; the server ignores it and uses the key's tenant.
        var request = PostJson(
            "/api/rag/ask",
            new { question = "How long are payment records retained in the EU region?", tenantId = "globex" },
            apiKey: AcmeKey);
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("acme", response.Headers.GetValues("X-Resolved-Tenant").Single());
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Classic", payload.GetProperty("architecture").GetString());
        Assert.Contains("seven years", payload.GetProperty("answer").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.All(payload.GetProperty("citations").EnumerateArray(), c =>
            Assert.StartsWith("doc-acme-", c.GetProperty("sourceId").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Router_endpoint_routes_to_classic_graph_and_agentic_and_returns_route_metadata()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        var classic = await (await client.SendAsync(PostJson(
                "/api/rag/ask",
                new { question = "How long does Acme Retail Premium Support take to respond to critical incidents?" },
                apiKey: AcmeKey)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Classic", classic.GetProperty("architecture").GetString());
        Assert.Equal("Classic", classic.GetProperty("routing").GetProperty("selected").GetString());
        Assert.Equal("llm-router", classic.GetProperty("routing").GetProperty("strategy").GetString());

        var graph = await (await client.SendAsync(PostJson(
                "/api/rag/ask",
                new { question = "Which companies use Helios Database?" },
                apiKey: AcmeKey)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Graph", graph.GetProperty("architecture").GetString());
        Assert.Equal("Graph", graph.GetProperty("routing").GetProperty("selected").GetString());
        Assert.Contains("Helios Database", graph.GetProperty("answer").GetString(), StringComparison.OrdinalIgnoreCase);

        var agentic = await (await client.SendAsync(PostJson(
                "/api/rag/ask",
                new { question = "What is the status of order 1001 and its shipment?" },
                apiKey: AcmeKey)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Agentic", agentic.GetProperty("architecture").GetString());
        Assert.True(agentic.GetProperty("verified").GetBoolean());
        Assert.Contains("DHL-ACME-1001", agentic.GetProperty("answer").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(agentic.GetProperty("citations").EnumerateArray(), c =>
            c.GetProperty("kind").GetString() == "rest" && c.GetProperty("sourceId").GetString()!.Contains("shipment", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Explicit_architecture_endpoints_dispatch_to_their_pipeline()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        var classic = await (await client.SendAsync(PostJson(
                "/api/rag/classic/ask",
                new { question = "How long does Acme Retail Premium Support take to respond to critical incidents?" },
                apiKey: AcmeKey)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Classic", classic.GetProperty("architecture").GetString());
        Assert.Contains("one hour", classic.GetProperty("answer").GetString(), StringComparison.OrdinalIgnoreCase);

        var graph = await (await client.SendAsync(PostJson(
                "/api/rag/graph/ask",
                new { question = "Which companies use Helios Database?" },
                apiKey: GlobexKey)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Graph", graph.GetProperty("architecture").GetString());
        Assert.Contains("Globex", graph.GetProperty("answer").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Acme", graph.GetProperty("answer").GetString(), StringComparison.OrdinalIgnoreCase);

        var agentic = await (await client.SendAsync(PostJson(
                "/api/rag/agentic/ask",
                new { question = "Track shipment for order 2002" },
                apiKey: GlobexKey)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Agentic", agentic.GetProperty("architecture").GetString());
        Assert.True(agentic.GetProperty("verified").GetBoolean());
        Assert.Contains("FDX-GLBX-2002", agentic.GetProperty("answer").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Acme", agentic.GetProperty("answer").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Globex_cannot_read_acme_order_or_shipment_through_the_agentic_endpoint()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        var response = await client.SendAsync(PostJson(
            "/api/rag/agentic/ask",
            new { question = "What is the status of order 1001 and its shipment?" },
            apiKey: GlobexKey));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Acme Retail", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DHL-ACME-1001", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("60,000", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Helios Database Enterprise License", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Missing_question_returns_bad_request()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        var response = await client.SendAsync(PostJson("/api/rag/ask", new { question = "   " }, apiKey: AcmeKey));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Ask_endpoints_enforce_question_length_and_topK_limits()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        var tooLong = await client.SendAsync(PostJson(
            "/api/rag/ask",
            new { question = new string('a', 2001) },
            apiKey: AcmeKey));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        var tooLongBody = await tooLong.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("2000", tooLongBody.GetProperty("error").GetString(), StringComparison.Ordinal);

        var directTooLong = await client.SendAsync(PostJson(
            "/api/rag/classic/ask",
            new { question = new string('a', 2001) },
            apiKey: AcmeKey));
        Assert.Equal(HttpStatusCode.BadRequest, directTooLong.StatusCode);

        var zeroTopK = await client.SendAsync(PostJson(
            "/api/rag/ask",
            new { question = "How long are payment records retained?", topK = 0 },
            apiKey: AcmeKey));
        Assert.Equal(HttpStatusCode.BadRequest, zeroTopK.StatusCode);

        var hugeTopK = await client.SendAsync(PostJson(
            "/api/rag/agentic/ask",
            new { question = "Track shipment for order 1002", topK = 21 },
            apiKey: AcmeKey));
        Assert.Equal(HttpStatusCode.BadRequest, hugeTopK.StatusCode);

        var accepted = await client.SendAsync(PostJson(
            "/api/rag/ask",
            new { question = new string('a', 2000), topK = 20 },
            apiKey: AcmeKey));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Fact]
    public async Task Evaluation_rejects_unsafe_execution_names()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        foreach (var name in new[] { "../escape", "nested/path", "nested\\path", "bad name", "..", "a.b" })
        {
            var response = await client.SendAsync(PostJson(
                "/api/evaluation/run",
                new { executionName = name },
                adminKey: AdminKey));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains("executionName", payload.GetProperty("error").GetString(), StringComparison.Ordinal);
        }

        var reportsDirectory = Path.Combine(factory.RootDirectory, "evaluation-reports");
        Assert.False(Directory.Exists(reportsDirectory), "Rejected execution names must not create report directories.");
    }

    [Fact]
    public async Task Admin_endpoints_require_admin_key_and_reindex_and_evaluation_work()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        // No admin key -> 401 even if a valid tenant key is supplied.
        var forbiddenReindex = await client.SendAsync(PostJson("/api/admin/reindex", new { }, apiKey: AcmeKey));
        Assert.Equal(HttpStatusCode.Unauthorized, forbiddenReindex.StatusCode);

        var forbiddenEvaluation = await client.SendAsync(PostJson("/api/evaluation/run", new { }, apiKey: AcmeKey));
        Assert.Equal(HttpStatusCode.Unauthorized, forbiddenEvaluation.StatusCode);

        // Re-index all tenants.
        var reindexResponse = await client.SendAsync(PostJson("/api/admin/reindex", new { }, adminKey: AdminKey));
        Assert.Equal(HttpStatusCode.OK, reindexResponse.StatusCode);
        var reindex = await reindexResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("InMemory", reindex.GetProperty("vectorBackend").GetString());
        Assert.Equal("InMemory", reindex.GetProperty("graphBackend").GetString());
        var tenants = reindex.GetProperty("tenants").EnumerateArray().ToList();
        Assert.Equal(2, tenants.Count);
        Assert.All(tenants, t =>
        {
            Assert.True(t.GetProperty("documentCount").GetInt32() > 0);
            Assert.True(t.GetProperty("vectorChunks").GetInt32() > 0);
            Assert.True(t.GetProperty("graphFacts").GetInt32() > 0);
        });

        // Re-index a single tenant.
        var single = await (await client.SendAsync(PostJson("/api/admin/reindex", new { tenantId = "globex" }, adminKey: AdminKey)))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(single.GetProperty("tenants").EnumerateArray());
        Assert.Equal("globex", single.GetProperty("tenants")[0].GetProperty("tenantId").GetString());

        // Evaluation run.
        var evaluationResponse = await client.SendAsync(PostJson("/api/evaluation/run", new { executionName = "api-test-eval" }, adminKey: AdminKey));
        Assert.Equal(HttpStatusCode.OK, evaluationResponse.StatusCode);
        var evaluation = await evaluationResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(RagEvaluationScenarios.All.Count, evaluation.GetProperty("scenarioCount").GetInt32());
        Assert.Equal(RagEvaluationScenarios.All.Count, evaluation.GetProperty("architectureMatchCount").GetInt32());
        var htmlPath = evaluation.GetProperty("htmlReportPath").GetString();
        var jsonPath = evaluation.GetProperty("jsonReportPath").GetString();
        Assert.True(File.Exists(htmlPath), $"Expected HTML report at {htmlPath}");
        Assert.True(File.Exists(jsonPath), $"Expected JSON report at {jsonPath}");
    }

    [Fact]
    public async Task OpenApi_document_describes_the_rag_endpoints()
    {
        await using var factory = new RagApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("/api/rag/ask", content, StringComparison.Ordinal);
        Assert.Contains("/api/rag/agentic/ask", content, StringComparison.Ordinal);
        Assert.Contains("/api/admin/reindex", content, StringComparison.Ordinal);
    }
}
