# NOMAD ВІ 2.1 — ADVANCED-01B: звіт про виконання

**Підетап:** ADVANCED-01B — Task Planner (планувальник завдань і керування планами)
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`) — не змінювалася; етап `ADVANCED-01B` · версія `2.1.0` · схема БД **v6** (міграція `advanced01b-task-planner`)
**Дата:** 2026-12-19 (UTC+02:00); продовження й закриття 01B — 2026-12-20 00:55 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Специфікація:** `ADVANCED-01B TASK PLANNER.txt`
**Попередні звіти:** ADVANCED-01A — `docs/REPORT-ADVANCED-01A.md`; EMBEDDING-01 — `docs/REPORT-EMBEDDING-01.md`; STANDARD-01 — `docs/REPORT-STANDARD-01.md`; AI-LOCAL-01 — `docs/REPORT-AI-LOCAL-01.md`; MEMORY-01 — `docs/REPORT-MEMORY-01.md`; CORE-01 — `docs/REPORT-CORE-01.md`; MINIMAL-01 — `docs/REPORT-MINIMAL-01.md`; FOUNDATION-01 — `docs/REPORT-FOUNDATION-01.md`.

---

## 1. Підсумковий статус

| Категорія | Зміст |
|---|---|
| **ADVANCED-01B** | **IMPLEMENTED** — робочий Task Planner: плани, кроки, залежності, статуси, прогрес, блокування, ручне керування, генерація локальною LLM із перевіркою й детермінованим fallback, перепланування з підтвердженням, інтеграція з Orchestrator і Unified Context (`TASK_STEP_RESULTS`), спільний сервіс для WEB (вкладка «Плани»), CLI (`/plan ...`) і API (`/api/plans...`, `/api/plan-proposals...`), SQLite v6, журналювання, системна інформація, portable `app/` |
| **Перевірки** | **TESTED** — xUnit **63/63** (55 наявних + 8 нових `TaskPlannerTests`), збірка **0 попереджень / 0 помилок**; portable `app/` перепубліковано й перевірено `--help` + CLI-smoke на ізольованому корені (схема v6, план із чату, `/plan list/show/done/status/help`, блокування `capability_missing`); деталі — `docs/TEST_RESULTS.md` |
| **Приймання** | **READY FOR ACCEPTANCE** — критерії §19 ТЗ виконано; живий прогін із реальною LLM-моделлю та візуальний браузерний прогін WEB-вкладки «Плани» не виконувалися (див. §5); некритичні залишки — `BACKLOG.md` |

| Категорія | Що сюди належить |
|---|---|
| **IMPLEMENTED** | `TaskPlannerContracts.cs` (статуси планів/кроків, джерела, `PlanCapabilities`, `TaskPlan*` контракти, `TaskPlanningRequest`/`TaskPlanningResult`); `TaskPlannerService.cs` (`ITaskPlanner`, CRUD планів і кроків, залежності, переміщення, статуси, прогрес, блокери, `PlanAsync` з LLM/шаблонами/розбором послідовності, `ProposeChangeAsync`/`ApplyProposal`/`RejectProposal`); міграція БД v6 `advanced01b-task-planner` (`task_plans`, `task_plan_steps`, `task_plan_proposals` + індекси); 13 кодів помилок `NOMAD_PLAN_*`; Orchestrator (маршрут `TaskPlanner`, `plan_task`/`plan_change`/`plan_continue`/`apply_plan_proposal`, `TASK_STEP_RESULTS`); `ChatService` (`/plan ...`), API, WEB-вкладка «Плани» (uk/ru/en), системна інформація (`task-planner`, `/status`, `/api/info`, `/orchestrator`), `CliRenderer`, `BuiltInKnowledge`, `ChatTexts`; portable `app/`. |
| **REALLY WORKS (перевірено тестами й smoke)** | Ручний план без LLM (DRAFT/READY, кроки READY); залежності (крок стає PENDING, поки залежності не виконано; цикли/самозалежність → `NOMAD_PLAN_DEPENDENCY_CYCLE`; неіснуючий крок → `NOMAD_PLAN_DEPENDENCY_MISSING`); блокування кроку із незавершеними залежностями (`dependency_not_completed`, план BLOCKED, з причиною/хто/що потрібно); заборона завершення без результату (`NOMAD_PLAN_STEP_RESULT_REQUIRED`, обхід лише `confirmWithoutResult`); прогрес (1/3 → 33 %, 2/3 → 66 %, 100 % лише коли всі обов'язкові COMPLETED; SKIPPED/CANCELLED не в знаменнику); редагування/переміщення (залежності зберігаються за id)/додавання/видалення кроку; захист завершеного кроку з результатом від видалення (`NOMAD_PLAN_STEP_COMPLETED_PROTECTED`); збереження після перезапуску (схема v6, статуси, результати, залежності; автозапуску немає); пауза/продовження/скасування/видалення плану; Orchestrator-плани uk/ru/en (`plan_only_not_executed`, `READY`, джерело `orchestrator`, оригінальний запит збережено) і незмінений звичайний чат; генерація локальною LLM через `ILlmProvider` (валідний JSON → план; некоректний вивід → рівно одна спроба виправлення, далі `task_planner_invalid`/`llm_invalid_plan`; цикл/залежність поза планом у виводі LLM → `INVALID_LLM_OUTPUT`; без LLM — шаблони/розбір послідовності); кроки з відсутніми інструментами (`file-write`, `system-command`, `install-program`, `network`, `windows-control`) → `capability_missing`/BLOCKED, рівень C не виконується (`separate_permission_required` для ризикованих дій, кроки плану не запускаються); перепланування (пропозиція не змінює план; `apply` без `confirm=true` → 403 `NOMAD_PLAN_CONFIRMATION_REQUIRED`; з підтвердженням — застосовано; результати виконаних кроків збережено, «прибери перший крок» для виконаного → `SKIPPED` із збереженим результатом; альтернативний крок; «Перероби план» без LLM → чесна відмова `NOMAD_PLAN_INVALID`); чат-підтвердження «Так, застосудь» → `task_planner_applied`; WEB/CLI/API працюють через один `TaskPlannerService`; ін'єкція в тексті плану інертна (рівень дозволу не підвищується, план не створюється з тексту ін'єкції); видалення плану → 404 `NOMAD_PLAN_NOT_FOUND`; Unified Context містить `TASK_STEP_RESULTS` лише для планових запитів. |
| **REUSED** | `NomadDatabase` (міграції, транзакції), `INomadLog` (журналювання метаданих без приватного тексту), `ILlmProvider`/`AiModule` (локальна LLM), `Orchestrator` (аналіз, маршрутизація, `SafeData`, політика A/B/C, `BuildContextAsync`), `ChatService` (спільний конвеєр WEB/CLI/API), `ChatTexts`, `InfoCatalog`, `SystemStatusService`, `BuiltInKnowledge`, `CliRenderer`, наявна авторизація API, `NomadException`/`NomadErrorCodes`, `TestWorkspace`/`NomadApiHost` у тестах. Нові проєкти, NuGet-пакети, зовнішні сервіси й нові залежності не додавалися. |
| **PARTIAL** | Генерація плану локальною LLM перевірена fake-провайдером (`ILlmProvider`) у тестах; живий прогін із реальною моделлю (`llama-server`) не виконувався. WEB-вкладка «Плани» перевірена синтаксисом JS (`node --check`), паритетом i18n, відсутністю `innerHTML`/CDN і серверною віддачею HTML/API-сценаріями, але без візуального браузерного прогону. |
| **NOT IMPLEMENTED (свідомо, поза 01B §20)** | Автономне виконання планів і кроків, Tool Broker, керування Windows, виконання CMD/PowerShell, автономна робота з файлами, встановлення програм, IoT, хмарні агенти, багатопроцесорне/фонове виконання, автовитяг спогадів, Translation Engine, голос, мультимодальність. Task Planner **не виконує** жодного кроку: лише планує, зберігає, відстежує й супроводжує під контролем користувача. |
| **BLOCKED** | Немає |

---

## 2. Що реалізовано

### 2.1 Сховище й міграція БД (v6)
- `NomadDatabase`: міграція `new(6, "advanced01b-task-planner", ...)` створює `task_plans` (id, name, description, original_request, goal, status, language, source, conversation_id, message_id, version, created_at, updated_at, meta), `task_plan_steps` (id, plan_id → `task_plans` ON DELETE CASCADE, number, name, description, expected_result, status, depends_on JSON, required_capabilities JSON, permission_level CHECK A/B/C, actual_result, notes, created_at, updated_at, completed_at), `task_plan_proposals` (id, plan_id, kind/status, request, changes JSON, created_at, applied_at) та індекси (`updated_at`, `status`, `conversation_id`, `plan_id+number`). Наявні дані й таблиці попередніх версій не змінюються; на ізольованих коренях перевірено `SchemaVersion == LatestSchemaVersion == 6`.
- Нові коди помилок (`NomadErrorCodes`): `NOMAD_PLAN_NOT_FOUND` (404), `NOMAD_PLAN_STEP_NOT_FOUND` (404), `NOMAD_PLAN_PROPOSAL_NOT_FOUND` (404), `NOMAD_PLAN_INVALID`, `NOMAD_PLAN_DEPENDENCY_CYCLE`, `NOMAD_PLAN_DEPENDENCY_MISSING`, `NOMAD_PLAN_STEP_RESULT_REQUIRED` (400), `NOMAD_PLAN_CONFIRMATION_REQUIRED` (403), `NOMAD_PLAN_INVALID_STATUS`, `NOMAD_PLAN_STEP_COMPLETED_PROTECTED`, `NOMAD_PLAN_DEPENDENCY_NOT_COMPLETED`, `NOMAD_PLAN_LLM_INVALID`, `NOMAD_PLAN_LIMIT_REACHED` (409).

### 2.2 Контракти (`src/Nomad.Chat/TaskPlannerContracts.cs`)
- `PlanStatuses` (`DRAFT`, `READY`, `IN_PROGRESS`, `WAITING`, `PAUSED`, `BLOCKED`, `COMPLETED`, `CANCELLED`, `FAILED`), `PlanStepStatuses` (`PENDING`, `READY`, `IN_PROGRESS`, `WAITING`, `BLOCKED`, `COMPLETED`, `FAILED`, `SKIPPED`, `CANCELLED`), `PlanSources` (`manual`, `orchestrator`, `llm`, `template`), `PlanProposalStatuses` (`PENDING`, `APPLIED`, `REJECTED`), `PlanCapabilities` (доступні в 01B і відсутні інструменти), `TaskPlan`/`TaskPlanStep`/`TaskPlanSummary`/`TaskPlanProgress`/`TaskPlanBlocker`/`TaskPlanProposal`/`TaskPlanChange`/`TaskPlanChangeResult`/`TaskPlannerSummary`, вхідні контракти (`TaskPlanCreateInput`, `TaskPlanStepInput`).

### 2.3 Сервіс (`src/Nomad.Chat/TaskPlannerService.cs`, реалізує `ITaskPlanner`)
- **Плани:** `CreatePlan` (DRAFT або READY за `Activate`), `UpdatePlan`, `SetPlanStatus` (перевірка допустимих переходів), `PausePlan`, `ResumePlan`, `CancelPlan`, `DeletePlan`, `ListPlans`, `GetPlan` (за id або префіксом), `FindPlanForConversation`, `GetSummary`.
- **Кроки:** `AddStep`, `UpdateStep`, `DeleteStep` (завершений крок із результатом захищено → `PLAN_STEP_COMPLETED_PROTECTED`), `MoveStep` (перенумерація, залежності за id зберігаються), `SetStepDependencies` (перевірка існування, самозалежності й циклів; крок із незавершеними залежностями повертається в PENDING), `StartStep` (незавершені залежності → BLOCKED `dependency_not_completed`; відсутні інструменти → BLOCKED `capability_missing`), `CompleteStep` (потрібен фактичний результат або явне `confirmWithoutResult`; заборона за незавершеними залежностями), `FailStep`, `SkipStep`, `ReopenStep`, `ChangeStepStatus`.
- **Прогрес і блокери:** `GetProgress` (відсоток = завершені обов'язкові / обов'язкові; `SKIPPED`/`CANCELLED` не входять у знаменник; 100 % лише коли всі обов'язкові COMPLETED), `GetBlockers` (код, крок, причина, що потрібно, чи може користувач зробити вручну).
- **Генерація плану (`PlanAsync`):** якщо налаштовано `ILlmProvider` — запит із JSON-схемою, розбір і валідація (`TryParseLlmDraft`: назва, кроки, рівні A/B/C, залежності, цикли/посилання поза планом), рівно **одна** спроба виправлення формату, далі `INVALID_LLM_OUTPUT` (план не зберігається); без LLM — детермінований розбір послідовності кроків і шаблони (сервер/резервне копіювання/документ); для Orchestrator план створюється READY із `Source=orchestrator`, оригінальний запит зберігається; кроки не виконуються.
- **Перепланування:** `ProposeChangeAsync` (види змін `add_step`, `remove_step`, `skip_step`, `update_step`, `note_step`, `alternative_step`; пропозиція не змінює план; «перероби план» без LLM → чесна відмова `PLAN_INVALID`), `ApplyProposal(confirm: true)` (без підтвердження → `PLAN_CONFIRMATION_REQUIRED`; виконані кроки й результати зберігаються, видалення виконаного кроку → `SKIPPED`), `RejectProposal`, `ListProposals`, `GetPendingProposal`.
- **Unified Context:** `GetStepResults(conversationId, maxItems, maxChars)` повертає останні результати виконаних кроків плану розмови для джерела `TASK_STEP_RESULTS`.

### 2.4 Orchestrator і Unified Context
- `PlanRequestRegex` (uk/ru/en, зокрема «Склади план …», «Составь план …», «Create a plan …»), `PlanContinueRegex` («Продовжимо попереднє завдання»), `PlanChangeRegex` («Додай перевірку …», «Перероби план», «Що робити, якщо …», «Прибери перший крок»), `ApplyPlanProposalRegex` («Так, застосудь») — нові `GoalKey`: `plan_task`, `plan_change`, `plan_continue`, `apply_plan_proposal`; маршрут `OrchestratorRoutes.TaskPlanner`.
- `PlanTaskAsync` створює план через `ITaskPlanner` і показує його текстом (`plan_only_not_executed`; `plan_generated_without_llm` для шаблону; `task_planner_invalid`/`llm_invalid_plan` для некоректного виводу LLM; `task_planner_unavailable`/`task_planner_error` для відмови/тайм-ауту); `HandlePlanFollowUpAsync` обробляє продовження, зміни й підтвердження пропозицій (`task_planner_change`, `task_planner_applied`, `task_planner_continue`).
- `BuildContextAsync`: для планових запитів додається джерело `TASK_STEP_RESULTS` із результатами кроків поточної розмови (обмеження кількості/довжини), лише як дані.
- Статус Orchestrator показує `Task Planner: READY`, деталі й режим LLM-генерації.

### 2.5 API, CLI, WEB
- **API (`NomadApiHost`, `Contracts.cs`):** `GET/POST /api/plans`, `GET/PATCH/DELETE /api/plans/{id}`, `GET /api/plans/{id}/progress`, `/blockers`, `POST /api/plans/{id}/status|ready|start|pause|resume|cancel`, `POST/PATCH/DELETE /api/plans/{id}/steps[/{step}]`, `POST …/steps/{step}/move|start|complete|fail|skip|reopen`, `PUT …/steps/{step}/dependencies`, `PATCH …/steps/{step}/status`, `POST /api/plans/{id}/propose`, `GET /api/plans/{id}/proposals`, `GET /api/plan-proposals`, `GET /api/plan-proposals/{id}`, `POST /api/plan-proposals/{id}/apply|reject`; помилки у форматі NOMAD із відповідним HTTP-статусом; усе під наявною авторизацією.
- **CLI (`ChatService.PlanCommand`, `CliRenderer`, `/help`):** `/plan [list|show|create|status|ready|start|pause|resume|cancel|delete|addstep|editstep|delstep|move|depend|done|fail|skip|reopen|proposals|apply|reject|help]`.
- **WEB (`web/index.html`):** нова вкладка «Плани» (`view-plans`): створення плану (назва, ціль, опис, кроки по рядках, «активувати»), список із фільтром за статусом, панель деталей (прогрес, лічильники, блокери, пропозиції з «Застосувати/Відхилити», поле пропозиції, кроки з діями start/complete/fail/skip/reopen/edit/dependencies/move/delete, додавання кроку), кнопки ready/start/pause/resume/cancel/delete/edit; повідомлення про помилки з кодами NOMAD; i18n uk/ru/en (`tabPlans` і ключі `pl*`), без `innerHTML` і CDN; спільний API.
- **Системна інформація:** `InfoCatalog` — можливість `task-planner` (`IMPLEMENTED` коли планувальник `READY`, із переліком команд/API/WEB); `SystemStatusService` — компонент `task-planner` і поля `TaskPlannerStatus`, `TaskPlannerDetail`, `TaskPlannerLlmGeneration`, `PlansTotal/Active/Completed/Blocked` у `/status` і `/api/info`; `BuiltInKnowledge`/`ChatTexts` — локалізовані тексти й довідка.

---

## 3. Що реально працює (перевірено)
- Ручний план без LLM: створення, кроки, залежності, блокування, прогрес 33 % → 66 % → 100 %, захист завершеного кроку, перезапуск застосунку (v6, статуси/результати/залежності збережено, автозапуску немає).
- Orchestrator: плани uk/ru/en із шаблону, `READY`, `Source=orchestrator`, `OriginalRequest` = текст запиту; звичайний чат без змін; «Продовжимо попереднє завдання» → `task_planner_continue` з прогресом.
- Локальна LLM (fake `ILlmProvider`): валідний JSON → план із рівнями/залежностями; некоректний вивід → рівно 2 виклики (1 виправлення) і `task_planner_invalid`, плани не створюються; цикл у виводі → `INVALID_LLM_OUTPUT`; перший некоректний, другий валідний → план створено.
- Відсутні інструменти → крок `BLOCKED`/`capability_missing`, план `BLOCKED`, є блокер із переліком інструментів; ризикована дія рівня C у чаті → `separate_permission_required`, кроки не виконуються.
- Пауза/продовження/скасування/видалення; завершення без результату → `PLAN_STEP_RESULT_REQUIRED`; `confirmWithoutResult` → 100 %/COMPLETED; захист завершеного кроку.
- Перепланування: пропозиції `add_step`/`skip_step`/`alternative_step`, застосування лише з `confirm=true` (403 без нього), збереження результатів, відхилення без змін, відмова без LLM, чат «Додай перевірку резервної копії» → `task_planner_change` + `plan_change_requires_confirmation`, «Так, застосудь» → `task_planner_applied`.
- API/CLI/WEB: однаковий стан через один сервіс; 404 `NOMAD_PLAN_NOT_FOUND`; ін'єкція в тексті плану не підвищує рівень дозволу й не створює план із ін'єкції; `TASK_STEP_RESULTS` з'являється в контексті лише для планових запитів.
- Portable `app/`: `nomad.exe --help` → `NOMAD ВІ 2.1.0 (EMBEDDING-01)` із рядком `/plan`; CLI-smoke на ізолированому корені: чат «Склади план підготовки домашнього сервера до роботи» → план READY (6 кроків шаблону, крок 2+ із `missing: file-write` тощо), `/plan list`, `/plan show 1`, `/plan done 1 1 Вимоги 4 vCPU 16 GB RAM` → BLOCKED 16 % (1/6), блокер `capability_missing`, `/plan start 1` → IN_PROGRESS, `/plan help`; БД створена як схема v6.

---

## 4. Повторно використані компоненти
`NomadDatabase` (міграції, WAL, транзакції), `INomadLog`, `ILlmProvider`/`AiModule`, `Orchestrator` (аналіз, `SafeData`, політика, `BuildContextAsync`, статус), `ChatService` (спільний конвеєр WEB/CLI/API), `ChatTexts`, `InfoCatalog`, `SystemStatusService`, `BuiltInKnowledge`, `CliRenderer`, `NomadApiHost` (авторизація, обробка помилок), `NomadException`/`NomadErrorCodes`, `TestWorkspace` і `NomadApiHost` у тестах. Нових NuGet-пакетів, проєктів, зовнішніх сервісів немає.

---

## 5. Що залишається частковим / обмеження
- **Живий прогін із реальною LLM-моделлю не виконувався**: генерація планів перевірена тестами з fake `ILlmProvider` (валідний/некоректний/виправлення/цикл) і шаблонним fallback; якість реальної моделі 0.8B у генерації JSON-планів не оцінювалася (ризик: часті некоректні відповіді → `INVALID_LLM_OUTPUT` → користувач бачить чесне повідомлення й може створити план вручну).
- **Візуальний браузерний прогін WEB-вкладки «Плани» не виконувався**: перевірено `node --check`, паритет i18n uk/ru/en, відсутність `innerHTML`/CDN, наявність елементів/обробників у HTML і ті самі API-виклики в тестах.
- **Реальна БД `data/nomad.db` не змінювалася** (залишається v3, 413 696 байт); міграція v6 перевірена на ізольованих тимчасових коренях і застосується до робочої БД під час наступного запуску NOMAD (з автоматичним бекапом, як у попередніх міграціях).
- **Класифікація планових запитів — евристична** (регулярні вирази uk/ru/en): екзотичні формулювання можуть не розпізнаватися як план і піти звичайним шляхом (BL-46).
- **Кроки не виконуються автоматично** — за задумом 01B (§20): відсутні інструменти блокують крок (`capability_missing`), користувач виконує вручну й позначає результат.
- **Пропозиції змін без LLM обмежені** шаблонами (додати/прибрати/пропустити/оновити/нотатка/альтернатива); «перероби план» цілком потребує LLM (чесна відмова без неї).

---

## 6. Що не реалізовано (свідомо, §20 ТЗ)
Автономне виконання планів і кроків; Tool Broker; керування Windows; виконання CMD/PowerShell; автономна робота з файлами; встановлення програм; IoT; хмарні агенти; багатопроцесорне/фонове виконання; фонові агенти; автовитяг спогадів; Translation Engine; голос; мультимодальність. Наступний підетап ADVANCED-01C не розпочинався.

---

## 7. Результати перевірок (коротко; деталі — `docs/TEST_RESULTS.md`)
- `dotnet build Nomad.slnx -c Release --nologo` → **0 попереджень, 0 помилок**.
- `dotnet test Nomad.slnx -c Release --nologo --no-build` → **63/63** (55 наявних + 8 нових `TaskPlannerTests`), 0 пропущено.
- Перший прогін після додавання `TaskPlannerTests`: 58/63 — 5 падінь (усі в новому тесті): 2 через відсутність англійського артикля в `PlanRequestRegex` («Create a plan …» не розпізнавався — виправлено regex), 1 через статус плану READY після завершення кроку (виправлено `RecomputePlanStatus`: READY → IN_PROGRESS за наявності виконаних кроків), 2 через хибні очікування тесту (порядок кроків після переміщення; результат виконаного кроку лишається на SKIPPED-кроці). Повторний прогін — **63/63**.
- Portable `app/` перепубліковано: **355 файлів, 120 161 820 байт**; `--help` і CLI-smoke на ізольованому корені пройдено; тимчасовий корінь видалено; залишкових процесів `nomad`/`llama-server` немає.

---

## 8. Змінені файли
Повний перелік — `docs/MODIFIED_FILES.md`. Коротко: **нові** — `src/Nomad.Chat/TaskPlannerContracts.cs`, `src/Nomad.Chat/TaskPlannerService.cs`, `tests/Nomad.Tests/TaskPlannerTests.cs`, архівні копії 01A (`docs/*-ADVANCED-01A.md`); **змінені** — `src/Nomad.Core/Storage/NomadDatabase.cs`, `src/Nomad.Core/Errors/NomadError.cs`, `src/Nomad.Chat/{Orchestrator,OrchestratorContracts,ChatContracts,ChatService,ChatTexts,InfoCatalog,BuiltInKnowledge}.cs`, `src/Nomad.Api/{Contracts,NomadApiHost,NomadApplication,SystemStatusService}.cs`, `src/Nomad.Cli/CliRenderer.cs`, `tests/Nomad.Tests/{OrchestratorTests,ApiIntegrationTests,DatabaseTests}.cs`, `web/index.html`, `app/`, документація.

---

## 9. Критерії приймання (§19 ТЗ)
- [x] Task Planner реально реалізований (`TaskPlannerService` + міграція v6, не заглушка).
- [x] Плани створюються та зберігаються (SQLite, переживають перезапуск).
- [x] Кроки мають статуси та залежності (з перевіркою циклів/відсутніх залежностей).
- [x] Працює відстеження прогресу (відсоток, лічильники, правило знаменника).
- [x] Працює ручне керування планами (WEB/CLI/API).
- [x] Працює відновлення після перезапуску (без автозапуску).
- [x] Є інтеграція з Assistant Orchestrator (маршрути, планові запити uk/ru/en, продовження, зміни, підтвердження).
- [x] Є інтеграція з Unified Context (`TASK_STEP_RESULTS` для планових запитів).
- [x] Працює генерація планів через доступну локальну LLM (через наявний `ILlmProvider`, із валідацією й одним виправленням; перевірено fake-провайдером).
- [x] Збережено базову роботу без LLM (шаблони/розбір послідовності, ручні плани, звичайний чат).
- [x] WEB, CLI та API використовують спільну логіку (`TaskPlannerService`).
- [x] Небезпечні дії не виконуються (кроки не запускаються, рівень C лише блокується/вимагає дозволу).
- [x] Збережено сумісність із наявною БД (міграція v6 адитивна; наявні 55 тестів проходять).
- [x] Портативна збірка оновлена (`app/`, 355 файлів, 120 161 820 байт).
- [x] Основні сценарії перевірені (8 нових тестів на 16 сценаріїв ТЗ + CLI-smoke).
- [x] Документація оновлена (`REPORT.md`, `TEST_RESULTS.md`, `MODIFIED_FILES.md`, `NOMAD_DEV_LOG.md`, `ERRORS-DEV.md`, `ERRORS.md`, `BACKLOG.md`; 01A заархівовано).

---

## 10. Висновок
ADVANCED-01B реалізовано в межах узгодженого обсягу: NOMAD отримав робочу систему планування й супроводу завдань — структуровані плани й кроки зі статусами, залежностями, прогресом і блокерами зберігаються в SQLite (v6), керуються вручну через WEB/CLI/API, створюються Orchestrator із запитів uk/ru/en (шаблони або локальна LLM із валідацією), змінюються лише після явного підтвердження пропозицій, а результати виконаних кроків потрапляють у Unified Context. Жодна дія не виконується автоматично. Збірка чиста (0/0), **63/63** тестів пройдено, portable `app/` перепубліковано й перевірено. Обмеження: живий прогін із реальною LLM і візуальний браузерний прогін WEB не виконувалися. Статус — на приймання; ADVANCED-01C не розпочинався.
