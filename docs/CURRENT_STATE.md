# CURRENT_STATE — стан старого NOMAD AI (перед переходом на NOMAD ВІ 2.1)

**Завдання:** NOMAD TRANSITION-01 · LEGACY PRESERVATION & MIGRATION ASSESSMENT
**Дата оцінки:** 2026-12-17
**Оригінал:** `D:\NOMAD AI CHAT\NOMAD AI\` (не змінювався)
**Новий проєкт:** `D:\NOMAD AI CHAT\NOMAD\` (на момент оцінки порожній)
**Зовнішні моделі:** `D:\AI Model\` (фізично поза проєктом)

> Оцінка коротка, read-only, без запуску старого застосунку, тестів і міграцій.
> Джерела: структура каталогів, вихідний код, `README.md`, `INFO.md`, `STATUS.md`,
> `docs/08-architecture.md`, `CHANGELOG.md`, `BACKLOG.md`, `config/*.json`, `data/nomad.db`
> (відкрита в режимі `mode=ro&immutable=1`).

---

## 1. Загальні факти

| Параметр | Значення |
|---|---|
| Версія продукту | **2.4.0** (`VERSION.txt`), milestone `2.4-FIX` |
| Технології | .NET 10 (`net10.0`), C#, ASP.NET Core Minimal API, SQLite (`Microsoft.Data.Sqlite`) + FTS5 |
| Рішення | `Nomad.slnx`: `Nomad.App`, `Nomad.Core`, `Nomad.Engines`, `tests/Nomad.Tests` |
| Git | **відсутній** (каталогу `.git` немає; історія — лише в журналах/звітах/`reports/`) |
| Розмір оригіналу | **6,58 ГБ**, **22 165 файлів** |
| Джерельна частина (без `bin/obj/dist/engines/prerequisites`) | ~27 МБ тексту/даних + `data/` |
| Тести | 37 файлів, **413 `[Fact]` + 11 `[Theory]`** (у документації числа розходяться: README — «100», STATUS — «324/324», далі «382/382») |
| Стан приймання (за STATUS) | MINIMAL: **ALPHA / NOT ACCEPTED** (47 PASS, 27 PARTIAL із 74 пунктів); відкриті B-01, B-07…B-11, B-13, §15, DB-01 |

### Розподіл розміру оригіналу

| Каталог | Розмір | Файлів | Що це |
|---|---:|---:|---|
| `dist/` | 4263,5 МБ | 12 176 | готові portable-пакети win-x64/linux-x64 та їхні zip (артефакти збірки) |
| `tools/` | 1141,5 МБ | 5 591 | переважно `tools/prerequisites` (portable .NET SDK 10.0.405, zip SDK, VC++ redist) |
| `src/` | 440,2 МБ | 1 177 | вихідний код + `bin/`/`obj/` |
| `data/` | 275,2 МБ | 1 787 | `workspace/.tmp-build` 168 МБ, `remediation/r01-root` 92 МБ, решта — робочі дані |
| `engines/` | 259,9 МБ | 84 | сторонні бінарники: llama.cpp b11081-vulkan, transcribe.cpp v0.5.2, ffmpeg |
| `tests/` | 167,1 МБ | 370 | xUnit-тести + `bin/`/`obj/` |
| `reports/` | 27,2 МБ | 889 | звіти, аудити, снапшоти |
| корінь + `docs/` + `web/` + `governance/` + `config/` + `.opencode/` + `models/` | ~4,5 МБ | ~90 | документація, скрипти запуску, конфіги, PWA-клієнт |

---

## 2. Структура (фактична)

```
NOMAD AI/
├─ VERSION.txt (2.4.0), Directory.Build.props, Nomad.slnx, nomad.root, nomad.identity.json
├─ Start.bat, Start.ps1, Start-Dev.bat, start.sh, start-dev.sh
├─ README.md, INFO.md, STATUS.md, NOMAD_FEATURES.md, CHANGELOG.md, BACKLOG.md,
│  DEVELOPMENT_LOG.md, NOMAD_SPECIFICATION.md, NOMAD_ACTIVITY_LOG.jsonl, NOMAD-LOG.ps1, AUDIT_*.md
├─ config/
│  ├─ nomad.json                 — портативні налаштування (токени порожні)
│  ├─ nomad.local.json           — машинний overlay: 48-hex authToken/adminToken, models.directories ["models","../AI MODEL"] (СЕКРЕТ/машинне — не в архіві)
│  ├─ local/development-environment.json — профіль конкретного ПК з абсолютними шляхами D:\NOMAD AI, D:\AI MODEL
│  └─ client-models.txt, INFO.md
├─ src/
│  ├─ Nomad.App/   — Program.cs, AppHost.cs (NomadServices — composition root), Api/ApiServer.cs + OpenApiDoc.cs,
│  │                 Cli/ (Shell, Menu, Commands, HelpText, ShellCommands.*), GovernanceCli, ExternalAgentCli, IntegrityCli, RecoveryCli, TaskHandlers
│  ├─ Nomad.Core/  — NomadPaths, RootIdentity, Configuration/NomadConfig, Storage/NomadDatabase + Repositories,
│  │                 Chat/ (ChatOrchestrator, BasicChat, Conductor, IntentClassifier, TokenBudget, ChatContracts, AttachmentReader),
│  │                 Agent/ (AgentOrchestrator, AgentTools, ExternalAgentGateway, GatewayExecutionPolicy),
│  │                 Models/ (GgufReader, ModelRegistry, ModelSelector, AdaptiveModelManager), Services/ (Backup*, Recovery*, Integrity*, Diagnostics, ComponentLibrary, PackageValidator),
│  │                 Knowledge/, Wiki/, Faq/, Language/, Memory/ (MemoryDraft*), Tasks/, Files/, Security/ (PathGuard, ArchiveGuard, PromptGuard, CommandPolicy, ConfirmationStore),
│  │                 Platform/ (HardwareProfile, ResourceGuard, DiskSpaceGuard, EngineLocator, BinaryInspector), Logging/NomadLog, Environment/, Media/, Audio/, Reader/, Text/, Panel/, Info/, Features/, Integrity/, Governance/, External/
│  ├─ Nomad.Engines/ — Llm/ (LlamaChatEngine, LlamaServerManager), Asr/TranscribeAsrEngine, Ocr/OcrEngine, Audio/AudioRecorder
│  └─ (bin/obj — артефакти збірки)
├─ tests/Nomad.Tests/ — 37 файлів тестів (xUnit), bin/obj
├─ web/ — index.html, app.js, styles.css, sw.js, manifest.webmanifest, icon.svg (PWA-клієнт)
├─ data/ — nomad.db, logs/, knowledge/, wiki/{uk,ru,en}, faq/faq.json, memory/, profiles/ (334 знімки), backups/ (10 МБ, зокрема 13 .nomadbak), security/backup-key.dat (КЛЮЧ — не в архіві), workspace/, environment/, features/, integrity/, trash/ тощо
├─ engines/ — ffmpeg/bin/ffmpeg.exe, llama.cpp/b11081-vulkan/*, transcribe.cpp/v0.5.2/*, INFO.md
├─ models/ — лише INFO.md (ваги GGUF зовнішні, у D:\AI Model)
├─ tools/ — build-portable.ps1/.sh, models-probe.ps1, copy-client-models.ps1, test-*.ps1, verify-package-config.ps1, windows-ocr.ps1, prerequisites/
├─ docs/ — 01-quickstart…11-integrity, 08-architecture, 09-reports/, specs/ (старі ТЗ 2.x), identity/, development-governance/
├─ governance/ — owner.json, contributors.json, decisions.jsonl, builds.jsonl, environments.json, manifests/
├─ reports/ — звіти аудитів/ремонтів/приймання (889 файлів)
├─ .opencode/ — конфіг зовнішнього агента OpenCode з абсолютними шляхами (не компонент NOMAD)
└─ dist/ — зібрані пакети NOMAD-win-x64, NOMAD-linux-x64 (+zip)
```

---

## 3. Архітектура та основні модулі

**Тип:** модульний моноліт, один процес, одна SQLite-БД, один composition root —
`NomadServices.Build()` у `src/Nomad.App/AppHost.cs`. Термінал, HTTP API, WEB/PWA
та IoT викликають ті самі сервіси (`NomadServices`), без паралежних реалізацій.

**Потік запиту:** `IntentClassifier` → `Conductor.Decide` (детермінований вибір
`Basic` / `Fast` / `Deep` / `Vision`) → `ChatOrchestrator` → `BasicChat` (локальні
інструменти без LLM) або `LlamaChatEngine` (`llama-server` як дочірній процес,
HTTP/SSE на 127.0.0.1:8421) → відповідь + джерела + запис у `sessions`/`messages`.

**Ключові модулі (фактично наявні в коді):**

| Шар | Реалізація |
|---|---|
| Ядро | `NomadPaths` (root через `nomad.root`/`NOMAD_ROOT`, відносні шляхи), `RootIdentity`, `NomadConfig` (merge `nomad.json` + `nomad.local.json`), `NomadDatabase` (SQLite, WAL), `NomadLog` |
| CHAT | `ChatOrchestrator`, `BasicChat`, `AttachmentReader`, `ChatContracts` (`ChatMode`: Auto, Basic, Fast, Deep, Vision), `FaqEngine`, `WikiEngine`, `NomadTranslator`, `NomadLanguageDetector`, `MemoryDraftService`/`MemoryDraftExtractor`, `web/` (PWA), `Cli/` (Shell/Menu/Commands) |
| AI | `Conductor`, `IntentClassifier`, `ModelRegistry`/`ModelSelector`/`AdaptiveModelManager`/`GgufReader`, `LlamaChatEngine` + `LlamaServerManager`, `TranscribeAsrEngine` (ASR), `OcrEngine` (Windows OCR/Tesseract), vision через llama.cpp `mmproj`, `ExternalChatClient` (OpenAI-сумісний, вимкнений: `external.mode=local-only`), `AgentOrchestrator`/`AgentTools`/`CommandPolicy`, `MemoryDraft*` |
| API | `ApiServer.cs` (ASP.NET Minimal API): ~80 маршрутів `/api/v1/*`, `/api/v1/chat/stream` (SSE), `/api/v1/openapi.json`, `/api/v1/health`, токен для non-loopback, типово `127.0.0.1:8420`, `allowLan=false` |
| Знання | `KnowledgeIndexer`, `DocumentExtractor` (PDF, DOCX, EPUB, FB2, HTML, MD, CSV, JSON, архіви), FTS5-пошук, `documents`/`chunks`/`chunks_fts` |
| Пам'ять | `memories`, `memory_links`, `memory_drafts`, `memory_draft_jobs` (FTS), `MemoryDraftService`; категорії/verification/status уже є в схемі |
| Ресурси/безпека | `DiskSpaceGuard` (резерв 10 GiB), `ResourceGuard` (CPU ≤50 % через Job Object/cgroup, RAM ≥20 %), `PathGuard`, `ArchiveGuard`, `PromptGuard`, `CommandPolicy`, `SecretRedactor` |
| Цілісність/бекап | `IntegrityScanner`/`IntegrityService` (trusted manifest), `BackupService` (ZIP + SHA-256, шифровані `.nomadbak` AES-256-GCM), `BackupScheduler`, `RecoveryService` |
| Governance (dev) | `GovernanceCli`, `GovernanceStore`, `ContributorLedger`, `ExternalAgentGateway`, `NOMAD_ACTIVITY_LOG.jsonl`, `governance/` — інструменти розробки, не runtime продукту |
| Інфо-каталог | `InfoCatalogManager` (генерація `INFO.md`), `FeatureRegistry` (генерація `NOMAD_FEATURES.md`) |

**Сховище даних (`NomadDatabase.Schema`):** `settings`, `sessions`, `messages`,
`messages_fts`, `memories`, `memory_links`, `memory_drafts`, `memory_draft_jobs`,
`documents`, `chunks`, `chunks_fts`, `tasks`, `logs`, `devices`, `answers`,
`model_registry`, `model_performance`, `cache_objects`, `panel_cache`,
`reading_positions`. У `data/nomad.db` (~0,94 МБ) фактично є частина цих таблиць.
Схема створюється `CREATE TABLE IF NOT EXISTS` у коді; окремих версійних
міграцій немає — лише ad-hoc `MigrateMemories()` (додавання колонок) і
`EnsureMemoryFts()`. `PRAGMA journal_mode=WAL` вмикається завжди в `Open()`.

---

## 4. Наявні функції (за кодом і документацією)

- **BASIC-режим без LLM:** час/дата, диск, залізо, арифметика, історія, файли, черга задач.
- **Локальні LLM:** llama.cpp b11081 (Windows-бінарники), CPU-only, одна важка модель одночасно, ідл-таймаут 10 хв; перевірено на Qwen3.5-0.8B/2B, gemma-4-E2B (за README/STATUS).
- **Маршрутизація:** детермінований `Conductor` (Basic/Fast/Deep/Vision, Auto).
- **FAQ/Wiki/Knowledge:** файлові `data/faq/faq.json`, `data/wiki/{uk,ru,en}/*.md` (4 статті × 3 мови), база знань `data/knowledge/verified/` (13+ md), індексація документів, FTS5-пошук із джерелами.
- **Історія та пам'ять:** `sessions`/`messages` + FTS5, чернетки пам'яті (`memory_drafts`), довготривала пам'ять (`memories`).
- **Переклад:** `NomadTranslator` + `NomadLanguageDetector` (інтегровані в ChatOrchestrator; окремої CLI-команди `translate` немає).
- **Вкладення/файли:** `AttachmentReader`, `FileManager`, кошик (30 днів), захист від path traversal.
- **Голос/OCR/vision:** ASR (transcribe.cpp), OCR (Windows OCR / Tesseract), аналіз зображень (llama.cpp mmproj) — статус PARTIAL за README.
- **Зовнішні LLM:** `ExternalChatClient` (OpenAI-сумісний), типово вимкнено.
- **API:** REST + SSE + OpenAPI + токени, PWA-клієнт `web/`.
- **Резервні копії:** ZIP+SHA-256, шифровані `.nomadbak`, планувальник, відновлення, цілісність (trusted manifest).
- **Збірка:** `tools/build-portable.ps1`/`.sh` (win-x64, linux-x64, self-contained), перевірка пакета `nomad verify-package`.
- **Не реалізовано (за INFO/README):** генерація зображень/відео, TTS, стрімінговий ASR, Plugin API, RBAC, GitHub-інтеграція, Mode Manager, повна система GOVERNANCE.

---

## 5. Відомі проблеми та ризики (за документацією і перевіркою)

1. **Запуск на реальному корені:** у STATUS (2026-12-12) зафіксовано падіння старту на пошкодженій БД і блокування LLM через дрейф цілісності; пізніший запис (2026-12-14, §13) повідомляє 382/382 тестів і E2E 28/28 на копії в `NOMAD-TEST`, але актуальний запуск не підтверджено. У цьому завданні старий застосунок **не запускався**.
2. **Портативність конфігурації:** `config/nomad.local.json` містить активні 48-hex `authToken`/`adminToken` (секрет) і `models.directories: ["models","../AI MODEL"]` — відносний шлях не відповідає фактичному `D:\AI Model`; через це моделі можуть бути невидимі. `config/local/development-environment.json` містить абсолютні шляхи `D:\NOMAD AI`, `D:\AI MODEL` і сліди переносу з `G:\NOMAD AI`. `.opencode/opencode.json` — абсолютні шляхи `D:\NOMAD AI CHAT\...`.
3. **Немає версійних міграцій БД:** схема в коді `CREATE TABLE IF NOT EXISTS`, одна ad-hoc міграція `memories`; немає `user_version`, немає обов'язкового бекапу перед міграцією. WAL увімкнено безумовно.
4. **Шифрування бекапів прив'язане до ПК:** `BackupKeyStore` (`keyProtection: auto`, DPAPI на Windows) зберігає ключ у `data/security/backup-key.dat`; на іншому ПК старі `.nomadbak` без ключа не відкриються.
5. **Розбіжності в документації:** кількість тестів (README «100», STATUS «324/324» → «382/382», фактично 37 файлів / 413 `[Fact]` + 11 `[Theory]`); README описує перевірку на «Ryzen 5 2600, 24 GB», STATUS — на «i3-4170, 8 GB»; `STATUS.md` оновлено 2026-12-12 (розділ 13 — 2026-12-14).
6. **`nomad.local.json` тихо перекриває `models.directories`** базового конфігу (зафіксовано в STATUS §2/§5).
7. **Пакування:** portable-пакет не містив VC++ runtime → `llama-server.exe` не стартував на «чистій» Windows (STATUS §5, дефект пакування).
8. **Архітектурна невідповідність 2.1:** CHAT і AI не розділені на рівні інтерфейсів (спільний `ChatOrchestrator`), режими `AUTO/BASIC/MANUAL` відсутні (є Auto/Basic/Fast/Deep/Vision), чимало dev-governance коду (Gateway, Governance, InfoCatalog, FeatureRegistry) змішано з runtime.
9. **Відсутні обов'язкові журнали 2.1:** `NOMAD_DEV_LOG.md`, `ERRORS.md`, `ERRORS-DEV.md` (є `DEVELOPMENT_LOG.md`, `NOMAD_ACTIVITY_LOG.jsonl`, `logs`-таблиця, `data/logs/*.log`).
10. **Немає Git-історії** — відкат можливий лише з цього архіву.

---

## 6. Стан запуску

| Сценарій | Файл | Стан |
|---|---|---|
| Portable Windows (готовий пакет) | `Start.bat`, `Start.ps1` | шукає `app\nomad.exe`, інакше `dist\NOMAD-win-x64\app\nomad.exe`; задає `NOMAD_ROOT`; не компілює |
| Dev Windows | `Start-Dev.bat` | `dotnet run` через `tools\prerequisites\dotnet` (потрібен SDK 10) |
| Portable Linux | `start.sh` | `app/nomad`; відносні шляхи; `NOMAD_ROOT` |
| Dev Linux | `start-dev.sh` | запуск із вихідного коду (потрібен .NET 10 SDK) |
| Збірка пакета | `tools/build-portable.ps1`, `tools/build-portable.sh` | self-contained публікація, фільтр бінарників, перевірка перед публікацією |
| CLI-режими | `Program.cs` | `nomad` (shell+API), `serve`, `chat`, `search`, `caps`, `info`, `doctor`, `config`, `backup`, `recovery`, `integrity`, `verify-package`, `gov`, `gateway` тощо |

**Висновок:** старий NOMAD — робочий, документально підтверджений прототип
(версія 2.4.0) з багатим набором функцій, але з монолітною зв'язкою CHAT+AI,
застарілою документацією, відсутністю версійних міграцій і низкою
машинно-залежних артефактів. Для NOMAD ВІ 2.1 його слід використовувати як
**джерело перевірених рішень і коду для адаптації**, а не як готову основу.
