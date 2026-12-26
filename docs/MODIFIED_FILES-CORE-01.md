# NOMAD ВІ 2.1 — CORE-01: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-18 (UTC+02:00)
**Ревізія:** `CORE-01` (`R02_CORE`)
**Облік:** зміни відносно стану після MINIMAL-01 (документи MINIMAL-01 датовані 2026-12-18 00:44–00:47; файли нижче змінені/створені після цього).
**Продовження 11:20–11:30:** код, тести, `web/` і `app/` не змінювалися (повторна збірка не виконувалася); у цьому сеансі фактично оновлено `docs/NOMAD_DEV_LOG.md`, `docs/ERRORS-DEV.md`, `docs/ERRORS.md`, `BACKLOG.md`, `docs/TEST_RESULTS.md` (розділ продовження), цей файл і видалено `_verify_core01/` (DEV-116).
**Попередні переліки:** `docs/MODIFIED_FILES-MINIMAL-01.md` (MINIMAL-01), `docs/FILES_CHANGED.txt` (FOUNDATION-01).

---

## Створені файли

### Документація (архівні копії MINIMAL-01)
| Файл | Призначення |
|---|---|
| `docs/REPORT-MINIMAL-01.md` | Копія звіту MINIMAL-01, збережена перед записом звіту CORE-01 |
| `docs/TEST_RESULTS-MINIMAL-01.md` | Копія результатів MINIMAL-01 |
| `docs/MODIFIED_FILES-MINIMAL-01.md` | Копія переліку файлів MINIMAL-01 |

Нових файлів вихідного коду/тестів у CORE-01 немає: усі зміни продукту внесено в наявні файли MINIMAL-01.

---

## Змінені файли

### Код, конфігурація збірки, WEB
| Файл | Що змінено |
|---|---|
| `Directory.Build.props` | `<NomadRevision>CORE-01</NomadRevision>` |
| `src/Nomad.Core/NomadInfo.cs` | `Revision="CORE-01"`, `RevisionCode="R02_CORE"`, `Stage="CORE"` |
| `src/Nomad.Ai/AiContracts.cs` | `AiMode`/`AiModes` (AUTO/BASIC/MANUAL), `AiComponentInfo`, `IAiOrchestrator`, `LlmMessage`, `LlmRequest`, `LlmResponse`, розширений `ILlmProvider`, `NullLlmProvider`, `TranslationRequest`, `TranslationResult`, `ITranslator`, `NotConfiguredTranslator`; `AiModule` зі списком `LlmProviders`, активним `LlmProvider` і `Translator`, статус `FOUNDATION ONLY` |
| `src/Nomad.Api/Contracts.cs` | DTO CORE-01 для `/api/info`, каталогу можливостей, налаштувань, розмов/повідомлень, пошуку/документів, пам'яті, перекладу; етап `CORE` у типових значеннях |
| `src/Nomad.Api/NomadApiHost.cs` | Маршрути й обробка CORE-01: `GET /api/capabilities?lang=`, перейменування `PATCH /api/conversations/{id}`, `/clear`, повідомлення з `meta`, завантаження документів із перевіркою заголовків, `/api/translate`, `/api/info`, уніфікований конверт помилок; авторизація/сесія/CSRF без змін |
| `src/Nomad.Api/NomadApplication.cs` | Збірка CORE-01: `AiModule` з провайдерами/перекладачем, `ChatStore`, `KnowledgeBaseService`, `ChatService`, постачальник знімка стану |
| `src/Nomad.Chat/BuiltInKnowledge.cs` | Оновлені вбудовані довідкові документи NOMAD (21 документ: 7 тем × uk/ru/en) під CORE-01 |
| `src/Nomad.Chat/ChatContracts.cs` | Контракти CORE-01: `SendMessageResult`, `CommandOutcome`, `ChatConversation` (`contextClearedAt`, `messageCount`), `ChatMessageMeta`, `SourceInfo`, `ContextInfo`, `ImportDocumentResult`, `SearchResponse`; етап `CORE` |
| `src/Nomad.Chat/ChatModule.cs` | Опис компонента `chat` для CORE-01 (`READY`, згадка намірів uk/ru/en, контексту 2048, FTS5, чернеток; LLM/переклад `NOT CONFIGURED`) |
| `src/Nomad.Chat/ChatService.cs` | Єдина обробка CORE-01 (`SendAsync`, `BuildResult`): розширені наміри, follow-up контекст, природне перемикання мови, вибір мови до створення розмови (fallback на мову розмови), межі `ILlmProvider`/`ITranslator`, команди й метадані відповіді |
| `src/Nomad.Chat/ChatStore.cs` | Робота з розмовами/повідомленнями CORE-01: перейменування, `contextClearedAt`/очищення активного контексту, лічильник повідомлень, каскадне видалення, ідемпотентність |
| `src/Nomad.Chat/ChatTexts.cs` | Локалізовані тексти CORE-01 (uk/ru/en): наміри, відповіді, команди, довідка, джерела, попередження `UNVERIFIED`, підказки |
| `src/Nomad.Chat/ContextBuilder.cs` | Активний контекст CORE-01: ліміт 2048 умовних токенів, `UnitNote`, відбір найновіших повідомлень |
| `src/Nomad.Chat/InfoCatalog.cs` | Каталог **25** можливостей із групами, статусами (`TESTED`/`IMPLEMENTED`/`FOUNDATION ONLY`/`PLANNED`/`DEFERRED`/`NOT CONFIGURED`/`NOT IMPLEMENTED`), описами й локалізацією uk/ru/en |
| `src/Nomad.Chat/KnowledgeBaseService.cs` | Пошук і ранжування CORE-01 (FTS5 `AND → OR → LIKE`, фрази, `bm25`, повторне ранжування, сніпети), засівання 21 SYSTEM-документа, імпорт із валідацією та чанками, видалення з каскадом, походження й попередження `UNVERIFIED` |
| `src/Nomad.Chat/LanguageSupport.cs` | Покращене визначення мови CORE-01: uk/ru/en, змішані тексти, `ambiguousFallback` для неоднозначних кириличних слів у `auto` |
| `src/Nomad.Cli/Program.cs` | CLI CORE-01: інтерактивний чат із `/open`, `/search`, `/status`, `/help`, `/memory`, `/import`, `/exit`; одноразові `status`/`info` з використанням запущеного NOMAD; відкриття браузера (вимикається `NOMAD_NO_BROWSER=1`) |
| `web/index.html` | WEB CHAT CORE-01: розмови з перейменуванням/видаленням, вкладки Чат/Знання/Пам'ять/Система, джерела й бейджі походження, попередження `UNVERIFIED`, окремі селектори мови інтерфейсу/відповідей, індикатор стану, адаптивні `@media`, `textContent` без `innerHTML`, без зовнішніх ресурсів |
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | Оновлені очікування стану CORE-01 (реальні статуси, авторизація, схема 2) |
| `tests/Nomad.Tests/MinimalChatTests.cs` | Розширені інтеграційні тести CORE-01 (мови/наміри, follow-up, перейменування, контекст, KB-ранжування/походження, каталог 25 можливостей; усього 28 тестів із іншими класами) |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/REPORT.md` | Звіт CORE-01 (IMPLEMENTED/TESTED/PASS/PARTIAL/NOT IMPLEMENTED/NOT CONFIGURED/BLOCKED) |
| `docs/TEST_RESULTS.md` | Результати циклів CORE-01 (28/28 тестів, 141/141 живих перевірок, браузерний smoke, прибирання, цілісність) |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/NOMAD_DEV_LOG.md` | Додано запис CORE-01 (рішення, походження, перевірки) |
| `docs/ERRORS-DEV.md` | Додано DEV-113…DEV-116 (залишки ревізії, дефект мови `auto`, помилки харнесу, незавершене оформлення CORE-01) |
| `docs/ERRORS.md` | Додано запис CORE-01: очікувані runtime-помилки негативних сценаріїв, неочікуваних немає |
| `BACKLOG.md` | Додано розділ «Прогрес у CORE-01» (BL-17…BL-21), відкриті BL-27…BL-28; оновлено шапку на CORE-01 |

---

## Видалені файли

| Шлях | Причина |
|---|---|
| `_verify_core01\` (тимчасовий каталог: `verify.py`, `cleanup_browser.py`, `cookie_probe.py`, `result.json`, логи сервера, CLI-сесії, `.pid`) | Тимчасові перевірочні артефакти CORE-01; створені й видалені в межах роботи, у підсумковому дереві відсутні |

Файли вихідного коду, тестів, БД/WAL/SHM або старого проєкту не видалялися.

---

## Не змінювалися

`VERSION.txt` (залишено `2.1.0`: версія продукту не змінювалася, ревізія `CORE-01` — в `Directory.Build.props`/`NomadInfo.cs`; тести перевіряють `2.1.0`), `Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`, `tools/*`, `nomad.root`, `Nomad.slnx`, `.gitignore`, `config/nomad.json`, `config/nomad.local.json`, `docs/specs/*`, архівні документи TRANSITION/FOUNDATION/MINIMAL-01 (`docs/CURRENT_STATE.md`, `REUSE_MAP.md`, `REPLACEMENT_LIST.md`, `MIGRATION_PLAN.md`, `BACKUP_MANIFEST.md`, `docs/FILES_CHANGED.txt`, `docs/REPORT-FOUNDATION-01.md`, `docs/TEST_RESULTS-FOUNDATION-01.md`), `tests/Nomad.Tests/{RootDiscoveryTests,ConfigTests,DatabaseTests,SecurityTests,TestWorkspace}.cs`.

Старий проєкт `D:\NOMAD AI CHAT\NOMAD AI\` — read-only, не змінювався.

---

## Генероване / службове (не вихідний код)

| Шлях | Стан |
|---|---|
| `app/` | Перепубліковано (self-contained win-x64): 348 файлів, 113 411 309 байт, `app/nomad.exe` від 2026-12-18 09:54:54 |
| `data/nomad.db` | Схема v2, чистий базовий стан: 0 розмов, 0 повідомлень, 0 чернеток, 21 `SYSTEM`-документ, 21 чанк, 21 рядок FTS, `uiLanguage=uk`, `responseLanguage=auto`; `integrity_check=ok` |
| `data/backups/nomad-pre-migration-v1-20261218-003806.db` | Бекап міграції v1→v2 (MINIMAL-01), збережений |
| `data/logs/nomad-20261218.log` | Runtime-журнал (містить очікувані `[ERROR]` негативних перевірочних сценаріїв; без секретів) |
| `nomad.identity.json` | Ідентичність кореня, згенерована застосунком під час першого запуску CORE-01 (`project_id=NOMAD-VI21-PROJECT-CORE01-4F7A2C9D`, `created_at=2026-12-18T07:04:06Z`) |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Службові каталоги збірки |
