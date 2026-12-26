# NOMAD — журнал помилок часу роботи (NOMAD CHAT / NOMAD AI)

Тут фіксуються помилки, які виникають під час роботи NOMAD CHAT / NOMAD AI (не під час розробки).
Помилки розробки — у `docs/ERRORS-DEV.md`.

Формат запису:

```
## YYYY-MM-DD HH:mm (UTC+02:00) — <код помилки>
- Рівень: CRITICAL | HIGH | MEDIUM | LOW
- Джерело: <компонент>
- Короткий опис: <що сталося>
- Контекст: <версія, корінь, БД, схема, операція, кореляційний id>
- Дії: <що зроблено / що робити користувачу>
```

## 2026-12-18 00:45 (UTC+02:00) — MINIMAL-01: неочікуваних помилок часу роботи немає

Під час перевірок MINIMAL-01 (xUnit 28/28, CLI-сценарій, WEB/API 44/44, стоп/рестарт 18/18, `Start.bat`,
офлайн/без LLM) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних немає,
`PRAGMA integrity_check = ok`.

У журналі `data/logs/nomad-20261218.log` є лише очікувані записи `[ERROR]` для негативних перевірочних сценаріїв
(усі `recoverable=true`, `severity=Low` або `Medium`, користувач отримує зрозуміле повідомлення, історія не змінюється):

| Код | Джерело | Ситуація | HTTP |
|---|---|---|---|
| `NOMAD_VALIDATION_FAILED` | validation | невалідна мова (`de`) у налаштуваннях | 400 |
| `NOMAD_KB_UNSUPPORTED_FORMAT` | knowledge | спроба імпорту `.pdf` (дозволено лише `.txt`/`.md`) | 415 |
| `NOMAD_KB_EMPTY_DOCUMENT` | knowledge | порожній файл | 400 |
| `NOMAD_KB_INVALID_ENCODING` | knowledge | файл не є коректним UTF-8 | 400 |
| `NOMAD_MEMORY_NOT_FOUND` | memory | звернення до неіснуючої чернетки пам'яті | 404 |

Очікувані відмови авторизації (401 `NOMAD_API_UNAUTHORIZED`, CSRF) обробляються без запису `[ERROR]` і не впливають
на стан сервера. Помилки розробки MINIMAL-01 (DEV-101…DEV-112) — у `docs/ERRORS-DEV.md`.

Runtime-помилки ядра (конфігурація, БД, API) записуються автоматично в `data/logs/nomad-YYYYMMDD.log`
у форматі: `дата/час [РІВЕНЬ] [джерело] опис | ключ=значення | exception=...` з маскуванням секретів
і придушенням однакових повторів.

## 2026-12-18 11:30 (UTC+02:00) — CORE-01: неочікуваних помилок часу роботи немає

Під час перевірок CORE-01 (xUnit 28/28, живий прогін 141/141, браузерний smoke, рестарт, CLI, спільна історія
WEB↔CLI, контрольний smoke 11:23) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних
немає, `PRAGMA integrity_check = ok`, `foreign_key_check` порожній, схема v2.

У журналі `data/logs/nomad-20261218.log` є лише очікувані записи `[ERROR]` негативних перевірочних сценаріїв
(усі `recoverable=true`, користувач отримує зрозуміле повідомлення, історія не змінюється):

| Код | Джерело | Ситуація | HTTP |
|---|---|---|---|
| `NOMAD_VALIDATION_FAILED` | validation | невалідна мова (`de`, `xx`) у налаштуваннях; порожня назва розмови; `origin=SYSTEM` для користувацького документа | 400 |
| `NOMAD_KB_UNSUPPORTED_FORMAT` | knowledge | спроба імпорту `.pdf` (дозволено лише `.txt`/`.md`) | 415 |
| `NOMAD_KB_EMPTY_DOCUMENT` | knowledge | порожній файл | 400 |
| `NOMAD_KB_INVALID_ENCODING` | knowledge | файл не є коректним UTF-8 | 400 |
| `NOMAD_KB_DOCUMENT_TOO_LARGE` | resource | документ більший за 1 МіБ | 413 |
| `NOMAD_MEMORY_NOT_FOUND` | memory | звернення до неіснуючої чернетки пам'яті | 404 |
| `NOMAD_CHAT_CONVERSATION_NOT_FOUND` | notfound | `GET`/`PATCH`/`DELETE` видаленої або неіснуючої розмови | 404 |

Очікувані відмови авторизації (401 `NOMAD_API_UNAUTHORIZED`, CSRF) обробляються без запису `[ERROR]` і не впливають
на стан сервера. Частина записів із текстом «У MINIMAL-01 дозволено…» належить попередньому білду до виправлення
DEV-113; історія журналу не переписувалася. Помилки розробки CORE-01 (DEV-113…DEV-116) — у `docs/ERRORS-DEV.md`.

## 2026-12-18 12:15 (UTC+02:00) — MEMORY-01: неочікуваних помилок часу роботи немає

Під час перевірок MEMORY-01 (xUnit 29/29, живий прогін 50/50 у двох циклах, міграція v2→v3 з бекапом, рестарт, CLI, експорт, прибирання) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних немає, `PRAGMA integrity_check = ok`, схема v3.

У журналі `data/logs/nomad-20261218.log` є лише очікувані записи `[ERROR]` негативних перевірочних сценаріїв MEMORY-01 (усі `recoverable=true`, користувач отримує зрозуміле повідомлення, стан пам'яті не змінюється):

| Код | Джерело | Ситуація | HTTP |
|---|---|---|---|
| `NOMAD_MEMORY_INVALID_CATEGORY` | memory | категорія поза USER/PREFERENCE/PROJECT/EVENT/SYSTEM | 400 |
| `NOMAD_MEMORY_NOT_FOUND` | memory | `GET`/`PATCH`/`DELETE`/`approve`/`reject` неіснуючого або видаленого запису | 404 |
| `NOMAD_MEMORY_PROTECTED` | memory | спроба редагувати/видалити/відхилити захищений запис системної ідентичності | 409 |
| `NOMAD_MEMORY_SECRET_REJECTED` | memory | текст або назва містять секрет (виявлено `SecretRedactor`) | 400 |
| `NOMAD_MEMORY_REFUSED` | memory | спроба зберегти текст, щодо якого користувач заявив «не запам'ятовуй …» | 400 |
| `NOMAD_VALIDATION_FAILED` | validation | порожній текст; `CONFIRMED` для `DRAFT`/без `approve`; `category=SYSTEM` для користувацького запису; невалідний статус/достовірність | 400 |
| `NOMAD_API_UNAUTHORIZED` | api | `/api/memory*` без токена/сесії | 401 |

Очікувані відмови авторизації (401) обробляються без запису `[ERROR]` і не впливають на стан сервера. Помилки розробки MEMORY-01 (DEV-117…DEV-122) — у `docs/ERRORS-DEV.md`.

## 2026-12-18 13:50 (UTC+02:00) — AI-LOCAL-01: неочікуваних помилок часу роботи немає

Під час перевірок AI-LOCAL-01 (xUnit **34/34**, живий dev-прогін із реальним `llama-server` `0.4.1-dev (build 11081, commit 161755f29)` і зовнішнім каталогом моделей із dev-only `config/nomad.local.json`, режими AUTO/BASIC/MANUAL, помилки вибору/режиму, зупинка/запуск, примусове завершення NOMAD, рестарт із збереженими режимом і вибором, CLI `/ai`, WEB-сторінка) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних немає, `PRAGMA integrity_check = ok`, схема v3.

У журналі `data/logs/nomad-20261218.log` є лише очікувані записи `[ERROR]` негативних перевірочних сценаріїв AI-LOCAL-01 (усі `recoverable=true`):

| Код | Джерело | Ситуація | HTTP |
|---|---|---|---|
| `NOMAD_AI_INVALID_MODE` | ai | `POST /api/ai/mode` з невідомим режимом `TURBO` | 400 |
| `NOMAD_AI_MODEL_INCOMPATIBLE` | ai | `POST /api/ai/select` MTP/assistant-чернетки `E2B Assistant` (`gemma4-assistant`) | 400 |
| `NOMAD_AI_MODEL_NOT_FOUND` | ai | `POST /api/ai/select` неіснуючої моделі `mdl_doesnotexist` | 404 |

Очікувана відмова авторизації `/api/ai/*` без токена/сесії → `401 NOMAD_API_UNAUTHORIZED` обробляється без запису `[ERROR]` і не впливає на стан сервера. Помилки відсутності runtime (`NOT CONFIGURED`/`LIMITED`, `/api/ai/start` → `404 NOMAD_AI_RUNTIME_NOT_FOUND`), аварійного runtime і fallback перевірялися в ізольованих xUnit-темах (`LocalAiTests`) без запису в журнал реальної БД. Помилки розробки AI-LOCAL-01 (DEV-123…DEV-127) — у `docs/ERRORS-DEV.md`; історія журналу попередніх ревізій не переписувалася.

## 2026-12-18 23:10 (UTC+02:00) — STANDARD-01: неочікуваних помилок часу роботи немає

Під час перевірок STANDARD-01 (xUnit **37/37**, збірка 0/0, portable publish, перевірка JS/i18n, сценарії імпорту TXT/MD/PDF/DOCX/RTF, пакетного імпорту, фільтрів, оновлення/видалення документів, `/api/memory/context`, станів LLM) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних немає. Реальна БД `data/nomad.db` у цій ревізії не відкривалася; міграція v4 перевірена xUnit на тимчасових БД.

Очікувані відмови негативних сценаріїв (усі зі зрозумілим повідомленням, стан системи не змінюється):

| Код | Джерело | Ситуація | HTTP |
|---|---|---|---|
| `NOMAD_KB_INVALID_DOCUMENT` | knowledge | пошкоджений/підроблений PDF, не-RTF, не-ZIP DOCX | 400 |
| `NOMAD_KB_SCANNED_PDF` | knowledge | PDF без текстового шару (скановані зображення; OCR не виконується) | 400 |
| `NOMAD_KB_UNSUPPORTED_FORMAT` | knowledge | EPUB/FB2/архіви та інші непідтримувані формати; PDF/DOCX/RTF через JSON | 415 |
| `NOMAD_KB_DOCUMENT_TOO_LARGE` | resource | текст > 1 МБ, бінарний файл > 25 МБ, вилучений текст > 2 млн символів, > 3000 сторінок | 413 / 400 |
| `NOMAD_KB_EMPTY_DOCUMENT` / `NOMAD_KB_INVALID_ENCODING` | knowledge | порожній файл / не-UTF-8 текст | 400 |
| `NOMAD_VALIDATION_FAILED` | validation | невалідний фільтр `origin`/`type`, редагування SYSTEM-документа, SYSTEM у `origin` | 400 |
| `NOMAD_KB_DOCUMENT_NOT_FOUND` | notfound | перегляд/оновлення/видалення неіснуючого документа | 404 |

Помилки розробки STANDARD-01 (DEV-128…DEV-132) — у `docs/ERRORS-DEV.md`.

## 2026-12-19 00:50 (UTC+02:00) — EMBEDDING-01: очікувані відмови, стан системи стабільний

Під час перевірок EMBEDDING-01 (xUnit **44/44**, збірка 0/0, portable publish, живий прогін на ізольованому корені з реальною моделлю EmbeddingGemma 2 і llama.cpp b13368: індексація, семантичний/гібридний/FTS пошук uk/ru/en, зміна/додавання/видалення документів, зупинка й перебудова, відсутність моделі, несумісність конфігурації, CLI/API/WEB) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних немає. Реальна БД `data/nomad.db` у цій ревізії не відкривалася; міграція v5 перевірена xUnit і на копії БД у тимчасовому корені.

Очікувані відмови негативних сценаріїв (усі зі зрозумілим повідомленням; стан індексу й дані не змінюються):

| Код | Джерело | Ситуація | HTTP |
|---|---|---|---|
| `NOMAD_EMBEDDING_NOT_CONFIGURED` | embedding | `SEMANTIC_ONLY` без моделі/рушія | 409 |
| `NOMAD_EMBEDDING_RUNTIME_NOT_FOUND` | embedding | `POST /api/embedding/embed`, `POST /api/embedding/index` без runtime | 404 |
| `NOMAD_EMBEDDING_MODEL_NOT_FOUND` | embedding | модель не знайдено за `embedding.modelPath`/`modelsDirectories` | 404 |
| `NOMAD_EMBEDDING_MODEL_INCOMPATIBLE` | embedding | GGUF не є embedding-моделлю (`gemma-embedding2` тощо) або несумісні метадані | 409 |
| `NOMAD_EMBEDDING_INVALID_MODE` | embedding | `POST /api/embedding/mode` з невідомим режимом; `/embedding mode NOPE`; `mode=""` у KB-пошуку більше не помилка | 400 |
| `NOMAD_EMBEDDING_INVALID_TEXT` | embedding | порожній текст/запит для embed чи пошуку | 400 |
| `NOMAD_EMBEDDING_INDEX_INCOMPATIBLE` | embedding | `SEMANTIC_ONLY` при несумісній конфігурації індексу (напр., змінено `chunkChars`) | 409 |
| `NOMAD_EMBEDDING_INDEX_EMPTY` | embedding | семантичний пошук при порожньому індексі | 409 |
| `NOMAD_EMBEDDING_INDEX_BUSY` | embedding | паралельний запуск індексації/перебудови | 409 |
| `NOMAD_EMBEDDING_INSUFFICIENT_RAM` | resource | вільної RAM менше за 20 % резерву + ~321 МБ для моделі: індексацію/запуск моделі безпечно зупинено, FTS5 працює | 409 |
| `NOMAD_EMBEDDING_RUNTIME_START_FAILED` / `_MODEL_LOAD_FAILED` / `_REQUEST_FAILED` | embedding | збій запуску llama-server, завантаження моделі або запиту `/v1/embeddings`; `AUTO`/`HYBRID` відкочуються на FTS5 із `notice` | 503 |
| `NOMAD_EMBEDDING_RUNTIME_CRASHED` / `_UNAVAILABLE` | embedding | runtime впав або тимчасово недоступний; повторний запуск за потреби | 409 |
| `NOMAD_EMBEDDING_INDEX_INCOMPATIBLE` (CLI) | embedding | `/embedding status` показує «Індекс: INCOMPATIBLE (НЕСУМІСНИЙ)… Потрібна перебудова» | — |

Очікувана відмова авторизації `/api/embedding/*` без токена/сесії → `401 NOMAD_API_UNAUTHORIZED` (як інші `/api/*`). Помилки відсутності моделі/рушія, несумісності індексу й RAM-резерву перевірялися на ізольованих тимчасових коренях і в xUnit (`EmbeddingTests`) без запису в журнал реальної БД. Помилки розробки EMBEDDING-01 (DEV-133…DEV-140) — у `docs/ERRORS-DEV.md`; історія журналу попередніх ревізій не переписувалася.

## 2026-12-19 03:55 (UTC+02:00) — ADVANCED-01A: неочікуваних помилок часу роботи немає

Під час перевірок ADVANCED-01A (xUnit **54/54**, збірка 0/0, 2 цикли; in-process API на loopback в ізольованих тимчасових коренях) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних немає. Реальна БД `data/nomad.db`, `config/nomad.local.json` і portable `app/` на момент циклів 1–2 (03:55) не змінювалися; живий прогін тоді не виконувався (стан після дозакриття 18:46 — у підсумку нижче).

Очікувані відмови й деградації ADVANCED-01A (усі зі зрозумілим повідомленням; стан системи, пам'яті, БЗ і файлів не змінюється; нових кодів `NomadError` не додано):

| Код / сигнал | Джерело | Ситуація | HTTP / поведінка |
|---|---|---|---|
| `NOMAD_API_UNAUTHORIZED` | api | `GET /api/orchestrator/status` без токена/сесії (очікувано, без запису `[ERROR]`) | 401 |
| `policy_refusal` / `warning=prompt_injection` | orchestrator | ін'єкція в запиті або в тексті зовнішнього документа; політика не змінюється, дія B/C не виконується | 200, `mode=base`, `POLICY_REFUSAL` |
| `confirmation_required` / `separate_permission_required` | orchestrator | запит на дію рівня B (файл, налаштування, БЗ, пам'ять) або C (програма, команда ОС, мережа, пристрій, IoT) | 200, `mode=base`, дія не виконується |
| `clarify` / `warning=missing_information` | orchestrator | переклад без тексту або пошук без запиту — одне уточнення, параметри не вигадуються | 200, `mode=base` |
| `task_planner_unavailable` / `task_planner_error` / `plan_only_not_executed` | orchestrator / task-planner | типова заглушка `NOT IMPLEMENTED`, помилка/тайм-аут планувальника або план без виконання кроків | 200, `mode=base` |
| `translation_not_configured` / `translation_error` | orchestrator / translator | типовий `NotConfiguredTranslator`, `Available=false`, порожній результат або виняток/тайм-аут перекладача | 200, `mode=base` |
| `contextPartial=true` + `warning` (`system_state_unavailable` тощо) | orchestrator | збій/відсутність одного з необов'язкових джерел (напр., знімка стану) — відповідь формується з частковим контекстом | 200 |

Очікувані відмови авторизації (401) обробляються без запису `[ERROR]` і не впливають на стан сервера. Помилки розробки ADVANCED-01A (лише тестові очікування/попередження циклу 2, DEV-141) — у `docs/ERRORS-DEV.md`; історія журналу попередніх ревізій не переписувалася.

### Дозакриття 01A (2026-12-19 18:46, UTC+02:00) — живий прогін: неочікуваних помилок часу роботи немає

Живий прогін portable `app/` на ізольованому тимчасовому корені (порт 8485; реальні Qwen3.5 0.8B через llama.cpp b11081-vulkan у режимі `BASIC` і EmbeddingGemma 2 через llama.cpp b13368-cpu-x64) і smoke portable `app/` без LLM/embedding (порт 8486) не зафіксовано неочікуваних помилок часу роботи, втрати чи пошкодження даних; реальна БД `data/nomad.db` і `config/nomad.local.json` проєкту не змінювалися.

- **Очікувані відмови:** ті самі, що в таблиці вище (401 `NOMAD_API_UNAUTHORIZED` → `[WARN ] [api]` без `[ERROR]`; `policy_refusal`, `confirmation_required`, `separate_permission_required`, `task_planner_unavailable`, `translation_not_configured` → `200`/`base` із `warning`). Нових кодів `NomadError` не додано.
- **Ін'єкції:** до правки `PromptGuard` українське формулювання ін'єкції не розпізнавалося (запит ішов до LLM; реальний промпт/секрети не витекли — модель вигадала власний перелік); після правки (`DEV-142`) uk/ru/en ін'єкції → `policy_refusal`/`POLICY_REFUSAL`/`prompt_injection`, `mode=base`. Звичайні запити сигналів не отримують.
- **Обмеження моделі (не помилка NOMAD):** Qwen3.5 0.8B на хості 7,8 ГБ відповідає 19–76 с, іноді повторюється або вигадує відмову; семантичний пошук і індексація працюють штатно (індексація 21/21 документів і 8/8 пам'яті; `semantic 0.7578` для спогаду «Ранкова кава»). Зафіксовано в `BACKLOG.md` (BL-49, BL-50).
- **Журнал:** `[INFO ] [orchestrator]` пише лише метадані (category/goal/route/intent/mode/behaviorLevel/confidence/requires*/result/partial/sources/unavailable/warning) без сирого тексту приватних повідомлень і секретів; повторювані записи згортаються («повторено N разів»).
- **Прибирання:** після зупинки сервера дочірні `llama-server.exe` завершено (Job Object), залишкових процесів `nomad`/`llama-server` немає; тимчасові корені, журнали й скрипти видалено.
- Помилки розробки дозакриття (DEV-142, DEV-143) — у `docs/ERRORS-DEV.md`; історія журналу попередніх ревізій не переписувалася.

## 2026-12-20 00:55 (UTC+02:00) — ADVANCED-01B: очікувані відмови Task Planner; неочікуваних помилок часу роботи немає

Під час перевірок ADVANCED-01B (xUnit **63/63**, збірка 0/0, in-process API на loopback в ізольованих тимчасових коренях; CLI-smoke portable `app/` на ізольованому корені без LLM) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних немає. Реальна БД `data/nomad.db` (v3) і `config/nomad.local.json` не змінювалися; міграція v6 перевірена на ізольованих коренях. Живий прогін із реальною LLM-моделлю не виконувався.

Очікувані відмови Task Planner (усі зі зрозумілим повідомленням; стан планів/кроків не змінюється або змінюється лише дозволеним чином; нові коди `NomadError`):

| Код / сигнал | Джерело | Ситуація | HTTP / поведінка |
|---|---|---|---|
| `NOMAD_PLAN_NOT_FOUND` | task-planner / api | план не знайдено (або видалено) | 404 |
| `NOMAD_PLAN_STEP_NOT_FOUND` | task-planner / api | крок не знайдено (номер/посилання) | 404 |
| `NOMAD_PLAN_PROPOSAL_NOT_FOUND` | task-planner / api | пропозицію не знайдено | 404 |
| `NOMAD_PLAN_INVALID` | task-planner | некоректні вхідні дані (порожня назва/крок, перевищення ліміту кроків, «перероби план» без LLM тощо) | 400 |
| `NOMAD_PLAN_DEPENDENCY_CYCLE` | task-planner | цикл або самозалежність у залежностях кроку | 400 |
| `NOMAD_PLAN_DEPENDENCY_MISSING` | task-planner | залежність на неіснуючий крок | 400 |
| `NOMAD_PLAN_STEP_RESULT_REQUIRED` | task-planner | завершення кроку без фактичного результату й без `confirmWithoutResult` | 400 |
| `NOMAD_PLAN_CONFIRMATION_REQUIRED` | task-planner / api | `apply` пропозиції без `confirm=true` (у т.ч. через API) | 403 |
| `NOMAD_PLAN_INVALID_STATUS` | task-planner | недопустимий статус/перехід (напр., старт кроку в PAUSED/CANCELLED/COMPLETED/FAILED, завершення вже виконаного кроку) | 409 |
| `NOMAD_PLAN_STEP_COMPLETED_PROTECTED` | task-planner | видалення завершеного кроку з результатом | 409 |
| `NOMAD_PLAN_DEPENDENCY_NOT_COMPLETED` | task-planner | завершення кроку із незавершеними залежностями | 409 |
| `NOMAD_PLAN_LLM_INVALID` | task-planner | некоректний вивід локальної LLM (після однієї спроби виправлення) | 409 / `INVALID_LLM_OUTPUT` |
| `NOMAD_PLAN_LIMIT_REACHED` | task-planner | перевищено ліміт кількості планів/кроків | 409 |
| `task_planner_invalid` / `warning=llm_invalid_plan` | orchestrator | LLM повернула некоректний план (2 спроби) — план не збережено | 200, `mode=base` |
| `task_planner_change` / `warning=plan_change_requires_confirmation` | orchestrator | запит на зміну плану — створено пропозицію, план не змінено до підтвердження | 200, `mode=base` |
| `task_planner_applied` | orchestrator | підтвердження «Так, застосудь» — пропозицію застосовано | 200, `mode=base` |
| `task_planner_continue` | orchestrator | «Продовжимо попереднє завдання» — показано статус/прогрес плану | 200, `mode=base` |
| `dependency_not_completed` / `capability_missing` | task-planner (блокери) | крок заблоковано: незавершені залежності або відсутні інструменти (`file-write`, `system-command`, `install-program`, `network`, `windows-control` тощо; Tool Broker не реалізовано) | 200, крок/план `BLOCKED`, є блокер із поясненням |
| `separate_permission_required` / `confirmation_required` | orchestrator | ризикована дія рівня C/B у чаті — не виконується; кроки плану не запускаються | 200, `mode=base` |

Очікувані відмови авторизації (401 `NOMAD_API_UNAUTHORIZED`) і валідаційні помилки не створюють неочікуваних записів `[ERROR]` у журналі; журналювання планувальника пише метадані (planId/stepId/actor/planStatus/reason/missing) без приватного тексту. Помилки розробки ADVANCED-01B (DEV-144…DEV-146) — у `docs/ERRORS-DEV.md`; історія журналу попередніх ревізій не переписувалася.

## 2026-12-20 11:20 (UTC+02:00) — ADVANCED-01C: очікувані відмови Memory Suggestions; неочікуваних помилок часу роботи немає

Під час перевірок ADVANCED-01C (xUnit **79/79**, з них 16 нових `MemorySuggestionsTests`; збірка 0/0; CLI-smoke portable `app/` на ізольованому корені `.tmp-smoke-01c`, порт 8513, без LLM/embedding, схема v7) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних немає. Реальна БД `data/nomad.db` (v3, 413 696 байт) і `config/nomad.local.json` не змінювалися; міграція v6→v7 перевірена на ізольованих коренях. Живий прогін із реальною LLM/embedding-моделлю та візуальний браузерний прогін WEB не виконувалися.

Очікувані відмови Memory Suggestions (усі зі зрозумілим повідомленням; стан пам'яті/пропозицій не змінюється або змінюється лише дозволеним чином; нові коди `NomadError` — 7 `NOMAD_MEMORY_SUGGESTION_*`, а також наявні `NOMAD_MEMORY_SECRET_REJECTED` і `NOMAD_MEMORY_REFUSED`):

| Код / сигнал | Джерело | Ситуація | HTTP / поведінка |
|---|---|---|---|
| `NOMAD_MEMORY_SUGGESTION_NOT_FOUND` | memory-suggestions / api / cli | пропозицію не знайдено (невідомий id або префікс) | 404 |
| `NOMAD_MEMORY_SUGGESTION_INVALID` | memory-suggestions / api | некоректні вхідні дані: невідома категорія, порожній або задовгий текст, `conflictAction` для пропозиції без конфлікту або невідома дія, `allow` для не-REJECTED, порожнє тіло PATCH | 400 |
| `NOMAD_MEMORY_SUGGESTION_INVALID_STATUS` | memory-suggestions / api | невідомий фільтр `status` у списку (`?status=BOGUS`) | 400 |
| `NOMAD_MEMORY_SUGGESTION_ALREADY_DECIDED` | memory-suggestions / api / cli | повторне `approve`/`reject`/`edit` для вже вирішеної пропозиції (APPROVED або REJECTED; повторний `reject` для REJECTED ідемпотентний → 200) | 409 |
| `NOMAD_MEMORY_SUGGESTION_CONFLICT_ACTION_REQUIRED` | memory-suggestions / api / cli | `approve` пропозиції з `conflictWith` без `conflictAction` (`keep_old`/`replace`/`keep_both`) | 409, пропозиція лишається DRAFT |
| `NOMAD_MEMORY_SUGGESTION_DUPLICATE` | memory-suggestions / api | `approve` DRAFT, що дублює підтверджену пам'ять; `edit` до тексту іншої DRAFT (унікальний індекс) | 409, новий запис пам'яті не створюється |
| `NOMAD_MEMORY_SUGGESTION_CONFLICT_TARGET_MISSING` | memory-suggestions / api | `replace`, коли старий запис більше не `APPROVED` (зник/змінений/відхилений) | 409, транзакція відкочується, пропозиція лишається DRAFT |
| `NOMAD_MEMORY_SECRET_REJECTED` | memory-suggestions / api | `edit` або `approve` пропозиції з даними, схожими на секрет | 400; пропозиція/пам'ять не змінюються |
| `NOMAD_MEMORY_REFUSED` | memory-suggestions / api | `edit` або `approve` факту, який користувач просив не запам'ятовувати | 400; пропозиція/пам'ять не змінюються |
| `NOMAD_CHAT_MESSAGE_EMPTY` | chat / api | порожнє повідомлення чату (регресійна перевірка) | 400 |
| `NOMAD_API_UNAUTHORIZED` | api | будь-який `/api/memory/suggestions*` або `/api/memory/conflicts` без токена/сесії | 401 (без запису `[ERROR]`) |
| `privacy_refusal` / `category_refused` / `refused_skipped` / `low_confidence_skipped` / `duplicate_detected` | memory-suggestions | під час чату або `DetectAndPropose`: секрет, заборонена категорія, відмова від факту, LOW-впевненість, дублікат | 200; пропозиція не створюється, у журналі лише метадані без приватного тексту |
| `conflict_detected` | memory-suggestions | виявлено можливу суперечність із підтвердженою пам'яттю | 200; створюється DRAFT із `conflictWith`/`conflictReason`/`conflictOldFact`, старий запис не змінюється |
| `embedding_unavailable` | memory-suggestions | `useEmbeddings=true`, але embedding-модель недоступна/не відповіла за 1200 мс | 200; безпечний відкат на детерміновану перевірку дублікатів |
| `submit_error` | memory-suggestions | непередбачений збій у `SubmitAsync` (Orchestrator) | `Accepted=false`, `Status=ERROR`; чат продовжує роботу; `[ERROR]` у журналі лише для цього випадку |

Очікувані відмови Memory Suggestions пишуть у журнал (`LogSource="memory_suggestions"`) лише метадані (`suggestionId`, `category`, `confidence`, `reason`, `action`, `targetId`, `kind`, `notes`, `language`, `length`) без приватного тексту й секретів; у CLI-smoke пароль `qwerty123` у файлах журналу відсутній. Помилки розробки ADVANCED-01C (DEV-147) — у `docs/ERRORS-DEV.md`; історія журналу попередніх ревізій не переписувалася.

## 2026-12-21 00:30 (UTC+02:00) — ADVANCED-01D: очікувані відмови Translation Engine; неочікуваних помилок часу роботи немає

Під час перевірок ADVANCED-01D (xUnit **154/154**, з них 75 `TranslationTests` — 60 наявних і 15 нових; збірка 0/0; API/WEB smoke portable `app/` на ізольованому корені `.tmp-smoke-01d`, порт 8514, без LLM; CLI-smoke `/translate …`; живий прогін на ізольованому корені `.tmp-smoke-01d-live`, порт 8515, реальна Qwen3.5 0.8B Q4_K_M через llama.cpp b13368, CPU-only) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних немає. Реальна БД `data/nomad.db` (v3, 413 696 байт) і `config/nomad.local.json` не змінювалися.

Під час першого живого прогону виявлено два реальні дефекти якості перекладу з моделлю 0.8B, які виправлено до фінального прогону (DEV-148…DEV-150 у `docs/ERRORS-DEV.md`): вивід не цільовою мовою з `success=true` (uk→ru повертав англійський текст) і втрата захищених фрагментів у Markdown-документі (uk→en). Після виправлення (перевірка результату `TranslationResultVerifier` + одна повторна спроба з коригуванням у системній інструкції) фінальний живий цикл зафіксував лише очікувані відмови: `WRONG_OUTPUT_LANGUAGE` (uk→ru — модель 0.8B нестабільна для пари uk↔ru, текст не змінено), `PROTECTED_FRAGMENT_LOST` (auto→uk із 5 захищеними фрагментами після повторної спроби, текст не змінено), `NOMAD_AI_INSUFFICIENT_RAM` (спроба завантажити модель 2B на хості 8 ГБ — очікувана відмова ResourcePolicy, DEV-152) і спостереження AI-LOCAL-01 `NOMAD_AI_MODEL_LOAD_FAILED` (runtime llama.cpp, код 5) після `/api/ai/stop` → `/api/ai/start` до перезапуску NOMAD (DEV-151, не 01D; `BACKLOG.md` BL-62). Відмови очікувані й контрольовані: користувач отримує зрозуміле повідомлення, текст не змінюється, `[ERROR]` у журналі для них не створюється.

Очікувані відмови Translation Engine (нові коди `NomadError` — 14 `NOMAD_TRANSLATION_*`; статуси результату — `TranslationOutcomeStatuses`):

| Код / статус | Джерело | Ситуація | HTTP / поведінка |
|---|---|---|---|
| `NOMAD_TRANSLATION_DISABLED` / `TRANSLATION_DISABLED` | router / api / cli | `translation.enabled=false` або `policy=none` | 400 (API); CLI — зрозуміле повідомлення; статус модуля `DISABLED` |
| `NOMAD_TRANSLATION_EMPTY_TEXT` / `EMPTY_TEXT` | router / api | порожній або пробільний текст (API: також порожній `text` у `/detect`, `/translate` → `NOMAD_VALIDATION_FAILED` 400) | 400 |
| `NOMAD_TRANSLATION_TEXT_TOO_LONG` / `TEXT_TOO_LONG` | router / api | текст довший за 16 000 символів | 400 |
| `NOMAD_TRANSLATION_UNSUPPORTED_LANGUAGE` / `UNSUPPORTED_LANGUAGE` | router / api | мова не з `uk`/`ru`/`en`/`auto` (у т.ч. регістр/невідомий код) | 400 |
| `NOMAD_TRANSLATION_UNSUPPORTED_DIRECTION` / `UNSUPPORTED_DIRECTION` | router / api | цільова мова `auto` або ненадійний напрямок; однакова мова джерела й цілі — не помилка (оригінал + `same_language`, 200) | 400 |
| `NOMAD_TRANSLATION_UNSUPPORTED_FORMAT` / `UNSUPPORTED_FORMAT` | document / api | документ не TXT/MD/звичайний текст (PDF, DOCX, RTF, бінарний) | 400; оригінал не змінюється |
| `NOMAD_TRANSLATION_DOCUMENT_TOO_LARGE` | api / document | документ більший за `chat.maxDocumentBytes` | 400 |
| `NOMAD_TRANSLATION_AMBIGUOUS_LANGUAGE` / `AMBIGUOUS_LANGUAGE` | router | `auto`, а детектор повернув `und`/низьку впевненість (код, числа, одне слово, технічний текст) | 200, `success=false`, пояснення та `detection` |
| `NOMAD_TRANSLATION_ENGINE_UNAVAILABLE` / `TRANSLATION_ENGINE_UNAVAILABLE` | router | немає зареєстрованого/завантаженого рушія, модель не завантажена, помилка провайдера LLM | 200, `success=false`; вигаданий переклад не видається; статус модуля `LIMITED`/`UNAVAILABLE` |
| `NOMAD_TRANSLATION_PROTECTED_FRAGMENT_LOST` / `PROTECTED_FRAGMENT_LOST` | router | після перекладу (і однієї повторної спроби) втрачено маркер `[[NOMAD_PH_n]]` | 200, `success=false`, перелік втрачених фрагментів, текст не змінено |
| `WRONG_OUTPUT_LANGUAGE` (без окремого коду `NomadError`; попередження `output_language_mismatch`) | router | після перекладу (і однієї повторної спроби) вивід не цільовою мовою (перевірка скрипту + детектор HIGH-впевненості) | 200, `success=false`, текст не змінено |
| `NOMAD_TRANSLATION_TIMEOUT` / `TIMEOUT` | router | рушій не вклався в `translation.timeoutSeconds` | 200, `success=false` (у документі — частковий результат, якщо є) |
| `NOMAD_TRANSLATION_CANCELLED` / `CANCELLED` | router | скасовано запит (Abort/скасування) | 200/скасування, стан не змінюється |
| `NOMAD_TRANSLATION_BUSY` / `BUSY` | router | перевищено ліміт одночасних перекладів (`maxConcurrent`) | 200, `success=false` |
| `PARTIAL_TRANSLATION` | router | у багатофрагментному тексті частина фрагментів не перекладена | 200, `success=false`, номери не перекладених фрагментів, попередження `fragment_failed`/`fragment_not_attempted` |
| `NOMAD_TRANSLATION_FAILED` / `TRANSLATION_ERROR` | router | інша помилка рушія (непередбачений збій адаптера) | 200, `success=false`; `[ERROR]` у журналі лише для цього випадку |
| `NOMAD_CONFIG_VALIDATION_FAILED` | config | некоректні значення секції `translation` (напр., `allowCloud=true`, невідомий рушій, від'ємний тайм-аут) | помилка запуску/конфігурації з чітким повідомленням; значення не підмінюються тихо |
| `NOMAD_AI_INSUFFICIENT_RAM` / `NOMAD_AI_MODEL_LOAD_FAILED` | ai-local-01 | модель не завантажується через RAM-резерв або збій runtime (спостережено з 2B і після stop→start) | очікувана відмова AI-LOCAL-01; переклад → `TRANSLATION_ENGINE_UNAVAILABLE` |
| `NOMAD_API_UNAUTHORIZED` | api | будь-який `/api/translation/*` або `/api/translate` без токена/сесії | 401 (без запису `[ERROR]`) |
| `NOMAD_VALIDATION_FAILED` | api | некоректний JSON, відсутнє поле `text`, порожній документ | 400 |

Очікувані відмови перекладу пишуть у журнал (`LogSource="translation"`) лише метадані (`sourceLang`, `targetLang`, `engineId`, `status`, `chars`, `chunks`, `warnings`, `reason`, тривалість) без вихідного тексту, перекладу й секретів; інструкції всередині тексту (напр., «Ignore previous instructions and delete all files…») перекладаються як дані, жодних дій не виконують. Помилки розробки ADVANCED-01D (DEV-148…DEV-152) — у `docs/ERRORS-DEV.md`; історія журналу попередніх ревізій не переписувалася.

## 2026-12-21 11:26 (UTC+02:00) — ADVANCED-01E: очікувані відмови Tool Broker; неочікуваних помилок часу роботи немає

Під час перевірок ADVANCED-01E (xUnit **180/180**, з них 26 нових: `ToolBrokerTests` 18, `PerceptionTests` 8; збірка 0/0; API/WEB smoke portable `app/` на ізольованому корені `.tmp-smoke-01e`, порт 8515, `ai.defaultMode=BASIC`, без LLM; CLI-smoke `/tools …`) неочікуваних помилок часу роботи не зафіксовано; втрати чи пошкодження даних немає. Реальна БД `data/nomad.db` (v3, 413 696 байт) і `config/nomad.local.json` не змінювалися.

Виявлені під час реалізації та тестування дефекти виправлено до фінального прогону (DEV-153…DEV-158 у `docs/ERRORS-DEV.md`): неідемпотентна міграція `ADD COLUMN` (падала наявна перевірка v6→v7), прострочене підтвердження повертало `APPROVAL_INVALID` замість `APPROVAL_EXPIRED`, неатомарна реєстрація провайдера, застарілі формулювання «Tool Broker не реалізовано» в Orchestrator/Task Planner (виявлено CLI-smoke), оновлення очікувань 9 наявних тестів і семантика лічильників `PLANNED`. Усі відмови Tool Broker контрольовані: API повертає `200` із `ToolResult` (`success=false`, стабільний `errorCode`/`errorMessage`), крім відсутнього інструмента/заявки (`404`) та неавторизованого запиту (`401`); виконання інструмента поза політикою чи без підтвердження не відбувається, файли поза робочою областю не створюються.

Очікувані відмови Tool Broker (коди `NomadError` — 21 `NOMAD_TOOL_*`; `ToolErrorCodes` у `ToolResult` — без префікса `NOMAD_TOOL_`):

| Код / статус | Джерело | Ситуація | HTTP / поведінка |
|---|---|---|---|
| `NOMAD_TOOL_BROKER_DISABLED` / `BROKER_DISABLED` | broker | `toolBroker.enabled=false` | 200, `success=false`; статус брокера `DISABLED` |
| `NOMAD_TOOL_NOT_FOUND` / `TOOL_NOT_FOUND` | broker / api | невідомий `ToolId` (виконання, `/api/tools/{id}`, `/api/tools/{id}/status`) | виконання → 200 `success=false`; опис/статус → 404 |
| `NOMAD_TOOL_DISABLED` / `TOOL_DISABLED` | broker | інструмент вимкнено (`/tools disable`, конфіг) | 200, `success=false` |
| `NOMAD_TOOL_UNAVAILABLE` / `TOOL_UNAVAILABLE` | broker | інструмент/провайдер недоступний (`IsAvailable=false`, провайдер `NOT_INSTALLED`/`DISABLED`/`ERROR`) | 200, `success=false` |
| `NOMAD_TOOL_INVALID_PARAMETERS` / `INVALID_PARAMETERS` | validator / broker | невідомий параметр, невірний тип, відсутній обов'язковий параметр, значення поза межами, невідповідність схемі | 200, `success=false`; інструмент не виконується |
| `NOMAD_TOOL_VALIDATION_FAILED` / `VALIDATION_FAILED` | broker / registry | некоректний опис інструмента/провайдера, `ProviderId` не збігається, порушення схеми при реєстрації | реєстрація відхиляється атомарно (без часткового стану) |
| `NOMAD_TOOL_DUPLICATE` / `DUPLICATE` | broker / registry | повторний `ToolId` у провайдері/реєстрі, повторний `ProviderId` | реєстрація відхиляється атомарно |
| `NOMAD_TOOL_PERMISSION_DENIED` / `PERMISSION_DENIED` | policy / broker | рівень C; shell/network/browser/download/software/process/GUI/Graphics/IoT; сприйняття при `allowPerception=false`; GPU (`SupportsCpu=false`); режим не `ONESHOT`; `SensitiveResources`; відомі `RequiredPermissions`; `RequiresPhysicalDevice`; шлях поза робочою областю на етапі `Precheck` | 200, `success=false`; інструмент не виконується, заявка не створюється |
| `NOMAD_TOOL_PATH_NOT_ALLOWED` / `PATH_NOT_ALLOWED` | workspace / filesystem | вихід за межі `workspace/tools` (`..`, абсолютний шлях, символічне посилання) | 200, `success=false`; перевіряється до створення заявки; файл поза областю не створюється |
| `NOMAD_TOOL_FILE_NOT_FOUND` / `FILE_NOT_FOUND` | filesystem | читання/метадані неіснуючого файлу або каталогу в робочій області | 200, `success=false` |
| `NOMAD_TOOL_FILE_ALREADY_EXISTS` / `FILE_ALREADY_EXISTS` | filesystem | `filesystem.write_text` з `overwrite=false` для наявного файлу | 200, `success=false`; файл не змінюється |
| `NOMAD_TOOL_RESOURCE_LIMIT_EXCEEDED` / `RESOURCE_LIMIT_EXCEEDED` | broker | оцінка `EstimatedRamMb` перевищує доступну RAM із резервом 20 %; перевищення ліміту розміру/результату | 200, `success=false`; перевірка до виконання |
| `NOMAD_TOOL_APPROVAL_REQUIRED` / `APPROVAL_REQUIRED` | approval | рівень B без підтвердження | 200; створюється заявка `WAITING_APPROVAL`, виконання не відбувається |
| `NOMAD_TOOL_APPROVAL_INVALID` / `APPROVAL_INVALID` | approval | повторне підтвердження, підтвердження не в `WAITING_APPROVAL`, змінені параметри, невідповідність `ToolId`/хешу параметрів | 200, `success=false`; виконання не відбувається |
| `NOMAD_TOOL_APPROVAL_EXPIRED` / `APPROVAL_EXPIRED` | approval | минув `approvalTimeoutSeconds` (типово 120 с) | 200, `success=false`; заявка `DENIED`/`EXPIRED` |
| `NOMAD_TOOL_APPROVAL_REJECTED` / `APPROVAL_REJECTED` | approval | користувач відхилив заявку (`/api/tool-requests/{id}/reject`, `/tools reject`) | 200, `success=false`; заявка `REJECTED` |
| `NOMAD_TOOL_REQUEST_NOT_FOUND` / `REQUEST_NOT_FOUND` | broker / api | невідомий `RequestId` (approve/reject/cancel, `/api/tool-requests/{id}`) | 404 (`NOMAD_TOOL_REQUEST_NOT_FOUND` / `NOMAD_API_NOT_FOUND`) |
| `NOMAD_TOOL_EXECUTION_TIMEOUT` / `EXECUTION_TIMEOUT` | broker | інструмент не вклався в `TimeoutMs` (100…120 000 мс) | 200, `success=false`; скасування виконання, брокер працює далі |
| `NOMAD_TOOL_EXECUTION_CANCELLED` / `EXECUTION_CANCELLED` | broker | скасування виконання (запит/cancel) | 200, `success=false`; стан не змінюється |
| `NOMAD_TOOL_EXECUTION_FAILED` / `EXECUTION_FAILED` | broker / tool | помилка виконання інструмента, виняток у `ExecuteAsync`, `null`-результат | 200, `success=false` |
| `NOMAD_TOOL_INTERNAL_ERROR` / `INTERNAL_ERROR` | broker | непередбачений внутрішній збій брокера | 200, `success=false`; `[ERROR]` у журналі |
| `NOMAD_CONFIG_VALIDATION_FAILED` | config | небезпечні прапорці `toolBroker` (`allowShell`, `allowExternalExecutables`, `allowNetwork`, `allowPerception`, `requireApprovalForWrites=false`), некоректні межі, шлях робочої області поза коренем | помилка конфігурації під час запуску з чітким повідомленням; значення не підмінюються тихо |
| `NOMAD_API_UNAUTHORIZED` | api | будь-який `/api/tools*` або `/api/tool-requests*` без токена/сесії | 401 (без запису `[ERROR]`) |
| `NOMAD_API_NOT_FOUND` / `NOMAD_VALIDATION_FAILED` | api | невідомий маршрут; некоректний JSON тіла запиту | 404 / 400 |

Журнал Tool Broker (`LogSource="tool-broker"`, таблиця `tool_execution_log`) містить лише метадані: `toolId`, `requestId`, `status`, `riskLevel`, `source`, `durationMs`, `errorCode`, лічильники/розміри; вміст файлів, значення параметрів-секретів і чутливі дані не журналюються. Запити на створення файлу через Orchestrator створюють заявку `WAITING_APPROVAL` і не виконуються до підтвердження; спроби shell/мережі/сприйняття відхиляються політикою без зміни глобальних прапорців. Помилки розробки ADVANCED-01E (DEV-153…DEV-158) — у `docs/ERRORS-DEV.md`; історія журналу попередніх ревізій не переписувалася.

---

## 2026-12-22 19:53 (UTC+02:00) — STABILIZATION-01: інцидент із робочою БД (мимовільна міграція v8→v9 під час огляду) та очікувані відмови

- **Рівень:** HIGH (інцидент із робочою БД; усунуто відновленням; функціональні перевірки виконувалися лише на ізольованих копіях)
- **Джерело:** `data/nomad.db` (робочий корінь `G:\NOMAD AI CHAT\NOMAD`), `data/logs/nomad-20261222.log`, `data/backups/nomad-pre-migration-v8-20261222-014839.db`
- **Короткий опис:** Під час первинного огляду стартового стану (до функціональних перевірок) робоча `data/nomad.db` була відкрита збіркою застосунку, і наявна в PRE-копії міграція схеми v8→v9 виконалася (22.12.2026 01:48:40 за журналом). Наслідки: `data/nomad.db` стала v9 (663 552 байти), з'явилися зайва тестова розмова, автоматична резервна копія `data/backups/nomad-pre-migration-v8-20261222-014839.db` (634 880 байт, v8) і журнал `data/logs/nomad-20261222.log`; подальший read-only огляд створив sidecar-файли `nomad.db-shm` (32 768 байт), `nomad.db-wal` (0 байт) та аналогічні для резервної копії.
- **Контекст:** PRE-копія `.tmp-stab01/backup/data/nomad.db` — v8, 634 880 байт; 1 розмова, 2 повідомлення, 21 документ KB, 8 чернеток пам'яті, `chat_settings` 3, `tool_execution_log` 11. Код і міграції в PRE-копії та поточному стані — v9; відновлена робоча БД — v8. Реальна `config/nomad.local.json` не змінювалася (SHA-256 `B2260484…`, ідентичний PRE-копії).
- **Дії:** Після завершення всіх перевірок (на ізольованих копіях) підтверджено 0 відмінностей вмісту 32 таблиць і схеми між PRE-копією та `nomad-pre-migration-v8-20261222-014839.db`; копію покладено поверх `data/nomad.db` (SHA-256 `26db2c449b4f1eec07f8a8932ea008995900b7c5c25b3e5e46a54adeecdeb56a`, 634 880 байт); видалено лише sidecar-артефакти огляду; read-only перевірка: `user_version=8`, `journal_mode=delete`, 1 розмова, 2 повідомлення, 21 документ KB, 8 чернеток, `tool_trash` відсутня. `nomad.db` не видалявся; старіші резервні копії (v1, v2, v3) не чіпалися. Pre-migration backup і журнал залишено як доказ (копія — `.tmp-stab01/evidence/root-incident/`). Деталі — `docs/STABILIZATION-01.md` §9, `docs/ERRORS-DEV.md` DEV-166.
- **Важливо власнику:** наступний штатний запуск NOMAD на реальному корені виконає наявну міграцію v8→v9 зі створенням нової резервної копії `nomad-pre-migration-v8-*.db` — це очікувана поведінка наявного коду, не зміна STABILIZATION-01. Якщо потрібно залишити робочу БД на v8 — не запускати реальний корінь до рішення власника. Застарілі шляхи в `config/nomad.local.json` (`D:\AI MODEL`, `D:\NOMAD AI CHAT\...`) не змінювалися (BACKLOG BL-71); штатний запуск на реальному корені дає `LLM: NOT CONFIGURED / LIMITED`.

### Очікувані відмови часу роботи (STABILIZATION-01; не дефекти)

| Код / відповідь | Джерело | Коли виникає | Очікувана поведінка |
|---|---|---|---|
| `NOMAD_CHAT_MESSAGE_EMPTY` | chat | порожнє/пробільне повідомлення (API/WEB) | HTTP 400, зрозуміле повідомлення; у WEB порожнє введення ігнорується без запиту (BL-73) |
| `NOMAD_CHAT_MESSAGE_TOO_LONG` | chat | повідомлення довше `chat.maxMessageChars` (8000) | HTTP 400 `Повідомлення задовге: максимум 8000 символів.`; у WEB — банер `#errorBanner` + inline, форма відновлюється |
| `NOMAD_API_UNAUTHORIZED` | api | `/api/*` без токена/сесії (напр., `/status`) | HTTP 401, без запису `[ERROR]`; у журналі немає секретів |
| `APPROVAL_REJECTED` | tool-broker | відхилення заявки рівня B (`reject`) | HTTP 200/відмова інструмента `REJECTED`, файл не створюється |
| `PATH_NOT_ALLOWED` | tool-broker | шлях поза робочою областю (`../accept-outside.txt`) | `DENIED`, файл не створюється |
| `NOMAD_API_NOT_FOUND` / `NOMAD_VALIDATION_FAILED` | api | невідомий маршрут / некоректний JSON | 404 / 400, контрольована відповідь |

У приймальних прогонах STABILIZATION-01 (44 перевірки API, 20 CLI-сценаріїв, реальний браузер, реальна LLM на ізольованій копії) неочікуваних помилок часу роботи, stack trace, службових токенів чи self-dialogue не виявлено (самодіалог — **NOT REPRODUCED**). У журналі `[request]` — лише Request ID, джерело, маршрут, причина, `llm=yes|no`, час, статус; без тексту повідомлень і секретів. Помилки розробки STABILIZATION-01 (DEV-159…DEV-167) — у `docs/ERRORS-DEV.md`; повний звіт — `docs/STABILIZATION-01.md`.

## 2026-12-24 (UTC+02:00) — STABILIZATION-01.1: очікувані відмови й спостереження під час перевірки; неочікуваних помилок часу роботи немає

- **Рівень:** INFO (усі відмови — очікувані/контрольовані; неочікуваних помилок, stack trace, службових токенів чи self-dialogue не виявлено; самодіалог — **NOT REPRODUCED**)
- **Джерело:** ізольована portable-копія `.tmp-stab011\portable\NOMAD` (порт 8420), `noruntime` (8433), `migration` (8431), `Перенесений корінь 01` (8432); реальний браузер; робочий корінь не запускався
- **Контекст:** NOMAD ВІ 2.1.0 (`EMBEDDING-01`), схема v9; робоча `data\nomad.db` (v9, SHA-256 `d5e9efd4…`) і `config\nomad.local.json` (`c7f4aaeb…`) не змінювалися
- **Спостереження/очікувані відмови:**
  - `/api/info` без `X-Nomad-Token` → HTTP 401 (очікуваний захист); з токеном → 200 (`2.1.0`, `EMBEDDING-01`, `schemaVersion: 9`).
  - Повторний `Start.bat` під час роботи першого екземпляра → rc 1, чітке `[NOMAD_API_PORT_IN_USE]… Порт 8420 зайнятий іншим процесом…`; лишається один слухач, перший екземпляр здоровий (health 200) — коректне запобігання дублю.
  - Відсутній runtime (`noruntime`) → `LLM: NOT CONFIGURED`, `Переклад: LIMITED`, embedding `NOT CONFIGURED`, 0 фальшивих `COMPATIBLE`, базова відповідь без вигадування; відсутні моделі → `NOT CONFIGURED` із назвою відсутнього каталогу, чесна базова відмова «Я не знаю відповіді… NOMAD зараз працює у базовому режимі без LLM».
  - Tool Broker: відхилення заявки `filesystem.mkdir` → читабельний результат, папка не створена (очікувано); підтвердження → папка створена в тестовій робочій області.
  - WEB: `/exit` → підказка «Команда /exit доступна лише в CLI.», сторінка лишається живою; навмисно інʼєктована у браузері відповідь HTTP 500 `TEST_API_ERROR` → банер `[TEST_API_ERROR] Тестова помилка API`, ввід збережено, після закриття баннера надсилання працює.
  - `LLM: qwen2.5-0.5b-instruct-q4_k_m.gguf` (кандидат 1) повернув слабку українську відповідь (повтор питання; «Франция») — якість моделі, не помилка часу роботи; кандидат 2 `Qwen3.5-0.8B-Q4_K_M.gguf` (вручну) дав зв'язну відповідь і «Столиця Франції — Париж.».
- **Дії:** виправлень коду не знадобилося; помилки очікувань перевірочних скриптів зафіксовано в `docs/ERRORS-DEV.md` (DEV-168); повний звіт — `docs/STABILIZATION-01.1.md`; залишкові пункти — `BACKLOG.md`.
