using RagArchitecture.Core.Architecture;

namespace RagArchitecture.Core.Models;

/// <summary>
/// The question submitted by a client. Intentionally has no TenantId: tenancy is enforced server-side.
/// </summary>
public sealed record RagQuery(string Question, int? TopK = null);

/// <summary>
/// The routing decision produced by the RAG router.
/// </summary>
public sealed record RagRouteInfo(
    RagArchitectureKind Selected,
    double Confidence,
    string Reasoning,
    string Strategy);

/// <summary>
/// The answer produced by any of the RAG architectures.
/// </summary>
public sealed record RagAnswer
{
    public required string Answer { get; init; }

    public required RagArchitectureKind Architecture { get; init; }

    public IReadOnlyList<Citation> Citations { get; init; } = [];

    /// <summary>Pipeline steps / diagnostics shown to the caller (no secrets or other tenants' data).</summary>
    public IReadOnlyList<string> Steps { get; init; } = [];

    /// <summary>Raw grounding evidence used to produce the answer (consumed by the evaluation suite).</summary>
    public IReadOnlyList<string> Evidence { get; init; } = [];

    public double? Confidence { get; init; }

    /// <summary>Set by the Agentic RAG self-verification stage.</summary>
    public bool? Verified { get; init; }

    public string? VerificationNotes { get; init; }

    public RagRouteInfo? Routing { get; init; }
}
