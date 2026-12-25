# RagArchitecture — RAG Architectures in .NET

A complete, runnable, and tested implementation of three RAG architectures — **Classic RAG**, **Graph RAG**, and **Agentic RAG** — on .NET (targeting `net11.0`), based on the "RAG Architectures in .NET" reference diagram. The repository includes an intelligent **Router** for picking the right architecture, **Self-Verification**, a production-readiness **checklist** (Abstractions, Middleware, Security, Evaluation), automated tests, Docker Compose for Qdrant and Neo4j, and a real HTTP API.

> This document lives at the repository root (`README.md`) and covers the whole project: architecture, setup, usage, security, testing, and extension points. A Persian version is available at [`README.fa.md`](README.fa.md).

---

## Table of Contents

1. [Overview](#1-overview)
2. [The Three RAG Architectures](#2-the-three-rag-architectures)
3. [Rule of Thumb and Router](#3-rule-of-thumb-and-router)
4. [.NET Production Checklist](#4-net-production-checklist)
5. [Solution Structure](#5-solution-structure)
6. [Request Flow](#6-request-flow)
7. [Quick Start](#7-quick-start)
8. [Configuration (appsettings)](#8-configuration-appsettings)
9. [API and Sample Requests](#9-api-and-sample-requests)
10. [Architecture Implementation Details](#10-architecture-implementation-details)
11. [Security and Multi-Tenancy](#11-security-and-multi-tenancy)
12. [Middleware and Observability](#12-middleware-and-observability)
13. [Swapping Providers with One Line](#13-swapping-providers-with-one-line)
14. [Evaluation](#14-evaluation)
15. [Tests](#15-tests)
16. [Sample Data](#16-sample-data)
17. [Troubleshooting and Technical Notes](#17-troubleshooting-and-technical-notes)
18. [Package Versions](#18-package-versions)
19. [Suggested Extensions](#19-suggested-extensions)
20. [Author](#20-author)

---

## 1. Overview

This project demonstrates how to build a multi-tenant, enterprise-grade RAG system in .NET without depending on Python. The system:

- Runs **fully offline and deterministically** with a fake provider (`Fake`), so it works without API keys and without cost.
- Switches to any OpenAI-compatible provider (OpenAI, an Azure OpenAI gateway, or a local OpenAI-compatible server such as Ollama/vLLM) by changing **one line of DI** or one configuration key.
- Implements the three RAG architectures as independent, clean, swappable pipelines, plus an **LLM-based Router** (with deterministic fallback) that sends each question to the right architecture.
- Enforces **tenant isolation server-side** for all three architectures; the client can never choose the tenant in the request body.
- Supports real storage in **Qdrant** (vector) and **Neo4j** (graph) through Docker Compose, with an explicit option to fall back to an in-memory implementation when those services are unreachable.
- Evaluates scenarios with `Microsoft.Extensions.AI.Evaluation` and generates HTML/JSON reports.

### High-Level Architecture

```text
                              ┌──────────────────────────────────────────────┐
  Client ── X-Api-Key ───────▶│  SecurityMiddleware                          │
                              │  API Key → Tenant Registry (server-side)     │
                              │  ITenantContext.Resolve(tenant)              │
                              └──────────────────────┬───────────────────────┘
                                                     ▼
                              ┌──────────────────────────────────────────────┐
                              │  POST /api/rag/ask  →  IRagRouter            │
                              │  LLM Router (Structured Output)              │
                              │    └─ fallback: RoutingHeuristics            │
                              └───────┬──────────────┬──────────────┬────────┘
                                      ▼              ▼              ▼
                              ┌────────────┐  ┌────────────┐  ┌──────────────┐
                              │ ClassicRag │  │  GraphRag  │  │  AgenticRag  │
                              └─────┬──────┘  └─────┬──────┘  └──────┬───────┘
                                    ▼               ▼                ▼
                              VectorData      Neo4j / Cypher    Agent Framework
                              Qdrant /        (or InMemory)     + SK Plugins
                              InMemory                          (SQL + Vector + REST)
                                    │               │                │
                                    └───────┬───────┴────────────────┘
                                            ▼
                              IChatClient (Middleware: Logging → OTel → Cache → Retry → Provider)
```

---

## 2. The Three RAG Architectures

### 2.1 Classic RAG — "Grounded Answer"

```text
TextChunker → IEmbeddingGenerator → VectorData / Qdrant → IChatClient → Grounded Answer
```

| Aspect | Details |
|---|---|
| **Packages** | `Microsoft.Extensions.AI`, `Microsoft.Extensions.VectorData` (with `CommunityToolkit.VectorData.Qdrant`, `CommunityToolkit.VectorData.InMemory`, and `Qdrant.Client`) |
| **Signature feature** | **Swap LLM providers in 1 line of DI** |
| **Use cases** | Multi-tenant document Q&A and fast APIs |
| **Output** | Context-grounded answer with numbered references `[1]`, `[2]` and `document` citations |

**Implemented flow:**

1. **Indexing** (`ClassicRagIndexer`): document → `SemanticKernelTextChunker` (built on `Microsoft.SemanticKernel.Text.TextChunker` with line/paragraph/overlap settings) → `KnowledgeChunkRecord` with deterministic `Guid` keys (SHA-256 of `tenantId:documentId:chunkIndex`) → batched embeddings → stored in `VectorData`.
2. **Querying** (`ClassicRagPipeline`): the question is embedded with `IEmbeddingGenerator` → `VectorKnowledgeSearch` runs a Top-K search with the server-side filter `r => r.TenantId == tenantId` → numbered context blocks are built → `IChatClient` produces a grounded answer → a `RagAnswer` with citations (`Index`, `SourceId`, `Title`, `Snippet`, `Score`) is returned.
3. **Storage** (`VectorDataKnowledgeChunkStore`): on first use, it probes Qdrant via `QdrantClient.ListCollectionsAsync` (with a configurable timeout). On success it uses `QdrantVectorStore` (gRPC on port `6334`); otherwise, if `Storage:AllowInMemoryFallback=true`, it falls back to `InMemoryVectorStore`. The active backend is exposed via `IKnowledgeChunkStore.Backend` and `/health`.

### 2.2 Graph RAG — "Connected Answer"

```text
Structured Output → Neo4j (Cypher) → Cypher Traversal → IChatClient → Connected Answer
```

| Aspect | Details |
|---|---|
| **Packages** | `Microsoft.SemanticKernel`, `Neo4j.Driver` |
| **Signature feature** | **Extract entity triples via JSON schema** |
| **Use cases** | Entity relationships in legal, healthcare, ERP, and supply-chain domains |
| **Output** | Connected answer built from graph facts with `graph` citations |

**Implemented flow:**

1. **Extraction** (`GraphEntityExtractor`): each document is processed through Semantic Kernel (`Kernel.InvokePromptAsync` with `PromptExecutionSettings`), requesting JSON matching the `GraphExtractionResult` schema (`entities[]` and `triples[]` with `subject`, `predicate`, `object`, and `evidence` fields). The final output is forced onto `IChatClient` via `ChatResponseFormat.ForJsonSchema<GraphExtractionResult>`.
2. **Graph storage** (`Neo4jGraphStore`): for each triple, Cypher `MERGE`s `(:Entity {tenantId, name})` nodes and a `[:RELATED {tenantId, predicate, documentId}]` relationship (with `evidence`). Re-indexing a tenant first deletes that tenant's previous data with `MATCH (n:Entity {tenantId}) DETACH DELETE n`.
3. **Retrieval** (`GraphRagPipeline`): meaningful keywords are extracted from the question with `GraphKeywordExtractor`; Cypher runs with a mandatory `tenantId` filter on both endpoints and on the relationship itself; facts are re-ranked in C#; facts are added to the prompt as lines like `- (Subject)-[PREDICATE]->(Object) [source: docId]`, and `IChatClient` produces the "connected" answer with graph citations.
4. **Fallback**: when Neo4j is unreachable (and `Storage:AllowInMemoryFallback` is enabled), `InMemoryGraphStore` is used with a separate partition per tenant and the same scoring algorithm. A Gremlin implementation could also be added by introducing a new `IGraphStore` without touching the pipeline.
5. **Technical note**: Semantic Kernel's `IChatClient` bridge does not map `response_format` from `PromptExecutionSettings.ExtensionData` into `ChatOptions.ResponseFormat`. For that reason, `GraphEntityExtractor` wraps the client in an internal adapter (`StructuredResponseFormatChatClient`) that injects the JSON Schema response format while the Kernel call runs. This ensures both the fake provider and real LLMs receive exactly the same schema.

### 2.3 Agentic RAG — "Refined Answer"

```text
Agent Framework → Auto Tool Calling → SQL + Vector Plugins → Self-Verify → Refined Answer
```

| Aspect | Details |
|---|---|
| **Packages** | `Microsoft.Agents.AI`, `Microsoft.SemanticKernel` |
| **Storage** | Hybrid: Vector (Qdrant/InMemory) + EF Core (SQLite) + REST API |
| **Signature feature** | **Expose C# methods as AI plugins** |
| **Use cases** | Enterprise copilots and multi-step workflows |
| **Output** | Final answer with `sql`, `rest`, and `vector` citations, plus `Verified`, `VerificationNotes`, and `Confidence` |

**Implemented flow:**

1. **Semantic Kernel plugins** (C# methods decorated with `[KernelFunction]` and `[Description]`):

| Plugin | Function (full agent tool name) | Data source | Tenant enforcement |
|---|---|---|---|
| `InventoryPlugin` | `get_orders` → `Inventory_get_orders` | EF Core / SQLite (`OperationsDbContext`) | `o.TenantId == tenantId` (from `ITenantContext`) |
| `InventoryPlugin` | `get_customers` → `Inventory_get_customers` | EF Core / SQLite | `c.TenantId == tenantId` |
| `KnowledgePlugin` | `search_documents` → `Knowledge_search_documents` | `IKnowledgeSearch` (VectorData) | Server-resolved tenant filter in the vector store |
| `ShipmentsPlugin` | `get_shipment` → `Shipments_get_shipment` | `IShipmentApiClient` (mock REST or real API) | `tenantId` from `ITenantContext` is passed to the API |

2. **Agent construction** (`AgenticRagPipeline`): plugins are created via `KernelPluginFactory.CreateFromObject(plugin, "PluginName")` and exposed as `AITool`s via `plugin.AsAIFunctions(kernel)`; `IChatClient.AsAIAgent(instructions, name, description, tools)` then builds a `ChatClientAgent` from the Microsoft Agent Framework, and `agent.RunAsync(question, session)` executes the **Auto Tool Calling** loop.
3. **Evidence collection**: `FunctionCallContent` and `FunctionResultContent` items are extracted from the agent response messages; each tool result becomes a citation (`sql` / `rest` / `vector`) and an evidence line.
4. **Self-Verify** (`SelfVerifier`): a Structured Output request (`SelfVerificationResult`: `isSupported`, `confidence`, `issues`, `refinedAnswer`) asks `IChatClient` whether every claim in the draft answer is directly supported by the collected evidence.
   - When `isSupported=true`, the answer (or `refinedAnswer` if provided) is accepted.
   - When `false`, a **Refinement** step runs with the `[[REFINE]]` instruction using only the evidence, and the corrected answer is returned.
   - With `AgenticRag:EnableSelfVerification=false` the step is skipped entirely (`Verified=null`).
5. **No tenant parameter is exposed to the LLM**: plugins always read the tenant from the injected `ITenantContext`, so the model cannot forge or switch tenants.

---

## 3. Rule of Thumb and Router

### Architecture Rule of Thumb

| Stage | Recommendation |
|---|---|
| **Start** | Start with **Classic RAG**; it is fast, cheap, and sufficient for most documentation Q&A. |
| **Add Graph RAG** | When **relationships between entities** drive the answer (who uses what, dependencies, company/region connections, supply chain, compliance). |
| **Router + Agentic RAG** | For **complex, multi-step workflows** that need live systems (orders, shipments, invoices) or combine Vector + SQL + REST. |

### Implemented Router (`RagRouter`)

- First asks `IChatClient` for Structured Output (`RouterDecisionDto`: `route`, `confidence`, `reasoning`) to choose `classic`, `graph`, or `agentic` (`Strategy = "llm-router"`).
- If the LLM call fails (or the response is invalid), it automatically falls back to `RoutingHeuristics.Classify(question)` (`Strategy = "heuristic-fallback"`).
- If the selected architecture is not registered, it falls back to Classic RAG per the rule of thumb.
- The routing decision is attached to `RagAnswer.Routing` and included in the API response.

**Heuristic rules (summary):**

| Signal in the question | Architecture |
|---|---|
| tracking, shipment, delivery, order, invoice, account, calculate, reconcile, workflow, multi-step, ... | Agentic |
| relationship, connected, dependency, depends on, uses, provides, hosts, between ... X and Y, which companies ... | Graph |
| Everything else (default) | Classic |

---

## 4. .NET Production Checklist

| Checklist item | Implementation in this project |
|---|---|
| **Abstractions** | Every pipeline and the router depend only on `IChatClient` and `IEmbeddingGenerator<string, Embedding<float>>` from `Microsoft.Extensions.AI`; no pipeline depends directly on a provider-specific SDK. |
| **Middleware** | `Logging → OpenTelemetry → DistributedCache → Retry → Provider` chain on both chat and embedding clients, ordered and configured from the `AI` section. |
| **Security** | `Enforce TenantId server-side`: `X-Api-Key → Tenant` mapping exists only in server configuration; the request model has no `TenantId` field; tenant filters are applied in the vector store, Cypher, EF Core, and plugins; admin endpoints use `X-Admin-Key` with constant-time comparison. |
| **Evaluation** | `RagArchitecture.Evaluation` project built on `Microsoft.Extensions.AI.Evaluation`, `.Quality`, and `.Reporting`: six evaluators, HTML/JSON reports, and disk-based result storage. |
| **Fallback & resilience** | Exponential-backoff retries for transient failures, distributed caching, database probe timeouts, and in-memory fallback in development. |
| **Observability** | OpenTelemetry traces for ASP.NET Core and AI middleware (following GenAI semantic conventions) with a configurable console exporter. |
| **Tests** | 42 automated tests (Unit, Pipeline, Evaluation, API via `WebApplicationFactory`, and real Qdrant/Neo4j integration tests). |

---

## 5. Solution Structure

The solution file is `RagArchitecture.slnx` (the modern .NET solution format). Package versions are managed centrally with **Central Package Management** in `Directory.Packages.props`, and shared build settings live in `Directory.Build.props`.

```text
RagArchitecture/
├─ RagArchitecture.slnx
├─ Directory.Build.props            # net11.0, Nullable, ImplicitUsings, analyzers
├─ Directory.Packages.props         # centralized package versions
├─ nuget.config                     # nuget.org only (reproducible restore)
├─ docker-compose.yml               # Qdrant + Neo4j
├─ README.md                        # this document (English)
├─ README.fa.md                     # Persian version
├─ src/
│  ├─ RagArchitecture.Core/         # models, contracts, tenancy, options, RoutingHeuristics
│  ├─ RagArchitecture.Ai/           # providers (Fake/OpenAI), middleware (Caching/OTel/Retry), router
│  ├─ RagArchitecture.Data/         # EF Core SQLite, entities, seeder, sample document catalog
│  ├─ RagArchitecture.ClassicRag/   # TextChunker, indexer, VectorData store, vector search, pipeline
│  ├─ RagArchitecture.GraphRag/     # graph extraction, Neo4j/InMemory store, Cypher, pipeline
│  ├─ RagArchitecture.AgenticRag/   # SK plugins, shipments REST client, self-verifier, pipeline
│  ├─ RagArchitecture.Evaluation/   # scenarios, runner, HTML/JSON reports
│  └─ RagArchitecture.Api/          # Program, SecurityMiddleware, endpoints, startup seeder
└─ tests/
   └─ RagArchitecture.Tests/        # xUnit: unit, pipeline, router, evaluation, API, integration
```

### Project Responsibilities

| Project | Main responsibility | Key types and files |
|---|---|---|
| **Core** | Infrastructure-independent core | `RagArchitectureKind`, `RagQuery`, `RagAnswer`, `Citation`, `RetrievedChunk`, `KnowledgeDocument`, `IRagPipeline`, `IRagRouter`, `IDocumentIndexer`, `IKnowledgeSearch`, `IKnowledgeDocumentCatalog`, `ITenantContext`, `ITenantRegistry`, `TenantRegistry`, `RoutingHeuristics`, `StorageOptions` |
| **Ai** | AI provider integration and AI middleware | `FakeChatClient` (deterministic and observable for tests), `FakeEmbeddingGenerator` (feature hashing with normalized vectors), `FakeTripleExtractor`, `RetryChatClient` / `RetryEmbeddingGenerator`, `TransientErrorDetector`, `RagRouter`, `AddRagAi` / `AddFakeAiProvider` / `AddOpenAiCompatibleAiProvider` |
| **Data** | Operational data and sample documents | `OperationsDbContext` (SQLite; `Customers`, `Orders` with `TenantId` on every row), `DatabaseSeeder`, `SampleDocumentCatalog`, `SampleData` |
| **ClassicRag** | Complete Classic RAG implementation | `SemanticKernelTextChunker`, `KnowledgeChunkRecord` (VectorData attributes, 384-dim vector), `VectorDataKnowledgeChunkStore`, `ClassicRagIndexer`, `VectorKnowledgeSearch`, `ClassicRagPipeline` |
| **GraphRag** | Complete Graph RAG implementation | `GraphEntityExtractor`, `IGraphStore`, `Neo4jGraphStore`, `InMemoryGraphStore`, `GraphRagIndexer`, `GraphRagPipeline`, `GraphKeywordExtractor` |
| **AgenticRag** | Complete Agentic RAG implementation | `KnowledgePlugin`, `InventoryPlugin`, `ShipmentsPlugin`, `ShipmentApiClient` (with `MockShipments`), `SelfVerifier`, `AgenticRagPipeline` |
| **Evaluation** | Response quality evaluation | `RagEvaluationScenarios`, `RagEvaluationRunner`, `EvaluationOptions` |
| **Api** | HTTP host | `Program.cs`, `SecurityMiddleware`, `RagEndpoints`, `RagStartupSeeder`, `ApiModels`, `appsettings.json`, OpenAPI |
| **Tests** | Automated tests | `UnitTests`, `PipelineTests`, `EvaluationTests`, `ApiTests`, `InfrastructureIntegrationTests`, `RagTestHost` |

---

## 6. Request Flow

Example: `POST /api/rag/ask` with header `X-Api-Key: acme-demo-key` and the question "What is the status of order 1001 and its shipment?"

1. **`SecurityMiddleware`**: reads `X-Api-Key` → `ITenantRegistry.ResolveByApiKey` → resolves tenant `acme` into the current scoped `ITenantContext`, and adds the response header `X-Resolved-Tenant: acme`. An invalid key returns `401`.
2. **`/api/rag/ask` endpoint**: builds `RagQuery(question, topK)` and calls `IRagRouter.AnswerAsync`.
3. **`RagRouter`**: asks the LLM for Structured Output → `agentic` (or falls back to heuristics on error → `agentic`).
4. **`AgenticRagPipeline`**:
   - an agent is created with three plugins;
   - `Inventory_get_orders` / `Inventory_get_customers` run against SQLite filtered by `TenantId=acme`, `Shipments_get_shipment` calls REST with `tenantId=acme`, and `Knowledge_search_documents` runs a vector search when needed;
   - `SelfVerifier` checks the draft answer against the evidence and refines it if necessary.
5. The **JSON response** contains `answer`, `architecture`, `routing`, `citations`, `steps`, `verified`, `verificationNotes`, and `confidence`.

Real response excerpt (from a run against real Qdrant and Neo4j):

```json
{
  "answer": "Orders: Order 1001 - Acme Retail: 5 x Helios Database Enterprise License, total $60,000, status Paid, ordered 2026-11-02.\nShipment information: Shipment for order 1001 (Acme Retail): status In Transit, carrier DHL Express, tracking DHL-ACME-1001, estimated delivery 2026-12-20 - Departed EU hub.",
  "architecture": "Agentic",
  "confidence": 0.93,
  "verified": true,
  "routing": {
    "selected": "Agentic",
    "confidence": 0.92,
    "reasoning": "...",
    "strategy": "llm-router"
  },
  "citations": [
    {
      "index": null,
      "sourceId": "Inventory_get_orders",
      "title": "Operations database (EF Core / SQL)",
      "snippet": "Order 1001 - Acme Retail: ...",
      "score": null,
      "kind": "sql"
    },
    {
      "index": null,
      "sourceId": "Shipments_get_shipment",
      "title": "Shipments API (REST)",
      "snippet": "Shipment for order 1001 ...",
      "score": null,
      "kind": "rest"
    }
  ]
}
```

---

## 7. Quick Start

### Prerequisites

- **.NET SDK 11** (developed and tested with `11.0.101`).
- **Docker Desktop** (optional; only needed for real Qdrant and Neo4j). Without Docker, the project automatically falls back to in-memory storage.
- Free ports: `5088` (API), `6333`/`6334` (Qdrant), `7474`/`7687` (Neo4j).

### A) Quick Start Without Docker (fully offline)

```bash
git clone https://github.com/ahmadsaadatdev/RagArchitecture.git
cd RagArchitecture
dotnet restore RagArchitecture.slnx
dotnet run --project src/RagArchitecture.Api
```

- API URL: `http://localhost:5088` (from `Properties/launchSettings.json`).
- Swagger UI: `http://localhost:5088/swagger` (Development only; click Authorize to enter `X-Api-Key` or `X-Admin-Key`).
- Default `Storage:AllowInMemoryFallback=true`; if Qdrant/Neo4j are unreachable, a short-timeout probe runs and the app switches to InMemory with a warning in the logs.
- Default provider is `Fake`, so no LLM API key is required.
- Local demo keys and the Neo4j password live in `appsettings.Development.json`; `appsettings.json` itself contains no real secrets.

### B) Full Run with Real Qdrant and Neo4j

```bash
docker compose up -d
docker compose ps
dotnet run --project src/RagArchitecture.Api
```

- Qdrant: ports `6333` (REST/dashboard at `http://localhost:6333/dashboard`) and `6334` (gRPC, used by `Qdrant.Client`).
- Neo4j: ports `7474` (Browser at `http://localhost:7474`) and `7687` (Bolt). Credentials: `neo4j` / `rag-password`.
- Persistent volumes: `qdrant-data` and `neo4j-data`.
- Once the services are ready, `/health` reports `vectorBackend: "Qdrant"` and `graphBackend: "Neo4j"`, and the startup seeder indexes the two tenants' sample data into both stores.

> **Stopping services:** `docker compose down` (add `-v` to remove volumes/data).

### C) Build and Run Tests

```bash
dotnet build RagArchitecture.slnx
dotnet test RagArchitecture.slnx
```

- Real integration tests require Qdrant and Neo4j to be running; when the services are unreachable they are automatically **skipped** (not failed).
- With both services running, this repository passes **42/42 tests** (0 failed, 0 skipped).

### About `nuget.config`

A `nuget.config` at the repository root pins restore to the official `nuget.org` feed only (`<clear />`), preventing restores from hanging on unreachable internal package sources and keeping builds reproducible.

---

## 8. Configuration (appsettings)

File: `src/RagArchitecture.Api/appsettings.json`.

### `AI` Section

| Key | Default | Description |
|---|---|---|
| `Provider` | `Fake` | `Fake` (offline/deterministic) or `OpenAI` (any OpenAI-compatible endpoint) |
| `Endpoint` | `null` | Custom OpenAI-compatible base URL; empty means `api.openai.com` |
| `ApiKey` | `null` | Real provider key (in production supply via User-Secrets/Environment, e.g. `AI__ApiKey`) |
| `ChatModel` | `gpt-4o-mini` | Chat model name |
| `EmbeddingModel` | `text-embedding-3-small` | Embedding model name (for a real provider) |
| `EmbeddingDimensions` | `384` | Embedding vector dimension |
| `EnableCaching` | `true` | Enables the distributed caching middleware (`IDistributedCache`) |
| `EnableOpenTelemetry` | `true` | Enables the OpenTelemetry middleware |
| `EnableSensitiveData` | `false` | Records raw prompt/response content in traces (development only) |
| `MaxRetries` | `3` | Maximum retries for transient failures |
| `BaseDelayMilliseconds` | `200` | Base delay for exponential backoff |
| `TelemetrySourceName` | `RagArchitecture.AI` | ActivitySource name |

### `Storage` Section

| Key | Default | Description |
|---|---|---|
| `VectorStore` | `Qdrant` | `Qdrant` or `InMemory` |
| `QdrantHost` / `QdrantPort` | `localhost` / `6334` | Qdrant gRPC endpoint |
| `QdrantApiKey` | `null` | For Qdrant instances with auth enabled |
| `CollectionName` | `rag_knowledge_chunks` | Vector collection name |
| `GraphStore` | `Neo4j` | `Neo4j` or `InMemory` |
| `Neo4jUri` / `Neo4jUser` / `Neo4jPassword` / `Neo4jDatabase` | `bolt://localhost:7687` / `neo4j` / empty in `appsettings.json`, `rag-password` in `appsettings.Development.json` / `neo4j` | Neo4j connection |
| `AllowInMemoryFallback` | `true` | Automatic fallback to InMemory when unreachable (set to `false` in production) |
| `ProbeTimeoutSeconds` | `2` | Initial connection probe timeout for Qdrant/Neo4j |

### `ClassicRag`, `GraphRag`, and `AgenticRag` Sections

| Section | Keys |
|---|---|
| `ClassicRag` | `MaxTokensPerLine=120`, `MaxTokensPerParagraph=180`, `OverlapTokens=30`, `DefaultTopK=4`, `CitationSnippetLength=220` |
| `GraphRag` | `DefaultMaxFacts=8`, `FetchMultiplier=6` |
| `AgenticRag` | `AgentName=EnterpriseCopilot`, `MaxToolIterations=6`, `ShipmentsApiBaseUrl=null` (empty = built-in mock), `EnableSelfVerification=true`, `CitationSnippetLength=240` |

### `Evaluation`, `Tenants`, `Admin`, `Startup`, and `Observability` Sections

| Section | Keys |
|---|---|
| `Evaluation` | `ReportsDirectory=App_Data/evaluation-reports`, `ExecutionName=rag-evaluation`, `EnableResponseCaching=false`, `Iterations=1` |
| `Tenants:Items[]` | `TenantId`, `DisplayName`, `ApiKey` — `ApiKey` is empty in `appsettings.json`; the demo keys for `acme` (`acme-demo-key`) and `globex` (`globex-demo-key`) live only in `appsettings.Development.json` |
| `Admin:ApiKey` | Empty in `appsettings.json`; `rag-admin-key` only in `appsettings.Development.json` (for admin and evaluation endpoints) |
| `Api:MaxRequestBodyBytes` | `262144` (256 KB) — Kestrel request-body limit; larger bodies receive `413` |
| `Startup:SeedOnStart` | `true` (creates/seeds SQLite and indexes vectors and graph on startup) |
| `Observability:EnableConsoleExporter` | `true` in Production, `false` in `appsettings.Development.json` |
| `ConnectionStrings:Operations` | Empty = `App_Data/operations.db` under ContentRoot; can be overridden with any connection string |

> **Security & secrets:** `appsettings.json` intentionally contains no real secrets: `Admin:ApiKey`, every `Tenants:Items[*]:ApiKey` and `Storage:Neo4jPassword` are empty. The local demo values (`acme-demo-key`, `globex-demo-key`, `rag-admin-key`, Neo4j `rag-password`) live only in `appsettings.Development.json`, which is loaded by `dotnet run` (Development profile) and is not loaded in Production. Outside Development/Testing, startup fails fast with an explicit error if `Admin:ApiKey`, any tenant `ApiKey`, `AI:ApiKey` (when `AI:Provider=OpenAI`), or `Storage:Neo4jPassword` (when `Storage:GraphStore=Neo4j`) is missing. Supply real values via environment variables (e.g. `Tenants__Items__0__ApiKey`, `Admin__ApiKey`, `AI__ApiKey`, `Storage__Neo4jPassword`), User-Secrets in Development (`dotnet user-secrets --project src/RagArchitecture.Api set Admin:ApiKey "..."`; `UserSecretsId` is configured in the API csproj), or a secret manager.

---

## 9. API and Sample Requests

### Endpoints

| Method | Path | Auth | Description |
|---|---|---|---|
| `GET` | `/health` | None | Health summary: active AI provider, vector/graph backends, `warnings`, and `status` (`ok` or `degraded` when in-memory fallback is active) |
| `GET` | `/health/live` | None | Liveness probe with no dependency checks (`{"status":"alive"}`) |
| `GET` | `/health/ready` | None | Readiness probe: checks SQLite and vector/graph store initialization; returns `200` with `status: degraded` when fallback is active and `503` on real failures |
| `GET` | `/swagger` | None | Swagger UI (Development only) with an Authorize button for `X-Api-Key` and `X-Admin-Key` |
| `POST` | `/api/rag/ask` | `X-Api-Key` | Router: automatically selects the architecture and answers |
| `POST` | `/api/rag/classic/ask` | `X-Api-Key` | Runs Classic RAG directly |
| `POST` | `/api/rag/graph/ask` | `X-Api-Key` | Runs Graph RAG directly |
| `POST` | `/api/rag/agentic/ask` | `X-Api-Key` | Runs Agentic RAG directly |
| `POST` | `/api/admin/reindex` | `X-Admin-Key` | Re-indexes all tenants or one tenant (`{ "tenantId": "acme" }`) |
| `POST` | `/api/evaluation/run` | `X-Admin-Key` | Runs evaluation scenarios and produces HTML/JSON reports |
| `GET` | `/openapi/v1.json` | None | OpenAPI document (in Development) |

**Question request body:**

```json
{ "question": "Your question text", "topK": 4 }
```

`topK` is optional. The request model has **no `TenantId` field**; if a client sends an extra `tenantId` property, it is ignored and the tenant is always derived from the API key.

**Input limits:** `question` (after trimming) is limited to 2000 characters and `topK`, when supplied, must be between 1 and 20; violations return `400` with `{"error":"..."}`. The evaluation endpoint accepts `executionName` only with ASCII letters, digits, `-` and `_` (max 80 characters), so report paths cannot escape the reports directory; unsafe names return `400`. Kestrel also limits request bodies to `Api:MaxRequestBodyBytes` (256 KB by default; larger bodies receive `413`).

**Response shape:**

```json
{
  "answer": "...",
  "architecture": "Classic | Graph | Agentic",
  "confidence": 0.91,
  "verified": true,
  "verificationNotes": "...",
  "citations": [
    {
      "index": 1,
      "sourceId": "doc-acme-support-policy",
      "title": "...",
      "snippet": "...",
      "score": 0.72,
      "kind": "document"
    }
  ],
  "steps": ["..."],
  "routing": {
    "selected": "Classic",
    "confidence": 0.9,
    "reasoning": "...",
    "strategy": "llm-router"
  }
}
```

Citation `kind` is one of `document` (Classic), `graph` (Graph), or `sql` / `rest` / `vector` (Agentic). `routing` is only populated on `/api/rag/ask`.

### Examples (`curl`)

```bash
# Health
curl http://localhost:5088/health

# Router — Classic question
curl -X POST http://localhost:5088/api/rag/ask \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: acme-demo-key" \
  -d '{"question":"How long does Acme Retail Premium Support take to respond to critical incidents?"}'

# Router — Graph question
curl -X POST http://localhost:5088/api/rag/ask \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: acme-demo-key" \
  -d '{"question":"Which companies use Helios Database?"}'

# Router — Agentic question (order + shipment)
curl -X POST http://localhost:5088/api/rag/ask \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: acme-demo-key" \
  -d '{"question":"What is the status of order 1001 and its shipment?"}'

# Direct architecture endpoints
curl -X POST http://localhost:5088/api/rag/classic/ask \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: globex-demo-key" \
  -d '{"question":"Which companies use Helios Database?"}'

curl -X POST http://localhost:5088/api/rag/agentic/ask \
  -H "Content-Type: application/json" \
  -H "X-Api-Key: globex-demo-key" \
  -d '{"question":"Track shipment for order 2002"}'

# Admin: re-index and evaluation
curl -X POST http://localhost:5088/api/admin/reindex \
  -H "Content-Type: application/json" \
  -H "X-Admin-Key: rag-admin-key" \
  -d '{}'

curl -X POST http://localhost:5088/api/evaluation/run \
  -H "Content-Type: application/json" \
  -H "X-Admin-Key: rag-admin-key" \
  -d '{"executionName":"demo-eval"}'
```

> On Windows PowerShell, use `curl.exe` with the same headers and body arguments.

### Real Output Examples

```text
GET /health (without Docker):
{"status":"degraded","aiProvider":"Fake","vectorStore":"Qdrant","graphStore":"Neo4j","vectorBackend":"InMemory","graphBackend":"InMemory","warnings":["Vector store is configured as 'Qdrant' but the active backend is 'InMemory' (in-memory fallback: data is lost on restart).","Graph store is configured as 'Neo4j' but the active backend is 'InMemory' (in-memory fallback: data is lost on restart)."]}

GET /health (with Docker):
{"status":"ok","aiProvider":"Fake","vectorStore":"Qdrant","graphStore":"Neo4j","vectorBackend":"Qdrant","graphBackend":"Neo4j","warnings":[]}

Router → Classic:
"Based on the provided context: Acme Retail Premium Support responds to critical incidents within one hour [1]. Acme Retail Premium Support operates in the EU region [1]."

Router → Graph (globex):
"According to the knowledge graph: Globex Analytics Service depends on Helios Database; Globex Corp stores in Helios Database; Globex Corp uses Helios Database."

Router → Agentic (acme):
"Orders: Order 1001 - Acme Retail: 5 x Helios Database Enterprise License, total $60,000, status Paid, ordered 2026-11-02.
Shipment information: Shipment for order 1001 (Acme Retail): status In Transit, carrier DHL Express, tracking DHL-ACME-1001, estimated delivery 2026-12-20 - Departed EU hub."

POST /api/admin/reindex (with real Qdrant and Neo4j):
vector=Qdrant, graph=Neo4j, tenants=2, chunks=3+2, facts=12+10

POST /api/evaluation/run:
scenarios=7, architectureMatches=7, averageMetric=4.0
```

---

## 10. Architecture Implementation Details

### 10.1 Classic RAG

| Component | File | Description |
|---|---|---|
| Chunking | `src/RagArchitecture.ClassicRag/Chunking/TextChunker.cs` | `ITextChunker` and `SemanticKernelTextChunker` built on `Microsoft.SemanticKernel.Text.TextChunker` (`SplitPlainTextLines` + `SplitPlainTextParagraphs` with overlap) |
| Vector record | `src/RagArchitecture.ClassicRag/Storage/KnowledgeChunkRecord.cs` | `[VectorStoreKey] Guid Key`; data fields (`TenantId` with `IsIndexed=true`, `DocumentId`, `Title`, `Content`, `ChunkIndex`, `Source`); `ReadOnlyMemory<float>` vector with 384 dimensions |
| Store | `src/RagArchitecture.ClassicRag/Storage/VectorDataKnowledgeChunkStore.cs` | Automatic Qdrant/InMemory selection at init; `UpsertAsync`, `DeleteTenantAsync`, `SearchAsync` with `VectorSearchOptions.Filter = r => r.TenantId == tenantId`, `CountAsync` |
| Indexer | `src/RagArchitecture.ClassicRag/Indexing/ClassicRagIndexer.cs` | Chunk → batched embeddings → upsert; deterministic keys for idempotent re-indexing; validates document ownership by tenant |
| Search | `src/RagArchitecture.ClassicRag/Search/VectorKnowledgeSearch.cs` | Injects `ITenantContext` (registered as Scoped); embeds the question, runs Top-K search, maps results to `RetrievedChunk` |
| Pipeline | `src/RagArchitecture.ClassicRag/Pipelines/ClassicRagPipeline.cs` | Numbered context prompt, `IChatClient` call, citation generation with indices matching `[n]`, confidence from the best score |

**Important DI note:** `IKnowledgeSearch` is registered as **Scoped** because it depends on `ITenantContext` (which is Scoped). Registering it as Singleton caused the root context to be used and threw `TenantNotResolvedException`. This was caught and fixed while writing the tests.

### 10.2 Graph RAG

| Component | File | Description |
|---|---|---|
| Models | `src/RagArchitecture.GraphRag/Models/GraphModels.cs` | `ExtractedEntity`, `ExtractedTriple`, `GraphExtractionResult`, `GraphFact` |
| Extraction | `src/RagArchitecture.GraphRag/Extraction/GraphEntityExtractor.cs` | Runs the prompt through Semantic Kernel plus the JSON Schema adapter; normalizes predicates to `UPPER_SNAKE_CASE`; ensures subject and object entities exist |
| Store | `src/RagArchitecture.GraphRag/Stores/Neo4jGraphStore.cs` | Cypher for `UpsertExtractionAsync` (`MERGE` entities and `RELATED` edges), `DeleteTenantAsync`, `SearchFactsAsync` (tenant filter + keyword/vector re-rank in C#), `CountFactsAsync` |
| In-memory store | `src/RagArchitecture.GraphRag/Stores/InMemoryGraphStore.cs` | Separate per-tenant partitions in `ConcurrentDictionary`s, sharing the `GraphFactScoring` algorithm |
| Indexer | `src/RagArchitecture.GraphRag/Indexing/GraphRagIndexer.cs` | Extracts the graph for each document and stores it; clears the tenant's previous data on re-index |
| Pipeline | `src/RagArchitecture.GraphRag/Pipelines/GraphRagPipeline.cs` | Keyword extraction, fact search, prompt built from `Graph facts ... Question: ...`, `graph` citations |

**Key Cypher (`Neo4jGraphStore`):**

```cypher
-- Upsert each triple
MERGE (s:Entity { tenantId: $tenantId, name: $subject })
ON CREATE SET s.type = $subjectType
MERGE (o:Entity { tenantId: $tenantId, name: $object })
ON CREATE SET o.type = $objectType
MERGE (s)-[r:RELATED { tenantId: $tenantId, predicate: $predicate, documentId: $documentId }]->(o)
SET r.evidence = $evidence

-- Delete a tenant's data
MATCH (n:Entity { tenantId: $tenantId }) DETACH DELETE n

-- Search facts (always tenant-scoped)
MATCH (s:Entity { tenantId: $tenantId })-[r:RELATED { tenantId: $tenantId }]->(o:Entity { tenantId: $tenantId })
WHERE size($keywords) = 0
   OR any(k IN $keywords WHERE toLower(s.name) CONTAINS k OR toLower(o.name) CONTAINS k OR toLower(r.predicate) CONTAINS k)
RETURN s.name AS subject, r.predicate AS predicate, o.name AS object,
       r.documentId AS documentId, r.evidence AS evidence
LIMIT $fetchLimit
```

`GraphFactScoring` scoring: keyword match in subject/object = 3 points, in predicate = 2, in evidence = 1; facts are sorted descending and the top N are kept.

### 10.3 Agentic RAG

| File | Description |
|---|---|
| `src/RagArchitecture.AgenticRag/Plugins/KnowledgePlugin.cs` | `[KernelFunction("search_documents")]` → `IKnowledgeSearch.SearchAsync` (TopK clamped to 1..10); returns numbered text with title, content, and score |
| `src/RagArchitecture.AgenticRag/Plugins/InventoryPlugin.cs` | `get_orders` (optional filter by order number or customer name using `EF.Functions.Like`, ordered by date, bounded `Take`) and `get_customers`; every query filters on `TenantId == tenantId` |
| `src/RagArchitecture.AgenticRag/Plugins/ShipmentsPlugin.cs` | `get_shipment` → `IShipmentApiClient.GetShipmentsAsync(tenantId, ...)` |
| `src/RagArchitecture.AgenticRag/ExternalApis/ShipmentApiClient.cs` | If `AgenticRag:ShipmentsApiBaseUrl` is configured, calls `GET {base}/shipments?tenantId=...&orderNumber=...&customerName=...` via `IHttpClientFactory`; otherwise serves deterministic, tenant-partitioned data from `MockShipments` |
| `src/RagArchitecture.AgenticRag/Verification/SelfVerifier.cs` | Structured Output with `ChatResponseFormat.ForJsonSchema<SelfVerificationResult>` on `IChatClient` |
| `src/RagArchitecture.AgenticRag/Pipelines/AgenticRagPipeline.cs` | Builds the agent with `IChatClient.AsAIAgent(...)`, runs `RunAsync`, extracts tool calls/results, runs self-verification, refines when rejected, and builds `RagAnswer` |

**Self-Verification response (`SelfVerificationResult`):**

```json
{
  "isSupported": true,
  "confidence": 0.93,
  "issues": [],
  "refinedAnswer": "..."
}
```

**Note on `Microsoft.Agents.AI`:** the `AIAgent` base class lives in `Microsoft.Agents.AI.Abstractions`, while the `AsAIAgent` and `RunAsync` extension methods come from the `Microsoft.Agents.AI` package. `response.Messages` contains the intermediate tool-calling messages, and the pipeline walks their `Contents` to build citations and evidence.

### 10.4 Router and Heuristics

- `RagRouter` (Scoped) indexes all registered `IRagPipeline` implementations by `Architecture`.
- `RoutingHeuristics.Classify(question)` in `src/RagArchitecture.Core/Routing/RoutingHeuristics.cs` implements the deterministic rules used as the router's fallback.
- In Fake mode, `FakeChatClient` turns Structured Output requests whose schema contains `"route"` into JSON using the same heuristics, keeping tests deterministic. With a real provider, the LLM itself makes the routing decision.

---

## 11. Security and Multi-Tenancy

### Security Model

1. **Tenant identity lives only on the server**: the `ApiKey → TenantDefinition` mapping is part of the server's `Tenants:Items` configuration. `TenantRegistry.ResolveByApiKey` looks up keys with an exact comparison (`StringComparison.Ordinal`).
2. **`SecurityMiddleware`**:
   - `/api/rag/**` requires `X-Api-Key`; an invalid key returns `401` with a JSON body. On success, `ITenantContext.Resolve(tenant)` is called and the response includes `X-Resolved-Tenant`.
   - `/api/admin/**` and `/api/evaluation/**` require `X-Admin-Key`, compared against `Admin:ApiKey` in **constant time** (`CryptographicOperations.FixedTimeEquals` over bytes).
   - `/health`, `/health/live`, `/health/ready` and `/openapi/**` require no key.
3. **Request model has no tenant**: `AskRequest` only has `Question` and `TopK`. Even if a client sends `tenantId` in the JSON body, it is ignored.
4. **Tenant filtering is enforced in every layer**:
   - **Qdrant/VectorData**: `VectorSearchOptions.Filter = r => r.TenantId == tenantId`; deletion and counting are filtered too.
   - **Neo4j/Cypher**: every query (search, count, delete) applies the `tenantId` condition to nodes and relationships.
   - **EF Core**: every query in `InventoryPlugin` includes `TenantId == _tenantContext.TenantId`.
   - **Vector plugin**: `KnowledgePlugin` depends on `IKnowledgeSearch`, which itself uses `ITenantContext`.
   - **REST plugin**: `tenantId` is read from `ITenantContext` and passed to `IShipmentApiClient`; there is no tenant parameter in the tool schema for the LLM to tamper with.
5. **Input validation and errors**: empty question → `400`; invalid key → `401`; unknown tenant in re-index → `404`; unexpected errors are handled with `UseExceptionHandler` and `AddProblemDetails`.
6. **Unresolved tenant fails closed**: accessing `TenantContext.TenantId` before resolution throws `TenantNotResolvedException`, preventing accidental access to data.

### Multi-Tenancy Tests

- The shared question "Which companies use Helios Database?" returns only Acme facts for `acme` and only Globex facts for `globex` (both tenants contain the shared term "Helios Database").
- The question "How long are payment records retained in the EU region?" for `globex` never returns Acme documents.
- For `globex`, asking about order `1001` (owned by `acme`) through the Agentic endpoint never reveals "Acme Retail", `DHL-ACME-1001`, or the `60,000` amount.
- Sending `tenantId: "globex"` in the body with the Acme key is ignored and the answer remains Acme's.
- Calling `/api/admin/reindex` or `/api/evaluation/run` even with a valid tenant key returns `401` (admin key required).

### Production Recommendations

- Set `Storage:AllowInMemoryFallback` to `false` in production so database outages are not silently hidden.
- Keep `AI:EnableSensitiveData` set to `false` (except for controlled debugging).
- Never hard-code keys in configuration; use a secret store or environment variables.
- Protect Qdrant behind an API key/TLS and Neo4j with a strong password and TLS where required.
- Register Redis (or another shared `IDistributedCache`) in production; the code automatically enables `UseDistributedCache` so caching is shared across instances.

---

## 12. Middleware and Observability

### AI Middleware Chain (`AiServiceCollectionExtensions`)

```text
Logging → OpenTelemetry (optional) → Distributed Caching (optional) → Retry → Provider
```

- **Logging**: `UseLogging(loggerFactory)` from `Microsoft.Extensions.AI`.
- **OpenTelemetry**: `UseOpenTelemetry(loggerFactory, sourceName, configure)` controlled by `AI:EnableOpenTelemetry` and `AI:EnableSensitiveData`.
- **Caching**: `UseDistributedCache(IDistributedCache)` controlled by `AI:EnableCaching`; if no `IDistributedCache` is registered, `AddDistributedMemoryCache` is added automatically.
- **Retry**: custom `RetryChatClient` and `RetryEmbeddingGenerator` middleware with exponential backoff and transient-error detection (`TransientErrorDetector`: `HttpRequestException`, `TimeoutException`, `IOException`, `TaskCanceledException` when not cancelled by the caller, and 408/429/5xx responses).
- The same chain is built for `IEmbeddingGenerator<string, Embedding<float>>`.

### OpenTelemetry in the API

- In `Program.cs`: `AddOpenTelemetry().WithTracing(...)` with `AddSource(telemetrySourceName)` and `AddAspNetCoreInstrumentation()`; console export is controlled by `Observability:EnableConsoleExporter`.
- The `Microsoft.Extensions.AI` middleware emits GenAI traces under the configured source name (`RagArchitecture.AI`).

### Provider Swapping Options

- `AddRagAi(configuration)`: chooses between `Fake` and `OpenAI` based on `AI:Provider`.
- `AddFakeAiProvider(configuration?)`: registers `FakeChatClient` (singleton) and `IChatClient` with the middleware; `FakeChatClient` is also directly resolvable from DI so tests can inspect `Invocations`.
- `AddOpenAiCompatibleAiProvider(configuration)`: builds an `OpenAIClient` using `AI:ApiKey` and the optional `AI:Endpoint`, and registers `GetChatClient(...).AsIChatClient()` and `GetEmbeddingClient(...).AsIEmbeddingGenerator(dimensions)`.

---

## 13. Swapping Providers with One Line

### Option 1 — Configuration (no code change)

In `appsettings.json` (or environment variables):

```json
{
  "AI": {
    "Provider": "OpenAI",
    "ApiKey": "sk-...",
    "Endpoint": "https://api.openai.com/v1",
    "ChatModel": "gpt-4o-mini",
    "EmbeddingModel": "text-embedding-3-small",
    "EmbeddingDimensions": 384
  }
}
```

For example, with a local OpenAI-compatible server (Ollama/vLLM):

```json
{
  "AI": {
    "Provider": "OpenAI",
    "ApiKey": "local-key",
    "Endpoint": "http://localhost:11434/v1",
    "ChatModel": "llama3.1",
    "EmbeddingModel": "nomic-embed-text",
    "EmbeddingDimensions": 384
  }
}
```

### Option 2 — One Line in `Program.cs`

```csharp
// Current line:
builder.Services.AddRagAi(builder.Configuration);

// Switch to a real OpenAI-compatible provider:
builder.Services.AddOpenAiCompatibleAiProvider(builder.Configuration);

// Or switch back to offline Fake:
builder.Services.AddFakeAiProvider(builder.Configuration);
```

**Note on embedding dimensions:** `KnowledgeChunkRecord` declares `[VectorStoreVector(384)]` and the default `AI:EmbeddingDimensions` is `384`. If your real embedding model only supports another dimension (or the existing Qdrant collection was created with a different size), update both `AiOptions.DefaultEmbeddingDimensions` (and therefore the record attribute) and `AI:EmbeddingDimensions`, then recreate the collection. Models such as `text-embedding-3-small` support the `dimensions=384` parameter.

---

## 14. Evaluation

### Components

- **Scenarios** (`src/RagArchitecture.Evaluation/Scenarios/RagEvaluationScenarios.cs`): seven end-to-end scenarios, each with a tenant, question, ground-truth answer, and expected architecture:

| Scenario | Tenant | Expected architecture |
|---|---|---|
| `classic-support-response-time` | acme | Classic |
| `classic-payment-record-retention` | acme | Classic |
| `graph-companies-using-helios` | acme | Graph |
| `graph-acme-connectivity` | acme | Graph |
| `agentic-order-status` | acme | Agentic |
| `agentic-shipment-tracking` | acme | Agentic |
| `agentic-globex-delayed-shipment` | globex | Agentic |

- **Runner** (`src/RagArchitecture.Evaluation/Reporting/RagEvaluationRunner.cs`): creates an isolated scope per scenario, resolves `ITenantContext` for the scenario's tenant, and gets the answer through `IRagRouter`. It then uses `DiskBasedReportingConfiguration.Create(...)` and `CreateScenarioRunAsync(...)` to call `scenarioRun.EvaluateAsync(messages, modelResponse, additionalContext)`.
- **Evaluators** (from `Microsoft.Extensions.AI.Evaluation.Quality`):
  - `GroundednessEvaluator` with `GroundednessEvaluatorContext`
  - `RelevanceEvaluator`
  - `RetrievalEvaluator` with `RetrievalEvaluatorContext`
  - `CompletenessEvaluator` with `CompletenessEvaluatorContext` (scenario ground truth)
  - `FluencyEvaluator`
  - `CoherenceEvaluator`
- **Reports**: results are stored in `DiskBasedResultStore` and written as HTML and JSON files via `HtmlReportWriter` and `JsonReportWriter` under `Evaluation:ReportsDirectory` (default `App_Data/evaluation-reports`):

```text
App_Data/evaluation-reports/
├─ results/<executionName>/<scenarioName>/<iteration>.json
└─ reports/<executionName>.html
   reports/<executionName>.json
```

- **Output (`EvaluationRunSummary`)**: includes `executionName`, `executedAt`, `scenarioCount`, `architectureMatchCount`, `averageMetric`, `metricAverages` (for the six metrics), `scenarios` (per-scenario details including answer, citations, verified flag, and scores), and the report file paths.

### Running Evaluation

- Through the API: `POST /api/evaluation/run` with the `X-Admin-Key` header.
- In tests: `EvaluationTests` uses `RagTestHost` with temporary report directories.

Real run with the fake provider: `scenarioCount=7`, `architectureMatchCount=7`, `averageMetric=4.0`; all six metrics have values and the HTML/JSON files are produced.

> The fake provider plays along with the Evaluation judge prompts (prompts containing "expert in evaluating" and `<S0>...` tags) and returns valid deterministic scores. With a real provider, the judges evaluate using the actual model.

---

## 15. Tests

Test project: `tests/RagArchitecture.Tests` (xUnit 2.9.3, `Microsoft.NET.Test.Sdk`, `Microsoft.AspNetCore.Mvc.Testing`).

| File | Coverage |
|---|---|
| `UnitTests.cs` | Routing heuristics, TextChunker (short doc, long text with overlap, empty text), FakeEmbeddingGenerator (determinism, normalization, semantic ordering), chat/embedding retry (transient vs. non-transient errors), middleware builder composition |
| `PipelineTests.cs` | Classic (grounded answer, numbered citations, tenant isolation), Graph (connected facts, graph citations, no cross-tenant fact leakage), Agentic (auto tool calling over SQL + REST, self-verification, vector plugin, self-verifier rejecting an unsupported draft, self-verification disabled), Router (Classic/Graph/Agentic, fallback on LLM error, heuristic rules), provider swap (clear `AI:ApiKey` error for OpenAI mode, Fake as default) |
| `EvaluationTests.cs` | Full run of all 7 scenarios, architecture matches, values for all six metrics, HTML/JSON report generation and validation, reading results back from `DiskBasedResultStore`, judge invocation tracking |
| `ApiTests.cs` | `WebApplicationFactory<Program>` with `RagApiFactory`: `/health` and live/ready probes (including degraded mode), 401 auth behavior, ignoring tenant from the body, Router and direct endpoints, tenant isolation at the API level, question/topK limits and unsafe execution names, admin endpoints (re-index all/one tenant, evaluation), OpenAPI document |
| `InfrastructureIntegrationTests.cs` | Real Qdrant (embedding storage/count/search with tenant filtering) and Neo4j (Cypher, fact count, tenant isolation). Automatically skipped via `QdrantFact`/`Neo4jFact` attributes when the services are unreachable |
| `Infrastructure/RagTestHost.cs` | Builds a full service provider for tests with temporary SQLite, fake provider, in-memory backends (or overrideable), and automatic seeding |

### Running Tests

```bash
# All tests
dotnet test RagArchitecture.slnx

# Only the real integration tests (requires docker compose up -d)
dotnet test tests/RagArchitecture.Tests/RagArchitecture.Tests.csproj --filter "FullyQualifiedName~InfrastructureIntegrationTests"

# Skip integration tests
RAG_SKIP_INTEGRATION_TESTS=1 dotnet test RagArchitecture.slnx
```

### Integration Test Environment Variables

| Variable | Default | Description |
|---|---|---|
| `RAG_QDRANT_HOST` / `RAG_QDRANT_PORT` | `127.0.0.1` / `6334` | Qdrant gRPC endpoint |
| `RAG_NEO4J_URI` | `bolt://127.0.0.1:7687` | Neo4j Bolt endpoint |
| `RAG_NEO4J_USER` / `RAG_NEO4J_PASSWORD` | `neo4j` / `rag-password` | Neo4j credentials |
| `RAG_SKIP_INTEGRATION_TESTS` | unset | Set to `1` to skip every integration test |

**Result for this repository:** with Qdrant and Neo4j running, **42 of 42 tests pass** (including the 2 real integration tests); without Docker, 40 pass and 2 are skipped.

---

## 16. Sample Data

### Tenants and Keys

| Tenant | DisplayName | ApiKey |
|---|---|---|
| `acme` | Acme Retail | `acme-demo-key` |
| `globex` | Globex Corp | `globex-demo-key` |

Admin key: `rag-admin-key` (`Admin:ApiKey`).

### Knowledge Documents (`SampleData.Documents`)

| ID | Tenant | Title | Key content |
|---|---|---|---|
| `doc-acme-aurora-platform` | acme | Aurora Cloud Platform Overview | Aurora Cloud provides Helios Database; hosted in the EU region; encryption at rest and point-in-time recovery |
| `doc-acme-payments-runbook` | acme | Acme Retail Payments Runbook | Uses Helios Database for payment processing; connects through a private network; payment records are retained for **seven years** in the EU region |
| `doc-acme-support-policy` | acme | Acme Retail Premium Support Policy | Critical incidents answered within **one hour**; standard requests within **four hours** |
| `doc-globex-analytics-platform` | globex | Globex Analytics Platform | Globex Corp uses Helios Database; US region; the Analytics service depends on Helios Database |
| `doc-globex-security-policy` | globex | Globex Corp Security Policy | Multi-factor authentication (MFA) for all employees; audit logs retained for three years |

> Both tenants contain the shared term "Helios Database" to make tenant-isolation tests meaningful.

### Operational SQLite Data (`SampleData` / `DatabaseSeeder`)

**Customers:**

| Tenant | Name | Region | Email |
|---|---|---|---|
| acme | Acme Retail | EU | support@acme-retail.example |
| acme | Northwind Traders | EU | ops@northwind.example |
| globex | Globex Corp | US | security@globex.example |

**Orders:**

| Tenant | OrderNumber | Customer | Product | Qty | Amount | Status | Date |
|---|---|---|---|---|---|---|---|
| acme | `1001` | Acme Retail | Helios Database Enterprise License | 5 | $60,000 | Paid | 2026-11-02 |
| acme | `1002` | Acme Retail | Helios Database Standard License | 10 | $25,000 | Paid | 2026-11-15 |
| acme | `1003` | Northwind Traders | Helios Payments API | 1 | $18,500 | Pending | 2026-11-28 |
| globex | `2001` | Globex Corp | Helios Database Enterprise License | 2 | $24,000 | Paid | 2026-11-10 |
| globex | `2002` | Globex Corp | Helios Database Premium Support | 1 | $12,000 | Processing | 2026-12-01 |

**Shipments (`MockShipments`):**

| Tenant | OrderNumber | Customer | Carrier | TrackingNumber | Status | ETA | Latest update |
|---|---|---|---|---|---|---|---|
| acme | `1001` | Acme Retail | DHL Express | `DHL-ACME-1001` | In Transit | 2026-12-20 | Departed EU hub |
| acme | `1002` | Acme Retail | UPS | `UPS-ACME-1002` | Delivered | 2026-12-05 | Signed by A. Retail |
| acme | `1003` | Northwind Traders | DHL Express | `DHL-ACME-1003` | Processing | 2026-12-22 | Awaiting carrier pickup |
| globex | `2001` | Globex Corp | FedEx | `FDX-GLBX-2001` | Delivered | 2026-11-20 | Delivered to data center |
| globex | `2002` | Globex Corp | FedEx | `FDX-GLBX-2002` | Delayed | 2026-12-28 | Held at customs |

### Startup Indexing (`RagStartupSeeder`)

When the API starts (if `Startup:SeedOnStart=true`):

1. The SQLite database is created and seeded (`DatabaseSeeder.InitializeAsync`).
2. For each tenant in `ITenantRegistry`, documents are read from `SampleDocumentCatalog`.
3. `IDocumentIndexer` (Classic) and `IGraphIndexer` (Graph) run with `replaceExisting: true`.
4. Document, vector chunk, and graph fact counts are logged. With the sample data: 3 Acme documents and 2 Globex documents; against real Qdrant/Neo4j this yields 3+2 chunks and 12+10 facts.

Re-running the seeder or `POST /api/admin/reindex` is **idempotent** thanks to deterministic keys and per-tenant cleanup before indexing.

---

## 17. Troubleshooting and Technical Notes

| Symptom / issue | Cause and fix |
|---|---|
| `/health` reports `vectorBackend: "InMemory"` | Qdrant is unreachable or gRPC port `6334` is closed. Check `docker compose ps` and API logs. If `Storage:AllowInMemoryFallback=false`, the API fails at startup instead of falling back. |
| `/health` reports `graphBackend: "InMemory"` | Neo4j is unreachable or the URI/credentials are wrong (`Storage:Neo4jUri`, `Neo4jUser`, `Neo4jPassword`). Wait a few seconds after `docker compose up -d` until Neo4j is healthy. |
| `401` on `/api/rag/*` | The `X-Api-Key` header is missing or does not match `Tenants:Items` (defaults: `acme-demo-key` / `globex-demo-key`). |
| `401` on `/api/admin/*` or `/api/evaluation/*` | The `X-Admin-Key` header is missing or does not match `Admin:ApiKey` (`rag-admin-key`). |
| Error `AI:ApiKey is required when AI:Provider is 'OpenAI'` | Set `AI:ApiKey` (for example via `AI__ApiKey` or User-Secrets). |
| A Graph question returns "I don't have enough connected information..." | The tenant's graph data was not indexed, or the keywords do not overlap with any facts. Run `POST /api/admin/reindex`. |
| Agentic question returns no data for `globex` | Expected: order `1001` belongs to `acme`, and tenant filtering prevents Globex from accessing it. |
| Chunk counts or vector dimensions differ in Qdrant | The collection dimension must match `AI:EmbeddingDimensions` / the record (384). If you change dimensions, delete the collection and re-index. |
| Restore is slow or hangs | Make sure you run from the repository root so `nuget.config` limits restore to `nuget.org` only. |
| `Address already in use` when starting the API | Port `5088` is taken; pass another port: `dotnet run --project src/RagArchitecture.Api --urls http://localhost:<port>`. |
| Integration tests are skipped | Qdrant/Neo4j are not running, or `RAG_SKIP_INTEGRATION_TESTS=1` is set. |
| `App_Data` folder | Contains `operations.db` and evaluation reports; it is listed in `.gitignore`. |

### Key Design Notes

- **Smart fake provider**: `FakeChatClient` returns deterministic responses based on the request shape (Structured Output schemas for `triples`/`route`/`isSupported`, tool calling, Graph/Classic/Refine/Judge prompts). This lets the full evaluation and end-to-end tests run entirely offline.
- **Fake embeddings**: `FakeEmbeddingGenerator` uses feature hashing over words and character trigrams to produce normalized, "meaningful" vectors, so Classic RAG and vector search return correct results offline too.
- **Custom retry**: lightweight `DelegatingChatClient` / `DelegatingEmbeddingGenerator` implementations provide retry with exponential backoff (`RetryChatClient`, `RetryEmbeddingGenerator`) without extra dependencies.
- **Semantic Kernel TextChunker**: `Microsoft.SemanticKernel.Text` is experimental in SK 1.83 (`SKEXP0050`); the warning is suppressed locally with `#pragma warning disable`.
- **Structured Output bridge in Semantic Kernel**: as described in Graph RAG, an adapter must inject `ResponseFormat`; without it the schema never reaches the provider and extraction returns nothing.
- **Scoped tenant-aware services**: `IKnowledgeSearch` and the plugins are Scoped; `ITenantContext` is Scoped. Stateless services such as stores, indexers, and providers are Singleton.
- **Idempotent indexing**: chunk keys are SHA-256 hashes of `tenantId:documentId:chunkIndex`, and graph data is merged/updated with `MERGE`.

---

## 18. Package Versions

| Package | Version | Purpose |
|---|---|---|
| `Microsoft.Extensions.AI` | 11.1.0 | `IChatClient`, `IEmbeddingGenerator`, middleware |
| `Microsoft.Extensions.AI.OpenAI` | 11.1.0 | OpenAI-compatible provider |
| `Microsoft.Extensions.AI.Evaluation` | 11.1.0 | Evaluation infrastructure |
| `Microsoft.Extensions.AI.Evaluation.Quality` | 11.1.0 | Quality evaluators (Groundedness, Relevance, ...) |
| `Microsoft.Extensions.AI.Evaluation.Reporting` | 11.1.0 | HTML/JSON reporting and disk result store |
| `Microsoft.Extensions.VectorData.Abstractions` | 11.1.0 | Vector store abstraction |
| `CommunityToolkit.VectorData.Qdrant` | 1.0.2 | VectorData adapter for Qdrant |
| `CommunityToolkit.VectorData.InMemory` | 1.0.2 | In-memory VectorData adapter |
| `Qdrant.Client` | 1.20.1 | gRPC client for Qdrant probing and connection |
| `Microsoft.SemanticKernel` | 1.83.0 | Kernel, plugins, Structured Output (Agentic) |
| `Microsoft.SemanticKernel.Core` | 1.83.0 | Lightweight kernel and TextChunker (Graph/Classic) |
| `Neo4j.Driver` | 6.5.1 | Official Neo4j driver and Cypher |
| `Microsoft.Agents.AI` | 1.29.0 | Microsoft Agent Framework (`AsAIAgent`, `RunAsync`) |
| `Microsoft.EntityFrameworkCore.Sqlite` | 11.0.1 | Operational database for the Agentic SQL plugin |
| `Microsoft.Extensions.Http` | 11.0.1 | `IHttpClientFactory` for the shipments REST client |
| `Microsoft.Extensions.Caching.Memory` | 11.0.1 | Default `AddDistributedMemoryCache` |
| `Microsoft.AspNetCore.OpenApi` | 11.0.1 | OpenAPI document generation |
| `OpenTelemetry.Extensions.Hosting` | 1.22.0 | OpenTelemetry hosting |
| `OpenTelemetry.Instrumentation.AspNetCore` | 1.22.0 | ASP.NET Core tracing |
| `OpenTelemetry.Exporter.Console` | 1.22.0 | Console trace exporter |
| `Microsoft.NET.Test.Sdk` | 17.14.1 | Test infrastructure |
| `xunit` | 2.9.3 | Test framework |
| `xunit.runner.visualstudio` | 3.1.5 | xUnit runner for `dotnet test` |
| `Microsoft.AspNetCore.Mvc.Testing` | 11.0.1 | `WebApplicationFactory` for API tests |

Target Framework: `net11.0` | Language: C# `latest` | Nullable and ImplicitUsings enabled | Analyzers enabled (`latest-recommended`).

---

## 19. Suggested Extensions

- Add a **Gremlin** implementation of `IGraphStore` (no pipeline changes required).
- Add **hybrid search** to Classic RAG (BM25 + vector with a reranker).
- Add **streaming** to the endpoints (`GetStreamingResponseAsync` on `IChatClient` and `RunStreamingAsync` on the agent).
- Replace `MockShipments` with a real REST API via `AgenticRag:ShipmentsApiBaseUrl`.
- Replace API keys with enterprise JWT/OIDC authentication and connect `ITenantRegistry` to an identity provider.
- Use Redis for `IDistributedCache` and an OTLP exporter for OpenTelemetry in production.
- Add `dotnet format` and a CI workflow to build, test, and run integration tests against Qdrant and Neo4j in a pipeline.

---

**Summary:** this repository is a complete, runnable reference for the three RAG architectures in .NET — Classic RAG for grounded answers from documents, Graph RAG for relationship-driven answers, and Agentic RAG for complex workflows connected to live systems — together with a smart Router, server-side multi-tenant security, production middleware, automated evaluation, and a comprehensive test suite (including real Qdrant and Neo4j integration tests).

---

## 20. Author

**Ahmad Saadat**

- GitHub: [github.com/ahmadsaadatdev](https://github.com/ahmadsaadatdev)
- LinkedIn: [linkedin.com/in/ahmadsaadatdev](https://www.linkedin.com/in/ahmadsaadatdev/)
