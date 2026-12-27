# NOMAD AI GPU ENGINE — GPU-03: CPU-GPU Execution Mode

**Дата:** 2026-12-26 (UTC+02:00)
**Робочий корінь:** `D:\NOMAD AI CHAT\NOMAD`
**ТЗ:** `NOMAD AI GPU ENGINE — PROJECT SPECIFICATION.md` (GPU-03: CPU-GPU Execution Mode — режими CPU, CPU-GPU, GPU, AUTO; єдиний інтерфейс виконання; вибір backend; fallback; інтеграція з конфігурацією; §4, §5.6, §11.1–11.2, §12, §13.2)
**Стандарти:** `NOMAD AI — Adaptive Environment & Resource Policy`, NEQCS
**Попередній етап:** GPU-02 Backend Discovery — **ACCEPTED** власником (2026-12-26, «Якщо немає критичних зауважень, тоді я приймаю GPU-02. І можеш тоді розпочинати наступний етап — GPU-03: CPU-GPU Execution Mode.»)
**Статус:** **ACCEPTED** власником (2026-12-27, «GPU-03 приймаю. Продовжуй GPU-04»).

> **Приймання власником (2026-12-27):** «GPU-03 приймаю. Продовжуй GPU-04.» GPU-04 розпочато після приймання GPU-03; її звіт — `docs/GPU-04.md`.

## 1. Міні-завдання

`MINI-TASK: PREVIOUS NON-CRITICAL DEFECTS` — **NO APPLICABLE DEFECTS**: відкриті пункти BACKLOG (BL-81, BL-67, BL-78, BL-84…BL-86, BL-89…BL-92) не є підтвердженими малими дефектами коду в межах цього ТЗ. Дефектів продукту за міні-завданням не знайдено. У ході основного завдання виправлено застарілі формулювання GPU-02 у `GpuBackendManager.cs` («GPU-03+» → «GPU-04+» для виконання/завантаження GPU backend; «поза обсягом GPU-02» → «поза обсягом поточного етапу») — це не дефект поведінки, а узгодження тексту зі станом після GPU-03.

## 2. Що реалізовано

### 2.1. Обсяг GPU-03 (режими, єдиний інтерфейс, вибір backend, fallback, конфігурація)

Реалізовано **режими обчислення CPU / CPU-GPU / GPU / AUTO, єдиний інтерфейс виконання (план → обробник → результат), вибір backend і пристрою, Fallback Manager (планований і під час виконання), тайм-аут GPU-обробника, явну зміну режиму з інтеграцією в конфігурацію (`/gpu mode` → `config/nomad.local.json`, `gpuEngine.mode`), діагностичне виконання (`/gpu exec`)**. Не реалізовано свідомо (GPU-04+): GPU-обробники виконання, завантаження/ініціалізація GPU backend, LLM GPU offloading, benchmark, планувальник навантаження, memory manager. Прискорення GPU — `NOT_IMPLEMENTED`; фактичний режим — `CPU` (або `NONE`, якщо план відхилено); GPU-обробників у продукті немає. Драйвери й компоненти не встановлювалися; мережа не використовувалася; обчислення на GPU не виконувалися; LLM не запускався.

### 2.2. Контракти (`src/Nomad.Chat/Gpu/GpuExecutionContracts.cs`, новий)

- `GpuExecutionStatuses`: `OK`, `FALLBACK_OK`, `REJECTED`, `FAILED`.
- `GpuFallbackCodes` (причини fallback/відхилення): `NONE`, `DISABLED`, `NO_GPU_BACKEND`, `OPERATION_UNSUPPORTED`, `EXPERIMENTAL_NOT_ALLOWED`, `BACKEND_CHECK_PENDING`, `GPU_HANDLER_MISSING`, `GPU_EXECUTION_FAILED`, `CPU_FALLBACK_DISABLED`, `PREFERRED_CPU`, `OPERATION_NOT_ON_CPU`, `AUTO_CPU`.
- `GpuExecutionRequest` (ТЗ §11.2): `Operation` (типово `LLM_INFERENCE`), `RequestedMode?`, `ModelId?`, `ModelFormat?`, `Quantization?`, `ContextSize?`, `GpuLayers?`, `EstimatedMemoryBytes?`.
- `GpuLaunchParameters`: `Backend`, `Device`, `GpuLayers` (`"0"` для CPU; `AUTO`/0–999 для GPU), `Mode`, `Operation`, `Parameters` (словник: operation, mode, backend, device, gpuLayers, modelId, modelFormat, quantization, contextSize, estimatedMemoryBytes).
- `GpuExecutionPlan`: `Operation`, `ConfiguredMode`, `RequestedMode`, `EffectiveMode` (CPU/CPU-GPU/GPU; `NONE` — відхилено), `Runnable`, `FallbackUsed`, `FallbackReasonCode`, `FallbackReason`, `SelectedBackend`, `SelectedDevice`, `Launch`, `AccelerationStatus`, `Diagnostics`, `CreatedAt`.
- `GpuExecutionResult`: `Status`, `BackendUsed`, `ModeUsed`, `Plan`, `FallbackUsed`, `FallbackReason`, `Error?`, `Attempts`, `Output?`, `DurationMs`.
- `IGpuExecutionHandler { string Backend; IReadOnlyList<string> Operations; GpuExecutionResult Execute(GpuExecutionRequest, GpuExecutionPlan); }` — єдиний інтерфейс обробника backend (CPU-обробник надає викликач; GPU-обробники — GPU-04+).
- `GpuFallbackDecision` (рішення Fallback Manager), `GpuModeChangeResult` (результат `/gpu mode`: попередній/новий режим, збережено/ні, шлях, помилка, план).
- `GpuModes.None = "NONE"`, `GpuBackends.None = "NONE"` (стан плану «виконання відхилено»); `GpuEngineStatus` розширено: `EffectiveModeReasonCode`, `EffectiveModeReason`, `GpuHandlers`.
- `GpuOperations.Parse` — розпізнавання назви операції (аліаси `llm`, `embedding`, `vector-search`, `image`, `audio`, `math`).

### 2.3. Планувальник (`src/Nomad.Chat/Gpu/GpuExecution.cs`, новий)

`GpuExecutionPlanner` (чисті функції, без обчислень і завантаження backend):

- режим запиту: запит → сесія → конфігурація → `CPU`; `NormalizeMode` (CPU/CPU-GPU/GPU/AUTO), `NormalizeGpuLayers` (`AUTO` або 0–999);
- **CPU**: GPU не використовується; операція має підтримуватися CPU backend (інакше `REJECTED`, `OPERATION_NOT_ON_CPU`);
- **GPU ENGINE вимкнено** (`enabled=false`): GPU-режими → fallback на CPU (`DISABLED`) або відхилення (`CPU_FALLBACK_DISABLED`, якщо `cpuFallback=false`); якщо операція не підтримується на CPU — відхилення (`OPERATION_NOT_ON_CPU`), навіть якщо fallback дозволено (ТЗ §5.6: повторне виконання на CPU лише коли безпечно);
- **AUTO**: оптимальний режим потребує GPU-виконання (GPU-04+) і даних benchmark (GPU-05) → у GPU-03 обирається CPU (`AUTO_CPU`, `FallbackUsed=false`) (ТЗ §4.4);
- **CPU-GPU / GPU**: `preferredBackend=CPU` → CPU (`PREFERRED_CPU`); інакше перевірка backend (`GetBackends`, кеш) → вибір кандидатів (`AUTO` — усі GPU backend, явний — лише вказаний) → придатний backend: статус підтримки `SUPPORTED`/`PARTIAL` (або `EXPERIMENTAL` за `allowExperimental=true`) **і** осередок матриці для операції; причини відмови: `NO_GPU_BACKEND`, `OPERATION_UNSUPPORTED`, `EXPERIMENTAL_NOT_ALLOWED`, `BACKEND_CHECK_PENDING`; вибір пристрою: `preferredDevice` (точний/частковий збіг) → перший GPU-пристрій → перший пристрій → `UNKNOWN`; без зареєстрованого GPU-обробника → `GPU_HANDLER_MISSING` → fallback на CPU або відхилення; з обробником → `EffectiveMode` = CPU-GPU/GPU, `Launch` з `gpuLayers` (запит → `gpuEngine.gpuLayers`) і параметрами моделі;
- `WithCpuFallback` — план CPU після збою GPU-обробника під час виконання.

### 2.4. Сервіс виконання, Fallback Manager, діагностичний CPU-обробник (`GpuExecution.cs`)

- `GpuExecutionService`: реєстр обробників (`RegisterHandler`, заміна за backend), `Plan`, `Execute`; послідовність: план → якщо `!Runnable` → `REJECTED` (0 спроб) → CPU-шлях або GPU-шлях; GPU-обробник викликається з тайм-аутом `gpuEngine.operationTimeoutMs` (перевищення → `GPU_EXECUTION_FAILED`), виняток/`FAILED` → fallback на CPU (`FALLBACK_OK`, 2 спроби) лише за `cpuFallback=true`, наявності CPU-обробника й підтримки операції на CPU; інакше `FAILED` з причиною; відсутній CPU-обробник у CPU-режимі → `FAILED` («CPU-обробник не надано»).
- Журнал `[gpu]`: початок виконання (режим запиту/фактичний, backend, пристрій, параметри запуску), fallback на CPU (код і причина), відхилення планом, помилка GPU-обробника, завершення (статус, backend, режим, спроби, тривалість, fallback/помилка). `system_events` (`kind="gpu"`, `source="gpu-engine"`): «Виконання операції <OP>: <STATUS>; backend <B>; режим <M>» з meta (operation, status, requestedMode, effectiveMode, backend, modeUsed, fallback, attempts, durationMs). Помилки журналювання не ламають виконання.
- `GpuCpuDiagnosticHandler` — службовий CPU-обробник для `/gpu exec`: підтверджує проходження через єдиний інтерфейс до CPU backend, не виконує LLM-інференсу (Output: `cpu-diagnostic: operation=…; modelId=…; …; LLM не запускався`).

### 2.5. Модуль, конфігурація, команди, статус, журнал

- `GpuModule`: `PlanExecution`, `Execute(request, cpuHandler)`, `RegisterHandler`, `RegisteredHandlers`; `SetMode(mode)` — явна зміна режиму власником: оновлює `gpuEngine.mode` у пам'яті, зберігає в `config/nomad.local.json` (базовий `config/nomad.json` і `enabled` не змінюються; без кореня — діє лише в процесі), журналює «Режим GPU ENGINE змінено власником: X → Y; збережено: …» і `system_events`; `GetStatus` формує `EffectiveMode`/причину з плану для `LLM_INFERENCE`.
- `NomadConfigLoader.SaveGpuEngineMode(localConfigPath, mode)` — атомарне оновлення лише `gpuEngine.mode` у локальному overlay зі збереженням інших ключів (напр., `api.authToken`).
- `/gpu mode` (поточний режим), `/gpu mode cpu|cpu-gpu|gpu|auto` (явна зміна; підтвердження, факт збереження, фактичний режим і причина; попередження, якщо `enabled=false` або виконання відхилятиметься), `/gpu exec [операція]` (діагностичне виконання через єдиний інтерфейс; типово `LLM_INFERENCE`); помилки аргументів → `ValidationFailed`; `/gpu status`, `/gpu info`, `/gpu backends`, `/gpu detect`, `/gpu help` оновлені під GPU-01–03.
- `/status` (компонент `gpu`): режим (налаштовано/фактично + причина), обробники виконання, виявлення, бібліотеки API, backend.
- Тексти `GpuTexts` (uk/ru/en): `Mode`, `ModeChanged`, `ModeUsage`, `ExecUsage`, `Execution`; оновлені `Status`, `Info`, `Backends`, `Help`.

## 3. Перевірки

### 3.1. Збірка

- `dotnet build Nomad.slnx -c Release --no-restore`: **PASS**, 0 попереджень, 0 помилок (перша повна збірка 61,94 с; наступні перезбірки — 0/0).
- Одне проміжне падіння збірки тестів (MSB3027: `Nomad.Chat.dll` зайнятий `testhost` від зупиненого повного прогону) — усунено після зупинки процесу; фінальна збірка чиста.

### 3.2. Автоматичні тести (xUnit, Release, тайм-аут 300 с на прогін)

| Прогін | Фільтр | Результат | Час | Лог |
|---|---|---|---|---|
| run1 | `GpuExecutionTests` | 35/37 (2 падіння очікувань тестів: `/gpu exec` без аргументу; тип пристрою в тесті вибору пристрою) | 7 с | `.tmp-gpu03/test-run1.log` |
| run2 (повтор) | `GpuExecutionTests` | 36/37 → 36/37 → **37/37 PASS** (почергово виправлено очікування для AUTO при `enabled=false` і назву операції в перевірці логу) | 7 с | `.tmp-gpu03/test-run2.log` |
| run3 | повний набір | **зупинено за тайм-аутом 300 с** (13 м 23 с, результату немає) | — | `.tmp-gpu03/test-run3-regression.log` |
| run4 | `Gpu*` | 104/104, але збірка не оновила `Nomad.Chat.dll` у `tests/…/bin` (файл був зайнятий) — прогін не зараховано | 55 с | `.tmp-gpu03/test-run4-gpu.log` |
| run5 | `Gpu*` (чиста збірка) | **104/104 PASS** (`GpuTests` 36 + `GpuBackendTests` 31 + `GpuExecutionTests` 37) | 43 с | `.tmp-gpu03/test-run5-gpu.log` |
| run6 | регресія: `Gpu|ConfigTests|ApiIntegrationTests|HelpTextTests` | **118/118 PASS** | 51 с | `.tmp-gpu03/test-run6-regression.log` |
| run7 | регресія: `MinimalChatTests|RootDiscoveryTests` | **13/13 PASS** | 1 м 18 с | `.tmp-gpu03/test-run7-chat.log` |

Новий `tests/Nomad.Tests/GpuExecutionTests.cs` — 37 випадків: планувальник (CPU без перевірки backend; відмова для операції поза CPU; пріоритет режиму запит → сесія → конфігурація; `DISABLED`; `CPU_FALLBACK_DISABLED`; `OPERATION_NOT_ON_CPU`; AUTO → CPU без fallback; `PREFERRED_CPU`; реалістичні backend → `NO_GPU_BACKEND`; `BACKEND_CHECK_PENDING`; відсутній конкретний backend; `EXPERIMENTAL_NOT_ALLOWED` / дозвіл з обробником і параметрами запуску; `GPU_HANDLER_MISSING`; `OPERATION_UNSUPPORTED` за матрицею; вибір пристрою AUTO/частковий/відсутній; нормалізація режимів/шарів; аліаси операцій), сервіс (CPU OK/без обробника/`FAILED`; планований fallback `FALLBACK_OK`; `REJECTED` без виклику обробника; GPU OK; збій/виняток/тайм-аут GPU-обробника → fallback; `cpuFallback=false` → `FAILED`; операція поза CPU → без fallback; заміна обробника), модуль (`SetMode` → `config/nomad.local.json` зі збереженням токена, статус, без кореня, `enabled=true` → причина `NO_GPU_BACKEND`, діагностичний CPU-обробник, реєстр обробників у статусі), тексти uk/ru/en, `/gpu mode` і `/gpu exec` у застосунку (збереження в локальний overlay, незмінність базового `config/nomad.json`, `system_events`, журнал, помилки аргументів, англійська відповідь).

### 3.3. Реальний запуск (ізольований корінь `.tmp-gpu03/real`, порт 8453)

`app/nomad.exe --root .tmp-gpu03/real`, послідовність команд: `/gpu mode`, `/gpu mode gpu`, `/gpu status`, `/gpu exec`, `/gpu exec image`, `/gpu backends`, `/gpu mode cpu-gpu`, `/gpu mode auto`, `/gpu mode cpu`, `/gpu exec llm`, `/gpu mode bad`, `/gpu exec bad`, `/gpu help`, `/exit`; exit 0 (`.tmp-gpu03/real-cli-out.log`).

- `/gpu mode`: `Увімкнено (gpuEngine.enabled): false`, режим конфігурації `CPU`, фактичний `CPU`, обробники не зареєстровано, режими `CPU | CPU-GPU | GPU | AUTO`, підказка `/gpu mode …`.
- `/gpu mode gpu`: «Режим GPU ENGINE змінено: CPU → GPU. Збережено: config/nomad.local.json (gpuEngine.mode). Фактичний режим: CPU — DISABLED: gpuEngine.enabled=false …», попередження про `enabled=false` (NOMAD не змінює його самостійно) і «GPU-шлях недоступний — обчислення виконуються на CPU (fallback)».
- `/gpu status`: «Режим (конфігурація): GPU», «Фактичний режим: CPU», «Обробники виконання: не зареєстровано», «Запитаний режим GPU не застосовано (код DISABLED): …».
- `/gpu exec` (режим GPU, `enabled=false`): `FALLBACK_OK`, запит GPU → фактичний CPU, backend CPU/CPU, пристрій CPU, параметри запуску `backend=CPU; device=CPU; gpuLayers=0; mode=CPU; operation=LLM_INFERENCE`, `Fallback: так (код: DISABLED)`, 1 спроба, 5 мс, `Результат: cpu-diagnostic: … LLM не запускався`, діагностика з причиною.
- `/gpu exec image`: `REJECTED`, фактичний режим `NONE`, backend `NONE`, `Fallback: ні (код: OPERATION_NOT_ON_CPU)`, «CPU не підтримує операцію IMAGE_PROCESSING…», 0 спроб.
- `/gpu backends`: перевірка 132 мс — `CPU=SUPPORTED, OPENCL=UNSUPPORTED (GPU-04+), VULKAN=NO_DRIVER, CUDA=NO_DRIVER, SYCL=NO_BACKEND`; матриця збережена в `GPU/Cache/compatibility-matrix.json`.
- `/gpu mode cpu-gpu` → `AUTO` → `CPU`: кожна зміна збережена; після `/gpu mode cpu` фактичний режим `CPU` без причини; `/gpu exec llm` → `OK`, `Fallback: ні (код: NONE)`, 1 спроба.
- `/gpu mode bad` / `/gpu exec bad`: помилки з підказкою («Невідомий режим…», «Невідома операція…»).
- Журнал `[gpu]` у `data/logs/nomad-20261226.log`: виявлення (34 мс), зміни режиму власником (4), початок/завершення виконання (FALLBACK_OK, REJECTED, OK), fallback `DISABLED`, відхилення `OPERATION_NOT_ON_CPU`, перевірка backend, вибір backend, ініціалізація CPU, збереження матриці.
- `system_events` (реальна БД): події «Режим GPU ENGINE змінено: …» і «Виконання операції …: …».
- `config/nomad.local.json` ізольованого кореня: `api.authToken` збережено, `gpuEngine.mode` оновлювався (фінально `CPU`); `config/nomad.json` ізольованого кореня = копія базового (відмінність лише `api.port` 8453).
- Процесів `nomad.exe` не залишилося; порт 8453 у `TIME_WAIT` (без LISTEN).

### 3.4. Робочий корінь і портативність

- `data/nomad.db` (`b00fe691…`), `config/nomad.local.json` (`fbfeb2b7…`), `config/nomad.json` (`eeca6003…`) — **без змін** (SHA-256 до/після збігаються).
- `app/` перепубліковано (self-contained win-x64 Release): **356 файлів, 123 816 428 Б**; `app/Nomad.Chat.dll` `f5999739…`, `app/Nomad.Core.dll` `d744aec8…`, `app/nomad.exe` `470780e8…` (`.tmp-gpu03/publish.log`).

## 4. Змінені файли

Нові:
- `src/Nomad.Chat/Gpu/GpuExecutionContracts.cs`
- `src/Nomad.Chat/Gpu/GpuExecution.cs`
- `tests/Nomad.Tests/GpuExecutionTests.cs`
- `docs/GPU-03.md`

Змінені:
- `src/Nomad.Chat/Gpu/GpuContracts.cs` (`GpuModes.None`, `GpuBackends.None`, поля `GpuEngineStatus`)
- `src/Nomad.Chat/Gpu/GpuBackendContracts.cs` (`GpuOperations.Parse`)
- `src/Nomad.Chat/Gpu/GpuModule.cs` (сервіс виконання, `SetMode`, `PlanExecution`/`Execute`/`RegisterHandler`, `GetStatus` з плану, журнал/події)
- `src/Nomad.Chat/Gpu/GpuTexts.cs` (GPU-01–03 тексти; `Mode`, `ModeChanged`, `ModeUsage`, `ExecUsage`, `Execution`)
- `src/Nomad.Chat/Gpu/GpuBackendManager.cs` (лише формулювання «GPU-04+», «поза обсягом поточного етапу»)
- `src/Nomad.Chat/ChatService.cs` (`/gpu mode`, `/gpu exec`, оновлений опис)
- `src/Nomad.Core/Configuration/NomadConfig.cs` (`NomadConfigLoader.SaveGpuEngineMode`)
- `src/Nomad.Api/SystemStatusService.cs` (деталі компонента `gpu`: режим/причина/обробники)
- `tests/Nomad.Tests/GpuBackendTests.cs` (одне очікування `GPU-03+` → `GPU-04+`)
- `app/` (перепубліковано)
- `GPU/INFO.md`, `docs/GPU-02.md` (приймання власником), `STATUS.md`, `BACKLOG.md`, `EVENT_LOG.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md`

Докази: `.tmp-gpu03/` (`test-run1.log`, `test-run2.log`, `test-run3-regression.log`, `test-run4-gpu.log`, `test-run5-gpu.log`, `test-run6-regression.log`, `test-run7-chat.log`, `publish.log`, `real-cli-out.log`, `real/`).

Примітка про процес: PRE-копії змінених файлів цього підетапу не створювалися (файли редагувалися безпосередньо; git у корені відсутній) — відхилення від звичної практики попередніх етапів, на результат не впливає.

## 5. Фінальний звіт NEQCS

- **IMPLEMENTED:** GPU-03 CPU-GPU Execution Mode — режими `CPU`/`CPU-GPU`/`GPU`/`AUTO` (типово `CPU`); єдиний інтерфейс виконання (`GpuExecutionRequest` → `GpuExecutionPlan` → `IGpuExecutionHandler` → `GpuExecutionResult`); планувальник вибору режиму/backend/пристрою з параметрами запуску (модель, формат, квантизація, контекст, `gpuLayers`); Fallback Manager (планований fallback і fallback під час виконання за помилки/винятку/тайм-ауту GPU-обробника; лише за `cpuFallback=true` і підтримки операції на CPU); тайм-аут GPU-обробника; `/gpu mode` (явна зміна режиму зі збереженням у `config/nomad.local.json`, без зміни базового `config/nomad.json` і `enabled`); `/gpu exec` (діагностичне виконання через CPU-обробник, LLM не запускається); поля режиму/причини/обробників у `/gpu status` і `/status`; журнал `[gpu]` і `system_events`; `GPU/INFO.md`. GPU-виконання, завантаження GPU backend, offloading LLM, benchmark не реалізовувалися (GPU-04+).
- **TESTED:** Release build 0/0; `GpuTests`+`GpuBackendTests`+`GpuExecutionTests` 104/104 PASS; регресія 118/118 + 13/13 PASS; реальний запуск `app/nomad.exe` в ізольованому корені (порт 8453): `/gpu mode` (CPU/CPU-GPU/GPU/AUTO зі збереженням), `/gpu status`, `/gpu exec` (`FALLBACK_OK`/`DISABLED`), `/gpu exec image` (`REJECTED`/`OPERATION_NOT_ON_CPU`), `/gpu exec llm` (`OK`), `/gpu backends`, помилки аргументів, журнал і `system_events`; робочі `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` без змін.
- **TEST RUNS:** 9 цільових xUnit-прогонів (run1 35/37; run2 ×3 → 37/37; run3 повний набір — зупинено за тайм-аутом; run4 104/104 на застарілому бінарнику — не зараховано; run5 104/104; run6 118/118; run7 13/13), 4+ збірки Release (усі фінальні 0/0), 2 публікації `app/`, 2 реальні прогони CLI в ізольованому корені (обидва exit 0; фінальний — на фінальному бінарнику, корінь перестворено). Перевищення ліміту 2–3 цільових прогонів на підетап сталося через ітеративне виправлення очікувань нових тестів (не дефектів продукту) і повтор після блокування файлу збірки; зафіксовано як процесне відхилення.
- **TIMEOUTS:** 1 — повний набір тестів (run3) перевищив ліміт 300 с і був зупинений без результату (13 м 23 с); заміщено цільовими регресійними прогонами run6 (118/118, 51 с) і run7 (13/13, 1 м 18 с). У продукті: тайм-аут GPU-обробника (`operationTimeoutMs`) реалізовано й перевірено тестом; перевірка backend наживо — 132 мс.
- **FIXED:** (1) `/gpu exec` без аргументу повертав помилку замість типової операції `LLM_INFERENCE` — виправлено в `ChatService`; (2) очікування тестів (тип пристрою в тесті вибору пристрою; AUTO при `enabled=false` → `DISABLED`; назва операції `IMAGE_PROCESSING` у перевірці логу) — виправлено в тестах; (3) застарілі формулювання GPU-02 («GPU-03+», «поза обсягом GPU-02») у `GpuBackendManager.cs` → «GPU-04+», «поза обсягом поточного етапу» (і оновлене очікування в `GpuBackendTests`); (4) `ModeChanged` не показує «GPU-шлях недоступний» для режиму AUTO. Дефектів продукту попередніх етапів не знайдено.
- **DEFERRED:** GPU-04+ (GPU-обробники виконання, завантаження/ініціалізація GPU backend OpenCL/Vulkan/CUDA, LLM GPU offloading, benchmark, планувальник навантаження, memory manager); фактичний вибір GPU backend і виконання на GPU не перевірялися на реальному підтримуваному GPU (усі GPU backend на цій машині `UNSUPPORTED`/`NO_DRIVER`/`NO_BACKEND`; гілки з `SUPPORTED`/`EXPERIMENTAL` перевірені лише підмінами в тестах); реальний тайм-аут GPU-обробника перевірено підміною (у продукті GPU-обробників немає); BL-89…BL-92 без змін; прибирання `.tmp-gpu01`, `.tmp-gpu02`, `.tmp-gpu03` — після приймання (BL-78).
- **BLOCKERS:** немає.
- **MINI-TASK:** `NO APPLICABLE DEFECTS` (відкриті BL-81/BL-67/BL-78/BL-84…BL-86/BL-89…BL-92 не є малими дефектами коду цього обсягу).
- **RESOURCE STATUS:** Windows 10.0.26300 x64, Intel(R) Core(TM) i3-4330TE CPU @ 2.40GHz (4 логічних ядра), Intel(R) HD Graphics 4600 (8086:0412, драйвер 20.19.15.4531), ~7,8 ГБ RAM; без адмінправ, без мережі, без встановлення драйверів/компонентів, без обчислень на GPU і без запуску LLM; усі дані — в корені NOMAD (`app/` 356 файлів, 123 816 428 Б; `.tmp-gpu03/`).
- **FINAL STATUS:** **IMPLEMENTED / READY FOR ACCEPTANCE** (не `ACCEPTED`; рішення за власником NOMAD). Наступний етап (GPU-04) не розпочинався.
