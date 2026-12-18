using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RagArchitecture.ClassicRag.Chunking;
using RagArchitecture.ClassicRag.Indexing;
using RagArchitecture.ClassicRag.Options;
using RagArchitecture.ClassicRag.Pipelines;
using RagArchitecture.ClassicRag.Search;
using RagArchitecture.ClassicRag.Storage;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Options;

namespace RagArchitecture.ClassicRag.Extensions;

public static class ClassicRagServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Classic RAG pipeline (chunking, embedding-based vector search, grounded answer)
    /// and its tenant-filtered VectorData store.
    /// </summary>
    public static IServiceCollection AddClassicRag(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<ClassicRagOptions>().Bind(configuration.GetSection(ClassicRagOptions.SectionName));
        services.AddOptions<StorageOptions>().Bind(configuration.GetSection(StorageOptions.SectionName));

        services.TryAddSingleton<ITextChunker, SemanticKernelTextChunker>();
        services.TryAddSingleton<IKnowledgeChunkStore, VectorDataKnowledgeChunkStore>();
        // Scoped: VectorKnowledgeSearch reads the per-request ITenantContext.
        services.TryAddScoped<IKnowledgeSearch, VectorKnowledgeSearch>();
        services.TryAddSingleton<IDocumentIndexer, ClassicRagIndexer>();

        services.AddScoped<IRagPipeline, ClassicRagPipeline>();

        return services;
    }
}
