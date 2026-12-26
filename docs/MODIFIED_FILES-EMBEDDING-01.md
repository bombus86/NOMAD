# NOMAD ВІ 2.1 — EMBEDDING-01: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-19 (UTC+02:00)
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`), етап `EMBEDDING`
**Облік:** зміни відносно стану після STANDARD-01; документи STANDARD-01 — `docs/REPORT-STANDARD-01.md`, `docs/TEST_RESULTS-STANDARD-01.md`, `docs/MODIFIED_FILES-STANDARD-01.md`.
**Попередні переліки:** `docs/MODIFIED_FILES-STANDARD-01.md`, `docs/MODIFIED_FILES-AI-LOCAL-01.md`, `docs/MODIFIED_FILES-MEMORY-01.md`, `docs/MODIFIED_FILES-CORE-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`, `docs/FILES_CHANGED.txt`.

---

## Створені файли

### Код
| Файл | Призначення |
|---|---|
| `src/Nomad.Ai/EmbeddingContracts.cs` | Контракти embedding-провайдера: `IEmbeddingProvider`, `EmbeddingInput`, `EmbeddingKind`, `EmbeddingModes` (AUTO/FTS_ONLY/SEMANTIC_ONLY/HYBRID, `Normalize`), `EmbeddingStatuses`, `EmbeddingException` (коди `NOMAD_EMBEDDING_*`) |
| `src/Nomad.Ai/LocalEmbeddingProvider.cs` | Адаптер llama.cpp для EmbeddingGemma 2: пошук runtime/моделі лише за явними шляхами й портативними каталогами, перевірка GGUF-метаданих і архітектури `gemma-embedding2`, запуск `llama-server.exe --embedding --pooling mean --embd-normalize 2` на loopback у Job Object, пакетні запити `/v1/embeddings`, шаблони запиту/документа, L2-нормалізація, контроль RAM-резерву ≥20 % і `LOW_RESOURCE` (потоки/контекст/батч), зупинка й повторний запуск, обробка падінь runtime |
| `src/Nomad.Chat/Embedding/EmbeddingContracts.cs` | Стан модуля/індексу/провайдера/моделі/ресурсів (`EmbeddingState`, `EmbeddingIndexState`, `EmbeddingProviderState`, `EmbeddingModelInfo`, `EmbeddingRuntimeInfo`, `EmbeddingResources`), `EmbeddingSearchRequest`/`EmbeddingSearchHit`/`EmbeddingSearchResponse`, `EmbeddingFusionOptions`, `IEmbeddingEvents`, `IKnowledgeSemanticSearch`, `EmbeddingIndexDescriptor` (опис сумісності, `StaticKey`/`FullKey` з `[JsonIgnore]`, `ToJson`/`FromJson`, `Diff`), стани й коди |
| `src/Nomad.Chat/Embedding/EmbeddingIndex.cs` | Векторне сховище в SQLite: таблиці `embedding_vectors`, `embedding_sources`, `embedding_meta`; покоління `gen_*`; збереження/заміна/видалення джерела (у поточному й усіх поколіннях); косинусний пошук KB і пам'яті з фільтрами й порогом; читання/запис метаданих (активне покоління, опис, розмірність, режим); прибирання поколінь; перевірка відмов (`LoadRefusalHashes`) |
| `src/Nomad.Chat/Embedding/EmbeddingService.cs` | Спільний сервіс NOMAD EMBEDDING ENGINE: стан/модель/ресурси, `EmbedTextAsync`, `StartIndexAll` (повна/інкрементальна/перебудова в новому поколінні), `IndexDocumentAsync`, фонова черга подій KB/Memory (`WorkerLoopAsync`, `Enqueue`), інкрементальна перевірка checksum, пакетна обробка (`EmbedChunksAsync`), `WaitForResourcesAsync` (RAM-резерв, зупинка без пошкодження), `StopIndexing`, `DeleteIndex`, `SearchAsync` (AUTO/FTS_ONLY/SEMANTIC_ONLY/HYBRID, безпечний відкат на FTS5, `notice`), `SetMode`/`GetMode`, `GetModelInfo`, перевірка сумісності (`EnsureActiveForSingle`, `ResolveEffectiveMode`), фільтрація секретів (`IsSecret`) |
| `src/Nomad.Chat/Embedding/HybridRanker.cs` | RRF-злиття (`FuseUnified`, `FuseKnowledge`, `k`, ваги), дедуплікація за ключем «джерело + id + фрагмент», `searchType` (`fts`/`semantic`/`hybrid`), `MergeSingleChannel` для FTS_ONLY/SEMANTIC_ONLY (оцінка = власна оцінка каналу, порядок за нормалізованою оцінкою поміж KB і пам'яттю) |

### Тести
| Файл | Призначення |
|---|---|
| `tests/Nomad.Tests/EmbeddingTests.cs` | 7 тестів EMBEDDING-01: одноканальне семантичне злиття (оцінка = подібність, порядок), FTS_ONLY (оцінка каналу, баланс KB/пам'яті), дедуплікація й ліміт, RRF-дедуплікація `hybrid`, відсутність серіалізації `StaticKey`/`FullKey` і стабільність опису, `EmbeddingModes.Normalize`, інтеграційний тест API без моделі (NOT CONFIGURED, FTS5, 409/400, CLI `/embedding status`, чат, WEB-розмітка, регресія `GET /api/knowledge/search` без `mode`) |

### Документація (архівні копії STANDARD-01)
| Файл | Призначення |
|---|---|
| `docs/REPORT-STANDARD-01.md` | Копія звіту STANDARD-01 перед записом звіту EMBEDDING-01 |
| `docs/TEST_RESULTS-STANDARD-01.md` | Копія результатів STANDARD-01 |
| `docs/MODIFIED_FILES-STANDARD-01.md` | Копія переліку файлів STANDARD-01 |

---

## Змінені файли

### Код, конфігурація збірки, WEB
| Файл | Що змінено |
|---|---|
| `Directory.Build.props` | `<NomadRevision>EMBEDDING-01</NomadRevision>` |
| `config/nomad.json` | Додано секцію `embedding` (усі параметри за замовчуванням: `enabled=true`, `mode=AUTO`, `modelPath=""`, `modelsDirectories=["models"]`, `runtimePath=""`, `contextSize=2048`, `batchSize=8`, `chunkChars=1200`, `chunkOverlap=150`, `maxChunksPerSource=1000`, `maxQueueSize=2000`, `autoIndex=true`, `rrfK=60`, `ftsWeight=1.0`, `semanticWeight=1.0`, `minSemanticSimilarity=0.55`) |
| `src/Nomad.Core/NomadInfo.cs` | `Revision="EMBEDDING-01"`, `RevisionCode="R06_EMBEDDING"`, `Stage="EMBEDDING"` |
| `src/Nomad.Core/Errors/NomadError.cs` | Нові коди `NOMAD_EMBEDDING_NOT_CONFIGURED`, `_RUNTIME_NOT_FOUND`, `_MODEL_NOT_FOUND`, `_MODEL_INCOMPATIBLE`, `_RUNTIME_START_FAILED`, `_MODEL_LOAD_FAILED`, `_RUNTIME_CRASHED`, `_REQUEST_FAILED`, `_INSUFFICIENT_RAM`, `_INVALID_MODE`, `_INDEX_INCOMPATIBLE`, `_INDEX_BUSY`, `_INDEX_EMPTY`, `_UNAVAILABLE`, `_INVALID_TEXT` |
| `src/Nomad.Core/Configuration/NomadConfig.cs` | `EmbeddingConfig` (усі параметри вище), валідація (режим, шляхи, діапазони `rrfK`, ваг, `minSemanticSimilarity`, `chunkChars`/`chunkOverlap`, `batchSize`, `maxQueueSize`, `contextSize`) |
| `src/Nomad.Core/Storage/NomadDatabase.cs` | Міграція **v5** `embedding01-engine`: таблиці `embedding_vectors` (покоління, вид/ід джерела, документ, фрагмент, заголовок, текст, вектор BLOB, розмірність, модель/версія, ключ конфігурації, час), `embedding_sources` (checksum, кількість фрагментів, ключ, час), `embedding_meta` (ключ-значення), індекси |
| `src/Nomad.Ai/GgufInspector.cs` | Читання `embedding_length` з GGUF-метаданих; розпізнавання embedding-архітектур (`gemma-embedding2` тощо) і пояснення, що модель не призначена для генерації |
| `src/Nomad.Ai/LocalAiService.cs` | Embedding-моделі не пропонуються для чату (перевірка архітектури, зрозуміла причина `INCOMPATIBLE`) |
| `src/Nomad.Chat/Nomad.Chat.csproj` | Вилучено `PackageReference System.Text.Encoding.CodePages 11.0.0` (конфлікт із копією з shared runtime у self-contained `app/`); `PdfPig 0.1.16` без змін |
| `src/Nomad.Chat/ChatContracts.cs` | `SearchOptions.Mode`; `SystemSnapshot.EmbeddingStatus`/`EmbeddingDetail`/`EmbeddingMode`; етап `EMBEDDING` |
| `src/Nomad.Chat/KnowledgeBaseService.cs` | Інтеграція семантичного каналу (`SemanticSearch`), `Search` із режимами (`AUTO`→HYBRID/FTS_ONLY, `SEMANTIC_ONLY`, `HYBRID` з відкатом на FTS5), `SearchFtsOnly` для гібридного каналу, `WithMode`/`notice`; порожній `Mode` вважається не заданим (виправлення 400) |
| `src/Nomad.Chat/MemoryService.cs` | `IEmbeddingEvents` (`EmbeddingEvents`) — повідомлення про зміну/видалення записів пам'яті; публічний `IsRefused` для перевірки відмов в індексації та пошуку |
| `src/Nomad.Chat/ChatService.cs` | Властивість `Embedding`; команда `/embedding` (`EmbeddingCommand`: status, model, search, index/rebuild, stop, delete, mode, довідка) через спільний сервіс; обробка `EmbeddingException`/`NomadException` |
| `src/Nomad.Chat/ChatTexts.cs` | Тексти uk/ru/en для `/embedding …`: довідка, статус, модель, зміна режиму, запуск індексації, результати пошуку (режим, `notice`, `searchType`, джерело, походження, оцінки, фрагмент), помилки; рядок `/embedding` у `/help` |
| `src/Nomad.Chat/InfoCatalog.cs` | Можливості `embedding-engine` (`TESTED` або `NOT CONFIGURED`), `embedding-search` (`TESTED`), `embedding-control` (`IMPLEMENTED`), `semantic-rag` (`PLANNED`); опис команд із `/embedding` |
| `src/Nomad.Chat/MemoryIdentity.cs` | Оновлені архітектура, можливості, обмеження (embeddings лише текст/CPU; подібність ≠ істинність), заплановане (мультимодальні embeddings), історія (EMBEDDING-01, схема v5) |
| `src/Nomad.Chat/BuiltInKnowledge.cs` | Довідка uk/ru/en: команда `/embedding …` і короткий опис модуля |
| `src/Nomad.Api/Contracts.cs` | `SearchRequest.Mode`; DTO `EmbeddingTextRequest`, `EmbeddingIndexRequest`, `SetEmbeddingModeRequest` |
| `src/Nomad.Api/NomadApplication.cs` | Зв'язування `ChatService.Embedding` із `EmbeddingService`; реєстрація `IEmbeddingEvents`/`IKnowledgeSemanticSearch` (у складі створення сервісів) |
| `src/Nomad.Api/NomadApiHost.cs` | Маршрути `/api/embedding/status`, `/model`, `/embed`, `/search` (GET/POST), `/index` (POST), `/rebuild`, `/index/{documentId}`, `/stop`, `/index` (DELETE), `/mode`; обробка `EmbeddingException` у middleware; мапінг `NOMAD_EMBEDDING_*` (400/404/409/503); `GET /api/knowledge/search` не передає порожній `mode` |
| `src/Nomad.Api/SystemStatusService.cs` | Компонент `embedding` («NOMAD EMBEDDING ENGINE») у `/status` і `/api/info`; поля `EmbeddingStatus`/`EmbeddingDetail`/`EmbeddingMode` у знімку системи |
| `src/Nomad.Cli/CliRenderer.cs` | Рядок `/embedding …` у довідці та списку команд |
| `web/index.html` | Вкладка «Embedding Engine» (`view-embedding`): статус модуля/провайдера/моделі/runtime/індексу, кількості KB/пам'яті, ресурси, режим пошуку, кнопки індексації/перебудови/зупинки/видалення (з підтвердженням), пошук із режимом і вибором джерел, картки результатів; i18n uk/ru/en (`tabEmbedding`, `emb*`); опитування статусу під час індексації; без `innerHTML`/CDN |
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | Ревізія `EMBEDDING-01`, етап `EMBEDDING`, схема v5 |
| `tests/Nomad.Tests/DatabaseTests.cs` | Очікування схеми v5; перевірка таблиць `embedding_vectors`, `embedding_sources`, `embedding_meta` |
| `tests/Nomad.Tests/MinimalChatTests.cs` | Ревізія `EMBEDDING-01`; `/embedding` у списку команд |
| `tests/Nomad.Tests/LocalAiTests.cs` | Толерантність тесту fallback до RAM-пояснення (`llmNotice` містить `RAM` або `llama.cpp`; код `NOMAD_AI_INSUFFICIENT_RAM` припустимий) |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/REPORT.md` | Звіт EMBEDDING-01 (статус, реалізація, модель/рушій, перевірки, рішення, обмеження, критерії §17) |
| `docs/TEST_RESULTS.md` | Результати перевірок EMBEDDING-01 (44/44, збірка, portable, живий прогін, дефекти циклів 1–2, покриття §14) |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/NOMAD_DEV_LOG.md` | Додано запис EMBEDDING-01 |
| `docs/ERRORS-DEV.md` | Додано DEV-133…DEV-140 (дефекти розробки EMBEDDING-01) |
| `docs/ERRORS.md` | Додано розділ EMBEDDING-01 (очікувані runtime-помилки) |
| `BACKLOG.md` | Оновлено шапку; додано секцію EMBEDDING-01 і нові пункти (ANN-індекс, калібрування RRF, чанкінг KB, portable-пакет із моделлю, браузерний прогін WEB) |

---

## Dev-only файли (не входять у поставку)

| Файл | Стан |
|---|---|
| `config/nomad.local.json` | Не змінювався в цій ревізії (містить dev-шляхи чат-LLM); gitignored, не постачається, не входить у `app/`. Для живих перевірок використовувався тимчасовий ізольований корінь із власним `config/nomad.local.json` (шляхи до EmbeddingGemma 2 і llama.cpp b13368) |

---

## Видалені файли

У дереві проєкту файли не видалялися. Старий проєкт `D:\NOMAD AI CHAT\NOMAD AI\` не змінювався.

---

## Не змінювалися

`VERSION.txt` (`2.1.0`), `Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`, `tools/*`, `nomad.root`, `Nomad.slnx`, `src/Nomad.Ai/Nomad.Ai.csproj`, `.gitignore`, `docs/specs/*`, архівні документи FOUNDATION/MINIMAL/CORE/MEMORY/AI-LOCAL/STANDARD-01 (`docs/REPORT-*.md`, `docs/TEST_RESULTS-*.md`, `docs/MODIFIED_FILES-*.md`, `docs/CURRENT_STATE.md`, `REUSE_MAP.md`, `REPLACEMENT_LIST.md`, `MIGRATION_PLAN.md`, `BACKUP_MANIFEST.md`, `docs/FILES_CHANGED.txt`), `tests/Nomad.Tests/{RootDiscoveryTests,ConfigTests,SecurityTests,Standard01Tests,TestWorkspace}.cs`, `src/Nomad.Ai/{LlamaRuntime,AiContracts}.cs`, `src/Nomad.Cli/{Program,CliApiClient}.cs`, `src/Nomad.Chat/Documents/DocumentExtractor.cs`, `data/*`.

---

## Генероване / службове (не вихідний код)

| Шлях | Стан |
|---|---|
| `app/` | Перепубліковано (self-contained win-x64): **355 файлів, 119 726 420 байт**; `Nomad.Chat.dll`/`Nomad.Api.dll` від 2026-12-19 00:45, `nomad.exe` 00:41; моделей і `llama-server` у `app/` немає |
| `data/nomad.db` | Не змінювалася в цій ревізії (залишається v3, 413 696 байт; міграція до v5 виконається під час наступного запуску NOMAD, з бекапом згідно з `storage.backupBeforeMigration`) |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Службові каталоги збірки |
