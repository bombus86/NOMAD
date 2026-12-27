# NOMAD AI GPU ENGINE — GPU-08: Knowledge & Vector Computing

**Дата:** 2026-12-27  
**Етап:** GPU-08 — Knowledge & Vector Computing (ТЗ §17 GPU-08, §8.1, §8.2, §11.3)  
**Статус:** **ACCEPTED власником** (2026-12-27; критичних зауважень немає). BL-103, BL-102, BL-101, BL-100 залишаються відкритими некритичними пунктами.

> **Приймання власником (2026-12-27):** «Я не бачу підстав вимагати ще одного повного аудиту або додаткового прогону тестів. Обсяг реалізації відповідає етапу. Але важливо не плутати готовність інтеграції з підтвердженим прискоренням на реальному обладнанні. Приймаю GPU-08 (ACCEPTED), залишивши BL-103 відкритим до перевірки на придатному GPU. Можеш починати GPU-09.» BL-103 залишено відкритим (реальний GPU offload embeddings — UNVERIFIED до перевірки на придатному GPU); розпочато GPU-09 (Image & Audio Computing).

## Обсяг етапу

ТЗ §17 GPU-08: GPU-прискорення для обчислень бази знань — embeddings, векторний пошук, порівняння векторів, індексація бази знань
(§8.1/§8.2, інтеграція з EMBEDDING ENGINE §11.3). GPU ENGINE опціональний: за будь-якого стану GPU NOMAD працює на CPU
(embeddings через llama.cpp `--embedding` з `-ngl 0`, векторний пошук/порівняння — керований код NOMAD, FTS5 завжди доступний).

## Реалізація

- **Контракт планування** (`src/Nomad.Ai/EmbeddingGpuOffloadContracts.cs`): `EmbeddingGpuOffloadRequest` (операція `EMBEDDINGS`,
  призначення, модель, шари, розмірність, контекст, розмір, вільна RAM, runtime, режим, `gpuLayers`, KV-cache, `ForceCpu`, причина
  попереднього збою) → `EmbeddingGpuLaunchPlan` (режим, backend, пристрій, `-dev`, `gpuLayers`, KV-cache, runtime, статус прискорення,
  fallback і причина, діагностика) → `IEmbeddingGpuPlanner.PlanEmbeddingLaunch(...)`; `EmbeddingLaunchOptions` (CPU-only / GPU-параметри);
  `EmbeddingGpuFallbackCodes` — ті самі коди, що в LLM-контракті (`Nomad.Ai` не залежить від `Nomad.Chat`).
- **Планувальник** (`src/Nomad.Chat/Gpu/GpuKnowledge.cs`, `GpuEmbeddingPlanner`): перевикористовує правила `GpuLlmOffloadPlanner` (режими
  `CPU`/`CPU-GPU`/`GPU`/`AUTO`, перевірка backend і матриці сумісності для `EMBEDDINGS`, пошук сумісного GPU-runtime llama.cpp,
  контроль пам'яті, частковий/повний offload, `ForceCpu`); `AUTO` для embeddings обирає CPU (benchmark-профіль існує лише для LLM).
- **EMBEDDING ENGINE** (`src/Nomad.Ai/LocalEmbeddingProvider.cs`): новий `GpuPlanner` (`IEmbeddingGpuPlanner?`); перед запуском
  `llama-server` будується запит і план; за `plan.Runnable=false` (напр. `cpuFallback=false`) запуск відхиляється з
  `EmbeddingRuntimeStartFailed`; запуск із `-ngl N` (за потреби `-dev`, `-ctk/-ctv`), журналювання плану й режиму; за помилки
  GPU-запуску — одноразовий повтор на CPU (`ForceCpu`, `-ngl 0`) із фіксацією причини; стан провайдера/сервісу/API містить `Gpu`
  (`AiGpuLaunchInfo`), тексти `/embedding status` показують `CPU-only` або `GPU offload: backend …, пристрій …, gpuLayers N/T`.
  `EmbeddingServerProcess.BuildArguments(...)` — чисті аргументи запуску (`--embedding --pooling mean --embd-normalize 2`, `-ngl`, `-dev`,
  `-ctk/-ctv`, `-b/-ub = ctx`, `--no-webui`, loopback `127.0.0.1`); типово CPU-only `-ngl 0`.
- **GPU-модуль** (`src/Nomad.Chat/Gpu/GpuModule.cs`): `GpuModule` реалізує `IEmbeddingGpuPlanner`; `PlanEmbeddingLaunch` — журнал `[gpu]`
  і `system_events` (`kind=gpu`, `source=knowledge`); `GetKnowledgeReport()` — звіт без запуску процесів і без зміни конфігурації:
  обладнання, backend, знайдені GPU-runtime, стан EMBEDDING ENGINE і модель, план запуску embedding-рушія, план і фактичний режим
  `VECTOR_SEARCH`/`VECTOR_COMPARE`, операції `EMBEDDINGS`, `KB_INDEXING`, `VECTOR_SEARCH`, `VECTOR_COMPARE` зі статусами
  `GPU_READY`/`CPU`/`CPU_FALLBACK`/`NOT_CONFIGURED`; `SaveKnowledgeReport()` → `GPU/Reports/knowledge-<UTC>.json`;
  `GpuEngineStatus.KnowledgeSummary` у `/gpu status`.
- **Векторний пошук і порівняння векторів** (`EmbeddingIndex.Dot`, `HybridRanker` RRF) залишаються на CPU: GPU-обробник для
  `VECTOR_SEARCH` не зареєстровано (ТЗ §8, §20), звіт фіксує це явно (`GPU-обробник для VECTOR_SEARCH не зареєстровано`).
- **Команда `/gpu knowledge [report]`** (uk/ru/en) у `ChatService.cs`; оновлено `/gpu help`, `/gpu status`, `/gpu backends`,
  `/gpu mode`, `/gpu info` (тексти GPU-01–08; залишок — GPU-09) і компонент `gpu` у `/status` (`SystemStatusService.cs`).
- **Композиційний корінь** (`NomadApplication.cs`): `localEmbedding.GpuPlanner = gpu`, `gpu.EmbeddingStateProvider = () => embedding.GetState()`.

## Перевірки

- Release build: **PASS**, 0 попереджень, 0 помилок.
- Цільові xUnit (2 прогони, ліміт 2–3):
  - прогін 1: `FullyQualifiedName~Gpu|FullyQualifiedName~ConfigTests` → **227/227 PASS** (1 м 5 с; тайм-аут 300 с не перевищено), з них
    новий `GpuKnowledgeTests` — 28 випадків (планувальник: CPU/disabled/AUTO/GPU повний offload/бажаний пристрій/частковий CPU-GPU/
    частковий за пам'яттю/відсутній runtime/немає backend/`preferredCpu`/`cpuFallback=false`/невідома кількість шарів/`gpuLayers=0`/
    `ForceCpu`/KV-cache/призначення; `EmbeddingServerProcess.BuildArguments`; журнал і статус модуля; звіт і JSON-файл; тексти uk/ru/en;
    команда `/gpu knowledge [report]` і події `system_events`).
  - прогін 2 (після виправлення застарілих текстів `/gpu backends` і `/gpu mode`): `FullyQualifiedName~Gpu` → **220/220 PASS** (1 м).
- Реальний запуск `app/nomad.exe --root .tmp-gpu08/real` (ізольований корінь, порт 8420, `gpuEngine.enabled=true`, `mode=GPU`,
  `embedding.modelPath=D:/AI MODEL/EmbeddingGemma 2/embeddinggemma-2-UD-Q4_K_XL.gguf`; `engines/llama.cpp` — junction на робочий каталог;
  `config/nomad.json` — копія базового конфігураційного файлу):
  - перша спроба: `NOMAD_CONFIG_NOT_FOUND` (у тестовому корені не було `config/nomad.json`; помилка підготовки фікстури, не продукту) —
    скопійовано базовий `config/nomad.json` (SHA-256 `235aaf45…`), повторний запуск успішний;
  - обладнання: **Intel(R) HD Graphics 4600** (8086:0412), драйвер 20.19.15.4531; backend: `CPU=SUPPORTED`, `OPENCL=UNSUPPORTED`,
    `VULKAN=NO_DRIVER`, `CUDA=NO_DRIVER`, `SYCL=NO_BACKEND`; GPU-runtime llama.cpp: `VULKAN` (`engines/llama.cpp/windows-vulkan`);
  - `/embedding status` → `EMBEDDING ENGINE: READY`, модель `Embeddinggemma 2` (24 шари, `gemma-embedding2`, Q4_K_M, 175 673 856 Б),
    runtime `engines/llama.cpp/windows-vulkan/llama-server.exe` (build 13733), «CPU-only або GPU offload за рішенням GPU ENGINE…»;
  - `/gpu knowledge` → план embedding-рушія: режим `CPU` (запит `GPU`), backend `CPU`, пристрій `CPU`, `gpuLayers 0/24`, `kvCache AUTO`,
    fallback **`GPU_RUNTIME_NOT_COMPATIBLE`** (OpenCL API доступний, але сумісний GPU-runtime llama.cpp `ggml-opencl` відсутній;
    Vulkan `NO_DRIVER`); `EMBEDDINGS`/`KB_INDEXING` → `CPU_FALLBACK`; `VECTOR_SEARCH`/`VECTOR_COMPARE` → `CPU` (`NO_GPU_BACKEND`);
  - `/gpu knowledge report` → `GPU/Reports/knowledge-20261227-212338-837.json` (9 868 Б; `EmbeddingStatus=READY`, `EmbeddingOffloadReady=false`,
    `EmbeddingActualMode=CPU`, `RuntimeBackends=["VULKAN"]`, 4 операції);
  - `/gpu status` → рядок «Knowledge & Vector Computing: GPU backend OPENCL доступний, але сумісний GPU-runtime llama.cpp не знайдено;
    embeddings/індексація — CPU-only, векторний пошук/порівняння — CPU (GPU-обробник не зареєстровано).»;
  - журнал: `[gpu] GPU-08: оцінка Knowledge & Vector Computing: EMBEDDINGS: CPU [fallback GPU_RUNTIME_NOT_COMPATIBLE]; фактично CPU;
    VECTOR_SEARCH: CPU [NO_GPU_BACKEND]; GPU-runtime llama.cpp: VULKAN.` і `[gpu] Звіт Knowledge & Vector Computing збережено: …`;
    `system_events`: `kind=gpu, source=knowledge` — 3 події (2 оцінки + збереження звіту);
  - залишкових процесів `nomad.exe`/`llama-server.exe` немає; `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json`
    основного кореня без змін (SHA-256 до/після збігаються); `app/` перепубліковано.
- Виправлено під час перевірки (P3, косметичне, 1 спроба): застарілі тексти `/gpu backends` і `/gpu mode` («GPU-01–GPU-07 … GPU-08/09»)
  → «GPU-01–GPU-08 … GPU-09»; цільова перевірка — прогін 2 (220/220 PASS).

## Обмеження та невирішене

- **Реальний GPU offload embeddings не перевірено на обладнанні (UNVERIFIED):** у цій сесії немає GPU з придатним обчислювальним
  драйвером (Vulkan `NO_DRIVER`; OpenCL 1.2 без `ggml-opencl` у llama.cpp). Перевірено планування, аргументи запуску (`-ngl/-dev/-ctk/-ctv`),
  CPU-fallback і одноразовий повтор на CPU (модульні тести з підмінами). **BL-103 (нове, некритично).**
- Векторний пошук і порівняння векторів — лише CPU (керований код NOMAD); GPU-обробник для `VECTOR_SEARCH` не реалізовано (ТЗ §8, §20).
- `AUTO` обирає CPU для embeddings: benchmark-профіль існує лише для LLM (GPU-05/06).
- У реальному запуску embedding-рушій не стартував (запитувалися лише `/gpu knowledge`, `/gpu knowledge report`, `/gpu status`,
  `/gpu backends`, `/embedding status`); фактичний запуск `llama-server --embedding` з `-ngl` на GPU не виконувався.
- **BL-102**, **BL-101**, **BL-100** залишаються відкритими некритичними пунктами; у межах GPU-08 не виправлялися.

## Міні-завдання (попередні некритичні дефекти)

`NO APPLICABLE DEFECTS` у межах GPU-08: BL-101 потребує реального GPU-збою (у цій сесії немає придатного GPU), BL-100 — задокументоване
обмеження benchmark (рішення власника — залишити відкритим), BL-102 — документальні вердикти legacy-поколінь (поза модулем knowledge),
BL-78 — тимчасові корені `.tmp-gpu0x` збережено до приймання.

## ENGINEERING EXECUTION, TESTING & ERROR HANDLING POLICY

Виконання відповідає NEQCS: один підетап; цільові перевірки в межах ліміту (2 build, 2 прогони xUnit, 1 успішний реальний CLI-запуск
+ 1 невдала спроба через фікстуру, 0 TIMEOUT); GPU-08 не виконує обчислень на GPU під час звіту, не змінює конфігурацію й не блокує
NOMAD — за будь-якого стану GPU CPU-only доступний; `ACCEPTED` не виставляється виконавцем.
