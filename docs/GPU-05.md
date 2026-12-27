# NOMAD AI GPU ENGINE — GPU-05: Hardware Benchmark

**Дата:** 2026-12-27 (UTC+02:00)
**Робочий корінь:** `D:\NOMAD AI CHAT\NOMAD`
**ТЗ:** `NOMAD AI GPU ENGINE — PROJECT SPECIFICATION.md` (GPU-05: Hardware Benchmark — порівняння CPU і CPU-GPU, вимірювання продуктивності, збереження результатів, профілі обладнання, рекомендація режиму; §9, §11, §12, §17)
**Стандарти:** `NOMAD AI — Adaptive Environment & Resource Policy`, NEQCS
**Попередній етап:** GPU-04 LLM GPU Offloading — **ACCEPTED** власником (2026-12-27).
**Статус:** **ACCEPTED** власником (2026-12-27).

> **Приймання власником (2026-12-27):** «Мій вердикт: реалізація відповідає заявленому обсягу GPU-05. Обмеження реального GPU-тестування чесно задокументовані. BL-100 варто залишити відкритим некритичним пунктом або усунути окремим точковим виправленням. Моє рішення ACCEPTED. GPU-06 можемо розпочинати.» BL-100 залишено відкритим некритичним пунктом; розпочато GPU-06 (Adaptive GPU Scheduler).

## 1. Міні-завдання

`MINI-TASK: PREVIOUS NON-CRITICAL DEFECTS` — розглянуто відкриті некритичні пункти, дотичні до модуля:
- **BL-99 (виявлено під час підготовки GPU-05, виправлено):** `GpuTexts.Info` (`/gpu info`) жорстко показував «фактично CPU» і текст «обчислення на GPU недоступні» незалежно від фактичного стану модуля. Виправлено: `Info(report, config, lang, GpuEngineStatus? status)` бере фактичний режим/статус прискорення зі стану модуля; `/gpu info` і `/gpu detect` передають `module.GetStatus()`. Текст для ненульового фактичного режиму — «Фактичний режим: … (деталі: /gpu status)».
- **BL-78 (тимчасові каталоги `.tmp-gpu*`)** — додано `.tmp-gpu05` (ізольований корінь реального запуску, логи тестів, probe), не видалявся; прибрати після приймання (junction `models`/`engines` не видаляти рекурсивно).
- **BL-93/BL-96 (реальний GPU-шлях UNVERIFIED)** — ураховано: benchmark-кандидат CPU-GPU перевірено підмінами й тимчасовими файлами; на машині без GPU-runtime llama.cpp реальний CPU-GPU-вимір лишається UNVERIFIED (див. §4).
- **BL-94/BL-95 (процесні)** — ураховано: усі реальні запуски виконувалися лише з явним `--root` в ізольованому корені; цільові прогони зафіксовано в `docs/TEST_RESULTS.md`.
- Новий некритичний пункт **BL-100** (обмеження benchmark): один запуск вимірює одну модель (типово найменшу сумісну chat-GGUF або вказану в `/gpu benchmark run <модель>`); рекомендація має інформаційний характер і не змінює конфігурацію власника автоматично.

## 2. Що реалізовано

### 2.1. Обсяг GPU-05

Реалізовано **апаратний benchmark GPU ENGINE**: ручний (`/gpu benchmark run [модель]`) запуск порівняння продуктивності LLM у режимах `CPU` і `CPU-GPU` на реальному `llama-server` (через наявний runtime), вимірювання часу завантаження моделі, часу до першого токена (TTFT), швидкості обробки промпту й генерації (tokens/s), споживання RAM (робочий набір/пік), оцінки VRAM із журналу `llama-server --verbose`, стабільності прогонів; збереження звіту в `GPU/Benchmarks/` і профілю в `GPU/Profiles/`; перевірка актуальності профілю (stale) за ключем компонент; рекомендація режиму (`CPU`/`CPU-GPU`) з причиною; відображення в `/gpu benchmark`, `/gpu status`, `/status` і журналах.

Не входило в обсяг: автоматичний запуск benchmark при старті (заборонено ТЗ; `benchmarkOnStartup` не використовується), автозастосування рекомендації до конфігурації, memory manager (GPU-06), завантаження GPU backend і GPU-обчислення (GPU-07+), benchmark embedding/інших операцій, завантаження моделей/runtime із мережі.

### 2.2. Конфігурація

`gpuEngine` (`src/Nomad.Core/Configuration/NomadConfig.cs`, `config/nomad.json`): додано `benchmarkContextSize` (типово 512, валідація 0–32768), `benchmarkRuns` (типово 2, 1–5), `benchmarkMaxTokens` (типово 32, 4–512). Наявні `benchmarkEnabled` (типово `true`), `benchmarkOnStartup` (типово `false`), `benchmarkTimeoutMs` (типово 300000) використовуються без змін.

### 2.3. Модель даних і планувальник (`src/Nomad.Chat/Gpu/GpuBenchmark.cs`, новий)

- Статуси: `PASS`, `PARTIAL`, `FAILED`, `TIMEOUT`, `SKIPPED`, `NOT_RUN`; стабільність: `STABLE`, `UNSTABLE`, `FAILED`, `NOT_MEASURED`; рекомендація: `CPU`, `CPU-GPU`, `UNKNOWN`.
- `GpuBenchmarkRequest` (`ModelQuery`, `ContextSize`, `Runs`, `MaxTokens`), `GpuBenchmarkSample` (прогін, успіх, TTFT, токени/швидкості промпту й генерації, загальний час, помилка), `GpuBenchmarkMeasurement` (режим, статус, код/причина, backend, пристрій, `gpuLayers`/шари, KV-cache, load/TTFT/prompt/generation/разом, RAM робоча/пікова, VRAM і її статус, стабільність, прогони, вибірки, fallback, нотатки), `GpuBenchmarkReport` (метадані платформи/CPU/GPU/драйвера/моделі/квантизації/архітектури/шарів/контексту/потоків/backend/версії рушія/runtime, виміри, рекомендація й причина, ключ і компоненти профілю, файл звіту), `GpuBenchmarkProfile`, `GpuBenchmarkView` (наявність профілю, актуальність, змінені компоненти, підсумок).
- `GpuBenchmarkPlanner`:
  - компоненти ключа профілю (9): `cpu`, `gpu`, `gpuDriver`, `backend`, `engineVersion`, `model`, `quantization`, `contextSize`, `threads`; `Key(components)` — SHA-256 від упорядкованих рядків `name=value\n`;
  - `EvaluateStaleness(profile, current)` — перелік компонентів, що змінилися (порожній = актуальний);
  - `EvaluateStability(samples, requestedRuns)` — `FAILED` (жодного успішного), `UNSTABLE` (менше успішних, ніж запитано, або розкид > 25 %), інакше `STABLE`;
  - `Recommend(cpu, cpuGpu)` — `CPU-GPU` лише якщо кандидат виміряний, стабільний і швидший за CPU; `CPU` — якщо CPU виміряний; `UNKNOWN` — якщо CPU не виміряний;
  - `ParseVramBytes(lines)` — розбір рядків `llama-server --verbose` виду `<dev> model|compute buffer size = N MiB` (пристрої `CPU*` ігноруються);
  - `Summary(profile, stale, changed)` — короткий підсумок для `/gpu status` і `/status`.

### 2.4. Сервіс `GpuBenchmarkService`

- Конструктор: `(NomadConfig, INomadLog, root, Func<GpuHardwareReport>, Func<LlmGpuOffloadRequest, LlmGpuLaunchPlan>, IGpuBenchmarkProbe, clock?, cpuName?, resourcesOverride?)`.
- `RunAsync` — одночасний запуск лише один (`SemaphoreSlim(1,1)`); тайм-аут — `gpuEngine.benchmarkTimeoutMs` (у модулі, 1000–600000 мс).
- Потік: `benchmarkEnabled=false` → `SKIPPED` без файлів і без запуску процесів; пошук runtime llama.cpp (`LlamaRuntimeLocator`); пошук chat-моделей (`.gguf` у `ai.modelsDirectories`/`models`, `GgufInspector`, відсіювання embedding/не-chat архітектур, `mmproj`/`-assistant`/`mtp`); вибір моделі (запит або типова — найменша сумісна); потоки з `ResourcePolicy` (з урахуванням `cpuLimitPercent`) або `Environment.ProcessorCount`; контекст — `benchmarkContextSize`, обмежений 64–32768 і `ContextLength` моделі; прогони 1–5; `max_tokens` 4–512.
- Кандидат `CPU`: запит `CpuRequest(ctx, GpuModes.Cpu)` → `planCandidate` → `IGpuBenchmarkProbe`.
- Кандидат `CPU-GPU`: запит `RequestedMode=CPU-GPU` (у копії політики `Enabled=true`, `CpuFallback=true`, без зміни конфігурації); якщо план не `Runnable` або `GpuLayers<=0` — вимір `SKIPPED` із кодом причини плану (або `NO_GPU_LAYERS`), без запуску процесу.
- Виміри: медіани успішних вибірок (TTFT, prompt tok/s, generation tok/s, load, total, RAM/пік); VRAM: `NOT_APPLICABLE` для `gpuLayers=0`, `MEASURED` за розібраними буферами, інакше `NOT_MEASURED`.
- Збереження: `GPU/Benchmarks/benchmark-yyyyMMdd-HHmmss-fff.json` (зберігається останні 20 звітів), і за статусу `PASS`/`PARTIAL` та відомої рекомендації — `GPU/Profiles/benchmark-<key>.json`.
- `GetView()` — останній профіль за часом зміни; актуальність обчислюється наживо (повторний пошук версії рушія, квантизації/контексту моделі, потоків) і повертає змінені компоненти.

### 2.5. Проба `LlamaGpuBenchmarkProbe`

Запускає `llama-server` з планом кандидата (`LlamaLaunchOptions`: `-ngl`, `-dev`, `-ctk/-ctv`, `--verbose` для розбору VRAM), прогрів (1) і виміряні прогони через SSE (`stream=true`, `temperature=0.0`): TTFT — перший непорожній `delta.content`, `timings` останнього чанка (`prompt_n`, `prompt_per_second`, `predicted_n`, `predicted_per_second`); на кожен прогін — власний тайм-аут (`benchmarkTimeoutMs/4`, 10–120 с); `LoadTimeMs` — час до `/health`; RAM — `WorkingSet64`/`PeakWorkingSet64` процесу; у `finally` процес зупиняється. Помилки й тайм-аути повертаються як результат виміру, не як виняток.

### 2.6. Інтеграція

- `src/Nomad.Ai/LlamaRuntime.cs`: `LlamaServerProcess` отримав `LineObserver` (подія рядка журналу), `WorkingSetBytes`, `PeakWorkingSetBytes`; `BuildArguments(..., verbose=false)` додає `--verbose`; `StartAsync(..., launch, verbose, lineObserver)`.
- `src/Nomad.Chat/Gpu/GpuModule.cs`: `IGpuBenchmarkProbe? benchmarkProbe`, `Func<string>? cpuName`; `RunBenchmarkAsync` (тайм-аут, журнал `[gpu]` «GPU-05: …», подія `system_events` `kind=gpu`, `source=benchmark` зі статусом/рекомендацією/моделлю), `GetBenchmark()`, `PlanBenchmarkCandidate` (копія політики `Enabled=true`, `CpuFallback=true`), заповнення `BenchmarkSummary`/`RecommendedMode`/`BenchmarkProfileStale` у `GetStatus()`.
- `src/Nomad.Chat/Gpu/GpuContracts.cs`: `GpuEngineStatus.BenchmarkSummary`, `RecommendedMode`, `BenchmarkProfileStale`.
- `src/Nomad.Chat/Gpu/GpuTexts.cs`: `Info` з фактичним станом (BL-99), статус «GPU-01–05», рядки «Рекомендований режим (benchmark)» і підсумок benchmark, `BenchmarkView`, `BenchmarkReport` (заголовок `NOMAD GPU BENCHMARK`, параметри, виміри, «Результат: Рекомендований режим: …»), `BenchmarkUsage`; help/backends/інформаційні тексти оновлено до GPU-01–05 з `/gpu benchmark [run] [модель]`.
- `src/Nomad.Chat/ChatService.cs`: `/gpu benchmark` (останній профіль), `/gpu benchmark run [модель]` (запуск, `IsError` для `FAILED`/`TIMEOUT`), невідомі аргументи — підказка; `/gpu info`/`/gpu detect` передають стан модуля.
- `src/Nomad.Api/SystemStatusService.cs`: компонент `gpu` — текст GPU-01–05 і підсумок benchmark (лише вручну).
- `src/Nomad.Core/Configuration/NomadConfig.cs`: поля й валідація benchmark-параметрів.

## 3. Що перевірено

- Release build `Nomad.slnx -c Release --no-restore` (SDK 10.0.405): **PASS**, 0 попереджень, 0 помилок.
- Новий `tests/Nomad.Tests/GpuBenchmarkTests.cs` — 15 тестових випадків: планувальник (ключ/актуальність, стабільність, рекомендація, `ParseVramBytes`), сервіс CPU-only зі збереженням звіту й профілю та підсумком у `GetView`, сервіс CPU-GPU (швидший кандидат → рекомендація `CPU-GPU`; застарівання після зміни `BenchmarkContextSize`), вимкнений benchmark → `SKIPPED` без файлів, відсутній runtime/модель → `FAILED`, збій проби → `FAILED`/`UNKNOWN`, `GpuModule.RunBenchmarkAsync` з підмінами (fake backend manager Vulkan + fake probe) → `PASS`/`CPU-GPU`, статус і текст `/gpu benchmark`, тайм-аут модуля → `TIMEOUT`, тексти трьох мов, `/gpu benchmark` без runtime → `FAILED` з «runtime llama.cpp не знайдено» і «Рекомендований режим: UNKNOWN», необов'язковий `--verbose` у `BuildArguments`.
- Оновлено очікування в `GpuExecutionTests` (заголовок «GPU-01–05», наявність `/gpu benchmark`) і `GpuTests` (деталь `/status` містить `GPU-01–05` і `Benchmark:`).
- Цільові прогони xUnit (тайм-аут 300 с): run1 `Gpu*` — 141/142 (1 падіння очікування тесту: очікувалось `contextSize=512`, виправлено тест), run2 `GpuBenchmarkTests` — **15/15 PASS** (6 с), run3 `Gpu*|ConfigTests|LocalAiTests` — **154/154 PASS** (1 м 4 с). Деталі — `docs/TEST_RESULTS.md`.
- Публікація `app/` (self-contained win-x64 Release): 356 файлів, 124 105 208 Б; `app/Nomad.Chat.dll` `3601ceee8ed52ac9…`, `app/nomad.exe` `470780e8b466ade4…`.
- **Реальний запуск** `app/nomad.exe --root .tmp-gpu05/real` (ізольований корінь, порт 8455, `config/nomad.local.json`: `gpuEngine.enabled=true`, `mode=GPU`; `models`/`engines` — junction на робочі каталоги; `config/nomad.json` — робоча копія з новими benchmark-полями):
  - `LLM: READY` (Qwen3.5-0.8B Q4_K_M, 532 517 120 Б, архітектура qwen35, 24 шари; CPU AMD Athlon 3000G; GPU AMD Radeon Vega 3 + NVIDIA GeForce GT 710; llama.cpp `version: 1.2.0-dev (build 13368, commit 7b923e60a)`);
  - `/gpu status` (до запуску): фактичний режим `CPU`, прискорення `NOT_IMPLEMENTED`, `Benchmark: не виконувався`;
  - `/gpu benchmark run`: статус `PASS`, тривалість 7145 мс; **CPU**: `PASS`, gpuLayers 0/24, завантаження 2117 мс, TTFT 191 мс, промпт 4 ток / 40.2 tok/s, генерація **26.1 tok/s** (32 ток), RAM робочий набір 876.3 МБ, VRAM не застосовується, стабільність `STABLE` (2/2 прогони: 25.06 і 27.08 tok/s); **CPU-GPU**: `SKIPPED (GPU_RUNTIME_NOT_COMPATIBLE)` — сумісний GPU-runtime llama.cpp відсутній; **Рекомендований режим: CPU**;
  - збережено `GPU/Benchmarks/benchmark-20261227-124106-067.json` (усі поля звіту) і `GPU/Profiles/benchmark-c6da2e09b93e3fa4….json` (ключ `c6da2e09b93e3fa4`, 9 компонентів);
  - `/gpu benchmark`: профіль актуальний, «Рекомендований режим: CPU», «CPU: 26.1 tok/s; CPU-GPU: SKIPPED»; `/gpu status` (після): «Рекомендований режим (benchmark): CPU», рядок `Benchmark: … профіль актуальний`; `/gpu help`: довідка GPU-01–05 з `/gpu benchmark [run] [модель]`;
  - залишкових процесів `nomad.exe`/`llama-server.exe` немає; `data/nomad.db` (`7eb09a64…`), `config/nomad.local.json` (`fbfeb2b7…`), `config/nomad.json` (`7cb7eb4a…`) основного кореня — без змін (SHA-256 до/після збігаються).
  - Примітка процесу: перші два запуски CLI в ізольованому корені завершилися одразу — у `config/nomad.local.json` не було `api.authToken`, тому `GET /api/settings` отримав 401; після додавання локального токена (як у `.tmp-gpu04/real`) запуск відбувся штатно. На продукт не впливає.

## 4. Обмеження та статуси

- **Реальний CPU-GPU-вимір не перевірено на обладнанні (UNVERIFIED):** на цій машині немає сумісної GPU-збірки llama.cpp (лише CPU `b13368-cpu-x64`), тому кандидат `CPU-GPU` у реальному запуску `SKIPPED (GPU_RUNTIME_NOT_COMPATIBLE)`; шлях CPU-GPU (план → проба → рекомендація «GPU лише якщо швидше») перевірено підмінами й тимчасовими файлами. [BL-96, BL-93]
- Benchmark вимірює одну модель за запуск; типова — найменша сумісна chat-GGUF. [BL-100]
- Рекомендація має інформаційний характер: конфігурація власника (`gpuEngine.enabled/mode`) не змінюється; `AUTO` і надалі повертає CPU (`AUTO_CPU`) до окремого рішення щодо застосування рекомендації.
- Ключ профілю включає 9 компонентів; зміна інших параметрів (напр. `benchmarkRuns`, `max_tokens`) не робить профіль застарілим.
- VRAM визначається лише за рядками буферів `llama-server --verbose`; за відсутності таких рядків — `NOT_MEASURED` (для CPU-only — `NOT_APPLICABLE`).
- **BLOCKERS:** критичних блокерів немає; реальний GPU-шлях — UNVERIFIED (не блокує приймання коду; потребує GPU-runtime).
- **RESOURCE STATUS:** адаптивні; benchmark не запускається при старті й лише на вимогу; лімітів CPU/RAM не додано; моделі/runtime не завантажувалися; `data/` основного кореня не змінювалася.

## 5. Файли

Нові:
- `src/Nomad.Chat/Gpu/GpuBenchmark.cs`
- `tests/Nomad.Tests/GpuBenchmarkTests.cs`
- `docs/GPU-05.md`

Змінені:
- `src/Nomad.Ai/LlamaRuntime.cs` (`LineObserver`, `WorkingSetBytes`, `PeakWorkingSetBytes`, `--verbose`, `StartAsync(..., launch, verbose, lineObserver)`)
- `src/Nomad.Core/Configuration/NomadConfig.cs` (`benchmarkContextSize`, `benchmarkRuns`, `benchmarkMaxTokens` + валідація)
- `config/nomad.json` (нові benchmark-поля `gpuEngine`)
- `src/Nomad.Chat/Gpu/GpuContracts.cs` (`BenchmarkSummary`, `RecommendedMode`, `BenchmarkProfileStale`)
- `src/Nomad.Chat/Gpu/GpuModule.cs` (`RunBenchmarkAsync`, `GetBenchmark`, `PlanBenchmarkCandidate`, події benchmark, поля стану)
- `src/Nomad.Chat/Gpu/GpuTexts.cs` (`Info` з фактичним станом — BL-99; тексти GPU-01–05, `BenchmarkView`, `BenchmarkReport`, `BenchmarkUsage`)
- `src/Nomad.Chat/ChatService.cs` (`/gpu benchmark [run] [модель]`, передача стану в `/gpu info`/`/gpu detect`)
- `src/Nomad.Api/SystemStatusService.cs` (компонент `gpu`: GPU-01–05, підсумок benchmark)
- `tests/Nomad.Tests/GpuExecutionTests.cs`, `tests/Nomad.Tests/GpuTests.cs` (очікування)
- `app/` (перепубліковано)
- `STATUS.md`, `BACKLOG.md`, `EVENT_LOG.md`, `GPU/INFO.md`, `docs/TEST_RESULTS.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`

Докази: `.tmp-gpu05/` (`real/` — ізольований корінь зі звітом і профілем, `real-cli-out.log`, `commands.txt`, `pre-run-hashes.txt`, `test_gpu05_1..3.log`, `probe/`).
