
[2026-12-25T15:42:23.1822715+02:00] POST-ADVANCED-01G.3 audit start
[2026-12-25T15:53:48+02:00] POST-ADVANCED-01G.3 audit end: перевірки завершено, звіт docs/POST-ADVANCED-01G.3-AUDIT.md.

## 2026-12-25T17:08:34+02:00 — ADVANCED-01G.4

Локальна база знань наповнена та встановлена в portable-збірку. 221 новий документ, 242 системні документи загалом. Перевірено SQLite, пошуковий індекс, CLI, HTTP і Tool Broker. Регресія 437/437 до фінального розширення текстів WIKI, після нього цільові тести 2/2. Звіт docs/ADVANCED-01G.4.md.


## 2026-12-25T17:22:46+02:00 — ADVANCED-01G.4-BROWSER 01G.4.1 start

Переглянуто ТЗ, STATUS, EVENT_LOG, звіт 01G.1 та контракти Web. Створено копію файлів для зміни у .tmp-01g4-browser-1/pre. Мережеві перевірки не виконуються.


## 2026-12-25T17:27:45+02:00 — ADVANCED-01G.4-BROWSER 01G.4.1 end

Оновлено контракти, URL-політику та тести. Команда test з фільтром FullyQualifiedName~Web: 208/208. Копії змінених файлів: .tmp-01g4-browser-1/pre/. Зовнішня мережа не перевірялася. Звіт docs/ADVANCED-01G.4-BROWSER.md. Наступні підетапи залишаються.


## 2026-12-25T17:33:40+02:00 — ADVANCED-01G.4-BROWSER 01G.4.2 start

Переглянуто ТЗ і чинний транспорт. Створено копії файлів у .tmp-01g4-browser-2/pre. Зовнішні мережеві перевірки не виконуються.


## 2026-12-25T17:40:39+02:00 — ADVANCED-01G.4-BROWSER 01G.4.2 end

Додано HEAD, заголовки відповіді та статус HTTP у помилках. Release build успішний, вебтести 224/224. Зовнішня мережа не використовувалася. 01G.4.3 не розпочато. Звіт docs/ADVANCED-01G.4-BROWSER.md.

## 2026-12-25T17:51:06+02:00 — ADVANCED-01G.4-BROWSER 01G.4.3 start

Переглянуто ТЗ, WebTextExtractor, контракти та інтеграцію web.fetch. PRE-копії створено в .tmp-01g4-browser-3/pre. Зовнішні запити не виконуються.


## 2026-12-26T10:27:54+02:00 — ADVANCED-01G.4-BROWSER 01G.4.3 end

Підключено статичний HTML extraction. Release build успішний, вебтести 234/234. Зовнішня мережа не використовувалася. 01G.4.4 не розпочато. Звіт docs/ADVANCED-01G.4-BROWSER.md.

## 2026-12-26T10:36:28+02:00 — ADVANCED-01G.4.4 start

Переглянуто ТЗ, NEQCS та попередній звіт. PRE-копії в .tmp-01g4-browser-4/pre/. Вільний простір кореневого диска D: приблизно 18,1 GiB. Зовнішня мережа не використовується.


## 2026-12-26T10:48:40+02:00 — ADVANCED-01G.4.4 end

Навігацію та кеш реалізовано. Release build PASS. Цільові запуски 5/5, 235/239 і після виправлень 9/9. Тайм-аутів не було. Зовнішня мережа не використовувалася. Звіт docs/ADVANCED-01G.4-BROWSER.md.

## 2026-12-26T11:02:12.3183067+02:00 — ADVANCED-01G.5 start
Analysis of existing Web transport and NEQCS completed. PRE copies: .tmp-01g5/pre. CPU-only static engine selected; BL-83 pinning present in transport.

## 2026-12-26T11:17:32.7768954+02:00 — ADVANCED-01G.5 завершення

Реалізовано статичний Browser Engine, ізольовані сесії, вкладки, cookies, DOM та CLI/API/WEB. PRE-копії .tmp-01g5/pre/. Release build PASS. Тестова команда: помилка компіляції, 245/246 PASS з одним виправленим очікуванням DNS, повторна цільова перевірка 29/29 PASS. Тайм-аутів 0. Запускники перевірено в ізольованому корені після виправлення підготовки стенда. Зовнішній HTTPS NOT VERIFIED. Звіт docs/ADVANCED-01G.5.md. 01G.6 не розпочато.

## 2026-12-26T11:35:49.9056934+02:00 — ADVANCED-01G.6 start
Аналіз Web Search, Browser, Tool Broker, Chat і контексту LLM. PRE-копії в .tmp-01g6/pre/. Зовнішню мережу не запитували.

## 2026-12-26T11:49:02.940156+02:00 — ADVANCED-01G.6 завершення
Інтеграцію CLI/WEB/API реалізовано. Три цільові запуски, фінальний 29/29 PASS, Release build 0/0, синтаксис JavaScript PASS. Реальний HTTPS і LLM NOT VERIFIED. Малих підтверджених дефектів для виправлення не знайдено. Звіт docs/ADVANCED-01G.6.md. 01G.7 не розпочато.

## 2026-12-26T12:05:00+02:00 — ADVANCED-01G.7 start

Прочитано ТЗ, STATUS, EVENT_LOG, звіт 01G.6, конфігурацію та код WebResearch/WebModule. PRE-копії створено в .tmp-01g7/pre/. NOMAD_SEARCH_API_KEY у середовищі не задано (перевірено User/Machine/Process). Вільно RAM ~1,4 ГБ із 7,8 ГБ; D: вільно ~18 ГБ. Зовнішня мережа доступна (api.search.brave.com відповідає 422 без ключа, example.com 200).

## 2026-12-26T12:14:00+02:00 — ADVANCED-01G.7 реальні мережеві перевірки

Release build PASS (0 попереджень, 0 помилок). Створено ізольований корінь .tmp-01g7/real (provider=http, allowNetwork=true, без ключа пошуку, моделі D:/AI Model без копіювання). Реальні перевірки через API: 31/31 PASS (web.status, відмова без ключа, HTTPS example.com/Wikipedia/IANA, redirects, 404/403/429/503, тайм-аут, ліміт розміру, stop Browser Engine, обрив fetch). CLI: /web status/search/open/ask/research/cancel — очікувані відповіді. Реальний пошук Brave — BLOCKED (немає NOMAD_SEARCH_API_KEY).

## 2026-12-26T12:33:00+02:00 — ADVANCED-01G.7 адаптивна політика ресурсів (зміни власника до §8 ТЗ)

За рішенням власника реалізовано адаптивне керування ресурсами: cpuLimitPercent=100 (без штучного обмеження, Job Object лише для завершення дочірніх процесів), ramReservePercent=0 (адаптивний резерв 3 %), diskReserveGb=0 (адаптивний резерв 0,5 % тому, 1–2 GiB). Змінено NomadConfig.cs, ResourcePolicy.cs, AdaptiveResourceManager.cs, LocalAiService.cs, LocalEmbeddingProvider.cs, ToolBrokerService.cs, WebModule.cs, SystemStatusService.cs, config/nomad.json. Робочий nomad.local.json і data/nomad.db не змінювалися.

## 2026-12-26T12:41:00+02:00 — ADVANCED-01G.7 складання, цільові тести, публікація

Release build PASS (0 попереджень, 0 помилок). Цільові xUnit: Web|Browser 252/252 PASS (2 хв 19 с), ResourceAdaptive|Config|LocalAi 39/39 PASS (1 хв 49 с); перевищень 300 с не було. app/ перепубліковано (356 файлів, 119 МБ, без конфігів/БД/логів і тестових токенів).

## 2026-12-26T12:44:00+02:00 — ADVANCED-01G.7 реальна LLM, скасування, повторні реальні перевірки

Ізольований корінь .tmp-01g7/real (порт 8431): реальні перевірки 31/31 PASS на фінальній збірці. Реальна локальна LLM qwen2.5-0.5b-instruct Q4_K_M (D://AI Model, llama.cpp b13368, -ngl 0, -t 4, 127.0.0.1): відповідь за 52,92 с, статус LOADED; адаптивні ресурси: вільно 2,2 ГБ RAM, резерв 3 %, CPU-ліміт 100 % (не активний). Обрив клієнтом під час генерації на 4,06 с: runtime живий, наступний запит 200 за 0,77 с. Реальний пошук Brave — BLOCKED (NOMAD_SEARCH_API_KEY відсутній).

## 2026-12-26T12:48:00+02:00 — ADVANCED-01G.7 портативна перевірка, документація, завершення

Перенесений корінь .tmp-01g7/Портативний корінь 01/NOMAD з новим app/: Start.bat status (корінь Marker, БД v9, API 8433, адаптивні ресурси), Start.bat serve (/health 200, GET / 200, реальний fetch example.com 200 realFetch=true), CLI /web status|search|open|cancel — очікувано; Start-Dev.bat status rc 0; Start.bat status робочого кореня rc 0. Тимчасову копію портативного кореня видалено. Оновлено STATUS.md, BACKLOG.md, docs/MODIFIED_FILES.md, створено docs/ADVANCED-01G.7.md. Статус етапу: PARTIAL / READY FOR ACCEPTANCE (блокер — ключ Brave Search). Приймання не оголошено; наступний підетап не розпочато.

## 2026-12-26T13:07:00+02:00 — усунення застарілих ресурсних обмежень start (попередня сесія)

Прочитано ТЗ «NOMAD AI — усунення застарілих ресурсних обмежень», стандарт Adaptive Environment & Resource Policy і NEQCS. Змінено ResourcePolicy (CPU 100/enforced=false, адаптивні резерви RAM 3 % і диска 1–2 GiB, DetermineProfile → STANDARD, UsedRamGb/CpuLoadPercent), LocalAiService/Contracts, Embedding, SystemStatusService, API/CLI, web/index.html і ResourceAdaptiveTests. Міні-завдання: NO APPLICABLE DEFECTS (BL-79 виправлено в основному завданні).

## 2026-12-26T13:14:00+02:00 — збірка, тести run1, публікація, перший реальний запуск Qwen3.5-0.8B

Release build PASS 0/0, цільовий прогін run1 16/16 PASS (1 м 43 с), app/ перепубліковано. Ізольований корінь .tmp-01g7/qwen (порт 8435): /api/ai/start → LOADED Qwen3.5-0.8B (CPU-only, llama.cpp b13368), /status: STANDARD, lowResource=false, cpuLimitPercent=100, cpuLimitEnforced=false, mechanism=None, ramReservePercent=3, diskReserveGb=2. Процеси зупинено, порт вільний.

## 2026-12-26T13:24:00+02:00 — перевірка конфігурації зі скриншота (симуляція 7,8 ГБ / вільно 1608 МБ)

CLI status у .tmp-01g7/qwen з NOMAD_RESOURCE_SIM_*: STANDARD, RAM 7,8 ГБ (зайнято 6,23, вільно 1,57; адаптивний запас 3 %), CPU без штучного обмеження, том D: 17,95 ГБ вільно. Автотест підтверджує canStart=true для 1608 МБ / 713 МБ за адаптивного резерву і REFUSED за старих 20 %.

## 2026-12-26T13:27:00+02:00 — BL-79: адаптивний резерв диска для FsOps

FilesystemEngineCore.cs: DiskReserveBytes (16 МБ) → DiskReserveBytesFor() на базі ResourcePolicy.EffectiveDiskReserveGb (1–2 GiB або явний resources.diskReserveGb); ArchiveTools.cs і FilesystemEngineTools.cs передають context.Config.Resources.DiskReserveGb. Додано тест Filesystem_DiskReserve_UsesAdaptivePolicy_NotFixed16Mb. Build PASS 0/0 (30,73 с). run2 42/42 PASS (1 м 26 с), run3 63/63 PASS (2 м 34 с), run4 64/64 PASS (2 м 21 с); тайм-аутів 0.

## 2026-12-26T13:30:00+02:00 — публікація app/: інцидент і виправлення

Проміжний `dotnet publish -r win-x64 --no-restore -o app` без `--self-contained true` створив framework-dependent пакет (26 файлів, 13 МБ) і запуск впав з «You must install .NET». Виправлено штатним `tools/build-portable.ps1 -Runtime win-x64 -Output app`: self-contained Release, 356 файлів, 123 587 216 Б, SHA-256 DLL/exe збігаються з Release-збіркою (publish5.log).

## 2026-12-26T13:44:00+02:00 — реальний чат Qwen3.5-0.8B і вимірювання CPU

Ізольований корінь .tmp-01g7/qwen, порт 8435: GET / 200 (290 582 Б) з новими полями RAM/CPU, без LOW_RESOURCE; /status — STANDARD, cpuLimit.enforced=false, mechanism=None, RAM 7,8/5,15/2,66 ГБ, cpuLoad 24,2 %, диск 2 GiB; /api/ai/start — LOADED (оцінка 713 МБ, canStart=true, прогноз залишку 1,13 ГБ); /api/chat — 24,4 с, mode=llm, llmStatus=LOADED, route=LLM, відповідь 193 символи; CPU llama-server: середнє 71,4 %, максимум 100 % усіх ядер, 18/23 замірів >50 %; /api/ai/stop → STOPPED; процесів 0, порт вільний. Робочі config/nomad.json, config/nomad.local.json, data/nomad.db без змін.

## 2026-12-26T18:20:00+02:00 — завдання «усунення застарілих ресурсних обмежень» прийнято й закрито

Власник NOMAD повідомив: «Приймаю, можна закрити завдання NOMAD AI — усунення застарілих ресурсних обмежень». Статус завдання переведено в **ACCEPTED** (рішення власника, 2026-12-26) у `docs/RESOURCE-LEGACY-LIMITS.md`, `STATUS.md`, `BACKLOG.md`. Процесів `nomad`/`llama` немає, порт 8435 вільний; тестові копії `.tmp-01g7/qwen` залишені як доказ (BL-78 — прибирання не виконувалося).

## 2026-12-26T18:05:00+02:00 — доопрацювання: резерв RAM = попередження, не заборона

Власник повернув завдання: 3 % резерву RAM мають бути попередженням, а не забороною; запуск дозволяється, якщо модель уміщується за оцінкою, а фактична помилка завантаження повідомляється. Змінено LocalAiService (BudgetMb = вільна RAM; CheckResources: CanStart лише за фактичної нестачі; пояснення «попередження, не заборона»), AdaptiveResourceManager (FitsWithoutReserve; REFUSED лише коли модель не вміщується без резерву; пояснення відмови з фактичним дефіцитом МБ), LocalEmbeddingProvider і EmbeddingService (резерв — warning), тести ResourceAdaptive. Release build PASS 0/0 (37,03 с, build-reserve-warning.log). Цільові тести: run1 16/17 (хибний assert «запас 20%» замість «запасу 20%»), виправлено; run2 17/17 PASS (1 м 2 с, res-warn-run2.log). Публікація app/ 356 файлів, 123 820 088 Б (publish7.log), DLL = Release. Браузерний сценарій зі скриншота: .tmp-01g7/qwen, порт 8435, NOMAD_RESOURCE_SIM_TOTAL_MB=7987, NOMAD_RESOURCE_SIM_AVAIL_MB=891 → до запуску READY, RAM 7.8/6.93/0.87 GB, оцінка 713 МБ, залишок 178 МБ < 240 МБ (3%), «можна … це попередження, не заборона: запуск дозволено» (browser-warn-before.png); після «Запустити» — LOADED Qwen3.5-0.8B, pid 744, CPU-only, 4 потоки (browser-warn-loaded.png, qwen-warn-status-after.json). Сервер зупинено: процесів 0, порт вільний. Повний набір тестів не повторювався. Статус: IMPLEMENTED / READY FOR ACCEPTANCE.

## 2026-12-26T13:54:00+02:00 — браузерна перевірка на вимогу власника (умови зі скриншота)

Ізольований корінь .tmp-01g7/qwen, порт 8435, NOMAD_RESOURCE_SIM_TOTAL_MB=7987, NOMAD_RESOURCE_SIM_AVAIL_MB=1608; вкладка «AI» у вбудованому браузері OpenCode. До запуску: READY, RAM 7.8/6.23/1.57 GB (1608 МБ із 7987), оцінка 713 МБ, залишиться 895 МБ ≥ адаптивних 240 МБ (3 %), «можна», CPU 100 % без обмеження. Після «Запустити»: LOADED Qwen3.5-0.8B (CPU-only, llama.cpp b13368, потоки 4/4). Виявлено P2-дефект: завантажена модель показувала «Перевірка запуску: не можна — … Запуск скасовано; NOMAD працює в базовому режимі без LLM». Виправлено LocalAiService.CheckResources(..., loadedAndRunning): для запущеної моделі CanStart=true і пояснення «Модель … уже завантажена й працює…». Release build 0/0 (10,52 с), app/ перепубліковано (356 файлів, 123 587 728 Б, publish6.log), цільовий прогін ResourceAdaptive|LocalAi exit 0 (~1 м 6 с, res-browser-fix.log). Повторна браузерна перевірка: «можна» до запуску, після запуску LOADED і «можна — Модель «Qwen3.5-0.8B» уже завантажена й працює…». Скриншоти .tmp-01g7/browser-before.png, browser-loaded.png. Сервер зупинено: процесів 0, порт 8435 вільний. Повний набір тестів не повторювався (вказівка власника).

## 2026-12-26T13:50:00+02:00 — документація і завершення

Створено docs/RESOURCE-LEGACY-LIMITS.md (фінальний звіт NEQCS, 10 полів), оновлено STATUS.md, BACKLOG.md (BL-79 закрито; BL-81/BL-67/BL-78 без змін; DEFERRED — конфігуровані translation/toolBroker/embedding ліміти та -np 1), docs/MODIFIED_FILES.md, docs/NOMAD_DEV_LOG.md, docs/TEST_RESULTS.md, примітка в docs/ADVANCED-01G.7.md. Статус: IMPLEMENTED / READY FOR ACCEPTANCE; ACCEPTED не оголошено. Тестовий корінь .tmp-01g7/qwen залишено для прибирання після приймання (BL-78).

## 2026-12-26T14:45:00+02:00 — GPU-01 (NOMAD AI GPU ENGINE): старт і PRE-копія

Прочитано ТЗ `NOMAD AI GPU ENGINE — PROJECT SPECIFICATION.md` (§23: перший і єдиний етап — GPU-01 Hardware Detection; до завершення GPU-01 не переходити до offloading/benchmark/LLM на GPU). PRE-копії цільових файлів — `.tmp-gpu01/pre/` (`NomadConfig.cs`, `nomad.json`, `ChatService.cs`, `ChatTexts.cs`, `NomadApplication.cs`, `SystemStatusService.cs`). Зафіксовано хеші робочого кореня: `data/nomad.db` `b00fe691…`, `config/nomad.local.json` `fbfeb2b7…`.

## 2026-12-26T14:50:00+02:00 — GPU-01: реалізація

Створено `src/Nomad.Chat/Gpu/` (`GpuContracts.cs`, `GpuDetector.cs`, `GpuTexts.cs`, `GpuModule.cs`): `WindowsRegistryGpuSource` (реєстр `{4d36e968-…}`, без адмінправ), `GpuDetector` (нормалізація PCI ID, таблиця відомих пристроїв/виробників, евристика типу з `TypeSource`, пам'ять `REPORTED`/`UNKNOWN`, `ComputeStatus=UNKNOWN`, наявність бібліотек API — лише факт файлу), `GpuModule` (кеш, журнал `[gpu]`, `system_events`, збереження `GPU/Reports/hardware-*.json`). `NomadConfig.cs`: `GpuEngineConfig` + нормалізація/валідація. `config/nomad.json`: додано `gpuEngine`. `ChatService.cs`: `/gpu info|status|detect|report|help`. `ChatTexts.cs`: рядок `/gpu` у `/help`. `NomadApplication.cs`: `GpuModule Gpu`, виявлення на старті. `SystemStatusService.cs`: компонент `gpu`. `GPU/INFO.md` + каталоги `GPU/`. `tests/Nomad.Tests/GpuTests.cs`: 36 випадків.

## 2026-12-26T14:58:00+02:00 — GPU-01: збірка й тести

Release build `Nomad.slnx --no-restore`: PASS 0/0 (15,91 с; CA1416 усунуто `[SupportedOSPlatform("windows")]`). `GpuTests` run1: 32/36 (4 падіння: мова в режимі Auto для ASCII-аргументів → `GpuCommand` бере `UiLanguage`; читання спільного логу → `ReadShared`; очікування `CPU-only` замість `CPU`). run2: 36/36 PASS (31,1 с, `.tmp-gpu01/test-run2.log`). run3 регресія `GpuTests|ConfigTests|HelpTextTests|ApiIntegrationTests|MinimalChatTests|KnowledgePackTests`: 61/61 PASS (1 м 56 с, `.tmp-gpu01/test-run3-regression.log`). Тайм-аутів 0.

## 2026-12-26T15:05:00+02:00 — GPU-01: публікація й реальний запуск

`app/` перепубліковано self-contained win-x64 Release: 356 файлів, 123 659 400 Б (`.tmp-gpu01/publish.log`), `app/Nomad.Chat.dll` `c19cc7d1…` = Release-збірці. Ізольований корінь `.tmp-gpu01/real` (порт 8451): `/gpu info` → DETECTED, Intel(R) HD Graphics 4600, PCI 8086:0412, INTEGRATED (heuristic:vendor), Intel Haswell (Gen 7.5) — HD 4600 (pci-id-table), драйвер 20.19.15.4531 (9-29-2016), пам'ять 1.00 GB (1073741824 B, HardwareInformation.MemorySize), `OPENCL=PRESENT`, `VULKAN=PRESENT`, `CUDA=ABSENT`, режим CPU, прискорення NOT_IMPLEMENTED; `/gpu status`; `/gpu report` → `GPU/Reports/hardware-20261226-130742-334.json`; журнал `[gpu]` початок/завершення (116 мс)/збереження звіту; `/status` → `gpu: DISABLED`. Exit code 0, процесів 0, порт 8451 вільний. Робочі `data/nomad.db` (`b00fe691…`) і `config/nomad.local.json` (`fbfeb2b7…`) без змін; `config/nomad.json` — лише `gpuEngine` (`eeca6003…`).

## 2026-12-26T15:15:00+02:00 — GPU-01: документація і завершення

Створено `docs/GPU-01.md` (фінальний звіт NEQCS, 10 полів), оновлено `STATUS.md`, `EVENT_LOG.md`, `BACKLOG.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md`. Контрольна збірка Release: PASS 0/0 (4,64 с, `.tmp-gpu01/build.log`). Статус: IMPLEMENTED / READY FOR ACCEPTANCE; `ACCEPTED` не оголошено. GPU-02+ не розпочинався. Тестовий корінь `.tmp-gpu01/real` залишено для прибирання після приймання (BL-78). .NET SDK 10.0.405 — лише інструмент розробки в `C:/Users/bombu/.dotnet/`.

## 2026-12-26T15:23:00+02:00 — GPU-01 прийнято власником; старт GPU-02 (Backend Discovery)

Власник: «Приймаю GPU-01. Продовжуємо.» GPU-01 — ACCEPTED. Прочитано GPU-02 у специфікації (виявлення backend, перевірка API, матриця сумісності, Backend Manager, статуси підтримки; без обов'язкового встановлення компонентів). Міні-завдання: NO APPLICABLE DEFECTS.

## 2026-12-26T15:28:00+02:00 — GPU-02: реалізація

Нові `src/Nomad.Chat/Gpu/GpuBackendContracts.cs` (GpuOperations, GpuApiStatuses, GpuApiDevice, GpuApiProbeOutcome, IGpuApiProbe, GpuBackendInfo, GpuOperationSupport, GpuCompatibilityMatrix, GpuBackendDiscoveryReport), `GpuApiProbes.cs` (CpuBackendProbe, OpenClApiProbe — реальні clGetPlatformIDs/clGetPlatformInfo/clGetDeviceIDs/clGetDeviceInfo; VulkanApiProbe — vkEnumerateInstanceVersion/vkEnumerateInstanceExtensionProperties/vkCreateInstance/vkEnumeratePhysicalDevices/vkGetPhysicalDeviceProperties; CudaApiProbe — nvcuda.dll/cuInit…; SyclApiProbe — лише файли; GpuProbeFacts), `GpuBackendManager.cs` (GpuSupportRules: AVAILABLE→UNSUPPORTED для GPU, CPU-операції; Backend Manager: кеш, ізоляція, вибір CPU, Initialize/Shutdown). Змінено `GpuContracts.cs` (GpuEngineStatus: PreferredBackend/SelectedBackend/BackendSummary), `GpuDetector.cs` (DescribePlatform public), `GpuModule.cs` (GetBackends, GPU/Cache/compatibility-matrix.json, журнал, system_events), `GpuTexts.cs` (Backends/BackendSummary/BackendsLine, Info/Status/Help), `ChatService.cs` (`/gpu backends`, `/gpu detect` + перевірка backend), `SystemStatusService.cs`, `GPU/INFO.md`. Новий `tests/Nomad.Tests/GpuBackendTests.cs` (31 випадок).

## 2026-12-26T15:31:00+02:00 — GPU-02: збірка й тести

Release build `Nomad.slnx --no-restore`: PASS 0/0 (47,68 с). run1 `GpuTests|GpuBackendTests`: 66/67 (1 падіння — очікування тесту матриці: CPU IMAGE/AUDIO/MATH помилково очікувались SUPPORTED; виправлено в тесті), 48,9 с, `.tmp-gpu02/test-run1.log`. run2: 67/67 PASS (34,8 с, `.tmp-gpu02/test-run2.log`). Правка тексту причини («API OpenCL»), rebuild 10,38 с 0/0. run3 регресія `GpuTests|GpuBackendTests|ConfigTests|HelpTextTests|ApiIntegrationTests|MinimalChatTests`: 90/90 PASS (1 м 50 с, `.tmp-gpu02/test-run3-regression.log`). Тайм-аутів 0.

## 2026-12-26T15:36:00+02:00 — GPU-02: публікація й реальний запуск

`app/` перепубліковано self-contained win-x64 Release: 356 файлів, 123 741 596 Б (`.tmp-gpu02/publish.log`), `app/Nomad.Chat.dll` `d69ed7da…` = Release-збірці. Ізольований корінь `.tmp-gpu02/real` (порт 8452, `.tmp-gpu02/real-cli-out.log`, `real-cli-out2.log`, exit 0): `/gpu backends` (193 мс / 118 мс) — CPU=SUPPORTED (API NOT_APPLICABLE); OPENCL=UNSUPPORTED (API AVAILABLE, OpenCL.dll 3.0.6.0, ICD IntelOpenCL64.dll, платформа Intel(R) OpenCL 1.2, пристрої Intel(R) HD Graphics 4600 GPU 1.59 GB / 20 CU та Intel(R) Core(TM) i3-4330TE CPU 7.43 GB / 4 CU); VULKAN=NO_DRIVER (vulkan-1.dll 1.3.300.0, loader 1.3.301, 4 розширення, ICD не зареєстровано, vkCreateInstance → VK_ERROR_INCOMPATIBLE_DRIVER); CUDA=NO_DRIVER (nvcuda.dll відсутня); SYCL=NO_BACKEND; матриця 30 осередків (CPU: LLM/EMBEDDINGS/VECTOR_SEARCH=SUPPORTED, IMAGE/AUDIO/MATH=UNSUPPORTED; OPENCL усі UNSUPPORTED; VULKAN/CUDA усі NO_DRIVER; SYCL усі NO_BACKEND); вибрано CPU (AUTO). `/gpu status`: Backend (запит) AUTO, (вибрано) CPU, Backend: CPU=SUPPORTED, OPENCL=UNSUPPORTED, VULKAN=NO_DRIVER, CUDA=NO_DRIVER, SYCL=NO_BACKEND. Журнал `[gpu]`: початок/завершення перевірки backend, вибір backend, ініціалізація CPU backend, збереження `GPU/Cache/compatibility-matrix.json` (16 263 Б). Процесів 0, порт 8452 вільний. Робочі `data/nomad.db` (`b00fe691…`), `config/nomad.local.json` (`fbfeb2b7…`), `config/nomad.json` (`eeca6003…`) без змін.

## 2026-12-26T15:40:00+02:00 — GPU-02: документація і завершення

Створено `docs/GPU-02.md` (фінальний звіт NEQCS, 10 полів), оновлено `GPU/INFO.md`, `docs/GPU-01.md` (позначка ACCEPTED), `STATUS.md`, `EVENT_LOG.md`, `BACKLOG.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md`. Статус GPU-02: IMPLEMENTED / READY FOR ACCEPTANCE; `ACCEPTED` не оголошено. GPU-03 не розпочинався. Тестові корені `.tmp-gpu01/real`, `.tmp-gpu02/real` залишено до прибирання після приймання (BL-78).

## 2026-12-26T16:20:00+02:00 — GPU-02 прийнято власником; старт GPU-03 (CPU-GPU Execution Mode)

Власник: «Якщо немає критичних зауважень, тоді я приймаю GPU-02. І можеш тоді розпочинати наступний етап — GPU-03: CPU-GPU Execution Mode.» GPU-02 — ACCEPTED (позначку додано в `docs/GPU-02.md`, `GPU/INFO.md`, `STATUS.md`, `BACKLOG.md`). Прочитано GPU-03 у специфікації (§4 режими, §5.6 Fallback Manager, §11.1–11.2 інтеграція, §12 конфігурація, §13.2 CLI). Міні-завдання: NO APPLICABLE DEFECTS.

## 2026-12-26T16:30:00+02:00 — GPU-03: реалізація

Нові `src/Nomad.Chat/Gpu/GpuExecutionContracts.cs` (`GpuExecutionStatuses`, `GpuFallbackCodes` — 12 кодів, `GpuExecutionRequest`, `GpuLaunchParameters`, `GpuExecutionPlan`, `GpuExecutionResult`, `IGpuExecutionHandler`, `GpuFallbackDecision`, `GpuModeChangeResult`) і `GpuExecution.cs` (`GpuExecutionPolicy`, `GpuExecutionPlanner` — режим запит → сесія → конфігурація, CPU/CPU-GPU/GPU/AUTO, вибір GPU backend за матрицею, вибір пристрою, параметри запуску, fallback/відхилення; `GpuExecutionService` — реєстр обробників, план → обробник → результат, тайм-аут GPU-обробника, Fallback Manager під час виконання, журнал `[gpu]` і `system_events`; `GpuCpuDiagnosticHandler`). Змінено `GpuContracts.cs` (`GpuModes.None`, `GpuBackends.None`, `EffectiveModeReasonCode/Reason`, `GpuHandlers`), `GpuBackendContracts.cs` (`GpuOperations.Parse`), `GpuModule.cs` (`SetMode` зі збереженням у `config/nomad.local.json`, `PlanExecution`/`Execute`/`RegisterHandler`, `GetStatus` з плану), `GpuTexts.cs` (`Mode`/`ModeChanged`/`ModeUsage`/`ExecUsage`/`Execution`; оновлені `Status`/`Info`/`Backends`/`Help`), `GpuBackendManager.cs` (формулювання «GPU-04+», «поза обсягом поточного етапу»), `ChatService.cs` (`/gpu mode`, `/gpu exec`), `NomadConfig.cs` (`NomadConfigLoader.SaveGpuEngineMode`), `SystemStatusService.cs`, `GPU/INFO.md`. Новий `tests/Nomad.Tests/GpuExecutionTests.cs` (37 випадків); `GpuBackendTests.cs` — очікування `GPU-04+`.

## 2026-12-26T16:45:00+02:00 — GPU-03: збірка й тести

Release build `Nomad.slnx --no-restore`: PASS 0/0 (перша повна 61,94 с; наступні 0/0). run1 `GpuExecutionTests`: 35/37 (2 падіння — очікування тестів: `/gpu exec` без аргументу та тип пристрою; `/gpu exec` виправлено в `ChatService`), 7 с, `.tmp-gpu03/test-run1.log`. run2 (повтори): 36/37 → 36/37 → 37/37 PASS (очікування AUTO при `enabled=false`; назва операції в перевірці логу), 7 с, `.tmp-gpu03/test-run2.log`. run3 повний набір: зупинено за тайм-аутом 300 с (13 м 23 с, результату немає, `.tmp-gpu03/test-run3-regression.log`) — 1 TIMEOUT. run4 `Gpu*`: 104/104, але збірка не оновила `Nomad.Chat.dll` у `tests/…/bin` (файл зайнятий testhost) — не зараховано. run5 `Gpu*` (чиста збірка): 104/104 PASS (43 с, `.tmp-gpu03/test-run5-gpu.log`). run6 регресія `Gpu|ConfigTests|ApiIntegrationTests|HelpTextTests`: 118/118 PASS (51 с). run7 `MinimalChatTests|RootDiscoveryTests`: 13/13 PASS (1 м 18 с).

## 2026-12-26T17:00:00+02:00 — GPU-03: публікація й реальний запуск

`app/` перепубліковано self-contained win-x64 Release: 356 файлів, 123 816 428 Б (`.tmp-gpu03/publish.log`), `app/Nomad.Chat.dll` `f5999739…`, `app/Nomad.Core.dll` `d744aec8…`, `app/nomad.exe` `470780e8…`. Ізольований корінь `.tmp-gpu03/real` (порт 8453, `.tmp-gpu03/real-cli-out.log`, exit 0): `/gpu mode` — CPU, enabled=false, обробники не зареєстровано; `/gpu mode gpu` — збережено в `config/nomad.local.json`, фактичний CPU (`DISABLED`), попередження про `enabled=false`; `/gpu status` — режим конфігурації GPU, фактичний CPU, «не застосовано (код DISABLED)»; `/gpu exec` — `FALLBACK_OK`, код `DISABLED`, 1 спроба, `cpu-diagnostic`, LLM не запускався; `/gpu exec image` — `REJECTED`, `OPERATION_NOT_ON_CPU`, 0 спроб; `/gpu backends` (132 мс) — CPU=SUPPORTED, OPENCL=UNSUPPORTED (GPU-04+), VULKAN/CUDA=NO_DRIVER, SYCL=NO_BACKEND, матриця збережена; `/gpu mode cpu-gpu` → `auto` → `cpu` — збережено; `/gpu exec llm` — `OK`; помилки аргументів — з підказками; журнал `[gpu]` і `system_events`; `config/nomad.local.json` збережено `api.authToken`, `config/nomad.json` ізольованого кореня = копія базового (лише порт). Процесів 0, порт 8453 у TIME_WAIT (без LISTEN). Робочі `data/nomad.db` (`b00fe691…`), `config/nomad.local.json` (`fbfeb2b7…`), `config/nomad.json` (`eeca6003…`) без змін.

## 2026-12-26T17:10:00+02:00 — GPU-03: документація і завершення

Створено `docs/GPU-03.md` (фінальний звіт NEQCS, 10 полів), оновлено `GPU/INFO.md`, `docs/GPU-02.md` (ACCEPTED), `STATUS.md`, `EVENT_LOG.md`, `BACKLOG.md` (BL-87 оновлено; BL-93, BL-94 нові; BL-78 +`.tmp-gpu03`), `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`, `docs/TEST_RESULTS.md`. Статус GPU-03: IMPLEMENTED / READY FOR ACCEPTANCE; `ACCEPTED` не оголошено. GPU-04 не розпочинався. Тестові корені `.tmp-gpu01`, `.tmp-gpu02`, `.tmp-gpu03` залишено до прибирання після приймання (BL-78).

## 2026-12-27T10:30:00+02:00 - GPU-03: приймання власником; GPU-04 start

Власник прийняв GPU-03 (2026-12-27: «GPU-03 приймаю. Продовжуй GPU-04»). Приймання зафіксовано в docs/GPU-03.md, GPU/INFO.md, STATUS.md, BACKLOG.md. Розпочато GPU-04: LLM GPU Offloading (контракти Nomad.Ai, GpuLlmOffload, GpuModule.PlanLlmLaunch, LlamaServerProcess.BuildArguments, LocalAiService, kvCacheType, тести GpuOffloadTests).

## 2026-12-27T11:00:00+02:00 - GPU-04 end

Завершено GPU-04 (IMPLEMENTED / READY FOR ACCEPTANCE; рішення за власником). Release build 0/0; GpuOffloadTests (19) + Gpu*/LocalAiTests 132/132 PASS; app/ перепубліковано (356 файлів, 123 905 684 Б); реальний CLI у .tmp-gpu04/real з --root: GPU виявлено, сумісний GPU-runtime llama.cpp відсутній → LLM GPU offload: не знайдено, фактичний CPU. Реальний GPU-offload — UNVERIFIED (BL-96). Інцидент запуску без --root у основному корені: config/nomad.local.json відновлено з PRE-копії (fbfeb2b7…), 6 службових system_events видалено (BL-95). Звіт docs/GPU-04.md.
## 2026-12-27T11:30:00+02:00 - GPU-04: приймання власником

Власник прийняв GPU-04 (2026-12-27: «GPU-04: LLM GPU Offloading приймаю. Продовжувати завдання поки не потрібно»). Приймання зафіксовано в docs/GPU-04.md, GPU/INFO.md, STATUS.md, BACKLOG.md, docs/TEST_RESULTS.md. GPU-05…GPU-10 не розпочинати до окремого розпорядження власника.

## 2026-12-27T10:20:00+02:00 - CLI-CHAT-01 start

Прочитано ТЗ CLI-CHAT-01 (CONVERSATION ROLE & PROMPT FORMATTING). Перевірено git: гілка main синхронізована з origin/main, `git pull --ff-only` — already up to date. Міні-завдання: NO APPLICABLE DEFECTS. Знайдено єдине запрошення `src/Nomad.Cli/Program.cs:198` (`nomad> `) і єдиний шлях відповідей `CliRenderer.PrintAssistantReply` (`NOMAD> `). Колізій з іншими ШІ немає.

## 2026-12-27T10:35:00+02:00 - CLI-CHAT-01 end

Змінено `Program.cs` (запрошення `CliRenderer.UserPrompt`) і `CliRenderer.cs` (`UserPrompt = "Ви> "`, `AssistantPrefix = "NOMAD> "`, `PrintAssistantReply` через константу); оновлено приклади `docs/TOOL_BROKER.md`. Release build `Nomad.slnx -c Release --no-restore`: PASS 0/0 (9,2 с). Цільові xUnit `MinimalChatTests|HelpTextTests`: 15/15 PASS (53 с). `app/` перепубліковано self-contained win-x64 (356 файлів, 123 908 308 Б). Реальний запуск `app/nomad.exe --root .tmp-cli-chat-01/…` (ізольовані корені, порти 8461/8462): сценарії 1–8 ТЗ підтверджено — базові відповіді, арифметика, можливості, база знань (`Що таке цикл?`, `Why use unit tests?`), локальна LLM Qwen3.5-0.8B, багаторядкова відповідь, fallback після помилки LLM (MANUAL без моделі → базова відповідь + `[LlmNotice]`), команди `/status`, `/search`, `/ai models`, `/gpu status`, українська й англійська. Старого `nomad>` у виводах 0; `Ви>` лише як запрошення, `NOMAD>` лише перед відповідями. Робочі `config/` і `data/` не змінювалися. Статус: IMPLEMENTED / READY FOR ACCEPTANCE; `ACCEPTED` не оголошено. Звіт: `docs/CLI-CHAT-01.md`.

## 2026-12-27T11:00:00+02:00 - CLI-CHAT-01: приймання власником

Власник прийняв CLI-CHAT-01 (2026-12-27: «Приймаю»). Приймання зафіксовано в `docs/CLI-CHAT-01.md`, `STATUS.md`, `BACKLOG.md`, `docs/TEST_RESULTS.md`. Статус CLI-CHAT-01: **ACCEPTED власником**. Наступні виправлення чи підетапи не розпочинати без окремого розпорядження власника. BL-97 (інтерактивний ручний ввід Windows Terminal/CMD, UNVERIFIED) залишається відкритим некритичним пунктом.

## 2026-12-27T12:00:00+02:00 - CHAT-DIAG-01 start

Прочитано ТЗ CHAT-DIAG-01 (NOMAD CHAT DIAGNOSTICS & REPAIR), перевірено скріншот `Снимок.JPG` (відповідь `Доступно зараз:` на `Привіт! Ти хто?`). Міні-завдання: NO APPLICABLE DEFECTS (BL-97, BL-78 — не діючі дефекти поточного модуля). Аналіз: `ChatService.BaseReply`/`IsDeterministicIntent` містили дві копії евристик; `IsCapabilitiesIntent` через `IdentityIntentRegex` поглинав питання ідентичності; `IsGreeting` спрацьовував лише для повідомлення, що цілком є привітанням. Відтворено на `app/nomad.exe --root .tmp-chat-diag-01/repro` (`.tmp-chat-diag-01/repro-out.log`): `Привіт! Ти хто?` → `Доступно зараз:` + повний каталог.

## 2026-12-27T12:45:00+02:00 - CHAT-DIAG-01 end

Реалізовано: новий `src/Nomad.Chat/ChatIntentClassifier.cs` (єдиний класифікатор локальних намірів: поділ на речення, явні пріоритети, uk/ru/en, регістр/пробіли/пунктуація/розмовні формулювання; інтенти greeting, identity, capabilities, help, help_offer, thanks, farewell, apology, confirm, negate, repeat, version, model, status, arithmetic, time, memory_refusal, memory_recall, clarify); `ChatService.IsDeterministicIntent` делегує класифікатору, `BaseReply` — `switch` за наміром, старі таблиці/regex/хелпери видалено; `ChatTexts` — підключено `Greeting(lang, llmStatus)`, `Identity(lang, greeted)`, `Apology`, `HelpOffer`, `UnknownAnswer(query, lang, llmStatus)`; `Orchestrator` — `identity` → `SystemInfo`, `apology`/`help_offer` → `BaseReply`, розширено `SystemQueryRegex`; `Fix21Tests` оновлено (інтент `identity`, маршрут `SystemInfo`); новий `tests/Nomad.Tests/ChatDiag01Tests.cs`. Release build 0/0. xUnit (тайм-аут 300 с): run1 TIMEOUT (300 с, тестовий прогін; мовні варіації перероблено на один Fact); run2 `ChatDiag01Tests` 95/95 PASS (45 с); run3 `Fix21Tests|HelpTextTests|BuiltInWebChatHelpTests|Stabilization01Tests` 48/48 PASS (2 м 35 с); run4 `MinimalChatTests` 8/9 (1 падіння очікування `What is NOMAD? Tell me about your capabilities` → виправлено пріоритет `capabilities` > `identity`); run5 `MinimalChatTests|ChatDiag01Tests.Classifier` 99/99 PASS (56 с); run6 `ChatDiag01Tests|Fix21Tests|HelpTextTests|Stabilization01Tests` 140/140 PASS (3 м 12 с); run7 `OrchestratorTests|ApiIntegrationTests|TranslationTests` 87/87 PASS (1 м 54 с). `app/` перепубліковано self-contained win-x64 Release (356 файлів, 123 936 312 Б). Реальний CLI без LLM (`.tmp-chat-diag-01/real`, порт 8472, `LLM: NOT CONFIGURED`): усі 10 рядків таблиці ТЗ, `/help`, `/capabilities`, uk/en, `Вибач.`, `Ні, не потрібно.`, `Так, добре.` — PASS; `Привіт! Ти хто?` → коротка ідентичність без каталогу. Реальний CLI з локальною Qwen3.5-0.8B (`.tmp-chat-diag-01/real-llm`, порт 8473, `LLM: READY`): локальні інтенти `base`, складний запит → LLM, `/ai stop` зупинив процес; залишкових процесів немає. Створено `docs/CHAT-DIAG-01.md`; оновлено `STATUS.md`, `BACKLOG.md` (BL-78, BL-97, BL-98), `EVENT_LOG.md`, `docs/TEST_RESULTS.md`, `docs/RESPONSE_ROUTING.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`. Статус: IMPLEMENTED / READY FOR ACCEPTANCE; `ACCEPTED` не оголошено.

## 2026-12-27T14:25:00+02:00 - GPU-05 start

Прочитано ТЗ GPU-05 (Hardware Benchmark, §9, §17). Перевірено git: гілка main синхронізована з origin/main. GPU-04 ACCEPTED; власник розпорядився продовжити («Перевір статус виконання. Та продовжи його»). Міні-завдання: BL-99 (виявлено: `/gpu info` жорстко показував «фактично CPU»/`NOT_IMPLEMENTED` — виправлено через `GpuTexts.Info(..., GpuEngineStatus)`), BL-78/BL-93/BL-94/BL-95 ураховано. Рішення: benchmark лише вручну (`/gpu benchmark run [модель]`), ніколи при старті; окремі `GpuBenchmarkPlanner`/`GpuBenchmarkService`/`LlamaGpuBenchmarkProbe`; кандидат CPU-GPU планується в копії політики (`Enabled=true`, `CpuFallback=true`) без зміни конфігурації; профіль `GPU/Profiles/benchmark-<key>.json` (SHA-256 від 9 компонентів), звіт `GPU/Benchmarks/benchmark-*.json` (останні 20); рекомендація `CPU-GPU` лише якщо виміряно, стабільно (розкид ≤25 %) і швидше.

## 2026-12-27T14:45:00+02:00 - GPU-05 end

Реалізовано GPU-05: `src/Nomad.Chat/Gpu/GpuBenchmark.cs` (статуси, запити/виміри/звіт/профіль/подання, `GpuBenchmarkPlanner`, `GpuBenchmarkService`, `LlamaGpuBenchmarkProbe`), інтеграція в `GpuModule` (`RunBenchmarkAsync`, `GetBenchmark`, `PlanBenchmarkCandidate`, подія `system_events` `source=benchmark`), `GpuTexts` (`Info` з фактичним станом — BL-99, `BenchmarkView`, `BenchmarkReport`, `BenchmarkUsage`, тексти GPU-01–05), `ChatService` (`/gpu benchmark [run] [модель]`), `SystemStatusService`, `NomadConfig`/`config/nomad.json` (`benchmarkContextSize=512`, `benchmarkRuns=2`, `benchmarkMaxTokens=32`), `LlamaRuntime.cs` (`LineObserver`, `WorkingSetBytes`, `PeakWorkingSetBytes`, `--verbose`). Новий `tests/Nomad.Tests/GpuBenchmarkTests.cs` (15); оновлено `GpuExecutionTests`/`GpuTests`. Release build 0/0. Цільові xUnit (тайм-аут 300 с): run1 `Gpu*` 141/142 (1 падіння очікування тесту — виправлено), run2 `GpuBenchmarkTests` 15/15 PASS (6 с), run3 `Gpu*|ConfigTests|LocalAiTests` 154/154 PASS (1 м 4 с); 0 TIMEOUT. `app/` перепубліковано self-contained win-x64 Release (356 файлів, 124 105 208 Б). Реальний запуск `app/nomad.exe --root .tmp-gpu05/real` (порт 8455, `enabled=true`, `mode=GPU`, junction `models`/`engines`): `/gpu benchmark run` → `PASS` (7145 мс); CPU `PASS` — завантаження 2117 мс, TTFT 191 мс, промпт 40.2 tok/s (4 ток), генерація 26.1 tok/s (32 ток), RAM 876.3 МБ, VRAM не застосовується, `STABLE` 2/2 (25.06, 27.08 tok/s); CPU-GPU `SKIPPED (GPU_RUNTIME_NOT_COMPATIBLE)`; рекомендовано `CPU`; збережено `GPU/Benchmarks/benchmark-20261227-124106-067.json` і `GPU/Profiles/benchmark-c6da2e09….json`; `/gpu benchmark` — профіль актуальний; `/gpu status` — рекомендований режим і підсумок benchmark; `/gpu help` — GPU-01–05. Залишкових процесів немає; `data/nomad.db`, `config/nomad.local.json`, `config/nomad.json` основного кореня без змін (SHA-256 збігаються). Реальний CPU-GPU-вимір — UNVERIFIED (BL-96). Створено `docs/GPU-05.md`; оновлено `STATUS.md`, `BACKLOG.md` (GPU-05, BL-78, BL-87, BL-93…BL-96, BL-99, BL-100), `GPU/INFO.md`, `docs/TEST_RESULTS.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`. Статус: IMPLEMENTED / READY FOR ACCEPTANCE; `ACCEPTED` не оголошено.

## 2026-12-27T15:12:00+02:00 - GPU-05: приймання власником; старт GPU-06

Власник прийняв GPU-05 (2026-12-27: «Мій вердикт: реалізація відповідає заявленому обсягу GPU-05. Обмеження реального GPU-тестування чесно задокументовані. BL-100 варто залишити відкритим некритичним пунктом або усунути окремим точковим виправленням. Моє рішення ACCEPTED. GPU-06 можемо розпочинати.»). Приймання зафіксовано в `docs/GPU-05.md`, `GPU/INFO.md`, `STATUS.md`, `BACKLOG.md`, `docs/TEST_RESULTS.md`. BL-100 залишено відкритим некритичним пунктом. Розпочато GPU-06 (Adaptive GPU Scheduler).

## 2026-12-27T16:00:00+02:00 - GPU-06: реалізація і перевірка

Продовжено незавершену реалізацію GPU-06. Додано `GpuScheduler` (freshness/model/quantization/benchmark gain threshold), `autoMinGainPercent` (0–100, типовий 5), `/gpu scheduler [модель]`, журналювання та відображення останнього рішення в статусі. GPU-04 лишається фінальною перевіркою backend/runtime/пам'яті. Виправлено fail-open: помилка перевірки свіжості тепер вважає профіль застарілим, і AUTO обирає CPU. Нові `GpuSchedulerTests` — 4. Release build PASS 0/0; цільові `GpuSchedulerTests|GpuExecutionTests|GpuOffloadTests|GpuBenchmarkTests` — 79/79 PASS (13 с). Реальне GPU-виконання UNVERIFIED (немає сумісного GPU-runtime, BL-96); BL-100 лишено відкритим; додано BL-101. Статус IMPLEMENTED / READY FOR ACCEPTANCE; приймання за власником.

## 2026-12-27T17:20:00+02:00 - GPU-06: Vulkan runtime, реальний benchmark GT 710

Власник повідомив, що розпакував Windows Vulkan llama.cpp у `engines/llama.cpp/windows-vulkan`. Перевірено `llama-server --list-devices`: `Vulkan0: NVIDIA GeForce GT 710`, близько 2007 MiB загалом/1706 MiB вільно. У `config/nomad.local.json` увімкнено GPU ENGINE і встановлено `mode=AUTO`; базовий `config/nomad.json` не змінювався. Перший benchmark пропустив GPU через невідому пам'ять Vulkan. Виправлено GPU-04: для невідомої пам'яті обраного API пам'ять береться з іншого API лише при збігу назви карти й сумісному відомому vendor; додається діагностика. Новий тест підтвердив це правило. Benchmark PASS: Qwen3.5-0.8B Q4_K_M, CPU 25.8 tok/s; Vulkan 5.8 tok/s, 24/24 шарів, VRAM 599.8 MB, STABLE 2/2; рекомендовано CPU. `/gpu scheduler` → AUTO_PROFILE_CPU. Фінальний Release build 0/0; `Gpu*|ConfigTests` — 159/159 PASS (32 с). BL-96 закрито; BL-101 (реальний OOM/аварійний fallback) лишено відкритим. Runtime і згенеровані локальні звіти/профілі не додаються до Git.

## 2026-12-28T12:00:00+02:00 - GPU-10: приймання власником

Власник прийняв GPU-10 (**ACCEPTED**); усі етапи **GPU-01–GPU-10** прийнято. Пункти BACKLOG **BL-104**, **BL-103**, **BL-102**, **BL-101**, **BL-100**, **BL-78** залишено відкритими без примусового закриття. Нові GPU-етапи, інтеграція медіа-рушіїв та реалізація інших відкритих пунктів заморожені до окремого розпорядження власника. Після приймання `.tmp-gpu10` видалено: перед видаленням перевірено 184 записи, 0 reparse points/junction, лише службові логи та ізольований тестовий корінь (робочих даних немає), залишкових процесів `nomad.exe`/`llama-server.exe` немає. Оновлено `STATUS.md`, `BACKLOG.md`, `GPU/INFO.md`, `docs/GPU-10.md`.

## 2026-12-28T09:30:00+02:00 - GPU-10: реалізація і перевірка

Розпочато GPU-10 (GPU ENGINE Stabilization, ТЗ §17) на розпорядження власника після GPU-09 ACCEPTED. Міні-завдання: BL-105 (P3) виправлено — `GpuTexts.Media` не додає повторний суфікс «(не реалізовано)» до `CandidateGpuPath`; BL-78 — безпечно прибрано `.tmp-gpu01`…`.tmp-gpu05`, `.tmp-gpu07`…`.tmp-gpu09` (0 reparse points/junction; ≈1,56 ГБ), `.tmp-gpu10` залишено до приймання; BL-101/BL-103 `UNVERIFIED`. Оновлено тексти GPU-01–10 у `GpuTexts`/`SystemStatusService`/`ChatService` (uk/ru/en, `/gpu help|status|backends|mode|info`, `/status`), додано `TryWriteReport` та ізоляцію винятків `/status`, `/gpu`, `SetMode`, `SaveMatrixCache`; `.gitignore` — runtime-дані GPU й `engines/llama.cpp/windows-*/`; новий `GpuStabilizationTests` (5). Release build PASS 0/0; цільові xUnit (2 прогони, 0 TIMEOUT): 246/248 → **248/248 PASS** (43 с). `app/` перепубліковано (356 файлів, 124 335 112 Б). Реальний запуск (1) `app/nomad.exe --root .tmp-gpu10/real` (порт 8462, `enabled=true`, `mode=GPU`, `RootSource=Explicit`, копія `engines/llama.cpp`, без junction): AMD Radeon Vega 3 + NVIDIA GT 710; API OPENCL/VULKAN/CUDA=AVAILABLE, матриця NOMAD — UNSUPPORTED → фактичний режим `CPU` (`NO_GPU_BACKEND`, CPU-only fallback); `/gpu status` GPU-01–10, `/gpu media` 12 × `NOT_IMPLEMENTED` без дублювання, `/gpu media report` → `GPU/Reports/media-20261228-072403-842.json` (36 351 Б), `/gpu legacy` (GT 710 CONFIRMED за виміром GPU-06, Vega 3 UNVERIFIED), `/gpu knowledge` (CPU, embedding NOT_CONFIGURED), `/status` (`gpu: LIMITED`, GPU-01–10); журнал `[gpu]`; `system_events`: `gpu-engine` 2, `media` 3, `legacy` 1, `knowledge` 1; процесів 0; хеші `data/nomad.db`, `config/nomad.json`, `config/nomad.local.json` основного кореня без змін. Статус: **READY FOR ACCEPTANCE**; `ACCEPTED` не оголошено. Звіт — `docs/GPU-10.md`.

## 2026-12-27T17:30:00+02:00 - GPU-06: приймання власником

Власник прийняв GPU-06: «Критичних зауважень до представленого обсягу реалізації не бачу». BL-101 лишено відкритим і некритичним, він не блокує приймання. GPU-07 не розпочинати до окремого розпорядження власника. Приймання зафіксовано в `docs/GPU-06.md`, `STATUS.md`, `GPU/INFO.md`, `BACKLOG.md` і цьому журналі.

## 2026-12-28T14:50:00+02:00 - Wave 1: приймання власником

Власник прийняв Wave 1 (**ACCEPTED**): «Приймаю. Тести й виправлення іншим разом.» Код не змінювався (коміт `09faf99`); історія GPU-01–GPU-10 без змін, `stash@{0}` збережено. Цільова збірка `dotnet build Nomad.slnx --no-restore` — PASS (6 проєктів, 0 помилок / 0 попереджень, 24,96 с). Тести, виправлення, реальні GPU-прогони та p95 — `DEFERRED` / `UNVERIFIED` (окреме завдання). Оновлено `STATUS.md`, `EVENT_LOG.md`.

## 2026-12-28T16:16:00+02:00 - Agent Engine Wave 2: приймання власником

Власник прийняв Wave 2 (**ACCEPTED**): «Приймаю.» Код не змінювався (коміт `0322cae`). Реалізовано керований послідовний цикл виконання кроків плану (MANAGED EXECUTION LOOP) поверх наявних `TaskPlannerService` і `ToolBrokerService`; схема SQLite лишилася v10, політики безпеки не змінювалися, фоновий автозапуск відсутній. Перевірка: `dotnet build Nomad.slnx --no-restore` — PASS (0/0); цільові тести: 21/21 PASS (`AgentExecutionLoopTests` + `AgentFoundationTests`, 1,79 хв) і 26/26 PASS (`TaskPlannerTests` + `ToolBrokerTests`, 4 хв 31 с); 0 TIMEOUT. Міні-завдання: BL-81 `DEFERRED` (Wave 4), `NO APPLICABLE DEFECTS`. Оновлено `STATUS.md`, `EVENT_LOG.md`.

## 2026-12-29T12:00:00+02:00 - Agent Engine Wave 3: Verification & Recovery (IMPLEMENTED / READY FOR OWNER REVIEW)

Реалізовано NOMAD AI AGENT ENGINE — WAVE 3 (VERIFICATION & RECOVERY) поверх наявних `TaskPlannerService`, `ToolBrokerService`, `AgentFoundationService` (без другого Orchestrator/ToolBroker/LLM Runtime/RBAC; політики безпеки `allowShell=false`, `allowExternalExecutables=false`, `allowPerception=false` не змінювалися; фоновий автозапуск відсутній). Адитивна міграція SQLite **v11** (`agent_verifications`, `agent_checkpoints`, `agent_rollbacks`; таблиці v9/v10 не змінювалися). Явний VERIFY інтегровано в цикл Wave 2: `RUNNING → VERIFYING → VERIFIED / UNVERIFIED / VERIFICATION_FAILED`; `VERIFIED`/`UNVERIFIED` (без неоднозначності) → `SUCCEEDED`, наступний крок або `COMPLETED`; `VERIFICATION_FAILED` (артефакт відсутній/не збігається) → спроба `FAILED` (`AGENT_VERIFICATION_FAILED`), крок повторно відкрито, запуск `FAILED` (`verification_failed:<reason>`); неоднозначна перевірка (часткові зміни / помилка перевірки) → спроба `UNKNOWN_OUTCOME`, запуск `RECONCILIATION_REQUIRED` без автопоновлення. Підтримка артефактів: `filesystem.write_text` (існування, розмір, UTF-8 вміст, SHA-256), `filesystem.mkdir`, `filesystem.copy`, `filesystem.trash`, `filesystem.restore`; `dryRun` та невідомі інструменти → `UNVERIFIED` із причиною. Контрольні точки з `CheckpointHash` (SHA-256), журналюванням у `INomadLog`/`system_events`, читанням останньої валідної з пропуском пошкоджених. Контрольоване відновлення: `PAUSED → READY` (`ResumeFromCheckpoint`), `READY` → підтвердження; `RECONCILIATION_REQUIRED` і `VERIFYING` → відмова без автопоновлення; `PAUSED` більше не виконує кроків автоматично. Відкати: `ROLLBACK_SUPPORTED` / `NOT_SUPPORTED` / `PARTIAL` / `ROLLED_BACK` / `ROLLBACK_FAILED`; створені файли й папки переміщуються в кошик NOMAD (`tool_trash`), `filesystem.trash` відновлюється на оригінальний шлях, перезапис/невідомі інструменти → `NOT_SUPPORTED`, змінений після кроку артефакт → `PARTIAL`, зниклий → `ROLLBACK_FAILED`, повторний виклик ідемпотентний. Перевірка: `dotnet build Nomad.slnx --no-restore` — PASS (0 помилок / 0 попереджень); цільові прогони: 3 (10 + 31, з них 1 прогон з невдачею через тестові очікування, виправлено; 31/31 PASS, 42 с); 0 TIMEOUT. Міні-завдання: BL-81 — `DEFERRED` (Wave 4), `NO APPLICABLE DEFECTS`; BL-95 дотримано (усі запуски лише в ізольованих `TestWorkspace`, робочі `data/nomad.db` і `config/nomad.local.json` не зачіпались). Статус: **IMPLEMENTED / READY FOR OWNER REVIEW** (ACCEPTED не оголошено). Оновлено `STATUS.md`, `EVENT_LOG.md`.

## 2026-12-29T12:30:00+02:00 - Agent Engine Wave 3: приймання власником (ACCEPTED)

Власник прийняв Wave 3 (**ACCEPTED**): «Якщо за git show --stat 0251697 немає зайвих артефактів (копій БД/секретів/збірок), Wave 3 можна приймати (ACCEPTED)». Перевірено: `git show --stat 0251697` — 18 файлів, лише `.md` і `.cs` (код, тести, `STATUS.md`, `EVENT_LOG.md`); копій БД, секретів, збірок чи інших артефактів немає. Умову виконано; Wave 3 (коміт `0251697`) прийнято. Оновлено `STATUS.md`, `EVENT_LOG.md`.
