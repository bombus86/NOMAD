# NOMAD ВІ 2.1 — ADVANCED-01D: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-21 (UTC+02:00)
**Підетап:** `ADVANCED-01D` — Translation Engine (переклад uk/ru/en, визначення мови, захист фрагментів, словник, документи TXT/Markdown, WEB/CLI/API)
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`) — не змінювалася; версія `2.1.0`, схема БД **v7** (без нової міграції)
**Облік:** зміни відносно стану після ADVANCED-01C; документи 01C заархівовано в `docs/REPORT-ADVANCED-01C.md`, `docs/TEST_RESULTS-ADVANCED-01C.md`, `docs/MODIFIED_FILES-ADVANCED-01C.md` (створені 2026-12-20 18:44).
**Попередні переліки:** `docs/MODIFIED_FILES-ADVANCED-01C.md`, `docs/MODIFIED_FILES-ADVANCED-01B.md`, `docs/MODIFIED_FILES-ADVANCED-01A.md`, `docs/MODIFIED_FILES-EMBEDDING-01.md`, `docs/MODIFIED_FILES-STANDARD-01.md`, `docs/MODIFIED_FILES-AI-LOCAL-01.md`, `docs/MODIFIED_FILES-MEMORY-01.md`, `docs/MODIFIED_FILES-CORE-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`, `docs/FILES_CHANGED.txt`.

---

## Створені файли

### Код
| Файл | Призначення |
|---|---|
| `src/Nomad.Chat/Translation/TranslationContracts.cs` | Статуси (`TranslationStates`, `TranslationOutcomeStatuses` — у т.ч. `WRONG_OUTPUT_LANGUAGE`), попередження (`TranslationWarnings`), рівні впевненості, `LanguageDetectionResult`, `TranslationEngineRequest` (з `Correction`), `TranslationEngineResponse`, `ITranslationEngine` (з `RequiresResultVerification`), `TranslationInput`, `TranslationOutcome`, `TranslationLanguageInfo`, `TranslationDirectionInfo`, `TranslationEngineInfo`, `TranslationStatusInfo`, `DocumentTranslationResult` |
| `src/Nomad.Chat/Translation/TranslationLanguageDetector.cs` | Детермінований Language Detector (uk/ru/en/und, змішаний текст, код/JSON/XML/YAML/команди/шляхи/URL/IP/журнали, неоднозначність, альтернативи) |
| `src/Nomad.Chat/Translation/TranslationRouter.cs` | Translation Router: валідація, auto-мова, вибір рушія, захист фрагментів, поділ, тайм-аут/скасування/ліміт, перевірка результату, повторна спроба з коригуванням, журналювання метаданих |
| `src/Nomad.Chat/Translation/TranslationResultVerifier.cs` | Перевірка результату рушія: захищені маркери `[[NOMAD_PH_n]]` і мова виводу (скрипт + Language Detector) |
| `src/Nomad.Chat/Translation/TranslationService.cs` | Фасад модуля (`ITranslator` + розширений API): статус, мови/напрямки/рушії, мовні вподобання (MEMORY-01/чат/конфіг), переклад документів TXT/MD, словник |
| `src/Nomad.Chat/Translation/LocalLlmTranslationEngine.cs` | Адаптер локальної LLM через AI-LOCAL-01: системна інструкція з правилами й прикладом source→target, текст як дані, коригування в системній інструкції, санітизація, мапінг помилок провайдера |
| `src/Nomad.Chat/Translation/TranslationTextProtector.cs` | Захист фрагментів (код, команди, шляхи, URL, IP/MAC, версії, числа, ідентифікатори, HTML, терміни словника) маркерами `[[NOMAD_PH_n]]` і відновлення |
| `src/Nomad.Chat/Translation/TranslationTextChunker.cs` | Поділ великих текстів (абзаци → речення → слова) без розриву маркерів і з точним відтворенням оригіналу |
| `src/Nomad.Chat/Translation/TranslationGlossary.cs` | Локальний термінологічний словник (завантаження JSON, мапи напрямків, нормалізація термінів, безпечний відкат) |
| `tests/Nomad.Tests/TranslationTests.cs` | 75 випадків (41 метод: `[Fact]`/`[Theory]`): детектор, роутер, сервіс, захист, словник, поділ, тайм-аут/скасування/ліміт, LLM-адаптер, приватність, пам'ять, документи, конфіг, API, CLI, WEB/`--help`, Orchestrator, verifier/retry (15 нових) |

### Конфігурація
| Файл | Призначення |
|---|---|
| `config/translation-glossary.json` | Термінологічний словник (version 1, 6 записів: Memory, File system, Network, Database, Operating system, System administrator; переклади uk/ru) |

### Документація
| Файл | Призначення |
|---|---|
| `docs/REPORT-ADVANCED-01C.md`, `docs/TEST_RESULTS-ADVANCED-01C.md`, `docs/MODIFIED_FILES-ADVANCED-01C.md` | Архівні копії документів ADVANCED-01C (створені перед перезаписом поточних) |

---

## Змінені файли

### Ядро, конфігурація, помилки
| Файл | Що змінено |
|---|---|
| `config/nomad.json` | Додано секцію `translation` (enabled, defaultSourceLanguage, defaultTargetLanguage, defaultEngine, useLocalLlm, allowCloud=false, preserveCode, preserveFormatting, maxInputCharacters=16000, maxConcurrentRequests=1, timeoutSeconds=30, chunkCharacters=3000, maxDocumentCharacters=200000, glossaryPath) |
| `src/Nomad.Core/Configuration/NomadConfig.cs` | `TranslationConfig` + валідація (заборона `allowCloud=true`, межі, мови, рушій, шлях словника в межах кореня) і читання секції `translation` |
| `src/Nomad.Core/Errors/NomadError.cs` | 14 кодів `NOMAD_TRANSLATION_*` (DISABLED, EMPTY_TEXT, TEXT_TOO_LONG, UNSUPPORTED_LANGUAGE, UNSUPPORTED_DIRECTION, AMBIGUOUS_LANGUAGE, ENGINE_UNAVAILABLE, FAILED, PROTECTED_FRAGMENT_LOST, TIMEOUT, CANCELLED, BUSY, UNSUPPORTED_FORMAT, DOCUMENT_TOO_LARGE) |

### AI, композиційний корінь, API
| Файл | Що змінено |
|---|---|
| `src/Nomad.Ai/AiContracts.cs` | Узгодження `ITranslator`/`TranslationRequest`/`TranslationResult` зі статусами модуля; коментарі про підключення Translation Engine через `Translator` |
| `src/Nomad.Api/NomadApplication.cs` | Створення `TranslationService` (paths, config, `ai.LlmProvider`, logger, memory, chatStore), підключення до `ChatService.Translation` і `Ai.Translator`, властивість `Translation` |
| `src/Nomad.Api/Contracts.cs` | DTO для `/api/translation/*`: `TranslationDetectRequest`, `TranslationTranslateRequest`, `TranslationResponseDto` (From(outcome)), `TranslationLanguagesResponse`, `TranslationEnginesResponse`, DTO документа |
| `src/Nomad.Api/NomadApiHost.cs` | Маршрути `GET /api/translation/status|languages|engines`, `POST /api/translation/detect|translate|document`; мапінг помилок перекладу; legacy `/api/translate` делегує в новий модуль |

### Чат, Orchestrator, довідка
| Файл | Що змінено |
|---|---|
| `src/Nomad.Chat/ChatService.cs` | Команда `/translate` (status, languages, engines, detect, to/from … to, help), синтаксичні підказки, локалізовані відповіді, виклик `TranslationService` |
| `src/Nomad.Chat/ChatTexts.cs` | Локалізація uk/ru/en для `/translate` (usage, status, languages, engines, detect, done, same-language, unavailable, ambiguous, error) |
| `src/Nomad.Chat/Orchestrator.cs` | Намір перекладу (uk/ru/en), вилучення мов, уточнення `translation_text`, делегування в `Translator`, безпечні статуси `translation_*`, журналювання |
| `src/Nomad.Chat/BuiltInKnowledge.cs` | Довідка про Translation Engine і команди `/translate` |
| `src/Nomad.Chat/InfoCatalog.cs` | Можливість `translation-engine` у каталозі можливостей/команд |
| `src/Nomad.Chat/ChatModule.cs` | Опис компонента `chat` із NOMAD Translation Engine |

### CLI, WEB
| Файл | Що змінено |
|---|---|
| `src/Nomad.Cli/CliRenderer.cs` | Рядок `/translate …` у `nomad --help` і перелік CLI-команд |
| `web/index.html` | Нова вкладка «Переклад» (`view-translation`): статус, вибір мов/рушія, swap, detect, translate, copy, документ TXT/MD, рушії/мови, i18n uk/ru/en; без `innerHTML`/CDN |

### Тести (наявні)
| Файл | Що змінено |
|---|---|
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | Очікування для `/api/translate`/інформаційних маршрутів узгоджено з новим модулем |
| `tests/Nomad.Tests/MinimalChatTests.cs` | Оновлені очікування довідки/команд чату (наявність `/translate`) |
| `tests/Nomad.Tests/OrchestratorTests.cs` | Оновлені очікування наміру перекладу (реальний `TranslationService` замість заглушки) |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/REPORT.md` | Звіт ADVANCED-01D (замінено 01C; копія 01C — `REPORT-ADVANCED-01C.md`) |
| `docs/TEST_RESULTS.md` | Результати перевірок 01D, включно з живим прогоном LLM |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/NOMAD_DEV_LOG.md` | Запис про ADVANCED-01D (реалізація + продовження сесії, виправлення живого прогону) і фіксація прийняття 01C |
| `docs/ERRORS-DEV.md` | DEV-148…DEV-152 (дефекти, виявлені живим прогоном і виправлені; спостереження AI-LOCAL-01) |
| `docs/ERRORS.md` | Розділ ADVANCED-01D (очікувані відмови, стан системи) |
| `BACKLOG.md` | Розділ ADVANCED-01D (BL-58…BL-63), фіксація рішення власника щодо 01C |

---

## Dev-only / тимчасові файли (не входять у поставку, видалені)

| Шлях | Призначення |
|---|---|
| `.tmp-smoke-01d/` | Ізольований корінь API/WEB/CLI smoke без LLM (конфіг, БД, `api-smoke.mjs`, виводи) |
| `.tmp-smoke-01d-live/` | Ізольований корінь живого прогону з Qwen3.5 0.8B (`live-verify.mjs`, `live-smoke.mjs`, `probe*.mjs`, конфіг, БД, логи) |

Обидва тимчасові корені видалено після перевірок.

---

## Видалені файли

Немає (вихідний код, конфігурація, документація). Тимчасові smoke-корені видалено.

---

## Не змінювалися

- `NomadDatabase.cs` і схема БД (**v7**, нових міграцій немає), `data/nomad.db` (v3, 413 696 байт), `data/backups/`, `config/nomad.local.json`.
- Модулі MEMORY-01, ADVANCED-01C (Memory Suggestions), EMBEDDING-01, AI-LOCAL-01 (окрім сумісного узгодження `AiContracts.cs`), Task Planner (ADVANCED-01B), Orchestrator-логіка планів, `ResourcePolicy`, `NomadPaths`, `INomadLog`, `SecretRedactor`.
- `VERSION.txt`, `nomad.identity.json`, `Directory.Build.props`, `Nomad.slnx`, `Start*.bat/.ps1/.sh`.
- Нові NuGet-пакети, проєкти, зовнішні сервіси не додавалися.

---

## Генероване / службове (не вихідний код)

| Шлях | Що |
|---|---|
| `app/` | Portable-збірка перепублікована: 356 файлів, 121 957 028 байт (self-contained win-x64) |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Результати збірки й тестів |
