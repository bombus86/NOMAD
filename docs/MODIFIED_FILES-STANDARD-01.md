# NOMAD ВІ 2.1 — STANDARD-01: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-18 (UTC+02:00)
**Ревізія:** `STANDARD-01` (`R05_STANDARD`), етап `STANDARD`
**Облік:** зміни відносно стану після AI-LOCAL-01; документи AI-LOCAL-01 — `docs/REPORT-AI-LOCAL-01.md`, `docs/TEST_RESULTS-AI-LOCAL-01.md`, `docs/MODIFIED_FILES-AI-LOCAL-01.md`.
**Попередні переліки:** `docs/MODIFIED_FILES-AI-LOCAL-01.md`, `docs/MODIFIED_FILES-MEMORY-01.md`, `docs/MODIFIED_FILES-CORE-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`, `docs/FILES_CHANGED.txt`.

---

## Створені файли

### Код
| Файл | Призначення |
|---|---|
| `src/Nomad.Chat/Documents/DocumentExtractor.cs` | Вилучення тексту з TXT/MD (строгий UTF-8), PDF (PdfPig; порядкове групування слів; підпис `%PDF-`; сканований PDF → `NOMAD_KB_SCANNED_PDF`), DOCX (`ZipArchive` + `XDocument`, `DtdProcessing.Prohibit`, макроси лише детектуються, заголовки/таблиці), RTF (власний потоковий парсер: групи, `\'hh`, `\uN`, пропуск `fonttbl/colortbl/info/pict/object` тощо); `DocumentFormats` (визначення формату за розширенням, бінарні/текстові), ліміт вилучених символів, попередження |

### Тести
| Файл | Призначення |
|---|---|
| `tests/Nomad.Tests/Standard01Tests.cs` | 3 тести STANDARD-01: імпорт DOCX (заголовок, таблиця, макрос-попередження), RTF (кирилиця, пропуск службових груп), PDF (текстовий шар, сканований → `KbScannedPdf`, пошкоджений → `KbInvalidDocument`), дублікати, фільтри пошуку/списку, оновлення з переіндексацією, заборона редагування SYSTEM, команди `/docs`; пакетний multipart-імпорт із частковими помилками й дублікатами; `/api/memory/context` (лише APPROVED), `meta.memoryUsed`, константи станів LLM |

### Документація (архівні копії AI-LOCAL-01)
| Файл | Призначення |
|---|---|
| `docs/REPORT-AI-LOCAL-01.md` | Копія звіту AI-LOCAL-01 перед записом звіту STANDARD-01 |
| `docs/TEST_RESULTS-AI-LOCAL-01.md` | Копія результатів AI-LOCAL-01 |
| `docs/MODIFIED_FILES-AI-LOCAL-01.md` | Копія переліку файлів AI-LOCAL-01 |

---

## Змінені файли

### Код, конфігурація збірки, WEB
| Файл | Що змінено |
|---|---|
| `Directory.Build.props` | `<NomadRevision>STANDARD-01</NomadRevision>` |
| `config/nomad.json` | `chat.maxUploadBytes=26214400`, `chat.maxExtractedChars=2000000` (поруч із наявними `maxDocumentBytes=1048576`, `maxMessageChars=8000`, `maxHistoryTokens=2048`) |
| `src/Nomad.Core/NomadInfo.cs` | `Revision="STANDARD-01"`, `RevisionCode="R05_STANDARD"`, `Stage="STANDARD"` |
| `src/Nomad.Core/Errors/NomadError.cs` | Нові коди `NOMAD_KB_INVALID_DOCUMENT`, `NOMAD_KB_SCANNED_PDF` |
| `src/Nomad.Core/Configuration/NomadConfig.cs` | `ChatConfig`: `MaxUploadBytes` (25 МБ), `MaxExtractedChars` (2 млн), валідація діапазонів |
| `src/Nomad.Core/Storage/NomadDatabase.cs` | Міграція v4 `standard01-documents`: `kb_documents.source_name`, `original_size`, індекси `ix_kb_documents_checksum`, `ix_kb_documents_type`, заповнення `source_name` з `meta` |
| `src/Nomad.Ai/LocalAiContracts.cs` | `AiStatuses.Loading = "LOADING"`, `AiStatuses.Working = "WORKING"` з описами |
| `src/Nomad.Ai/LocalAiService.cs` | Відстеження `_loadingModelName` (навколо `LlamaServerProcess.StartAsync`) і `_activeRequests` (навколо генерації); `ComputeStatus`/`BuildState` повертають `LOADING`/`WORKING` із деталями |
| `src/Nomad.Chat/Nomad.Chat.csproj` | Пакети `PdfPig 0.1.16`, `System.Text.Encoding.CodePages 11.0.0` |
| `src/Nomad.Chat/ChatContracts.cs` | `KnowledgeSourceTypes` (`pdf`, `docx`, `rtf`, `all`, `Importable`); `KnowledgeDocument` (`OriginalSizeBytes`, `SourceName`, `PageCount`, `PromptSuspicious`, `Warnings`); `SearchHit.SourceName`; `SearchOptions`; поля фільтрів у `SearchResponse`; `ImportDocumentResult.Duplicate`/`Warnings`; `BatchImportItem`/`BatchImportResult`; `SourceRef.SourceName`; етап `STANDARD` |
| `src/Nomad.Chat/KnowledgeBaseService.cs` | `ImportFile`/`ImportBatch` (визначення формату, ліміти, дублікати за SHA-256 тексту, метадані, попередження, `PromptGuard`); `ImportCore`; `ListDocuments(origin, type)`; `GetDocument` з метаданими; `UpdateDocument` з переіндексацією (SYSTEM заборонено); `Search` із фільтрами `origin`/`type`/`titleOnly`; `FetchTitle` (C#-порівняння назв для кирилиці); `FetchFts`/`FetchLike` із фільтрами; `FindByChecksum`; `ReadDocument`/`ParseMeta` |
| `src/Nomad.Chat/ChatService.cs` | `/docs list [origin] [type]`, `/docs show <id|номер>`, `/docs delete`, `/docs search`; `Search`/`ImportFile`/`ImportBatch`/`UpdateDocument`/`ListDocuments`/`ResolveDocumentId`; `SourceName` у джерелах чату |
| `src/Nomad.Chat/ChatTexts.cs` | Тексти uk/ru/en: `/help`, `/docs`, `/import`, `/docs show`, дублікат, підсумок пакетного імпорту, джерела з `sourceType`/`sourceName`/id |
| `src/Nomad.Chat/MemoryService.cs` | `BuildContext` виключає записи з `Reliability == UNVERIFIED` (обидві гілки — з запитом і без) |
| `src/Nomad.Chat/InfoCatalog.cs` | Описи `kb-search`, `kb-import` (TXT/MD/PDF/DOCX/RTF, `TESTED`), `kb-filters`, `kb-origins` (`TESTED`), `memory-context` (без UNVERIFIED, `/api/memory/context`), `llm-provider` (LOADING/WORKING), `docs-pdf` (`TESTED`), `docs-other` (`PLANNED`: EPUB/FB2/архіви/OCR) |
| `src/Nomad.Chat/MemoryIdentity.cs` | Оновлені можливості/обмеження/заплановане/історія для STANDARD-01 (схема БД v4) |
| `src/Nomad.Chat/BuiltInKnowledge.cs` | Довідка uk/ru/en: формати документів, `/docs list|show|delete`, `/import <шлях> ...`, ліміти, дублікати, сканований PDF, фільтри |
| `src/Nomad.Api/Contracts.cs` | `SearchRequest.Origin/Type/TitleOnly`; `UpdateDocumentRequest` |
| `src/Nomad.Api/NomadApiHost.cs` | Ліміт тіла 64 МіБ; `/api/knowledge/search` (GET/POST) із фільтрами; `/api/knowledge/documents` із фільтрами; `PUT /api/knowledge/documents/{id}`; `/api/knowledge/upload` (сирі байти, ліміти за типом); `POST /api/knowledge/upload-batch` (multipart, до 50 файлів); `GET /api/memory/context`; мапінг нових помилок (400/415) |
| `src/Nomad.Api/SystemStatusService.cs` | Опис компонента знань: формати TXT/MD/PDF/DOCX/RTF і ліміти |
| `src/Nomad.Cli/CliApiClient.cs` | `UploadAsync` передає сирі байти з `application/octet-stream` |
| `src/Nomad.Cli/Program.cs` | `/import` приймає кілька шляхів (з лапками), `PathGuard.ResolveExistingFile` з лімітом, показ дубліката/помилки по файлу, підсумок пакетного імпорту |
| `src/Nomad.Cli/CliRenderer.cs` | Довідка: `/docs [list|show|delete|search]`, `/import <шлях> [<шлях> ...]` |
| `web/index.html` | Фільтри пошуку БЗ (походження/тип/лише назва), джерело й id у результатах, кнопка «Показати в документах»; `multiple`-завантаження TXT/MD/PDF/DOCX/RTF через `/api/knowledge/upload-batch` із результатами по файлах; фільтри списку документів, метадані (джерело, розмір файлу, сторінки, попередження, `promptSuspicious`), зміна назви; блок використаної пам'яті в чаті; стани AI `LOADING`/`WORKING` і опитування; i18n uk/ru/en; `api()` підтримує `FormData`/`Blob` |
| `tests/Nomad.Tests/DatabaseTests.cs` | Очікування схеми v4 |
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | Ревізія `STANDARD-01`, етап `STANDARD`, схема v4 |
| `tests/Nomad.Tests/MinimalChatTests.cs` | Ревізія `STANDARD-01`; пошкоджений PDF → `400 KbInvalidDocument`; EPUB → `415 KbUnsupportedFormat` |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/REPORT.md` | Звіт STANDARD-01 (IMPLEMENTED/VERIFIED/PARTIAL/NOT IMPLEMENTED/DEFERRED/BLOCKED, рішення, перевірки, обмеження) |
| `docs/TEST_RESULTS.md` | Результати перевірок STANDARD-01 (37/37, збірка, portable, JS/i18n, опис нових тестів) |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/NOMAD_DEV_LOG.md` | Додано запис STANDARD-01 |
| `BACKLOG.md` | Оновлено шапку; додано прогрес STANDARD-01 і нові пункти (автовитяг пам'яті, EPUB/FB2/архіви/OCR, семантичний пошук, браузерний прогін WEB, живий прогін LLM-станів) |

---

## Dev-only файли (не входять у поставку)

| Файл | Стан |
|---|---|
| `config/nomad.local.json` | Не змінювався в цій ревізії; gitignored, не постачається, не входить у `app/` |

---

## Видалені файли

У дереві проєкту файли не видалялися. Старий проєкт `C:\NOMAD AI CHAT\NOMAD AI\` не змінювався.

---

## Не змінювалися

`VERSION.txt` (`2.1.0`), `Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`, `tools/*`, `nomad.root`, `Nomad.slnx`, `src/Nomad.Ai/Nomad.Ai.csproj`, `.gitignore`, `docs/specs/*`, архівні документи FOUNDATION/MINIMAL/CORE/MEMORY/AI-LOCAL (`docs/REPORT-*.md`, `docs/TEST_RESULTS-*.md`, `docs/MODIFIED_FILES-*.md`, `docs/CURRENT_STATE.md`, `REUSE_MAP.md`, `REPLACEMENT_LIST.md`, `MIGRATION_PLAN.md`, `BACKUP_MANIFEST.md`, `docs/FILES_CHANGED.txt`), `tests/Nomad.Tests/{RootDiscoveryTests,ConfigTests,SecurityTests,LocalAiTests,TestWorkspace}.cs`, `src/Nomad.Ai/{GgufInspector,LlamaRuntime,AiContracts}.cs`.

---

## Генероване / службове (не вихідний код)

| Шлях | Стан |
|---|---|
| `app/` | Перепубліковано (self-contained win-x64): **355 файлів, 119 449 576 байт**; додано PdfPig і CodePages; `nomad.dll`/`nomad.exe` зібрані 2026-12-18 23:07; `app/nomad.exe --help` показує `STANDARD-01` |
| `data/nomad.db` | Не змінювалася в цій ревізії (залишається v3; міграція до v4 виконається під час наступного запуску NOMAD, з бекапом згідно з `storage.backupBeforeMigration`) |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Службові каталоги збірки |
