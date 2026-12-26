# MIGRATION_PLAN — практичний план переходу на NOMAD ВІ 2.1

**Завдання:** NOMAD TRANSITION-01
**Оригінал (read-only):** `D:\NOMAD AI CHAT\NOMAD AI\`
**Новий проєкт:** `D:\NOMAD AI CHAT\NOMAD\`
**Джерело вимог:** комплект ТЗ NOMAD ВІ 2.1 (`00_MASTER_NOMAD_VI_TZ.md`, `01_NOMAD_CHAT_TZ.md`, `02_NOMAD_AI_TZ.md`, `04_ROADMAP_AND_DEPENDENCIES.md`, `revisions/R00…R10`)
**Принцип:** спочатку працюючий продукт, потім інтелект. Жодного «великого переписування»: старий код беремо точково як джерело перевірених рішень, кожен перенесений файл супроводжуємо походженням (старий шлях + ID задачі).

---

## 1. Рекомендована структура NOMAD ВІ 2.1 (для FOUNDATION + MINIMAL)

Модульний моноліт .NET, один процес, одна SQLite-БД, API-first. Створюємо лише те, що реально потрібне першим двом ревізіям; жодних порожніх модулів «на майбутнє».

```
NOMAD/
├─ VERSION.txt, nomad.root, Directory.Build.props, Nomad.slnx
├─ Start.bat / Start.ps1 / Start-Dev.bat / start.sh / start-dev.sh   — portable/dev лаунчери
├─ config/
│  └─ nomad.json                     — портативна конфігурація 2.1 (без секретів);
│                                      nomad.local.json генерується під час першого запуску (gitignored)
├─ data/                             — runtime-дані (gitignored): nomad.db, logs/, backups/, ...
├─ src/
│  ├─ Nomad.Core/                    — СПІЛЬНЕ ЯДРО: root/paths, конфігурація + валідація,
│  │                                   журналювання, SQLite + версійні міграції, безпека (PathGuard/PromptGuard/SecretRedactor),
│  │                                   ресурси (CPU/RAM/диск, LOW_RESOURCE), ідентичність, єдина модель помилок
│  ├─ Nomad.Chat/                    — NOMAD CHAT: сесії, повідомлення, вкладення, історія, пошук,
│  │                                   Wiki, FAQ, переклад, чернетки пам'яті, BASIC-відповіді без LLM.
│  │                                   Не містить маршрутизації LLM та інструментів
│  ├─ Nomad.Ai/                      — NOMAD AI: Conductor (AUTO/BASIC/MANUAL), порядок маршрутизації 2.1 §6.4,
│  │                                   реєстр/профілі моделей, адаптер локального рушія, провайдери (лише opt-in),
│  │                                   Tool Broker (мінімальний набір інструментів)
│  ├─ Nomad.Api/                     — локальний HTTP API + composition root/host: health/status, контракти, SSE,
│  │                                   токени, 127.0.0.1; єдина точка входу для WEB/CLI
│  ├─ Nomad.Cli/                     — тонкий CLI-клієнт (команди 2.1 §8.2) через API/сервіси, без власної логіки
│  └─ Nomad.Tools/                   — (з CORE/STANDARD) інструменти та інтеграції; на FOUNDATION/MINIMAL —
│                                      лише вбудовані мінімальні інструменти в Nomad.Ai, окремий проєкт не створювати передчасно
├─ web/                              — WEB/PWA-клієнт (статика, працює через локальний API)
├─ tools/                            — скрипти збірки/перевірки пакета (build-portable.*, verify-package-config.*)
├─ tests/                            — xUnit-тести (мінімум: root/конфіг/БД-міграції/API health/основний сценарій CHAT)
└─ docs/
   ├─ NOMAD_DEV_LOG.md               — журнал розробки та рішень (обов'язковий, 2.1 §15)
   ├─ ERRORS.md                      — помилки runtime NOMAD CHAT/AI
   ├─ ERRORS-DEV.md                  — помилки під час розробки агентами
   ├─ specs/                         — ТЗ 2.1 (єдине джерело вимог)
   ├─ REPORT.md / FILES_CHANGED.txt / TEST_RESULTS.md — deliverables поточного ТЗ
   └─ TRANSITION-01/                 — ці 5 документів (можна лишити в docs/ або перенести сюди)
```

**Правила структури:**
- Межі CHAT ↔ AI проходять по інтерфейсах: CHAT викликає `IAiOrchestrator` (через API/сервіс), AI повертає відповідь/джерела/статус; CHAT не знає про llama.cpp, AI не керує сесіями й UI.
- `Nomad.Core` не залежить від CHAT/AI/API; `Nomad.Api` — єдиний composition root.
- Не створювати проєкти/папки для voice, media, plugins, mobile, self-learning тощо до відповідних ревізій.
- Runtime-логи — `data/logs/` з ротацією; журнали розробки — `docs/NOMAD_DEV_LOG.md`, `ERRORS.md`, `ERRORS-DEV.md` (не дублювати паралельні журнали).
- Ніяких абсолютних шляхів ПК у коді/конфігах; локальні overlay-файли — поза репозиторієм.

---

## 2. Пріоритети та залежності

```
TRANSITION-01 (виконано)
        │
        ▼
FOUNDATION (R00, P0) ──► MINIMAL (R01, P0 критичний) ──► CORE (R02, P1) ──► BASIC (R03) ──► MEMORY-01 (R04)
                                   │                                   │
                                   │ (тонкий паралельний потік)        └─► Tool Broker / Planner
                                   ▼
                              AI-LOCAL (R05, P1) ──► STANDARD (R06) ──► ADVANCED (R07) ──► FULL (R08) ──► MAXIMUM (R09) ──► MEGA (R10)
```

| Ревізія | Пріоритет | Що дає | Залежить від | Що беремо зі старого |
|---|---|---|---|---|
| **R00 FOUNDATION** | P0 | Launcher, Core skeleton, API health/status, storage skeleton + міграції, журнали | — | `NomadPaths`, частини `NomadConfig`, `NomadLog`, `ResourceGuard`/`DiskSpaceGuard` (ідеї), `PathGuard`/`PromptGuard`, патерни `ApiServer`, лаунчери |
| **R01 MINIMAL** | P0 критичний | WEB+CLI CHAT, історія, FAQ/Wiki, UA/RU/EN, переклад, memory drafts, BASIC, вкладення | FOUNDATION | `web/` PWA, `BasicChat`, `FaqEngine`, `WikiEngine`, `NomadTranslator`/`NomadLanguageDetector`, `MemoryDraft*`, `AttachmentReader`, `FileManager`, `ChatOrchestrator` (розділений) |
| **R02 CORE** | P1 | Спільне ядро, Conductor, Task/Resource Manager, каркас Tool Broker | MINIMAL | `Conductor`/`IntentClassifier`, `AgentTools`→Tool Broker, `TaskManager`, `ResourceGuard`, `NomadDatabase`+репозиторії |
| **R03 BASIC** | P1 | KB, імпорт, індексація, джерела | MINIMAL, CORE | `DocumentExtractor`, `KnowledgeIndexer`, FTS5-схема |
| **R04 MEMORY-01** | P1 | Довготривала пам'ять, self-model | MINIMAL, CORE | `MemoryDraftService`, `memories`/`memory_links` (адаптовані) |
| **R05 AI-LOCAL** | P1 | 2–3 CPU-моделі 0.5B–2B, повні AUTO/BASIC/MANUAL, профілі моделей | CORE, BASIC | `ModelRegistry`/`ModelSelector`/`GgufReader`, `LlamaChatEngine`/`LlamaServerManager`, `ExternalChatClient` (з політикою 2.1 §11) |
| **R06 STANDARD** | P1 | Planner, Tool Broker, агент+асистент (L0–L2) | CORE, AI-LOCAL | `CommandPolicy`, `ConfirmationStore`, `AgentTools` |
| **R07+ ADVANCED…MEGA** | P2/P3 | workflows, плагіни, мультимодальність, автономність, екосистема | попередні | ASR/OCR/Vision/Media — лише коли дійде черга |

**Правило:** R00 і R01 — головний фокус. Не витрачати час на R02+ до появи працюючого CHAT.

---

## 3. Рекомендований порядок перенесення (конкретні кроки)

| № | Крок | Звідки (старий NOMAD) | Куди (2.1) | Ревізія | Категорія |
|---:|---|---|---|---|---|
| 1 | Root discovery, portable шляхи, маркер кореня | `src/Nomad.Core/NomadPaths.cs`, `nomad.root` | `src/Nomad.Core/` | FOUNDATION | REUSE |
| 2 | Конфігурація + валідація + профіль ОС/архітектури (без машинних overlay) | `Configuration/NomadConfig.cs`, `config/nomad.json` | `src/Nomad.Core/` | FOUNDATION | ADAPT |
| 3 | Журналювання: ядро + `NOMAD_DEV_LOG.md` / `ERRORS.md` / `ERRORS-DEV.md` + ротація | `Logging/NomadLog.cs` | `src/Nomad.Core/` + `docs/` | FOUNDATION | ADAPT |
| 4 | Сховище: SQLite + версійні міграції + бекап перед міграцією + мінімальні сутності | `Storage/NomadDatabase.cs` (ідеї) | `src/Nomad.Core/` | FOUNDATION | ADAPT |
| 5 | Єдина модель помилок, API skeleton, `health`/`status`, токени, 127.0.0.1 | `src/Nomad.App/Api/ApiServer.cs`, `OpenApiDoc.cs` | `src/Nomad.Api/` | FOUNDATION | ADAPT |
| 6 | Захисні утиліти (PathGuard, PromptGuard, SecretRedactor) | `Core/Security/*`, `Logging/NomadLog.cs` | `src/Nomad.Core/` | FOUNDATION | REUSE/ADAPT |
| 7 | Лаунчери й скрипти збірки (root від власного розташування) | `Start.bat`, `Start.ps1`, `start.sh`, `Start-Dev.bat`, `start-dev.sh`, `tools/build-portable.*` | корінь + `tools/` | FOUNDATION | ADAPT |
| 8 | CLI-каркас: `status`, `help`, `info`, `exit`; далі `chat`, `new`, `history`, `search`, `wiki`, `faq`, `translate`, `models`, `mode` | `src/Nomad.App/Cli/*`, `Program.cs` | `src/Nomad.Cli/` | FOUNDATION → MINIMAL | ADAPT |
| 9 | WEB/PWA-клієнт під нові контракти (режими AUTO/BASIC/MANUAL, мови, вкладення, пошук) | `web/*` | `web/` | MINIMAL | ADAPT |
| 10 | CHAT-сервіси: сесії/повідомлення/історія, BASIC, FAQ, Wiki, переклад, чернетки пам'яті, вкладення | `Chat/BasicChat.cs`, `ChatOrchestrator.cs` (розділити), `Faq/FaqEngine.cs`, `Wiki/WikiEngine.cs`, `Language/*`, `Memory/MemoryDraft*`, `Chat/AttachmentReader.cs`, `Files/FileManager.cs` | `src/Nomad.Chat/` | MINIMAL | ADAPT |
| 11 | AI-каркас: режими AUTO/BASIC/MANUAL, порядок маршрутизації, реєстр/профілі моделей, адаптер llama.cpp | `Chat/Conductor.cs`, `IntentClassifier.cs`, `Models/*`, `Engines/Llm/*` | `src/Nomad.Ai/` | MINIMAL (тонкий потік) → AI-LOCAL | ADAPT |
| 12 | Знання: індексація документів, FTS5, джерела | `Knowledge/*`, `Storage/*` | `src/Nomad.Chat/` або `Nomad.Core` (за рішенням CORE) | BASIC | ADAPT |
| 13 | Tool Broker: typed-інструменти, L0–L4, дозволи, dry-run, audit | `Agent/AgentTools.cs`, `Security/CommandPolicy.cs`, `ConfirmationStore.cs` | `src/Nomad.Ai/Tools` або `src/Nomad.Tools/` | CORE → STANDARD | ADAPT |
| 14 | Зовнішні провайдери (лише явний opt-in; 400/401/402/403 без повтору, 429 Retry-After + circuit breaker, 5xx backoff) | `External/ExternalChatClient.cs` | `src/Nomad.Ai/Providers/` | AI-LOCAL | ADAPT |
| 15 | Резервне копіювання/відновлення (переносиме, без DPAPI-прив'язки) | `Services/Backup*`, `Recovery*`, `Integrity/*` (ідеї) | `src/Nomad.Core/` | MINIMAL (ручний backup) → далі | ADAPT |
| 16 | ASR/OCR/Vision/Media | `Engines/Asr`, `Ocr`, `Audio`, `Core/Media` | — | FULL/ADVANCED | відкладено (UNKNOWN) |

**Не переносити:** `config/nomad.local.json`, `config/local/*`, `.opencode/*`, `ExternalAgentGateway`/`Governance*`/`InfoCatalog*`/`FeatureRegistry*` як runtime, `engines/*` бінарники, `tools/prerequisites/*`, `dist/*`, старі специфікації як вимоги, старі шифровані бекапи з DPAPI-ключем. Деталі — `REPLACEMENT_LIST.md`.

**Походження коду:** у заголовку/коміті перенесеного файла фіксувати `Origin: <старий шлях> @ TRANSITION-01`, а в `FILES_CHANGED.txt` — відповідність «новий файл ← старий файл». Без цього перенесення не вважається завершеним.

---

## 4. Що зробити в межах FOUNDATION-01 (наступне завдання)

1. Створити каркас `NOMAD/` за структурою вище (лише проєкти/папки, потрібні для R00).
2. Реалізувати portable launcher (Windows/Linux), root discovery від каталогу програми, профілі ОС/архітектури (Windows 10/11 x64 — `SUPPORTED_TESTED` після перевірки; legacy — чесно `NOT_TESTED`/`NOT_SUPPORTED`).
3. `Nomad.Core`: конфігурація + валідація, журналювання (`docs/NOMAD_DEV_LOG.md`, `ERRORS.md`, `ERRORS-DEV.md`), SQLite + міграційний механізм (версія схеми, транзакції, backup перед міграцією), єдина модель помилок.
4. `Nomad.Api`: `/health`/`/status` (версія, платформа, компоненти, зрозумілі статуси), запуск без моделі/мережі.
5. `Nomad.Cli`: команда `status` + `help`/`info`/`exit`.
6. Мінімальний набір тестів основного сценарію; `REPORT.md`, `FILES_CHANGED.txt`, `TEST_RESULTS.md`, запис у журналі.
7. Перевірка критеріїв R00 §5 (запуск з каталогу з пробілами/Unicode, cwd не впливає; немає hardcoded шляхів; health повертає компоненти; відсутність моделі не блокує старт).

Після FOUNDATION-01 одразу переходити до MINIMAL-01 без додаткового загального аудиту старого проєкту.

---

## 5. Ризики та як їх зняти

| Ризик | Вплив | Захід |
|---|---|---|
| Старий застосунок не підтверджено працездатним на реальному корені (STATUS: пошкоджена БД / дрейф цілісності) | Не можна покладатися на «воно працює» | Не запускати старий проєкт; переносити перевірені рішення й тести, а не стан даних |
| Стара БД не має версійних міграцій | Втрата даних при наївному переносі | Нова БД 2.1 з версійними міграціями; старі дані не мігрувати автоматично |
| Секрети в конфігах (`nomad.local.json`) | Витік токенів | Виключено з архіву; новий overlay генерується локально; перевірити `.gitignore` |
| Немає Git-історії | Немає відкату | Оригінал недоторканий + перевірений архів; у новому проєкті — власна історія змін |
| Документація старого проєкту суперечлива (тести, обладнання, статуси) | Хибні рішення | Джерело істини — ТЗ 2.1 і фактичний код/тести нового проєкту; старі цифри не переносити |
| Розповзання обсягу (спроба одразу перенести все) | Немає продукту в строк | Суворий поділ на R00 → R01; решта — лише backlog; ліміт 2 діагностики + 2 виправлення на дефект |
| Legacy Windows 7/8/8.1 x86 | Обіцянка непрацюючого | Окремі профілі/пакети; статуси `BUILD_ONLY` ≠ підтримка; рішення про runtime — за власником |
| Втрата походження перенесеного коду | Неможливо відстежити | Обов'язковий `Origin:` і `FILES_CHANGED.txt` для кожного перенесення |

---

## 6. Готовність до наступного кроку

- Оригінал збережено й перевірено на незмінність (22 165 файлів, 0 змін).
- Резервний архів створено, перевірено CRC, SHA-256 і пробним відновленням (див. `BACKUP_MANIFEST.md`).
- Оцінка компонентів і план переходу готові (`CURRENT_STATE.md`, `REUSE_MAP.md`, `REPLACEMENT_LIST.md`, цей документ).
- **Можна переходити до NOMAD 2.1 FOUNDATION-01: PROJECT STRUCTURE & SHARED FOUNDATION.**
