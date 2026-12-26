# NOMAD ВІ 2.1 — FOUNDATION-01: звіт про виконання

**Ревізія:** R00 FOUNDATION (`FOUNDATION-01`) · версія `2.1.0`
**Дата:** 2026-12-17 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Старий проєкт:** `D:\NOMAD AI CHAT\NOMAD AI\` — read-only, **не змінено** (22 165 файлів, 0 змін, 0 нових, 0 відсутніх).

---

## 1. Що реалізовано

- **Структура модульного моноліту** (один процес, спільне ядро, єдиний API):
  `src/Nomad.Core`, `src/Nomad.Chat`, `src/Nomad.Ai`, `src/Nomad.Api`, `src/Nomad.Cli`, `tests/Nomad.Tests`,
  `web/`, `tools/`, `docs/` (`specs/` — 47 файлів ТЗ 2.1, `NOMAD_DEV_LOG.md`, `ERRORS.md`, `ERRORS-DEV.md`,
  `REPORT.md`, `FILES_CHANGED.txt`, `TEST_RESULTS.md`), `config/nomad.json`, `data/`, `VERSION.txt`, `nomad.root`,
  `Directory.Build.props`, `Nomad.slnx`, `.gitignore`, `BACKLOG.md`, лаунчери `Start.bat`, `Start.ps1`, `Start-Dev.bat`,
  `start.sh`, `start-dev.sh`.
- **Root discovery:** `--root` → `NOMAD_ROOT` → маркер `nomad.root` у предках (≤8 рівнів) → каталог програми.
  CWD не впливає; диски не скануються; пробіли/Unicode підтримуються; запис лише в корінь NOMAD.
- **Конфігурація:** `config/nomad.json` (версія формату, мови, API, ресурси, режими AI AUTO/BASIC/MANUAL, сховище,
  безпека, журнал; без секретів) з перевіркою і зрозумілими помилками; `config/nomad.local.json` створюється під час
  першого запуску, містить лише випадковий 48-hex `api.authToken`, у `.gitignore`, не потрапляє в portable-пакет.
- **Журналювання:** `data/logs/nomad-YYYYMMDD.log` — дата/час, рівень, джерело, опис, контекст; ротація за добою й
  розміром; маскування секретів; придушення однакових повторів; очищення за `retentionDays`.
- **SQLite:** нова БД `data/nomad.db`, `PRAGMA user_version`, транзакційні версійні міграції, резервна копія перед
  міграцією наявної БД (`data/backups/`), захист від новішої схеми (`NOMAD_DB_SCHEMA_NEWER`), схема v1 (`settings`, `system_events`).
  Стара БД не мігрується; файли БД/WAL/SHM не видаляються.
- **Єдина модель помилок:** `NomadError` (стабільний код, категорія, повідомлення, контекст, відновлюваність, критичність)
  + JSON-конверт `{ "error": { … } }`; однаковий вивід для API і CLI.
- **Безпека:** `PathGuard` (traversal, reparse points, дозволені корені), `SecretRedactor`, `PromptGuard`;
  `ArchiveGuard` не переносився (у FOUNDATION не потрібен).
- **Ресурси:** CPU-only; ліміт CPU ≤50 % (Windows Job Object, hard cap); резерв RAM ≥20 %; правило 10 GiB лише для тому
  кореня; профіль `LOW_RESOURCE` (авто за RAM ≤8 ГБ або ≤2 ядер, або явно в конфізі); чесні статуси сумісності.
- **Локальний API:** Kestrel на `127.0.0.1` (порт 8420 з конфігу), LAN вимкнено; `/health`, `/status`, `/` (мінімальна
  сторінка стану), 404 у єдиному форматі; зрозуміла помилка зайнятого порту; коректне завершення.
- **CLI:** `status`, `help`, `info`, `exit` (+ `serve`, `--root`); українською, UTF-8; тонкий клієнт (стан отримує через
  локальний HTTP API); невідомі команди не передаються в shell.
- **Лаунчери:** portable (`Start.bat`, `Start.ps1`, `start.sh`) працюють лише з `app/nomad(.exe)`; dev (`Start-Dev.bat`,
  `start-dev.sh`) — через `.NET SDK` (`NOMAD_DOTNET` або PATH); `tools/build-portable.ps1|sh` публікують self-contained `app/`.
- **Тести:** 20 xUnit-тестів (root discovery, конфігурація, БД/міграції/бекап/відкат, безпека, інтеграційний HTTP API).

## 2. Що працює (перевірено)

- Збірка `Nomad.slnx` (Release): **0 попереджень, 0 помилок**; self-contained публікація `app/` офлайн.
- `app/nomad.exe` (portable, self-contained): `help`, `status`, `info`, `exit`, інтерактивний режим, `serve`.
- Визначення кореня: маркер (з будь-якого CWD), `--root`, `NOMAD_ROOT`, portable-копія з CWD `C:\Windows`.
- `/health` і `/status` (200, коректний JSON, лише loopback `127.0.0.1:8420`); 404-конверт; сторінка `/`.
- Створення нової БД (схема v1, `user_version=1`), журнал, overlay-конфігурація першого запуску.
- Робота без LLM та без інтернету: `llm=NOT_CONFIGURED`, `chat/ai=NOT_IMPLEMENTED`, єдиний сокет — loopback.
- Зайнятий порт: другий `serve` → `NOMAD_API_PORT_IN_USE`; `status` при запущеному екземплярі використовує його.
- Коректне завершення `serve` за Ctrl+Break/Ctrl+C (exit 0, записи в журналі).
- Помилки конфігурації (порт поза діапазоном, невалідний JSON, відсутній файл) — зрозумілі повідомлення, exit 1, без побічних файлів.
- Лаунчери: `Start.bat` (повністю), `Start-Dev.bat` (з `NOMAD_DOTNET` / без нього), `start.sh` (під Git Bash),
  `start-dev.sh` (повідомлення без dotnet), `Start.ps1` (з `-ExecutionPolicy Bypass`).
- Старий NOMAD не змінено (порівняння з відбитком: 22 165 файлів, 0 розбіжностей).

## 3. Що частково працює

- **Ліміт CPU:** жорсткий ліміт ≤50 % реалізовано й перевірено на Windows (Job Object, `WindowsJobObject`). На Linux
  політика лише декларується (`CpuLimit.Mechanism = Unsupported`), бо Linux-гілка не тестувалася (`NOT_TESTED`).
- **Резерв RAM ≥20 %:** перевіряється і відображається, але не блокує запуск (лише попередження в журналі) — свідоме
  рішення, щоб NOMAD запускався на завантажених ПК.
- **`api.authToken`:** генерується в локальному overlay, але поки не перевіряється на `/health` і `/status`
  (у FOUNDATION лише read-only endpoints; перевірка авторизації — разом із CHAT-endpoints у MINIMAL-01).
- **`Start.ps1`:** на хості з `ExecutionPolicy = Restricted` запускається лише з `-ExecutionPolicy Bypass`;
  основний лаунчер Windows — `Start.bat`.
- **Dev-режим:** `src/Nomad.Cli/bin/.../nomad.exe` (framework-dependent) потребує встановленого .NET runtime або
  `DOTNET_ROOT`; `Start-Dev.bat`/`start-dev.sh` використовують `dotnet run`, тому працюють за наявності SDK.

## 4. Що відкладено (не входило в FOUNDATION-01)

- NOMAD CHAT (WEB/CLI діалоги, історія), Wiki, FAQ, перекладач, довготривала пам’ять.
- LLM-рушії, менеджер моделей, зовнішні провайдери, Conductor, Tool Broker, керування ПК, агенти, голос, OCR/Vision, мобільний клієнт.
- `GgufReader` і `ArchiveGuard` — не переносилися (не потрібні у FOUNDATION).
- Окремий legacy-профіль runtime для старих ОС (див. `BACKLOG.md`).
- Ініціалізація Git-репозиторію (`.gitignore` підготовлено, але рішення власника).

## 5. Як запускається NOMAD

**Portable (рекомендовано для користувача):**
```
Start.bat                 # Windows: інтерактивний CLI + локальний API
Start.bat status          # одноразовий статус
Start.bat serve           # лише API: http://127.0.0.1:8420/health, /status
Start.ps1 status          # PowerShell (за потреби -ExecutionPolicy Bypass)
```
```
./start.sh                # Linux (потрібен app/nomad, зібраний tools/build-portable.sh)
```
**Збірка portable-пакета:** `powershell -ExecutionPolicy Bypass -File tools\build-portable.ps1` (або `tools/build-portable.sh`)
→ self-contained `app/` (≈109 МБ для win-x64), після чого `Start.bat` працює без SDK і без PATH.

**Режим розробки (потрібен .NET 10 SDK):**
```
Start-Dev.bat help        # dotnet run --project src\Nomad.Cli -c Release -- help
set NOMAD_DOTNET=<шлях до dotnet.exe>   # якщо dotnet не в PATH
```
**Прямий запуск:** `app\nomad.exe [status|info|help|exit|serve] [--root <шлях>]`.

**Корінь:** визначається відносно програми (`nomad.root`), через `NOMAD_ROOT` або `--root`; CWD значення не має.
**Дані:** `data/nomad.db`, `data/logs/`, `data/backups/`; локальні налаштування — `config/nomad.local.json`.

## 6. Технології та runtime

- **Мова/платформа:** C# / .NET 10 (`net10.0`), ASP.NET Core Minimal API (`WebApplication.CreateSlimBuilder`, Kestrel),
  `Microsoft.Data.Sqlite 11.0.0` (SQLite 3.53.4, bundle e_sqlite3), `System.Text.Json`, xUnit 2.9.3 + Microsoft.NET.Test.Sdk 17.14.1.
- **Чому .NET 10:** доступний у середовищі розробки портативний SDK 10.0.405 і runtime 10.0.16, офлайн-збірка без нових
  залежностей; старий NOMAD також на .NET 10, але вибір зроблено не «автоматично»: профіль сумісності в `/status`
  повідомляє чесно — `modern-windows-x64` → `SUPPORTED_TESTED` (перевірено на Windows 10 19045 x64),
  `legacy-windows-x64` та x86 → `NOT_SUPPORTED`, `linux-x64` → `NOT_TESTED`, інші → `NOT_SUPPORTED`.
- **Portable-пакет:** self-contained `win-x64` публікація в `app/` (не потребує встановленого .NET на цільовій машині);
  для Linux передбачено `tools/build-portable.sh` (`linux-x64`), але він не тестувався (`NOT_TESTED`).
- **Питання legacy-ОС:** для Windows 7/8/8.1 та x86 поточний runtime не підходить; можливі окремі профілі
  (наприклад, старіший .NET або .NET Framework) задокументовано як рішення на майбутнє в `BACKLOG.md`;
  надскладна багатоплатформна інфраструктура в межах FOUNDATION не створювалася.

## 7. Компоненти, перенесені зі старого NOMAD (v2.4.0)

| Файл NOMAD 2.1 | Оригінал | Зміни |
|---|---|---|
| `src/Nomad.Core/NomadPaths.cs` | `src/Nomad.Core/NomadPaths.cs` | Прибрано legacy-каталоги, додано `RootSource`, маркер ≤8 рівнів, `IsWithinRoot`, `Display` |
| `src/Nomad.Core/Security/PathGuard.cs` | `src/Nomad.Core/Security/PathGuard.cs` | Адаптовано під `NomadConfig` 2.1 і `NomadException` |
| `src/Nomad.Core/Security/SecretRedactor.cs` | `src/Nomad.Core/Security/PromptGuard.cs` (клас `SecretRedactor`) | Виділено в окремий файл |
| `src/Nomad.Core/Security/PromptGuard.cs` | `src/Nomad.Core/Security/PromptGuard.cs` | Спрощено, прості залежності |

Кожен перенесений файл має позначку `Origin: NOMAD legacy v2.4.0 / <оригінальний шлях> / FOUNDATION-01`.
Не переносилися: машинні конфігурації, секрети, `.opencode`, старі бінарники, стара БД, runtime-governance модулі,
режими Fast/Deep/Vision, `GgufReader`, `ArchiveGuard`, старий `ResourceGuard` (замінено компактним `ResourcePolicy`).
Решта коду FOUNDATION-01 (`NomadConfigLoader`, `NomadLogger`, `NomadDatabase`, `NomadError`, `NomadApplication`,
`NomadApiHost`, `SystemStatusService`, `ChatModule`, `AiModule`, CLI) написана заново.

## 8. Створені та змінені файли

Повний перелік — у `docs/FILES_CHANGED.txt`. Коротко:
- **Корінь:** `VERSION.txt`, `nomad.root`, `Directory.Build.props`, `Nomad.slnx`, `.gitignore`, `BACKLOG.md`,
  `Start.bat`, `Start.ps1`, `Start-Dev.bat`, `start.sh`, `start-dev.sh`.
- **`config/`:** `nomad.json` (створено); `nomad.local.json` (генерується під час першого запуску, не є вихідним файлом).
- **`src/Nomad.Core`:** `Nomad.Core.csproj`, `NomadInfo.cs`, `NomadPaths.cs`, `Errors/NomadError.cs`,
  `Configuration/NomadConfig.cs`, `Logging/NomadLogger.cs`, `Security/PathGuard.cs`, `Security/SecretRedactor.cs`,
  `Security/PromptGuard.cs`, `Resources/ResourcePolicy.cs`, `Storage/NomadDatabase.cs`.
- **`src/Nomad.Chat`:** `Nomad.Chat.csproj`, `ChatModule.cs` (каркас).
- **`src/Nomad.Ai`:** `Nomad.Ai.csproj`, `AiContracts.cs` (каркас і контракти AUTO/BASIC/MANUAL).
- **`src/Nomad.Api`:** `Nomad.Api.csproj`, `Contracts.cs`, `PlatformProfile.cs`, `NomadApplication.cs`,
  `SystemStatusService.cs`, `NomadApiHost.cs`.
- **`src/Nomad.Cli`:** `Nomad.Cli.csproj`, `Program.cs`, `CliRenderer.cs`.
- **`tests/Nomad.Tests`:** `Nomad.Tests.csproj`, `AssemblyInfo.cs`, `TestWorkspace.cs`, `RootDiscoveryTests.cs`,
  `ConfigTests.cs`, `DatabaseTests.cs`, `SecurityTests.cs`, `ApiIntegrationTests.cs`.
- **`web/`:** `index.html` (мінімальна сторінка стану).
- **`tools/`:** `build-portable.ps1`, `build-portable.sh`.
- **`docs/`:** `NOMAD_DEV_LOG.md`, `ERRORS.md`, `ERRORS-DEV.md`, `REPORT.md`, `FILES_CHANGED.txt`, `TEST_RESULTS.md`
  (створено у FOUNDATION-01); `CURRENT_STATE.md`, `REUSE_MAP.md`, `REPLACEMENT_LIST.md`, `MIGRATION_PLAN.md`,
  `BACKUP_MANIFEST.md` (створено у TRANSITION-01); `specs/` (47 файлів, розпаковано з `NOMAD_VI_TZ_SPECIFICATIONS_2.1.zip`).
- **Генероване/службове (не є вихідним кодом):** `app/` (self-contained публікація), `bin/`, `obj/`,
  `data/nomad.db`, `data/logs/nomad-20261217.log`, `data/backups/`, `config/nomad.local.json`.

## 9. Результат двох циклів перевірки

- **Цикл 1.** Збірка: 2 ітерації через розбіжність імен властивостей `ConfigLoadResult` (DEV-001, DEV-002) → успіх.
  Тести: 19/20 → виправлено хибну перевірку тесту (DEV-003) → 20/20. Запуск portable-пакета: `help`, `status`, `info`,
  інтерактивний режим, `serve` + `/health` + `/status`, loopback-only, 404-конверт, створення БД/журналу/overlay —
  успішно. Виявлено косметичний дефект CLI (`True` замість «ок», DEV-004), помилку харнесу (DEV-005) і дефект `Start.bat`
  (неекрановані дужки, DEV-006).
- **Цикл 2.** Виправлено DEV-004, DEV-005, DEV-006; перебудовано й перепубліковано `app/`. Повторно: збірка 0/0,
  тести 20/20, харнес 24/24 (включно з коректним завершенням `serve`, `--root` з пробілами/Unicode, `NOMAD_ROOT`,
  portable-копією з CWD `C:\Windows`, помилками конфігурації), лаунчери працюють, старий проєкт не змінено (0 розбіжностей).

Деталі — `docs/TEST_RESULTS.md`; помилки розробки — `docs/ERRORS-DEV.md`; залишкові некритичні питання — `BACKLOG.md`.

**MINIMAL-01 не розпочинався** (згідно із завданням).
