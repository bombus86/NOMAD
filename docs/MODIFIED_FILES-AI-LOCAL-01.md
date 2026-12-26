# NOMAD ВІ 2.1 — AI-LOCAL-01: перелік створених, змінених і видалених файлів

**Дата:** 2026-12-18 (UTC+02:00)
**Ревізія:** `AI-LOCAL-01` (`R04_AI_LOCAL`), етап `AI-LOCAL`
**Облік:** зміни відносно стану після MEMORY-01 (включно з `MEMORY-01 FINAL SMALL FIX`); документи MEMORY-01 — `docs/REPORT-MEMORY-01.md`, `docs/TEST_RESULTS-MEMORY-01.md`, `docs/MODIFIED_FILES-MEMORY-01.md`.
**Попередні переліки:** `docs/MODIFIED_FILES-MEMORY-01.md` (MEMORY-01), `docs/MODIFIED_FILES-CORE-01.md` (CORE-01), `docs/MODIFIED_FILES-MINIMAL-01.md` (MINIMAL-01), `docs/FILES_CHANGED.txt` (FOUNDATION-01).

---

## Створені файли

### Код
| Файл | Призначення |
|---|---|
| `src/Nomad.Ai/GgufInspector.cs` | Читання заголовка GGUF v1/v2/v3: `general.architecture`, `general.name`, `general.size_label`, `general.file_type`, `context_length`, `block_count`, `embedding_length`, tokenizer-масиви; квантизація з metadata / назви файлу; нечитабельні, закороткі, не-GGUF і майбутні v4+ файли → `INCOMPATIBLE` із причиною |
| `src/Nomad.Ai/LlamaRuntime.cs` | Життєвий цикл `llama-server`: пошук runtime (явний `ai.runtimePath` або портативні каталоги), версія через `--version`, запуск лише на `127.0.0.1` з випадковим портом і ефемерним ключем, `-ngl 0`, `-t`, `-c`, `-np 1`, `--no-webui`, `--reasoning-budget 0`, очікування `/health`, запит `/v1/chat/completions`, обробка аварій, backoff, зупинка/`Dispose`, призначення процесу Job Object |
| `src/Nomad.Ai/LocalAiContracts.cs` | Контракти AI-LOCAL-01: `LocalAiState`, `AiRuntimeInfo`, `AiModelInfo`, `AiModelsResponse`, `AiCurrentModelResponse`, `IAiSettingsStore`, джерела моделей, статуси/режими, серіалізація для API |
| `src/Nomad.Ai/LocalAiService.cs` | `ILlmProvider` на `llama.cpp`: каталог GGUF (`models/` + явні `ai.modelsDirectories`, без сканування дисків), детерміновані `mdl_*` id, `AVAILABLE`/`INCOMPATIBLE`, відсіювання не-чат архітектур, режими AUTO/BASIC/MANUAL із збереженням у `chat_settings`, вибір/запуск/зупинка, перевірка RAM, `LOW_RESOURCE`, потоки, fallback і зрозумілі помилки |

### Тести
| Файл | Призначення |
|---|---|
| `tests/Nomad.Tests/LocalAiTests.cs` | 5 тестів AI-LOCAL-01: GGUF-інспектор (v1/v2/v3, нечитабельні/v4+), каталог/режими/збереження/аварія runtime, MANUAL без вибору без тихої підміни, `/api/ai/*` з авторизацією та fallback без runtime, промпт LLM з ідентичністю/Memory Context/KB і маскуванням недовірених даних |

### Документація (архівні копії MEMORY-01)
| Файл | Призначення |
|---|---|
| `docs/REPORT-MEMORY-01.md` | Копія звіту MEMORY-01 перед записом звіту AI-LOCAL-01 |
| `docs/TEST_RESULTS-MEMORY-01.md` | Копія результатів MEMORY-01 |
| `docs/MODIFIED_FILES-MEMORY-01.md` | Копія переліку файлів MEMORY-01 |

---

## Змінені файли

### Код, конфігурація збірки, WEB
| Файл | Що змінено |
|---|---|
| `Directory.Build.props` | `<NomadRevision>AI-LOCAL-01</NomadRevision>` |
| `config/nomad.json` | Блок `ai`: `defaultMode=AUTO`, `modelsDirectories=["models"]`, `runtimePath=""`, `contextSize=4096`; `chat.maxHistoryTokens=2048` збережено |
| `src/Nomad.Core/NomadInfo.cs` | `Revision="AI-LOCAL-01"`, `RevisionCode="R04_AI_LOCAL"`, `Stage="AI-LOCAL"` |
| `src/Nomad.Core/Configuration/NomadConfig.cs` | `AiConfig` (`defaultMode`, `modelsDirectories`, `runtimePath`, `contextSize`) із валідацією; нормалізація шляхів без жорстко заданих машинних каталогів |
| `src/Nomad.Core/Errors/NomadError.cs` | AI-коди: `NOMAD_AI_RUNTIME_NOT_FOUND`, `NOMAD_AI_MODEL_NOT_FOUND`, `NOMAD_AI_MODEL_INCOMPATIBLE`, `NOMAD_AI_INSUFFICIENT_RAM`, `NOMAD_AI_RUNTIME_START_FAILED`, `NOMAD_AI_MODEL_LOAD_FAILED`, `NOMAD_AI_REQUEST_FAILED`, `NOMAD_AI_RUNTIME_CRASHED`, `NOMAD_AI_MODEL_STOPPED`, `NOMAD_AI_UNAVAILABLE`, `NOMAD_AI_INVALID_MODE`, `NOMAD_AI_NO_MODEL_SELECTED` |
| `src/Nomad.Core/Resources/ResourcePolicy.cs` | Публічне призначення дочірнього процесу Job Object (`AssignProcessToJobObject`), деталі ліміту CPU для локального LLM runtime, профіль `LOW_RESOURCE`, перевірка резерву RAM |
| `src/Nomad.Core/Security/SecretRedactor.cs` | Порядок маскування: `Bearer` ПЕРЕД `Assignment`, щоб `Authorization: Bearer <токен>` не залишав токен відкритим (DEV-125) |
| `src/Nomad.Ai/AiContracts.cs` | Контракти AI-LOCAL-01: режими AUTO/BASIC/MANUAL, `LlmRequest` (`MaxOutputTokens`, `Temperature`), `ILlmProvider`/`NullLlmProvider`, `AiModule` із `LocalAiService` (`LlmProviders`, `LlmProvider`, `Translator`, `Shutdown`) |
| `src/Nomad.Api/Contracts.cs` | `AiInfoDto`, `DefaultAiMode` у статусі, DTO `SetAiModeRequest`/`SelectAiModelRequest`/`StartAiRequest`; етап `AI-LOCAL` |
| `src/Nomad.Api/NomadApplication.cs` | Створення `LocalAiService` і `AiModule`, передача `ILlmProvider` у `ChatService`, коректна зупинка runtime під час завершення |
| `src/Nomad.Api/NomadApiHost.cs` | Маршрути `GET /api/ai/status|models|current`, `POST /api/ai/mode|select|start|stop`; авторизація CORE-01 збережена; `/status` показує `ai` і `llm` |
| `src/Nomad.Chat/BuiltInKnowledge.cs` | Вбудована довідка про AI-LOCAL-01: локальний LLM, режими, `/ai`, відсутність хмарних провайдерів і автозавантажень |
| `src/Nomad.Chat/ChatContracts.cs` | `ChatMessageMeta.LlmStatus`/`LlmNotice`; етап `AI-LOCAL`; поля AI в статусі; контракти для спільного стану AI |
| `src/Nomad.Chat/ChatModule.cs` | Опис компонента `chat` для AI-LOCAL-01 (LLM через `ILlmProvider`, локальний runtime `llama.cpp`) |
| `src/Nomad.Chat/ChatService.cs` | Гілка LLM: `BuildLlmRequest` (системна ідентичність, правила, Memory Context `APPROVED`, топ-3 KB, безпечна історія), `SafeData = SecretRedactor.Redact(PromptGuard.Sanitize(...))`, `MaxOutputTokens=512`, `Temperature=0.3`; fallback на базову відповідь із `meta.llmNotice`; команди `/ai help|status|models|mode|select|start|stop` |
| `src/Nomad.Chat/ChatStore.cs` | Реалізація `IAiSettingsStore`: збереження `ai.mode`, `ai.selectedModel`, `ai.selectedModelName` у `chat_settings` |
| `src/Nomad.Chat/ChatTexts.cs` | Локалізовані тексти AI (uk/ru/en): довідка `/ai`, статус, каталог моделей, режими, вибір/запуск/зупинка, помилки й `llmNotice` |
| `src/Nomad.Chat/InfoCatalog.cs` | 28 можливостей: `llm-provider` (`NOT CONFIGURED`), `ai-module` (`IMPLEMENTED`), `ai-control` (`TESTED`), група `ai`; оновлений опис WEB CHAT |
| `src/Nomad.Chat/MemoryIdentity.cs` | Системна ідентичність AI-LOCAL-01: локальний LLM, межі пам'яті (лише читання), чесний опис можливостей |
| `src/Nomad.Chat/Nomad.Chat.csproj` | `<InternalsVisibleTo Include="Nomad.Tests" />` для перевірки `BuildLlmRequest`/`LlmPrompt` |
| `src/Nomad.Cli/CliApiClient.cs` | Статус LLM у CLI береться зі спільного `/status`; коментарі AI-LOCAL-01 |
| `src/Nomad.Cli/CliRenderer.cs` | Довідка CLI: команди `/ai` і підказки |
| `tests/Nomad.Tests/ApiIntegrationTests.cs` | Очікування AI-LOCAL-01: ревізія, етап, схема 3, компоненти `ai`/`llm` |
| `tests/Nomad.Tests/MinimalChatTests.cs` | Оновлені очікування `/info`/`/status` (28 можливостей, `AI-LOCAL-01`, `NOT CONFIGURED`, `LIMITED`); наявні сценарії чату без LLM збережені |
| `tests/Nomad.Tests/SecurityTests.cs` | Регресійна перевірка маскування `Authorization: Bearer <токен>` (DEV-125) |
| `web/index.html` | Вкладка «AI»: стан AI/runtime/ресурсів, вибір режиму, запуск/зупинка, таблиця моделей із вибором/запуском, оновлення; i18n uk/ru/en; без `innerHTML`, CDN і зовнішніх URL |

### Документація й backlog
| Файл | Що змінено |
|---|---|
| `docs/REPORT.md` | Звіт AI-LOCAL-01 (IMPLEMENTED/TESTED/PASS/PARTIAL/NOT IMPLEMENTED/NOT CONFIGURED/BLOCKED, критерії §15, runtime/моделі, обмеження) |
| `docs/TEST_RESULTS.md` | Результати двох циклів AI-LOCAL-01 (34/34, живий dev-прогін, portable, очищення БД) |
| `docs/MODIFIED_FILES.md` | Цей перелік |
| `docs/NOMAD_DEV_LOG.md` | Додано запис AI-LOCAL-01 (обсяг, рішення, перевірки, походження коду) |
| `docs/ERRORS-DEV.md` | Додано DEV-123…DEV-127 |
| `docs/ERRORS.md` | Додано розділ AI-LOCAL-01: очікувані runtime-помилки негативних сценаріїв, відсутність неочікуваних помилок, цілісність БД |
| `BACKLOG.md` | Шапку оновлено на AI-LOCAL-01; додано прогрес AI-LOCAL-01; BL-18 закрито; BL-19/BL-27 уточнено; нові BL-32…BL-34 |

---

## Dev-only файли (не входять у поставку)

| Файл | Стан |
|---|---|
| `config/nomad.local.json` | Локальний dev-конфіг (gitignored, не постачається, не входить у `app/`): токен API, `ai.modelsDirectories=["D:\\AI MODEL"]`, `ai.runtimePath="D:\\NOMAD AI CHAT\\NOMAD AI\\engines\\llama.cpp\\b11081-vulkan"`. У базовому `config/nomad.json` і коді машинних шляхів немає |

---

## Видалені файли

У дереві проєкту файли не видалялися. Тимчасові артефакти перевірок (PowerShell-скрипти, `curl.exe`-запити, C#-інструмент `%TEMP%\\opencode\\dbtool`, бекап БД `%TEMP%\\opencode\\nomad.db.before-cleanup.bak`) створені й використані поза проєктом; у постачання не входять. Файли вихідного коду, тестів, БД/WAL/SHM або старого проєкту не видалялися.

---

## Не змінювалися

`VERSION.txt` (залишено `2.1.0`: версія продукту не змінювалася, ревізія `AI-LOCAL-01` — у `Directory.Build.props`/`NomadInfo.cs`; тести перевіряють `2.1.0`), `Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`, `tools/*`, `nomad.root`, `Nomad.slnx`, `src/Nomad.Ai/Nomad.Ai.csproj`, `.gitignore`, `docs/specs/*`, `data/backups/nomad-pre-migration-v2-20261218-120352.db`, архівні документи TRANSITION/FOUNDATION/MINIMAL-01/CORE-01/MEMORY-01 (`docs/CURRENT_STATE.md`, `REUSE_MAP.md`, `REPLACEMENT_LIST.md`, `MIGRATION_PLAN.md`, `BACKUP_MANIFEST.md`, `docs/FILES_CHANGED.txt`, `docs/REPORT-FOUNDATION-01.md`, `docs/TEST_RESULTS-FOUNDATION-01.md`, `docs/REPORT-MINIMAL-01.md`, `docs/TEST_RESULTS-MINIMAL-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`, `docs/REPORT-CORE-01.md`, `docs/TEST_RESULTS-CORE-01.md`, `docs/MODIFIED_FILES-CORE-01.md`), `tests/Nomad.Tests/{RootDiscoveryTests,ConfigTests,DatabaseTests,TestWorkspace}.cs`, `src/Nomad.Core/Storage/NomadDatabase.cs` (схема v3 не змінювалася).

Старий проєкт `D:\NOMAD AI CHAT\NOMAD AI\` — read-only, не змінювався (використовувався лише як місце портативного .NET SDK і dev-примірника `llama.cpp`).

---

## Генероване / службове (не вихідний код)

| Шлях | Стан |
|---|---|
| `app/` | Перепубліковано (self-contained win-x64): **348 файлів, 113 643 765 байт**; `Nomad.Ai.dll` = 104 960 байт, `nomad.dll`/`nomad.exe` збігаються з Release-збіркою |
| `data/nomad.db` | Схема v3, `integrity_check=ok`: 8 захищених записів системної ідентичності (+8 `memory_fts`), 0 користувацьких записів, 0 розмов/повідомлень, 21 документ KB (26 чанків), 0 ключів `ai.*`; `chat_settings`: `responseLanguage=auto`, `uiLanguage=uk`, `updatedAt`. Тестові артефакти живого прогону прибрано (DEV-127) |
| `data/logs/nomad-20261218.log` | Runtime-журнал; додано записи AI-LOCAL-01, зокрема очікувані `[ERROR]` негативних сценаріїв (`NOMAD_AI_INVALID_MODE`, `NOMAD_AI_MODEL_INCOMPATIBLE`, `NOMAD_AI_MODEL_NOT_FOUND`), без секретів і вмісту розмов |
| `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | Службові каталоги збірки |
