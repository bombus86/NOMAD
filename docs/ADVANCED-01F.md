# NOMAD BI 2.1 — ADVANCED-01F: FILESYSTEM & ARCHIVES ENGINE (BL-72)

**Дата:** 2026-12-25 (UTC+02:00)
**ТЗ:** `D:\NOMAD AI CHAT\ADVANCED-01F_FILESYSTEM_ARCHIVES_ENGINE_UA.txt` (204 рядки)
**Корінь проєкту:** `D:\NOMAD AI CHAT\NOMAD` (визначено за `nomad.root` / `nomad.identity.json`; шлях із пробілами)
**Версія:** `2.1.0` (EMBEDDING-01) · схема БД **v9** (`advanced01f-filesystem-archive`, без змін)
**Статус:** **IMPLEMENTED / READY FOR ACCEPTANCE** — рішення за власником; етап не оголошується прийнятим самостійно.
**Наступний етап:** ADVANCED-01G (WEB SEARCH & BROWSER FOUNDATION) — не розпочинався (ТЗ §26).

---

## 1. Мета та результат

Реалізувати Filesystem Engine і Archive Engine NOMAD BI 2.1: файлові операції (метадані, каталоги, копіювання/переміщення/перейменування/пакетне перейменування, кошик і відновлення, пошук, хешування, порівняння каталогів, дублікати) та архіви (ZIP повністю; TAR/TAR.GZ/GZIP через вбудований провайдер; 7z/RAR — через провайдерну архітектуру, чесно `PROVIDER_UNAVAILABLE`), де **всі зміни проходять через наявний Tool Broker** (рівень A — автоматично, B — підтвердження з TTL, C — заборонено), з Dry Run, захистом робочої області (Path Traversal, Zip Slip, symlink/junction/reparse, NTFS ADS, пристрої, ліміти, zip-бомби), портативністю (корінь через `nomad.root`), без обов'язкового інтернету й без автоматичного завантаження провайдерів.

**Результат:** етап виконано в режимі «не переписувати працездатні компоненти» (ТЗ §2): більша частина 01F уже була в дереві (Filesystem Engine, Archive Engine, інструменти, безпека, кошик, Tool Broker, WEB/CLI/API, тести `FilesystemEngineTests`); у цій сесії **інвентаризовано наявне**, **доповнено відсутнє** (Orchestrator: вікно «за тиждень», уточнення для «в архів»; Task Planner: кроки з `ToolId`/`Parameters` і шаблон файлових операцій; виправлено дефект створення TAR/TAR.GZ), **додано 15 нових тестів** (архіви/безпека/інтеграція), виконано **повну регресію 252/252**, перепубліковано `app\`, пройдено **перевірку портативності 25/25** на перенесеній копії.

---

## 2. Аналіз наявної реалізації (01F.1)

| Компонент ТЗ | Стан до сесії | Дія цієї сесії |
|---|---|---|
| Filesystem Engine: `FilesystemEngineCore.cs` (`FsOps`, `ToolWorkspace`-інтеграція, `HasDiskSpace`), `FilesystemEngineTools.cs`, `FilesystemEngineTools2.cs` | Реалізовано: `filesystem.exists/stat/tree/search/hash/mkdir/copy/move/rename/trash/restore/trash_list/compare/duplicates` (14 інструментів) | Без змін; покрито новими тестами (безпека, інтеграція) |
| Базові файлові інструменти 01E: `FilesystemTools.cs` (`filesystem.info/list/read_text/write_text`) | Реалізовано | Без змін |
| Archive Engine: `ArchiveEngine.cs` (`ArchiveFormats`, `ArchiveProviderCatalog`, `ArchiveLimits`, `Scan`, `CheckEntries`, `TestAsync`, `ExtractAsync`, `ExtractOneAsync`, `CreateAsync`) | Реалізовано; **дефект**: створення TAR/TAR.GZ падало `ObjectDisposedException` (потік закривався до `FlushAsync`) | **Виправлено** (TAR/TAR.GZ/GZIP-гілка `CreateAsync`) |
| Архівні інструменти: `ArchiveTools.cs` (`archive.capabilities/info/list/test/create/extract/extract_selected`) | Реалізовано (7 інструментів) | Без змін; покрито новими тестами |
| Безпека: `ToolWorkspace` (traversal, escape, ADS, пристрої, зарезервовані імена, reparse points, UNC), `ArchiveEngine` (Zip Slip, абсолютні/дискові шляхи, symlink-записи, ліміти кількості/розміру/глибини/коефіцієнта стиснення, шифрування) | Реалізовано | Без змін; покрито новими тестами (zip-slip, absolute, drive, ADS, symlink, бомба, шифрування, junction, пристрої) |
| Кошик: `tool_trash` (схема v9), `filesystem.trash/restore/trash_list`, `workspace\trash` у корені | Реалізовано | Без змін; перевірено в тестах і на перенесеній копії |
| Tool Broker: рівні A/B/C, підтвердження, TTL, Dry Run, журналювання, маскування секретів | Реалізовано в 01E | Без змін (усі нові сценарії — через брокер) |
| Orchestrator: NL-інтенти uk/ru/en (`Fs*IntentRegex`, `TryParseFsIntent`, `BuildFsAnalysis`, `HandleToolIntentAsync`) | Реалізовано: створення папки, показ файлів, пошук PDF, копіювання, перейменування, zip/unzip, порівняння, дублікати, відновлення | **Додано**: `fs_recent` («файли за тиждень» → `filesystem.search` з `modifiedAfter` = −7 днів; uk/ru/en); **виправлено**: «Запакуй папку docs в архів» більше не вважає слово «архів» назвою архіву → уточнення (`fs_clarify`) |
| Task Planner: `TaskPlannerService.cs` | Кроки плану без `ToolId`/`Parameters`; шаблону файлових операцій не було | **Додано**: `StepDraft.ToolId/Parameters` → `task_plan_steps.tool_id/tool_parameters`; шаблон «files» (6 кроків із Tool ID: `filesystem.tree` → `filesystem.search` → `filesystem.list` → `archive.create` → `archive.test` → `filesystem.write_text`); ручний запуск кроку через брокер |
| WEB вкладка «Інструменти» (`web/index.html`) | Реалізовано в 01E (перелік, запуск, заявки, історія) | Без змін (універсальна для всіх інструментів); API-паритет перевірено тестом; візуальний браузерний прогін — BL-67 |
| CLI `/tools` (`ChatService.cs`, `CliRenderer.cs`) | Реалізовано в 01E (`list/info/run/status/pending/approve/reject/cancel/history/enable/disable/...`) | Без змін; перевірено наскрізним тестом (`archive.list`, `archive.create` + approve, `filesystem.mkdir` + reject, `info`, `history`) |
| API Tool Broker (`NomadApiHost.cs`) | Реалізовано в 01E (`/api/tools*`, `/api/tool-requests*`) | Без змін; перевірено наскрізним тестом |
| SQLite v9 (`advanced01f-filesystem-archive`, `tool_trash`) | Наявна, робоча БД v9 | Без змін (версія не підвищувалася, `tool_trash` не перестворювався) |
| Тести | `FilesystemEngineTests` (наявні), регресія 237/237 | **+15 нових** (`Advanced01FArchiveTests` 10, `Advanced01FIntegrationTests` 5) |

---

## 3. Що змінено в цій сесії

### 3.1 Код (3 файли, мінімальні правки)

| Файл | Зміна |
|---|---|
| `src\Nomad.Chat\Orchestrator.cs` | 1) Новий інтент `fs_recent` («файли за тиждень/неделю/for the week», uk/ru/en): `FsFileWordRegex`, `FsPeriodRegex`, `FsRecentPathRegex`, `IsRecentFilesIntent`, `NormalizeFsArg` → `filesystem.search` з `path` (або `.`), `recursive=true`, `modifiedAfter = DateTime.Now.AddDays(-7).ToString("yyyy-MM-dd")`, за наявності «PDF» — `extension=pdf`; `!recent` вимикає гілки «покажи файли»/«знайди PDF», щоб не перехоплювати тижневий запит. 2) У гілці `FsZipIntentRegex`: слова-маркери «архів/архив/archive/zip/архів./zip-архів» у позиції призначення трактуються як відсутній аргумент → маршрут Clarification (`fs_clarify`), а не вигадана назва архіву. |
| `src\Nomad.Chat\TaskPlannerService.cs` | `StepDraft` отримав `ToolId` і `Parameters`; `PlanAsync` переносить їх у `TaskPlanStepInput` (`tool_id`, `tool_parameters`); `BuildDeterministicDraft` для файлових/архівних цілей (`zip|архів|архив|archive|compress`) будує шаблон «files»: 1 `filesystem.tree` {path:"."} A → 2 `filesystem.search` {path:".",recursive:true} A → 3 `filesystem.list` {path:"."} A → 4 `archive.create` B → 5 `archive.test` A → 6 `filesystem.write_text` B (кожен крок залежить від попереднього; `MissingCapabilities` порожні, бо Tool ID є в реєстрі брокера). Кроки не виконуються автоматично — лише вручну (`ExecuteStepAsync`), рівень B → заявка брокера. |
| `src\Nomad.Chat\Tools\ArchiveEngine.cs` | **Дефект**: у `CreateAsync` для TAR/TAR.GZ `outFs` закривався (`await using (target)`) до `FlushAsync` → `ObjectDisposedException: Cannot access a closed file` для чистого TAR. Виправлено: `GZipStream(leaveOpen: true)` закривається окремо, `TarWriter(..., leaveOpen: true)`, після запису — `gzip.FlushAsync` → `gzip.DisposeAsync` → `outFs.FlushAsync`. |

### 3.2 Нові тести

| Файл | `[Fact]` | Покриття |
|---|---|---|
| `tests\Nomad.Tests\Advanced01FArchiveTests.cs` | 10 | `archive.capabilities` (ZIP writable; 7z/RAR `PROVIDER_UNAVAILABLE`); 7z/RAR info/list/test/extract/create → `ProviderUnavailable`, нічого не створюється; ZIP повний цикл (dry-run, рівень B, конфлікт, list/info/test, extract_selected dry-run/approved/невідомий запис, повторний extract → конфлікт, `overwrite=true`), Unicode-імена; TAR/TAR.GZ/GZIP (створення/перегляд/тест/розпакування, GZIP відхиляє папку); пошкодження/невідомий формат (`ArchiveInvalid`, `UnsupportedFormat`, `ArchiveCorrupted`, `PartialChanges`, `partial_changes_possible`, без тимчасових файлів); вкладений архів не розпаковується автоматично; небезпечні записи (Zip Slip `../evil.txt`, `docs/../../evil.txt`, `/etc/evil.txt`, `C:/Windows/evil.txt`, `docs/a.txt:stream`, symlink-запис) → `ArchiveUnsafe` до будь-якого запису; шифрований ZIP → `ArchiveEncrypted`, пароль не потрапляє в заявки/історію/журнал/БД (`password` → `***`); ліміти (кількість записів, коефіцієнт стиснення) → `ArchiveLimitExceeded`; безпека файлової системи (traversal, вихід за workspace, UNC/`\\?\`/`\\.\`/`C:rel`, ADS, `CON`/`NUL.txt`/`COM1`/`LPT1`/`name.`, junction → відмова для stat/mkdir/copy/search, tree/search не витікають вміст, symlink якщо створюється). |
| `tests\Nomad.Tests\Advanced01FIntegrationTests.cs` | 5 | Orchestrator NL (uk/ru/en): читальні інтенти через брокер (показ файлів, PDF, «за тиждень» uk/ru/en з вікном 7 днів, дублікати, порівняння); змінні інтенти (mkdir/copy/rename) → `tool_approval_required`, pending із `source=Orchestrator`, «Так» → `tool_approved`, «Ні» → `tool_rejected`; уточнення для неповних запитів (uk/ru/en) → `intent=clarify`, `warning=missing_information`; zip/unzip/trash/restore через Orchestrator із підтвердженням у чаті; Task Planner: `PlanAsync` → 6 кроків із точними Tool ID, рівні B для кроків 4 і 6, кроки не виконуються автоматично, `ExecuteStep` до залежностей → `NOMAD_PLAN_DEPENDENCY_NOT_COMPLETED`, ручний прогін 1–3 → Completed, `UpdateStep` параметрів → `ExecuteStep("4")` → `WaitingApproval` (заявка `archive.create`, `source=TaskPlanner`, `PlanId`/`StepId`), approve → ZIP існує; CLI+API наскрізно (host + `/api/settings` uk, API `filesystem.search`/`archive.create`+approve/`archive.list`, CLI `/tools run archive.list`, `/tools run archive.create` → approve, `/tools run filesystem.mkdir` → reject, `/tools info archive.extract` → «Рівень ризику: B», `/tools history`, `GET /api/tools/history?tool=archive.create` → `ApprovalRequested`/`ExecutionSucceeded`). |

### 3.3 Документація та постачання

| Файл | Зміна |
|---|---|
| `docs\ADVANCED-01F.md` | **NEW** — цей звіт (аналіз, зміни, перевірки, підсумок §25) |
| `STATUS.md` | блок ADVANCED-01F (актуальний статус), оновлено шапку |
| `BACKLOG.md` | BL-72 закрито; нові BL-79…BL-81; BL-78 оновлено (третя тестова копія) |
| `docs\MODIFIED_FILES.md` | розділ ADVANCED-01F (3 змінені, 2 нові, документація, службове) |
| `docs\TEST_RESULTS.md` | розділ ADVANCED-01F (збірка, 252/252, нові тести, портативність 25/25) |
| `docs\NOMAD_DEV_LOG.md` | хронологічний запис 2026-12-25 |
| `app\` | перепубліковано `dotnet publish src/Nomad.Cli -c Release -r win-x64 --self-contained true -o app` (356 файлів, 122 796 804 Б; `app\Nomad.Chat.dll` SHA-256 `255825a9b33cb6e08f7da25427d8e015bdc3a80ac9df5a1b688975f2d24c7294` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` = тестова збірка) |
| `.tmp-01f\` | службові логи/докази (не входить до поставки) |

---

## 4. Підетапи (ТЗ §22)

| Підетап | Стан | Зміст |
|---|---|---|
| 01F.1 Аналіз наявної реалізації | DONE | Інвентаризація (§2): наявне не переписувалося; визначено відсутнє (Orchestrator «тиждень»/уточнення, Task Planner Tool ID, дефект TAR) |
| 01F.2 Filesystem Engine | DONE (наявне, перевірено) | 14 інструментів `filesystem.*`; нові тести безпеки та інтеграції |
| 01F.3 Пошук, дублікати, порівняння | DONE (наявне + `fs_recent`) | `filesystem.search/hash/compare/duplicates`; вікно 7 днів в Orchestrator |
| 01F.4 Archive Engine | DONE (наявне + фікс TAR) | ZIP повністю; TAR/TAR.GZ/GZIP; 7z/RAR `PROVIDER_UNAVAILABLE` |
| 01F.5 Безпека, кошик, Dry Run | DONE (наявне, перевірено) | Zip Slip/ADS/symlink/junction/ліміти/шифрування; кошик у корені; Dry Run |
| 01F.6 Tool Broker та інтеграції | DONE (наявне + Orchestrator/Planner) | Усі операції через брокер; NL-інтенти; кроки плану з Tool ID |
| 01F.7 WEB, CLI, API | DONE (наявне, перевірено) | Вкладка «Інструменти», `/tools`, `/api/tools*`; наскрізний тест |
| 01F.8 Тестування та портативність | DONE | 252/252; перенесена копія 25/25 |
| 01F.9 Документація та звіт | DONE | Цей файл + STATUS/BACKLOG/MODIFIED_FILES/TEST_RESULTS/DEV_LOG |

---

## 5. PRE-копія (ТЗ §18)

| Поле | Значення |
|---|---|
| Шлях | `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01F-PRE-20261225-1035\` |
| Дата | 2026-12-25 10:36:39 +02:00 |
| Архів | `NOMAD_ADVANCED-01F-PRE-20261225-1035.zip` — 708 945 975 Б |
| SHA-256 архіву | `08fbf47aebdec691960d37786f746a54091a88b7be21099e3605628128b8c343` |
| Файлів / розпаковано | 291 файл / 788 728 990 Б |
| Виключення | `.git`, `.tmp-01f`, `.tmp-fix`, `.tmp-port01`, `.tmp-res01`, `.tmp-stab01`, `.tmp-stab011`, `app`, `bin`, `obj`, `node_modules`, `data/logs/*` |
| Робоча БД | `nomad.db` 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f` (v9) — копія в PRE, **не змінювалася** |
| Конфіг | `config\nomad.local.json` SHA-256 `fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f` — копія в PRE, **не змінювався** |
| Доказ | `.tmp-01f\pre-backup.json`, `backup-meta.json` |

Одна PRE-копія; повторні копії перед виправленнями не створювалися; попередні копії не видалялися.

---

## 6. Перевірки

### 6.1 Збірка

`dotnet build Nomad.slnx -c Release --nologo` (SDK 10.0.405 з `D:\NOMAD AI CHAT\NOMAD-DEV-RUNTIME\dotnet`) → **0 попереджень, 0 помилок**.

### 6.2 Модульні/інтеграційні тести (xUnit)

| Прогін | Результат | Лог |
|---|---|---|
| Нові тести (1-ша ітерація) | 11/15 — 4 падіння (див. §7) | `.tmp-01f\new-tests-1.log` |
| Нові тести (після виправлень) | 15/15 | `.tmp-01f\new-tests-2.log`, `new-tests-3.log` (10 архівних — 22 с) |
| Повна регресія | **252/252 пройдено, 0 failed, 0 skipped, 4 хв 49 с** | `.tmp-01f\full-tests-1.log` |
| Базова лінія до 01F | 237/237 | попередній етап RESOURCE-01 |

Нових тестів **15** (10 + 5); наявні тести не вимикалися, коректні очікування не змінювалися. Усі дані — синтетичні, тести працюють на ізольованих тимчасових коренях (`TestWorkspace`), робоча БД не відкривалася.

Покриття ТЗ §19: Filesystem (метадані, каталоги, копіювання, переміщення, перейменування, пошук, хешування, порівняння, дублікати, кошик, відновлення — наявні `FilesystemEngineTests` + нові інтеграційні); Archives (створення, перегляд, перевірка, розпакування, вибіркове ZIP, Unicode, пошкодження, конфлікти, скасування, ліміти, відсутній провайдер); Security (Path Traversal, Zip Slip, symlink, junction, reparse, workspace, бомби, зміна параметрів після підтвердження й прострочене підтвердження — наявні `ToolBrokerTests`/`FilesystemEngineTests` + нові); Integration (Tool Broker, Orchestrator, Task Planner, CLI, API, SQLite, журналювання).

### 6.3 Портативність (ТЗ §21) — 25/25 PASS

Перенесена копія: `D:\ADVANCED-01F-PORT\Перенесений корінь 01F\NOMAD-01F` (інше ім'я кореня, пробіли + кирилиця; 658 файлів, 911 800 043 Б; поза робочим коренем; скрипт `.tmp-01f\portability_01f.py`, доказ `.tmp-01f\portability-01f.json`).

| Група | Результат |
|---|---|
| Копія | створена (654 файли в manifest, missing=0, diff=0, extra=0), шлях із пробілами й кирилицею, 23,03 с |
| Конфіг копії | без посилань на оригінальний корінь; відносні шляхи (`engines\llama.cpp\b13368-cpu-x64`, `models\embeddinggemma-2-UD-Q4_K_XL.gguf`), токен збережено |
| Запуск | `Start.bat` → `/health` 200 (3,88 с); `/api/info` → `root.path` = шлях копії, `root.source=Marker`, `version=2.1.0`, `schemaVersion=9` |
| Файлові операції в копії | `filesystem.write_text` (B: WAITING → approve → SUCCEEDED), `mkdir`, `copy`, `search` (знаходить створені файли) — усе в межах кореня копії |
| Архіви в копії | `archive.create` (files=2) → `archive.list` (Unicode: `port-01f/звіт.txt`, `port-01f/sub/копія.txt`) → `archive.test` → `archive.extract` (відновлено в копії) |
| Кошик у копії | `filesystem.trash` → `trashId=trash-20261225-110340-9f7cb0bd`, файли в `<копія>\workspace\trash`; `trash_list` → запис `TRASHED` із БД копії; `filesystem.restore` → відновлено |
| Orchestrator у копії | «Покажи файли в port-01f» → `tool_executed` через Tool Broker |
| Ізоляція | журнали й БД — у копії (`data\logs\nomad-20261225.log`); у робочому корені `workspace` не створювався; `config\*`, `data\nomad.db`, `nomad.root`, `nomad.identity.json` робочого кореня — без змін (SHA-256 до/після) |
| Вихід | `/exit` → rc 0, порт 8420 вільний, залишкових `nomad.exe`/`llama-server.exe` — 0 |

Примітка: перший прогін дав 23/25 через помилку читання полів у скрипті (`rootPath`/`rootSource` замість `root.path`/`root.source`); скрипт виправлено, повторний прогін — 25/25.

### 6.4 Робочий корінь

`data\nomad.db` 729 088 Б SHA-256 `9672fadf…` (mtime 2026-12-24 12:16), `config\nomad.local.json` `fbfeb2b7…`, `config\nomad.json` `4ff31a70…`, `workspace\` відсутній — **не змінювалися**. Попередні копії в `BACKUPS\` не видалялися. `app\` перепубліковано (356 файлів, 122 796 804 Б), відповідає фінальній збірці.

---

## 7. Дефекти, виявлені й виправлені в ході роботи

| № | Дефект | Причина | Виправлення |
|---|---|---|---|
| 1 | `archive.create` для `.tar` → `ObjectDisposedException: Cannot access a closed file` | `ArchiveEngine.CreateAsync`: `outFs` закривався разом із `await using (target)` до `outFs.FlushAsync` | Переписано TAR/TAR.GZ-гілку: `GZipStream(leaveOpen: true)` + `TarWriter(leaveOpen: true)`, окреме закриття gzip, потім `FlushAsync` (1 виправлення) |
| 2 | «Запакуй папку docs в архів» → `tool_failed` замість уточнення | Слово-маркер «архів» захоплювалося як ім'я архіву | У `FsZipIntentRegex`-гілці маркери (`архів/архив/archive/zip`) → відсутнє призначення → `fs_clarify` (1 виправлення) |
| 3 | Тест `Archive_Corrupted...` очікував `partial` у `Data` | Брокер при `Success=false` не зберігає `outcome.Data` | Тест перевіряє `PartialChanges==true` і `Warning=="partial_changes_possible"` (помилка тесту, не продукту) |
| 4 | Тест `/tools info archive.extract` не знаходив «Рівень ризику: B» | Мова відповіді авто-визначилася як англійська через латинські аргументи | Тест встановлює `PUT /api/settings {responseLanguage:"uk"}` (як у `Stabilization011Tests`) |
| 5 | Скрипт портативності 23/25 | Читав `rootPath`/`rootSource` замість `root.path`/`root.source` | Скрипт виправлено → 25/25 |

Циклів фінальної перевірки/виправлення — 2 (у межах ТЗ §27).

---

## 8. Відомі проблеми та BACKLOG (некритично)

| ID | Пріоритет | Опис | Пропозиція |
|---|---|---|---|
| BL-79 | Низький | `FsOps.DiskReserveBytes` = 16 МБ — мінімальний запас вільного місця для `filesystem.copy/move` і `archive.create/extract`; політика ТЗ §4.3 (10 GiB) застосовується окремо `ResourcePolicy.CheckRootVolume` на старті, не до кожної операції. На дисках із малим залишком велика операція може зайти в резерв. | Вирівняти операційний резерв із `resources.diskReserveGb` |
| BL-80 | Низький | Крок Task Planner, що очікує підтвердження (`WAITING`), після approve через брокер/CLI не оновлюється автоматично до `COMPLETED` (лишається `WAITING`, доки користувач не оновить/не перевірить). | Синхронізувати статус кроку за `tool_request_id` після виконання |
| BL-81 | Низький | Шаблон плану «files»: кроки 4–6 (`archive.create`, `archive.test`, `filesystem.write_text`) створюються без попередньо заповнених параметрів (`source`/`destination`/`path`); користувач задає їх через параметри кроку перед ручним запуском. | Виводити параметри з цілі/діалогу або питати перед запуском |
| BL-67 | Низький (з 01E) | Візуальний браузерний прогін вкладки «Інструменти» не виконувався (перевірено API-паритетом і тестами). | Пройти вкладку в реальному браузері |
| BL-78 | Низький | Тестові копії для приймання: `C:\RESOURCE-01\…` (≈907 МБ), `C:\PORTABILITY-01\…` (≈910 МБ), `D:\ADVANCED-01F-PORT\Перенесений корінь 01F\NOMAD-01F` (≈912 МБ) — видалити після приймання власником. | Видалення за рішенням власника |

Поза обсягом (ТЗ §23): браузерна автоматизація, вебпошук, завантаження з інтернету, встановлення програм, довільний PowerShell/CMD, GUI Automation, хмарні файлові сервіси, автоматичне очищення дисків, автоматичне видалення дублікатів — не реалізовувалися.

---

## 9. Підсумковий звіт (ТЗ §25)

- **Stage:** ADVANCED-01F
- **Name:** Filesystem & Archives Engine
- **Status:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником)
- **Build:** Release, `Nomad.slnx` — 0 попереджень, 0 помилок; portable `app\` перепубліковано (356 файлів, 122 796 804 Б; `Nomad.Chat.dll` `255825a9…`)
- **Tests:** xUnit **252/252** (0 failed, 0 skipped, 4 хв 49 с); портативність **25/25**
- **New Tests:** 15 — `Advanced01FArchiveTests` (10: архіви, безпека архівів, безпека ФС), `Advanced01FIntegrationTests` (5: Orchestrator NL uk/ru/en, Task Planner, CLI+API)
- **Regression Tests:** 237 наявних — усі пройдено; очікування наявних тестів не змінювалися
- **Implemented:** інвентаризовано й перевірено наявні Filesystem/Archive Engine; доповнено Orchestrator (`fs_recent`, уточнення для zip-маркера), Task Planner (`ToolId`/`Parameters`, шаблон «files» із 6 кроків), виправлено дефект створення TAR/TAR.GZ; 15 нових тестів; документація; portable-збірка
- **Built-in Tools:** `filesystem.exists/stat/tree/search/hash/mkdir/copy/move/rename/trash/restore/trash_list/compare/duplicates` + базові `filesystem.info/list/read_text/write_text`; `archive.capabilities/info/list/test/create/extract/extract_selected` — усі зареєстровані в Tool Broker, із описами, схемами, рівнями, тайм-аутами, скасуванням, журналюванням
- **Filesystem:** метадані, каталоги, копіювання/переміщення/перейменування/пакетне перейменування, кошик/відновлення (`tool_trash`, портативний `workspace\trash`, без автоочищення), пошук (ім'я/розширення/glob/розмір/дати/вміст, ліміти), SHA-256 хешування, порівняння FAST/EXACT без автосинхронізації, дублікати (розмір → SHA-256 → звіт, без авто-видалення); типові `overwrite=false`, `recursive=false`, `followLinks=false`, `automaticDelete=false`
- **Archives:** ZIP повністю (.NET `System.IO.Compression`); TAR/TAR.GZ/GZIP через вбудований провайдер (`nomad.tar`/`nomad.targz`/`nomad.gzip`); 7z/RAR — `provider.7z`/`provider.rar` зі статусом `PROVIDER_UNAVAILABLE` (нічого не створюється/не розпаковується, без авто-завантаження); `archive.capabilities` (list/test/extract/extractSelected/create/add/update/password); перевірка структури до розпакування й фактичного обсягу під час; вкладені архіви не розпаковуються автоматично
- **Security:** Path Traversal, вихід за workspace, symlink/junction/reparse points, пристрої, NTFS ADS, зарезервовані імена, UNC/`\\?\`/`\\.\`/`C:rel`, TOCTOU-мінімізація (тимчасовий файл + `File.Move`), Zip Slip, абсолютні/дискові шляхи, symlink-записи, ліміти (кількість записів 10 000, загальний розмір 256 МБ, запис 128 МБ, коефіцієнт 100, глибина 16), шифрування → `ARCHIVE_ENCRYPTED`, паролі не журналюються й маскуються (`***`)
- **Permissions:** A — автоматично (читання/пошук/порівняння/список/тест архівів); B — підтвердження (Request ID, Tool ID, хеш параметрів, TTL 120 с) для `mkdir/copy/move/rename/trash/restore/archive.create/extract/extract_selected/write_text`; C — заборонено політикою (не змінювалося); Dry Run — лише план, для B-інструментів із `dryRun=true` дозволено без підтвердження, повторне підтвердження при зміні параметрів
- **Database Migration:** не потрібна — схема **v9** (`advanced01f-filesystem-archive`, `tool_trash`) уже наявна; версія не підвищувалася, `tool_trash` не перестворювався; робоча БД не змінювалася
- **WEB:** змін не потрібно — вкладка «Інструменти» (01E) універсальна для `filesystem.*`/`archive.*` (запуск, заявки, історія); перевірено API-паритетом у тестах; візуальний браузерний прогін — BL-67
- **CLI:** `/tools run filesystem.stat|search|mkdir`, `/tools run archive.list|create|extract`, `/tools pending|approve|reject|history|info` — без змін коду, перевірено наскрізним тестом (approve/reject, історія, джерело `Cli`)
- **API:** наявні маршрути Tool Broker (`POST /api/tools/{id}/execute`, `GET /api/tool-requests/pending`, `POST /api/tool-requests/{id}/approve|reject`, `GET /api/tools/history?tool=`) — без змін, перевірено тестом
- **Orchestrator Integration:** NL uk/ru/en — створити папку, показати файли, знайти PDF, файли за тиждень (7 днів), копіювати, перейменувати, запакувати/розпакувати, порівняти, дублікати, відновити з кошика → інтент → Tool ID → параметри → перевірка повноти → брокер → результат або заявка на підтвердження; неповні запити → уточнення (шляхи не вигадуються)
- **Task Planner Integration:** кроки посилаються на Tool ID (`filesystem.tree/search/list`, `archive.create/test`, `filesystem.write_text`), `MissingCapabilities` порожні; виконання лише вручну, крок із рівнем B → заявка брокера; без неконтрольованого автовиконання
- **Portable Mode:** 25/25 PASS на копії з іншим ім'ям кореня, пробілами й кирилицею; корінь визначається за `nomad.root`; кошик, архіви, журнали, БД — у копії; оригінальний корінь не змінювався
- **Resource Limits:** операційна перевірка вільного місця (мінімум 16 МБ запасу) перед записом; політика 10 GiB на кореневому томі — `ResourcePolicy` (BL-79); CPU-ліміт 50 % / резерв RAM 20 % не змінювалися
- **Development Resources:** повний CPU/RAM, повна збірка й тести; SDK 10.0.405 із `NOMAD-DEV-RUNTIME\dotnet` (не на PATH); ~5 хв на повну регресію
- **Known Issues:** BL-79 (резерв місця 16 МБ vs 10 GiB), BL-80 (крок плану `WAITING` після approve не синхронізується), BL-81 (шаблон «files»: параметри кроків 4–6 задає користувач), BL-67 (браузерний прогін вкладки), BL-78 (тестові копії) — усі некритичні
- **Backlog:** BL-72 закрито; додано BL-79…BL-81; оновлено BL-78, BL-67
- **Backup:** `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01F-PRE-20261225-1035\` — `NOMAD_ADVANCED-01F-PRE-20261225-1035.zip` (708 945 975 Б, SHA-256 `08fbf47a…`; 291 файл, 788 728 990 Б; виключення `.git`, `.tmp-*`, `app`, `bin`, `obj`, `node_modules`, `data/logs/*`)
- **Modified Files:** 3 змінені (`Orchestrator.cs`, `TaskPlannerService.cs`, `ArchiveEngine.cs`), 2 нові тести (`Advanced01FArchiveTests.cs`, `Advanced01FIntegrationTests.cs`), документація (`docs/ADVANCED-01F.md` новий; `STATUS.md`, `BACKLOG.md`, `docs/MODIFIED_FILES.md`, `docs/TEST_RESULTS.md`, `docs/NOMAD_DEV_LOG.md`), `app\` перепубліковано; робоча БД і конфіги без змін
- **Recommended Next Stage:** ADVANCED-01G — WEB SEARCH & BROWSER FOUNDATION (лише після приймання 01F власником і окремого ТЗ; не розпочинати)

---

## 10. Ручна перевірка (рекомендація власнику)

1. `D:\NOMAD AI CHAT\NOMAD\Start.bat` → WEB `http://127.0.0.1:8420/` → вкладка «Інструменти»: виконати `archive.capabilities` (ZIP writable, 7z/RAR unavailable), `filesystem.search` у `docs`, `archive.create` (заявка → підтвердити), `archive.list`.
2. CLI: `/tools info archive.extract` (рівень B), `/tools run archive.list source=<файл>.zip`, `/tools history`.
3. Чат: «Покажи файли за тиждень у docs», «Створи папку Звіти» (заявка → «Так»), «Запакуй папку docs в архів» (уточнення), «Знайди дублікати», «Порівняй папки A і B».
4. За потреби — перенесена копія `D:\ADVANCED-01F-PORT\Перенесений корінь 01F\NOMAD-01F` (запуск `Start.bat`, операції лише в межах копії).

**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE. Рішення про приймання — за власником.
