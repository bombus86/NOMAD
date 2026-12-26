# NOMAD ВІ 2.1 — FOUNDATION-01: результати перевірок

**Дата:** 2026-12-17 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Середовище:** Windows 10 (10.0.19045) x64, 4 логічних ядра, 7,8 ГБ RAM, том `D:\` 26,45 ГБ вільно.
**Інструменти:** портативний .NET SDK 10.0.405 (runtime 10.0.16) зі старого проєкту (лише читання/запуск, у старий проєкт нічого не записувалося);
NuGet-кеш `C:\Users\bombu\.nuget\packages` (офлайн); Python 3.13 для перевірочного харнесу поза проєктом.
**Правило:** максимум два цикли перевірки.

---

## Цикл 1

### 1. Збірка

| Крок | Команда | Результат |
|---|---|---|
| Спроба 1 | `dotnet build Nomad.slnx -c Release` | ❌ 4 помилки CS1061 у `Nomad.Api/SystemStatusService.cs` (`LocalPresent`/`LocalCreatedThisRun` замість `LocalConfigPresent`/`LocalConfigCreated`) → виправлено (DEV-001) |
| Спроба 2 | `dotnet build Nomad.slnx -c Release` | ❌ 4 помилки CS1061 у `tests/Nomad.Tests/ConfigTests.cs` (та сама розбіжність) → виправлено (DEV-002) |
| Спроба 3 | `dotnet build Nomad.slnx -c Release` | ✅ 0 попереджень, 0 помилок; `Nomad.Core`, `Nomad.Chat`, `Nomad.Ai`, `Nomad.Api`, `Nomad.Cli` (→ `nomad.dll`), `Nomad.Tests` |
| Portable | `dotnet publish src/Nomad.Cli -c Release -r win-x64 --self-contained true -o app` | ✅ офлайн, `app/` ≈ 109 МБ, `app/nomad.exe` |

### 2. Тести

| Крок | Команда | Результат |
|---|---|---|
| Спроба 1 | `dotnet test tests/Nomad.Tests -c Release` | ⚠️ 19/20; FAIL `ConfigTests.Load_CreatesLocalOverlay_WithRandomToken_AndKeepsBaseUnchanged` — хибна перевірка тесту (DEV-003) → виправлено тест |
| Спроба 2 | `dotnet test tests/Nomad.Tests -c Release` | ✅ 20/20 |

Покриті класи: `RootDiscoveryTests` (4), `ConfigTests` (7), `DatabaseTests` (4), `SecurityTests` (4), `ApiIntegrationTests` (1, реальний HTTP на вільному loopback-порту).

### 3. Запуск NOMAD (portable `app/nomad.exe`, CWD — сторонній каталог `C:\Users\bombu\WorkBuddy AI\2026-12-17-23-22-26`)

| Перевірка | Результат | Доказ |
|---|---|---|
| `nomad help` | ✅ | українська довідка, exit 0 |
| `nomad status` (CWD ≠ корінь) | ✅ | `Корінь: D:\NOMAD AI CHAT\NOMAD (джерело: Marker, маркер: є)`; overlay створено; `data/nomad.db` схема v1/1; API `http://127.0.0.1:8420` |
| `nomad info` | ✅ | exit 0, відомості про продукт/платформу/корінь/БД |
| `nomad exit` | ✅ | exit 0 |
| Невідома команда `frobnicate` | ✅ | exit 2, `NOMAD_CLI_UNKNOWN_COMMAND`, повідомлення «не передана в системний shell», файл не створено |
| Невідома опція `--bogus` | ✅ | exit 2, `NOMAD_CLI_INVALID_ARGUMENT` |
| Інтерактивний режим (pipe: `status`, `info`, `help`, `bogus`, `exit`) | ✅ | exit 0; усі команди відпрацювали, `bogus` → помилка в stderr |
| Створення нової БД | ✅ | `data/nomad.db` 28 672 Б, `PRAGMA user_version = 1`, таблиці `settings`, `system_events`, подій: 1 |
| Конфігурація першого запуску | ✅ | `config/nomad.local.json`: `{"version":1,"api":{"authToken":"<48 hex>"}}`; `config/nomad.json` не змінився |
| Журнал | ✅ | `data/logs/nomad-20261217.log`: старт, CPU-ліміт, міграція v1, створення overlay, запуск/зупинка API, вихід |
| `serve` → `GET /health` | ✅ | 200, `{"status":"ok","service":"NOMAD","version":"2.1.0","revision":"FOUNDATION-01",...}` |
| `serve` → `GET /status` | ✅ | 200, `status=ok`, `schemaVersion=1`, `platform.profile=modern-windows-x64`, `profileStatus=SUPPORTED_TESTED`, `root.source=Marker`, `config.status=ok`, `database.status=ok`, `api.host=127.0.0.1`, `allowLan=false`, `ai.llmStatus=NOT_CONFIGURED`; компоненти: core/config/logging/storage/resources/api=`READY`, chat/ai=`NOT_IMPLEMENTED`, llm=`NOT_CONFIGURED` |
| `GET /` | ✅ | 200, HTML-сторінка стану |
| `GET /no-such-endpoint` | ✅ | 404, `{"error":{"code":"NOMAD_API_NOT_FOUND",...}}` |
| Лише loopback | ✅ | `netstat`: `TCP 127.0.0.1:8420 LISTENING`, PID = PID процесу `serve`; жодного `0.0.0.0` |
| Другий `nomad status` під час `serve` | ⚠️ FAIL харнесу (помилка підрядка в харнесі, DEV-005); продукт: exit 0, «(Стан отримано від уже запущеного NOMAD на 127.0.0.1:8420)» | перевірено вручну — працює |
| Другий `serve` під час `serve` | ✅ (вручну) | exit 1, `Помилка [NOMAD_API_PORT_IN_USE]: Порт 8420 зайнятий іншим процесом…` |
| Запуск без LLM | ✅ | `models/` відсутній, `llm=NOT_CONFIGURED`, запуск не блокується |
| Запуск без інтернету | ✅ | застосунок не звертається до мережі; єдиний сокет — loopback 127.0.0.1:8420 |

**Підсумок Циклу 1:** збірка й тести пройшли після виправлень; харнес виконав 13 перевірок (12 PASS, 1 FAIL через власну помилку);
харнес аварійно завершився на форматуванні деталей, тому перевірки «коректне завершення `serve`», «варіанти root discovery
(`--root`, `NOMAD_ROOT`, portable-копія)» і «помилки конфігурації» у Циклі 1 не виконалися. Виявлено косметичний дефект CLI (DEV-004).

---

## Цикл 2 (виправлення + повторна перевірка)

**Виправлено**
- `src/Nomad.Cli/CliRenderer.cs`: `ReserveLabel(bool?)` → «ок»/«порушено»/«н/д» замість `True`/`False` (DEV-004).
- `Start.bat`: прибрано неекрановані дужки з `echo` у блоці `if (...)`; `.bat` → CRLF (DEV-006).
- `Start-Dev.bat`: CRLF; `Start.ps1`, `tools/build-portable.ps1`: CRLF + UTF-8 BOM (DEV-006).
- Перевірочний харнес: виправлено підрядок і форматування деталей (DEV-005).
- Перебудовано `Nomad.slnx` (Release, 0 попереджень / 0 помилок) і перепубліковано `app/` (self-contained win-x64).

**Повторна перевірка (24/24 PASS)**

| # | Перевірка | Результат |
|---|---|---|
| 1 | Невідома команда не передається в shell (exit 2, `NOMAD_CLI_UNKNOWN_COMMAND`, без побічних файлів) | ✅ |
| 2 | Невідома опція → exit 2, `NOMAD_CLI_INVALID_ARGUMENT` | ✅ |
| 3 | `nomad exit` → exit 0 | ✅ |
| 4 | `nomad info` → exit 0, український вивід | ✅ |
| 5 | Інтерактивний режим (status/info/help/bogus/exit) зі стороннього CWD | ✅ |
| 6 | Порт 8420 вільний до старту | ✅ |
| 7 | `serve` стартує, `/health` → 200 | ✅ |
| 8 | `/health` JSON: `status=ok`, `version=2.1.0`, `revision=FOUNDATION-01`, `service=NOMAD` | ✅ |
| 9 | `/status` JSON: усі обов’язкові поля, компоненти, `llm=NOT_CONFIGURED` | ✅ |
| 10 | `GET /` → 200, HTML | ✅ |
| 11 | `GET /no-such-endpoint` → 404, конверт `NOMAD_API_NOT_FOUND` | ✅ |
| 12 | `netstat`: слухає лише `127.0.0.1:8420` | ✅ |
| 13 | PID слухача = PID процесу `serve` | ✅ |
| 14 | Другий `nomad status` використовує запущений екземпляр (exit 0, «уже запущеного NOMAD») | ✅ (раніше FAIL через харнес) |
| 15 | Другий `serve` → exit 1, `NOMAD_API_PORT_IN_USE` з текстом-підказкою | ✅ |
| 16 | Перший екземпляр живий після другої спроби `serve` | ✅ |
| 17 | Коректне завершення `serve` за CTRL_BREAK → exit 0, «Зупинка NOMAD...» | ✅ |
| 18 | Журнал містить «Локальний API зупинено» і «NOMAD зупиняється» | ✅ |
| 19 | `--root "…\NOMAD тест 2.1"` (пробіли + Unicode) → `source=Explicit`, БД створено там | ✅ |
| 20 | `NOMAD_ROOT="…\NOMAD env корінь"` → `source=Environment`, БД створено там | ✅ |
| 21 | Portable-копія (`app/`, `config/`, `nomad.root`, `web/`) у `…\NOMAD portable тест`, запуск з CWD `C:\Windows` → `source=Marker`, корінь = копія, БД і overlay створено в копії, `data/` оригіналу не змінився | ✅ |
| 22 | Некоректний `api.port=80` → exit 1, `NOMAD_CONFIG_VALIDATION_FAILED` з текстом «api.port: має бути в діапазоні 1024–65535», каталог `data/` не створено | ✅ |
| 23 | Некоректний JSON → exit 1, `NOMAD_CONFIG_INVALID_JSON` | ✅ |
| 24 | Відсутній `config/nomad.json` → exit 1, `NOMAD_CONFIG_NOT_FOUND` | ✅ |

**Додатково перевірено після Циклу 2**
- Тести: `dotnet test … --no-build` → 20/20 ✅.
- `nomad status`: рядок резерву тепер «резерв 10 GiB: ок» ✅.
- Лаунчери:
  - `Start.bat help` / `Start.bat status` / `Start.bat bogus` → працює, український текст коректний ✅;
  - `Start-Dev.bat help` без SDK → зрозуміле повідомлення, exit 1 ✅; з `NOMAD_DOTNET=<портативний SDK>` → запускає застосунок ✅;
  - `start.sh help` (Git Bash) → запускає `app/nomad` ✅; `start.sh` без компонента → повідомлення, exit 1 ✅;
  - `start-dev.sh help` без dotnet → повідомлення, exit 1 ✅;
  - `Start.ps1` з `-ExecutionPolicy Bypass` → виконується, exit 0/0/2 для help/status/bogus ✅ (політика хоста `Restricted`, DEV-008);
  - `Start.bat` у порожньому каталозі без `app/` → повідомлення «Не знайдено portable-компонент», exit 1 ✅.
- Старий проєкт: порівняння з `ORIGINAL_FINGERPRINT_BEFORE_20261217-2330.json` → 22 165 файлів, змінено 0, відсутніх 0, нових 0 ✅.
- Шляхів конкретного ПК (`D:\`, `C:\`, `bombu`, `NOMAD AI CHAT`) у коді, конфігурації, лаунчерах, скриптах `tools/` і `web/` немає
  (grep; старі абсолютні шляхи є лише в оціночних документах TRANSITION-01 у `docs/`, де описуються місця зберігання оригіналу) ✅.
- Runtime-журнал: 122 рядки, жодного `[WARN]`/`[ERROR]` за час перевірок ✅.

**Залишкові некритичні питання** — у `BACKLOG.md`.
