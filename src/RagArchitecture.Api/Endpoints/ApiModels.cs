using System.ComponentModel.DataAnnotations;
using RagArchitecture.Core.Architecture;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;

namespace RagArchitecture.Api.Endpoints;

/// <summary>Public input limits enforced by <see cref="ApiValidation"/> and documented in OpenAPI.</summary>
public static class ApiLimits
{
    public const int MaxQuestionLength = 2000;

    public const int MinTopK = 1;

    public const int MaxTopK = 20;

    public const int MaxExecutionNameLength = 80;
}

/// <summary>
/// Request for a RAG question. Intentionally contains NO TenantId: tenancy is derived
/// server-side from the X-Api-Key header by the security middleware.
/// </summary>
public sealed record AskRequest(
    [property: StringLength(ApiLimits.MaxQuestionLength)] string? Question,
    [property: Range(ApiLimits.MinTopK, ApiLimits.MaxTopK)] int? TopK = null);

public sealed record RouteInfoDto(string Selected, double Confidence, string Reasoning, string Strategy);

public sealed record CitationDto(
    int? Index,
    string SourceId,
    string Title,
    string Snippet,
    double? Score,
    string? Kind);

public sealed record RagAnswerResponse(
    string Answer,
    string Architecture,
    double? Confidence,
    bool? Verified,
    string? VerificationNotes,
    IReadOnlyList<CitationDto> Citations,
    IReadOnlyList<string> Steps,
    RouteInfoDto? Routing);

public sealed record ReindexRequest(string? TenantId = null);

public sealed record TenantReindexResult(string TenantId, int DocumentCount, int VectorChunks, int GraphFacts);

public sealed record ReindexResponse(IReadOnlyList<TenantReindexResult> Tenants, string VectorBackend, string GraphBackend);

public sealed record EvaluationRunRequest(
    [property: StringLength(ApiLimits.MaxExecutionNameLength)] string? ExecutionName = null);

public sealed record HealthResponse(
    string Status,
    string AiProvider,
    string VectorStore,
    string GraphStore,
    string VectorBackend,
    string GraphBackend,
    IReadOnlyList<string> Warnings);

public sealed record LivenessResponse(string Status);

public sealed record ReadinessResponse(
    bool Ready,
    string Status,
    string Database,
    string AiProvider,
    string VectorStore,
    string GraphStore,
    string VectorBackend,
    string GraphBackend,
    IReadOnlyList<string> Warnings);

public static class ApiModelMapper
{
    public static RagAnswerResponse ToResponse(this RagAnswer answer) => new(
        Answer: answer.Answer,
        Architecture: answer.Architecture.ToString(),
        Confidence: answer.Confidence,
        Verified: answer.Verified,
        VerificationNotes: answer.VerificationNotes,
        Citations: answer.Citations
            .Select(c => new CitationDto(c.Index, c.SourceId, c.Title, c.Snippet, c.Score, c.Kind))
            .ToList(),
        Steps: answer.Steps,
        Routing: answer.Routing is null
            ? null
            : new RouteInfoDto(
                answer.Routing.Selected.ToString(),
                answer.Routing.Confidence,
                answer.Routing.Reasoning,
                answer.Routing.Strategy));

    public static IRagPipeline? FindPipeline(IEnumerable<IRagPipeline> pipelines, RagArchitectureKind architecture) =>
        pipelines.FirstOrDefault(p => p.Architecture == architecture);
}
