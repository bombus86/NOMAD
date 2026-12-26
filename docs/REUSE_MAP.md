# REUSE_MAP — карта повторного використання старого NOMAD AI

**Завдання:** NOMAD TRANSITION-01 · оцінка компонентів старого NOMAD (v2.4.0)
**Оригінал:** `D:\NOMAD AI CHAT\NOMAD AI\`
**Цільова редакція вимог:** NOMAD ВІ 2.1 (`00_MASTER_NOMAD_VI_TZ.md`, `01_NOMAD_CHAT_TZ.md`, `02_NOMAD_AI_TZ.md`, `04_ROADMAP_AND_DEPENDENCIES.md`, `revisions/R00`, `R01`)

## Категорії

| Категорія | Значення |
|---|---|
| **REUSE** | можна використати без суттєвих змін (можливо, з дрібними доробками в межах нового модуля) |
| **ADAPT** | код/підхід придатний після адаптації під контракти та структуру 2.1 |
| **REPLACE** | доцільніше реалізувати заново або не переносити |
| **UNKNOWN** | недостатньо інформації для висновку |
| **NOT IMPLEMENTED** | у старому NOMAD відсутнє, але потрібне у 2.1 |

---

## 1. Загальна архітектура та ядро

| Компонент | Початкове розташування | Категорія | Рекомендація / примітка |
|---|---|---|---|
| Модульний моноліт .NET 10, один процес, одна БД | `Nomad.slnx`, `src/*` | **ADAPT** | Зберегти підхід «модульний моноліт + API-first», але розділити проєкт на спільне ядро, NOMAD CHAT, NOMAD AI, API, інструменти (див. `MIGRATION_PLAN.md`) |
| Portable root discovery, відносні шляхи | `src/Nomad.Core/NomadPaths.cs`, `nomad.root` | **REUSE** | Root від каталогу програми / `NOMAD_ROOT`, маркер `nomad.root`; у `src/` немає hardcoded шляхів. Додати профілі ОС/архітектури |
| Ідентичність кореня проєкту | `src/Nomad.Core/RootIdentity.cs`, `nomad.identity.json` | **ADAPT** | Прив'язати до ідентичності/self-model 2.1, прибрати залежність від старих ID |
| Конфігурація (merge `nomad.json` + `nomad.local.json`) | `src/Nomad.Core/Configuration/NomadConfig.cs` | **ADAPT** | Додати валідацію з єдиною моделлю помилок, окремі мови UI/повідомлення/відповіді, режими AUTO/BASIC/MANUAL, профіль LOW_RESOURCE; прибрати «тихе» перекриття `models.directories` |
| Composition root `NomadServices.Build()` | `src/Nomad.App/AppHost.cs` | **ADAPT** | Концепцію зберегти; перебудувати wiring під нові модулі, прибрати dev-governance залежності (Gateway, Governance, InfoCatalog) з runtime |
| SQLite-сховище та репозиторії | `src/Nomad.Core/Storage/NomadDatabase.cs`, `Repositories.cs`, `Records.cs` | **ADAPT** | Потрібні версійні міграції (`user_version` або таблиця версій), бекап перед міграцією, політика WAL, нові сутності 2.1; поточний ad-hoc `MigrateMemories()` недостатній |
| Логування (файл + БД + редагування секретів) | `src/Nomad.Core/Logging/NomadLog.cs`, `data/logs/*.log`, таблиця `logs` | **ADAPT** | Ядро логування придатне; додати обов'язкові `NOMAD_DEV_LOG.md`, `ERRORS.md`, `ERRORS-DEV.md`, шаблони подій і ротацію |
| Облік ресурсів: диск 10 GiB, CPU ≤50 %, RAM ≥20 % | `src/Nomad.Core/Platform/DiskSpaceGuard.cs`, `ResourceGuard.cs`, `HardwareProfile.cs` | **ADAPT** | Цінні перевірені рішення; узгодити з політикою 2.1 (адаптивні threads/context/batch/KV, `LOW_RESOURCE`, відмова від запуску моделі без циклів повтору) |
| Захисні утиліти (path traversal, zip-slip/bomb, prompt injection) | `src/Nomad.Core/Security/PathGuard.cs`, `ArchiveGuard.cs`, `PromptGuard.cs` | **REUSE** | Самодостатні, переносяться майже без змін у спільне ядро безпеки |
| Політика команд і підтверджень | `src/Nomad.Core/Security/CommandPolicy.cs`, `ConfirmationStore.cs` | **ADAPT** | Основа для Tool Broker 2.1 (рівні L0–L4, typed-операції, allowlist, dry-run, audit) |

---

## 2. NOMAD CHAT

| Компонент | Початкове розташування | Категорія | Рекомендація / примітка |
|---|---|---|---|
| WEB/PWA-клієнт | `web/index.html`, `web/app.js`, `web/styles.css`, `web/sw.js`, `web/manifest.webmanifest` | **ADAPT** | UI/UX та структуру зберегти; перевести на нові контракти API, режими AUTO/BASIC/MANUAL, мови UA/RU/EN, статус моделі, вкладення, пошук історії |
| CLI (shell, меню, команди) | `src/Nomad.App/Cli/Shell.cs`, `Menu.cs`, `Commands.cs`, `HelpText.cs`, `ShellCommands*.cs` | **ADAPT** | Потрібен набір команд 2.1: `chat`, `new`, `history`, `search`, `wiki`, `faq`, `translate`, `models`, `mode`, `status`, `help`, `info`, `exit`; парсер не передає невідому команду в shell |
| Оркестратор чату | `src/Nomad.Core/Chat/ChatOrchestrator.cs` | **ADAPT** | Розділити: логіка сесій/повідомлень/вкладень → CHAT-сервіс; маршрутизація/модель/контекст → NOMAD AI. Поточна змішана відповідальність суперечить 2.1 §2.2–2.3 |
| Контракти чату й режими | `src/Nomad.Core/Chat/ChatContracts.cs` | **ADAPT** | Замінити `Auto/Basic/Fast/Deep/Vision` на `AUTO/BASIC/MANUAL` (внутрішні Fast/Deep/Vision можуть лишитися деталями AI) |
| BASIC-режим без LLM | `src/Nomad.Core/Chat/BasicChat.cs` | **ADAPT** | Цінна детермінована логіка (час, диск, залізо, арифметика, файли, черга); відокремити від UI та підключити до CHAT/AI за новими контрактами |
| FAQ | `src/Nomad.Core/Faq/FaqEngine.cs`, `data/faq/faq.json` | **ADAPT** | Перевести на сутність `faq_entries` (категорії, ключові слова, варіанти формулювань, джерело, мова, статус перевірки); пошук без LLM зберегти |
| Wiki | `src/Nomad.Core/Wiki/WikiEngine.cs`, `data/wiki/{uk,ru,en}/*.md` | **ADAPT** | Додати версіонування/відкат, метадані (джерело, дата, версія, статус перевірки), перехресні посилання; зберегти відкриття статей без LLM |
| Переклад і визначення мови | `src/Nomad.Core/Language/NomadTranslator.cs`, `NomadLanguageDetector.cs`, `src/Nomad.Core/Text/NomadLexicon.cs`, `TextNormalizer.cs` | **ADAPT** | Потрібна явна дія/команда `translate`, вибір цільової мови, збереження оригіналу, чесне зазначення, чи використано модель |
| Вкладення та файли | `src/Nomad.Core/Chat/AttachmentReader.cs`, `src/Nomad.Core/Files/FileManager.cs` | **ADAPT** | Зберегти читання TXT/документів і кошик; узгодити з сутністю `attachments` і лімітами |
| Чернетки пам'яті | `src/Nomad.Core/Memory/MemoryDraftExtractor.cs`, `MemoryDraftService.cs`, `MemoryDraftModels.cs` | **ADAPT** | Довести до моделі 2.1: `DRAFT/CONFIRMED/REJECTED/SUPERSEDED`, чутливість, scope, перегляд/редагування/експорт/видалення |
| Історія діалогів | таблиці `sessions`, `messages`, `messages_fts` (`NomadDatabase.cs`) | **ADAPT** | Зберегти; додати спільну сесію WEB↔CLI через API/сховище, версійні міграції |

---

## 3. NOMAD AI

| Компонент | Початкове розташування | Категорія | Рекомендація / примітка |
|---|---|---|---|
| Маршрутизація (Conductor) | `src/Nomad.Core/Chat/Conductor.cs`, `IntentClassifier.cs` | **ADAPT** | Детермінований підхід зберегти; реалізувати порядок 2.1 §6.4 (команда → точний FAQ → Wiki/KB → локальна LLM → зовнішній API лише з дозволу → пояснення недоступності) і режим MANUAL |
| Реєстр і вибір моделей | `src/Nomad.Core/Models/ModelRegistry.cs`, `ModelSelector.cs`, `AdaptiveModelManager.cs`, `ModelInfo.cs` | **ADAPT** | Додати профілі моделей 2.1: формат, tokenizer, runtime, квант, контекст, RAM estimate, CPU threads, мови, функції, статус перевірки; одна активна модель на слабкому ПК |
| Читання GGUF-метаданих | `src/Nomad.Core/Models/GgufReader.cs` | **REUSE** | Самодостатній парсер; перенести в модельний менеджер |
| Локальний LLM-рушій | `src/Nomad.Engines/Llm/LlamaChatEngine.cs`, `LlamaServerManager.cs` | **ADAPT** | Зберегти `llama-server` як дочірній процес (ізоляція, контроль RAM); додати контрольоване завершення/перемикання моделей, timeout, cancellation |
| Зовнішні LLM-провайдери | `src/Nomad.Core/External/ExternalChatClient.cs` | **ADAPT** | Лише за явного налаштування (типово вимкнено); додати політику 2.1 §11: 400/401/402/403 — без автоповтору, 429 — Retry-After + 1–2 спроби + circuit breaker, 5xx/мережа — backoff, cancel зупиняє повтори |
| Інструменти агента | `src/Nomad.Core/Agent/AgentTools.cs`, `AgentOrchestrator.cs` | **ADAPT** | Основа для Tool Broker: ID, опис, schema аргументів, permissions, timeout, resource limits, cancellation, dry-run, audit event; заборонити довільний shell-рядок від моделі |
| Зовнішній агентний шлюз (OpenCode/MCP) | `src/Nomad.Core/Agent/ExternalAgentGateway.cs`, `GatewayExecutionPolicy.cs`, `src/Nomad.App/ExternalAgentCli.cs` | **REPLACE** | Не є компонентом runtime NOMAD за 2.1 (сторонні ШІ-розробники — інструменти розробки). Не переносити в продукт |
| Governance/облік учасників | `src/Nomad.Core/Governance/*`, `src/Nomad.App/GovernanceCli.cs`, `governance/`, `NOMAD-LOG.ps1` | **REPLACE** | Система контролю розробки, не продукт; 2.1 вимагає лише журналів `NOMAD_DEV_LOG.md` / `ERRORS.md` / `ERRORS-DEV.md` |
| ASR / OCR / Vision / аудіо | `src/Nomad.Engines/Asr/*`, `Ocr/*`, `Audio/*`, `src/Nomad.Core/Audio/*`, `Media/*` | **UNKNOWN** (для ранніх ревізій — поза обсягом) | 2.1 §2.5 прямо виносить голос, ASR/TTS, повний OCR/Vision за межі FOUNDATION/MINIMAL; залишити в архіві як джерело для FULL/ADVANCED, не переносити зараз |

---

## 4. API

| Компонент | Початкове розташування | Категорія | Рекомендація / примітка |
|---|---|---|---|
| HTTP API (REST + SSE + OpenAPI) | `src/Nomad.App/Api/ApiServer.cs` | **ADAPT** | Зберегти підхід (Minimal API, `/api/v1/*`, SSE, OpenAPI, токен для non-loopback, `127.0.0.1:8420`, `allowLan=false`); контракти переробити під 2.1, додати єдину модель помилок і `health/status` з версією/платформою/компонентами |
| OpenAPI-документ | `src/Nomad.App/Api/OpenApiDoc.cs` | **ADAPT** | Оновити під нові контракти |
| Автентифікація токенами | `config/nomad.json` (`api.authToken`, `adminToken`), `ApiServer.cs` | **ADAPT** | Схему токенів зберегти; локальний overlay генерувати заново, не переносити старі токени |

---

## 5. База даних і пам'ять

| Компонент | Початкове розташування | Категорія | Рекомендація / примітка |
|---|---|---|---|
| SQLite + FTS5, таблиці історії/знань/пам'яті/задач | `src/Nomad.Core/Storage/NomadDatabase.cs`, `data/nomad.db` | **ADAPT** | Схему взяти за орієнтир; додати `wiki_pages`, `faq_entries`, `knowledge_docs/chunks` (з джерелами), `providers`, `tool_runs`, `audit_events`; версійні міграції + бекап перед міграцією |
| Репозиторії пам'яті/сесій/знань | `src/Nomad.Core/Storage/Repositories.cs` | **ADAPT** | Переписати під нові контракти та статуси пам'яті 2.1 |
| Шифровані резервні копії | `src/Nomad.Core/Services/BackupService.cs`, `BackupContainer.cs`, `BackupKeyStore.cs`, `BackupScheduler.cs`, `RecoveryService.cs`, `Integrity/*` | **ADAPT** | Ідеї (`.part` → перевірка SHA-256 → публікація, staging/rollback) цінні; ключ DPAPI прив'язаний до ПК → для 2.1 потрібне переносиме рішення або чітке попередження |
| Дані користувача | `data/wiki/`, `data/faq/`, `data/knowledge/`, `data/memory/`, `data/profiles/` | **REUSE** (як контент-зразки) | Не переносити автоматично; використати як приклади/фікстури. `data/profiles/` (334 машинні знімки) — не переносити |

---

## 6. Запуск, портативність, інструменти

| Компонент | Початкове розташування | Категорія | Рекомендація / примітка |
|---|---|---|---|
| Portable-лаунчери Windows/Linux | `Start.bat`, `Start.ps1`, `start.sh`, `Start-Dev.bat`, `start-dev.sh` | **ADAPT** | Зберегти ідею «root від власного розташування, cwd не впливає»; додати профілі ОС/архітектури, не покладатися на глобальний PATH/SDK у portable-режимі |
| Збірка portable-пакета | `tools/build-portable.ps1`, `tools/build-portable.sh`, `tools/verify-package-config.ps1`, `tools/models-probe.ps1`, `tools/copy-client-models.ps1` | **ADAPT** | Скрипти корисні; оновити під нову структуру, прибрати залежність від `dist/` старого формату |
| Конфігурація за замовчуванням | `config/nomad.json` | **ADAPT** | Переробити під схему 2.1 (мови, режими, моделі, провайдери, логи, ресурси); без секретів |
| Локальний overlay з токенами | `config/nomad.local.json` | **REPLACE** | **Не переносити** (активні 48-hex токени, неправильний шлях `../AI MODEL`). Створювати новий на кожній машині |
| Профіль конкретного ПК | `config/local/development-environment.json` | **REPLACE** | Абсолютні шляхи `D:\NOMAD AI`, `D:\AI MODEL`, історія `G:\` — не переносити |
| Конфіг зовнішнього агента | `.opencode/opencode.json`, `.opencode/plugins/*` | **REPLACE** | Інструмент розробки з абсолютними шляхами; не частина NOMAD 2.1 |
| Бінарники рушіїв | `engines/llama.cpp/b11081-vulkan/`, `engines/transcribe.cpp/v0.5.2/`, `engines/ffmpeg/bin/` | **REPLACE** (зовнішня залежність) | Не вихідний код; у бекап не включені. Для 2.1 — окремі сумісні профілі/пакети рушіїв, CPU-only |
| Передумови збірки (.NET SDK, VC++ redist) | `tools/prerequisites/` | **REPLACE** (зовнішня залежність) | 1,14 ГБ; не включено в архів; встановлювати/постачати за новою матрицею сумісності |
| Готові пакети та zip | `dist/NOMAD-win-x64/`, `dist/NOMAD-linux-x64/`, `dist/*.zip` | **REPLACE** | Артефакти збірки (4,26 ГБ); не включені; перезбираються з коду |
| Моделі GGUF | `models/` (лише `INFO.md`), зовнішньо `D:\AI Model\` | **REUSE** (зовнішній ресурс) | Підключаються налаштуванням каталогу; у пакет/архів не входять; у 2.1 — окремий пакет/каталог, автозавантаження лише за згодою |

---

## 7. Документація, тести

| Компонент | Початкове розташування | Категорія | Рекомендація / примітка |
|---|---|---|---|
| Архітектурний опис і користувацька документація | `README.md`, `docs/01-quickstart.md` … `docs/11-integrity.md`, `docs/08-architecture.md` | **REUSE** (як довідка) | Корисно для розуміння старих рішень; не є вимогами 2.1. Врахувати розбіжності (кількість тестів, обладнання) |
| Історія розробки та звіти | `CHANGELOG.md`, `BACKLOG.md`, `STATUS.md`, `DEVELOPMENT_LOG.md`, `reports/**`, `docs/09-reports/**` | **REUSE** (як історія) | Збережено в архіві; використовувати вибірково, без повторного аудиту |
| Старі специфікації | `NOMAD_SPECIFICATION.md`, `docs/specs/**`, `AUDIT_*.md`, `docs/identity/**` | **REPLACE** | Замінені комплектом ТЗ 2.1; у новій розробці не керуватися ними |
| Автотести | `tests/Nomad.Tests/` (37 файлів, 413 `[Fact]` + 11 `[Theory]`) | **ADAPT** | Перевикористати підходи (ізольований root, перевірки шляхів/конфігу/ресурсів/бекапів); тести прив'язані до старих типів і контрактів — переписувати під нові модулі |

---

## 8. Зведення

| Категорія | Ключові компоненти |
|---|---|
| **REUSE** | `NomadPaths`, `GgufReader`, `PathGuard`, `ArchiveGuard`, `PromptGuard`, документація як довідка, контент-зразки wiki/faq/knowledge |
| **ADAPT** | `NomadConfig`, `NomadDatabase`+репозиторії, `NomadLog`, `AppHost`/`NomadServices`, `ResourceGuard`/`DiskSpaceGuard`/`HardwareProfile`, `web/` PWA, `Cli/*`, `ChatOrchestrator` (з розділенням), `BasicChat`, `Conductor`/`IntentClassifier`, `ModelRegistry`/`ModelSelector`, `LlamaChatEngine`/`LlamaServerManager`, `ExternalChatClient`, `FaqEngine`, `WikiEngine`, `NomadTranslator`/`NomadLanguageDetector`, `AttachmentReader`/`FileManager`, `MemoryDraft*`, `ApiServer`/`OpenApiDoc`, `AgentTools` (як основа Tool Broker), `Backup*`/`Recovery*`/`Integrity*`, лаунчери й скрипти збірки, тести |
| **REPLACE** | `config/nomad.local.json`, `config/local/development-environment.json`, `.opencode/*`, `ExternalAgentGateway`+`GovernanceCli`+`Governance/*`+`NOMAD-LOG.ps1` (dev-інструменти), `engines/*` бінарники, `tools/prerequisites/*`, `dist/*`, старі специфікації/аудити |
| **UNKNOWN** | спільна сесія WEB↔CLI у поточному стані (не перевірялася); фактична працездатність ASR/OCR/Vision на живому залізі (поза обсягом) |
| **NOT IMPLEMENTED** (потрібно у 2.1) | розділення CHAT/AI на рівні інтерфейсів; режими `AUTO/BASIC/MANUAL` з ручним вибором джерела/моделі/провайдера; політика зовнішніх провайдерів (402/429/5xx, circuit breaker); версійні міграції БД + нові сутності (`wiki_pages`, `faq_entries`, `knowledge_docs/chunks`, `providers`, `tool_runs`, `audit_events`); повна модель пам'яті (статуси, чутливість, scope, self-model); Tool Broker L0–L4 з typed-схемами, dry-run, audit; журнали `NOMAD_DEV_LOG.md`, `ERRORS.md`, `ERRORS-DEV.md`; legacy-профілі Windows 7/8/8.1 x86/x64 і матриця сумісності; режим `LOW_RESOURCE`; CLI-команди `new`, `history`, `wiki`, `faq`, `translate`, `models`, `mode`, `status`, `exit`; явна команда перекладу із збереженням оригіналу; self-model NOMAD |

> Деталі причин заміни — у `REPLACEMENT_LIST.md`, порядок перенесення — у `MIGRATION_PLAN.md`.
