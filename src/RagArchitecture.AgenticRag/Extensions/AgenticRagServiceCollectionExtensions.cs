using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RagArchitecture.AgenticRag.ExternalApis;
using RagArchitecture.AgenticRag.Options;
using RagArchitecture.AgenticRag.Pipelines;
using RagArchitecture.AgenticRag.Plugins;
using RagArchitecture.AgenticRag.Verification;
using RagArchitecture.Core.Contracts;

namespace RagArchitecture.AgenticRag.Extensions;

public static class AgenticRagServiceCollectionExtensions
{
    /// <summary>
    /// Registers Agentic RAG: Semantic Kernel plugins (vector search, EF Core orders, shipments REST),
    /// the Microsoft Agent Framework agent pipeline and its self-verification stage.
    /// Requires ITenantContext, IKnowledgeSearch and OperationsDbContext to be registered by the host.
    /// </summary>
    public static IServiceCollection AddAgenticRag(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<AgenticRagOptions>().Bind(configuration.GetSection(AgenticRagOptions.SectionName));
        services.AddHttpClient(ShipmentApiClient.HttpClientName);
        services.TryAddSingleton<IShipmentApiClient, ShipmentApiClient>();

        services.TryAddScoped<KnowledgePlugin>();
        services.TryAddScoped<InventoryPlugin>();
        services.TryAddScoped<ShipmentsPlugin>();
        services.TryAddScoped<SelfVerifier>();

        services.AddScoped<IRagPipeline, AgenticRagPipeline>();

        return services;
    }
}
