using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Options;
using RagArchitecture.GraphRag.Extraction;
using RagArchitecture.GraphRag.Indexing;
using RagArchitecture.GraphRag.Models;
using RagArchitecture.GraphRag.Pipelines;
using RagArchitecture.GraphRag.Stores;

namespace RagArchitecture.GraphRag.Extensions;

public static class GraphRagServiceCollectionExtensions
{
    /// <summary>
    /// Registers Graph RAG: Semantic Kernel structured extraction, Neo4j graph store
    /// (with optional in-memory fallback) and the connected-answer pipeline.
    /// </summary>
    public static IServiceCollection AddGraphRag(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<GraphRagOptions>().Bind(configuration.GetSection(GraphRagOptions.SectionName));
        services.AddOptions<StorageOptions>().Bind(configuration.GetSection(StorageOptions.SectionName));

        services.TryAddSingleton<GraphEntityExtractor>();
        services.TryAddSingleton<IGraphStore, Neo4jGraphStore>();
        services.TryAddSingleton<IGraphIndexer, GraphRagIndexer>();

        services.AddScoped<IRagPipeline, GraphRagPipeline>();

        return services;
    }
}
