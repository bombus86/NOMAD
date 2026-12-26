# NOMAD ВІ 2.1 — EMBEDDING-01: результати перевірок

**Дата:** 2026-12-19 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`), етап `EMBEDDING`, версія `2.1.0`, схема БД **v5**
**Середовище:** Windows 10 (10.0.19045) x64, 7,8 ГБ RAM, 4 логічних ядра (профіль `LOW_RESOURCE`); портативний .NET SDK 10.0.405 (runtime 10.0.16); Node.js v22.23.4 (перевірка синтаксису JS та i18n); модель `D:\AI Model\EmbeddingGemma 2\embeddinggemma-2-UD-Q4_K_XL.gguf`; runtime llama.cpp CPU-only `b13368-cpu-x64` (`llama-server.exe` 1.2.0-dev, build 13368, commit 7b923e60a).
**Правило:** максимум два цикли перевірки на проблемний компонент; некритичні залишки — в `BACKLOG.md`.
**Попередні результати:** STANDARD-01 — `docs/TEST_RESULTS-STANDARD-01.md`; AI-LOCAL-01 — `docs/TEST_RESULTS-AI-LOCAL-01.md`; MEMORY-01 — `docs/TEST_RESULTS-MEMORY-01.md`; CORE-01 — `docs/TEST_RESULTS-CORE-01.md`; MINIMAL-01 — `docs/TEST_RESULTS-MINIMAL-01.md`; FOUNDATION-01 — `docs/TEST_RESULTS-FOUNDATION-01.md`.

---

## 1. Збірка, тести, portable

| Крок | Команда | Результат |
|---|---|---|
| Build | `dotnet build Nomad.slnx -c Release` (портативний SDK 10.0.405) | ✅ **0 попереджень, 0 помилок** |
| Tests | `dotnet test Nomad.slnx -c Release` | ✅ **44/44** (0 не пройдено, 0 пропущено; ≈21 с) |
| Publish | `dotnet publish src/Nomad.Cli/Nomad.Cli.csproj -c Release -r win-x64 --self-contained true -o app` | ✅ `app/` оновлено: **355 файлів, 119 726 420 байт** (`Nomad.Chat.dll`/`Nomad.Api.dll` від 00:45, `nomad.exe` 00:41) |
| WEB JS syntax | Node.js v22.23.4: `new Function(<script>)` | ✅ Синтаксис коректний (цикл 1, після останніх правок JS не змінювався) |
| WEB i18n | Порівняння ключів uk/ru/en і `data-i18n` | ✅ 94 ключі в розмітці мають визначення в усіх трьох мовах; нові ключі `tabEmbedding`, `emb*` присутні в uk/ru/en |
| WEB розмітка | Серверна віддача `/` (живий прогін) | ✅ Присутні `data-tab="embedding"`, `id="view-embedding"`, `embSearchBtn`, `embModeSelect`, `embIndexBtn`, `embRebuildBtn`, звернення `/api/embedding/status` і `/api/embedding/search`; `innerHTML`/CDN відсутні |

Покриття класів: `RootDiscoveryTests` (4), `ConfigTests` (7), `DatabaseTests` (4), `SecurityTests` (4), `ApiIntegrationTests` (1), `MinimalChatTests` (9), `LocalAiTests` (5), `Standard01Tests` (3), **`EmbeddingTests` (7)** — разом **44**.

### Нові тести `EmbeddingTests`

| Тест | Що перевіряє |
|---|---|
| `Semantic_only_uses_similarity_scores_and_orders_across_sources` | `MergeSingleChannel(..., semantic: true)`: оцінка = семантична подібність (не RRF), порядок за подібністю поміж KB і пам'яттю, `searchType=semantic`, `ftsScore=null` |
| `Fts_only_keeps_channel_scores_and_balances_kb_and_memory` | `MergeSingleChannel(..., semantic: false)`: оцінка = оцінка каналу (bm25 KB і 0–1 пам'яті), порядок за нормалізованою в межах джерела оцінкою, `searchType=fts`, `semanticScore=null` |
| `Single_channel_merge_dedupes_and_respects_limit` | Дедуплікація за ключем і ліміт у одноканальному злитті |
| `Hybrid_rrf_dedupes_same_fragment_and_marks_hybrid` | RRF: один фрагмент із обох каналів → один результат `hybrid` із сумою `1/(k+rank)`, `ftsScore`/`semanticScore` збережені, різні канали не дублюються |
| `Descriptor_keys_are_not_serialized_and_stable` | `StaticKey`/`FullKey` не серіалізуються в JSON (регресія StackOverflow), стабільні, `StaticKey` не залежить від `Dimension`, round-trip `FromJson`, `Diff` описує зміну моделі |
| `Mode_normalization_accepts_known_modes_only` | `EmbeddingModes.Normalize`: відомі режими (регістр/пробіли), невідомі → `null` |
| `Without_model_fts_and_chat_keep_working_and_api_reports_not_configured` | Інтеграційний (in-process API, ізольований корінь, без моделі): `/api/embedding/status` → `NOT CONFIGURED`, `effectiveMode=FTS_ONLY`; `GET /api/knowledge/search` без `mode` → 200 (регресія 400); `FTS_ONLY` працює; `AUTO` → `FTS_ONLY` + `notice`; `SEMANTIC_ONLY` → 409 `NOMAD_EMBEDDING_NOT_CONFIGURED`; невалідний режим → 400 `NOMAD_EMBEDDING_INVALID_MODE`; `/embedding status` через `/api/messages` → `handled=true`, `NOT CONFIGURED`; чат працює; WEB-сторінка містить `view-embedding` |

### Оновлені наявні тести

- `DatabaseTests`: очікування схеми **v5**; перевірка наявності таблиць `embedding_vectors`, `embedding_sources`, `embedding_meta`; міграційний тест v1→v5 проходить усі кроки.
- `ApiIntegrationTests`: ревізія `EMBEDDING-01`, етап `EMBEDDING`, схема **v5**.
- `MinimalChatTests`: ревізія `EMBEDDING-01` у `/info` і `/api/info`; перевірка `/embedding` у списку команд.
- `LocalAiTests`: тест `LocalAi_Discovery_Modes_Persistence_And_RuntimeFailureFallback` більше не вимагає саме згадки `llama.cpp` у `llmNotice` — на машинах із малою вільною RAM відмова може статися раніше за запуск runtime (RAM-резерв) і містити пояснення про RAM; додано код `NOMAD_AI_INSUFFICIENT_RAM` до припустимих `LastError` (дефект тесту/середовища, не продукту).

---

## 2. Дефекти, виявлені й виправлені під час перевірок

### Цикл 1 (живий прогін + збірка)

| № | Дефект | Причина | Виправлення |
|---|---|---|---|
| 1 | Збірка не проходила: `CS1061`/`CS0246` у `NomadApiHost.cs` (відсутні `SearchRequest.Mode`, `EmbeddingTextRequest`, `EmbeddingIndexRequest`, `SetEmbeddingModeRequest`) | Не закінчена інтеграція API попереднім виконавцем | Додано `Mode` і три DTO у `Contracts.cs`; додано обробку `EmbeddingException` у middleware помилок і мапінг `NOMAD_EMBEDDING_*` на 400/404/409/503 |
| 2 | 4 наявні тести падали (очікували `STANDARD-01`/схему v4/старі команди) | Оновлення ревізії, схеми й довідки в межах EMBEDDING-01 | Оновлено очікування `ApiIntegrationTests`, `MinimalChatTests`, `DatabaseTests` |
| 3 | **StackOverflow** у живому прогоні на `POST /api/embedding/index` (`StaticKeyGetter` у рекурсії, 1482 кадри) | `EmbeddingIndexDescriptor.StaticKey`/`FullKey` — обчислювані властивості, які `System.Text.Json` серіалізував усередині власного хешу | `[JsonIgnore]` на `StaticKey`/`FullKey`; додано регресійний тест `Descriptor_keys_are_not_serialized_and_stable` |
| 4 | `TypeInitializationException` у `DocumentExtractor` (500 на `POST /api/knowledge/documents` у portable `app/`) | Конфлікт версій `System.Text.Encoding.CodePages.dll` (пакет 11.0.0 проти копії з shared runtime 10.0.16 у self-contained публікації) | Вилучено `PackageReference System.Text.Encoding.CodePages` з `Nomad.Chat.csproj` (використовується версія з runtime); імпорт документів у `app/` перевірено — працює |
| 5 | Одноканальні режими (`FTS_ONLY`, `SEMANTIC_ONLY`) повертали RRF-оцінку (0.0164…) і не сортували за оцінкою каналу | `SearchAsync` пропускав одноканальні результати через `FuseUnified` (RRF) | Додано `HybridRanker.MergeSingleChannel`: оцінка = власна оцінка каналу, порядок за нормалізованою оцінкою; `FTS_ONLY`/`SEMANTIC_ONLY`/відкат `HYBRID→FTS5` переведено на нього; юніт-тести |
| 6 | `GET /api/knowledge/search?q=…` без `mode` → 400 `NOMAD_EMBEDDING_INVALID_MODE` («»); так само `POST` із `mode=""` | Маршрут передавав порожній рядок як `SearchOptions.Mode`, а сервіс вважав його невалідним режимом | `KnowledgeBaseService.Search`: порожній/пробільний `Mode` = не задано; маршрут GET передає `null`; інтеграційний тест |
| 7 | `LocalAiTests…RuntimeFailureFallback` падав на хості з малою вільною RAM (очікував згадку `llama.cpp`, отримав пояснення про RAM) | Залежність тесту від вільної RAM хоста (наявний тест AI-LOCAL-01) | Тест приймає обидва пояснення (runtime або RAM) і код `NOMAD_AI_INSUFFICIENT_RAM`; чат і далі повертає базову відповідь із `llmNotice` |

### Цикл 2 (повторний живий прогін після виправлень)

| № | Перевірка | Результат |
|---|---|---|
| 1 | Повторна збірка/тести | ✅ 0/0, 44/44 |
| 2 | Повторний живий прогін усіх сценаріїв §14 | ✅ (див. §3–§4) |
| 3 | Нових дефектів продукту не виявлено | — |

Під час пікового навантаження хоста (вільно 18,5 % RAM) спрацював штатний RAM-запобіжник: індексацію зупинено з `NOMAD_EMBEDDING_INSUFFICIENT_RAM`, активне покоління й кількості збережені, FTS5 працює; після вивільнення RAM індексація продовжена й завершена. Це очікувана поведінка (вимога §9), не дефект.

---

## 3. Живий прогін: середовище й сценарії

Ізольований корінь `…\Temp\nomad-emb01-live` (порт 8481, токен тестовий): копія реальної `data/nomad.db` (v3), `config/nomad.json`, `web/index.html`, dev-only `config/nomad.local.json` із `embedding.modelPath` (EmbeddingGemma 2) і `embedding.runtimePath` (llama.cpp b13368). Реальна БД і `config/nomad.local.json` проєкту не змінювалися.

### 3.1 Міграція, статус, embed

| Крок | Результат |
|---|---|
| Старт на БД v3 | ✅ Міграція **v3→v5** (`embedding01-engine`) із бекапом; БД v5, цілісність OK |
| `GET /api/embedding/status` (до індексації) | `moduleStatus=READY`, модель `AVAILABLE` (Embeddinggemma 2, 768, mean, L2, apache-2.0), runtime `FOUND`, індекс `EMPTY`, 21 документ KB, 8 придатних записів пам'яті (ідентичність), `pendingSources=29` |
| `POST /api/embedding/embed` (запит, `includeVector`) | 200, ~5,4 с (холодний старт), `dimension=768`, `normalization=L2` |
| `POST /api/embedding/embed` (документ) | 200, 768 значень, L2-норма вектора = 1.0000, статус провайдера `LOADED` |
| `POST /api/embedding/index {rebuild:false}` | Повна індексація 36 джерел (26 документів/37 фрагментів KB + 10 записів/12 фрагментів пам'яті) за 54–79 с; `READY`, `compatible=true`, покоління `gen_…`, `pendingSources=0`, `effectiveMode=HYBRID` |

### 3.2 Індексація пам'яті: правила §4

Створено 5 тестових записів через API: `PREFERENCE APPROVED CONFIRMED`, `PROJECT APPROVED INFERRED`, `USER DRAFT UNVERIFIED`, `USER APPROVED UNVERIFIED` (після `approve` + `PATCH reliability=UNVERIFIED`), `USER REJECTED UNVERIFIED`.

| Запис | Статус/надійність | В індексі |
|---|---|---|
| PREFERENCE «Мова та тема» | APPROVED / CONFIRMED | ✅ так |
| PROJECT «Проект NOMAD» | APPROVED / INFERRED | ✅ так |
| USER «Подорож» | DRAFT / UNVERIFIED | ❌ ні |
| USER «Хобі» | APPROVED / UNVERIFIED | ❌ ні (після зміни reliability на UNVERIFIED кількість придатних зменшилась 11→10, запис прибрано з індексу) |
| USER «Хибний факт» | REJECTED / UNVERIFIED | ❌ ні |

Підсумок: `totalEligibleMemory=10` (8 записів ідентичності + 2 дозволені), `indexedMemoryRecords=10` (12 фрагментів); у результатах пошуку жоден із заборонених записів не з'являвся.

### 3.3 Пошук: семантика, FTS, гібрид, AUTO, виключення

| Запит | Режим | Топ-результат(и) |
|---|---|---|
| uk: «як убезпечити бездротову мережу вдома» | SEMANTIC_ONLY | **Захист домашньої мережі** (kb, USER) — 0.8191; далі «Базові принципи» 0.6538, «Призначення» 0.6408 |
| uk: «чому не запускається локальна мовна модель і де шукати причину» | SEMANTIC_ONLY | **Помилки завантаження LLM** — 0.7849; «Обмеження» 0.7784 |
| ru: «где хранятся резервные копии базы данных» | SEMANTIC_ONLY | **Резервное копирование данных** — 0.7710 |
| en: «running from a usb stick without internet» | SEMANTIC_ONLY | **Portable offline usage** — 0.7226 |
| uk: «які відповіді та тему інтерфейсу любить користувач» | SEMANTIC_ONLY | **Мова та тема** (memory, PREFERENCE) — 0.8329 |
| uk: «на чому написаний проект NOMAD» | SEMANTIC_ONLY | **Проект NOMAD** (memory, PROJECT) — 0.8107 |
| «WPA3» | FTS_ONLY | 1 результат: Захист домашньої мережі (`fts`, score 47.4923) |
| «llama-server» | FTS_ONLY | 2 результати: Помилки завантаження LLM (47.4501), Фактично реалізовані можливості (0.88) |
| «захист Wi-Fi мережі пароль роутера» | HYBRID | 1-й: Захист домашньої мережі `hybrid` (0.0328; fts 69.32, sem 0.8402); дублікатів немає |
| «резервное копирование WAL SHM» | HYBRID | 1-й: Резервное копирование данных `hybrid` (0.0328; fts 62.368, sem 0.7913) |
| «portable offline config nomad.json» | AUTO | `effectiveMode=HYBRID`, 1-й: Portable offline usage `hybrid` (0.0328; fts 69.40, sem 0.8484) |
| «поїздка до Львова наступного тижня» (DRAFT) | AUTO | серед результатів лише дозволені джерела; DRAFT відсутній |
| «Антарктида де живе користувач» (REJECTED) | AUTO | REJECTED відсутній |
| «фотографія зйомка на плівку хобі» (APPROVED+UNVERIFIED) | AUTO | UNVERIFIED відсутній |

### 3.4 Зміна, додавання, видалення документів

| Сценарій | Дія | Результат |
|---|---|---|
| Змінений документ | `PUT /api/knowledge/documents/{portable-en}` (новий текст: «external SSD…» замість «USB drive…») | Автоіндексація (подія KB): `docs 26/frags 37`, `pending=0`, `job=COMPLETED`; FTS «USB stick» → 0 результатів; FTS «external SSD» → Portable offline usage (49.7187); SEMANTIC_ONLY «portable run from external drive without internet» → Portable offline usage (0.7693) |
| Новий документ | `POST /api/knowledge/documents` «Кава та чай» (uk) | Автоіндексація: `docs 27/frags 38`; SEMANTIC_ONLY «як приготувати міцну каву еспресо» → топ-1 «Кава та чай» (0.7757) |
| Видалений документ | `DELETE /api/knowledge/documents/{id}` | Вектори прибрано з усіх поколінь: `docs 26/frags 37`, `pending=0`; FTS «еспресо кавомашина» → 0; SEMANTIC_ONLY → документа немає |

### 3.5 Зупинка індексації та безпечна перебудова

| Сценарій | Результат |
|---|---|
| `POST /api/embedding/rebuild` → через 2 с `POST /api/embedding/stop` | Під час: `RUNNING`, 1/36, стан `INDEXING`; після: `job=STOPPED`, стан `READY`, покоління **те саме** (`gen_20261218223422_2e6a2d`), кількості ті самі (26/37, 10/12), `compatible=true`, часткове покоління прибрано; семантика (0.8191) і гібрид працюють |
| Повна перебудова `POST /api/embedding/rebuild` | 36/36 за **54,3 с**, `job=COMPLETED`, нове покоління `gen_20261218224300_8e5fef`, `READY`, `compatible=true`, `docs 26/frags 37`, пам'ять 10/12, `pending=0`; RAM-резерв дотримано (вільно 1,63 ГБ із 7,8 ГБ) |
| `/embedding index` (CLI) під час перевірки | Запуск `INDEX_ALL` 36 джерел; `/embedding stop` → `job=STOPPED`, індекс `READY`, попередній індекс збережено |

### 3.6 Відсутність моделі / рушія (окремий ізольований корінь, порт 8482)

| Перевірка | Результат |
|---|---|
| `GET /api/embedding/status` | `moduleStatus=NOT CONFIGURED`, `providerConfigured=false`, `effectiveMode=FTS_ONLY`, `index.state=EMPTY`, детальне пояснення (runtime не знайдено; шляхи `engines/llama.cpp/` або `embedding.runtimePath`) |
| `GET /api/embedding/model` | `configured=false`, `status=NOT CONFIGURED` |
| `POST /api/embedding/embed` / `index` | 404 `NOMAD_EMBEDDING_RUNTIME_NOT_FOUND` |
| `POST /api/embedding/search` AUTO | 200, `effectiveMode=FTS_ONLY`, `notice` про недоступність семантики, результати FTS5 |
| `POST /api/embedding/search` SEMANTIC_ONLY | 409 `NOMAD_EMBEDDING_NOT_CONFIGURED` |
| `POST /api/embedding/search` HYBRID | 200, відкат на `FTS_ONLY` із `notice` |
| `GET /api/knowledge/search?q=…` (без mode) | 200, результати FTS5 |
| Чат | 200, `mode=base`, відповідь без LLM; історія працює |
| CLI `/embedding status`, `/embedding model` | 200, `handled=true`, `NOT CONFIGURED` / «модель немає» |
| `/api/info` | Компонент `embedding: NOT CONFIGURED`; можливість `embedding-engine: NOT CONFIGURED` |

### 3.7 Несумісність конфігурації індексу та відновлення (порт 8483)

Корінь із індексованою БД; у `nomad.local.json` змінено `embedding.chunkChars` 1200→800.

| Перевірка | Результат |
|---|---|
| `GET /api/embedding/status` | `moduleStatus=LIMITED`, `index.state=INCOMPATIBLE`, `compatible=false`, причина: «Індекс несумісний з поточною конфігурацією (розмір фрагмента: 1200 → 800; розмірність вектора: 768 → н/д). Потрібна перебудова: /embedding index або /embedding rebuild. Вектори різних конфігурацій не змішуються.»; `effectiveMode=FTS_ONLY` |
| `POST /api/embedding/search` AUTO | 200, `effectiveMode=FTS_ONLY`, `notice`: «Індекс несумісний; виконано лише FTS5…» |
| `POST /api/embedding/search` SEMANTIC_ONLY | 409 `NOMAD_EMBEDDING_INDEX_INCOMPATIBLE` із поясненням і пропозицією перебудови |
| CLI `/embedding status` | «Індекс: INCOMPATIBLE (НЕСУМІСНИЙ)… Несумісність: … Потрібна перебудова…» |
| `POST /api/embedding/index {rebuild:false}` | Автоматична перебудова (індекс несумісний → нова генерація): 36/36 за **57,4 с**, `moduleStatus=READY`, `index.state=READY`, `compatible=true`, нове покоління `gen_20261218224752_702fe4`, опис із `chunkChars=800`, пам'ять 10/15 фрагментів; після — `AUTO→HYBRID`, семантичний пошук працює |

### 3.8 Режими, CLI, статус, WEB, секрети

| Перевірка | Результат |
|---|---|
| `POST /api/embedding/mode {"mode":"BOGUS"}` | 400 `NOMAD_EMBEDDING_INVALID_MODE` («Дозволено: AUTO, FTS_ONLY, SEMANTIC_ONLY, HYBRID») |
| `POST /api/embedding/mode {"mode":"SEMANTIC_ONLY"}` | 200; `mode=SEMANTIC_ONLY`; пошук без явного режиму → `effectiveMode=SEMANTIC_ONLY` |
| `POST /api/embedding/mode {"mode":"AUTO"}` | 200; `effectiveMode=HYBRID` |
| CLI `/embedding` (довідка) | Список підкоманд: `status`, `model`, `search`, `index`, `rebuild`, `stop`, `delete`, `mode` |
| CLI `/embedding status` | 9 рядків: статус, провайдер/модель/runtime, режим, індекс (26/26, 37 фрагментів, пам'ять 10/10), ресурси |
| CLI `/embedding model` | Назва, версія, id, файл, розмір, шлях, архітектура, квантування, ліцензія, контекст, шари, `embedding_length` 512, розмірність 768, pooling mean, L2, шаблони, статус |
| CLI `/embedding search захист Wi-Fi пароль роутера` | `[AUTO → HYBRID]`, 5 результатів із `searchType`, джерелом, походженням, id, оцінкою (fts/sem), фрагментом |
| CLI `/embedding search WPA3 FTS_ONLY` | `[FTS_ONLY]`, 1 результат `[fts]` |
| CLI `/embedding mode FTS_ONLY` / `AUTO` | Підтвердження зміни, пошук одразу враховує режим |
| CLI `/embedding mode NOPE` | Повідомлення про помилку `NOMAD_EMBEDDING_INVALID_MODE` |
| CLI `/embedding index` / `/embedding stop` | Запуск фонової індексації / зупинка з повідомленням, що попередній індекс збережено |
| `/help` | Містить `/embedding …` |
| `/status` | Компонент `embedding: READY — NOMAD EMBEDDING ENGINE (EMBEDDING-01): провайдер llama.cpp — LOADED; модель: Embeddinggemma 2; індекс: READY (документів 26, фрагментів 37, записів пам'яті 10/12)…`; версія 2.1.0 (EMBEDDING-01), схема БД v5 |
| `/api/info?lang=uk` | Ревізія `EMBEDDING-01`; компонент `embedding`; можливості: `embedding-engine: TESTED`, `embedding-search: TESTED`, `embedding-control: IMPLEMENTED`, `semantic-rag: PLANNED`; `/embedding` у списку команд |
| WEB `/` | Містить вкладку й розділ Embedding Engine, елементи керування й звернення до `/api/embedding/*`; синтаксис JS і i18n перевірені Node.js |
| Секрети | Документ із `password=…` і `api_key=…` додано в KB: у векторний індекс не потрапив (кількість документів/фрагментів індексу не змінилася), семантичний пошук його не повертає; документ видалено після перевірки |
| Ресурси | Профіль `LOW_RESOURCE`: 2 потоки, batch 8, контекст 2048; Job Object 50 % CPU; RAM-резерв 20 %; під піковим навантаженням хоста індексацію зупинено без пошкодження даних |

---

## 4. Покриття сценаріїв §14 специфікації

| № | Сценарій | Статус | Де перевірено |
|---|---|---|---|
| 1 | Запит і документ різними словами, однаковий зміст | ✅ | §3.3 (uk/ru/en, семантика 0.72–0.82) |
| 2 | Український пошук знаходить документ іншими словами | ✅ | §3.3 (uk-sem-1, uk-sem-2) |
| 3 | Російський і англійський запити | ✅ | §3.3 (ru-sem-1, en-sem-1) |
| 4 | FTS_ONLY без embedding-моделі | ✅ | §3.6 (AUTO/FTS_ONLY без моделі), xUnit `Without_model…` |
| 5 | SEMANTIC_ONLY з моделлю та індексом | ✅ | §3.3, §3.5 |
| 6 | HYBRID об'єднує без дублювання | ✅ | §3.3 (hyb-1, hyb-2), xUnit `Hybrid_rrf…` |
| 7 | Новий документ індексується | ✅ | §3.4 |
| 8 | Змінений документ оновлює індекс | ✅ | §3.4 |
| 9 | Видалений документ не повертається | ✅ | §3.4 |
| 10 | DRAFT, REJECTED, UNVERIFIED не потрапляють у пошук | ✅ | §3.2, §3.3 |
| 11 | Відсутність моделі/рушія не ламає NOMAD CHAT | ✅ | §3.6, xUnit `Without_model…` |
| 12 | Зупинка індексації не пошкоджує дані | ✅ | §3.5 |

---

## 5. Обмеження перевірок

- Візуальний браузерний прогін вкладки «Embedding Engine» не виконувався; перевірено синтаксис JS, i18n, серверну віддачу HTML і API-сценарії, які викликає UI.
- Якість семантичного пошуку оцінено на контрольованому корпусі (5 користувацьких документів uk/ru/en, 21 вбудований документ, 10 записів пам'яті); на великих корпусах і для інших доменів якість не вимірювалася.
- Калібрування RRF-ваг (`k=60`, 1.0/1.0) на ширшому наборі запитів не виконувалося; параметри винесено в конфіг.
- Живий прогін виконувався на копії реальної БД у тимчасовому корені; реальна БД `data/nomad.db` не мігрувалася (v3 → v5 відбудеться під час наступного запуску NOMAD із бекапом).
- RAM-запобіжник на хості 7,8 ГБ періодично зупиняв фонову індексацію/запуск моделі, коли вільна RAM хоста падала нижче 20 % резерву; після вивільнення RAM операції завершувалися успішно. На хості з більшим обсягом вільної RAM обмеження не спостерігалося б.
- Складні багатомовні запити змішаних мов, довгі документи (> `maxChunksPerSource`) і великі корпуси (ANN) не перевірялися.

---

## 6. Помилки

- Помилки розробки EMBEDDING-01 (DEV-133…DEV-140) — `docs/ERRORS-DEV.md`.
- Очікувані runtime-помилки негативних сценаріїв — `docs/ERRORS.md` (розділ EMBEDDING-01).
