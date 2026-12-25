using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using RagArchitecture.Ai.Fake;
using RagArchitecture.Evaluation.Reporting;
using RagArchitecture.Evaluation.Scenarios;
using RagArchitecture.Tests.Infrastructure;

namespace RagArchitecture.Tests;

public sealed class EvaluationTests
{
    [Fact]
    public async Task Evaluation_runner_rejects_unsafe_execution_names_before_writing_reports()
    {
        var reportsRoot = Path.Combine(Path.GetTempPath(), "rag-tests-reports", Guid.NewGuid().ToString("N"));
        await using var host = await RagTestHost.CreateAsync(new Dictionary<string, string?>
        {
            ["Evaluation:ReportsDirectory"] = reportsRoot
        });

        var runner = host.Services.GetRequiredService<RagEvaluationRunner>();

        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunAsync("../escape"));
        Assert.False(Directory.Exists(reportsRoot), "Rejected execution names must not create report directories.");
    }

    [Fact]
    public async Task Evaluation_runner_executes_all_scenarios_scores_them_and_writes_html_and_json_reports()
    {
        var reportsRoot = Path.Combine(Path.GetTempPath(), "rag-tests-reports", Guid.NewGuid().ToString("N"));
        try
        {
            await using var host = await RagTestHost.CreateAsync(new Dictionary<string, string?>
            {
                ["Evaluation:ReportsDirectory"] = reportsRoot
            });

            var runner = host.Services.GetRequiredService<RagEvaluationRunner>();
            var summary = await runner.RunAsync("evaluation-test-run");

            Assert.Equal("evaluation-test-run", summary.ExecutionName);
            Assert.Equal(RagEvaluationScenarios.All.Count, summary.ScenarioCount);
            Assert.Equal(summary.ScenarioCount, summary.ArchitectureMatchCount);
            Assert.All(summary.Scenarios, s => Assert.True(s.ArchitectureMatched, $"{s.ScenarioName}: expected {s.ExpectedArchitecture} but was {s.ActualArchitecture}"));
            Assert.All(summary.Scenarios, s => Assert.False(string.IsNullOrWhiteSpace(s.Answer)));

            Assert.NotNull(summary.AverageMetric);
            Assert.InRange(summary.AverageMetric!.Value, 0.5, 5.0);
            Assert.Equal(6, summary.MetricAverages.Count);
            Assert.All(summary.MetricAverages, kv =>
            {
                Assert.True(kv.Value.HasValue, $"Metric '{kv.Key}' was not reported.");
                Assert.InRange(kv.Value!.Value, 0.0, 5.0);
            });

            Assert.True(File.Exists(summary.HtmlReportPath), $"HTML report missing: {summary.HtmlReportPath}");
            Assert.True(File.Exists(summary.JsonReportPath), $"JSON report missing: {summary.JsonReportPath}");
            Assert.True(new FileInfo(summary.HtmlReportPath!).Length > 500);
            Assert.True(new FileInfo(summary.JsonReportPath!).Length > 100);

            var json = await File.ReadAllTextAsync(summary.JsonReportPath!);
            using var document = JsonDocument.Parse(json);
            Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);

            // Results are persisted in the Microsoft.Extensions.AI.Evaluation.Reporting disk store.
            var store = new Microsoft.Extensions.AI.Evaluation.Reporting.Storage.DiskBasedResultStore(reportsRoot);
            var stored = new List<Microsoft.Extensions.AI.Evaluation.Reporting.ScenarioRunResult>();
            await foreach (var result in store.ReadResultsAsync(executionName: "evaluation-test-run"))
            {
                stored.Add(result);
            }

            Assert.Equal(RagEvaluationScenarios.All.Count, stored.Count);
            Assert.Contains(summary.Scenarios, s => s.ScenarioName == "agentic-order-status" && s.Verified == true);
            Assert.All(summary.Scenarios.Where(s => s.ExpectedArchitecture == "Agentic"), s => Assert.True(s.Verified));

            // The judges are invoked through the shared IChatClient (Fake provider records "judge" calls).
            var fake = host.Services.GetRequiredService<FakeChatClient>();
            Assert.Contains(fake.Invocations, i => i.Mode == "judge");
        }
        finally
        {
            try
            {
                if (Directory.Exists(reportsRoot))
                {
                    Directory.Delete(reportsRoot, recursive: true);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup of the temp report directory.
            }
        }
    }
}
