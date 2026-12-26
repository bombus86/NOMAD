# NOMAD ВІ 2.1 — MINIMAL-01: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-18 (UTC+02:00)
**Ревізія:** `MINIMAL-01` (`R01_MINIMAL`)
**Облік:** зміни відносно стану після FOUNDATION-01 (документи FOUNDATION-01 датовані 2026-12-17 23:53–23:54; усі файли нижче змінені/створені після цього).
**Попередній перелік:** `docs/FILES_CHANGED.txt` (FOUNDATION-01).

---

## Створені файли

### Код
| Файл | Призначення |
|---|---|
| `src/Nomad.Chat/ChatContracts.cs` | Контракти чату: `ChatResult`, `CommandOutcome` (record), `ReplyDraft`, `ChatSettings`, DTO розмов/повідомлень |
| `src/Nomad.Chat/ChatTexts.cs` | Локалізовані тексти (uk/ru/en) відповідей, команд, помилок, статусів |
| `src/Nomad.Chat/ChatService.cs` | Логіка чату: команди, базові наміри, контекст, виклик KB, інтерфейс LLM, переклад |
| `src/Nomad.Chat/ChatStore.cs` | Сховище розмов/повідомлень/налаштувань у SQLite (ідемпотентність, `/clear`, історія) |
| `src/Nomad.Chat/ContextBuilder.cs` | Побудова контексту в межах `maxHistoryTokens=2048`, умовні токени, `UnitNote` |
| `src/Nomad.Chat/LanguageSupport.cs` | Визначення мови повідомлення, нормалізація кодів `uk`/`ru`/`en` |
| `src/Nomad.Chat/KnowledgeBaseService.cs` | База знань: засівання SYSTEM-документів, імпорт, нарізка, FTS5-пошук, видалення, походження |
| `src/Nomad.Chat/BuiltInKnowledge.cs` | 21 вбудований довідковий документ (7 тем × uk/ru/en) |
| `src/Nomad.Chat/InfoCatalog.cs` | Каталог можливостей (24 записи) зі статусами, залежностями, локалізацією |
| `src/Nomad.Cli/CliApiClient.cs` | HTTP-клієнт CLI до локального API з `X-Nomad-Token` |
| `tests/Nomad.Tests/MinimalChatTests.cs` | 8 інтеграційних тестів MINIMAL-01 (авторизація, чат, команди, мови, контекст, KB, пам'ять, каталог/статуси) |

### Документація
| Файл | Призначення |
|---|---|
| `docs/REPORT.md` | Звіт MINIMAL-01 (цей реліз) |
| `docs/TEST_RESULTS.md` | Результати перевірок MINIMAL-01 |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/REPORT-FOUNDATION-01.md` | Архівна копія звіту FOUNDATION-01 |
| `docs/TEST_RESULTS-FOUNDATION-01.md` | Архівна копія результатів FOUNDATION-01 |

---

## Змінені файли

### Код і конфігурація
| Файл | Що змінено |
|---|---|
| `Directory.Build.props` | `<NomadRevision>MINIMAL-01</NomadRevision>` |
| `config/nomad.json` | Секція `chat`: `maxHistoryTokens=2048`, `maxDocumentBytes=1048576`, `maxMessageChars=8000` |
| `src/Nomad.Core/NomadInfo.cs` | `Revision=MINIMAL-01`, `RevisionCode=R01_MINIMAL`, `Stage=MINIMAL` |
| `src/Nomad.Core/Errors/NomadError.cs` | Нові коди помилок чату/знань/пам'яті/валідації/авторизації (`NOMAD_CHAT_*`, `NOMAD_KB_*`, `NOMAD_MEMORY_*`, `NOMAD_CONVERSATION_NOT_FOUND`, `NOMAD_VALIDATION_FAILED`, `NOMAD_API_UNAUTHORIZED` тощо) |
| `src/Nomad.Core/Configuration/NomadConfig.cs` | Секція `ChatConfig` (історія, документи, повідомлення) і її валідація |
| `src/Nomad.Core/Storage/NomadDatabase.cs` | Міграція v2: таблиці `conversations`, `messages`, `chat_settings`, `kb_documents`, `kb_chunks`, `kb_fts`, `memory_drafts`; бекап перед міграцією збережено |
| `src/Nomad.Ai/AiContracts.cs` | Контракти `ILlmProvider`, `ITranslator` (локальний/зовнішній), `AiModule` зі станами `NOT CONFIGURED` |
| `src/Nomad.Chat/Nomad.Chat.csproj` | Посилання на `Nomad.Ai` |
| `src/Nomad.Chat/ChatModule.cs` | Реальний статус компонента NOMAD CHAT (`READY`, опис, залежності) |
| `src/Nomad.Api/Contracts.cs` | DTO для info/capabilities/settings/conversations/messages/chat/search/documents/memory/translate; `ComponentStatusDto` з `Title`/`Dependencies`; `AiInfoDto` зі станом перекладу |
| `src/Nomad.Api/NomadApplication.cs` | Збірка `AiModule`, `ChatStore`, `KnowledgeBaseService` (+засівання), `ChatService`, `SnapshotProvider` |
| `src/Nomad.Api/SystemStatusService.cs` | 14 компонентів із назвою, статусом, описом, залежностями; `SystemSnapshotFactory`; реальні стани knowledge/memory/web/ai/llm/translation |
| `src/Nomad.Api/NomadApiHost.cs` | Усі маршрути MINIMAL-01, авторизація токеном/HttpOnly-сесією, CSRF-перевірка, коди 400/401/404/413/415, ліміт тіла 4 МіБ |
| `src/Nomad.Cli/Program.cs` | Інтерактивний CLI CHAT, `serve`/`chat`/`status`/`info`/`help`, `/import`, відкриття браузера, UTF-8 stdin при перенаправленні |
| `src/Nomad.Cli/CliRenderer.cs` | Вивід чату, розмов, джерел, статусу компонентів із залежностями, довідки |
| `web/index.html` | Повністю замінено на WEB CHAT SPA (чат, знання, пам'ять, система) |
| `tests/Nomad.Tests/DatabaseTests.cs` | Очікування схеми v2 і таблиць чату/знань/пам'яті |
| `tests/Nomad.Tests/TestWorkspace.cs` | `CopyWebUi()` — копіювання `web/index.html` у тимчасовий корінь тестів |
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | Оновлено під `MINIMAL-01`: `/health` відкритий, `/status` захищений, схема v2, стани компонентів, 404 з токеном |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/NOMAD_DEV_LOG.md` | Додано запис MINIMAL-01 (рішення, походження, перевірки) |
| `docs/ERRORS-DEV.md` | Додано DEV-101…DEV-112 |
| `docs/ERRORS.md` | Оновлено стан: очікувані runtime-помилки негативних сценаріїв |
| `BACKLOG.md` | Закрито BL-02, BL-07, BL-15; додано нові пункти MINIMAL-01 |

---

## Видалені файли

| Файл | Причина |
|---|---|
| `tests/Nomad.Tests/ProbeTests.cs` | Тимчасовий діагностичний тест (створювався під час налагодження пошуку KB, видалений одразу після діагностики; у підсумковому дереві відсутній) |

Інші файли проєкту не видалялися. Файли БД/WAL/SHM не видалялися.

---

## Не змінювалися

`Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`, `tools/build-portable.ps1`, `tools/build-portable.sh`, `nomad.root`, `VERSION.txt`, `Nomad.slnx`, `.gitignore`, `docs/FILES_CHANGED.txt`, документи TRANSITION-01 (`CURRENT_STATE.md`, `REUSE_MAP.md`, `REPLACEMENT_LIST.md`, `MIGRATION_PLAN.md`, `BACKUP_MANIFEST.md`), `docs/specs/*`.

---

## Генероване / службове (не вихідний код)

| Шлях | Стан |
|---|---|
| `app/` | Перепубліковано (self-contained win-x64, актуальне на 2026-12-18 00:38) |
| `data/nomad.db` | Схема v2, чистий стан: 21 SYSTEM-документ, 0 розмов, 0 повідомлень, 0 чернеток, `integrity_check=ok` |
| `data/backups/nomad-pre-migration-v1-20261218-003806.db` | Резервна копія БД v1 перед міграцією |
| `data/logs/nomad-20261217.log`, `data/logs/nomad-20261218.log` | Журнали запусків |
| `config/nomad.local.json` | Локальний 48-hex `api.authToken` (генерується під час першого запуску; у `.gitignore`; у portable-пакет не входить) |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Службові каталоги збірки |
