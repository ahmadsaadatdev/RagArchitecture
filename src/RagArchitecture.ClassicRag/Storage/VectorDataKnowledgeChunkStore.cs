using System.Runtime.CompilerServices;
using CommunityToolkit.VectorData.InMemory;
using CommunityToolkit.VectorData.Qdrant;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;
using Qdrant.Client;
using RagArchitecture.Core.Options;

namespace RagArchitecture.ClassicRag.Storage;

/// <summary>
/// Tenant-scoped storage contract for knowledge chunks.
/// Implemented on top of Microsoft.Extensions.VectorData (Qdrant or InMemory).
/// </summary>
public interface IKnowledgeChunkStore
{
    /// <summary>"Qdrant" or "InMemory" once initialized.</summary>
    string Backend { get; }

    Task EnsureInitializedAsync(CancellationToken cancellationToken = default);

    Task UpsertAsync(IEnumerable<KnowledgeChunkRecord> records, CancellationToken cancellationToken = default);

    Task DeleteTenantAsync(string tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<(KnowledgeChunkRecord Record, double Score)>> SearchAsync(
        string tenantId,
        ReadOnlyMemory<float> embedding,
        int topK,
        CancellationToken cancellationToken = default);

    Task<int> CountAsync(string tenantId, CancellationToken cancellationToken = default);
}

/// <summary>
/// VectorData-based knowledge chunk store. Uses Qdrant when reachable, otherwise
/// (with AllowInMemoryFallback) the VectorData in-memory provider.
/// Tenant filtering is always pushed down to the store query (<c>r =&gt; r.TenantId == tenantId</c>).
/// </summary>
public sealed class VectorDataKnowledgeChunkStore : IKnowledgeChunkStore, IDisposable
{
    private readonly StorageOptions _storageOptions;
    private readonly ILogger<VectorDataKnowledgeChunkStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private VectorStore? _vectorStore;
    private VectorStoreCollection<Guid, KnowledgeChunkRecord>? _collection;
    private string _backend = "Uninitialized";

    public VectorDataKnowledgeChunkStore(
        IOptions<StorageOptions> options,
        ILogger<VectorDataKnowledgeChunkStore> logger)
    {
        _storageOptions = options.Value;
        _logger = logger;
    }

    public string Backend => _backend;

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_collection is not null)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_collection is not null)
            {
                return;
            }

            var (store, backend) = await CreateStoreAsync(cancellationToken).ConfigureAwait(false);
            var collection = store.GetCollection<Guid, KnowledgeChunkRecord>(_storageOptions.CollectionName);
            await collection.EnsureCollectionExistsAsync(cancellationToken).ConfigureAwait(false);

            _vectorStore = store;
            _collection = collection;
            _backend = backend;

            _logger.LogInformation(
                "Classic RAG vector store initialized: backend={Backend}, collection={Collection}.",
                backend,
                _storageOptions.CollectionName);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertAsync(IEnumerable<KnowledgeChunkRecord> records, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        var collection = await GetCollectionAsync(cancellationToken).ConfigureAwait(false);
        var materialized = records as IList<KnowledgeChunkRecord> ?? records.ToList();
        if (materialized.Count == 0)
        {
            return;
        }

        await collection.UpsertAsync(materialized, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteTenantAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var collection = await GetCollectionAsync(cancellationToken).ConfigureAwait(false);

        var keys = new List<Guid>();
        await foreach (var record in collection
            .GetAsync(r => r.TenantId == tenantId, top: 10_000, options: null, cancellationToken)
            .ConfigureAwait(false))
        {
            keys.Add(record.Key);
        }

        if (keys.Count > 0)
        {
            await collection.DeleteAsync(keys, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<(KnowledgeChunkRecord Record, double Score)>> SearchAsync(
        string tenantId,
        ReadOnlyMemory<float> embedding,
        int topK,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);

        var collection = await GetCollectionAsync(cancellationToken).ConfigureAwait(false);
        var searchOptions = new VectorSearchOptions<KnowledgeChunkRecord>
        {
            Filter = r => r.TenantId == tenantId,
            IncludeVectors = false
        };

        var results = new List<(KnowledgeChunkRecord Record, double Score)>();
        await foreach (var result in collection
            .SearchAsync(embedding, topK, searchOptions, cancellationToken)
            .ConfigureAwait(false))
        {
            results.Add((result.Record, result.Score ?? 0d));
        }

        return results;
    }

    public async Task<int> CountAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var collection = await GetCollectionAsync(cancellationToken).ConfigureAwait(false);
        var count = 0;
        await foreach (var _ in collection
            .GetAsync(r => r.TenantId == tenantId, top: 10_000, options: null, cancellationToken)
            .ConfigureAwait(false))
        {
            count++;
        }

        return count;
    }

    public void Dispose()
    {
        _vectorStore?.Dispose();
        _gate.Dispose();
    }

    private async Task<VectorStoreCollection<Guid, KnowledgeChunkRecord>> GetCollectionAsync(CancellationToken cancellationToken)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return _collection!;
    }

    private async Task<(VectorStore Store, string Backend)> CreateStoreAsync(CancellationToken cancellationToken)
    {
        var wantsInMemory = string.Equals(_storageOptions.VectorStore, "InMemory", StringComparison.OrdinalIgnoreCase);
        if (wantsInMemory)
        {
            return (new InMemoryVectorStore(), "InMemory");
        }

        var client = new QdrantClient(
            _storageOptions.QdrantHost,
            _storageOptions.QdrantPort,
            https: false,
            apiKey: string.IsNullOrWhiteSpace(_storageOptions.QdrantApiKey) ? null : _storageOptions.QdrantApiKey);

        try
        {
            var probeTimeout = TimeSpan.FromSeconds(Math.Max(1, _storageOptions.ProbeTimeoutSeconds));
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            probeCts.CancelAfter(probeTimeout);
            await client.ListCollectionsAsync(probeCts.Token).ConfigureAwait(false);
            return (new QdrantVectorStore(client, ownsClient: true), "Qdrant");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && _storageOptions.AllowInMemoryFallback)
        {
            client.Dispose();
            _logger.LogWarning(
                ex,
                "Qdrant is not reachable at {Host}:{Port}; falling back to the VectorData in-memory store. Set Storage:AllowInMemoryFallback=false to disable this behavior.",
                _storageOptions.QdrantHost,
                _storageOptions.QdrantPort);
            return (new InMemoryVectorStore(), "InMemory");
        }
    }
}
