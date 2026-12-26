# NOMAD ВІ 2.1 — MEMORY-01: звіт про виконання

**Ревізія:** `MEMORY-01` (`R03_MEMORY`), етап `MEMORY` · версія `2.1.0`
**Дата:** 2026-12-18 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Старий проєкт:** `D:\NOMAD AI CHAT\NOMAD AI\` — read-only, не змінювався (0 записів).
**Попередні звіти:** CORE-01 — `docs/REPORT-CORE-01.md`, `docs/TEST_RESULTS-CORE-01.md`, `docs/MODIFIED_FILES-CORE-01.md`; MINIMAL-01 — `docs/REPORT-MINIMAL-01.md`; FOUNDATION-01 — `docs/REPORT-FOUNDATION-01.md`.
**Специфікація:** `D:\NOMAD AI CHAT\MEMORY-01 LONG-TERM MEMORY & IDENTITY FOUNDATION.txt`.

---

## 1. Підсумковий статус

| Категорія | Зміст |
|---|---|
| **MEMORY-01** | **IMPLEMENTED** |
| **Перевірки** | **TESTED** — xUnit **29/29**, живий приймальний прогін **50/50 PASS** (2 цикли, більше не виконувалося) |
| **Приймання** | **ACCEPTED** (у межах двох циклів перевірки; некритичні залишки — `BACKLOG.md`) |

| Категорія | Що сюди належить |
|---|---|
| IMPLEMENTED | Схема БД v3 (міграція `memory-longterm`, бекап перед міграцією), `MemoryService` (Repository/Manager/Search/Context/Provenance), `MemoryIdentity`, Memory Context, інтеграція з CHAT (Web/CLI/API), WEB-розділ «Пам'ять», CLI `/memory`, системна ідентичність, захист секретів і відмов, експорт, оновлені INFO/STATUS |
| TESTED | Усі перелічені компоненти покриті xUnit-тестами й живим прогоном `app/nomad.exe serve` (див. `docs/TEST_RESULTS.md`) |
| PASS | 29/29 xUnit; 50/50 живих перевірок; міграція v2→v3 на копії реальної БД і на реальній БД (бекап `nomad-pre-migration-v2-20261218-120352.db`, `integrity_check=ok`) |
| PARTIAL | Автоматичне створення чернеток із діалогу (свідомо не робилося — лише явні `/memory add`/API; див. §6); графічний браузерний smoke WEB-розділу «Пам'ять» не виконувався (перевірено серверну віддачу HTML і JS-синтаксис); системна ідентичність зберігається українською (мова інтерфейсу не впливає) |
| NOT IMPLEMENTED | Векторний пошук/embeddings/RAG, LLM-витяг фактів, автоматичні агенти, хмарна синхронізація (поза обсягом MEMORY-01) |
| NOT CONFIGURED | LLM-провайдер, перекладач (як і в CORE-01; чат працює без них) |
| BLOCKED | Немає |

---

## 2. IMPLEMENTED — що реалізовано

### M1. Збереження (SQLite, схема v3)
- Та сама БД `data/nomad.db`; друга БД пам'яті не створювалася. Міграція v3 `memory-longterm` виконується транзакційно з обов'язковим бекапом `data/backups/nomad-pre-migration-v2-<stamp>.db` перед зміною схеми.
- Розширено наявну таблицю `memory_drafts` (дані й чернетки MINIMAL-01 збережено): додано `title`, `reliability` (`CONFIRMED`/`INFERRED`/`UNVERIFIED`), `source_ref`, `project_ref`, `identity_key`; наявні `APPROVED`-записи отримують `CONFIRMED`; порожні `title` заповнюються з тексту; унікальний індекс `ux_memory_identity` для ідентичності; індекси за категорією/статусом і достовірністю.
- `memory_fts` — FTS5 (`unicode61 remove_diacritics 2`) для швидкого пошуку за назвою/текстом/категорією; синхронізується в тій самій транзакції, що й запис.
- `memory_refusals` — лише SHA-256 нормалізованого тексту відмови (сам текст не зберігається).
- `PRAGMA user_version = 3`; WAL/SHM не видаляються; абсолютних шляхів у коді немає.

### M2. Записи пам'яті, достовірність і життєвий цикл (`MemoryService`)
- Компоненти специфікації реалізовано в одному сервісі `Nomad.Chat.MemoryService` (Repository/Manager/Search/Context/Provenance/Export) і `MemoryIdentity` (системна ідентичність).
- Категорії: `USER`, `PREFERENCE`, `PROJECT`, `EVENT`, `SYSTEM` (SYSTEM зарезервовано для ідентичності; користувацький запис не можна перевести в SYSTEM після затвердження).
- Поля запису: `id`, `category`, `title`, `content`, `source`, `source_ref`, `project_ref`, `reliability`, `confidence`, `status`, `conversation_id`, `message_id`, `created_at`, `updated_at`, `decided_at`, `confirmed_at`, `protected` (похідне від `identity_key`).
- Достовірність: `CONFIRMED` / `INFERRED` / `UNVERIFIED`. **`INFERRED` ніколи не перетворюється на `CONFIRMED` автоматично** (ні при створенні, ні при затвердженні); `CONFIRMED` можливий лише для `APPROVED`; явне затвердження переводить `UNVERIFIED` → `CONFIRMED`, `INFERRED` залишає `INFERRED`. Повернення в `DRAFT` знімає `CONFIRMED`.
- Життєвий цикл: створення (`DRAFT`/`UNVERIFIED` за замовчуванням), перегляд, редагування (`PATCH`), затвердження (`APPROVED`), відхилення (`REJECTED`), видалення, пошук, фільтри (статус, категорія, достовірність), експорт. Автоматичного затвердження немає: створення чернетки не робить її пам'яттю.
- Захист: записи `protected` (системна ідентичність) не редагуються, не змінюють статус і не видаляються → `409 NOMAD_MEMORY_PROTECTED`.

### M3. Пошук, походження, Memory Context
- Пошук: FTS5 `AND → OR → LIKE` (як у базі знань), ранжування з покриттям термінів, бонусами за назву/фразу/достовірність/статус, порогом релевантності; повертає `score`, `source`, `source_ref`, `project_ref`, `reliability`.
- **Memory Context** (`IMemoryContextProvider.BuildContext(query, maxTokens, categories)`): лише `APPROVED` і не-`protected` записи; `CONFIRMED` мають пріоритет; `DRAFT`/`REJECTED` не потрапляють ніколи; обмежений бюджет умовних токенів `(chars+3)/4+4` (типово 600, максимум 2000; для чату 300), часткова обрізка першого запису за потреби; повертає `items` з `reliability`/`source`/`sourceRef`/`score`/`estimatedTokens`, `truncated`, `unitNote`. Контекст не «заливає» всі спогади в кожну розмову.
- Інтеграція з CHAT: запит, який не знайдено в базі знань, шукається в пам'яті (`intent=memory_context`); у `meta.memoryUsed` — використані записи з достовірністю; якщо серед них є не-`CONFIRMED` — `meta.warning=unconfirmed_memory` і в тексті відповіді явна позначка «не підтверджено (INFERRED/UNVERIFIED)». Запит «Що ти пам'ятаєш про мене?» (`memory_recall`) показує затверджену пам'ять (CONFIRMED першими) з категорією, достовірністю й джерелом.
- Відмова «не запам'ятовуй …» (`memory_refusal`): фіксується лише хеш тексту; спроба зберегти цей текст → `NOMAD_MEMORY_REFUSED`; чернетка не створюється.
- Секрети: `SecretRedactor` перевіряє текст і назву перед створенням/оновленням; збіг → `400 NOMAD_MEMORY_SECRET_REJECTED`, запис не зберігається.

### M4. Системна ідентичність NOMAD
- 8 захищених записів `SYSTEM`/`APPROVED`/`CONFIRMED`, `source=system_identity`, `identity_key`: ім'я/версія/ідентифікатор, призначення, принципи, компоненти, фактично реалізовані можливості, обмеження, заплановані можливості, історія рішень (FOUNDATION-01 → MINIMAL-01 → CORE-01 → MEMORY-01).
- Значення беруться з `NomadInfo` (версія, ревізія, етап), тому ідентичність не «вигадує» можливостей: LLM/переклад — `NOT CONFIGURED`, заплановане — явно «НЕ реалізовано», є пряма заява «не свідома істота».
- Засівається ідемпотентно під час старту (`SeedIdentity`): повторний запуск не створює дублікатів, оновлює текст за потреби.
- Відокремлена від пам'яті користувача: не повертається у звичайному списку/пошуку/контексті/експорті (лише `includeSystem=true`, `/api/memory/identity`, `/memory identity`); редагування/видалення/відхилення заблоковані.

### M5. Інтерфейси: API, WEB, CLI
- **API** (`NomadApiHost`): `GET /api/memory` (`status`, `category`, `reliability`, `q`, `includeSystem`), `GET /api/memory/search` (`q`, `limit`, фільтри), `GET /api/memory/identity`, `GET /api/memory/export` (JSON-вкладення, без ідентичності), `GET /api/memory/{id}`, `POST /api/memory` (`title`, `reliability`, `sourceRef`, `projectRef`, `approve`), `PATCH /api/memory/{id}`, `POST /api/memory/{id}/approve|reject`, `DELETE /api/memory/{id}`. Уся авторизація CORE-01 збережена: `/api/memory*` без токена/сесії → 401; `/health` відкритий; CSRF для cookie-запитів.
- **CLI**: `/memory`, `/memory list [статус]`, `/memory search <запит>`, `/memory show <id>`, `/memory add <категорія> <текст>`, `/memory edit <id> <текст>`, `/memory approve <id>`, `/memory reject <id>`, `/memory delete <id>`, `/memory identity`, `/memory export`; ті самі команди працюють у WEB-чаті; довідка `/help` і `nomad --help` оновлені.
- **WEB** (`web/index.html`, єдиний файл, без CDN і `innerHTML`): розділ «Пам'ять» — створення запису (категорія/назва/текст), пошук, фільтри статусу/категорії/достовірності, картки з бейджами статусу/достовірності/категорії, походженням (джерело, `source_ref`, проєкт, дата підтвердження, score), вбудоване редагування, кнопки «Затвердити/Відхилити/Редагувати/Видалити», окремий блок «Системна ідентичність NOMAD» (лише перегляд), кнопка «Експорт JSON»; локалізація uk/ru/en; адаптивність збережена.

### M6. INFO / STATUS / ревізія
- `InfoCatalog`: `memory-drafts` (TESTED, оновлений опис), `memory-records` (TESTED), `memory-context` (TESTED), `memory-identity` (TESTED); `memory-longterm` (PLANNED) прибрано. Разом **27** можливостей.
- `/status`: компонент `memory` = `READY`; деталь показує реальні лічильники (записи, DRAFT/APPROVED/REJECTED, CONFIRMED/INFERRED/UNVERIFIED, захищені записи ідентичності, відмови) і фіксує, що DRAFT/REJECTED не потрапляють у контекст, а автозатвердження вимкнено.
- `NomadInfo`: `Revision="MEMORY-01"`, `RevisionCode="R03_MEMORY"`, `Stage="MEMORY"`; `Directory.Build.props` → `NomadRevision=MEMORY-01`; `/health` і `/api/info` повертають `MEMORY-01`/`MEMORY`. `VERSION.txt` свідомо `2.1.0`.

---

## 3. Рішення та компроміси

1. **Розширення наявної таблиці, а не нова** — `memory_drafts` уже містила чернетки MINIMAL-01; `ALTER TABLE` + індекси зберегли дані й вимогу «не видаляти чернетки пам'яті». `memory_fts` і `memory_refusals` — додані таблиці тієї ж БД.
2. **Явне затвердження ≠ автоматична конвертація** — `UNVERIFIED → CONFIRMED` лише за явної дії користувача (`approve`/`approve=true`); `INFERRED` не стає `CONFIRMED` ніколи автоматично. `CONFIRMED` для `DRAFT` заборонено (`400`).
3. **Ідентичність — окремий захищений шар** — `protected` запис не можна змінити/видалити навіть через API; у контекст/список/експорт за замовчуванням не входить.
4. **Пам'ять не активується приховано** — чернетки створюються лише явно (`/memory add`, WEB, API); автоматичного витягу фактів із діалогу немає (свідомо, щоб не було непідтвердженої пам'яті).
5. **Відмови — через хеш** — у БД потрапляє лише SHA-256 нормалізованого тексту, не сам текст.
6. **Пошук без нової інфраструктури** — FTS5 + LIKE-каскад; векторної БД/embeddings немає (поза обсягом).
7. **Сумісність API** — `MemoryListResponse` зберігає поле `drafts` (додано `count`), щоб не ламати наявні клієнти/тести.

---

## 4. Перевірки (коротко; деталі — `docs/TEST_RESULTS.md`)

- Збірка `dotnet build Nomad.slnx -c Release` (портативний .NET SDK 10.0.405) → 0 попереджень, 0 помилок.
- `dotnet test tests/Nomad.Tests -c Release --no-build` → **29/29** (додано тест `Memory_LongTerm_Lifecycle_Context_Search_Identity_And_Protection`; оновлено очікування схеми v3/ревізії MEMORY-01).
- Portable publish → `app/` (348 файлів, 113 491 841 байт).
- Цикл 1 живого прогону: 45/50; 4 розбіжності — помилки очікувань скрипта, 1 — реальна неузгодженість (файл експорту CLI був у PascalCase, тоді як API — camelCase; виправлено `ExportToFile`).
- Цикл 2: **50/50 PASS** — 20 приймальних сценаріїв MEMORY-01, включно з міграцією, Memory Context, INFERRED, відхиленням, секретами/відмовами, експортом, CLI, прибиранням і рестартом.
- Міграція v2→v3 перевірена на копії реальної БД (бекап створено, `integrity_check=ok`) і на реальній БД проєкту (бекап `data/backups/nomad-pre-migration-v2-20261218-120352.db`, схема v3, `integrity_check=ok`, 8 записів ідентичності, 0 користувацьких записів).
- Після перевірок тестові записи видалено, тимчасовий корінь перевірки видалено, порт звільнено.

---

## 5. Змінені файли

Повний перелік — `docs/MODIFIED_FILES.md`. Коротко: 2 нові файли коду (`src/Nomad.Chat/MemoryService.cs`, `src/Nomad.Chat/MemoryIdentity.cs`), змінено 16 файлів коду/білда/WEB (`src/Nomad.Core/{NomadInfo,Storage/NomadDatabase,Errors/NomadError}.cs`, `src/Nomad.Chat/{ChatContracts,ChatStore,ChatService,ChatTexts,InfoCatalog,ChatModule}.cs`, `src/Nomad.Api/{Contracts,NomadApplication,NomadApiHost,SystemStatusService}.cs`, `src/Nomad.Cli/CliRenderer.cs`, `web/index.html`, `Directory.Build.props`), 3 тестові файли, 7 документів/backlog і 3 архівні копії документів CORE-01 (`docs/REPORT-CORE-01.md`, `docs/TEST_RESULTS-CORE-01.md`, `docs/MODIFIED_FILES-CORE-01.md`). `VERSION.txt`, лаунчери, `tools/*`, `config/nomad.json`, `nomad.root`, `Nomad.slnx` не змінювалися.

---

## 6. Що свідомо не зроблено / обмеження

- Автоматичне створення чернеток із діалогу (автовитяг фактів) — не реалізовано: пам'ять поповнюється лише явними діями користувача. Це відповідає вимогам «без прихованої пам'яті» і «автостворення ≠ автозатвердження»; за потреби — окрема ревізія.
- Векторний пошук, embeddings, RAG, LLM-інтеграція — поза обсягом MEMORY-01 (інтерфейс `IMemoryContextProvider` готовий для майбутнього AI-шару).
- Системна ідентичність зберігається українською; локалізація її тексту не робилася.
- Графічний браузерний прогін нового розділу «Пам'ять» не виконувався (перевірено: сторінка віддається, містить усі елементи, JS синтаксично валідний, `innerHTML` відсутній, зовнішніх URL немає; функціональність перевірена через API, який викликає той самий UI).
- Експорт містить усі користувацькі записи (включно з `REJECTED`, зі статусом і достовірністю), без системної ідентичності.

---

## 7. Висновок

MEMORY-01 реалізовано й перевірено в межах двох циклів: довготривала пам'ять із достовірністю й життєвим циклом, Memory Context із пріоритетом `CONFIRMED`, пошук і фільтри, походження, захищена системна ідентичність, WEB/CLI/API, безпека (секрети, відмови, захист ідентичності), експорт, оновлені INFO/STATUS. Критичних блокерів немає; некритичні залишки — у `BACKLOG.md`.


---

## 8. Виправлення MEMORY-01 FINAL SMALL FIX (2026-12-18 12:30)

**Неузгодженість:** категорія `SYSTEM` була доступна у формі створення звичайних записів і дозволена в `MemoryService.Create()`; `Update()` дозволяв перевести звичайний запис у `SYSTEM`, доки він не `APPROVED`.

**Виправлено (точково, без переписування `MemoryService` і без зміни `SeedIdentity()`):**
- `MemoryCategories.UserAssignable` (USER/PROJECT/PREFERENCE/EVENT) — для створення/редагування звичайних записів; `All` з `SYSTEM` лишився для фільтрів/відображення.
- `MemoryService.Create()` і `Update()`: `SYSTEM` (і будь-яка не-`UserAssignable` категорія) → `400 NOMAD_MEMORY_INVALID_CATEGORY`; повідомлення перелічує лише USER/PROJECT/PREFERENCE/EVENT. Захищені записи ідентичності, як і раніше, → `409 NOMAD_MEMORY_PROTECTED`.
- CLI: `/memory add SYSTEM …` → локалізована відмова `NOMAD_MEMORY_INVALID_CATEGORY`; довідка `/memory` (uk/ru/en) — `add <USER|PROJECT|PREFERENCE|EVENT>`.
- WEB: `SYSTEM` прибрано з `#memCategory` (створення), `memoryEditForm` (редагування) і `#memCatFilter` (фільтр); блок «Системна ідентичність NOMAD» і перегляд 8 захищених записів збережено.
- Наявні записи ідентичності й механізм `SeedIdentity()` не змінювалися.

**Перевірка:** `dotnet build` → 0/0; `dotnet test --filter "FullyQualifiedName~Memory"` → **2/2**; `app/` перепубліковано; JS `node --check` — ок; живий прогін `app/nomad.exe serve --root <temp>` → **16/16 PASS** (відмова API `POST`/`PATCH` з `SYSTEM`, звичайний сценарій USER → редагування → approve → delete, CLI `/memory add SYSTEM` і `/memory add USER`, 8 записів ідентичності, WEB-форми без `SYSTEM`). Реальна БД: v3, `integrity_check=ok`, 8 записів ідентичності, 0 користувацьких.

**Статус:** MEMORY-01 завершено (IMPLEMENTED / TESTED / ACCEPTED); обсяг не розширювався, нових пунктів BACKLOG немає. Деталі — `docs/NOMAD_DEV_LOG.md` (запис 12:30), `docs/TEST_RESULTS.md` (§ «FINAL SMALL FIX»), `docs/MODIFIED_FILES.md`.
