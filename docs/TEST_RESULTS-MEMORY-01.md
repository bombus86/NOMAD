# NOMAD ВІ 2.1 — MEMORY-01: результати перевірок

**Дата:** 2026-12-18 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Ревізія:** `MEMORY-01` (`R03_MEMORY`), етап `MEMORY`, версія `2.1.0`
**Середовище:** Windows 10 (10.0.26300) x64, 7,68 ГБ RAM, портативний .NET SDK 10.0.405 (runtime 10.0.16) зі старого проєкту (read-only, не змінювався); Python 3.13 (stdlib) для тимчасового перевірочного скрипта; Node.js для перевірки синтаксису JS у `web/index.html`.
**Правило:** максимум два цикли перевірки; некритичні залишки — в `BACKLOG.md`.
**Попередні результати:** CORE-01 — `docs/TEST_RESULTS-CORE-01.md`; MINIMAL-01 — `docs/TEST_RESULTS-MINIMAL-01.md`; FOUNDATION-01 — `docs/TEST_RESULTS-FOUNDATION-01.md`.

---

## Цикл 1 — збірка, xUnit, перший живий прогін

### 1. Збірка, тести, portable

| Крок | Команда | Результат |
|---|---|---|
| Build | `dotnet build Nomad.slnx -c Release` | ✅ 0 попереджень, 0 помилок |
| Tests | `dotnet test tests/Nomad.Tests -c Release --no-build` | ✅ **29/29** (28 наявних + новий `Memory_LongTerm_Lifecycle_Context_Search_Identity_And_Protection`) |
| Publish | `dotnet publish src/Nomad.Cli/Nomad.Cli.csproj -c Release -r win-x64 --self-contained true -o app` | ✅ `app/` оновлено (348 файлів, 113 491 841 байт) |

Оновлені очікування наявних тестів: схема БД `2 → 3` (`DatabaseTests`, `ApiIntegrationTests`), ревізія `CORE-01 → MEMORY-01`, етап `CORE → MEMORY`, компонент `memory` `READY (DRAFTS) → READY`, додано перевірку таблиць `memory_fts` і `memory_refusals`. Новий тест покриває: засівання й захист ідентичності, створення чернетки з походженням, відсутність чернетки в Memory Context, FTS-пошук і фільтри, редагування, заборону `CONFIRMED` для чернетки, явне затвердження, використання в контексті, `INFERRED` без конвертації, позначку `unconfirmed_memory` у чаті, відхилення, захист секретів і відмов, експорт, видалення, CLI-команди `/memory add|search`.

### 2. Живий прогін `app/nomad.exe serve` (ізольований корінь, `--root`, порт 8471)

Скрипт `smoke_memory01.py` (Python stdlib, 50 перевірок; тимчасовий, після перевірок видалений разом із тимчасовим коренем) працював із копією реальної БД у тимчасовому корені (конфіг з портом 8471, власний токен із `config/nomad.local.json`, `NOMAD_NO_BROWSER=1`).

**Результат першого прогону: 45/50.**

| Тип | Кількість | Суть | Дія |
|---|---|---|---|
| Реальна неузгодженість продукту | 1 | Файл експорту CLI (`data/exports/memory-export-*.json`) серіалізувався в PascalCase (`Records`, `Category`), тоді як `GET /api/memory/export` — у camelCase | Виправлено `MemoryService.ExportToFile` (`PropertyNamingPolicy = CamelCase`); DEV-119 |
| Помилки очікувань скрипта (не продукту) | 4 | Перевірка 03 викликала `/api/memory/identity` без `token=False` (запит ішов із токеном і коректно повертав 200); перевірка 07 шукала підрядок «свідом» і ловила чесне «не заявляє про свідомість»; перевірка 14 вважала помилкою цитування запиту користувача в чесній відповіді «не знаю»; перевірка 38 очікувала українське «джерело», а відповідь була англійською (`Source`) через `responseLanguage=auto` | Скрипт виправлено; DEV-120 |

Після виправлення продукту: `dotnet build` → 0/0, `dotnet test` → **29/29**, `app/` перепубліковано (`Nomad.Chat.dll` ідентичний свіжій збірці).

### 3. Міграція БД (побічно, під час першого запуску)

Перший запуск `app/nomad.exe serve` без `--root` (через `Start-Process` з робочим каталогом у тимчасовому корені) визначив корінь за маркером `nomad.root` у дереві каталогу виконуваного файлу (`D:\NOMAD AI CHAT\NOMAD\app\` → корінь проєкту), а не за тимчасовим CWD. Наслідок: міграція v2→v3 виконалася на реальній БД проєкту `data/nomad.db`:

- створено бекап `data/backups/nomad-pre-migration-v2-20261218-120352.db` (413 696 байт, `user_version=2`, `integrity_check=ok`, 0 чернеток);
- `data/nomad.db`: `user_version=3`, `integrity_check=ok`, 8 записів ідентичності, 0 користувацьких записів, 0 розмов/повідомлень (як і до міграції), 21 SYSTEM-документ KB збережено;
- втрат даних немає; подальші перевірки виконувалися лише з явним `--root <тимчасовий корінь>` (DEV-121).

---

## Цикл 2 — фінальний приймальний прогін

### 1. Збірка й тести

| Перевірка | Результат |
|---|---|
| `dotnet build Nomad.slnx -c Release` | ✅ 0 попереджень, 0 помилок |
| `dotnet test tests/Nomad.Tests -c Release --no-build` | ✅ **29/29** (0 не пройдено, 0 пропущено) |
| Portable publish | ✅ `app/` (348 файлів, 113 491 841 байт) |

Покриття класів: `RootDiscoveryTests` (4), `ConfigTests` (7), `DatabaseTests` (4), `SecurityTests` (4), `ApiIntegrationTests` (1), `MinimalChatTests` (9 — доданий тест MEMORY-01).

### 2. Живий приймальний прогін — **50/50 PASS**

Запуск: `app/nomad.exe serve --root <тимчасовий корінь>` (копія реальної БД v3, порт 8471, лише loopback). Токен читався з `config/nomad.local.json` і не друкувався.

| № | Група | Ключові перевірки (усі PASS) |
|---|---|---|
| 01–05 | Health, авторизація, статус | `/health` відкритий (`2.1.0`, `MEMORY-01`); `/api/memory` і `/api/memory/identity` без токена → 401 `NOMAD_API_UNAUTHORIZED`; `/status` — `schemaVersion=3`, `stage=MEMORY`, `memory=READY`, `chat=READY`, `llm=NOT CONFIGURED` |
| 06–12 | Системна ідентичність | 8 записів `SYSTEM/APPROVED/CONFIRMED/protected`, `source=system_identity`, текст згадує NOMAD, 2.1.0 і чесно заявляє «не заявляє про свідомість»; `PATCH`/`DELETE`/`reject` → `409 NOMAD_MEMORY_PROTECTED`; звичайний список ідентичність не містить, `includeSystem=true` — містить |
| 13–19 | Чернетка, контекст, пошук, фільтри | Створення → `DRAFT/UNVERIFIED` з `title/sourceRef/projectRef`; чат за темою чернетки → `unknown` без `memoryUsed`; «Що ти пам'ятаєш про мене?» не показує чернетку; FTS-пошук знаходить із `score>0`; фільтри статус/категорія/достовірність; невідповідний фільтр → 0; `GET /api/memory?q=` шукає |
| 20–24 | Редагування й затвердження | `PATCH` змінює текст, статус лишається `DRAFT`; `CONFIRMED` для чернетки → 400; `CONFIRMED` при створенні без `approve` → 400; невалідна категорія → `NOMAD_MEMORY_INVALID_CATEGORY`; `approve` → `APPROVED/CONFIRMED` + `confirmedAt`/`decidedAt` |
| 25–28 | Використання в чаті, INFERRED | Запит за темою затвердженого запису → `intent=memory_context`, `memoryUsed` містить запис `CONFIRMED`, без `warning`; recall показує запис; `INFERRED` з `approve=true` лишається `INFERRED`; чат про нього → `warning=unconfirmed_memory`, у тексті «не підтверджено (INFERRED)» |
| 29–30 | Відхилення | `reject` → `REJECTED`; чат про відхилений запис → `unknown`, `memoryUsed` порожній |
| 31–34 | Секрети й відмови | «password=…» → `400 NOMAD_MEMORY_SECRET_REJECTED`; «не запам'ятовуй номер картки 4111 2222» → `memory_refusal` + `memory_refusal_recorded`; збереження цього тексту → `400 NOMAD_MEMORY_REFUSED`; чернетка не створена |
| 35 | Експорт API | `GET /api/memory/export` → `Content-Disposition: attachment`, `count=2` (лише користувацькі записи, без `protected`/`SYSTEM`) |
| 36–48 | CLI `/memory` через чат | `add` → `memory_add` (`DRAFT`); `list DRAFT` містить id; `show` — категорія/статус/достовірність/джерело; `edit`; `search`; `approve` → `APPROVED/CONFIRMED`; `identity` → `SYSTEM`/NOMAD; `export` → файл у `data/exports/` (camelCase, без ідентичності, містить користувацькі записи); `reject` → `REJECTED`; `delete` → 404 `NOMAD_MEMORY_NOT_FOUND` після видалення |
| 49–50 | Прибирання | Усі тестові записи видалено, `/api/memory` → 0, експорт → `count=0` |

### 3. Рестарт, цілісність, прибирання

- Сервер зупинено, порт 8471 звільнено; повторний запуск із тим самим `--root` → `/health` 200, `/status` `schemaVersion=3`, `stage=MEMORY`, `revision=MEMORY-01`; ідентичність — **8** записів (повторний `SeedIdentity` не створює дублікатів), користувацьких записів 0.
- `PRAGMA integrity_check = ok`; `memory_fts` = 8 рядків (ідентичність), `memory_refusals` = 1 хеш; тимчасовий корінь перевірки видалено.
- Реальна БД після міграції: `user_version=3`, `integrity_check=ok`, 8 записів ідентичності, 0 користувацьких записів, 0 розмов/повідомлень; бекап v2 збережено.
- WEB: `GET /` → 200, 72 822 символи; сторінка містить `memExportBtn`, `memCatFilter`, `memRelFilter`, `memSearchBtn`, `memIdentity`, `memoryIdentityNote`, `renderMemoryIdentity`, `loadMemoryIdentity`; `innerHTML` відсутній (0 входжень), зовнішніх URL немає; вбудований `<script>` (50 601 символ) пройшов `node --check` без помилок.
- Старий проєкт `D:\NOMAD AI CHAT\NOMAD AI\` не змінювався (використовувався лише його портативний .NET SDK для збірки).

---

## Помилки

- Помилки розробки MEMORY-01 (DEV-117…DEV-122) — `docs/ERRORS-DEV.md`.
- Очікувані runtime-помилки негативних сценаріїв — `docs/ERRORS.md` (розділ MEMORY-01).


---

## MEMORY-01 FINAL SMALL FIX (2026-12-18 12:25–12:30) — точкова перевірка

| Перевірка | Результат |
|---|---|
| `dotnet build Nomad.slnx -c Release` | ✅ 0 попереджень, 0 помилок |
| `dotnet test tests/Nomad.Tests -c Release --no-build --filter "FullyQualifiedName~Memory"` | ✅ **2/2** (`Memory_Drafts_Lifecycle_NoAutoApproval`, `Memory_LongTerm_Lifecycle_Context_Search_Identity_And_Protection` — додано перевірки відмови `SYSTEM`) |
| Portable publish → `app/` | ✅ `Nomad.Chat.dll` ідентичний свіжій збірці |
| JS `web/index.html` (`node --check`) | ✅ без помилок |
| Живий прогін `app/nomad.exe serve --root <temp>`, порт 8472, копія реальної БД | ✅ **16/16 PASS** |

Живі перевірки (усі PASS): 01 `POST /api/memory` з `SYSTEM` → 400 `NOMAD_MEMORY_INVALID_CATEGORY`; 02 створення `USER` → `DRAFT/UNVERIFIED`; 03 `PATCH` на `SYSTEM` → 400; 04 запис лишився `USER/DRAFT`; 05 редагування (текст + `PROJECT`) → 200; 06 `approve` → `APPROVED/CONFIRMED`; 07 CLI `/memory add SYSTEM …` → `isError=true`, `errorCode=NOMAD_MEMORY_INVALID_CATEGORY`; 08 CLI `/memory add USER …` → `memory_add`, `DRAFT`; 09 CLI `/memory edit` зберігає `USER`; 10 `/api/memory/identity` → 8 захищених `SYSTEM`-записів; 11 серед `DRAFT` лише запис із CLI (жодного `SYSTEM`); 12 прибирання → 0 користувацьких записів; 13 форма створення WEB без `SYSTEM` (USER/PROJECT/PREFERENCE/EVENT); 14 фільтр без `SYSTEM`; 15 форма редагування без `SYSTEM`; 16 блок ідентичності присутній, `innerHTML` відсутній.

Після перевірки: тимчасовий корінь видалено, порт 8472 звільнено; реальна БД — v3, `integrity_check=ok`, 8 записів ідентичності, 0 користувацьких записів.
