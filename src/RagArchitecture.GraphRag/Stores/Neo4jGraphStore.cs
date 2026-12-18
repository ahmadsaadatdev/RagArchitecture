using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo4j.Driver;
using RagArchitecture.Core.Options;
using RagArchitecture.GraphRag.Models;

namespace RagArchitecture.GraphRag.Stores;

/// <summary>
/// Neo4j-backed graph store using the official Neo4j.Driver and Cypher.
/// Every node and relationship carries a tenantId property and every Cypher query filters on it.
/// Falls back to <see cref="InMemoryGraphStore"/> when Neo4j is unreachable and
/// Storage:AllowInMemoryFallback is true (or when Storage:GraphStore is "InMemory").
/// </summary>
public sealed class Neo4jGraphStore : IGraphStore, IAsyncDisposable
{
    private const string UpsertCypher = """
        MERGE (s:Entity { tenantId: $tenantId, name: $subject })
        ON CREATE SET s.type = $subjectType
        MERGE (o:Entity { tenantId: $tenantId, name: $object })
        ON CREATE SET o.type = $objectType
        MERGE (s)-[r:RELATED { tenantId: $tenantId, predicate: $predicate, documentId: $documentId }]->(o)
        SET r.evidence = $evidence
        """;

    private const string DeleteTenantCypher = """
        MATCH (n:Entity { tenantId: $tenantId })
        DETACH DELETE n
        """;

    private const string SearchCypher = """
        MATCH (s:Entity { tenantId: $tenantId })-[r:RELATED { tenantId: $tenantId }]->(o:Entity { tenantId: $tenantId })
        WHERE size($keywords) = 0
           OR any(k IN $keywords WHERE toLower(s.name) CONTAINS k OR toLower(o.name) CONTAINS k OR toLower(r.predicate) CONTAINS k)
        RETURN s.name AS subject, r.predicate AS predicate, o.name AS object,
               r.documentId AS documentId, r.evidence AS evidence
        LIMIT $fetchLimit
        """;

    private const string CountCypher = """
        MATCH (:Entity { tenantId: $tenantId })-[r:RELATED { tenantId: $tenantId }]->(:Entity { tenantId: $tenantId })
        RETURN count(r) AS total
        """;

    private readonly StorageOptions _options;
    private readonly ILogger<Neo4jGraphStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IDriver? _driver;
    private InMemoryGraphStore? _fallback;
    private string _backend = "Uninitialized";

    public Neo4jGraphStore(IOptions<StorageOptions> options, ILogger<Neo4jGraphStore> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public string Backend => _backend;

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_driver is not null || _fallback is not null)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_driver is not null || _fallback is not null)
            {
                return;
            }

            if (string.Equals(_options.GraphStore, "InMemory", StringComparison.OrdinalIgnoreCase))
            {
                _fallback = new InMemoryGraphStore();
                _backend = "InMemory";
                _logger.LogInformation("Graph RAG graph store initialized: backend=InMemory (configured).");
                return;
            }

            var driver = GraphDatabase.Driver(
                _options.Neo4jUri,
                AuthTokens.Basic(_options.Neo4jUser, _options.Neo4jPassword));

            try
            {
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                probeCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.ProbeTimeoutSeconds)));
                await driver.VerifyConnectivityAsync().WaitAsync(probeCts.Token).ConfigureAwait(false);

                _driver = driver;
                _backend = "Neo4j";
                _logger.LogInformation("Graph RAG graph store initialized: backend=Neo4j, uri={Uri}.", _options.Neo4jUri);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && _options.AllowInMemoryFallback)
            {
                await driver.DisposeAsync().ConfigureAwait(false);
                _fallback = new InMemoryGraphStore();
                _backend = "InMemory";
                _logger.LogWarning(
                    ex,
                    "Neo4j is not reachable at {Uri}; falling back to the in-memory graph store. Set Storage:AllowInMemoryFallback=false to disable this behavior.",
                    _options.Neo4jUri);
            }
            catch
            {
                await driver.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpsertExtractionAsync(
        string tenantId,
        string documentId,
        GraphExtractionResult extraction,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentNullException.ThrowIfNull(extraction);

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        if (_fallback is not null)
        {
            await _fallback.UpsertExtractionAsync(tenantId, documentId, extraction, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (extraction.Triples.Count == 0)
        {
            return;
        }

        var entityTypes = extraction.Entities
            .Where(e => !string.IsNullOrWhiteSpace(e.Name))
            .ToDictionary(e => e.Name.Trim(), e => string.IsNullOrWhiteSpace(e.Type) ? "Entity" : e.Type.Trim(), StringComparer.OrdinalIgnoreCase);

        await using var session = _driver!.AsyncSession();
        await session.ExecuteWriteAsync(async tx =>
        {
            foreach (var triple in extraction.Triples)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var subject = triple.Subject.Trim();
                var obj = triple.Object.Trim();
                await tx.RunAsync(
                    UpsertCypher,
                    new
                    {
                        tenantId,
                        subject,
                        subjectType = entityTypes.GetValueOrDefault(subject, "Entity"),
                        @object = obj,
                        objectType = entityTypes.GetValueOrDefault(obj, "Entity"),
                        predicate = string.IsNullOrWhiteSpace(triple.Predicate) ? "RELATED_TO" : triple.Predicate.Trim(),
                        documentId,
                        evidence = triple.Evidence ?? string.Empty
                    }).ConfigureAwait(false);
            }

            return true;
        }).ConfigureAwait(false);
    }

    public async Task DeleteTenantAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        if (_fallback is not null)
        {
            await _fallback.DeleteTenantAsync(tenantId, cancellationToken).ConfigureAwait(false);
            return;
        }

        await using var session = _driver!.AsyncSession();
        await session.ExecuteWriteAsync(async tx =>
        {
            await tx.RunAsync(DeleteTenantCypher, new { tenantId }).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GraphFact>> SearchFactsAsync(
        string tenantId,
        IReadOnlyCollection<string> keywords,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        if (_fallback is not null)
        {
            return await _fallback.SearchFactsAsync(tenantId, keywords, limit, cancellationToken).ConfigureAwait(false);
        }

        var fetchLimit = Math.Max(limit * 4, 50);
        var keywordList = keywords.Select(k => k.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();

        await using var session = _driver!.AsyncSession();
        var facts = await session.ExecuteReadAsync(async tx =>
        {
            var cursor = await tx.RunAsync(
                SearchCypher,
                new { tenantId, keywords = keywordList, fetchLimit }).ConfigureAwait(false);

            return await cursor.ToListAsync(record => new GraphFact(
                record["subject"].As<string>(),
                record["predicate"].As<string>(),
                record["object"].As<string>(),
                record["documentId"].As<string>(),
                record["evidence"].As<string>())).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if (keywordList.Count == 0)
        {
            return facts.Take(limit).ToList();
        }

        return facts
            .Select(f => new { Fact = f, Score = GraphFactScoring.Score(f, keywordList) })
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Fact.Subject, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(x => x.Fact)
            .ToList();
    }

    public async Task<int> CountFactsAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        if (_fallback is not null)
        {
            return await _fallback.CountFactsAsync(tenantId, cancellationToken).ConfigureAwait(false);
        }

        await using var session = _driver!.AsyncSession();
        var counts = await session.ExecuteReadAsync(async tx =>
        {
            var cursor = await tx.RunAsync(CountCypher, new { tenantId }).ConfigureAwait(false);
            return await cursor.ToListAsync(record => record["total"].As<long>()).ConfigureAwait(false);
        }).ConfigureAwait(false);

        return counts.Count == 0 ? 0 : (int)counts[0];
    }

    public async ValueTask DisposeAsync()
    {
        if (_driver is not null)
        {
            await _driver.DisposeAsync().ConfigureAwait(false);
        }

        _gate.Dispose();
    }
}
