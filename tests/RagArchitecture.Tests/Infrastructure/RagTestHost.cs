using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RagArchitecture.AgenticRag.Extensions;
using RagArchitecture.Ai.Providers;
using RagArchitecture.Ai.Routing;
using RagArchitecture.ClassicRag.Extensions;
using RagArchitecture.ClassicRag.Indexing;
using RagArchitecture.ClassicRag.Storage;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Options;
using RagArchitecture.Core.Tenancy;
using RagArchitecture.Data;
using RagArchitecture.Data.Seed;
using RagArchitecture.Evaluation.Extensions;
using RagArchitecture.Evaluation.Scenarios;
using RagArchitecture.GraphRag.Extensions;
using RagArchitecture.GraphRag.Indexing;
using RagArchitecture.GraphRag.Stores;

namespace RagArchitecture.Tests.Infrastructure;

/// <summary>
/// Builds the full RAG service graph for tests using the offline Fake AI provider and
/// in-memory vector/graph stores by default. A temp SQLite file holds operational data.
/// </summary>
public sealed class RagTestHost : IAsyncDisposable
{
    private readonly string _dbPath;
    private readonly string? _externalReportsDirectory;

    private RagTestHost(ServiceProvider services, string dbPath, string? externalReportsDirectory)
    {
        Services = services;
        _dbPath = dbPath;
        _externalReportsDirectory = externalReportsDirectory;
    }

    public ServiceProvider Services { get; }

    public static async Task<RagTestHost> CreateAsync(
        Dictionary<string, string?>? overrides = null,
        bool seed = true)
    {
        var id = Guid.NewGuid().ToString("N");
        var dbPath = Path.Combine(Path.GetTempPath(), $"rag-tests-{id}.db");
        var reportsDirectory = Path.Combine(Path.GetTempPath(), "rag-tests-reports", id);
        var externalReportsDir = overrides?.ContainsKey("Evaluation:ReportsDirectory") == true;

        var settings = new Dictionary<string, string?>
        {
            ["AI:Provider"] = "Fake",
            ["AI:EmbeddingDimensions"] = "384",
            ["AI:EnableCaching"] = "false",
            ["AI:EnableOpenTelemetry"] = "false",
            ["AI:MaxRetries"] = "0",
            ["AI:BaseDelayMilliseconds"] = "1",
            ["Storage:VectorStore"] = "InMemory",
            ["Storage:GraphStore"] = "InMemory",
            ["Storage:AllowInMemoryFallback"] = "true",
            ["Storage:CollectionName"] = $"test_chunks_{id}",
            ["Storage:ProbeTimeoutSeconds"] = "1",
            ["Evaluation:ReportsDirectory"] = reportsDirectory,
            ["Evaluation:ExecutionName"] = "test-eval",
            ["Evaluation:EnableResponseCaching"] = "false",
            ["Evaluation:Iterations"] = "1",
            ["ConnectionStrings:Operations"] = $"Data Source={dbPath}",
            ["Tenants:Items:0:TenantId"] = "acme",
            ["Tenants:Items:0:DisplayName"] = "Acme Retail",
            ["Tenants:Items:0:ApiKey"] = "acme-demo-key",
            ["Tenants:Items:1:TenantId"] = "globex",
            ["Tenants:Items:1:DisplayName"] = "Globex Corp",
            ["Tenants:Items:1:ApiKey"] = "globex-demo-key"
        };

        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                settings[key] = value;
            }
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
        services.AddDbContext<OperationsDbContext>(options => options.UseSqlite($"Data Source={dbPath}"));
        services.Configure<TenantsOptions>(configuration.GetSection(TenantsOptions.SectionName));
        services.AddSingleton<ITenantRegistry, TenantRegistry>();
        services.AddScoped<ITenantContext, TenantContext>();
        services.AddSingleton<IKnowledgeDocumentCatalog, SampleDocumentCatalog>();

        services.AddRagAi(configuration);
        services.AddRagRouting();
        services.AddClassicRag(configuration);
        services.AddGraphRag(configuration);
        services.AddAgenticRag(configuration);
        services.AddRagEvaluation(configuration);

        var provider = services.BuildServiceProvider();
        var host = new RagTestHost(provider, dbPath, externalReportsDir ? reportsDirectory : null);

        if (seed)
        {
            await host.SeedAsync().ConfigureAwait(false);
        }

        return host;
    }

    public async Task SeedAsync()
    {
        using var scope = Services.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<OperationsDbContext>();
        await DatabaseSeeder.InitializeAsync(db).ConfigureAwait(false);

        var catalog = services.GetRequiredService<IKnowledgeDocumentCatalog>();
        var registry = services.GetRequiredService<ITenantRegistry>();
        var classicIndexer = services.GetRequiredService<IDocumentIndexer>();
        var graphIndexer = services.GetRequiredService<IGraphIndexer>();

        foreach (var tenant in registry.GetAll())
        {
            var documents = await catalog.GetDocumentsAsync(tenant.TenantId).ConfigureAwait(false);
            await classicIndexer.IndexAsync(tenant.TenantId, documents, replaceExisting: true).ConfigureAwait(false);
            await graphIndexer.IndexAsync(tenant.TenantId, documents, replaceExisting: true).ConfigureAwait(false);
        }
    }

    public async Task<T> AsTenantAsync<T>(string tenantId, Func<IServiceProvider, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        var services = scope.ServiceProvider;
        var tenant = services.GetRequiredService<ITenantRegistry>().GetAll()
            .First(t => string.Equals(t.TenantId, tenantId, StringComparison.OrdinalIgnoreCase));
        services.GetRequiredService<ITenantContext>().Resolve(tenant);
        return await action(services).ConfigureAwait(false);
    }

    public async Task AsTenantAsync(string tenantId, Func<IServiceProvider, Task> action)
    {
        await AsTenantAsync(tenantId, async services =>
        {
            await action(services).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync().ConfigureAwait(false);

        foreach (var path in new[] { _dbPath, _dbPath + "-shm", _dbPath + "-wal" })
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup of temp files.
            }
        }

        if (_externalReportsDirectory is not null && Directory.Exists(_externalReportsDirectory))
        {
            try
            {
                Directory.Delete(_externalReportsDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort cleanup.
            }
        }
    }
}
