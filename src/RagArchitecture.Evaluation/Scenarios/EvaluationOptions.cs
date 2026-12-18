namespace RagArchitecture.Evaluation.Scenarios;

/// <summary>Evaluation settings ("Evaluation" section).</summary>
public sealed class EvaluationOptions
{
    public const string SectionName = "Evaluation";

    /// <summary>Directory where Microsoft.Extensions.AI.Evaluation stores results and HTML/JSON reports.</summary>
    public string ReportsDirectory { get; set; } = "App_Data/evaluation-reports";

    /// <summary>Base name of an evaluation execution (a timestamp suffix is added per run).</summary>
    public string ExecutionName { get; set; } = "rag-evaluation";

    /// <summary>Cache judge responses on disk between runs.</summary>
    public bool EnableResponseCaching { get; set; }

    public int Iterations { get; set; } = 1;
}
