# NOMAD ВІ 2.1 — STATUS

## 2026-12-27 — NOMAD AI GPU ENGINE: GPU-08 Knowledge & Vector Computing

**ACCEPTED власником (2026-12-27; критичних зауважень немає).** «Я не бачу підстав вимагати ще одного повного аудиту або додаткового прогону тестів. Обсяг реалізації відповідає етапу. Але важливо не плутати готовність інтеграції з підтвердженим прискоренням на реальному обладнанні. Приймаю GPU-08 (ACCEPTED), залишивши BL-103 відкритим до перевірки на придатному GPU. Можеш починати GPU-09.» GPU-01–GPU-08 **ACCEPTED** власником; GPU-08 розпочато на розпорядження власника («Розпочинаємо GPU-08.»), прийнято з BL-103 у відкритому backlog; розпочато GPU-09 (Image & Audio Computing). BL-103, BL-102, BL-101, BL-100 залишаються відкритими, додано BL-103. Реалізовано GPU-08 (ТЗ §17, §8.1/§8.2, §11.3): контракт планування embeddings у `Nomad.Ai` (`EmbeddingGpuOffloadRequest` → `EmbeddingGpuLaunchPlan`, `IEmbeddingGpuPlanner`, `EmbeddingLaunchOptions`, `EmbeddingGpuFallbackCodes`); `GpuEmbeddingPlanner` (перевикористовує правила `GpuLlmOffloadPlanner`; `AUTO` для embeddings → CPU); EMBEDDING ENGINE (`LocalEmbeddingProvider`) — `GpuPlanner`, план запуску `llama-server --embedding` (`-ngl N`, `-dev`, `-ctk/-ctv`, `--pooling mean --embd-normalize 2`), відхилення GPU-режиму за `cpuFallback=false`, одноразовий повтор на CPU (`ForceCpu`, `-ngl 0`) за помилки GPU-запуску, `Gpu` у стані провайдера/сервісу/API, `EmbeddingServerProcess.BuildArguments`; `GpuModule` реалізує `IEmbeddingGpuPlanner`, `PlanEmbeddingLaunch` (журнал `[gpu]`, `system_events kind=gpu source=knowledge`), `GetKnowledgeReport()`/`SaveKnowledgeReport()` → `GPU/Reports/knowledge-<UTC>.json` (операції `EMBEDDINGS`, `KB_INDEXING`, `VECTOR_SEARCH`, `VECTOR_COMPARE`; статуси `GPU_READY`/`CPU`/`CPU_FALLBACK`/`NOT_CONFIGURED`), `KnowledgeSummary` у `/gpu status`; команда `/gpu knowledge [report]` (uk/ru/en); оновлені `/gpu help`, `/gpu status`, `/gpu backends`, `/gpu mode`, `/gpu info` (GPU-01–08, залишок GPU-09) і компонент `gpu` у `/status`. Векторний пошук/порівняння векторів — CPU (GPU-обробник `VECTOR_SEARCH` не зареєстровано). Release build 0/0; цільові xUnit: `Gpu|ConfigTests` **227/227 PASS** (1 м 5 с; новий `GpuKnowledgeTests` — 28), після виправлення застарілих текстів `Gpu` **220/220 PASS** (1 м); реальний запуск `app/nomad.exe --root .tmp-gpu08/real` (порт 8420, `enabled=true`, `mode=GPU`, `embedding.modelPath` на EmbeddingGemma 2, `engines/llama.cpp` — junction; перша спроба — `NOMAD_CONFIG_NOT_FOUND` через відсутній `config/nomad.json` у фікстурі, виправлено копією базового конфіга): Intel HD Graphics 4600, `OPENCL=UNSUPPORTED`, `VULKAN=NO_DRIVER`, `CUDA=NO_DRIVER`, `SYCL=NO_BACKEND`, GPU-runtime `VULKAN`; `/embedding status` → `READY`, модель Embeddinggemma 2 (24 шари, Q4_K_M, 175.7 МБ), runtime `engines/llama.cpp/windows-vulkan/llama-server.exe`; `/gpu knowledge` → план `CPU` (запит `GPU`), `gpuLayers 0/24`, fallback `GPU_RUNTIME_NOT_COMPATIBLE`, `EMBEDDINGS`/`KB_INDEXING` → `CPU_FALLBACK`, `VECTOR_SEARCH`/`VECTOR_COMPARE` → `CPU` (`NO_GPU_BACKEND`); `/gpu knowledge report` → `GPU/Reports/knowledge-20261227-212338-837.json` (9 868 Б); `/gpu status` → рядок Knowledge & Vector Computing; журнал `[gpu] GPU-08: оцінка Knowledge & Vector Computing: …`; `system_events` — 3 події; залишкових процесів немає; хеші `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` основного кореня без змін; `app/` перепубліковано. Реальний GPU offload embeddings — **UNVERIFIED** (немає GPU з придатним драйвером; BL-103). Міні-завдання: `NO APPLICABLE DEFECTS`. [Звіт](docs/GPU-08.md).

---

## 2026-12-27 — NOMAD AI GPU ENGINE: GPU-07 Legacy GPU Support

**ACCEPTED власником (2026-12-27; критичних зауважень немає).** GPU-01–GPU-07 **ACCEPTED** власником; GPU-07 розпочато на розпорядження власника («Перевір статус та продовжи його виконання»), прийнято зі збереженням BL-102, BL-101 і BL-100 у відкритому backlog («Приймаю GPU-07 зі збереженням BL-102, BL-101 і BL-100 у відкритому backlog. … Розпочинаємо GPU-08.»); додаткових аудитів і повторних повних прогонів не вимагалося; розпочато GPU-08 (Knowledge & Vector Computing). Реалізовано GPU-07: каталог 11 цільових поколінь (ТЗ §3.1/§3.2, §17) — Intel HD 2000/3000, HD 2500/4000, HD 4200–4600/Iris 5100–5200, HD 500–630/UHD 600–630, UHD 710, NVIDIA GT 440/520, GTX 550 Ti, GTX 650/650 Ti, GTX 750/750 Ti, GT 710, GT 1030 — з офіційними OpenCL/Vulkan/CUDA, шляхом LLM, вердиктом, задокументованою причиною, PCI ID і шаблонами назв (межі слова), джерелами; `GpuLegacyAssessor` — чиста оцінка виявлених пристроїв за фактичною перевіркою API і наявністю сумісного GPU-runtime llama.cpp (Vulkan ≥ 1.2 для ggml-vulkan, CUDA compute ≥ 5.0 для сучасних ggml-cuda, OpenCL LLM-backend відсутній); вердикти `CONFIRMED` (лише за реального виміру), `POSSIBLE`, `NEEDS_RUNTIME`, `UNSUPPORTED`, `UNVERIFIED`; `GpuModule.GetLegacyReport()/SaveLegacyReport()`, команда `/gpu legacy [report]`, звіт `GPU/Reports/legacy-<UTC>.json`, журнал `[gpu]` і `system_events` (`kind=gpu`, `source=legacy`), оновлені `/gpu help`, `/gpu status` і компонент `gpu` у `/status` (GPU-01–07). Обчислень на GPU не додано; конфігурація не змінюється. Release build 0/0; `GpuLegacyTests` (42) + `Gpu*`/`ConfigTests` → **201/201 PASS** (1 м 2 с); реальний запуск `app/nomad.exe --root .tmp-gpu07/real` (порт 8457, `enabled=true`, `mode=AUTO` у локальному overlay, `engines/llama.cpp` — junction): Intel HD Graphics 4600 (8086:0412), драйвер 20.19.15.4531; `OPENCL=AVAILABLE` (1.2, 20 CU, 1.59 GB), `VULKAN=NO_DRIVER` (ICD не зареєстровано), `CUDA=NO_DRIVER`, `SYCL=NO_BACKEND`; GPU-runtime llama.cpp — знайдено `VULKAN`; `/gpu legacy` → сімейство «Intel HD Graphics 4200–4600 / Iris 5100–5200» (`pci-id`), шлях LLM `NONE`, вердикт **`UNSUPPORTED (NO_LLM_PATH)`**; `/gpu legacy report` → `GPU/Reports/legacy-20261227-210019-249.json` (17 921 Б, 1 пристрій, 11 сімейств); залишкових процесів немає, `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` основного кореня без змін (SHA-256 збігаються), `app/` перепубліковано. Документальні вердикти `POSSIBLE` для поколінь без реального виміру — новий некритичний пункт BL-102; BL-100/BL-101 лишаються відкритими; міні-завдання: `NO APPLICABLE DEFECTS`. [Звіт](docs/GPU-07.md).

## 2026-12-27 — NOMAD AI GPU ENGINE: GPU-06 Adaptive GPU Scheduler

**ACCEPTED власником (2026-12-27; критичних зауважень немає).** GPU-06 використовує актуальний benchmark-профіль конкретних моделі й квантизації; CPU-GPU вибирається лише при виміряному прирості не нижче `autoMinGainPercent` (типово 5%). На GT 710 Vulkan offload реально виміряно: CPU 25.8 tok/s, GPU 5.8 tok/s, 24/24 GPU-шари, 599.8 MB VRAM; benchmark PASS/STABLE 2/2 рекомендував CPU. `/gpu scheduler` підтвердив `AUTO_PROFILE_CPU`. Виправлено передачу пам'яті з іншого API для тієї самої карти, коли Vulkan її не повідомляє. Release build — PASS (0/0); цільові GPU/config тести — **159/159 PASS**. GPU-04 повторно перевіряє backend/runtime/пам'ять; OOM fallback лишається неперевіреним на реальному обладнанні (BL-101), який не блокує приймання та залишається відкритим. BL-96 закрито, BL-100 лишено відкритим. GPU-07 не розпочинати до окремого розпорядження власника. [Звіт](docs/GPU-06.md).

## 2026-12-27 — NOMAD AI GPU ENGINE: GPU-05 Hardware Benchmark

**ACCEPTED власником (2026-12-27)** («Мій вердикт: реалізація відповідає заявленому обсягу GPU-05. Обмеження реального GPU-тестування чесно задокументовані. BL-100 варто залишити відкритим некритичним пунктом або усунути окремим точковим виправленням. Моє рішення ACCEPTED. GPU-06 можемо розпочинати.»). GPU-01–GPU-05 **ACCEPTED** власником; GPU-05 розпочато на розпорядження власника («Перевір статус виконання. Та продовжи його»); BL-100 залишено відкритим некритичним пунктом; розпочато GPU-06 (Adaptive GPU Scheduler). Реалізовано GPU-05: ручний benchmark `/gpu benchmark run [модель]` — порівняння `CPU` і `CPU-GPU` на реальному `llama-server` (план кандидата через `ILlmGpuOffloadPlanner` у копії політики без зміни конфігурації), вимірювання часу завантаження, TTFT, швидкості промпту й генерації (tokens/s), RAM (робочий набір/пік), VRAM із `llama-server --verbose`, стабільності (розкид ≤25 %, 2 прогони + прогрів); `GpuBenchmarkPlanner` (9 компонентів ключа профілю → SHA-256, актуальність/застарівання, стабільність, рекомендація `CPU-GPU` лише якщо виміряно, стабільно й швидше; інакше `CPU`/`UNKNOWN`), `GpuBenchmarkService` (одночасний запуск один, збереження `GPU/Benchmarks/benchmark-*.json` — останні 20, `GPU/Profiles/benchmark-<key>.json`, `GetView` з живим перерахунком застарівання), `LlamaGpuBenchmarkProbe` (SSE `timings`, TTFT, тайм-аути, зупинка процесу); `gpuEngine.benchmarkContextSize=512`, `benchmarkRuns=2`, `benchmarkMaxTokens=32` з валідацією; `/gpu benchmark` (останній профіль), `/gpu status` (рекомендований режим, підсумок benchmark), `/status`, `/gpu help`; `LlamaServerProcess` — `LineObserver`, `WorkingSetBytes`, `PeakWorkingSetBytes`, `--verbose`. Benchmark ніколи не запускається при старті; рекомендація не змінює конфігурацію. Release build 0/0; новий `GpuBenchmarkTests` (15) + `Gpu*`/`ConfigTests`/`LocalAiTests` → **154/154 PASS** (1 м 4 с); реальний запуск `app/nomad.exe --root .tmp-gpu05/real` (порт 8455, `enabled=true`, `mode=GPU`): `/gpu benchmark run` → `PASS` (7145 мс), CPU `PASS` — завантаження 2117 мс, TTFT 191 мс, генерація **26.1 tok/s**, RAM 876.3 МБ, `STABLE` 2/2; CPU-GPU `SKIPPED (GPU_RUNTIME_NOT_COMPATIBLE)`; **рекомендовано CPU**; звіт і профіль збережено, профіль актуальний, `/gpu status` і `/gpu benchmark` відображають результат; залишкових процесів немає, `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` основного кореня без змін; `app/` перепубліковано (356 файлів, 124 105 208 Б). Реальний CPU-GPU-вимір — **UNVERIFIED** (немає GPU-збірки llama.cpp) [BL-96]; міні-завдання: BL-99 виправлено (`/gpu info` показує фактичний режим/статус прискорення), BL-78/BL-93/BL-94/BL-95 ураховано, BL-100 — новий некритичний пункт. [Звіт](docs/GPU-05.md).

---

## 2026-12-27 — CHAT-DIAG-01: Діагностика й виправлення маршрутизації NOMAD CHAT

**IMPLEMENTED / READY FOR ACCEPTANCE** (рішення за власником; `ACCEPTED` не оголошено). Першопричина: дубльована евристика намірів у `ChatService` (`IsDeterministicIntent` і `BaseReply` мали дві копії перевірок), де `IsCapabilitiesIntent` через `IdentityIntentRegex` об'єднував ідентичність (`Ти хто?`, `Привіт! Ти хто?`, `Who are you?`) з можливостями, а `IsGreeting` спрацьовував лише для повідомлення, що цілком складається з привітання. Через це `Привіт! Ти хто?` потрапляло в гілку можливостей і повертало `Доступно зараз:` + повний каталог. Виправлення: новий єдиний `src/Nomad.Chat/ChatIntentClassifier.cs` (поділ на речення, явні пріоритети, uk/ru/en, регістр/пробіли/пунктуація/розмовні формулювання; інтенти `greeting`, `identity`, `capabilities`, `help`, `help_offer`, `thanks`, `farewell`, `apology`, `confirm`, `negate`, `repeat`, `version`, `model`, `status`, `arithmetic`, `time`, `memory_refusal`, `memory_recall`, `clarify`); `IsDeterministicIntent` делегує класифікатору, `BaseReply` — `switch` за наміром; підключено `ChatTexts.Identity/Apology/HelpOffer/Greeting(lang, llmStatus)` і `UnknownAnswer(..., llmStatus)`; `Orchestrator` маршрутизує `identity` → `SystemInfo`, `apology`/`help_offer` → `BaseReply`; оновлено `Fix21Tests` і додано `tests/Nomad.Tests/ChatDiag01Tests.cs`. Release build 0/0; цільові xUnit: `ChatDiag01Tests|Fix21Tests|HelpTextTests|Stabilization01Tests` **140/140 PASS** (3 м 12 с), `OrchestratorTests|ApiIntegrationTests|TranslationTests` **87/87 PASS** (1 м 54 с), `MinimalChatTests|ChatDiag01Tests.Classifier` **99/99 PASS** (56 с); run1 — 1 TIMEOUT (тестовий прогін, перероблено), run4 — 1 падіння очікування (виправлено пріоритет `capabilities` > `identity`). Реальний `app/nomad.exe chat --root .tmp-chat-diag-01/real` без LLM (`LLM: NOT CONFIGURED`): усі 10 рядків таблиці ТЗ, `/help`, `/capabilities`, мовні варіанти uk/en — PASS, `Привіт! Ти хто?` → коротка ідентичність без каталогу. Реальний CLI з локальною Qwen3.5-0.8B (`.tmp-chat-diag-01/real-llm`, `LLM: READY`): локальні інтенти лишилися `base`, складний запит пішов до LLM, `/ai stop` зупинив процес; робота з LLM також перевірена `FakeLlm`-тестами (0 викликів для локальних інтентів, передача складного запиту, збій → базова відповідь + `LlmNotice`, відновлення). `app/` перепубліковано (356 файлів, 123 936 312 Б). Робочі `config/`, `data/` не змінювалися. Міні-завдання: `NO APPLICABLE DEFECTS`. [Звіт](docs/CHAT-DIAG-01.md).

---

## 2026-12-27 — CLI-CHAT-01: Conversation Role & Prompt Formatting

**ACCEPTED власником (2026-12-27)** («Приймаю»). Точкове виправлення CLI: запрошення введення користувача `nomad> ` → `Ви> `; префікс відповідей асистента `NOMAD> ` винесено в єдину константу `CliRenderer.AssistantPrefix` і залишено єдиною точкою виведення відповідей (`CliRenderer.PrintAssistantReply`). Змінено лише `src/Nomad.Cli/Program.cs` і `src/Nomad.Cli/CliRenderer.cs`; ChatService, LLM Runtime, історія, команди, API, WEB Chat і локалізація не змінювалися. Команди й надалі друкують системний результат окремо (без `NOMAD>`); `Ви>` ніколи не додається до відповідей NOMAD і не дублює введення користувача. Release build 0/0; цільові xUnit `MinimalChatTests|HelpTextTests` — **15/15 PASS** (53 с). Реальний запуск `app/nomad.exe --root .tmp-cli-chat-01/…` (окремі ізольовані корені, без змін робочих `config/` і `data/`): базовий режим без LLM (арифметика, можливості, `/status`, `/search`, українська й англійська), база знань (`Що таке цикл?`, `Why use unit tests?`), відповідь локальної LLM (Qwen3.5-0.8B), багаторядкова відповідь, відповідь після помилки LLM (MANUAL без вибраної моделі → базова відповідь із `[LlmNotice]`), `/ai models`, `/gpu status`. У всіх виводах `Ви>`/`NOMAD>` присутні, старого `nomad>` немає (0 збігів). `app/` перепубліковано (356 файлів, 123 908 308 Б). Міні-завдання: `NO APPLICABLE DEFECTS` (BL-93/BL-94/BL-95/BL-78 — не діючі дефекти поточного модуля). Наступні виправлення чи підетапи не розпочинати без окремого розпорядження власника. [Звіт](docs/CLI-CHAT-01.md).

---

## 2026-12-27 — NOMAD AI GPU ENGINE: GPU-04 LLM GPU Offloading

**ACCEPTED власником (2026-12-27)** («GPU-04: LLM GPU Offloading приймаю. Продовжувати завдання поки не потрібно.»). GPU-01, GPU-02 (2026-12-26), GPU-03 і GPU-04 (2026-12-27) **прийнято власником (ACCEPTED)**; GPU-04 розпочато після приймання GPU-03. Наступні етапи GPU-05…GPU-10 не розпочиналися й очікують окремого розпорядження власника. Реалізовано GPU-04: інтеграція LLM Engine ↔ GPU ENGINE (`ILlmGpuOffloadPlanner`, `LlmGpuOffloadRequest` → `LlmGpuLaunchPlan`: режим, backend, пристрій, `-dev`, `gpuLayers`, KV-cache, сумісний runtime, причина fallback, діагностика); пошук сумісного GPU-runtime llama.cpp у portable-каталогах (лише наявність файлів); контроль пам'яті (вага шарів + KV-cache + буфери; інтегрований GPU — спільна RAM); автоматичний/ручний `gpuLayers` із обмеженням бюджетом; повний/частковий/CPU-only offload; режими `CPU`/`CPU-GPU`/`GPU`/`AUTO` (AUTO до GPU-05 → CPU, `AUTO_CPU`); fallback на CPU за відсутності runtime/пам'яті/помилки запуску (`ForceCpu`, одноразовий повтор на CPU, фіксація падіння GPU-запуску); `-ngl/-dev/-ctk/-ctv` у `llama-server`; `gpuEngine.kvCacheType` з валідацією; `LocalAiState.Gpu`/`AiCurrentModelResponse.Gpu`; `LLM GPU offload` і `PARTIAL` у `/gpu status` та `/status` лише за наявності придатного backend і сумісного GPU-runtime; журнал `[gpu]` і `system_events` (`llm-offload`). Release build 0/0; новий `GpuOffloadTests` (19) + `Gpu*`/`LocalAiTests` → **132/132 PASS** (50 с, тайм-аут 300 с не перевищено); реальний запуск `app/nomad.exe --root .tmp-gpu04/real` (порт 8454): GPU виявлено (AMD Radeon Vega 3, NVIDIA GeForce GT 710), backend OPENCL/VULKAN/CUDA=UNSUPPORTED, SYCL=NO_BACKEND, сумісний GPU-runtime llama.cpp відсутній → `LLM GPU offload: … не знайдено`, фактичний CPU, `/gpu mode gpu` збережено, `/gpu exec` → `FALLBACK_OK`. Реальний GPU-offload на обладнанні — **UNVERIFIED** (немає GPU-збірки llama.cpp); перевірено підмінами й тимчасовими файлами. Інцидент першого запуску без `--root` (основний корінь): `config/nomad.local.json` відновлено з PRE-копії (`fbfeb2b7…`), 6 службових записів `system_events` видалено (логічний стан 69 записів; байтовий хеш SQLite інший) — [BL-95]; `app/` перепубліковано (356 файлів, 123 905 684 Б). Міні-завдання: `NO APPLICABLE DEFECTS` (BL-93/BL-94/BL-78 ураховано). [Звіт](docs/GPU-04.md).

---

## 2026-12-26 — NOMAD AI GPU ENGINE: GPU-03 CPU-GPU Execution Mode

**ACCEPTED власником (2026-12-27)** («GPU-03 приймаю. Продовжуй GPU-04»). GPU-01 і GPU-02 **прийнято власником (ACCEPTED, 2026-12-26)**; GPU-03 розпочато після приймання GPU-02. Реалізовано GPU-03: режими `CPU`, `CPU-GPU`, `GPU`, `AUTO` (типово `CPU`); єдиний інтерфейс виконання (`GpuExecutionRequest` → `GpuExecutionPlan` → `IGpuExecutionHandler` → `GpuExecutionResult`); планувальник (`GpuExecutionPlanner`: режим запит → сесія → конфігурація, вибір GPU backend за матрицею сумісності, вибір пристрою, параметри запуску, причини fallback/відхилення — 12 кодів); Fallback Manager (планований fallback і fallback під час виконання за помилки/винятку/тайм-ауту GPU-обробника; лише за `cpuFallback=true` і підтримки операції на CPU); тайм-аут GPU-обробника (`operationTimeoutMs`); `/gpu mode [cpu|cpu-gpu|gpu|auto]` (явна зміна власником, збереження в `config/nomad.local.json`, `gpuEngine.mode`; базовий `config/nomad.json` і `enabled` не змінюються); `/gpu exec [операція]` (діагностичне виконання через єдиний інтерфейс із CPU-обробником, LLM не запускається); поля режиму/причини/обробників у `/gpu status` і `/status`; журнал `[gpu]` і `system_events`. Прискорення GPU — `NOT_IMPLEMENTED`; GPU-обробники не зареєстровані; GPU-04+ не реалізовувалися. Release build 0/0; `GpuTests`+`GpuBackendTests`+`GpuExecutionTests` 104/104 PASS, регресія 118/118 і 13/13 PASS; реальний запуск `app/nomad.exe` у `.tmp-gpu03/real` (порт 8453): `/gpu mode gpu` → збережено, фактичний CPU (`DISABLED`), `/gpu exec` → `FALLBACK_OK`, `/gpu exec image` → `REJECTED` (`OPERATION_NOT_ON_CPU`), `/gpu exec llm` → `OK`; повний набір тестів перевищив ліміт 300 с і був зупинений (1 TIMEOUT), заміщено цільовими регресійними прогонами. `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` без змін; `app/` перепубліковано (356 файлів, 123 816 428 Б). Міні-завдання: `NO APPLICABLE DEFECTS`. [Звіт](docs/GPU-03.md).

---

## 2026-12-26 — NOMAD AI GPU ENGINE: GPU-02 Backend Discovery

**ACCEPTED власником (2026-12-26)** («Якщо немає критичних зауважень, тоді я приймаю GPU-02. І можеш тоді розпочинати наступний етап — GPU-03: CPU-GPU Execution Mode.»). Реалізовано GPU-02: виявлення backend (CPU, OpenCL, Vulkan, CUDA, SYCL), перевірка API (факти файлу/реєстру + реальне опитування OpenCL `clGetPlatformIDs`/`clGetDeviceIDs`/`clGetDeviceInfo` і Vulkan `vkEnumerateInstanceVersion`/`vkCreateInstance`/`vkEnumeratePhysicalDevices`; CUDA-гілка за наявності `nvcuda.dll`), 8 статусів підтримки ТЗ §6.6, локальна матриця сумісності 5 backend × 6 операцій (30 осередків), Backend Manager (кеш, ізоляція помилок, вибір backend, ініціалізація CPU, shutdown), команда `/gpu backends`, оновлений `/gpu detect`, backend-поля в `/gpu status` і `/status`, збереження `GPU/Cache/compatibility-matrix.json`, журнал `[gpu]` і `system_events`. Прискорення GPU — `NOT_IMPLEMENTED`; вибраний backend — CPU; GPU-03+ не реалізовувалися. Release build 0/0; `GpuTests`+`GpuBackendTests` 67/67 PASS, регресія 90/90 PASS; реальний запуск `app/nomad.exe` у `.tmp-gpu02/real` (порт 8452): CPU=SUPPORTED, OPENCL=UNSUPPORTED (API AVAILABLE, OpenCL.dll 3.0.6.0, пристрої Intel HD Graphics 4600 GPU і Core i3-4330TE CPU), VULKAN=NO_DRIVER (loader 1.3.300.0, 4 розширення, `VK_ERROR_INCOMPATIBLE_DRIVER`), CUDA=NO_DRIVER (`nvcuda.dll` відсутня), SYCL=NO_BACKEND; вибрано CPU; матриця збережена (16 263 Б). `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` без змін; `app/` перепубліковано (356 файлів, 123 741 596 Б). Міні-завдання: `NO APPLICABLE DEFECTS`. [Звіт](docs/GPU-02.md).

---

## 2026-12-26 — NOMAD AI GPU ENGINE: GPU-01 Hardware Detection

**IMPLEMENTED / READY FOR ACCEPTANCE** (рішення за власником; `ACCEPTED` не оголошено). Реалізовано лише виявлення графічного обладнання (GPU-01): реєстр дисплейних адаптерів Windows → виробник, назва, PCI ID, тип (евристика), архітектура (таблиця PCI ID, інакше `UNKNOWN`), драйвер, заявлена пам'ять, наявність `OpenCL.dll`/`vulkan-1.dll`/`nvcuda.dll` (лише факт файлу); звіт `GpuHardwareReport`, команди `/gpu info|status|detect|report|help`, секція конфігу `gpuEngine` (типово `enabled=false`, `mode=CPU`), компонент `gpu` у `/status`, автоматичне виявлення на старті, журнал `[gpu]` і `system_events` (`kind=gpu`), каталог `GPU/` з `INFO.md`. Прискорення GPU — `NOT_IMPLEMENTED`; фактичний режим завжди `CPU`; GPU-02+ не реалізовувалися (§23 специфікації). Release build 0/0; `GpuTests` 36/36 PASS, цільова регресія 61/61 PASS; реальний запуск `app/nomad.exe` в ізольованому корені `.tmp-gpu01/real` (порт 8451): `DETECTED` — Intel(R) HD Graphics 4600, PCI 8086:0412, драйвер 20.19.15.4531, 1.00 GB заявленої пам'яті, `OPENCL=PRESENT`, `VULKAN=PRESENT`, `CUDA=ABSENT`, режим CPU; `/gpu report` → `GPU/Reports/hardware-20261226-130742-334.json`. `data/nomad.db` і `config/nomad.local.json` без змін; `config/nomad.json` — лише додано секцію `gpuEngine`; `app/` перепубліковано (356 файлів, 123 659 400 Б). Міні-завдання: `NO APPLICABLE DEFECTS`. [Звіт](docs/GPU-01.md).

---

## 2026-12-26 — доопрацювання: адаптивний резерв RAM як попередження

**ACCEPTED** (рішення власника NOMAD, 2026-12-26; завдання закрито). На вимогу власника резерв RAM (3 % або явний) більше не блокує запуск: якщо модель уміщується у фактично вільну RAM за оцінкою, запуск дозволено з попередженням, а відмова можлива лише за фактичної нестачі; помилка завантаження повідомляється як фактична. Змінено `LocalAiService.cs` (`BudgetMb`/`CheckResources` — `CanStart` лише за фактичним браком RAM), `AdaptiveResourceManager.cs` (`FitsWithoutReserve`, пояснення), `LocalEmbeddingProvider.cs`, `EmbeddingService.cs`, `ResourceAdaptiveTests.cs` (17/17 PASS, 1 м 2 с). Release build 0/0 (37,03 с), `app/` перепубліковано. Браузерний сценарій зі скриншота (вільно 891 МБ, прогноз 178 МБ < 240 МБ): до запуску — «можна» з попередженням «це попередження, не заборона: запуск дозволено…», після «Запустити» — **`LOADED`** Qwen3.5-0.8B (CPU-only, 4 потоки). Повний набір тестів не повторювався. [Звіт](docs/RESOURCE-LEGACY-LIMITS.md).

---

## 2026-12-26 — усунення застарілих ресурсних обмежень

**ACCEPTED** (рішення власника NOMAD, 2026-12-26; завдання закрито). Прибрано жорсткий ліміт CPU 50 % (Job Object rate control), обов'язковий резерв RAM 20 %, заборону запуску моделі через <20 % RAM після завантаження та примусовий `LOW_RESOURCE`; `resources` типово `AUTO / 100 / 0 / 0` (адаптивні 3 % RAM, 1–2 GiB диска, повне використання CPU). UI показує фактичне навантаження CPU і загальний/зайнятий/доступний обсяг RAM, оцінку пам'яті моделі та прогноз залишку. BL-79 закрито: резерв диска `FsOps` узгоджено з адаптивною політикою 1–2 GiB замість 16 МБ. Release build 0/0; цільові тести 64/64 PASS (фінальний прогін); реальний запуск Qwen3.5-0.8B в ізольованому корені `.tmp-01g7/qwen` — `LOADED`, CPU-only, реальний чат 24,4 с (`mode=llm`, `llmStatus=LOADED`), CPU під час генерації: середнє 71,4 %, максимум 100 % усіх ядер (18/23 замірів >50 %), `cpuLimit.enforced=false`, `mechanism=None`; після зупинки процесів 0, порт 8435 вільний. `config/nomad.json`, `config/nomad.local.json`, `data/nomad.db` без змін; `app/` перепубліковано self-contained (356 файлів, 123 587 728 Б після фінального P2-виправлення). Додаткова браузерна перевірка на вимогу власника (умови зі скриншота: 7987/1608 МБ): вкладка «AI» до запуску — «можна» (713 МБ, залишиться 895 МБ ≥ 240 МБ), після «Запустити» — `LOADED` Qwen3.5-0.8B; виправлено P2-дефект (завантажена модель більше не показує хибне «не можна / Запуск скасовано»), цільовий прогін `ResourceAdaptive|LocalAi` PASS, повний набір не повторювався. [Звіт](docs/RESOURCE-LEGACY-LIMITS.md).

---

## ADVANCED-01G.7 — Web Search & Browser Engine Stabilization

**PARTIAL / READY FOR ACCEPTANCE.** Реальне відкриття HTTPS-сторінок, обробка 403/404/429/5xx, тайм-ауту й ліміту розміру, скасування (Browser stop, обрив клієнта під час fetch і під час очікування LLM), реальний локальний висновок LLM (qwen2.5-0.5b-instruct Q4_K_M, CPU-only, 52,92 с) і портативний запуск перевірено наживо: реальних перевірок 31/31, цільові тести 252/252 і 39/39, Release build PASS. Адаптивна політика ресурсів за змінами власника: CPU 100 % без штучного ліміту, резерв RAM 3 %, резерв диска 1–2 GiB. Реальний пошук Brave — BLOCKED (немає `NOMAD_SEARCH_API_KEY`), тому повний цикл «пошук → сторінка → LLM → джерела» не перевірено. [Звіт](docs/ADVANCED-01G.7.md).

---

## ADVANCED-01G.6 — NOMAD Integration

**PARTIAL / READY FOR ACCEPTANCE.** Пошук, відкриття джерел і передавання тексту в чат інтегровано в CLI, WEB та API. Цільові тести 29/29, Release build успішний. Реальний HTTPS і локальна LLM залишаються NOT VERIFIED. [Звіт](docs/ADVANCED-01G.6.md).

---

## ADVANCED-01G.5 — Browser Engine

**PARTIAL / READY FOR ACCEPTANCE.** Статичні сесії, вкладки, навігація, cookies та інтеграція CLI/API/WEB реалізовані. Release build PASS, цільова перевірка 29/29 PASS. JavaScript і динамічний DOM не підтримуються. Зовнішній HTTPS та старі CPU не перевірено. [Звіт](docs/ADVANCED-01G.5.md).

---

## ADVANCED-01G.4-BROWSER

**PARTIAL — 01G.4.4 IMPLEMENTED / READY FOR ACCEPTANCE.** Навігація та кеш підключені. Після 4 помилок вебпрогону цільова повторна перевірка пройшла 9/9. Деталі й обмеження в docs/ADVANCED-01G.4-BROWSER.md.

---

# NOMAD ВІ 2.1 — STATUS

## ADVANCED-01G.4-BROWSER

**PARTIAL — 01G.4.3 IMPLEMENTED / READY FOR ACCEPTANCE.** Статичне вилучення HTML підключено до web.fetch. Release build успішний, вебтести 234/234. Наступні підетапи 01G.4.4–01G.4.6 залишаються. Звіт — docs/ADVANCED-01G.4-BROWSER.md.

---

# NOMAD ВІ 2.1 — STATUS

## ADVANCED-01G.4-BROWSER

**PARTIAL — 01G.4.2 IMPLEMENTED / READY FOR ACCEPTANCE.** HEAD додано до чинного транспорту. Release build успішний, вебтести 224/224. Зовнішній HTTPS не перевірявся. Наступний підетап 01G.4.3. Звіт — docs/ADVANCED-01G.4-BROWSER.md.

---

# NOMAD ВІ 2.1 — STATUS

## ADVANCED-01G.4-BROWSER

**PARTIAL — 01G.4.1 завершено.** Оновлено контракти та URL-політику. Вебтести 208/208. Підетапи 01G.4.2–01G.4.6 залишаються. Звіт: docs/ADVANCED-01G.4-BROWSER.md. Попередній звіт FAQ/WIKI збережено.

---

# NOMAD ВІ 2.1 — STATUS (ADVANCED-01G.4)

## Локальна база знань ADVANCED-01G.4

Наповнено 17 напрямів. Додано 221 системний документ, зокрема 85 FAQ, 34 WIKI, 51 посібник, 17 процедур, 17 довідників і 68 термінів у словниках. Робоча БД містить 242 системні документи. Пошук і чат працюють локально без LLM. Кількісні орієнтири ТЗ для FAQ, WIKI, процедур і термінів ще не досягнуті. Деталі й команди наведено в `docs/ADVANCED-01G.4.md`.

---

**Оновлено:** 2026-12-25 (UTC+02:00)
**Корінь проєкту:** `D:\NOMAD AI CHAT\NOMAD` (визначено за маркером `nomad.root` / `nomad.identity.json`)
**Версія:** `2.1.0` (EMBEDDING-01) · схема БД **v9**
**ТЗ:** `ADVANCED-01G.3_TZ.txt`; `ADVANCED-01G.2_HTTP_TRANSPORT_UA.txt`; `ADVANCED-01G.1_WEB_SEARCH_BROWSER_FOUNDATION.txt`; `ADVANCED-01F_FILESYSTEM_ARCHIVES_ENGINE_UA.txt`; `NOMAD_BI_2.1_FIX_TZ_UA.txt`; `NOMAD_STABILIZATION-01.1_UA.txt`; `NOMAD BI 2.1 — PORTABILITY-01.txt`; `RESOURCE-01 — Adaptive Resource Management.txt`
**Статус:** **IMPLEMENTED / READY FOR ACCEPTANCE** (рішення за власником); реальний HTTP-транспорт (01G.2) і реальний вебпошук — Brave Search API (01G.3) реалізовано, лише за явного `provider=http` + `enabled=true` + `allowNetwork=true` + ключа `NOMAD_SEARCH_API_KEY`; живий smoke реального пошуку — **NOT VERIFIED** (ключа/дозволу не було); браузер/JS/CAPTCHA **не** реалізовано (BL-82 відкрито частково)

---

## ADVANCED-01G.3 (2026-12-25) — REAL WEB SEARCH PROVIDER (Brave Search API) — коротко

- Повний звіт — `docs\ADVANCED-01G.3.md`; докази — `.tmp-01g3\test_web_targeted.log` (174/174, 33 с), `.tmp-01g3\test_full.log` (426/426, 6 хв 09 с), `pre-backup.json`, `ops.log`, `publish.log`; оновлено `docs\NOMAD_DEV_LOG.md`, `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md`, `BACKLOG.md`.
- PRE-копія (одна): `.tmp-01g3\pre-backup\NOMAD_ADVANCED-01G.3-PRE-20261225-1330.zip` — 359 129 Б, SHA-256 `7da4a7c35e3098acbddd5b70fb59f3eb0a2036aed454cedd2094199ea732b1b7`; 19 файлів, 1 581 924 Б (цільові файли змін + копії робочої БД і конфігів); створена 13:31:36 до змін.
- **Створено:** `src\Nomad.Chat\Web\WebSearchProvider.cs` — `BraveWebSearchProvider : IWebSearchProvider` (фіксований документований endpoint `https://api.search.brave.com/res/v1/web/search`, лише GET; ключ лише зі змінної середовища `NOMAD_SEARCH_API_KEY`; без ключа — `WEB_PROVIDER_KEY_MISSING` до DNS; `WebUrlGuard.ValidateAndResolveAsync` + `IWebTransport` із pinned IP і `AllowJsonResponse=true`; 401/403 → `WEB_PROVIDER_AUTH_FAILED`, 429 → `WEB_PROVIDER_RATE_LIMITED` без повторів, 3xx/5xx/інші → `WEB_PROVIDER_ERROR`, поганий JSON → `WEB_PROVIDER_BAD_RESPONSE`; нормалізація `title/url/snippet/position/source=brave`, відсутні поля → `""`, некоректні URL пропускаються, порожні результати валідні; рівно 1 запит на пошук, сторінки результатів не завантажуються). Новий `tests\Nomad.Tests\WebSearchProviderTests.cs` — 27 випадків (10 `[Fact]` + 4 `[Theory]`: 18 `InlineData`).
- **Змінено:** `WebContracts.cs` (+`WebSearchProviderIds`, `WebSearchApi`, `WebErrorCodes` 17 → **22**: `WEB_PROVIDER_KEY_MISSING`/`AUTH_FAILED`/`RATE_LIMITED`/`ERROR`/`BAD_RESPONSE`; +`WebSearchHit.Position`; +`WebModuleStatus.SearchProviderName`/`SearchApiKeyConfigured`; +`WebTransportRequest.AllowJsonResponse`; +warning `search_api_key_missing`), `WebHttpTransport.cs` (`application/json`, `Accept`, `X-Subscription-Token` — лише для `api.search.brave.com` + `AllowJsonResponse=true`; для `web.fetch` без змін), `WebModule.cs` (для `provider=http` — `BraveWebSearchProvider`, необов'язковий `searchApiKeyProvider`; `SearchAsync`: `WEB_NETWORK_NOT_ALLOWED`/`WEB_PROVIDER_KEY_MISSING` до DNS/мережі; чесний `GetStatus`: `realSearchAvailable` = реальний провайдер + ключ + `enabled` + `allowNetwork`), `WebProviders.cs` (mock: `Position`, тексти), `WebTools.cs` (`searchProviderName`, `searchApiKeyConfigured`, `position` у результатах; описи/повідомлення), `ToolPermissionPolicy.cs` (`web.search` при `provider=http` і `allowNetwork=false` → DENY), `ToolContracts.cs` (мапінг 5 нових кодів), `tests\Nomad.Tests\WebTests.cs` (113 випадків збережено; 22 коди, статус/пошук `provider=http`, детермінований `searchKey` у helper), `tests\Nomad.Tests\WebHttpTransportTests.cs` (+1 тест → 34: заголовки/JSON лише для фіксованого хоста; оновлені очікування `provider=http`).
- **Дозволи/статус:** типово `provider=mock`, `allowNetwork=false` (без змін); реальний пошук — лише `provider=http` + `enabled=true` + `allowNetwork=true` + ключ; без дозволу — DENY політики / `WEB_NETWORK_NOT_ALLOWED`, без ключа — `WEB_PROVIDER_KEY_MISSING`, жодного DNS/мережевого запиту; тихого fallback на інший сервіс/mock немає; `web.status` для mock — `isMock=true`, `realSearchAvailable=false`, `searchApiKeyConfigured=false`; для `http` — `searchProviderName`, `searchApiKeyConfigured`, `searchProviderAvailable`, `realSearchAvailable`, попередження `search_api_key_missing`/`network_not_allowed`.
- **Тести:** `WebSearchProviderTests` — 27/27; `WebHttpTransportTests` — 34/34; `WebTests` — 113 випадків (оновлені очікування); цільовий веб-прогін **174/174 PASS** (33 с); повна регресія **426/426 PASS** двічі (0 failed, 0 skipped, 5 хв 38 с і 6 хв 09 с; базова лінія 398; +28 нових); Release build 0/0 (13:41, 13:44; `Nomad.Chat.dll` `cce6a8a8…`); наявні тести не вимкнено; автоматичні тести детерміновані, без зовнішньої мережі (fake-транспорт/резолвер, локальний loopback-сервер).
- **Live smoke реального пошуку:** **NOT VERIFIED** — `NOMAD_SEARCH_API_KEY` у середовищі не задано, явного дозволу на живий виклик не було; живий запит до Brave не виконувався (не PASS).
- **Робочий корінь:** `data\nomad.db` 729 088 Б `9672fadf…` (v9), `config\nomad.local.json` `fbfeb2b7…`, `config\nomad.json` `4ebeb59f…` — **без змін** (SHA-256 = PRE); `workspace\` не створювався; `app\` перепубліковано (356 файлів, 122 935 524 Б; `app\Nomad.Chat.dll` `cce6a8a8…` = Release-збірка).
- **Міні-завдання:** підтверджених некритичних дефектів у межах роботи 01G.3 не знайдено (дефекти тестів виправлено в основному завданні); BL-79/BL-81/BL-67/BL-78 без змін. **Не реалізовано свідомо:** браузер/JS-рушій, CAPTCHA/anti-bot, авторизація на сайтах, автоматичні дії, пагінація/кілька провайдерів (BL-82 відкрито частково). **Рекомендація:** живий smoke Brave — після задання ключа власником; наступні етапи (01G.4+ / браузер) — окремим ТЗ після приймання. Нижче — історія попередніх етапів.

---

## ADVANCED-01G.2 (2026-12-25) — REAL HTTP TRANSPORT + DNS PINNING (BL-83) — коротко

- Повний звіт — `docs\ADVANCED-01G.2.md`; докази — `.tmp-01g2\test_full.log` (398/398, 3 хв 26 с), `t1_transport_limits.log` (10/10), `t2_pinning_redirect_permissions.log` (25/25), `t3_fetch_status_integration.log` (10/10), `test_web_targeted.log` (164/164), `test_transport.log` (перший прогін 31/33 — 2 падіння в тестах, виправлено), `live_smoke.log` (`SMOKE_OK`), `verify_full_regression.log`/`verify_full_regression_retry.log` (повторно 398/398), `verify_live_smoke.log` (`SMOKE_OK`), `pre-backup.json`; оновлено `docs\NOMAD_DEV_LOG.md`, `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md`, `BACKLOG.md`.
- PRE-копія (одна): `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01G.2-PRE-20261225-1203\` — `NOMAD_ADVANCED-01G.2-PRE-20261225-1203.zip` 342 737 Б, SHA-256 `da8ad46a…`; 20 файлів, 749 683 Б (цільові файли змін + копії робочої БД і конфігів).
- **Створено:** `src\Nomad.Chat\Web\WebHttpTransport.cs` — `BclHttpWebTransport : IWebTransport` (лише GET; http/https; порти 80/443; `SocketsHttpHandler`: `AllowAutoRedirect=false`, `UseCookies=false`, `UseProxy=false`, `Credentials=null`, `AutomaticDecompression=GZip|Deflate|Brotli`, `ConnectCallback` → TCP лише до pinned IP + перевірка `RemoteEndPoint`; hostname URL збережено для `Host`/TLS/SNI/сертифіката; whitelist заголовків — лише `User-Agent`; `ResponseHeadersRead` + потоковий ліміт `MaxResponseBytes` на фактичних декомпресованих байтах, `Content-Length` не довіряється; `Truncated`; `CancellationToken`; штатна TLS-перевірка; непідтримуваний `Content-Type` → `WEB_CONTENT_TYPE_NOT_ALLOWED` до читання тіла). Новий `tests\Nomad.Tests\WebHttpTransportTests.cs` — 33 випадки (21 `[Fact]` + 1 `[Theory]`/12 `InlineData`).
- **Змінено:** `WebContracts.cs` (+`ResolvedAddresses`, `WebTransportStates`, +3 коди `WEB_*` → 17, +`TransportAvailable`/`NetworkAllowed` у статусі), `WebUrlGuard.cs` (порти 80/443; `ValidateAndResolveAsync` → перевірений набір IP), `WebTransport.cs` (`GuardedWebFetcher` передає перевірені IP; `WebContentDecoder` — BOM/заголовок/meta/CodePages/UTF-8), `WebModule.cs` (`provider=http` → `BclHttpWebTransport` + `SystemWebDnsResolver`; `allowNetwork=false` → `WEB_NETWORK_NOT_ALLOWED`; чесний `transportStatus`), `WebTools.cs` (поля/описи статусу), `ToolPermissionPolicy.cs` (`web.fetch` при `provider=http` і `allowNetwork=false` → DENY попри рівень A), `ToolContracts.cs` (мапінг 3 нових кодів), `NomadConfig.cs` (нормалізація `web.provider`/`userAgent`; `allowNetwork=true` лише за `web.provider=http`), `tests\Nomad.Tests\WebTests.cs` (6 тестів оновлено під нову семантику: 17 кодів, `NOT_SELECTED`/`BLOCKED_BY_POLICY`/`AVAILABLE`/`DISABLED`, порти; 1 тест перейменовано/розширено; 113 випадків збережено).
- **BL-83 закрито:** pinning (без DNS у транспорті; порожній набір → `WEB_ADDRESS_BLOCKED` без мережевого запиту; перевірка фактичної адреси з'єднання), `AllowAutoRedirect=false` (кожен redirect — новий `ValidateAndResolveAsync` у `GuardedWebFetcher`), лише HTTP:80/HTTPS:443, штатна TLS-перевірка, без cookies/облікових даних/`Authorization`/proxy. **Міні-завдання (ТЗ §2):** підтверджених малих дефектів попередніх завдань не знайдено (BL-79/BL-81 виключені ТЗ; BL-83 — основне завдання; BL-70/BL-73 вже закриті раніше) — зафіксовано прямо, змін коду немає.
- **Дозволи/статус:** реальний fetch — лише `provider=http` + `enabled=true` + `toolBroker.allowNetwork=true`; типово `provider=mock`, `allowNetwork=false` (мережа не вмикається); `web.status` — локальна діагностика: mock → `NOT_SELECTED`/`realTransportImplemented=false`; `http` → `AVAILABLE` / `DISABLED` / `BLOCKED_BY_POLICY` / `NOT_CONFIGURED`; `realSearchAvailable=false` завжди; `web.search` при `provider=http` → `WEB_PROVIDER_UNAVAILABLE`.
- **Тести:** нові `WebHttpTransportTests` — 33/33; `WebTests` — 113 випадків (цільовий прогін 164/164); повна регресія **398/398 PASS** (0 failed, 0 skipped, 3 хв 26 с; базова лінія 365); Release build 0/0 (12:15 і 13:02, ідентичний `Nomad.Chat.dll` `f7ab1add…`); наявні тести не вимкнено; автоматичні тести детерміновані, без зовнішнього інтернету (локальний loopback-сервер / fake; production-guard не послаблено).
- **Live smoke (окремо):** `https://example.com/` через `SystemWebDnsResolver` + `BclHttpWebTransport` — `SMOKE_OK` двічі: 200, `realFetch=True`, `isMock=False`, 577 Б, 171 символ, 439 мс (12:17:53) / 867 мс (13:16:57); `status=AVAILABLE`.
- **Робочий корінь:** `data\nomad.db` 729 088 Б `9672fadf…` (v9), `config\nomad.local.json` `fbfeb2b7…`, `config\nomad.json` `4ebeb59f…` — **без змін**; `workspace\` не створювався; `app\` перепубліковано (356 файлів, 122 919 260 Б; `app\Nomad.Chat.dll` `f7ab1add…` = Release-збірка).
- **Не реалізовано свідомо:** реальний вебпошук (пошуковий провайдер), браузер/JS-рушій, авторизація на сайтах, автоматичні дії, CAPTCHA (BL-82 відкрито частково). **Залишки:** BL-79/BL-81/BL-67/BL-78 без змін. **Рекомендація:** 01G.3 — реальний пошуковий провайдер за окремим ТЗ, після приймання 01G.2 власником. Нижче — історія попередніх етапів.

---

## ADVANCED-01G.1 (2026-12-25) — WEB SEARCH & BROWSER FOUNDATION (каркас) — коротко

- Повний звіт — `docs\ADVANCED-01G.1.md`; докази — `.tmp-01g1\full-1.log` (365/365), `web-2.log` (113/113), `targeted-3.log` (144/144), `existing-tests-2.log` (31/31), `pre-backup.json`; оновлено `docs\NOMAD_DEV_LOG.md`, `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md`, `BACKLOG.md`.
- PRE-копія (одна): `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01G.1-PRE-20261225-1118\` — `NOMAD_ADVANCED-01G.1-PRE-20261225-1118.zip` 367 320 Б, SHA-256 `341cfc86…`; 18 файлів, 933 297 Б (цільові файли змін + копії БД і конфігів).
- **Створено:** веб-модуль `src\Nomad.Chat\Web\` — `WebContracts.cs` (14 кодів `WEB_*`, контракти search/fetch/status, `IWebDnsResolver`/`IWebSearchProvider`/`IWebPageFetcher`/`IWebTransport`), `WebModule.cs` (`GetStatus`/`SearchAsync`/`FetchAsync`, тайм-аут/скасування, примусове маркування mock, журналювання), `WebUrlGuard.cs` (лише http/https; localhost/приватні/loopback/link-local/CGNAT/мультикаст/резерв; альтернативні записи IP; перевірка всіх адрес після DNS), `WebTransport.cs` (`GuardedWebFetcher` — перевірка перед кожним перенаправленням, ліміти, `WebTextExtractor`), `WebProviders.cs` (`MockWebSearchProvider` — 10 результатів `[MOCK]` на `.invalid`; `MockWebPageFetcher`; `MockWebDnsResolver`; `SystemWebDnsResolver`); `src\Nomad.Chat\Tools\WebTools.cs` — `web.status`, `web.search`, `web.fetch` (категорія `Web`, рівень A, permission `None`).
- **Змінено:** `NomadConfig.cs` (`WebConfig` 9 параметрів, валідація, `config.Web ??= new WebConfig()`), `ToolContracts.cs` (категорія Web, можливості, мапінг 14 `WEB_*` → `NOMAD_TOOL_*`), `ToolPermissionPolicy.cs` (`web.network*` → DENY при `allowNetwork=false`), `ToolBrokerService.cs` (властивість `Web`, реєстрація 3 інструментів — разом 35), `TaskPlannerService.cs` + `NomadApplication.cs` (BL-80), `config\nomad.json` (секція `web` з типовими значеннями; 2994 Б, `4ebeb59f…`).
- **Міні-завдання BL-80 (закрито):** крок Task Planner `WAITING` після зовнішнього approve/reject/cancel через Tool Broker тепер синхронізується (`OnToolExecutionCompleted` + підписка на `ExecutionCompleted`): approve → `COMPLETED`/`APPROVED` + `CompletedAt`/`ActualResult`; reject → `FAILED`/`REJECTED`; cancel → `FAILED`/`CANCELLED`; нотатка `failed`; перевірено тестом. BL-79 і BL-81 не вибиралися (не малі) — лишаються відкладеними.
- **Mock-маркування:** `IsMock=true`, `RealSearch=false`/`RealFetch=false`, заголовки `[MOCK]`, URL `.invalid`, `source="mock"`, warning `mock_provider`; модуль примусово перекриває спроби зняти маркування; `web.status`: `RealSearchAvailable=false`, `RealTransportImplemented=false`, `TransportStatus="NOT_IMPLEMENTED"`. `provider="http"` приймається конфігом, але реального транспорту немає: `web.search` → `WEB_PROVIDER_UNAVAILABLE`, `web.fetch` → `WEB_TRANSPORT_NOT_IMPLEMENTED`.
- **Тести:** новий `tests\Nomad.Tests\WebTests.cs` — 34 `[Fact]` + 8 `[Theory]` (79 `InlineData`) = **113 випадків**; цільовий прогін 144/144 (53 с), повна регресія **365/365 PASS** (0 failed, 0 skipped, 3 хв 32 с; базова лінія 252); Release build 0/0; наявні тести не вимикалися; усі дані синтетичні, зовнішня мережа/DNS не використовувалися (fake-резолвер/транспорт).
- **Журналювання:** кореневий `nomad-*.log` (`[web]`) і `system_events` (kind/source `web`): `search_start/done/failed`, `fetch_start/done/failed/blocked`; текст запиту, query-токени й секрети не пишуться (перевірено тестом).
- **Робочий корінь:** `data\nomad.db` 729 088 Б `9672fadf…` (v9) і `config\nomad.local.json` `fbfeb2b7…` — **без змін**; `config\nomad.json` — додано лише секцію `web` (`4ebeb59f…`, PRE-копія `4ff31a70…` у BACKUPS); `workspace\` не створювався; `app\` перепубліковано (356 файлів, 122 891 764 Б; `Nomad.Chat.dll` `25aa8706…` = фінальна збірка).
- **Не реалізовано свідомо:** реальний вебпошук, реальний HTTP-транспорт (`IWebTransport` — лише контракт), браузер/JS-рушій, авторизація на сайтах, автоматичні дії, CAPTCHA. **Відкриті питання/залишки:** BL-82 (реальний пошук/транспорт — 01G.2+), BL-83 (DNS-rebinding/TOCTOU pinning, живий DNS `SystemWebDnsResolver`, політика портів — для 01G.2), BL-79/BL-81/BL-67/BL-78 без змін. **Рекомендація:** 01G.2 — реальний HTTP-транспорт за `IWebTransport` з pinning і пошуковий провайдер за окремим ТЗ, після приймання 01G.1 власником. Нижче — історія попередніх етапів.

---

## ADVANCED-01F (2026-12-25) — FILESYSTEM & ARCHIVES ENGINE (BL-72) — коротко

- Повний звіт — `docs\ADVANCED-01F.md`; докази — `.tmp-01f\full-tests-1.log` (252/252), `new-tests-2.log`/`new-tests-3.log`, `portability-01f.json` (**25/25 PASS**), `pre-backup.json`; оновлено `docs\NOMAD_DEV_LOG.md`, `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md`, `BACKLOG.md`.
- PRE-копія (одна): `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01F-PRE-20261225-1035\` — `NOMAD_ADVANCED-01F-PRE-20261225-1035.zip` 708 945 975 Б, SHA-256 `08fbf47a…`; 291 файл, 788 728 990 Б; виключення `.git`, `.tmp-*`, `app`, `bin`, `obj`, `node_modules`, `data/logs/*`.
- **Підхід (ТЗ §2):** більша частина 01F уже була в дереві (Filesystem Engine — 14 інструментів `filesystem.*`; Archive Engine — ZIP/TAR/TAR.GZ/GZIP, 7z/RAR `PROVIDER_UNAVAILABLE`, `archive.*` 7 інструментів; безпека; кошик `tool_trash` у v9; Tool Broker; WEB/CLI/API) — інвентаризовано, не переписувалося.
- **Доповнено:** Orchestrator — інтент `fs_recent` («файли за тиждень», uk/ru/en → `filesystem.search` з `modifiedAfter` −7 днів) і виправлення «Запакуй папку docs в архів» → уточнення замість вигаданої назви архіву; Task Planner — `StepDraft.ToolId/Parameters` → `task_plan_steps.tool_id/tool_parameters`, шаблон «files» (6 кроків: `filesystem.tree` → `filesystem.search` → `filesystem.list` → `archive.create` → `archive.test` → `filesystem.write_text`, рівні A/A/A/B/A/B, ручний запуск через брокер); `ArchiveEngine.CreateAsync` — виправлено дефект TAR/TAR.GZ (`ObjectDisposedException` через закриття потоку до `FlushAsync`).
- **Тести:** нові `Advanced01FArchiveTests` (10) і `Advanced01FIntegrationTests` (5) — 15 `[Fact]`; повна регресія **252/252 PASS** (0 failed, 0 skipped, 4 хв 49 с; базова лінія 237); Release build 0/0; наявні тести не вимикалися, очікування не змінювалися; усі дані синтетичні, робоча БД не відкривалася.
- **Портативність:** перенесена копія `D:\ADVANCED-01F-PORT\Перенесений корінь 01F\NOMAD-01F` (інше ім'я, пробіли + кирилиця; 658 файлів, 911 800 043 Б) — **25/25 PASS**: `Start.bat` → `/health` 200, `/api/info` → `root.path` = копія, `source=Marker`, `schemaVersion=9`; `filesystem.write_text/mkdir/copy/search`, `archive.create/list` (Unicode-записи)/`test`/`extract`, `filesystem.trash` → `trash_list` → `restore` (кошик і БД у копії), Orchestrator «Покажи файли в port-01f» → `tool_executed`; робочий корінь без змін; `/exit` rc 0, порт вільний, процесів 0.
- **Схема БД:** v9 без змін (`tool_trash` не перестворювався, версія не підвищувалася). **WEB/CLI/API:** без змін коду (наявні вкладка «Інструменти», `/tools`, `/api/tools*`), перевірено наскрізним тестом (approve/reject, історія, `archive.create` із `TaskPlanner`).
- **Робочий корінь:** `data\nomad.db` 729 088 Б `9672fadf…`, `config\nomad.local.json` `fbfeb2b7…`, `config\nomad.json` `4ff31a70…` — без змін; `app\` перепубліковано (356 файлів, 122 796 804 Б; `Nomad.Chat.dll` `255825a9…` = фінальна збірка).
- **Залишки (некритично):** BL-79 (операційний резерв місця 16 МБ vs 10 GiB у `ResourcePolicy`), BL-80 (крок плану `WAITING` після approve через брокер не синхронізується автоматично), BL-81 (шаблон «files»: параметри кроків 4–6 задає користувач), BL-67 (візуальний прогін вкладки «Інструменти»), BL-78 (тестові копії, + `D:\ADVANCED-01F-PORT\…` ≈912 МБ). BL-72 закрито. Наступний етап ADVANCED-01G (WEB SEARCH & BROWSER FOUNDATION) не розпочинався — лише після приймання 01F і окремого ТЗ. Нижче — історія попередніх етапів.

---

## RESOURCE-01 (2026-12-24) — адаптивне керування ресурсами (BL-77) — коротко

- Повний звіт — `docs\RESOURCE-01.md`; докази — `.tmp-res01\res01-parallel.json` (17/17 PASS), `res01-sequential.json` (22/22 PASS), `res01-refusal.json` (12/12 PASS), `res01-real.json` (12/12 PASS), скрипт `verify_resource01.py`; оновлено `docs\NOMAD_DEV_LOG.md`, `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md`, `BACKLOG.md`.
- PRE-копія: `C:\BACKUPS\RESOURCE-01-PRE-20261224-125113\` (17 файлів, `backup-meta.json`; архів `RESOURCE-01-PRE-20261224-125113.zip` 242 452 Б, SHA-256 `c2283d6d0a4586cd…`).
- **Що зроблено:** режим роботи моделей визначається за фактично доступними ресурсами (`ResourcePolicy.Snapshot`: реальна RAM ОС або контрольована імітація з урахуванням сліду активних моделей), а не за назвою CPU чи загальним обсягом RAM: **PARALLEL** (обидві моделі вміщуються → працюють одночасно, залишаються в пам'яті, повторно використовуються), **SEQUENTIAL** (пошук → результати збережено → коректне завершення embedding-процесу → **повторна перевірка RAM** до 4 с → запуск LLM → відповідь за знайденими матеріалами без повторного вводу; якщо LLM займає RAM — звільняється перед пошуком і запускається знову), **REFUSED** (критично мало RAM → контрольована відмова з поясненням, базова відповідь, результати пошуку збережено, embedding звільняється після формування відповіді). Новий код: `src\Nomad.Chat\Resources\AdaptiveResourceManager.cs`, `src\Nomad.Ai\AdaptiveContracts.cs`; змінено `ResourcePolicy.cs`, `LocalAiService.cs`, `LocalEmbeddingProvider.cs`, `EmbeddingService.cs`, `ChatService.cs`, `Orchestrator.cs`, `NomadApplication.cs`; тести — `tests\Nomad.Tests\ResourceAdaptiveTests.cs` (8 нових). Схема БД v9, `web\`, конфіги, робоча БД — без змін; `app\` перепубліковано (356 файлів, 122 787 928 Б).
- **Політика розробки:** усі штучні обмеження для AI-розробника скасовано (повний CPU/RAM, повна збірка/тести, реальні моделі в E2E); для збірки встановлено .NET SDK 10.0.405 у `C:\Users\bombu\.dotnet\` (лише інструмент розробки; portable-поставка SDK не потребує); обмеження робочого NOMAD і налаштування ОС не змінювалися.
- **Журналювання (наявний журнал):** `data\logs\nomad-YYYYMMDD.log` (джерела `resources`, `request`) і `system_events` (kind `resources`/`request`, source `adaptive`): старт (виявлені ресурси, профіль, імітація), рішення/режим/причина/числа, звільнення й запуск моделей, повторна перевірка RAM, результат запиту, причини відмови.
- **Перевірки:** xUnit **237/237 PASS** (229 наявних + 8 нових, 7 м 11 с, регресій немає). На перенесеній копії `C:\RESOURCE-01\Перенесений корінь 01\NOMAD` (пробіли + кирилиця, реальні llama.cpp + моделі, імітація ресурсів через `NOMAD_RESOURCE_SIM_*`, запуск штатним `Start.bat`): **TEST-01 PARALLEL** — індекс 22/39/8 `HYBRID`, запит 1 `mode=llm` (109 238,2 мс), обидві моделі активні (pid 5632/8188), запит 2 (37 741,4 мс) — ті самі PID, подій звільнення немає; **TEST-02 SEQUENTIAL** — `[] → [embedding] → [llm]`, `mode=llm` (128 521,0 мс), джерела збережено (3), журнал: `release_embedding_for_llm` → «embedding-модель коректно завершено (~321 МБ)» → «Повторна перевірка RAM: вільно 2499 МБ … достатньо» → LLM; 2-й запит звільняє LLM перед пошуком, нова LLM (інший PID), відповідь із джерелами; **REFUSED** — `mode=base` + пояснення («…навіть після звільнення embedding-моделі… вільно 1997 МБ із 8192 МБ, резерв 20% = 1638 МБ…»), LLM не запускалася, `NOMAD_AI_INSUFFICIENT_RAM`, embedding звільнено після відповіді, процесів 0; **реальний режим** (без імітації, ця машина 7,89 ГБ / вільно 3,16 ГБ) — `PARALLEL`, `mode=llm` (101 850,4 мс), обидві моделі активні. Усі прогони: `/exit` rc 0, порт вільний, залишкових процесів 0. Разом E2E **63/63 PASS**.
- **Виправлено в ході роботи:** після відмови базовий механізм повторно піднімав embedding для пошуку й лишав процес активним → додано `ReleaseEmbeddingAfterRefusal` (+ юніт-тест); порядок `PrepareForLlmAsync` перенесено після формування запиту; `PrepareForEmbedding` — перед кроком 4 Orchestrator.
- **Залишки:** BL-77 закрито; тестові копії `C:\RESOURCE-01\…` і `C:\PORTABILITY-01\…` — BL-78 (видалення за рішенням власника); наступний етап ADVANCED-01F FILESYSTEM & ARCHIVES ENGINE (BL-72) не розпочинався — очікує приймання; ручна перевірка власником. Нижче — історія попередніх етапів.

---

## PORTABILITY-01 (2026-12-24) — коротко

- Повний звіт — `docs\PORTABILITY-01.md`; докази — `.tmp-port01\portability-verify-web.json` (20/20 PASS), `portability-verify-llm.json` (20/20 PASS), `portability-verify-result.json` (перший спільний прогін), `root-start-status.txt`; оновлено `docs\NOMAD_DEV_LOG.md`, `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md`, `BACKLOG.md`.
- PRE-копія: `C:\BACKUPS\PORTABILITY-01-PRE-20261224-1108\` (236 файлів, 8 508 661 Б; архів 1 980 497 Б, SHA-256 `4be64dc6…`; копії `nomad.db` `d5e9efd4…` і `nomad.local.json` `c7f4aaeb…`). Нові моделі/програми не завантажувалися; вихідні `C:\AI MODEL\` не змінювалися.
- **Конфіг → автономність:** `config\nomad.local.json` (`fbfeb2b7…`): `ai.modelsDirectories: ["models"]`, `ai.runtimePath` і `embedding.runtimePath`: `engines\llama.cpp\b13368-cpu-x64`, `embedding.modelPath`: `models\embeddinggemma-2-UD-Q4_K_XL.gguf`; токен збережено; зовнішніх шляхів немає. Зовнішній каталог моделей залишається опцією (`ai.modelsDirectories` приймає абсолютні/відносні шляхи; код не змінювався, покрито `LocalAiTests`).
- **Всередину кореня:** `engines\llama.cpp\b13368-cpu-x64` (52 файли, 71 961 885 Б, `1.2.0-dev (build 13368)`); `models\Qwen3.5-0.8B-Q4_K_M.gguf` (532 517 120 Б, `bd258782…` = джерело); `models\embeddinggemma-2-UD-Q4_K_XL.gguf` (175 673 856 Б, `ea905fd0…` = джерело).
- **Перевірки ТЗ на перенесеній копії** `C:\PORTABILITY-01\Перенесений корінь 01\NOMAD` (поза робочим коренем, пробіли + кирилиця; 645 файлів, 910 013 704 Б): 1) `Start.bat` — 6,41 с / 5,79 с, `Корінь: C:\PORTABILITY-01\Перенесений корінь 01\NOMAD (Marker)`, `GET /` 200, `/api/info` 200, runtime і моделі — внутрішні відносні; 2) реальна LLM через WEB (`Qwen3.5-0.8B`, MANUAL) — `mode=llm`, українська відповідь 274 символи (107 062,7 мс — перше завантаження на CPU), «Назви столицю Франції одним словом.» → «…Париж.» (17 128,9 мс); процес `llama-server.exe` і модель — з `…\PORTABILITY-01\…`; 3) embeddings — dim 768 (6 022,9 мс), індекс 21 документ / 38 фрагментів / 8 записів пам'яті, `HYBRID`-пошук 5 результатів (`effectiveMode=HYBRID`, 1 031,6 мс); процес і модель — з `…\PORTABILITY-01\…`. `/exit` → rc 0, порт вільний, процесів 0.
- **Робочий корінь `C:\NOMAD`:** `Start.bat` + `/status` + `/exit` → `Корінь: C:\NOMAD (Marker)`, `LLM: READY`, rc 0; контент БД ідентичний PRE (додано лише runtime-журнал: `system_events` 53→54, `tool_execution_log` 78→110; 729 088 Б, `9672fadf…`); конфіг без змін. Код, тести, `web\`, `app\` (355 файлів), схема БД v9 — не змінювалися.
- **Спостереження (не дефекти):** на 8 ГБ машині вільної RAM ~2,1–3,0 ГБ (резерв політики 1 616 МБ): одночасне завантаження embedding-сервера й LLM дає чесну відмову `NOMAD_AI_INSUFFICIENT_RAM`; для LLM-перевірки пошук у копії тимчасово переводився в `FTS_ONLY` (повернено `AUTO`). Винесено в BL-77. `dotnet test` не перезапускався (немає .NET SDK у середовищі); чинний попередній результат 229/229.
- **Залишки:** BL-77 (некритично, рішення власника); тестова копія `C:\PORTABILITY-01` (910 МБ) — для приймання, може бути видалена; ручна перевірка власником. Нижче — історія попередніх етапів.

---

## STABILIZATION-01.1 (2026-12-24) — коротко

- Повний звіт — `docs\STABILIZATION-01.1.md`; докази — `.tmp-stab011\*.json`; результати — `docs\TEST_RESULTS.md`; файли — `docs\MODIFIED_FILES.md`.
- PRE-копія: `G:\NOMAD AI CHAT\BACKUPS\STABILIZATION-01.1-PRE-20261224-1018\` (586 файлів, 129 706 747 Б; архів 54 478 152 Б, SHA-256 `9407141c…`; включає `app/`). Робоча `data\nomad.db` (v9, 716 800 Б, SHA-256 `d5e9efd4…`) і `config\nomad.local.json` (`c7f4aaeb…`) — ідентичні PRE, не змінювалися; код/тести/`app\` цією сесією не редагувалися.
- **BL-69, BL-70, BL-73 — закрито перевіркою** (API, CLI 6/6, реальний браузер: 9 вкладок, uk/ru/en, порожній ввід → локалізоване повідомлення й 0 POST, авто-назва → ручне перейменування → reload, подвійний клік, `/exit` лише підказка, помилка API, переклад, KB, пам'ять, план, Tool Broker; Console 0 помилок).
- **BL-71:** поточний конфіг уже виправлений (BI 2.1 FIX, 24.12 09:31) — `D:\AI`, відносний `..\NOMAD-DEV-RUNTIME\llama.cpp\b13368-cpu-x64`; на ізольованих копіях LLM READY (20 GGUF / 19 COMPATIBLE), embeddings dim 768; відсутній runtime/моделі → чесний `NOT CONFIGURED`; реальна LLM `Qwen3.5-0.8B-Q4_K_M` (вручну) — зв'язна українська відповідь, якість помірна; `qwen2.5-0.5b-instruct` — слабка якість, відкинуто. Рішення власника: підтвердити конфіг (за бажанням — runtime/моделі всередину кореня).
- **BL-72 — інформаційно, не закрито:** наявні артефакти ADVANCED-01F і міграція v9 (`tool_trash`) уже були в PRE; не змінювалися; міграція v8→v9 на ізольованій копії v8-БД — 10/10 PASS (вміст збережено, бекап v8 валідний, відкат можливий).
- Перевірки: Release build 0/0; тести **229/229**; `app\` — 355 файлів, ідентичні PRE; `Start.bat`/`Start-Dev.bat` (URL, без автовідкриття браузера, `/exit` → 0, порт вільний; повторний `Start.bat` → `NOMAD_API_PORT_IN_USE` без дубля; кирилиця+пробіли — PASS); залишкових процесів/портів 0.
- Нижче — попередній підсумок NOMAD BI 2.1 FIX (історія; актуальний статус — у цьому блоці та `docs\STABILIZATION-01.1.md`).

> `STATUS.md` у корені проєкту до цієї сесії не існувало; файл створено як підсумок виконання ТЗ.
> Функціональні перевірки виконано на **ізольованих копіях** кореня та БД; робоча `data\nomad.db` не змінювалася.

---

## 1. Збереження даних і резервна копія

| Що | Стан |
|---|---|
| PRE-копія | `G:\NOMAD AI CHAT\BACKUPS\NOMAD-BI-2.1-FIX-PRE-20261224-0857\` — `NOMAD_NOMAD-BI-2.1-FIX-PRE-20261224-0857.zip` (226 файлів, 8 249 906 байт без стиснення; архів 1 930 006 байт; SHA-256 `4a785118f9f50259c11ffa8702a8a5390af35c9ff7da9a3ede426d43d06b5196`), розпакована копія, `backup-meta.json`, `nomad.db` |
| Робоча БД `data\nomad.db` | 716 800 байт, schema v9, SHA-256 `d5e9efd41447b38f052347cd4282d404fb16bd8a05bf6b78d37dae81576b2636` — **ідентична PRE-копії**, mtime `2026-12-22 20:31:25`, під час FIX не змінювалася |
| Відомі старі пошкоджені записи | Розмови `c_53ced27c…`, `c_1fec5a12…` та `c_004eeb8a…` у БД залишено **без змін** (SHA-256 зліпка до/після перевірок: `798aa82c2407a228…`) |
| Історія, знання, пам'ять, конфіг | Не видалялися; історія й налаштування збережені; у `config\nomad.local.json` змінено лише `ai.runtimePath` / `embedding.runtimePath` на відносний шлях від кореня (зовнішні шляхи моделей `D:\AI` залишені як задані власником) |

**Джерело пошкодження старих записів (діагноз):** старі версії CLI читали інтерактивний ввід консолі Windows у несумісному кодуванні: під `chcp 65001`/UTF-8 .NET повертав `U+0000` для кожного не-ASCII символу (записи з `\x00`), а за OEM CP866 українські літери замінювалися на `?` (втрата незворотна). Виправлення: для інтерактивного вводу на Windows примусово `CP1251` (uk/ru), для перенаправленого stdin — UTF-8 зі зняттям BOM, вивід — UTF-8. Старі записи не переписувалися.

---

## 2. Змінені файли (відносно PRE-копії)

### Вихідний код і конфігурація

| Файл | Зміна |
|---|---|
| `src\Nomad.Chat\SafeArithmetic.cs` | **NEW** — безпечний розбір/обчислення простих виразів (`+ - * /`, дужки, унарний мінус) без `eval/exec`; ліміти: 120 символів, 64 токени, глибина дужок 16, до 15 цифр у числі, захист від переповнення й ділення на нуль |
| `src\Nomad.Chat\ChatService.cs` | маршрутизація identity/greeting uk/ru/en як детермінованих базових відповідей (без LLM і без пошуку в базі знань); арифметика й час — базові інтенти; явний `/search` без змін |
| `src\Nomad.Chat\ChatTexts.cs` | тексти відповідей арифметики (uk/ru/en) і поточного часу/дати з локальним часовим поясом ОС |
| `src\Nomad.Chat\InfoCatalog.cs` | узгоджені формулювання каталогу можливостей (без неправдивого `TESTED`) |
| `src\Nomad.Chat\Orchestrator.cs` | узгодження маршрутизації детермінованих інтентів |
| `src\Nomad.Chat\Embedding\EmbeddingService.cs` | сумісність/діагностика запуску embedding-рушія |
| `src\Nomad.Ai\LlamaRuntime.cs` | розв'язання відносного `runtimePath` від кореня; зрозуміла діагностика розбіжності диска |
| `src\Nomad.Ai\LocalAiService.cs` | уточнення вибору/діагностики runtime і моделей |
| `src\Nomad.Ai\LocalEmbeddingProvider.cs` | запуск embedding-моделі `--embedding` (CPU-only) і діагностика причини відмови завантаження |
| `src\Nomad.Cli\Program.cs` | Unicode-ввід CLI: інтерактивно `CP1251`, перенаправлений stdin — UTF-8, зняття BOM; вивід UTF-8 |
| `config\nomad.local.json` | `runtimePath` → `..\NOMAD-DEV-RUNTIME\llama.cpp\b13368-cpu-x64` (відносно кореня) для `ai` та `embedding`; `D:\AI` (моделі) не змінювався |

### Тести

| Файл | Зміна |
|---|---|
| `tests\Nomad.Tests\Fix21Tests.cs` | **NEW** — регресійні тести: greeting/identity без пошуку; явний `/search`; безпечна арифметика (результат, ділення на нуль, некоректний вираз, ліміти, відсутність виконання коду); час із локальним часовим поясом; відносний `runtimePath` від кореня; діагностика відсутнього зовнішнього шляху; каталог без неправдивого `TESTED` |
| `tests\Nomad.Tests\MinimalChatTests.cs`, `Stabilization011Tests.cs`, `TranslationTests.cs` | оновлені очікування під нову маршрутизацію/статуси |

### Документація та інше

| Файл | Зміна |
|---|---|
| `STATUS.md` | **NEW** — цей підсумок (вимога ТЗ) |
| `docs\NOMAD_DEV_LOG.md`, `docs\TEST_RESULTS.md`, `docs\MODIFIED_FILES.md`, `BACKLOG.md` | додано запис про виконання NOMAD BI 2.1 FIX |
| `app\` | Portable-збірка оновлена після правок коду (24.12.2026 09:32–09:34) |
| `.tmp-fix\` | Ізольовані копії кореня/БД, скрипти та докази перевірок (не входить до поставки) |

---

## 3. Результати перевірок (PASS / FAIL / SKIP)

| Перевірка | Результат | Доказ |
|---|---|---|
| PRE-копія створена до змін | **PASS** | `BACKUPS\NOMAD-BI-2.1-FIX-PRE-20261224-0857\backup-meta.json` |
| `dotnet build Nomad.slnx -c Release --nologo` | **PASS** — 0 попереджень, 0 помилок | `.tmp-fix\build-check.log` |
| `dotnet test Nomad.slnx -c Release --nologo --no-build` | **PASS** — 229/229 (0 failed, 0 skipped, 1 м 47 с) | `.tmp-fix\test-check.log` |
| Робоча БД не змінювалася | **PASS** — SHA-256 дорівнює PRE-копії; mtime без змін | перевірка хешу |
| `/status`: LLM | **PASS** — `READY`: runtime llama.cpp `1.2.0-dev (build 13368)` знайдено, сумісних GGUF-моделей 19; режим AUTO (CPU-only, loopback) | `.tmp-fix\e2e-results.json` |
| `/status`: переклад | **PASS** — `AVAILABLE` (local-llm); реальний переклад «Привіт, як справи?» → «Hello, how are you?» (≈3,9 с) | `.tmp-fix\e2e-results.json` |
| `/status`: embeddings | **PASS** — `READY`; `POST /api/embedding/embed` → dim=768 (≈38 мс); індекс 21 документ / 38 фрагментів / 8 записів пам'яті (10 фрагментів); гібридний пошук — 5 результатів | `.tmp-fix\e2e-results.json` |
| `/status`: планувальник, Tool Broker, схема БД | **PASS** — `READY`, `READY`, `schemaVersion=9` | `.tmp-fix\e2e-results.json` |
| Каталог можливостей (без неправдивого `TESTED`) | **PASS** — translation, embedding-engine, embedding-search — `IMPLEMENTED`; task-planner — не `TESTED` | `.tmp-fix\e2e-results.json` |
| Маршрутизація web/CLI (паритет) uk/ru/en | **PASS 17/17** — «Привіт! Ти хто?», «Привіт», «Хто ти?», «Привет! Ты кто?», «Привет», «Кто ты?», «Hello! Who are you?», «Hi», «Who are you?»: `mode=base`, `intent=greeting/capabilities`, `sources=0` (без LLM і без пошуку в базі знань); web і cli дають однаковий intent/route/mode | `.tmp-fix\e2e-results.json` |
| Арифметика без LLM | **PASS** — `2+2*2`, `2+2*2=`, «Скільки буде 2+2*2?», «Сколько будет 2+2*2?», «What is 2+2*2?» → `2+2*2 = 6`, `intent=arithmetic`, `mode=base` | `.tmp-fix\e2e-results.json` |
| Поточний час/дата | **PASS** — «Котра година?», «Который час?», «What time is it?» → час ОС із поясом `FLE Standard Time (UTC+02:00)`, `intent=time`, `mode=base` | `.tmp-fix\e2e-results.json` |
| Явний пошук | **PASS** — `/search NOMAD` (web і cli): `action=search`, 5 результатів, без помилок; привітання пошук не підміняє | `.tmp-fix\e2e-results.json` |
| `/help`, `/status` | **PASS** — команди повертають текст (2 283 і 5 806 символів) | `.tmp-fix\e2e-results.json` |
| Unicode: назви, повідомлення, історія | **PASS** — автназва «Привіт! Ти хто?», перейменування «Привіт, світ! Їжак є ґанок», змішане повідомлення збережено точно; після перезапуску сервера (повторне відкриття SQLite) історія з 4 повідомлень і назва відновлені | `.tmp-fix\e2e-results.json` |
| Старі пошкоджені записи | **PASS** — не змінені (SHA-256 `798aa82c2407a228…` до/після) | `.tmp-fix\e2e-results.json` |
| Реальна LLM (CPU-only) | **PASS** — `qwen2.5-0.5b-instruct-q4_k_m.gguf` (469 МБ): до першого складного запиту `llama-server` не запущено; запит №1 ≈15,1 с (модель завантажено, 1 процес), №2 ≈3,0 с (той самий PID); швидкі відповіді лишаються `base`; `/api/ai/stop` зупиняє процес; залишкових `llama-server` немає | `.tmp-fix\e2e-results.json` |
| Базовий режим без runtime/моделей | **PASS** — ізольована копія з порожніми шляхами: `LLM: NOT CONFIGURED`, `Переклад: LIMITED`; на невідоме питання «Яка погода на Марсі?» — чесна базова відповідь «Я не знаю відповіді… не вигадую»; `2+2*2 = 6`; привітання без пошуку | `.tmp-fix\base-cli-result.txt` |
| Портативність конфігурації | **PASS** — відносний `runtimePath` розв'язується від фактичного кореня (копія `.tmp-fix\portable\NOMAD` через junction `NOMAD-DEV-RUNTIME` працює); для відсутнього зовнішнього шляху — зрозуміла діагностика з фактичним диском; юніт-тести `RelativeRuntimePath_IsResolvedFromRoot`, `MissingExternalRuntimePath_ReportsActualRootAndDriveMismatch` | `.tmp-fix\e2e-results.json`, `Fix21Tests` |
| Збірка `app\` | **PASS** — portable-збірка відповідає вихідному коду (оновлена 09:32–09:34 після останніх правок коду 09:31) | mtime `app\`, `src\` |

**Разом:** E2E — **60/60 PASS** (`.tmp-fix\e2e-results.json`), модульні тести — **229/229 PASS**, фінальних FAIL немає.

### Виправлено в ході роботи (не залишкові дефекти)

- **Embedding не завантажувався зі старим runtime `b11081-vulkan`**: `unknown model architecture: 'gemma-embedding2'`. Причина — стара збірка llama.cpp не підтримує архітектуру EmbeddingGemma 2. Рішення: у `config\nomad.local.json` вказано наявний CPU-only runtime `llama.cpp b13368-cpu-x64` (відносним шляхом); після цього embedding працює (dim=768, індексація, гібридний пошук).
- **Помилки в очікуваннях тестового скрипта** (не дефекти продукту): `embedding_index_built` перевіряв неіснуючі поля відповіді (`chunks/vectors/documents` замість `indexedDocuments/indexedFragments/indexedMemoryRecords`); підрахунок `llama-server` не враховував паралельно запущений embedding-сервер. Скрипт `.tmp-fix\tools\e2e.py` виправлено.

---

## 4. Невирішені / залишкові питання та обмеження

1. **Зовнішні шляхи моделей `D:\AI`** залишені без змін (явно задані власником). Якщо диска `D:` або цих файлів не буде — LLM/embedding чесно показуватимуть `NOT CONFIGURED`/`LIMITED`, чат працюватиме в базовому режимі. Нічого автоматично не завантажувалося й не встановлювалося.
2. **Embedding-модель `D:\AI\EmbeddingGemma 2\embeddinggemma-2-UD-Q4_K_XL.gguf`** (167,5 МБ) потребує runtime llama.cpp, сумісного з архітектурою `gemma-embedding2` (перевірено на build 13368); старі збірки (напр., `b11081-vulkan`) її не завантажують.
3. **Портативність runtime**: `..\NOMAD-DEV-RUNTIME\llama.cpp\b13368-cpu-x64` — сусідній каталог поза коренем NOMAD; якщо перенести лише папку NOMAD без `NOMAD-DEV-RUNTIME`, LLM/embedding будуть `NOT CONFIGURED` (з підказкою про диск/шлях), або потрібно покласти runtime у внутрішній каталог і оновити конфіг.
4. **Старі пошкоджені записи** в робочій БД залишаються як історичний факт (оригінальний текст втрачено до виправлення); не переписувалися й не видалялися.
5. **Каталожні статуси** перекладу/embeddings/планувальника залишено `IMPLEMENTED` (не `TESTED`), хоча ізольований E2E пройдено; підвищення статусу — рішення власника після приймання.
6. **Робоча БД**: під час читацької перевірки SHA-256 (лише читання) SQLite оновив порожній `-wal` (0 байт) і `-shm`; вміст БД і хеш не змінилися. Робоча БД уже була v9 ще до цього FIX (mtime 22.12.2026 20:31).
7. Виправлення конфігурації `config\nomad.local.json` виконано в межах проєкту (вимога ТЗ п.5); інші проєкти не зачіпалися.
8. **Що не перевірялося цим прогоном (SKIP):** робота з реальним вікном консолі вручну (інтерактивний ввід перевірено через ін'єкцію консольних подій, перенаправлений stdin — через пайп); реальний браузер UI (перевірено API-паритет web/cli); довготривала робота під навантаженням. Рекомендовано ручну перевірку нижче.

---

## 5. Ручна перевірка (PowerShell, одним рядком)

1. Запуск портативного NOMAD (CLI + локальний WEB/API; браузер не відкривається автоматично):
   `& 'G:\NOMAD AI CHAT\NOMAD\Start.bat'`
2. Відкрити у браузері `http://127.0.0.1:8420/` і надіслати: `Привіт! Ти хто?`, `Привіт`, `2+2*2`, `Котра година?`, `/search NOMAD`, `/help`, `/status`.
3. Швидка перевірка статусу (запущений застосунок, один рядок):
   `$t=(Get-Content 'G:\NOMAD AI CHAT\NOMAD\config\nomad.local.json' -Raw|ConvertFrom-Json).api.authToken; Invoke-RestMethod 'http://127.0.0.1:8420/status' -Headers @{'X-Nomad-Token'=$t} | Select-Object @{n='LLM';e={$_.ai.llmStatus}},@{n='Translation';e={$_.ai.translationStatus}}`
4. Перевірка CLI пайпом (один рядок; запускати після зупинки застосунку):
   `"Привіт! Ти хто?`n2+2*2`nКотра година?`n/search NOMAD`n/help`n/status`n/exit" | & 'G:\NOMAD AI CHAT\NOMAD\app\nomad.exe'`
5. Перевірка індексації embeddings (запущений застосунок, один рядок):
   `$t=(Get-Content 'G:\NOMAD AI CHAT\NOMAD\config\nomad.local.json' -Raw|ConvertFrom-Json).api.authToken; Invoke-RestMethod -Method Post 'http://127.0.0.1:8420/api/embedding/index' -Headers @{'X-Nomad-Token'=$t} -ContentType 'application/json' -Body '{"rebuild":false}' | ConvertTo-Json -Depth 4`

Очікування: привітання/«хто ти» — базова відповідь без пошуку й без LLM; `2+2*2 = 6`; час із поясом `FLE Standard Time (UTC+02:00)`; `/search NOMAD` — результати пошуку; `/help`, `/status` — довідка й реальний стан (`LLM: READY` за наявності runtime/моделей, інакше чесно `NOT CONFIGURED`).

POST-ADVANCED-01G.3: аудит розпочато 2026-12-25T15:42:23.1822715+02:00. Перевірки виконуються на ізольованій копії.


## POST-ADVANCED-01G.3 — функціональний аудит

Завершено 2026-12-25T15:53:48+02:00. Чат без LLM, відмова через RAM, CLI, WEB і API перевірені. Цільові тести 201/201. Виправлено інструкцію запуску веб-чату у вбудованій довідці. FAQ/WIKI представлені вбудованими документами SQLite. Деталі у docs/POST-ADVANCED-01G.3-AUDIT.md. Приймання за власником.
