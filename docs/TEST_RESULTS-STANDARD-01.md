# NOMAD ВІ 2.1 — STANDARD-01: результати перевірок

**Дата:** 2026-12-18 (UTC+02:00)
**Робочий каталог:** `C:\NOMAD AI CHAT\NOMAD\`
**Ревізія:** `STANDARD-01` (`R05_STANDARD`), етап `STANDARD`, версія `2.1.0`
**Середовище:** Windows 10 (10.0.26300) x64, 7,68 ГБ RAM, 4 логічних ядра; портативний .NET SDK 10.0.405 (runtime 10.0.16); Node.js v22.23.4 (використано для перевірки синтаксису JS та i18n).
**Правило:** максимум два цикли перевірки на проблемний компонент; некритичні залишки — в `BACKLOG.md`.
**Попередні результати:** AI-LOCAL-01 — `docs/TEST_RESULTS-AI-LOCAL-01.md`; MEMORY-01 — `docs/TEST_RESULTS-MEMORY-01.md`; CORE-01 — `docs/TEST_RESULTS-CORE-01.md`; MINIMAL-01 — `docs/TEST_RESULTS-MINIMAL-01.md`; FOUNDATION-01 — `docs/TEST_RESULTS-FOUNDATION-01.md`.

---

## 1. Збірка, тести, portable

| Крок | Команда | Результат |
|---|---|---|
| Restore | `dotnet restore Nomad.slnx` (портативний SDK) | ✅ Нові пакети `PdfPig 0.1.16`, `System.Text.Encoding.CodePages 11.0.0` відновлено |
| Build | `dotnet build Nomad.slnx -c Release --no-restore` | ✅ **0 попереджень, 0 помилок** |
| Tests | `dotnet test Nomad.slnx -c Release --no-build` | ✅ **37/37** (0 не пройдено, 0 пропущено; ≈23 с) |
| Publish | `dotnet publish src/Nomad.Cli/Nomad.Cli.csproj -c Release -r win-x64 --self-contained true -o app` | ✅ `app/` оновлено: **355 файлів, 119 449 576 байт** (додано PdfPig і CodePages) |
| Portable smoke | `app/nomad.exe --help` | ✅ `NOMAD ВІ 2.1.0 (STANDARD-01) — локальний офлайн-чат і база знань`; довідка містить оновлені `/docs ...` і `/import <шлях> [<шлях> ...]` |
| WEB JS syntax | Node.js v22.23.4: `new Function(<script>)` | ✅ Синтаксис коректний |
| WEB i18n | Порівняння ключів uk/ru/en і `data-i18n` | ✅ Усі використані в розмітці ключі наявні; набори ключів uk/ru/en однакові (65 ключів у кожному блоці за перевіркою; нові ключі `filter*`, `import*`, `doc*`, `memoryUsed`, `warningUnconfirmedMemory` присутні в усіх трьох мовах) |

Покриття класів: `RootDiscoveryTests` (4), `ConfigTests` (7), `DatabaseTests` (4), `SecurityTests` (4), `ApiIntegrationTests` (1), `MinimalChatTests` (9), `LocalAiTests` (5), `Standard01Tests` (3) — разом **37**.

### Нові тести `Standard01Tests`

| Тест | Що перевіряє |
|---|---|
| `Documents_Import_Formats_Search_Filters_Update_AndCommands` | DOCX (заголовок із `docProps/core.xml`, стиль Heading, таблиця, `sourceName`, `originalSizeBytes`), пошук за вмістом із джерелом, дублікат (той самий id, `duplicate=true`), DOCX із `vbaProject.bin` (попередження про макрос, текст доступний), RTF (кирилиця через `\uN`, пропуск `fonttbl`/`info`/`generator`), PDF із текстовим шаром (`pageCount=1`, пошук `quantum`), сканований PDF → `400 NOMAD_KB_SCANNED_PDF` (згадка OCR), пошкоджені RTF/DOCX → `400 NOMAD_KB_INVALID_DOCUMENT`, EPUB → `415 NOMAD_KB_UNSUPPORTED_FORMAT`, пошук із фільтрами `origin`/`type`/`titleOnly` (вкл. кириличну назву), невалідний фільтр → `400`, список документів із фільтрами, `PUT` оновлення назви/тексту з переіндексацією (старі фрагменти зникають, нові знаходяться, пошук за назвою), заборона редагування SYSTEM-документа, `/docs list docx`, `/docs show <id>`, `/docs delete <id>` і зникнення з індексу |
| `BatchUpload_ReportsPerFileStatus_AndDoesNotAbortOnErrors` | multipart `/api/knowledge/upload-batch`: 3 файли (валідний DOCX, пошкоджений PDF, валідний RTF) → `total=3, imported=2, failed=1`, порядок і коди помилок збережені; повторний пакет → `duplicates=2, imported=0`; пакет із EPUB + TXT → EPUB `failed` з `KbUnsupportedFormat`, TXT імпортовано й знаходиться пошуком |
| `MemoryContextEndpoint_UsesOnlyApprovedRecords_AndLlmStateConstantsAreDefined` | Чернетка не потрапляє в `/api/memory/context`; після `/approve` запис повертається з `CONFIRMED`, `category`, `source`, `estimatedTokens`; чат-відповідь містить `meta.memoryUsed` із цим записом; константи `AiStatuses` (`NOT CONFIGURED`, `READY`, `LOADING`, `WORKING`, `LOADED`, `STOPPED`, `ERROR`) унікальні; `/api/ai/status` повертає один із цих станів |

### Оновлені наявні тести

- `DatabaseTests`: очікування схеми **v4** (свіжа БД, `LatestSchemaVersion`, `PRAGMA user_version`, статус); міграційний тест v1→остання проходить усі кроки, включно з v4.
- `ApiIntegrationTests`: ревізія `STANDARD-01`, етап `STANDARD`, схема **v4**.
- `MinimalChatTests`: ревізія `STANDARD-01` у `/info` та `/api/info`; пошкоджений PDF тепер очікує `400 NOMAD_KB_INVALID_DOCUMENT` (раніше PDF був непідтримуваним форматом → 415); додано перевірку EPUB → `415 NOMAD_KB_UNSUPPORTED_FORMAT`.
- `LocalAiTests` і `SecurityTests` пройшли без змін.

---

## 2. Виправлені під час перевірок дефекти

| № | Дефект | Виправлення |
|---|---|---|
| 1 | `KnowledgeBaseService.ReadDocument` читав `meta` за індексом 15 замість 14 → `ArgumentOutOfRangeException` у списку/перегляді документів (виявлено 13 падіннями наявних тестів) | Індекс виправлено на 14 |
| 2 | `ImportFile` записував у `source_name` службову мітку API `"upload"` замість імені файлу | `source_name` = ім'я файлу (або `"text input"`/`"file"`), якщо імені немає |
| 3 | Пошук лише за назвою використовував SQLite `lower()/LIKE`, який не враховує регістр кирилиці → «Оновлений звіт» не знаходився | `FetchTitle` фільтрує назви в C# через `char.ToLowerInvariant` |
| 4 | `/docs` без аргументів повертав `action="docs_list"` замість сумісного `"docs"` | Повернуто `"docs"` для списку (фільтри/помилки — так само) |
| 5 | Тестовий PDF-пошук `NOMAD PDF` витіснявся вбудованими SYSTEM-документами за bm25 | Тест переведено на унікальний термін `quantum` (дефект тесту, не коду) |

---

## 3. Що перевірено API-сценаріями (xUnit, ізольовані тимчасові корені)

- Імпорт: TXT/MD (наявні тести) + DOCX/RTF/PDF (нові), одиничний (`/api/knowledge/upload`, JSON `/api/knowledge/documents`) і пакетний (`/api/knowledge/upload-batch`).
- Помилки: порожній файл, не-UTF-8, завеликий текст (>1 МБ), пошкоджений PDF/RTF/DOCX, сканований PDF, непідтримуваний формат (EPUB), SYSTEM у `origin` → очікувані 400/413/415 із кодами NOMAD.
- Пошук: за вмістом, за назвою (`titleOnly`), фільтри `origin`/`type`, невалідний фільтр, відсутність результатів, після видалення документа результатів немає.
- Документи: список із фільтрами, перегляд із метаданими й текстом, оновлення назви/тексту, заборона SYSTEM, видалення, `/docs show|list|delete`.
- Пам'ять: `/api/memory/context` (лише APPROVED), `meta.memoryUsed`, попередження `unconfirmed_memory` (наявний тест).
- LLM: наявні тести каталогу/режимів/fallback без runtime проходять; нові константи `LOADING`/`WORKING` перевірені; статус `/api/ai/status` валідний.

---

## 4. Обмеження перевірок

- Візуальний браузерний прогін оновленого WEB (фільтри, пакетний імпорт, перегляд документів, блок пам'яті, стани AI) не виконувався; перевірено синтаксис JS, i18n, наявність елементів і відповідність API-контрактам.
- Живий прогін із реальним `llama-server` у цій ревізії не повторювався; переходи `LOADING`/`WORKING` у живому процесі не спостерігалися (реалізовані в `LocalAiService`, константи покриті тестом, наявні стани READY/NOT CONFIGURED/STOPPED перевірені наявними `LocalAiTests`).
- Реальна БД `data/nomad.db` не відкривалася й не мігрувалася в цій ревізії; міграція v4 перевірена xUnit на тимчасових БД. Під час наступного запуску NOMAD виконає міграцію v3→v4 з бекапом.
- PDF-вилучення перевірено на синтетичному PDF із Type1 Helvetica (латиниця); складніші PDF (вбудовані шрифти, кирилиця, кілька колонок) не тестувалися.
- RTF-парсер перевірено на синтетичному RTF (кирилиця через `\uN`, службові групи); екзотичні RTF-конструкції не тестувалися.
- DOCX-парсер перевірено на мінімальному DOCX (заголовок, абзаци, таблиця, `docProps/core.xml`, `vbaProject.bin`); реальні складні DOCX (колонтитули, зноски, списки) можуть вилучатися частково.

---

## 5. Помилки

- Помилки розробки STANDARD-01 (DEV-128…DEV-132) — `docs/ERRORS-DEV.md`.
- Очікувані runtime-помилки негативних сценаріїв — `docs/ERRORS.md` (розділ STANDARD-01).
