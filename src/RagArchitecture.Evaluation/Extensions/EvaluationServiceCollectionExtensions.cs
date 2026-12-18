using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RagArchitecture.Evaluation.Reporting;
using RagArchitecture.Evaluation.Scenarios;

namespace RagArchitecture.Evaluation.Extensions;

public static class EvaluationServiceCollectionExtensions
{
    public static IServiceCollection AddRagEvaluation(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<EvaluationOptions>().Bind(configuration.GetSection(EvaluationOptions.SectionName));
        services.AddSingleton<RagEvaluationRunner>();
        return services;
    }
}
