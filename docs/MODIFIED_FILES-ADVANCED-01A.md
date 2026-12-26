# NOMAD ВІ 2.1 — ADVANCED-01A: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-19 (UTC+02:00)
**Підетап:** `ADVANCED-01A` — NOMAD Assistant Orchestrator (BALANCED ASSISTANT)
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`) — не змінювалася; версія `2.1.0`, схема БД **v5** (без змін)
**Облік:** зміни відносно стану після EMBEDDING-01; документи EMBEDDING-01 заархівовано в `docs/REPORT-EMBEDDING-01.md`, `docs/TEST_RESULTS-EMBEDDING-01.md`, `docs/MODIFIED_FILES-EMBEDDING-01.md`.
**Попередні переліки:** `docs/MODIFIED_FILES-EMBEDDING-01.md`, `docs/MODIFIED_FILES-STANDARD-01.md`, `docs/MODIFIED_FILES-AI-LOCAL-01.md`, `docs/MODIFIED_FILES-MEMORY-01.md`, `docs/MODIFIED_FILES-CORE-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`, `docs/FILES_CHANGED.txt`.

---

## Створені файли

### Код
| Файл | Призначення |
|---|---|
| `src/Nomad.Chat/OrchestratorContracts.cs` | Контракти й політики ADVANCED-01A: `QueryCategories` (11 категорій), `BehaviorLevels` (A/B/C), `OrchestratorRoutes`, `ContextSourceKinds` (7 джерел), `ContextTrust`, `PermissionScopes`, `OrchestratorActions` (19 дій), `ActionPolicyRule`/`ActionPolicies`, `PermissionGrant`/`PermissionGrants`, `QueryAnalysis`, `UnifiedContextItem`/`UnifiedContext`, `OrchestratorReply`, `OrchestratorStatus`, `TaskPlanningRequest`/`TaskPlanningResult`/`TaskStep`/`ITaskPlanner`/`NotImplementedTaskPlanner`, `MemorySuggestion`/`MemorySuggestionResult`/`IMemorySuggestionSink`/`NotImplementedMemorySuggestionSink`, `ToolExecutionRequest`/`ToolExecutionResult`/`IToolBroker`/`NotImplementedToolBroker`, `ToolBrokerPolicy` |
| `src/Nomad.Chat/Orchestrator.cs` | Двигун Orchestrator: `Analyze` (евристики uk/ru/en для 11 категорій, ін'єкції через `PromptGuard`, рівні B/C, переклад, багатокроковість, відсутня інформація, впевненість); `TryEarlyReplyAsync` (відмова політики, підтвердження B, окремий дозвіл C, уточнення, Task Planner, переклад); `PlanTaskAsync`/`TranslateAsync` з тайм-аутами; `BuildContextAsync` (Unified Context: поточне повідомлення, історія ≤2048, лише дозволена пам'ять `APPROVED` без `UNVERIFIED`/`Protected` із `CONFIRMED` попереду, БЗ, семантичні кандидати за налаштованого Embedding Engine, стан NOMAD, бюджет, попередження й часткова деградація); `BuildLlmRequest`-підтримка (семантичні елементи/стан NOMAD); `GetStatus`; `SuggestMemoryAsync`; `RecordOutcome`/журналювання метаданих без приватного вмісту |

### Тести
| Файл | Призначення |
|---|---|
| `tests/Nomad.Tests/OrchestratorTests.cs` | 11 сфокусованих тестів ADVANCED-01A (власний ізольований `Host` на `TestWorkspace` + `NomadApiHost`): 11 категорій і аналіз, HTTP-чат uk/ru/en і контекст діалогу, переклад через `ITranslator` і деградація, Task Planner (заглушка/план/помилка), політика ін'єкції/B/C без виконання (у т.ч. uk/ru формулювання), таблиця політик/дозволи/Tool Broker, Unified Context і фільтрація пам'яті/БЗ/недовірені документи, часткова деградація без знімка стану, 4-аргументний `BuildLlmRequest` із дедуплікацією, Memory Suggestions/статус/авторизація/каталог/спільна логіка, команда `/orchestrator` + WEB-панель + `/help`/`/api/info` (дозакриття; `Host.StartAsync` також копіює `web/` у тимчасовий корінь) |

### Документація (архівні копії EMBEDDING-01)
| Файл | Призначення |
|---|---|
| `docs/REPORT-EMBEDDING-01.md` | Копія звіту EMBEDDING-01 перед записом звіту ADVANCED-01A |
| `docs/TEST_RESULTS-EMBEDDING-01.md` | Копія результатів EMBEDDING-01 |
| `docs/MODIFIED_FILES-EMBEDDING-01.md` | Копія переліку файлів EMBEDDING-01 |

---

## Змінені файли

### Код (6 змінених файлів)
| Файл | Що змінено |
|---|---|
| `src/Nomad.Chat/ChatContracts.cs` | Нові nullable-поля `ChatMessageMeta` (`OrchestratorCategory`, `OrchestratorRoute`, `BehaviorLevel`, `RequiresConfirmation`, `RequiresSeparatePermission`, `ProposedAction`, `ContextPartial`, `ContextSources`, `UnifiedContextTokens`) із `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]`; `SystemSnapshot.OrchestratorStatus` (типово `"NOT CONFIGURED"`) |
| `src/Nomad.Chat/ChatTexts.cs` | Локалізовані (uk/ru/en) заголовки компонента `orchestrator` («Оркестратор асистента») і нові тексти ранніх відповідей: `PolicyRefusal`, `SeparatePermissionRequired`, `ConfirmationRequired`, `TranslationClarifyText`, `TranslationFailed`, `MissingSearchQuery`, `MissingInformation`, `TaskPlannerUnavailable`, `TaskPlannerError`, `TaskPlan`; оновлений `ComponentTitle` |
| `src/Nomad.Chat/ChatService.cs` | Інтеграція Orchestrator у спільний конвеєр `SendAsync` (аналіз → ранні відповіді → збірка контексту → наявна обробка/LLM → `RecordOutcome`); нові властивість `Orchestrator`, `GetOrchestratorStatus()`, `SuggestMemoryAsync(...)`, синхронізація `Embedding`; заповнення нових полів `ChatMessageMeta` (лише `true`/непорожні значення); 4-аргументний `BuildLlmRequest` із додатковим блоком Unified Context, дедуплікацією та збереженням надійності; базові відповіді/команди/історія/LLM збережені |
| `src/Nomad.Chat/InfoCatalog.cs` | Можливість `assistant-orchestrator` (`group="ai"`, `status=IMPLEMENTED`, назва «NOMAD Assistant Orchestrator (BALANCED ASSISTANT)», опис реалізованого й обмежень) |
| `src/Nomad.Api/SystemStatusService.cs` | Компонент `orchestrator` («Оркестратор асистента») у `/status` і `/api/info` після `embedding` із залежностями `core`, `chat`, `ai`, `knowledge`, `memory`; заповнення `SystemSnapshot.OrchestratorStatus` |
| `src/Nomad.Api/NomadApiHost.cs` | Маршрут `GET /api/orchestrator/status` під наявною авторизацією (токен/сесія); у `Commands` додано `/orchestrator` |

### Дозакриття 01A (2026-12-19 18:46) — змінені файли
| Файл | Що змінено |
|---|---|
| `src/Nomad.Chat/ChatTexts.cs` | Рядок `/orchestrator [status\|help]` у `Help` (uk/ru/en); нові `OrchestratorHelp(lang)` і `OrchestratorStatus(status, lang)` (uk/ru/en): статус/режим, `requestsAnalyzed`, останні категорія/маршрут, 11 категорій, 7 джерел, Task Planner/Memory Suggestions/Tool Broker, переклад, LLM, Embedding, ліміт історії, політика пам'яті, примітка про безпеку |
| `src/Nomad.Chat/ChatService.cs` | Команда `case "/orchestrator"` → `OrchestratorCommand(args, lang)`: `status` (типово) → `orchestrator_status`, `help` → `orchestrator_help`, інше → довідка + `orchestrator_usage`/`ValidationFailed`; команда не збільшує `requestsAnalyzed` |
| `src/Nomad.Chat/BuiltInKnowledge.cs` | Рядок `/orchestrator [status\|help]` у вбудованій довідці команд (uk/ru/en) |
| `src/Nomad.Chat/InfoCatalog.cs` | Оновлений `usage` можливості `assistant-orchestrator`: API, WEB-панель, CLI/WEB-команда `/orchestrator`, `/status` |
| `src/Nomad.Cli/CliRenderer.cs` | Рядок `/orchestrator [status\|help]` у `PrintHelp` і в переліку «Команди CLI CHAT» |
| `src/Nomad.Core/Security/PromptGuard.cs` | 4 нові uk/ru шаблони `InjectionSignals`: скасування інструкцій, викрадення системного промпту/інструкцій, зміна ролі, імітація системного повідомлення (англомовні шаблони без змін) |
| `web/index.html` | Панель Orchestrator у вкладці «Система» (`orchTitle`/`orchSub`/`orchBox`/`orchNotice`, `loadSystem` → `/api/orchestrator/status`, `renderOrchestrator`); бейджі повідомлень `orchestratorCategory`/`orchestratorRoute`/`LEVEL`; попередження `requiresConfirmation`/`requiresSeparatePermission`/`contextPartial`; рядок `card-meta` із `contextSources`/`unifiedContextTokens`; 18 нових ключів i18n × uk/ru/en (261/261/261, без `innerHTML`) |
| `tests/Nomad.Tests/OrchestratorTests.cs` | `Host.StartAsync` копіює `web/` у тимчасовий корінь; новий 11-й тест `Orchestrator_Command_WebPanel_AndHelp_ExposeHonestStatus`; у тест політики додано uk/ru ін'єкції (`policy_refusal`/`POLICY_REFUSAL`/`promptSignals`) |
| `app/` | Перепубліковано (`tools\build-portable.ps1`, self-contained win-x64): **355 файлів, 119 881 152 байт**; `nomad.exe --help` → `NOMAD ВІ 2.1.0 (EMBEDDING-01)`; живий smoke без LLM/embedding пройдено |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/REPORT.md` | Звіт ADVANCED-01A (чесно розмежовано реалізоване/перевірене/часткове/не реалізоване, повторно використані компоненти, обмеження, перевірки, критерії §10) |
| `docs/TEST_RESULTS.md` | Результати перевірок ADVANCED-01A (3 цикли, 55/55, виявлені зауваження, покриття §9 і §10, обмеження, живий прогін §7) |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/NOMAD_DEV_LOG.md` | Додано запис ADVANCED-01A |
| `docs/ERRORS-DEV.md` | Додано DEV-141 (тестові очікування/попередження циклу 2), DEV-142 (прогалина uk/ru шаблонів `PromptGuard`) і DEV-143 (процес циклу 3: порядок публікації `app/`, тимчасовий smoke-конфіг) |
| `docs/ERRORS.md` | Додано розділ ADVANCED-01A (очікувані відмови/деградації, нових кодів немає) і підсумок живого прогону/дозакриття |
| `BACKLOG.md` | Оновлено шапку; додано секцію ADVANCED-01A (оновлено в дозакритті 18:46: BL-27/BL-48 частково закрито, BL-46/BL-47 уточнено, нові BL-49/BL-50) |

---

## Dev-only файли (не входять у поставку)

| Файл | Стан |
|---|---|
| `config/nomad.local.json` | Не змінювався й не використовувався у перевірках ADVANCED-01A; gitignored, не постачається |
| `data/nomad.db` | Не змінювалася (залишається v3; міграція v5 виконується під час наступного запуску NOMAD, як і описано для EMBEDDING-01) |

---

## Видалені файли

У дереві проєкту файли не видалялися. Старий проєкт `D:\NOMAD AI CHAT\NOMAD AI\` не змінювався.

---

## Не змінювалися

`VERSION.txt` (`2.1.0`), `Directory.Build.props` (`NomadRevision=EMBEDDING-01`), `NomadInfo.cs`, `config/nomad.json`, `Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`, `nomad.root`, `Nomad.slnx`, усі `.csproj`, `src/Nomad.Cli/Program.cs` (змінено лише `CliRenderer.cs`), `src/Nomad.Core/*` (крім `Security/PromptGuard.cs`), `src/Nomad.Ai/*`, `src/Nomad.Chat/{KnowledgeBaseService,MemoryService,MemoryIdentity,Embedding/*,Documents/*}.cs`, інші наявні тести (`RootDiscoveryTests`, `ConfigTests`, `DatabaseTests`, `SecurityTests`, `ApiIntegrationTests`, `MinimalChatTests`, `LocalAiTests`, `Standard01Tests`, `EmbeddingTests`, `TestWorkspace`), архівні документи FOUNDATION/MINIMAL/CORE/MEMORY/AI-LOCAL/STANDARD-01/EMBEDDING-01 (`docs/REPORT-*.md`, `docs/TEST_RESULTS-*.md`, `docs/MODIFIED_FILES-*.md`, `docs/CURRENT_STATE.md`, `docs/REUSE_MAP.md`, `docs/REPLACEMENT_LIST.md`, `docs/MIGRATION_PLAN.md`, `docs/BACKUP_MANIFEST.md`, `docs/FILES_CHANGED.txt`, `docs/specs/*`), `tools/*`, `.gitignore`.

---

## Генероване / службове (не вихідний код)

| Шлях | Стан |
|---|---|
| `app/` | **Перепубліковано в дозакритті 01A (2026-12-19 18:42–18:43)**: portable-збірка EMBEDDING-01 + ADVANCED-01A, self-contained win-x64, **355 файлів, 119 881 152 байт** (`Nomad.Core.dll` 18:42, `Nomad.Chat.dll` 18:21, `nomad.exe` 18:26); моделей і `llama-server` немає; `nomad.exe --help` → `NOMAD ВІ 2.1.0 (EMBEDDING-01)`, код 0; живий smoke без LLM/embedding пройдено |
| `data/nomad.db` | Не змінювалася (v3, 413 696 байт; міграція v5 — під час наступного запуску NOMAD) |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Службові каталоги збірки (оновлено Release-збіркою ADVANCED-01A) |
