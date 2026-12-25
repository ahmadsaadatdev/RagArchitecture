# RagArchitecture — معماری‌های RAG در .NET

پیاده‌سازی کامل، قابل‌اجرا و تست‌شدهٔ سه معماری **Classic RAG**، **Graph RAG** و **Agentic RAG** روی پلتفرم .NET (هدف `net11.0`) بر پایهٔ تصویر «RAG Architectures in .NET»؛ به‌همراه **Router** هوشمند برای انتخاب معماری مناسب، **Self-Verification**، **چک‌لیست تولیدی** (Abstractions، Middleware، Security، Evaluation)، تست‌های خودکار، Docker Compose برای Qdrant و Neo4j و یک API واقعی.

> این سند در ریشهٔ پروژه (`RagArchitecture/README.md`) قرار دارد و کل پروژه را از نگاه معماری، راه‌اندازی، استفاده، امنیت، تست و توسعه توضیح می‌دهد.

---

## فهرست مطالب

1. [نگاه کلی](#1-نگاه-کلی)
2. [سه معماری RAG (مطابق تصویر مرجع)](#2-سه-معماری-rag-مطابق-تصویر-مرجع)
3. [Rule of Thumb و Router](#3-rule-of-thumb-و-router)
4. [چک‌لیست تولیدی .NET](#4-چکلیست-تولیدی-net)
5. [ساختار Solution](#5-ساختار-solution)
6. [جریان یک درخواست](#6-جریان-یک-درخواست)
7. [راه‌اندازی سریع](#7-راهاندازی-سریع)
8. [تنظیمات (appsettings)](#8-تنظیمات-appsettings)
9. [API و نمونه درخواست‌ها](#9-api-و-نمونه-درخواستها)
10. [جزئیات پیاده‌سازی معماری‌ها](#10-جزئیات-پیادهسازی-معماریها)
11. [امنیت و چندمستأجری (Multi-Tenancy)](#11-امنیت-و-چندمستأجری-multi-tenancy)
12. [Middleware و Observability](#12-middleware-و-observability)
13. [تعویض Provider با یک خط](#13-تعویض-provider-با-یک-خط)
14. [Evaluation](#14-evaluation)
15. [تست‌ها](#15-تستها)
16. [داده‌های نمونه](#16-دادههای-نمونه)
17. [عیب‌یابی و نکات فنی](#17-عیبیابی-و-نکات-فنی)
18. [نسخهٔ پکیج‌ها](#18-نسخهٔ-پکیجها)
19. [توسعه‌های پیشنهادی](#19-توسعههای-پیشنهادی)

---

## 1. نگاه کلی

این پروژه نشان می‌دهد چگونه در .NET بدون وابستگی به Python، یک سامانهٔ RAG سازمانی چندمستأجری (Multi-Tenant) ساخت؛ سامانه‌ای که:

- به‌صورت **آفلاین و قطعی** با Provider جعلی (`Fake`) کار می‌کند تا بدون API Key و بدون هزینه قابل اجرا و تست باشد.
- با تغییر **یک خط DI** یا یک کلید تنظیمات، به هر Provider سازگار با OpenAI (OpenAI، Azure OpenAI Gateway، سرورهای محلی OpenAI-compatible مثل Ollama/vLLM) وصل می‌شود.
- سه معماری RAG را به‌صورت Pipelineهای مستقل، تمیز و قابل‌تعویض پیاده می‌کند و یک **Router** مبتنی بر LLM (با fallback قطعی) سؤال را به معماری مناسب می‌فرستد.
- برای هر سه معماری **محدودسازی Tenant را سمت سرور** اعمال می‌کند؛ کلاینت هرگز نمی‌تواند Tenant را در Body درخواست تعیین کند.
- ذخیره‌سازی واقعی **Qdrant** (برداری) و **Neo4j** (گرافی) را از طریق Docker Compose پشتیبانی می‌کند و در صورت در دسترس نبودن آن‌ها، با گزینه‌ای صریح به پیاده‌سازی In-Memory برمی‌گردد.
- با `Microsoft.Extensions.AI.Evaluation` سناریوها را ارزیابی و گزارش‌های HTML/JSON تولید می‌کند.

### معماری کلان

```text
                              ┌──────────────────────────────────────────────┐
  Client ── X-Api-Key ───────▶│  SecurityMiddleware                          │
                              │  API Key → Tenant Registry (server-side)     │
                              │  ITenantContext.Resolve(tenant)              │
                              └──────────────────────┬───────────────────────┘
                                                     ▼
                              ┌──────────────────────────────────────────────┐
                              │  POST /api/rag/ask  →  IRagRouter             │
                              │  LLM Router (Structured Output)               │
                              │    └─ fallback: RoutingHeuristics             │
                              └───────┬──────────────┬──────────────┬────────┘
                                      ▼              ▼              ▼
                              ┌────────────┐  ┌────────────┐  ┌──────────────┐
                              │ ClassicRag │  │  GraphRag  │  │  AgenticRag  │
                              └─────┬──────┘  └─────┬──────┘  └──────┬───────┘
                                    ▼               ▼                ▼
                              VectorData      Neo4j / Cypher    Agent Framework
                              Qdrant /        (یا InMemory)     + SK Plugins
                              InMemory                          (SQL + Vector + REST)
                                    │               │                │
                                    └───────┬───────┴────────────────┘
                                            ▼
                              IChatClient (Middleware: Logging → OTel → Cache → Retry → Provider)
```

---

## 2. سه معماری RAG (مطابق تصویر مرجع)

### 2.1. Classic RAG — «Grounded Answer»

```text
TextChunker → IEmbeddingGenerator → VectorData / Qdrant → IChatClient → Grounded Answer
```

| ویژگی | توضیح |
|---|---|
| **پکیج‌ها** | `Microsoft.Extensions.AI`، `Microsoft.Extensions.VectorData` (به‌همراه `CommunityToolkit.VectorData.Qdrant`، `CommunityToolkit.VectorData.InMemory` و `Qdrant.Client`) |
| **ویژگی شاخص** | **Swap LLM providers in 1 line of DI** — تعویض Provider فقط با یک خط |
| **کاربرد** | پرسش‌وپاسخ مستندات چندمستأجری و APIهای سریع |
| **خروجی** | پاسخ مبتنی بر Context با ارجاع شماره‌دار `[1]`، `[2]` و Citations از نوع `document` |

**جریان پیاده‌سازی‌شده:**

1. **ایندکس‌سازی** (`ClassicRagIndexer`): سند → `SemanticKernelTextChunker` (بر پایهٔ `Microsoft.SemanticKernel.Text.TextChunker` با پارامترهای خط/پاراگراف/Overlap) → ساخت `KnowledgeChunkRecord` با کلید `Guid` قطعی (SHA-256 از `tenantId:documentId:chunkIndex`) → تولید Embedding به‌صورت batch → ذخیره در `VectorData`.
2. **پرسش** (`ClassicRagPipeline`): سؤال با `IEmbeddingGenerator` بردار می‌شود → `VectorKnowledgeSearch` جست‌وجوی TopK را با فیلتر `r => r.TenantId == tenantId` روی مجموعهٔ VectorData اجرا می‌کند → بلوک‌های Context شماره‌دار ساخته می‌شود → `IChatClient` پاسخ Grounded تولید می‌کند → `RagAnswer` با Citations (شامل `Index`، `SourceId`، `Title`، `Snippet`، `Score`) برگردانده می‌شود.
3. **ذخیره‌ساز** (`VectorDataKnowledgeChunkStore`): در نخستین استفاده، اتصال Qdrant را با `QdrantClient.ListCollectionsAsync` (با Timeout قابل تنظیم) Probe می‌کند؛ در صورت موفقیت `QdrantVectorStore` (gRPC روی پورت `6334`) و در غیر این صورت—اگر `Storage:AllowInMemoryFallback=true` باشد—`InMemoryVectorStore` را انتخاب می‌کند. نام Backend فعال در `IKnowledgeChunkStore.Backend` و در `/health` قابل مشاهده است.

### 2.2. Graph RAG — «Connected Answer»

```text
Structured Output → Neo4j (Cypher) → Cypher Traversal → IChatClient → Connected Answer
```

| ویژگی | توضیح |
|---|---|
| **پکیج‌ها** | `Microsoft.SemanticKernel`، `Neo4j.Driver` |
| **ویژگی شاخص** | **Extract entity triples via JSON schema** — استخراج Entity/Triple با Structured Output |
| **کاربرد** | روابط موجودیت‌ها در حقوقی، سلامت، ERP و زنجیرهٔ تأمین |
| **خروجی** | پاسخ متصل بر پایهٔ Factهای گراف با Citations از نوع `graph` |

**جریان پیاده‌سازی‌شده:**

1. **استخراج** (`GraphEntityExtractor`): سند از طریق Semantic Kernel (`Kernel.InvokePromptAsync` با `PromptExecutionSettings`) پردازش می‌شود و خروجی JSON مطابق Schema کلاس `GraphExtractionResult` (`entities[]` و `triples[]` با فیلدهای `subject`، `predicate`، `object`، `evidence`) درخواست می‌شود. خروجی نهایی با `ChatResponseFormat.ForJsonSchema<GraphExtractionResult>` به `IChatClient` تحمیل می‌شود.
2. **ذخیره در گراف** (`Neo4jGraphStore`): برای هر Triple، با Cypher و `MERGE` نودهای `(:Entity {tenantId, name})` و رابطهٔ `[:RELATED {tenantId, predicate, documentId}]` ساخته/به‌روزرسانی می‌شود (به‌همراه `evidence`). ایندکس‌گذاری مجدد هر Tenant ابتدا با `MATCH (n:Entity {tenantId}) DETACH DELETE n` داده‌های قبلی همان Tenant را پاک می‌کند.
3. **بازیابی** (`GraphRagPipeline`): از سؤال، keywordهای معنادار با `GraphKeywordExtractor` استخراج می‌شود؛ Cypher با فیلتر اجباری `tenantId` روی دو سر رابطه و خود رابطه اجرا می‌شود؛ Factها در C# دوباره رتبه‌بندی (re-rank) می‌شوند؛ Factها به‌شکل خطوط `- (Subject)-[PREDICATE]->(Object) [source: docId]` در Prompt قرار می‌گیرند و `IChatClient` پاسخ «Connected» را با Citations گرافی تولید می‌کند.
4. **Fallback**: در صورت عدم دسترسی به Neo4j (و فعال بودن `Storage:AllowInMemoryFallback`)، `InMemoryGraphStore` با پارتیشن جداگانه به‌ازای هر Tenant و همان الگوریتم امتیازدهی استفاده می‌شود. پیاده‌سازی Gremlin نیز می‌تواند بدون تغییر Pipeline و فقط با افزودن یک `IGraphStore` جدید اضافه شود.
5. **نکتهٔ فنی**: پل `IChatClient` در Semantic Kernel، `response_format` موجود در `PromptExecutionSettings.ExtensionData` را به `ChatOptions.ResponseFormat` منتقل نمی‌کند؛ به همین دلیل در `GraphEntityExtractor` یک Adapter داخلی (`StructuredResponseFormatChatClient`) هنگام فراخوانی Kernel، فرمت JSON Schema را به `ChatOptions` تزریق می‌کند. این کار باعث می‌شود هم Provider جعلی و هم LLMهای واقعی دقیقاً همان Schema را دریافت کنند.

### 2.3. Agentic RAG — «Refined Answer»

```text
Agent Framework → Auto Tool Calling → SQL + Vector Plugins → Self-Verify → Refined Answer
```

| ویژگی | توضیح |
|---|---|
| **پکیج‌ها** | `Microsoft.Agents.AI`، `Microsoft.SemanticKernel` |
| **ذخیره‌سازی** | هیبریدی: Vector (Qdrant/InMemory) + EF Core (SQLite) + REST API |
| **ویژگی شاخص** | **Expose C# methods as AI plugins** — متدهای C# به‌عنوان ابزارهای AI |
| **کاربرد** | Copilotهای سازمانی و گردش‌کارهای چندمرحله‌ای |
| **خروجی** | پاسخ نهایی با Citations از انواع `sql`، `rest` و `vector`، به‌همراه `Verified`، `VerificationNotes` و `Confidence` |

**جریان پیاده‌سازی‌شده:**

1. **پلاگین‌های Semantic Kernel** (متدهای C# با `[KernelFunction]` و `[Description]`):

| پلاگین | تابع (با نام کامل در Agent) | منبع داده | فیلتر Tenant |
|---|---|---|---|
| `InventoryPlugin` | `get_orders` → `Inventory_get_orders` | EF Core / SQLite (`OperationsDbContext`) | `o.TenantId == tenantId` (از `ITenantContext`) |
| `InventoryPlugin` | `get_customers` → `Inventory_get_customers` | EF Core / SQLite | `c.TenantId == tenantId` |
| `KnowledgePlugin` | `search_documents` → `Knowledge_search_documents` | `IKnowledgeSearch` (VectorData) | فیلتر Vector store با Tenant سرور |
| `ShipmentsPlugin` | `get_shipment` → `Shipments_get_shipment` | `IShipmentApiClient` (Mock REST یا API واقعی) | `tenantId` از `ITenantContext` به API ارسال می‌شود |

2. **ساخت Agent** (`AgenticRagPipeline`): پلاگین‌ها با `KernelPluginFactory.CreateFromObject(plugin, "PluginName")` ساخته و با `plugin.AsAIFunctions(kernel)` به `AITool` تبدیل می‌شوند؛ سپس `IChatClient.AsAIAgent(instructions, name, description, tools)` یک `ChatClientAgent` از Microsoft Agent Framework می‌سازد و `agent.RunAsync(question, session)` چرخهٔ **Auto Tool Calling** را اجرا می‌کند.
3. **جمع‌آوری شواهد**: `FunctionCallContent`ها و `FunctionResultContent`ها از پیام‌های پاسخ Agent استخراج می‌شوند؛ از هر نتیجهٔ ابزار یک Citation با Type مناسب (`sql` / `rest` / `vector`) و یک خط Evidence ساخته می‌شود.
4. **Self-Verify**: `SelfVerifier` با Structured Output (`SelfVerificationResult`: `isSupported`, `confidence`, `issues`, `refinedAnswer`) از `IChatClient` می‌پرسد آیا همهٔ ادعاهای پاسخ پیش‌نویس مستقیماً توسط شواهد گردآوری‌شده پشتیبانی می‌شود یا نه.
   - اگر `isSupported=true` باشد، پاسخ (یا `refinedAnswer` در صورت وجود) پذیرفته می‌شود.
   - اگر `false` باشد، یک مرحلهٔ **Refinement** با دستور `[[REFINE]]` و فقط بر اساس Evidence اجرا می‌شود و پاسخ اصلاح‌شده برگردانده می‌شود.
   - با `AgenticRag:EnableSelfVerification=false` این مرحله کاملاً رد می‌شود (`Verified=null`).
5. **پلاگین‌ها هیچ پارامتر Tenant ندارند**؛ Tenant همیشه از `ITenantContext` تزریق‌شده سمت سرور خوانده می‌شود، پس LLM نمی‌تواند Tenant را جعل یا عوض کند.

---

## 3. Rule of Thumb و Router

### قانون تصمیم‌گیری (Architecture Rule of Thumb)

| مرحله | توصیه |
|---|---|
| **شروع** | با **Classic RAG** آغاز کنید؛ سریع، ارزان و برای اکثر پرسش‌های مستندات کافی است. |
| **افزودن Graph RAG** | وقتی **روابط بین موجودیت‌ها** پاسخ را می‌سازند (چه کسی از چه چیزی استفاده می‌کند، وابستگی‌ها، اتصال شرکت‌ها/مناطق، زنجیرهٔ تأمین، انطباق). |
| **Router + Agentic RAG** | برای **گردش‌کارهای پیچیده و چندمرحله‌ای** که به سیستم‌های زنده (سفارش، محموله، صورتحساب) یا ترکیب Vector + SQL + REST نیاز دارند. |

### Router پیاده‌سازی‌شده (`RagRouter`)

- ابتدا از `IChatClient` با Structured Output (`RouterDecisionDto`: `route`, `confidence`, `reasoning`) می‌خواهد یکی از `classic` / `graph` / `agentic` را انتخاب کند (`Strategy = "llm-router"`).
- در صورت خطای LLM (یا پاسخ نامعتبر)، به‌صورت خودکار روی `RoutingHeuristics.Classify(question)` می‌افتد (`Strategy = "heuristic-fallback"`).
- اگر معماری انتخاب‌شده ثبت نشده باشد، طبق Rule of Thumb به Classic RAG برمی‌گردد.
- نتیجهٔ مسیریابی در `RagAnswer.Routing` قرار می‌گیرد و در پاسخ API نیز برگردانده می‌شود.

**قواعد Heuristic (خلاصه):**

| سیگنال در سؤال | معماری |
|---|---|
| tracking، shipment، delivery، order، invoice، account، calculate، reconcile، workflow، multi-step ... | Agentic |
| relationship، connected، dependency، depends on، uses، provides، hosts، between ... X and Y، which companies ... | Graph |
| سایر موارد (پیش‌فرض) | Classic |

---

## 4. چک‌لیست تولیدی .NET

| مورد چک‌لیست | پیاده‌سازی در این پروژه |
|---|---|
| **Abstractions** | تمام Pipelineها و Router فقط به `IChatClient` و `IEmbeddingGenerator<string, Embedding<float>>` از `Microsoft.Extensions.AI` وابسته‌اند؛ هیچ وابستگی مستقیمی به SDK یک Provider خاص در Pipelineها وجود ندارد. |
| **Middleware** | زنجیرهٔ `Logging → OpenTelemetry → DistributedCache → Retry → Provider` روی هر دو Client مکالمه و Embedding، با ترتیب و پیکربندی از بخش `AI`. |
| **Security** | `Enforce TenantId server-side`: نگاشت `X-Api-Key → Tenant` فقط در تنظیمات سرور؛ مدل درخواست API هیچ فیلد `TenantId` ندارد؛ فیلتر Tenant در Vector store، Cypher، EF Core و پلاگین‌ها؛ Endpointهای ادمین با `X-Admin-Key` و مقایسهٔ Constant-Time. |
| **Evaluation** | پروژهٔ `RagArchitecture.Evaluation` با `Microsoft.Extensions.AI.Evaluation`، `.Quality` و `.Reporting`: شش Evaluator، گزارش HTML/JSON و ذخیره‌سازی نتایج روی دیسک. |
| **Fallback و تاب‌آوری** | Retry با Backoff نمایی برای خطاهای گذرا، Cache توزیع‌شده، Timeout در Probe دیتابیس‌ها و Fallback به InMemory در توسعه. |
| **قابلیت مشاهده** | OpenTelemetry Trace برای ASP.NET Core و Middlewareهای AI (با رعایت GenAI semantic conventions) و خروجی Console قابل تنظیم. |
| **تست** | ۴۲ تست خودکار (Unit، Pipeline، Evaluation، API با `WebApplicationFactory`، و Integration واقعی Qdrant/Neo4j). |

---

## 5. ساختار Solution

Solution فایل `RagArchitecture.slnx` است (فرمت جدید Solution در .NET). مدیریت نسخهٔ پکیج‌ها به‌صورت **Central Package Management** در `Directory.Packages.props` و تنظیمات مشترک Build در `Directory.Build.props` انجام می‌شود.

```text
RagArchitecture/
├─ RagArchitecture.slnx
├─ Directory.Build.props            # net11.0، Nullable، ImplicitUsings، Analyzers
├─ Directory.Packages.props         # نسخه‌های متمرکز پکیج‌ها
├─ nuget.config                     # فقط منبع nuget.org (Restore قابل‌تکرار)
├─ docker-compose.yml               # Qdrant + Neo4j
├─ README.md                        # همین سند
├─ src/
│  ├─ RagArchitecture.Core/         # مدل‌ها، قراردادها، Tenancy، Options، RoutingHeuristics
│  ├─ RagArchitecture.Ai/           # Providerها (Fake/OpenAI)، Middleware (Caching/OTel/Retry)، Router
│  ├─ RagArchitecture.Data/         # EF Core SQLite، موجودیت‌ها، Seeder و کاتالوگ اسناد نمونه
│  ├─ RagArchitecture.ClassicRag/   # TextChunker، Indexer، VectorData Store، Vector Search، Pipeline
│  ├─ RagArchitecture.GraphRag/     # GraphExtraction، Neo4j/InMemory Store، Cypher، Pipeline
│  ├─ RagArchitecture.AgenticRag/   # SK Plugins، Shipments REST Client، SelfVerifier، Pipeline
│  ├─ RagArchitecture.Evaluation/   # سناریوها، Runner، گزارش‌های HTML/JSON
│  └─ RagArchitecture.Api/          # Program، SecurityMiddleware، Endpoints، Seeder Hosted Service
└─ tests/
   └─ RagArchitecture.Tests/        # xUnit: Unit، Pipeline، Router، Evaluation، API، Integration
```

### مسئولیت پروژه‌ها

| پروژه | مسئولیت اصلی | نکات کلیدی |
|---|---|---|
| **Core** | قلب مستقل از زیرساخت | `RagArchitectureKind`، `RagQuery`، `RagAnswer`، `Citation`، `RetrievedChunk`، `KnowledgeDocument`، `IRagPipeline`، `IRagRouter`، `IDocumentIndexer`، `IKnowledgeSearch`، `IKnowledgeDocumentCatalog`، `ITenantContext`، `ITenantRegistry`، `TenantRegistry`، `RoutingHeuristics`، `StorageOptions` |
| **Ai** | یکپارچگی Providerها و میان‌افزار AI | `FakeChatClient` (قطعی و قابل‌مشاهده برای تست)، `FakeEmbeddingGenerator` (Feature Hashing با بردارهای نرمال‌شده)، `FakeTripleExtractor`، `RetryChatClient`/`RetryEmbeddingGenerator`، `TransientErrorDetector`، `RagRouter`، `AddRagAi` / `AddFakeAiProvider` / `AddOpenAiCompatibleAiProvider` |
| **Data** | دادهٔ عملیاتی و اسناد نمونه | `OperationsDbContext` (SQLite؛ `Customers`، `Orders` با `TenantId` در هر ردیف)، `DatabaseSeeder`، `SampleDocumentCatalog`، `SampleData` |
| **ClassicRag** | Classic RAG کامل | `SemanticKernelTextChunker`، `KnowledgeChunkRecord` (VectorData Attributes؛ Vector 384 بعدی)، `VectorDataKnowledgeChunkStore`، `ClassicRagIndexer`، `VectorKnowledgeSearch`، `ClassicRagPipeline` |
| **GraphRag** | Graph RAG کامل | `GraphEntityExtractor`، `IGraphStore`، `Neo4jGraphStore`، `InMemoryGraphStore`، `GraphRagIndexer`، `GraphRagPipeline`، `GraphKeywordExtractor` |
| **AgenticRag** | Agentic RAG کامل | `KnowledgePlugin`، `InventoryPlugin`، `ShipmentsPlugin`، `ShipmentApiClient` (+ `MockShipments`)، `SelfVerifier`، `AgenticRagPipeline` |
| **Evaluation** | ارزیابی کیفیت پاسخ‌ها | `RagEvaluationScenarios`، `RagEvaluationRunner`، `EvaluationOptions` |
| **Api** | میزبان HTTP | `Program.cs`، `SecurityMiddleware`، `RagEndpoints`، `RagStartupSeeder`، `ApiModels`، `appsettings.json`، OpenAPI |
| **Tests** | تست‌های خودکار | `UnitTests`، `PipelineTests`، `EvaluationTests`، `ApiTests`، `InfrastructureIntegrationTests`، `RagTestHost` |

---

## 6. جریان یک درخواست

مثال: `POST /api/rag/ask` با هدر `X-Api-Key: acme-demo-key` و سؤال «What is the status of order 1001 and its shipment?»

1. **`SecurityMiddleware`**: کلید را از `X-Api-Key` می‌خواند → `ITenantRegistry.ResolveByApiKey` → Tenant `acme` را در `ITenantContext` اسکوپ جاری Resolve می‌کند و هدر پاسخ `X-Resolved-Tenant: acme` را می‌گذارد. کلید نامعتبر → `401`.
2. **Endpoint `/api/rag/ask`**: `RagQuery(question, topK)` می‌سازد و `IRagRouter.AnswerAsync` را صدا می‌زند.
3. **`RagRouter`**: با Structured Output از LLM مسیر را می‌پرسد → `agentic` (یا در صورت خطا Heuristic → `agentic`).
4. **`AgenticRagPipeline`**:
   - Agent با سه پلاگین ساخته می‌شود؛
   - تابع‌های `Inventory_get_orders` / `Inventory_get_customers` روی SQLite با فیلتر `TenantId=acme`، `Shipments_get_shipment` روی REST با `tenantId=acme` و در صورت نیاز `Knowledge_search_documents` روی Vector store اجرا می‌شوند؛
   - `SelfVerifier` پاسخ پیش‌نویس را در برابر شواهد بررسی می‌کند و در صورت نیاز Refinement انجام می‌شود.
5. **پاسخ JSON** شامل `answer`، `architecture`، `routing`، `citations`، `steps`، `verified`، `verificationNotes`، `confidence` برمی‌گردد.

نمونهٔ واقعی پاسخ (اجرا با Qdrant و Neo4j واقعی):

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
    { "index": null, "sourceId": "Inventory_get_orders", "title": "Operations database (EF Core / SQL)", "snippet": "Order 1001 - Acme Retail: ...", "score": null, "kind": "sql" },
    { "index": null, "sourceId": "Shipments_get_shipment", "title": "Shipments API (REST)", "snippet": "Shipment for order 1001 ...", "score": null, "kind": "rest" }
  ]
}
```

---

## 7. راه‌اندازی سریع

### پیش‌نیازها

- **.NET SDK 11** (توسعه و تست با `11.0.101` انجام شده است).
- **Docker Desktop** (اختیاری؛ فقط برای Qdrant و Neo4j واقعی). بدون Docker هم پروژه به‌صورت خودکار با InMemory کار می‌کند.
- پورت‌های آزاد: `5088` (API)، `6333`/`6334` (Qdrant)، `7474`/`7687` (Neo4j).

### الف) اجرای سریع بدون Docker (کاملاً آفلاین)

```powershell
cd C:\Users\Ahmad\Desktop\RagArchitecture
dotnet restore RagArchitecture.slnx
dotnet run --project src\RagArchitecture.Api
```

- آدرس API: `http://localhost:5088` (طبق `Properties/launchSettings.json`).
- آدرس Swagger UI: `http://localhost:5088/swagger` (فقط در محیط Development؛ دکمهٔ Authorize برای `X-Api-Key` و `X-Admin-Key`).
- تنظیمات پیش‌فرض `Storage:AllowInMemoryFallback=true` است؛ اگر Qdrant/Neo4j در دسترس نباشند، Probe با Timeout کوتاه انجام و سپس با ثبت Warning به InMemory سوییچ می‌شود.
- Provider پیش‌فرض `Fake` است؛ بنابراین نیازی به API Key مدل زبانی نیست.
- کلیدهای دموی محلی و رمز Neo4j فقط در `appsettings.Development.json` قرار دارند؛ `appsettings.json` هیچ Secret واقعی ندارد.

### ب) اجرای کامل با Qdrant و Neo4j واقعی

```powershell
cd C:\Users\Ahmad\Desktop\RagArchitecture
docker compose up -d
docker compose ps
dotnet run --project src\RagArchitecture.Api
```

- Qdrant: پورت‌های `6333` (REST/Dashboard: `http://localhost:6333/dashboard`) و `6334` (gRPC — مورد استفادهٔ `Qdrant.Client`).
- Neo4j: پورت‌های `7474` (Browser: `http://localhost:7474`) و `7687` (Bolt). اعتبارنامه: `neo4j` / `rag-password`.
- Volumeهای پایدار: `qdrant-data` و `neo4j-data`.
- پس از آماده شدن سرویس‌ها، `/health` باید `vectorBackend: "Qdrant"` و `graphBackend: "Neo4j"` را نشان دهد و Seeder Startup، داده‌های نمونهٔ دو Tenant را در هر دو ذخیره‌ساز ایندکس می‌کند.

> **توقف سرویس‌ها:** `docker compose down` (برای حذف داده‌ها: `docker compose down -v`).

### ج) ساخت و اجرای تست‌ها

```powershell
dotnet build RagArchitecture.slnx
dotnet test RagArchitecture.slnx
```

- برای اجرای تست‌های Integration واقعی، Qdrant و Neo4j باید بالا باشند. تست‌های Integration در صورت عدم دسترسی به سرویس، به‌صورت خودکار **Skip** می‌شوند (نه Fail).
- نتیجهٔ اجرای این پروژه با هر دو سرویس فعال: **۴۲ تست موفق، ۰ خطا، ۰ Skip**.

### دربارهٔ `nuget.config`

در ریشهٔ پروژه یک `nuget.config` قرار دارد که فقط منبع رسمی `nuget.org` را نگه می‌دارد (`<clear />`) تا Restore روی شبکه‌های با Sourceهای داخلیِ غیرقابل‌دسترس Hang نکند و نتیجه قابل‌تکرار باشد.

---

## 8. تنظیمات (appsettings)

فایل `src/RagArchitecture.Api/appsettings.json`:

### بخش `AI`

| کلید | پیش‌فرض | توضیح |
|---|---|---|
| `Provider` | `Fake` | `Fake` (آفلاین/قطعی) یا `OpenAI` (هر Endpoint سازگار با OpenAI) |
| `Endpoint` | `null` | آدرس سفارشی OpenAI-compatible؛ خالی یعنی `api.openai.com` |
| `ApiKey` | `null` | کلید Provider واقعی (در تولید از User-Secrets/Environment بدهید: `AI__ApiKey`) |
| `ChatModel` | `gpt-4o-mini` | نام مدل مکالمه |
| `EmbeddingModel` | `text-embedding-3-small` | نام مدل Embedding (برای Provider واقعی) |
| `EmbeddingDimensions` | `384` | ابعاد بردار Embedding |
| `EnableCaching` | `true` | فعال‌سازی Distributed Caching Middleware (`IDistributedCache`) |
| `EnableOpenTelemetry` | `true` | فعال‌سازی OpenTelemetry Middleware |
| `EnableSensitiveData` | `false` | ثبت محتوای Prompt/Response در Trace (فقط توسعه) |
| `MaxRetries` | `3` | حداکثر تلاش مجدد برای خطاهای گذرا |
| `BaseDelayMilliseconds` | `200` | تأخیر پایهٔ Backoff نمایی |
| `TelemetrySourceName` | `RagArchitecture.AI` | نام ActivitySource |

### بخش `Storage`

| کلید | پیش‌فرض | توضیح |
|---|---|---|
| `VectorStore` | `Qdrant` | `Qdrant` یا `InMemory` |
| `QdrantHost` / `QdrantPort` | `localhost` / `6334` | آدرس gRPC Qdrant |
| `QdrantApiKey` | `null` | در صورت فعال بودن Auth در Qdrant |
| `CollectionName` | `rag_knowledge_chunks` | نام Collection برداری |
| `GraphStore` | `Neo4j` | `Neo4j` یا `InMemory` |
| `Neo4jUri` / `Neo4jUser` / `Neo4jPassword` / `Neo4jDatabase` | `bolt://localhost:7687` / `neo4j` / خالی در `appsettings.json` و `rag-password` در `appsettings.Development.json` / `neo4j` | اتصال Neo4j |
| `AllowInMemoryFallback` | `true` | Fallback خودکار به InMemory در صورت عدم دسترسی (در تولید `false`) |
| `ProbeTimeoutSeconds` | `2` | Timeout اتصال اولیه به Qdrant/Neo4j |

### بخش‌های `ClassicRag`، `GraphRag`، `AgenticRag`

| بخش | کلیدها |
|---|---|
| `ClassicRag` | `MaxTokensPerLine=120`، `MaxTokensPerParagraph=180`، `OverlapTokens=30`، `DefaultTopK=4`، `CitationSnippetLength=220` |
| `GraphRag` | `DefaultMaxFacts=8`، `FetchMultiplier=6` |
| `AgenticRag` | `AgentName=EnterpriseCopilot`، `MaxToolIterations=6`، `ShipmentsApiBaseUrl=null` (خالی = Mock داخلی)، `EnableSelfVerification=true`، `CitationSnippetLength=240` |

### بخش‌های `Evaluation`، `Tenants`، `Admin`، `Startup`، `Observability`

| بخش | کلیدها |
|---|---|
| `Evaluation` | `ReportsDirectory=App_Data/evaluation-reports`، `ExecutionName=rag-evaluation`، `EnableResponseCaching=false`، `Iterations=1` |
| `Tenants:Items[]` | `TenantId`، `DisplayName`، `ApiKey` — در `appsettings.json` مقدار `ApiKey` خالی است؛ کلیدهای دموی `acme` (`acme-demo-key`) و `globex` (`globex-demo-key`) فقط در `appsettings.Development.json` هستند |
| `Admin:ApiKey` | در `appsettings.json` خالی و فقط در `appsettings.Development.json` برابر `rag-admin-key` (برای Endpointهای ادمین و Evaluation) |
| `Api:MaxRequestBodyBytes` | `262144` (۲۵۶ کیلوبایت) — سقف بدنهٔ درخواست در Kestrel؛ بدنه‌های بزرگ‌تر `413` می‌گیرند |
| `Startup:SeedOnStart` | `true` (ساخت/Seed دیتابیس SQLite، ایندکس برداری و گراف در Startup) |
| `Observability:EnableConsoleExporter` | `true` در Production، `false` در `appsettings.Development.json` |
| `ConnectionStrings:Operations` | خالی = `App_Data/operations.db` در ContentRoot؛ قابل بازنویسی با Connection String دلخواه |

> **هشدار امنیتی و مدیریت Secretها:** در `appsettings.json` هیچ کلید یا رمز واقعی وجود ندارد (`Admin:ApiKey`، `Tenants:Items[*]:ApiKey` و `Storage:Neo4jPassword` خالی‌اند). کلیدهای دموی محلی (`acme-demo-key`، `globex-demo-key`، `rag-admin-key` و رمز Neo4j) فقط در `appsettings.Development.json` قرار دارند که با `dotnet run` (محیط Development) بارگذاری می‌شود و در Production بارگذاری نمی‌شود. در محیط‌های غیر از Development/Testing برنامه در Startup با خطای صریح متوقف می‌شود اگر `Admin:ApiKey`، `ApiKey` هر Tenant، `AI:ApiKey` (وقتی `AI:Provider=OpenAI`) یا `Storage:Neo4jPassword` (وقتی `Storage:GraphStore=Neo4j`) خالی باشد. برای محیط واقعی مقادیر را از طریق متغیرهای محیطی (مثل `Tenants__Items__0__ApiKey`، `Admin__ApiKey`، `AI__ApiKey`، `Storage__Neo4jPassword`)، User-Secrets در Development (`dotnet user-secrets --project src/RagArchitecture.Api set Admin:ApiKey "..."`؛ `UserSecretsId` در csproj تنظیم شده است) یا Secret Manager تزریق کنید.

---

## 9. API و نمونه درخواست‌ها

### فهرست Endpointها

| متد | مسیر | احراز هویت | توضیح |
|---|---|---|---|
| `GET` | `/health` | ندارد | خلاصهٔ سلامت: Provider فعال، Backendهای برداری/گرافی، فهرست `warnings` و `status` برابر `ok` یا `degraded` (در صورت فعال بودن fallback حافظه‌ای) |
| `GET` | `/health/live` | ندارد | Liveness probe بدون بررسی وابستگی‌ها (`{"status":"alive"}`) |
| `GET` | `/health/ready` | ندارد | Readiness probe: اتصال SQLite و آماده بودن Vector/Graph store؛ در حالت fallback با `200` و `status: degraded` و در خطای واقعی با `503` پاسخ می‌دهد |
| `GET` | `/swagger` | ندارد | Swagger UI (فقط در Development) با دکمهٔ Authorize برای `X-Api-Key` و `X-Admin-Key` |
| `POST` | `/api/rag/ask` | `X-Api-Key` | Router: انتخاب خودکار معماری و پاسخ |
| `POST` | `/api/rag/classic/ask` | `X-Api-Key` | اجرای مستقیم Classic RAG |
| `POST` | `/api/rag/graph/ask` | `X-Api-Key` | اجرای مستقیم Graph RAG |
| `POST` | `/api/rag/agentic/ask` | `X-Api-Key` | اجرای مستقیم Agentic RAG |
| `POST` | `/api/admin/reindex` | `X-Admin-Key` | ایندکس مجدد همهٔ Tenantها یا یک Tenant (`{ "tenantId": "acme" }`) |
| `POST` | `/api/evaluation/run` | `X-Admin-Key` | اجرای سناریوهای Evaluation و تولید گزارش HTML/JSON |
| `GET` | `/openapi/v1.json` | ندارد | سند OpenAPI (در حالت Development) |

**قالب درخواست پرسش:**

```json
{ "question": "متن سؤال", "topK": 4 }
```

`topK` اختیاری است. مدل درخواست **هیچ فیلد `TenantId` ندارد**؛ اگر کلاینت فیلد اضافی `tenantId` بفرستد، نادیده گرفته می‌شود و Tenant از کلید API تعیین می‌شود.

**محدودیت‌های ورودی:** `question` پس از Trim حداکثر ۲۰۰۰ کاراکتر و `topK` در صورت ارسال باید بین ۱ تا ۲۰ باشد؛ در غیر این صورت پاسخ `400` با `{"error":"..."}` برمی‌گردد. `executionName` در `/api/evaluation/run` فقط می‌تواند شامل حروف و ارقام ASCII، `-` و `_` (حداکثر ۸۰ کاراکتر) باشد و نام‌های دارای مسیر مانند `../` با `400` رد می‌شوند. حداکثر اندازهٔ بدنهٔ HTTP هم با `Api:MaxRequestBodyBytes` (پیش‌فرض ۲۶۲۱۴۴ بایت) محدود می‌شود و بدنه‌های بزرگ‌تر `413` می‌گیرند.

**قالب پاسخ:**

```json
{
  "answer": "...",
  "architecture": "Classic | Graph | Agentic",
  "confidence": 0.91,
  "verified": true,
  "verificationNotes": "...",
  "citations": [
    { "index": 1, "sourceId": "doc-acme-support-policy", "title": "...", "snippet": "...", "score": 0.72, "kind": "document" }
  ],
  "steps": ["..."],
  "routing": { "selected": "Classic", "confidence": 0.9, "reasoning": "...", "strategy": "llm-router" }
}
```

`kind` در Citations یکی از `document` (Classic)، `graph` (Graph)، `sql` / `rest` / `vector` (Agentic) است. `routing` فقط در پاسخ `/api/rag/ask` مقدار دارد.

### نمونه‌ها (PowerShell با `curl.exe`)

```powershell
# سلامت سرویس
curl.exe http://localhost:5088/health

# Router — سؤال Classic
curl.exe -X POST http://localhost:5088/api/rag/ask `
  -H "Content-Type: application/json" -H "X-Api-Key: acme-demo-key" `
  -d '{\"question\":\"How long does Acme Retail Premium Support take to respond to critical incidents?\"}'

# Router — سؤال Graph
curl.exe -X POST http://localhost:5088/api/rag/ask `
  -H "Content-Type: application/json" -H "X-Api-Key: acme-demo-key" `
  -d '{\"question\":\"Which companies use Helios Database?\"}'

# Router — سؤال Agentic (سفارش + محموله)
curl.exe -X POST http://localhost:5088/api/rag/ask `
  -H "Content-Type: application/json" -H "X-Api-Key: acme-demo-key" `
  -d '{\"question\":\"What is the status of order 1001 and its shipment?\"}'

# مسیرهای مستقیم
curl.exe -X POST http://localhost:5088/api/rag/classic/ask -H "Content-Type: application/json" -H "X-Api-Key: globex-demo-key" -d '{\"question\":\"Which companies use Helios Database?\"}'
curl.exe -X POST http://localhost:5088/api/rag/agentic/ask -H "Content-Type: application/json" -H "X-Api-Key: globex-demo-key" -d '{\"question\":\"Track shipment for order 2002\"}'

# ادمین: ایندکس مجدد و Evaluation
curl.exe -X POST http://localhost:5088/api/admin/reindex -H "Content-Type: application/json" -H "X-Admin-Key: rag-admin-key" -d '{}'
curl.exe -X POST http://localhost:5088/api/evaluation/run -H "Content-Type: application/json" -H "X-Admin-Key: rag-admin-key" -d '{\"executionName\":\"demo-eval\"}'
```

### نمونهٔ خروجی‌های واقعی

```text
GET /health (بدون Docker):
{"status":"degraded","aiProvider":"Fake","vectorStore":"Qdrant","graphStore":"Neo4j","vectorBackend":"InMemory","graphBackend":"InMemory","warnings":["Vector store is configured as 'Qdrant' but the active backend is 'InMemory' (in-memory fallback: data is lost on restart).","Graph store is configured as 'Neo4j' but the active backend is 'InMemory' (in-memory fallback: data is lost on restart)."]}

GET /health (با Docker):
{"status":"ok","aiProvider":"Fake","vectorStore":"Qdrant","graphStore":"Neo4j","vectorBackend":"Qdrant","graphBackend":"Neo4j","warnings":[]}

Router → Classic:
"Based on the provided context: Acme Retail Premium Support responds to critical incidents within one hour [1]. ..."

Router → Graph (globex):
"According to the knowledge graph: Globex Analytics Service depends on Helios Database; Globex Corp stores in Helios Database; Globex Corp uses Helios Database."

Router → Agentic (acme):
"Orders: Order 1001 - Acme Retail: 5 x Helios Database Enterprise License, total $60,000, status Paid, ordered 2026-11-02.
Shipment information: Shipment for order 1001 (Acme Retail): status In Transit, carrier DHL Express, tracking DHL-ACME-1001, estimated delivery 2026-12-20 - Departed EU hub."

POST /api/admin/reindex (با Qdrant و Neo4j واقعی):
vector=Qdrant, graph=Neo4j, tenants=2, chunks=3+2, facts=12+10

POST /api/evaluation/run:
scenarios=7, architectureMatches=7, averageMetric=4.0
```

---

## 10. جزئیات پیاده‌سازی معماری‌ها

### 10.1. Classic RAG

| جزء | فایل | توضیح |
|---|---|---|
| Chunking | `ClassicRag/Chunking/TextChunker.cs` | `ITextChunker` و `SemanticKernelTextChunker` بر پایهٔ `Microsoft.SemanticKernel.Text.TextChunker` (`SplitPlainTextLines` + `SplitPlainTextParagraphs` با Overlap) |
| Record برداری | `ClassicRag/Storage/KnowledgeChunkRecord.cs` | `[VectorStoreKey] Guid Key`، فیلدهای Data (`TenantId` با `IsIndexed=true`، `DocumentId`، `Title`، `Content`، `ChunkIndex`، `Source`) و بردار `ReadOnlyMemory<float>` با ابعاد ۳۸۴ |
| Store | `ClassicRag/Storage/VectorDataKnowledgeChunkStore.cs` | انتخاب خودکار Qdrant یا InMemory در Init؛ `UpsertAsync`، `DeleteTenantAsync`، `SearchAsync` با `VectorSearchOptions.Filter = r => r.TenantId == tenantId`، `CountAsync` |
| ایندکسر | `ClassicRag/Indexing/ClassicRagIndexer.cs` | Chunk → Embedding دسته‌ای → Upsert؛ کلید قطعی برای Idempotent بودن ایندکس مجدد؛ بررسی تعلق سند به Tenant |
| جست‌وجو | `ClassicRag/Search/VectorKnowledgeSearch.cs` | تزریق `ITenantContext` (ثبت Scoped)، Embedding سؤال، جست‌وجوی TopK و تبدیل به `RetrievedChunk` |
| Pipeline | `ClassicRag/Pipelines/ClassicRagPipeline.cs` | Prompt شماره‌دار، فراخوانی `IChatClient`، ساخت Citations با `Index` متناظر `[n]`، Confidence بر اساس بهترین Score |

نکتهٔ مهم DI: `IKnowledgeSearch` به‌صورت **Scoped** ثبت شده است چون به `ITenantContext` (که Scoped است) وابسته است؛ ثبت Singleton آن باعث استفاده از Context ریشه و خطای `TenantNotResolvedException` می‌شد. این مسئله در تست‌ها کشف و اصلاح شد.

### 10.2. Graph RAG

| جزء | فایل | توضیح |
|---|---|---|
| مدل‌ها | `GraphRag/Models/GraphModels.cs` | `ExtractedEntity`، `ExtractedTriple`، `GraphExtractionResult`، `GraphFact` |
| استخراج | `GraphRag/Extraction/GraphEntityExtractor.cs` | اجرای Prompt از طریق Semantic Kernel + Adapter تزریق JSON Schema؛ پاک‌سازی Predicateها به `UPPER_SNAKE_CASE`؛ تضمین وجود Entityهای سر و ته Triple |
| Store | `GraphRag/Stores/Neo4jGraphStore.cs` | Cypher برای `UpsertExtractionAsync` (MERGE Entities و RELATED)، `DeleteTenantAsync`، `SearchFactsAsync` (فیلتر Tenant + re-rank برداری/کلمه‌ای در C#)، `CountFactsAsync` |
| Store حافظه‌ای | `GraphRag/Stores/InMemoryGraphStore.cs` | پارتیشن جداگانه به‌ازای هر Tenant با `ConcurrentDictionary` و اشتراک الگوریتم امتیازدهی `GraphFactScoring` |
| ایندکسر | `GraphRag/Indexing/GraphRagIndexer.cs` | استخراج Graph برای هر سند و ذخیره در Store؛ پاک‌سازی داده‌های قبلی Tenant در ایندکس مجدد |
| Pipeline | `GraphRag/Pipelines/GraphRagPipeline.cs` | استخراج Keyword، جست‌وجوی Fact، ساخت Prompt `Graph facts ... Question: ...`، Citations از نوع `graph` |

**Cypherهای کلیدی (`Neo4jGraphStore`):**

```cypher
-- Upsert هر Triple
MERGE (s:Entity { tenantId: $tenantId, name: $subject })
ON CREATE SET s.type = $subjectType
MERGE (o:Entity { tenantId: $tenantId, name: $object })
ON CREATE SET o.type = $objectType
MERGE (s)-[r:RELATED { tenantId: $tenantId, predicate: $predicate, documentId: $documentId }]->(o)
SET r.evidence = $evidence

-- پاک‌سازی داده‌های یک Tenant
MATCH (n:Entity { tenantId: $tenantId }) DETACH DELETE n

-- جست‌وجوی Factها (همیشه محدود به Tenant)
MATCH (s:Entity { tenantId: $tenantId })-[r:RELATED { tenantId: $tenantId }]->(o:Entity { tenantId: $tenantId })
WHERE size($keywords) = 0
   OR any(k IN $keywords WHERE toLower(s.name) CONTAINS k OR toLower(o.name) CONTAINS k OR toLower(r.predicate) CONTAINS k)
RETURN s.name AS subject, r.predicate AS predicate, o.name AS object,
       r.documentId AS documentId, r.evidence AS evidence
LIMIT $fetchLimit
```

امتیازدهی `GraphFactScoring`: تطابق Keyword با Subject/Object = ۳ امتیاز، با Predicate = ۲ و با Evidence = ۱؛ سپس مرتب‌سازی نزولی و انتخاب TopN.

### 10.3. Agentic RAG

| فایل | توضیح |
|---|---|
| `AgenticRag/Plugins/KnowledgePlugin.cs` | `[KernelFunction("search_documents")]` → `IKnowledgeSearch.SearchAsync` (TopK محدود به ۱..۱۰)؛ خروجی متنی شماره‌دار با Title، Content و Score |
| `AgenticRag/Plugins/InventoryPlugin.cs` | `get_orders` (فیلتر اختیاری OrderNumber یا CustomerName با `EF.Functions.Like`، مرتب‌سازی بر اساس تاریخ، Take محدود) و `get_customers`؛ همهٔ Queryها با `TenantId == tenantId` |
| `AgenticRag/Plugins/ShipmentsPlugin.cs` | `get_shipment` → `IShipmentApiClient.GetShipmentsAsync(tenantId, ...)` |
| `AgenticRag/ExternalApis/ShipmentApiClient.cs` | اگر `AgenticRag:ShipmentsApiBaseUrl` تنظیم شده باشد، `GET {base}/shipments?tenantId=...&orderNumber=...&customerName=...` را با `IHttpClientFactory` صدا می‌زند؛ در غیر این صورت `MockShipments` قطعی و پارتیشن‌بندی‌شده بر اساس Tenant پاسخ می‌دهد |
| `AgenticRag/Verification/SelfVerifier.cs` | Structured Output با `ChatResponseFormat.ForJsonSchema<SelfVerificationResult>` از `IChatClient` |
| `AgenticRag/Pipelines/AgenticRagPipeline.cs` | ساخت Agent با `IChatClient.AsAIAgent(...)`، اجرای `RunAsync`، استخراج Tool Call/Resultها، Self-Verify، Refinement در صورت رد شدن، ساخت `RagAnswer` |

**پاسخ Self-Verification (`SelfVerificationResult`):**

```json
{
  "isSupported": true,
  "confidence": 0.93,
  "issues": [],
  "refinedAnswer": "..."
}
```

**نکته دربارهٔ `Microsoft.Agents.AI`:** کلاس پایهٔ Agent در بستهٔ `Microsoft.Agents.AI.Abstractions` قرار دارد و متدهای الحاقی `AsAIAgent` و `RunAsync` از بستهٔ `Microsoft.Agents.AI` می‌آیند. `response.Messages` شامل پیام‌های میانی Tool Calling است و Pipeline با پیمایش `Contents` آن‌ها، Citationها و Evidence را می‌سازد.

### 10.4. Router و Heuristics

- `RagRouter` (Scoped) تمام `IRagPipelineهای` ثبت‌شده را بر اساس `Architecture` ایندکس می‌کند.
- `RoutingHeuristics.Classify(question)` در `RagArchitecture.Core/Routing/RoutingHeuristics.cs` قواعد قطعی را پیاده می‌کند و در `RagRouter` به‌عنوان Fallback استفاده می‌شود.
- در حالت Fake، `FakeChatClient` برای درخواست‌های Structured Output با Schema دارای `route`، همان منطق Heuristic را به JSON تبدیل می‌کند؛ بنابراین تست‌ها قطعی‌اند. با Provider واقعی، خود LLM تصمیم می‌گیرد.

---

## 11. امنیت و چندمستأجری (Multi-Tenancy)

### مدل امنیتی

1. **هویت Tenant فقط سمت سرور**: نگاشت `ApiKey → TenantDefinition` در بخش `Tenants:Items` تنظیمات سرور است. `TenantRegistry.ResolveByApiKey` کلید را با مقایسهٔ دقیق (`StringComparison.Ordinal`) پیدا می‌کند.
2. **`SecurityMiddleware`**:
   - مسیرهای `/api/rag/**`: هدر `X-Api-Key` الزامی است؛ در صورت نامعتبر بودن → `401` با بدنهٔ JSON. پس از موفقیت، `ITenantContext.Resolve(tenant)` صدا زده می‌شود و هدر `X-Resolved-Tenant` در پاسخ قرار می‌گیرد.
   - مسیرهای `/api/admin/**` و `/api/evaluation/**`: هدر `X-Admin-Key` الزامی است و مقایسه با `Admin:ApiKey` به‌صورت **Constant-Time** (`CryptographicOperations.FixedTimeEquals` روی بایت‌ها) انجام می‌شود.
   - `/health`، `/health/live`، `/health/ready` و `/openapi/**` نیازی به کلید ندارند.
3. **مدل درخواست بدون Tenant**: `AskRequest` فقط `Question` و `TopK` دارد. حتی اگر کلاینت `tenantId` در JSON بفرستد، نادیده گرفته می‌شود.
4. **اعمال فیلتر Tenant در همهٔ لایه‌ها**:
   - **Qdrant/VectorData**: `VectorSearchOptions.Filter = r => r.TenantId == tenantId`؛ حذف و شمارش نیز فیلترشده‌اند.
   - **Neo4j/Cypher**: در هر سه Query (جست‌وجو، شمارش، حذف) شرط `tenantId` روی نودها و رابطه‌ها اعمال می‌شود.
   - **EF Core**: هر Query پلاگین‌های `InventoryPlugin` شامل `TenantId == _tenantContext.TenantId` است.
   - **Vector Plugin**: `KnowledgePlugin` به `IKnowledgeSearch` وابسته است که آن هم از `ITenantContext` استفاده می‌کند.
   - **REST Plugin**: `tenantId` از `ITenantContext` خوانده و به `IShipmentApiClient` پاس داده می‌شود؛ پارامتر Tenant در Tool Schema وجود ندارد تا LLM نتواند آن را تغییر دهد.
5. **اعتبارسنجی ورودی و خطاها**: سؤال خالی → `400`؛ کلید نامعتبر → `401`؛ Tenant ناشناخته در Reindex → `404`؛ خطاهای پیش‌بینی‌نشده با `UseExceptionHandler` و `AddProblemDetails` مدیریت می‌شوند.
6. **خطای عدم Resolve شدن Tenant**: `TenantContext.TenantId` در صورت Resolve نشدن، `TenantNotResolvedException` پرتاب می‌کند و اجازهٔ دسترسی به داده‌ها را نمی‌دهد.

### تست‌های امنیت چندمستأجری

- سؤال مشترک «Which companies use Helios Database?» برای `acme` فقط Factهای Acme و برای `globex` فقط Factهای Globex را برمی‌گرداند (هر دو Tenant واژگان مشترک `Helios Database` دارند).
- سؤال «How long are payment records retained in the EU region?» برای `globex` هیچ سند Acme را برنمی‌گرداند.
- `globex` با سؤال سفارش `1001` (متعلق به `acme`) در Agentic endpoint نه «Acme Retail» می‌بیند، نه `DHL-ACME-1001`، نه مبلغ `60,000`.
- ارسال `tenantId: "globex"` در Body با کلید Acme نادیده گرفته می‌شود و پاسخ همچنان Acme است.
- دسترسی به `/api/admin/reindex` و `/api/evaluation/run` حتی با کلید معتبر Tenant → `401` (نیازمند Admin Key).

### توصیه‌های تولیدی

- `Storage:AllowInMemoryFallback` را در تولید `false` کنید تا خرابی دیتابیس پنهان نشود.
- `AI:EnableSensitiveData` را `false` نگه دارید (مگر در دیباگ کنترل‌شده).
- کلیدها را در Configuration سخت‌کد نکنید؛ از Secret Store استفاده کنید.
- Qdrant را پشت API Key/TLS و Neo4j را با رمز قوی و در صورت نیاز TLS قرار دهید.
- Redis را به‌عنوان `IDistributedCache` تزریق کنید (کد به‌صورت خودکار `UseDistributedCache` را فعال می‌کند) تا Cache بین نمونه‌ها مشترک باشد.

---

## 12. Middleware و Observability

### زنجیرهٔ میان‌افزار AI (`AiServiceCollectionExtensions`)

```text
Logging → OpenTelemetry (اختیاری) → Distributed Caching (اختیاری) → Retry → Provider
```

- **Logging**: `UseLogging(loggerFactory)` از `Microsoft.Extensions.AI`.
- **OpenTelemetry**: `UseOpenTelemetry(loggerFactory, sourceName, configure)` با کنترل `AI:EnableOpenTelemetry` و `AI:EnableSensitiveData`.
- **Caching**: `UseDistributedCache(IDistributedCache)` با کنترل `AI:EnableCaching`؛ در نبود `IDistributedCache` ثبت‌شده، `AddDistributedMemoryCache` به‌صورت خودکار اضافه می‌شود.
- **Retry**: Middleware سفارشی `RetryChatClient` و `RetryEmbeddingGenerator` با Backoff نمایی و تشخیص خطاهای گذرا (`TransientErrorDetector`: `HttpRequestException`، `TimeoutException`، `IOException`، `TaskCanceledException` بدون لغو درخواست، و پاسخ‌های 408/429/5xx).
- همین زنجیره برای `IEmbeddingGenerator<string, Embedding<float>>` نیز ساخته می‌شود.

### OpenTelemetry در API

- در `Program.cs`: `AddOpenTelemetry().WithTracing(...)` با `AddSource(telemetrySourceName)` و `AddAspNetCoreInstrumentation()`؛ خروجی Console با `Observability:EnableConsoleExporter`.
- Middlewareهای `Microsoft.Extensions.AI` Traceهای GenAI را با Source Name تنظیم‌شده (`RagArchitecture.AI`) منتشر می‌کنند.

### گزینه‌های تعویض Provider

- `AddRagAi(configuration)`: بر اساس `AI:Provider` بین `Fake` و `OpenAI` انتخاب می‌کند.
- `AddFakeAiProvider(configuration?)`: ثبت `FakeChatClient` (Singleton) و `IChatClient` با Middleware؛ همچنین `FakeChatClient` مستقیماً از DI قابل دریافت است تا تست‌ها `Invocations` را بررسی کنند.
- `AddOpenAiCompatibleAiProvider(configuration)`: با `AI:ApiKey` و `AI:Endpoint` اختیاری، `OpenAIClient` می‌سازد و `GetChatClient(...).AsIChatClient()` و `GetEmbeddingClient(...).AsIEmbeddingGenerator(dimensions)` را ثبت می‌کند.

---

## 13. تعویض Provider با یک خط

### روش ۱ — با تنظیمات (بدون تغییر کد)

در `appsettings.json` (یا Environment Variableها):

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

مثلاً برای یک سرور محلی سازگار با OpenAI (Ollama/vLLM):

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

### روش ۲ — یک خط در `Program.cs`

```csharp
// خط فعلی:
builder.Services.AddRagAi(builder.Configuration);

// تعویض به Provider واقعی (OpenAI-compatible):
builder.Services.AddOpenAiCompatibleAiProvider(builder.Configuration);
```

یا برگشت به حالت آفلاین:

```csharp
builder.Services.AddFakeAiProvider(builder.Configuration);
```

**نکته دربارهٔ ابعاد Embedding:** رکورد `KnowledgeChunkRecord` دارای `[VectorStoreVector(384)]` است و پیش‌فرض `AI:EmbeddingDimensions` نیز ۳۸۴ است. اگر مدل Embedding واقعی شما فقط ابعاد دیگری را پشتیبانی می‌کند (یا Collection قبلی در Qdrant با ابعاد دیگری ساخته شده)، باید `AiOptions.DefaultEmbeddingDimensions` (و در نتیجه صفت رکورد) و `AI:EmbeddingDimensions` را هم‌زمان تغییر دهید و Collection را دوباره بسازید. مدل‌هایی مانند `text-embedding-3-small` پارامتر `dimensions=384` را پشتیبانی می‌کنند.

---

## 14. Evaluation

### اجزا

- **سناریوها** (`RagArchitecture.Evaluation/Scenarios/RagEvaluationScenarios.cs`): ۷ سناریوی End-to-End با Tenant مشخص، سؤال، پاسخ مرجع (Ground Truth) و معماری مورد انتظار:

| سناریو | Tenant | معماری مورد انتظار |
|---|---|---|
| `classic-support-response-time` | acme | Classic |
| `classic-payment-record-retention` | acme | Classic |
| `graph-companies-using-helios` | acme | Graph |
| `graph-acme-connectivity` | acme | Graph |
| `agentic-order-status` | acme | Agentic |
| `agentic-shipment-tracking` | acme | Agentic |
| `agentic-globex-delayed-shipment` | globex | Agentic |

- **اجراکننده** (`RagEvaluationRunner`): برای هر سناریو یک Scope مستقل می‌سازد، `ITenantContext` را با Tenant سناریو Resolve می‌کند و از `IRagRouter` پاسخ را می‌گیرد. سپس با `DiskBasedReportingConfiguration.Create(...)` و `CreateScenarioRunAsync(...)` فراخوانی `scenarioRun.EvaluateAsync(messages, modelResponse, additionalContext)` را انجام می‌دهد.
- **Evaluatorها** (از `Microsoft.Extensions.AI.Evaluation.Quality`):
  - `GroundednessEvaluator` با `GroundednessEvaluatorContext`
  - `RelevanceEvaluator`
  - `RetrievalEvaluator` با `RetrievalEvaluatorContext`
  - `CompletenessEvaluator` با `CompletenessEvaluatorContext` (Ground Truth سناریو)
  - `FluencyEvaluator`
  - `CoherenceEvaluator`
- **گزارش‌ها**: نتایج در `DiskBasedResultStore` ذخیره و با `HtmlReportWriter` و `JsonReportWriter` به‌صورت فایل‌های HTML و JSON در مسیر `Evaluation:ReportsDirectory` (پیش‌فرض `App_Data/evaluation-reports`) نوشته می‌شوند:

```text
App_Data/evaluation-reports/
├─ results/<executionName>/<scenarioName>/<iteration>.json
└─ reports/<executionName>.html
   reports/<executionName>.json
```

- **خروجی `EvaluationRunSummary`**: شامل `executionName`، `executedAt`، `scenarioCount`، `architectureMatchCount`، `averageMetric`، `metricAverages` (برای شش معیار)، `scenarios` (جزئیات هر سناریو شامل پاسخ، Citations، Verified و امتیازها) و مسیر فایل‌های گزارش.

### اجرای Evaluation

- از طریق API: `POST /api/evaluation/run` با هدر `X-Admin-Key`.
- در تست: `EvaluationTests` با `RagTestHost` و گزارش‌های موقت.

نتیجهٔ اجرای واقعی با Provider جعلی: `scenarioCount=7`، `architectureMatchCount=7`، `averageMetric=4.0`؛ هر شش معیار مقدار دارند و فایل‌های HTML/JSON تولید می‌شوند.

> Provider جعلی برای ایفای نقش Judgeهای Evaluation (که Promptهایی با عبارت «expert in evaluating» و تگ‌های `<S0>...` می‌فرستند) پاسخ‌های قطعی با نمرات معتبر تولید می‌کند. با Provider واقعی، Judgeها توسط مدل واقعی ارزیابی می‌کنند.

---

## 15. تست‌ها

پروژهٔ تست: `tests/RagArchitecture.Tests` (xUnit 2.9.3، `Microsoft.NET.Test.Sdk`، `Microsoft.AspNetCore.Mvc.Testing`).

| فایل | پوشش |
|---|---|
| `UnitTests.cs` | Routing Heuristics، TextChunker (سند کوتاه، متن بلند با Overlap، متن خالی)، FakeEmbeddingGenerator (قطعی بودن، نرمال‌سازی، ترتیب معنایی)، Retry Chat/Embedding (خطای گذرا در برابر غیرگذرا)، ترکیب Middleware Builder |
| `PipelineTests.cs` | Classic (پاسخ Grounded، Citations شماره‌دار، جداسازی Tenant)، Graph (Facts متصل، Citations گرافی، عدم نشت Fact بین Tenantها)، Agentic (Auto Tool Calling روی SQL + REST، Self-Verify، پلاگین Vector، رد پیش‌نویس نامعتبر توسط SelfVerifier، خاموش بودن Self-Verify)، Router (Classic/Graph/Agentic، Fallback در خطای LLM، قواعد Heuristic)، Provider Swap (خطای واضح نبود `AI:ApiKey` در حالت OpenAI، پیش‌فرض بودن Fake) |
| `EvaluationTests.cs` | اجرای کامل ۷ سناریو، تطابق معماری‌ها، مقادیر شش معیار، تولید و اعتبارسنجی فایل‌های HTML/JSON، خواندن نتایج از `DiskBasedResultStore`، ثبت فراخوانی Judgeها |
| `ApiTests.cs` | `WebApplicationFactory<Program>` با `RagApiFactory`: `/health` و probeهای live/ready (شامل حالت degraded)، 401 auth، عدم پذیرش Tenant از Body، Router و Endpointهای مستقیم، جداسازی Tenant در API، محدودیت‌های طول سؤال/topK و نام executionName، Endpointهای ادمین (Reindex همه/یک Tenant، Evaluation)، سند OpenAPI |
| `InfrastructureIntegrationTests.cs` | تست واقعی Qdrant (ذخیره/شمارش/جست‌وجوی embedding و فیلتر Tenant) و Neo4j (Cypher، شمارش Fact، جداسازی Tenant). در صورت عدم دسترسی سرویس، با Attributeهای `QdrantFact`/`Neo4jFact` به‌صورت خودکار Skip می‌شوند |
| `Infrastructure/RagTestHost.cs` | ساخت ServiceProvider کامل برای تست‌ها با SQLite موقت، Fake Provider، Backendهای InMemory (یا قابل بازنویسی) و Seed خودکار |

### اجرای تست‌ها

```powershell
# همه تست‌ها
dotnet test RagArchitecture.slnx

# فقط تست‌های Integration واقعی (نیازمند docker compose up -d)
dotnet test tests\RagArchitecture.Tests\RagArchitecture.Tests.csproj --filter "FullyQualifiedName~InfrastructureIntegrationTests"

# رد کردن تست‌های Integration
$env:RAG_SKIP_INTEGRATION_TESTS = "1"; dotnet test RagArchitecture.slnx
```

### متغیرهای محیطی تست‌های Integration

| متغیر | پیش‌فرض | توضیح |
|---|---|---|
| `RAG_QDRANT_HOST` / `RAG_QDRANT_PORT` | `127.0.0.1` / `6334` | آدرس gRPC Qdrant |
| `RAG_NEO4J_URI` | `bolt://127.0.0.1:7687` | آدرس Bolt Neo4j |
| `RAG_NEO4J_USER` / `RAG_NEO4J_PASSWORD` | `neo4j` / `rag-password` | اعتبارنامهٔ Neo4j |
| `RAG_SKIP_INTEGRATION_TESTS` | خالی | مقدار `1` همهٔ تست‌های Integration را Skip می‌کند |

**نتیجهٔ اجرای این پروژه:** با Qdrant و Neo4j فعال، **۴۲ از ۴۲ تست موفق** (شامل ۲ تست Integration واقعی)؛ بدون Docker، ۴۰ تست موفق و ۲ تست Skip.

---

## 16. داده‌های نمونه

### Tenantها و کلیدها

| Tenant | DisplayName | ApiKey |
|---|---|---|
| `acme` | Acme Retail | `acme-demo-key` |
| `globex` | Globex Corp | `globex-demo-key` |

کلید ادمین: `rag-admin-key` (`Admin:ApiKey`).

### اسناد دانشی (`SampleData.Documents`)

| شناسه | Tenant | عنوان | محتوای کلیدی |
|---|---|---|---|
| `doc-acme-aurora-platform` | acme | Aurora Cloud Platform Overview | Aurora Cloud provides Helios Database؛ میزبانی در EU region؛ رمزنگاری Data at rest و Point-in-time recovery |
| `doc-acme-payments-runbook` | acme | Acme Retail Payments Runbook | استفاده از Helios Database برای پردازش پرداخت؛ اتصال از طریق Private Network؛ نگهداری سوابق پرداخت به مدت **seven years** در EU region |
| `doc-acme-support-policy` | acme | Acme Retail Premium Support Policy | پاسخ‌گویی به Critical Incidents ظرف **one hour**؛ درخواست‌های استاندارد ظرف **four hours** |
| `doc-globex-analytics-platform` | globex | Globex Analytics Platform | Globex Corp uses Helios Database؛ منطقهٔ US؛ سرویس Analytics وابسته به Helios Database |
| `doc-globex-security-policy` | globex | Globex Corp Security Policy | احراز هویت چندعاملی (MFA) برای همهٔ کارکنان؛ نگهداری Audit Logs به مدت سه سال |

> هر دو Tenant واژگان مشترک `Helios Database` دارند تا تست‌های جداسازی Tenant معنادار باشند.

### دادهٔ عملیاتی SQLite (`SampleData` / `DatabaseSeeder`)

**مشتریان:**

| Tenant | نام | منطقه | ایمیل |
|---|---|---|---|
| acme | Acme Retail | EU | support@acme-retail.example |
| acme | Northwind Traders | EU | ops@northwind.example |
| globex | Globex Corp | US | security@globex.example |

**سفارش‌ها:**

| Tenant | OrderNumber | مشتری | محصول | تعداد | مبلغ | وضعیت | تاریخ |
|---|---|---|---|---|---|---|---|
| acme | `1001` | Acme Retail | Helios Database Enterprise License | 5 | $60,000 | Paid | 2026-11-02 |
| acme | `1002` | Acme Retail | Helios Database Standard License | 10 | $25,000 | Paid | 2026-11-15 |
| acme | `1003` | Northwind Traders | Helios Payments API | 1 | $18,500 | Pending | 2026-11-28 |
| globex | `2001` | Globex Corp | Helios Database Enterprise License | 2 | $24,000 | Paid | 2026-11-10 |
| globex | `2002` | Globex Corp | Helios Database Premium Support | 1 | $12,000 | Processing | 2026-12-01 |

**محموله‌ها (`MockShipments`):**

| Tenant | OrderNumber | مشتری | Carrie | TrackingNumber | وضعیت | تحویل | آخرین به‌روزرسانی |
|---|---|---|---|---|---|---|---|
| acme | `1001` | Acme Retail | DHL Express | `DHL-ACME-1001` | In Transit | 2026-12-20 | Departed EU hub |
| acme | `1002` | Acme Retail | UPS | `UPS-ACME-1002` | Delivered | 2026-12-05 | Signed by A. Retail |
| acme | `1003` | Northwind Traders | DHL Express | `DHL-ACME-1003` | Processing | 2026-12-22 | Awaiting carrier pickup |
| globex | `2001` | Globex Corp | FedEx | `FDX-GLBX-2001` | Delivered | 2026-11-20 | Delivered to data center |
| globex | `2002` | Globex Corp | FedEx | `FDX-GLBX-2002` | Delayed | 2026-12-28 | Held at customs |

### ایندکس‌سازی اولیه (`RagStartupSeeder`)

هنگام بالا آمدن API (اگر `Startup:SeedOnStart=true`):

1. دیتابیس SQLite ساخته و Seed می‌شود (`DatabaseSeeder.InitializeAsync`).
2. برای هر Tenant در `ITenantRegistry`، اسناد از `SampleDocumentCatalog` خوانده می‌شوند.
3. `IDocumentIndexer` (Classic) و `IGraphIndexer` (Graph) با `replaceExisting: true` اجرا می‌شوند.
4. تعداد اسناد، Chunkهای برداری و Factهای گراف در Log ثبت می‌شود (با داده‌های نمونه: ۳ سند Acme و ۲ سند Globex؛ در Qdrant/Neo4j واقعی ۳+۲ Chunk و ۱۲+۱۰ Fact).

اجرای مجدد Seeder یا `POST /api/admin/reindex` به‌دلیل کلیدهای قطعی و حذف قبلی هر Tenant، **Idempotent** است.

---

## 17. عیب‌یابی و نکات فنی

| مشکل / پدیده | علت و راه‌حل |
|---|---|
| `/health` مقدار `vectorBackend: "InMemory"` نشان می‌دهد | Qdrant در دسترس نیست یا پورت `6334` (gRPC) بسته است. `docker compose ps` و Logهای API را بررسی کنید. اگر `Storage:AllowInMemoryFallback=false` باشد، API در Startup با خطا متوقف می‌شود. |
| `/health` مقدار `graphBackend: "InMemory"` نشان می‌دهد | Neo4j در دسترس نیست یا رمز/URI اشتباه است (`Storage:Neo4jUri`، `Neo4jUser`، `Neo4jPassword`). چند ثانیه پس از `docker compose up -d` صبر کنید تا Neo4j Healthy شود. |
| `401` روی `/api/rag/*` | هدر `X-Api-Key` ارسال نشده یا با کلیدهای `Tenants:Items` مطابقت ندارد (پیش‌فرض: `acme-demo-key` / `globex-demo-key`). |
| `401` روی `/api/admin/*` یا `/api/evaluation/*` | هدر `X-Admin-Key` ارسال نشده یا با `Admin:ApiKey` (`rag-admin-key`) مطابقت ندارد. |
| خطای `AI:ApiKey is required when AI:Provider is 'OpenAI'` | در حالت `OpenAI` باید `AI:ApiKey` تنظیم شود (مثلاً `AI__ApiKey` یا User-Secrets). |
| سؤال Graph پاسخ «I don't have enough connected information...» می‌دهد | داده‌های گراف برای آن Tenant وجود ندارد (ایندکس نشده) یا Keywordها با Factها هم‌پوشانی ندارند. `POST /api/admin/reindex` را اجرا کنید. |
| سؤال Agentic در حالت `globex` داده‌ای برنمی‌گرداند | طبیعی است: سفارش `1001` متعلق به `acme` است و فیلتر Tenant مانع دسترسی Globex می‌شود. |
| تفاوت تعداد Chunkها یا ابعاد در Qdrant | ابعاد Collection در Qdrant باید با `AI:EmbeddingDimensions`/رکورد (۳۸۴) یکسان باشد. در صورت تغییر ابعاد، Collection را حذف و Reindex کنید. |
| Restore طولانی یا Hang | مطمئن شوید از ریشهٔ پروژه اجرا می‌کنید تا `nuget.config` فقط `nuget.org` را استفاده کند. |
| خطای `Address already in use` هنگام اجرای API | پورت `5088` اشغال است؛ با `dotnet run --project src\RagArchitecture.Api --urls http://localhost:<port>` پورت دیگری بدهید. |
| تست‌های Integration Skip می‌شوند | Qdrant/Neo4j بالا نیستند یا `RAG_SKIP_INTEGRATION_TESTS=1` تنظیم شده است. |
| پوشهٔ `App_Data` | شامل `operations.db` و گزارش‌های Evaluation است و در `.gitignore` قرار دارد. |

### تصمیمات فنی مهم (Design Notes)

- **Provider جعلی هوشمند**: `FakeChatClient` بر اساس نوع درخواست (Structured Output با Schemaهای `triples`/`route`/`isSupported`، Tool Calling، Promptهای Graph/Classic/Refine/Judge) پاسخ‌های قطعی تولید می‌کند. این کار اجرای کامل Evaluation و تست‌های End-to-End را بدون شبکه ممکن می‌کند.
- **Embedding جعلی**: `FakeEmbeddingGenerator` با Feature Hashing روی کلمات و Trigramهای کاراکتری، بردارهای نرمال‌شده و «معنادار» تولید می‌کند؛ به همین دلیل Classic RAG و جست‌وجوی برداری در حالت آفلاین هم پاسخ‌های درست می‌دهند.
- **Retry سفارشی**: به‌جای وابستگی اضافه، `DelegatingChatClient`/`DelegatingEmbeddingGenerator` سبک برای Retry با Backoff نمایی پیاده شده است (`RetryChatClient`، `RetryEmbeddingGenerator`).
- **Semantic Kernel TextChunker**: فضای نام `Microsoft.SemanticKernel.Text` در SK 1.83 آزمایشی (`SKEXP0050`) است؛ هشدار آن به‌صورت محلی Suppress شده است.
- **پل Structured Output در Semantic Kernel**: همان‌طور که در بخش Graph RAG توضیح داده شد، Adapter تزریق `ResponseFormat` لازم است؛ بدون آن، Schema به Provider نمی‌رسد و استخراج خالی می‌ماند.
- **Scoped بودن سرویس‌های وابسته به Tenant**: `IKnowledgeSearch` و پلاگین‌ها Scoped هستند؛ `ITenantContext` نیز Scoped است. سرویس‌های Stateless مثل Storeها، Indexerها و Providerها Singleton هستند.
- **Idempotency ایندکس**: کلید Chunkها با SHA-256 از `tenantId:documentId:chunkIndex` ساخته می‌شود و گراف با `MERGE` به‌روزرسانی می‌شود.

---

## 18. نسخهٔ پکیج‌ها

| پکیج | نسخه | کاربرد |
|---|---|---|
| `Microsoft.Extensions.AI` | 11.1.0 | `IChatClient`، `IEmbeddingGenerator`، Middlewareها |
| `Microsoft.Extensions.AI.OpenAI` | 11.1.0 | Provider سازگار با OpenAI |
| `Microsoft.Extensions.AI.Evaluation` | 11.1.0 | زیرساخت Evaluation |
| `Microsoft.Extensions.AI.Evaluation.Quality` | 11.1.0 | Evaluatorهای کیفیت (Groundedness، Relevance، ...) |
| `Microsoft.Extensions.AI.Evaluation.Reporting` | 11.1.0 | گزارش‌گیری HTML/JSON و ذخیره‌سازی دیسکی |
| `Microsoft.Extensions.VectorData.Abstractions` | 11.1.0 | انتزاع Vector Store |
| `CommunityToolkit.VectorData.Qdrant` | 1.0.2 | آداپتور VectorData برای Qdrant |
| `CommunityToolkit.VectorData.InMemory` | 1.0.2 | آداپتور VectorData حافظه‌ای |
| `Qdrant.Client` | 1.20.1 | کلاینت gRPC برای Probe و اتصال Qdrant |
| `Microsoft.SemanticKernel` | 1.83.0 | Kernel، Plugins، Structured Output (Agentic) |
| `Microsoft.SemanticKernel.Core` | 1.83.0 | Kernel سبک و TextChunker (Graph/Classic) |
| `Neo4j.Driver` | 6.5.1 | درایور رسمی Neo4j و Cypher |
| `Microsoft.Agents.AI` | 1.29.0 | Microsoft Agent Framework (`AsAIAgent`، `RunAsync`) |
| `Microsoft.EntityFrameworkCore.Sqlite` | 11.0.1 | دیتابیس عملیاتی Agentic SQL Plugin |
| `Microsoft.Extensions.Http` | 11.0.1 | `IHttpClientFactory` برای Shipments REST |
| `Microsoft.Extensions.Caching.Memory` | 11.0.1 | `AddDistributedMemoryCache` پیش‌فرض |
| `Microsoft.AspNetCore.OpenApi` | 11.0.1 | تولید سند OpenAPI |
| `OpenTelemetry.Extensions.Hosting` | 1.22.0 | میزبانی OpenTelemetry |
| `OpenTelemetry.Instrumentation.AspNetCore` | 1.22.0 | Trace برای ASP.NET Core |
| `OpenTelemetry.Exporter.Console` | 1.22.0 | خروجی Console برای Traceها |
| `Microsoft.NET.Test.Sdk` | 17.14.1 | زیرساخت تست |
| `xunit` | 2.9.3 | فریم‌ورک تست |
| `xunit.runner.visualstudio` | 3.1.5 | اجراکنندهٔ xUnit در `dotnet test` |
| `Microsoft.AspNetCore.Mvc.Testing` | 11.0.1 | `WebApplicationFactory` برای تست API |

Target Framework: `net11.0` | زبان: C# `latest` | Nullable و ImplicitUsings فعال | Analyzers فعال (`latest-recommended`).

---

## 19. توسعه‌های پیشنهادی

- افزودن پیاده‌سازی **Gremlin** برای `IGraphStore` (بدون تغییر Pipeline).
- جست‌وجوی **Hybrid** در Classic RAG (ترکیب BM25 و بردار) با Reranker.
- افزودن **Streaming** به Endpointها (`GetStreamingResponseAsync` در `IChatClient` و `RunStreamingAsync` در Agent).
- جایگزینی `MockShipments` با یک REST API واقعی از طریق `AgenticRag:ShipmentsApiBaseUrl`.
- افزودن احراز هویت JWT/OIDC سازمانی به‌جای API Key و اتصال `ITenantRegistry` به فروشگاه هویت.
- استفاده از Redis به‌عنوان `IDistributedCache` و صادرکنندهٔ OTLP برای OpenTelemetry در تولید.
- افزودن `dotnet format`/CI Workflow برای ساخت، تست و اجرای Integration Testها در Pipeline.

---

<div dir="rtl">

**خلاصه:** این پروژه یک مرجع کامل و قابل‌اجرا برای سه معماری RAG در .NET است: Classic RAG برای پاسخ‌های مستند، Graph RAG برای پاسخ‌های مبتنی بر روابط و Agentic RAG برای گردش‌کارهای پیچیدهٔ متصل به سیستم‌های زنده؛ به‌همراه Router هوشمند، امنیت چندمستأجری سمت سرور، Middlewareهای تولیدی، ارزیابی خودکار و تست‌های جامع (شامل تست واقعی Qdrant و Neo4j).

</div>
