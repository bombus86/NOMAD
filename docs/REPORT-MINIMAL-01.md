# NOMAD ВІ 2.1 — MINIMAL-01: звіт про виконання

**Ревізія:** R01 MINIMAL (`MINIMAL-01`) · версія `2.1.0`
**Дата:** 2026-12-18 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Старий проєкт:** `D:\NOMAD AI CHAT\NOMAD AI\` — read-only, **не змінено** (22 165 файлів, 0 змін; найновіший файл — 2026-12-17 14:46:06, до початку робіт).
**Попередні звіти:** FOUNDATION-01 — `docs/REPORT-FOUNDATION-01.md`, `docs/TEST_RESULTS-FOUNDATION-01.md`; TRANSITION-01 — `docs/CURRENT_STATE.md`, `REUSE_MAP.md`, `REPLACEMENT_LIST.md`, `MIGRATION_PLAN.md`, `BACKUP_MANIFEST.md`.

---

## 1. IMPLEMENTED — що реалізовано

### M1. Chat Core (`src/Nomad.Chat`)
- `ChatService` — єдина логіка чату для WEB і CLI: приймає текст користувача, визначає мову, розпізнає команди, формує базову відповідь без LLM, звертається до бази знань, збирає контекст, повертає `ChatResult` (режим `command`/`base`/`llm`, намір, джерела, контекст, дублікат).
- **Базова відповідь без LLM** (наміри): `greeting`, `thanks`, `help`, `capabilities`, `status`, `language_switch`, `knowledge_search`, `unknown`. Невідоме питання → чесна відповідь «не знаю» без вигадування (перевірено тестом і сценарієм).
- **Команди:** `/help`, `/info`, `/status`, `/new`, `/history`, `/open <id|№>`, `/search <текст>`, `/lang ua|ru|en|auto`, `/clear`, `/docs`, `/translate <текст>`, `/memory add|list|approve|delete`, `/import <шлях>` (CLI), `/exit` (CLI). Невідома команда → `NOMAD_CHAT_UNKNOWN_COMMAND` з підказкою `/help`.
- **Контекст:** `maxHistoryTokens = 2048`. Одиниця виміру — **умовні токени**: `EstimateTokens = (len + 3) / 4 + 4` для повідомлення; це не точний підрахунок токенів (у `ContextBuilder.UnitNote` це прямо зазначено). У контекст потрапляють найновіші повідомлення, доки сума ≤ 2048; найновіше включається завжди. Повна історія зберігається незалежно від контексту. `/clear` не видаляє історію, а встановлює `context_cleared_at` — активний контекст починається після очищення.
- **Інтерфейс LLM:** `ILlmProvider` (`Nomad.Ai`); якщо провайдер налаштований (`IsConfigured`), відповідь іде через нього (режим `llm`), інакше — базова. У MINIMAL-01 провайдер не налаштований (`NOT CONFIGURED`), тому завжди працює базова відповідь.

### M2. Storage (SQLite, схема v2)
- Міграція **v1 → v2** через наявний механізм `PRAGMA user_version`, транзакційно; перед міграцією наявної БД створюється резервна копія `data/backups/nomad-pre-migration-v1-YYYYMMDD-HHMMSS.db` (на реальному корені створено `nomad-pre-migration-v1-20261218-003806.db`, 28 672 Б).
- Нові таблиці: `conversations`, `messages`, `chat_settings`, `kb_documents`, `kb_chunks`, `kb_fts` (FTS5), `memory_drafts`; `metadata`-довідник зберігається як `settings`/`system_events` + `chat_settings`. Файли БД/WAL/SHM ніколи не видаляються.
- `ChatStore`: розмови `c_<32hex>`, повідомлення `m_<32hex>` (унікальний id, conversation_id, role, content, language, created_at, client_message_id, meta). Ідемпотентність повторної відправки: `client_message_id` + частковий унікальний індекс → дублікат повертає вже збережені user+assistant з `duplicate=true`, без дублювання в БД.
- Налаштування чату (`chat_settings`): `uiLanguage`, `responseLanguage` (uk/ru/en/auto).

### M3. WEB CHAT (`web/index.html`, `GET /`)
- Односторінковий інтерфейс без зовнішніх ресурсів (vanilla JS/CSS, лише `textContent`, без `innerHTML`): назва NOMAD, область розмови, повідомлення користувача/NOMAD, поле вводу, надсилання (Enter; Shift+Enter — новий рядок), нова розмова, список розмов, відкриття попередньої, видалення з підтвердженням, вкладки **Чат / Знання / Пам'ять / Система**, пошук у базі знань, завантаження `.txt`/`.md`, список документів, перегляд інформації та видалення, чернетки пам'яті (створення/фільтр/схвалення/відхилення/видалення), таблиця стану компонентів, каталог можливостей, системна інформація, індикатор стану (опитування `/health` кожні 8 с), банер помилок із закриттям.
- UI-підписи локалізовано uk/ru/en; повідомлення NOMAD показують бейджі режиму/наміру, джерела зі статусом походження та сніпетом, попередження для `UNVERIFIED`.
- **Авторизація WEB:** `GET /` (відкритий) встановлює HttpOnly-cookie `nomad_session` (`SameSite=Strict`, `Path=/`, випадкове 64-hex значення на процес, **не** є `api.authToken`). Подальші запити з cookie проходять перевірку; для змінювальних запитів додатково перевіряються `Origin`/`Sec-Fetch-Site` (CSRF). Токен у статичних файлах, URL і журналах не публікується.

### M4. CLI CHAT (`src/Nomad.Cli`)
- `nomad` / `nomad chat` — інтерактивний CLI CHAT: піднімає локальний API-хост, працює через той самий HTTP API (`CliApiClient` з `X-Nomad-Token`), друкує шапку з `WEB CHAT: http://127.0.0.1:8420/`, відкриває браузер (якщо не задано `NOMAD_NO_BROWSER=1` і вивід не перенаправлено).
- Ті самі команди й семантика, що у WEB (`/help`, `/info`, `/status`, `/new`, `/history`, `/open`, `/search`, `/lang`, `/clear`, `/docs`, `/translate`, `/memory`, `/import`, `/exit`); спільне сховище й API.
- `nomad serve` — лише API + WEB CHAT; `nomad status`, `nomad info`, `nomad help`, `nomad exit`.
- Виправлено кодування stdin при перенаправленні: `Console.InputEncoding = UTF8` (без BOM) — кирилиця в pipe обробляється коректно.
- `/import <шлях>` читає файл лише всередині кореня NOMAD через `PathGuard.ResolveExistingFile` (з обмеженням розміру) і передає його в `/api/knowledge/upload`; вміст не виконується.

### M5. Knowledge Base (`KnowledgeBaseService`)
- 21 вбудований документ `SYSTEM` (7 тем × uk/ru/en: `about`, `commands`, `knowledge`, `languages`, `memory`, `security`, `status`; id `builtin:{lang}:{topic}`), ідемпотентне засівання з нарізкою на чанки.
- Імпорт користувацьких `.txt`/`.md` (WEB — вибір файлу, CLI — `/import`, API — `POST /api/knowledge/documents` або `/api/knowledge/upload`). Зберігаються назва, тип (`txt`/`md`), походження (`USER` або `UNVERIFIED`), мова, дата імпорту, розмір, SHA-256, статус.
- Пошук: FTS5 (`unicode61 remove_diacritics 2`, `bm25()`), каскад FTS AND → FTS OR → LIKE; результати містять назву джерела, сніпет, походження; якщо нічого не знайдено — повідомлення «нічого не знайдено».
- `UNVERIFIED` ніколи не подається як офіційне: у відповіді чату додається попередження, у WEB — окремий бейдж.
- Захист: лише `.txt`/`.md` (`.pdf` → 415 `NOMAD_KB_UNSUPPORTED_FORMAT`), порожній файл → 400 `NOMAD_KB_EMPTY_DOCUMENT`, некоректний UTF-8 → 400 `NOMAD_KB_INVALID_ENCODING`, розмір > `maxDocumentBytes` (1 048 576 Б) → 413 `NOMAD_KB_DOCUMENT_TOO_LARGE`, origin `SYSTEM` від користувача заборонено; шлях не використовується для запису (файл не зберігається на диску); текст документа проходить `PromptGuard` і не є системною інструкцією.
- Видалення документа прибирає його чанки та рядки FTS.

### M6. Info & Status (`InfoCatalog`, `SystemStatusService`)
- Каталог можливостей: 24 записи (web-chat, cli-chat, history, commands, base-replies, language-detect, translation, kb-search, kb-import, kb-origins, memory-drafts, memory-longterm, llm-provider, ai-module, semantic-rag, docs-pdf, voice, pc-control, mobile, info-catalog, system-status, api-auth, prompt-guard, lan, cloud-sync) — назва, короткий опис, статус, залежності, використання; локалізація uk/ru/en.
- Узгоджені статуси: `IMPLEMENTED`, `TESTED`, `PASS`, `PARTIAL`, `FOUNDATION ONLY`, `PLANNED`, `DEFERRED`, `BLOCKED`, `NOT IMPLEMENTED`, `NOT CONFIGURED`. `PLANNED` ніколи не показується як готове.
- `/status` і `/api/info`: таблиця компонентів — NOMAD CORE, CONFIG, LOGGING, SQLite, RESOURCES, API, NOMAD CHAT, NOMAD AI, WEB CHAT, CLI CHAT, Knowledge Base, Memory, Translation, LLM Provider — назва, статус, пояснення, залежності. Реальний стан на чистій БД: `core/config/logging/sqlite/resources/api/chat/web/cli/knowledge` = `READY`, `memory` = `READY (DRAFTS)`, `ai` = `FOUNDATION ONLY`, `translation` = `NOT CONFIGURED`, `llm` = `NOT CONFIGURED`.

### M7. Early Memory (`memory_drafts`)
- Категорії `USER`, `PROJECT`, `PREFERENCE`, `EVENT`, `SYSTEM`; поля: id `mem_<32hex>`, category, content, created_at, source, confidence (за замовчуванням 0.5), status `DRAFT`/`APPROVED`/`REJECTED`, conversation_id/message_id (необов'язково), decided_at.
- Створення лише явне (команда `/memory add` або `POST /api/memory`); автоматичного створення й автоматичного схвалення немає; схвалення/відхилення — окремі дії; видалення; фільтр за статусом/категорією. Прихованої пам'яті немає; чутливі дані не збираються.

### M8. API & Security (`NomadApiHost`)
- **Маршрути:** `GET /health` (відкритий), `GET /` (відкритий, HTML + сесійна cookie), `GET /status`, `GET /api/info`, `GET /api/capabilities`, `GET/PUT /api/settings`, `GET/POST /api/conversations`, `GET/PATCH/DELETE /api/conversations/{id}`, `POST /api/conversations/{id}/clear`, `POST /api/conversations/{id}/messages`, `POST /api/messages`, `POST /api/chat`, `GET/POST /api/knowledge/search`, `GET/POST /api/knowledge/documents`, `GET/DELETE /api/knowledge/documents/{id}`, `POST /api/knowledge/upload`, `GET/POST /api/memory`, `POST /api/memory/{id}/approve`, `POST /api/memory/{id}/reject`, `DELETE /api/memory/{id}`, `POST /api/translate`.
- **Авторизація (BL-02):** `/health` відкритий; `/status` і всі `/api/*` вимагають `X-Nomad-Token: <api.authToken>` або HttpOnly-сесію WEB. Токен із query-string ігнорується (ніколи не в URL). Порівняння — SHA-256 + `CryptographicOperations.FixedTimeEquals`. Помилка — 401 з конвертом `NOMAD_API_UNAUTHORIZED`. Cookie-авторизовані змінювальні запити перевіряються на `Origin`/`Sec-Fetch-Site`. Токен не потрапляє в статичні файли, журнали та відповіді (перевірено скануванням 409 файлів у `data/logs`, `web`, `app`, `docs` — 0 збігів).
- **Транспорт:** лише loopback `127.0.0.1:8420` (`allowLan=false`), безпечний HTTP у межах localhost; зовнішніх з'єднань немає.
- **PromptGuard** застосовується до повідомлень користувача й тексту імпортованих документів; підозрілі сигнали фіксуються в `meta.promptSignals`, але не виконуються; текст користувача не передається в shell/ОС.
- Коди помилок: 400 (`NOMAD_VALIDATION_FAILED`, `NOMAD_CHAT_*`, `NOMAD_KB_*`, `NOMAD_MEMORY_*`, `NOMAD_CONVERSATION_NOT_FOUND`, `NOMAD_CHAT_UNKNOWN_COMMAND`), 401 `NOMAD_API_UNAUTHORIZED`, 404 `NOMAD_API_NOT_FOUND`, 413 `NOMAD_KB_DOCUMENT_TOO_LARGE`, 415 `NOMAD_KB_UNSUPPORTED_FORMAT`, 500 — усе в єдиному конверті `{ "error": { … } }`.

### M9. Integration
- `NomadApplication.Create` збирає `AiModule` → `ChatStore` → `KnowledgeBaseService` (+ засівання) → `ChatService` (з `SnapshotProvider` для `/status`); API-хост реєструє маршрути й авторизацію.
- `Start.bat` / `Start.ps1` / `start.sh` не змінювалися: запускають self-contained `app/nomad.exe`, який тепер за замовчуванням стартує NOMAD CHAT (API + CLI CHAT + WEB CHAT); `Start.bat serve` — лише сервер.
- `app/` перепубліковано (`dotnet publish src/Nomad.Cli -c Release -r win-x64 --self-contained true -o app`) після останніх змін коду (00:38); `web/index.html` і `data/nomad.db` (чиста схема v2, 21 SYSTEM-документ, 0 розмов, 0 чернеток) готові до запуску.

---

## 2. TESTED — що перевірялося

- **Збірка:** `dotnet build Nomad.slnx -c Release` — 0 попереджень, 0 помилок; publish `app/` — успішно.
- **xUnit:** `dotnet test tests/Nomad.Tests -c Release` — **28/28** (20 тестів FOUNDATION-01 + 8 нових `MinimalChatTests`: авторизація/сесія/CSRF; чат, ідемпотентність, персистентність після рестарту; команди; мови й перемикання; контекст 2048; база знань і валідація; чернетки пам'яті; каталог можливостей і статуси).
- **CLI CHAT сценарій** (portable `app/nomad.exe`, `NOMAD_NO_BROWSER=1`, stdin pipe): `/new`, `Привіт`, `Що таке NOMAD?`, `Яка погода на Марсі?`, `/history`, `/open 1`, `/search NOMAD`, `/lang en`, `What is NOMAD?`, `/lang uk`, `/status`, `/memory add USER …`, `/memory list`, `/docs`, `/translate привіт`, `/foobar`, `/exit` — exit 0, 243 рядки; усі функціональні перевірки пройдено.
- **Спільна історія WEB↔CLI:** розмова створена через API (як WEB), потім CLI `/history` і `/open <id>` показали її з 4 повідомленнями (заголовок «WEB-розмова для CLI», обидві репліки) — exit 0.
- **WEB CHAT / API:** перевірочний скрипт (Python stdlib, поза проєктом) — **44/44**: `/health` 200; `/status` 401 без токена, токен у query відхилено, 200 з `X-Nomad-Token`; реальні стани компонентів і залежності; `llm`/`translation` = `NOT CONFIGURED` не блокують чат; `GET /` 200, токена немає в сторінці; cookie `HttpOnly; SameSite=Strict`, cookie ≠ токен; налаштування через cookie; невалідна мова → 400; каталог можливостей; створення розмови; відправка/відповідь; чесне «не знаю»; ідемпотентна повторна відправка; завантаження `.md` (USER), пошук знаходить; відповідь чату з джерелом; імпорт `UNVERIFIED` і попередження; `.pdf` → 415; порожній файл → 400; некоректний UTF-8 → 400; чернетки пам'яті (створення/схвалення/фільтр/відхилення/видалення/404); команди `/new`, `/history`, `/open`, `/translate` (NOT CONFIGURED), `/docs`, `/clear`, невідома команда; захист розмов та `/api/info` без авторизації; CSRF із чужим `Origin` → 401.
- **Стоп/рестарт:** сервер зупинено (порт закрито, `curl` → 000), запущено знову — **18/18**: `/health` 200, `/status` ok, схема v2, `chat` READY, `llm`/`translation` NOT CONFIGURED; розмови, повідомлення (з усіма полями, унікальними id, ролями user/assistant), документи (USER і UNVERIFIED зі збереженим походженням), пошук і чернетки збереглися; повідомлення не втрачено.
- **Start.bat без SDK:** `Start.bat help` → exit 0; `Start.bat status` → exit 0, стан `MINIMAL-01`, компоненти й залежності, `llm`/`translation` NOT CONFIGURED.
- **Офлайн / без LLM:** запуск без моделей та інтернету не блокується; `llm=NOT CONFIGURED`, `translation=NOT CONFIGURED`, `chat=READY`, `status=ok`; код не містить зовнішніх HTTP-клієнтів, сервер слухає лише `127.0.0.1`.
- **Міграція:** реальна БД v1 (28 672 Б) → v2; резервна копія `data/backups/nomad-pre-migration-v1-20261218-003806.db`; `PRAGMA integrity_check` = `ok`.
- **Старий проєкт:** 22 165 файлів, 0 змін (найновіший mtime 2026-12-17 14:46:06).
- **Прибирання:** перевірочні артефакти (тестові розмови, документи, чернетки, пошкоджені до виправлення рядки) видалено з реальної БД; після прибирання — 0 розмов, 0 повідомлень, 21 SYSTEM-документ, 0 чернеток, `integrity_check = ok`; тимчасові скрипти й каталоги тестів прибрано.

Деталі — `docs/TEST_RESULTS.md`.

---

## 3. PASS / PARTIAL / NOT IMPLEMENTED / NOT CONFIGURED / BLOCKED

### Сценарії приймання (20)

| # | Сценарій | Статус | Доказ / примітка |
|---|---|---|---|
| 1 | `Start.bat` без SDK | **PASS** | `Start.bat help`/`status` → exit 0; self-contained `app/nomad.exe`; інтерактивний сценарій виконано через `app/nomad.exe` (cmd не передає pipe у дочірній процес) |
| 2 | WEB CHAT відкривається | **PASS** | `GET /` → 200, сторінка NOMAD CHAT, cookie сесії; адреса друкується в CLI; автовідкриття браузера реалізовано (`Process.Start`), у перевірках вимкнено `NOMAD_NO_BROWSER=1` |
| 3 | Надіслати/отримати повідомлення | **PASS** | WEB/API 44/44, CLI сценарій |
| 4 | Нова розмова | **PASS** | WEB-кнопка/`POST /api/conversations`, CLI `/new` |
| 5 | Повідомлення зберігаються в SQLite | **PASS** | `messages` (id, conversation_id, role, content, language, created_at) |
| 6 | Історія відновлюється після перезапуску | **PASS** | 18/18 після стоп/рестарту |
| 7 | Відкрити попередню розмову | **PASS** | WEB список/клік, CLI `/open`, `GET /api/conversations/{id}` |
| 8 | CLI CHAT бачить історію WEB | **PASS** | розмова з API/WEB відкрита в CLI (`/history`, `/open`) |
| 9 | Команди працюють | **PASS** | тести + 44/44 + CLI сценарій |
| 10 | Локальний пошук знаходить доданий TXT/MD | **PASS** | імпорт `.md` (USER) і `.txt` (UNVERIFIED), пошук знаходить |
| 11 | Походження показано | **PASS** | `origin` у джерелах/документах; `UNVERIFIED` з попередженням |
| 12 | Каталог можливостей — реальні статуси | **PASS** | 24 записи, `PLANNED` не подається як готове |
| 13 | Сторінка статусу — реальний стан компонентів | **PASS** | 14 компонентів із назвою, статусом, описом, залежностями |
| 14 | Відсутність LLM не блокує чат | **PASS** | `llm=NOT CONFIGURED`, `chat=READY`, відповіді базові |
| 15 | Відсутність інтернету не блокує | **PASS** | лише loopback, зовнішніх клієнтів немає |
| 16 | API захищає операції токеном | **PASS** | 401 без токена, query-токен відхилено, cookie+CSRF, 401 на чужому Origin |
| 17 | `/health` доступний | **PASS** | 200 без авторизації |
| 18 | Чернетки пам'яті CRUD | **PASS** | створення DRAFT, список/фільтр, approve/reject/delete, 404 |
| 19 | Помилки не втрачають і не псують історію | **PASS** | валідаційні помилки → 400/413/415, історія ціла; `integrity_check=ok` |
| 20 | Старий проєкт не змінено | **PASS** | 22 165 файлів, 0 змін |

### PARTIAL
- **Автовідкриття браузера** — реалізовано, але в середовищі перевірки візуально не підтверджено (перевірки з `NOMAD_NO_BROWSER=1`); адреса WEB CHAT друкується завжди.
- **Точність підрахунку токенів** — використовуються умовні токени `(len+3)/4+4` (документовано в `UnitNote`); точний токенайзер з'явиться разом із LLM.
- **Автотест `Start.bat`** — лаунчер перевірено вручну (`help`, `status`); окремого автотесту на нього немає.

### NOT IMPLEMENTED (поза межами MINIMAL-01, згідно із завданням)
Локальні LLM, менеджер моделей, RAG/векторний пошук, автонавчання, повна особистість/довготривала пам'ять, керування ПК, агенти, голос/STT/TTS, зображення, PDF/DOCX/EPUB/FB2, архіви, медіатека, ігри, мобільний клієнт, IoT, LAN, хмарна синхронізація, система оновлень. У каталозі можливостей позначені `PLANNED`/`DEFERRED`/`NOT IMPLEMENTED`.

### NOT CONFIGURED
- **LLM Provider** — інтерфейс `ILlmProvider` готовий; провайдер не підключено (`NOT CONFIGURED`).
- **Переклад** — окремий механізм: визначення мови джерела, цільова мова, команда `/translate`, інтерфейс `ITranslator` (локальний/зовнішній); без налаштованого перекладача → `NOT CONFIGURED` з поясненням; словникова підміна не використовується; хмара не обов'язкова.

### BLOCKED
- Немає.

---

## 4. Архітектурні рішення та причини

1. **Без переписування FOUNDATION:** `Nomad.Core` (шляхи, конфіг, журнал, БД/міграції, безпека, ресурси, помилки) використано як є; додано лише міграцію v2, поля `chat` у конфізі, нові коди помилок і `NomadInfo` (ревізія `MINIMAL-01`, етап `MINIMAL`). `Nomad.Chat` — уся логіка чату; `Nomad.Ai` — контракти `ILlmProvider`/`ITranslator` і `AiModule`; `Nomad.Api` — composition root + HTTP; `Nomad.Cli` — тонкий клієнт.
2. **WEB не дублює логіку:** `web/index.html` лише викликає API; жодної бізнес-логіки в JS.
3. **Авторизація без публікації секрету:** браузер не може додати власний заголовок до переходу за посиланням, тому `GET /` (відкритий) видає випадкову HttpOnly-сесію; сам токен у браузер не потрапляє. CLI використовує `X-Nomad-Token` із `config/nomad.local.json`. Query-токен відхиляється, щоб він не осідав у журналах/історії.
4. **Ідемпотентність:** `client_message_id` (UUID із WEB/CLI) + частковий унікальний індекс; повторна відправка не створює дублів.
5. **Походження знань:** `SYSTEM` (вбудовані довідкові матеріали), `USER` (явно імпортовані користувачем), `UNVERIFIED` (непідтверджені); останні ніколи не подаються як офіційні.
6. **Чесність без LLM:** базові наміри не імітують інтелект; на невідоме питання — прямо «не знаю»; статуси `NOT CONFIGURED`/`FOUNDATION ONLY`/`PLANNED` відображають реальність.
7. **Мови:** uk (типово), ru, en; ручне перемикання UI та мови відповіді (`/lang`, `PUT /api/settings`), автоматичне визначення мови повідомлення; uk/ru не змішуються; системні повідомлення й помилки локалізовано.
8. **Залежності:** без нових важких пакетів; SQLite FTS5 входить у наявний `Microsoft.Data.Sqlite` bundle; WEB — без фреймворків і CDN.

---

## 5. Як запускати

```
Start.bat                  # Windows: NOMAD CHAT (CLI CHAT + локальний API + WEB CHAT, браузер відкривається)
Start.bat serve            # лише сервер: WEB CHAT на http://127.0.0.1:8420/
Start.bat status           # одноразовий статус компонентів
Start.bat help             # довідка
Start-Dev.bat              # режим розробки (потрібен .NET 10 SDK / NOMAD_DOTNET)
./start.sh                 # Linux (потрібен app/nomad, зібраний tools/build-portable.sh)
```
- **Дані:** `data/nomad.db` (схема v2), `data/logs/`, `data/backups/`; локальний токен — `config/nomad.local.json` (не входить у portable-пакет, у `.gitignore`).
- **Вимкнути браузер:** `set NOMAD_NO_BROWSER=1`.
- **Portable-збірка:** `app/` (self-contained win-x64, ≈109 МБ) + корінь NOMAD (без `data/` і `config/nomad.local.json` для чистої поставки); `tools/build-portable.ps1` перепубліковує `app/`.

---

## 6. Змінені файли

Повний перелік — `docs/MODIFIED_FILES.md`. Коротко:
- **Створено:** `src/Nomad.Chat/{ChatContracts,ChatTexts,ChatService,ChatStore,ContextBuilder,LanguageSupport,KnowledgeBaseService,BuiltInKnowledge,InfoCatalog}.cs`, `src/Nomad.Cli/CliApiClient.cs`, `tests/Nomad.Tests/MinimalChatTests.cs`, `docs/MODIFIED_FILES.md`, `docs/REPORT-FOUNDATION-01.md`, `docs/TEST_RESULTS-FOUNDATION-01.md`.
- **Змінено:** `Directory.Build.props`, `config/nomad.json`, `src/Nomad.Core/{NomadInfo.cs,Errors/NomadError.cs,Configuration/NomadConfig.cs,Storage/NomadDatabase.cs}`, `src/Nomad.Ai/AiContracts.cs`, `src/Nomad.Chat/{Nomad.Chat.csproj,ChatModule.cs}`, `src/Nomad.Api/{Contracts.cs,NomadApplication.cs,SystemStatusService.cs,NomadApiHost.cs}`, `src/Nomad.Cli/{Program.cs,CliRenderer.cs}`, `web/index.html`, `tests/Nomad.Tests/{DatabaseTests.cs,TestWorkspace.cs,ApiIntegrationTests.cs}`, `docs/{REPORT.md,TEST_RESULTS.md,NOMAD_DEV_LOG.md,ERRORS-DEV.md,ERRORS.md}`, `BACKLOG.md`.
- **Видалено:** тимчасовий діагностичний `tests/Nomad.Tests/ProbeTests.cs` (створювався й видалений під час розробки, у підсумку відсутній).
- **Не змінювалися:** лаунчери `Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`, `tools/*`, `nomad.root`, `VERSION.txt`, `Nomad.slnx`.
- **Генероване:** `app/` (перепубліковано), `data/nomad.db` (v2, чистий стан), `data/backups/nomad-pre-migration-v1-20261218-003806.db`, `data/logs/*`, `config/nomad.local.json`.
