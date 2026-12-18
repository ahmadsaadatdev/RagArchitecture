namespace RagArchitecture.Core.Models;

/// <summary>
/// A chunk returned by the vector knowledge search. Never carries a tenant id chosen by the caller.
/// </summary>
public sealed record RetrievedChunk(
    string ChunkId,
    string DocumentId,
    string Title,
    string Content,
    double? Score);
