using Microsoft.Extensions.DependencyInjection;
using RagArchitecture.ClassicRag.Storage;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Tenancy;
using RagArchitecture.Data;
using RagArchitecture.Data.Seed;
using RagArchitecture.GraphRag.Indexing;
using RagArchitecture.GraphRag.Stores;

namespace RagArchitecture.Api.Startup;

/// <summary>
/// Hosted service that runs once at startup: creates/seeds the SQLite operational database and
/// indexes every tenant's documents into the vector store (Classic RAG) and the knowledge graph (Graph RAG).
/// </summary>
public sealed class RagStartupSeeder : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<RagStartupSeeder> _logger;

    public RagStartupSeeder(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<RagStartupSeeder> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_configuration.GetValue("Startup:SeedOnStart", true))
        {
            _logger.LogInformation("Startup seeding is disabled (Startup:SeedOnStart=false).");
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var services = scope.ServiceProvider;

        var db = services.GetRequiredService<OperationsDbContext>();
        await DatabaseSeeder.InitializeAsync(db, cancellationToken).ConfigureAwait(false);

        var catalog = services.GetRequiredService<IKnowledgeDocumentCatalog>();
        var tenantRegistry = services.GetRequiredService<ITenantRegistry>();
        var classicIndexer = services.GetRequiredService<IDocumentIndexer>();
        var graphIndexer = services.GetRequiredService<IGraphIndexer>();
        var chunkStore = services.GetRequiredService<IKnowledgeChunkStore>();
        var graphStore = services.GetRequiredService<IGraphStore>();

        foreach (var tenant in tenantRegistry.GetAll())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var documents = await catalog.GetDocumentsAsync(tenant.TenantId, cancellationToken).ConfigureAwait(false);
            if (documents.Count == 0)
            {
                continue;
            }

            await classicIndexer
                .IndexAsync(tenant.TenantId, documents, replaceExisting: true, cancellationToken)
                .ConfigureAwait(false);
            await graphIndexer
                .IndexAsync(tenant.TenantId, documents, replaceExisting: true, cancellationToken)
                .ConfigureAwait(false);

            _logger.LogInformation(
                "Startup indexed tenant {TenantId}: {DocumentCount} documents, {ChunkCount} vector chunks, {FactCount} graph facts.",
                tenant.TenantId,
                documents.Count,
                await chunkStore.CountAsync(tenant.TenantId, cancellationToken).ConfigureAwait(false),
                await graphStore.CountFactsAsync(tenant.TenantId, cancellationToken).ConfigureAwait(false));
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
