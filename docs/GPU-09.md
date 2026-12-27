# NOMAD AI GPU ENGINE — GPU-09: Image & Audio Computing

**Дата:** 2026-12-27  
**Етап:** GPU-09 — Image & Audio Computing (ТЗ §17 GPU-09, §8.3, §8.4, §8.5, §19)  
**Статус:** **ACCEPTED власником** (2026-12-27; критичних зауважень немає). BL-104, BL-105, BL-103, BL-102, BL-101, BL-100 залишаються відкритими некритичними пунктами; GPU-10 не розпочинати без окремого розпорядження власника.

> **Приймання власником (2026-12-27):** «Приймаю GPU-09 (ACCEPTED) зі збереженням відкритих пунктів BACKLOG. GPU-10 поки не розпочинати.» Усі відкриті пункти BACKLOG (BL-104, BL-105, BL-103, BL-102, BL-101, BL-100, BL-78 тощо) збережено; GPU-10 (стабілізація) не розпочинати до окремого розпорядження власника.

## Обсяг етапу

ТЗ §17 GPU-09: GPU-прискорення обробки зображень, OCR, аудіо, ASR та інших сумісних мультимедійних операцій.
ТЗ §8.5: кожна операція повинна мати окремо визначену підтримку CPU та GPU; не переносити операції на GPU лише заради
формальної наявності прискорення. ТЗ §19: підтримка вважається підтвердженою лише після фактичного тестування.

**Факт, встановлений до реалізації:** у NOMAD немає жодного медіа-рушія (обробка зображень, OCR, аудіо, ASR, відео);
медіа-можливості задекларовані лише як заплановані контракти ADVANCED-01E (`ToolCapabilityCatalog`: `audio.*`, `speech.*`,
`vision.*`, `video.*`, `perception.*`, `ml.*` — усі `PLANNED`), `ToolProviderRegistry` містить лише вбудований `nomad.builtin`.
GPU-обробників для `IMAGE_PROCESSING`/`AUDIO_PROCESSING` не зареєстровано. Тому GPU-09 реалізовано як **оцінку готовності
Image & Audio Computing** (за зразком GPU-07): чесний вердикт `NOT_IMPLEMENTED` для кожної операції, без вигаданого прискорення,
без інтеграції сторонніх рушіїв і без обчислень на GPU.

## Реалізація

- **Операції матриці** (`src/Nomad.Chat/Gpu/GpuBackendContracts.cs`): додано `OCR`, `ASR`, `VIDEO_PROCESSING` (ТЗ §8.3, §8.4,
  §17 GPU-09) до `GpuOperations.All` і `Parse` (`ocr`, `asr`/`speech`, `video`/`video-processing`); матриця сумісності тепер
  9 операцій × 5 backend = 45 осередків. `GpuSupportRules.CpuOperation` (`GpuBackendManager.cs`): для
  `IMAGE_PROCESSING`/`AUDIO_PROCESSING`/`OCR`/`ASR`/`VIDEO_PROCESSING` — `UNSUPPORTED` з причиною «медіа-обчислення
  (зображення/OCR/аудіо/ASR/відео) у NOMAD не реалізовано: медіа-рушії не підключено (ADVANCED-01E — PLANNED), CPU-шлях
  відсутній; GPU-09 — лише оцінка готовності, NOMAD працює без цих операцій»; `MATH` — `UNSUPPORTED` (поза обсягом).
- **`src/Nomad.Chat/Gpu/GpuMedia.cs`** (нове):
  - `GpuMediaStatuses` (`NOT_IMPLEMENTED`, `PLANNED`, `UNSUPPORTED`, `UNVERIFIED`), `GpuMediaVerdicts` (`NOT_IMPLEMENTED`,
    `UNSUPPORTED`, `UNVERIFIED`), `GpuMediaCodes` (`NO_MEDIA_MODULE`, `GPU_HANDLER_MISSING`, `BACKEND_CHECK_PENDING`);
  - `GpuMediaCatalog` — 12 підоперацій ТЗ §8.3/§8.4/§17: `IMAGE_SCALING`, `IMAGE_COLOR_CONVERSION`, `IMAGE_FILTERING`,
    `IMAGE_PIXEL_PROCESSING`, `OBJECT_DETECTION`, `OCR`, `IMAGE_PREPROCESSING`, `AUDIO_SIGNAL_PROCESSING`,
    `AUDIO_SPECTRAL_TRANSFORMS`, `ASR`, `ASR_OTHER`, `VIDEO_PROCESSING`; для кожної — пункт ТЗ, операція матриці,
    запланована можливість ADVANCED-01E (усі існують у `ToolCapabilityCatalog` і мають `Planned=true`), кандидатні зовнішні
    рушії (OpenCV, FFmpeg, ONNX Runtime, llama.cpp mtmd, whisper.cpp, Tesseract, Silero VAD — лише документально, з позначкою
    «у NOMAD не інтегровано й не перевірялося»), майбутній GPU-шлях (не реалізовано);
  - `GpuMediaAssessor.Assess(hardware, backends, runtimeBackends, clock)` → `GpuMediaReport`: `GpuAccelerationAvailable=false`,
    стан медіа-модулів («медіа-рушії не підключено (0)»), стан можливостей ADVANCED-01E (`PLANNED`), операції з
    `NomadCapabilityStatus=PLANNED`, `CpuStatus/GpuStatus=NOT_IMPLEMENTED`, `MatrixCpuStatus` і `BackendSupport` (API-статус,
    статус підтримки, статус у матриці для кожного GPU backend), `PlannedMode=CPU`, `GpuLayers=0`, вердикт
    `NOT_IMPLEMENTED (NO_MEDIA_MODULE)` і причина; примітки про §8.5, §19, відсутність обчислень і незалежність CPU-only.
    Навіть за гіпотетичного `SUPPORTED` backend вердикт лишається `NOT_IMPLEMENTED` (немає рушія й обробника).
- **`GpuModule`** (`GpuModule.cs`): `GetMediaReport()` (журнал `[gpu] GPU-09: оцінка Image & Audio Computing: …`,
  `system_events` `kind=gpu`, `source=media`), `SaveMediaReport()` → `GPU/Reports/media-<UTC>.json`, `BuildMediaSummary` →
  `GpuEngineStatus.MediaSummary` (новий рядок у `/gpu status`).
- **Команда `/gpu media [report]`** (`ChatService.cs`) і тексти `GpuTexts.Media/MediaSummary/MediaUsage/MediaReportSaved`
  (uk/ru/en); оновлені `/gpu help`, `/gpu status`, `/gpu backends`, `/gpu mode`, `/gpu info` (GPU-01–09; GPU-09 — оцінка
  Image & Audio Computing) і компонент `gpu` у `/status` (`SystemStatusService.cs`, додано `MediaSummary`).

## Каталог операцій GPU-09

| Підоперація | Операція матриці | ТЗ | Можливість ADVANCED-01E (PLANNED) | Кандидатні рушії (документально, не інтегровано) |
|---|---|---|---|---|
| `IMAGE_SCALING`, `IMAGE_COLOR_CONVERSION`, `IMAGE_FILTERING`, `IMAGE_PREPROCESSING` | `IMAGE_PROCESSING` | §8.3 | `vision.image.analyze` / `vision.image.read` | OpenCV (OpenCL/CUDA), FFmpeg libavfilter |
| `IMAGE_PIXEL_PROCESSING` | `IMAGE_PROCESSING` | §8.3 | `vision.image.analyze` | OpenCV (OpenCL/CUDA), ONNX Runtime (CUDA/DirectML/CPU) |
| `OBJECT_DETECTION` | `IMAGE_PROCESSING` | §8.3 | `vision.object.detect` | OpenCV, ONNX Runtime, llama.cpp mtmd (Vulkan/CUDA) |
| `OCR` | `OCR` | §8.3 | `vision.ocr` | Tesseract OCR (CPU), ONNX Runtime (CUDA/DirectML), llama.cpp mtmd |
| `AUDIO_SIGNAL_PROCESSING`, `AUDIO_SPECTRAL_TRANSFORMS` | `AUDIO_PROCESSING` | §8.4 | `audio.analyze` | FFmpeg libavfilter (CPU), ONNX Runtime (CUDA/DirectML) |
| `ASR` | `ASR` | §8.4 | `speech.recognize` | whisper.cpp (Vulkan/CUDA/CPU), ONNX Runtime (CUDA/DirectML) |
| `ASR_OTHER` | `ASR` | §8.4 | `speech.detect_activity` | whisper.cpp (Vulkan/CUDA), Silero VAD через ONNX Runtime (CPU/CUDA) |
| `VIDEO_PROCESSING` | `VIDEO_PROCESSING` | §17 GPU-09 | `video.read` | FFmpeg hwaccel (декодування/кодування; фільтри типово CPU), OpenCV (OpenCL/CUDA) |

Усі 12 операцій: вердикт `NOT_IMPLEMENTED` (`NO_MEDIA_MODULE`), CPU-шлях відсутній, GPU-обробник не зареєстровано.

## Перевірки

- Release build: **PASS**, 0 попереджень, 0 помилок.
- Цільові xUnit (3 прогони, ліміт 2–3; 0 TIMEOUT):
  - прогін 1: `FullyQualifiedName~Gpu|FullyQualifiedName~ConfigTests` → 239/243 PASS (1 м 17 с): 2 падіння в
    `GpuBackendTests` через жорстко закріплену кількість осередків матриці 30 (після додавання `OCR`/`ASR`/`VIDEO_PROCESSING`
    стало 45) → замінено на `5 * GpuOperations.All.Length`; 2 падіння в новому `GpuMediaTests` (очікування тексту
    «GPU-01–09» у `/gpu backends`, де текст має «GPU-01–GPU-09»; відсутній тестовий GPU-runtime у фікстурі звіту) → виправлено;
  - прогін 2 (діагностика після виправлень): `FullyQualifiedName~GpuMediaTests` → 14/16 PASS (9 с);
  - прогін 3 (фінальний): `FullyQualifiedName~Gpu|FullyQualifiedName~ConfigTests` → **243/243 PASS** (1 м 11 с), з них новий
    `GpuMediaTests` — 16 випадків (каталог і §8.3/§8.4/§17, відповідність ADVANCED-01E, кандидатні рушії лише документально,
    оцінювач без вигаданого прискорення, гіпотетичний `SUPPORTED` backend, детермінованість, `Parse`, правила CPU, матриця
    45 осередків, журнал/статус/JSON-звіт, тексти uk/ru/en, команда `/gpu media [report]` і `system_events source=media`).
- Реальний запуск `app/nomad.exe --root .tmp-gpu09/real` (ізольований корінь, порт 8420, `gpuEngine.enabled=true`,
  `mode=GPU`, `engines/llama.cpp` — junction на робочий каталог, `config/nomad.json` — копія базового):
  - обладнання: **Intel(R) HD Graphics 4600** (8086:0412), драйвер 20.19.15.4531; backend: `CPU=SUPPORTED`,
    `OPENCL=UNSUPPORTED` (API AVAILABLE, OpenCL 1.2), `VULKAN=NO_DRIVER` (ICD не зареєстровано), `CUDA=NO_DRIVER`,
    `SYCL=NO_BACKEND`; GPU-runtime llama.cpp: `VULKAN`;
  - `/gpu media` → заголовок «NOMAD GPU ENGINE — Image & Audio Computing (GPU-09)», медіа-модулі: «медіа-рушії не підключено (0)»,
    можливості ADVANCED-01E — `PLANNED`, GPU-прискорення медіа — не реалізовано; 12 операцій, кожна: CPU/GPU — не реалізовано,
    матриця `CPU=UNSUPPORTED; OPENCL=UNSUPPORTED; VULKAN=NO_DRIVER; CUDA=NO_DRIVER; SYCL=NO_BACKEND`, вердикт
    `NOT_IMPLEMENTED (NO_MEDIA_MODULE)`, кандидатні рушії та майбутній GPU-шлях (не реалізовано);
  - `/gpu media report` → `GPU/Reports/media-20261227-214522-746.json` (36 223 Б; `GpuAccelerationAvailable=false`,
    `BackendsChecked=true`, 12 операцій, `RuntimeBackends=["VULKAN"]`, усі вердикти `NOT_IMPLEMENTED`, коди `NO_MEDIA_MODULE`);
  - `/gpu status` → рядок «Image & Audio Computing (GPU-09): медіа-рушії не підключено, GPU-прискорення зображень/OCR/аудіо/ASR/відео
    не реалізовано (12 операцій NOT_IMPLEMENTED; GPU-обробники не зареєстровано); CPU-only без медіа-операцій (/gpu media).»;
    заголовок «стан (GPU-01–09)»;
  - `/gpu backends` → матриця 9 операцій × 5 backend = 45 осередків (додано `OCR`, `ASR`, `VIDEO_PROCESSING`);
    текст «у GPU-01–GPU-09 реалізовано … і оцінку Image & Audio Computing (медіа-операції не реалізовано; /gpu media)»;
  - журнал: `[gpu] GPU-09: оцінка Image & Audio Computing: медіа-рушії не підключено; медіа-операцій: 12, реалізовано на GPU: 0
    (вердикт NOT_IMPLEMENTED); перевірка backend виконано; GPU-runtime llama.cpp: VULKAN.`; `system_events`:
    `kind=gpu, source=media` — 3 події (2 оцінки + збереження звіту);
  - залишкових процесів `nomad.exe`/`llama-server.exe` немає; `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json`
    основного кореня без змін (SHA-256 до/після збігаються); `app/` перепубліковано.

## Обмеження та невирішене

- **BL-104 (нове, некритично):** медіа-модулі (обробка зображень, OCR, аудіо, ASR, відео) у NOMAD відсутні; GPU-09 — лише
  оцінка готовності. Реальне GPU-прискорення медіа-операцій не реалізовано (свідомо: немає інтегрованих рушіїв; ТЗ §8.5,
  §19; у цій сесії також немає придатного GPU-драйвера). Інтеграція зовнішніх рушіїв — окремий майбутній етап.
- **BL-105 (нове, P3, косметичне):** у тексті `/gpu media` рядок «Майбутній GPU-шлях: … — не реалізовано (не реалізовано)»
  дублює «(не реалізовано)» (бо `CandidateGpuPath` уже закінчується цим словом). Знайдено під час реального запуску;
  виправлення відкладено до GPU-10 (стабілізація), щоб не перевищувати ліміт цільових прогонів підетапу.
- Кандидатні рушії (OpenCV, FFmpeg, ONNX Runtime, llama.cpp mtmd, whisper.cpp, Tesseract, Silero VAD) наведено документально;
  їхня наявність, версії та продуктивність на цьому ПК не перевірялися, нічого не встановлювалося й не завантажувалося.
- **BL-103** (реальний GPU offload embeddings), **BL-102**, **BL-101**, **BL-100** залишаються відкритими некритичними
  пунктами; у межах GPU-09 не виправлялися.

## Міні-завдання (попередні некритичні дефекти)

`NO APPLICABLE DEFECTS` у межах GPU-09: BL-101/BL-103 потребують реального GPU (у цій сесії немає придатного драйвера),
BL-100 — задокументоване обмеження benchmark (рішення власника — залишити відкритим), BL-102 — документальні вердикти
legacy-поколінь (поза модулем media), BL-78 — тимчасові корені `.tmp-gpu0x` збережено до приймання.

## ENGINEERING EXECUTION, TESTING & ERROR HANDLING POLICY

Виконання відповідає NEQCS: один підетап; цільові перевірки в межах ліміту (1 build, 3 прогони xUnit, 1 реальний CLI-запуск,
0 TIMEOUT); GPU-09 не виконує обчислень на GPU, не запускає процесів, не змінює конфігурацію й не блокує NOMAD — за будь-якого
стану GPU CPU-only доступний; `ACCEPTED` не виставляється виконавцем.
