namespace RagArchitecture.GraphRag.Models;

/// <summary>An entity extracted from a document by the structured-output extractor.</summary>
public sealed class ExtractedEntity
{
    public string Name { get; set; } = string.Empty;

    public string Type { get; set; } = "Entity";
}

/// <summary>A relationship triple extracted from a sentence, with the source sentence as evidence.</summary>
public sealed class ExtractedTriple
{
    public string Subject { get; set; } = string.Empty;

    public string Predicate { get; set; } = string.Empty;

    public string Object { get; set; } = string.Empty;

    public string Evidence { get; set; } = string.Empty;
}

/// <summary>
/// Structured output returned by the LLM (JSON schema: entities + triples).
/// The same shape is produced by real LLMs and by the deterministic Fake provider.
/// </summary>
public sealed class GraphExtractionResult
{
    public List<ExtractedEntity> Entities { get; set; } = [];

    public List<ExtractedTriple> Triples { get; set; } = [];
}

/// <summary>A triple as stored in the graph, attributed to the document that produced it.</summary>
public sealed record GraphFact(
    string Subject,
    string Predicate,
    string Object,
    string? DocumentId = null,
    string? Evidence = null);
