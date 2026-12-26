# NOMAD ВІ 2.1 — EMBEDDING-01: звіт про виконання

**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`), етап `EMBEDDING` · версія `2.1.0` · схема БД **v5** (`embedding01-engine`)
**Дата:** 2026-12-19 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Старий проєкт:** `D:\NOMAD AI CHAT\NOMAD AI\` — read-only, не змінювався (лише джерело портативного .NET SDK).
**Специфікація:** `EMBEDDING-01 NOMAD EMBEDDING ENGINE.txt`.
**Попередні звіти:** STANDARD-01 — `docs/REPORT-STANDARD-01.md`; AI-LOCAL-01 — `docs/REPORT-AI-LOCAL-01.md`; MEMORY-01 — `docs/REPORT-MEMORY-01.md`; CORE-01 — `docs/REPORT-CORE-01.md`; MINIMAL-01 — `docs/REPORT-MINIMAL-01.md`; FOUNDATION-01 — `docs/REPORT-FOUNDATION-01.md`.

---

## 1. Підсумковий статус

| Категорія | Зміст |
|---|---|
| **EMBEDDING-01** | **IMPLEMENTED** — незалежний модуль NOMAD EMBEDDING ENGINE (провайдер, індекс, сервіс, гібридний пошук), інтеграція з KB/Memory/чатом, WEB/CLI/API |
| **Перевірки** | **TESTED** — 2 цикли; xUnit **44/44** (37 наявних + 7 нових `EmbeddingTests`), збірка **0 попереджень / 0 помилок**, portable `app/` (355 файлів, 119 726 420 байт), живий прогін на ізольованому корені з реальною моделлю EmbeddingGemma 2 і llama.cpp CPU-only |
| **Приймання** | **ACCEPTED** — критерії §17 виконано; некритичні залишки — `BACKLOG.md` |

| Категорія | Що сюди належить |
|---|---|
| **IMPLEMENTED** | `Embedding Provider` (`IEmbeddingProvider`, `LocalEmbeddingProvider` — llama.cpp CPU-only, EmbeddingGemma 2 GGUF, шаблони запиту/документа, L2, mean pooling, розмірність 768); `Embedding Index` (SQLite: `embedding_vectors`, `embedding_sources`, `embedding_meta`; покоління `gen_*`; косинусний пошук; фільтри; контроль сумісності); `Embedding Service` (статус, модель, embed тексту, індексація документа/всієї бази, інкрементальна індексація за подіями KB/Memory, черга, пакетна обробка, зупинка, видалення, перебудова); `Hybrid Search` (FTS5 + семантика, RRF, дедуплікація, режими AUTO/FTS_ONLY/SEMANTIC_ONLY/HYBRID, безпечний відкат на FTS5); API `/api/embedding/*`; CLI `/embedding status|model|search|index|rebuild|stop|delete|mode`; WEB-вкладка «Embedding Engine»; коди помилок `NOMAD_EMBEDDING_*`; статус/інформація/ідентичність/довідка; схема БД v5. |
| **VERIFIED** | Див. §3 і `docs/TEST_RESULTS.md`: 44/44 xUnit; збірка; portable publish; `node`-перевірка JS та i18n; живий прогін: міграція v3→v5 із бекапом, embed (768, L2=1.0), повна/інкрементальна індексація, семантичний пошук uk/ru/en на перефразованих запитах, FTS_ONLY/SEMANTIC_ONLY/HYBRID/AUTO, дедуплікація, новий/змінений/видалений документ, зупинка та повна перебудова, відсутність моделі, несумісність конфігурації та відновлення перебудовою, режими API, CLI-команди, `/status`, `/api/info`, WEB-розмітка, фільтрація секретів. |
| **PARTIAL** | Візуальний браузерний прогін вкладки «Embedding Engine» не виконувався (перевірено синтаксис JS, i18n, серверну віддачу HTML і API-сценарії). |
| **NOT IMPLEMENTED** | Мультимодальні embeddings (зображення/аудіо/відео), OCR, навчання/донавчання, автоматичне створення спогадів, складні RAG-ланцюжки, зовнішня векторна БД, хмарні embedding API, ANN-індекс (лише точний косинусний перебір). |
| **DEFERRED** | ANN-індекс для великих корпусів; калібрування RRF-ваг на ширшому корпусі; повторне нарізання (chunking) документів KB власними фрагментами замість наявних `kb_chunks`; окремий portable-пакет із рушієм і моделлю; семантичний RAG (`semantic-rag` — `PLANNED`) — `BACKLOG.md`. |
| **BLOCKED** | Немає |

---

## 2. Що реалізовано

### 2.1 Архітектура модуля (незалежний від Chat/AI/LLM/сховища/моделі)
- **`src/Nomad.Ai/EmbeddingContracts.cs`** — контракти провайдера: `IEmbeddingProvider`, `EmbeddingInput`, `EmbeddingKind` (Query/Document), `EmbeddingModes` (AUTO/FTS_ONLY/SEMANTIC_ONLY/HYBRID), `EmbeddingStatuses`, `EmbeddingException` з кодами `NOMAD_EMBEDDING_*`.
- **`src/Nomad.Ai/LocalEmbeddingProvider.cs`** — адаптер llama.cpp (EmbeddingGemma 2 GGUF): пошук runtime лише за `embedding.runtimePath` або портативними каталогами (`engines/llama.cpp`, `runtime/llama.cpp`, `tools/llama.cpp`), пошук моделі лише за `embedding.modelPath` або `embedding.modelsDirectories` (без сканування дисків і автозавантажень), перевірка GGUF-метаданих (`gemma-embedding2`, розмірність, pooling, causal), запуск `llama-server.exe --embedding --pooling mean --embd-normalize 2` на loopback зі випадковим портом і ключем, у Job Object NOMAD (CPU ≤50 %, kill-on-close), запити `/v1/embeddings` пакетами, контроль RAM-резерву ≥20 % і LOW_RESOURCE (2 потоки, контекст 2048, batch 8), зупинка й повторний запуск, обробка падінь runtime.
- **`src/Nomad.Chat/Embedding/EmbeddingContracts.cs`** — стан модуля/індексу/моделі/ресурсів, `EmbeddingIndexDescriptor` (версія рушія, id/назва/версія/файл/розмір моделі, версія runtime, pooling, нормалізація, версія інструкцій, шаблони запиту/документа, chunking, розмірність), ключі сумісності `StaticKey`/`FullKey`, `Diff`.
- **`src/Nomad.Chat/Embedding/EmbeddingIndex.cs`** — векторне сховище в наявній SQLite (без зовнішніх сервісів): таблиці `embedding_vectors`, `embedding_sources`, `embedding_meta` (міграція v5 `embedding01-engine`), покоління (`gen_*`), зберігання тексту фрагмента, зв'язок із документом/записом пам'яті, косинусний пошук, фільтри за походженням/типом, видалення джерела з усіх поколінь, прибирання часткових поколінь.
- **`src/Nomad.Chat/Embedding/EmbeddingService.cs`** — спільний сервіс для WEB/CLI/API: стан, модель, embed, індексація документа/всієї бази, фонова черга з подій KB/Memory (`IEmbeddingEvents`), інкрементальна індексація за checksum, пакетна обробка, ліміти (`maxChunksPerSource`, `maxQueueSize`), зупинка, видалення індексу, перебудова, пошук за режимами, перевірка сумісності та безпечна перебудова в новому поколінні.
- **`src/Nomad.Chat/Embedding/HybridRanker.cs`** — RRF-злиття (`k=60`, `w_fts=1.0`, `w_sem=1.0`, налаштовуються), дедуплікація за ключем «джерело + документ/запис + фрагмент», `MergeSingleChannel` для одноканальних режимів (оцінка = власна оцінка каналу).
- **Інтеграція:** `KnowledgeBaseService.Search` використовує `IKnowledgeSemanticSearch` (режими через `SearchOptions.Mode`, `AUTO`→HYBRID/FTS_ONLY), `SearchFtsOnly` лишається без змін; `MemoryService` повідомляє `IEmbeddingEvents` про зміни/видалення; `NomadApplication` зв'язує сервіси.

### 2.2 Модель і рушій (перевірено)
| Параметр | Значення |
|---|---|
| Модель | **EmbeddingGemma 2** — `embeddinggemma-2-UD-Q4_K_XL.gguf` (GGUF v3, архітектура `gemma-embedding2`, назва «Embeddinggemma 2», версія 2, ліцензія apache-2.0, 167,5 МБ, контекст 262144, 24 шари, `embedding_length` 512, `pooling_type` mean, causal=false, токенізатор gemma4) |
| Розмірність | **768** (вихід моделі; `embedding_length_out`), нормалізація **L2** (норма вектора = 1.0 — перевірено) |
| Шаблони | запит: `task: search result | query: {content}`; документ: `title: {title} | text: {content}`; версія інструкцій `embeddinggemma-2-v1` |
| Рушій | llama.cpp CPU-only, `llama-server.exe` `version: 1.2.0-dev (build 13368, commit 7b923e60a)` (`D:\NOMAD AI CHAT\NOMAD-DEV-RUNTIME\llama.cpp\b13368-cpu-x64`, dev-only `config/nomad.local.json`, у `app/` не входить) |
| Режим | CPU-only (`-ngl 0`), loopback `127.0.0.1`, лише `--embedding`; на хості 7,8 ГБ / 4 ядра — `LOW_RESOURCE`: 2 потоки, контекст 2048, batch 8 |

### 2.3 Джерела індексації
- Вбудована системна база знань (21 документ) і користувацькі документи KB (наявні `kb_documents`/`kb_chunks`, без другої бази документів).
- Довготривала пам'ять: **лише `APPROVED` + `CONFIRMED`** і **`APPROVED` + `INFERRED`**; не індексуються `DRAFT`, `REJECTED`, `UNVERIFIED`, записи з відмовою користувача (`IsRefused`) і секрети (`IsSecret`).
- Нові/змінені/видалені документи: події KB → видалення старих векторів і фонова переіндексація; видалення прибирає вектори з усіх поколінь; зміна пам'яті перевіряє придатність запису.
- Фрагменти: для KB — наявні фрагменти документа; для пам'яті — вікно `chunkChars=1200`, `chunkOverlap=150`; ліміт `maxChunksPerSource=1000` із попередженням.

### 2.4 Векторне сховище
- Обрано **SQLite** (наявна `data/nomad.db`, `Microsoft.Data.Sqlite`) — без зовнішніх сервісів, бібліотек і хмари.
- Таблиці: `embedding_vectors` (покоління, вид джерела, id джерела/документа, номер фрагмента, заголовок, текст, вектор `float32` BLOB, розмірність, модель, версія, ключ конфігурації, час індексації), `embedding_sources` (checksum, кількість фрагментів, ключ конфігурації, час), `embedding_meta` (активне покоління, опис сумісності, ключ конфігурації, розмірність, режим пошуку, службові прапорці).
- Пошук — точна косинусна подібність у C# (вектори нормалізовані L2), поріг `minSemanticSimilarity=0.55` (налаштовується), фільтри за походженням/типом, ліміти.
- **Безпечна перебудова:** нове покоління `gen_<час>_<id>` будується у фоні; активне покоління перемикається лише після повного успіху; при зупинці/помилці часткове покоління видаляється, попередній робочий індекс лишається; при несумісності вектори різних конфігурацій не змішуються.

### 2.5 Hybrid Search
1. FTS5 (наявний пошук KB `SearchFtsOnly` + пошук пам'яті) — канал `fts`.
2. Embedding запиту → семантичний пошук KB і пам'яті — канал `semantic`.
3. Злиття: **RRF** `score = w_fts/(k+rank_fts) + w_sem/(k+rank_sem)` (`k=60`, ваги 1.0/1.0; `embedding.rrfK`, `ftsWeight`, `semanticWeight`), дедуплікація за ключем, `searchType` = `fts` / `semantic` / `hybrid` (обидва канали), у видачі — назва, джерело, тип, походження, фрагмент, id, оцінка, `ftsScore`/`semanticScore`.
4. Режими: `AUTO` (HYBRID, якщо провайдер і сумісний індекс доступні, інакше FTS_ONLY із поясненням), `FTS_ONLY` (лише FTS5, працює без моделі; оцінка — власна оцінка каналу), `SEMANTIC_ONLY` (лише семантика; оцінка — подібність; без моделі/індексу — зрозуміла помилка 409), `HYBRID` (обидва канали; при збої семантики — безпечний відкат на FTS5 із `notice`).
5. Походження й довіра не змінюються: семантична подібність не є достовірністю; результати не впливають на SYSTEM/IDENTITY.

### 2.6 API, CLI, WEB (спільний сервіс `EmbeddingService`)
- **API:** `GET /api/embedding/status`, `GET /api/embedding/model`, `POST /api/embedding/embed`, `GET|POST /api/embedding/search`, `POST /api/embedding/index` (`{rebuild}`), `POST /api/embedding/rebuild`, `POST /api/embedding/index/{documentId}`, `POST /api/embedding/stop`, `DELETE /api/embedding/index`, `POST /api/embedding/mode`; мапінг `NOMAD_EMBEDDING_*` (400/404/409/503); захист токеном/сесією як інші `/api/*`.
- **CLI (чат-команди):** `/embedding status`, `/embedding model`, `/embedding search <запит> [режим]`, `/embedding index [rebuild]`, `/embedding rebuild`, `/embedding stop`, `/embedding delete`, `/embedding mode AUTO|FTS_ONLY|SEMANTIC_ONLY|HYBRID`, `/embedding` (довідка); оновлені `/help` і `nomad --help`.
- **WEB (`web/index.html`):** вкладка «Embedding Engine» (`view-embedding`): статус модуля/провайдера/моделі/runtime/індексу, кількість документів і фрагментів (KB і пам'ять), ресурси, режим пошуку (AUTO/FTS_ONLY/SEMANTIC_ONLY/HYBRID), кнопки «Індексувати все», «Перебудувати», «Зупинити», «Видалити індекс» (із підтвердженням), пошук із вибором режиму й джерел (KB/пам'ять), картки результатів із `searchType`, оцінками, походженням, фрагментом; опитування статусу під час індексації; i18n uk/ru/en; без `innerHTML`/CDN.
- **Інформація про систему:** `/status` і `/api/info` — компонент `embedding` (NOMAD EMBEDDING ENGINE); можливості `embedding-engine` (`TESTED` або `NOT CONFIGURED`), `embedding-search` (`TESTED`), `embedding-control` (`IMPLEMENTED`), `semantic-rag` (`PLANNED`); оновлені `MemoryIdentity`, `BuiltInKnowledge`, `ChatTexts`.

### 2.7 Ресурси й автономність
- CPU-only; ліміт CPU ≤50 % через Job Object NOMAD (дочірній `llama-server` успадковує job і завершується разом із NOMAD); RAM-резерв ≥20 % перевіряється перед запуском моделі та перед кожним пакетом індексації (нестача → очікування до 30 с, далі безпечна зупинка індексації з поясненням, дані не пошкоджуються, FTS5 працює); `LOW_RESOURCE` (2 потоки, batch 8, контекст 2048); одна фонова черга (`maxQueueSize=2000`), пакетна обробка; зупинка/скасування індексації; індексація не блокує чат (фоновий воркер, окремі HTTP-запити з таймаутами).
- Без автозавантажень моделей, без сканування дисків, без залежності від літери диска чи `C:`; шляхи — відносні або явно задані користувачем (`embedding.runtimePath`, `embedding.modelPath`, `embedding.modelsDirectories`).

---

## 3. Результати перевірок (коротко; деталі — `docs/TEST_RESULTS.md`)

- `dotnet build Nomad.slnx -c Release` → **0 попереджень, 0 помилок**; `dotnet test Nomad.slnx -c Release` → **44/44** (37 наявних + 7 нових `EmbeddingTests`: 6 юніт-тестів ранжування/сумісності + 1 інтеграційний тест API без моделі).
- Portable publish → `app/`: **355 файлів, 119 726 420 байт**; `web/index.html` — синтаксис JS коректний, i18n uk/ru/en повний.
- Живий прогін (ізольований корінь із копією реальної БД v3, порт 8481, реальні EmbeddingGemma 2 + llama.cpp b13368, dev-only `config/nomad.local.json`):
  - міграція **v3→v5** із бекапом; `/api/embedding/status` → `READY`, модель `AVAILABLE`, runtime `FOUND`, індекс `EMPTY`, 21 документ KB, 8 придатних записів пам'яті;
  - `POST /api/embedding/embed` (запит і документ) → 768 вимірів, L2-норма 1.0; холодний старт ~5,4 с;
  - повна індексація: **36 джерел (26 документів / 37 фрагментів KB + 10 записів / 12 фрагментів пам'яті)** за 54–79 с, `READY`, активне покоління `gen_…`, сумісність `true`; інкрементальна індексація й автоіндексація нових/змінених документів працюють;
  - семантичний пошук на перефразованих запитах: uk «як убезпечити бездротову мережу вдома» → «Захист домашньої мережі» (0.8191); uk «чому не запускається локальна мовна модель…» → «Помилки завантаження LLM» (0.7849); ru «где хранятся резервные копии базы данных» → «Резервное копирование данных» (0.7710); en «running from a usb stick without internet» → «Portable offline usage» (0.7226); пам'ять «які відповіді та тему інтерфейсу любить користувач» → «Мова та тема» (PREFERENCE, 0.8329), «на чому написаний проект NOMAD» → «Проект NOMAD» (PROJECT, 0.8107);
  - `FTS_ONLY` (WPA3 → 1 результат, `llama-server` → 2), `HYBRID` (дедуплікація: один запис на фрагмент, `searchType=hybrid`), `AUTO` → `HYBRID`; записи `DRAFT`/`REJECTED`/`APPROVED+UNVERIFIED` у результатах відсутні;
  - новий документ «Кава та чай» проіндексовано автоматично (семантичний запит → топ-1, 0.7757); змінений документ: старі слова зникли з FTS, нові знайдено, семантика знаходить за новим змістом (0.7693); видалений документ зник з індексу й результатів (27→26 документів, 38→37 фрагментів);
  - зупинка перебудови (1/36) → `STOPPED`, попереднє покоління й кількості збережені, пошук працює; повна перебудова 36/36 за 54,3 с → нове покоління, `READY`, сумісність `true`;
  - без моделі/рушія: `NOT CONFIGURED`, `AUTO`→`FTS_ONLY` із поясненням, `SEMANTIC_ONLY` → 409 `NOMAD_EMBEDDING_NOT_CONFIGURED`, embed/index → 404 `NOMAD_EMBEDDING_RUNTIME_NOT_FOUND`, чат працює, CLI й `/api/info` показують `NOT CONFIGURED`;
  - несумісність (`chunkChars` 1200→800): `INCOMPATIBLE` із причиною («розмір фрагмента: 1200 → 800; розмірність вектора: 768 → н/д») і пропозицією перебудови; `AUTO` → `FTS_ONLY` із поясненням; `SEMANTIC_ONLY` → 409 `NOMAD_EMBEDDING_INDEX_INCOMPATIBLE`; `POST /api/embedding/index` → автоматична перебудова 36/36 за 57,4 с → `READY`, сумісність `true`, `chunkChars=800`, семантика працює;
  - режими API: невалідний → 400 `NOMAD_EMBEDDING_INVALID_MODE`; `SEMANTIC_ONLY` застосовано, `AUTO` відновлено;
  - CLI: усі команди `/embedding …` через `/api/messages` (спільний сервіс), `/help` містить `/embedding`, `/status` показує компонент `embedding: READY — NOMAD EMBEDDING ENGINE…`;
  - секрети: документ із паролем/токеном не проіндексовано (0 фрагментів у векторному індексі; семантичний пошук його не повертає);
  - ресурсний запобіжник: під час пікового навантаження хоста (вільно 18,5 % RAM) індексацію безпечно зупинено (`NOMAD_EMBEDDING_INSUFFICIENT_RAM`), дані й активне покоління збережені, FTS5 працює; після вивільнення RAM індексація продовжена й завершена.
- Реальна БД `data/nomad.db` не змінювалася (залишається v3; міграція v5 виконається під час наступного запуску NOMAD з бекапом).

---

## 4. Рішення та компроміси

1. **Мінімально необхідна архітектура:** 4 нові файли коду (`EmbeddingContracts.cs`, `LocalEmbeddingProvider.cs` — у `Nomad.Ai`; `EmbeddingContracts.cs`, `EmbeddingIndex.cs`, `EmbeddingService.cs`, `HybridRanker.cs` — у `Nomad.Chat/Embedding/`), жодних нових NuGet-пакетів і зовнішніх сервісів.
2. **Векторне сховище — наявна SQLite:** окремі таблиці й покоління; точний косинусний пошук у C#; для контрольованого корпусу (одиниці-сотні документів) цього достатньо, ANN — у BACKLOG.
3. **RRF без «магічних» ваг:** початкові `k=60`, `w_fts=1.0`, `w_sem=1.0` зафіксовано й винесено в конфіг; на реальних запитах перевірено, що релевантний документ виходить на перше місце; калібрування на ширшому корпусі — у BACKLOG.
4. **Одноканальні режими без RRF:** у `FTS_ONLY`/`SEMANTIC_ONLY` оцінка = власна оцінка каналу (bm25/подібність), порядок — за нормалізованою в межах джерела оцінкою (щоб bm25 KB і оцінка пам'яті 0–1 були зіставні) — виправлено в циклі 2.
5. **AUTO = HYBRID за наявності моделі й сумісного індексу, інакше FTS_ONLY** із чесним `notice`; `HYBRID` при збої семантики відкочується на FTS5, `SEMANTIC_ONLY` повертає зрозумілу помилку.
6. **Сумісність індексу:** опис конфігурації (модель, файл, розмір, версія рушія, pooling, нормалізація, шаблони, версія інструкцій, chunking, розмірність) хешується; зміна будь-якого параметра → `INCOMPATIBLE` із людським поясненням і пропозицією перебудови; змішування векторів різних конфігурацій неможливе.
7. **Пам'ять:** індексуються лише `APPROVED`+`CONFIRMED`/`INFERRED`; `UNVERIFIED` виключається навіть при `APPROVED`; відмови й секрети — на етапі індексації та пошуку; Embedding Engine не створює й не змінює спогадів.
8. **Портативність:** модель і рушій не входять до `app/`; без них NOMAD запускається, чат і FTS5 працюють; у `config/nomad.json` лише порожні шляхи й параметри за замовчуванням; dev-шляхи — тільки в gitignored `config/nomad.local.json`.

---

## 5. Змінені файли

Повний перелік — `docs/MODIFIED_FILES.md`. Коротко: **нові файли коду** — `src/Nomad.Ai/EmbeddingContracts.cs`, `src/Nomad.Ai/LocalEmbeddingProvider.cs`, `src/Nomad.Chat/Embedding/{EmbeddingContracts,EmbeddingIndex,EmbeddingService,HybridRanker}.cs`; **новий тест** — `tests/Nomad.Tests/EmbeddingTests.cs`; **архівні копії STANDARD-01** — `docs/REPORT-STANDARD-01.md`, `docs/TEST_RESULTS-STANDARD-01.md`, `docs/MODIFIED_FILES-STANDARD-01.md`; змінені `Directory.Build.props`, `config/nomad.json`, `src/Nomad.Core/{NomadInfo,Errors/NomadError,Configuration/NomadConfig,Storage/NomadDatabase}.cs`, `src/Nomad.Ai/{GgufInspector,LocalAiService}.cs`, `src/Nomad.Chat/{KnowledgeBaseService,MemoryService,ChatContracts,ChatService,ChatTexts,InfoCatalog,MemoryIdentity,BuiltInKnowledge,Nomad.Chat.csproj}`, `src/Nomad.Api/{Contracts,NomadApplication,NomadApiHost,SystemStatusService}.cs`, `src/Nomad.Cli/CliRenderer.cs`, `web/index.html`, тести `ApiIntegrationTests`/`DatabaseTests`/`MinimalChatTests`/`LocalAiTests`; оновлені `docs/REPORT.md`, `docs/TEST_RESULTS.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`, `docs/ERRORS-DEV.md`, `docs/ERRORS.md`, `BACKLOG.md`; `app/` перепубліковано.

---

## 6. Відомі обмеження та відкладені завдання

- **Модель і рушій не входять у поставку:** у `app/` немає GGUF і `llama-server`; на іншій машині потрібно явно задати `embedding.modelPath`/`embedding.runtimePath` (або покласти модель у `models/`, runtime у `engines/llama.cpp/`). Без них — `NOT CONFIGURED`, FTS5 і чат працюють.
- **RAM-запобіжник на 8 ГБ хості:** коли вільна RAM хоста падає нижче 20 % резерву з урахуванням ~321 МБ для моделі, запуск моделі/індексація безпечно зупиняються з `NOMAD_EMBEDDING_INSUFFICIENT_RAM`; семантика тимчасово недоступна, FTS5 працює. Це очікувана поведінка (вимога §9), не дефект.
- **Точний перебір векторів** (косинус у C#) — прийнятно для локального корпусу; ANN-індекс і кешування матриці векторів — у BACKLOG.
- **Фрагментація KB** використовує наявні `kb_chunks` (без власного перенарізання); для пам'яті — вікно 1200/150 символів.
- **Якість пошуку перевірено на контрольованому корпусі** (5 користувацьких документів uk/ru/en, 21 вбудований документ, 8 записів ідентичності + 2 тестові записи пам'яті); на ширших корпусах якість не оцінювалася; RRF-ваги не калібрувалися.
- **Візуальний браузерний прогін WEB** не виконувався; перевірено синтаксис JS, i18n, розмітку й API-сценарії.
- **`semantic-rag` (`PLANNED`)**, мультимодальні embeddings, OCR, автовитяг спогадів — поза межами EMBEDDING-01 (§13).
- Реальна БД `data/nomad.db` не мігрувалася в цій ревізії (v3); міграція v5 із бекапом виконається під час наступного запуску NOMAD.

---

## 7. Відповіді на питання §16

1. **Що реалізовано:** незалежний NOMAD EMBEDDING ENGINE (провайдер, індекс, сервіс, гібридний пошук), інтеграція з KB/Memory, API/CLI/WEB, статус/інформація/ідентичність, схема БД v5.
2. **Модель і рушій:** EmbeddingGemma 2 (`embeddinggemma-2-UD-Q4_K_XL.gguf`, `gemma-embedding2`, 768 вимірів, mean pooling, L2) + llama.cpp CPU-only b13368 (`llama-server.exe`, `--embedding`).
3. **CPU-режим:** працює; GPU не використовується; 2 потоки на `LOW_RESOURCE`, Job Object ≤50 % CPU, RAM-резерв ≥20 %.
4. **Джерела:** вбудована й користувацька KB (наявні фрагменти) та пам'ять `APPROVED`+`CONFIRMED`/`INFERRED`; `DRAFT`/`REJECTED`/`UNVERIFIED`/відмови/секрети не індексуються.
5. **Векторне зберігання:** SQLite (наявна БД), таблиці `embedding_vectors`/`embedding_sources`/`embedding_meta`, покоління `gen_*`, точний косинусний пошук.
6. **Hybrid Search:** FTS5 + семантика, RRF (`k=60`, ваги 1.0/1.0), дедуплікація, режими AUTO/FTS_ONLY/SEMANTIC_ONLY/HYBRID, відкат на FTS5, `searchType` і оцінки у видачі.
7. **Мовні сценарії:** перевірено українською (основний), російською та англійською — перефразовані запити знаходять релевантні документи; пам'ять — українською.
8. **FTS5 без моделі:** так; `AUTO`/`HYBRID` переходять на FTS5 із поясненням, `FTS_ONLY` працює, чат працює, статус `NOT CONFIGURED`.
9. **Основні перевірки:** 44/44 xUnit, збірка 0/0, portable publish, живий прогін усіх 12 сценаріїв §14 (див. §3 і `docs/TEST_RESULTS.md`).
10. **Змінені файли:** див. §5 і `docs/MODIFIED_FILES.md`.
11. **Обмеження й відкладені завдання:** див. §6 і `BACKLOG.md`.

---

## 8. Критерії приймання (§17)

- [x] NOMAD EMBEDDING ENGINE існує як незалежний модуль.
- [x] Є відокремлений інтерфейс embedding-провайдера (`IEmbeddingProvider`).
- [x] Перевірено сумісність обраної моделі та рушія (GGUF-метадані, `--embedding`, 768 вимірів, L2=1.0).
- [x] Embeddings створюються локально на CPU.
- [x] Працює індексація текстових документів (повна, інкрементальна, автоіндексація, перебудова).
- [x] Працює семантичний пошук (uk/ru/en, перефразовані запити).
- [x] Працює Hybrid Search разом із FTS5 (RRF, дедуплікація, режими).
- [x] Працює пошук по дозволених записах довготривалої пам'яті (`APPROVED`+`CONFIRMED`/`INFERRED`).
- [x] Зберігається походження знайденої інформації (назва, джерело, тип, походження, id, фрагмент, тип пошуку).
- [x] Зміни та видалення документів відображаються в індексі.
- [x] Версія моделі та параметри сумісності індексу контролюються (`EmbeddingIndexDescriptor`, `INCOMPATIBLE`, перебудова).
- [x] Відсутність рушія або моделі не ламає NOMAD CHAT.
- [x] WEB, CLI та API використовують спільний сервіс (`EmbeddingService`).
- [x] Збережено портативність та обмеження ресурсів (CPU ≤50 %, RAM-резерв ≥20 %, `LOW_RESOURCE`, черга, пакети, зупинка).
- [x] Основні сценарії перевірені на українських текстах.

**Підсумковий статус:** **ACCEPTED** (критерії §17 виконано; спостереження й відкладені пункти — у `BACKLOG.md`).

---

## 9. Висновок

EMBEDDING-01 реалізовано: NOMAD отримав локальний офлайн-модуль векторних представлень на EmbeddingGemma 2 (llama.cpp, CPU-only), індексацію бази знань і дозволеної пам'яті в наявній SQLite з поколіннями й контролем сумісності, семантичний і гібридний (RRF із FTS5) пошук із режимами та безпечним відкатом, спільний сервіс для WEB/CLI/API і керування через `/embedding` та вкладку «Embedding Engine». Без моделі чи рушія NOMAD працює як раніше (FTS5 і чат). Збірка чиста (0/0), 44/44 тестів пройдено, 2 цикли перевірки завершено, portable `app/` оновлено, реальна БД не змінювалася. Критичних блокерів немає. Наступний етап не розпочинався.
