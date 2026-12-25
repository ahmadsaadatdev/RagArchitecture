using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RagArchitecture.AgenticRag.Options;
using RagArchitecture.Ai.Options;
using RagArchitecture.ClassicRag.Storage;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;
using RagArchitecture.Core.Options;
using RagArchitecture.Core.Tenancy;
using RagArchitecture.Data;
using RagArchitecture.Evaluation.Reporting;
using RagArchitecture.GraphRag.Stores;

namespace RagArchitecture.Api.Endpoints;

public static class RagEndpoints
{
    public static IEndpointRouteBuilder MapRagEndpoints(this IEndpointRouteBuilder app)
    {
        var rag = app.MapGroup("/api/rag").WithTags("RAG");

        rag.MapPost("/ask", async (AskRequest request, IRagRouter router, CancellationToken cancellationToken) =>
        {
            if (ApiValidation.ValidateAsk(request) is { } error)
            {
                return Results.BadRequest(new { error });
            }

            var answer = await router
                .AnswerAsync(new RagQuery(request.Question!.Trim(), request.TopK), cancellationToken)
                .ConfigureAwait(false);
            return Results.Ok(answer.ToResponse());
        })
        .WithName("AskRagRouter")
        .WithSummary("Routes the question to the best RAG architecture (Classic, Graph or Agentic) and answers it.");

        rag.MapPost("/classic/ask", (AskRequest request, IEnumerable<IRagPipeline> pipelines, CancellationToken cancellationToken) =>
            ExecutePipelineAsync(request, RagArchitectureKind.Classic, pipelines, cancellationToken))
            .WithName("AskClassicRag")
            .WithSummary("Answers the question with Classic RAG (chunk → embed → VectorData/Qdrant → IChatClient).");

        rag.MapPost("/graph/ask", (AskRequest request, IEnumerable<IRagPipeline> pipelines, CancellationToken cancellationToken) =>
            ExecutePipelineAsync(request, RagArchitectureKind.Graph, pipelines, cancellationToken))
            .WithName("AskGraphRag")
            .WithSummary("Answers the question with Graph RAG (Cypher traversal over Neo4j → IChatClient).");

        rag.MapPost("/agentic/ask", (AskRequest request, IEnumerable<IRagPipeline> pipelines, CancellationToken cancellationToken) =>
            ExecutePipelineAsync(request, RagArchitectureKind.Agentic, pipelines, cancellationToken))
            .WithName("AskAgenticRag")
            .WithSummary("Answers the question with Agentic RAG (Agent Framework tool calling → self-verify → refined answer).");

        app.MapPost("/api/admin/reindex", async (
            ReindexRequest? request,
            IKnowledgeDocumentCatalog catalog,
            ITenantRegistry tenantRegistry,
            IDocumentIndexer classicIndexer,
            GraphRag.Indexing.IGraphIndexer graphIndexer,
            IKnowledgeChunkStore chunkStore,
            IGraphStore graphStore,
            CancellationToken cancellationToken) =>
        {
            var tenants = tenantRegistry.GetAll();
            if (!string.IsNullOrWhiteSpace(request?.TenantId))
            {
                var requested = tenants.FirstOrDefault(t => string.Equals(t.TenantId, request.TenantId, StringComparison.OrdinalIgnoreCase));
                if (requested is null)
                {
                    return Results.NotFound(new { error = $"Unknown tenant '{request.TenantId}'." });
                }

                tenants = [requested];
            }

            var results = new List<TenantReindexResult>();
            foreach (var tenant in tenants)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var documents = await catalog.GetDocumentsAsync(tenant.TenantId, cancellationToken).ConfigureAwait(false);
                await classicIndexer.IndexAsync(tenant.TenantId, documents, replaceExisting: true, cancellationToken).ConfigureAwait(false);
                await graphIndexer.IndexAsync(tenant.TenantId, documents, replaceExisting: true, cancellationToken).ConfigureAwait(false);

                results.Add(new TenantReindexResult(
                    tenant.TenantId,
                    documents.Count,
                    await chunkStore.CountAsync(tenant.TenantId, cancellationToken).ConfigureAwait(false),
                    await graphStore.CountFactsAsync(tenant.TenantId, cancellationToken).ConfigureAwait(false)));
            }

            return Results.Ok(new ReindexResponse(results, chunkStore.Backend, graphStore.Backend));
        })
        .WithTags("Admin")
        .WithName("ReindexTenants")
        .WithSummary("Admin: re-indexes all tenants (or one tenant) into the vector store and knowledge graph.");

        app.MapPost("/api/evaluation/run", async (
            EvaluationRunRequest? request,
            RagEvaluationRunner runner,
            CancellationToken cancellationToken) =>
        {
            var executionName = string.IsNullOrWhiteSpace(request?.ExecutionName)
                ? null
                : request.ExecutionName.Trim();
            if (ApiValidation.ValidateExecutionName(executionName) is { } error)
            {
                return Results.BadRequest(new { error });
            }

            var summary = await runner.RunAsync(executionName, cancellationToken).ConfigureAwait(false);
            return Results.Ok(summary);
        })
        .WithTags("Evaluation")
        .WithName("RunEvaluation")
        .WithSummary("Admin: runs the Microsoft.Extensions.AI evaluation scenarios and writes HTML/JSON reports.");

        app.MapGet("/health", (
            IConfiguration configuration,
            IKnowledgeChunkStore chunkStore,
            IGraphStore graphStore,
            IOptions<AiOptions> aiOptions) =>
        {
            var storage = configuration.GetSection(StorageOptions.SectionName);
            var (status, warnings) = EvaluateStorageHealth(configuration, chunkStore, graphStore);
            return Results.Ok(new HealthResponse(
                Status: status,
                AiProvider: aiOptions.Value.Provider,
                VectorStore: storage["VectorStore"] ?? "Qdrant",
                GraphStore: storage["GraphStore"] ?? "Neo4j",
                VectorBackend: chunkStore.Backend,
                GraphBackend: graphStore.Backend,
                Warnings: warnings));
        })
        .WithTags("Health")
        .WithName("Health")
        .WithSummary("Health summary: 'degraded' when an in-memory fallback backend is active.");

        app.MapGet("/health/live", () => Results.Ok(new LivenessResponse("alive")))
            .WithTags("Health")
            .WithName("HealthLive")
            .WithSummary("Liveness probe (no dependency checks).");

        app.MapGet("/health/ready", async (
            OperationsDbContext db,
            IConfiguration configuration,
            IKnowledgeChunkStore chunkStore,
            IGraphStore graphStore,
            IOptions<AiOptions> aiOptions,
            CancellationToken cancellationToken) =>
        {
            var databaseOk = true;
            try
            {
                databaseOk = await db.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                databaseOk = false;
            }

            var storesReady = true;
            try
            {
                await chunkStore.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
                await graphStore.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                storesReady = false;
            }

            var (storageStatus, storageWarnings) = EvaluateStorageHealth(configuration, chunkStore, graphStore);
            var warnings = new List<string>(storageWarnings);
            if (!databaseOk)
            {
                warnings.Add("Operational database is not reachable.");
            }

            if (!storesReady)
            {
                warnings.Add("Vector or graph store failed to initialize.");
            }

            var ready = databaseOk && storesReady;
            var storage = configuration.GetSection(StorageOptions.SectionName);
            var response = new ReadinessResponse(
                Ready: ready,
                Status: ready ? storageStatus : "unhealthy",
                Database: databaseOk ? "ok" : "unavailable",
                AiProvider: aiOptions.Value.Provider,
                VectorStore: storage["VectorStore"] ?? "Qdrant",
                GraphStore: storage["GraphStore"] ?? "Neo4j",
                VectorBackend: chunkStore.Backend,
                GraphBackend: graphStore.Backend,
                Warnings: warnings);

            return Results.Json(response, statusCode: ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        })
        .WithTags("Health")
        .WithName("HealthReady")
        .WithSummary("Readiness probe: checks SQLite, vector and graph stores; 'degraded' when fallback storage is active.");

        return app;
    }

    private static (string Status, IReadOnlyList<string> Warnings) EvaluateStorageHealth(
        IConfiguration configuration,
        IKnowledgeChunkStore chunkStore,
        IGraphStore graphStore)
    {
        var storage = configuration.GetSection(StorageOptions.SectionName);
        var configuredVector = storage["VectorStore"] ?? "Qdrant";
        var configuredGraph = storage["GraphStore"] ?? "Neo4j";
        var warnings = new List<string>();

        if (IsFallbackOrUninitialized(configuredVector, chunkStore.Backend))
        {
            warnings.Add(DescribeBackend("Vector store", configuredVector, chunkStore.Backend));
        }

        if (IsFallbackOrUninitialized(configuredGraph, graphStore.Backend))
        {
            warnings.Add(DescribeBackend("Graph store", configuredGraph, graphStore.Backend));
        }

        return (warnings.Count == 0 ? "ok" : "degraded", warnings);
    }

    private static bool IsFallbackOrUninitialized(string configured, string active) =>
        string.Equals(active, "Uninitialized", StringComparison.OrdinalIgnoreCase) ||
        (!string.Equals(configured, "InMemory", StringComparison.OrdinalIgnoreCase) &&
         !string.Equals(active, configured, StringComparison.OrdinalIgnoreCase));

    private static string DescribeBackend(string label, string configured, string active) =>
        string.Equals(active, "Uninitialized", StringComparison.OrdinalIgnoreCase)
            ? $"{label} is configured as '{configured}' and is not initialized yet."
            : $"{label} is configured as '{configured}' but the active backend is '{active}' (in-memory fallback: data is lost on restart).";

    private static async Task<IResult> ExecutePipelineAsync(
        AskRequest request,
        RagArchitectureKind architecture,
        IEnumerable<IRagPipeline> pipelines,
        CancellationToken cancellationToken)
    {
        if (ApiValidation.ValidateAsk(request) is { } error)
        {
            return Results.BadRequest(new { error });
        }

        var pipeline = ApiModelMapper.FindPipeline(pipelines, architecture);
        if (pipeline is null)
        {
            return Results.Problem(
                title: $"No pipeline registered for {architecture}.",
                statusCode: StatusCodes.Status501NotImplemented);
        }

        var answer = await pipeline
            .AskAsync(new RagQuery(request.Question!.Trim(), request.TopK), cancellationToken)
            .ConfigureAwait(false);
        return Results.Ok(answer.ToResponse());
    }
}
