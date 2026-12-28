# NOMAD ВІ 2.1 — BACKLOG (залишкові некритичні питання)

Оновлено: 2026-12-28 (GPU-10 ACCEPTED власником; усі GPU-01–GPU-10 прийнято; відкриті пункти BL-104/BL-103/BL-102/BL-101/BL-100/BL-78 збережено; нові роботи заморожено до окремого розпорядження; раніше — GPU-09 ACCEPTED власником, GPU-08 ACCEPTED власником, GPU-07 ACCEPTED власником, GPU-06, GPU-05, CHAT-DIAG-01, CLI-CHAT-01, GPU-04, GPU-03, GPU-02, GPU-01, усунення застарілих ресурсних обмежень, ADVANCED-01G.3, ADVANCED-01G.2, ADVANCED-01G.1, ADVANCED-01F, RESOURCE-01, PORTABILITY-01, STABILIZATION-01.1, ADVANCED-01E). Критичних проблем немає; усі пункти нижче — некритичні,
відкладені на наступні ревізії або свідомо винесені за межі виконаних етапів. Не блокують приймання STABILIZATION-01.
ADVANCED-01C прийнято власником зі статусом **ACCEPTED WITH MINOR ISSUES** (залишки BL-25, BL-45, BL-54…BL-57 не є блокаторами й не входили в обсяг 01D).

## 2026-12-28 — NOMAD AI GPU ENGINE: GPU-10 GPU ENGINE Stabilization

GPU-01–GPU-09 прийнято власником (**ACCEPTED**); GPU-10 розпочато на розпорядження власника. **GPU-10 — ACCEPTED власником (2026-12-28); усі етапи GPU-01–GPU-10 прийнято власником.** Відкриті пункти BL-104, BL-103, BL-102, BL-101, BL-100, BL-78 збережено без примусового закриття; нові GPU-етапи, інтеграція медіа-рушіїв та реалізація інших відкритих пунктів не запускаються без окремого розпорядження власника. Після приймання `.tmp-gpu10` видалено (попередньо перевірено 0 reparse points/junction серед 184 записів; лише службові логи та ізольований тестовий корінь, робочих даних немає). Реалізовано стабілізацію GPU ENGINE (ТЗ §17): міні-завдання BL-105 (P3, виправлено — `GpuTexts.Media` не дублює суфікс «(не реалізовано)»), BL-78 (безпечно прибрано `.tmp-gpu01`…`.tmp-gpu05`, `.tmp-gpu07`…`.tmp-gpu10`; 0 reparse points/junction), BL-101/BL-103 лишаються `UNVERIFIED` (потрібен придатний GPU/вимір). Тексти GPU-01–09 оновлено до GPU-01–10 у `GpuTexts` (uk/ru/en) і `/status`; `TryWriteReport` ізолює помилки ФС під час збереження hardware/legacy/knowledge/media звітів; ізольовано винятки `/status`, `/gpu`, `SetMode`, `SaveMatrixCache`; `.gitignore` доповнено runtime-даними GPU й `engines/llama.cpp/windows-*/`; новий `GpuStabilizationTests` (5). Release build 0/0; цільові xUnit **248/248 PASS** (2 прогони: 246/248 → 248/248, 0 TIMEOUT); `app/` перепубліковано; реальний запуск `.tmp-gpu10/real` (1, порт 8462, `RootSource=Explicit`): CPU-fallback `NO_GPU_BACKEND`, `/gpu media` 12 × `NOT_IMPLEMENTED` без дублювання, звіт `GPU/Reports/media-20261228-072403-842.json` (36 351 Б), журнал + 7 `system_events` GPU, хеші основного кореня без змін, процесів 0. **Статус:** ACCEPTED власником (2026-12-28; усі GPU-01–GPU-10 прийнято; відкриті BL-104/BL-103/BL-102/BL-101/BL-100/BL-78 збережено; нові роботи заморожено). Звіт — `docs/GPU-10.md`.

| ID | Статус після 2026-12-28 | Що змінилося / доказ |
|---|---|---|
| GPU-10 | **ACCEPTED власником** (2026-12-28) | Усі GPU-01–GPU-10 прийнято; відкриті пункти BL-104/BL-103/BL-102/BL-101/BL-100/BL-78 збережено; нові роботи заморожено до окремого розпорядження. Стабілізація GPU ENGINE (ТЗ §17): BL-105 виправлено; тексти GPU-01–10; ізоляція помилок; `GpuStabilizationTests` (5); `Gpu\|ConfigTests` **248/248 PASS**; реальний CLI `.tmp-gpu10/real` — CPU-only fallback, медіа-рушії не підключено. Звіт `docs/GPU-10.md`. |
| BL-105 | **Виправлено (GPU-10)** | `GpuTexts.Media` перевіряє закінчення `CandidateGpuPath` (`не реалізовано`/`не реализовано`/`not implemented`) і не додає локалізований суфікс повторно; тест `MediaText_DoesNotDuplicateNotImplementedSuffix_AllLanguages`; реальний `/gpu media` — 0 подвійних «(не реалізовано)». |
| BL-104 | Відкрито (без змін; свідомо) | Медіа-модулі (зображення, OCR, аудіо, ASR, відео) в NOMAD відсутні; GPU-09/10 не інтегрували зовнішні рушії; вердикт `NOT_IMPLEMENTED`. |
| BL-103 | Відкрито (без змін; `UNVERIFIED`) | Реальний GPU offload embeddings не вимірювався: у GPU-10 embedding-модель не налаштована (план CPU), потрібен придатний GPU/вимір. |
| BL-102 | Відкрито (без змін; GPU-07) | Документальні legacy-вердикти `POSSIBLE` для поколінь, які не тестувалися наживо. |
| BL-101 | Відкрито (без змін; `UNVERIFIED`) | Реальний OOM/аварійний fallback GPU-процесу окремо не провокувався; перевірено модульними тестами й реальним `NO_GPU_BACKEND` fallback. |
| BL-100 | Відкрито (без змін; рішення власника) | Benchmark вимірює одну модель за запуск; рекомендація інформаційна; у GPU-10 benchmark не запускався. |
| BL-78 | Відкрито (без примусового закриття; прибирання виконано) | Безпечно прибрано `.tmp-gpu01`…`.tmp-gpu05`, `.tmp-gpu07`…`.tmp-gpu09` (перевірено 0 reparse points/junction; ≈1,56 ГБ). Після приймання GPU-10 (2026-12-28) прибрано і `.tmp-gpu10` (184 записи, 228 358 555 Б; 0 reparse points/junction; лише логи та ізольований тестовий корінь, робочих даних немає). Пункт лишається відкритим за рішенням власника. |
| BL-87 | Відкрито (оновлено) | GPU-10 **ACCEPTED** власником (2026-12-28); усі GPU-01–GPU-10 прийнято; нові GPU-етапи та інтеграція медіа-рушіїв заморожені до окремого розпорядження. |
| BL-95 | Відкрито (процесне; без нових інцидентів) | GPU-10: реальний запуск лише з явним `--root .tmp-gpu10/real`; `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` основного кореня без змін (SHA-256 до/після збігаються). |
| BL-94 | Відкрито (процесне, некритичне; оновлено) | GPU-10: 2 цільові прогони xUnit у межах ліміту (246/248 → 248/248), 0 TIMEOUT; 2 виправлення тестових очікувань після GPU-01–10 (`/gpu info` без підрядка GPU-09, `/gpu mode` має GPU-03). |

### Міні-завдання 2026-12-28 (GPU-10)

| Кандидат | Рішення |
|---|---|
| BL-105 | Виправлено (P3, обов'язковий): дублювання суфікса «(не реалізовано)» в `/gpu media`. |
| BL-78 | Виконано: безпечно прибрано `.tmp-gpu01`…`.tmp-gpu05`, `.tmp-gpu07`…`.tmp-gpu10` (0 reparse points/junction). |
| BL-101/BL-103 | Потребують реального GPU/виміру; статус `UNVERIFIED`, не закрито. |
| BL-100/BL-102/BL-104 | Свідомо відкладені/задокументовані; не стосуються стабілізаційних виправлень. |

## 2026-12-27 — NOMAD AI GPU ENGINE: GPU-09 Image & Audio Computing

GPU-01–GPU-08 прийнято власником (**ACCEPTED**); GPU-08 прийнято зі збереженням BL-103 у відкритому backlog («Приймаю GPU-08 (ACCEPTED), залишивши BL-103 відкритим до перевірки на придатному GPU. Можеш починати GPU-09»); GPU-09 розпочато на розпорядження власника. Реалізовано GPU-09 як **оцінку готовності Image & Audio Computing** (ТЗ §17, §8.3, §8.4, §8.5, §19): у NOMAD немає медіа-рушіїв (зображення/OCR/аудіо/ASR/відео), можливості ADVANCED-01E — `PLANNED`, `ToolProviderRegistry` — лише `nomad.builtin`; тому вердикт `NOT_IMPLEMENTED` для всіх операцій, без обчислень на GPU і без інтеграції сторонніх рушіїв. Додано операції матриці `OCR`, `ASR`, `VIDEO_PROCESSING` (9 × 5 = 45 осередків), `GpuSupportRules.CpuOperation` → `UNSUPPORTED` з чесною причиною; новий `GpuMedia.cs` (`GpuMediaCatalog` — 12 підоперацій, `GpuMediaAssessor` → `GpuMediaReport`, `GpuAccelerationAvailable=false`, `NO_MEDIA_MODULE`, кандидатні рушії лише документально); `GpuModule.GetMediaReport()/SaveMediaReport()` → `GPU/Reports/media-<UTC>.json`, `system_events kind=gpu source=media`, `MediaSummary` у `/gpu status`; команда `/gpu media [report]` (uk/ru/en); оновлені `/gpu help`, `/gpu status`, `/gpu backends`, `/gpu mode`, `/gpu info` (GPU-01–09), `/status`. Release build 0/0; `GpuMediaTests` (16) + `Gpu|ConfigTests` **243/243 PASS** (3 прогони: 239/243 → 14/16 → 243/243, 0 TIMEOUT); реальний запуск `.tmp-gpu09/real` (порт 8420, `enabled=true`, `mode=GPU`, Intel HD 4600): `/gpu media` → 12 операцій `NOT_IMPLEMENTED`, звіт `GPU/Reports/media-20261227-214522-746.json` (36 223 Б), `/gpu status` → рядок GPU-09, `/gpu backends` → 45 осередків, журнал + 3 `system_events` `source=media`, хеші основного кореня без змін, `app/` перепубліковано. Реальне GPU-прискорення медіа — **не реалізовано** (BL-104); косметичне дублювання «(не реалізовано)» в `/gpu media` — BL-105 (P3, до GPU-10). **Статус:** ACCEPTED власником (2026-12-27; «Приймаю GPU-09 (ACCEPTED) зі збереженням відкритих пунктів BACKLOG. GPU-10 поки не розпочинати.»). Звіт — `docs/GPU-09.md`.

| ID | Статус після 2026-12-27 | Що змінилося / доказ |
|---|---|---|
| GPU-09 | **ACCEPTED власником** (2026-12-27; критичних зауважень немає) | «Приймаю GPU-09 (ACCEPTED) зі збереженням відкритих пунктів BACKLOG. GPU-10 поки не розпочинати.» Оцінка готовності Image & Audio Computing: операції `OCR`/`ASR`/`VIDEO_PROCESSING` у матриці (45 осередків), `GpuMediaCatalog` (12 підоперацій), `GpuMediaAssessor` → усі `NOT_IMPLEMENTED (NO_MEDIA_MODULE)`, `/gpu media [report]` → `GPU/Reports/media-<UTC>.json`; реальний запуск `.tmp-gpu09/real` — 12 операцій `NOT_IMPLEMENTED`; `GpuMediaTests` 16, разом **243/243 PASS**. Усі відкриті пункти BACKLOG збережено. Звіт `docs/GPU-09.md`. |
| BL-104 | Відкрито (нове, некритично; GPU-09) | Медіа-модулі (обробка зображень, OCR, аудіо, ASR, відео) у NOMAD відсутні; GPU-09 — лише оцінка готовності. Реальне GPU-прискорення медіа-операцій не реалізовано (свідомо: немає інтегрованих рушіїв; ТЗ §8.5, §19; у цій сесії також немає придатного GPU-драйвера). Інтеграція зовнішніх рушіїв — окремий майбутній етап. |
| BL-105 | Відкрито (нове, P3, косметичне; GPU-09; відкладено до GPU-10) | У тексті `/gpu media` рядок «Майбутній GPU-шлях: … — не реалізовано (не реалізовано)» дублює «(не реалізовано)» (бо `CandidateGpuPath` уже закінчується цим словом). Знайдено під час реального запуску; виправлення відкладено до GPU-10 (стабілізація), щоб не перевищувати ліміт цільових прогонів підетапу. |
| BL-103 | Відкрито (без змін; рішення власника 2026-12-27 — залишити відкритим) | Реальний GPU offload embeddings (llama.cpp `--embedding` з `-ngl N` на придатному GPU) не перевірено на обладнанні: немає GPU з Vulkan-драйвером (`VULKAN=NO_DRIVER`), OpenCL 1.2 без `ggml-opencl` у llama.cpp. У GPU-09 не виправлялося. |
| BL-102 | Відкрито (без змін; GPU-07) | Вердикти `POSSIBLE` для Intel HD 510–630, UHD 710, GTX 650/750, GT 1030 — документальні; реального тестування на цих поколіннях у NOMAD не було. |
| BL-101 | Відкрито (без змін; GPU-06) | Реальний OOM/аварійний fallback GPU-процесу окремо не провокувався; у GPU-08 одноразовий CPU-fallback embedding-рушія перевірено модульними тестами з підмінами. |
| BL-100 | Відкрито (без змін; рішення власника 2026-12-27) | Benchmark вимірює одну модель за запуск; рекомендація інформаційна; VRAM лише з буферів `--verbose`; для embeddings benchmark-профілю немає (`AUTO` → CPU). |
| BL-78 | Відкрито (без змін; +1 тестовий корінь) | Додано `.tmp-gpu09` (ізольований корінь `real` з junction `engines/llama.cpp`, копією базового `config/nomad.json`, `commands.txt`, `pre-run-hashes.txt`/`post-run-hashes.txt`, `real-cli-out.log`, звіт `GPU/Reports/media-*.json`). Прибрати після приймання, не видаляючи junction рекурсивно. |
| BL-87 | Відкрито (наступні етапи; оновлено) | GPU-09 **ACCEPTED** власником (2026-12-27); GPU-10 (стабілізація) — не розпочинати без окремого розпорядження власника («GPU-10 поки не розпочинати»). |
| BL-95 | Відкрито (процесне; без нових інцидентів) | GPU-09: усі реальні запуски — лише з явним `--root .tmp-gpu09/real`; `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` основного кореня без змін (SHA-256 до/після збігаються). |
| BL-94 | Відкрито (процесне, некритичне; оновлено) | GPU-09: 3 цільові прогони xUnit у межах ліміту (239/243; 14/16 діагностика; 243/243 фінальний), 0 TIMEOUT; 2 виправлення тестових очікувань (жорстко закріплена кількість осередків матриці 30 → `5 * GpuOperations.All.Length`; очікування «GPU-01–09» у `/gpu backends`, де текст має «GPU-01–GPU-09»; відсутній тестовий GPU-runtime у фікстурі звіту — додано тимчасовий `test-vulkan`). |

### Міні-завдання 2026-12-27 (GPU-09)

| Кандидат | Рішення |
|---|---|
| BL-104 | Новий некритичний пункт: медіа-модулі відсутні; GPU-09 — лише оцінка готовності. |
| BL-105 | Новий P3 косметичний пункт: дублювання «(не реалізовано)» в `/gpu media`; відкладено до GPU-10. |
| BL-78 | Додано `.tmp-gpu09`; прибирання після приймання. |
| BL-101/BL-103 | Потребують реального GPU (у цій сесії немає придатного драйвера); не виправлялися. |
| BL-100/BL-102 | Задокументовані обмеження benchmark / документальні вердикти legacy — не стосуються модуля media. |
| BL-94/BL-95 | Ураховано; 0 TIMEOUT, запуски лише з `--root`, хеші основного кореня збігаються. |

## 2026-12-27 — NOMAD AI GPU ENGINE: GPU-08 Knowledge & Vector Computing

GPU-01–GPU-07 прийнято власником (**ACCEPTED**); GPU-08 розпочато на розпорядження власника («Розпочинаємо GPU-08.»). Реалізовано GPU-08: контракт планування embeddings у `Nomad.Ai` (`EmbeddingGpuOffloadRequest` → `EmbeddingGpuLaunchPlan`, `IEmbeddingGpuPlanner`, `EmbeddingLaunchOptions`, `EmbeddingGpuFallbackCodes`); `GpuEmbeddingPlanner` (правила `GpuLlmOffloadPlanner`; `AUTO` для embeddings → CPU); EMBEDDING ENGINE — `GpuPlanner`, запуск `llama-server --embedding` з `-ngl N`/`-dev`/`-ctk/-ctv`, відхилення за `cpuFallback=false`, одноразовий повтор на CPU (`ForceCpu`, `-ngl 0`), `Gpu` у стані, `EmbeddingServerProcess.BuildArguments`; `GpuModule` — `PlanEmbeddingLaunch` (журнал `[gpu]`, `system_events kind=gpu source=knowledge`), `GetKnowledgeReport()`/`SaveKnowledgeReport()` → `GPU/Reports/knowledge-<UTC>.json` (операції `EMBEDDINGS`, `KB_INDEXING`, `VECTOR_SEARCH`, `VECTOR_COMPARE`), `KnowledgeSummary` у `/gpu status`; команда `/gpu knowledge [report]`; оновлені `/gpu help`, `/gpu status`, `/gpu backends`, `/gpu mode`, `/gpu info`, компонент `gpu` у `/status`. Векторний пошук/порівняння — CPU (GPU-обробник `VECTOR_SEARCH` не зареєстровано). Release build 0/0; `GpuKnowledgeTests` (28) + `Gpu|ConfigTests` **227/227 PASS**, після виправлення текстів `Gpu` **220/220 PASS**; реальний запуск `.tmp-gpu08/real` (порт 8420, `enabled=true`, `mode=GPU`, модель EmbeddingGemma 2): `/embedding status` → `READY`; `/gpu knowledge` → план `CPU` (запит `GPU`), fallback `GPU_RUNTIME_NOT_COMPATIBLE`, `VECTOR_SEARCH` → `CPU` (`NO_GPU_BACKEND`); звіт `GPU/Reports/knowledge-20261227-212338-837.json` (9 868 Б); хеші основного кореня без змін. Реальний GPU offload embeddings — **UNVERIFIED** (немає придатного GPU-драйвера; BL-103). **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs/GPU-08.md`.

| ID | Статус після 2026-12-27 | Що змінилося / доказ |
|---|---|---|
| GPU-08 | **ACCEPTED власником** (2026-12-27; критичних зауважень немає) | «Я не бачу підстав вимагати ще одного повного аудиту або додаткового прогону тестів. Обсяг реалізації відповідає етапу. Але важливо не плутати готовність інтеграції з підтвердженим прискоренням на реальному обладнанні. Приймаю GPU-08 (ACCEPTED), залишивши BL-103 відкритим до перевірки на придатному GPU. Можеш починати GPU-09.» Звіт `docs/GPU-08.md`. |
| BL-103 | Відкрито (нове, некритично; GPU-08; рішення власника 2026-12-27 — залишити відкритим) | Реальний GPU offload embeddings (llama.cpp `--embedding` з `-ngl N` на придатному GPU) не перевірено на обладнанні: у цій сесії немає GPU з Vulkan-драйвером (`VULKAN=NO_DRIVER`), OpenCL 1.2 без `ggml-opencl` у llama.cpp. Перевірено планування, аргументи запуску, CPU-fallback і одноразовий повтор на CPU (модульні тести з підмінами). Лишається відкритим до перевірки на придатному GPU. |
| BL-78 | Відкрито (без змін; +1 тестовий корінь) | Додано `.tmp-gpu08` (ізольований корінь `real` з junction `engines/llama.cpp`, `commands.txt`, `pre-run-hashes.txt`/`post-run-hashes.txt`, `real-cli-out.log`, звіт `GPU/Reports/knowledge-*.json`). Прибрати після приймання, не видаляючи junction рекурсивно. |
| BL-87 | Відкрито (наступні етапи; оновлено) | GPU-08 **ACCEPTED** (2026-12-27); розпочато GPU-09 (Image & Audio Computing) на розпорядження власника; GPU-10 — не розпочинати без окремого розпорядження власника. |
| BL-102 | Відкрито (без змін; GPU-07) | Вердикти `POSSIBLE` для Intel HD 510–630, UHD 710, GTX 650/750, GT 1030 — документальні; реального тестування на цих поколіннях у NOMAD не було. |
| BL-101 | Відкрито (без змін; GPU-06) | Реальний OOM/аварійний fallback GPU-процесу окремо не провокувався; у GPU-08 — одноразовий CPU-fallback embedding-рушія перевірено модульними тестами з підмінами. |
| BL-100 | Відкрито (без змін; рішення власника 2026-12-27) | Benchmark вимірює одну модель за запуск; рекомендація інформаційна; VRAM лише з буферів `--verbose`; для embeddings benchmark-профілю немає (`AUTO` → CPU). |
| BL-95 | Відкрито (процесне; без нових інцидентів) | GPU-08: усі реальні запуски — лише з явним `--root .tmp-gpu08/real`; `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` основного кореня без змін (SHA-256 до/після збігаються). |
| BL-94 | Відкрито (процесне, некритичне; оновлено) | GPU-08: 2 цільові прогони xUnit у межах ліміту (227/227; 220/220), 0 TIMEOUT; перша спроба реального CLI-запуску впала з `NOMAD_CONFIG_NOT_FOUND` через відсутній `config/nomad.json` у тестовій фікстурі (скопійовано базовий конфіг, повторний запуск успішний; на продукт не впливає). |

### Міні-завдання 2026-12-27 (GPU-08)

| Кандидат | Рішення |
|---|---|
| BL-103 | Новий некритичний пункт: реальний GPU offload embeddings UNVERIFIED (немає придатного GPU). |
| BL-78 | Додано `.tmp-gpu08`; прибирання після приймання. |
| BL-101/BL-100/BL-102 | Ураховано; не стосуються модуля knowledge або потребують рішення власника / реального GPU. |
| BL-94/BL-95 | Ураховано; 0 TIMEOUT, запуски лише з `--root`, хеші основного кореня збігаються. |

## 2026-12-27 — NOMAD AI GPU ENGINE: GPU-05 Hardware Benchmark

GPU-01–GPU-04 прийнято власником (**ACCEPTED**). Реалізовано GPU-05: ручний benchmark `/gpu benchmark run [модель]` (порівняння CPU і CPU-GPU на `llama-server`: завантаження, TTFT, prompt/generation tok/s, RAM, VRAM із `--verbose`, стабільність), `GpuBenchmarkPlanner` (ключ профілю з 9 компонентів, застарівання, рекомендація), `GpuBenchmarkService` (звіт `GPU/Benchmarks/`, профіль `GPU/Profiles/`, один запуск одночасно), `LlamaGpuBenchmarkProbe`, `/gpu benchmark`, `/gpu status`/`/status`, `benchmarkContextSize/Runs/MaxTokens`; benchmark не запускається при старті й не змінює конфігурацію. Release build 0/0; `GpuBenchmarkTests` (15) + `Gpu*`/`ConfigTests`/`LocalAiTests` **154/154 PASS**; реальний запуск `.tmp-gpu05/real`: `PASS`, CPU 26.1 tok/s (Qwen3.5-0.8B Q4_K_M, 24 шари, 4 потоки, контекст 512), CPU-GPU `SKIPPED (GPU_RUNTIME_NOT_COMPATIBLE)`, рекомендовано `CPU`, профіль актуальний. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs/GPU-05.md`.

| ID | Статус після 2026-12-27 | Що змінилося / доказ |
|---|---|---|
| GPU-07 | **ACCEPTED власником** (2026-12-27; критичних зауважень немає) | «Приймаю GPU-07 зі збереженням BL-102, BL-101 і BL-100 у відкритому backlog. … Розпочинаємо GPU-08.» Каталог 11 legacy-поколінь + оцінка за фактичною перевіркою API (`/gpu legacy [report]`, `GpuLegacyTests` 42; 201/201 PASS). Реальний запуск: Intel HD 4600 → `UNSUPPORTED (NO_LLM_PATH)`; GT 710 — `CONFIRMED` за виміром GPU-06. BL-102/BL-101/BL-100 лишаються відкритими. Звіт `docs/GPU-07.md`. |
| BL-102 | Відкрито (нове, некритично; GPU-07) | Вердикти `POSSIBLE` для Intel HD 510–630, UHD 710, GTX 650/750, GT 1030 — документальні (офіційні таблиці API + вимоги llama.cpp); реального тестування на цих поколіннях у NOMAD не було. `CONFIRMED` має лише GT 710 (GPU-06). Linux-шлях Haswell (Mesa ANV) не перевірявся. |
| BL-78 | Відкрито (без змін; +1 тестовий корінь) | Додано `.tmp-gpu07` (ізольований корінь `real` з junction `engines/llama.cpp`, логи, `commands.txt`, pre/post хеші). Прибрати після приймання. |
| GPU-06 | **ACCEPTED власником** (2026-12-27) | «Приймаю GPU-06. Критичних зауважень до представленого обсягу реалізації не бачу. BL-101 не блокує приймання, але повинен залишатися відкритим. GPU-07 поки не розпочинай.» BL-101 лишено відкритим; GPU-07 не розпочинати без окремого розпорядження. Звіт `docs/GPU-06.md`. |
| GPU-05 | **ACCEPTED власником** (2026-12-27) | «Моє рішення ACCEPTED. GPU-06 можемо розпочинати.»; звіт `docs/GPU-05.md` (додано рядок приймання). |
| BL-87 | Відкрито (наступні етапи; оновлено) | GPU-07 **ACCEPTED** (2026-12-27); розпочато GPU-08 (Knowledge & Vector Computing) на розпорядження власника; GPU-09…GPU-10 — не розпочинати без окремого розпорядження власника. |
| BL-99 | **Виправлено** (GPU-05) | `GpuTexts.Info` більше не показує жорстко «фактично CPU»/`NOT_IMPLEMENTED`: `/gpu info` і `/gpu detect` передають `GpuEngineStatus`, текст відображає фактичний режим і статус прискорення. |
| BL-100 | Відкрито (нове, некритично; рішення власника 2026-12-27 — залишити відкритим) | Benchmark вимірює одну модель за запуск (типова — найменша сумісна chat-GGUF або вказана в `/gpu benchmark run <модель>`); рекомендація інформаційна; ключ профілю охоплює 9 компонентів (не `benchmarkRuns`/`max_tokens`); VRAM лише з буферів `--verbose`. |
| BL-101 | Відкрито (некритично, GPU-06) | Реальний OOM/аварійний fallback GPU-процесу окремо не провокувався; успішний Vulkan offload і вибір AUTO→CPU підтверджені на GT 710. |
| BL-93 | Відкрито (частково перевірено на реальному GPU) | На GT 710 Vulkan offload фактично перевірено; реальний OOM/збійний fallback на обладнанні не перевірявся (BL-101). |
| BL-96 | **Закрито** (2026-12-27, GPU-06) | На GT 710 через Vulkan фактично завантажено Qwen3.5-0.8B: 24/24 GPU-шари, 599.8 MB VRAM, стабільні 5.8 tok/s; CPU 25.8 tok/s, рекомендовано CPU. Див. `docs/GPU-06.md`. |
| BL-94 | Відкрито (процесне, некритичне; оновлено) | GPU-05: 3 цільові прогони xUnit у межах ліміту (run1 141/142 — падіння очікування тесту, виправлено; run2 15/15; run3 154/154), 0 TIMEOUT; перші два запуски CLI в ізольованому корені вийшли одразу через відсутній `api.authToken` у локальному overlay (401 на `/api/settings`) — виправлено локальним токеном, на продукт не впливає. |
| BL-95 | Відкрито (процесне; без нових інцидентів) | GPU-05: усі реальні запуски — лише з явним `--root .tmp-gpu05/real`; `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` основного кореня без змін (SHA-256 до/після збігаються). |
| BL-78 | Відкрито (без змін; +1 тестовий корінь) | Додано `.tmp-gpu05` (ізольований корінь `real`, логи тестів, `probe`, `commands.txt`, `pre-run-hashes.txt`; `real/models` і `real/engines` — junction на робочі каталоги). Прибрати після приймання, не видаляючи junction рекурсивно. |

### Міні-завдання 2026-12-27 (GPU-05)

| Кандидат | Рішення |
|---|---|
| BL-99 | Виправлено: `GpuTexts.Info` + передача `GpuEngineStatus` у `/gpu info`/`/gpu detect`. |
| BL-78 | Додано `.tmp-gpu05`; прибирання після приймання. |
| BL-93/BL-96 | Ураховано; CPU-GPU-кандидат перевірено підмінами; реальний GPU-вимір UNVERIFIED. |
| BL-94/BL-95 | Ураховано; 0 TIMEOUT, запуски лише з `--root`, хеші основного кореня збігаються. |
| BL-100 | Новий некритичний пункт (обмеження benchmark). |

## 2026-12-27 — CHAT-DIAG-01 Діагностика й виправлення маршрутизації NOMAD CHAT

Виправлено першопричину неправильної відповіді на `Привіт! Ти хто?`: дубльовані евристики намірів у `ChatService` замінено єдиним `ChatIntentClassifier` із явними пріоритетами; додано інтенти `identity`, `apology`, `help_offer`; підключено локальні тексти `ChatTexts`; оновлено `Orchestrator`; додано `ChatDiag01Tests` і оновлено `Fix21Tests`. Release build 0/0; цільові xUnit **140/140**, **87/87**, **99/99** PASS; реальний CLI без LLM (10 рядків таблиці ТЗ) і з локальною Qwen3.5-0.8B — PASS. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs/CHAT-DIAG-01.md`.

| ID | Статус після 2026-12-27 | Що змінилося / доказ |
|---|---|---|
| CHAT-DIAG-01 | **IMPLEMENTED / READY FOR ACCEPTANCE** | Першопричину усунуто; звіт `docs/CHAT-DIAG-01.md`. |
| BL-78 | Відкрито (без змін; +1 тестовий корінь) | Додано `.tmp-chat-diag-01` (ізольовані корені `repro`, `real`, `real-llm`, логи тестів; `real-llm/models` і `real-llm/engines` — junction на робочі каталоги). Прибрати після приймання, не видаляючи junction рекурсивно. |
| BL-98 | Відкрито (евристика, некритично) | `ChatIntentClassifier` — таблиці слів/regex без ML; покриті типові формулювання uk/ru/en (регістр, пробіли, пунктуація, кілька речень, розмовні варіанти). Невідомі синоніми чесно переходять до бази знань/LLM/fallback; розширення — додаванням у класифікатор. |
| BL-97 | Відкрито (UNVERIFIED, некритично; без змін) | Інтерактивний ручний ввід у Windows Terminal/CMD окремо не перевірявся; перевірено `app/nomad.exe` з перенаправленим UTF-8 stdin/stdout. |

### Міні-завдання 2026-12-27 (CHAT-DIAG-01)

| Кандидат | Рішення |
|---|---|
| BL-97 | Ураховано; реальний CLI перевірено через перенаправлений stdin; ручний інтерактив лишається UNVERIFIED. |
| BL-78 | Додано `.tmp-chat-diag-01`; прибирання після приймання. |
| BL-98 | Новий некритичний пункт (евристична природа класифікатора). |

## 2026-12-27 — CLI-CHAT-01 Conversation Role & Prompt Formatting

Точкове виправлення CLI: запрошення `Ви> `, префікс відповідей `NOMAD> ` через єдині константи `CliRenderer.UserPrompt`/`AssistantPrefix`; змінено лише `src/Nomad.Cli/Program.cs` і `src/Nomad.Cli/CliRenderer.cs`. Release build 0/0; `MinimalChatTests|HelpTextTests` 15/15 PASS; реальний запуск `app/nomad.exe --root .tmp-cli-chat-01/…` підтвердив сценарії 1–8 ТЗ (LLM, без LLM, база знань, багаторядкова відповідь, fallback після помилки LLM, команди, послідовність повідомлень, українська й англійська). ChatService, історія, LLM Runtime, API, WEB Chat і команди не змінювалися. **Статус:** ACCEPTED власником (2026-12-27, «Приймаю»). Звіт — `docs/CLI-CHAT-01.md`.

| ID | Статус після 2026-12-27 | Що змінилося / доказ |
|---|---|---|
| CLI-CHAT-01 | **ACCEPTED власником** (2026-12-27) | «Приймаю»; звіт `docs/CLI-CHAT-01.md` (додано рядок приймання). |
| BL-97 | Відкрито (UNVERIFIED, некритично) | CLI-CHAT-01: інтерактивний ручний ввід у Windows Terminal і стандартному CMD не перевірявся окремо; перевірено реальний `app/nomad.exe` з перенаправленим UTF-8 stdin/stdout і чинний UTF-8 вивід CLI. Механізм вводу/кодування не змінювався. |

## 2026-12-27 — NOMAD AI GPU ENGINE: GPU-04 LLM GPU Offloading

GPU-01, GPU-02 (2026-12-26) і GPU-03 (2026-12-27) прийнято власником (**ACCEPTED**). Реалізовано GPU-04: контракт LLM Engine ↔ GPU ENGINE (`ILlmGpuOffloadPlanner`, `LlmGpuOffloadRequest` → `LlmGpuLaunchPlan`), пошук сумісного GPU-runtime llama.cpp (лише файли), контроль пам'яті GPU/спільної RAM, автоматичний/ручний `gpuLayers`, повний/частковий/CPU-only offload, fallback на CPU (у т.ч. після помилки GPU-запуску), аргументи `llama-server` (`-ngl`, `-dev`, `-ctk`, `-ctv`), `kvCacheType` у конфігурації, стан GPU-запуску в AI/API, `LLM GPU offload`/`PARTIAL` у `/gpu status` і `/status`. Release build 0/0; `GpuOffloadTests` (19) + `Gpu*`/`LocalAiTests` **132/132 PASS**; реальний запуск `app/nomad.exe --root .tmp-gpu04/real` — fallback на CPU через відсутність сумісного GPU-runtime; реальний GPU-offload на обладнанні UNVERIFIED. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs/GPU-04.md`.

| ID | Статус після 2026-12-27 | Що змінилося / доказ |
|---|---|---|
| GPU-01 | **ACCEPTED власником** | «Приймаю GPU-01. Продовжуємо.» (2026-12-26); звіт `docs/GPU-01.md`. |
| GPU-02 | **ACCEPTED власником** | 2026-12-26; звіт `docs/GPU-02.md`. |
| GPU-03 | **ACCEPTED власником** | «GPU-03 приймаю. Продовжуй GPU-04» (2026-12-27); звіт `docs/GPU-03.md` (додано рядок приймання). |
| GPU-04 | **ACCEPTED власником** (2026-12-27) | «GPU-04: LLM GPU Offloading приймаю. Продовжувати завдання поки не потрібно.»; звіт `docs/GPU-04.md` (додано рядок приймання). |
| BL-87 | Відкрито (наступні етапи; оновлено) | GPU-05…GPU-10 (benchmark/автовибір, memory manager, завантаження GPU backend і GPU-обчислення, профілі, планувальник навантаження) — не розпочинати без окремого розпорядження власника (GPU-04 прийнято 2026-12-27). GPU offload LLM реалізовано в GPU-04. |
| BL-88 | Частково закрито в GPU-02 (без змін у GPU-04) | Статус підтримки backend — у матриці (`/gpu backends`); `ComputeStatus` у звіті про обладнання лишається `UNKNOWN`. |
| BL-89 | Відкрито (відкладено) | Виявлення обладнання й перевірка API реалізовані лише для Windows; розширення на Linux — за окремим ТЗ. |
| BL-90 | Відкрито (відкладено) | Локальна таблиця відомих PCI ID покриває обмежений перелік пристроїв; невідомі — `UNKNOWN`. |
| BL-91 | Відкрито (UNVERIFIED на реальному обладнанні) | `CudaApiProbe` на машині без NVIDIA не виконувався; перевірити на машині з NVIDIA GPU (GPU-05/GPU-07). |
| BL-92 | Відкрито (UNVERIFIED на реальному обладнанні) | `VulkanApiProbe` гілка з фізичними пристроями на реальному ICD не виконувалася. |
| BL-93 | Відкрито (UNVERIFIED на реальному GPU; оновлено) | GPU-04 додав тести планувальника/модуля/сервісу з підмінами й тимчасовими файлами runtime; реальний GPU-запуск моделі та реальний OOM/збійний fallback не перевірялися (на машині немає GPU-збірки llama.cpp). |
| BL-94 | Відкрито (процесне, некритичне; оновлено) | GPU-04: кілька ітерацій збірки/тестів через помилку компіляції `Math.Min` і очікування тестів (деталі — `docs/TEST_RESULTS.md`); на продукт не впливає. |
| BL-95 | Відкрито (процесне; інцидент основного кореня) | GPU-04: перший запуск `app/nomad.exe` без `--root` виконався в основному корені: `gpuEngine.mode` у `config/nomad.local.json` змінено (відновлено з PRE-копії, SHA-256 `fbfeb2b7…` збігається), додано 6 службових `system_events` у `data/nomad.db` (видалено; логічно 69 записів, `max(id)=69`; байтовий SHA-256 SQLite інший через перезапис сторінок), оновлено журнал `data/logs/`. Користувацькі дані не змінювалися. Надалі CLI лише з явним `--root`. |
| BL-96 | Відкрито (UNVERIFIED на реальному GPU) | Реальний LLM GPU offload (завантаження GGUF через GPU-runtime llama.cpp, `-ngl/-dev/-ctk/-ctv`, продуктивність, OOM-fallback) не перевірено на обладнанні: на машині лише CPU `b13368-cpu-x64`, без `ggml-{cuda,vulkan,opencl,sycl}`; backend OPENCL/VULKAN/CUDA=UNSUPPORTED, SYCL=NO_BACKEND. Перевірити з GPU-збіркою llama.cpp. |
| BL-97 | Відкрито (евристика) | Зіставлення назв пристроїв API з токенами llama.cpp (`Vulkan0`/`CUDA0`/`SYCL0`/`OpenCL0`/`GPU0`/`CPU0`) — за зразком; за невідповідності `-dev` не передається (llama.cpp обирає пристрій типово), що фіксується в діагностиці. |
| BL-78 | Відкрито (без змін; +1 тестовий корінь) | Додано `.tmp-gpu04` (ізольований запуск, логи, тимчасовий інструмент SQLite), не видалявся; прибрати `.tmp-gpu01`…`.tmp-gpu04` після приймання власником. |
| BL-81 / BL-67 / BL-84…BL-86 | Відкрито (без змін) | Не входили в обсяг GPU-04. |

### Міні-завдання 2026-12-27 (GPU-04)

| Кандидат | Рішення |
|---|---|
| BL-93 | Ураховано; додано тести з підмінами/тимчасовими файлами runtime; реальний GPU — UNVERIFIED (BL-96). |
| BL-94 | Ураховано; очікування тестів фіксувалися до запуску; відхилення зафіксовані. |
| BL-78 | Додано `.tmp-gpu04`; прибирання після приймання. |

## 2026-12-26 — NOMAD AI GPU ENGINE: GPU-03 CPU-GPU Execution Mode

GPU-01 Hardware Detection і GPU-02 Backend Discovery прийнято власником (**ACCEPTED**, 2026-12-26). Реалізовано GPU-03: режими `CPU`/`CPU-GPU`/`GPU`/`AUTO`, єдиний інтерфейс виконання (план → обробник → результат), планувальник (режим, GPU backend за матрицею, пристрій, параметри запуску, причини fallback/відхилення), Fallback Manager (планований і під час виконання; лише за `cpuFallback=true` і безпечної операції на CPU), тайм-аут GPU-обробника, `/gpu mode` зі збереженням у `config/nomad.local.json` (`gpuEngine.mode`), `/gpu exec` (діагностичний CPU-обробник; LLM не запускається), поля режиму/причини/обробників у `/gpu status` і `/status`, журнал `[gpu]`/`system_events`. Прискорення GPU — `NOT_IMPLEMENTED`; GPU-обробники не зареєстровані; GPU-04+ не реалізовувалися. Release build 0/0; `GpuTests`+`GpuBackendTests`+`GpuExecutionTests` 104/104 PASS; регресія 118/118 і 13/13 PASS; реальний запуск: `/gpu mode gpu` збережено, `/gpu exec` → `FALLBACK_OK` (`DISABLED`), `/gpu exec image` → `REJECTED` (`OPERATION_NOT_ON_CPU`), `/gpu exec llm` → `OK`. Повний набір тестів — 1 TIMEOUT (зупинено на 300 с), заміщено цільовими прогонами. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs/GPU-03.md`.

| ID | Статус після 2026-12-26 | Що змінилося / доказ |
|---|---|---|
| GPU-01 | **ACCEPTED власником** | «Приймаю GPU-01. Продовжуємо.» (2026-12-26); звіт `docs/GPU-01.md`. |
| GPU-02 | **ACCEPTED власником** | «Якщо немає критичних зауважень, тоді я приймаю GPU-02…» (2026-12-26); звіт `docs/GPU-02.md` (додано рядок приймання). |
| GPU-03 | **ACCEPTED власником** (2026-12-27) | `docs/GPU-03.md` (рядок приймання); «GPU-03 приймаю. Продовжуй GPU-04». |
| BL-87 | Відкрито (наступні етапи; оновлено) | GPU-04…GPU-10 (GPU-обробники, завантаження/ініціалізація GPU backend, offloading LLM, benchmark, профілі, планувальник навантаження, memory manager, реальний fallback на GPU-шляху) — не розпочинати до приймання GPU-03 власником. |
| BL-88 | Частково закрито в GPU-02 (без змін у GPU-03) | Статус підтримки backend — у матриці (`/gpu backends`); `ComputeStatus` у звіті про обладнання лишається `UNKNOWN`. |
| BL-89 | Відкрито (відкладено) | Виявлення обладнання й перевірка API реалізовані лише для Windows; розширення на Linux — за окремим ТЗ. |
| BL-90 | Відкрито (відкладено) | Локальна таблиця відомих PCI ID покриває обмежений перелік пристроїв; невідомі — `UNKNOWN`. |
| BL-91 | Відкрито (UNVERIFIED на реальному обладнанні) | `CudaApiProbe` на машині без NVIDIA не виконувався (`nvcuda.dll` відсутня → `NO_DRIVER`). Перевірити на машині з NVIDIA GPU (GPU-04/GPU-07). |
| BL-92 | Відкрито (UNVERIFIED на реальному обладнанні) | `VulkanApiProbe` перевірив лише гілку `NO_DRIVER` (`VK_ERROR_INCOMPATIBLE_DRIVER`); гілка з фізичними пристроями на реальному ICD не виконувалася. |
| BL-93 | Відкрито (UNVERIFIED на реальному GPU) | GPU-шлях виконання GPU-03 (вибір `SUPPORTED`/`EXPERIMENTAL` GPU backend, вибір пристрою, `GPU_HANDLER_MISSING`, fallback після збою/винятку/тайм-ауту GPU-обробника, `FALLBACK_OK` з GPU) перевірено лише підмінами в тестах: на цій машині всі GPU backend `UNSUPPORTED`/`NO_DRIVER`/`NO_BACKEND`, GPU-обробників у продукті немає (GPU-04+). Перевірити з реальним GPU-обробником і підтримуваним GPU. |
| BL-94 | Відкрито (процесне, некритичне) | GPU-03: 9 цільових тестових прогонів замість 2–3 (ітеративні виправлення очікувань нових тестів, повтор після блокування файлу збірки) і 1 TIMEOUT повного набору (зупинено на 300 с); PRE-копії змінених файлів не створювалися (git відсутній). На продукт не впливає; надалі фіксувати очікування тестів до запуску й обмежуватися цільовими прогнами. |
| BL-78 | Відкрито (без змін; +1 тестовий корінь) | Додано `.tmp-gpu03` (ізольований корінь реального запуску GPU-03 і логи), не видалявся; прибрати `.tmp-gpu01`, `.tmp-gpu02`, `.tmp-gpu03` після приймання власником. |
| BL-81 / BL-67 / BL-84…BL-86 | Відкрито (без змін) | Не входили в обсяг GPU-03. |

### Міні-завдання 2026-12-26 (GPU-03)

| Кандидат | Рішення |
|---|---|
| BL-81, BL-67, BL-78, BL-84…BL-86, BL-89…BL-92 | `NO APPLICABLE DEFECTS` для окремого міні-завдання: не є підтвердженими малими дефектами коду цього обсягу. |
| **Підсумок** | Дефектів продукту за міні-завданням не знайдено; падіння перших прогонів нових тестів GPU-03 (очікування тестів, `/gpu exec` без аргументу) виправлено в основному завданні. |

### Відкладено (DEFERRED, GPU-03)

- GPU-04+ — за окремим рішенням власника після приймання GPU-03.
- Реальна перевірка GPU-шляху виконання на підтримуваному GPU — після появи GPU-обробників (GPU-04+); BL-91, BL-92 без змін.

## 2026-12-26 — NOMAD AI GPU ENGINE: GPU-02 Backend Discovery

GPU-01 Hardware Detection прийнято власником (**ACCEPTED**, 2026-12-26). Реалізовано GPU-02: виявлення backend (CPU, OpenCL, Vulkan, CUDA, SYCL), перевірка API (факти файлу/реєстру + реальне опитування OpenCL/Vulkan; CUDA — за наявності `nvcuda.dll`), 8 статусів підтримки, локальна матриця сумісності 5×6 (30 осередків), Backend Manager (кеш, ізоляція помилок, вибір CPU, ініціалізація, shutdown), `/gpu backends`, `/gpu detect` з перевіркою backend, `GPU/Cache/compatibility-matrix.json`, журнал `[gpu]`/`system_events`. Прискорення GPU — `NOT_IMPLEMENTED`; вибраний backend — CPU; GPU-03+ не реалізовувалися. Release build 0/0; `GpuTests`+`GpuBackendTests` 67/67 PASS; регресія 90/90 PASS; реальний запуск: CPU=SUPPORTED, OPENCL=UNSUPPORTED (API AVAILABLE, 2 пристрої), VULKAN=NO_DRIVER, CUDA=NO_DRIVER, SYCL=NO_BACKEND. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs/GPU-02.md`.

| ID | Статус після 2026-12-26 | Що змінилося / доказ |
|---|---|---|
| GPU-01 | **ACCEPTED власником** | «Приймаю GPU-01. Продовжуємо.» (2026-12-26); звіт `docs/GPU-01.md`. |
| GPU-02 | **IMPLEMENTED / READY FOR ACCEPTANCE** | `docs/GPU-02.md`; нові `GpuBackendContracts.cs`, `GpuApiProbes.cs`, `GpuBackendManager.cs`, `tests/Nomad.Tests/GpuBackendTests.cs` (31); `GpuTests`+`GpuBackendTests` 67/67, регресія 90/90; реальний `/gpu backends`. |
| BL-87 | Відкрито (наступні етапи; оновлено) | GPU-03…GPU-10 (режими виконання, завантаження/ініціалізація GPU backend, offloading LLM, benchmark, профілі, планувальник, memory manager, fallback) — не розпочинати до приймання GPU-02 власником. |
| BL-88 | Частково закрито в GPU-02 | Статус підтримки backend тепер визначається матрицею (`/gpu backends`); `GpuDeviceInfo.ComputeStatus` у звіті про обладнання лишається `UNKNOWN` (сумісність конкретного пристрою з рушієм підтверджується лише фактичним тестуванням — GPU-03+). |
| BL-89 | Відкрито (відкладено) | Виявлення обладнання й перевірка API реалізовані лише для Windows (реєстр/System32); на інших ОС — `NOT_SUPPORTED`/наявність файлів. Розширення на Linux — за окремим ТЗ. |
| BL-90 | Відкрито (відкладено) | Локальна таблиця відомих PCI ID (`GpuKnownDevices`) покриває обмежений перелік пристроїв; для невідомих — `UNKNOWN`. Розширювати в міру потреби. |
| BL-91 | Відкрито (UNVERIFIED на реальному обладнанні) | `CudaApiProbe` (cuInit/cuDeviceGetCount/cuDeviceGetName/cuDeviceTotalMem/cuDeviceGetAttribute) на машині без NVIDIA не виконувався: `nvcuda.dll` відсутня → `NO_DRIVER`. Перевірити на машині з NVIDIA GPU і драйвером (GPU-04/GPU-07). |
| BL-92 | Відкрито (UNVERIFIED на реальному обладнанні) | `VulkanApiProbe` на машині без Vulkan ICD перевірив гілку `NO_DRIVER` (`VK_ERROR_INCOMPATIBLE_DRIVER`, loader 1.3.300.0, 4 розширення); гілка з фізичними пристроями (vkEnumeratePhysicalDevices/vkGetPhysicalDeviceProperties) на реальному ICD не виконувалася. Перевірити на машині з Vulkan-драйвером. Обсяг пам'яті Vulkan і розширення пристроїв у GPU-02 не запитувалися. |
| BL-78 | Відкрито (без змін; +1 тестовий корінь) | Додано `.tmp-gpu02/real` (ізольований корінь реального запуску GPU-02), не видалявся; прибрати `.tmp-gpu01`, `.tmp-gpu02` після приймання власником. |
| BL-81 / BL-67 / BL-84…BL-86 | Відкрито (без змін) | Не входили в обсяг GPU-02. |

### Міні-завдання 2026-12-26 (GPU-02)

| Кандидат | Рішення |
|---|---|
| BL-81, BL-67, BL-78, BL-84…BL-90 | `NO APPLICABLE DEFECTS` для окремого міні-завдання: не є підтвердженими малими дефектами коду цього обсягу. |
| **Підсумок** | Дефектів продукту за міні-завданням не знайдено; єдине падіння першого прогону нових тестів GPU-02 виправлено в основному завданні. |

### Відкладено (DEFERRED, GPU-02)

- GPU-03+ — за окремим рішенням власника після приймання GPU-02.
- Реальні перевірки CUDA і Vulkan-з-ICD — на відповідному обладнанні (BL-91, BL-92).

## 2026-12-26 — NOMAD AI GPU ENGINE: GPU-01 Hardware Detection

Реалізовано лише виявлення графічного обладнання (реєстр Windows → виробник, назва, PCI ID, тип-евристика, архітектура з локальної таблиці або `UNKNOWN`, драйвер, заявлена пам'ять, наявність `OpenCL.dll`/`vulkan-1.dll`/`nvcuda.dll`), звіт `GpuHardwareReport`, `/gpu info|status|detect|report|help`, конфіг `gpuEngine`, компонент `gpu` у `/status`, журнал `[gpu]`/`system_events`, `GPU/INFO.md`. Прискорення GPU — `NOT_IMPLEMENTED`, фактичний режим — `CPU`; GPU-02+ не реалізовувалися (§23 специфікації). Release build 0/0; `GpuTests` 36/36 PASS; цільова регресія 61/61 PASS; реальний запуск `app/nomad.exe` у `.tmp-gpu01/real` — `DETECTED` Intel(R) HD Graphics 4600. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs/GPU-01.md`.

| ID | Статус після 2026-12-26 | Що змінилося / доказ |
|---|---|---|
| GPU-01 | **IMPLEMENTED / READY FOR ACCEPTANCE** | `docs/GPU-01.md`; нові `src/Nomad.Chat/Gpu/*`, `tests/Nomad.Tests/GpuTests.cs` (36), `GPU/INFO.md`; `GpuTests` 36/36, регресія 61/61, реальний `/gpu info|status|report`. |
| BL-87 | Відкрито (наступні етапи) | GPU-02…GPU-10 (backend, матриця сумісності, offloading LLM, benchmark, профілі, планувальник, memory manager, fallback) — не розпочинати до приймання GPU-01 власником (§23 специфікації). |
| BL-88 | Відкрито (відкладено) | `ComputeStatus="UNKNOWN"` — обчислювальні можливості (сумісність backend) у GPU-01 свідомо не перевіряються; перевірка належить GPU-02+. |
| BL-89 | Відкрито (відкладено) | Виявлення реалізовано лише для Windows (реєстр дисплейних адаптерів); на інших ОС — `NOT_SUPPORTED` без звернення до джерела. Розширення на Linux — за окремим ТЗ. |
| BL-90 | Відкрито (відкладено) | Локальна таблиця відомих PCI ID (`GpuKnownDevices`) покриває обмежений перелік пристроїв (Intel HD/UHD, кілька NVIDIA); для невідомих пристроїв архітектура чесно `UNKNOWN`. Розширювати в міру потреби. |
| BL-78 | Відкрито (без змін; +1 тестовий корінь) | Додано `.tmp-gpu01/real` (ізольований корінь реального запуску GPU-01), не видалявся; прибрати після приймання власником. |
| BL-81 / BL-67 / BL-84…BL-86 | Відкрито (без змін) | Не входили в обсяг GPU-01. |

### Міні-завдання 2026-12-26 (GPU-01)

| Кандидат | Рішення |
|---|---|
| BL-81, BL-67, BL-78, BL-84…BL-86 | `NO APPLICABLE DEFECTS` для окремого міні-завдання: не є підтвердженими малими дефектами коду цього обсягу. |
| **Підсумок** | Дефектів продукту за міні-завданням не знайдено; 4 падіння першого прогону нових тестів GPU-01 виправлено в основному завданні. |

### Відкладено (DEFERRED, GPU-01)

- GPU-02…GPU-10 — згідно з §23 специфікації: «До завершення GPU-01 не переходити до реалізації GPU offloading, benchmark або запуску LLM на GPU».
- Перевірка сумісності backend / обчислювальних можливостей (`ComputeStatus=UNKNOWN`), встановлення драйверів і завантаження бібліотек (свідомо не виконуються).

## 2026-12-26 — усунення застарілих ресурсних обмежень

**Доопрацювання (на вимогу власника):** адаптивний резерв RAM (3 % або явний) тепер є попередженням, а не забороною запуску; модель, що вміщується у фактично вільну RAM за оцінкою, запускається (помилка завантаження повідомляється як фактична); `REFUSED` лише за фактичної нестачі RAM. Цільові тести `ResourceAdaptive|LocalAi` 17/17 PASS; браузерний сценарій 891 МБ / 178 МБ < 240 МБ → попередження й `LOADED` Qwen3.5-0.8B. Статус: **ACCEPTED** (рішення власника NOMAD, 2026-12-26; завдання закрито).

Прибрано жорсткий ліміт CPU 50 % (Job Object rate control), обов'язковий резерв RAM 20 %, заборону запуску моделі через <20 % RAM після завантаження та примусовий `LOW_RESOURCE`; типово `resources = AUTO / 100 / 0 / 0` (адаптивні 3 % RAM, 1–2 GiB диска, повне використання CPU). UI показує фактичне навантаження CPU і total/used/free RAM, оцінку пам'яті та прогноз залишку. Release build 0/0; фінальний цільовий прогін 64/64 PASS; реальний Qwen3.5-0.8B: LOADED, чат 24,4 с (`mode=llm`, `llmStatus=LOADED`), CPU середнє 71,4 % / максимум 100 % усіх ядер (18/23 >50 %), `cpuLimit.enforced=false`, `mechanism=None`. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs/RESOURCE-LEGACY-LIMITS.md`.

| ID | Статус після 2026-12-26 | Що змінилося / доказ |
|---|---|---|
| BL-79 | **Закрито (основне завдання)** | `FsOps.DiskReserveBytes` 16 МБ → `DiskReserveBytesFor()` на базі `ResourcePolicy.EffectiveDiskReserveGb` (адаптивні 1–2 GiB; явний `resources.diskReserveGb > 0` має пріоритет). Виклики в `ArchiveTools.cs` і `FilesystemEngineTools.cs` передають `context.Config.Resources.DiskReserveGb`. Тест `Filesystem_DiskReserve_UsesAdaptivePolicy_NotFixed16Mb`; run4 64/64 PASS. |
| BL-81 | Відкрито (відкладено, без змін) | Шаблон «files» (кроки 4–6 без попередньо заповнених параметрів) — окрема функціональність, у це ТЗ не входила. |
| BL-67 | Відкрито (без змін) | Візуальний браузерний прогін вкладки «Інструменти» не виконувався; для цього ТЗ перевірено `GET /`, наявність нових ключів UI і API. |
| BL-78 | Відкрито (без змін; +1 тестовий корінь) | Прибрати тестові копії після приймання власником; додано `.tmp-01g7/qwen` (ізольований корінь реальної перевірки Qwen3.5-0.8B), не видалявся. |
| BL-77 / BL-41 / BL-05 / BL-58 | **Знято ресурсний блокер** | Обов'язковий резерв 20 % і примусовий `LOW_RESOURCE` скасовано; запуск Qwen3.5-0.8B на конфігурації зі скриншота дозволено (адаптивний запас 3 %), реальний запуск і чат підтверджено. |
| BL-16 | **Актуально** | `NOMAD_DISABLE_CPU_LIMIT=1` лишається як явний вимикач; типово CPU 100 % без обмеження. |

### Міні-завдання 2026-12-26

| Кандидат | Рішення |
|---|---|
| BL-79, BL-81, BL-67, BL-78 | `NO APPLICABLE DEFECTS` для окремого міні-завдання: BL-79 виправлено в основному завданні; BL-81/BL-67/BL-78 не є підтвердженими малими дефектами коду цього обсягу. |
| **Підсумок** | Підтверджених некритичних дефектів продукту за міні-завданням не знайдено; BL-79 закрито в основному завданні. |

### Відкладено (DEFERRED)

- Адаптивні типові значення для явно конфігурованих `translation.maxConcurrentRequests` (1), `toolBroker.maxConcurrentExecutions` (2), `embedding.maxQueueSize` (2000) і серверного слоту llama.cpp `-np 1` не змінювалися: це не приховані пороги CPU/RAM/LOW_RESOURCE, а явні налаштування з валідацією; зміна типових значень зачіпає контракти 01D/01E/EMBEDDING-01 і потребує окремого ТЗ.

## ADVANCED-01G.3 (2026-12-25) — REAL WEB SEARCH PROVIDER (Brave Search API)

ADVANCED-01G.3 додав один реальний пошуковий провайдер за документованим API: `src\Nomad.Chat\Web\WebSearchProvider.cs` (`BraveWebSearchProvider : IWebSearchProvider`, `GET https://api.search.brave.com/res/v1/web/search`, `q`/`count`/`text_decorations=false`; ключ лише зі змінної середовища `NOMAD_SEARCH_API_KEY`; без ключа — `WEB_PROVIDER_KEY_MISSING` до DNS/мережі). Усі запити — через наявний `WebUrlGuard.ValidateAndResolveAsync` + `BclHttpWebTransport` (DNS pinning, TLS, без redirects/cookies/proxy); JSON і заголовки `Accept`/`X-Subscription-Token` дозволені лише для `api.search.brave.com` + `AllowJsonResponse=true` (`web.fetch` їх не отримує). Результати нормалізовані (`title/url/snippet/position/source=brave`), відсутні поля → `""`, некоректні URL пропускаються, порожні результати валідні; сторінки результатів не завантажуються. Помилки: `WEB_PROVIDER_KEY_MISSING`, `WEB_PROVIDER_AUTH_FAILED` (401/403), `WEB_PROVIDER_RATE_LIMITED` (429, без повторів), `WEB_PROVIDER_ERROR` (3xx/5xx/мережа), `WEB_PROVIDER_BAD_RESPONSE` (JSON) — разом 22 коди `WEB_*`; мапінг у `NOMAD_TOOL_*`. Реальний пошук — лише `provider=http` + `enabled=true` + `allowNetwork=true` + ключ; без дозволу — `web.search` DENY політики і `WEB_NETWORK_NOT_ALLOWED`; типово — `provider=mock`, `allowNetwork=false` (без змін); тихого fallback немає. `web.status`: +`searchProviderName`, `searchApiKeyConfigured`, `realSearchAvailable` (реальний провайдер + ключ + дозвіл), warning `search_api_key_missing`. Новий `tests\Nomad.Tests\WebSearchProviderTests.cs` — 27 випадків; `WebHttpTransportTests` +1 (34); `WebTests` оновлено (113 випадків); повна регресія **426/426 PASS** двічі; Release build 0/0; **живий smoke реального пошуку — NOT VERIFIED** (ключа/дозволу не було). **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs\ADVANCED-01G.3.md`. `data\nomad.db` (v9), `config\nomad.local.json`, `config\nomad.json` без змін; `app\` перепубліковано (356 файлів, 122 935 524 Б).

| ID | Статус після ADVANCED-01G.3 | Що змінилося / доказ |
|---|---|---|
| BL-82 | **Відкрито частково** | **Реалізовано:** реальний HTTP-транспорт (01G.2) і реальний вебпошук — один провайдер Brave Search API (01G.3). **Не реалізовано:** браузер/JS-рушій, авторизація на сайтах, автоматичні дії, CAPTCHA/anti-bot, кілька провайдерів/вибір у конфізі, пагінація (`offset`), автоматичне завантаження сторінок результатів. | Окремі підзавдання 01G.4+ за окремими ТЗ; не вважати 01G.3 браузером. |
| BL-79 | Відкрито (відкладено, без змін) | `FsOps.DiskReserveBytes` 16 МБ vs `resources.diskReserveGb` (10 GiB) — у 01G.3 не входило. |
| BL-81 | Відкрито (відкладено, без змін) | Шаблон «files» (кроки 4–6 без попередньо заповнених параметрів) — у 01G.3 не входило. |
| BL-67 | Відкрито (без змін) | Візуальний браузерний прогін вкладки «Інструменти» (у т.ч. `web.*`) не виконувався; перевірено API/CLI-тестами. |
| BL-78 | Відкрито (без змін, без нових копій) | Тестові копії для приймання — видалити після приймання власником; 01G.3 нових копій не створював. |

### Міні-завдання ADVANCED-01G.3

| Кандидат | Рішення |
|---|---|
| BL-79, BL-81, BL-67, BL-78 | Не є підтвердженими малими дефектами коду в межах 01G.3 (відкладений резерв / шаблон / візуальний прогін / тестові копії). |
| BL-82 | Інформаційний (браузер/JS/CAPTCHA — наступні етапи), не дефект. |
| **Підсумок** | **Підтверджених некритичних дефектів у межах роботи 01G.3 не знайдено** — зафіксовано прямо, без вигадування; змін коду за міні-завданням немає. Виявлені під час роботи дефекти тестів (2) виправлено в межах основного завдання. |

## ADVANCED-01G.2 (2026-12-25) — REAL HTTP TRANSPORT + DNS PINNING (BL-83)

ADVANCED-01G.2 реалізував реальний HTTP-транспорт за `IWebTransport`: `src\Nomad.Chat\Web\WebHttpTransport.cs` (`BclHttpWebTransport`, .NET BCL `SocketsHttpHandler`/`HttpClient`, без нових залежностей) — лише GET, лише http/https:80/443, потоковий ліміт `MaxResponseBytes` на фактичних (декомпресованих) байтах без довіри до `Content-Length`, тайм-аут/`CancellationToken`, без cookies/облікових даних/`Authorization`/proxy, штатна TLS-перевірка, лише текстові HTML/plain text, декодування BOM/заголовок/meta/CodePages/UTF-8, контрольовані HTTP-помилки. **BL-83 закрито:** `WebUrlGuard.ValidateAndResolveAsync` передає перевірений набір IP → `WebTransportRequest.ResolvedAddresses`; транспорт підключається лише до pinned IP без DNS і перевіряє фактичну віддалену адресу; hostname збережено для `Host`/TLS/SNI/сертифіката; `AllowAutoRedirect=false`, кожен redirect обробляє `GuardedWebFetcher` із новою перевіркою URL/DNS/IP; лише порти 80/443; `allowNetwork=true` валідний лише за `web.provider=http`; `web.fetch` при `provider=http` і `allowNetwork=false` → DENY навіть попри рівень A; `web.status` чесно показує `transportStatus` (`AVAILABLE`/`DISABLED`/`BLOCKED_BY_POLICY`/`NOT_CONFIGURED`/`NOT_SELECTED`) і `realSearchAvailable=false`; `web.search` при `provider=http` → `WEB_PROVIDER_UNAVAILABLE`; вміст сторінки — недовірливі дані (тест). Новий `tests\Nomad.Tests\WebHttpTransportTests.cs` — 33 випадки; `WebTests` оновлено (113 випадків); повна регресія **398/398 PASS**; Release build 0/0; live smoke `https://example.com/` — `SMOKE_OK` (200, `realFetch=True`, `isMock=False`) двічі. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs\ADVANCED-01G.2.md`. Типово лишається `provider=mock`, `allowNetwork=false`; `data\nomad.db` (v9), `config\nomad.local.json`, `config\nomad.json` без змін; `app\` перепубліковано (356 файлів, 122 919 260 Б).

| ID | Статус після ADVANCED-01G.2 | Що змінилося / доказ |
|---|---|---|
| BL-83 | **Закрито (основне завдання 01G.2)** | DNS pinning: `WebUrlValidationResult.Addresses` → `WebTransportRequest.ResolvedAddresses` → `ConnectCallback` (TCP лише до pinned IP) + перевірка `RemoteEndPoint`; порожній набір/заблоковані IP → `WEB_ADDRESS_BLOCKED` без мережевого запиту; без DNS у транспорті; `AllowAutoRedirect=false` + повторний `ValidateAndResolveAsync` на кожному redirect; порти лише 80/443 (`WEB_PORT_NOT_ALLOWED`); штатна TLS-перевірка (самопідписаний сертифікат відхилено тестом); семантика `web.status` при `enabled=false` (`DISABLED`) і назви для `provider=http` (`AVAILABLE`/`DISABLED`/`BLOCKED_BY_POLICY`/`NOT_CONFIGURED`/`NOT_SELECTED`) зафіксовані; `SystemWebDnsResolver` перевірено живим smoke. Тести: `WebHttpTransportTests` (pinning/rebinding/змішаний DNS/redirect на приватну адресу/нестандартний порт/скасування/тайм-аут/розмір/HTTP-помилки/відсутність секретів у логах). |
| BL-82 | **Відкрито частково** | Реальний HTTP-транспорт за `IWebTransport` **реалізовано** (лише GET, http/https:80/443, текстові HTML/plain text; лише за `provider=http` + `enabled=true` + `allowNetwork=true`). **Не реалізовано:** реальний вебпошук (пошуковий провайдер), браузер/JS-рушій, авторизація на сайтах, автоматичні дії, CAPTCHA; `web.search` при `provider=http` → `WEB_PROVIDER_UNAVAILABLE`; `realSearchAvailable=false`. | Реалізовувати окремими підзавданнями 01G.3+ за окремими ТЗ; не вважати 01G.2 готовим пошуком/браузером. |
| BL-79 | Відкрито (відкладено, без змін) | `FsOps.DiskReserveBytes` 16 МБ vs `resources.diskReserveGb` (10 GiB) — не мала зміна, у міні-завдання 01G.2 не входило (ТЗ §2). |
| BL-81 | Відкрито (відкладено, без змін) | Шаблон «files» (кроки 4–6 без попередньо заповнених параметрів) — окрема функціональність, у міні-завдання 01G.2 не входило (ТЗ §2). |
| BL-67 | Відкрито (без змін) | Візуальний браузерний прогін вкладки «Інструменти» (у т.ч. `web.*`) не виконувався; перевірено API/CLI-тестами. |
| BL-78 | Відкрито (без змін, без нових копій) | Тестові копії `C:\RESOURCE-01\…`, `C:\PORTABILITY-01\…`, `D:\ADVANCED-01F-PORT\…` — видалити після приймання власником; 01G.2 нових копій не створював. |

### Міні-завдання ADVANCED-01G.2 (ТЗ §2)

| Кандидат | Рішення |
|---|---|
| BL-79, BL-81 | Прямо виключені ТЗ §2 (не малі виправлення) — не бралися, лишаються відкладеними. |
| BL-83 | Реалізовано в основному завданні (таблиця вище). |
| BL-82 | Інформаційний (реальний пошук/браузер — 01G.3+), не дефект. |
| BL-70, BL-73 | Уже закриті в STABILIZATION-01.1 (тести `Stabilization011Tests`; у BACKLOG — «Закрито перевіркою»), не є відкритими дефектами. |
| BL-25, BL-67, BL-78 | Не є підтвердженими малими дефектами коду (шумність журналу / візуальний прогін / тестові копії). |
| **Підсумок** | **Підтверджених некритичних малих дефектів попередніх завдань, придатних для міні-завдання, не знайдено** — зафіксовано прямо, без вигадування; змін коду за §2 немає. |

## ADVANCED-01G.1 (2026-12-25) — WEB SEARCH & BROWSER FOUNDATION (каркас)

ADVANCED-01G.1 створив каркас веб-модуля: `src\Nomad.Chat\Web\` (`WebContracts`, `WebModule`, `WebUrlGuard`, `WebTransport`, `WebProviders`) і 3 інструменти `web.status`/`web.search`/`web.fetch` (категорія `Web`, рівень A, permission `None`) у Tool Broker; конфіг `web.*` (9 параметрів, валідація, секція в `config\nomad.json`); 14 кодів `WEB_*` із мапінгом у `NOMAD_TOOL_*`; політику URL (лише http/https; localhost/приватні/loopback/link-local/CGNAT/мультикаст/резерв; альтернативні записи IP; перевірка всіх адрес після DNS і на кожному перенаправленні; тайм-аут, ліміт розміру відповіді, ліміт перенаправлень); `GuardedWebFetcher` на межі майбутнього `IWebTransport`; явно позначені mock-провайдери (`IsMock=true`, `[MOCK]`, `.invalid`, `source="mock"`, `mock_provider`, `RealSearchAvailable=false`, `RealTransportImplemented=false`, `TransportStatus="NOT_IMPLEMENTED"`); журналювання подій без тексту запиту й секретів. Реальний вебпошук, реальний HTTP-транспорт, браузер/JS-рушій, авторизація на сайтах і CAPTCHA **не реалізовано** (свідомо). **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs\ADVANCED-01G.1.md`; xUnit **365/365** (252 наявних + 113 випадків `WebTests`: 34 `[Fact]` + 8 `[Theory]`/79 `InlineData`), цільовий 144/144; Release build 0/0; `app\` перепубліковано (356 файлів, 122 891 764 Б); `data\nomad.db` і `config\nomad.local.json` без змін, у `config\nomad.json` додано лише секцію `web`.

| ID | Статус після ADVANCED-01G.1 | Що змінилося / доказ |
|---|---|---|
| BL-80 | **Закрито (міні-завдання 01G.1)** | Крок Task Planner у `WAITING` після зовнішнього approve/reject/cancel через Tool Broker тепер синхронізується: `TaskPlannerService.OnToolExecutionCompleted` + підписка на `broker.ExecutionCompleted` у `NomadApplication`; approve → `COMPLETED`/`APPROVED` + `CompletedAt`/`ActualResult`, reject → `FAILED`/`REJECTED`, cancel → `FAILED`/`CANCELLED`, нотатка `failed`; виправлено `ApplyToolResultToStep` (успіх після підтвердження зберігає `APPROVED`, а не `NOT_REQUIRED`). Тест `WebTests.TaskPlanner_WaitingStep_IsSyncedAfterExternalApproveRejectAndCancel`. |
| BL-79 | Відкрито (відкладено, без змін) | `FsOps.DiskReserveBytes` 16 МБ vs `resources.diskReserveGb` (10 GiB) — не мала зміна, у міні-завдання 01G.1 не входило. |
| BL-81 | Відкрито (відкладено, без змін) | Шаблон «files» (кроки 4–6 без попередньо заповнених параметрів) — окрема функціональність, у міні-завдання 01G.1 не входило. |
| BL-67 | Відкрито (без змін) | Візуальний браузерний прогін вкладки «Інструменти» (у т.ч. нових `web.*`) не виконувався; перевірено API/CLI-тестами. |
| BL-78 | Відкрито (без змін, без нових копій) | Тестові копії `C:\RESOURCE-01\…`, `C:\PORTABILITY-01\…`, `D:\ADVANCED-01F-PORT\…` — видалити після приймання власником; 01G.1 нових копій не створював. |
| BL-72 / BL-68 | Без змін | ADVANCED-01F прийнято до відома; 01G не змінював файлові/архівні інструменти й не додавав виконавців рівня C. |

### Нові пункти ADVANCED-01G.1

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-82 | Інформаційно | Веб-модуль / 01G.2+ | Реальний вебпошук (пошуковий провайдер), реальний HTTP-транспорт за `IWebTransport`, браузер/JS-рушій, авторизація на сайтах, автоматичні дії та обхід CAPTCHA не реалізовано — свідомо за межами 01G.1 (ТЗ §Обмеження). `provider="http"` приймається конфігом, але `web.search` → `WEB_PROVIDER_UNAVAILABLE`, `web.fetch` → `WEB_TRANSPORT_NOT_IMPLEMENTED`. | Реалізовувати окремими підзавданнями 01G.2–01G.7 за окремими ТЗ; не вважати 01G.1 готовим реальним пошуком/браузером. |
| BL-83 | Низький | Веб-модуль / безпека (для 01G.2) | `GuardedWebFetcher` перевіряє адреси після DNS, але реальний транспорт має підключатися до перевіреної IP (pin) або перевіряти фактичну віддалену адресу після з'єднання — інакше можливий DNS-rebinding TOCTOU; `SystemWebDnsResolver` не перевірявся живим DNS (тести лише з локальними fake, ТЗ §7); політика портів (80/443) не обмежувалася; семантика `web.status` при `enabled=false` (успішна діагностика `DISABLED`) і назви для `provider="http"` потребують підтвердження. | Врахувати в контракті `IWebTransport`/резолвера для 01G.2: DNS pinning, тести на rebinding, рішення щодо портів, живі smoke-перевірки окремо від автоматичної регресії. |

## ADVANCED-01E (2026-12-21 11:26)

ADVANCED-01E реалізував фундамент Tool Broker: єдину точку виконання інструментів `ToolBrokerService` (перевірка брокера → наявності → увімкнення → доступності → валідація схеми й `ITool.Validate` → `Precheck` → оцінка RAM → детермінована політика дозволів → підтвердження рівня B → виконання з тайм-аутом, скасуванням, семафором одночасності й окремим write-gate → перевірка результату → аудит → `ToolResult`), реєстр інструментів із 13 категоріями (включно з Audio, Speech, Camera, Vision, Video, Perception, Media, MachineLearning, Device), каталог можливостей (74 визначення, 54 `Planned`; статуси PLANNED/REGISTERED/PROVIDER_INSTALLED/AVAILABLE/ACTIVE/BLOCKED), контракти медіаданих і сприйняття (14 типів даних, 5 режимів виконання, 15 типів подій, ресурсні посилання, пристрої/моделі/детекції), провайдерну архітектуру (`IToolProvider`/`IToolProviderRegistry`, вбудований `nomad.builtin` завжди присутній, атомарна реєстрація, тестовий провайдер), розширений `ToolDescriptor`, 11 вбудованих інструментів (10 рівня A; `filesystem.write_text` — рівень B із підтвердженням), окремі чутливі дозволи (мікрофон, камера, аудіо/відеозапис, фото, розпізнавання/ідентифікація облич, зберігання аудіо/відео, зовнішня передача), захист робочої області `workspace/tools`, SQLite **v8** (`advanced01e-tool-broker`: `tool_requests`, `tool_approvals`, `tool_execution_log`, колонки `task_plan_steps`), 21 код `NOMAD_TOOL_*`, інтеграцію з Orchestrator (маршрут `TOOL_BROKER`, `tool_approval_required`, `confirmation_required`, заявка `WAITING_APPROVAL`), Task Planner (ручний запуск кроку з `ToolId`, кроки не виконуються автоматично), ChatService/CLI (`/tools …`), API (`/api/tools*`, `/api/tool-requests*`), WEB (вкладка «Інструменти» + розділ готовності сприйняття `tlCapBox`), централізоване журналювання без чутливого вмісту, `docs/TOOL_BROKER.md` і 26 нових тестів (`ToolBrokerTests` 18, `PerceptionTests` 8). Реальні двигуни сприйняття, пристрої, потоки/події й виконавці рівня C свідомо не реалізовувалися (BL-64, BL-65, BL-68). Критичних чи блокувальних питань немає. xUnit **180/180** (154 наявних + 26 нових), збірка 0/0, portable `app/` перепубліковано (356 файлів, 122 348 040 байт); виконано API/WEB smoke 33/33 і CLI-smoke `/tools …` на ізольованому корені; реальна БД `data/nomad.db` (v3, 413 696 байт) не змінювалася.

| ID | Статус після ADVANCED-01E | Що змінилося |
|---|---|---|
| BL-45 | **Закрито в ADVANCED-01E (у межах фундаменту)** | Tool Broker реалізовано: єдина точка виконання з політикою (A — автоматично, B — після підтвердження, C — DENY), робочою областю, журналюванням і аудитом; `filesystem.write_text` — перший виконавець рівня B. Виконавці рівня C (shell, мережа, браузер, програми, процеси, GUI, IoT, GPU) і далі відсутні — свідомо (BL-68). |
| BL-25 | Відкрито (поширено) | Очікувані відмови Tool Broker (`NOMAD_TOOL_*`, `ToolErrorCodes`) повертаються контрольовано зі стабільними кодами/HTTP-статусами; журнал (`LogSource="tool-broker"`) пише лише метадані без чутливого вмісту; загальна «шумність» очікуваних відмов у журналі не переглядалася. |
| BL-27 / BL-30 / BL-32 / BL-59 | Відкрито (уточнено) | Візуальний браузерний прогін нової WEB-вкладки «Інструменти» й розділу готовності сприйняття не виконувався (BL-67); живий прогін 01E із реальною LLM не потрібен — Tool Broker детермінований, LLM не використовує. |
| BL-54 / BL-60 | Відкрито (уточнено) | Реальна БД `data/nomad.db` лишається v3; тепер на ній виконаються міграції v4→v8 (включно з v8 `advanced01e-tool-broker`); перевірено на ізольованих БД (BL-66). |
| BL-58 / BL-61 / BL-62 / BL-63 | Відкрито (без змін) | Translation Engine, AI-LOCAL-01, Language Detector у 01E не змінювалися. |

### Нові пункти ADVANCED-01E

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-64 | Середній | Сприйняття / двигуни | Реальні двигуни сприйняття (аудіо, мовлення/STT/TTS, камера, комп'ютерний зір/OCR, відео, ML-інференс) і робота з пристроями не реалізовані: є категорії, каталог можливостей (`PLANNED`), контракти даних/подій/посилань, чутливі дозволи й провайдерна архітектура з тестовим провайдером. OpenCV/TensorFlow/ONNX/FFmpeg/whisper.cpp/Vosk/Piper не підключалися, мікрофон/камера не відкриваються. | Підключати кожен двигун окремим етапом як `IToolProvider` (напр., Audio/Speech, потім Camera/Vision) з власними чутливими дозволами, CPU-лімітами й тестами; без обов'язкових залежностей. |
| BL-65 | Середній | Виконання / режими | Режими `BATCH`, `STREAMING`, `SESSION`, `EVENT_DRIVEN`, потоки (аудіо/відео), черга подій сприйняття й фонові сесії задекларовані контрактами (`ToolExecutionModes`, `ToolStreamDescriptor`, `ToolPerceptionEvent`), але політика 01E дозволяє лише `ONESHOT` і забороняє не-ONESHOT режими; фонового прослуховування/моніторингу немає. | Реалізувати потокові/сесійні/подієві виконавці разом із першими реальними двигунами (BL-64), з явним дозволом користувача, лімітами ресурсів і журналюванням без вмісту. |
| BL-66 | Низький | Міграція / реальна БД | Реальна `data/nomad.db` (v3, 413 696 байт) не відкривалася; міграції v4→v8 перевірені лише на ізольованих коренях (v6→v8 і v7→v8 із резервною копією `nomad-pre-migration-v7-*.db`). | Після наступного запуску NOMAD перевірити `/status` (схема v8), наявність `data/backups/nomad-pre-migration-v*.db`, таблиці `tool_requests`/`tool_approvals`/`tool_execution_log` і збереження наявних даних. |
| BL-67 | Низький | WEB CHAT (Інструменти) | Вкладка «Інструменти» й розділ готовності сприйняття (`tlCapBox`, `renderToolCapabilities`, ключі `tlCap*` uk/ru/en) перевірені HTML/JS, паритетом i18n, відсутністю `innerHTML`/CDN і API-сценаріями в тестах, але без візуального браузерного прогону. | Пройти вкладку в реальному браузері: статус, перелік, виконання `system.info`, заявка `filesystem.write_text` → підтвердження/відхилення, історія, провайдери, каталог можливостей; за потреби дрібні правки CSS. |
| BL-68 | Середній | Наступні інструменти / Task Planner | Не реалізовано: `filesystem.delete`, пошук/редагування/копіювання/переміщення файлів, архіви (`archive.read`/`archive.extract`/`archive.create`, `ArchiveGuard`), виконавці рівня C (shell, мережа, браузер, завантаження, програми, процеси, GUI, IoT, GPU — свідомо DENY); кроки Task Planner не виконуються автоматично — крок із `ToolId` виконується лише вручну через Tool Broker (автоматичного планування→виконання немає). | Наступний етап ADVANCED-01F: FILESYSTEM & ARCHIVES (пошук, редагування, копіювання/переміщення, видалення з окремим підтвердженням, архіви із захистом від zip-slip); за потреби — окремі етапи для виконавців рівня C і автоматизації кроків плану. |

## ADVANCED-01D (2026-12-21 00:30)

ADVANCED-01D реалізував NOMAD TRANSLATION ENGINE: детермінований Language Detector (uk/ru/en/und, рівні LOW/MEDIUM/HIGH, `ambiguous`/`mixed`/`code_like`, без LLM), Translation Router (валідація, auto-визначення мови, вибір рушія, захист фрагментів маркерами `[[NOMAD_PH_n]]`, словник, поділ великих текстів, тайм-аут, скасування, ліміт одночасних запитів, перевірка результату з однією повторною спробою), контракт `ITranslationEngine`, адаптер `LocalLlmTranslationEngine` через наявний AI-LOCAL-01 (`ILlmProvider`), `TranslationResultVerifier` (маркери + мова виводу → `WRONG_OUTPUT_LANGUAGE`/`PROTECTED_FRAGMENT_LOST`), переклад документів TXT/Markdown (оригінал не змінюється), мовні вподобання (explicit → чат → підтверджена пам'ять MEMORY-01 → конфіг → `uk`), інтеграцію з Orchestrator і ChatService, спільний `TranslationService` для WEB (вкладка «Переклад»), CLI (`/translate ...`) і API (`/api/translation/*`, legacy `/api/translate`), 14 кодів `NOMAD_TRANSLATION_*`, portable `app/` і 15 нових тестів (`TranslationTests` — 75 разом). Хмарний переклад вимкнено, GPU не потрібен, зовнішніх запитів немає; спеціалізовані рушії, PDF/DOCX і візуальний браузерний прогін WEB — поза етапом (BL-59, BL-61). Критичних чи блокувальних питань немає. xUnit **154/154** (139 наявних + 15 нових), збірка 0/0, portable `app/` перепубліковано (356 файлів, 121 957 028 байт); виконано API/WEB-smoke без LLM, CLI-smoke і живий прогін із реальною Qwen3.5 0.8B (CPU-only); реальна БД `data/nomad.db` (v3, 413 696 байт) не змінювалася.

| ID | Статус після ADVANCED-01D | Що змінилося |
|---|---|---|
| BL-17 | **Закрито в ADVANCED-01D** | Перекладач реалізовано (наявний `ITranslator` → `TranslationService` → `TranslationRouter` → `LocalLlmTranslationEngine` через AI-LOCAL-01); Orchestrator делегує намір перекладу реальному сервісу й повертає `translation_engine_unavailable`/`translation_ambiguous_language`/`translation_same_language`/`translation_error` лише як контрольовані відмови. |
| BL-25 | Відкрито (поширено) | Очікувані відмови Translation Engine (`NOMAD_TRANSLATION_*`, статуси `TranslationOutcomeStatuses`) повертаються з чіткими кодами/HTTP-статусами; журнал (`LogSource="translation"`) пише лише метадані без тексту й секретів; загальна «шумність» очікуваних відмов у журналі не переглядалася. |
| BL-27 / BL-30 / BL-32 | Відкрито (уточнено) | Живий прогін 01D із реальною LLM (Qwen3.5 0.8B Q4_K_M, llama.cpp b13368, CPU-only) виконано: en↔uk/ru, uk/ru→en, документи, ін'єкція в тексті — успішно; uk↔ru нестабільні (BL-58). Візуальний браузерний прогін WEB-вкладки «Переклад» не виконувався (BL-59). |
| BL-45 | Відкрито (без змін) | Tool Broker і виконавці дій B/C не реалізовувалися; переклад — рівень A, інструкції всередині тексту не виконуються (перевірено тестом і живим прогоном). |
| BL-51 | Відкрито (без змін) | Живий прогін генерації планів Task Planner із реальною LLM не виконувався. |
| BL-54 | Відкрито (без змін) | Реальна БД лишається v3 (див. BL-60). |
| BL-55 / BL-56 / BL-57 | Відкрито (без змін) | Memory Suggestions у 01D не змінювалися. |

### Нові пункти ADVANCED-01D

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-58 | Середній | Якість перекладу / LLM | На хості 8 ГБ (резерв RAM 20 %) проходять лише моделі ≤ ~0.8B. Qwen3.5 0.8B дає прийнятний результат для en↔uk/ru, uk/ru→en і структурованих документів, але нестабільна для uk↔ru: інколи відповідає англійською або змішує uk/ru (DEV-148). Модуль виявляє це перевіркою мови/маркерів і після однієї повторної спроби повертає `WRONG_OUTPUT_LANGUAGE`/`PROTECTED_FRAGMENT_LOST` (текст не змінюється); інколи лишаються поодинокі слова не цільовою мовою (ru→uk «Пожалуйста»), які детектор не вважає достатніми для відмови. Модель 2B на цьому хості не завантажується (`NOMAD_AI_INSUFFICIENT_RAM`, DEV-152). | Перевірити на хості з більшою RAM (≥16 ГБ) модель 2B+ або підключити спеціалізований рушій (MarianMT/NLLB) як `additionalEngines`; за потреби — сильніший контроль мови для uk↔ru. |
| BL-59 | Низький | WEB CHAT (Переклад) | Вкладка «Переклад» (поля, вибір мов, swap, detect, copy, переклад документа, індикатор рушія, i18n uk/ru/en) перевірена `node --check`, паритетом i18n, відсутністю `innerHTML`/CDN, наявністю елементів/обробників і API-сценаріями в тестах, але без візуального браузерного прогону. | Пройти вкладку в реальному браузері: переклад тексту, auto-detect, swap, документ, відмова без рушія, довгі тексти; за потреби дрібні правки CSS. |
| BL-60 | Низький | Міграція / реальна БД | Реальна `data/nomad.db` не відкривалася й лишається v3 (413 696 байт); міграції до v7 перевірені лише на ізольованих коренях (без змін до 01C, BL-54). | Після наступного запуску NOMAD перевірити `/status` (схема v7), наявність `data/backups/nomad-pre-migration-v*.db` і збереження наявних даних. |
| BL-61 | Низький | Translation Engine / рушії та формати | Спеціалізовані рушії (MarianMT/NLLB/M2M100) не підключалися — лише архітектурна можливість (`ITranslationEngine`, `additionalEngines`); переклад PDF/DOCX/RTF поза етапом (чесна відмова `NOMAD_TRANSLATION_UNSUPPORTED_FORMAT`); хмарний переклад вимкнено (`allowCloud=false`, спроба `true` → помилка конфігурації). | Підключати спеціалізовані рушії як окремі реалізації `ITranslationEngine` за потреби; розширювати формати документів у наступних етапах. |
| BL-62 | Середній | AI-LOCAL-01 (спостереження, не 01D) | Під час живого прогону: після `/api/ai/stop` наступний `/api/ai/start` у тому самому процесі інколи завершується `NOMAD_AI_MODEL_LOAD_FAILED` (runtime llama.cpp завершився з кодом 5) до перезапуску NOMAD; відтворюється й без змін 01D (DEV-151). | Дослідити життєвий цикл runtime у AI-LOCAL-01 (Job Object `KillOnJobClose`, звільнення процесу/порту після stop) і додати перевірку stop→start. |
| BL-63 | Низький | Language Detector | Детектор евристичний (характерні літери, словникові маркери, частотність): дуже короткі, екзотичні, змішані або суто технічні тексти можуть давати `und`/`LOW`/неоднозначність (для `auto` — чесна відмова `AMBIGUOUS_LANGUAGE`); на коротких фразах uk↔ru перевірка мови виводу спирається на HIGH-впевненість, тому частина помилок моделі не відсіюється. | Розширювати словники/маркери за реальними прикладами; не послаблювати детермінованість і не додавати прихованих моделей. |

## ADVANCED-01C (2026-12-20 11:20)

ADVANCED-01C реалізував Memory Suggestions: детермінований детектор фактів uk/ru/en (12 категорій, рівні впевненості, фільтри шуму, захист конфіденційних даних), DRAFT-пропозиції з обов'язковим підтвердженням користувачем (без автосхвалення), редагування/відхилення/дозвіл, відмови за фактом і категорією, захист від дублікатів (exact/normalized/paraphrase, опційно семантика), виявлення суперечностей без автоматичного перезапису (`keep_old`/`replace`/`keep_both`), інтеграцію з MEMORY-01 (підтверджені пропозиції → `APPROVED`+`CONFIRMED`), Orchestrator (`SuggestMemoryAsync`, статус), Unified Context (DRAFT не потрапляють у контекст), спільний `MemorySuggestionService` для WEB (блок у «Пам'яті»), CLI (`/memory suggestions|suggestion|conflicts|allow|refuse-category|allow-category` і розширені `edit|approve|reject`) та API (`/api/memory/suggestions...`, `/api/memory/conflicts`), SQLite v7 (`advanced01c-memory-suggestions`, `memory_suggestions`, `memory_category_refusals`), 7 кодів `NOMAD_MEMORY_SUGGESTION_*`, portable `app/` і 16 нових тестів (`MemorySuggestionsTests`). Робота без LLM, embedding, GPU й мережі; автономне формування пам'яті, автосхвалення, граф знань, Tool Broker і дії B/C — поза 01C (§27 ТЗ). Критичних чи блокувальних питань немає. xUnit **79/79** (63 наявних + 16 нових), збірка 0/0, portable `app/` перепубліковано (356 файлів, 121 729 444 байт) і перевірено CLI-smoke на ізольованому корені; реальна БД `data/nomad.db` (v3) не змінювалася.

| ID | Статус після ADVANCED-01C | Що змінилося |
|---|---|---|
| BL-24 | **Закрито в ADVANCED-01C** | Автовитяг фактів із діалогу реалізовано як DRAFT-пропозиції пам'яті (`MemoryFactDetector` → `MemorySuggestionService`), без автосхвалення: підтвердження створює запис MEMORY-01 `APPROVED`+`CONFIRMED` лише за явним рішенням користувача; DRAFT/REJECTED не потрапляють у контекст LLM. |
| BL-29 | **Закрито в ADVANCED-01C (замінено механізмом Memory Suggestions)** | Автоматичні чернетки з діалогу створюються не як `memory_drafts`/UNVERIFIED, а як окремі `memory_suggestions` зі статусом DRAFT; підтвердження користувачем перетворює їх на підтверджену пам'ять. |
| BL-43 | **Закрито в ADVANCED-01C** | Автоматичне виявлення фактів у діалозі підключено до `IMemorySuggestionSink`: `MemorySuggestionService` (реальна реалізація) + `Orchestrator.SuggestMemoryAsync` + хук у `ChatService.SendAsync`; лише DRAFT, обов'язкове підтвердження, приватність, відмови, дублікати, конфлікти. |
| BL-25 | Відкрито (без змін) | Очікувані відмови Memory Suggestions (`NOMAD_MEMORY_SUGGESTION_*`, `NOMAD_MEMORY_SECRET_REJECTED`, `NOMAD_MEMORY_REFUSED`) повертаються з чіткими кодами/HTTP-статусами; журналювання сервісу пише метадані без приватного тексту, але загальна «шумність» очікуваних відмов у журналі не переглядалася. |
| BL-27 / BL-30 / BL-32 | Відкрито (поширено) | Візуальний браузерний прогін WEB (у т.ч. нового блоку пропозицій у «Пам'яті» — BL-55) не виконувався; живий прогін 01C із реальною LLM/embedding-моделлю не виконувався (BL-57). |
| BL-45 | Відкрито (без змін) | Tool Broker і виконавці дій B/C не реалізовувалися (поза 01C §27); Memory Suggestions не виконує жодних дій, крім створення/зміни пропозицій і запису пам'яті після явного підтвердження. |

### Нові пункти ADVANCED-01C

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-54 | Низький | Міграція / реальна БД | Реальна `data/nomad.db` не відкривалася й лишається v3 (413 696 байт); міграція v6→v7 із бекапом перевірена на ізольованих коренях. На робочій БД послідовні міграції v4→v7 виконаються під час наступного запуску NOMAD (з автоматичним резервним копіюванням). | Після наступного запуску NOMAD перевірити `/status` (схема v7), наявність `data/backups/nomad-pre-migration-v*.db` і збереження наявних даних; за потреби — окремий smoke на копії робочої БД. |
| BL-55 | Низький | WEB CHAT (Пам'ять → Пропозиції) | Блок пропозицій (`memSugSection`: зведення, фільтр, картки, дублікат/конфлікт, підтвердження з `keep_old`/`replace`/`keep_both`, редагування, відхилення, дозвіл, відмова категорій) перевірено `node --check`, паритетом i18n uk/ru/en, відсутністю `innerHTML`/CDN, наявністю елементів/обробників у HTML і API-сценаріями в тестах, але без візуального браузерного прогону. | Пройти блок у реальному браузері: створення пропозиції з чату, фільтри, редагування, підтвердження (у т.ч. конфліктні дії), відхилення/дозвіл, відмова/дозвіл категорії; за потреби дрібні правки CSS. |
| BL-56 | Середній | Детектор і суперечності | Детектор фактів евристичний (регулярні вирази/шаблони uk/ru/en, 12 категорій → 4 категорії MEMORY-01); екзотичні, змішані або складні формулювання можуть не розпізнаватися чи класифікуватися неточно. Виявлення суперечностей обмежене мовними вподобаннями, числовими характеристиками, версіями/вимогами проєкту, іншим пристроєм і постійними обмеженнями (CPU-only ↔ GPU, офлайн ↔ мережа); довільні логічні суперечності не виявляються. `useLocalLlm` — резерв і не використовується. | Розширювати набір шаблонів/негативних тестів за реальними формулюваннями; за потреби підключити LLM лише як порадника кандидатів без автосхвалення; не послаблювати детермінований шлях і приватність. |
| BL-57 | Низький | Перевірки / опційні гілки | Живий прогін 01C із реальною LLM-моделлю та embedding-моделлю не виконувався: детектор детермінований і LLM не потребує; опційну семантичну перевірку дублікатів (`useEmbeddings=true`) перевірено лише в стані «модель недоступна» (безпечний відкат `embedding_unavailable`); `useLocalLlm` не використовується. | За наявності моделей прогнати `useEmbeddings=true` на ізольованому корені: семантичний дублікат (поріг 0.82) і відкат без моделі; оцінити хибні спрацьовування на реальних фразах. |

## ADVANCED-01B (2026-12-19 19:18; закриття 2026-12-20 00:55)

ADVANCED-01B реалізував робочий Task Planner: плани, кроки, залежності (з перевіркою циклів/відсутніх кроків), статуси, прогрес (SKIPPED/CANCELLED поза знаменником, 100 % лише коли всі обов'язкові COMPLETED), блокери (`dependency_not_completed`, `capability_missing`), ручне керування планами й кроками, генерацію планів локальною LLM через наявний `ILlmProvider` (валідація, одне виправлення формату, `INVALID_LLM_OUTPUT`) і детермінований fallback без LLM (шаблони/розбір послідовності), перепланування з явним підтвердженням (`apply` без `confirm=true` → 403) і збереженням результатів виконаних кроків, інтеграцію з Orchestrator (uk/ru/en, продовження, зміни, підтвердження) і Unified Context (`TASK_STEP_RESULTS`), спільний `TaskPlannerService` для WEB (вкладка «Плани»), CLI (`/plan ...`) і API (`/api/plans...`, `/api/plan-proposals...`), SQLite v6 (`advanced01b-task-planner`), 13 кодів `NOMAD_PLAN_*`, системну інформацію (`task-planner`), portable `app/` і 8 нових тестів (`TaskPlannerTests`). Жоден крок не виконується автоматично; автономне виконання, Tool Broker і дії B/C — поза 01B (§20 ТЗ). Критичних чи блокувальних питань немає. xUnit **63/63**, збірка 0/0, portable `app/` перепубліковано (355 файлів, 120 161 820 байт) і перевірено CLI-smoke.

| ID | Статус після ADVANCED-01B | Що змінилося |
|---|---|---|
| BL-44 | **Закрито в ADVANCED-01B** | Task Planner реалізовано (не заглушка): `TaskPlannerService` + `TaskPlannerContracts`, міграція v6 (`task_plans`, `task_plan_steps`, `task_plan_proposals`), Orchestrator створює плани з запитів uk/ru/en (`READY`, `Source=orchestrator`), кроки не виконуються; WEB/CLI/API працюють через один сервіс. |
| BL-45 | Відкрито (без змін) | Tool Broker і виконавці дій B/C не реалізовувалися (поза 01B §20); кроки з відсутніми інструментами блокуються `capability_missing`, ризиковані дії в чаті — `separate_permission_required`/`confirmation_required` без виконання. |
| BL-46 | Відкрито (уточнено) | Додано планові евристики uk/ru/en (`PlanRequestRegex` з опційним англійським артиклем, `PlanContinueRegex`, `PlanChangeRegex`, `ApplyPlanProposalRegex`); класифікація й надалі детермінована, екзотичні формулювання можуть не розпізнаватися. |
| BL-47 | Закрито частково | `TASK_STEP_RESULTS` тепер наповнюється: `GetStepResults(conversationId, 8, 500)` додає результати виконаних кроків плану розмови в Unified Context лише для планових запитів. Семантичний відбір історії без змін. |
| BL-27 / BL-30 / BL-32 | Відкрито (без змін) | Візуальний браузерний прогін WEB не виконувався (у т.ч. нової вкладки «Плани» — BL-52); живий прогін із реальною LLM для Task Planner не виконувався (BL-51). |

### Нові пункти ADVANCED-01B

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-51 | Середній | Перевірки / LLM | Генерація планів локальною LLM перевірена fake `ILlmProvider` (валідний JSON, некоректний вивід із одним виправленням, цикл у виводі) і шаблонним fallback; живий прогін із реальною моделлю (`llama-server`/GGUF) не виконувався, якість JSON-планів моделі 0.8B не оцінена. | Прогнати живий сценарій на ізольованому корені з реальною моделлю; за потреби підсилити підказку/схему JSON або використати більшу модель на потужнішому хості. |
| BL-52 | Низький | WEB CHAT (Плани) | Нова вкладка «Плани» перевірена `node --check`, паритетом i18n uk/ru/en, відсутністю `innerHTML`/CDN, наявністю елементів/обробників у HTML і API-сценаріями в тестах, але без візуального браузерного прогону. | Пройти вкладку в реальному браузері: створення плану, фільтр, деталі, дії кроків, пропозиції та підтвердження; за потреби дрібні правки CSS. |
| BL-53 | Низький | Task Planner | Автономне виконання кроків, Tool Broker і виконавці дій B/C не реалізовані (свідомо, §20 ТЗ); пропозиції змін без LLM обмежені шаблонами (`add_step`/`skip_step`/`update_step`/`note_step`/`alternative_step`), «перероби план» цілком потребує LLM (чесна відмова `NOMAD_PLAN_INVALID`). | Наступні підетапи (ADVANCED-01C+): Tool Broker і виконавці з пісочницею, журналюванням, підтвердженням для B і окремим дозволом для C; розширення шаблонів пропозицій за потреби. |

## ADVANCED-01A (2026-12-19 03:50; дозакриття 18:46)

ADVANCED-01A реалізував NOMAD Assistant Orchestrator (BALANCED ASSISTANT): аналіз 11 категорій запитів, маршрутизацію між наявними сервісами, Unified Context (поточне повідомлення, історія ≤2048 умовних токенів, лише дозволена пам'ять `APPROVED` без `UNVERIFIED`/`Protected` із `CONFIRMED` попереду, БЗ, семантичні кандидати за налаштованого Embedding Engine, стан NOMAD), рівні A/B/C без виконання небезпечних дій, інтерфейси/заглушки Task Planner, Memory Suggestions і Tool Broker, статус `GET /api/orchestrator/status` і спільну логіку WEB/CLI/API через `ChatService`. Критичних чи блокувальних питань немає; повноцінні Task Planner, автоматичні Memory Suggestions, Translation Engine, Tool Broker і виконавці дій B/C свідомо не реалізовувалися (лише інтерфейси/правила/заглушки).

**Дозакриття 18:46 (без розширення обсягу 01A):** виконано живий прогін portable `app/` із реальними Qwen3.5 0.8B і EmbeddingGemma 2 (усі сценарії Orchestrator підтверджено, семантика пам'яті → `SEMANTIC_SEARCH`), додано команду `/orchestrator [status|help]` і WEB-панель Orchestrator + бейджі/попередження в повідомленнях, перепубліковано `app/` (355 файлів, 119 881 152 байт), закрито прогалину uk/ru шаблонів `PromptGuard` (DEV-142). xUnit **55/55**, збірка 0/0.

| ID | Статус після ADVANCED-01A (дозакриття 18:46) | Що змінилося |
|---|---|---|
| BL-17 | Відкрито (без змін) | Перекладач і надалі `NOT CONFIGURED`; Orchestrator використовує наявний `ITranslator` і чесно повертає `translation_not_configured`, не створюючи дублюючого перекладача. |
| BL-24 | Відкрито (частково підготовлено) | Автовитяг чернеток/спогадів із діалогу не додано; є інтерфейс `IMemorySuggestionSink` і ручний `SuggestMemoryAsync` (нормалізує пропозицію до `SUGGESTED`/`UNVERIFIED`, `RequiresUserConfirmation=true`, пам'ять не створює); автогенерація пропозицій із діалогу не підключена. |
| BL-25 | Відкрито (уточнено) | Політичні відмови (ін'єкції, рівні B/C) і деградація компонентів повертаються як звичайні `200`/`base` із `warning` (не 5xx); 401 авторизація обробляється без `[ERROR]`. Нові очікувані відмови не створюють шуму в журналі (підтверджено живим прогоном). |
| BL-27 | Закрито частково (живий прогін виконано) | Живий прогін Orchestrator із реальними Qwen3.5 0.8B (llama.cpp b11081-vulkan, `BASIC`) і EmbeddingGemma 2 (b13368-cpu-x64) на ізольованому корені виконано: статус, індексація, чат uk/ru/en, рівні B/C без виконання, Task Planner/переклад, історія, семантичний спогад → `SEMANTIC_SEARCH`; smoke portable `app/` без LLM. Залишок: візуальний браузерний прогін WEB; скрипт прогону тимчасовий (опис — `docs/TEST_RESULTS.md` §7). |
| BL-30 / BL-32 | Відкрито (уточнено) | `web/index.html` оновлено (панель Orchestrator у «Системі», бейджі/попередження в повідомленнях, 261/261/261 ключів i18n, JS-синтаксис перевірено Node.js, без `innerHTML`); візуальний браузерний прогін досі не виконувався. |

### Нові пункти ADVANCED-01A

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-43 | Середній | Memory Suggestions | Автоматичне виявлення потенційно важливих фактів у діалозі та передавання їх до `IMemorySuggestionSink` не реалізовано; є лише інтерфейс, заглушка й ручний `SuggestMemoryAsync`. | Окреме завдання: евристики/LLM-кандидати → `SUGGESTED`/`UNVERIFIED` із обов'язковим підтвердженням користувача (правила MEMORY-01); автозапис у пам'ять заборонено. |
| BL-44 | Середній | Task Planner | `ITaskPlanner` + `NotImplementedTaskPlanner` (`NOT IMPLEMENTED`); Orchestrator передає `TaskPlanningRequest` (до 300 символів `SafeData`, мова, маршрути) і показує план як текст, кроки не виконуються. | Окреме завдання ADVANCED-01B: планувальник кроків із перевіркою дозволів перед кожним кроком; за замовчуванням — лише план. |
| BL-45 | Середній | Tool Broker / дії B/C | `ToolBrokerPolicy` і `NotImplementedToolBroker` лише перевіряють дозволи (`AUTHORIZED_NOT_EXECUTED`/`NOT_IMPLEMENTED_IN_ADVANCED_01A`); жодних виконавців файлів, команд, програм, мережі, пристроїв/IoT немає. | Окреме завдання: єдина точка виконання з пісочницею, журналюванням, явним підтвердженням користувача для B і окремим дозволом для C; без необмеженого доступу LLM до CMD/PowerShell/ФС. |
| BL-46 | Низький | Класифікація запитів | `Analyze` — детерміновані евристики (регулярні вирази/ключові слова uk/ru/en); `Confidence` евристична й не калібрована. Складні перефразування, змішані мови чи нечіткі запити можуть класифікуватися неточно; uk/ru формулювання ін'єкцій тепер розпізнаються `PromptGuard` (BL-50), але інші перефразування можливі. | Розширити набір прикладів/тестів, за потреби калібрувати `Confidence`; можливий хелпер LLM лише як порадник класифікації без впливу на політику/дозволи. |
| BL-47 | Низький | Семантика й історія | Семантична гілка Orchestrator працює лише за `ProviderConfigured`; живий прогін підтвердив кандидатів пам'яті й `SEMANTIC_SEARCH`; для БЗ кандидати дедуплікуються проти `KNOWLEDGE`. Відбір історії — наявний `ContextBuilder` у межах 2048 токенів, без семантичного ранжування; `TASK_STEP_RESULTS` зарезервовано. | За потреби — семантичний відбір/стиснення історії та наповнення `TASK_STEP_RESULTS` після появи Task Planner; калібрування гібридного пошуку БЗ (BL-38). |
| BL-48 | Низький | WEB/CLI відображення | Закрито частково в дозакритті: команда `/orchestrator`, WEB-панель Orchestrator, бейджі/попередження в повідомленнях, `app/` перепубліковано. | Залишився лише візуальний браузерний прогін (BL-30/BL-32). |
| BL-49 | Інформаційно | Якість і швидкість LLM | На хості 7,8 ГБ (CPU-only, `LOW_RESOURCE`) Qwen3.5 0.8B у живому прогоні Orchestrator відповідала 19–76 с; відповіді схильні до повторів, вигаданих відмов і вигаданого «System Prompt»-списку (без витоку реального промпту). Це обмеження моделі 0.8B, не Orchestrator. | Очікувано для слабкого хоста; за потреби використовувати більшу модель на потужнішому хості або скоротити `contextSize`/історію; не блокує 01A. |
| BL-50 | Низький | Безпека / `PromptGuard` | Шаблони ін'єкцій у `PromptGuard` тепер включають 4 uk/ru конструкції (скасування інструкцій, викрадення системного промпту/інструкцій, зміна ролі, імітація системного повідомлення) поруч з англомовними; вони евристичні й навмисно вузькі, тож інші перефразування/мови можуть пройти без сигналу. | За потреби розширити набір шаблонів/мов і додати негативні тести на звичайні запитання; не послаблювати наявні шаблони. |

## EMBEDDING-01 (2026-12-19 00:50)

EMBEDDING-01 реалізував незалежний NOMAD EMBEDDING ENGINE: EmbeddingGemma 2 (GGUF, 768 вимірів, L2, mean pooling) через llama.cpp CPU-only, векторний індекс у наявній SQLite (таблиці `embedding_vectors`/`embedding_sources`/`embedding_meta`, покоління `gen_*`, схема v5), індексацію KB і дозволеної пам'яті (`APPROVED`+`CONFIRMED`/`INFERRED`), семантичний і гібридний пошук (RRF із FTS5, режими AUTO/FTS_ONLY/SEMANTIC_ONLY/HYBRID, безпечний відкат на FTS5), спільний сервіс для WEB/CLI/API, контроль сумісності з безпечною перебудовою. Критичних чи блокувальних питань немає; мультимодальні embeddings, OCR, RAG-ланцюжки й зовнішня векторна інфраструктура свідомо не реалізовувалися.

| ID | Статус після EMBEDDING-01 | Що змінилося |
|---|---|---|
| BL-20 | Закрито частково | Пошук БЗ і пам'яті тепер має семантичний канал (EmbeddingGemma 2) і гібридний RRF разом із FTS5; FTS5 без стемінгу збережено як окремий канал і режим `FTS_ONLY`. |
| BL-35 | Закрито | Семантичний (векторний) пошук і embeddings реалізовано локально на CPU; векторне сховище — наявна SQLite (без нових залежностей і зовнішніх сервісів). |
| BL-27 | Відкрито (уточнено) | Живий прогін EMBEDDING-01 виконано на ізольованому тимчасовому корені з копією реальної БД; скрипт перевірок не зберігався в дереві (лише опис у `docs/TEST_RESULTS.md`). |
| BL-30 / BL-32 | Відкрито (поширено) | Нова вкладка WEB «Embedding Engine» перевірена синтаксисом JS, i18n, серверною віддачею HTML і API-сценаріями, але без візуального браузерного прогону. |
| BL-25 | Відкрито (поширено) | Очікувані відмови `NOMAD_EMBEDDING_*` (409/400/404, RAM-резерв) пишуться в журнал як `[ERROR]`/`[WARN]` із `recoverable=true` — очікувано. |

### Нові пункти EMBEDDING-01

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-37 | Середній | Продуктивність пошуку | Векторний пошук — точний косинусний перебір у C# по вибраному поколінню (без ANN-індексу й без кешу матриці векторів між запитами). Для контрольованого корпусу (одиниці-сотні джерел) швидко; на тисячах фрагментів можливе зростання часу пошуку. | За потреби додати кеш векторів покоління в пам'яті й/або ANN (HNSW/IVF) без зовнішніх сервісів; оцінити на корпусі 5–10 тис. фрагментів. |
| BL-38 | Низький | Калібрування RRF | Початкові параметри `rrfK=60`, `ftsWeight=1.0`, `semanticWeight=1.0`, `minSemanticSimilarity=0.55` перевірено на малому контрольованому наборі запитів (uk/ru/en); ширше калібрування не виконувалося. | Зібрати 30–50 реальних запитів і підібрати ваги/поріг; параметри вже винесено в `embedding.*`. |
| BL-39 | Низький | Фрагментація KB | Векторний індекс KB використовує наявні `kb_chunks` (без власного перенарізання під embedding-модель); для пам'яті — вікно 1200/150 символів. Дуже довгі фрагменти KB можуть розмивати вектор. | За потреби додати окремий embedding-chunking для KB (напр., 800–1200 символів із перекриттям) зі збереженням зв'язку з `kb_chunks`; вимагатиме перебудови індексу. |
| BL-40 | Низький | Portable-пакет | Модель EmbeddingGemma 2 (167,5 МБ) і llama.cpp CPU-only (b13368) не входять у `app/`; у `config/nomad.json` лише порожні шляхи. Без них — `NOT CONFIGURED`, FTS5 і чат працюють. | Окреме рішення власника: сформувати додатковий portable-пакет із рушієм/моделлю або інструкцію з підключення (`embedding.modelPath`, `embedding.runtimePath`). |
| BL-41 | Низький | Ресурси на слабких хостах | На хості 7,8 ГБ при зайнятій RAM (вільно <20 % резерву + ~321 МБ для моделі) запуск моделі/індексація безпечно зупиняються з `NOMAD_EMBEDDING_INSUFFICIENT_RAM`; семантика тимчасово недоступна, FTS5 працює. Під час індексації модель утримується в пам'яті (без idle-вивантаження). | За потреби додати idle-вивантаження моделі після N хвилин простою й зменшення `embedding.contextSize`/`batchSize` у `LOW_RESOURCE`; зараз поведінка відповідає §9. |
| BL-42 | Низький | Тести й перевірки | Живий прогін EMBEDDING-01 (індексація, пошук, зупинка, перебудова, несумісність, відсутність моделі) виконувався тимчасовими скриптами в `%TEMP%` і після перевірок видалений; у дереві — xUnit `EmbeddingTests` (7) і опис у `docs/TEST_RESULTS.md`. Візуальний браузерний прогін вкладки «Embedding Engine» не виконувався. | За бажанням зберегти компактний smoke-скрипт і пройти вкладку в браузері; не блокує приймання. |

## STANDARD-01 (2026-12-18 23:10)

STANDARD-01 реалізував документи TXT/MD/PDF/DOCX/RTF (одинично й пакетно), розширення наявної бази знань (фільтри, пошук за назвою/вмістом, перегляд, оновлення з переіндексацією), довірений Memory Context без `UNVERIFIED` і стани LLM `LOADING`/`WORKING`. Критичних чи блокувальних питань немає; EPUB/FB2/архіви/OCR і автовитяг пам'яті свідомо не реалізовувалися.

| ID | Статус після STANDARD-01 | Що змінилося |
|---|---|---|
| BL-17 | Відкрито (без змін) | Перекладач і надалі `NOT CONFIGURED`. |
| BL-20 | Відкрито (уточнено) | Пошук БЗ і пам'яті — FTS5 без стемінгу; додано фільтри `origin`/`type` і пошук за назвою (C#-порівняння для кирилиці); embeddings/векторної бази немає (BL-35). |
| BL-23 | Відкрито (уточнено) | CLI `/import` тепер приймає кілька шляхів, але, як і раніше, лише файли всередині кореня NOMAD (`PathGuard`); зовнішні файли — через WEB. |
| BL-24 / BL-29 | Відкрито (без змін) | Автовитяг чернеток пам'яті з діалогу не додавався (свідомо, щоб не порушити правила MEMORY-01: лише `DRAFT` + підтвердження користувачем). `BuildContext` тепер додатково виключає `UNVERIFIED`. |
| BL-25 | Відкрито (поширено) | Нові очікувані відмови (`NOMAD_KB_INVALID_DOCUMENT`, `NOMAD_KB_SCANNED_PDF`, `NOMAD_KB_UNSUPPORTED_FORMAT`, `NOMAD_KB_DOCUMENT_TOO_LARGE`, `NOMAD_VALIDATION_FAILED`) пишуться в журнал як `[ERROR]` із `recoverable=true` — очікувано, але «шумно». |
| BL-27 | Відкрито | Живий smoke-прогін STANDARD-01 із реальною БД/LLM не виконувався; перевірки — xUnit 37/37, portable `--help`, Node.js-перевірка JS/i18n. |
| BL-30 / BL-32 | Відкрито (поширено) | Оновлений WEB (фільтри, пакетний імпорт, документи, блок пам'яті, стани AI) перевірено синтаксисом JS, i18n і API-сценаріями, але без візуального браузерного прогону. |

## AI-LOCAL-01 (2026-12-18 13:50)

AI-LOCAL-01 реалізував локальний LLM-провайдер (`llama.cpp`, GGUF, CPU-only, офлайн), каталог моделей і режими AUTO/BASIC/MANUAL, інтеграцію з CHAT (Memory Context, історія, база знань), WEB/CLI/API. Критичних чи блокувальних питань немає; хмарні провайдери, автозавантаження моделей, агенти, голос, зображення й embeddings свідомо не реалізовувалися (§14 специфікації).

| ID | Статус після AI-LOCAL-01 | Що змінилося |
|---|---|---|
| BL-17 | Відкрито (без змін) | Перекладач і надалі `NOT CONFIGURED`; AI-LOCAL-01 не змінював переклад. |
| BL-19 | Відкрито (без змін) | `maxHistoryTokens=2048` збережено; оцінка токенів і далі умовна `(chars+3)/4+4` (у т.ч. для промпту LLM); токенайзера моделі не додано. |
| BL-20 | Відкрито (без змін) | Пошук KB — FTS5 без стемінгу; embeddings/векторної бази немає (поза AI-LOCAL-01). |
| BL-21 | Відкрито (без змін) | Автовідкриття браузера візуально не перевірялося; живий прогін AI-LOCAL-01 виконувався з `NOMAD_NO_BROWSER=1` і без візуального браузера. |
| BL-24 | Відкрито (без змін) | Автовитяг фактів із діалогу не додано; локальна модель не створює, не затверджує й не змінює пам'ять (лише отримує Memory Context). |
| BL-25 | Відкрито (поширено) | Негативні AI-сценарії (`NOMAD_AI_INVALID_MODE`, `NOMAD_AI_MODEL_INCOMPATIBLE`, `NOMAD_AI_MODEL_NOT_FOUND`) пишуть `[ERROR]` із `severity=Low/Medium`, `recoverable=true` — очікувано, але «шумно». |
| BL-27 | Відкрито (уточнено) | Живий dev-прогін AI-LOCAL-01 виконувався тимчасовими PowerShell-скриптами й `curl.exe` у `%TEMP%\opencode` (Python на хості відсутній — заглушка WindowsApps; `sqlite3` немає; прибирання БД — тимчасовим C#-інструментом). Стабільного smoke-скрипта в дереві немає. |

## MEMORY-01 FINAL SMALL FIX (2026-12-18 12:30)

- Категорія `SYSTEM` зарезервована для системної ідентичності NOMAD: створення звичайного запису з `SYSTEM` через API/WEB/CLI → `400 NOMAD_MEMORY_INVALID_CATEGORY`; перетворення звичайного запису на `SYSTEM` через редагування → `400`; `SYSTEM` прибрано зі списків категорій форм створення/редагування і фільтра WEB.
- Перегляд 8 захищених системних записів (`/api/memory/identity`, `/memory identity`, блок WEB) і `SeedIdentity()` не змінювалися.
- Нових пунктів BACKLOG виправлення не додало; відкриті BL-29…BL-31 лишаються без змін.

## Прогрес у MEMORY-01 (2026-12-18)

MEMORY-01 реалізував довготривалу пам'ять і системну ідентичність; нових критичних чи блокувальних питань немає.

| ID | Статус після MEMORY-01 | Що змінилося |
|---|---|---|
| BL-20 | Відкрито (частково) | Пошук пам'яті — FTS5 `AND→OR→LIKE` із ранжуванням (як у KB); стемінгу/векторного пошуку немає (поза MEMORY-01). |
| BL-24 | Частково закрито | Довготривала пам'ять реалізована: записи, чернетки, достовірність CONFIRMED/INFERRED/UNVERIFIED, життєвий цикл, пошук, Memory Context, ідентичність. Автоматичного витягу чернеток із діалогу, як і раніше, немає (свідомо: лише явні `/memory add`, WEB, API; без автосхвалення). |
| BL-25 | Відкрито | Негативні сценарії пам'яті (невалідна категорія, захищений запис, секрет, відмова, неіснуючий id) пишуть `[ERROR]` із `severity=Low`/`recoverable=true`; очікувано, але «шумно». |
| BL-27 | Відкрито | Живий приймальний прогін MEMORY-01 (50 перевірок) виконувався тимчасовим `smoke_memory01.py` і після перевірок видалений разом із тимчасовим коренем; у дереві — xUnit-тести (29) і опис у `docs/TEST_RESULTS.md`. |
| BL-28 | Інформаційно | Чинно для пам'яті: відповіді `/memory show` тощо в режимі `auto` можуть бути англійською, якщо текст команди/запиту визначено як англійський. |

## Прогрес у CORE-01 (2026-12-18)

CORE-01 не закрив жодного відкритого пункту повністю, але просунув кілька; нових критичних чи блокувальних
питань немає. Статус пунктів, дотичних до CORE-01:

| ID | Статус після CORE-01 | Що змінилося |
|---|---|---|
| BL-17 | Відкрито (NOT CONFIGURED) | `ITranslator`/`NotConfiguredTranslator`; `/translate` і `POST /api/translate` чесно повертають `NOT CONFIGURED`; словникової підміни немає. |
| BL-18 | Відкрито (частково) | `ILlmProvider` уточнено (`Id`, `IsConfigured`, `Status`, `StatusDetail`, `CompleteAsync`), додано `AiMode`/`LlmRequest`/`LlmResponse`/`IAiOrchestrator`; `AiModule.LlmProviders` — точка підключення кількох провайдерів; активний — `NullLlmProvider`. Моделі не завантажуються, менеджера моделей/AI Router немає. |
| BL-19 | Відкрито (підтверджено) | Ліміт `maxHistoryTokens=2048` збережено; умовні токени `(chars+3)/4+4` задокументовано в `ContextBuilder.UnitNote` і `contextUnitNote` API. |
| BL-20 | Відкрито (підтверджено) | Пошук FTS5 без стемінгу; ранжування покращено (фрази, `bm25`, каскад AND→OR→LIKE, повторне ранжування). Векторна БД/RAG — поза CORE-01. |
| BL-21 | Відкрито (підтверджено) | Автовідкриття браузера реалізовано; у перевірках вимикалося `NOMAD_NO_BROWSER=1`, сам WEB CHAT перевірено в реальному браузері. |

## Закрито в AI-LOCAL-01

| ID | Область | Що зроблено |
|---|---|---|
| BL-18 | LLM | Локальний LLM-провайдер підключено: `LocalAiService` (`ILlmProvider`) на `llama.cpp` (`llama-server`, CPU-only `-ngl 0`, лише loopback), каталог GGUF (`GgufInspector`), режими AUTO/BASIC/MANUAL із збереженням між рестартами, інтеграція в NOMAD CHAT (звичайний чат → `mode=llm`, Memory Context, історія, KB, fallback на базову відповідь із `meta.llmNotice`), API `/api/ai/*`, WEB-вкладка «AI», CLI `/ai`. Хмарні провайдери — поза обсягом (не реалізовувалися). |

## Закрито в MINIMAL-01

| ID | Область | Що зроблено |
|---|---|---|
| BL-02 | Авторизація API | `/health` відкритий; `/status` і всі `/api/*` захищені `X-Nomad-Token` або HttpOnly-сесією WEB; токен у query ігнорується; CSRF-перевірка для cookie-запитів; 401 `NOMAD_API_UNAUTHORIZED`. Перевірено тестами й скриптом 44/44. |
| BL-07 | Безпека | `PromptGuard` задіяно для повідомлень користувача й тексту імпортованих документів; сигнали пишуться в `meta.promptSignals`, текст не виконується. |
| BL-15 | Сторінка `/` | `web/index.html` замінено на повний WEB CHAT (чат, знання, пам'ять, система). |

## Відкриті пункти

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-01 | Середній | Runtime / сумісність | Поточний білд — .NET 10 x64: `modern-windows-x64` = `SUPPORTED_TESTED`, `legacy-windows-x64` (Windows 7/8/8.1) і x86 = `NOT_SUPPORTED`, `linux-x64` = `NOT_TESTED`. Специфікація вимагає не закріплюватися за .NET 10 автоматично. | Рішення власника: чи потрібен окремий legacy-профіль (старіший .NET або .NET Framework) і Linux-збірка. Зараз чесно відображається в `/status`. |
| BL-03 | Низький | CLI | Одноразові `status`/`info` піднімають локальний API на порту з конфігу (короткочасно). Якщо порт зайнятий не-NOMAD процесом — буде помилка `NOMAD_API_PORT_IN_USE`. | Опція `--api-url` або in-process шлях для `status`/`info` без відкриття порту. |
| BL-04 | Низький | Linux | `start.sh`, `start-dev.sh`, `tools/build-portable.sh` підготовлені, але не перевірялися на Linux (`NOT_TESTED`); ліміт CPU на Linux не застосовується (`Unsupported`). | Перевірити на Linux-хості, коли з'явиться цільова платформа; за потреби додати cgroups-ліміт. |
| BL-05 | Низький | Ресурси | Резерв RAM ≥20 % не блокує запуск (лише попередження в журналі). | Залишити як є; за потреби посилити економію в режимі `LOW_RESOURCE`. |
| BL-06 | Низький | Безпека | `ArchiveGuard` не переносився (у MINIMAL-01 немає операцій з архівами; стара версія залежала від SharpCompress). | Додати разом із першими операціями імпорту/експорту архівів (Wiki/FAQ імпорт, PDF/DOCX/EPUB/FB2). |
| BL-08 | Низький | Лаунчери | `Start.ps1` на машинах з `ExecutionPolicy = Restricted` запускається лише з `-ExecutionPolicy Bypass`; на цьому хості політика саме така. | Основний лаунчер — `Start.bat`. За потреби підписати `Start.ps1` або задокументувати для користувачів. |
| BL-09 | Низький | Dev-режим | Framework-dependent `src/Nomad.Cli/bin/.../nomad.exe` не запускається без .NET runtime у системі (на цьому хості його немає; є лише портативний SDK). `Start-Dev.bat`/`start-dev.sh` працюють через `dotnet run` або `NOMAD_DOTNET`. | Задокументовано в `REPORT.md`; для розробників — встановити .NET 10 SDK або задати `NOMAD_DOTNET`. |
| BL-10 | Низький | Portable-пакування | `tools/build-portable.*` публікує лише `app/`; формування повного portable-архіву (root + `app/` + `config/nomad.json` + `web/` + `nomad.root` без `data/`, `config/nomad.local.json`, `docs/`, `src/`, `tests/`) не автоматизовано. | Додати пакувальний скрипт (zip) у наступній ревізії; зараз склад пакета описано в `REPORT.md`. |
| BL-11 | Низький | Git | Репозиторій Git не ініціалізовано (`.gitignore` готовий; старий проєкт теж без Git). | Вирішити власнику: `git init` у `NOMAD\`. |
| BL-12 | Низький | Документи TRANSITION-01 | `docs/CURRENT_STATE.md`, `REUSE_MAP.md`, `REPLACEMENT_LIST.md`, `MIGRATION_PLAN.md`, `BACKUP_MANIFEST.md` містять абсолютні шляхи машини (`D:\NOMAD AI CHAT\...`) як опис місць зберігання оригіналу/бекапу. Це оціночні документи, не продукт. | Не використовувати ці шляхи в коді; за бажанням переписати на відносні при наступному оновленні документів. |
| BL-13 | Низький | Форматування | Числа в CLI/JSON відображаються з системним роздільником (кома в українській локалі, напр. `2,31/7,8 GB`); JSON API — інваріантний. | Косметика; за потреби уніфікувати форматування чисел у `CliRenderer`. |
| BL-14 | Низький | Тести | Немає автотесту на `NomadApiHost` «порт зайнятий», на резервне копіювання при старті застосунку і на `Start.bat` (покрито unit-тестом міграцій, інтеграційними тестами API і ручними перевірками). | Додати за потреби; не блокує приймання. |
| BL-16 | Інформаційно | Ресурси | `NOMAD_DISABLE_CPU_LIMIT=1` вимикає жорсткий ліміт CPU (аварійний вимикач для середовищ, де Job Object недоступний, напр. вкладені job-об'єкти). | Залишити; відображається в `/status` (`resources.cpuLimit.enforced=false`, причина в `detail`). |
| BL-17 | Середній | Переклад | Перекладач не налаштовано (`NOT CONFIGURED`): інтерфейс `ITranslator` (локальний/зовнішній), визначення мови джерела, цільова мова й команда `/translate` готові; самого перекладу немає, словникова підміна не використовується. | Підключити локальний перекладач (без обов'язкової хмари) або дозволений зовнішній провайдер у наступній ревізії; оновити статус компонента `translation`. |
| BL-19 | Низький | Контекст | Токени контексту — **умовні**: `(len + 3) / 4 + 4` на повідомлення; це не точний підрахунок (задокументовано в `ContextBuilder.UnitNote`). Межа `maxHistoryTokens = 2048` застосовується до суми умовних токенів. | Після підключення LLM замінити на токенайзер моделі, зберігши сумісність із `ContextBuilder`. |
| BL-20 | Низький | База знань | Вбудовані SYSTEM-документи існують лише uk/ru/en (7 тем × 3 = 21). Мова користувацьких документів визначається евристично; пошук FTS5 без стемінгу (українська/російська морфологія частково покривається `unicode61` і каскадом LIKE). | Розширити довідку за потреби; за бажанням додати морфологічний пошук або векторний (RAG — поза MINIMAL-01). |
| BL-21 | Низький | WEB CHAT | Автовідкриття браузера реалізовано (`Process.Start` з `UseShellExecute=true`), але в середовищі перевірок візуально не підтверджено (перевірки з `NOMAD_NO_BROWSER=1`); адреса WEB CHAT друкується завжди. | Перевірити на робочому столі користувача; за потреби додати `--no-browser` як прапорець CLI. |
| BL-22 | Низький | WEB CHAT | Якщо браузер блокує cookie, WEB показує помилку 401; ручного введення токена в UI немає (за задумом токен не публікується). | Залишити як є для loopback; за потреби додати сторінку діагностики cookie. |
| BL-23 | Низький | CLI `/import` | `/import <шлях>` приймає лише файли всередині кореня NOMAD (обмеження `PathGuard`); файли з інших каталогів імпортуються через WEB (вибір файлу) або копіюванням у корінь. | За бажанням додати явний дозвіл на читання поза коренем із підтвердженням; не послаблювати `PathGuard` без потреби. |
| BL-24 | Низький | Пам'ять | Чернетки пам'яті створюються лише явно (команда `/memory add` або API); автоматичного вилучення фактів із діалогу немає (свідомо — щоб не було прихованої пам'яті й автосхвалення). | Автовитяг чернеток — у ревізії повної пам'яті, з обов'язковим статусом `DRAFT` і без автосхвалення. |
| BL-25 | Низький | Runtime-журнал | Негативні перевірочні сценарії пишуть `[ERROR]` у журнал із `severity=Low`/`Medium` і `recoverable=true` (валідація мови, `.pdf`, порожній файл, не-UTF-8, неіснуюча чернетка). Це очікувано, але виглядає «шумно» в журналі. | За бажанням знизити рівень валідаційних відмов до `[WARN]`; не впливає на роботу. |
| BL-26 | Низький | Тести | Реальна БД після перевірок прибрана до чистого стану (0 розмов, 21 SYSTEM-документ); історія перевірок збережена в `docs/TEST_RESULTS.md`, а не в БД. | Якщо потрібні демонстраційні дані — створити їх повторно через WEB/CLI. |
| BL-27 | Низький | Перевірки | Живий приймальний прогін CORE-01 виконувався тимчасовим `_verify_core01/verify.py` (141 перевірка) і після перевірок видалений; у дереві лишилися xUnit-тести (28) і опис у `docs/TEST_RESULTS.md`. Повторити повний живий прогін без повторного написання скрипта зараз не можна. | За бажанням зберегти компактний стабільний smoke-скрипт (`tools/smoke.py`, лише stdlib, без секретів) для наступних ревізій; не блокує CORE-01. |
| BL-28 | Інформаційно | Мова `auto` | У режимі `responseLanguage=auto` для неоднозначних кириличних слів («Статус», «Повтори», «Список команд») мова відповіді береться з мови поточної розмови; у новій розмові типово українська. Це свідоме рішення CORE-01 (DEV-114). | Якщо потрібна інша мова для короткого слова — `/lang <uk|ru|en>` або розгорнутіше формулювання; змін не потрібно. |
| BL-29 | Низький | Пам'ять | Автоматичне створення чернеток із діалогу (автовитяг фактів) не реалізовано: пам'ять поповнюється лише явними діями (`/memory add`, WEB, API). | Окрема ревізія за рішенням власника; обов'язково `DRAFT`/`UNVERIFIED` і без автосхвалення. |
| BL-30 | Низький | WEB CHAT | Новий розділ «Пам'ять» перевірено через серверну віддачу HTML, `node --check` для JS і API-сценарії (які викликає той самий UI), але без візуального браузерного прогону. | Пройти розділ у браузері на робочому столі (створити/затвердити/відхилити/відредагувати/знайти/експортувати); за потреби дрібні правки CSS. |
| BL-31 | Інформаційно | Ідентичність | Системна ідентичність (8 записів `SYSTEM`) зберігається українською; мова інтерфейсу/відповіді її текст не змінює. Експорт пам'яті містить усі користувацькі записи (включно з `REJECTED`, зі статусом) і не містить ідентичності. | За бажанням — локалізувати ідентичність або виключити `REJECTED` з експорту; не блокує MEMORY-01. |
| BL-32 | Низький | WEB CHAT (AI) | Нова вкладка «AI» перевірена серверною віддачею HTML (елементи `aiStatusBox`, вибір режиму, таблиця моделей, кнопки), наявністю звернень `/api/ai/` у HTML, відсутністю `innerHTML`/зовнішніх URL (без `node --check`: Node.js на хості відсутній) і API-сценаріями, але без візуального браузерного прогону. | Пройти вкладку в реальному браузері на робочому столі: статус/runtime, зміна режиму, вибір/запуск/зупинка моделі, оновлення таблиці; за потреби дрібні правки UI. |
| BL-33 | Інформаційно | Runtime і моделі | У поставці немає GGUF-моделей і `llama-server`: без користувацьких `models/`, явних `ai.modelsDirectories` чи `ai.runtimePath` каталог порожній, runtime `NOT FOUND`, стан AI `LIMITED`/`llm NOT CONFIGURED`, чат працює базово. Runtime шукається лише за `ai.runtimePath` або в портативних каталогах `engines/llama.cpp`, `runtime/llama.cpp`, `tools/llama.cpp`; зовнішні каталоги моделей переглядаються лише на верхньому рівні (внутрішній `models/` — рекурсивно до 3 рівнів, без прихованих/`_`-каталогів). `D:\AI MODEL` і `D:\NOMAD AI CHAT\NOMAD AI\...` були лише в dev-only `config/nomad.local.json` (gitignored, не постачається, не входить у `app/`). | Так задумано (портативність, без автозавантажень). На іншій машині явно налаштувати `ai.runtimePath`/`ai.modelsDirectories` і надати моделі. |
| BL-34 | Низький | Швидкодія CPU | На хості 7,68 ГБ RAM, 4 логічних ядра (2 потоки для runtime, `LOW_RESOURCE`, Job Object 50 % CPU) Qwen3.5-0.8B: перший/повторний чат — від ~14 с (коротка відповідь) до ~44,5 с (довша відповідь після холодного старту); запуск `/api/ai/start` — 3,1 с. Моделі понад ~1,6–2,5 ГБ орієнтовної пам'яті (Qwen3.5-2B, Gemma-4 E2B/E4B, Qwen3.5-4B, Supergemma4) на цій машині можуть не проходити перевірку RAM (`NOMAD_AI_INSUFFICIENT_RAM`). | Очікувано для CPU-only на слабкому хості; швидкість залежить від машини/моделі. Не блокує AI-LOCAL-01. |
| BL-35 | Закрито в EMBEDDING-01 | Пошук / RAG | Семантичного (векторного) пошуку й embeddings немає: пошук БЗ і пам'яті — FTS5 (`unicode61 remove_diacritics 2`) + bm25 + каскад AND→OR→LIKE + окремий канал за назвою (C#-порівняння для кирилиці). Нових таблиць/моделей для embeddings не додавалося (STANDARD-01, свідомо — без нових залежностей і другої системи зберігання). **Оновлено EMBEDDING-01:** реалізовано NOMAD EMBEDDING ENGINE (EmbeddingGemma 2, llama.cpp CPU-only, SQLite-таблиці `embedding_*`, гібридний RRF-пошук); див. секцію EMBEDDING-01 і BL-37…BL-42. | — |
| BL-36 | Інформаційно | Формати документів | EPUB, FB2, архіви (ZIP/7z), OCR сканів, розпізнавання зображень/аудіо/відео й повноцінний редактор документів не реалізовувалися — прямо винесені за межі STANDARD-01 (§1 специфікації). Сканований PDF без текстового шару чесно відхиляється `NOMAD_KB_SCANNED_PDF` з повідомленням про відсутність OCR; `ArchiveGuard` не переносився (BL-06). | Окрема ревізія за рішенням власника; для OCR/архівів спершу оцінити локальні залежності та ліміти ресурсів. |

## STABILIZATION-01 (2026-12-22 20:20)

STABILIZATION-01 — Runtime, WEB Interface & Response Routing Repair (без нових рушіїв). Статус: **IMPLEMENTED / READY FOR ACCEPTANCE**. Повний звіт — `docs/STABILIZATION-01.md`; результати — `docs/TEST_RESULTS.md`; браузер — `docs/WEB_BROWSER_TEST.md`; маршрутизація — `docs/RESPONSE_ROUTING.md`; помилки — `docs/ERRORS-DEV.md` (DEV-159…DEV-167), `docs/ERRORS.md`. Критичних залишкових дефектів немає; усі пункти нижче — некритичні. ADVANCED-01F не розпочинався.

### Закриття / оновлення попередніх пунктів

| ID | Статус після STABILIZATION-01 | Що змінилося |
|---|---|---|
| BL-09 | **Закрито** | `Start-Dev.bat` шукає `dotnet` у `NOMAD_DOTNET` → `PATH` → `..\NOMAD-DEV-RUNTIME\dotnet\dotnet.exe` → `.dotnet\dotnet.exe`, перевіряє `src\Nomad.Cli\Nomad.Cli.csproj`, показує помилки, пише `data\logs\launcher-dev-error.log`, робить `pause` при подвійному кліку. Штатний запуск (health 5,04 с, `Привіт` 0,885 с, `/exit` 0,287 с, rc 0) і 3 сценарії помилок — PASS. `Start.bat` аналогічно: перевірка `app\nomad.exe`, журнал `data\logs\launcher-error.log`, `pause`, видимі повідомлення. |
| BL-21 | **Закрито (вимогу змінено)** | Автовідкриття браузера прибрано з `Program.cs` (`TryOpenBrowser` видалено) за новою P0-вимогою; адреса друкується в терміналі, відкривати вручну. `/exit` не закриває вкладку браузера (вона лишилася на `http://127.0.0.1:8420/` зі статусом «Система офлайн»). |
| BL-30 | **Закрито перевіркою** | Вкладка WEB «Пам'ять» перевірена в реальному браузері (Chromium OpenCode) у складі повного прогону всіх 9 вкладок; Network 200/204, нових помилок Console немає. Деталі — `docs/WEB_BROWSER_TEST.md`. |
| BL-32 | **Закрито перевіркою** | Вкладка WEB «AI» перевірена в реальному браузері (у складі 9 вкладок); нових помилок Console немає. |
| BL-67 | **Закрито перевіркою** | Вкладка WEB «Інструменти» й розділ готовності сприйняття перевірені в реальному браузері; Network 200, нових помилок Console немає. |
| BL-33 | **Залишається (уточнено для власника)** | Реальні шляхи в `config\nomad.local.json` застарілі: `ai.modelsDirectories` = `D:\AI MODEL` (не існує), `ai.runtimePath` = `D:\NOMAD AI CHAT\NOMAD AI\engines\llama.cpp\b11081-vulkan` (не існує); фактично моделі — у `D:\AI` (напр. `qwen2.5-0.5b-instruct-q4_k_m.gguf`), runtime — у `G:\NOMAD AI CHAT\NOMAD AI\engines\llama.cpp\b11081-vulkan\`. Конфіг не змінювався (SHA-256 `B2260484…`, ідентичний PRE); штатний запуск на реальному корені дає `LLM: NOT CONFIGURED / LIMITED`. Виправлення — BL-71 (дія власника). |
| BL-66 | **Оновлено (фактичний стан)** | Реальна `data\nomad.db` у PRE-копії — v8 (634 880 байт; 1 розмова, 2 повідомлення, 21 документ KB, 8 чернеток), не v3. Під час первинного огляду сталася міграція v8→v9, після перевірок БД відновлено з `data\backups\nomad-pre-migration-v8-20261222-014839.db` до v8 (SHA-256 `26db2c449b4f1eec07f8a8932ea008995900b7c5c25b3e5e46a54adeecdeb56a`, `user_version=8`, `journal_mode=delete`); sidecar-артефакти огляду видалено; деталі — `docs/STABILIZATION-01.md` §9, `docs/ERRORS.md`, `docs/ERRORS-DEV.md` DEV-166. Наступний штатний запуск на реальному корені виконає наявну міграцію v8→v9 із новою резервною копією (очікувана поведінка коду; вирішує власник). |
| BL-68 | **Без змін** | `filesystem.delete`, пошук/редагування/копіювання/переміщення, архіви, виконавці рівня C і автоматичне виконання кроків плану не реалізовувалися; наступний етап не розпочинався. |

### Нові залишкові пункти

| ID | Пріоритет | Область | Опис | Обхід / пропозиція | Коли робити |
|---|---|---|---|---|---|
| BL-69 | Середній | CLI / Tool Broker | У сценарії підтвердження інструменту CLI показує параметри заявки й результат як сирий/pretty JSON: `Параметри: {"path":"…"}` і блок `{ "path": …, "fullPath": … }`. Це знижує читабельність і розходиться з очікуванням «без сирого JSON» для відповідей інструментів. Приклад — `.tmp-stab01/final-cases/02.txt` (відповідь після `так` для `filesystem.mkdir`). | Використовувати WEB-вкладку «Інструменти» або людське формулювання результату; доопрацювати `ToolTexts`/`CliRenderer` для підтверджень і результатів інструментів. | Наступне полірування CLI/ToolTexts (не ADVANCED-01F). |
| BL-70 | Низький | WEB / CHAT UX | Явно створена порожня розмова (`+ Нова розмова` або `POST /api/conversations`) не отримує автоматичну назву з першого повідомлення — лишається «Нова розмова» (див. `ChatService.cs`, ~рядок 429: назва встановлюється лише для неявно створеної розмови через `POST /api/messages`). Кілька таких розмов важко розрізнити. | Перейменувати розмову вручну або не створювати порожню заздалегідь — перше повідомлення створить її з назвою. | Наступне полірування WEB/CHAT UX. |
| BL-71 | Середній | Конфігурація / LLM на реальному корені | Реальна `config\nomad.local.json` указує на неіснуючі шляхи (`D:\AI MODEL`, `D:\NOMAD AI CHAT\NOMAD AI\engines\llama.cpp\b11081-vulkan`); фактичні моделі — у `D:\AI`, runtime — у `G:\NOMAD AI CHAT\NOMAD AI\engines\llama.cpp\b11081-vulkan\`. Штатний запуск на реальному корені: `LLM: NOT CONFIGURED / LIMITED`. | Оновити `ai.modelsDirectories`/`ai.runtimePath` у локальному конфізі (або розмістити моделі/runtime у внутрішніх `models\`/`engines\llama.cpp\`); конфіг не змінювався без дозволу власника. | Дія власника перед прийманням LLM на реальному корені. |
| BL-72 | Інформаційно | Обсяг етапу / схема БД | У PRE-копії вже були присутні артефакти ADVANCED-01F (`FilesystemEngineTools`, `ArchiveEngine`, `ArchiveTools`, `PerceptionContracts`) і міграція схеми v9, хоча етап STABILIZATION-01 забороняє реалізацію 01F; робоча БД відновлена на v8 і при наступному запуску мігрує на v9. | Не видаляти наявні файли без рішення архітектора; зафіксувати обсяг 01F і нумерацію схеми перед наступним етапом. | Рішення власника/архітектора щодо ADVANCED-01F. |
| BL-73 | Інформаційно | WEB UX | Порожнє/пробільне введення в WEB тихо ігнорується: запит не надсилається, історія не змінюється, введення зберігається, помилка не показується. Поведінка прийнятна, але неочевидна. | Ввести непробільний текст; за бажанням додати підказку в UI. | Низькопріоритетне полірування WEB UX. |

## NOMAD BI 2.1 FIX (2026-12-24)

Статус: **IMPLEMENTED / READY FOR ACCEPTANCE**. Повний підсумок — `STATUS.md`.

| ID | Статус після FIX | Що змінилося |
|---|---|---|
| BL-71 | **Закрито для runtime; частково** | `config\nomad.local.json`: `ai.runtimePath` і `embedding.runtimePath` → відносний `..\NOMAD-DEV-RUNTIME\llama.cpp\b13368-cpu-x64` від кореня. Зовнішні шляхи моделей `D:\AI` (явно задані власником) залишено без змін; за їх відсутності — чесний `NOT CONFIGURED`/`LIMITED`. Статус: LLM READY, embeddings READY на ізольованому E2E. |
| BL-33 | **Уточнено** | Старі неіснуючі шляхи прибрано; embedding-модель `D:\AI\EmbeddingGemma 2\embeddinggemma-2-UD-Q4_K_XL.gguf` працює лише з runtime, сумісним з `gemma-embedding2` (перевірено на build 13368). |
| BL-66 | **Оновлено (фактичний стан)** | На 2026-12-24 робоча `data\nomad.db` — v9, 716 800 байт, SHA-256 `d5e9efd4…`, mtime 22.12.2026 20:31; під час FIX не змінювалася (ідентична PRE-копії). |

### Нові залишкові пункти

| ID | Пріоритет | Область | Опис | Коли робити |
|---|---|---|---|---|
| BL-74 | Низький | Портативність / runtime | Runtime для LLM/embeddings узято із сусіднього `..\NOMAD-DEV-RUNTIME\` (поза коренем NOMAD); перенесення лише папки NOMAD без нього дає чесний `NOT CONFIGURED`. | За бажанням — покласти runtime у внутрішній каталог і оновити конфіг. |
| BL-75 | Інформаційно | Каталог можливостей | translation/embedding/embedding-search/planner мають статус `IMPLEMENTED` (не `TESTED`), хоча ізольований E2E пройдено (60/60). | Підвищення статусу — рішення власника після приймання. |

## STABILIZATION-01.1 (2026-12-24)

STABILIZATION-01.1 — перевірка BL-69/70/71/72/73, конфігурації, міграції v8→v9, лаунчерів і реального браузера. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Повний звіт — `docs/STABILIZATION-01.1.md`; докази — `.tmp-stab011\*.json`; помилки/спостереження — `docs/ERRORS-DEV.md` (DEV-168). Код/конфіг/БД у цій сесії не редагувалися.

| ID | Статус після STABILIZATION-01.1 | Що змінилося / доказ |
|---|---|---|
| BL-69 | **Закрито перевіркою** | Підтвердження й результати Tool Broker читабельні (uk, без сирого/pretty JSON і `{`/`\u`) в API, CLI (6/6) і WEB; структура API (`tool`, `approval.parameters`, `requestId`) збережена; approve виконує `filesystem.mkdir` у тестовій області, reject — не виконує. Докази: `e2e-portable.json`, `cli-stab011.json`, `browser-result.json`. |
| BL-70 | **Закрито перевіркою** | Явно створена порожня розмова (`+ Нова розмова`, `POST /api/conversations`, `/new`) отримує авто-назву з першого повідомлення (API/CLI/WEB; після reload і перезапуску сервера); ручні назви (у т.ч. «Нова розмова») і назви, задані при створенні, не перезаписуються. Доказ: `e2e-portable.json`, `browser-result.json`. |
| BL-73 | **Закрито перевіркою** | WEB: порожній/пробільний ввід через Enter або кнопку в uk/ru/en показує локалізоване повідомлення («Введіть текст повідомлення…» / «Введите текст сообщения…» / «Enter a message first…»), 0 POST `/api/messages`, 0 нових повідомлень, фокус повертається в поле. Подвійний клік «Надіслати» — одна відправка. Доказ: `browser-result.json`. |
| BL-71 | **Оновлено; залишається рішення власника** | Актуальний `config\nomad.local.json` (виправлений у BI 2.1 FIX 24.12 09:31, ідентичний PRE) уже без старих неіснуючих шляхів: `ai.modelsDirectories: ["D:\\AI"]`, `ai.runtimePath` і `embedding.runtimePath`: `..\NOMAD-DEV-RUNTIME\llama.cpp\b13368-cpu-x64`, `embedding.modelPath`: `D:\AI\EmbeddingGemma 2\embeddinggemma-2-UD-Q4_K_XL.gguf`. На ізольованих копіях: LLM READY (20 GGUF / 19 COMPATIBLE), embeddings dim 768, runtime `1.2.0-dev (build 13368)`; відсутній runtime/моделі → чесний `NOT CONFIGURED`/`LIMITED` без фальшивої сумісності й без вигадування; ліниве завантаження, один сервер, reuse, швидкі base-відповіді, stop/start — PASS; реальна LLM `Qwen3.5-0.8B-Q4_K_M` (вручну) — зв'язна українська відповідь, якість помірна. Робочий конфіг **не змінювався**; потрібне підтвердження власника (за потреби — runtime/моделі всередину кореня, BL-74). Докази: `e2e-portable.json`, `llm-candidate2.json`, `missing-runtime-result.json`, `missing-model-result.json`. |
| BL-72 | **Залишається (інформаційно; не закрито)** | Інвентаризовано наявні артефакти ADVANCED-01F (`FilesystemEngineTools`, `FilesystemEngineCore`, `ArchiveEngine`, `ArchiveTools`, `PerceptionContracts`) і міграцію v9 (`advanced01f-filesystem-archive`, `tool_trash`) — уже в PRE/дереві; не видалялися/не доповнювалися, 01F не розпочинався. Міграція v8→v9 на ізольованій копії v8-БД — 10/10 PASS (вміст `1c5ab6ed32c1…` збережено, авто-бекап v8 валідний, відкат можливий); робоча БД v9 не змінювалася. Потрібне рішення власника/архітектора. Доказ: `migration-result.json`. |

### Нові залишкові пункти STABILIZATION-01.1

| ID | Пріоритет | Область | Опис | Коли робити |
|---|---|---|---|---|
| BL-76 | Низький | Локальна LLM / якість | Перевірені наявні малі моделі: `qwen2.5-0.5b-instruct-q4_k_m.gguf` — механіка PASS, якість слабка (повтор питання; «Франция»); `Qwen3.5-0.8B-Q4_K_M.gguf` (вручну) — зв'язна українська відповідь, «Столиця Франції — Париж.», але стилістично «сира»/помірна. Модель у коді не зашита, автовибір не додавався. | Рішення власника: для кращої якості використовувати більшу наявну модель із `D:\AI` або окремо полірувати системний промпт; не блокує приймання. |

## PORTABILITY-01 (2026-12-24)

PORTABILITY-01 забезпечив автономне портативне розміщення NOMAD: runtime llama.cpp і використовувані моделі перенесено всередину кореня (`engines\`, `models\`), конфіг переведено на відносні внутрішні шляхи, перевірено запуск, реальну LLM через WEB, embeddings і пошук на копії в каталозі з пробілами й кирилицею поза робочим коренем. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs\PORTABILITY-01.md`; докази — `.tmp-port01\portability-verify-web.json` (20/20), `portability-verify-llm.json` (20/20).

| ID | Статус після PORTABILITY-01 | Що змінилося / доказ |
|---|---|---|
| BL-74 | **Закрито** | Runtime llama.cpp `b13368-cpu-x64` (52 файли, 71 961 885 Б) — у `engines\llama.cpp\b13368-cpu-x64`; моделі `Qwen3.5-0.8B-Q4_K_M.gguf` і `embeddinggemma-2-UD-Q4_K_XL.gguf` — у `models\` (SHA-256 збігаються з джерелами). `config\nomad.local.json` (`fbfeb2b7…`): `ai.modelsDirectories: ["models"]`, `ai.runtimePath`/`embedding.runtimePath`: `engines\llama.cpp\b13368-cpu-x64`, `embedding.modelPath`: `models\embeddinggemma-2-UD-Q4_K_XL.gguf`. На перенесеній копії `C:\PORTABILITY-01\/Перенесений корінь 01\NOMAD`: `Start.bat` 6,41/5,79 с, LLM READY, реальна LLM `mode=llm` («…Париж.»), embeddings dim 768, індекс 21/38/8, `HYBRID`-пошук 5; процеси `llama-server.exe` — з `…\PORTABILITY-01\…`. |
| BL-71 | **Закрито** | Зовнішніх шляхів у конфізі немає; `C:\AI MODEL\` і сусідній `NOMAD-DEV-RUNTIME` для роботи не потрібні (не видалялися, не змінювалися). Зовнішній каталог моделей залишено як опцію (`ai.modelsDirectories` приймає абсолютні/відносні шляхи; код не змінювався; `LocalAiTests`). |
| BL-75 | **Без змін (інформаційно)** | Каталожні статуси `IMPLEMENTED` не підвищувалися — рішення власника. |
| BL-76 | **Без змін** | Якість малих LLM помірна; модель у коді не зашита; у PORTABILITY-01 використано наявну `Qwen3.5-0.8B-Q4_K_M` (вручну, MANUAL). |

### Нові залишкові пункти PORTABILITY-01

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-77 | Низький | Ресурси / LLM + embeddings | На машині з 8 ГБ RAM і вільною пам'яттю ~2,1–3,0 ГБ (резерв політики 20 % = 1 616 МБ) при збудованому векторному індексі чат-запит у режимі `AUTO`/`HYBRID` спершу піднімає embedding-сервер, після чого наявна RAM-політика відхиляє завантаження LLM (`NOMAD_AI_INSUFFICIENT_RAM`, відповідь у базовому режимі). Окремо кожен режим працює: embeddings — PASS, LLM при `FTS_ONLY` — PASS. Це наявна поведінка політики ресурсів, не портативність і не зміна коду. | Рішення власника: звільнити RAM / закрити зайві програми, використовувати `FTS_ONLY` на слабких машинах або окремо переглянути порядок/політику завантаження embedding+LLM (поза межами PORTABILITY-01, не блокує приймання). |
| BL-78 | Низький | Прибирання | Тестова копія `C:\PORTABILITY-01\/Перенесений корінь 01\NOMAD` (910 МБ, поза робочим коренем; БД-копія містить результати перевірок) залишена для приймання. | Видалити після приймання власником (робочий корінь і `C:\BACKUPS\/` не зачіпаються). |

## RESOURCE-01 (2026-12-24) — адаптивне керування ресурсами

RESOURCE-01 реалізував адаптивне керування ресурсами робочого NOMAD без прив'язки до обладнання: рішення ухвалюються за фактично доступними ресурсами (вільна RAM, резерв політики, очікуваний слід моделей) — PARALLEL (обидві моделі працюють одночасно, залишаються в пам'яті, повторно використовуються), SEQUENTIAL (пошук → збереження результатів → коректне завершення embedding-процесу → повторна перевірка RAM → запуск LLM → відповідь без повторного вводу; за потреби LLM звільняється перед пошуком), REFUSED (контрольована відмова з поясненням, базова відповідь, результати пошуку збережено, embedding звільняється після відповіді). **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником). Звіт — `docs\RESOURCE-01.md`; докази — `.tmp-res01\res01-parallel.json` (17/17), `res01-sequential.json` (22/22), `res01-refusal.json` (12/12), `res01-real.json` (12/12); xUnit 237/237.

| ID | Статус після RESOURCE-01 | Що змінилося / доказ |
|---|---|---|
| BL-77 | **Закрито** | embedding-сервер більше не блокує запуск LLM: `AdaptiveResourceManager` (новий) + `ResourcePolicy` (імітація ресурсів, слід моделей) + `LocalAiService`/`LocalEmbeddingProvider`/`EmbeddingService` (`GetMemoryPlan`, `ReleaseForResources`) + `ChatService`/`Orchestrator`/`NomadApplication`. E2E на перенесеній копії: PARALLEL 17/17 (моделі повторно використані, ті самі PID), SEQUENTIAL 22/22 (порядок `embed.query → embed.stop → llm.start → llm.complete`, повторна перевірка RAM, джерела збережено), REFUSED 12/12 (пояснення, 0 процесів після запиту), реальний режим 12/12 (`PARALLEL` на цій машині). xUnit `ResourceAdaptiveTests` 8/8, разом 237/237. |
| BL-78 | **Оновлено (2 копії)** | Тестові копії для приймання: `C:/RESOURCE-01/Перенесений корінь 01\NOMAD` (≈907 МБ; БД-копія містить 22 документи, індекс, результати перевірок) і `C:/PORTABILITY-01/Перенесений корінь 01\NOMAD` (≈910 МБ). Видалити після приймання власником (робочий корінь, `C:/BACKUPS/` і `C:/NOMAD/.tmp-res01/` з доказами не зачіпаються без окремого рішення). |
| BL-72 | **Не розпочато (наступний етап)** | ADVANCED-01F FILESYSTEM & ARCHIVES ENGINE — очікує приймання RESOURCE-01; артефакти 01F і схема v9 у дереві, міграція v8→v9 перевірена (STABILIZATION-01.1). |
| BL-76 | **Без змін** | Якість малої LLM помірна (у прогонах RESOURCE-01: «Параж»); модель у коді не зашита; до керування ресурсами не належить. |

## ADVANCED-01F (2026-12-25) — FILESYSTEM & ARCHIVES ENGINE (BL-72)

ADVANCED-01F виконано в режимі «не переписувати працездатне» (ТЗ §2): наявні Filesystem Engine (14 інструментів `filesystem.*`), Archive Engine (ZIP/TAR/TAR.GZ/GZIP; 7z/RAR — `PROVIDER_UNAVAILABLE`; 7 інструментів `archive.*`), безпека (Path Traversal, Zip Slip, symlink/junction/reparse, ADS, пристрої, ліміти, шифрування), кошик (`tool_trash`, схема v9), Tool Broker, WEB/CLI/API інвентаризовано й перевірено; доповнено Orchestrator (`fs_recent` — «файли за тиждень» uk/ru/en; уточнення для «в архів»), Task Planner (`ToolId`/`Parameters`, шаблон «files» із 6 кроків), виправлено дефект `ArchiveEngine.CreateAsync` для TAR/TAR.GZ (`ObjectDisposedException`). Нових критичних чи блокувальних питань немає. xUnit **252/252** (237 наявних + 15 нових: `Advanced01FArchiveTests` 10, `Advanced01FIntegrationTests` 5), Release build 0/0, portable `app\` перепубліковано (356 файлів, 122 796 804 Б), портативність на перенесеній копії **25/25 PASS**. Робоча БД (v9, `9672fadf…`) і конфіги не змінювалися.

| ID | Статус після ADVANCED-01F | Що змінилося / доказ |
|---|---|---|
| BL-72 | **Закрито** | Етап ADVANCED-01F виконано: звіт `docs\ADVANCED-01F.md`; 252/252 тестів; портативність 25/25; усі операції — через Tool Broker (A/B/C, Dry Run, TTL, журналювання); схема v9 без змін; 01G не розпочинався. Рішення про приймання — за власником. |
| BL-78 | **Оновлено (3 копії)** | Тестові копії для приймання: `C:/RESOURCE-01/…` (≈907 МБ), `C:/PORTABILITY-01/…` (≈910 МБ), `D:/ADVANCED-01F-PORT/Перенесений корінь 01F/NOMAD-01F` (≈912 МБ, 658 файлів; містить результати перевірок 01F). Видалити після приймання власником (робочий корінь, `BACKUPS/` і `.tmp-01f/` з доказами не зачіпаються без окремого рішення). |
| BL-67 | Відкрито (без змін) | Візуальний браузерний прогін вкладки «Інструменти» з новими `filesystem.*`/`archive.*` не виконувався; перевірено API-паритетом і наскрізним тестом CLI+API. |
| BL-68 | Частково закрито в 01F | Файлові операції й архіви реалізовано (`filesystem.*`, `archive.*`); виконавці рівня C (shell, мережа, браузер, програми, процеси, GUI, IoT, GPU) і далі відсутні — свідомо (ТЗ §23). |

### Нові залишкові пункти ADVANCED-01F

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-79 | Низький | Filesystem / ресурси | `FsOps.DiskReserveBytes` = 16 МБ — мінімальний запас вільного місця для `filesystem.copy/move` і `archive.create/extract`; політика ТЗ §4.3 (10 GiB) застосовується окремо `ResourcePolicy.CheckRootVolume` на старті, не до кожної операції. На дисках із малим залишком велика операція може зайти в резерв. | Вирівняти операційний резерв із `resources.diskReserveGb` (або явно задокументувати різницю); не блокує приймання. |
| BL-80 | Низький | Task Planner / Tool Broker | Крок плану, що очікує підтвердження (`WAITING`, нотатка `tool_waiting_approval`), після approve через брокер/CLI/API не оновлюється автоматично до `COMPLETED` — лишається `WAITING`, доки користувач не перевірить/не оновить. | Синхронізувати статус кроку за `tool_request_id` після виконання заявки. |
| BL-81 | Низький | Task Planner (шаблон «files») | Кроки 4–6 шаблону (`archive.create`, `archive.test`, `filesystem.write_text`) створюються без попередньо заповнених параметрів (`source`/`destination`/`path`); користувач задає їх через `UpdateStep` перед ручним запуском. | Виводити параметри з цілі/діалогу або запитувати перед запуском кроку. |


## ADVANCED-01G.7 (2026-12-26) — WEB SEARCH & BROWSER ENGINE — STABILIZATION

Реальне відкриття HTTPS, обробка помилок/тайм-аутів/лімітів, скасування, реальна локальна LLM (CPU-only) і портативний запуск перевірено наживо; адаптивна політика ресурсів (CPU 100 % без штучного ліміту, резерв RAM 3 %, резерв диска 1–2 GiB) реалізована за змінами власника. Реальний пошук Brave — BLOCKED (немає `NOMAD_SEARCH_API_KEY`), тому повний цикл «пошук → сторінка → LLM → джерела» не перевірено. Звіт — `docs\ADVANCED-01G.7.md`. Статус: **PARTIAL / READY FOR ACCEPTANCE**.

| ID | Пріоритет | Область | Опис | Пропозиція / коли робити |
|---|---|---|---|---|
| BL-84 | Середній (зовнішній блокер) | Web / Brave Search | Реальний пошук і наскрізний `/web research` не перевірено: у середовищі немає `NOMAD_SEARCH_API_KEY`. Без ключа `web.search` повертає `WEB_PROVIDER_KEY_MISSING` (результати не вигадуються). | Власнику: задати ключ Brave Search у змінній середовища, увімкнути `web.provider=http` + `toolBroker.allowNetwork=true`, виконати `/web research` і зафіксувати результат. |
| BL-85 | Низький | Web / скасування | `/web cancel` під час активного очікування LLM у вебоперації перевірено in-process тестом (mock-LLM) і реальним обривом клієнта під час генерації; у реальній інтеграції активна `/web`-операція не доходить до LLM без пошуку. Mock-провайдер не поєднується з `allowNetwork=true` (валідація). | Після появи ключа пошуку повторити перевірку скасування на реальному `/web research` із довгою генерацією. |
| BL-86 | Низький | Портативна збірка | У `app/*.dll` вбудовано шлях PDB часу складання (`D://NOMAD AI CHAT\NOMAD\src\...\obj\Release\net10.0\*.pdb`); функціональної залежності немає, пакет працює в перенесеному корені з кирилицею. | За бажання: `PathMap`/`DebugType=embedded` або `none` для Release, щоб прибрати шлях розробника з бінарників. |
| BL-79 | Низький (оновлено) | Filesystem / ресурси | Після адаптивної політики стартовий резерв диска — 1–2 GiB (0,5 % тому), а `FsOps.DiskReserveBytes` = 16 МБ; різниця залишилася, але менша. | Вирівняти операційний резерв із `ResourcePolicy.EffectiveDiskReserveGb`; не блокує приймання. |
