# NOMAD ВІ 2.1 — AI-LOCAL-01: звіт про виконання

**Ревізія:** `AI-LOCAL-01` (`R04_AI_LOCAL`), етап `AI-LOCAL` · версія `2.1.0`
**Дата:** 2026-12-18 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Старий проєкт:** `D:\NOMAD AI CHAT\NOMAD AI\` — read-only, не змінювався; використовувався лише як місце портативного .NET SDK і dev-примірника `llama.cpp` для перевірок.
**Попередні звіти:** MEMORY-01 — `docs/REPORT-MEMORY-01.md`, `docs/TEST_RESULTS-MEMORY-01.md`, `docs/MODIFIED_FILES-MEMORY-01.md`; CORE-01 — `docs/REPORT-CORE-01.md`; MINIMAL-01 — `docs/REPORT-MINIMAL-01.md`; FOUNDATION-01 — `docs/REPORT-FOUNDATION-01.md`.
**Специфікація:** `D:\NOMAD AI CHAT\AI-LOCAL LOCAL LANGUAGE MODEL INTEGRATION.txt`.

---

## 1. Підсумковий статус

| Категорія | Зміст |
|---|---|
| **AI-LOCAL-01** | **IMPLEMENTED** |
| **Перевірки** | **TESTED** — xUnit **34/34**, живий dev-прогін із реальним `llama-server` і реальними GGUF-моделями, фінальна збірка **0 попереджень / 0 помилок**, portable `app/` перепубліковано |
| **Приймання** | **ACCEPTED** (у межах двох циклів перевірки; некритичні залишки — `BACKLOG.md`) |

| Категорія | Що сюди належить |
|---|---|
| IMPLEMENTED | Локальний LLM-провайдер `LocalAiService` на `llama.cpp` (`llama-server`), CPU-only і лише loopback; `GgufInspector`; каталог GGUF (внутрішній `models/` + явні зовнішні каталоги); режими AUTO/BASIC/MANUAL із збереженням між рестартами; життєвий цикл runtime (запуск/зупинка/аварія/backoff/Job Object); інтеграція з NOMAD CHAT (Memory Context, база знань, історія, fallback на базову відповідь); API `/api/ai/*`; WEB-вкладка «AI»; CLI `/ai`; INFO/STATUS/ревізія; журналювання без вмісту розмов і секретів |
| TESTED | Ключові компоненти покриті xUnit-тестами й живим dev-прогоном (див. `docs/TEST_RESULTS.md`) |
| PASS | 34/34 xUnit; основний сценарій AUTO/BASIC/MANUAL; Memory Context у промпті LLM; stop/start/примусове завершення/рестарт; CLI `/ai`; API-авторизація; відсутність runtime/model fallback; portable publish |
| PARTIAL | Візуальний браузерний прогін нової вкладки «AI» не виконувався (перевірено серверну віддачу HTML, наявність елементів вкладки й звернень `/api/ai/`, відсутність `innerHTML`/зовнішніх URL і API-сценарії; Node.js на хості відсутній, окремий `node --check` не виконувався); живий прогін завантажував і спілкувався лише з Qwen3.5-0.8B, інші моделі перевірені як каталог/оцінка RAM; фінальні виправлення безпеки після живого прогону покриті xUnit, повторний живий цикл не запускався (ліміт двох циклів) |
| NOT IMPLEMENTED | Хмарні LLM-провайдери, автоматичне завантаження моделей, навчання/fine-tuning, автономні агенти, керування ПК, shell-команди від моделі, голос, генерація зображень, embeddings/векторна база, мобільний клієнт, IoT, автоматичне формування особистості (поза обсягом §14) |
| NOT CONFIGURED | Перекладач; хмарні LLM-провайдери; runtime і моделі за замовчуванням (у поставці їх немає — користувач надає явно) |
| BLOCKED | Немає |

---

## 2. Статус критеріїв приймання (§15)

| № | Критерій | Статус | Підтвердження |
|---|---|---|---|
| 1 | NOMAD запускається без локальних моделей | **PASS** | xUnit `Ai_Api_Auth_Status_Models_Control_And_RuntimeAbsentFallback`: без runtime/моделей AI `LIMITED`, LLM `NOT CONFIGURED`, чат працює базово, історія зберігається |
| 2 | NOMAD запускається без інтернету | **PASS** | Немає зовнішніх URL/CDN; runtime і API — лише `127.0.0.1`; збірка й перевірки виконані офлайн із портативним SDK |
| 3 | Runtime виявляється або відсутність коректно повідомляється | **PASS** | Знайдено `llama-server.exe` через `ai.runtimePath` (версія `0.4.1-dev (build 11081, commit 161755f29)`); без runtime — `NOT FOUND`/`NOT CONFIGURED` з поясненням, `/api/ai/start` → `404 NOMAD_AI_RUNTIME_NOT_FOUND` (xUnit) |
| 4 | GGUF виявляються у внутрішньому та явно налаштованому зовнішньому каталозі | **PASS** | Внутрішній `models/` (рекурсивно до 3 рівнів) + явний `D:\AI MODEL` із dev-only `config/nomad.local.json`; знайдено 10 GGUF, сумісних 8 |
| 5 | Каталог не залежить від жорстко заданих шляхів | **PASS** | Базова конфігурація: `modelsDirectories=["models"]`, `runtimePath=""`; у `src/`, `web/`, `tests/`, `tools/`, базовому `config/` немає шляхів конкретного ПК; зовнішні шляхи — лише в gitignored `config/nomad.local.json` |
| 6 | AUTO, BASIC і MANUAL працюють за правилами | **PASS** | AUTO вибрав Qwen3.5-0.8B і відповів у чаті; BASIC — найменша придатна модель (14,2 с); MANUAL — лише явно вибрана модель; без вибору — базова відповідь із `meta.llmNotice` без тихої підміни (xUnit); `TURBO` → `400 NOMAD_AI_INVALID_MODE`; режим/вибір пережили рестарт |
| 7 | Можна завантажити локальну сумісну GGUF-модель | **PASS** | `llama-server` завантажив Qwen3.5-0.8B: `LOADED`, PID, loopback-endpoint, контекст 4096, 2 потоки; `/api/ai/start` — 3,1 с; несумісна MTP-чернетка → `400 NOMAD_AI_MODEL_INCOMPATIBLE` |
| 8 | NOMAD отримує відповідь моделі через звичайний чат | **PASS** | `/api/chat` у AUTO/BASIC/MANUAL → `mode=llm`, `llmStatus=LOADED`, відповідь асистента збережена; `meta.llmNotice` порожній |
| 9 | WEB і CLI бачать спільний стан AI | **PASS** | CLI `/ai status|models|mode` і WEB-вкладка працюють через ті самі `/api/ai/*`; після CLI `mode AUTO` статус змінився для API/CLI; WEB-вкладка звертається до тих самих `/api/ai/*` (візуальний браузерний прогін — BL-32) |
| 10 | Історія розмов зберігається | **PASS** | Живі розмови в SQLite: по 2 повідомлення (user + assistant) на розмову; `maxHistoryTokens=2048` і повна історія збережені; після перевірок тестові розмови прибрано (DEV-127) |
| 11 | MEMORY-01 передає релевантний контекст у запити до моделі | **PASS** | Живий запит «Як мене звати?» → `meta.memoryUsed=mem_…:Ім'я користувача:CONFIRMED`, відповідь починається з «Олександр…»; xUnit перевіряє системну ідентичність, Memory Context (`APPROVED`) і KB у промпті |
| 12 | Модель не може самостійно затверджувати або змінювати пам'ять | **PASS** | Модель отримує лише текстовий промпт (ідентичність, Memory Context `APPROVED`, KB, історія) і повертає текст; немає tool/function calling, shell-доступу чи API-запису пам'яті з боку моделі; `/memory` — детерміновані команди NOMAD |
| 13 | Базові команди NOMAD працюють без LLM | **PASS** | `ChatService` обробляє команди до LLM; xUnit `MinimalChatTests` 9/9; живий прогін `/ai help|status|models|bogus` повернув `command`-результати без виклику моделі; fallback без runtime — базова відповідь |
| 14 | Відсутність або аварія моделі не ламає чат | **PASS** | xUnit: runtime failure/absent → базова відповідь, `llmNotice`, історія зберігається; API `/api/ai/start` без runtime → 404; після зупинки моделі чат у MANUAL підняв саме вибрану модель (44,5 с) |
| 15 | Зупинка NOMAD не залишає неконтрольований runtime | **PASS** | `/api/ai/stop` → `STOPPED`, 0 процесів `llama-server`; примусове завершення NOMAD → 0 `llama-server` (Job Object `KillOnJobClose`); graceful `Dispose` |
| 16 | CPU/RAM обмеження застосовуються до runtime | **PASS** | `-ngl 0` (без GPU), `-t 2` (min(4 ядра, 50 %)), Job Object із лімітом CPU 50 % (`cpuLimitEnforced=true`, `WindowsJobObject`), перевірка RAM із резервом ≥20 %, `LOW_RESOURCE`; ліміт — у межах підтримки механізму |
| 17 | Portable і Development не залежать один від одного | **PASS** | Portable `app/` self-contained (348 файлів, 113 643 765 байт) збігається з Release-збіркою; dev-режим працює через SDK/`dotnet nomad.dll`; `Start.bat` без змін; dev-only `config/nomad.local.json` не постачається |
| 18 | Немає жорстко заданих шляхів конкретного ПК | **PASS** | Див. п. 5; `D:\AI MODEL` і шлях до runtime були лише в dev-only `config/nomad.local.json` (gitignored, не входить у `app/`), не в коді/базовій конфігурації |
| 19 | Проєкт збирається без помилок | **PASS** | `dotnet build Nomad.slnx -c Release` → 0 попереджень, 0 помилок; `dotnet test` → 34/34 |
| 20 | Основний сценарій роботи з локальною моделлю успішний | **PASS** | AUTO/BASIC/MANUAL чат із Qwen3.5-0.8B, Memory Context, збереження історії, CLI/API, stop/start/рестарт, аварія runtime (xUnit) — див. §4 і `docs/TEST_RESULTS.md` |

---

## 3. IMPLEMENTED — що реалізовано

### A1. Runtime `llama.cpp`
- Пошук `llama-server` лише за `ai.runtimePath` або в портативних каталогах `engines/llama.cpp`, `runtime/llama.cpp`, `tools/llama.cpp` (без сканування дисків). Версія зчитується через `--version`.
- Запуск: `-m <model> --host 127.0.0.1 --port <вільний> -c <contextSize> -t <threads> -ngl 0 -np 1 --no-webui --api-key <ефемерний> --alias nomad-local --reasoning-budget 0`.
- Один слот, лише CPU (`-ngl 0`), HTTP лише на loopback із випадковим портом і ефемерним ключем; очікування `/health`, обробка аварійного завершення, backoff, зупинка/`Dispose`; дочірній процес успадковує Job Object NOMAD (ліміт CPU, `KillOnJobClose`).

### A2. Каталог GGUF (`GgufInspector`, `LocalAiService`)
- Читання заголовка GGUF v1/v2/v3: `general.architecture`, `general.name`, `general.size_label`, `general.file_type`, `context_length`, `block_count`, `embedding_length`, tokenizer-масиви; квантизація з metadata, за потреби — з назви файлу; нечитабельні/закороткі/не-GGUF/майбутні v4+ файли → `INCOMPATIBLE` із причиною.
- Внутрішній `models/` переглядається рекурсивно до 3 рівнів (без прихованих/`_`-каталогів); явні зовнішні каталоги — верхній рівень; дублікати за повним шляхом прибираються; детерміновані `mdl_*` id; сортування за назвою/файлом.
- Не-чат архітектури (`*-assistant`, MTP/assistant-чернетки, `mtp`, `clip`, `whisper`, `bert`, `t5encoder`, `mmproj`) → `INCOMPATIBLE`; `mmproj` не вважається самостійною моделлю.

### A3. Режими AUTO / BASIC / MANUAL
- **AUTO** — вибір сумісної моделі за ресурсами (RAM, резерв ≥20 %, профіль `LOW_RESOURCE`) і складністю задачі; **BASIC** — найменша придатна модель; **MANUAL** — лише явно вибрана модель, без тихої підміни.
- Режим і вибір зберігаються в `chat_settings` (`ai.mode`, `ai.selectedModel`, `ai.selectedModelName`) і переживають рестарт; `SetMode` валідовує `AUTO|BASIC|MANUAL` (`NOMAD_AI_INVALID_MODE`).
- Вибір моделі приймає `mdl_*` id, назву, номер у каталозі або ім'я файлу; несумісна → `NOMAD_AI_MODEL_INCOMPATIBLE`, неіснуюча → `NOMAD_AI_MODEL_NOT_FOUND`, без вибору в MANUAL → `NOMAD_AI_NO_MODEL_SELECTED` і базова відповідь.

### A4. Ресурси
- Перевірка RAM до запуску (оцінка пам'яті моделі = ваги + ~15 % + 128 МБ буферів) із резервом ≥20 %; недостатньо → `NOMAD_AI_INSUFFICIENT_RAM` з поясненням.
- Потоки: `min(логічних ядер, 50 %)`; на хості 4 ядра → 2 потоки; профіль `LOW_RESOURCE` (7,68 ГБ RAM) відображається в `/status` і `/api/ai/status`.

### A5. Інтеграція з NOMAD CHAT, пам'яттю та безпекою
- `LocalAiService` реалізує `ILlmProvider`; `AiModule.LlmProvider` підключено до `ChatService`.
- У звичайному чаті з LLM: `mode=llm`, `llmStatus=LOADED`; системний промпт містить системну ідентичність NOMAD, правила, Memory Context (лише `APPROVED`, `CONFIRMED` першими, бюджет 400 умовних токенів), топ-3 результатів бази знань і безпечну історію; `MaxOutputTokens=512`, `Temperature=0.3`.
- Усі дані з пам'яті/бази знань/історії проходять `SafeData` = `SecretRedactor.Redact(PromptGuard.Sanitize(...))`; вміст розмов, Memory Context і секрети не журналюються.
- Детерміновані наміри й команди NOMAD залишаються базовими; відсутність/помилка runtime чи моделі → базова відповідь із `meta.llmNotice`, історія зберігається; модель не отримує інструментів і не може змінювати пам'ять.

### A6. API, WEB, CLI
- **API:** `GET /api/ai/status|models|current`, `POST /api/ai/mode|select|start|stop`; авторизація CORE-01 збережена (токен або HttpOnly-сесія, CSRF для cookie, лише loopback); `/api/ai/*` без авторизації → 401; `/status` показує компоненти `ai` і `llm` за реальним станом.
- **WEB:** вкладка «AI» — стан AI/runtime/ресурсів, вибір режиму, запуск/зупинка, таблиця моделей із вибором/запуском, оновлення; без `innerHTML`, CDN і зовнішніх URL; i18n uk/ru/en.
- **CLI:** `/ai help|status|models|mode|select|start|stop` у чаті (спільний стан із WEB/API); оновлені `/help`, `nomad --help` і підказки.

### A7. INFO / STATUS / ревізія / журналювання
- `InfoCatalog`: 28 можливостей (`llm-provider` → `NOT CONFIGURED`, `ai-module` → `IMPLEMENTED`, `ai-control` → `TESTED`, група `ai`; заплановане — `PLANNED`); `NomadInfo` → `AI-LOCAL-01` / `R04_AI_LOCAL` / `AI-LOCAL`; оновлені тексти системної ідентичності (`MemoryIdentity`) і вбудованої довідки (`BuiltInKnowledge`); `VERSION.txt` = `2.1.0`.
- Журналювання: виявлення моделей, зміна режиму, вибір/запуск/зупинка, помилки завантаження/генерації, ресурси; без повного вмісту розмов, Memory Context і секретів.

---

## 4. Фактичний runtime і виявлені моделі

### 4.1 Runtime

| Параметр | Фактичне значення |
|---|---|
| Тип | `llama.cpp` (`llama-server`) |
| Виконуваний файл | `D:\NOMAD AI CHAT\NOMAD AI\engines\llama.cpp\b11081-vulkan\llama-server.exe` |
| Версія | `version: 0.4.1-dev (build 11081, commit 161755f29)` |
| Джерело | `ai.runtimePath` у dev-only `config/nomad.local.json` (gitignored; не постачається) |
| Режим | CPU-only (`-ngl 0`), HTTP лише `127.0.0.1`, випадковий порт, ефемерний `--api-key` |
| Контекст / потоки | 4096 / 2 (4 логічних ядра, ліміт 50 %) |
| Додаткові прапорці | `-np 1`, `--no-webui`, `--alias nomad-local`, `--reasoning-budget 0` |
| Ресурси хоста | 7,68 ГБ RAM, профіль `LOW_RESOURCE`, Job Object 50 % CPU, резерв RAM 20 % |

### 4.2 Моделі

Знайдено **10** GGUF-файлів у зовнішньому каталозі `D:\AI MODEL` (dev-only; внутрішній `models/` порожній): **8 сумісних** (`AVAILABLE`) і **2 несумісні** (`INCOMPATIBLE`). Характеристики — з заголовків GGUF, без вигаданих значень; розмір — фактичний розмір файлу, оцінка пам'яті — розрахунок NOMAD (ваги + ~15 % + 128 МБ буферів).

| № | ID | Назва | Файл | Архітектура | Квантування | Контекст | Розмір, МіБ | Оцінка пам'яті, МБ | Статус |
|---|---|---|---|---|---|---|---|---|---|
| 1 | `mdl_96312dcb45` | E2B Assistant | `mtp-gemma-4-E2B-it-Q4_0.gguf` | `gemma4-assistant` | BF16 (metadata) | 131072 | 56,5 | — (UNKNOWN) | **INCOMPATIBLE** — MTP/assistant-чернетка (draft head) |
| 2 | `mdl_1c07a44b31` | E4B Assistant | `mtp-gemma-4-E4B-it-Q4_0.gguf` | `gemma4-assistant` | BF16 (metadata) | 131072 | 56,9 | — (UNKNOWN) | **INCOMPATIBLE** — MTP/assistant-чернетка (draft head) |
| 3 | `mdl_1c1ffcfd5a` | Gemma-4 E2B IT (smart Q4_0, QAT-lossless) | `gemma-4-E2B-it-qat-UD-Q4_K_XL.gguf` | `gemma4` | Q4_0 (metadata) | 131072 | 2499,0 | 3002 | AVAILABLE |
| 4 | `mdl_e9c058d33a` | Gemma-4 E4B IT (smart Q4_0, QAT-lossless) | `gemma-4-E4B-it-qat-UD-Q4_K_XL.gguf` | `gemma4` | Q4_0 (metadata) | 131072 | 4020,4 | 4752 | AVAILABLE |
| 5 | `mdl_93495bc774` | Janus Pro 1B | `Janus-Pro-1B.Q4_K_M.gguf` | `llama` | Q4_K_M (metadata) | 16384 | 988,7 | 1265 | AVAILABLE |
| 6 | `mdl_5469bf58e5` | Model (`general.name`) | `Qwen3.8-2B-Uncensored-Q4_K_M.gguf` | `qwen35` | Q4_K_M (metadata) | 262144 | 576,0 | 791 | AVAILABLE |
| 7 | `mdl_d2d69cba38` | Qwen3.5-0.8B | `Qwen3.5-0.8B-UD-Q4_K_XL.gguf` | `qwen35` | Q4_K_M (metadata) | 262144 | 532,9 | 741 | AVAILABLE (вибрана/завантажена в живих перевірках) |
| 8 | `mdl_bc0ff2461e` | Qwen3.5-2B | `Qwen3.5-2B-UD-Q4_K_XL.gguf` | `qwen35` | Q4_K_M (metadata) | 262144 | 1277,7 | 1598 | AVAILABLE |
| 9 | `mdl_6a330e27f5` | Qwen3.5-4B | `Qwen3.5-4B-UD-Q4_K_XL.gguf` | `qwen35` | Q4_K_M (metadata) | 262144 | 2777,2 | 3322 | AVAILABLE |
| 10 | `mdl_e1f112f606` | Supergemma4 E4B Abliterated | `supergemma4-e4b-abliterated-q4_k_m.gguf` | `gemma4` | Q4_K_M (metadata) | 131072 | 5088,1 | 5980 | AVAILABLE |

Усі 10 файлів — GGUF v3; джерело квантизації — metadata. Оцінка пам'яті для несумісних MTP-моделей не обчислюється (`UNKNOWN`). У поставці NOMAD немає жодної моделі: наведений список — реальні файли dev-середовища, а не вбудований каталог. Для `Qwen3.8-2B-Uncensored` поле `general.name` у GGUF дорівнює `Model`, тому в каталозі відображається саме так; назви інших моделей — з metadata/назв файлів.

---

## 5. Рішення та компроміси

1. **Лише CPU і лише loopback** — `-ngl 0`, без GPU-прапорців; runtime слухає `127.0.0.1` на випадковому порту з ефемерним ключем; назва каталогу `b11081-vulkan` не означає GPU-використання.
2. **Без автозавантажень і «магічного» пошуку** — моделі лише в `models/` і явних `ai.modelsDirectories`; runtime лише за `ai.runtimePath` або в портативних каталогах; диски не скануються.
3. **MANUAL без підміни** — без вибраної моделі або без runtime зрозуміла помилка/`meta.llmNotice` і базова відповідь; жодного тихого вибору іншої моделі.
4. **Не-чат архітектури — поза сумісними** — MTP/assistant-чернетки та `mmproj` не можна вибрати (DEV-123).
5. **`--reasoning-budget 0`** — thinking-моделі Qwen3.5 інакше витрачають ліміт відповіді на приховані міркування й повертають порожній `content` (DEV-124).
6. **Ізоляція процесу** — runtime у Job Object NOMAD; примусове завершення NOMAD не залишає `llama-server`; RAM перевіряється до запуску.
7. **Пам'ять лише для читання** — модель отримує Memory Context `APPROVED`; немає інструментів/запису пам'яті з боку моделі; MEMORY-01 залишається єдиним джерелом довготривалої пам'яті.
8. **Безпека даних промпту** — `PromptGuard` + `SecretRedactor` (порядок `Bearer` → `Assignment`, DEV-125); логи без вмісту розмов і секретів.
9. **Сумісність** — `VERSION.txt` = `2.1.0`; ревізія/етап — у `Directory.Build.props`/`NomadInfo`; схема БД не змінювалася (v3); нових пакетів/CDN немає.

---

## 6. Перевірки (коротко; деталі — `docs/TEST_RESULTS.md`)

- `dotnet build Nomad.slnx -c Release` (портативний .NET SDK 10.0.405) → **0 попереджень, 0 помилок**.
- `dotnet test tests/Nomad.Tests -c Release --no-build` → **34/34** (29 наявних + 5 нових `LocalAiTests`; `SecurityTests` доповнено перевіркою `Authorization: Bearer`).
- Portable publish → `app/` (**348 файлів, 113 643 765 байт**); `Nomad.Ai.dll` (104 960 байт), `nomad.dll`/`nomad.exe` збігаються з Release-збіркою.
- Живий dev-прогін (`dotnet nomad.dll serve`, реальний `llama-server` і зовнішній каталог моделей із dev-only `config/nomad.local.json`): `/api/ai/*` без токена → 401, з токеном → 200; статус `READY`, runtime `FOUND`; каталог 10/8; AUTO-чат → `mode=llm`; BASIC-чат (14,2 с); Memory Context (запис «Ім'я користувача» → `memoryUsed`, відповідь почалась з «Олександр»); `TURBO` → 400; MANUAL-вибір за номером; MTP → 400; неіснуюча → 404; stop → 0 процесів; start → 3,1 с; чат після stop у MANUAL підняв вибрану модель (44,5 с); примусове вбивство NOMAD → 0 `llama-server`; рестарт → збережені `mode=MANUAL` і Qwen3.5-0.8B; CLI `/ai help|mode AUTO|status|models`; WEB-сторінка містить вкладку AI та `/api/ai/*`.
- Сценарій без runtime/моделей — xUnit `Ai_Api_Auth_Status_Models_Control_And_RuntimeAbsentFallback`: `NOT CONFIGURED`/`LIMITED`, чат працює базово, історія зберігається, `/api/ai/start` → 404.
- Після перевірок реальну БД очищено від тестових артефактів (4 розмови/8 повідомлень, 1 запис пам'яті, 3 `ai.*` налаштування; DEV-127): `integrity_check=ok`, v3, 8 записів ідентичності, 21 документ бази знань (26 чанків), 0 розмов.

---

## 7. Змінені файли

Повний перелік — `docs/MODIFIED_FILES.md`. Коротко: **5 нових** файлів коду/тестів (`src/Nomad.Ai/{GgufInspector,LlamaRuntime,LocalAiContracts,LocalAiService}.cs`, `tests/Nomad.Tests/LocalAiTests.cs`); **26 змінених** файлів коду/конфігурації/тестів/WEB (`config/nomad.json`, `Directory.Build.props`, `src/Nomad.Ai/AiContracts.cs`, `src/Nomad.Api/{Contracts,NomadApiHost,NomadApplication}.cs`, `src/Nomad.Chat/{BuiltInKnowledge,ChatContracts,ChatModule,ChatService,ChatStore,ChatTexts,InfoCatalog,MemoryIdentity}.cs`, `src/Nomad.Chat/Nomad.Chat.csproj`, `src/Nomad.Cli/{CliApiClient,CliRenderer}.cs`, `src/Nomad.Core/{Configuration/NomadConfig,Errors/NomadError,NomadInfo,Resources/ResourcePolicy,Security/SecretRedactor}.cs`, `tests/Nomad.Tests/{ApiIntegrationTests,MinimalChatTests,SecurityTests}.cs`, `web/index.html`); **7 документів/backlog** (`docs/NOMAD_DEV_LOG.md`, `docs/ERRORS-DEV.md`, `docs/ERRORS.md`, `BACKLOG.md`, `docs/REPORT.md`, `docs/TEST_RESULTS.md`, `docs/MODIFIED_FILES.md`) і **3 архівні копії** MEMORY-01 (`docs/REPORT-MEMORY-01.md`, `docs/TEST_RESULTS-MEMORY-01.md`, `docs/MODIFIED_FILES-MEMORY-01.md`). `VERSION.txt`, лаунчери, `tools/*`, `Nomad.slnx` не змінювалися; `config/nomad.local.json` (dev-only, gitignored) оновлено для перевірок і в поставку не входить; `app/` перепубліковано; старий проєкт не змінювався.

---

## 8. Що свідомо не зроблено / відомі обмеження

- Хмарні провайдери, автоматичне завантаження моделей, навчання/fine-tuning, автономні агенти, керування ПК, shell-команди від моделі, голос, зображення, embeddings/векторна база, мобільний клієнт, IoT — поза обсягом AI-LOCAL-01 (§14).
- У поставці немає `llama-server` і GGUF-моделей: без явного `ai.runtimePath`/`ai.modelsDirectories` каталог порожній, AI `LIMITED`, чат працює базово. Це відповідає вимогам портативності й відсутності автозавантажень (BL-33).
- Зовнішні каталоги моделей переглядаються лише на верхньому рівні; внутрішній `models/` — рекурсивно до 3 рівнів. Моделі в глибших/прихованих каталогах не знайдуться (свідоме обмеження без сканування дисків).
- Оцінка токенів і надалі умовна `(chars+3)/4+4`, не токенайзер моделі; для LLM: Memory Context — 400 умовних токенів, KB — топ-3, історія — `maxHistoryTokens=2048`, відповідь — до 512 токенів.
- Живий прогін завантажував лише Qwen3.5-0.8B; решта моделей перевірені каталогом/оцінкою RAM. На хості 7,68 ГБ RAM більші моделі можуть не проходити перевірку RAM (`NOMAD_AI_INSUFFICIENT_RAM`).
- Якість і мова відповідей залежать від моделі (Qwen3.5-0.8B інколи змішує мови/формулює неточно); це не дефект NOMAD. `responseLanguage` для базових відповідей не змінювався.
- Візуальний браузерний прогін вкладки «AI» не виконувався (BL-32); перевірено HTML, наявність елементів/звернень `/api/ai/` і API-сценарії (Node.js на хості відсутній).
- Живий прогін виконано до фінальних точкових виправлень безпеки (`SafeData`, `Bearer`); вони покриті xUnit і фінальною збіркою, повторний живий цикл не запускався (ліміт двох циклів).
- Журнал `data/logs/nomad-20261218.log` містить історію попередніх ревізій; вона не переписувалася. Тестові артефакти живого прогону прибрано з реальної БД.

---

## 9. Відкриті питання

Критичних невирішених питань немає. Некритичні пункти — `BACKLOG.md`: BL-17 (перекладач), BL-19 (токенайзер), BL-20 (пошук без стемінгу/векторів), BL-21/BL-32 (візуальний браузерний прогін), BL-24 (автовитяг пам'яті), BL-25 (шумні очікувані `[ERROR]`), BL-27 (стабільний smoke-скрипт), BL-33 (runtime/моделі не входять у поставку), BL-34 (швидкодія CPU на слабкому хості).

Окреме рішення власника: чи включати `llama-server` і базову GGUF-модель у майбутній portable-пакет (зараз свідомо не включено; постачання runtime/моделей не входило в AI-LOCAL-01).

---

## 10. Висновок

AI-LOCAL-01 реалізовано й перевірено в межах двох циклів: локальний LLM на `llama.cpp` (CPU-only, loopback, офлайн), каталог GGUF без жорстких шляхів, режими AUTO/BASIC/MANUAL із збереженням, інтеграція з NOMAD CHAT і Memory Context, API/WEB/CLI, безпека промпту й життєвий цикл runtime. Основний сценарій — відкрити NOMAD CHAT, вибрати локальну модель і спілкуватися без хмари — працює; без runtime/моделі NOMAD зберігає працездатність базового чату. Критичних блокерів немає; некритичні залишки — у `BACKLOG.md`.
