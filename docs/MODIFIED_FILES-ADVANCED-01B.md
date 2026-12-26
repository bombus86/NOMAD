# NOMAD ВІ 2.1 — ADVANCED-01B: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-19 (UTC+02:00); продовження й закриття 01B — 2026-12-20 00:55 (UTC+02:00)
**Підетап:** `ADVANCED-01B` — Task Planner
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`) — не змінювалася; версія `2.1.0`, схема БД **v6** (міграція `advanced01b-task-planner`)
**Облік:** зміни відносно стану після ADVANCED-01A; документи 01A заархівовано в `docs/REPORT-ADVANCED-01A.md`, `docs/TEST_RESULTS-ADVANCED-01A.md`, `docs/MODIFIED_FILES-ADVANCED-01A.md`.
**Попередні переліки:** `docs/MODIFIED_FILES-ADVANCED-01A.md`, `docs/MODIFIED_FILES-EMBEDDING-01.md`, `docs/MODIFIED_FILES-STANDARD-01.md`, `docs/MODIFIED_FILES-AI-LOCAL-01.md`, `docs/MODIFIED_FILES-MEMORY-01.md`, `docs/MODIFIED_FILES-CORE-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`, `docs/FILES_CHANGED.txt`.

---

## Створені файли

### Код
| Файл | Призначення |
|---|---|
| `src/Nomad.Chat/TaskPlannerContracts.cs` | Контракти ADVANCED-01B: `PlanStatuses` (9 статусів), `PlanStepStatuses` (9 статусів), `PlanSources`, `PlanProposalStatuses`, `PlanChangeKinds`, `PlanCapabilities` (доступні в 01B і відсутні інструменти), `TaskPlan`, `TaskPlanStep`, `TaskPlanSummary`, `TaskPlanProgress`, `TaskPlanBlocker`, `TaskPlanProposal`, `TaskPlanChange`, `TaskPlanChangeResult`, `TaskPlannerSummary`, вхідні контракти `TaskPlanCreateInput`, `TaskPlanStepInput`, `PlanStepResultItem` |
| `src/Nomad.Chat/TaskPlannerService.cs` | Робочий `TaskPlannerService : ITaskPlanner` (~2680 рядків): CRUD планів і кроків, залежності (цикли/відсутні), переміщення, статуси й переходи, прогрес (SKIPPED/CANCELLED поза знаменником), блокери (`dependency_not_completed`, `capability_missing`), захист завершених кроків із результатом, `PlanAsync` (локальна LLM із JSON-схемою, валідацією, одним виправленням формату, `INVALID_LLM_OUTPUT`; детермінований fallback — розбір послідовності кроків і шаблони), `ProposeChangeAsync`/`ApplyProposal`/`RejectProposal`, `GetStepResults` для Unified Context, журналювання метаданих |

### Тести
| Файл | Призначення |
|---|---|
| `tests/Nomad.Tests/TaskPlannerTests.cs` | 8 сфокусованих тестів ADVANCED-01B (власний ізольований `Host` на `TestWorkspace` + `NomadApiHost` + `FakeLlmProvider : ILlmProvider`): ручний план без LLM/залежності/блокування/прогрес/перезапуск; Orchestrator uk/ru/en і продовження; локальна LLM (валідно/некоректно/одне виправлення/цикл); відсутні інструменти й рівень C; пауза/продовження/скасування/видалення/захист результатів; перепланування з підтвердженням; API/CLI/WEB через спільний сервіс та ін'єртність тексту плану; `TASK_STEP_RESULTS` |

### Документація (архівні копії ADVANCED-01A)
| Файл | Призначення |
|---|---|
| `docs/REPORT-ADVANCED-01A.md` | Копія звіту ADVANCED-01A перед записом звіту ADVANCED-01B |
| `docs/TEST_RESULTS-ADVANCED-01A.md` | Копія результатів ADVANCED-01A |
| `docs/MODIFIED_FILES-ADVANCED-01A.md` | Копія переліку файлів ADVANCED-01A |

---

## Змінені файли

### Ядро й зберігання
| Файл | Що змінено |
|---|---|
| `src/Nomad.Core/Storage/NomadDatabase.cs` | Міграція `new(6, "advanced01b-task-planner", ...)`: таблиці `task_plans`, `task_plan_steps`, `task_plan_proposals` та індекси; наявні міграції v1–v5 без змін |
| `src/Nomad.Core/Errors/NomadError.cs` | 13 кодів `NOMAD_PLAN_*` (Not Found/Invalid/InvalidStatus/DependencyCycle/DependencyMissing/DependencyNotCompleted/ConfirmationRequired/StepResultRequired/StepCompletedProtected/LimitReached/LlmInvalid/ProposalNotFound/StepNotFound) |

### Чат, Orchestrator, планувальник
| Файл | Що змінено |
|---|---|
| `src/Nomad.Chat/OrchestratorContracts.cs` | Розширення для Task Planner: `OrchestratorStatus.TaskPlanner*` (статус/деталі/LLM-генерація), маршрутні/цільові константи, контракти планування |
| `src/Nomad.Chat/Orchestrator.cs` | Планові regex uk/ru/en (`PlanRequestRegex` — у цій сесії додано опційний англійський артикль `a/an/the`; `PlanContinueRegex`, `PlanChangeRegex`, `ApplyPlanProposalRegex`), `GoalKey` `plan_task`/`plan_change`/`plan_continue`/`apply_plan_proposal`, `PlanTaskAsync` через `ITaskPlanner`, `HandlePlanFollowUpAsync` (продовження/зміни/підтвердження пропозицій), `TASK_STEP_RESULTS` у `BuildContextAsync` (`GetStepResults(conversationId, 8, 500)` лише для планових запитів), `ResolveEffectiveRoute` для `task_planner*`, статус Task Planner у `GetStatus` |
| `src/Nomad.Chat/ChatContracts.cs` | Нові nullable-поля `SystemSnapshot` для Task Planner (`TaskPlannerStatus`, `TaskPlannerDetail`, `TaskPlannerLlmGeneration`, `PlansTotal`, `PlansActive`, `PlansCompleted`, `PlansBlocked`) |
| `src/Nomad.Chat/ChatService.cs` | Команда `/plan [list|show|create|status|ready|start|pause|resume|cancel|delete|addstep|editstep|delstep|move|depend|done|fail|skip|reopen|proposals|apply|reject|help]` → `PlanCommand`; властивість `TaskPlanner` (спільний сервіс для WEB/CLI/API); у `/help` додано `/plan` |
| `src/Nomad.Chat/ChatTexts.cs` | Локалізовані (uk/ru/en) тексти Task Planner: `TaskPlan`, `PlanShow`, `PlanList`, `PlanHelp`, `TaskPlannerContinue`, `TaskPlanProposalText`, `TaskPlannerInvalidLlm`, `TaskPlannerNoPlan`, `TaskPlannerErrorMessage` тощо; рядок `/plan` у `Help` |
| `src/Nomad.Chat/InfoCatalog.cs` | Можливість `task-planner` (`group="ai"`, `IMPLEMENTED` коли планувальник `READY`, назва/опис/usage: CLI `/plan`, API `/api/plans...`, WEB-вкладка «Плани», `/orchestrator status`); оновлений опис `assistant-orchestrator` (Task Planner READY, `TASK_STEP_RESULTS`) |
| `src/Nomad.Chat/BuiltInKnowledge.cs` | Рядок `/plan [...]` у вбудованій довідці команд (uk/ru/en) |

### API, CLI, WEB
| Файл | Що змінено |
|---|---|
| `src/Nomad.Api/Contracts.cs` | Контракти запитів планувальника (створення/оновлення плану й кроку, статус, залежності, переміщення, complete/fail/skip/reopen, propose, apply тощо) |
| `src/Nomad.Api/NomadApiHost.cs` | Маршрути `/api/plans...` (CRUD, progress, blockers, status/ready/start/pause/resume/cancel, steps CRUD/move/dependencies/start/complete/fail/skip/reopen/status, propose, proposals) і `/api/plan-proposals...` (list/get/apply/reject) під наявною авторизацією; мапінг кодів `NOMAD_PLAN_*` у HTTP-статуси; `/plan` у `Commands` |
| `src/Nomad.Api/NomadApplication.cs` | Створення `TaskPlannerService` із `database`, `logger`, `ai.LlmProvider`; `App.TaskPlanner`; підключення до `ChatService.TaskPlanner` |
| `src/Nomad.Api/SystemStatusService.cs` | Компонент `task-planner` у `/status` і `/api/info`; заповнення полів Task Planner у `SystemSnapshot` (`TaskPlannerStatus`/`Detail`/`LlmGeneration`, `PlansTotal/Active/Completed/Blocked`) |
| `src/Nomad.Cli/CliRenderer.cs` | Рядок `/plan [...]` у `PrintHelp` і переліку команд CLI CHAT |
| `web/index.html` | Нова вкладка «Плани» (`view-plans`): створення плану, список із фільтром, панель деталей (прогрес, блокери, пропозиції з apply/reject, кроки з діями, додавання кроку), дії плану ready/start/pause/resume/cancel/edit/delete; i18n uk/ru/en (`tabPlans` + ключі `pl*`), без `innerHTML` і CDN; JS перевірено `node --check`, паритет ключів — Node.js |

### Тести (наявні)
| Файл | Що змінено |
|---|---|
| `tests/Nomad.Tests/OrchestratorTests.cs` | Очікування для робочого Task Planner замість заглушки (READY, `Source=orchestrator`, збережений план, кроки не виконуються); тест `Orchestrator_TaskPlanner_UsesInterfaceOnly_AndNeverExecutesSteps` проходить із `TaskPlannerService` |
| `tests/Nomad.Tests/DatabaseTests.cs` | Очікування схеми v6 (`SchemaVersion`/`LatestSchemaVersion`/`user_version`) і перевірка нових таблиць |
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | Оновлені очікування ревізії/схеми за потреби (ревізія лишилася `EMBEDDING-01`) |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/REPORT.md` | Звіт ADVANCED-01B (реалізовано/реально працює/перевірено/повторно використано/міграція/portable/обмеження/відкладено/критерії §19) |
| `docs/TEST_RESULTS.md` | Результати перевірок ADVANCED-01B (63/63, перший прогін 58/63 і виправлення, покриття сценаріїв, CLI-smoke, що не перевірялося) |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/NOMAD_DEV_LOG.md` | Додано запис ADVANCED-01B |
| `docs/ERRORS-DEV.md` | Додано DEV-144 (дефекти `PlanAsync`: DRAFT/джерело `template`), DEV-145 (READY-крок при додаванні залежності; статус плану після завершення кроку), DEV-146 (англійський артикль у `PlanRequestRegex`; хибні очікування тесту; `ExecutionPolicy` для `build-portable.ps1`) |
| `docs/ERRORS.md` | Додано розділ ADVANCED-01B: очікувані відмови (`NOMAD_PLAN_*`), HTTP-статуси, поведінка без LLM |
| `BACKLOG.md` | Оновлено шапку; секція ADVANCED-01B (BL-44 закрито; BL-45 без змін; BL-47 `TASK_STEP_RESULTS` закрито частково; нові BL-51…BL-53) |

---

## Dev-only файли (не входять у поставку)

| Файл | Стан |
|---|---|
| `config/nomad.local.json` | Не змінювався й не використовувався у перевірках ADVANCED-01B |
| `data/nomad.db` | Не змінювалася (залишається v3, 413 696 байт; міграція v6 виконується під час наступного запуску NOMAD, як і описано раніше) |
| `experiments/decision-engine/*` | Сторонні файли користувача в дереві проєкту; не створювалися й не змінювалися в межах ADVANCED-01B |

---

## Видалені файли

У дереві проєкту файли не видалялися. Старий проєкт `D:\NOMAD AI CHAT\NOMAD AI\` не змінювався. Тимчасові тестові корені (`TestWorkspace`) і smoke-корінь `smoke-01b` видалено.

---

## Не змінювалися

`VERSION.txt` (`2.1.0`), `Directory.Build.props` (`NomadRevision=EMBEDDING-01`), `NomadInfo.cs`, `config/nomad.json`, `Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`, `nomad.root`, `Nomad.slnx`, усі `.csproj`, `src/Nomad.Cli/Program.cs`, `src/Nomad.Ai/*`, `src/Nomad.Chat/{KnowledgeBaseService,MemoryService,MemoryIdentity,Embedding/*,Documents/*}.cs`, `src/Nomad.Core/*` (крім `Storage/NomadDatabase.cs`, `Errors/NomadError.cs`, раніше зміненого `Security/PromptGuard.cs`), інші наявні тести (`RootDiscoveryTests`, `ConfigTests`, `SecurityTests`, `MinimalChatTests`, `LocalAiTests`, `Standard01Tests`, `EmbeddingTests`, `TestWorkspace`), архівні документи FOUNDATION/MINIMAL/CORE/MEMORY/AI-LOCAL/STANDARD-01/EMBEDDING-01/ADVANCED-01A (`docs/REPORT-*.md`, `docs/TEST_RESULTS-*.md`, `docs/MODIFIED_FILES-*.md`, `docs/CURRENT_STATE.md`, `docs/REUSE_MAP.md`, `docs/REPLACEMENT_LIST.md`, `docs/MIGRATION_PLAN.md`, `docs/BACKUP_MANIFEST.md`, `docs/FILES_CHANGED.txt`, `docs/specs/*`), `tools/*`, `.gitignore`.

---

## Генероване / службове (не вихідний код)

| Шлях | Стан |
|---|---|
| `app/` | **Перепубліковано (2026-12-20 00:52)**: portable-збірка EMBEDDING-01 + ADVANCED-01A + ADVANCED-01B, self-contained win-x64, **355 файлів, 120 161 820 байт** (`nomad.exe` 162 304 байт, `Nomad.Chat.dll` 888 832 байт); моделей і `llama-server` немає; `nomad.exe --help` → `NOMAD ВІ 2.1.0 (EMBEDDING-01)` + `/plan`, код 0; CLI-smoke на ізольованому корені пройдено |
| `data/nomad.db` | Не змінювалася (v3, 413 696 байт; міграція v6 — під час наступного запуску NOMAD) |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Службові каталоги збірки (оновлено Release-збіркою ADVANCED-01B) |
