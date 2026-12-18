using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RagArchitecture.ClassicRag.Chunking;
using RagArchitecture.ClassicRag.Options;
using RagArchitecture.ClassicRag.Storage;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;

namespace RagArchitecture.ClassicRag.Indexing;

/// <summary>
/// Classic RAG indexing pipeline: TextChunker → IEmbeddingGenerator → VectorData store.
/// Each tenant's chunks are stored with a server-side tenant id and deterministic keys so
/// re-indexing is idempotent.
/// </summary>
public sealed class ClassicRagIndexer : IDocumentIndexer
{
    private readonly ITextChunker _chunker;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly IKnowledgeChunkStore _store;
    private readonly ClassicRagOptions _options;
    private readonly ILogger<ClassicRagIndexer> _logger;

    public ClassicRagIndexer(
        ITextChunker chunker,
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        IKnowledgeChunkStore store,
        IOptions<ClassicRagOptions> options,
        ILogger<ClassicRagIndexer> logger)
    {
        _chunker = chunker;
        _embeddingGenerator = embeddingGenerator;
        _store = store;
        _options = options.Value;
        _logger = logger;
    }

    public async Task IndexAsync(
        string tenantId,
        IReadOnlyList<KnowledgeDocument> documents,
        bool replaceExisting = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(documents);

        await _store.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        if (replaceExisting)
        {
            await _store.DeleteTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
        }

        var records = new List<KnowledgeChunkRecord>();
        var embeddingInputs = new List<string>();

        foreach (var document in documents)
        {
            if (!string.Equals(document.TenantId, tenantId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Document '{document.Id}' belongs to tenant '{document.TenantId}' and cannot be indexed for tenant '{tenantId}'.");
            }

            var chunks = _chunker.Chunk(document.Content);
            for (var index = 0; index < chunks.Count; index++)
            {
                var chunk = chunks[index];
                records.Add(new KnowledgeChunkRecord
                {
                    Key = CreateDeterministicKey(tenantId, document.Id, index),
                    TenantId = tenantId,
                    DocumentId = document.Id,
                    Title = document.Title,
                    Content = chunk,
                    ChunkIndex = index,
                    Source = document.Source
                });
                embeddingInputs.Add($"{document.Title}\n{chunk}");
            }
        }

        if (records.Count == 0)
        {
            _logger.LogInformation("No chunks produced for tenant {TenantId}.", tenantId);
            return;
        }

        var embeddings = await _embeddingGenerator
            .GenerateAsync(embeddingInputs, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (embeddings.Count != records.Count)
        {
            throw new InvalidOperationException(
                $"Embedding generator returned {embeddings.Count} embeddings for {records.Count} chunks.");
        }

        for (var i = 0; i < records.Count; i++)
        {
            records[i].Embedding = embeddings[i].Vector;
        }

        await _store.UpsertAsync(records, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Indexed {DocumentCount} documents into {ChunkCount} chunks for tenant {TenantId} using {Backend}.",
            documents.Count,
            records.Count,
            tenantId,
            _store.Backend);
    }

    internal static Guid CreateDeterministicKey(string tenantId, string documentId, int chunkIndex)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId}:{documentId}:{chunkIndex}"));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        return new Guid(bytes);
    }
}
