# NOMAD ВІ 2.1 — ADVANCED-01E: звіт про виконання

**Підетап:** ADVANCED-01E — TOOL BROKER FOUNDATION + доповнення «Perception, Audio, Video & Computer Vision Readiness» (реєстр інструментів, категорії, каталог можливостей, контракти медіаданих, провайдерна архітектура, політика дозволів, підтвердження, журналювання виконань, WEB/CLI/API, інтеграція з Orchestrator і Task Planner)
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`) — не змінювалася; етап `ADVANCED-01E` · версія `2.1.0` · схема БД **v8** (міграція `advanced01e-tool-broker`)
**Дата:** 2026-12-21 (UTC+02:00)
**Робочий каталог:** `C:\NOMAD AI CHAT\NOMAD\`
**Специфікації:** `ADVANCED-01E TOOL BROKER FOUNDATION.txt`; доповнення `ADVANCED-01E — Tool Broker Foundation.txt` (Perception, Audio, Video & Computer Vision Readiness)
**Попередні звіти:** ADVANCED-01D — `docs/REPORT-ADVANCED-01D.md`; ADVANCED-01C — `docs/REPORT-ADVANCED-01C.md`; ADVANCED-01B — `docs/REPORT-ADVANCED-01B.md`; ADVANCED-01A — `docs/REPORT-ADVANCED-01A.md`; EMBEDDING-01 — `docs/REPORT-EMBEDDING-01.md`; STANDARD-01 — `docs/REPORT-STANDARD-01.md`; AI-LOCAL-01 — `docs/REPORT-AI-LOCAL-01.md`; MEMORY-01 — `docs/REPORT-MEMORY-01.md`; CORE-01 — `docs/REPORT-CORE-01.md`; MINIMAL-01 — `docs/REPORT-MINIMAL-01.md`; FOUNDATION-01 — `docs/REPORT-FOUNDATION-01.md`.
**Документація модуля:** `docs/TOOL_BROKER.md` (архітектура, конвеєр, дозволи, підтвердження, CLI/API, коди помилок, як додати інструмент і провайдера, точки розширення сприйняття).

> **Стан на початок сесії продовження:** частина ADVANCED-01E вже існувала в робочому каталозі (базові контракти, реєстр, брокер, файлові інструменти, політика, підтвердження, аудит, валідатор, робоча область, міграція v8, коди `NOMAD_TOOL_*`). Перед продовженням створено резервну копію `C:\NOMAD AI CHAT\BACKUPS\ADVANCED-01E-PRE-20261221-1043` (188 файлів, 5 101 474 байт). Доповнення «Perception, Audio, Video & Computer Vision Readiness», відсутні інтеграції, тести й документація реалізовані/доповнені в цій сесії.

---

## 1. Підсумковий статус

| Категорія | Зміст |
|---|---|
| **ADVANCED-01E** | **IMPLEMENTED** — робочий фундамент Tool Broker: єдина точка виконання інструментів `ToolBrokerService` (перевірка брокера, наявності, увімкнення, доступності → валідація схеми й `ITool.Validate` → `Precheck` → перевірка оцінки RAM → детермінована політика дозволів → підтвердження рівня B → виконання з тайм-аутом, скасуванням, семафором одночасності й окремим write-gate → перевірка результату → аудит → `ToolResult`), реєстр інструментів із 13 категоріями (включно з Audio, Speech, Camera, Vision, Video, Perception, Media, MachineLearning, Device), каталог можливостей (74 визначення, 54 позначені `Planned`), статуси можливостей `PLANNED/REGISTERED/PROVIDER_INSTALLED/AVAILABLE/ACTIVE/BLOCKED`, контракти медіаданих і сприйняття (14 типів даних, 5 режимів виконання, 15 типів подій, контрольовані ресурсні посилання, пристрої/моделі/детекції), провайдерна архітектура `IToolProvider`/`IToolProviderRegistry` (вбудований `nomad.builtin` завжди присутній, взаємозамінні провайдери, жоден не обов'язковий), розширений `ToolDescriptor`, 11 вбудованих інструментів (10 рівня A, 1 рівня B — `filesystem.write_text`), окремі чутливі дозволи (мікрофон, камера, аудіо/відеозапис, фото, розпізнавання/ідентифікація облич, зберігання аудіо/відео, зовнішня передача), робоча область із захистом від виходу за межі, збереження заявок/підтверджень/журналу виконань у SQLite v8, централізоване журналювання без чутливого вмісту, інтеграція з Orchestrator, Task Planner, ChatService/CLI (`/tools ...`), API (`/api/tools*`, `/api/tool-requests*`), WEB (панель «Інструменти» + розділ готовності сприйняття), portable `app/` |
| **Перевірки** | **TESTED** — xUnit **180/180** (154 наявних + 26 нових: `ToolBrokerTests` — 18 `[Fact]`, `PerceptionTests` — 8 `[Fact]`, 0 пропущено; повний прогін 4 хв 46 с), збірка **0 попереджень / 0 помилок**; portable `app/` перепубліковано (356 файлів, 122 348 040 байт); API/WEB smoke на ізольованому корені (**33/33** перевірки), CLI-smoke `/tools ...` (код виходу 0); див. §4 і `docs/TEST_RESULTS.md` |
| **Приймання** | **READY FOR ACCEPTANCE** — критерії §35 ТЗ і доповнення виконано; рішення про приймання (ACCEPTED / ACCEPTED WITH MINOR ISSUES / REJECTED) ухвалює власник проєкту. Обмеження: реальні двигуни сприйняття (аудіо, мовлення, камера, зір, відео) не реалізовано — лише контракти, каталог, провайдерна архітектура й тестовий провайдер; режими BATCH/STREAMING/SESSION/EVENT_DRIVEN задекларовано, але політика 01E їх забороняє; візуальний браузерний прогін WEB-панелі не виконувався; реальна БД `data/nomad.db` (v3) не відкривалася |

| Категорія | Що сюди належить |
|---|---|
| **IMPLEMENTED** | `src/Nomad.Chat/Tools/`: `ToolContracts.cs` (розширений: категорії, рівні ризику, `ToolDescriptor` з полями провайдера/даних/CPU/оцінки RAM/режимів, запити, підтвердження, результати, помилки, події, статуси), `PerceptionContracts.cs` (типи даних, режими виконання, чутливі ресурси, провайдери, ресурсні посилання, події сприйняття, каталог можливостей), `ToolRegistry.cs` (реєстр інструментів і категорій), `ToolPermissionPolicy.cs` (детермінована політика ALLOW / REQUIRE_APPROVAL / REQUIRE_STRONG_APPROVAL / DENY), `ToolBrokerService.cs` (конвеєр виконання, заявки, підтвердження, провайдери, стан), `ToolApprovalService.cs`, `ToolAuditService.cs`, `ToolValidator.cs`, `ToolWorkspace.cs` (пісочниця), `SystemTools.cs` (`system.info`, `system.resources`, `system.time`, `nomad.info`, `tools.list`, `tools.describe`), `CapabilityTools.cs` (`tools.capabilities`), `FilesystemTools.cs` (`filesystem.info`, `filesystem.list`, `filesystem.read_text`, `filesystem.write_text`), `ToolTexts.cs` (локалізація uk/ru/en); інтеграція в `NomadApplication`/`NomadApiHost`/`Contracts.cs`, `NomadConfig.cs` (`ToolBrokerConfig` + валідація), `NomadDatabase.cs` (міграція v8), `NomadError.cs` (21 код `NOMAD_TOOL_*`), `ChatService`/`ChatTexts`, `Orchestrator`, `TaskPlannerService`, `InfoCatalog`, `CliRenderer`, `web/index.html`; `tests/Nomad.Tests/ToolBrokerTests.cs`, `PerceptionTests.cs`; `docs/TOOL_BROKER.md`; portable `app/` |
| **REALLY WORKS (перевірено тестами, smoke, CLI-smoke)** | Реєстрація/перелік/опис/увімкнення/вимкнення 11 вбудованих інструментів; категорії (13) і статуси; виконання інструментів рівня A без підтвердження з аудитом; `filesystem.write_text` (рівень B) створює файл лише після підтвердження й лише в робочій області; відмова для невідомого (`TOOL_NOT_FOUND`), невалідних параметрів (`INVALID_PARAMETERS`), вимкненого (`TOOL_DISABLED`), недоступного (`TOOL_UNAVAILABLE`), забороненого політикою (`PERMISSION_DENIED`), рівня C, shell/network/software/process/GUI/IoT, чутливих ресурсів, GPU-інструментів (`SupportsCpu=false`), не-ONESHOT режимів; відхилення/скасування заявки; повторне підтвердження → `APPROVAL_INVALID`; зміна параметрів після заявки; TTL підтвердження (`APPROVAL_EXPIRED`); тайм-аут (`EXECUTION_TIMEOUT`) і скасування (`EXECUTION_CANCELLED`); оцінка RAM (`RESOURCE_LIMIT_EXCEEDED`); захист шляхів (traversal, абсолютні шляхи поза робочою областю → `PATH_NOT_ALLOWED` до підтвердження); `overwrite=false` → `FILE_ALREADY_EXISTS`, `overwrite=true` → нова заявка й нове підтвердження; персистентність стану вимкненого інструмента між перезапусками; міграція v7→v8 із резервною копією; каталог можливостей (`/api/tools/capabilities`, `tools.capabilities`): 74 визначення, 70 `PLANNED`, 4 `AVAILABLE`, 0 `BLOCKED` із 11 вбудованими інструментами, сума статусів = кількості визначень; провайдери: `nomad.builtin` завжди присутній, реєстрація тестового провайдера додає інструменти, але вони підкоряються тій самій політиці/підтвердженню/аудиту, атомарність реєстрації (невірний `ProviderId`, дубль `ToolId`, дубль провайдера → відмова без часткової реєстрації); вимкнений/недоступний провайдер → інструменти `UNAVAILABLE`/`PROVIDER_INSTALLED`; чутливі дозволи окремі, політика забороняє їх без зміни глобальних прапорців; контракти даних/режимів/подій/ресурсних посилань повні; можливість `ACTIVE` під час виконання; відсутність обов'язкових зовнішніх залежностей (усі 11 інструментів працюють у порожньому робочому каталозі); конфіг: небезпечні прапорці (`allowShell`, `allowExternalExecutables`, `allowNetwork`, `allowPerception`, `requireApprovalForWrites=false` тощо) відхиляються, типові значення безпечні; API (`/api/tools/status|capabilities|providers|history`, `/api/tools`, `/api/tools/{id}`, `/api/tools/{id}/status`, `POST /api/tools/{id}/execute`, `/api/tool-requests*`, approve/reject/cancel); CLI `/tools list|info|run|status|pending|approve|reject|cancel|history|enable|disable|capabilities|providers`; Orchestrator: запит «створи файл …» → маршрут `TOOL_BROKER`, `tool_approval_required`, `confirmation_required`, заявка `WAITING_APPROVAL`, файл не створюється без підтвердження; WEB-панель «Інструменти» з розділом готовності сприйняття (`tlCapBox`, без `innerHTML`/CDN, i18n uk/ru/en) |
| **REUSED** | `NomadDatabase` (міграції, резервні копії, `user_version`), `NomadConfig`/`NomadConfigLoader`, `NomadError`/`NomadErrorCodes`, `ResourcePolicy` (CPU ≤ 50 %, резерв RAM ≥ 20 %), `NomadPaths`, `INomadLog`/`SecretRedactor`, наявна авторизація API (токен/сесія, loopback), `Orchestrator` (маршрутизація, `SafeData`, журналювання), `TaskPlannerService` (`task_plan_steps`), `ChatService`/`ChatTexts`/`InfoCatalog`, `CliRenderer`, `web/index.html` (вкладки, i18n, `apiFetch`) |
| **PARTIAL** | Готовність сприйняття: контракти, категорії, каталог можливостей, чутливі дозволи, провайдерна архітектура й тестовий провайдер реалізовані; реальних двигунів (OpenCV/TensorFlow/ONNX/FFmpeg/whisper.cpp/Vosk/Piper), пристроїв, потоків і подій немає (свідомо, BL-64/BL-65). Task Planner: нові колонки `task_plan_steps` і ручний запуск кроку з `ToolId` через Tool Broker; автоматичного виконання кроків немає (BL-68). Візуальний браузерний прогін WEB не виконувався (BL-67) |
| **NOT IMPLEMENTED (свідомо, поза ADVANCED-01E)** | Реальні двигуни сприйняття й робота з пристроями (мікрофон, камера, аудіо/відео), розпізнавання мовлення/синтез, OCR, детекція/ідентифікація облич, відеоаналіз, ML-інференс, потоки й події сприйняття, фонове прослуховування/моніторинг; виконавці рівня C (shell, мережа, браузер, завантаження, встановлення програм, процеси, GUI, IoT, графіка/GPU); `filesystem.delete`, пошук/редагування/копіювання/переміщення файлів, архіви; автоматичне виконання кроків Task Planner; хмарні сервіси й зовнішні API |
| **BLOCKED** | Немає |

---

## 2. Що реалізовано

### 2.1 Реєстр інструментів і категорії (`ToolRegistry.cs`, `ToolContracts.cs`)
- `ToolRegistry`: реєстрація `ITool` (унікальний `ToolId`, валідація опису, аудит `tool.registered`), перелік із врахуванням стану доступності (виняток у `IsAvailable` → `UNAVAILABLE`, вимкнений → `DISABLED`), увімкнення/вимкнення з персистентністю, `RegisterCategory` (аудит `tool.category_registered`), `RegisteredIds`, пошук за `ToolId`.
- 13 категорій (`ToolCategories`): `System`, `Filesystem`, `Utility`, `Audio`, `Speech`, `Camera`, `Vision`, `Video`, `Perception`, `Media`, `MachineLearning`, `Device`, `IoT` — включно з категоріями майбутніх двигунів сприйняття; для кожної є локалізований опис (uk/ru/en).
- `ToolDescriptor` розширено (див. 2.5).

### 2.2 Каталог можливостей і статуси (`PerceptionContracts.cs`)
- `ToolCapabilityNamespaces` (17 просторів імен: `system`, `filesystem`, `archive`, `network`, `software`, `process`, `gui`, `iot`, `tools`, `audio`, `speech`, `camera`, `vision`, `video`, `perception`, `ml`, `media`), `ToolCapabilityDefinition` (`Name`, `Namespace`, `Title`, `Planned`), `ToolCapabilityCatalog.All` — **74 визначення** (54 позначені `Planned = true`).
- Статуси (`ToolCapabilityStatuses`): `PLANNED`, `REGISTERED`, `PROVIDER_INSTALLED`, `AVAILABLE`, `ACTIVE`, `BLOCKED`.
- `ToolCapabilityCatalog.Evaluate(registry, providers, policy, isActiveTool)` обчислює статус кожного визначення: `ACTIVE` (інструмент виконується зараз), `AVAILABLE` (зареєстрований, увімкнений, доступний, дозволений політикою), `BLOCKED` (є, але заборонений політикою — напр., чутливі ресурси чи рівень C), `PROVIDER_INSTALLED` (провайдер зареєстрований, інструмент ще не доступний), `REGISTERED`, `PLANNED` (немає інструмента або оголошено як заплановане).
- З 11 вбудованими інструментами: **74 всього, 70 `PLANNED`, 4 `AVAILABLE`, 0 `BLOCKED`** (4 доступні: `tools.read`, `system.read`, `filesystem.read`, `filesystem.write` — по одному на простір імен; решта можливостей, у т.ч. `filesystem.delete`, `archive.*`, `network.*`, `software.*`, `process.*`, `gui.*`, `iot.*`, усі `audio.*`, `speech.*`, `camera.*`, `vision.*`, `video.*`, `perception.*`, `ml.*`, `media.*`, мають статус `PLANNED`).
- Інваріант: `Available + Blocked + Planned == Total` (перевірено тестом).

### 2.3 Контракти медіаданих і сприйняття (`PerceptionContracts.cs`)
- `ToolDataTypes` (14): `Text`, `JSON`, `StructuredData`, `FileReference`, `AudioFile`, `AudioStream`, `Image`, `ImageFrame`, `VideoFile`, `VideoStream`, `DeviceReference`, `ModelReference`, `DetectionResult`, `PerceptionEvent`.
- `ToolExecutionModes` (5): `ONESHOT`, `BATCH`, `STREAMING`, `SESSION`, `EVENT_DRIVEN`. У 01E політика дозволяє виконання лише `ONESHOT`; інші режими забороняються (`PERMISSION_DENIED`), контракти задекларовано для майбутніх етапів.
- `ToolSensitiveResources` (10): `microphone`, `camera`, `audio.record`, `video.record`, `photo.capture`, `face.detect`, `face.recognize`, `audio.store`, `video.store`, `external.transfer`.
- Контрольовані ресурсні посилання: `ToolResourceReference` (тип, ідентифікатор/шлях, формат, розмір, тривалість, походження, мітки), `ToolStreamDescriptor` (потік: тип, формат, частота/роздільність, тривалість, ознаки живого потоку), `ToolDeviceReference` (пристрій: вид, ідентифікатор, назва, доступність), `ToolModelReference` (модель: ідентифікатор, формат, розмір, шлях, локальність), `ToolDetectionResult` (детекції: тип, впевненість, обмежувальна рамка, мітки, час).
- `ToolPerceptionEventTypes` (15): `SpeechDetected`, `SpeechRecognized`, `VoiceCommandRecognized`, `SoundDetected`, `MotionDetected`, `ObjectDetected`, `ObjectTracked`, `FaceDetected`, `FaceRecognized`, `GestureDetected`, `CameraConnected`, `CameraDisconnected`, `AudioDeviceConnected`, `AudioDeviceDisconnected`, `VideoAnalysisCompleted`.
- `ToolPerceptionEvent`: тип події, час (UTC), джерело/провайдер, пристрій, модель, впевненість, дані/посилання, серійний номер, ознаки чутливості (`Sensitive`, `RequiresUserConsent`, `RetentionHint`).

### 2.4 Провайдерна архітектура (`IToolProvider`, `IToolProviderRegistry`, `ToolProviderRegistry`)
- `ToolProviderDescriptor`: `ProviderId`, `DisplayName`, `Version`, `Kind`, `Status` (`AVAILABLE`/`NOT_INSTALLED`/`UNAVAILABLE`/`DISABLED`/`ERROR`), `IsBuiltIn`, `Description`, `Categories`, `Capabilities`, `RequiresExternalRuntime`, `RequiresDevice`, `RequiresNetwork`, `Notes`.
- `IToolProvider`: опис, `IsAvailable`, `Tools` (перелік `ITool`), `GetStatusDetail`.
- `ToolProviderRegistry`: вбудований провайдер `nomad.builtin` (11 інструментів) присутній завжди; `RegisterProvider` валідує опис і реєструє провайдера разом із його інструментами; `List()` повертає провайдерів, причому для недоступного провайдера статус інструментів знижується до `UNAVAILABLE` (виняток у `IsAvailable` → `UNAVAILABLE`).
- `ToolBrokerService.RegisterProvider` — атомарна реєстрація: спочатку перевіряються всі інструменти (не `null`, `ProviderId` збігається з провайдером, унікальність `ToolId` у провайдері й реєстрі), і лише потім реєструються провайдер і його інструменти; помилка → `TOOL_VALIDATION_FAILED` / `TOOL_DUPLICATE` без часткової реєстрації; подія аудиту `tool.provider_registered`.
- Жоден провайдер не є обов'язковим: без зовнішніх провайдерів NOMAD працює повністю (вбудовані інструменти, тести й smoke — у порожньому робочому каталозі).
- Перевірено тестовим провайдером (`TestToolProvider` у `PerceptionTests`): реєстрація додає інструменти (`audio.capture`, `speech.recognize`, `speech.synthesize`, `vision.ocr`), але вони підкоряються тій самій політиці, підтвердженню й аудиту; вимкнений/недоступний провайдер → `UNAVAILABLE`/`PROVIDER_INSTALLED`.

### 2.5 Розширений `ToolDescriptor`
Поля: `ToolId`, `Name`, `Description`, `Version`, `Category`, `Capabilities`, `RiskLevel` (`A`/`B`/`C`), `Permission`, `InputSchema` (параметри з типом, обов'язковістю, межами/шаблоном), `OutputSchema`, `Enabled`, `TimeoutMs`, `RequiresApproval`, `Platform`, `Availability`, `ActionDescription`, `ExpectedResult`, `Consequences`, `Limits`, а також нові поля готовності: `ProviderId` (типово `nomad.builtin`), `ProviderVersion`, `InputDataTypes`, `OutputDataTypes`, `SupportedFormats`, `RequiredModels`, `SupportsCpu` (типово `true`), `EstimatedRamMb`, `SupportsStreaming`, `SupportsCancellation`, `SupportsTimeout`, `ExecutionMode` (типово `ONESHOT`), `RequiresPhysicalDevice`, `SensitiveResources`, `RequiredPermissions`.

### 2.6 Вбудовані інструменти (11)
| ToolId | Категорія | Ризик | Що робить |
|---|---|---|---|
| `system.info` | System | A | Базова інформація про систему NOMAD (версія, платформа, стан) |
| `system.resources` | System | A | Поточні ресурси (CPU, RAM, ліміти) через наявний `ResourcePolicy` |
| `system.time` | System | A | Поточний час UTC і локальний |
| `nomad.info` | System | A | Інформація про NOMAD (шляхи, конфігурація, можливості) |
| `tools.list` | System | A | Перелік зареєстрованих інструментів (фільтри) |
| `tools.describe` | System | A | Опис інструмента за `toolId` |
| `tools.capabilities` | System | A | Каталог можливостей зі статусами (фільтри `namespace`, `status`) |
| `filesystem.info` | Filesystem | A | Метадані файлу/каталогу в робочій області |
| `filesystem.list` | Filesystem | A | Перелік вмісту каталогу в робочій області |
| `filesystem.read_text` | Filesystem | A | Читання текстового файлу в робочій області (ліміт розміру) |
| `filesystem.write_text` | Filesystem | **B** | Запис текстового файлу в робочій області лише після підтвердження |

- Усі файлові операції обмежені робочою областю `workspace/tools` (типово) через `ToolWorkspace`/`PathGuard`: вихід за межі (`..`, абсолютні шляхи, символи посилань) → `PATH_NOT_ALLOWED` ще до створення заявки; ліміт розміру тексту `maxTextFileSizeBytes` (1 МБ); `maxResultItems` (200) і `maxResultChars` (20 000).

### 2.7 Конвеєр виконання й політика дозволів (`ToolBrokerService.cs`, `ToolPermissionPolicy.cs`)
- Послідовність: запит → брокер увімкнено (`NOMAD_TOOL_BROKER_DISABLED`) → інструмент існує (`TOOL_NOT_FOUND`) → увімкнений (`TOOL_DISABLED`) → доступність (`UNAVAILABLE`) → валідація схеми й `ITool.Validate` (`INVALID_PARAMETERS`) → `Precheck` (перевірка шляху/існування файлу тощо) → перевірка оцінки RAM (`EstimatedRamMb` проти доступної RAM із резервом 20 % → `RESOURCE_LIMIT_EXCEEDED`) → політика → підтвердження → виконання → перевірка результату → аудит → `ToolResult`.
- `ToolPermissionPolicy` (детермінована, без LLM): `ALLOW` для рівня A в межах дозволених категорій; `REQUIRE_APPROVAL` для рівня B (підтвердження через `USER_CONFIRMATION`, `approvalTimeoutSeconds=120`); `REQUIRE_STRONG_APPROVAL`/`DENY` для рівня C. `DENY`: Shell, Network, Browser, Download, Software, Process, GUI, Graphics, IoT; категорії/можливості сприйняття при `allowPerception=false`; інструменти з `SupportsCpu=false` (GPU); будь-який режим, крім `ONESHOT`; наявність `SensitiveResources`; відомі `RequiredPermissions`; `RequiresPhysicalDevice`.
- Підтвердження рівня B: заявка `tool_requests` зі статусом `WAITING_APPROVAL`, прив'язка до `ToolId` + `RequestId` + хешу параметрів, TTL; `ApproveAsync` повторно валідує заявку, параметри й доступність; повторне підтвердження → `APPROVAL_INVALID`, прострочене → `APPROVAL_EXPIRED`, відхилене → `APPROVAL_REJECTED`; `RejectAsync`/`CancelAsync`; зміна параметрів після заявки → нова заявка.
- Виконання: тайм-аут `TimeoutMs` (100…120 000 мс, типово `defaultTimeoutMs=10 000`), скасування (`CancellationToken` → `EXECUTION_CANCELLED`), `SemaphoreSlim` на `maxConcurrentExecutions=2`, окремий семафор запису (одночасний запис файлів не більше 1), перевірка результату (`Result` не `null`, розмір у межах `maxResultChars`), аудит `tool_execution_log` і події `tool.execution_started|succeeded|failed|timeout|cancelled`.

### 2.8 Збереження в SQLite — схема v8 (`NomadDatabase.cs`)
- Міграція `advanced01e-tool-broker`: таблиці `tool_requests` (заявки: `id`, `tool_id`, `request_id`, статус, параметри/хеш, ризик, джерело, час створення/оновлення/завершення, результат/помилка), `tool_approvals` (підтвердження: `request_id`, статус, рівень, TTL, час рішення), `tool_execution_log` (журнал виконань: `tool_id`, `request_id`, статус, тривалість, помилка, джерело, час); нові колонки `task_plan_steps` (`tool_id`, `tool_request_id`, `tool_status` — для ручного виконання кроку через Tool Broker).
- Перед міграцією створюється резервна копія БД `data/backups/nomad-pre-migration-v7-*.db`.
- `ApplyMigration` зроблено ідемпотентним для `ALTER TABLE … ADD COLUMN`: кожен оператор перевіряється через `PRAGMA table_info`, наявні колонки пропускаються із записом у журнал; після цього виставляється `PRAGMA user_version`. Це гарантує безпечний повторний запуск міграції на БД, де частина колонок уже існує.
- Реальна БД `data/nomad.db` (v3) не відкривалася; міграції v4→v8 перевірені на ізольованих коренях (див. BL-66).

### 2.9 Конфігурація (`NomadConfig.cs`, `config/nomad.json`)
```json
"toolBroker": {
  "enabled": true,
  "defaultTimeoutMs": 10000,
  "maxConcurrentExecutions": 2,
  "maxTextFileSizeBytes": 1048576,
  "maxResultItems": 200,
  "requireApprovalForWrites": true,
  "allowShell": false,
  "allowExternalExecutables": false,
  "allowNetwork": false,
  "allowPerception": false,
  "approvalTimeoutSeconds": 120,
  "workspaceDir": "workspace/tools",
  "maxResultChars": 20000
}
```
- Валідація `ToolBrokerConfig`: небезпечні прапорці (`allowShell=true`, `allowExternalExecutables=true`, `allowNetwork=true`, `allowPerception=true`, `requireApprovalForWrites=false`) відхиляються контрольованою помилкою конфігурації `NOMAD_CONFIG_VALIDATION_FAILED`; перевіряються межі тайм-аутів, одночасності, розмірів, шлях робочої області в межах кореня NOMAD. Тест `Config_DangerousToolBrokerFlags_AreRejected_AndDefaultsAreSafe`.

### 2.10 Інтеграція: Orchestrator, Task Planner, CLI, API, WEB
- **Orchestrator**: запит на створення файлу (напр., «Створи файл звіт.txt») маршрутизується в `TOOL_BROKER`; створюється заявка `WAITING_APPROVAL`; відповідь містить `intent="tool_approval_required"`, `warning="confirmation_required"`, опис інструмента `filesystem.write_text`, рівень ризику `B`, `USER_CONFIRMATION`; файл без підтвердження не створюється. Деталі Task Planner у Orchestrator оновлено: кроки не виконуються автоматично; крок із `ToolId` виконується лише вручну через Tool Broker (A — одразу, B — після підтвердження, C — не виконується).
- **Task Planner**: `task_plan_steps` отримали поля `tool_id`, `tool_request_id`, `tool_status`; `CapabilityNote` оновлено («Потрібні інструменти, яких немає в цій версії (не зареєстровані в Tool Broker)…»); автоматичного виконання кроків немає.
- **CLI** (`ChatService.cs`, `ChatTexts.cs`, `CliRenderer.cs`): `/tools list`, `/tools info <tool-id>`, `/tools run <tool-id> [key=value ...]`, `/tools status`, `/tools pending`, `/tools approve <request-id>`, `/tools reject <request-id>`, `/tools cancel <request-id>`, `/tools history`, `/tools enable|disable <tool-id>`, `/tools capabilities [namespace=…] [status=…]`, `/tools providers`; локалізація uk/ru/en; `/tools` описано в `/help`, `nomad.exe --help` і `BuiltInKnowledge`.
- **API** (`NomadApiHost.cs`, `Contracts.cs`) — під наявною авторизацією, лише loopback:
```text
GET  /api/tools/status                      — стан брокера, лічильники, прапорці, ліміти, робоча область
GET  /api/tools                             — перелік інструментів (фільтри категорія/стан/пошук)
GET  /api/tools/{id}                        — опис інструмента
GET  /api/tools/{id}/status                 — статус/доступність інструмента
GET  /api/tools/capabilities                — каталог можливостей (namespace, status, counts)
GET  /api/tools/providers                   — провайдери, їхні інструменти й статуси
GET  /api/tools/history                     — журнал виконань (фільтри)
POST /api/tools/{id}/execute                — виконати інструмент (A — одразу, B — заявка WAITING_APPROVAL)
GET  /api/tool-requests                     — заявки (фільтри статус/інструмент)
GET  /api/tool-requests/pending             — заявки, що очікують підтвердження
GET  /api/tool-requests/{id}                — деталі заявки
POST /api/tool-requests/{id}/approve        — підтвердити (лише WAITING_APPROVAL, параметри не змінилися, TTL діє)
POST /api/tool-requests/{id}/reject         — відхилити
POST /api/tool-requests/{id}/cancel         — скасувати
```
- **WEB** (`web/index.html`): вкладка «Інструменти» — статус брокера, перелік інструментів із категорією/ризиком/статусом, картка виконання з параметрами, заявки на підтвердження (approve/reject/cancel), історія виконань, провайдери, розділ **готовності сприйняття** (`id="tlCapBox"`, функція `renderToolCapabilities`, ключі `tlCap*` в i18n uk/ru/en): каталог можливостей зі статусами (PLANNED/…), простори імен, чутливі дозволи, провайдери; локальні ресурси, без CDN, вивід через `textContent`/`value` (без `innerHTML`).
- **Діагностика й журналювання**: `/status` і `/api/info` містять компонент `toolBroker` (статус `READY`/`DISABLED`, лічильники, прапорці, шляхи), команду `/tools` у переліку CLI-команд; журнал (`LogSource="tool-broker"`) пише події реєстрації, заявок, підтверджень, виконань, відмов із метаданими (ідентифікатори, статуси, тривалість, код помилки) без чутливого вмісту й секретів.

---

## 3. Створені та змінені файли (стисло; повний перелік — `docs/MODIFIED_FILES.md`)

**Створені в цій сесії (продовження 01E):** `src/Nomad.Chat/Tools/PerceptionContracts.cs`, `src/Nomad.Chat/Tools/CapabilityTools.cs`; `tests/Nomad.Tests/ToolBrokerTests.cs`, `tests/Nomad.Tests/PerceptionTests.cs`; `docs/TOOL_BROKER.md`; архівні копії `docs/REPORT-ADVANCED-01D.md`, `docs/TEST_RESULTS-ADVANCED-01D.md`, `docs/MODIFIED_FILES-ADVANCED-01D.md`.
**Змінені в цій сесії:** `src/Nomad.Chat/Tools/ToolBrokerService.cs`, `ToolContracts.cs`, `ToolPermissionPolicy.cs`, `ToolRegistry.cs`, `ToolTexts.cs`, `SystemTools.cs`; `src/Nomad.Api/NomadApiHost.cs`, `Contracts.cs`; `src/Nomad.Chat/ChatService.cs`, `ChatContracts.cs`, `Orchestrator.cs`, `TaskPlannerService.cs`, `InfoCatalog.cs`; `src/Nomad.Cli/CliRenderer.cs`; `src/Nomad.Core/Configuration/NomadConfig.cs`, `src/Nomad.Core/Storage/NomadDatabase.cs`; `config/nomad.json`; `tests/Nomad.Tests/ApiIntegrationTests.cs`, `DatabaseTests.cs`, `MemorySuggestionsTests.cs`, `OrchestratorTests.cs`, `TaskPlannerTests.cs`; `web/index.html`; документація (`docs/REPORT.md`, `TEST_RESULTS.md`, `MODIFIED_FILES.md`, `NOMAD_DEV_LOG.md`, `ERRORS-DEV.md`, `ERRORS.md`, `BACKLOG.md`); portable `app/` перепубліковано.
**Наявні до продовження (частина ADVANCED-01E, створені в попередній частині етапу, у цій сесії не змінювалися):** `src/Nomad.Chat/Tools/FilesystemTools.cs`, `ToolApprovalService.cs`, `ToolAuditService.cs`, `ToolValidator.cs`, `ToolWorkspace.cs`; коди `NOMAD_TOOL_*` у `NomadError.cs`; базові контракти й міграція v8.

---

## 4. Звіт за формою §37 ТЗ

```text
Stage: ADVANCED-01E — TOOL BROKER FOUNDATION (+ доповнення: Perception, Audio, Video & Computer Vision Readiness)
Name: Tool Broker Foundation
Status: IMPLEMENTED / READY FOR ACCEPTANCE (рішення про приймання — за власником проєкту)
Build: 0 попереджень, 0 помилок (dotnet build Nomad.slnx -c Release, .NET SDK 10.0.405, runtime 10.0.16; portable app/ — 356 файлів, 122 348 040 байт)
Tests: 180/180 passed, 0 failed, 0 skipped (4 хв 46 с); 154 наявних + 26 нових (ToolBrokerTests — 18 [Fact], PerceptionTests — 8 [Fact]); API/WEB smoke 33/33; CLI-smoke /tools — exit 0
Implemented: єдиний Tool Broker (реєстр, категорії, політика, підтвердження, виконання, аудит, робоча область); каталог можливостей; контракти медіаданих і сприйняття; провайдерна архітектура; розширений ToolDescriptor; 11 вбудованих інструментів; SQLite v8; WEB/CLI/API; інтеграція Orchestrator і Task Planner; централізоване журналювання без чутливого вмісту
Built-in Tools: 11 — system.info, system.resources, system.time, nomad.info, tools.list, tools.describe, tools.capabilities, filesystem.info, filesystem.list, filesystem.read_text (рівень A), filesystem.write_text (рівень B, підтвердження)
Database Migration: v7 → v8 «advanced01e-tool-broker»: таблиці tool_requests, tool_approvals, tool_execution_log; нові колонки task_plan_steps; резервна копія nomad-pre-migration-v7-*.db; ідемпотентні ADD COLUMN; перевірено на ізольованих БД (реальна data/nomad.db v3 не відкривалася)
WEB: вкладка «Інструменти» + розділ готовності сприйняття (tlCapBox, i18n uk/ru/en, без innerHTML/CDN); візуальний браузерний прогін — NOT VERIFIED (перевірено HTML/JS, i18n, API-сценаріями)
CLI: /tools [list|info|run|status|pending|approve|reject|cancel|history|enable|disable|capabilities|providers]; CLI-smoke exit 0
API: /api/tools/status|capabilities|providers|history, /api/tools, /api/tools/{id}, /api/tools/{id}/status, POST /api/tools/{id}/execute, /api/tool-requests*, approve/reject/cancel; під наявною авторизацією, loopback
Orchestrator Integration: запит «створи файл …» → маршрут TOOL_BROKER, tool_approval_required, confirmation_required, заявка WAITING_APPROVAL, файл не створюється без підтвердження
Task Planner Integration: нові колонки task_plan_steps (tool_id, tool_request_id, tool_status); крок із ToolId виконується лише вручну через Tool Broker; автоматичне виконання — NOT IMPLEMENTED (BL-68)
Permission: окремі чутливі дозволи (microphone, camera, audio.record, video.record, photo.capture, face.detect, face.recognize, audio.store, video.store, external.transfer); політика DENY для рівня C, shell/network/software/process/GUI/IoT, сприйняття (allowPerception=false), GPU (SupportsCpu=false), не-ONESHOT, RequiredPermissions, RequiresPhysicalDevice
Approval: рівень B — заявка WAITING_APPROVAL, прив'язка ToolId+RequestId+хеш параметрів, TTL 120 с, повторна валідація в ApproveAsync; APPROVAL_REQUIRED / APPROVAL_INVALID / APPROVAL_EXPIRED / APPROVAL_REJECTED; рівень C — DENY
Filesystem Tests: traversal і абсолютні шляхи поза робочою областю → PATH_NOT_ALLOWED до підтвердження; запис лише в workspace/tools; overwrite=false → FILE_ALREADY_EXISTS; overwrite=true → нова заявка й нове підтвердження; ліміт розміру 1 МБ; читання/список/метадані в межах області
Portable Mode: app/ перепубліковано (self-contained win-x64): 356 файлів, 122 348 040 байт; smoke на ізольованому корені .tmp-smoke-01e (порт 8515, ai.defaultMode=BASIC); nomad.exe --help містить /tools
CPU-only: так; без GPU, без OpenCV/TensorFlow/ONNX/FFmpeg/whisper.cpp/Vosk/Piper, без нових обов'язкових зовнішніх залежностей; мікрофон/камера не відкриваються; фонового моніторингу немає
Resource Limits: CPU ≤ 50 %, резерв RAM ≥ 20 % (наявний ResourcePolicy); перевірка EstimatedRamMb → RESOURCE_LIMIT_EXCEEDED; тайм-аут 100…120 000 мс; maxConcurrentExecutions=2 + окремий write-gate; maxResultItems=200, maxResultChars=20000, maxTextFileSizeBytes=1 МБ
Modified Files: див. docs/MODIFIED_FILES.md (config/nomad.json; NomadConfig.cs; NomadDatabase.cs; NomadApiHost.cs; Contracts.cs; ChatService.cs; ChatContracts.cs; Orchestrator.cs; TaskPlannerService.cs; InfoCatalog.cs; CliRenderer.cs; Tools/{ToolBrokerService,ToolContracts,ToolPermissionPolicy,ToolRegistry,ToolTexts,SystemTools}.cs; web/index.html; tests/{ApiIntegrationTests,DatabaseTests,MemorySuggestionsTests,OrchestratorTests,TaskPlannerTests}.cs; docs/*; BACKLOG.md)
Created Files: src/Nomad.Chat/Tools/PerceptionContracts.cs; src/Nomad.Chat/Tools/CapabilityTools.cs; tests/Nomad.Tests/ToolBrokerTests.cs; tests/Nomad.Tests/PerceptionTests.cs; docs/TOOL_BROKER.md; docs/REPORT-ADVANCED-01D.md, docs/TEST_RESULTS-ADVANCED-01D.md, docs/MODIFIED_FILES-ADVANCED-01D.md (архів); раніше в межах 01E створені FilesystemTools.cs, ToolApprovalService.cs, ToolAuditService.cs, ToolValidator.cs, ToolWorkspace.cs
Known Issues: реальні двигуни сприйняття й пристрої не реалізовано (BL-64); BATCH/STREAMING/SESSION/EVENT_DRIVEN заборонені політикою (BL-65); реальна БД лишається v3 (BL-66); візуальний браузерний прогін WEB не виконувався (BL-67); Task Planner не виконує кроки автоматично, виконавці рівня C відсутні (BL-68)
Backlog: BL-64…BL-68 (нові); BL-45 закрито в ADVANCED-01E; BL-54/BL-60 (реальна БД v3 → v8), BL-67 розширює BL-30/BL-32/BL-59
Backup: C:\NOMAD AI CHAT\BACKUPS\ADVANCED-01E-PRE-20261221-1043 (188 файлів, 5 101 474 байт)
Recommended Next Stage: ADVANCED-01F: FILESYSTEM & ARCHIVES — розширення файлових інструментів (пошук, редагування, копіювання/переміщення, видалення з окремим підтвердженням), архіви (archive.read/extract/create з ArchiveGuard), інтеграція з робочою областю й політикою рівнів, за потреби — перший реальний провайдер сприйняття (аудіо/мовлення) як окремий етап із власними дозволами
```

---

## 5. Критерії приймання (§35 ТЗ і доповнення)

| Критерій | Стан |
|---|---|
| Реєстр інструментів із категоріями (у т.ч. Audio, Speech, Camera, Vision, Video, Perception, Media, MachineLearning, Device) | [x] 13 категорій, `ToolRegistry`, тест |
| Каталог можливостей із просторами імен і статусами | [x] 74 визначення, 17 просторів імен, `PLANNED/REGISTERED/PROVIDER_INSTALLED/AVAILABLE/ACTIVE/BLOCKED`, `Evaluate`, тести |
| Контракти медіаданих і сприйняття (14 типів даних, режими, події, ресурсні посилання) | [x] `PerceptionContracts.cs`, тест `Contracts_DataTypes_ExecutionModes_Events_AndResourceReferences_AreComplete` |
| Провайдерна архітектура (взаємозамінні, жоден не обов'язковий) | [x] `IToolProvider`/`IToolProviderRegistry`, `nomad.builtin` завжди присутній, атомарна реєстрація, тестовий провайдер |
| Розширений `ToolDescriptor` | [x] поля провайдера, типів даних, CPU, оцінки RAM, режимів, чутливих ресурсів, фізичного пристрою |
| Виконання інструментів рівня A з аудитом | [x] 10 вбудованих інструментів, `tool_execution_log`, тест |
| Рівень B лише після підтвердження | [x] `filesystem.write_text`: заявка → approve → виконання; повторне підтвердження/зміна параметрів/TTL/відхилення/скасування — тести |
| Рівень C і небезпечні категорії заборонені (DENY) | [x] shell/network/browser/download/software/process/GUI/Graphics/IoT, сприйняття, GPU, не-ONESHOT, чутливі ресурси — тест політики |
| Окремі чутливі дозволи | [x] 10 ресурсів, `allowPerception=false`, політика DENY без зміни глобальних прапорців, тест |
| Захист файлової системи | [x] traversal/абсолютні шляхи поза областю → `PATH_NOT_ALLOWED`, запис лише в workspace, ліміти, тести |
| Обмеження ресурсів (CPU-only, RAM-резерв, тайм-аут, одночасність) | [x] перевірка `EstimatedRamMb`, тайм-аут, скасування, семафори; тести |
| Відсутність обов'язкових зовнішніх залежностей | [x] 11 вбудованих інструментів працюють у порожньому каталозі; жодних OpenCV/TensorFlow/ONNX/FFmpeg/whisper.cpp/Vosk/Piper; мікрофон/камера не відкриваються; тест |
| Централізоване журналювання без чутливого вмісту | [x] `tool_execution_log` + журнал подій із метаданими, без параметрів-секретів і вмісту файлів |
| SQLite v8 із резервною копією | [x] міграція `advanced01e-tool-broker`, `nomad-pre-migration-v7-*.db`, ідемпотентні ADD COLUMN, тести |
| API | [x] 16 маршрутів `/api/tools*`, `/api/tool-requests*`, smoke і тести |
| CLI | [x] `/tools …` (14 підкоманд), smoke exit 0 |
| WEB | [x] вкладка «Інструменти» + `tlCapBox`, i18n uk/ru/en, без `innerHTML`/CDN, тест (без візуального прогону — BL-67) |
| Orchestrator | [x] маршрут `TOOL_BROKER`, `tool_approval_required`, `confirmation_required`, заявка `WAITING_APPROVAL`, тести |
| Task Planner | [x] колонки `tool_id`/`tool_request_id`/`tool_status`, ручний запуск кроку, оновлені формулювання, тести |
| Документація розширення (`docs/TOOL_BROKER.md`) | [x] архітектура, конвеєр, дозволи, CLI/API, коди, як додати інструмент/провайдера, точки розширення сприйняття |
| Пройдено регресійні тести | [x] 180/180 (154 наявних не зламані після оновлення очікувань, 26 нових) |
| Оновлено документацію | [x] `REPORT.md`, `TEST_RESULTS.md`, `MODIFIED_FILES.md`, `NOMAD_DEV_LOG.md`, `ERRORS-DEV.md`, `ERRORS.md`, `BACKLOG.md`, `TOOL_BROKER.md` |
| Оновлено портативну збірку | [x] `app/` 356 файлів, 122 348 040 байт; smoke на ізольованому корені |
| Реальна БД і локальний конфіг не змінювалися | [x] `data/nomad.db` (v3, 413 696 байт) і `config/nomad.local.json` не відкривалися |

**Підсумковий статус:** **READY FOR ACCEPTANCE** (реалізовано, перевірено, задокументовано; некритичні залишки — `BACKLOG.md`; рішення про приймання — за власником проєкту).

---

## 6. Обмеження та відомі особливості

1. Реальні двигуни сприйняття (аудіо, мовлення, камера, комп'ютерний зір, відео, ML-інференс) не реалізовано: є контракти, категорії, каталог можливостей (`PLANNED`), чутливі дозволи й провайдерна архітектура; жодних зовнішніх бібліотек і пристроїв не підключалося (BL-64).
2. Режими `BATCH`, `STREAMING`, `SESSION`, `EVENT_DRIVEN`, потоки й події сприйняття задекларовано контрактами, але політика 01E дозволяє лише `ONESHOT`; фонового прослуховування/моніторингу немає (BL-65).
3. Рівень C і небезпечні категорії (shell, мережа, браузер, завантаження, встановлення програм, процеси, GUI, графіка/GPU, IoT) свідомо заборонені політикою; виконавців для них немає (BL-68).
4. Реальна БД `data/nomad.db` лишається v3; міграції v4→v8 виконаються під час наступного запуску NOMAD (з автоматичним резервним копіюванням); на робочій БД вони не запускалися (BL-66).
5. Візуальний браузерний прогін WEB-панелі «Інструменти» й розділу готовності сприйняття не виконувався: перевірено HTML/JS, i18n-паритет, відсутність `innerHTML`/CDN, наявність елементів і API-сценаріями (BL-67).
6. Task Planner не виконує кроки автоматично: крок із `ToolId` виконується лише вручну через Tool Broker; наступні файлові інструменти (пошук, редагування, копіювання/переміщення, видалення, архіви) не реалізовані (BL-68).
7. Процесна примітка: `tools/build-portable.ps1` не запускався через `ExecutionPolicy=Restricted` — `app/` перепубліковано прямою командою `dotnet publish src/Nomad.Cli/Nomad.Cli.csproj -c Release -r win-x64 --self-contained true -o app` (як у 01C/01D).
8. Тести й smoke виконувалися на ізольованих тимчасових коренях; тимчасовий корінь `.tmp-smoke-01e` видалено після перевірок, залишкових процесів `nomad.exe`/`llama-server.exe` немає.

---

## 7. Відкриті питання BACKLOG

BL-64 (реальні двигуни сприйняття й пристрої не реалізовано), BL-65 (режими BATCH/STREAMING/SESSION/EVENT_DRIVEN і події — контракти без виконання), BL-66 (реальна БД лишається v3; міграції v4→v8 на робочій БД не запускалися), BL-67 (візуальний браузерний прогін WEB-панелі «Інструменти»), BL-68 (наступні файлові інструменти, архіви, виконавці рівня C, автоматичне виконання кроків Task Planner). Закрито BL-45 (Tool Broker реалізовано в межах фундаменту). Деталі — `BACKLOG.md`. Помилки розробки етапу — `docs/ERRORS-DEV.md` (DEV-153…DEV-158: неідемпотентна міграція `ADD COLUMN`; код простроченого підтвердження; неатомарна реєстрація провайдера; застарілі формулювання «Tool Broker не реалізовано»; оновлення 9 наявних тестів; семантика лічильників `PLANNED`). Очікувані відмови — `docs/ERRORS.md` (розділ ADVANCED-01E).

---

## 8. Рекомендований наступний етап

**ADVANCED-01F: FILESYSTEM & ARCHIVES** — розширення файлових інструментів у межах тієї самої політики й робочої області: пошук, редагування, копіювання/переміщення, видалення з окремим підтвердженням; архіви (`archive.read`/`archive.extract`/`archive.create` із `ArchiveGuard` і захистом від zip-slip); за потреби — перший реальний провайдер сприйняття (аудіо/мовлення) як окремий етап із власними дозволами й тестами.

---

## STABILIZATION-01 (2026-12-22) — Runtime, WEB Interface & Response Routing Repair

Коротко: етап **STABILIZATION-01** виконано; статус **IMPLEMENTED / READY FOR ACCEPTANCE**. Повний звіт — `docs/STABILIZATION-01.md`; результати — `docs/TEST_RESULTS.md`; файли — `docs/MODIFIED_FILES.md`; браузер — `docs/WEB_BROWSER_TEST.md`; маршрутизація — `docs/RESPONSE_ROUTING.md`; журнал — `docs/NOMAD_DEV_LOG.md`; помилки — `docs/ERRORS-DEV.md`, `docs/ERRORS.md`; залишки — `BACKLOG.md` (BL-69…BL-73).

- PRE-копія: `G:\NOMAD AI CHAT\BACKUPS\STABILIZATION-01-PRE-20261222-0034\` (218 файлів, 6 636 391 байт без стиснення, архів 1 606 253 байт, SHA-256 `c94e07b6…`).
- Виправлено: синтаксична помилка JS у `web\index.html` (бракувало ком після `tlCapSub` в uk/ru/en), через яку не ініціалізувався WEB; повільні/LLM-залежні швидкі відповіді (детерміновані інтенти, реальні реєстри/стан, лінивий знімок); тихе закриття `Start.bat`/`Start-Dev.bat` (перевірки, повідомлення, журнали, `pause` при подвійному кліку, пошук `dotnet`); прибрано автовідкриття браузера; додано діагностику `[request]` (Request ID, джерело, маршрут, причина, LLM, час, статус — без тексту й секретів); WAL + постійний потік журналу; у циклі 1 — `filesystem.mkdir` у чистій робочій області (`FilesystemMkdirTool.Precheck`).
- Перевірено: Release 0/0; тести **193/193** (0 failed, 0 skipped); portable `app\` 356 файлів, 122 694 948 байт; `Start.bat` і `Start-Dev.bat` (звичайний запуск, помилки, кириличний шлях із пробілами, інший cwd); реальний браузер (9 вкладок, 2 чати, історія, reload, Console/Network); CLI 20 сценаріїв + EOF (самодіалог **NOT REPRODUCED**); реальна LLM `qwen2.5-0.5b-instruct` (ліниве завантаження, один сервер, 11,07 с / 0,565 с, `/exit` зупиняє все).
- Робоча БД: після інциденту (мимовільна міграція v8→v9 під час первинного огляду) відновлена з `data\backups\nomad-pre-migration-v8-20261222-014839.db` до v8 (1 розмова, 2 повідомлення, 21 документ KB, 8 чернеток пам'яті); `config\nomad.local.json` не змінювався. Реальні шляхи в локальному конфізі застарілі (BL-71).
- Попередні дефекти: закрито BL-09, BL-21, BL-30 (а також BL-32, BL-67 — браузерна перевірка). Нові залишки: BL-69 (сирий JSON у CLI Tool Broker), BL-70 (авто-назва явно створеної розмови), BL-71 (шляхи в локальному конфізі), BL-72 (артефакти 01F/схема v9 уже в PRE-копії), BL-73 (тихий no-op порожнього введення WEB). Критичних залишків немає. Наступний етап (ADVANCED-01F) не розпочинався.

---

## STABILIZATION-01.1 (2026-12-24) — перевірка BL-69/70/71/72/73, конфігурації, міграції, лаунчерів і браузера

Коротко: етап **STABILIZATION-01.1** перевірено; статус **IMPLEMENTED / READY FOR ACCEPTANCE** (рішення за власником). Повний звіт — `docs/STABILIZATION-01.1.md`; докази — `.tmp-stab011\*.json`; помилки/спостереження — `docs/ERRORS-DEV.md` (DEV-168), `docs/ERRORS.md`.

- PRE-копія: `G:\NOMAD AI CHAT\BACKUPS\STABILIZATION-01.1-PRE-20261224-1018\` (586 файлів, 129 706 747 Б без стиснення, архів 54 478 152 Б, SHA-256 `9407141c…`; `nomad.db` SHA-256 `d5e9efd4…`, sidecars `-wal` 0 Б / `-shm` 32 768 Б; включає `app/`).
- **BL-69 закрито перевіркою:** запит/підтвердження/результат/відхилення Tool Broker читабельні українською без сирого/pretty JSON у API, CLI (6/6) і WEB; структура API (`tool`, `approval.parameters`, `requestId`) збережена; підтверджена папка створюється, відхилена — ні.
- **BL-70 закрито перевіркою:** явно створена порожня розмова отримує авто-назву після першого повідомлення (API/CLI/WEB, після reload і перезапуску сервера); ручні назви й назви при створенні не перезаписуються.
- **BL-73 закрито перевіркою:** порожній/пробільний ввід у WEB (Enter і кнопка, uk/ru/en) показує локалізоване повідомлення, 0 POST `/api/messages`, 0 нових повідомлень; подвійний клік дає одну відправку.
- **BL-71:** поточний `config\nomad.local.json` (виправлений напередодні в BI 2.1 FIX, 24.12 09:31; ідентичний PRE) уже без старих неіснуючих шляхів: `D:\AI`, відносний `..\NOMAD-DEV-RUNTIME\llama.cpp\b13368-cpu-x64`, EmbeddingGemma 2. На ізольованих копіях: LLM READY (20 GGUF, 19 COMPATIBLE), embeddings dim 768, runtime `1.2.0-dev (build 13368)`. Відсутність runtime/моделей → чесний `NOT CONFIGURED` без фальшивої сумісності й без вигадування. Ліниве завантаження, один сервер, повторне використання, швидкі відповіді без LLM, stop/start — PASS. Реальна LLM: `qwen2.5-0.5b-instruct` (механіка PASS, якість слабка: повтор питання / «Франция») відкинуто; наступний наявний `Qwen3.5-0.8B-Q4_K_M` (вручну, MANUAL) — зв'язна українська відповідь, «Столиця Франції — Париж.», 15,26 с / 4,53 с, той самий pid; якість помірна. Код не прив'язаний до моделі; автовибір не додавався.
- **BL-72:** артефакти ADVANCED-01F (`FilesystemEngineTools`, `FilesystemEngineCore`, `ArchiveEngine`, `ArchiveTools`, `PerceptionContracts`) і міграція v9 (`advanced01f-filesystem-archive`, `tool_trash`) уже були в PRE/дереві — не видалялися, не дописувалися, 01F не розпочинався; BL-72 лишається на рішення власника/архітектора. Міграція v8→v9 на ізольованій копії v8-БД — 10/10 PASS (вміст збережено, digest `1c5ab6ed32c1…`, авто-бекап v8 валідний, відкат можливий).
- Перевірки: Release build 0/0; тести **229/229** (0 failed, 0 skipped, 1 м 46 с); `app\` — 355 файлів, ідентичні PRE, перепублікація не потрібна; `Start.bat`/`Start-Dev.bat` (URL, без автовідкриття браузера, `/exit` → rc 0, порт вільний; повторний `Start.bat` коректно відмовляє `NOMAD_API_PORT_IN_USE` без дубля; кириличний шлях із пробілами — PASS); реальний браузер (9 вкладок, uk/ru/en, чат/назви/історія/reload, порожній ввід, подвійний клік, `/exit` лише підказка, помилка API, переклад `local-llm`, KB, чернетка пам'яті, план, Tool Broker; Console 0 помилок, Network без ≥400).
- Незмінні файли: робоча `data\nomad.db` (v9, 716 800 Б, SHA-256 `d5e9efd4…`, `-wal` 0 Б, `-shm` 32 768 Б) і `config\nomad.local.json` (SHA-256 `c7f4aaeb…`) — ідентичні PRE; код/тести/конфіг/БД цією сесією не редагувалися; залишкових процесів/портів немає.
