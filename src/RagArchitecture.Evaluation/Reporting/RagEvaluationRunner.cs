using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Microsoft.Extensions.AI.Evaluation.Reporting;
using Microsoft.Extensions.AI.Evaluation.Reporting.Formats.Html;
using Microsoft.Extensions.AI.Evaluation.Reporting.Formats.Json;
using Microsoft.Extensions.AI.Evaluation.Reporting.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Models;
using RagArchitecture.Evaluation.Scenarios;

namespace RagArchitecture.Evaluation.Reporting;

/// <summary>Evaluation metrics for one scenario run.</summary>
public sealed record EvaluationScenarioOutcome
{
    public required string ScenarioName { get; init; }

    public required string TenantId { get; init; }

    public required string Question { get; init; }

    public required string ExpectedArchitecture { get; init; }

    public required string ActualArchitecture { get; init; }

    public required bool ArchitectureMatched { get; init; }

    public string? RouteStrategy { get; init; }

    public required string Answer { get; init; }

    public int CitationCount { get; init; }

    public bool? Verified { get; init; }

    public double? Groundedness { get; init; }

    public double? Relevance { get; init; }

    public double? Retrieval { get; init; }

    public double? Completeness { get; init; }

    public double? Fluency { get; init; }

    public double? Coherence { get; init; }
}

/// <summary>Summary returned by an evaluation run (and by the admin evaluation endpoint).</summary>
public sealed record EvaluationRunSummary
{
    public required string ExecutionName { get; init; }

    public required DateTimeOffset ExecutedAt { get; init; }

    public required int ScenarioCount { get; init; }

    public int ArchitectureMatchCount { get; init; }

    public double? AverageMetric { get; init; }

    public IReadOnlyDictionary<string, double?> MetricAverages { get; init; } = new Dictionary<string, double?>();

    public required IReadOnlyList<EvaluationScenarioOutcome> Scenarios { get; init; }

    public string? HtmlReportPath { get; init; }

    public string? JsonReportPath { get; init; }

    public string? ResultsDirectory { get; init; }
}

/// <summary>
/// Runs the evaluation scenarios end-to-end through the RAG router and evaluates every answer with
/// Microsoft.Extensions.AI.Evaluation (groundedness, relevance, retrieval, completeness, fluency, coherence)
/// and Microsoft.Extensions.AI.Evaluation.Reporting (disk-based results, HTML and JSON reports).
/// </summary>
public sealed class RagEvaluationRunner
{
    /// <summary>Maximum accepted length for a caller-supplied execution name.</summary>
    public const int MaxExecutionNameLength = 80;

    private static readonly string[] MetricOrder =
    [
        "Groundedness", "Relevance", "Retrieval", "Completeness", "Fluency", "Coherence"
    ];

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IChatClient _chatClient;
    private readonly EvaluationOptions _options;
    private readonly ILogger<RagEvaluationRunner> _logger;

    public RagEvaluationRunner(
        IServiceScopeFactory scopeFactory,
        IChatClient chatClient,
        IOptions<EvaluationOptions> options,
        ILogger<RagEvaluationRunner> logger)
    {
        _scopeFactory = scopeFactory;
        _chatClient = chatClient;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Execution names become report file names and disk-store directory names, so only a strict
    /// allow-list of ASCII letters, digits, '-' and '_' is accepted (no path separators or dots).
    /// </summary>
    public static bool IsValidExecutionName([NotNullWhen(true)] string? executionName)
    {
        if (string.IsNullOrEmpty(executionName) ||
            executionName.Length > MaxExecutionNameLength ||
            !char.IsAsciiLetterOrDigit(executionName[0]))
        {
            return false;
        }

        foreach (var c in executionName)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    public async Task<EvaluationRunSummary> RunAsync(string? executionName = null, CancellationToken cancellationToken = default)
    {
        var executedAt = DateTimeOffset.UtcNow;
        string resolvedExecutionName;
        if (string.IsNullOrWhiteSpace(executionName))
        {
            resolvedExecutionName = CreateDefaultExecutionName(_options.ExecutionName, executedAt);
        }
        else
        {
            resolvedExecutionName = executionName.Trim();
            if (!IsValidExecutionName(resolvedExecutionName))
            {
                throw new ArgumentException(
                    $"executionName may only contain ASCII letters, digits, '-' and '_' and must be at most {MaxExecutionNameLength} characters.",
                    nameof(executionName));
            }
        }

        executionName = resolvedExecutionName;

        var reportsRoot = Path.IsPathRooted(_options.ReportsDirectory)
            ? _options.ReportsDirectory
            : Path.GetFullPath(_options.ReportsDirectory);
        Directory.CreateDirectory(reportsRoot);

        IEvaluator[] evaluators =
        [
            new GroundednessEvaluator(),
            new RelevanceEvaluator(),
            new RetrievalEvaluator(),
            new CompletenessEvaluator(),
            new FluencyEvaluator(),
            new CoherenceEvaluator()
        ];

        var reportingConfiguration = DiskBasedReportingConfiguration.Create(
            storageRootPath: reportsRoot,
            evaluators: evaluators,
            chatConfiguration: new ChatConfiguration(_chatClient),
            enableResponseCaching: _options.EnableResponseCaching,
            cachingKeys: [],
            executionName: executionName,
            tags: ["rag-architecture", "dotnet"]);

        var iterations = Math.Max(1, _options.Iterations);
        var outcomes = new List<EvaluationScenarioOutcome>();

        foreach (var scenario in RagEvaluationScenarios.All)
        {
            cancellationToken.ThrowIfCancellationRequested();

            for (var iteration = 1; iteration <= iterations; iteration++)
            {
                var iterationName = iteration.ToString(System.Globalization.CultureInfo.InvariantCulture);

                // Each scenario runs in its own DI scope: ITenantContext is resolved server-side
                // from the scenario's tenant id, exactly like the API middleware does per request.
                RagAnswer answer;
                using (var scope = _scopeFactory.CreateScope())
                {
                    var tenantContext = scope.ServiceProvider.GetRequiredService<ITenantContext>();
                    tenantContext.Resolve(new Core.Tenancy.TenantDefinition
                    {
                        TenantId = scenario.TenantId,
                        DisplayName = scenario.TenantId,
                        ApiKey = "evaluation"
                    });

                    var router = scope.ServiceProvider.GetRequiredService<IRagRouter>();
                    answer = await router.AnswerAsync(new RagQuery(scenario.Question), cancellationToken).ConfigureAwait(false);
                }

                var messages = new List<ChatMessage>
                {
                    new(ChatRole.User, scenario.Question)
                };
                var modelResponse = new ChatResponse(new ChatMessage(ChatRole.Assistant, answer.Answer));

                var groundingContext = answer.Evidence.Count > 0
                    ? string.Join("\n", answer.Evidence)
                    : string.Join("\n", answer.Citations.Select(c => $"{c.Title}: {c.Snippet}"));

                IEnumerable<EvaluationContext> additionalContext =
                [
                    new GroundednessEvaluatorContext(groundingContext),
                    new RetrievalEvaluatorContext(answer.Evidence.Count > 0 ? answer.Evidence : answer.Citations.Select(c => c.Snippet)),
                    new CompletenessEvaluatorContext(scenario.GroundTruth)
                ];

                EvaluationResult evaluationResult;
                await using (var scenarioRun = await reportingConfiguration
                    .CreateScenarioRunAsync(
                        scenarioName: scenario.Name,
                        iterationName: iterationName,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false))
                {
                    evaluationResult = await scenarioRun
                        .EvaluateAsync(messages, modelResponse, additionalContext, cancellationToken)
                        .ConfigureAwait(false);
                }

                var outcome = new EvaluationScenarioOutcome
                {
                    ScenarioName = scenario.Name,
                    TenantId = scenario.TenantId,
                    Question = scenario.Question,
                    ExpectedArchitecture = scenario.ExpectedArchitecture.ToString(),
                    ActualArchitecture = answer.Architecture.ToString(),
                    ArchitectureMatched = answer.Architecture == scenario.ExpectedArchitecture,
                    RouteStrategy = answer.Routing?.Strategy,
                    Answer = answer.Answer,
                    CitationCount = answer.Citations.Count,
                    Verified = answer.Verified,
                    Groundedness = GetMetric(evaluationResult, "Groundedness"),
                    Relevance = GetMetric(evaluationResult, "Relevance"),
                    Retrieval = GetMetric(evaluationResult, "Retrieval"),
                    Completeness = GetMetric(evaluationResult, "Completeness"),
                    Fluency = GetMetric(evaluationResult, "Fluency"),
                    Coherence = GetMetric(evaluationResult, "Coherence")
                };

                outcomes.Add(outcome);
                _logger.LogInformation(
                    "Evaluated scenario {Scenario} (iteration {Iteration}): architecture={Architecture} (expected {Expected}), completeness={Completeness}, relevance={Relevance}.",
                    scenario.Name,
                    iterationName,
                    outcome.ActualArchitecture,
                    outcome.ExpectedArchitecture,
                    outcome.Completeness,
                    outcome.Relevance);
            }
        }

        // Read the persisted scenario results from the disk-based store and write HTML + JSON reports.
        var resultStore = new DiskBasedResultStore(reportsRoot);
        var storedResults = new List<ScenarioRunResult>();
        await foreach (var result in resultStore
            .ReadResultsAsync(executionName: executionName, cancellationToken: cancellationToken)
            .ConfigureAwait(false))
        {
            storedResults.Add(result);
        }

        var reportDirectory = Path.GetFullPath(Path.Combine(reportsRoot, "reports"));
        Directory.CreateDirectory(reportDirectory);
        var htmlReportPath = Path.GetFullPath(Path.Combine(reportDirectory, $"{executionName}.html"));
        var jsonReportPath = Path.GetFullPath(Path.Combine(reportDirectory, $"{executionName}.json"));

        await new HtmlReportWriter(htmlReportPath).WriteReportAsync(storedResults, cancellationToken).ConfigureAwait(false);
        await new JsonReportWriter(jsonReportPath).WriteReportAsync(storedResults, cancellationToken).ConfigureAwait(false);

        var metricAverages = new Dictionary<string, double?>(StringComparer.Ordinal)
        {
            ["Groundedness"] = Average(outcomes.Select(o => o.Groundedness)),
            ["Relevance"] = Average(outcomes.Select(o => o.Relevance)),
            ["Retrieval"] = Average(outcomes.Select(o => o.Retrieval)),
            ["Completeness"] = Average(outcomes.Select(o => o.Completeness)),
            ["Fluency"] = Average(outcomes.Select(o => o.Fluency)),
            ["Coherence"] = Average(outcomes.Select(o => o.Coherence))
        };

        var averageMetric = Average(metricAverages.Values);

        _logger.LogInformation(
            "Evaluation execution {ExecutionName} finished: {ScenarioCount} runs, architecture matches {Matches}/{Total}, average metric {Average:F2}. Reports: {Html}, {Json}.",
            executionName,
            outcomes.Count,
            outcomes.Count(o => o.ArchitectureMatched),
            outcomes.Count,
            averageMetric ?? 0,
            htmlReportPath,
            jsonReportPath);

        return new EvaluationRunSummary
        {
            ExecutionName = executionName,
            ExecutedAt = executedAt,
            ScenarioCount = outcomes.Count,
            ArchitectureMatchCount = outcomes.Count(o => o.ArchitectureMatched),
            AverageMetric = averageMetric,
            MetricAverages = metricAverages,
            Scenarios = outcomes,
            HtmlReportPath = htmlReportPath,
            JsonReportPath = jsonReportPath,
            ResultsDirectory = reportsRoot
        };
    }

    private static string CreateDefaultExecutionName(string? configuredBaseName, DateTimeOffset executedAt)
    {
        var sanitized = new string((string.IsNullOrWhiteSpace(configuredBaseName) ? "rag-evaluation" : configuredBaseName)
            .Trim()
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-')
            .ToArray())
            .Trim('-', '_');
        if (sanitized.Length == 0)
        {
            sanitized = "rag-evaluation";
        }

        // Suffix is "-yyyyMMdd-HHmmss" (16 chars); keep the combined name within MaxExecutionNameLength.
        const int suffixLength = 16;
        var maxBaseLength = MaxExecutionNameLength - suffixLength;
        if (sanitized.Length > maxBaseLength)
        {
            sanitized = sanitized[..maxBaseLength].TrimEnd('-', '_');
        }

        return $"{sanitized}-{executedAt:yyyyMMdd-HHmmss}";
    }

    private static double? GetMetric(EvaluationResult result, string metricName)
    {
        foreach (var (key, metric) in result.Metrics)
        {
            if (key.Contains(metricName, StringComparison.OrdinalIgnoreCase) && metric is NumericMetric numeric)
            {
                return numeric.Value;
            }
        }

        return null;
    }

    private static double? Average(IEnumerable<double?> values)
    {
        var present = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return present.Count == 0 ? null : Math.Round(present.Average(), 2);
    }
}
