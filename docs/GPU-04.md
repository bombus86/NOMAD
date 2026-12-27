# NOMAD AI GPU ENGINE — GPU-04: LLM GPU Offloading

**Дата:** 2026-12-27 (UTC+02:00)
**Робочий корінь:** `D:\NOMAD AI CHAT\NOMAD`
**ТЗ:** `NOMAD AI GPU ENGINE — PROJECT SPECIFICATION.md` (GPU-04: LLM GPU Offloading — інтеграція LLM Engine з GPU ENGINE, сумісні GGUF/llama.cpp runtime, повний/частковий/CPU-only offload, контроль пам'яті, малі моделі ≤1B Q4, повернення на CPU; §7, §7.5, §11.2, §12, §17)
**Стандарти:** `NOMAD AI — Adaptive Environment & Resource Policy`, NEQCS
**Попередній етап:** GPU-03 CPU-GPU Execution Mode — **ACCEPTED** власником (2026-12-27, «GPU-03 приймаю. Продовжуй GPU-04»).
**Статус:** **ACCEPTED** власником (2026-12-27, «GPU-04: LLM GPU Offloading приймаю. Продовжувати завдання поки не потрібно.»).

> **Приймання власником (2026-12-27):** «GPU-04: LLM GPU Offloading приймаю. Продовжувати завдання поки не потрібно.» GPU-05…GPU-10 не розпочинати до окремого розпорядження власника.

## 1. Міні-завдання

`MINI-TASK: PREVIOUS NON-CRITICAL DEFECTS` — розглянуто відкриті некритичні пункти, дотичні до модуля:
- BL-93 (GPU-шлях GPU-03 перевірено лише підмінами) — у GPU-04 додано тести планувальника/модуля/сервісу з підмінами й тимчасовими файлами runtime; реальний GPU-offload на обладнанні лишається UNVERIFIED (див. BLOCKERS), тому пункт не закрито, а оновлено.
- BL-94 (процесне: надмірна кількість тестових прогонів) — ураховано: цільові прогони GPU-04 виконувалися з фіксацією очікувань до запуску; фактична кількість прогонів і відхилення зафіксовані в `docs/TEST_RESULTS.md`.
- BL-78 (тимчасові каталоги `.tmp-gpu*`) — додано `.tmp-gpu04` (ізольований корінь реального запуску й логи), не видалявся; прибрати після приймання.
Інших підтверджених малих дефектів коду в межах ТЗ не виявлено; `NO APPLICABLE DEFECTS` для виправлень продукту.

## 2. Що реалізовано

### 2.1. Обсяг GPU-04

Реалізовано **LLM GPU Offloading для сумісних GGUF-рушіїв llama.cpp**: контракт «LLM Engine → GPU ENGINE» із запитом (модель, формат, квантизація, архітектура, контекст, кількість шарів/ембеддинг із GGUF-заголовка, розмір моделі, вільна RAM, бажаний runtime, режим, `gpuLayers`, `kvCacheType`, `ForceCpu`) і планом запуску (фактичний режим, backend, пристрій, аргумент `-dev`, `gpuLayers`, тип KV-cache, сумісний runtime, причина fallback, діагностика). Реалізовано повний/частковий/CPU-only offload, автоматичний і ручний розрахунок `gpuLayers`, контроль пам'яті пристрою та спільної RAM інтегрованих GPU, пошук сумісного GPU-runtime llama.cpp у portable-каталогах, передачу параметрів у `llama-server` (`-ngl`, `-dev`, `-ctk`, `-ctv`), повернення на CPU за помилки/збою/відсутності runtime, відображення фактичного плану в стані AI/статусах.

Не входило в обсяг: реальне завантаження GPU-backend і виконання обчислень (GPU-07+), benchmark і вибір «GPU лише якщо швидше» (GPU-05 — тому режим `AUTO` поки повертає CPU з кодом `AUTO_CPU`), memory manager (GPU-06), embedding/інші операції на GPU, встановлення драйверів/завантаження компонентів із мережі, hidden-параметри (усі застосовані параметри видимі в плані, стані AI та діагностиці).

### 2.2. Контракти (`Nomad.Ai`, без залежності від `Nomad.Chat`)

- `src/Nomad.Ai/LlmGpuOffloadContracts.cs` (новий):
  - `LlmGpuFallbackCodes`: наявні коди + нові `GPU_RUNTIME_NOT_COMPATIBLE`, `INSUFFICIENT_GPU_MEMORY`, `LAYER_COUNT_UNKNOWN`, `GPU_LAYERS_ZERO`;
  - `LlmGpuOffloadRequest`, `LlmGpuLaunchPlan` (`Runnable`, `Mode`, `RequestedMode`, `Backend`, `Device`, `DeviceArgument`, `GpuLayers`, `GpuLayersSetting`, `TotalLayers`, `KvCacheType`, `RuntimePath`, `AccelerationStatus`, `FallbackUsed`, `FallbackReasonCode/Reason`, `Error`, `LaunchParameters`, `Diagnostics`, `CreatedAt`);
  - `ILlmGpuOffloadPlanner.PlanLlmLaunch(request)`;
  - `AiGpuLaunchInfo` (`Cpu()`, `FromPlan()`) — фактичний стан GPU-запуску для `LocalAiState`/API/текстів;
  - `LlamaLaunchOptions` (`GpuLayers`, `DeviceArgument`, `KvCacheType`, `CpuOnly`).
- `src/Nomad.Core/Errors/NomadError.cs`: `NomadErrorCodes.AiGpuUnavailable = "NOMAD_AI_GPU_UNAVAILABLE"` (запуск відхилено планом GPU ENGINE, напр. `cpuFallback=false`).
- `src/Nomad.Core/Configuration/NomadConfig.cs`: `GpuEngineConfig.KvCacheType` (типово `"AUTO"`), валідація списку `AUTO/f32/f16/bf16/f8_e4m3/q8_0/q4_0/q4_1/iq4_nl/q5_0/q5_1`; `GpuExecutionPolicy.KvCacheType`.

### 2.3. Планувальник і контроль пам'яті (`src/Nomad.Chat/Gpu/GpuLlmOffload.cs`, новий)

- `GpuLlmRuntimeLocator.FindForBackend/FindAll/LibraryNames`: пошук лише за наявністю файлів (без запуску процесів, сканування дисків і мережі). Кандидати: каталог вибраного LLM Engine runtime та суміжні підкаталоги його батьківського каталогу; portable-корені `engines/llama.cpp`, `runtime/llama.cpp`, `tools/llama.cpp` (корінь і підкаталоги). Потрібні `llama-server(.exe)` і бібліотека `ggml-{cuda,vulkan,opencl,sycl}` (`.dll/.so/.dylib`). Наявність файлів ≠ доказ працездатності; фактичний запуск і fallback перевіряють це.
- `GpuLlmMemoryPlanner.Plan`: консервативна верхня оцінка:
  - вага шарів = `ModelSizeBytes / LayerCount`;
  - KV-cache на шар = `2 × ContextSize × EmbeddingLength × bytes_per_element` (`AUTO`→f16=2 Б; q8_0=1.0625; q4_0/iq4_nl=0.5625; q4_1=0.625; q5_0=0.6875; q5_1=0.75; f8_e4m3=1; f32=4; bf16=2);
  - службові буфери 64 MiB; резерв пристрою `max(64 MiB, 10%)`;
  - для інтегрованого GPU бюджет = `min(device memory, AvailableRamBytes)` (або доступна RAM, якщо пам'ять пристрою невідома);
  - `AUTO`: потребує відомих `LayerCount`, `EmbeddingLength`, розміру моделі й бюджету, інакше `LAYER_COUNT_UNKNOWN` / `INSUFFICIENT_GPU_MEMORY`; `gpuLayers=0` → `GPU_LAYERS_ZERO`; ручне значення обмежується кількістю шарів і бюджетом (якщо бюджет відомий), інакше позначається «не перевірено»;
  - невідомий `kvCacheType` → `AUTO` із приміткою в нотатках/діагностиці.
- `GpuLlmOffloadPlanner.Plan(request, policy, backends, runtimeMatches, clock)`:
  - `CPU` → CPU-only без перевірки backend; `enabled=false` → fallback `DISABLED` або відмова (`CPU_FALLBACK_DISABLED`); `ForceCpu` після збою → CPU з `GPU_EXECUTION_FAILED` (або відмова, якщо fallback заборонено); `AUTO` → CPU (`AUTO_CPU`, без GPU-бенчмарку GPU-05); `preferredBackend=CPU` → `PREFERRED_CPU`;
  - перевірка backend ще не виконувалася → `BACKEND_CHECK_PENDING`; відсутній backend → `NO_GPU_BACKEND`; матриця не підтримує `LLM_INFERENCE` → `OPERATION_UNSUPPORTED`; `EXPERIMENTAL` без `allowExperimental` → `EXPERIMENTAL_NOT_ALLOWED`;
  - backend, чий API підтверджено (`AVAILABLE`), вважається придатним для `LLM_INFERENCE` у GPU-04 лише за наявності сумісного GPU-runtime llama.cpp (у діагностиці фіксується, що статус GPU-02 `UNSUPPORTED` не враховує GPU-04);
  - вибраний backend → пошук runtime; відсутній → fallback `GPU_RUNTIME_NOT_COMPATIBLE` (з переліком очікуваних бібліотек); невідомі шари → `LAYER_COUNT_UNKNOWN`; план пам'яті не `Ok` → `INSUFFICIENT_GPU_MEMORY`;
  - `GPU` з `gpuLayers=AUTO` вимагає повного розміщення (інакше fallback із порадою `CPU-GPU` або ручного `gpuLayers`); часткове розміщення → фактичний режим `CPU-GPU`; `CPU-GPU` → частковий/повний offload; ручний `gpuLayers` дозволяє частковий offload і в режимі `GPU`;
  - `-dev` передається лише якщо `preferredDevice` схожий на токен llama.cpp (`Vulkan0`, `CUDA0`, `SYCL0`, `OpenCL0`, `GPU0`, `CPU0`); інакше llama.cpp обирає пристрій типово, що фіксується в діагностиці;
  - `Runnable=false` лише коли fallback заборонено (`cpuFallback=false`); тоді план містить `Error` і код причини;
  - `LaunchParameters`: `backend`, `mode`, `device`, `deviceArgument`, `gpuLayers`, `layersOnCpu`, `contextSize`, `quantization`, `modelFormat`, `kvCacheType`, `runtime`; `Diagnostics` — покрокові пояснення українською; `CreatedAt` — час плану.

### 2.4. `GpuModule` (`src/Nomad.Chat/Gpu/GpuModule.cs`)

- `GpuModule : ILlmGpuOffloadPlanner`; `PlanLlmLaunch` виконує перевірку backend (лише для не-CPU запитів при `enabled=true`), знаходить runtime-збіги, будує план, пише журнал `[gpu]` «GPU-04: …» і подію `system_events` (`kind=gpu`, `source=llm-offload`) для ненульового запиту режиму.
- `GetStatus` формує `LlmOffloadSummary`; `AccelerationStatus = PARTIAL` і `AccelerationImplemented = true` — лише коли є придатний GPU backend (API `AVAILABLE` або статус підтримки) і знайдено сумісний GPU-runtime llama.cpp; інакше `NOT_IMPLEMENTED` (наявність runtime без backend або backend без runtime не дає `PARTIAL`). Backend Discovery Report залишається з `AccelerationStatus = NOT_IMPLEMENTED`.
- `GpuTexts`: статус показує `Прискорення GPU: PARTIAL/IMPLEMENTED` і рядок `LLM GPU offload: …`; оновлено тексти `/gpu status`, `/gpu help`, `/gpu mode`, тексти звіту backend; заголовки, які перевіряють наявні тести (`GPU-01–03` для status/mode/exec), збережено.
- `SystemStatusService` (компонент `gpu` у `/status`): формулювання GPU-01–04, додає `LlmOffloadSummary`.

### 2.5. Інтеграція LLM Engine (`Nomad.Ai`)

- `LlamaRuntime.cs`: `LlamaServerProcess.BuildArguments(modelPath, port, contextSize, threads, apiKey, launch)` — чиста функція; завжди передає `-ngl N` (типово `0` — CPU-only, поведінка базового llama.cpp збережена); `-dev` і `-ctk/-ctv` — лише коли `GpuLayers>0` і тип KV-cache не `AUTO`; `StartAsync(..., launch = null)`; `LlamaServerProcess` зберігає `LaunchOptions`/`GpuLayers`.
- `LocalAiService.cs`:
  - `GpuPlanner` (`ILlmGpuOffloadPlanner?`, підключається в `NomadApplication` як `localAi.GpuPlanner = gpu`); якщо планувальника немає — CPU-only; виняток планувальника → CPU-fallback план із причиною (LLM не блокується);
  - `EnsureStarted` формує `LlmGpuOffloadRequest` з каталогу моделі, GGUF-заголовка (архітектура, кількість блоків/шарів, `embedding_length`), розміру файлу, контексту, доступної RAM, runtime LLM Engine, режиму/`gpuLayers`/`kvCacheType`; план з `Runnable=false` → `LocalAiException(AiGpuUnavailable)`; старт `llama-server` з `LlamaLaunchOptions` плану;
  - після помилки GPU-запуску (`GpuLayers>0`) — один повторний запуск на CPU з `ForceCpu=true` і фіксацією причини; падіння процесу під час GPU-запуску також запам'ятовується, наступний запуск цієї моделі примусово CPU; якщо `cpuFallback=false`, виняток повертається;
  - `LocalAiState.Gpu` / `AiCurrentModelResponse.Gpu` (`AiGpuLaunchInfo?`); `_launchInfo` скидається при зупинці/падінні;
  - тексти статусу/старту (`ChatTexts`, `Nomad.Chat/ChatTexts.cs`) показують фактичний режим, backend, `gpuLayers`/шари, KV-cache, runtime і причину fallback.
- `NomadApplication.cs`: зв'язування `localAi.GpuPlanner = gpu`.

### 2.6. Конфігурація

`gpuEngine`: `enabled=false`, `mode="CPU"`, `preferredBackend="AUTO"`, `preferredDevice="AUTO"`, `cpuFallback=true`, `allowExperimental=false`, `gpuLayers="AUTO"`, `kvCacheType="AUTO"`,`operationTimeoutMs`, `maxConcurrentOperations=1` тощо. `kvCacheType` валідується (`AUTO` або дозволений llama.cpp тип). Драйвери/компоненти не встановлювалися, мережа не використовувалася.

## 3. Що перевірено

- Release build `Nomad.slnx -c Release --no-restore`: **PASS**, 0 попереджень, 0 помилок (проміжна помилка компіляції `Math.Min` усунена; усі наступні збірки 0/0).
- Новий `tests/Nomad.Tests/GpuOffloadTests.cs` — 19 тестових випадків: планувальник пам'яті (AUTO/повний, частковий, недостатня пам'ять, ручне обмеження, нуль/невідомі шари/невідома пам'ять/невідомий KV, інтегрований GPU), пошук runtime у тимчасових каталогах, усі гілки планувальника (CPU, disabled, AUTO, немає runtime, GPU повний, CPU-GPU частковий, GPU з частковим fallback, ручні шари/`-dev`, інтегрований GPU, ForceCpu, відсутні шари, PreferredCpu, runtime без сумісної бібліотеки), аргументи `llama-server`, `GpuModule.PlanLlmLaunch` + `GetStatus PARTIAL` + журнал, відсутність runtime → CPU/NOT_IMPLEMENTED, інтеграція `LocalAiService` (метадані запиту, `AiGpuUnavailable`).
- Цільові прогони xUnit (тайм-аут 300 с): див. `docs/TEST_RESULTS.md`; фінальний `GpuOffloadTests|GpuExecutionTests|GpuBackendTests|GpuTests|LocalAiTests` — **132/132 PASS** (50 с).
- Публікація `app/` (self-contained win-x64 Release): 356 файлів, 123 905 684 Б.
- Реальний запуск `app/nomad.exe --root .tmp-gpu04/real` (ізольований корінь, порт 8454, `gpuEngine.enabled=true`): `DETECTED` — 2 GPU (AMD Radeon(TM) Vega 3 Graphics; NVIDIA GeForce GT 710); `OPENCL=UNSUPPORTED`, `VULKAN=UNSUPPORTED`, `CUDA=UNSUPPORTED`, `SYCL=NO_BACKEND` (API OPENCL/VULKAN/CUDA `AVAILABLE`); `/gpu mode gpu` збережено; `/gpu status`: `LLM GPU offload: GPU backend … доступний, але сумісний GPU-runtime llama.cpp не знайдено … запуск LLM — CPU-only`, фактичний режим CPU (`NO_GPU_BACKEND`); `/gpu exec` → `FALLBACK_OK`; `/gpu backends` → матриця, GPU-01–04 текст; `/ai status` — LLM не налаштовано. Процесів не залишилося.
- **Інцидент під час перевірки:** перший запуск `app/nomad.exe` виконано без `--root` (робочий каталог ізольованого кореня не визначив корінь), тому застосунок відкрив основний корінь `D:\NOMAD AI CHAT\NOMAD`: змінено `gpuEngine.mode` у `config/nomad.local.json` (відновлено з резервної PRE-копії `.tmp-01g3/pre-backup/nomad.local.json`, SHA-256 `fbfeb2b7…` збігається), додано 6 службових записів `system_events` у `data/nomad.db` (видалено точково; логічний стан: 69 записів, `max(id)=69`; байтовий SHA-256 файлу відрізняється через перезапис сторінок SQLite), створено/оновлено журнал `data/logs/`. Користувацькі дані не змінювалися. Надалі запускати CLI лише з явним `--root`. [BL-95]

## 4. Обмеження та статуси

- **Реальний GPU-offload не перевірено на обладнанні (UNVERIFIED):** на цій машині немає сумісної GPU-збірки llama.cpp (наявний лише CPU `b13368-cpu-x64`, без `ggml-{vulkan,cuda,opencl,sycl}`), а backend-проби дають `UNSUPPORTED`/`NO_BACKEND`; тому фактичний GPU-запуск моделі, продуктивність і реальний OOM-fallback перевірені лише підмінами/тимчасовими файлами. Перевірити на машині з GPU-runtime llama.cpp (GPU-05/07). [BL-96]
- Режим `AUTO` до появи benchmark (GPU-05) повертає CPU (`AUTO_CPU`) — свідомо, без вигаданого прискорення.
- Відповідність назв пристроїв API і токенів llama.cpp (`Vulkan0`/`CUDA0`…) — евристика; за невідповідності `-dev` не передається, рішення фіксується в діагностиці. [BL-97]
- **BLOCKERS:** реальний GPU-offload на обладнанні — UNVERIFIED (не блокує приймання коду; потребує GPU-runtime). Критичних блокерів немає.
- **RESOURCE STATUS:** адаптивні; типовий CPU-only-режим збережено; лімітів CPU/RAM не додано; `data/` (крім службових записів інциденту), моделі, runtime не завантажувалися.

## 5. Файли

Нові:
- `src/Nomad.Ai/LlmGpuOffloadContracts.cs`
- `src/Nomad.Chat/Gpu/GpuLlmOffload.cs`
- `tests/Nomad.Tests/GpuOffloadTests.cs`
- `docs/GPU-04.md`

Змінені:
- `src/Nomad.Ai/LlamaRuntime.cs` (`BuildArguments`, `LaunchOptions`, `GpuLayers`, `StartAsync(launch)`)
- `src/Nomad.Ai/LocalAiContracts.cs` (`LocalAiState.Gpu`, `AiCurrentModelResponse.Gpu`)
- `src/Nomad.Ai/LocalAiService.cs` (планувальник, `ForceCpu`-fallback, стан GPU-запуску, журнал)
- `src/Nomad.Api/NomadApplication.cs` (`localAi.GpuPlanner = gpu`)
- `src/Nomad.Api/SystemStatusService.cs` (текст компонента `gpu`)
- `src/Nomad.Chat/ChatTexts.cs` (рядки GPU-запуску в статусі/старті AI)
- `src/Nomad.Chat/Gpu/GpuContracts.cs` (`GpuAccelerationStatuses.Partial/Implemented`, `LlmOffloadSummary`)
- `src/Nomad.Chat/Gpu/GpuExecution.cs` (`GpuExecutionPolicy.KvCacheType`, `PickDevice internal`)
- `src/Nomad.Chat/Gpu/GpuModule.cs` (`ILlmGpuOffloadPlanner`, `PlanLlmLaunch`, статус/підсумок, події)
- `src/Nomad.Chat/Gpu/GpuTexts.cs` (тексти GPU-04, help/status/mode/backends)
- `src/Nomad.Core/Configuration/NomadConfig.cs` (`kvCacheType`, валідація)
- `src/Nomad.Core/Errors/NomadError.cs` (`AiGpuUnavailable`)
- `tests/Nomad.Tests/GpuTests.cs` (очікування деталей `/status`), `tests/Nomad.Tests/GpuExecutionTests.cs` (заголовок help GPU-01–04)
- `app/` (перепубліковано)
- `docs/GPU-03.md`, `GPU/INFO.md`, `STATUS.md`, `BACKLOG.md`, `EVENT_LOG.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md`

Докази: `.tmp-gpu04/` (`real/`, `real-cli-out.log`, `dbpeek/` — тимчасовий інструмент перевірки SQLite для інциденту).
