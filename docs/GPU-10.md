# NOMAD AI GPU ENGINE — GPU-10: GPU ENGINE Stabilization

**Дата:** 2026-12-28  
**Етап:** GPU-10 — GPU ENGINE Stabilization (ТЗ §17 GPU-10, §18, §19; NEQCS)  
**Статус:** **ACCEPTED власником** (2026-12-28).

> **Приймання власником (2026-12-28):** GPU-10 — **ACCEPTED**; усі етапи **GPU-01–GPU-10** прийнято власником. Пункти BACKLOG **BL-104**, **BL-103**, **BL-102**, **BL-101**, **BL-100**, **BL-78** залишаються відкритими без примусового закриття. Нові GPU-етапи, інтеграція медіа-рушіїв та реалізація інших відкритих пунктів не запускаються без окремого розпорядження. `.tmp-gpu10` видалено після приймання: перевірено 0 reparse points/junction (184 записи, лише службові логи та ізольований тестовий корінь, робочих даних немає).

## Обсяг етапу

ТЗ §17 GPU-10: фінальна стабілізація GPU ENGINE — перевірка сумісності, переносимості, документації, контролю
помилок, CPU-only режиму, fallback і ресурсної ізоляції. Етап не додає нових GPU-обчислень, не підключає зовнішні
медіа-рушії (OpenCV, FFmpeg, whisper.cpp, Tesseract, ONNX Runtime тощо), не змінює конфігурацію власника автоматично
й не запускає benchmark при старті.

## Міні-завдання (попередні некритичні дефекти)

| Кандидат | Рішення |
|---|---|
| **BL-105** (P3, обов'язковий) | Виправлено: `GpuTexts.Media` більше не додає локалізований суфікс «(не реалізовано)»/«(не реализовано)»/«(not implemented)», якщо `CandidateGpuPath` уже закінчується позначкою нереалізованості. Додано тест `MediaText_DoesNotDuplicateNotImplementedSuffix_AllLanguages`. |
| **BL-78** (прибирання тимчасових коренів) | Безпечно видалено `.tmp-gpu01`…`.tmp-gpu05`, `.tmp-gpu07`…`.tmp-gpu09` (попередньо перевірено: 0 reparse points/junction; сумарно ≈1,56 ГБ). Залишено `.tmp-gpu10` з реальним доказовим прогоном до рішення власника. |
| **BL-101 / BL-103** | Потребують реального придатного GPU/драйвера/виміру; у межах GPU-10 не закрито, статус `UNVERIFIED` збережено. |
| **BL-100 / BL-102 / BL-104** | Свідомо відкладені/задокументовані обмеження (benchmark однієї моделі; документальні `POSSIBLE` legacy-вердикти; медіа-рушії не підключено). |

## Реалізація стабілізації

- **Тексти GPU-01–10:** `GpuTexts.Status/Help/Backends/Mode/Info`, `SystemStatusService` (компонент `gpu` у `/status`)
  і коментар у `ChatService` оновлено з GPU-01–09 на GPU-01–10; додано згадку GPU-10 у `/gpu status`, `/gpu help`,
  `/gpu backends`, `/gpu mode`, `/gpu info`, `/status` (uk/ru/en). Медіа-операції й надалі чесно позначені
  `NOT_IMPLEMENTED`.
- **BL-105:** у `GpuTexts.Media` рядок «Майбутній GPU-шлях» виводить `CandidateGpuPath` без повторного суфікса.
- **Контроль помилок:**
  - `GpuModule.SaveReport/SaveLegacyReport/SaveKnowledgeReport/SaveMediaReport` переведено на спільний
    `TryWriteReport`: помилка файлової системи під час створення `GPU/Reports` або запису JSON журналюється як
    `[warn][gpu]` і повертає `null` (команда повідомляє про незбереження), NOMAD продовжує роботу в CPU-only;
  - `SystemStatusService` ізолює виняток `Gpu.GetStatus()`: `/status` не падає, компонент `gpu` отримує `LIMITED`
    з повідомленням про помилку стану й роботу NOMAD у CPU-only;
  - `ChatService` `/gpu` перехоплює будь-який виняток, крім `OutOfMemoryException`, і повертає помилку команди з
    журналюванням `[warn][gpu]` та збереженням CPU-only;
  - `GpuModule.SetMode` і `SaveMatrixCache` також ізолюють будь-які винятки, крім `OutOfMemoryException`.
- **Переносимість:** перевірено відсутність жорстко закріплених дисків/шляхів у коді GPU/Core; `--root` працює
  (реальний прогін у `.tmp-gpu10/real`, `RootSource=Explicit`), усі звіти/кеш/журнали/БД створюються відносно кореня.
- **Ізоляція ресурсів/конфігурації:** GPU-модуль не встановлює штучних обмежень CPU/RAM, не змінює
  `config/nomad.json`/`config/nomad.local.json` без явної команди власника, не запускає benchmark при старті,
  не встановлює драйверів/рушіїв і не завантажує файлів з мережі. Видалення тимчасових каталогів не зачіпало
  junction/reparse points (перевірка перед видаленням).
- **`.gitignore`:** додано ігнорування runtime-даних GPU (`GPU/Reports/`, `GPU/Benchmarks/`, `GPU/Profiles/`,
  `GPU/Cache/`) і портативних GPU-runtime (`engines/llama.cpp/windows-*/`), щоб звіти/профілі/кеш/бінарники не
  потрапляли до Git.
- **Документація:** оновлено `GPU/INFO.md`, `STATUS.md`, `BACKLOG.md`, `EVENT_LOG.md`, `docs/MODIFIED_FILES.md`,
  `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md`; додано цей звіт `docs/GPU-10.md`.

## Перевірки

- **Release build:** `dotnet build Nomad.slnx -c Release --no-restore` — **PASS**, 0 попереджень, 0 помилок.
- **Цільові xUnit (2 прогони, ліміт 2–3; 0 TIMEOUT):**
  - прогін 1: `FullyQualifiedName~Gpu|FullyQualifiedName~ConfigTests` → **246/248 PASS** (40 с):
    - `GpuMediaTests.Texts_StatusAndBackendsAndMode_MentionGpu09_AllLanguages` очікував підрядок «GPU-09» у `/gpu info`,
      який раніше збігався з «GPU-01–GPU-09»; після переходу на «GPU-01–GPU-10» перевірку оновлено на
      «Image & Audio Computing» + «GPU-01–GPU-10»;
    - `GpuStabilizationTests.Texts_MentionGpu10_AllLanguages` помилково очікував «GPU-01–GPU-10» у `/gpu mode`
      (текст режиму історично «GPU-03»); перевірку уточнено на наявність GPU-10 і відсутність GPU-01–09.
  - прогін 2 (фінальний): Release build 0/0 + `FullyQualifiedName~Gpu|FullyQualifiedName~ConfigTests` →
    **248/248 PASS** (43 с), з них новий `GpuStabilizationTests` — 5 випадків (BL-105 у всіх мовах, тексти GPU-01–10,
    ізоляція помилок файлової системи під час збереження звітів, ізоляція винятку probe backend і вибір CPU,
    disabled/CPU-only за замовчуванням без зміни локального конфіга).
- **Публікація `app/`:** `dotnet publish src/Nomad.Cli/Nomad.Cli.csproj -c Release -r win-x64 --self-contained true
  --no-restore -o app` — **PASS**: 356 файлів, 124 335 112 Б; `app/Nomad.Chat.dll` SHA-256
  `3392E5B75F7A0190C9FE83EE938AABB4DEE75DFC4DEC3850A55A066301F1E359` = Release-збірці.
- **Реальний CLI-прогін (1 запуск):** `app/nomad.exe --root .tmp-gpu10/real` (ізольований корінь, порт 8462,
  `RootSource=Explicit`, `gpuEngine.enabled=true`, `mode=GPU`, копія базового `config/nomad.json` зі зміненим портом,
  локальний overlay з `authToken`, скопійовані `engines/llama.cpp/{b13368-cpu-x64,windows-cpu,windows-vulkan}`), команди:
  `/gpu status`, `/gpu media`, `/gpu media report`, `/gpu legacy`, `/gpu knowledge`, `/status`, `/exit`:
  - вихідний код 0; вивід — `.tmp-gpu10/real-cli-out.log` (255 рядків);
  - обладнання: `DETECTED: 2` — AMD Radeon(TM) Vega 3 Graphics (1002:15d8), NVIDIA GeForce GT 710 (10de:128b);
    бібліотеки API: `OPENCL=PRESENT, VULKAN=PRESENT, CUDA=PRESENT`; перевірка API: `OPENCL=AVAILABLE`,
    `VULKAN=AVAILABLE`, `CUDA=AVAILABLE`, `SYCL=NO_BACKEND`; матриця підтримки NOMAD:
    `CPU=SUPPORTED`, `OPENCL=UNSUPPORTED`, `VULKAN=UNSUPPORTED`, `CUDA=UNSUPPORTED`, `SYCL=NO_BACKEND`;
    GPU-runtime llama.cpp: `VULKAN`;
  - `/gpu status`: заголовок «NOMAD GPU ENGINE — стан (GPU-01–10)», `Увімкнено: true`, режим конфігурації `GPU`,
    фактичний `CPU`, причина `NO_GPU_BACKEND` (жоден GPU backend не здатен виконати `LLM_INFERENCE`), прискорення
    `NOT_IMPLEMENTED`, CPU fallback `true`;
  - `/gpu media`: 12 операцій `NOT_IMPLEMENTED (NO_MEDIA_MODULE)`, рядки «Майбутній GPU-шлях: … — не реалізовано» без
    дублювання «(не реалізовано)» (перевірено: 12 рядків, 0 випадків суфікса в дужках, 0 подвійних «(не реалізовано)»);
  - `/gpu media report`: звіт `GPU/Reports/media-20261228-072403-842.json` (36 351 Б; `GpuAccelerationAvailable=false`,
    `BackendsChecked=true`, 12 операцій, `Verdict=NOT_IMPLEMENTED`, `VerdictCode=NO_MEDIA_MODULE`,
    `RuntimeBackends=["VULKAN"]`);
  - `/gpu legacy`: GT 710 — `CONFIRMED (VULKAN_CONFIRMED)` за реальним виміром GPU-06 (2026-12-27, Vulkan 1.2.175,
    Qwen3.5-0.8B, 5.8 tok/s GPU проти 25.8 tok/s CPU); Vega 3 — `UNVERIFIED (NOT_IN_CATALOG)`, CPU-only;
    каталог 11 цільових поколінь; BL-102 (документальні `POSSIBLE`) збережено;
  - `/gpu knowledge`: `EMBEDDING ENGINE: NOT_CONFIGURED`, план CPU (модель не визначена), `VECTOR_SEARCH`/`VECTOR_COMPARE`
    — CPU (`NO_GPU_BACKEND`), GPU-runtime `VULKAN` готовий за наявності моделі/режиму; BL-103 (реальний GPU offload
    embeddings) — `UNVERIFIED`;
  - `/status`: компонент `gpu: LIMITED`, текст «NOMAD GPU ENGINE (GPU-01–10): … і фінальна стабілізація GPU-10 …»,
    режим налаштовано `GPU` / фактично `CPU`, `NO_GPU_BACKEND`; інші компоненти READY (CPU-only працює);
  - журнал `.tmp-gpu10/real/data/logs/nomad-20261228.log`: записи `[gpu]` про виявлення, перевірку backend, вибір
    й ініціалізацію CPU backend, збереження матриці сумісності, оцінку Image & Audio Computing;
  - `system_events` у `.tmp-gpu10/real/data/nomad.db`: `gpu/gpu-engine` — 2, `gpu/media` — 3, `gpu/legacy` — 1,
    `gpu/knowledge` — 1 (разом 7 подій GPU);
  - залишкових процесів `nomad.exe`/`llama-server.exe` немає;
  - хеші основного кореня до/після збігаються: `data/nomad.db`
    `7e8ea89ee83694bf2f74cc8e9b907a6b7d586573d439df6e424edc037c67ca48`, `config/nomad.json`
    `235aaf45abe8eb5eb6a0755170f1d2cd9a02860d69eaca77cfa7b5cb02380e1b`, `config/nomad.local.json`
    `07808d3d8ef7cbf9f415f278d5b281398894d47341da4a32b80fd62eb82052cf`.

## Обмеження та відкриті пункти (не блокують приймання)

- **BL-104 (відкрито):** медіа-модулі (зображення, OCR, аудіо, ASR, відео) в NOMAD відсутні; GPU-09/GPU-10 не
  інтегрували зовнішні рушії й не заявляють медіа-операції реалізованими — вердикт `NOT_IMPLEMENTED`.
- **BL-103 (відкрито, UNVERIFIED):** реальний GPU offload embeddings (`llama.cpp --embedding -ngl N`) на придатному
  GPU не вимірювався; у цьому прогоні embedding-модель не налаштована, план — CPU.
- **BL-101 (відкрито, UNVERIFIED):** реальний OOM/аварійний fallback GPU-процесу окремо не провокувався; перевірено
  модульними тестами з підмінами й fallback-планом `NO_GPU_BACKEND` на реальному запуску.
- **BL-102 (відкрито):** документальні legacy-вердикти `POSSIBLE` для поколінь, які не тестувалися наживо.
- **BL-100 (відкрито):** benchmark вимірює одну модель за запуск; рекомендація інформаційна; окремого benchmark
  у GPU-10 не запускали (лише ручний запуск власником).
- **BL-78 (частково):** старі `.tmp-gpu01`…`.tmp-gpu09` видалено; `.tmp-gpu10` з доказовим прогоном залишено до
  приймання/рішення власника.
- **Спостереження (не дефект):** у матриці підтримки NOMAD backend Vulkan/CUDA/OpenCL має статус `UNSUPPORTED`
  (виконання операцій у NOMAD не реалізовано), хоча API фізично доступні (`AVAILABLE`) і GPU-runtime llama.cpp
  `VULKAN` знайдено; тому фактичний режим — `CPU` (`NO_GPU_BACKEND`), без вигаданого прискорення. Це відповідає
  прийнятій архітектурі GPU-02…GPU-08 і не змінювалося в GPU-10.

## ENGINEERING EXECUTION, TESTING & ERROR HANDLING POLICY

Виконання відповідає NEQCS: міні-завдання — BL-105 (виправлено), BL-78 (безпечне прибирання), BL-101/BL-103
(`UNVERIFIED`); 1 Release build (0/0); 2 цільові прогони xUnit у межах ліміту 2–3 з тайм-аутом 300 с (0 TIMEOUT);
1 реальний CLI-запуск в ізольованому корені з явним `--root`; 0 залишкових процесів; конфігурація й БД основного
кореня без змін; секрети/локальні налаштування/runtime-дані до Git не додано; `ACCEPTED` не виставляється виконавцем.

## Фінальний звіт NEQCS

- **IMPLEMENTED:** виправлено BL-105; оновлено тексти GPU-01–10 (uk/ru/en) і `/status`; посилено ізоляцію помилок
  збереження звітів, `/status`, `/gpu` і `SetMode`; додано `GpuStabilizationTests` (5); оновлено `.gitignore` і
  документацію; безпечно прибрано `.tmp-gpu01`…`.tmp-gpu09`.
- **TESTED:** Release build 0/0; `Gpu|ConfigTests` 248/248 PASS (другий прогін); real CLI в `.tmp-gpu10/real` (1 запуск);
  збереження/хеші основного кореня; перевірка журналів, `system_events`, звіту media, відсутності процесів,
  відсутності репараційних точок перед прибиранням.
- **TEST RUNS:** 2 цільові прогони xUnit (246/248 → 248/248), 1 Release build, 1 публікація `app/`, 1 реальний CLI.
- **TIMEOUTS:** 0.
- **FIXED:** BL-105 (дублювання суфікса в `/gpu media`); 2 тестові очікування після переходу на GPU-01–10;
  потенційні необроблені винятки файлової системи/стану GPU в `/gpu report`, `/status`, `/gpu`.
- **DEFERRED:** BL-104 (медіа-рушії, свідомо), BL-103 (реальний GPU offload embeddings — `UNVERIFIED`),
  BL-101 (реальний OOM/аварійний fallback — `UNVERIFIED`), BL-102 (документальні legacy-вердикти), BL-100
  (benchmark однієї моделі), BL-78 (залишено `.tmp-gpu10` до приймання).
- **BLOCKERS:** немає (для реального підтвердження BL-103/окремих legacy-поколінь потрібне придатне обладнання/вимір).
- **MINI-TASK:** BL-105 виправлено; BL-78 безпечно прибрано; BL-101/BL-103 потребують реального GPU — `UNVERIFIED`.
- **RESOURCE STATUS:** адаптивна політика NOMAD збережена; штучних обмежень CPU/RAM не додано; GPU-модуль не
  встановлює драйверів/рушіїв і не змінює конфігурацію власника; під час реального запуску NOMAD працював у CPU-only
  fallback (`NO_GPU_BACKEND`), дисковий запас/резерв не порушено.
- **FINAL STATUS:** **READY FOR ACCEPTANCE**.
