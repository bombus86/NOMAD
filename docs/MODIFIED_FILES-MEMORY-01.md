# NOMAD ВІ 2.1 — MEMORY-01: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-18 (UTC+02:00)
**Ревізія:** `MEMORY-01` (`R03_MEMORY`)
**Облік:** зміни відносно стану після CORE-01 (документи CORE-01 — `docs/REPORT-CORE-01.md`, `docs/TEST_RESULTS-CORE-01.md`, `docs/MODIFIED_FILES-CORE-01.md`).
**Попередні переліки:** `docs/MODIFIED_FILES-CORE-01.md` (CORE-01), `docs/MODIFIED_FILES-MINIMAL-01.md` (MINIMAL-01), `docs/FILES_CHANGED.txt` (FOUNDATION-01).

---

## Створені файли

### Код
| Файл | Призначення |
|---|---|
| `src/Nomad.Chat/MemoryService.cs` | Довготривала пам'ять: `IMemoryContextProvider`; засівання й захист системної ідентичності; створення/оновлення/затвердження/відхилення/видалення записів; перевірка секретів (`SecretRedactor`) і відмов (`memory_refusals`, SHA-256); FTS5-пошук із ранжуванням і LIKE-каскадом; Memory Context із бюджетом умовних токенів; експорт (API і файл `data/exports/`); статистика |
| `src/Nomad.Chat/MemoryIdentity.cs` | Системна ідентичність NOMAD: 8 захищених записів (`identity.name/purpose/principles/architecture/capabilities/limitations/planned/history`) на основі `NomadInfo`; чесний опис можливостей і обмежень |

### Документація (архівні копії CORE-01)
| Файл | Призначення |
|---|---|
| `docs/REPORT-CORE-01.md` | Копія звіту CORE-01 перед записом звіту MEMORY-01 |
| `docs/TEST_RESULTS-CORE-01.md` | Копія результатів CORE-01 |
| `docs/MODIFIED_FILES-CORE-01.md` | Копія переліку файлів CORE-01 |

---

## Змінені файли

### Код, конфігурація збірки, WEB
| Файл | Що змінено |
|---|---|
| `Directory.Build.props` | `<NomadRevision>MEMORY-01</NomadRevision>` |
| `src/Nomad.Core/NomadInfo.cs` | `Revision="MEMORY-01"`, `RevisionCode="R03_MEMORY"`, `Stage="MEMORY"` |
| `src/Nomad.Core/Storage/NomadDatabase.cs` | Міграція v3 `memory-longterm`: `ALTER TABLE memory_drafts` (`title`, `reliability` з CHECK, `source_ref`, `project_ref`, `identity_key`), заповнення `title`/`reliability` для наявних записів, індекси `ux_memory_identity`, `ix_memory_category`, `ix_memory_reliability`, таблиця FTS5 `memory_fts`, таблиця `memory_refusals` |
| `src/Nomad.Core/Errors/NomadError.cs` | Коди `NOMAD_MEMORY_PROTECTED`, `NOMAD_MEMORY_SECRET_REJECTED`, `NOMAD_MEMORY_REFUSED` |
| `src/Nomad.Chat/ChatContracts.cs` | `MemoryReliabilities`; розширений `MemoryDraft` (`Title`, `SourceRef`, `Reliability`, `ConfirmedAt`, `ProjectRef`, `Protected`, `Score`); `MemoryRef`, `ChatMessageMeta.MemoryUsed`; `MemorySearchResponse`, `MemoryContextItem`, `MemoryContextResult`, `IMemoryContextProvider`, `MemoryExport`, `MemoryStats`; етап `MEMORY` у типових значеннях |
| `src/Nomad.Chat/ChatStore.cs` | Прибрано застарілі методи чернеток пам'яті (перенесено в `MemoryService`); лишилося відображення записів і спільні хелпери |
| `src/Nomad.Chat/ChatService.cs` | Залежність від `MemoryService`; наміри `memory_refusal`, `memory_recall`, `memory_context`; використання пам'яті перед чесним «не знаю»; `MemoryCommand` з підкомандами `list/search/show/add/edit/approve/reject/delete/identity/export` і локалізованими помилками; публічні методи пам'яті для API/WEB; відновлені й збережені методи бази знань |
| `src/Nomad.Chat/ChatTexts.cs` | Локалізовані тексти пам'яті (uk/ru/en): список, показ із походженням, пошук, додавання/оновлення, захист, секрети, відмови, recall, ідентичність, Memory Context із маркуванням достовірності, експорт; оновлені рядки довідки `/memory` |
| `src/Nomad.Chat/InfoCatalog.cs` | `memory-drafts` (оновлено), `memory-records`, `memory-context`, `memory-identity` (усі `TESTED`); прибрано `memory-longterm` (`PLANNED`); разом 27 можливостей; згадка довготривалої пам'яті в описі WEB CHAT |
| `src/Nomad.Chat/ChatModule.cs` | Опис компонента `chat` для MEMORY-01 (довготривала пам'ять, Memory Context, системна ідентичність; LLM/переклад `NOT CONFIGURED`) |
| `src/Nomad.Api/Contracts.cs` | `MemoryListResponse.Count`; `CreateMemoryRequest` (`Title`, `Reliability`, `SourceRef`, `ProjectRef`, `Approve`); `UpdateMemoryRequest`; етап `MEMORY` |
| `src/Nomad.Api/NomadApplication.cs` | Створення `MemoryService`, `SeedIdentity()`, передача в `ChatService`, властивість `Memory` |
| `src/Nomad.Api/NomadApiHost.cs` | Маршрути пам'яті MEMORY-01: `GET /api/memory` (фільтри, `q`, `includeSystem`), `/api/memory/search`, `/api/memory/identity`, `/api/memory/export`, `GET/PATCH/DELETE /api/memory/{id}`, `POST /api/memory`, `POST /api/memory/{id}/approve|reject`; `MapStatusCode`: `MemoryProtected → 409`, `MemorySecretRejected`/`MemoryRefused → 400` |
| `src/Nomad.Api/SystemStatusService.cs` | Деталь компонента `memory` з реальних лічильників (`Stats()`), статус `READY` (замість `READY (DRAFTS)`) |
| `src/Nomad.Cli/CliRenderer.cs` | Довідка CLI: повний перелік підкоманд `/memory` |
| `web/index.html` | Розділ «Пам'ять»: створення (категорія/назва/текст), пошук, фільтри статусу/категорії/достовірності, картки з бейджами й походженням, вбудоване редагування, затвердження/відхилення/видалення, блок системної ідентичності (лише перегляд), експорт JSON; i18n uk/ru/en; без `innerHTML` і зовнішніх ресурсів |
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | Очікування MEMORY-01: ревізія, етап `MEMORY`, схема 3, компонент `memory=READY` |
| `tests/Nomad.Tests/DatabaseTests.cs` | Очікування схеми 3; перевірка таблиць `memory_fts`, `memory_refusals` |
| `tests/Nomad.Tests/MinimalChatTests.cs` | Оновлені очікування ревізії/`/info`; новий тест `Memory_LongTerm_Lifecycle_Context_Search_Identity_And_Protection` |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/REPORT.md` | Звіт MEMORY-01 (IMPLEMENTED/TESTED/PASS/PARTIAL/NOT IMPLEMENTED/NOT CONFIGURED/BLOCKED) |
| `docs/TEST_RESULTS.md` | Результати двох циклів MEMORY-01 (29/29 тестів, 50/50 живих перевірок, міграція, рестарт, прибирання) |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/NOMAD_DEV_LOG.md` | Додано запис MEMORY-01 (рішення, походження, перевірки) |
| `docs/ERRORS-DEV.md` | Додано DEV-117…DEV-122 |
| `docs/ERRORS.md` | Додано розділ MEMORY-01: очікувані runtime-помилки негативних сценаріїв |
| `BACKLOG.md` | Оновлено шапку на MEMORY-01, додано «Прогрес у MEMORY-01», нові пункти BL-29…BL-31 |

---

## Видалені файли

| Шлях | Причина |
|---|---|
| `C:\Users\bombu\AppData\Local\Temp\nomad_mem01_verify\` (тимчасовий корінь перевірки: копія БД, конфіг, `smoke_memory01.py`, логи, експорти) | Тимчасові перевірочні артефакти MEMORY-01; створені й видалені в межах роботи, у дереві проєкту відсутні |

Файли вихідного коду, тестів, БД/WAL/SHM або старого проєкту не видалялися.

---

## Не змінювалися

`VERSION.txt` (залишено `2.1.0`: версія продукту не змінювалася, ревізія `MEMORY-01` — у `Directory.Build.props`/`NomadInfo.cs`; тести перевіряють `2.1.0`), `Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`, `tools/*`, `nomad.root`, `Nomad.slnx`, `.gitignore`, `config/nomad.json`, `config/nomad.local.json`, `docs/specs/*`, архівні документи TRANSITION/FOUNDATION/MINIMAL-01/CORE-01 (`docs/CURRENT_STATE.md`, `REUSE_MAP.md`, `REPLACEMENT_LIST.md`, `MIGRATION_PLAN.md`, `BACKUP_MANIFEST.md`, `docs/FILES_CHANGED.txt`, `docs/REPORT-FOUNDATION-01.md`, `docs/TEST_RESULTS-FOUNDATION-01.md`, `docs/REPORT-MINIMAL-01.md`, `docs/TEST_RESULTS-MINIMAL-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`, `docs/REPORT-CORE-01.md`, `docs/TEST_RESULTS-CORE-01.md`, `docs/MODIFIED_FILES-CORE-01.md`), `tests/Nomad.Tests/{RootDiscoveryTests,ConfigTests,SecurityTests,TestWorkspace}.cs`, `src/Nomad.Ai/*`.

Старий проєкт `D:\NOMAD AI CHAT\NOMAD AI\` — read-only, не змінювався.

---

## Генероване / службове (не вихідний код)

| Шлях | Стан |
|---|---|
| `app/` | Перепубліковано (self-contained win-x64): 348 файлів, 113 491 841 байт; `app/Nomad.Chat.dll` ідентичний свіжій збірці |
| `data/nomad.db` | Схема v3, `integrity_check=ok`: 8 захищених записів системної ідентичності, 0 користувацьких записів, 0 розмов/повідомлень, 21 `SYSTEM`-документ KB, `memory_fts` = 8 рядків, `memory_refusals` = 0 |
| `data/backups/nomad-pre-migration-v2-20261218-120352.db` | Бекап міграції v2→v3 (створений застосунком), `user_version=2`, `integrity_check=ok`, збережений |
| `data/logs/nomad-20261218.log` | Runtime-журнал (містить очікувані `[ERROR]` негативних перевірочних сценаріїв; без секретів) |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Службові каталоги збірки |


---

## Виправлення MEMORY-01 FINAL SMALL FIX (2026-12-18 12:30)

| Файл | Що змінено |
|---|---|
| `src/Nomad.Chat/ChatContracts.cs` | Додано `MemoryCategories.UserAssignable` (USER/PROJECT/PREFERENCE/EVENT); `All` з `SYSTEM` збережено для фільтрів |
| `src/Nomad.Chat/MemoryService.cs` | `Create()` приймає лише `UserAssignable` (`SYSTEM` → `NOMAD_MEMORY_INVALID_CATEGORY`); `Update()` забороняє встановлення `SYSTEM` для звичайного запису; повідомлення `InvalidCategory` перелічує лише USER/PROJECT/PREFERENCE/EVENT; `SeedIdentity()` не змінювався |
| `src/Nomad.Chat/ChatService.cs` | `/memory add SYSTEM …` → локалізована відмова `NOMAD_MEMORY_INVALID_CATEGORY`; текст помилки категорії оновлено |
| `src/Nomad.Chat/ChatTexts.cs` | `MemoryInvalidCategory` (uk/ru/en) — без `SYSTEM`, з поясненням; довідка `/memory` — `add <USER|PROJECT|PREFERENCE|EVENT>` |
| `web/index.html` | Прибрано `SYSTEM` з `#memCategory`, `memoryEditForm`, `#memCatFilter`; блок ідентичності без змін |
| `tests/Nomad.Tests/MinimalChatTests.cs` | У тест MEMORY-01 додано перевірки: `POST`/`PATCH` з `SYSTEM` → 400, запис не змінюється, CLI `/memory add SYSTEM` → помилка |
| `app/` | Перепубліковано після виправлення |
| `docs/NOMAD_DEV_LOG.md`, `docs/REPORT.md`, `docs/TEST_RESULTS.md`, `docs/MODIFIED_FILES.md`, `BACKLOG.md` | Записи про виправлення |

Інші файли MEMORY-01, `SeedIdentity()`, записи ідентичності, `data/nomad.db` (8 записів ідентичності, 0 користувацьких) не змінювалися; тимчасовий корінь перевірки видалено.
