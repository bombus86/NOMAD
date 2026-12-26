# NOMAD AI — усунення застарілих ресурсних обмежень

**Дата:** 2026-12-26 (UTC+02:00)
**Робочий корінь:** `D:\NOMAD AI CHAT\NOMAD`
**ТЗ:** `NOMAD AI — усунення застарілих ресурсних обмежень.txt`
**Стандарти:** `NOMAD AI — Adaptive Environment & Resource Policy`, NEQCS
**Статус:** **ACCEPTED** (рішення власника NOMAD, 2026-12-26; завдання закрито)

## 1. Міні-завдання

`MINI-TASK: PREVIOUS NON-CRITICAL DEFECTS` — **NO APPLICABLE DEFECTS** для окремого міні-завдання: BL-81 (шаблон «files»), BL-67 (візуальний прогін вкладки «Інструменти»), BL-78 (прибирання тестових копій після приймання) не є підтвердженими малими дефектами коду в межах цього ТЗ. BL-79 (`FsOps.DiskReserveBytes` = 16 МБ замість адаптивного резерву) був відомим некритичним залишком і виправлений у межах основного завдання (див. §2.4).

## 2. Що реалізовано

### 2.1. Адаптивна політика ресурсів (без косметики)

- `src/Nomad.Core/Resources/ResourcePolicy.cs`:
  - `cpuLimitPercent` типово `100`: жорсткий ліміт CPU через Windows Job Object не застосовується (`EffectivePercent=100`, `Enforced=false`, `Mechanism=None`); Job Object створюється лише з `KillOnJobClose` для гарантованого завершення дочірніх процесів разом із NOMAD. Явні 5–99, задані власником, зберігають жорсткий ліміт.
  - `ramReservePercent` типово `0` → адаптивний мінімальний запас `AdaptiveRamReservePercent = 3` % фізичної RAM; явні 1–60 мають пріоритет.
  - `diskReserveGb` типово `0` → адаптивний захист від переповнення: 0,5 % обсягу тому кореня NOMAD, затиснуто в 1–2 GiB; фіксованого порога 10 GiB немає. Явне значення > 0 має пріоритет.
  - `DetermineProfile` більше не нав'язує `LOW_RESOURCE` за обсягом RAM (≤8 ГБ) чи кількістю ядер (≤2): повертається `STANDARD`; `LOW_RESOURCE` лише як явний вибір власника `resources.profile="LOW_RESOURCE"`.
  - Додано `UsedRamGb` (зайнята RAM = total − available) і `CpuLoadPercent` (фактичне навантаження CPU: Windows `GetSystemTimes`, Linux `/proc/stat`).
- `src/Nomad.Ai/LocalAiService.cs`, `LocalAiContracts.cs`: `CheckResources`/`BudgetMb` використовують адаптивний резерв 3 %; відмова можлива лише за реальної нестачі RAM, а не через фіксований поріг 20 %. Оцінка пам'яті моделі та прогноз залишку RAM (`ModelEstimatedMemoryMb`, `FreeRamAfterModelGb`) інформують і не блокують запуск через фіксований поріг. CPU-only збережено (`-ngl 0`), потоки = логічні ядра (4/4 на конфігурації зі скриншота).
- `src/Nomad.Chat/Resources/AdaptiveResourceManager.cs`, `Embedding`, `SystemStatusService.cs`, `Api/Contracts.cs`, `ChatContracts.cs`, `CliRenderer.cs`, `MemoryIdentity.cs`, `BuiltInKnowledge.cs`, `InfoCatalog.cs`, `NomadApplication.cs`, `LocalEmbeddingProvider.cs` — узгоджені адаптивні резерви, поля RAM/CPU та тексти пояснень.
- `config/nomad.json`: `resources` = `AUTO / 100 / 0 / 0` (без змін у робочому `config/nomad.local.json` і `data/nomad.db`).

### 2.2. Інтерфейс

- `web/index.html` (віддається `GET /`, 317 830 Б): замість `CPU-ліміт: ≤50%` показує фактичне навантаження CPU (`aiResCpu` = «Навантаження CPU», `cpuLoadPercent`), замість `резерв 20%` — загальний/зайнятий/доступний обсяг RAM (`totalRamGb`, `usedRamGb`, `availableRamGb`), ядра/потоки, оцінку пам'яті моделі, прогноз залишку RAM, результат перевірки запуску (`canStart`) і пояснення.
- У `web/index.html` відсутні ключі/рядки старого вигляду `aiResCpuLimit`/`aiResReserve`-як-ліміт і примусовий `LOW_RESOURCE`; пошук по коду UI не знаходить `≤50%` чи `резерв 20%`. Віддача перевірена наживо: `GET /` → 200, 290 582 Б, присутні `aiResUsed`, `aiResFree`, `aiResCpu`; `LOW_RESOURCE` і `aiResCpuLimit` відсутні.

### 2.3. Додаткові штучні обмеження (оцінка)

- Прибрано примусовий `LOW_RESOURCE` і пов'язані з ним пороги; кількість завантажених моделей і режим паралельності визначає `AdaptiveResourceManager` за фактично вільною RAM: `PARALLEL` / `SEQUENTIAL` (пошук → звільнення embedding → повторна перевірка RAM → LLM) / `REFUSED` з поясненням.
- Залишені явні конфігуровані експлуатаційні параметри: `translation.maxConcurrentRequests` (типово 1, діапазон 1–8), `toolBroker.maxConcurrentExecutions` (типово 2, діапазон 1–8), `embedding.maxQueueSize` (2000, діапазон 16–100000), а також серверний слот llama.cpp `-np 1`. Це не приховані пороги CPU/RAM/LOW_RESOURCE, а явні налаштування стабільності з валідацією; власник може збільшити перші три в конфігурації. Зміна їхніх типових значень на адаптивні потребує окремого ТЗ (змінює контракти валідації та існуючі тести 01D/01E/EMBEDDING-01) — винесено в DEFERRED, не блокер цього ТЗ.

### 2.4. Захист від переповнення диска (BL-79)

- `src/Nomad.Chat/Tools/FilesystemEngineCore.cs`: `FsOps.DiskReserveBytes` (фіксовані 16 МБ) замінено на `DiskReserveBytesFor(targetPath, configuredReserveGb)` → `ResourcePolicy.EffectiveDiskReserveGb(...)` (адаптивні 0,5 % тому в межах 1–2 GiB; явний `resources.diskReserveGb > 0` має пріоритет). `HasDiskSpace` приймає `configuredReserveGb`.
- Виклики `HasDiskSpace` у `ArchiveTools.cs` (2 місця) і `FilesystemEngineTools.cs` (3 місця) передають `context.Config.Resources.DiskReserveGb`.
- Додано тест `Filesystem_DiskReserve_UsesAdaptivePolicy_NotFixed16Mb` (перевіряє адаптивний резерв ≥1 GiB і явний 3 GiB).

## 3. Перевірки

### 3.1. Збірка

- `dotnet build Nomad.slnx -c Release --no-restore` — **PASS**, 0 попереджень, 0 помилок (30,73 с), лог `.tmp-01g7/build-fs.log`.
- Публікація: `tools/build-portable.ps1 -Runtime win-x64 -Output app` (self-contained Release, bundled `.tmp-01g2/dotnet`) — **PASS**, 356 файлів, 123 587 216 Б, лог `.tmp-01g7/publish5.log`; `app/Nomad.Core.dll`, `Nomad.Ai.dll`, `Nomad.Chat.dll`, `Nomad.Api.dll`, `nomad.dll`, `nomad.exe` SHA-256 збігаються з Release-збіркою. (Проміжна спроба `dotnet publish -r win-x64 --no-restore -o app` без `--self-contained true` дала framework-dependent пакет; виявлено одразу за помилкою запуску «You must install .NET» і виправлено штатним `build-portable.ps1`.)

### 3.2. Автоматичні тести (xUnit, Release, тайм-аут 300 с)

| Запуск | Фільтр | Результат | Тривалість | Лог |
|---|---|---|---|---|
| run1 (попередня сесія) | ResourceAdaptive нові + Config/LocalAi | 16/16 PASS, 0 failed/skipped | 1 м 43 с | `.tmp-01g7/res-fix-run1.log` |
| run2 | ResourceAdaptive \| LocalAi \| Config | 42/42 PASS | 1 м 26 с | `.tmp-01g7/res-fix-run2.log` |
| run3 | ResourceAdaptive \| Filesystem \| Archive \| LocalAi \| Config | 63/63 PASS | 2 м 34 с | `.tmp-01g7/res-fix-run3.log` |
| run4 (фінальний, після додавання тесту BL-79) | те саме | **64/64 PASS**, 0 failed/skipped | 2 м 21 с | `.tmp-01g7/res-fix-run4.log` |

Тайм-аутів не було. Нові тести: `AdaptiveDefaults_RemoveForcedLowResource_AndAllowModelOnScreenshotConfig` (конфігурація зі скриншота 7,8 ГБ / вільно 1608 МБ / модель 713 МБ: адаптивний резерв 3 % → `PARALLEL/llm_fits_alone`, старий 20 % → `REFUSED`), `Snapshot_ExposesUsedRamAndCpuLoad_WithoutForcedLowResource`, `LocalAi_ModelFitsOnScreenshotConfig_WhenAdaptiveReserveReplaces20Percent`, `Filesystem_DiskReserve_UsesAdaptivePolicy_NotFixed16Mb`.

### 3.3. Реальний запуск Qwen3.5-0.8B і чат (ізольований корінь `.tmp-01g7/qwen`, порт 8435)

Скрипт `.tmp-01g7/real-check-fs.ps1`, журнал `.tmp-01g7/real-check-fs.out.log`:

- `GET /health` — OK; `GET /` — 200, 290 582 Б, нові ключі UI присутні, старих немає.
- `GET /status`: `resources.effectiveProfile=STANDARD`, `lowResource=false`, `cpuLimitPercent=100`, `cpuLimit.enforced=false`, `cpuLimit.mechanism=None`, `ramReservePercent=3`, `diskReserveGb=2`, `totalRamGb=7.8`, `usedRamGb=5.16`, `availableRamGb=2.64`, `cpuLoadPercent=29.2`, `rootVolumeFreeGb=17.95`. Доказ: `.tmp-01g7/qwen-status-fs.json`.
- `POST /api/ai/start` (без `id`, AUTO): **LOADED**, модель `Qwen3.5-0.8B`, llama.cpp `1.2.0-dev (build 13368)`, CPU-only, endpoint `127.0.0.1:64233`, `resources.canStart=true`, оценка памяти 713 МБ, прогноз залишку RAM 1.11 ГБ. Відмови `NOMAD_AI_INSUFFICIENT_RAM` немає. Доказ: `.tmp-01g7/qwen-ai-start-fs.json`.
- `POST /api/chat` (запит «Що таке DNS? Дай коротку відповідь одним-двома реченнями.»): **24,4 с**, `mode=llm`, `llmStatus=LOADED`, `assistantMessage.meta.orchestratorRoute=LLM`, відповідь 193 символи отримано (реальна генерація Qwen3.5-0.8B). Доказ: `.tmp-01g7/qwen-chat-response-fs.json`, текст — `.tmp-01g7/qwen-chat-answer.txt`.
- **Відсутність примусового обмеження CPU:** під час генерації 23 заміри CPU-часу `llama-server` (`.tmp-01g7/qwen-chat-cpu-samples.json`): середнє **71,4 %** усіх ядер, максимум **100 %**, 18 із 23 замірів >50 %. За жорсткого ліміту 50 % (Job Object) таке навантаження неможливе; статус також підтверджує `cpuLimit.enforced=false`, `mechanism=None`.
- Після `POST /api/ai/stop` → `STOPPED`; процесів `nomad`/`llama` — 0, порт 8435 не слухається.
- Додатково на конфігурації зі скриншота (імітація 7,8 ГБ / вільно 1608 МБ / 713 МБ) статус до запуску (`.tmp-01g7/qwen-ai-status-before.json`): `canStart=true`, резерв 3 %, профіль `STANDARD`, `freeRamAfterModelGb=1.2`; ізольований корінь із симуляцією 1,57 ГБ вільно (`.tmp-01g7/qwen-status-fix.txt`) також показує `STANDARD`, навантаження CPU 0 %, RAM 7,8/6,23/1,57, «мінімальний адаптивний запас 3 %». Автотести окремо фіксують, що на конфігурації 7,8 ГБ / 1608 МБ / 713 МБ адаптивний режим дозволяє запуск, а старий 20 % резерв — ні.

### 3.4. Повторна перевірка в браузері за умов зі скриншота (2026-12-26, 13:54–14:00)

На вимогу власника перед прийманням виконано один повторний запуск у реальному браузері OpenCode (вбудована вкладка) на ізольованому корені `.tmp-01g7/qwen`, порт 8435, з імітацією конфігурації зі скриншота `NOMAD_RESOURCE_SIM_TOTAL_MB=7987`, `NOMAD_RESOURCE_SIM_AVAIL_MB=1608`:

- Вкладка «AI» до запуску: `READY`; RAM «7.8 GB · зайнято 6.23 GB · вільно 1.57 GB» (1608 МБ із 7987 МБ), навантаження CPU 0 %, ядра/потоки 4/4, оцінка пам'яті 713 МБ, вільно після запуску 0.87 GB. Перевірка запуску: **«можна — Достатньо ресурсів: орієнтовно потрібно ~713 МБ; RAM вільно 1608 МБ із 7987 МБ (зайнято 6380 МБ); після завантаження залишиться ~895 МБ (мінімальний адаптивний запас 3% = 240 МБ). CPU: 4 потоків із 4, навантаження 0% (адаптивно 100% — повне використання, CPU-only, штучного обмеження CPU немає)»**. Відмови через фіксований резерв 20 % немає. Скриншот: `.tmp-01g7/browser-before.png` (експорт вкладення 3a9721b2…).
- Натиснуто «Запустити» у вкладці: **«Стан: LOADED»**, Qwen3.5-0.8B, llama.cpp b13368, CPU-only, ctx 4096, потоків 4, endpoint `http://127.0.0.1:64816` (pid 4040); RAM у панелі — 7.8 GB · зайнято 6.93 GB · вільно 0.87 GB. Скриншот: `.tmp-01g7/browser-loaded.png` (експорт 0367bec0…).
- **Знайдено й виправлено P2-дефект відображення:** під час першої спроби в браузері завантажена модель (`LOADED`) одночасно показувала «Перевірка запуску: не можна — … Запуск скасовано; NOMAD працює в базовому режимі без LLM», бо `CheckResources` порівнював уже зайняту моделлю RAM із порогом. Виправлено в `src/Nomad.Ai/LocalAiService.cs`: `CheckResources(..., loadedAndRunning)` для запущеної моделі повертає `CanStart=true` і пояснення «Модель … уже завантажена й працює: RAM вільно …; оцінка пам'яті …; мінімальний адаптивний запас 3% = …; … Запуск не потрібен; для іншої моделі звільніть RAM або зупиніть поточну.» Після виправлення: Release build 0/0 (10,52 с, `.tmp-01g7/build-loadmsg.log`), `app/` перепубліковано (`tools/build-portable.ps1`, 356 файлів, 123 587 728 Б, `.tmp-01g7/publish6.log`, `app/Nomad.Ai.dll` = Release-збірці `4C17A5BB32997955…`), цільовий прогін `ResourceAdaptive|LocalAi` — exit 0 (PASS, ~1 м 6 с, `.tmp-01g7/res-browser-fix.log`).
- Після виправлення в браузері за тих самих умов: до запуску — «можна» (713 МБ / 1608 МБ / залишиться 895 МБ ≥ 240 МБ), після натискання «Запустити» — `LOADED`, «Перевірка запуску: можна — Модель «Qwen3.5-0.8B» уже завантажена й працює: RAM вільно 891 МБ із 7987 МБ (зайнято 7096 МБ); оцінка пам'яті моделі ~713 МБ; мінімальний адаптивний запас 3% = 240 МБ. CPU: 4 потоків із 4, навантаження 0% (адаптивно 100% — повне використання, CPU-only, штучного обмеження CPU немає). Запуск не потрібен; для іншої моделі звільніть RAM або зупиніть поточну.»
- Якщо RAM справді не вистачає (наприклад, вільно 500 МБ), `CheckResources` повертає `CanStart=false` і конкретне пояснення з числами: скільки потрібно моделі, скільки вільно/зайнято, скільки залишилося б після завантаження та який адаптивний запас 3 %; відмова не ґрунтується на фіксованому резерві 20 %.
- Після перевірки сервер зупинено (`taskkill /T /F`): процесів `nomad`/`llama` — 0, порт 8435 вільний. Повний набір тестів не повторювався (за вказівкою власника).

### 3.5. Робочий корінь і портативність

- `config/nomad.json` (2993 Б, `E5B2AADB2E6EB653…`, 12:33), `config/nomad.local.json` (362 Б, `FBFEB2B78298FC34…`, 2026-12-25 14:21), `data/nomad.db` (2 379 776 Б, `B00FE691ABC11378…`, 12:46) — не змінювалися; `web/index.html` — 317 830 Б `D14056CDEACC87A2…` (13:08:58).
- `app/` — 356 файлів, 123 587 216 Б, self-contained win-x64 Release; конфігів/БД/логів/тестових токенів у `app/` немає.
- Ізольований тестовий корінь `.tmp-01g7/qwen` (конфіг, дані, логи, `web/`) не видалявся — прибрати після приймання власником згідно з BL-78. Робочих процесів `nomad`/`llama` не залишено.

## 4. Змінені файли

- `src/Nomad.Core/Resources/ResourcePolicy.cs`
- `src/Nomad.Core/Configuration/NomadConfig.cs` (типові значення/валідація з попереднього етапу 01G.7, без нових змін тут)
- `src/Nomad.Ai/LocalAiContracts.cs`, `src/Nomad.Ai/LocalAiService.cs`, `src/Nomad.Ai/LocalEmbeddingProvider.cs`
- `src/Nomad.Chat/Embedding/EmbeddingContracts.cs`, `src/Nomad.Chat/Embedding/EmbeddingService.cs`
- `src/Nomad.Chat/ChatContracts.cs`, `src/Nomad.Chat/ChatTexts.cs`, `src/Nomad.Chat/MemoryIdentity.cs`, `src/Nomad.Chat/BuiltInKnowledge.cs`, `src/Nomad.Chat/InfoCatalog.cs`
- `src/Nomad.Chat/Tools/FilesystemEngineCore.cs`, `src/Nomad.Chat/Tools/ArchiveTools.cs`, `src/Nomad.Chat/Tools/FilesystemEngineTools.cs` (BL-79)
- `src/Nomad.Api/Contracts.cs`, `src/Nomad.Api/SystemStatusService.cs`, `src/Nomad.Api/NomadApplication.cs`, `src/Nomad.Cli/CliRenderer.cs`
- `web/index.html`
- `tests/Nomad.Tests/ResourceAdaptiveTests.cs`
- `app/` (перепубліковано self-contained)
- `docs/RESOURCE-LEGACY-LIMITS.md` (новий), `docs/ADVANCED-01G.7.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md`, `STATUS.md`, `EVENT_LOG.md`, `BACKLOG.md`

## 5. Доопрацювання на вимогу власника (2026-12-26, після повторної перевірки): адаптивний резерв RAM — попередження, а не заборона

Власник повернув завдання на точкове виправлення: 3 % резерву RAM не мають блокувати запуск; якщо моделі достатньо RAM за оцінкою (вільно ≥ оцінки моделі), NOMAD має дозволити спробу запуску й повідомити про фактичну помилку завантаження, якщо вона станеться. Виправлено:

- `src/Nomad.Ai/LocalAiService.cs`: `BudgetMb` = фактично вільна RAM (без віднімання резерву); `CheckResources` → `CanStart = loadedAndRunning || (вільно ≥ оцінки моделі)`; якщо після завантаження залишок менший за адаптивний запас — пояснення «попередження, не заборона: запуск дозволено; якщо пам'яті не вистачить, NOMAD повідомить про фактичну помилку завантаження»; відмова лише коли вільної RAM менше за оцінку моделі навіть без резерву. Фактична помилка запуску, як і раніше, ловиться в `StartAsync` (`LlamaServerProcess.StartAsync` → `LocalAiException`), записується в `lastError` і повертається користувачу.
- `src/Nomad.Chat/Resources/AdaptiveResourceManager.cs`: додано `FitsWithoutReserve(after) => after >= 0`; резерв лишається орієнтиром для вибору PARALLEL/SEQUENTIAL, але `REFUSED` — лише коли модель не вміщується без резерву; попередження про залишок нижче запасу додається в пояснення; `RecheckAfterReleaseAsync`, `RecheckForEmbedding`, `RefusalExplanation` оновлено (відмова пояснює фактичний дефіцит МБ).
- `src/Nomad.Ai/LocalEmbeddingProvider.cs`, `src/Nomad.Chat/Embedding/EmbeddingService.cs`: для embedding відмова лише за фактичної нестачі (`вільно < оцінки`), резерв — попередження в журналі; очікування через резерв прибрано.
- `tests/Nomad.Tests/ResourceAdaptiveTests.cs`: оновлено тести під нову семантику (резерв 20 % і 3 % — попередження, дозвіл; `REFUSED` — лише коли модель не вміщується без резерву) і додано перевірки для вільно 140 МБ (попередження, `CanStart=true`) та 100 МБ (фактична нестача, `CanStart=false`).

**Перевірка сценарію зі скриншота (вільно 891 МБ, прогноз залишку 178 МБ < 240 МБ)**
- Release build: **PASS** 0 помилок / 0 попереджень, 37,03 с (`.tmp-01g7/build-reserve-warning.log`).
- Цільові тести `ResourceAdaptive|LocalAi`: run1 — 16/17 PASS (1 хибний assert у новому тесті через формулювання «запасу 20%», виправлено), run2 — **17/17 PASS**, 0 failed/skipped, 1 м 2 с (`.tmp-01g7/res-warn-run2.log`). Повний набір не повторювався.
- Публікація `app/` (`tools/build-portable.ps1`, self-contained win-x64 Release): 356 файлів, 123 820 088 Б; `app/Nomad.Ai.dll` і `app/Nomad.Chat.dll` = Release-збірці (`.tmp-01g7/publish7.log`).
- Реальний браузер (вкладка «AI», ізольований корінь `.tmp-01g7/qwen`, порт 8435, `NOMAD_RESOURCE_SIM_TOTAL_MB=7987`, `NOMAD_RESOURCE_SIM_AVAIL_MB=891`):
  - До запуску (`.tmp-01g7/browser-warn-before.png`): `READY`, RAM `7.8 GB · зайнято 6.93 GB · вільно 0.87 GB`, оцінка моделі 713 МБ, вільно після запуску 0.17 GB (178 МБ). «Перевірка запуску: **можна** — Достатньо RAM для запуску моделі «Qwen3.5-0.8B» за оцінкою: орієнтовно потрібно ~713 МБ; RAM вільно 891 МБ із 7987 МБ (зайнято 7096 МБ); після завантаження залишиться ~178 МБ, що менше адаптивного запасу 3% = 240 МБ. Це попередження, не заборона: запуск дозволено; якщо пам'яті не вистачить, NOMAD повідомить про фактичну помилку завантаження…»`.
  - Натиснуто «Запустити» — попри 178 МБ < 240 МБ спробу виконано: **`Стан: LOADED`**, Qwen3.5-0.8B, llama.cpp b13368, CPU-only, ctx 4096, потоків 4, endpoint `http://127.0.0.1:51907`, pid 744 (`.tmp-01g7/browser-warn-loaded.png`, `.tmp-01g7/qwen-warn-status-before.json`, `qwen-warn-status-after.json`).
  - Після `taskkill /T /F`: процесів `nomad`/`llama` 0, порт 8435 вільний. `config/nomad.local.json` (`FBFEB2B78298FC34…`) і `data/nomad.db` (`B00FE691ABC11378…`) без змін; у `config/nomad.json` блок `resources` без змін (`AUTO/100/0/0`), файл містить доданий не нашими діями блок `gpuEngine` (mtime 14:59, поза операціями цього ТЗ — не відкочувався).

**Оновлений фінальний звіт NEQCS (10 полів)**
- **IMPLEMENTED:** адаптивний резерв RAM (3 % або явний) тепер попередження, не заборона: за оцінкою моделі, що вміщується у вільну RAM, запуск дозволяється; відмова — лише за фактичної нестачі; помилка завантаження повідомляється як фактична. Разом із попередніми змінами ТЗ (CPU 100 % без ліміту, BL-79 адаптивний диск 1–2 GiB).
- **TESTED:** Release build 0/0; цільовий прогін 17/17 PASS; реальний браузерний сценарій 891 МБ → попередження 178 < 240 МБ → `LOADED` Qwen3.5-0.8B.
- **TEST RUNS:** усього за ТЗ — 7 цільових прогонів (16/16, 42/42, 63/63, 64/64, browser-fix exit 0, res-warn-run1 16/17, res-warn-run2 17/17); повний набір не повторювався.
- **TIMEOUTS:** 0.
- **FIXED:** резерв RAM як попередження (LLM і embedding); хибне «не можна / Запуск скасовано» для завантаженої моделі; BL-79; 50 % CPU / 20 % RAM / `LOW_RESOURCE`; проміжна публікація.
- **DEFERRED:** конфігуровані `translation.maxConcurrentRequests`, `toolBroker.maxConcurrentExecutions`, `embedding.maxQueueSize`, `-np 1`; прогін інших вкладок UI; прибирання `.tmp-01g7/qwen` (BL-78).
- **BLOCKERS:** немає.
- **MINI-TASK:** `NO APPLICABLE DEFECTS` (BL-79 закрито в основному завданні; BL-81/BL-67/BL-78 не є малими дефектами цього обсягу).
- **RESOURCE STATUS:** 7,8 ГБ RAM / 4 ядра / CPU 100 % без обмеження; адаптивний запас RAM 3 % — попередження; диск 1–2 GiB; усі тимчасові дані в корені NOMAD.
- **FINAL STATUS:** **ACCEPTED** (рішення власника NOMAD, 2026-12-26; завдання закрито).

## 5-біс. Фінальний звіт NEQCS (попередня редакція, до доопрацювання §5)

- **IMPLEMENTED:** прибрано жорсткий ліміт CPU 50 % (Job Object rate control), обов'язковий резерв RAM 20 %, заборону запуску через <20 % RAM після завантаження, примусовий `LOW_RESOURCE`; UI показує фактичне навантаження CPU і total/used/free RAM, оцінку пам'яті та прогноз залишку; BL-79: резерв диска FsOps узгоджено з адаптивною політикою 1–2 GiB.
- **TESTED:** Release build 0/0; 4 цільові xUnit-прогони (16/16, 42/42, 63/63, 64/64 PASS); реальний запуск Qwen3.5-0.8B (`LOADED`, CPU-only) і реальний чат-запит (24,4 с, `mode=llm`, `llmStatus=LOADED`); вимірювання CPU під час генерації (середнє 71,4 %, максимум 100 % усіх ядер, 18/23 замірів >50 %); `GET /status` і `GET /` перевірено наживо; порт 8435 і процеси прибрані.
- **TEST RUNS:** 5 цільових прогонів тестів (`.tmp-01g7/res-fix-run1..4.log`, після P2-виправлення `res-browser-fix.log` — exit 0), 3 збірки Release (початкова, фінальна, після P2-виправлення), 3 публікації (одна проміжна framework-dependent — виправлена; фінальна self-contained; після P2-виправлення), 1 реальний інтеграційний прогін (`.tmp-01g7/real-check-fs.out.log`) і 1 браузерна перевірка за умов зі скриншота (`.tmp-01g7/browser-before.png`, `browser-loaded.png`). Повний набір тестів не повторювався.
- **TIMEOUTS:** 0 (усі запуски в межах 300 с; реальний чат 24,4 с; тайм-аут скрипта 200 с не досягнуто).
- **FIXED:** видалено фіксовані 50 % CPU / 20 % RAM / примусовий `LOW_RESOURCE`; виправлено BL-79 (16 МБ → адаптивні 1–2 GiB); виправлено проміжну некоректну публікацію `app/` (framework-dependent → self-contained); виправлено P2-дефект, знайдений під час браузерної перевірки: завантажена модель більше не показує хибне «не можна / Запуск скасовано» (`CheckResources` з `loadedAndRunning`). Дефектів продукту за міні-завданням не знайдено.
- **DEFERRED:** адаптивні типові значення для явно конфігурованих `translation.maxConcurrentRequests` (1), `toolBroker.maxConcurrentExecutions` (2), `embedding.maxQueueSize` (2000) і серверного слоту llama.cpp `-np 1` не змінювалися (не приховані ресурсні пороги; зміна зачіпає контракти 01D/01E/EMBEDDING-01 і потребує окремого ТЗ); у браузері перевірено вкладку «AI» до та після запуску (`.tmp-01g7/browser-before.png`, `browser-loaded.png`); інші вкладки UI у браузері не проганялися (перевірено віддачу `GET /` і API); прибирання `.tmp-01g7/qwen` — після приймання (BL-78).
- **BLOCKERS:** немає.
- **MINI-TASK:** `NO APPLICABLE DEFECTS` (BL-79 закрито в основному завданні; BL-81/BL-67/BL-78 не є малими дефектами коду цього обсягу).
- **RESOURCE STATUS:** конфігурація зі скриншота: 7,8 ГБ RAM, 4 логічних ядра, D: вільно ~17,95 ГБ; адаптивний резерв RAM 3 % (≈0,23 ГБ), диска 2 GiB, CPU 100 % без обмеження; у момент реального чату вільно 2,66 ГБ RAM, після завантаження моделі — 1,13 ГБ; усі тестові дані й тимчасові файли — всередині кореня NOMAD (`app/` 356 файлів, 123 587 216 Б; `.tmp-01g7/`).
- **FINAL STATUS:** **IMPLEMENTED / READY FOR ACCEPTANCE** (не `ACCEPTED`; рішення за власником NOMAD).
