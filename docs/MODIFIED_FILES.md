# 2026-12-27 — NOMAD AI GPU ENGINE: GPU-06 Adaptive GPU Scheduler

Нові:
- `src/Nomad.Chat/Gpu/GpuScheduler.cs` (decision/input/report/profile references and AUTO selection rules)
- `tests/Nomad.Tests/GpuSchedulerTests.cs` (4 tests)
- `docs/GPU-06.md`

Змінені в ході GPU-06 (разом із незавершеними змінами, які надійшли від DeepSeek):
- `src/Nomad.Chat/Gpu/GpuBenchmark.cs` (profile access, model planning request, freshness fail-closed)
- `src/Nomad.Chat/Gpu/GpuContracts.cs`, `GpuLlmOffload.cs` (cross-API memory facts for same adapter), `GpuModule.cs`, `GpuTexts.cs`, `GpuExecution.cs`, `GpuExecutionContracts.cs`
- `src/Nomad.Chat/ChatService.cs`, `src/Nomad.Api/SystemStatusService.cs`
- `src/Nomad.Core/Configuration/NomadConfig.cs`, `config/nomad.json`
- `tests/Nomad.Tests/GpuExecutionTests.cs`, `GpuOffloadTests.cs` (Vulkan cross-API VRAM), `GpuTests.cs`, `ConfigTests.cs` (threshold boundary cases)
- `app/` (self-contained win-x64 Release publish; ignored runtime output)
- `STATUS.md`, `BACKLOG.md`, `EVENT_LOG.md`, `GPU/INFO.md`, `docs/TEST_RESULTS.md`, `docs/NOMAD_DEV_LOG.md`

**Перевірки:** Release build PASS 0/0; цільові xUnit 159/159 PASS; реальний GT 710 Vulkan benchmark PASS; AUTO рекомендує CPU (GPU повільніший).

---

# 2026-12-27 — NOMAD AI GPU ENGINE: GPU-05 Hardware Benchmark

Нові:
- src/Nomad.Chat/Gpu/GpuBenchmark.cs (статуси/константи, `GpuBenchmarkRequest`/`Sample`/`ProbeRequest`/`ProbeResult`/`IGpuBenchmarkProbe`/`Measurement`/`Report`/`Profile`/`View`, `GpuBenchmarkPlanner`, `GpuBenchmarkService`, `LlamaGpuBenchmarkProbe`)
- tests/Nomad.Tests/GpuBenchmarkTests.cs (15 тестів)
- docs/GPU-05.md

Змінені:
- config/nomad.json (`gpuEngine.benchmarkContextSize=512`, `benchmarkRuns=2`, `benchmarkMaxTokens=32`)
- src/Nomad.Core/Configuration/NomadConfig.cs (`GpuEngineConfig`: нові поля й валідація)
- src/Nomad.Ai/LlamaRuntime.cs (`LlamaServerProcess.LineObserver`, `WorkingSetBytes`, `PeakWorkingSetBytes`; `BuildArguments(..., verbose)`; `StartAsync(..., launch, verbose, lineObserver)`)
- src/Nomad.Chat/Gpu/GpuContracts.cs (`GpuEngineStatus.BenchmarkSummary`, `RecommendedMode`, `BenchmarkProfileStale`)
- src/Nomad.Chat/Gpu/GpuModule.cs (`IGpuBenchmarkProbe`/`cpuName` у конструкторі, `_benchmark`, `RunBenchmarkAsync`, `GetBenchmark`, `PlanBenchmarkCandidate`, поля benchmark у `GetStatus`, подія `system_events` `source=benchmark`)
- src/Nomad.Chat/Gpu/GpuTexts.cs (`Info(..., status)` — BL-99; статус «GPU-01–05», «Рекомендований режим (benchmark)», `BenchmarkSummary`; `BenchmarkView`, `BenchmarkReport`, `BenchmarkUsage`; help/backends/mode/info тексти GPU-01–05)
- src/Nomad.Chat/ChatService.cs (`/gpu benchmark` → `gpu_benchmark`; `/gpu benchmark run [модель]` → `RunBenchmarkAsync`; `/gpu benchmark <інше>` → підказка; `/gpu info`/`/gpu detect` передають `module.GetStatus()`)
- src/Nomad.Api/SystemStatusService.cs (компонент `gpu`: GPU-01–05, benchmark лише вручну, `BenchmarkSummary`)
- tests/Nomad.Tests/GpuExecutionTests.cs (очікування «GPU-01–05», `/gpu benchmark` у help)
- tests/Nomad.Tests/GpuTests.cs (деталь `/status`: `GPU-01–05`, `Benchmark:`)
- app/ (перепубліковано self-contained win-x64 Release: 356 файлів, 124 105 208 Б; `app/Nomad.Chat.dll` `3601ceee8ed52ac9…`, `app/nomad.exe` `470780e8b466ade4…`)
- STATUS.md, BACKLOG.md (GPU-05, BL-78, BL-87, BL-93…BL-96, BL-99, BL-100), EVENT_LOG.md, GPU/INFO.md, docs/TEST_RESULTS.md, docs/NOMAD_DEV_LOG.md

Службове (не є файлами продукту): `.tmp-gpu05/` (`test_gpu05_1.log` — 141/142, `test_gpu05_2.log` — 15/15, `test_gpu05_3.log` — 154/154; `probe/`; `commands.txt`; `pre-run-hashes.txt`; `real/` — ізольований корінь, `GPU/Benchmarks/benchmark-20261227-124106-067.json`, `GPU/Profiles/benchmark-c6da2e09….json`, `GPU/Cache/compatibility-matrix.json`, `data/logs/`; `real-cli-out.log`; `help-test.log`).

**Незмінні робочі файли після GPU-05:** `data/nomad.db` (`7eb09a64b9bfa0fc…`), `config/nomad.local.json` (`fbfeb2b78298fc34…`); `config/nomad.json` змінено навмисно (лише +3 benchmark-поля `gpuEngine`, `7cb7eb4a5727f684…`); схема БД v9 не змінювалася; `models/`, `engines/` не змінювалися.

---

# 2026-12-27 — CHAT-DIAG-01 Діагностика й виправлення маршрутизації NOMAD CHAT

Нові:
- src/Nomad.Chat/ChatIntentClassifier.cs (єдиний класифікатор локальних намірів: поділ на речення, явні пріоритети, uk/ru/en)
- tests/Nomad.Tests/ChatDiag01Tests.cs (+ таблиця приймання ТЗ, мовні варіації, `FakeLlm`-тести, суміжні базові можливості)
- docs/CHAT-DIAG-01.md

Змінені:
- src/Nomad.Chat/ChatService.cs (`IsDeterministicIntent` → `ChatIntentClassifier.Classify`; `BaseReply` → `switch (intent.Kind)`; видалено дубльовані таблиці/regex/хелпери; виділено `EvaluateArithmetic`; `TryDetectMemoryRefusal` через класифікатор)
- src/Nomad.Chat/ChatTexts.cs (`Greeting(lang, llmStatus)`, `Identity(lang, greeted)`, `Apology`, `HelpOffer`, `UnknownAnswer(query, lang, llmStatus)`)
- src/Nomad.Chat/Orchestrator.cs (`identity` → `SystemInfo`; `apology`/`help_offer` → `BaseReply`; розширено `SystemQueryRegex` формулюваннями ідентичності)
- tests/Nomad.Tests/Fix21Tests.cs (очікування ідентичності: інтент `identity`, маршрут `SystemInfo`, без `Доступно зараз`)
- docs/RESPONSE_ROUTING.md (таблиця маршрутів: `identity`, `help_offer`, `apology`; примітка про єдиний класифікатор)
- STATUS.md, BACKLOG.md (BL-78, BL-97, BL-98), EVENT_LOG.md, docs/TEST_RESULTS.md, docs/MODIFIED_FILES.md, docs/NOMAD_DEV_LOG.md
- app/ (перепубліковано self-contained: 356 файлів, 123 936 312 Б)

# 2026-12-27 — CLI-CHAT-01 Conversation Role & Prompt Formatting

Нові:
- docs/CLI-CHAT-01.md

Змінені:
- src/Nomad.Cli/Program.cs (запрошення введення: `CliRenderer.UserPrompt` замість `nomad> `)
- src/Nomad.Cli/CliRenderer.cs (`UserPrompt = "Ви> "`, `AssistantPrefix = "NOMAD> "`; `PrintAssistantReply` використовує константу)
- docs/TOOL_BROKER.md (приклади сесії: `nomad>` → `Ви>`)
- docs/CLI-CHAT-01.md, STATUS.md, BACKLOG.md, EVENT_LOG.md, docs/NOMAD_DEV_LOG.md, docs/TEST_RESULTS.md
- app/ (перепубліковано self-contained: 356 файлів, 123 908 308 Б)

# 2026-12-27 — NOMAD AI GPU ENGINE: GPU-04 LLM GPU Offloading

Нові:
- src/Nomad.Ai/LlmGpuOffloadContracts.cs
- src/Nomad.Chat/Gpu/GpuLlmOffload.cs
- tests/Nomad.Tests/GpuOffloadTests.cs (+19 тестів)
- docs/GPU-04.md

Змінені:
- src/Nomad.Ai/LlamaRuntime.cs (BuildArguments, LaunchOptions, GpuLayers, StartAsync(launch))
- src/Nomad.Ai/LocalAiContracts.cs (LocalAiState.Gpu, AiCurrentModelResponse.Gpu)
- src/Nomad.Ai/LocalAiService.cs (GpuPlanner, план запуску, ForceCpu-fallback, стан/журнал)
- src/Nomad.Api/NomadApplication.cs (localAi.GpuPlanner = gpu)
- src/Nomad.Api/SystemStatusService.cs (компонент gpu: GPU-01–04, LlmOffloadSummary)
- src/Nomad.Chat/ChatTexts.cs (рядки GPU-запуску в статусі/старті AI)
- src/Nomad.Chat/Gpu/GpuContracts.cs (Partial/Implemented, LlmOffloadSummary)
- src/Nomad.Chat/Gpu/GpuExecution.cs (KvCacheType, PickDevice internal)
- src/Nomad.Chat/Gpu/GpuModule.cs (ILlmGpuOffloadPlanner, PlanLlmLaunch, статус/підсумок, події)
- src/Nomad.Chat/Gpu/GpuTexts.cs (тексти GPU-04, help/status/mode/backends)
- src/Nomad.Core/Configuration/NomadConfig.cs (kvCacheType, валідація)
- src/Nomad.Core/Errors/NomadError.cs (AiGpuUnavailable)
- tests/Nomad.Tests/GpuTests.cs, tests/Nomad.Tests/GpuExecutionTests.cs (оновлені очікування текстів)
- app/ (перепубліковано self-contained: 356 файлів, 123 905 684 Б)
- docs/GPU-03.md (приймання власником), GPU/INFO.md, STATUS.md, BACKLOG.md, EVENT_LOG.md, docs/NOMAD_DEV_LOG.md, docs/TEST_RESULTS.md

---

# 2026-12-26 — NOMAD AI GPU ENGINE: GPU-03 CPU-GPU Execution Mode

Нові:
- src/Nomad.Chat/Gpu/GpuExecutionContracts.cs
- src/Nomad.Chat/Gpu/GpuExecution.cs
- tests/Nomad.Tests/GpuExecutionTests.cs (+37 тестів)
- docs/GPU-03.md

Змінені:
- src/Nomad.Chat/Gpu/GpuContracts.cs (GpuModes.None, GpuBackends.None, EffectiveModeReasonCode/Reason, GpuHandlers)
- src/Nomad.Chat/Gpu/GpuBackendContracts.cs (GpuOperations.Parse)
- src/Nomad.Chat/Gpu/GpuModule.cs (SetMode, PlanExecution, Execute, RegisterHandler, GetStatus з плану)
- src/Nomad.Chat/Gpu/GpuTexts.cs (Mode, ModeChanged, ModeUsage, ExecUsage, Execution; Status/Info/Backends/Help GPU-01–03)
- src/Nomad.Chat/Gpu/GpuBackendManager.cs (лише формулювання «GPU-04+», «поза обсягом поточного етапу»)
- src/Nomad.Chat/ChatService.cs (/gpu mode, /gpu exec)
- src/Nomad.Core/Configuration/NomadConfig.cs (NomadConfigLoader.SaveGpuEngineMode)
- src/Nomad.Api/SystemStatusService.cs (режим/причина/обробники в компоненті gpu)
- tests/Nomad.Tests/GpuBackendTests.cs (очікування GPU-04+)
- app/ (перепубліковано self-contained: 356 файлів, 123 816 428 Б)
- GPU/INFO.md, docs/GPU-02.md (приймання власником), STATUS.md, BACKLOG.md, EVENT_LOG.md, docs/NOMAD_DEV_LOG.md, docs/TEST_RESULTS.md

Без змін: config/nomad.json (eeca6003…), config/nomad.local.json (fbfeb2b7…), data/nomad.db (b00fe691…).

# 2026-12-26 — усунення застарілих ресурсних обмежень

Змінено:
- src/Nomad.Core/Resources/ResourcePolicy.cs
- src/Nomad.Ai/LocalAiContracts.cs, src/Nomad.Ai/LocalAiService.cs
- src/Nomad.Chat/Embedding/EmbeddingContracts.cs, src/Nomad.Chat/Embedding/EmbeddingService.cs
- src/Nomad.Chat/ChatContracts.cs, src/Nomad.Chat/ChatTexts.cs, src/Nomad.Chat/MemoryIdentity.cs, src/Nomad.Chat/BuiltInKnowledge.cs, src/Nomad.Chat/InfoCatalog.cs
- src/Nomad.Chat/Tools/FilesystemEngineCore.cs, src/Nomad.Chat/Tools/ArchiveTools.cs, src/Nomad.Chat/Tools/FilesystemEngineTools.cs (BL-79: адаптивний резерв диска замість 16 МБ)
- src/Nomad.Api/Contracts.cs, src/Nomad.Api/SystemStatusService.cs, src/Nomad.Api/NomadApplication.cs, src/Nomad.Cli/CliRenderer.cs
- web/index.html
- tests/Nomad.Tests/ResourceAdaptiveTests.cs (+3 тести цього ТЗ; +1 тест BL-79)
- app/ (перепубліковано self-contained: 356 файлів, 123 587 216 Б)
- docs/RESOURCE-LEGACY-LIMITS.md (новий), docs/ADVANCED-01G.7.md (примітка про застарілі згадки LOW_RESOURCE), STATUS.md, EVENT_LOG.md, BACKLOG.md, docs/NOMAD_DEV_LOG.md, docs/TEST_RESULTS.md

Без змін: config/nomad.json (E5B2AADB2E6EB653…), config/nomad.local.json (FBFEB2B78298FC34…), data/nomad.db (B00FE691ABC11378…).

# ADVANCED-01G.7 — зміни (адаптивна політика ресурсів за змінами власника)

Змінено:
- src/Nomad.Core/Configuration/NomadConfig.cs
- src/Nomad.Core/Resources/ResourcePolicy.cs
- src/Nomad.Chat/Resources/AdaptiveResourceManager.cs
- src/Nomad.Ai/LocalAiService.cs
- src/Nomad.Ai/LocalEmbeddingProvider.cs
- src/Nomad.Chat/Tools/ToolBrokerService.cs
- src/Nomad.Chat/Web/WebModule.cs
- src/Nomad.Api/SystemStatusService.cs
- config/nomad.json
- app/ (перепубліковано)
- docs/ADVANCED-01G.7.md (новий), docs/MODIFIED_FILES.md, STATUS.md, EVENT_LOG.md, BACKLOG.md

# ADVANCED-01G.4-BROWSER — зміни 01G.4.2

Змінено:
- src/Nomad.Chat/Web/WebHttpTransport.cs
- src/Nomad.Chat/Web/WebTransport.cs
- src/Nomad.Chat/Web/WebContracts.cs
- src/Nomad.Chat/Web/WebModule.cs
- src/Nomad.Chat/Web/WebProviders.cs
- src/Nomad.Chat/Tools/ToolContracts.cs
- tests/Nomad.Tests/WebTests.cs
- tests/Nomad.Tests/WebHttpTransportTests.cs
- docs/ADVANCED-01G.4-BROWSER.md, docs/TEST_RESULTS.md, docs/MODIFIED_FILES.md
- STATUS.md, EVENT_LOG.md

Створено tests/Nomad.Tests/WebHeadTransportTests.cs. Копії наявних файлів — .tmp-01g4-browser-2/pre/.

---

# NOMAD ВІ 2.1 — ADVANCED-01E: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-21 (UTC+02:00)
**Підетап:** `ADVANCED-01E` — TOOL BROKER FOUNDATION + доповнення «Perception, Audio, Video & Computer Vision Readiness»
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`) — не змінювалася; версія `2.1.0`, схема БД **v8** (`advanced01e-tool-broker`)
**Облік:** зміни відносно резервної копії `C:\NOMAD AI CHAT\BACKUPS\ADVANCED-01E-PRE-20261221-1043` (знята на початку сесії продовження 01E; 188 файлів, 5 101 474 байт). Документи 01D заархівовано в `docs/REPORT-ADVANCED-01D.md`, `docs/TEST_RESULTS-ADVANCED-01D.md`, `docs/MODIFIED_FILES-ADVANCED-01D.md`.
**Попередні переліки:** `docs/MODIFIED_FILES-ADVANCED-01D.md`, `docs/MODIFIED_FILES-ADVANCED-01C.md`, `docs/MODIFIED_FILES-ADVANCED-01B.md`, `docs/MODIFIED_FILES-ADVANCED-01A.md`, `docs/MODIFIED_FILES-EMBEDDING-01.md`, `docs/MODIFIED_FILES-STANDARD-01.md`, `docs/MODIFIED_FILES-AI-LOCAL-01.md`, `docs/MODIFIED_FILES-MEMORY-01.md`, `docs/MODIFIED_FILES-CORE-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`, `docs/FILES_CHANGED.txt`.

---

## Створені файли (ця сесія продовження 01E)

### Код
| Файл | Призначення |
|---|---|
| `src/Nomad.Chat/Tools/PerceptionContracts.cs` | Доповнення «Perception Readiness»: `ToolDataTypes` (14 типів), `ToolExecutionModes` (5), `ToolSensitiveResources` (10), `ToolProviders`/`ToolProviderStatuses`, `ToolProviderDescriptor`, `IToolProvider`, `IToolProviderRegistry`, `ToolProviderRegistry` (вбудований `nomad.builtin` завжди присутній), `ToolResourceReference`, `ToolStreamDescriptor`, `ToolDeviceReference`, `ToolModelReference`, `ToolDetectionResult`, `ToolPerceptionEventTypes` (15), `ToolPerceptionEvent`, `ToolCapabilityNamespaces` (17), `ToolCapabilityStatuses`, `ToolCapabilityDefinition`, `ToolCapabilityStatusInfo`, `ToolCapabilityCatalog` (74 визначення, 54 `Planned`, `Evaluate`, лічильники) |
| `src/Nomad.Chat/Tools/CapabilityTools.cs` | Вбудований інструмент `tools.capabilities` (рівень A, категорія System): каталог можливостей зі статусами, фільтри `namespace`/`status`, зведення лічильників |
| `tests/Nomad.Tests/ToolBrokerTests.cs` | 18 `[Fact]`: реєстр і категорії, рівень A з аудитом, коди відмов, персистентність вимкнення, рівень B (заявка → підтвердження → виконання, повторне підтвердження, overwrite, TTL), traversal/абсолютні шляхи, reject/cancel/зміна параметрів, політика DENY (C, shell, network, unavailable, sensitive, non-ONESHOT, GPU), оцінка RAM, тайм-аут/скасування, API, CLI, WEB, міграція v7→v8, конфіг, відсутність обов'язкових зовнішніх залежностей |
| `tests/Nomad.Tests/PerceptionTests.cs` | 8 `[Fact]`: реєстр провайдерів і валідація, тестовий провайдер і атомарність реєстрації, недоступний провайдер/інструмент, окремі чутливі дозволи, повнота контрактів, статуси можливостей (PLANNED/BLOCKED/ACTIVE, інваріант сум), відсутність зовнішніх рушіїв/пристроїв, API і чат із тестовим провайдером |

### Документація
| Файл | Призначення |
|---|---|
| `docs/TOOL_BROKER.md` | Документація Tool Broker: архітектура (таблиця файлів), конвеєр виконання, 11 вбудованих інструментів, модель дозволів і чутливі ресурси, підтвердження, обмеження робочої області, CLI `/tools`, API й приклади, журнал/події, коди помилок, як додати інструмент (варіанти A/B із прикладом провайдера), точки розширення сприйняття, порядок підключення майбутніх модулів, обмеження 01E |
| `docs/REPORT-ADVANCED-01D.md`, `docs/TEST_RESULTS-ADVANCED-01D.md`, `docs/MODIFIED_FILES-ADVANCED-01D.md` | Архівні копії документів ADVANCED-01D (створені перед перезаписом поточних) |

---

## Наявні до продовження (частина ADVANCED-01E, створені в попередній частині етапу; у цій сесії не змінювалися)

| Файл | Призначення |
|---|---|
| `src/Nomad.Chat/Tools/FilesystemTools.cs` | `filesystem.info`, `filesystem.list`, `filesystem.read_text` (A), `filesystem.write_text` (B), допоміжні функції й `ToolPartialException` |
| `src/Nomad.Chat/Tools/ToolApprovalService.cs` | Заявки й підтвердження рівня B (створення, TTL, approve/reject/cancel, перевірка хешу параметрів) |
| `src/Nomad.Chat/Tools/ToolAuditService.cs` | Аудит подій Tool Broker і журнал виконань `tool_execution_log` |
| `src/Nomad.Chat/Tools/ToolValidator.cs` | Валідація параметрів за `InputSchema` і `ITool.Validate` |
| `src/Nomad.Chat/Tools/ToolWorkspace.cs` | Робоча область `workspace/tools` і захист шляхів (без виходу за межі) |

---

## Змінені файли (відносно резервної копії)

### Ядро, конфігурація, БД
| Файл | Що змінено |
|---|---|
| `config/nomad.json` | Додано секцію `toolBroker` (enabled, defaultTimeoutMs=10000, maxConcurrentExecutions=2, maxTextFileSizeBytes=1048576, maxResultItems=200, requireApprovalForWrites=true, allowShell=false, allowExternalExecutables=false, allowNetwork=false, allowPerception=false, approvalTimeoutSeconds=120, workspaceDir=`workspace/tools`, maxResultChars=20000) |
| `src/Nomad.Core/Configuration/NomadConfig.cs` | `ToolBrokerConfig`: нові поля (у т.ч. `AllowPerception=false`, оцінки/ліміти, робоча область) і валідація — небезпечні прапорці (`allowShell`, `allowExternalExecutables`, `allowNetwork`, `allowPerception`, `requireApprovalForWrites=false`) відхиляються `NOMAD_CONFIG_VALIDATION_FAILED`, перевірка меж і шляху робочої області |
| `src/Nomad.Core/Storage/NomadDatabase.cs` | Міграція **v8** `advanced01e-tool-broker` (таблиці `tool_requests`, `tool_approvals`, `tool_execution_log`; нові колонки `task_plan_steps`: `tool_id`, `tool_request_id`, `tool_status`) із резервною копією `nomad-pre-migration-v7-*.db`; `ApplyMigration` зроблено ідемпотентним для `ALTER TABLE … ADD COLUMN` (`ColumnExists` через `PRAGMA table_info`, пропуск наявних колонок із записом у журнал) |

### Брокер, контракти, політика (папка `Tools`)
| Файл | Що змінено |
|---|---|
| `src/Nomad.Chat/Tools/ToolBrokerService.cs` | Атомарна реєстрація провайдера (`RegisterProvider`: перевірка опису, `ProviderId`, унікальності `ToolId` до реєстрації провайдера й інструментів; `TOOL_VALIDATION_FAILED`/`TOOL_DUPLICATE`), `ApproveAsync` розрізняє `APPROVAL_EXPIRED` (прострочене/`ErrorCode=ApprovalExpired`) і `APPROVAL_INVALID`, робота з провайдерами/каталогом можливостей, статуси `BLOCKED`/`PROVIDER_INSTALLED`/`ACTIVE`, оновлений конвеєр і аудит |
| `src/Nomad.Chat/Tools/ToolContracts.cs` | Розширені контракти: `ToolAvailability.All` (+`BLOCKED`), нові поля `ToolDescriptor` (провайдер, типи даних, формати, моделі, `SupportsCpu`, `EstimatedRamMb`, потоковість/скасування/тайм-аут, режим виконання, фізичний пристрій, чутливі ресурси, потрібні дозволи), статуси заявок/підтверджень, події, помилки |
| `src/Nomad.Chat/Tools/ToolPermissionPolicy.cs` | DENY для GPU (`SupportsCpu=false`), не-ONESHOT режимів (`BATCH`/`STREAMING`/`SESSION`/`EVENT_DRIVEN`), фізичних пристроїв, чутливих ресурсів і `RequiredPermissions` (кожен чутливий ресурс — окремий дозвіл), збереження DENY для рівня C і небезпечних категорій |
| `src/Nomad.Chat/Tools/ToolRegistry.cs` | Розширюваний каталог категорій `ToolCategoryCatalog` (`RegisterCategory` з аудитом `tool.category_registered`), посилання на `IToolProviderRegistry`, предикат політики `PolicyBlock` (availability=`BLOCKED`), перелік із урахуванням провайдерів |
| `src/Nomad.Chat/Tools/ToolTexts.cs` | Локалізація uk/ru/en для нових категорій, статусів, чутливих ресурсів, провайдерів, каталогу можливостей, повідомлень `/tools` |
| `src/Nomad.Chat/Tools/SystemTools.cs` | `tools.list` приймає `availability=BLOCKED`; `tools.describe`/`tools.list` повертають нові поля `ToolDescriptor` (providerId, inputDataTypes/outputDataTypes, formats, models, supportsCpu, estimatedRamMb, streaming/cancellation/timeout, requiresPhysicalDevice, executionMode, requiredPermissions) |

### API, чат, Orchestrator, Task Planner, CLI
| Файл | Що змінено |
|---|---|
| `src/Nomad.Api/Contracts.cs` | DTO для Tool Broker: `ToolCapabilitiesResponse` (Capabilities, Count, Available, Blocked, Planned), `ToolProvidersResponse`, відповіді статусу/переліку/історії/заявок |
| `src/Nomad.Api/NomadApiHost.cs` | Маршрути `/api/tools/status`, `/api/tools/capabilities`, `/api/tools/providers`, `/api/tools`, `/api/tools/history`, `/api/tools/{id}`, `/api/tools/{id}/status`, `POST /api/tools/{id}/execute`, `/api/tool-requests`, `/api/tool-requests/pending`, `/api/tool-requests/{id}`, approve/reject/cancel; мапінг помилок Tool Broker; компонент `toolBroker` у `/status` |
| `src/Nomad.Chat/ChatContracts.cs` | Додано `ToolCapabilities`, `ToolProviders` (каталог можливостей і провайдери) до контрактів відповідей чату/команд |
| `src/Nomad.Chat/ChatService.cs` | Команда `/tools` (list, info, run, status, pending, approve, reject, cancel, history, enable, disable, capabilities, providers), спільний `ToolBrokerService`, локалізовані відповіді, підказки |
| `src/Nomad.Chat/InfoCatalog.cs` | Каталог можливостей і команд: компонент/можливість Tool Broker, команда `/tools` |
| `src/Nomad.Chat/Orchestrator.cs` | Маршрут `TOOL_BROKER` для запитів створення файлу: `tool_approval_required`, `confirmation_required`, заявка `WAITING_APPROVAL`, опис інструмента й рівня ризику; оновлений текст деталей Task Planner (кроки не виконуються автоматично; крок із `ToolId` — лише вручну через Tool Broker: A одразу, B після підтвердження, C не виконується) |
| `src/Nomad.Chat/TaskPlannerService.cs` | Оновлені формулювання `CapabilityNote` («Потрібні інструменти, яких немає в цій версії (не зареєстровані в Tool Broker)…» uk/ru/en); використання нових колонок `task_plan_steps` для ручного виконання кроку з `ToolId` |
| `src/Nomad.Cli/CliRenderer.cs` | Рядок `/tools [...]` у `nomad.exe --help` і перелік CLI-команд (`/tools` додано) |

### WEB
| Файл | Що змінено |
|---|---|
| `web/index.html` | Вкладка «Інструменти»: статус брокера, перелік інструментів, виконання, заявки (approve/reject/cancel), історія, провайдери; розділ готовності сприйняття `id="tlCapBox"` (`renderToolCapabilities`), 12 нових ключів `tlCap*` в i18n uk/ru/en; без `innerHTML`/CDN |

### Тести (наявні, оновлені очікування)
| Файл | Що змінено |
|---|---|
| `tests/Nomad.Tests/DatabaseTests.cs` | Схема 7→8, перевірка таблиць `tool_requests`, `tool_approvals`, `tool_execution_log` |
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | `schemaVersion` 7→8 |
| `tests/Nomad.Tests/MemorySuggestionsTests.cs` | `Migration_V7_OnV6Database_…` очікує схему 8 |
| `tests/Nomad.Tests/OrchestratorTests.cs` | Очікування маршруту `TOOL_BROKER`, `tool_approval_required`, `confirmation_required`, заявки `WAITING_APPROVAL`, статусу `Tool Broker: READY` (uk/ru/en) |
| `tests/Nomad.Tests/TaskPlannerTests.cs` | Схема 8; `orch.ToolBroker == "READY"` |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/REPORT.md` | Звіт ADVANCED-01E (замінено 01D; копія 01D — `docs/REPORT-ADVANCED-01D.md`) |
| `docs/TEST_RESULTS.md` | Результати перевірок 01E: 180/180, 26 нових тестів, API/WEB smoke 33/33, CLI-smoke |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/TOOL_BROKER.md` | Нова документація Tool Broker і точок розширення |
| `docs/NOMAD_DEV_LOG.md` | Запис про ADVANCED-01E (обсяг, ключові рішення, перевірки) |
| `docs/ERRORS-DEV.md` | DEV-153…DEV-158 (дефекти й процесні примітки, виявлені під час реалізації та тестування) |
| `docs/ERRORS.md` | Розділ ADVANCED-01E (очікувані відмови Tool Broker, HTTP-поведінка) |
| `BACKLOG.md` | Розділ ADVANCED-01E (BL-64…BL-68), закриття BL-45, оновлення посилань BL-54/BL-60/BL-30/BL-32/BL-59 |

---

## Dev-only / тимчасові файли (не входять у поставку, видалені)

| Шлях | Призначення |
|---|---|
| `.tmp-smoke-01e/` | Ізольований корінь API/WEB/CLI smoke (конфіг із `ai.defaultMode=BASIC`, БД, журнали, `cli.log`, скрипт перевірок) |

Тимчасовий корінь видалено після перевірок.

---

## Видалені файли

Немає (вихідний код, конфігурація, документація). Тимчасовий smoke-корінь видалено.

---

## Не змінювалися

- `data/nomad.db` (v3, 413 696 байт), `data/backups/`, `config/nomad.local.json` — не відкривалися.
- Модулі ADVANCED-01D (Translation Engine), ADVANCED-01C (Memory Suggestions), EMBEDDING-01, AI-LOCAL-01, STANDARD-01, `ResourcePolicy`, `NomadPaths`, `INomadLog`, `SecretRedactor`, `PromptGuard`, `DocumentExtractor`.
- `VERSION.txt`, `nomad.identity.json`, `Directory.Build.props`, `Nomad.slnx`, `Start*.bat/.ps1/.sh`, `tools/build-portable.*`.
- Нові NuGet-пакети, проєкти, зовнішні сервіси, бібліотеки сприйняття (OpenCV/TensorFlow/ONNX/FFmpeg/whisper.cpp/Vosk/Piper) не додавалися.

---

## Генероване / службове (не вихідний код)

| Шлях | Що |
|---|---|
| `app/` | Portable-збірка перепублікована: **356 файлів, 122 348 040 байт** (self-contained win-x64) |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Результати збірки й тестів |

---

## STABILIZATION-01 (2026-12-22) — створені та змінені файли

**Облік:** порівняння з PRE-копією `G:\NOMAD AI CHAT\BACKUPS\STABILIZATION-01-PRE-20261222-0034\` (розпаковано в `.tmp-stab01\backup`; без `app/`, `data/`, `bin/`, `obj/`). Змінено **17** файлів, додано **1** файл коду/тестів, створено 3 документи, оновлено 7 документів. Конфіг і робоча БД не змінювалися навмисно (БД відновлено з резервної копії, див. нижче). Деталі виправлень — `docs/STABILIZATION-01.md` §5.

### Змінені файли

| Файл | Розмір, байт | Що змінено | Причина |
|---|---:|---|---|
| `Start.bat` | 1637 | перевірка `app\nomad.exe`, журнал `data\logs\launcher-error.log`, `pause` при подвійному кліку (`CMDCMDLINE` містить `/c`), повідомлення про помилки, банер із URL | P0 запуск |
| `Start-Dev.bat` | 2902 | перевірка `src\Nomad.Cli\Nomad.Cli.csproj`, пошук `dotnet` (`NOMAD_DOTNET` → `PATH` → `..\NOMAD-DEV-RUNTIME\dotnet\dotnet.exe` → `.dotnet\dotnet.exe`), журнал `data\logs\launcher-dev-error.log`, `pause`, dev-банер із URL | P0 запуск, BL-09 |
| `src\Nomad.Cli\Program.cs` | 17435 | видалено `TryOpenBrowser` і `using System.Diagnostics`; підказка відкрити адресу вручну | P0 (без автовідкриття браузера) |
| `src\Nomad.Cli\CliRenderer.cs` | 12317 | текст про ручне відкриття адреси | P0 |
| `src\Nomad.Cli\CliApiClient.cs` | 5945 | заголовок `X-Nomad-Source: cli` | діагностика |
| `src\Nomad.Api\NomadApiHost.cs` | 78218 | передача `X-Nomad-Source` у `ChatService.SendAsync` (3 місця) | діагностика |
| `src\Nomad.Api\SystemStatusService.cs` | 23067 | одноразовий збір `ComponentInputs.Collect` | швидкодія/консистентність знімка |
| `src\Nomad.Chat\ChatService.cs` | 160494 | детерміновані інтенти (привітання, можливості, версія, модель, статус, інструменти, подяка, повтор), `RequestDiagnostics` (`[request]`), лінивий `RequestSnapshot()`, реальні версія/модель | P0 маршрутизація/швидкодія/діагностика |
| `src\Nomad.Chat\ChatTexts.cs` | 180985 | `VersionInfo`, `ModelInfo`, шаблони швидких відповідей | швидкі відповіді без LLM |
| `src\Nomad.Chat\InfoCatalog.cs` | 63029 | інтерполяція реального стану (`$"…"` для `ToolBrokerStatus`, `MemorySuggestionsStatus`, `TaskPlannerStatus`) | реальні реєстри/стан |
| `src\Nomad.Chat\Orchestrator.cs` | 143752 | `TryEarlyReplyAsync`: необов'язковий `snapshotProvider` | лінивий знімок |
| `src\Nomad.Chat\ChatStore.cs` | 15912 | властивість `SchemaVersion` (фактична версія схеми) | реальні дані у відповіді про версію |
| `src\Nomad.Chat\Tools\FilesystemEngineTools.cs` | 74330 | `FilesystemMkdirTool.Precheck`: дозвіл відсутнього батька, якщо це корінь робочої області (`parentIsWorkspaceRoot`) | дефект циклу 1 (чиста робоча область) |
| `src\Nomad.Core\Logging\NomadLogger.cs` | 9183 | постійний відкритий потік журналу з `Flush`; закриття при зміні дати/зупинці | швидкодія/надійність журналу |
| `src\Nomad.Core\Storage\NomadDatabase.cs` | 34938 | WAL + `synchronous=NORMAL`, keeper-з'єднання, `WalEnabled` | стійкість SQLite при паралельному доступі |
| `web\index.html` | 310707 | додано коми після `tlCapSub` в uk/ru/en (виправлення JS); `X-Nomad-Source: web` | P0 WEB (ініціалізація UI) |
| `tests\Nomad.Tests\MemorySuggestionsTests.cs` | 83253 | читання журналу через `FileShare.ReadWrite | FileShare.Delete` | сумісність із постійним потоком журналу |

### Додано

| Файл | Розмір, байт | Призначення |
|---|---:|---|
| `tests\Nomad.Tests\Stabilization01Tests.cs` | 15696 | 6 регресійних тестів: відсутність нерозв'язаних плейсхолдерів у `InfoCatalog`; коми в i18n `web/index.html`; статичні відповіді версії/моделі; швидкі відповіді без LLM і коректний фолбек складного запиту; рядок `[request]` без тексту повідомлення; `filesystem.mkdir` у чистій робочій області |

### Документація

| Дія | Файл |
|---|---|
| Створено | `docs\STABILIZATION-01.md` — головний звіт етапу (включно з інцидентом БД і таблицями сценаріїв) |
| Створено | `docs\WEB_BROWSER_TEST.md` — перевірка WEB у реальному браузері (Console/Network) |
| Створено | `docs\RESPONSE_ROUTING.md` — маршрутизація, швидкі відповіді, діагностика |
| Оновлено | `docs\REPORT.md`, `docs\TEST_RESULTS.md`, `docs\MODIFIED_FILES.md`, `docs\NOMAD_DEV_LOG.md`, `docs\ERRORS-DEV.md`, `docs\ERRORS.md`, `BACKLOG.md` |

### Генероване / службове (не вихідний код)

| Шлях | Що |
|---|---|
| `app\` | Portable-збірка перепублікована після циклу 1: **356 файлів, 122 694 948 байт** (було 356 файлів, 122 348 040 байт); `Nomad.Chat.dll` 1 823 232 байт, `nomad.exe` 162 304 байт |
| `src\*\bin`, `src\*\obj`, `tests\*\bin`, `tests\*\obj` | Результати збірки й тестів |
| `data\nomad.db` | Відновлено з `data\backups\nomad-pre-migration-v8-20261222-014839.db` (v8, 634 880 байт, SHA-256 `26db2c449b4f1eec07f8a8932ea008995900b7c5c25b3e5e46a54adeecdeb56a`); логічно ідентична PRE-копії; sidecar-файли огляду видалено |
| `data\backups\nomad-pre-migration-v8-20261222-014839.db`, `data\logs\nomad-20261222.log` | Залишено як доказ інциденту міграції під час первинного огляду (див. `docs\STABILIZATION-01.md` §9) |
| `config\nomad.local.json` | **Не змінювався** (SHA-256 `B2260484…`, ідентичний PRE-копії) |
| `.tmp-stab01\` | Залишено ~6,8 МБ доказів: `backup\` (розпакована PRE-копія), `tools\` (скрипти перевірок), `evidence\`, результати (`*-result.json`, логи збірки/тестів, `final-cases\`, `cli-cases\`) |
| Видалено | Тимчасові тестові копії: `.tmp-stab01\accept`, `real-llm`, `base`, `root`, `devbin*`, `verify *`, `perf`, `Кирилиця Тест 2`, `err-*`, `othercwd`, `eof-test`, `eof-cwd` (усі створені перевірками; вихідні файли проєкту не видалялися) |

---

## NOMAD BI 2.1 FIX (2026-12-24) — змінені файли

Облік відносно PRE-копії `G:\NOMAD AI CHAT\BACKUPS\NOMAD-BI-2.1-FIX-PRE-20261224-0857\`. Повний підсумок — `STATUS.md`.

### Змінені

| Файл | Призначення |
|---|---|
| `src\Nomad.Chat\ChatService.cs`, `ChatTexts.cs`, `Orchestrator.cs`, `InfoCatalog.cs` | детермінована базова маршрутизація greeting/identity uk/ru/en без LLM і пошуку; арифметика й час як базові інтенти; тексти відповідей; каталог без неправдивого `TESTED` |
| `src\Nomad.Chat\Embedding\EmbeddingService.cs` | сумісність/діагностика embedding-рушія |
| `src\Nomad.Ai\LlamaRuntime.cs`, `LocalAiService.cs`, `LocalEmbeddingProvider.cs` | відносний `runtimePath` від кореня, діагностика диска/причин відмови, запуск `--embedding` CPU-only |
| `src\Nomad.Cli\Program.cs` | Unicode-ввід: інтерактивно CP1251, перенаправлений stdin — UTF-8 без BOM; вивід UTF-8 |
| `config\nomad.local.json` | `runtimePath` → `..\NOMAD-DEV-RUNTIME\llama.cpp\b13368-cpu-x64` (відносно кореня) для `ai`/`embedding`; `D:\AI` не змінено |
| `tests\Nomad.Tests\MinimalChatTests.cs`, `Stabilization011Tests.cs`, `TranslationTests.cs` | оновлені очікування під нову маршрутизацію/статуси |

### Додано

| Файл | Розмір, байт | Призначення |
|---|---:|---|
| `src\Nomad.Chat\SafeArithmetic.cs` | 13 875 | безпечне обчислення простих виразів без `eval/exec` (ліміти довжини/складності, переповнення, ділення на нуль) |
| `tests\Nomad.Tests\Fix21Tests.cs` | 11 272 | 10 регресійних тестів FIX (маршрутизація, `/search`, арифметика, час, портативність, каталог) |
| `STATUS.md` | — | підсумок виконання ТЗ (вимога ТЗ) |

### Службове

| Шлях | Що |
|---|---|
| `app\` | Portable-збірка перепублікована після правок коду (24.12.2026 09:32–09:34) |
| `.tmp-fix\` | Ізольовані копії кореня/БД, скрипти перевірок і докази (`e2e-results.json`, `test-check.log`, `build-check.log`, `base-cli-result.txt`) |
| `docs\NOMAD_DEV_LOG.md`, `docs\TEST_RESULTS.md`, `docs\MODIFIED_FILES.md`, `BACKLOG.md` | оновлена документація |
| `data\nomad.db` | **Не змінювалася** (SHA-256 `d5e9efd4…` = PRE-копія) |

---

## STABILIZATION-01.1 (2026-12-24) — перевірка BL-69/70/71/72/73 і документація

**Код, тести, `web\`, `config\`, `data\`, `app\` у цій сесії не змінювалися** (реалізація BL-69/70/73 вже була в дереві; код не правився). Змінено/створено лише документацію та тимчасові докази.

| Файл | Зміна |
|---|---|
| `docs\STABILIZATION-01.1.md` | **NEW** — головний звіт етапу (BL-69…BL-73, конфіг/runtime/LLM, міграція, лаунчери, браузер, таблиця результатів, дії власника, докази) |
| `docs\REPORT.md`, `docs\TEST_RESULTS.md` | короткі розділи STABILIZATION-01.1 (додано в кінець) |
| `docs\MODIFIED_FILES.md` | цей розділ |
| `docs\NOMAD_DEV_LOG.md` | запис 2026-12-24 STABILIZATION-01.1 |
| `docs\ERRORS-DEV.md` | DEV-168 — спостереження/triage перевірочних скриптів (не дефекти продукту) |
| `docs\ERRORS.md` | запис про очікувані відмови/спостереження під час перевірки (немає неочікуваних помилок часу роботи) |
| `BACKLOG.md` | оновлення статусів BL-69/70/71/72/73 після STABILIZATION-01.1 |
| `STATUS.md` | додано підсумок STABILIZATION-01.1 (актуальний статус) |

### Службове (не є файлами продукту; під `.tmp-stab011\`)

| Шлях | Що |
|---|---|
| `.tmp-stab011\portable\NOMAD`, `migration\NOMAD`, `Перенесений корінь 01\NOMAD`, `noruntime\NOMAD` | ізольовані копії для перевірок (робочий корінь не запускався) |
| `.tmp-stab011\*.json` | докази: `e2e-portable.json`, `cli-stab011.json`, `llm-candidate2.json`, `migration-result.json`, `missing-runtime-result.json`, `missing-model-result.json`, `launchers-result.json`, `launchers2-result.json`, `resources-result.json`, `browser-result.json`, `browser-server-state.json` |
| `.tmp-stab011\tools\*.py`, `build.log`, `test.log` | скрипти перевірок і логи збірки/тестів |
| `G:\NOMAD AI CHAT\BACKUPS\STABILIZATION-01.1-PRE-20261224-1018\` | PRE-копія (586 файлів, 129 706 747 Б; архів 54 478 152 Б, SHA-256 `9407141c…`; включає `app/`) |

**Незмінні робочі файли:** `data\nomad.db` (v9, 716 800 Б, SHA-256 `d5e9efd4…`), `-wal` 0 Б, `-shm` 32 768 Б, `config\nomad.local.json` (`c7f4aaeb…`), `config\nomad.json` (`4ff31a70…`); `app\` — 355 файлів, ідентичні PRE.

## PORTABILITY-01 (2026-12-24) — автономне портативне розміщення

**Код, тести, `web\`, `app\`, схема БД цією сесією не змінювалися.** Змінено конфіг і додано runtime/моделі всередину кореня (попередня сесія), оновлено документацію (ця сесія).

| Файл / каталог | Зміна |
|---|---|
| `config\nomad.local.json` | `ai.modelsDirectories: ["models"]`; `ai.runtimePath` і `embedding.runtimePath`: `engines\llama.cpp\b13368-cpu-x64`; `embedding.modelPath`: `models\embeddinggemma-2-UD-Q4_K_XL.gguf`; `authToken` збережено. Було (`c7f4aaeb…`): `D:\AI`, `..\NOMAD-DEV-RUNTIME\llama.cpp\b13368-cpu-x64`, `D:\AI\EmbeddingGemma 2\…`. Стало: `fbfeb2b7…` |
| `engines\llama.cpp\b13368-cpu-x64\` | **NEW** — копія runtime llama.cpp (52 файли, 71 961 885 Б; `llama-server.exe` → `1.2.0-dev (build 13368, commit 7b923e60a)`); джерело `..\NOMAD-DEV-RUNTIME\llama.cpp\b13368-cpu-x64` не змінювалося |
| `models\Qwen3.5-0.8B-Q4_K_M.gguf` | **NEW** — копія (532 517 120 Б, SHA-256 `bd258782…` = джерело `D:\AI\…`) |
| `models\embeddinggemma-2-UD-Q4_K_XL.gguf` | **NEW** — копія (175 673 856 Б, SHA-256 `ea905fd0…` = джерело `D:\AI\EmbeddingGemma 2\…`) |
| `docs\PORTABILITY-01.md` | **NEW** — головний звіт етапу (зміни, перевірки 1–3, спостереження, залишкові залежності, докази) |
| `STATUS.md` | додано блок PORTABILITY-01 (актуальний статус), оновлено шапку |
| `BACKLOG.md` | розділ PORTABILITY-01: BL-74/BL-71 закрито, BL-77/BL-78 — нові залишкові пункти |
| `docs\NOMAD_DEV_LOG.md` | запис 2026-12-24 PORTABILITY-01 |
| `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md` | ці розділи |

### Службове (не є файлами продукту)

| Шлях | Що |
|---|---|
| `C:\PORTABILITY-01\Перенесений корінь 01\NOMAD` | перенесена копія для перевірок (645 файлів, 910 013 704 Б; поза робочим коренем, шлях із пробілами й кирилицею; БД-копія містить результати перевірок — індекс, тестові розмови) |
| `.tmp-port01\portability-verify-web.json`, `portability-verify-llm.json` | докази перевірок 1–3 (20/20 і 20/20 PASS) |
| `.tmp-port01\portability-verify-result.json` | перший спільний прогін (14/24 — triage у звіті), `verify_portability.py`, `root-start-status.txt`, `test.log` |
| `.tmp-port01\pre-backup.json`, `portable-copy-result.json`, `config-change.json`, `relocated-copy-result.json` | докази попередньої сесії (PRE-копія, копіювання runtime/моделей, зміна конфіга, перенесена копія) |
| `C:\BACKUPS\PORTABILITY-01-PRE-20261224-1108\` | PRE-копія (236 файлів, 8 508 661 Б; архів 1 980 497 Б, SHA-256 `4be64dc6…`) |

**Незмінні робочі файли після PORTABILITY-01:** `config\nomad.local.json` (`fbfeb2b7…`), `config\nomad.json`, `data\nomad.db` (v9; контент ідентичний PRE-копії; після штатного smoke-запуску додано runtime-журнал: `system_events` 53→54, `tool_execution_log` 78→110; 729 088 Б, `9672fadf…`), `-wal` 0 Б, `app\` (355 файлів, без змін), `src\`, `tests\`, `web\`. Вихідні `C:\AI MODEL\` не видалялися й не змінювалися.

## RESOURCE-01 (2026-12-24) — адаптивне керування ресурсами (BL-77)

**PRE-копія:** `C:/BACKUPS/RESOURCE-01-PRE-20261224-125113/` (17 файлів, `backup-meta.json`; архів `RESOURCE-01-PRE-20261224-125113.zip` 242 452 Б, SHA-256 `c2283d6d0a4586cd…`).

### Код і тести

| Файл | Зміна |
|---|---|
| `src\Nomad.Chat\Resources\AdaptiveResourceManager.cs` | **NEW** — рішення `DecideForLlm` / `DecideForEmbedding` (PARALLEL / SEQUENTIAL / REFUSED / DIRECT, коди причин, пояснення), `PrepareForEmbedding`, `PrepareForLlmAsync` (звільнення embedding → повторна перевірка RAM до 4 с → дозвіл/відмова), `ReleaseEmbeddingAfterRefusal`, `RecordRequestResult`, `RefusalExplanation`; журналювання в `INomadLog` (`resources`) і `system_events` (`resources`/`request`, source `adaptive`) |
| `src\Nomad.Ai\AdaptiveContracts.cs` | **NEW** — `ModelMemoryPlan`, `IAdaptiveLlmControl`, `IAdaptiveEmbeddingControl`, `IResourceReleasableModel`, `AdaptiveMemoryEstimate` |
| `src\Nomad.Core\Resources\ResourcePolicy.cs` | `ResourceSimulation` (явно / `NOMAD_RESOURCE_SIM_TOTAL_MB`, `NOMAD_RESOURCE_SIM_AVAIL_MB`), слід моделей `SetModelFootprint`/`ClearModelFootprint`/`ModelsFootprintMb`, `ResourceSnapshot.RamSimulated`/`ModelsFootprintGb`; в імітації доступна RAM = задана − слід активних моделей |
| `src\Nomad.Ai\LocalAiService.cs` | `IAdaptiveLlmControl`: `GetMemoryPlan`, `ReleaseForResources`, `RecordResourceRefusal`; реєстрація/зняття сліду `llm` |
| `src\Nomad.Ai\LocalEmbeddingProvider.cs` | `IResourceReleasableModel`: `ReleaseForResources` (коректне завершення власного процесу, скидання «зупинено користувачем»), слід `embedding` |
| `src\Nomad.Chat\Embedding\EmbeddingService.cs` | `IAdaptiveEmbeddingControl`: `GetMemoryPlan`, `ReleaseForResources` (зупинка фонової індексації + звільнення провайдера) |
| `src\Nomad.Chat\ChatService.cs` | `RequestId` у діагностиці; `AdaptiveResources`; `LlmProviderOverride` (internal); `TryLlmReplyAsync` — запит до LLM формується до адаптивної підготовки, далі `PrepareForLlmAsync`; відмова → базова відповідь + `LlmNotice` + `ReleaseEmbeddingAfterRefusal`; `RecordRequestResult` |
| `src\Nomad.Chat\Orchestrator.cs` | `Adaptive`; `PrepareForEmbedding()` перед кроком 4 (KB-пошук) |
| `src\Nomad.Api\NomadApplication.cs` | створення `AdaptiveResourceManager`, підключення до `ChatService`; `Create(root, applyCpuLimit, resourceSimulation)`; подія старту `resources/adaptive` (phase `startup`) |
| `tests\Nomad.Tests\ResourceAdaptiveTests.cs` | **NEW** — 8 тестів: рішення, імітація+слід моделей, TEST-01 PARALLEL, TEST-02 SEQUENTIAL, контрольована відмова, відмова з активним embedding, TEST-03 портативність |
| `app\` | перепубліковано (356 файлів, 122 787 928 Б): `nomad.exe` `470780e8…`, `Nomad.Chat.dll` `e725e24c…`, `Nomad.Ai.dll` `12363b69…`, `Nomad.Core.dll` `e8a4c0a5…`, `Nomad.Api.dll` `1921dcb8…` |

### Документація

| Файл | Зміна |
|---|---|
| `docs\RESOURCE-01.md` | **NEW** — головний звіт етапу (мета, політика розробки, зміни, перевірки 5.1–5.4, виправлення, залишки) |
| `STATUS.md` | додано блок RESOURCE-01 (актуальний статус), оновлено шапку |
| `BACKLOG.md` | розділ RESOURCE-01: BL-77 закрито, BL-78 оновлено (дві тестові копії), BL-72 — наступний етап |
| `docs\NOMAD_DEV_LOG.md` | запис 2026-12-24 RESOURCE-01 |
| `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md` | ці розділи |

### Службове (не є файлами продукту)

| Шлях | Що |
|---|---|
| `C:/BACKUPS/RESOURCE-01-PRE-20261224-125113/` (+ `.zip`) | PRE-копія (17 файлів; архів 242 452 Б, `c2283d6d0a4586cd…`) |
| `C:/RESOURCE-01/Перенесений корінь 01\NOMAD` | перенесена копія для приймання (≈907 МБ; `app\` 356 файлів = `C:/NOMAD/app`; конфіг без змін `fbfeb2b7…`; БД-копія містить результати перевірок — 22 документи, індекс, 113 подій) |
| `.tmp-res01\verify_resource01.py` | скрипт E2E-перевірки (сценарії `parallel`, `sequential`, `refusal`, `real`) |
| `.tmp-res01\res01-parallel.json`, `res01-sequential.json`, `res01-refusal.json`, `res01-real.json` | докази: 17/17, 22/22, 12/12, 12/12 PASS |
| `C:/Users/bombu/.dotnet/` | .NET SDK 10.0.405 (інструмент розробки, не входить до поставки) |

**Незмінні робочі файли після RESOURCE-01:** `config\nomad.local.json` (`fbfeb2b7…`), `config\nomad.json` (`4ff31a70…`), `data\nomad.db` (v9, 729 088 Б, `9672fadf…`, 54 події), `web\`, схема БД v9, вихідні `C:/AI MODEL\`.

## ADVANCED-01F (2026-12-25) — FILESYSTEM & ARCHIVES ENGINE (BL-72)

**Облік:** зміни відносно PRE-копії `D:/NOMAD AI CHAT\BACKUPS\ADVANCED-01F-PRE-20261225-1035\` (`NOMAD_ADVANCED-01F-PRE-20261225-1035.zip`, 708 945 975 Б, SHA-256 `08fbf47aebdec691960d37786f746a54091a88b7be21099e3605628128b8c343`; 291 файл, 788 728 990 Б; виключення `.git`, `.tmp-*`, `app`, `bin`, `obj`, `node_modules`, `data/logs/*`). За посимвольним порівнянням вмісту архіву з робочим деревом: **змінено 3 файли, створено 2 файли коду/тестів**; решта 288 файлів архіву — ідентичні. Повний звіт — `docs\ADVANCED-01F.md`.

### Змінені файли

| Файл | Що змінено |
|---|---|
| `src\Nomad.Chat\Orchestrator.cs` | Інтент `fs_recent` («файли за тиждень/неделю/for the week», uk/ru/en): `FsFileWordRegex`, `FsPeriodRegex`, `FsRecentPathRegex`, `IsRecentFilesIntent`, `NormalizeFsArg` → `filesystem.search` з `modifiedAfter` = −7 днів (і `extension=pdf` за наявності «PDF»); `!recent` вимикає гілки «покажи файли»/«знайди PDF». У гілці `FsZipIntentRegex` слова-маркери «архів/архив/archive/zip/архів./zip-архів» у позиції призначення → відсутній аргумент → `fs_clarify` (уточнення), а не вигадана назва архіву |
| `src\Nomad.Chat\TaskPlannerService.cs` | `StepDraft.ToolId`/`Parameters` → `TaskPlanStepInput.ToolId/Parameters` (`task_plan_steps.tool_id/tool_parameters`); `BuildDeterministicDraft`: шаблон «files» для цілей `zip|архів|архив|archive|compress` — 6 кроків: `filesystem.tree` {path:"."} A → `filesystem.search` {path:".",recursive:true} A → `filesystem.list` {path:"."} A → `archive.create` B → `archive.test` A → `filesystem.write_text` B (залежності послідовні; кроки виконуються лише вручну) |
| `src\Nomad.Chat\Tools\ArchiveEngine.cs` | Виправлено дефект `CreateAsync` для TAR/TAR.GZ: `GZipStream(leaveOpen: true)` + `TarWriter(..., leaveOpen: true)`; gzip закривається окремо (`FlushAsync` → `DisposeAsync`), потім `outFs.FlushAsync` (раніше `outFs` закривався до `FlushAsync` → `ObjectDisposedException` для чистого TAR) |

### Створені файли

| Файл | Призначення |
|---|---|
| `tests\Nomad.Tests\Advanced01FArchiveTests.cs` | **NEW** (717 рядків, 10 `[Fact]`) — `archive.capabilities`; 7z/RAR `PROVIDER_UNAVAILABLE` (info/list/test/extract/create нічого не створюють); ZIP повний цикл (dry-run, рівень B, конфлікт, list/info/test, `extract_selected`, `overwrite`, Unicode); TAR/TAR.GZ/GZIP roundtrip, GZIP відхиляє папку; пошкодження/невідомий формат (`ArchiveInvalid`/`UnsupportedFormat`/`ArchiveCorrupted`/`PartialChanges`); вкладений архів не розпаковується автоматично; небезпечні записи (Zip Slip, абсолютні/дискові шляхи, ADS, symlink) → `ArchiveUnsafe` до запису; шифрований ZIP → `ArchiveEncrypted`, пароль не зберігається (`***`); ліміти кількості записів і коефіцієнта стиснення; безпека ФС (traversal, workspace escape, UNC/`\\?\`/`\\.\`/`C:rel`, ADS, зарезервовані імена/пристрої, junction, symlink) |
| `tests\Nomad.Tests\Advanced01FIntegrationTests.cs` | **NEW** (531 рядок, 5 `[Fact]`) — Orchestrator NL uk/ru/en (читальні інтенти через брокер; «за тиждень» із вікном 7 днів; mkdir/copy/rename → `tool_approval_required`, «Так»/«Ні» → approved/rejected; уточнення для неповних запитів → `clarify`/`missing_information`; zip/unzip/trash/restore через чат); Task Planner (6 кроків із точними Tool ID, рівні A/B, відсутність автовиконання, `NOMAD_PLAN_DEPENDENCY_NOT_COMPLETED`, ручний прогін кроків 1–3, `UpdateStep` параметрів → `ExecuteStep("4")` → `WaitingApproval` → approve → ZIP); CLI+API наскрізно (`/tools run archive.list|archive.create|filesystem.mkdir|filesystem.search`, `/tools pending|approve|reject|info|history`, `POST /api/tools/{id}/execute`, `/api/tool-requests/*`, `/api/tools/history?tool=archive.create`) |
| `docs\ADVANCED-01F.md` | **NEW** — головний звіт етапу (аналіз наявного, зміни, перевірки, дефекти, BACKLOG, підсумковий звіт ТЗ §25) |

### Документація (оновлено)

| Файл | Зміна |
|---|---|
| `STATUS.md` | блок ADVANCED-01F (актуальний статус), оновлено шапку (корінь, ТЗ, дата) |
| `BACKLOG.md` | розділ ADVANCED-01F: BL-72 закрито, BL-78 оновлено (3 копії), BL-68 частково, нові BL-79…BL-81 |
| `docs\TEST_RESULTS.md` | розділ ADVANCED-01F (збірка 0/0, 252/252, нові тести 15, портативність 25/25, triage) |
| `docs\NOMAD_DEV_LOG.md` | запис 2026-12-25 ADVANCED-01F |
| `docs\MODIFIED_FILES.md` | цей розділ |

### Постачання

| Шлях | Що |
|---|---|
| `app\` | перепубліковано `dotnet publish src\Nomad.Cli -c Release -r win-x64 --self-contained true -o app` — 356 файлів, 122 796 804 Б; `app\Nomad.Chat.dll` SHA-256 `255825a9b33cb6e08f7da25427d8e015bdc3a80ac9df5a1b688975f2d24c7294` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` = тестова збірка |

### Службове (не є файлами продукту)

| Шлях | Що |
|---|---|
| `D:/NOMAD AI CHAT\BACKUPS\ADVANCED-01F-PRE-20261225-1035\` (+ `NOMAD_ADVANCED-01F-PRE-20261225-1035.zip`) | PRE-копія (291 файл, 788 728 990 Б; архів 708 945 975 Б, `08fbf47a…`) |
| `D:/ADVANCED-01F-PORT/Перенесений корінь 01F\NOMAD-01F` | перенесена копія для перевірки портативності (658 файлів, 911 800 043 Б; БД-копія й журнали містять результати перевірок) — BL-78 |
| `.tmp-01f\pre-backup.json`, `backup_pre.py` | доказ PRE-копії |
| `.tmp-01f\new-tests-1.log`, `new-tests-2.log`, `new-tests-3.log`, `full-tests-1.log` | логи прогонів (15 нових; 252/252 — 4 хв 49 с) |
| `.tmp-01f\portability_01f.py`, `portability-01f.json` | скрипт і доказ портативності (25/25 PASS) |

**Незмінні робочі файли після ADVANCED-01F:** `data\nomad.db` (v9, 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f`, mtime 2026-12-24 12:16), `config\nomad.local.json` (`fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f`), `config\nomad.json` (`4ff31a7080401f002b39752a…`), `web\`, `src\Nomad.Api\*`, `src\Nomad.Cli\*`, `src\Nomad.Core\*`, `src\Nomad.Ai\*`, схема БД v9, попередні копії в `BACKUPS\`. У робочому корені `workspace\` не створювався.

---

# NOMAD ВІ 2.1 — ADVANCED-01G.1: WEB SEARCH & BROWSER FOUNDATION (каркас)

**Дата:** 2026-12-25 (UTC+02:00)
**ТЗ:** `ADVANCED-01G.1_WEB_SEARCH_BROWSER_FOUNDATION.txt`
**Звіт:** `docs\ADVANCED-01G.1.md`
**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE; реальний вебпошук і браузер не реалізовано (лише каркас)

## Створені файли

| Файл | Рядків | Призначення |
|---|---|---|
| `src\Nomad.Chat\Web\WebContracts.cs` | 233 | 14 кодів `WEB_*`, `WebProviders`, `WebModuleStates`, `WebWarnings`, `WebException`; контракти `WebSearchRequest/Hit/Result`, `WebFetchResult/Options`, `WebSafetyPolicy`, `WebModuleStatus`; інтерфейси `IWebDnsResolver`, `IWebSearchProvider`, `IWebPageFetcher`, `IWebTransport` (+ `WebTransportRequest/Response`) |
| `src\Nomad.Chat\Web\WebModule.cs` | 320 | `GetStatus()`, `SearchAsync(query, limit, ct)`, `FetchAsync(url, ct)`; валідація, тайм-аут/скасування, примусове маркування mock, журналювання `search_*`/`fetch_*` у лог і `system_events` без тексту запиту й токенів |
| `src\Nomad.Chat\Web\WebUrlGuard.cs` | 216 | `ParseAndCheckStatic`, `ValidateAsync`, `IsBlockedAddress`, `BlockedAddressRanges` (20): лише http/https; localhost/приватні/loopback/link-local/CGNAT/мультикаст/резерв; альтернативні записи IP; перевірка всіх адрес після DNS |
| `src\Nomad.Chat\Web\WebTransport.cs` | 144 | `WebTextExtractor.Extract` (без `<script>/<style>/коментарів`); `GuardedWebFetcher` — політика на межі майбутнього транспорту: перевірка перед кожним перенаправленням, відносний `Location`, ліміт перенаправлень, `maxResponseBytes`, `WEB_TRANSPORT_NOT_IMPLEMENTED` без транспорту |
| `src\Nomad.Chat\Web\WebProviders.cs` | 152 | `MockWebSearchProvider` (10 `[MOCK]` на `.invalid`, `source="mock"`), `MockWebPageFetcher` (`[MOCK]`, 200, `RealFetch=false`), `MockWebDnsResolver` (`203.0.113.10`), `SystemWebDnsResolver` (для майбутнього транспорту) |
| `src\Nomad.Chat\Tools\WebTools.cs` | 229 | `WebStatusTool`, `WebSearchTool`, `WebFetchTool` (категорія `Web`, рівень A, permission `None`; `web.search` — `query` + опційний `limit` 1–50; `web.fetch` — `url`) |
| `tests\Nomad.Tests\WebTests.cs` | 1644 | 34 `[Fact]` + 8 `[Theory]` (79 `InlineData`) = 113 випадків: коди/мапінг, конфіг, статус, пошук/читання (mock-маркування, ліміти, тайм-аут, скасування, null), URL-безпека, DNS-межа, `GuardedWebFetcher`, брокер, політика `web.network`, журналювання, API/CLI, BL-80 |
| `docs\ADVANCED-01G.1.md` | — | **NEW** — повний звіт 01G.1 |

## Змінені файли

| Файл | Зміна |
|---|---|
| `src\Nomad.Core\Configuration\NomadConfig.cs` | `WebConfig` (9 параметрів) + `NomadConfig.Web`; `Normalize`: `config.Web ??= new WebConfig()`; `ValidateWeb` (provider `mock`/`http`/`none`, межі 1–50, 10–2000, 1–60, 65536–16777216, 0–10, 100–200000, userAgent непорожній однорядковий ≤200) |
| `src\Nomad.Chat\Tools\ToolContracts.cs` | `ToolCategories.Web`, `ToolCapabilities.WebStatus/WebSearch/WebFetch/WebNetwork`, `ToolExecutionContext.Web`; `ToolErrorCodes.ToNomadCode` — мапінг 14 `WEB_*` → `NOMAD_TOOL_*` |
| `src\Nomad.Chat\Tools\ToolPermissionPolicy.cs` | Категорія `Web` із можливістю `web.network*` → DENY (`separate_permission_required`) при `allowNetwork=false` |
| `src\Nomad.Chat\Tools\ToolBrokerService.cs` | Властивість `Web = new WebModule(...)`; реєстрація `WebStatusTool`, `WebSearchTool`, `WebFetchTool` (разом 35 інструментів) |
| `src\Nomad.Chat\TaskPlannerService.cs` | **BL-80:** `OnToolExecutionCompleted` (синхронізація `WAITING`-кроку після зовнішнього рішення брокера; `step_tool_completed_externally`); `ApplyToolResultToStep` — успіх після підтвердження зберігає `APPROVED`, `Cancelled` → `CANCELLED` |
| `src\Nomad.Api\NomadApplication.cs` | Підписка `toolBroker.ExecutionCompleted` → `taskPlanner.OnToolExecutionCompleted` (безпечно до винятків) |
| `config\nomad.json` | Додано секцію `web` з типовими значеннями; 2994 Б, SHA-256 `4ebeb59faeb0363802b1bee0aed3c24e55c9a6884d289cd03b33bcf21cddccc5` (PRE: 2721 Б, `4ff31a70…`) |
| `STATUS.md` | Блок ADVANCED-01G.1 (актуальний статус), шапка |
| `BACKLOG.md` | Розділ ADVANCED-01G.1: BL-80 закрито; BL-79/BL-81 відкладено; BL-67/BL-78 без змін; нові BL-82, BL-83 |
| `docs\TEST_RESULTS.md` | Розділ ADVANCED-01G.1 |
| `docs\NOMAD_DEV_LOG.md` | Запис 2026-12-25 ADVANCED-01G.1 |
| `docs\MODIFIED_FILES.md` | Цей розділ |

## Постачання

| Шлях | Що |
|---|---|
| `app\` | перепубліковано `dotnet publish src\Nomad.Cli -c Release -r win-x64 --self-contained true -o app` — 356 файлів, 122 891 764 Б; `app\Nomad.Chat.dll` SHA-256 `25aa870629d8ee7ad5444fbc9234101d6748e0b0a68d618aaee7700909a16cf2` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` |

## Службове (не є файлами продукту)

| Шлях | Що |
|---|---|
| `D:/NOMAD AI CHAT\BACKUPS\ADVANCED-01G.1-PRE-20261225-1118\` (+ `NOMAD_ADVANCED-01G.1-PRE-20261225-1118.zip`) | PRE-копія (18 файлів, 933 297 Б; архів 367 320 Б, SHA-256 `341cfc863c72c3f7c4ec79decdf23beaf288c04cba7da5c8524c7aa33549216f`) |
| `.tmp-01g1\pre-backup.json`, `backup_pre.py` | доказ PRE-копії |
| `.tmp-01g1\existing-tests-1.log`, `existing-tests-2.log` | наявні цільові тести до нових (31/31) |
| `.tmp-01g1\targeted-1.log` | цільовий прогін 1 (136/144; 8 падінь — triage у звіті §7) |
| `.tmp-01g1\web-2.log`, `targeted-3.log`, `full-1.log` | `WebTests` 113/113; цільовий 144/144 (53 с); повна регресія 365/365 (3 хв 32 с) |

**Незмінні робочі файли після ADVANCED-01G.1:** `data\nomad.db` (v9, 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f`, mtime 2026-12-24 12:16), `config\nomad.local.json` (`fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f`), `web\`, схема БД v9, `workspace\` (відсутній), попередні копії в `BACKUPS\`. `config\nomad.json` змінено лише додаванням секції `web` (`4ebeb59f…`).

---

# ADVANCED-01G.2 — REAL HTTP TRANSPORT + DNS PINNING (BL-83)

**Дата:** 2026-12-25 (UTC+02:00)
**ТЗ:** `ADVANCED-01G.2_HTTP_TRANSPORT_UA.txt`
**Звіт:** `docs\ADVANCED-01G.2.md`
**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE; реальний HTTP-транспорт реалізовано; реальний пошук і браузер не реалізовано (BL-82 відкрито частково)

## Створені файли

| Файл | Рядків | Призначення |
|---|---|---|
| `src\Nomad.Chat\Web\WebHttpTransport.cs` | 252 | `BclHttpWebTransport : IWebTransport` — реальний HTTP-транспорт на .NET BCL: лише GET; http/https; порти 80/443; `SocketsHttpHandler` без автоматичних redirects, cookies, облікових даних і proxy; `ConnectCallback` → TCP лише до pinned IP + перевірка `RemoteEndPoint`; hostname URL для `Host`/TLS/SNI/сертифіката; whitelist заголовків (лише `User-Agent`); `ResponseHeadersRead` + потоковий ліміт `MaxResponseBytes` на фактичних (декомпресованих) байтах; `Truncated`; `CancellationToken`; штатна TLS-перевірка; лише текстові HTML/plain text; контрольовані HTTP-помилки |
| `tests\Nomad.Tests\WebHttpTransportTests.cs` | 1196 | 33 випадки (21 `[Fact]` + 1 `[Theory]`/12 `InlineData`): транспорт/ліміти (pinned IP, порти, GET, потоковий ліміт, gzip-бомба, redirects, `Content-Type`, заголовки, TLS, скасування, порядок pinned IP, декодер кодувань); pinning/rebinding/redirect/дозволи (`GuardedWebFetcher`, `WebUrlGuard` 80/443, `allowNetwork`, брокер, `web.status`); інтеграція `web.fetch`/статусу (локальний loopback-сервер, журнал без query/тексту, HTTP-помилки, oversize, тайм-аут, скасування); недовірливий вміст сторінки |
| `docs\ADVANCED-01G.2.md` | — | **NEW** — повний звіт 01G.2 |

## Змінені файли

| Файл | Зміна |
|---|---|
| `src\Nomad.Chat\Web\WebContracts.cs` | `WebTransportRequest.ResolvedAddresses` (перевірений набір IP); `WebTransportStates` (`AVAILABLE`/`DISABLED`/`BLOCKED_BY_POLICY`/`NOT_CONFIGURED`/`NOT_SELECTED`); `WebErrorCodes`: +`WEB_PORT_NOT_ALLOWED`, `WEB_CONTENT_TYPE_NOT_ALLOWED`, `WEB_NETWORK_NOT_ALLOWED` (17 кодів); `WebModuleStatus`: +`TransportAvailable`, `NetworkAllowed`; `WebWarnings`: +`real_transport_not_selected`, `transport_not_configured`, `network_not_allowed` |
| `src\Nomad.Chat\Web\WebUrlGuard.cs` | `WebUrlValidationResult(Url, Addresses)`; порти лише HTTP:80/HTTPS:443 (`WEB_PORT_NOT_ALLOWED`); `ValidateAndResolveAsync` повертає перевірений набір IP; `ValidateAsync` — сумісна обгортка |
| `src\Nomad.Chat\Web\WebTransport.cs` | `GuardedWebFetcher` передає `ResolvedAddresses` у транспорт; `WebContentDecoder` (BOM, `Content-Type` charset, `<meta charset>`, CodePages, UTF-8 fallback); обробка TLS/мережевих помилок |
| `src\Nomad.Chat\Web\WebModule.cs` | `provider=http` → `BclHttpWebTransport` + `SystemWebDnsResolver` + `GuardedWebFetcher`; `allowNetwork=false` → `WEB_NETWORK_NOT_ALLOWED` (захист у глибину); чесний `GetStatus` (`transportStatus`, `transportAvailable`, `networkAllowed`, `fetchProviderAvailable`, `realSearchAvailable=false`); `web.search` при `provider=http` → `WEB_PROVIDER_UNAVAILABLE` |
| `src\Nomad.Chat\Tools\WebTools.cs` | `web.status`: нові поля/повідомлення; оновлені описи `web.status`/`web.search`/`web.fetch` |
| `src\Nomad.Chat\Tools\ToolPermissionPolicy.cs` | `web.fetch` при `provider=http` і `allowNetwork=false` → DENY (`separate_permission_required`) попри рівень A |
| `src\Nomad.Chat\Tools\ToolContracts.cs` | `ToolErrorCodes.ToNomadCode`: `WEB_PORT_NOT_ALLOWED` → `ToolPathNotAllowed`, `WEB_CONTENT_TYPE_NOT_ALLOWED` → `ToolExecutionFailed`, `WEB_NETWORK_NOT_ALLOWED` → `ToolPermissionDenied` |
| `src\Nomad.Core\Configuration\NomadConfig.cs` | Нормалізація `web.provider`/`web.userAgent`; `allowNetwork=true` дозволено лише за `web.provider=http` |
| `tests\Nomad.Tests\WebTests.cs` | Оновлено 6 тестів під нову семантику: 17 кодів `WEB_*` і мапінг 3 нових; статус mock → `NOT_SELECTED`; `WEB_NETWORK_NOT_ALLOWED` замість `WEB_TRANSPORT_NOT_IMPLEMENTED`; порти 8080/8443/443 → `WEB_PORT_NOT_ALLOWED`; поля `transportAvailable`/`networkAllowed` в API/CLI; тест `WebModule_Status_AndBehavior_Disabled_None_AndHttpTransport` (перейменовано/розширено: `BLOCKED_BY_POLICY`, `WEB_NETWORK_NOT_ALLOWED`, `AVAILABLE` + `RealFetch`, `DISABLED`); 113 випадків збережено |
| `STATUS.md` | Блок ADVANCED-01G.2 (актуальний статус), шапка |
| `BACKLOG.md` | Розділ ADVANCED-01G.2: BL-83 закрито; BL-82 відкрито частково; BL-79/BL-81/BL-67/BL-78 без змін; міні-завдання — без змін коду |
| `docs\TEST_RESULTS.md` | Розділ ADVANCED-01G.2 |
| `docs\NOMAD_DEV_LOG.md` | Запис 2026-12-25 ADVANCED-01G.2 |
| `docs\MODIFIED_FILES.md` | Цей розділ |

## Постачання

| Шлях | Що |
|---|---|
| `app\` | перепубліковано `dotnet publish src\Nomad.Cli -c Release -r win-x64 --self-contained true -o app` (12:15) — 356 файлів, 122 919 260 Б; `app\Nomad.Chat.dll` SHA-256 `f7ab1add062a9ac5979edef78327eea92d5259bdfe3cf4d1622428ebb639f31b` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` |

## Службове (не є файлами продукту)

| Шлях | Що |
|---|---|
| `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01G.2-PRE-20261225-1203\` (+ `NOMAD_ADVANCED-01G.2-PRE-20261225-1203.zip`) | PRE-копія (20 файлів, 749 683 Б; архів 342 737 Б, SHA-256 `da8ad46a04039d9f48b5ccad3acf559f456752b90a0b8cbfe952f3dd1bff911d`) |
| `.tmp-01g2\pre-backup.json`, `backup_pre.py` | доказ PRE-копії |
| `.tmp-01g2\test_transport.log` | перший прогін `WebHttpTransportTests` (31/33; 2 падіння в тестових очікуваннях — виправлено) |
| `.tmp-01g2\t1_transport_limits.log`, `t2_pinning_redirect_permissions.log`, `t3_fetch_status_integration.log` | цільові прогони 10/10, 25/25, 10/10 |
| `.tmp-01g2\test_web_targeted.log`, `test_full.log` | `WebTests`-цільовий 164/164; повна регресія 398/398 (3 хв 26 с) |
| `.tmp-01g2\live_smoke.log`, `verify_live_smoke.log` | live smoke `https://example.com/` — `SMOKE_OK` (12:17:53, 13:16:57) |
| `.tmp-01g2\verify_t1_transport_limits.log`, `verify_t2_pinning_redirect_permissions.log`, `verify_t3_fetch_status_integration.log` | повторна перевірка: 10/10, 19/19, 7/7 |
| `.tmp-01g2\verify_full_regression.log`, `verify_full_regression_retry.log` | повторна повна регресія 398/398 двічі (5 хв 59 с, 5 хв 47 с — уповільнення середовища) |
| `.tmp-01g2\live-smoke\` | одноразовий консольний проєкт live smoke (поза тестовим набором) |
| `.tmp-01g2\dotnet\` | тимчасово завантажений SDK 10.0.405 для повторної перевірки (у поточному середовищі `NOMAD-DEV-RUNTIME` відсутній); не є постачанням |

**Незмінні робочі файли після ADVANCED-01G.2:** `data\nomad.db` (v9, 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f`), `config\nomad.local.json` (`fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f`), `config\nomad.json` (`4ebeb59faeb0363802b1bee0aed3c24e55c9a6884d289cd03b33bcf21cddccc5`), `src\Nomad.Chat\Web\WebProviders.cs`, схема БД v9, `workspace\` (відсутній), попередні копії в `BACKUPS\`.

---

# ADVANCED-01G.3 — REAL WEB SEARCH PROVIDER (Brave Search API)

**Дата:** 2026-12-25 (UTC+02:00)
**ТЗ:** `ADVANCED-01G.3_TZ.txt`
**Звіт:** `docs\ADVANCED-01G.3.md`
**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником); живий smoke реального пошуку — NOT VERIFIED (немає ключа/дозволу)

## Змінені та створені файли продукту

| Файл | Рядків | Що змінено |
|---|---|---|
| `src\Nomad.Chat\Web\WebSearchProvider.cs` | 231 | **NEW** — `BraveWebSearchProvider : IWebSearchProvider` (Brave Search API, фіксований endpoint, ключ із `NOMAD_SEARCH_API_KEY`, `WebUrlGuard` + `IWebTransport` із pinning, `AllowJsonResponse`, нормалізація `title/url/snippet/position/source`, контрольовані помилки, 1 запит на пошук) |
| `src\Nomad.Chat\Web\WebContracts.cs` | 318 | `WebSearchProviderIds`, `WebSearchApi`, +5 кодів `WEB_PROVIDER_*` (22), `WebSearchHit.Position`, `WebModuleStatus.SearchProviderName`/`SearchApiKeyConfigured`, `WebTransportRequest.AllowJsonResponse`, `WebWarnings.SearchApiKeyMissing` |
| `src\Nomad.Chat\Web\WebHttpTransport.cs` | 273 | JSON і заголовки `Accept`/`X-Subscription-Token` лише для `api.search.brave.com` + `AllowJsonResponse=true` (HTTPS у production); для `web.fetch` без змін |
| `src\Nomad.Chat\Web\WebModule.cs` | 402 | `provider=http` → `BraveWebSearchProvider` (необов'язковий `searchApiKeyProvider`); `SearchAsync` — `WEB_NETWORK_NOT_ALLOWED`/`WEB_PROVIDER_KEY_MISSING` до DNS/мережі, `search_blocked`; `GetStatus` — `realSearchAvailable`/`searchProviderAvailable`/`searchApiKeyConfigured`/`searchProviderName`, warning `search_api_key_missing` |
| `src\Nomad.Chat\Web\WebProviders.cs` | 154 | Mock-результати з `Position` 1..n; оновлені mock-тексти |
| `src\Nomad.Chat\Tools\WebTools.cs` | 249 | `web.status`: `searchProviderName`, `searchApiKeyConfigured`, повідомлення; `web.search`: `position` у результатах, описи/повідомлення; `web.fetch`: mock-повідомлення |
| `src\Nomad.Chat\Tools\ToolPermissionPolicy.cs` | 142 | `web.search` при `provider=http` і `allowNetwork=false` → DENY (`separate_permission_required`) |
| `src\Nomad.Chat\Tools\ToolContracts.cs` | 928 | Мапінг 5 нових `WEB_PROVIDER_*` → `NOMAD_TOOL_*`; описи Web |
| `tests\Nomad.Tests\WebSearchProviderTests.cs` | 678 | **NEW** — 27 випадків (10 `[Fact]` + 4 `[Theory]`/18 `InlineData`) |
| `tests\Nomad.Tests\WebTests.cs` | 1722 | 113 випадків збережено; 22 коди й мапінг 5 нових; статус/пошук `provider=http`; детермінований `searchKey` у helper |
| `tests\Nomad.Tests\WebHttpTransportTests.cs` | 1280 | +1 тест (34) — заголовки/JSON лише для фіксованого хоста; оновлені очікування `provider=http`; детермінований `searchKey` |
| `STATUS.md` | — | Блок ADVANCED-01G.3 (актуальний статус), шапка |
| `BACKLOG.md` | — | Розділ ADVANCED-01G.3: BL-82 відкрито частково (пошук реалізовано; браузер/JS/CAPTCHA — ні); BL-79/BL-81/BL-67/BL-78 без змін |
| `docs\ADVANCED-01G.3.md` | — | **NEW** — повний звіт 01G.3 |
| `docs\TEST_RESULTS.md` | — | Розділ ADVANCED-01G.3 |
| `docs\NOMAD_DEV_LOG.md` | — | Запис 2026-12-25 ADVANCED-01G.3 |
| `docs\MODIFIED_FILES.md` | — | Цей розділ |

## Постачання

| Шлях | Що |
|---|---|
| `app\` | перепубліковано `dotnet publish src\Nomad.Cli -c Release -r win-x64 --self-contained true -o app` (13:53) — 356 файлів, 122 935 524 Б; `app\Nomad.Chat.dll` SHA-256 `cce6a8a80f2e488931374ca89fb7f2af47b68ea1e9dd417ecbee97c29920eeee` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` |

## Службове (не є файлами продукту)

| Шлях | Що |
|---|---|
| `.tmp-01g3\pre-backup\NOMAD_ADVANCED-01G.3-PRE-20261225-1330.zip` (+ `.tmp-01g3\pre-backup\`) | PRE-копія (19 файлів, 1 581 924 Б; архів 359 129 Б, SHA-256 `7da4a7c35e3098acbddd5b70fb59f3eb0a2036aed454cedd2094199ea732b1b7`) |
| `.tmp-01g3\pre-backup.json`, `ops.log` | доказ PRE-копії та журнал операцій |
| `.tmp-01g3\test_web_targeted.log` | цільовий веб-прогін 174/174 (33 с) |
| `.tmp-01g3\test_full.log` | повна регресія 426/426 (6 хв 09 с) |
| `.tmp-01g3\publish.log` | перепублікація `app\` |

**Незмінні робочі файли після ADVANCED-01G.3:** `data\nomad.db` (v9, 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f`), `config\nomad.local.json` (`fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f`), `config\nomad.json` (`4ebeb59faeb0363802b1bee0aed3c24e55c9a6884d289cd03b33bcf21cddccc5`), схема БД v9, `workspace\` (відсутній), попередні копії в `BACKUPS\`. `src\Nomad.Core\Configuration\NomadConfig.cs`, `WebUrlGuard.cs`, `WebTransport.cs` у 01G.3 **не змінювалися**.

# 2026-12-26 — NOMAD AI GPU ENGINE: GPU-01 Hardware Detection

## Створені файли

| Шлях | Що |
|---|---|
| `src/Nomad.Chat/Gpu/GpuContracts.cs` | Контракти GPU ENGINE: статуси (`GpuDetectionStatuses`, `GpuModes`, `GpuBackends`, `GpuDeviceTypes`, `GpuSupportStatuses`, `GpuLibraryStatuses`, `GpuAccelerationStatuses`), `GpuRawAdapter`, `GpuDeviceInfo`, `GpuApiLibraryInfo`, `GpuHardwareReport`, `GpuEngineStatus`, `IGpuHardwareSource`, `IGpuDetector` |
| `src/Nomad.Chat/Gpu/GpuDetector.cs` | `GpuKnownDevices`, `WindowsRegistryGpuSource` (реєстр `{4d36e968-…}`, без адмінправ), `GpuDetector` (нормалізація PCI ID, таблиці виробників/пристроїв, евристика типу, пам'ять `REPORTED`/`UNKNOWN`, `ComputeStatus=UNKNOWN`, перевірка наявності `OpenCL.dll`/`vulkan-1.dll`/`nvcuda.dll`, `FailedReport`) |
| `src/Nomad.Chat/Gpu/GpuTexts.cs` | Тексти uk/ru/en: `Info`, `Status`, `Help`, `ReportSaved`, `Error`, `Memory`, `TypeName`, `Summary` |
| `src/Nomad.Chat/Gpu/GpuModule.cs` | Кеш виявлення, `GetReport(refresh)`, `GetStatus()`, `SaveReport()` → `GPU/Reports/hardware-<UTC>.json`, журнал `[gpu]`, `system_events` (`kind=gpu`, `source=gpu-engine`) |
| `tests/Nomad.Tests/GpuTests.cs` | 36 випадків: детектор, модуль, команди `/gpu`, `/help`, інтеграція з `NomadApplication`/`/status`, конфіг `gpuEngine` |
| `GPU/INFO.md`, `GPU/Backends/.gitkeep`, `GPU/Profiles/.gitkeep`, `GPU/Benchmarks/.gitkeep`, `GPU/Cache/.gitkeep`, `GPU/Reports/.gitkeep` | Каталог підсистеми NOMAD GPU ENGINE (структура §специфікації; заповнюються на GPU-02+) |
| `docs/GPU-01.md` | Фінальний звіт етапу GPU-01 (10 полів NEQCS) |

## Змінені файли

| Шлях | Що |
|---|---|
| `src/Nomad.Core/Configuration/NomadConfig.cs` | `NomadConfig.GpuEngine`; клас `GpuEngineConfig` (15 параметрів, типово `enabled=false`, `mode=CPU`); `Normalize` (upper/trim); `ValidateGpuEngine` (діапазони, `gpuEngine.<field>:`) |
| `config/nomad.json` | Додано лише секцію `gpuEngine` з типовими значеннями (3456 Б, `eeca6003cd9c4634…`; PRE-копія `.tmp-gpu01/pre/nomad.json`) |
| `src/Nomad.Chat/ChatService.cs` | Поле/властивість `GpuModule`; `case "/gpu"`; `GpuCommand` (`info`/`status`/`detect`/`report`/`help`, мова з `UiLanguage` для порожніх/ASCII-аргументів, обробка `IOException`/`UnauthorizedAccessException`/`ArgumentException`) |
| `src/Nomad.Chat/ChatTexts.cs` | Рядок `/gpu — NOMAD GPU ENGINE (інформація про обладнання; режим CPU)` у `/help` (uk/ru/en) |
| `src/Nomad.Api/NomadApplication.cs` | `GpuModule Gpu`; створення в `Create`; `app.ChatService.GpuModule = gpu; gpu.GetReport();` (виявлення на старті, помилки ізольовані) |
| `src/Nomad.Api/SystemStatusService.cs` | Компонент `gpu` («NOMAD GPU ENGINE») у `/status`: `DISABLED`/`LIMITED`, `Detail` з режимом, виявленням і бібліотеками API |
| `app/` | Перепубліковано self-contained win-x64 Release: 356 файлів, 123 659 400 Б; `app/Nomad.Chat.dll` `c19cc7d14654a98f…` = Release-збірці; `app/Nomad.Core.dll` `dd24eaeaf948a943…` = Release-збірці |
| `STATUS.md`, `EVENT_LOG.md`, `BACKLOG.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md` | Записи про GPU-01 |

## Службове (не є файлами продукту)

| Шлях | Що |
|---|---|
| `.tmp-gpu01/pre/` | PRE-копії цільових файлів (`NomadConfig.cs`, `nomad.json`, `ChatService.cs`, `ChatTexts.cs`, `NomadApplication.cs`, `SystemStatusService.cs`) |
| `.tmp-gpu01/build.log`, `publish.log` | Контрольна збірка Release 0/0 (4,64 с); публікація `app/` |
| `.tmp-gpu01/test-run1.log`, `test-run2.log`, `test-run3-regression.log` | Прогони xUnit: 32/36 (виправлено), 36/36 PASS, 61/61 PASS |
| `.tmp-gpu01/real/`, `real-cli-out.log` | Ізольований корінь реального запуску (порт 8451), вивід CLI, звіт `GPU/Reports/hardware-20261226-130742-334.json`, журнал `data/logs/nomad-20261226.log` |

**Незмінні робочі файли після GPU-01:** `data/nomad.db` (2 379 776 Б, SHA-256 `b00fe691abc1137882b5c492f0020616325e4f49ca5e3bd12866a7d888bf0c10`), `config/nomad.local.json` (362 Б, `fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f`), схема БД v9, `workspace/` (відсутній). `web/index.html` не змінювався. `config/nomad.json` змінено лише додаванням `gpuEngine` (`eeca6003cd9c4634cc43a0e4760915249ba300faf136068a804fb044ed7bc39f`).

# 2026-12-26 — NOMAD AI GPU ENGINE: GPU-02 Backend Discovery

## Створені файли

| Шлях | Що |
|---|---|
| `src/Nomad.Chat/Gpu/GpuBackendContracts.cs` | `GpuOperations` (6 типів операцій), `GpuApiStatuses`, `GpuApiDevice`, `GpuApiProbeOutcome`, `IGpuApiProbe`, `GpuBackendInfo`, `GpuOperationSupport`, `GpuCompatibilityMatrix`, `GpuBackendDiscoveryReport` |
| `src/Nomad.Chat/Gpu/GpuApiProbes.cs` | `GpuProbeFacts` (System32, FileVersionInfo, реєстр HKLM), `CpuBackendProbe`, `OpenClApiProbe` (реальні `clGetPlatformIDs`/`clGetPlatformInfo`/`clGetDeviceIDs`/`clGetDeviceInfo`), `VulkanApiProbe` (реальні `vkEnumerateInstanceVersion`/`vkEnumerateInstanceExtensionProperties`/`vkCreateInstance`/`vkEnumeratePhysicalDevices`/`vkGetPhysicalDeviceProperties`/`vkDestroyInstance`), `CudaApiProbe` (`nvcuda.dll`, cuInit…), `SyclApiProbe` (лише файли) |
| `src/Nomad.Chat/Gpu/GpuBackendManager.cs` | `GpuSupportRules` (API → статус підтримки, CPU-операції, GPU-операції), `GpuBackendManager` (DefaultProbes, GetReport з кешем, SelectBackend, Initialize, Shutdown, побудова матриці 5×6) |
| `tests/Nomad.Tests/GpuBackendTests.cs` | 31 випадок: правила, матриця, кеш, ізоляція помилок, вибір backend, реальні проби, формат фактів, модуль/журнал/файл матриці, `/gpu backends`, `/help` |
| `docs/GPU-02.md` | Фінальний звіт етапу GPU-02 (10 полів NEQCS) |

## Змінені файли

| Шлях | Що |
|---|---|
| `src/Nomad.Chat/Gpu/GpuContracts.cs` | `GpuEngineStatus`: `PreferredBackend`, `SelectedBackend`, `BackendSummary` |
| `src/Nomad.Chat/Gpu/GpuDetector.cs` | `DescribePlatform()` → `public static`; примітка звіту про статус підтримки (`/gpu backends`) |
| `src/Nomad.Chat/Gpu/GpuModule.cs` | `GetBackends(refresh)` (кеш, журнал початок/завершення/вибір/ініціалізація, `GPU/Cache/compatibility-matrix.json`, `system_events`), `GetStatus()` з backend-полями, коментар класу |
| `src/Nomad.Chat/Gpu/GpuTexts.cs` | `Backends`, `BackendSummary`, `BackendsLine` (uk/ru/en); оновлені `Info`/`Status`/`Help` |
| `src/Nomad.Chat/ChatService.cs` | `case "backends"` → `gpu_backends`; `/gpu detect` повторює перевірку backend і додає рядок `Backend: …` |
| `src/Nomad.Api/SystemStatusService.cs` | `Detail` компонента `gpu`: GPU-01–02, backend-підсумок або «перевірка не виконувалася в цій сесії» |
| `GPU/INFO.md` | Стан GPU-01 (ACCEPTED) і GPU-02 (READY FOR ACCEPTANCE), структура (`Cache/` робочий), журналювання |
| `docs/GPU-01.md` | Позначка про приймання власником (ACCEPTED) |
| `app/` | Перепубліковано self-contained win-x64 Release: 356 файлів, 123 741 596 Б; `app/Nomad.Chat.dll` `d69ed7daef903ea1…` = Release-збірці; `app/Nomad.Core.dll` `dd24eaeaf948a943…` = Release-збірці |
| `STATUS.md`, `EVENT_LOG.md`, `BACKLOG.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md` | Записи про GPU-02 |

## Службове (не є файлами продукту)

| Шлях | Що |
|---|---|
| `.tmp-gpu02/test-run1.log`, `test-run2.log`, `test-run3-regression.log` | Прогони xUnit: 66/67 (виправлено), 67/67 PASS, 90/90 PASS |
| `.tmp-gpu02/publish.log` | Публікація `app/` (356 файлів, 123 741 596 Б) |
| `.tmp-gpu02/real/`, `real-cli-out.log`, `real-cli-out2.log` | Ізольований корінь реального запуску (порт 8452), вивід CLI, `GPU/Cache/compatibility-matrix.json` (16 263 Б), журнал `data/logs/nomad-20261226.log` |

**Незмінні робочі файли після GPU-02:** `data/nomad.db` (2 379 776 Б, `b00fe691abc1137882b5c492f0020616325e4f49ca5e3bd12866a7d888bf0c10`), `config/nomad.local.json` (362 Б, `fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f`), `config/nomad.json` (3456 Б, `eeca6003cd9c4634cc43a0e4760915249ba300faf136068a804fb044ed7bc39f`), схема БД v9, `workspace/` (відсутній). `web/index.html` не змінювався.

---

## 2026-12-28 — NOMAD AI GPU ENGINE: GPU-10 GPU ENGINE Stabilization

**Статус:** READY FOR ACCEPTANCE (рішення про `ACCEPTED` — за власником).

**Змінені файли продукту**

| Шлях | Що |
|---|---|
| `src/Nomad.Chat/Gpu/GpuTexts.cs` | BL-105: `GpuTexts.Media` не додає повторний суфікс «(не реалізовано)» до `CandidateGpuPath`; тексти GPU-01–10 у `Status`/`Help`/`Backends`/`Mode`/`Info`/`Media`/`Error` (uk/ru/en), виправлено пунктуацію |
| `src/Nomad.Chat/Gpu/GpuModule.cs` | `TryWriteReport<T>` для `SaveReport`/`SaveLegacyReport`/`SaveKnowledgeReport`/`SaveMediaReport` (помилка ФС → `[warn][gpu]` і `null`); ізоляція винятків `SetMode`/`SaveMatrixCache` |
| `src/Nomad.Api/SystemStatusService.cs` | `/status`: текст компонента `gpu` GPU-01–10 + примітка GPU-10; безпечний `GetStatus()` (виняток → `LIMITED`, CPU-only) |
| `src/Nomad.Chat/ChatService.cs` | `/gpu` ловить будь-який виняток, крім `OutOfMemoryException`; коментар GPU-01–10 |
| `src/Nomad.Chat/Gpu/GpuBackendManager.cs` | текст причини fallback `GPU-01–GPU-10` |
| `tests/Nomad.Tests/GpuStabilizationTests.cs` | новий набір (5 тестів): BL-105 у всіх мовах, тексти GPU-01–10, ізоляція помилок ФС звітів, ізоляція винятку probe backend, disabled/CPU-only без зміни локального конфіга |
| `tests/Nomad.Tests/GpuMediaTests.cs`, `GpuTests.cs`, `GpuExecutionTests.cs`, `GpuKnowledgeTests.cs`, `GpuLegacyTests.cs` | оновлені очікування GPU-01–09 → GPU-01–10 |
| `.gitignore` | ігнорування runtime-даних GPU (`GPU/Reports/`, `GPU/Benchmarks/`, `GPU/Profiles/`, `GPU/Cache/`) і `engines/llama.cpp/windows-*/` |
| `app/` | перепубліковано self-contained win-x64 Release: 356 файлів, 124 335 112 Б; `app/Nomad.Chat.dll` SHA-256 `3392e5b75f7a0190c9fe83ee938aabb4dee75dfc4dec3850a55a066301f1e359` = Release-збірці |
| `docs/GPU-10.md`, `GPU/INFO.md`, `STATUS.md`, `BACKLOG.md`, `EVENT_LOG.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md` | документація GPU-10 |

**Службове (не є файлами продукту):** `.tmp-gpu10/` — `real/` (ізольований корінь, порт 8462), `commands.txt`, `pre-run-hashes.txt`, `real-cli-out.log`, `test-run1.log`, `test-run2.log`, `build2.log`, `publish.log`; збережено до приймання. Старі `.tmp-gpu01`…`.tmp-gpu05`, `.tmp-gpu07`…`.tmp-gpu09` прибрано (0 reparse points).

**Незмінні робочі файли після GPU-10:** `data/nomad.db` `7e8ea89ee83694bf2f74cc8e9b907a6b7d586573d439df6e424edc037c67ca48`, `config/nomad.json` `235aaf45abe8eb5eb6a0755170f1d2cd9a02860d69eaca77cfa7b5cb02380e1b`, `config/nomad.local.json` `07808d3d8ef7cbf9f415f278d5b281398894d47341da4a32b80fd62eb82052cf`.
