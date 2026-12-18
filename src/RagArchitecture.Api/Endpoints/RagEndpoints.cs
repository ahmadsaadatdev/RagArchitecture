using Microsoft.Extensions.Options;
using RagArchitecture.AgenticRag.Options;
using RagArchitecture.Ai.Options;
using RagArchitecture.ClassicRag.Storage;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;
using RagArchitecture.Core.Options;
using RagArchitecture.Core.Tenancy;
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
            if (string.IsNullOrWhiteSpace(request.Question))
            {
                return Results.BadRequest(new { error = "Question is required." });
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
            var summary = await runner.RunAsync(request?.ExecutionName, cancellationToken).ConfigureAwait(false);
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
            return Results.Ok(new HealthResponse(
                Status: "ok",
                AiProvider: aiOptions.Value.Provider,
                VectorStore: storage["VectorStore"] ?? "Qdrant",
                GraphStore: storage["GraphStore"] ?? "Neo4j",
                VectorBackend: chunkStore.Backend,
                GraphBackend: graphStore.Backend));
        })
        .WithTags("Health")
        .WithName("Health");

        return app;
    }

    private static async Task<IResult> ExecutePipelineAsync(
        AskRequest request,
        RagArchitectureKind architecture,
        IEnumerable<IRagPipeline> pipelines,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
        {
            return Results.BadRequest(new { error = "Question is required." });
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
