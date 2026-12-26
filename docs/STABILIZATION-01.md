# NOMAD ВІ 2.1 — STABILIZATION-01: звіт про виконання

**Етап:** `STABILIZATION-01` — Runtime, WEB Interface & Response Routing Repair (стабілізація вже реалізованих можливостей; нових рушіїв не додано)
**Специфікація:** `G:\NOMAD AI CHAT\NOMAD STABILIZATION-01_v2_updated.txt`
**Робочий каталог:** `G:\NOMAD AI CHAT\NOMAD`
**Версія / ревізія / етап у застосунку:** `2.1.0` · `EMBEDDING-01` · `EMBEDDING` (без зміни; етап у коді не перейменовувався)
**Схема БД:** код і міграції — **v9** (наявні до етапу, з PRE-копії); робоча `data\nomad.db` — **v8** (відновлена з резервної копії, див. §9)
**Дата звіту:** 2026-12-22 (UTC+02:00)
**Статус:** **IMPLEMENTED / READY FOR ACCEPTANCE**

**Короткі документи:** результати перевірок — `docs/TEST_RESULTS.md`; перелік файлів — `docs/MODIFIED_FILES.md`; браузерна перевірка — `docs/WEB_BROWSER_TEST.md`; маршрутизація й діагностика — `docs/RESPONSE_ROUTING.md`; журнал розробки — `docs/NOMAD_DEV_LOG.md`; помилки розробки — `docs/ERRORS-DEV.md`; помилки часу роботи — `docs/ERRORS.md`; залишкові питання — `BACKLOG.md`; короткий запис у `docs/REPORT.md`.

---

## 1. Підсумок для власника

- Обидва лаунчери (`Start.bat`, `Start-Dev.bat`) запускають CLI і локальний WEB/API, друкують фактичну адресу `http://127.0.0.1:8420/`, не відкривають браузер автоматично, не показують меню режимів. `/exit` завершує NOMAD і сервер (код виходу 0, порт звільняється), не закриваючи вкладку браузера.
- `Start-Dev.bat` більше не закривається миттєво: перевіряє наявність вихідного коду й `.NET SDK` (`NOMAD_DOTNET` → `PATH` → `..\NOMAD-DEV-RUNTIME\dotnet\dotnet.exe` → `.dotnet\dotnet.exe`), показує зрозуміле повідомлення, пише журнал `data\logs\launcher-dev-error.log` і робить `pause` при запуску подвійним кліком. `Start.bat` аналогічно пише `data\logs\launcher-error.log`.
- Реальний WEB перевірено в реальному браузері (вбудований Chromium OpenCode): усі 9 наявних вкладок відкриваються, два чати створюються, повідомлення/відповіді/історія/перемикання/оновлення сторінки працюють, порожнє введення й подвійне натискання обробляються, помилка API (HTTP 400) показується зрозуміло, Console чистий (крім очікуваного браузерного запису про навмисний 400), Network — 200/204. Деталі — `docs/WEB_BROWSER_TEST.md`.
- CLI приймає UA/RU/EN, порожній рядок ігнорує, EOF завершує роботу з кодом 0, один запит = одна відповідь. Самодіалог, цикли, дублювання, порожній успіх, службові токени й stack trace не відтворено — **NOT REPRODUCED** (не «FIXED»). Сирий JSON у відповідях інструментів Tool Broker залишився як некритичний залишок (BL-69).
- Швидкі відповіді (привітання, ідентичність, можливості, `/help`, `/info`, версія, статус, модель, інструменти, подяка) обробляються без LLM/GGUF/llama-server/мережі, мовою запиту UA/RU/EN, з реальних реєстрів/стану. «Створи папку Привіт» → `TOOL_BROKER` (запит на підтвердження), «Переклади слово Привіт» → `TRANSLATION`, складне запитання не підміняється шаблоном.
- Реальна LLM (`qwen2.5-0.5b-instruct-q4_k_m.gguf`, llama.cpp build 11081) перевірена на ізольованій копії: до першого складного запиту llama-server не запускався; перший запит підняв один сервер (11,07 с), другий використав той самий процес (0,565 с), швидка відповідь після LLM не перезапускала сервер (0,042 с), `/exit` зупинив і NOMAD, і llama-server. RAM/час: див. §7.
- Збірка Release: **0 попереджень, 0 помилок**. Тести: **193/193 пройдено, 0 провалено, 0 пропущено** (1 м 26 с), включно з новим регресійним тестом; portable `app\` перепубліковано (356 файлів, 122 694 948 байт).
- Робоча БД після інциденту відновлена до чистої v8 з резервної копії (1 розмова, 2 повідомлення, 21 документ, 8 чернеток пам'яті; логічно ідентична PRE-копії); реальна `config\nomad.local.json` не змінювалася (ідентична PRE-копії). Критичних залишкових дефектів немає.
- Помічені некритичні залишки внесено в `BACKLOG.md` (BL-69…BL-73); для роботи LLM на реальному корені власнику треба виправити застарілі шляхи в локальному конфізі (BL-71).

---

## 2. Резервна копія та безпека

| Параметр | Значення |
|---|---|
| Резервна копія PRE | `G:\NOMAD AI CHAT\BACKUPS\STABILIZATION-01-PRE-20261222-0034\NOMAD_STABILIZATION-01-PRE.zip` |
| Створено | 2026-12-22T00:34:18+02:00 |
| Версія | 2.1.0 |
| Файлів / розмір | 218 файлів; 6 636 391 байт без стиснення; архів 1 606 253 байт |
| Виключення | `*/bin/*`, `*/obj/*`, `app/` (portable-вивід, відновлюється збіркою) |
| SHA-256 архіву | `c94e07b6a4cc085f1dbe739cac927e22d81ff2cbd0663b805519b4ac5f4383da` |
| Розпакований базовий стан | `.tmp-stab01\backup` (не змінювався; використаний для порівняння) |

Старі резервні копії не чіпалися. Робоча БД, історія, пам'ять, KB, моделі, дозволи й локальна конфігурація не змінювалися навмисно; усі функціональні перевірки виконувалися на ізольованих копіях кореня (`.tmp-stab01\accept`, `.tmp-stab01\real-llm`, `.tmp-stab01\Кирилиця Тест 2`, `.tmp-stab01\eof-test` — усі тимчасові копії видалено). Авторизація, loopback, підтвердження Tool Broker не вимикалися. Зовнішній доступ не відкривався, програми не встановлювалися, моделі не завантажувалися з мережі (для перевірки LLM використано наявний файл із `D:\AI`, скопійований у тимчасову копію).

**Спостереження щодо реальної конфігурації (не змінювалася):** `config\nomad.local.json` (SHA-256 `B226048444B4277DA01A2045EE062B977597ABD8F11A74845A2EBC4CA5B5C2DE`, ідентичний PRE-копії) указує `ai.modelsDirectories` = `D:\AI MODEL` (не існує) і `ai.runtimePath` = `D:\NOMAD AI CHAT\NOMAD AI\engines\llama.cpp\b11081-vulkan` (не існує). Фактично моделі є в `D:\AI` (напр., `qwen2.5-0.5b-instruct-q4_k_m.gguf`, 491 400 032 байт; `Qwen3.5-0.8B-Q4_K_M.gguf`, 532 517 120 байт), runtime — у `G:\NOMAD AI CHAT\NOMAD AI\engines\llama.cpp\b11081-vulkan\`. Тому штатний запуск на реальному корені зараз працює в базовому режимі `LLM: NOT CONFIGURED / LIMITED`; конфіг не виправлявся без окремого дозволу (BL-71).

---

## 3. Стартовий стан (фактично перевірений)

- Середовище: Windows 10.0.22000 x64, .NET SDK 10.0.404 (runtime 10.0.16), Node.js v26.15.0, Python 3.10.6, git 2.54.0, Chromium/Chrome/Edge доступні; RAM ~23,93 ГБ, 12 логічних CPU, вільно на `G:` ~200 ГБ. Цільовий ПК (Athlon 3000G, 8 ГБ RAM, CPU-only) не використовувався; виміри ресурсів зроблено на цьому хості.
- Фактична версія застосунку: `2.1.0`, ревізія `EMBEDDING-01`, етап `EMBEDDING`, схема коду/міграцій **v9**; у `VERSION.txt` — `2.1.0`.
- У PRE-копії (тобто ще до змін цього етапу) вже були присутні артефакти наступного етапу: `FilesystemEngineTools.cs` (розширені файлові інструменти), `ArchiveEngine`, `ArchiveTools`, `PerceptionContracts`, а також міграція схеми v9. Це зафіксовано як розбіжність із обсягом STABILIZATION-01; у цьому етапі ADVANCED-01F не реалізовувався й не розширювався, наявні файли не видалялися (BL-72).
- Реальна БД до початку перевірок: v8 (у PRE-копії); під час первинного огляду сталася подія з міграцією v8→v9 (див. §9), після завершення всіх перевірок відновлена до v8.
- `preload`: пошук по репозиторію (`src`, `config`, `web`, `tests`, `docs`) не знайшов жодного налаштування чи коду `preload` — **NOT APPLICABLE** (явного налаштування не існувало; збережено типове ліниве завантаження LLM за потребою).

---

## 4. Вибрані попередні некритичні помилки (1–3)

Перед початком переглянуто `docs/ERRORS-DEV.md`, `docs/ERRORS.md`, `BACKLOG.md`. Вибрані для виправлення/закриття в межах етапу:

| ID | Суть попереднього пункту | Що зроблено | Статус |
|---|---|---|---|
| **BL-09** | Dev-режим: framework-dependent `nomad.exe` не запускається без .NET runtime; `Start-Dev.bat` шукав `dotnet` лише в `PATH`, помилки не журналювалися | `Start-Dev.bat` шукає `NOMAD_DOTNET` → `PATH` → `..\NOMAD-DEV-RUNTIME\dotnet\dotnet.exe` → `.dotnet\dotnet.exe`, перевіряє наявність `src\Nomad.Cli\Nomad.Cli.csproj`, показує повідомлення, пише `data\logs\launcher-dev-error.log`, робить `pause` при подвійному кліку. Перевірено штатний запуск (5,04 с до health 200, `Привіт` 0,885 с, `/exit` rc 0) і три сценарії помилки | **Закрито** |
| **BL-21** | Автовідкриття браузера було реалізовано, але візуально не підтверджено; у перевірках вимикалося `NOMAD_NO_BROWSER=1` | За новою P0-вимогою автовідкриття браузера прибрано з `src\Nomad.Cli\Program.cs` (`TryOpenBrowser` видалено), адреса друкується в терміналі; текст `CliRenderer` оновлено. Перевірено обома BAT: браузер автоматично не відкривався, `/exit` не закриває вкладку браузера (вкладка лишилася на `http://127.0.0.1:8420/` зі станом «Система офлайн») | **Закрито (вимогу змінено)** |
| **BL-30** (а також BL-32, BL-67) | Вкладки WEB «Пам'ять», «AI», «Інструменти» перевірялися лише HTML/JS/API, без візуального браузерного прогону | Виконано реальний браузерний прогін усіх 9 наявних вкладок (`chat`, `knowledge`, `memory`, `translation`, `ai`, `embedding`, `plans`, `tools`, `system`), включно з «Пам'ять», «AI», «Інструменти»; Network — 200/204, нових помилок Console немає. Деталі — `docs/WEB_BROWSER_TEST.md` | **Закрито перевіркою** |

Інші попередні пункти залишено в черзі без змін; критичні дефекти поточного етапу виправлялися, а не переносилися в BACKLOG.

---

## 5. Першопричини та виправлення

| № | Симптом (P0) | Встановлена першопричина | Виправлення | Файли |
|---|---|---|---|---|
| 1 | WEB: вкладки не реагують, новий чат не створюється, ініціалізація UI зламана | У `web/index.html` після ключа `tlCapSub` у трьох мовних об'єктах i18n (uk/ru/en) бракувало ком — синтаксична помилка JS (підтверджено `node --check`: baseline — помилка, поточний файл — OK) | Додано коми у трьох об'єктах; WEB перевірено в реальному браузері | `web/index.html` |
| 2 | Швидкі запити повільні / залежать від LLM; привітання плутається зі словами «Привіт» у складі інших фраз | Не було детермінованого шару інтентів для версії/моделі/інструментів/статусу тощо; частина відповідей ішла через важкий конвеєр; частина довідкових даних була застарілою/неінтерпольованою | У `ChatService` додано детерміновані інтенти (привітання, ідентичність, можливості, версія, модель, статус, список інструментів, подяка, повтор) із пропуском LLM; `VersionInfo`/`ModelInfo` будуються з реальних реєстрів/стану; `InfoCatalog` використовує реальні статуси (`ToolBrokerStatus`, `MemorySuggestionsStatus`, `TaskPlannerStatus`) через інтерполяцію; `Orchestrator.TryEarlyReplyAsync` приймає провайдер знімка; `ChatStore.SchemaVersion` читає фактичну версію схеми. Маршрути: `BASE_REPLY`, `SYSTEM_INFO`, `COMMAND`, `TOOL_BROKER`, `TRANSLATION`, `KNOWLEDGE`, `MEMORY`, `LLM` | `src\Nomad.Chat\ChatService.cs`, `ChatTexts.cs`, `InfoCatalog.cs`, `Orchestrator.cs`, `ChatStore.cs` |
| 3 | Довгі очікування/важкий знімок стану на кожен запит | `SystemStatusService` багаторазово збирав одні й ті самі компоненти; знімок для швидких відповідей будувався завчасно й повністю | Одноразовий збір `ComponentInputs.Collect` у `SystemStatusService`; у `ChatService` — лінивий `RequestSnapshot()`/`Snap()` (будується лише коли потрібен) | `src\Nomad.Api\SystemStatusService.cs`, `src\Nomad.Chat\ChatService.cs`, `Orchestrator.cs` |
| 4 | CLI повільний, зайві відкриття/закриття журналу; тестове читання журналу могло блокуватися | `NomadLogger` відкривав потік на кожен запис; тест читав файл без `FileShare` | Постійний відкритий потік журналу з `Flush` і закриттям при зміні дати/зупинці; тест читає журнал із `FileShare.ReadWrite | Delete` | `src\Nomad.Core\Logging\NomadLogger.cs`, `tests\Nomad.Tests\MemorySuggestionsTests.cs` |
| 5 | Старі `Start.bat` / `Start-Dev.bat`: миттєве закриття, помилки не видно й не залоговано | BAT-файли не перевіряли наявність `app\nomad.exe`/`csproj`/`dotnet`, не писали журнал, не ставили `pause`; `dotnet` шукався лише в `PATH` | Перевірки, повідомлення, журнали `data\logs\launcher-error.log` / `launcher-dev-error.log`, `pause` лише при подвійному кліку (`CMDCMDLINE` містить `/c`), розширений пошук `dotnet`, явні банери з фактичною адресою | `Start.bat`, `Start-Dev.bat` |
| 6 | Браузер відкривався автоматично (суперечить P0) | `Program.cs` викликав `TryOpenBrowser` для довідки й запуску | Видалено `TryOpenBrowser` та `using System.Diagnostics`; у вітанні CLI — підказка відкрити адресу вручну; текст `CliRenderer` оновлено | `src\Nomad.Cli\Program.cs`, `CliRenderer.cs` |
| 7 | Мінімальна діагностика була відсутня | Не було єдиного рядка на запит із Request ID/джерелом/маршрутом/причиною/LLM/часом/статусом | `RequestDiagnostics` у `ChatService.SendAsync` (обгортка над `SendAsyncCore`): один рядок `[request]` у журналі, без тексту повідомлень і секретів. Джерело передається заголовком `X-Nomad-Source` (CLI — `cli`, WEB — `web`, API — `api`/інше) | `src\Nomad.Chat\ChatService.cs`, `src\Nomad.Cli\CliApiClient.cs`, `src\Nomad.Api\NomadApiHost.cs`, `web\index.html` |
| 8 | Стійкість SQLite при паралельних читаннях/записах | Типовий журнал `DELETE` і `synchronous=FULL`; можливі блокування при одночасному доступі | У `NomadDatabase.Initialize` увімкнено WAL (де підтримує ФС) + `synchronous=NORMAL`, окреме «keeper»-з'єднання (щоб WAL не згортався передчасно), прапор `WalEnabled`; статус БД показує це | `src\Nomad.Core\Storage\NomadDatabase.cs` |
| 9 | (Знайдено в першому приймальному прогоні API) `filesystem.mkdir` у чистій робочій області падав: «Батьківську папку не знайдено: .» | `FilesystemMkdirTool.Precheck` вимагав існування батьківської папки, навіть коли це корінь робочої області (`workspace\tools`), який `ExecuteAsync` створює сам через `ws.EnsureRoot()` | Precheck дозволяє відсутнього батька, якщо `parent == ws.Root` (`parentIsWorkspaceRoot`). Додано регресійний тест `FilesystemMkdir_FirstUseInFreshWorkspace_AsksApprovalAndCreatesFolder` | `src\Nomad.Chat\Tools\FilesystemEngineTools.cs`, `tests\Nomad.Tests\Stabilization01Tests.cs` |
| 10 | `InfoCatalog` показував літеральні `{s.ToolBrokerStatus}` замість статусу | Рядки були звичайними (без `$`), тому інтерполяція не виконувалася | Рядки стали інтерпольованими (`$"..."`); тест `InfoCatalog_HasNoUnresolvedPlaceholders` | `src\Nomad.Chat\InfoCatalog.cs` |

Додаткові дрібні узгодження: `CliRenderer` — текст про ручне відкриття адреси; `ChatStore.SchemaVersion`; `MemorySuggestionsTests` — сумісне читання журналу. Зміни мінімальні, без нових рушіїв і без паралельної архітектури маршрутизації: використано наявний Orchestrator і `ChatService`.

---

## 6. Збірка, тести, portable

| Крок | Команда | Результат | Доказ |
|---|---|---|---|
| Release-збірка (до виправлення) | `dotnet build Nomad.slnx -c Release` | 0 попереджень, 0 помилок (15,43 с) | `.tmp-stab01\build-check.log` |
| Повний прогін (до виправлення) | `dotnet test Nomad.slnx -c Release --no-build` | **192/192** пройдено, 0 провалено, 0 пропущено (1 м 27 с) | `.tmp-stab01\test-check.log` |
| Цикл виправлення 1: цільовий тест | `dotnet test … --filter …Stabilization01…` | **7/7** (7 с) | `.tmp-stab01\fix1-targeted-test.log` |
| Release-збірка (після виправлення) | `dotnet build Nomad.slnx -c Release` | **0 попереджень, 0 помилок** (2,01 с) | `.tmp-stab01\build-check2.log` |
| Повний прогін (після виправлення) | `dotnet test Nomad.slnx -c Release --no-build` | **193/193** пройдено, **0 провалено, 0 пропущено** (1 м 26 с) | `.tmp-stab01\test-check2.log` |
| Portable-збірка | `tools\build-portable.ps1 -Runtime win-x64` | `app\` перепубліковано: **356 файлів, 122 694 948 байт**; `Nomad.Chat.dll` 1 823 232 байт (22.12 19:44:36), `nomad.exe` 162 304 байт | `.tmp-stab01\portable-build2.log` |
| Регресійні тести | `tests\Nomad.Tests\Stabilization01Tests.cs` | 6 тестів: `InfoCatalog_HasNoUnresolvedPlaceholders`, `WebUi_I18n_PlActToolEntries_AreSeparatedByComma`, `BaseMode_VersionAndModel_AreStaticReplies`, `ConfiguredLlm_FastReplies_StayInBaseMode_AndComplexRequestFallsBackGracefully`, `RequestDiagnostics_LogsRequestLine_WithoutMessageText`, `FilesystemMkdir_FirstUseInFreshWorkspace_AsksApprovalAndCreatesFolder` | файл тестів |

Використано **1 цикл виправлення з 2 дозволених** (виправлення `FilesystemMkdirTool.Precheck` + регресійний тест). Тести не видалялися й не послаблювалися; наявні очікування не змінювалися, крім безпечного читання журналу в `MemorySuggestionsTests` (сумісність із постійним потоком журналу).

---

## 7. Перевірка запуску, CLI, WEB, API та LLM

### 7.1 Лаунчери й portable-поведінка

| Перевірка | Результат | Доказ |
|---|---|---|
| `Start.bat` (ізольована копія `.tmp-stab01\accept`, запуск з іншого каталогу, свіжа БД) | health 200 за 0,5 с; один процес nomad (PID 5724, WS 65 МБ, CPU 0,78 с); банер містить `http://127.0.0.1:8420/`; браузер не відкрито; `/exit` → rc 0, порт звільнено, health недоступний, процесів немає | `.tmp-stab01\run-final.out`, `final-cases\*`, `run-final.events` |
| `Start-Dev.bat` (ізольована копія, абсолютний шлях із іншого cwd) | `.NET = C:\Program Files\dotnet\dotnet.exe`; dev-банер + URL; health 200 за 5,04 с; `Привіт` 0,885 с; `/exit` 0,287 с → rc 0, health недоступний, процесів немає | `.tmp-stab01\dev-final-result.json`, `run-dev-final.*` |
| `Start.bat`: відсутній `app\nomad.exe` | видиме повідомлення «Не знайдено portable-застосунок: app\nomad.exe» + підказка; `pause` при `cmd /c`; rc 1; журнал `data\logs\launcher-error.log` із записом `Missing app\nomad.exe in …` | `.tmp-stab01\err-start-noexe.out/.rc` |
| `Start-Dev.bat`: відсутній `src\Nomad.Cli\Nomad.Cli.csproj` | видиме повідомлення + `pause`; rc 1; журнал `data\logs\launcher-dev-error.log` (`Missing src\Nomad.Cli\Nomad.Cli.csproj`) | `.tmp-stab01\err-dev-nocsproj.out/.rc` |
| `Start-Dev.bat`: відсутній `dotnet` (`PATH` без .NET, `NOMAD_DOTNET` не задано, сусіднього runtime немає) | видиме повідомлення про `NOMAD_DOTNET`/`PATH`/`..\NOMAD-DEV-RUNTIME\dotnet\dotnet.exe` + `pause`; rc 1; журнал `launcher-dev-error.log` (`dotnet not found …`) | `.tmp-stab01\err-dev-nodotnet.out/.rc` |
| Переміщена копія з пробілами й кирилицею (`.tmp-stab01\Кирилиця Тест 2`), запуск `Start.bat` з іншого cwd | свіжа БД/`data` створено; health 200 за 4,56 с; банер коректно друкує кириличний шлях кореня; `Привіт` 0,775 с, `версія` 0,308 с, `/exit` 0,192 с → rc 0, health down, процесів/слухачів немає; браузер не відкрито | `.tmp-stab01\cyr-result.json`, `run-cyr.*` |
| Повторні запуски / відсутність дублікатів і конфліктів порту | Послідовні запуски на тому самому порту 8420 після `/exit` щоразу піднімали рівно один процес nomad; сторонні процеси не завершувалися; кожен `/exit` звільняв порт | `run-start/final/recheck/llm/cyr/dev-final` events |
| `/exit` не закриває браузер | Вкладка браузера залишилася відкритою на `http://127.0.0.1:8420/` і після зупинки сервера показала «Система офлайн» | `docs/WEB_BROWSER_TEST.md` |

### 7.2 Серія швидких відповідей (API, ізольована копія без LLM)

Серія з 10 запитів (`.tmp-stab01\api-results.json`, `api-results.json → quick_series`):

| № | Запит | Час, мс | Режим | Інтент | Маршрут | Мова | LLM | Довжина |
|---|---|---|---|---:|---|---|---|---:|
| 1 | Привіт | 686,6 | base | greeting | BASE_REPLY | uk | ні | 151 |
| 2 | Хто ти? | 546,1 | base | capabilities | SYSTEM_INFO | uk | ні | 13091 |
| 3 | Що ти вмієш? | 738,9 | base | capabilities | SYSTEM_INFO | uk | ні | 13091 |
| 4 | `/help` | 8,2 | command | help | COMMAND | uk | ні | 2283 |
| 5 | `/info` | 37,2 | command | info | COMMAND | uk | ні | 11329 |
| 6 | версія | 119,6 | base | version | BASE_REPLY | uk | ні | 73 |
| 7 | яка модель? | 126,6 | base | model | BASE_REPLY | uk | ні | 328 |
| 8 | які інструменти доступні? | 140,0 | base | tool_list | TOOL_BROKER | uk | ні | 3197 |
| 9 | Дякую | 37,1 | base | thanks | BASE_REPLY | uk | ні | 65 |
| 10 | Статус | 68,8 | base | status | SYSTEM_INFO | uk | ні | 6062 |

- Перші запити після холодного старту (686,6 / 546,1 / 738,9 мс) перевищують орієнтир 100 мс через прогрів JIT/SQLite і побудову великого довідкового знімка (можливості/статус); це цілі, не гарантії. Теплі прості інтенти — 8,2–140,0 мс; `/help` 8,2 мс, `/info` 37,2 мс, «Дякую» 37,1 мс, «Статус» 68,8 мс.
- Жодна швидка відповідь не містила ознак LLM (`llmNotice` відсутній), сирого JSON, stack trace чи службових токенів; процесів llama-server не було.
- Мова: RU — «Привет» 48,6 мс / greeting; «Какая версия NOMAD?» 130,2 мс / version; EN — «Hello» 43,3 мс / greeting; «What version is NOMAD?» 97,9 мс / version; «Thanks» 42,2 мс / thanks; усі `mode=base`, мова відповіді збігається із запитом.
- WEB-серія (браузер): `Привіт` — індикатор набору з'явився за 29 мс, відповідь 151 символ, бейджі UK/base/greeting/BASE_REPLY; `версія` — 92 мс (Network), відповідь «NOMAD ВІ 2.1.0 (2.1) — ревізія EMBEDDING-01, етап EMBEDDING; схема БД v9.»; `Дякую` подвійним кліком — 1 POST (48,97 мс), 2 повідомлення; деталі — `docs/WEB_BROWSER_TEST.md`.

### 7.3 Реальна LLM (ізольована копія `.tmp-stab01\real-llm`, модель `qwen2.5-0.5b-instruct-q4_k_m.gguf`)

Налаштування копії: `ai.modelsDirectories = ["models"]` з одним наявним файлом (`491 400 032` байт, скопійований із `D:\AI`), `ai.runtimePath = G:\NOMAD AI CHAT\NOMAD AI\engines\llama.cpp\b11081-vulkan` (наявний runtime, llama.cpp `version: 0.4.1-dev (build 11081, commit 161755f29)`). Реальна конфігурація проєкту не змінювалася. Джерело — `.tmp-stab01\llm-result.json`, журнали `.tmp-stab01\evidence\real-llm-logs\`.

| Крок | Результат | Час | Ресурси / примітка |
|---|---|---:|---|
| Старт `Start.bat` | health 200; `AI: READY` (runtime знайдено, 1 сумісна модель, режим AUTO); `runtimeRunning=false`; процесів llama-server — 0 | 7,5 с до health | nomad WS 73 МБ, CPU 1,72 с |
| Швидка відповідь до LLM: `Привіт` | 200; `BASE_REPLY` / greeting / base / uk; 151 символ | 650,9 мс (холодний старт) | llama-server не запускався (0 процесів); nomad WS 101 МБ |
| Перший складний запит: «Explain in one short sentence what photosynthesis is.» | 200; `LLM` / `llm` / `llm`; відповідь англійською 133 символи («Photosynthesis is the process by which plants convert light energy into chemical energy…») | **11 071,8 мс** (перша відповідь) | Запущено рівно один llama-server: PID 1724, WS 554 МБ, CPU 13,59 с; endpoint `http://127.0.0.1:52593` (лише loopback); у журналі `Запуск локальної моделі` — 1 раз; `Завантажено: pid=1724`; nomad WS 94 МБ, CPU 5,23 с; статус AI → `LOADED` (`qwen2.5-0.5b-instruct`, mdl_f604da9110, context 4096, threads 6) |
| Другий складний запит: «What is the capital of France? Answer in one sentence.» | 200; `LLM` / `llm`; «The capital of France is Paris.» (31 символ) | **564,8 мс** | Той самий PID 1724 (повторне використання сервера); WS 554 МБ, CPU 17,50 с |
| Повернення до швидкої відповіді: `Дякую` | 200; `BASE_REPLY` / thanks / base / uk; 65 символів | **41,7 мс** | Той самий PID 1724, нового сервера не запущено; nomad WS 96 МБ, CPU 5,59 с |
| `/exit` | rc 0; llama-server зупинено (`Runtime llama.cpp зупинено (причина: зупинка NOMAD, pid=1724)`); nomad завершено; health недоступний | — | Залишкових процесів nomad/llama-server немає |

Висновок: ліниве завантаження LLM працює, сервер один і повторно використовується, швидкі відповіді не залежать від LLM, завершення коректне. Швидкодія першої відповіді (11 с) — очікувана для CPU-only на цьому хості з малою моделлю; тривалих бенчмарків не проводилося.

### 7.4 API-прогін і повторна перевірка

- Основний приймальний прогін API (`.tmp-stab01\api-results.json`): **44 перевірки, 40 PASS, 4 FAIL**. Аналіз 4 FAIL:
  - `create_folder_not_greeting`, `create_folder_requires_approval` — **реальний дефект продукту** у чистій робочій області (`filesystem.mkdir`: «Батьківську папку не знайдено: .»). Виправлено в циклі 1; повторно перевірено через CLI (нижче) та регресійним тестом (193/193).
  - `translate_not_greeting` — помилка скрипта перевірки (шукав `meta.route` замість `orchestratorRoute`); фактично: 200, intent `translation_same_language`, route `TRANSLATION`, mode `base`, відповідь «Мова оригіналу й цільова мова збігаються: текст повернуто без змін.\nслово Привіт».
  - `kb_chat_uses_kb` — помилка очікування скрипта (чекав іншу константу маршруту); фактично: route `KNOWLEDGE`, intent `knowledge_search`, mode `base`, відповідь містить знайдений документ і джерела.
- Повторна перевірка (`.tmp-stab01\recheck-result.json`): `translate_not_greeting_route` PASS, `kb_route_and_sources` PASS, `planner_create` PASS (`plan_eaa94d86f6a1`, `READY`), `planner_start` PASS (`IN_PROGRESS`), `planner_step_complete` PASS (`status=IN_PROGRESS`, крок `step_af61b62b7399` завершено), `planner_progress_after_complete` — помилка форми очікування в скрипті: відповідь `{"planId":"plan_eaa94d86f6a1","progress":{"total":2,"completed":1,"active":0,"ready":1,…,"percent":50}}` (вкладеність `progress`), тобто продукт коректний.
- Інші успішні перевірки API: `/health` 200; `/status` без токена → 401 `NOMAD_API_UNAUTHORIZED` (без запису `[ERROR]`), з токеном → 200 (версія 2.1.0, schema v9 у тестовій копії); порожнє повідомлення → 400 `NOMAD_CHAT_MESSAGE_EMPTY`; дубль `clientMessageId` → `duplicate:true`, рівно `[user, assistant]`; дві розмови й історія; «Повтори» → `repeat` (37,9 мс); пам'ять: створення/затвердження/відхилення/пошук у чаті (`MEMORY`, `memory_recall`, 78,3 мс); KB: імпорт, пошук (знайдено 1), чат (`KNOWLEDGE`); планувальник: створення/активація/старт/завершення кроку; Tool Broker: 32 інструменти, `system.time` → `SUCCEEDED`, `filesystem.write_text` → `WAITING_APPROVAL` → approve → `SUCCEEDED` (файл створено), reject → `REJECTED`/`APPROVAL_REJECTED` (файлу немає), traversal `../accept-outside.txt` → `DENIED`/`PATH_NOT_ALLOWED`; 27 рядків `[request]` без секретів і повного тексту; 0 процесів llama-server. Усі дії — лише в тимчасовій копії; після перевірки копію видалено.
- Після оновлення застосунку (цикл 1) браузерну сесію повторено на перезапущеному приймальному сервері: сторінка завантажилася (22 розмови в тестовій БД), історія відкрилася, `Дякую` надіслано (4 повідомлення в розмові), помилок Console немає, Network 200; після `/exit` вкладка лишилася відкритою.

### 7.5 CLI-сценарії (повний набір — через `Start.bat` на `.tmp-stab01\accept`; докази `.tmp-stab01\cli-cases\*.txt`, `final-cases\*.txt`)

| Сценарій | Статус | Маршрут | LLM | Час (перший вивід) | Доказ / примітка |
|---|---|---|---|---|---|
| `Привіт` (UA) | PASS | BASE_REPLY / greeting / base | ні | 0,102 с (холодний старт після запуску); 0,857 с у фінальному прогоні після перезбірки | `cli-cases\00.txt`, `final-cases\00.txt`; 1 відповідь, 275 байт; без LLM |
| `Хто ти?` | PASS | SYSTEM_INFO / capabilities / base | ні | 0,137 с | `cli-cases\01.txt`; 13 091 символ, без шаблонного «привіт» |
| `Що ти вмієш?` | PASS | SYSTEM_INFO / capabilities / base | ні | 0,159 с | `cli-cases\02.txt` |
| `/help` | PASS | COMMAND / help / command | ні | 0,095 с | `cli-cases\03.txt` |
| `/info` | PASS | COMMAND / info / command | ні | 0,065 с | `cli-cases\04.txt`; містить реальні версію/схему v9/шляхи |
| `версія` | PASS | BASE_REPLY / version / base | ні | 0,127 с | `cli-cases\05.txt`; «NOMAD ВІ 2.1.0 (2.1) — ревізія EMBEDDING-01, етап EMBEDDING; схема БД v9.» |
| `яка модель?` | PASS | BASE_REPLY / model / base | ні | 0,068 с | `cli-cases\06.txt`; «модель не вибрана… LLM: NOT CONFIGURED…» |
| `які інструменти доступні?` | PASS | TOOL_BROKER / tool_list / base | ні | 0,163 с | `cli-cases\07.txt`; 32 інструменти |
| `Дякую` | PASS | BASE_REPLY / thanks / base | ні | 0,070 с | `cli-cases\08.txt` |
| Порожній рядок | PASS | — | ні | 25,02 с спостереження, 0 байт виводу | `cli-cases\09.txt`; запит не створено, помилки немає, prompt повертається |
| `Привет` (RU) | PASS | BASE_REPLY / greeting / base | ні | 0,069 с | `cli-cases\10.txt`; відповідь російською |
| `Hello` (EN) | PASS | BASE_REPLY / greeting / base | ні | 0,067 с | `cli-cases\11.txt`; відповідь англійською |
| Повторний `Привіт` | PASS | BASE_REPLY / greeting / base | ні | 0,101 с | `cli-cases\12.txt`; 1 відповідь, без дублювання |
| `Створи папку Привіт` | PASS | TOOL_BROKER / fs_mkdir / base | ні | 0,127 с (0,858 с у циклі 1: 1,058 с) | `cli-cases\13.txt`, `final-cases\01.txt`; запит на підтвердження (не привітання!), `request be4ec6565b6b497b` |
| Підтвердження `так` (після циклу 1) | PASS | TOOL_BROKER / apply_plan_proposal / base | ні | 0,207 с | `final-cases\02.txt`; «Підтверджено. Інструмент filesystem.mkdir виконано успішно… Папку створено: Привіт», папка `workspace\tools\Привіт` створена; у відповіді є pretty-JSON блок (BL-69) |
| `Переклади слово Привіт` | PASS | TRANSLATION / translation_same_language / base | ні | 0,095 с | `cli-cases\14.txt`; «Мова оригіналу й цільова мова збігаються…», не привітання |
| Складний запит «Розкажи цікавий факт про космос» | PASS | BASE_REPLY / unknown / base | ні | 0,134 с | `cli-cases\15.txt`; чесна базова відповідь без LLM («LLM: NOT CONFIGURED»), не шаблон-привітання |
| `/status` | PASS | COMMAND / status | ні | 0,108 с | `cli-cases\16.txt`; реальний стан компонентів |
| `/new` | PASS | COMMAND / new | ні | 0,104 с | `cli-cases\17.txt`; створено розмову |
| `/unknowncmd` | PASS | COMMAND | ні | 0,068 с | `cli-cases\18.txt`; «Невідома команда: /unknowncmd. Введіть /help…» |
| `/exit` | PASS | COMMAND / exit | ні | 0,164–0,287 с | `cli-cases\19.txt`, `final-cases\03.txt`, `dev-final-result.json`; rc 0, health down, порт вільний, процесів немає |
| EOF (закриття stdin без `/exit`) | PASS | BASE_REPLY (для введеного рядка) → вихід | ні | — | `.tmp-stab01\eof-result.json`: після закриття stdin CLI завершився з rc 0, health недоступний, 0 процесів nomad/llama-server |
| Самодіалог / цикли / дублювання / службові токени / stack trace | **NOT REPRODUCED** | — | — | — | У всіх прогонах (20+ CLI-кейсів, 44 API, браузер) кожен запит давав рівно одну відповідь; ознак не виявлено. Не «FIXED» |

### 7.6 WEB-сценарії (реальний браузер; деталі — `docs/WEB_BROWSER_TEST.md`)

| Сценарій | Статус | Маршрут | LLM | Час | Доказ / примітка |
|---|---|---|---|---|---|
| Запуск через `Start.bat`, відкриття `http://127.0.0.1:8420/` вручну | PASS | — | — | — | Вбудований Chromium OpenCode, вкладка `tab_6f50694a-856e-4b78-89e5-ce257ae41f8b`; cookie-авторизація; 9 вкладок; 0 помилок Console на старті |
| Усі 9 вкладок (Чат, Знання, Пам'ять, Переклад, AI, Embeddings, Плани, Інструменти, Система) | PASS | — | — | — | Відкриті по черзі; мережеві запити 200; нових помилок Console немає |
| `+ Нова розмова` (двічі) + чат 1 | PASS | — | — | — | 2 розмови; Chat 1: `Привіт`, `Хто ти?`, подвійний клік `Дякую` |
| `Привіт` у WEB | PASS | BASE_REPLY / greeting / base | ні | typing 29 мс; POST завершено швидко | 151 символ, бейджі UK/base/greeting/BASE_REPLY |
| `Хто ти?` у WEB | PASS | SYSTEM_INFO / capabilities / base | ні | — | 13 091 символ, без LLM |
| Подвійне натискання `Дякую` | PASS | BASE_REPLY / thanks / base | ні | 1 POST, 48,97 мс | Лише 1 запит, 2 повідомлення (user+assistant), без дублювання |
| Порожнє введення `"   "` | PASS | — | ні | — | Запит не надіслано, історія не змінилася, введення збережено (тихий no-op; BL-73) |
| Задовге повідомлення (8100 символів) | PASS | — | ні | — | HTTP 400, банер `#errorBanner` + inline `[NOMAD_CHAT_MESSAGE_TOO_LONG] Повідомлення задовге: максимум 8000 символів.`; typing знято, кнопка активна, введення збережено |
| Чат 2 (`+ Нова розмова` → `версія`) | PASS | BASE_REPLY / version / base | ні | 92 мс (Network) | Відповідь «NOMAD ВІ 2.1.0 (2.1) — ревізія EMBEDDING-01, етап EMBEDDING; схема БД v9.» |
| Перемикання між чатами | PASS | — | — | — | Повідомлення обох чатів відновлюються |
| Оновлення сторінки (reload) | PASS | — | — | GET `/` 24 мс, `/status` 36 мс, `/api/settings` 4 мс, `/api/conversations` 3 мс | 15 розмов збережено (у тестовій БД), історія відкривається, усі запити 200 (favicon 204), Console без нових помилок |
| Перемикання мови UI uk→en→ru→uk | PASS | — | — | — | `<html lang>`, вкладки, кнопки, placeholder оновлюються коректно |
| `+ Нова розмова` → назва після першого повідомлення | FAIL (некритично) | — | — | — | Явно створена порожня розмова не авто-називається після першого повідомлення (лишається «Нова розмова»); внесено в BACKLOG BL-70 |
| Повторний запуск після `/exit` і reload сторінки | PASS | — | — | — | Сервер піднято знову; сторінка оновилася, історія й надсилання `Дякую` працюють; помилок Console немає |
| `/exit` не закриває вкладку браузера | PASS | COMMAND / exit | ні | — | Вкладка лишилася відкритою, статус змінився на «Система офлайн» |

**WEB: браузер** — вбудований Chromium OpenCode (реальний рушій, не HTTP-емуляція); **адреса** — `http://127.0.0.1:8420/`; **вкладки** — 9 наявних; **Console** — 0 помилок на старті; єдиний запис `Failed to load resource: 400` — очікувана реакція браузера на навмисний тест задовгого повідомлення; **Network** — усі запити 200/204, крім навмисного 400. Обмеження: перевірено один браузерний рушій (Chromium) на цьому хості; Safari/Firefox і мобільні розміри не перевірялися.

---

## 8. Маршрутизація, діагностика, джерела

- Єдина бізнес-логіка: WEB (`web\index.html` → `POST /api/messages`), CLI (`CliApiClient` → той самий API) та API використовують `ChatService.SendAsync` → наявний `Orchestrator` → спеціалізовані сервіси. Окремого паралельного координатора не створено.
- Порядок: перевірка входу (порожнє/задовге) → нормалізація → команда (`/…` → `COMMAND`) → безпека → визначення мови → швидкий детермінований інтент (без LLM) → ранній маршрут Orchestrator (KB, пам'ять, переклад, Tool Broker, планувальник) → LLM лише за потреби → збереження історії.
- Діагностика: один рядок журналу на запит, напр. `2026-12-22T19:52:03.714+02:00 [INFO ] [request] Запит 22933c6e: source=acceptance route=LLM reason=assist llm=yes ms=11068 status=ok`; поля: Request ID (8 hex), джерело (`cli`/`web`/`api`/інше, до 16 символів), маршрут, причина, `llm=yes|no`, час у мс, статус/помилка (`ok`, `ok(confirmation_required)`, `error:<CODE>`, `cancelled`). Текст повідомлень, токени й секрети не логуються; перевірено 27+ рядків `[request]` в API-прогоні та 5 у LLM-прогоні.
- Детальна таблиця маршрутів, інтентів і прикладів — `docs/RESPONSE_ROUTING.md`.

---

## 9. Інцидент із робочою БД та відновлення

**Що сталося.** Під час первинного огляду стартового стану (ще до функціональних перевірок) робоча `data\nomad.db` була відкрита збіркою застосунку (у журналі `data\logs\nomad-20261222.log` — міграція v8→v9 22.12.2026 01:48:40, запуск WEB, `/exit` 01:51:31). У результаті: `data\nomad.db` стала v9 (663 552 байти, 2 розмови, 4 повідомлення, 52 `system_events`, 43 `tool_execution_log`, 21 документ KB, 8 чернеток пам'яті); автоматично створено `data\backups\nomad-pre-migration-v8-20261222-014839.db` (v8, 634 880 байт) і журнал `data\logs\nomad-20261222.log`; з'явилася зайва тестова розмова. Пізніше read-only огляд створив поруч нульові (`-wal`) і 32 768-байтні (`-shm`) sidecar-файли. Функціональні перевірки етапу виконувалися лише на ізольованих копіях і робочу БД не змінювали.

**Відновлення (після завершення всіх перевірок, 22.12.2026 ~19:53 UTC+02:00).**
1. Підтверджено: процесів nomad/llama-server немає; жодних слухачів на 8420/8421/8422/18765.
2. Порівняно вміст 32 таблиць і схему `.tmp-stab01\backup\data\nomad.db` (PRE-копія) та `data\backups\nomad-pre-migration-v8-20261222-014839.db`: **0 відмінностей у таблицях, схема ідентична**.
3. Копію `data\backups\nomad-pre-migration-v8-20261222-014839.db` (SHA-256 `26db2c449b4f1eec07f8a8932ea008995900b7c5c25b3e5e46a54adeecdeb56a`, 634 880 байт) покладено поверх `data\nomad.db` (було 663 552 байти, SHA-256 `76e40d54…`); хеш відновленого файлу збігається з джерелом.
4. Видалено лише артефакти огляду: `data\nomad.db-shm` (32 768 байт), `data\nomad.db-wal` (0 байт), `data\backups\nomad-pre-migration-v8-20261222-014839.db-shm` (32 768 байт) і `.db-wal` (0 байт). Сам `nomad.db` не видалявся; інші резервні копії (v1, v2, v3) не чіпалися.
5. Перевірка read-only (`mode=ro&immutable=1`): `user_version = 8`, `journal_mode = delete`, розмов **1**, повідомлень **2**, `kb_documents` **21**, `memory_drafts` **8**, `chat_settings` **3**, `tool_execution_log` **11**, таблиці `tool_trash` немає. Sidecar-файлів немає.

**Що залишено як доказ:** `data\backups\nomad-pre-migration-v8-20261222-014839.db` і `data\logs\nomad-20261222.log` (копія — у `.tmp-stab01\evidence\root-incident\`). `config\nomad.local.json` не змінювався (хеш збігається з PRE-копією).

**Важливо для власника:** код і міграції поточного стану — v9 (це було ще в PRE-копії); відновлена робоча БД — v8. Наступний штатний запуск NOMAD на реальному корені виконає наявну міграцію v8→v9 (зі створенням нової резервної копії `nomad-pre-migration-v8-*.db`) — це очікувана поведінка наявного коду, не зміна, внесена STABILIZATION-01. Якщо потрібно залишити робочу БД на v8 — не запускати реальний корінь до рішення власника.

---

## 10. Конфігурація, безпека, ресурси, процеси

- **Конфігурація:** реальна `config\nomad.local.json` не змінювалася (SHA-256 `B2260484…`, ідентична PRE); у тимчасових копіях використовувалися окремі тестові токени (не друкувалися й не потрапляли в звіт). `config\nomad.json` не змінювався. Реальні шляхи в локальному конфізі застарілі (BL-71).
- **Безпека:** сервер слухає лише `127.0.0.1:8420`; `/api/status` без токена → 401; токен передається заголовком/сесією; Tool Broker: рівень A автоматично, рівень B — підтвердження, рівень C — DENY; спроба виходу з робочої області → `DENIED`/`PATH_NOT_ALLOWED`; повторне підтвердження/відмова працюють; у журналах діагностики немає повного тексту повідомлень і секретів.
- **Ресурси (виміри на цьому хості):** nomad.exe — WS 65–101 МБ, CPU 0,78–5,59 с за сесію; llama-server (qwen2.5-0.5b Q4_K_M, CPU-only, 6 потоків) — WS 554 МБ, CPU 13,59 с після першої відповіді та 17,50 с після другої; час першої LLM-відповіді 11,07 с, другої 0,565 с. На цільовому ПК (Athlon 3000G, 8 ГБ RAM) очікувано повільніше; тривалих навантажувальних тестів не було. Ліміти CPU ≤50 % / резерв RAM 20 % / диск ≥10 ГБ не змінювалися.
- **Процеси й слухачі на момент звіту:** `nomad.exe` — 0, `llama-server.exe` — 0; слухачів на 8420, 8421, 8422, 18765 немає. Вкладка браузера `tab_6f50694a-856e-4b78-89e5-ce257ae41f8b` залишена відкритою на `http://127.0.0.1:8420/` зі статусом «Система офлайн» (доказ, що `/exit` не закриває браузер); її можна закрити вручну.
- **Прибирання:** видалено великі тимчасові копії (`.tmp-stab01\accept`, `real-llm`, `base`, `root`, `devbin*`, `verify *`, `perf`, `Кирилиця Тест 2`, `err-*`, `eof-test`). Залишено `.tmp-stab01` (~6,8 МБ): розпакований PRE-baseline `backup\`, скрипти перевірок `tools\`, результати (`api-results.json`, `recheck-result.json`, `llm-result.json`, `cyr-result.json`, `dev-final-result.json`, `eof-result.json`, журнали збірки/тестів, `final-cases\`, `cli-cases\`) і `evidence\` (копії журналів приймальної копії, LLM-копії та інциденту). У корені проєкту зайвих тимчасових тек або процесів немає.

---

## 11. Залишкові некритичні дефекти (перенесено в `BACKLOG.md`)

| ID | Пріоритет | Вплив | Обхід | Рекомендований етап |
|---|---|---|---|---|
| BL-69 | Середній | CLI у сценарії Tool Broker показує параметри заявки й результат у вигляді сирого/pretty JSON (`Параметри: {"path":…}`, блок `{ "path": …, "fullPath": … }`) — знижує читабельність і розходиться з очікуванням «без сирого JSON» для відповідей інструментів | Використовувати WEB-вкладку «Інструменти» або команди `/tools`; для mkdir/WEB результат той самий, але з UI-форматуванням | Наступне полірування CLI/ToolTexts (не ADVANCED-01F) |
| BL-70 | Низький | Явно створена порожня розмова (`+ Нова розмова` / `POST /api/conversations`) не отримує автоматичну назву з першого повідомлення — лишається «Нова розмова», дві такі розмови важко розрізнити | Перейменувати розмову вручну або не створювати порожню заздалегідь (перше повідомлення створює її з назвою) | Наступне полірування WEB/CHAT UX |
| BL-71 | Середній | Реальна `config\nomad.local.json` указує на неіснуючі `D:\AI MODEL` і `D:\NOMAD AI CHAT\NOMAD AI\…`; штатний запуск на реальному корені дає `LLM: NOT CONFIGURED / LIMITED` (моделі фактично в `D:\AI`, runtime — у `G:\NOMAD AI CHAT\NOMAD AI\engines\llama.cpp\b11081-vulkan\`) | Оновити `ai.modelsDirectories`/`ai.runtimePath` у локальному конфізі (або скопіювати моделі/runtime у внутрішні `models\`/`engines\llama.cpp\`) | Дія власника перед прийманням LLM на реальному корені |
| BL-72 | Інформаційно | У PRE-копії вже були присутні артефакти ADVANCED-01F (`FilesystemEngineTools`, `ArchiveEngine`, `ArchiveTools`, `PerceptionContracts`) і міграція схеми v9, хоча етап STABILIZATION-01 забороняє реалізацію 01F; робоча БД відновлена на v8 і при наступному запуску автоматично мігрує на v9 | Не видаляти наявні файли без рішення архітектора; зафіксувати обсяг 01F і нумерацію схеми перед наступним етапом | Рішення власника/архітектора щодо ADVANCED-01F |
| BL-73 | Інформаційно | Порожнє/пробільне введення в WEB тихо ігнорується (запит не йде, помилка не показується, введення зберігається) | Ввести непробільний текст; за бажанням додати підказку в UI | Низькопріоритетне полірування WEB UX |

Критичних залишкових дефектів немає. Інші попередні пункти BACKLOG (BL-25, BL-27, BL-31, BL-33…BL-36, BL-54…BL-68 тощо) залишаються в черзі без змін; BL-64/BL-65/BL-68 (двигуни сприйняття, потокові режими, наступні інструменти/архіви, автоматичне виконання кроків плану) у цьому етапі не реалізовувалися. ADVANCED-01F не розпочинався.

---

## 12. Рішення та передача власнику

**Статус: IMPLEMENTED / READY FOR ACCEPTANCE.**

- P0 виконано: обидва BAT запускаються за описаним сценарієм (CLI + WEB/API, фактичний URL, без автовідкриття браузера й меню режимів; `Start-Dev.bat` не закривається миттєво, помилки видимі й залоговані); `/exit` зупиняє NOMAD і сервер, не закриваючи браузер; реальний WEB перевірено в браузері (усі вкладки, два чати, повідомлення, історія, перемикання, оновлення сторінки, порожнє введення, подвійне натискання, очікування, помилка API, Console/Network); CLI приймає введення й відповідає один раз; самодіалог не відтворено (NOT REPRODUCED); дані не пошкоджено.
- P1 виконано: швидкі відповіді без LLM, спільна маршрутизація через наявний Orchestrator, LLM лише за потребою (наявне `preload` не знайдено — NOT APPLICABLE), зрозумілі помилки, portable mode й обмеження ресурсів збережені, Release без помилок і попереджень, усі тести пройдено (193/193), функціональні перевірки виконано живими прогонами.
- Зупинка: після цього звіту роботу завершено; наступний етап (ADVANCED-01F) не розпочинався. Власнику: (1) вирішити щодо шляхів у `config\nomad.local.json` (BL-71); (2) звернути увагу на BL-69/BL-70 перед прийманням; (3) вирішити щодо наявних артефактів 01F/схеми v9 (BL-72) і майбутньої міграції відновленої БД v8→v9 при першому реальному запуску; (4) за бажанням закрити вкладку браузера.
