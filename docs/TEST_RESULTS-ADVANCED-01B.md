# NOMAD ВІ 2.1 — ADVANCED-01B: результати перевірок

**Дата:** 2026-12-19 (UTC+02:00); продовження й закриття 01B — 2026-12-20 00:55 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Підетап:** `ADVANCED-01B` — Task Planner
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`) — не змінювалася; версія `2.1.0`, схема БД **v6** (`advanced01b-task-planner`)
**Середовище:** Windows 10 (10.0.19045) x64, 7,8 ГБ RAM, 4 логічних ядра (`LOW_RESOURCE`); портативний .NET SDK 10.0.405 (runtime 10.0.16) у `D:\NOMAD AI CHAT\NOMAD-DEV-RUNTIME\dotnet`; тести in-process API на loopback у тимчасових ізольованих коренях (`TestWorkspace`); реальна LLM/embedding-модель не запускалися (генерація планів перевірена fake `ILlmProvider`).
**Правило:** максимум два цикли перевірки; некритичні залишки — `BACKLOG.md`.
**Попередні результати:** ADVANCED-01A — `docs/TEST_RESULTS-ADVANCED-01A.md`; EMBEDDING-01 — `docs/TEST_RESULTS-EMBEDDING-01.md`; STANDARD-01 — `docs/TEST_RESULTS-STANDARD-01.md`; AI-LOCAL-01 — `docs/TEST_RESULTS-AI-LOCAL-01.md`; MEMORY-01 — `docs/TEST_RESULTS-MEMORY-01.md`; CORE-01 — `docs/TEST_RESULTS-CORE-01.md`; MINIMAL-01 — `docs/TEST_RESULTS-MINIMAL-01.md`; FOUNDATION-01 — `docs/TEST_RESULTS-FOUNDATION-01.md`.

---

## 1. Збірка й тести

| Крок | Команда | Результат |
|---|---|---|
| Build | `dotnet build Nomad.slnx -c Release --nologo` | ✅ **0 попереджень, 0 помилок** |
| Tests (перший прогін із `TaskPlannerTests`) | `dotnet test Nomad.slnx -c Release --nologo --no-build` | ⚠️ **58/63** — 5 падінь, усі в новому `TaskPlannerTests` (2 — англійський артикль у `PlanRequestRegex`; 1 — статус плану READY після завершення кроку; 2 — хибні очікування тесту); виправлено |
| Tests (фінальний) | `dotnet test Nomad.slnx -c Release --nologo --no-build` | ✅ **63/63** (55 наявних + 8 нових; 0 не пройдено, 0 пропущено; ≈52 с) |
| Portable publish | `dotnet publish src\Nomad.Cli\Nomad.Cli.csproj -c Release -r win-x64 --self-contained true -o app` (те саме, що `tools\build-portable.ps1`; скрипт заблоковано `ExecutionPolicy=Restricted`) | ✅ **355 файлів, 120 161 820 байт**; `app\nomad.exe --help` → `NOMAD ВІ 2.1.0 (EMBEDDING-01)` + рядок `/plan ...`, код 0 |
| CLI-smoke portable `app/` | `app\nomad.exe --root <тимчасовий корінь> chat` (копія `config/nomad.json`, без LLM/embedding) | ✅ схема v6; план із чату; `/plan list/show/done/status/help`; блокер `capability_missing`; тимчасовий корінь видалено |

Покриття класів: `RootDiscoveryTests` (4), `ConfigTests` (7), `DatabaseTests` (4), `SecurityTests` (4), `ApiIntegrationTests` (1), `MinimalChatTests` (9), `LocalAiTests` (5), `Standard01Tests` (3), `EmbeddingTests` (7), `OrchestratorTests` (11), **`TaskPlannerTests` (8)** — разом **63**.

### Нові тести `TaskPlannerTests` (`tests/Nomad.Tests/TaskPlannerTests.cs`)

| Тест | Що перевіряє (сценарії ТЗ) |
|---|---|
| `TaskPlanner_WithoutLlm_ManualPlan_StepsDependencies_Progress_AndRestartPersistence` | Ручний план без LLM (DRAFT, кроки READY, `ExecutionNote`); залежності → PENDING; цикли/самозалежність (`PLAN_DEPENDENCY_CYCLE`) і неіснуючий крок (`PLAN_DEPENDENCY_MISSING`); старт кроку із незавершеними залежностями → BLOCKED `dependency_not_completed` + блокер із номерами; завершення залежного кроку → `PLAN_DEPENDENCY_NOT_COMPLETED`; завершення без результату → `PLAN_STEP_RESULT_REQUIRED`; прогрес 33 % → 66 %, статуси BLOCKED → IN_PROGRESS; редагування/переміщення (залежності за id)/додавання/видалення кроку; перезапуск застосунку: схема v6, статуси/результати/залежності збережено, автозапуску немає |
| `TaskPlanner_Orchestrator_PlansInThreeLanguages_RegularChatUnchanged_AndContinue` | uk/ru/en планові запити → `base`/`task_planner`/`plan_only_not_executed`/`MULTI_STEP_TASK`/`TASK_PLANNER`/рівень A, план READY, `Source=orchestrator`, `OriginalRequest` = текст, кроки шаблону, кроки з рівнем C і відсутніми інструментами; звичайне чат-питання не створює план і не має `task_planner`; «Продовжимо попереднє завдання» → `task_planner_continue` із прогресом |
| `TaskPlanner_LocalLlm_GeneratesValidatedPlan_RejectsInvalidOutput_WithSingleRetry` | Fake `ILlmProvider`: валідний JSON → план із кроками, рівнями, залежностями, `file-write` у required capabilities; некоректний вивід → `task_planner_invalid`/`llm_invalid_plan`, рівно 2 виклики (одна спроба виправлення), плани не додано; перший некоректний, другий валідний → план створено (en); цикл/залежність поза планом у виводі LLM → `INVALID_LLM_OUTPUT`, план не збережено |
| `TaskPlanner_MissingCapability_BlocksStep_AndRiskyLevelC_NotExecuted` | Шаблонний план: кроки з відсутніми інструментами (`file-write`, `system-command`, `install-program`, `network`, `windows-control`) → BLOCKED `capability_missing` після виконання попереднього кроку; ризикована дія рівня C у чаті → `separate_permission_required`/`C`, кроки не запускаються, файли не створюються |
| `TaskPlanner_PauseResumeCancelDelete_AndCompletedResultProtected` | Пауза → старт кроку заборонено (`PLAN_INVALID_STATUS`), продовження → READY; завершення кроку → IN_PROGRESS, пауза/продовження зберігають IN_PROGRESS; видалення завершеного кроку → `PLAN_STEP_COMPLETED_PROTECTED`; `confirmWithoutResult` → 100 %/COMPLETED; скасування → подальші зміни заборонено; видалення плану прибирає його зі списку |
| `TaskPlanner_Replanning_ProposalNeedsConfirmation_AndPreservesCompletedResults` | Пропозиція «Додай перевірку резервної копії» → `add_step`, план не змінюється, `PendingProposalId`; `apply` без підтвердження → `PLAN_CONFIRMATION_REQUIRED`; з `confirm=true` → крок додано, виконаний крок і результат збережено; «Прибери перший крок» → `skip_step`, виконаний крок стає SKIPPED із збереженим результатом; «Що робити, якщо другий крок не вдасться?» → `alternative_step`, відхилення не змінює план; «Перероби план» без LLM → `PLAN_INVALID` із згадкою LLM; чат: `task_planner_change`/`plan_change_requires_confirmation`, після «Так, застосудь» → `task_planner_applied`, крок додано, pending-пропозиції немає |
| `TaskPlanner_ApiCliWeb_ShareService_PlanTextInjectionIsInert_AndDeleteReturns404` | HTTP API: створення/оновлення/старт/прогрес/блокери/залежності/переміщення/видалення кроку/пропозиції/404; CLI `/plan ...` бачить той самий план і змінює його; WEB HTML містить вкладку «Плани» (`view-plans`, `renderPlans`, `loadPlans`, `plCreateBtn`); ін'єкція в тексті плану не підвищує рівень дозволу й не створює план із ін'єкції; видалення плану → 404 `NOMAD_PLAN_NOT_FOUND` |
| `TaskPlanner_UnifiedContext_IncludesCompletedStepResults_ForPlanRequests` | `GetStepResults`/`BuildContextAsync`: результати виконаних кроків плану розмови потрапляють у контекст як `TASK_STEP_RESULTS` лише для планових запитів (і не для звичайних) |

---

## 2. Покриття сценаріїв ТЗ

| № | Сценарій | Де перевірено | Результат |
|---|---|---|---|
| 1 | Ручний план без LLM | `TaskPlanner_WithoutLlm_...` | ✅ |
| 2 | Залежності, цикли, відсутні залежності | `TaskPlanner_WithoutLlm_...` | ✅ |
| 3 | Блокування через незавершені залежності | `TaskPlanner_WithoutLlm_...` | ✅ |
| 4 | Завершення без результату / із підтвердженням | `TaskPlanner_WithoutLlm_...`, `TaskPlanner_PauseResume...` | ✅ |
| 5 | Прогрес (33/66/100 %, знаменник) | `TaskPlanner_WithoutLlm_...`, `TaskPlanner_PauseResume...` | ✅ |
| 6 | Редагування/переміщення/додавання/видалення кроків | `TaskPlanner_WithoutLlm_...`, `TaskPlanner_ApiCliWeb...` | ✅ |
| 7 | Відновлення після перезапуску | `TaskPlanner_WithoutLlm_...` | ✅ |
| 8 | Orchestrator: uk/ru/en, звичайний чат без змін | `TaskPlanner_Orchestrator_...` | ✅ |
| 9 | Продовження попереднього завдання | `TaskPlanner_Orchestrator_...` | ✅ |
| 10 | Локальна LLM: валідно/некоректно/одне виправлення | `TaskPlanner_LocalLlm_...` | ✅ (fake `ILlmProvider`) |
| 11 | Відсутній інструмент → блокування; рівень C не виконується | `TaskPlanner_MissingCapability_...` | ✅ |
| 12 | Пауза/продовження/скасування/видалення; захист результатів | `TaskPlanner_PauseResume...` | ✅ |
| 13 | Перепланування з підтвердженням; збереження результатів | `TaskPlanner_Replanning_...` | ✅ |
| 14 | WEB/CLI/API через спільний сервіс; ін'єкції в тексті плану | `TaskPlanner_ApiCliWeb_...` | ✅ (WEB — HTML/JS/i18n, без браузера) |
| 15 | Unified Context `TASK_STEP_RESULTS` | `TaskPlanner_UnifiedContext_...` | ✅ |
| 16 | Portable `app/` + CLI-smoke | smoke нижче | ✅ |

---

## 3. CLI-smoke portable `app/` (2026-12-20 00:53, UTC+02:00)

**Конфігурація:** `app\nomad.exe --root C:\Users\bombu\WorkBuddy AI\2026-12-20-00-31-36\smoke-01b chat`; тимчасовий корінь містив лише копію `config/nomad.json`; без LLM/embedding; реальна БД `data/nomad.db` не використовувалася.

| № | Команда/запит | Результат |
|---|---|---|
| 1 | `nomad.exe --help` | ✅ `NOMAD ВІ 2.1.0 (EMBEDDING-01)`, рядок `/plan [...] — Task Planner` |
| 2 | Старт чату | ✅ `База даних: data/nomad.db · схема v6`, `LLM: NOT CONFIGURED` |
| 3 | «Склади план підготовки домашнього сервера до роботи» | ✅ `Task Planner — план збережено (кроки не виконуються автоматично)`, план `READY`, джерело `orchestrator`, 6 кроків шаблону (крок 2 — рівень C, `missing: file-write`; крок 3 — `system-command, install-program`; крок 4 — `network, windows-control`; 5–6 — рівень A) |
| 4 | `/plan list` | ✅ 1 план, `[READY]`, 0 % (0/6) |
| 5 | `/plan show 1` | ✅ опис, ціль, оригінальний запит, джерело, мова, розмова, 6 кроків із залежностями/очікуваним результатом/відсутніми інструментами, правило прогресу, примітка «не виконується автоматично» |
| 6 | `/plan done 1 1 Вимоги 4 vCPU 16 GB RAM` | ✅ `BLOCKED · 16 % (1/6) · v2`; крок 2 → `BLOCKED` `capability_missing` (`file-write`, «Tool Broker не реалізовано»), блокер із поясненням |
| 7 | `/plan start 1` | ✅ `IN_PROGRESS · 16 % (1/6) · v3` (план активовано; кроки не виконуються) |
| 8 | `/plan help` | ✅ повний перелік підкоманд `/plan` |
| 9 | Завершення | ✅ процес завершився, залишкових `nomad`/`llama-server` немає; тимчасовий корінь видалено |

**Примітка:** під час smoke команда `/plan done 1 "Вимоги: 4 vCPU"` без номера кроку дала очікувану помилку `NOMAD_PLAN_STEP_NOT_FOUND` (синтаксис — `/plan done <id> <номер> <результат>`); це помилка введення, не дефект.

---

## 4. Виправлення в ході перевірки (цикл 1)

1. **`PlanRequestRegex` (англійська):** «Create a plan for …» не розпізнавався як плановий запит (не було артикля `a/an/the` між дієсловом і `plan`) → запит ішов у `BASE_REPLY`/`unknown`. Додано опційний артикль; uk/ru шаблони без змін.
2. **`RecomputePlanStatus`:** завершення кроку в плані зі статусом READY залишало план READY (не IN_PROGRESS). Додано READY до статусів, що перераховуються: за наявності виконаних кроків → IN_PROGRESS, інакше READY.
3. **`TaskPlannerService.PlanAsync` (виправлено раніше в цій сесії):** план, створений Orchestrator, має бути READY (`Activate=true`) і `Source=orchestrator` — інакше падав наявний `OrchestratorTests` (DRAFT/`template` замість READY/`orchestrator`).
4. **`RefreshReadiness` (виправлено раніше в цій сесії):** додавання залежності до READY-кроку повертає його в PENDING.
5. **Тестові очікування:** порядок кроків після `MoveStep` у тесті перезапуску; після «прибери перший крок» результат виконаного кроку зберігається на SKIPPED-кроці, а не на COMPLETED.

---

## 5. Що не перевірялося (чесно)
- Живий прогін із реальною локальною LLM-моделлю (`llama-server`/GGUF) для генерації планів: перевірено лише fake `ILlmProvider` і шаблонний fallback.
- Візуальний браузерний прогін WEB-вкладки «Плани»: перевірено `node --check`, паритет i18n uk/ru/en, відсутність `innerHTML`/CDN, наявність елементів/обробників у HTML, API-сценарії в тестах.
- Міграція робочої БД `data/nomad.db` (залишається v3; міграція v6 перевірена на ізольованих коренях).
- Очікувані runtime-відмови — `docs/ERRORS.md` (розділ ADVANCED-01B).
