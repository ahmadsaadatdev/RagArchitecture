using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Trace;
using RagArchitecture.AgenticRag.Extensions;
using RagArchitecture.Ai.Providers;
using RagArchitecture.Ai.Routing;
using RagArchitecture.Api.Endpoints;
using RagArchitecture.Api.Middleware;
using RagArchitecture.Api.Startup;
using RagArchitecture.ClassicRag.Extensions;
using RagArchitecture.Core.Contracts;
using RagArchitecture.Core.Tenancy;
using RagArchitecture.Data;
using RagArchitecture.Data.Seed;
using RagArchitecture.Evaluation.Extensions;
using RagArchitecture.Evaluation.Scenarios;
using RagArchitecture.GraphRag.Extensions;

var builder = WebApplication.CreateBuilder(args);

// Fail fast outside Development/Testing when secrets are missing (they must come from
// environment variables, User-Secrets or a secret manager, never from appsettings.json).
StartupSecretValidator.Validate(builder.Configuration, builder.Environment);

// Cap request bodies at the transport level (default 256 KB). Model-level limits are enforced in ApiValidation.
var maxRequestBodyBytes = builder.Configuration.GetValue("Api:MaxRequestBodyBytes", 256 * 1024);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = Math.Max(1024, maxRequestBodyBytes);
});

// ---------------------------------------------------------------------------
// Data: SQLite operational database (Agentic RAG SQL plugin) + sample catalog
// ---------------------------------------------------------------------------
var dataDirectory = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(dataDirectory);

var operationsConnection = builder.Configuration.GetConnectionString("Operations");
if (string.IsNullOrWhiteSpace(operationsConnection))
{
    operationsConnection = $"Data Source={Path.Combine(dataDirectory, "operations.db")}";
}

builder.Services.AddDbContext<OperationsDbContext>(options => options.UseSqlite(operationsConnection));
builder.Services.AddSingleton<IKnowledgeDocumentCatalog, SampleDocumentCatalog>();

// ---------------------------------------------------------------------------
// Server-side tenancy: API key -> tenant mapping lives only in configuration
// ---------------------------------------------------------------------------
builder.Services.Configure<TenantsOptions>(builder.Configuration.GetSection(TenantsOptions.SectionName));
builder.Services.AddSingleton<ITenantRegistry, TenantRegistry>();
builder.Services.AddScoped<ITenantContext, TenantContext>();

// ---------------------------------------------------------------------------
// AI provider + middleware.
// Swap providers in ONE line (or via configuration AI:Provider):
//   builder.Services.AddFakeAiProvider(builder.Configuration);
//   builder.Services.AddOpenAiCompatibleAiProvider(builder.Configuration);
// ---------------------------------------------------------------------------
builder.Services.AddRagAi(builder.Configuration);
builder.Services.AddRagRouting();

// ---------------------------------------------------------------------------
// The three RAG architectures
// ---------------------------------------------------------------------------
builder.Services.AddClassicRag(builder.Configuration);   // TextChunker -> IEmbeddingGenerator -> VectorData/Qdrant -> IChatClient
builder.Services.AddGraphRag(builder.Configuration);     // Structured Output (SK) -> Neo4j/Cypher -> IChatClient
builder.Services.AddAgenticRag(builder.Configuration);   // Agent Framework -> SK plugins (SQL + Vector + REST) -> Self-Verify -> Refined Answer
builder.Services.AddRagEvaluation(builder.Configuration);

builder.Services.PostConfigure<EvaluationOptions>(options =>
{
    if (!Path.IsPathRooted(options.ReportsDirectory))
    {
        options.ReportsDirectory = Path.Combine(builder.Environment.ContentRootPath, options.ReportsDirectory);
    }
});

// Startup seeding: SQLite + vector index + knowledge graph for every tenant.
builder.Services.AddHostedService<RagStartupSeeder>();

// ---------------------------------------------------------------------------
// OpenTelemetry: AI middleware source (GenAI semantic conventions) + ASP.NET Core
// ---------------------------------------------------------------------------
var enableConsoleExporter = builder.Configuration.GetValue("Observability:EnableConsoleExporter", true);
var telemetrySourceName = builder.Configuration["AI:TelemetrySourceName"] ?? "RagArchitecture.AI";

builder.Services.AddOpenTelemetry().WithTracing(tracing =>
{
    tracing.AddSource(telemetrySourceName);
    tracing.AddAspNetCoreInstrumentation();
    if (enableConsoleExporter)
    {
        tracing.AddConsoleExporter();
    }
});

builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer<ApiKeySecurityDocumentTransformer>();
    options.AddOperationTransformer<ApiKeySecurityOperationTransformer>();
});
builder.Services.AddProblemDetails();

var app = builder.Build();

app.UseExceptionHandler();
app.UseMiddleware<SecurityMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "RagArchitecture API v1");
        options.RoutePrefix = "swagger";
        options.DocumentTitle = "RagArchitecture API | Swagger UI";
    });
    app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
}

app.MapOpenApi();
app.MapRagEndpoints();

app.Run();

/// <summary>Exposed for integration tests (WebApplicationFactory&lt;Program&gt;).</summary>
public partial class Program;
