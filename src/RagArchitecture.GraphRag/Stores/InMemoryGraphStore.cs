using System.Collections.Concurrent;
using RagArchitecture.GraphRag.Models;

namespace RagArchitecture.GraphRag.Stores;

/// <summary>
/// Tenant-scoped graph store used by Graph RAG. Neo4j is used in production;
/// an in-memory implementation is used for development, tests and as a fallback.
/// </summary>
public interface IGraphStore
{
    /// <summary>"Neo4j" or "InMemory" once initialized.</summary>
    string Backend { get; }

    Task EnsureInitializedAsync(CancellationToken cancellationToken = default);

    Task UpsertExtractionAsync(
        string tenantId,
        string documentId,
        GraphExtractionResult extraction,
        CancellationToken cancellationToken = default);

    Task DeleteTenantAsync(string tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GraphFact>> SearchFactsAsync(
        string tenantId,
        IReadOnlyCollection<string> keywords,
        int limit,
        CancellationToken cancellationToken = default);

    Task<int> CountFactsAsync(string tenantId, CancellationToken cancellationToken = default);
}

/// <summary>
/// In-memory tenant-partitioned graph store. Every fact is stored under its tenant
/// and searches only ever look inside the requested tenant's partition.
/// </summary>
public sealed class InMemoryGraphStore : IGraphStore
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, GraphFact>> _tenants =
        new(StringComparer.OrdinalIgnoreCase);

    public string Backend => "InMemory";

    public Task EnsureInitializedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task UpsertExtractionAsync(
        string tenantId,
        string documentId,
        GraphExtractionResult extraction,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentNullException.ThrowIfNull(extraction);

        var partition = _tenants.GetOrAdd(tenantId, _ => new ConcurrentDictionary<string, GraphFact>(StringComparer.OrdinalIgnoreCase));

        foreach (var triple in extraction.Triples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fact = new GraphFact(
                triple.Subject.Trim(),
                string.IsNullOrWhiteSpace(triple.Predicate) ? "RELATED_TO" : triple.Predicate.Trim(),
                triple.Object.Trim(),
                documentId,
                string.IsNullOrWhiteSpace(triple.Evidence) ? null : triple.Evidence.Trim());

            var key = $"{fact.Subject}|{fact.Predicate}|{fact.Object}|{documentId}";
            partition[key] = fact;
        }

        return Task.CompletedTask;
    }

    public Task DeleteTenantAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        _tenants.TryRemove(tenantId, out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<GraphFact>> SearchFactsAsync(
        string tenantId,
        IReadOnlyCollection<string> keywords,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        if (!_tenants.TryGetValue(tenantId, out var partition))
        {
            return Task.FromResult<IReadOnlyList<GraphFact>>([]);
        }

        var facts = partition.Values.ToList();
        var ranked = keywords.Count == 0
            ? facts.Take(limit).ToList()
            : facts
                .Select(f => new { Fact = f, Score = GraphFactScoring.Score(f, keywords) })
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Fact.Subject, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Fact.Object, StringComparer.OrdinalIgnoreCase)
                .Take(limit)
                .Select(x => x.Fact)
                .ToList();

        return Task.FromResult<IReadOnlyList<GraphFact>>(ranked);
    }

    public Task<int> CountFactsAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var count = _tenants.TryGetValue(tenantId, out var partition) ? partition.Count : 0;
        return Task.FromResult(count);
    }
}

/// <summary>Keyword-overlap scoring shared by the in-memory and Neo4j stores.</summary>
internal static class GraphFactScoring
{
    public static double Score(GraphFact fact, IReadOnlyCollection<string> keywords)
    {
        var subject = fact.Subject.ToLowerInvariant();
        var obj = fact.Object.ToLowerInvariant();
        var predicate = fact.Predicate.Replace('_', ' ').ToLowerInvariant();
        var evidence = (fact.Evidence ?? string.Empty).ToLowerInvariant();

        double score = 0;
        foreach (var keyword in keywords)
        {
            var k = keyword.ToLowerInvariant();
            if (subject.Contains(k, StringComparison.Ordinal) || obj.Contains(k, StringComparison.Ordinal))
            {
                score += 3;
            }
            else if (predicate.Contains(k, StringComparison.Ordinal))
            {
                score += 2;
            }
            else if (evidence.Contains(k, StringComparison.Ordinal))
            {
                score += 1;
            }
        }

        return score;
    }
}
