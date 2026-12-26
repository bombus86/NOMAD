# NOMAD ВІ 2.1 — STANDARD-01: звіт про виконання

**Ревізія:** `STANDARD-01` (`R05_STANDARD`), етап `STANDARD` · версія `2.1.0`
**Дата:** 2026-12-18 (UTC+02:00)
**Робочий каталог:** `C:\NOMAD AI CHAT\NOMAD\`
**Старий проєкт:** `C:\NOMAD AI CHAT\NOMAD AI\` — read-only, не змінювався (лише джерело портативного .NET SDK).
**Специфікація:** `STANDARD-01 KNOWLEDGE, DOCUMENTS & DAILY ASSISTANT.txt`.
**Попередні звіти:** AI-LOCAL-01 — `docs/REPORT-AI-LOCAL-01.md`; MEMORY-01 — `docs/REPORT-MEMORY-01.md`; CORE-01 — `docs/REPORT-CORE-01.md`; MINIMAL-01 — `docs/REPORT-MINIMAL-01.md`; FOUNDATION-01 — `docs/REPORT-FOUNDATION-01.md`.

---

## 1. Підсумковий статус

| Категорія | Зміст |
|---|---|
| **STANDARD-01** | **IMPLEMENTED** (P1–P4, WEB/CLI/API, безпека, портативність) |
| **Перевірки** | **TESTED** — xUnit **37/37** (34 наявних + 3 нових `Standard01Tests`), збірка **0 попереджень / 0 помилок**, `node --check` JS і перевірка i18n uk/ru/en, portable `app/` перепубліковано (355 файлів, 119 449 576 байт), запуск `app/nomad.exe --help` → `STANDARD-01` |
| **Приймання** | Готово до приймання; некритичні залишки — `BACKLOG.md` |

| Категорія | Що сюди належить |
|---|---|
| **IMPLEMENTED** | P1: імпорт TXT/MD/PDF/DOCX/RTF (одиничний і пакетний), вилучення тексту (PdfPig; DOCX — ZIP+XML без виконання макросів; RTF — власний безпечний парсер), захист від дублікатів (SHA-256), ліміти, зрозумілі помилки, сканований PDF → чесне повідомлення без OCR. P2: розширення БЗ без другої системи зберігання — перегляд, пошук за назвою/вмістом, фільтри за походженням і типом, фрагменти, зв'язок із джерелом, оновлення з переіндексацією, видалення з індексом. P3: Memory Context лише з APPROVED і без UNVERIFIED; показ використаних записів у `meta.memoryUsed` і WEB. P4: стани LLM `LOADING`/`WORKING` додано до наявних; керування через WEB/CLI збережено. WEB і CLI працюють через спільні API/сервіси; i18n uk/ru/en; схема БД v4. |
| **VERIFIED** | Див. §3: 37/37 xUnit, збірка, portable publish, синтаксис JS, наявність i18n-ключів, `app/nomad.exe --help`. |
| **PARTIAL** | Візуальний браузерний прогін оновлених розділів WEB (знання/фільтри/пакетний імпорт/пам'ять/AI) не виконувався; перевірено синтаксис JS, i18n, API-сценарії та наявність елементів. Реальні переходи станів LLM `LOADING`/`WORKING` із живим `llama-server` у цій ревізії не спостерігалися (константи й гілки станів покриті збіркою/тестом констант і наявними тестами READY/NOT CONFIGURED/STOPPED). Живий прогін із реальною LLM не повторювався. |
| **NOT IMPLEMENTED** | EPUB, FB2, архіви (ZIP/7z), OCR, розпізнавання зображень, аудіо/відео, повний редактор документів; автономні агенти, керування ПК, shell-команди через LLM, голос, генерація зображень, навчання/fine-tuning, хмарний синк, мобільні клієнти, IoT, багатокористувацька мережа (§10). |
| **DEFERRED** | Автоматичне вилучення чернеток пам'яті з діалогу (свідомо не робилося: ризик порушити правила MEMORY-01; лише `DRAFT` + підтвердження користувачем — `BACKLOG.md` BL-24/BL-29); семантичний/RAG-пошук (BL-20, BL-35); перекладач (BL-17); формати EPUB/FB2/архіви/OCR (BL-36). |
| **BLOCKED** | Немає |

---

## 2. Що реалізовано за пріоритетами

### P1. Документи
- **Формати:** TXT, MD (`.txt/.md/.markdown`, UTF-8), PDF (PdfPig 0.1.16), DOCX (ZIP+XML через `System.IO.Compression` + `XDocument`, без OpenXml і без виконання макросів), RTF (власний потоковий парсер: групи, `\'hh`, `\uN`, пропуск `fonttbl/colortbl/info/pict/object` тощо). EPUB/FB2/архіви → `415 NOMAD_KB_UNSUPPORTED_FORMAT`.
- **Одиничний і пакетний імпорт:** `POST /api/knowledge/upload` (сирі байти, `X-Filename`), `POST /api/knowledge/upload-batch` (multipart, поле `files`, до 50 файлів, помилка одного файлу не перериває інші), CLI `/import <шлях> [<шлях> ...]`, WEB — `multiple` + пакетне завантаження.
- **Метадані:** назва (явна → із документа → з імені файлу → перший заголовок), формат, `sourceName`, `originalSizeBytes`, `sizeBytes` (розмір вилученого тексту), дата імпорту/оновлення, мова, SHA-256, `pageCount` для PDF, `warnings`.
- **Захист від дублікатів:** SHA-256 вилученого тексту; повторний імпорт повертає `success=true, duplicate=true` і той самий документ, кількість документів не змінюється.
- **Ліміти:** текст 1 МБ (`chat.maxDocumentBytes`), PDF/DOCX/RTF 25 МБ (`chat.maxUploadBytes`), вилучений текст 2 000 000 символів (`chat.maxExtractedChars`, із попередженням про обрізання), до 3000 сторінок PDF; перевищення → `413 NOMAD_KB_DOCUMENT_TOO_LARGE` або зрозуміла помилка.
- **Помилки:** пошкоджений/порожній файл, невірне кодування, підроблений підпис PDF, не-RTF, не-ZIP DOCX → `400 NOMAD_KB_INVALID_DOCUMENT` / `NOMAD_KB_INVALID_ENCODING` / `NOMAD_KB_EMPTY_DOCUMENT` без падіння NOMAD. PDF без текстового шару → `400 NOMAD_KB_SCANNED_PDF` із повідомленням, що OCR не виконується.
- **Безпека:** DOCX-макрос (`vbaProject.bin`) не виконується, лише додається попередження; XML читається з `DtdProcessing.Prohibit` і `XmlResolver=null`; текст документів проходить `PromptGuard` (позначки `promptSuspicious`, `warnings`) і ніколи не виконується як інструкції.

### P2. Розширення бази знань (та сама БЗ)
- **Схема БД v4** (`standard01-documents`): `kb_documents.source_name`, `original_size`, індекси за checksum і типом; дані з `meta` збережені, міграція транзакційна з бекапом.
- **Перегляд і пошук:** `GET /api/knowledge/documents?origin=&type=`, `GET /api/knowledge/documents/{id}` (метадані + текст), пошук за вмістом (FTS5 + каскад AND→OR→LIKE) і за назвою (`titleOnly`, кирилиця без залежності від SQLite `lower()`), фільтри `origin` (SYSTEM/USER/UNVERIFIED) і `type` (builtin/txt/md/pdf/docx/rtf/text), фрагменти, `sourceName`, `documentId` у кожному результаті.
- **Оновлення:** `PUT /api/knowledge/documents/{id}` (назва/текст) із переіндексацією FTS5 і видаленням старих фрагментів; SYSTEM/вбудовані документи не редагуються (`400 NOMAD_VALIDATION_FAILED`). Видалення прибирає документ, фрагменти й індекс.
- **Чат:** відповідь на основі БЗ зберігає джерела (`meta.sources`: `sourceType`, `sourceName`, `documentId`, фрагмент), попередження `unverified_sources`, ніколи не вигадує факти; пошук працює без LLM.
- **CLI/чат-команди:** `/docs`, `/docs list [origin] [type]`, `/docs show <id|номер>`, `/docs delete <id|номер>`, `/docs search <текст>`.

### P3. Довготривала пам'ять
- `MemoryService.BuildContext` виключає `UNVERIFIED` (довірений контекст: `APPROVED` + `CONFIRMED`/`INFERRED`, без SYSTEM-ідентичності, яка передається окремо як захищений блок промпту).
- `meta.memoryUsed` показує використані записи (id, title, category, reliability, source) у відповідях чату; WEB відображає блок «Використані записи пам'яті» та попередження `unconfirmed_memory`.
- Новий `GET /api/memory/context?q=&maxTokens=&category=` для перегляду контексту пам'яті.
- Правила MEMORY-01 збережені: без автостворення підтвердженої пам'яті, SYSTEM/IDENTITY захищені, відмови «не запам'ятовуй» і заборона секретів працюють; автовитяг чернеток — у `BACKLOG.md`.

### P4. Локальна LLM (поверх AI-LOCAL-01)
- Стани: `NOT CONFIGURED`, `READY` (доступна), `LOADING` (завантаження), `WORKING` (робота), `LOADED` (завантажена й простоює), `STOPPED`, `ERROR`. `LOADING` виставляється на час `LlamaServerProcess.StartAsync`, `WORKING` — поки виконується активний запит; WEB підсвічує стани й опитує статус під час `LOADING`/`WORKING`.
- Режими AUTO/BASIC/MANUAL, керування через WEB і CLI `/ai` без змін; без LLM чат, команди, пошук, історія й пам'ять працюють; після помилки LLM — базова відповідь із `meta.llmNotice`, історія зберігається.
- Нових обов'язкових хмарних залежностей немає; нові NuGet-пакети: `PdfPig 0.1.16`, `System.Text.Encoding.CodePages 11.0.0`.

### WEB і CLI
- **WEB (`web/index.html`):** фільтри пошуку (походження, тип, лише назва), картки результатів із джерелом і кнопкою «Показати в документах», пакетний вибір файлів TXT/MD/PDF/DOCX/RTF із показом результату по кожному файлу (додано/дублікат/помилка/попередження), список документів із фільтрами й оновленням, перегляд метаданих (джерело, розмір файлу, сторінки, попередження, `promptSuspicious`), зміна назви, видалення; блок використаної пам'яті в чаті; стани AI. Без `innerHTML`, CDN і зовнішніх URL; i18n uk/ru/en (перевірено повний набір ключів).
- **CLI:** `/import <шлях> [<шлях> ...]` (кілька файлів, дублікати й помилки по файлах), `/docs ...`, `/ai ...`; оновлені `/help` і `nomad --help`.

---

## 3. Перевірки (коротко; деталі — `docs/TEST_RESULTS.md`)

- `dotnet build Nomad.slnx -c Release --no-restore` (портативний .NET SDK 10.0.405) → **0 попереджень, 0 помилок**.
- `dotnet test Nomad.slnx -c Release --no-build` → **37/37** (34 наявних + 3 нових `Standard01Tests`).
- `node --check` еквівалент (Node.js v22.23.4): синтаксис JS у `web/index.html` коректний; усі `data-i18n` ключі присутні в uk/ru/en, набори ключів трьох мов збігаються.
- Portable publish → `app/`: **355 файлів, 119 449 576 байт** (додано PdfPig та CodePages); `app/nomad.exe --help` → `NOMAD ВІ 2.1.0 (STANDARD-01)`.
- Реальні дані `data/nomad.db` у цій ревізії не змінювалися; міграція v1→v4 і створення нової БД v4 перевірені xUnit (`DatabaseTests`), `ApiIntegrationTests`/`MinimalChatTests`/`Standard01Tests` працюють на ізольованих тимчасових коренях.

---

## 4. Рішення та компроміси

1. **Без другої системи зберігання:** документи, фрагменти й FTS5 — у наявних таблицях `kb_documents`/`kb_chunks`/`kb_fts`; нові поля додані міграцією v4, решта метаданих — у наявному JSON `meta`.
2. **DOCX без OpenXml:** `ZipArchive` + `XDocument` (менше залежностей, жодного виконання активного вмісту); макроси лише детектуються.
3. **PDF через PdfPig:** текст вилучається порядково (слова групуються за рядками); сканований PDF без тексту не приймається — OCR поза межами.
4. **RTF власним парсером:** достатньо для тексту, таблиць і кирилиці; складні об'єкти (зображення, вбудовані об'єкти) пропускаються.
5. **Дублікати за вмістом:** SHA-256 вилученого тексту, а не байтів файлу — той самий текст у різних форматах вважається дублікатом.
6. **Пошук за назвою в C#:** через нечутливість SQLite `lower()/LIKE` до регістру кирилиці.
7. **Ліміти розділені:** текст 1 МБ, бінарні файли 25 МБ, вилучений текст 2 млн символів; тіло HTTP-запиту до 64 МіБ (пакетний імпорт).
8. **Сумісність:** `VERSION.txt` = `2.1.0`; ревізія/етап — `Directory.Build.props`/`NomadInfo`; схема БД v4.

---

## 5. Змінені файли

Повний перелік — `docs/MODIFIED_FILES.md`. Коротко: **1 новий файл коду** (`src/Nomad.Chat/Documents/DocumentExtractor.cs`), **1 новий тест** (`tests/Nomad.Tests/Standard01Tests.cs`); змінені `Directory.Build.props`, `config/nomad.json`, `src/Nomad.Core/{NomadInfo,Configuration/NomadConfig,Errors/NomadError,Storage/NomadDatabase}.cs`, `src/Nomad.Ai/{LocalAiContracts,LocalAiService}.cs`, `src/Nomad.Chat/{KnowledgeBaseService,ChatContracts,ChatService,ChatTexts,InfoCatalog,MemoryIdentity,MemoryService,BuiltInKnowledge,Nomad.Chat.csproj}`, `src/Nomad.Api/{Contracts,NomadApiHost,SystemStatusService}.cs`, `src/Nomad.Cli/{Program,CliApiClient,CliRenderer}.cs`, `web/index.html`, тести `DatabaseTests`/`ApiIntegrationTests`/`MinimalChatTests`; оновлені `docs/REPORT.md`, `docs/MODIFIED_FILES.md`, `docs/TEST_RESULTS.md`, `docs/NOMAD_DEV_LOG.md`, `BACKLOG.md`; архівні копії AI-LOCAL-01 (`docs/REPORT-AI-LOCAL-01.md`, `docs/TEST_RESULTS-AI-LOCAL-01.md`, `docs/MODIFIED_FILES-AI-LOCAL-01.md`); `app/` перепубліковано.

---

## 6. Що свідомо не зроблено / обмеження

- EPUB, FB2, архіви, OCR, медіа, повний редактор документів — поза обсягом STANDARD-01 (§10; `BACKLOG.md` BL-36).
- Автоматичне створення чернеток пам'яті з діалогу не додавалося (свідомо, щоб не порушити правила MEMORY-01; `BACKLOG.md`).
- Візуальний браузерний прогін WEB не виконувався; перевірено синтаксис JS, i18n та API.
- Реальні стани `LOADING`/`WORKING` із живим `llama-server` не спостерігалися; живий прогін LLM не повторювався.
- Пошук без стемінгу/векторів (FTS5 + LIKE); кирилична морфологія покривається частково.
- Скановані PDF не розпізнаються (чесне повідомлення); текст із PDF із нестандартними шрифтами може вилучатися частково.

---

## 7. Висновок

STANDARD-01 реалізовано: NOMAD працює з персональними документами TXT/MD/PDF/DOCX/RTF (одинично й пакетно), шукає й переглядає їх у наявній базі знань із фільтрами й джерелами, використовує підтверджену довготривалу пам'ять (без UNVERIFIED) і показує це в контексті, має чіткі стани локальної LLM і керування нею через WEB/CLI — усе працює навіть без локальної моделі. Збірка чиста, 37/37 тестів пройдено, portable `app/` оновлено. Критичних блокерів немає; некритичні залишки — у `BACKLOG.md`.
