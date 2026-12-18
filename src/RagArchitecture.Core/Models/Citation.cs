namespace RagArchitecture.Core.Models;

/// <summary>
/// A citation attached to a RAG answer.
/// </summary>
/// <param name="SourceId">Document id, tool name, or graph fact id.</param>
/// <param name="Title">Human readable title.</param>
/// <param name="Snippet">Short evidence snippet.</param>
/// <param name="Score">Optional relevance score (vector similarity, etc.).</param>
/// <param name="Kind">document | graph | sql | rest | vector</param>
/// <param name="Index">Optional 1-based marker matching [n] in the answer text.</param>
public sealed record Citation(
    string SourceId,
    string Title,
    string Snippet,
    double? Score = null,
    string? Kind = null,
    int? Index = null);
