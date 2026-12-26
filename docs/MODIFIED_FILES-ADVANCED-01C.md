# NOMAD ВІ 2.1 — ADVANCED-01C: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-20 (UTC+02:00)
**Підетап:** `ADVANCED-01C` — Memory Suggestions (пропозиції пам'яті)
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`) — не змінювалася; версія `2.1.0`, схема БД **v7** (міграція `advanced01c-memory-suggestions`)
**Облік:** зміни відносно стану після ADVANCED-01B; документи 01B заархівовано в `docs/REPORT-ADVANCED-01B.md`, `docs/TEST_RESULTS-ADVANCED-01B.md`, `docs/MODIFIED_FILES-ADVANCED-01B.md`.
**Попередні переліки:** `docs/MODIFIED_FILES-ADVANCED-01B.md`, `docs/MODIFIED_FILES-ADVANCED-01A.md`, `docs/MODIFIED_FILES-EMBEDDING-01.md`, `docs/MODIFIED_FILES-STANDARD-01.md`, `docs/MODIFIED_FILES-AI-LOCAL-01.md`, `docs/MODIFIED_FILES-MEMORY-01.md`, `docs/MODIFIED_FILES-CORE-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`, `docs/FILES_CHANGED.txt`.

---

## Створені файли

### Код
| Файл | Призначення |
|---|---|
| `src/Nomad.Chat/MemorySuggestionContracts.cs` | Контракти ADVANCED-01C: `MemorySuggestionCategories` (12 категорій: PROFILE, PREFERENCE, LANGUAGE, HARDWARE, SOFTWARE, PROJECT, WORKFLOW, SKILL, INTEREST, CONSTRAINT, GOAL, DECISION; зіставлення з категоріями MEMORY-01 `ToMemoryCategory`/`FromMemoryCategory`/`IsKnown`), `MemorySuggestionStatuses` (DRAFT/APPROVED/REJECTED), `MemoryConfidenceLevels` (LOW/MEDIUM/HIGH), `MemorySuggestionSources` (`user_message`, `orchestrator`), `MemoryConflictActions` (`keep_old`, `replace`, `keep_both`), `MemorySuggestionRecord`, `MemorySuggestionListResponse`, `MemorySuggestionSummary`, `MemorySuggestionOutcome` |
| `src/Nomad.Chat/MemoryFactDetector.cs` | Детермінований локальний детектор фактів uk/ru/en (532 рядки, без LLM/GPU/мережі): регулярні вирази для 12 категорій, нормалізація факту в третю особу, рівні впевненості/score, ліміти (`MaxAnalyzeChars=4000`, `MaxContentChars=500`, `MaxFactsPerMessage=2`), негативні фільтри (заперечення, привітання/подяки, питання, прохання, службовий вивід, цитати, сторонні особи, спекуляції/гіпотези, тимчасові формулювання), перевірка конфіденційності (`SecretKeyword`, `SecretValue`, `PrivateKeyPem`, `SecretRedactor`); повертає `DetectionResult` (`Facts`, `PrivacyBlocked`, `PrivacyReason`, `SkipReason`, `Language`) |
| `src/Nomad.Chat/MemorySuggestionService.cs` | Робочий `MemorySuggestionService : IMemorySuggestionSink` (1317 рядків): `DetectAndPropose` (виявлення → DRAFT, відмови, приватність, дублікати, конфлікти, ліміти, журналювання `LogSource="memory_suggestions"`), `SubmitAsync` (шлях Orchestrator), `List`/`Get`/`ResolveSuggestionId`/`GetSummary`, `Edit` (лише DRAFT, не затвердження), `Reject`/`RejectInternal` (REJECTED + відмова), `Approve` (лише користувачем; атомарне захоплення DRAFT → APPROVED; створення запису MEMORY-01 `APPROVED`+`CONFIRMED` у тій самій транзакції; конфліктні дії `keep_old`/`replace`/`keep_both`; перевірки приватності/відмов/дублікатів/цілі конфлікту), `AllowSuggestion`, `RefuseCategory`/`AllowCategory`/`IsCategoryRefused`/`ListRefusedCategories`, детерміновані та опційна семантична перевірки дублікатів (`NormalizeForCompare`, `FindDuplicate`, `FindSemanticDuplicate`), виявлення суперечностей (`FindConflict`, `DetectConflict`: мова, числові характеристики, версії/вимоги, інший пристрій, постійні обмеження CPU-only ↔ GPU / офлайн ↔ мережа) |
| `tests/Nomad.Tests/MemorySuggestionsTests.cs` | 16 сфокусованих тестів ADVANCED-01C (власний ізольований `Host` на `TestWorkspace` + `NomadApiHost`): детектор uk/ru/en/12 категорій/шум; приватність детектора; конфігурація; чат → DRAFT → approve → MEMORY-01; API-життєвий цикл/помилки/валідація; відмови (факт, категорія, перезапуск); дублікати; конфлікти (keep_old/replace/keep_both, ціль більше не APPROVED); конфлікти (мова, .NET, інший пристрій); CLI та сумісність із MEMORY-01; WEB (елементи, i18n, без `innerHTML`/CDN); перезапуск; міграція v7 на БД v6 із бекапом; Orchestrator `SubmitAsync`; робота без LLM і з недоступним embedding; секрети не пропонуються/не зберігаються/не журналюються |

### Документація (архівні копії ADVANCED-01B)
| Файл | Призначення |
|---|---|
| `docs/REPORT-ADVANCED-01B.md` | Копія звіту ADVANCED-01B перед записом звіту ADVANCED-01C |
| `docs/TEST_RESULTS-ADVANCED-01B.md` | Копія результатів перевірок ADVANCED-01B |
| `docs/MODIFIED_FILES-ADVANCED-01B.md` | Копія переліку файлів ADVANCED-01B |

---

## Змінені файли

### Ядро й зберігання
| Файл | Що змінено |
|---|---|
| `src/Nomad.Core/Storage/NomadDatabase.cs` | Міграція `new(7, "advanced01c-memory-suggestions", ...)`: таблиця `memory_suggestions` (22 колонки, CHECK для `status` і `confidence`), індекси `ix_memory_suggestions_status`, `ix_memory_suggestions_created`, `ix_memory_suggestions_message`, `ix_memory_suggestions_hash`, частковий `ix_memory_suggestions_conflict`, унікальний частковий `ux_memory_suggestions_active_hash` (одна DRAFT на хеш), таблиця `memory_category_refusals(category PRIMARY KEY, created_at)`; міграції v1–v6 без змін; `LatestSchemaVersion == 7` |
| `src/Nomad.Core/Errors/NomadError.cs` | 7 кодів `NOMAD_MEMORY_SUGGESTION_*`: `NOT_FOUND`, `INVALID`, `INVALID_STATUS`, `ALREADY_DECIDED`, `CONFLICT_ACTION_REQUIRED`, `DUPLICATE`, `CONFLICT_TARGET_MISSING` |
| `src/Nomad.Core/Configuration/NomadConfig.cs` | `MemorySuggestionsConfig` (`Enabled`, `UseLocalLlm`, `UseEmbeddings`, `RequireUserApproval`, `DetectDuplicates`, `DetectConflicts`, `RespectMemoryRefusals`) і валідація: `requireUserApproval=false` → `NOMAD_CONFIG_VALIDATION_FAILED`; секція `memorySuggestions` у конфігурації |

### Пам'ять, чат, Orchestrator
| Файл | Що змінено |
|---|---|
| `src/Nomad.Chat/MemoryService.cs` | `CreateInTransaction` (створення запису MEMORY-01 у транзакції затвердження пропозиції з `approve: true`, джерело `memory_suggestion`), `NotifyMemoryChanged` (сповіщення EMBEDDING-01 про зміну запису при затвердженні/заміні), підтримка джерела `memory_suggestion` у перевірках/журналі |
| `src/Nomad.Chat/OrchestratorContracts.cs` | `MemorySuggestions`/`MemorySuggestionsDetail` у статусі Orchestrator; `MemorySuggestion` (вхідний контракт), `MemorySuggestionResult`, `IMemorySuggestionSink`, `NotImplementedMemorySuggestionSink` (лишається лише як заглушка за замовчуванням) |
| `src/Nomad.Chat/Orchestrator.cs` | Статус Memory Suggestions у `GetStatus` (реальний `MemorySuggestionService`: `READY`/`NOT CONFIGURED` + лічильники DRAFT/APPROVED/REJECTED/конфлікти без приватного вмісту; заглушка → `INTERFACE ONLY`); `SuggestMemoryAsync` делегує в `MemorySuggestions.SubmitAsync` |
| `src/Nomad.Chat/ChatContracts.cs` | `AssistantMeta`/`ChatMeta`: `MemorySuggestionNotice`, `MemorySuggestionIds`; `ChatCommandResult`: `Suggestion`, `Suggestions`, `SuggestionSummary`; `MemorySuggestionsStatus` у системному знімку |
| `src/Nomad.Chat/ChatService.cs` | Виклик `TryDetectMemorySuggestions` у `SendAsync` після повідомлення користувача (DRAFT не додаються в контекст; `meta.memorySuggestionNotice`/`memorySuggestionIds`); властивість `MemorySuggestions` (спільний сервіс для WEB/CLI/API, синхронізується з Orchestrator); `SuggestMemoryAsync`; методи-обгортки для API/CLI (`ListMemorySuggestions`, `GetMemorySuggestion`, `EditMemorySuggestion`, `ApproveMemorySuggestion`, `RejectMemorySuggestion`, `AllowMemorySuggestion`, `GetMemorySuggestionSummary`, `RefuseMemorySuggestionCategory`, `AllowMemorySuggestionCategory`, `ListRefusedMemorySuggestionCategories`); CLI-команди `/memory suggestions|suggestion|conflicts|allow|refuse-category|allow-category` та розширення `/memory edit|approve|reject` для `sug_*` (зі збереженням старих команд MEMORY-01); оновлений `/memory help` |
| `src/Nomad.Chat/ChatTexts.cs` | Локалізовані (uk/ru/en) тексти ADVANCED-01C: `MemorySuggestionNotice`, списки/деталі/підтвердження/відхилення/редагування/дозвіл/відмова категорії, підказки конфліктів (`keep_old`/`replace`/`keep_both`), `MemoryHelp` (MEMORY-01 + ADVANCED-01C), помилки |
| `src/Nomad.Chat/InfoCatalog.cs` | Можливість `memory-suggestions` (`group="ai"`, `IMPLEMENTED` коли сервіс `READY`, інакше `NOT CONFIGURED`; назва/опис/usage: CLI `/memory suggestions ...`, API `/api/memory/suggestions...`, WEB «Пам'ять»); оновлені описи Orchestrator |
| `src/Nomad.Chat/BuiltInKnowledge.cs` | Рядки `/memory suggestions ...` у вбудованій довідці команд (uk/ru/en) |

### API, CLI, WEB, конфігурація
| Файл | Що змінено |
|---|---|
| `src/Nomad.Api/Contracts.cs` | Контракти запитів/відповідей Memory Suggestions: `MemorySuggestionCategoryRequest`, `MemorySuggestionCategoryResponse`, `UpdateMemorySuggestionRequest`, `MemorySuggestionDecisionRequest` (`conflictAction`, `reason`) |
| `src/Nomad.Api/NomadApiHost.cs` | Маршрути `/api/memory/suggestions` (GET список із `status`/`conflicts`/`limit`; `conflicts=true` — лише конфліктні), `/api/memory/suggestions/summary`, `/api/memory/suggestions/conflicts`, `/api/memory/conflicts`, `/api/memory/suggestions/categories/refuse|allow`, `GET/PATCH /api/memory/suggestions/{id}`, `POST /api/memory/suggestions/{id}/approve|reject|allow`; мапінг `NOMAD_MEMORY_SUGGESTION_*` у HTTP-статуси (404/400/409); усе під наявною авторизацією |
| `src/Nomad.Api/NomadApplication.cs` | Створення `MemorySuggestionService` (`database`, `logger`, `redactor`, `config`, `memory`; `Embedding = embedding`), `App.MemorySuggestions`, підключення до `ChatService.MemorySuggestions` (і через нього до Orchestrator), звільнення ресурсів |
| `src/Nomad.Api/SystemStatusService.cs` | Компонент `memory-suggestions` у `/status` і `/api/info` (статус `READY`/`NOT CONFIGURED`, деталі з лічильниками DRAFT/APPROVED/REJECTED/конфлікти та відмовами категорій, без приватного вмісту) |
| `src/Nomad.Cli/CliRenderer.cs` | Рядок `/memory ... suggestions [DRAFT|APPROVED|REJECTED|CONFLICTS]|suggestion <id>|conflicts|allow <id>|refuse-category <категорія>|allow-category <категорія>` у `PrintHelp` (доповнено під час перевірки 01C) |
| `web/index.html` | Розділ пропозицій пам'яті в «Пам'яті» (`memSugSection`): зведення (`sugSummary`), фільтр (`sugFilter`: усі/DRAFT/конфлікти/APPROVED/REJECTED), список (`sugList`), картки з бейджами статусу/категорії/впевненості, попередження про дублікат і конфлікт (старий факт vs новий), дії «Підтвердити» (з вибором `keep_old`/`replace`/`keep_both` при конфлікті), «Редагувати», «Відхилити», «Дозволити повторно», відмова/дозвіл категорій (`sugCatRefuse`), сповіщення `memorySuggestionNotice` у відповідях; функції `loadSuggestions`, `renderSuggestions`, `suggestionCard`, `sugAction`, `sugEditForm`, `statusBadge`; i18n uk/ru/en (30 ключів `sug*`), без `innerHTML` і CDN |
| `config/nomad.json` | Секція `memorySuggestions` (`enabled=true`, `useLocalLlm=false`, `useEmbeddings=false`, `requireUserApproval=true`, `detectDuplicates=true`, `detectConflicts=true`, `respectMemoryRefusals=true`) |

### Тести (наявні)
| Файл | Що змінено |
|---|---|
| `tests/Nomad.Tests/DatabaseTests.cs` | Очікування схеми v7 (`SchemaVersion`/`LatestSchemaVersion`/`user_version`), перевірка наявності таблиць `memory_suggestions` і `memory_category_refusals` |
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | Очікування `schemaVersion = 7` у `/health` і `/api/info` |
| `tests/Nomad.Tests/OrchestratorTests.cs` | Очікування робочого `MemorySuggestionService` замість заглушки: `IsType<MemorySuggestionService>`, `SuggestMemoryAsync` → DRAFT без створення пам'яті, повтор → відмова, статус `READY`, сумісність з інтерфейсом-заглушкою `FakeMemorySuggestionSink` |
| `tests/Nomad.Tests/TaskPlannerTests.cs` | Очікування схеми v7 і статусу `MemorySuggestions == "READY"` у перевірці Orchestrator |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/REPORT.md` | Звіт ADVANCED-01C (реалізовано/реально працює/перевірено/повторно використано/обмеження/міграція v7/інструкція користувача/критерії §31/висновок) |
| `docs/TEST_RESULTS.md` | Результати перевірок ADVANCED-01C (79/79, 16 тестів `MemorySuggestionsTests`, покриття 6 сценаріїв §26, CLI-smoke, виправлення `CliRenderer`, що не перевірялося) |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/NOMAD_DEV_LOG.md` | Додано запис ADVANCED-01C (дата 2026-12-20) |
| `docs/ERRORS-DEV.md` | Додано DEV-147 (відсутність нових підкоманд 01C у `--help`/`CliRenderer`; процес публікації `app/` і smoke) |
| `docs/ERRORS.md` | Додано розділ ADVANCED-01C: очікувані відмови `NOMAD_MEMORY_SUGGESTION_*`, HTTP-статуси, поведінка без LLM/embedding |
| `BACKLOG.md` | Оновлено шапку; секція ADVANCED-01C (BL-24, BL-29 і BL-43 закрито; нові BL-54…BL-57) |

---

## Dev-only файли (не входять у поставку)

| Файл | Стан |
|---|---|
| `config/nomad.local.json` | Не змінювався й не використовувався у перевірках ADVANCED-01C |
| `data/nomad.db` | Не змінювалася (залишається v3, 413 696 байт, 18.12.2026 13:43:54; міграції v4→v7 виконуються під час наступного запуску NOMAD, як і описано раніше) |
| `experiments/decision-engine/*` | Сторонні файли користувача в дереві проєкту; не створювалися й не змінювалися в межах ADVANCED-01C |

---

## Видалені файли

У дереві проєкту файли не видалялися. Старий проєкт `NOMAD AI` не змінювався. Тимчасові тестові корені (`TestWorkspace`) і smoke-корінь `.tmp-smoke-01c` видалено.

---

## Не змінювалися

`VERSION.txt` (`2.1.0`), `Directory.Build.props` (`NomadRevision=EMBEDDING-01`), `NomadInfo.cs`, `Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`, `nomad.root`, `Nomad.slnx`, усі `.csproj`, `src/Nomad.Cli/Program.cs`, `src/Nomad.Ai/*`, `src/Nomad.Chat/{KnowledgeBaseService,MemoryIdentity,MemoryDraft}.cs` (наявні контракти/ідентичність), `src/Nomad.Chat/Embedding/*`, `src/Nomad.Chat/Documents/*`, `src/Nomad.Core/*` (крім `Storage/NomadDatabase.cs`, `Errors/NomadError.cs`, `Configuration/NomadConfig.cs`), інші наявні тести (`RootDiscoveryTests`, `ConfigTests`, `SecurityTests`, `MinimalChatTests`, `LocalAiTests`, `Standard01Tests`, `EmbeddingTests`, `TestWorkspace`), архівні документи FOUNDATION/MINIMAL/CORE/MEMORY/AI-LOCAL/STANDARD-01/EMBEDDING-01/ADVANCED-01A/ADVANCED-01B (`docs/REPORT-*.md`, `docs/TEST_RESULTS-*.md`, `docs/MODIFIED_FILES-*.md`, `docs/CURRENT_STATE.md`, `docs/REUSE_MAP.md`, `docs/REPLACEMENT_LIST.md`, `docs/MIGRATION_PLAN.md`, `docs/BACKUP_MANIFEST.md`, `docs/FILES_CHANGED.txt`, `docs/specs/*`), `.gitignore`.

---

## Генероване / службове (не вихідний код)

| Шлях | Стан |
|---|---|
| `app/` | **Перепубліковано (2026-12-20, ≈11:11–11:14 UTC+02:00)**: portable-збірка EMBEDDING-01 + ADVANCED-01A + 01B + 01C, self-contained win-x64, **356 файлів, 121 729 444 байт** (`nomad.exe` 162 304 байт, `Nomad.Chat.dll` 1 061 376 байт, `Nomad.Core.dll` 110 080 байт, `Nomad.Api.dll` 155 648 байт); моделей і `llama-server` немає; `nomad.exe --help` → `NOMAD ВІ 2.1.0 (EMBEDDING-01)` + рядки `/memory … suggestions …`, код 0; CLI-smoke на ізольованому корені пройдено |
| `data/nomad.db` | Не змінювалася (v3, 413 696 байт; міграції до v7 — під час наступного запуску NOMAD) |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Службові каталоги збірки (оновлено Release-збіркою ADVANCED-01C) |
