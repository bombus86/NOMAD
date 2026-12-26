# NOMAD ВІ 2.1 — Tool Broker (ADVANCED-01E)

**Призначення:** єдина контрольована точка виконання інструментів NOMAD для WEB, CLI, API, Assistant Orchestrator і Task Planner.
Жоден модуль не виконує інструменти напряму: усі виклики проходять через pipeline Tool Broker із перевіркою існування, доступності,
схеми параметрів, політики дозволів A/B/C, підтвердження користувача (рівень B), тайм-ауту, скасування та журналювання.

**Ревізія:** `EMBEDDING-01` · версія `2.1.0` · схема БД **v8** (`advanced01e-tool-broker`) · CPU-only, без мережі, без обов'язкових зовнішніх залежностей.

Зміст:

1. [Архітектура](#1-архітектура)
2. [Pipeline виконання](#2-pipeline-виконання)
3. [Вбудовані інструменти](#3-вбудовані-інструменти)
4. [Модель дозволів і чутливі ресурси](#4-модель-дозволів-і-чутливі-ресурси)
5. [Підтвердження (рівень B)](#5-підтвердження-рівень-b)
6. [Робоча область файлів і обмеження](#6-робоча-область-файлів-і-обмеження)
7. [CLI: команди `/tools`](#7-cli-команди-tools)
8. [API](#8-api)
9. [Перегляд журналу](#9-перегляд-журналу)
10. [Обробка помилок](#10-обробка-помилок)
11. [Як додати новий інструмент](#11-як-додати-новий-інструмент)
12. [Точки розширення: Perception, Audio, Video, Vision](#12-точки-розширення-perception-audio-video-vision)
13. [Порядок підключення майбутніх модулів](#13-порядок-підключення-майбутніх-модулів)
14. [Обмеження етапу ADVANCED-01E](#14-обмеження-етапу-advanced-01e)

---

## 1. Архітектура

Код: `src/Nomad.Chat/Tools/`.

| Файл | Роль |
|---|---|
| `ToolContracts.cs` | Контракти: рівні ризику, категорії та `ToolCategoryCatalog`, `ToolCapabilities`, `ToolDescriptor`, `ITool`, `IToolRegistry`, `IToolValidator`, `IToolPermissionPolicy`, `IToolApprovalService`, `IToolAuditService`, `IToolBroker`, `ToolRequest`/`ToolResult`/`ToolRequestRecord`/`ToolApproval`/`ToolExecutionLogEntry`, `ToolBrokerStatus`, `ToolEvents`, `ToolErrorCodes`, `ToolParameters` |
| `PerceptionContracts.cs` | Доповнення Perception Readiness: типи даних, режими виконання, чутливі ресурси, провайдери (`IToolProvider`, `ToolProviderRegistry`), контракти ресурсів/потоків/пристроїв/моделей/детекцій, події сприйняття, каталог можливостей (`ToolCapabilityCatalog`, `ToolCapabilityNamespaces`, `ToolCapabilityStatuses`) |
| `ToolRegistry.cs` | Реєстр інструментів: реєстрація, увімкнення/вимкнення (зберігається в `settings`), пошук, фільтри, обчислення доступності (`AVAILABLE`/`UNAVAILABLE`/`DISABLED`/`BLOCKED`) |
| `ToolValidator.cs` | Перевірка параметрів за `InputSchema` (обов'язковість, типи string/integer/boolean, `AllowedValues`, `Min`/`Max`, `MaxLength`, невідомі параметри) |
| `ToolPermissionPolicy.cs` | Детермінована політика дозволів (без LLM): рівень A — автоматично, B — підтвердження, C — заборона на етапі 01E, DENY — заборонені категорії/можливості/чутливі ресурси/GPU/не-ONESHOT |
| `ToolApprovalService.cs` | Підтвердження в SQLite (`tool_approvals`): створення PENDING із TTL, `APPROVED`/`REJECTED`/`CANCELLED`/`EXPIRED`, пошук по запиту й списку очікуваних |
| `ToolAuditService.cs` | Журнал (`tool_execution_log`) + структурований журнал NOMAD (`LogSource="tool-broker"`) без секретів і вмісту файлів |
| `ToolWorkspace.cs` | Безпечна робоча область `workspace/tools`: нормалізація шляху, заборона виходу за межі, symlink/junction (reparse points), абсолютних шляхів поза областю |
| `ToolBrokerService.cs` | Реалізація `IToolBroker`: єдиний pipeline виконання, підтвердження, скасування, тайм-аути, семафори паралельності, реєстрація провайдерів, статус, можливості, історія |
| `SystemTools.cs` | Вбудовані інструменти: `system.info`, `system.resources`, `system.time`, `nomad.info`, `tools.list`, `tools.describe` |
| `CapabilityTools.cs` | Вбудований інструмент `tools.capabilities` (каталог можливостей із фільтрами `namespace`, `status`) |
| `FilesystemTools.cs` | Вбудовані файлові інструменти: `filesystem.info`, `filesystem.list`, `filesystem.read_text`, `filesystem.write_text` |
| `ToolTexts.cs` | Тексти CLI/WEB/API українською/російською/англійською (підказки, статус, запит підтвердження, історія, можливості, провайдери) |

Створення: `NomadApplication.Create(...)` → `ToolBrokerService` (реєструє 11 вбудованих інструментів) → підключається до `ChatService.ToolBroker`,
`Orchestrator.ToolBroker`, `TaskPlannerService.ToolBroker`; API використовує той самий екземпляр. CLI і WEB не мають власної логіки виконання.

Схема БД (міграція v8 `advanced01e-tool-broker`):

- `tool_requests` — запити (ToolId, параметри + хеш, джерело, статус, рівень ризику, дозвіл, approval, plan/step, conversation, результат, помилка, тривалість);
- `tool_approvals` — підтвердження (RequestId, ToolId, хеш параметрів, статус, TTL, рішення);
- `tool_execution_log` — журнал подій (без вмісту файлів і секретів);
- `task_plan_steps` — нові стовпці `tool_id`, `tool_parameters`, `required_permission`, `approval_status`, `execution_status`, `result_reference`.

Міграція створює резервну копію БД (`data/backups/nomad-pre-migration-v7-*.db`); `ALTER TABLE ... ADD COLUMN` виконуються з перевіркою
наявності стовпця (повторний/частковий стан не ламає міграцію).

---

## 2. Pipeline виконання

`IToolBroker.ExecuteAsync(ToolRequestInput)`:

1. Створити запис запиту (`CREATED`), подія `TOOL_REQUEST_CREATED`.
2. Перевірити, що Tool Broker увімкнено (`toolBroker.enabled`), інакше `DENIED` `NOMAD_TOOL_BROKER_DISABLED`.
3. Знайти інструмент у реєстрі → `TOOL_NOT_FOUND`; перевірити `Enabled` → `DENIED` `TOOL_DISABLED`.
4. Обчислити доступність: `DISABLED` → `UNAVAILABLE` (хост/провайдер) → `BLOCKED` (політика забороняє) → `AVAILABLE`. `BLOCKED` → `DENIED` із причиною політики; інша недоступність → `FAILED` `TOOL_UNAVAILABLE`.
5. Валідація параметрів: схема (`ToolValidator`) + `ITool.Validate` → `FAILED` `INVALID_PARAMETERS`/`VALIDATION_FAILED`, подія `TOOL_VALIDATION_FAILED`.
6. `ITool.Precheck` (шлях, існування, розмір, розширення) ДО запиту підтвердження → `DENIED` (політика/шлях) або `FAILED` (файл не знайдено, завеликий тощо).
7. Перевірка оцінки RAM (`EstimatedRamMb`) із урахуванням резерву RAM NOMAD → `FAILED` `RESOURCE_LIMIT_EXCEEDED`.
8. Політика дозволів `ToolPermissionPolicy.Evaluate` → `ALLOW` / `REQUIRE_APPROVAL` / `REQUIRE_STRONG_APPROVAL` / `DENY`.
9. `REQUIRE_APPROVAL` → створюється PENDING-підтвердження (TTL `approvalTimeoutSeconds`, типово 120 с), статус `WAITING_APPROVAL`, подія `TOOL_APPROVAL_REQUESTED`, повертається `ToolResult` із `Approval` (без виконання).
10. `REQUIRE_STRONG_APPROVAL` (рівень C) → `DENIED` (не виконується на етапі 01E).
11. `ALLOW` → виконання: семафор паралельності (`maxConcurrentExecutions`, типово 2) + окремий семафор для запису (рівень B), тайм-аут (`TimeoutMs` опису, 100…120000 мс), `CancellationToken` (скасування), перехоплення винятків.
12. Результат: `SUCCEEDED` / `FAILED` / `TIMED_OUT` / `CANCELLED`, події `TOOL_EXECUTION_STARTED|SUCCEEDED|FAILED|TIMEOUT|CANCELLED`, запис у `tool_requests` і `tool_execution_log`.
13. Повернення `ToolResult` (статус, `Success`, `Data`, `Message`, `ErrorCode`, `Approval`, тривалість).

Для рівня B `ApproveAsync(requestId)` **повторно** перевіряє: статус `WAITING_APPROVAL`, TTL, прив'язку до ToolId + RequestId + хешу параметрів
(змінені параметри → `NOMAD_TOOL_APPROVAL_INVALID`), `Enabled`, доступність, валідацію, precheck, RAM, політику — і лише потім виконує.

---

## 3. Вбудовані інструменти

Провайдер `nomad.builtin` (11 інструментів, категорії `System` / `Filesystem`):

| Tool ID | Назва | Категорія | Ризик | Параметри | Що робить |
|---|---|---|---|---|---|
| `system.info` | Інформація про систему | System | A | — | ОС, архітектура, CPU/RAM, версія NOMAD, runtime, режим ресурсів (лише читання) |
| `system.resources` | Ресурси системи | System | A | — | Знімок `ResourcePolicy`: профіль, CPU, RAM, диск, ліміти |
| `system.time` | Поточний час | System | A | — | Локальний час, UTC, часовий пояс |
| `nomad.info` | Відомості про NOMAD | System | A | — | Шляхи, статус БД, конфігурація (без секретів) |
| `tools.list` | Перелік інструментів | System | A | `category`, `riskLevel`, `availability`, `enabled` | Список зареєстрованих інструментів із фільтрами |
| `tools.describe` | Опис інструмента | System | A | `toolId` (обов'язковий) | Повний опис, схема параметрів, провайдер, дані, режим, CPU/RAM, чутливі ресурси |
| `tools.capabilities` | Каталог можливостей | System | A | `namespace`, `status` | Стан можливостей (PLANNED/REGISTERED/PROVIDER_INSTALLED/AVAILABLE/ACTIVE/BLOCKED) |
| `filesystem.info` | Інформація про файл або папку | Filesystem | A | `path` (обов'язковий) | Ім'я, тип, розмір, дати, атрибути в `workspace/tools` |
| `filesystem.list` | Вміст папки | Filesystem | A | `path`, `limit`, `recursive`, `depth` | Список файлів/папок (без рекурсії типово), ліміт елементів |
| `filesystem.read_text` | Читання текстового файла | Filesystem | A | `path` (обов'язковий) | Читання TXT/MD/JSON/XML/CSV/YAML/LOG/INI/CFG у `workspace/tools`, ліміт розміру й обсягу |
| `filesystem.write_text` | Створення текстового файла | Filesystem | **B** | `path`, `content` (обов'язкові), `overwrite` | Створення файла в `workspace/tools` лише після підтвердження; перезапис лише з `overwrite=true` і новим підтвердженням |

Рівень C (запуск програм, shell, мережа, GUI, IoT, пристрої) у вбудованих інструментах відсутній і політикою заборонений.

---

## 4. Модель дозволів і чутливі ресурси

Політика детермінована (`ToolPermissionPolicy`), рішення ухвалює лише програмна логіка — ніколи LLM, текст запиту чи вміст файлів.

| Рівень | Дозвіл | Поведінка в ADVANCED-01E |
|---|---|---|
| **A** | `NONE` | Автоматичне виконання (читання/інформація в дозволених межах) |
| **B** | `USER_CONFIRMATION` | Обов'язкове підтвердження користувача; прив'язка до ToolId + RequestId + хешу параметрів; TTL |
| **C** | `SEPARATE_PERMISSION` | Зареєстрований → `BLOCKED`; виконання заборонено (`DENIED`, `NOMAD_TOOL_PERMISSION_DENIED`) |
| **DENY** | `SEPARATE_PERMISSION` | Заборонені категорії/можливості (нижче) — ніколи не виконуються |

DENY-правила (до перевірки рівня A/B):

- рівень C;
- `SupportsCpu=false` (GPU/прискорювач — NOMAD CPU-only);
- `ExecutionMode != ONESHOT` (BATCH, STREAMING, SESSION, EVENT_DRIVEN — лише контракти на майбутнє);
- будь-який чутливий ресурс у `SensitiveResources`/`RequiredPermissions` або `RequiresPhysicalDevice=true`;
- категорії `Shell` (`allowShell=false`), `Network`/`Browser`/`Download` (`allowNetwork=false`), `Software`/`Process` (`allowExternalExecutables=false`), `GUI`/`Graphics`/`IoT`;
- категорії сприйняття `Audio`, `Speech`, `Camera`, `Vision`, `Video`, `Perception`, `Media`, `MachineLearning`, `Device` та можливості просторів `audio.*`, `speech.*`, `camera.*`, `vision.*`, `video.*`, `perception.*`, `ml.*` (`allowPerception=false`);
- можливості `network.*`, `software.*`, `process.*`, `gui.*`, `iot.*`.

Конфігурація `config/nomad.json` → `toolBroker` (валідація `NOMAD_CONFIG_VALIDATION_FAILED`): `enabled`, `defaultTimeoutMs` (500…120000),
`maxConcurrentExecutions` (1…8), `maxTextFileSizeBytes` (1024…16777216), `maxResultItems` (1…2000), `requireApprovalForWrites` (лише `true`),
`allowShell`/`allowExternalExecutables`/`allowNetwork`/`allowPerception` (лише `false`), `approvalTimeoutSeconds` (10…3600), `workspaceDir` (відносний шлях),
`maxResultChars` (500…200000).

Окремі чутливі дозволи (`ToolSensitiveResources`, доповнення §13) — кожен ресурс має власний дозвіл; дозвіл на один не означає дозволу на інший:

| Ресурс | Окремий дозвіл |
|---|---|
| `microphone` | `microphone.access` |
| `camera` | `camera.access` |
| `audio.record` | `audio.record` |
| `video.record` | `video.record` |
| `photo.capture` | `photo.capture` |
| `face.detect` | `face.detect` |
| `face.recognize` | `face.recognize` |
| `audio.store` | `audio.store` |
| `video.store` | `video.store` |
| `external.transfer` | `external.transfer` |

На етапі ADVANCED-01E ці дозволи **не активуються**: інструмент із будь-яким чутливим ресурсом блокується політикою до підтвердження й до виконання.

---

## 5. Підтвердження (рівень B)

1. Виклик інструмента рівня B (`filesystem.write_text`) → `ToolResult.Status = WAITING_APPROVAL`, `ApprovalRequired=true`, `Approval` містить
   `ApprovalId`, `RequestId`, `ToolId`, `ToolName`, `ActionDescription`, `Target`, `Parameters` (секрети маскуються), `RiskLevel=B`,
   `RequiredPermission=USER_CONFIRMATION`, `ExpectedResult`, `Consequences`, `ExpiresAt`.
2. Файл/дія **не виконується**; запит зберігається в `tool_requests` (`WAITING_APPROVAL`), підтвердження — в `tool_approvals` (`PENDING`).
3. Користувач підтверджує або відхиляє: CLI `/tools approve <request-id>` / `/tools reject <request-id>`, API
   `POST /api/tool-requests/{id}/approve|reject`, WEB-кнопки у вкладці «Інструменти», Orchestrator — текст із запитом підтвердження.
4. `ApproveAsync`: перевірка TTL (`APPROVAL_EXPIRED`), статусу (`APPROVAL_INVALID`), прив'язки до ToolId/RequestId/хешу параметрів
   (зміна параметрів → `APPROVAL_INVALID`), повторна валідація/precheck/політика → виконання → `SUCCEEDED`/`FAILED`.
   Повторне підтвердження вже вирішеного запиту заборонене.
5. `RejectAsync`: статус `REJECTED`, `ErrorCode=APPROVAL_REJECTED`, дія не виконується.
6. `CancelAsync`: для `WAITING_APPROVAL` → `CANCELLED`; для активного виконання — сигнал скасування в `CancellationToken` і очікування контрольованого завершення.
7. Прострочені підтвердження закриває `ExpireOverdue` (статус запиту `DENIED`, `ApprovalStatus=EXPIRED`, подія `TOOL_APPROVAL_EXPIRED`).

---

## 6. Робоча область файлів і обмеження

- Файлові інструменти працюють лише в `workspace/tools` (відносно кореня NOMAD; налаштовується `toolBroker.workspaceDir`, лише відносний шлях без `..`).
- Абсолютні шляхи дозволені лише всередині робочої області; вихід за межі (`..`, інший диск, `/etc/passwd`, symlink/junction) → `DENIED` `NOMAD_TOOL_PATH_NOT_ALLOWED` (перевіряється в precheck до підтвердження і повторно перед записом).
- Текстові розширення для читання: `.txt .md .json .xml .csv .yaml .yml .log .ini .cfg`.
- Ліміти: текстовий файл ≤ `maxTextFileSizeBytes` (1 МБ), результат ≤ `maxResultChars` (20 000 символів, обрізання з `truncated=true`),
  список ≤ `maxResultItems` (200), тайм-аут 5–8 с у вбудованих інструментів, паралельних виконань ≤ 2, запис — послідовно.
- Запис атомарний: тимчасовий файл + `File.Move`; перезапис існуючого без `overwrite=true` → `NOMAD_TOOL_FILE_ALREADY_EXISTS` (DENIED).
- Інструменти не запускають зовнішні процеси, не відкривають мережу, не звертаються до пристроїв.

---

## 7. CLI: команди `/tools`

Команда доступна в інтерактивному CLI CHAT (і в WEB CHAT через те саме ядро; `nomad.exe --help` містить `/tools`):

```text
/tools                                   — підказка
/tools list [category=System] [risk=B] [availability=AVAILABLE|DISABLED|BLOCKED|UNAVAILABLE] [enabled=true|false]
/tools info filesystem.write_text        — повний опис інструмента
/tools run system.info                   — виконати інструмент рівня A
/tools run filesystem.write_text path=notes/hello.txt content=Привіт
                                         — створити запит рівня B (WAITING_APPROVAL)
/tools pending                           — запити, що очікують підтвердження
/tools approve <request-id> [коментар]   — підтвердити й виконати
/tools reject <request-id> [причина]     — відхилити
/tools cancel <request-id>               — скасувати
/tools history [tool=filesystem.write_text] [status=SUCCEEDED] [source=CLI] [risk=B] [date=YYYY-MM-DD] [limit=50]
/tools enable <tool-id> | /tools disable <tool-id>
/tools capabilities [namespace=audio|speech|camera|vision|video|perception|ml|system|filesystem|...] [status=PLANNED|BLOCKED|AVAILABLE|...]
/tools providers                         — зареєстровані провайдери та їхній стан
```

Приклад сесії:

```text
nomad> /tools run filesystem.write_text path=hello.txt content=Привіт
Потрібне підтвердження виконання інструмента.
Інструмент: Створення текстового файла (filesystem.write_text)
Об'єкт: hello.txt
Рівень ризику: B (потрібен дозвіл: USER_CONFIRMATION)
...
nomad> /tools approve 3f2a9c1b7d4e8056 ok
Статус: SUCCEEDED
...
nomad> /tools capabilities namespace=audio
• audio.capture — PLANNED (заплановано)
...
```

---

## 8. API

Усі маршрути під наявною авторизацією (`X-Nomad-Token` або сесія WEB); без токена — `401 NOMAD_API_UNAUTHORIZED`.

| Метод і шлях | Призначення |
|---|---|
| `GET /api/tools/status` | Стан Tool Broker: статус, кількість інструментів, лічильники запитів, ліміти, прапорці політики, категорії, провайдери, лічильники можливостей |
| `GET /api/tools?category=&riskLevel=&availability=&enabled=` | Список інструментів (опис + доступність) |
| `GET /api/tools/capabilities?namespace=&status=` | Каталог можливостей із фактичним станом; лічильники `count/available/blocked/planned` |
| `GET /api/tools/providers` | Зареєстровані провайдери (`nomad.builtin` завжди) |
| `GET /api/tools/{id}` | Опис інструмента (`404 NOMAD_TOOL_NOT_FOUND`) |
| `GET /api/tools/{id}/status` | Опис + стан брокера + останні запити інструмента |
| `GET /api/tools/history?tool=&status=&source=&risk=&date=&limit=` | Журнал подій Tool Broker |
| `POST /api/tools/{id}/execute` | Виконати інструмент. Тіло: `{ "parameters": { ... }, "source": "API", "conversationId": "...", "userContext": "..." }`. Повертає `ToolResult` (рівень B → `WAITING_APPROVAL` з `approval`) |
| `GET /api/tool-requests?status=&tool=&source=&risk=&date=&limit=` | Запити |
| `GET /api/tool-requests/pending?conversationId=` | Запити, що очікують підтвердження |
| `GET /api/tool-requests/{id}` | Один запит (`404 NOMAD_TOOL_REQUEST_NOT_FOUND`) |
| `POST /api/tool-requests/{id}/approve` | Підтвердити (`{ "note": "...", "parameters": null }`); `parameters`, відмінні від збережених → `APPROVAL_INVALID` |
| `POST /api/tool-requests/{id}/reject` | Відхилити (`{ "note": "..." }`) → `REJECTED` |
| `POST /api/tool-requests/{id}/cancel` | Скасувати |
| `POST /api/plans/{id}/steps/{step}/execute` | Виконання окремого кроку плану з `ToolId` через Tool Broker (рівень B — після підтвердження) |

Приклади:

```bash
curl -H "X-Nomad-Token: $TOKEN" http://127.0.0.1:8420/api/tools/status
curl -H "X-Nomad-Token: $TOKEN" "http://127.0.0.1:8420/api/tools/capabilities?namespace=audio"
curl -H "X-Nomad-Token: $TOKEN" -H "Content-Type: application/json" \
     -d '{"parameters":{}}' http://127.0.0.1:8420/api/tools/system.info/execute
curl -H "X-Nomad-Token: $TOKEN" -H "Content-Type: application/json" \
     -d '{"parameters":{"path":"notes/hello.txt","content":"Привіт"}}' \
     http://127.0.0.1:8420/api/tools/filesystem.write_text/execute
# → {"requestId":"...","status":"WAITING_APPROVAL","approvalRequired":true,"approval":{...}}
curl -H "X-Nomad-Token: $TOKEN" -H "Content-Type: application/json" \
     -d '{"note":"ok"}' http://127.0.0.1:8420/api/tool-requests/<requestId>/approve
```

Відповідь виконання (`ToolResult`, camelCase): `requestId`, `toolId`, `status`, `success`, `data`, `message`, `errorCode`,
`approvalRequired`, `approvalId`, `approvalStatus`, `approvalExpiresAt`, `approval` (лише для `WAITING_APPROVAL`), `riskLevel`, `source`,
`durationMs`, `partialChanges`, `planId`, `stepId`, `conversationId`.

WEB: вкладка «Інструменти» (`web/index.html`, `view-tools`) — статус, список із фільтрами, деталі, запуск, запити/підтвердження,
історія, новий розділ «Можливості та провайдери» (бейджі AVAILABLE/BLOCKED/PLANNED, фільтри, провайдери). Без `innerHTML` і CDN.

Orchestrator: намір «створити файл <шлях>» → маршрут `TOOL_BROKER` (рівень B) → `filesystem.write_text` → `WAITING_APPROVAL`
(`intent=tool_approval_required`, `warning=confirmation_required`); без підтвердження файл не створюється. Запити про інструменти/систему
(`/tools`, «які інструменти», «ресурси системи», «котра година») делегуються в Tool Broker і повертають фактичний результат.

---

## 9. Перегляд журналу

- **CLI:** `/tools history [tool=...] [status=...] [source=CLI|API|WEB|ORCHESTRATOR|TASK_PLANNER|INTERNAL] [risk=A|B|C] [date=YYYY-MM-DD] [limit=50]`.
- **API:** `GET /api/tools/history?...` (`entries`, `count`); запити — `GET /api/tool-requests?...`.
- **WEB:** вкладка «Інструменти» → історія.
- **SQLite:** `tool_execution_log` (події), `tool_requests` (повний стан запитів), `tool_approvals` (рішення).
- **Файловий журнал NOMAD:** `data/logs/nomad-YYYY-MM-DD.log`, `LogSource="tool-broker"` — лише метадані: ToolId, RequestId, статус, код помилки, тривалість, рішення політики; параметри маскуються (`password`, `token`, `secret`, `apiKey` тощо), вміст файлів і секрети не записуються.

Події (`ToolEvents`): `TOOL_REGISTERED`, `TOOL_PROVIDER_REGISTERED`, `TOOL_CATEGORY_REGISTERED`, `TOOL_ENABLED`, `TOOL_DISABLED`,
`TOOL_REQUEST_CREATED`, `TOOL_VALIDATION_STARTED`, `TOOL_VALIDATION_FAILED`, `TOOL_APPROVAL_REQUESTED`, `TOOL_APPROVED`, `TOOL_REJECTED`,
`TOOL_APPROVAL_EXPIRED`, `TOOL_CANCELLED`, `TOOL_EXECUTION_STARTED`, `TOOL_EXECUTION_SUCCEEDED`, `TOOL_EXECUTION_FAILED`,
`TOOL_EXECUTION_CANCELLED`, `TOOL_EXECUTION_TIMEOUT`.

---

## 10. Обробка помилок

Коди `ToolErrorCodes` (`ToolResult.ErrorCode`) відображаються в коди `NomadError` (`NOMAD_TOOL_*`) для CLI/API/Orchestrator:

| ToolErrorCode | NomadError | Коли |
|---|---|---|
| `TOOL_NOT_FOUND` | `NOMAD_TOOL_NOT_FOUND` | невідомий ToolId (API: `GET /api/tools/{id}` → 404; execute → 200 `FAILED`) |
| `TOOL_DISABLED` | `NOMAD_TOOL_DISABLED` | інструмент вимкнено (`/tools disable`, зберігається між перезапусками) |
| `TOOL_UNAVAILABLE` | `NOMAD_TOOL_UNAVAILABLE` | хост/платформа/провайдер недоступний |
| `INVALID_PARAMETERS` | `NOMAD_TOOL_INVALID_PARAMETERS` | відсутній обов'язковий параметр, невірний тип/значення/межі, невідомий параметр |
| `VALIDATION_FAILED` | `NOMAD_TOOL_VALIDATION_FAILED` | додаткова перевірка інструмента (напр., невідомий `toolId` у `tools.describe`, непідтримуване розширення) |
| `PERMISSION_DENIED` | `NOMAD_TOOL_PERMISSION_DENIED` | політика заборонила (рівень C, категорія, чутливий ресурс, GPU, не-ONESHOT, perception) |
| `APPROVAL_REQUIRED` | `NOMAD_TOOL_APPROVAL_REQUIRED` | потрібне підтвердження (запит не виконано) |
| `APPROVAL_REJECTED` | `NOMAD_TOOL_APPROVAL_REJECTED` | користувач відхилив |
| `APPROVAL_EXPIRED` | `NOMAD_TOOL_APPROVAL_EXPIRED` | TTL минув |
| `APPROVAL_INVALID` | `NOMAD_TOOL_APPROVAL_INVALID` | підтвердження не відповідає запиту/параметрам або вже вирішене |
| `PATH_NOT_ALLOWED` | `NOMAD_TOOL_PATH_NOT_ALLOWED` | вихід за `workspace/tools`, symlink/junction, некоректний шлях |
| `FILE_NOT_FOUND` | `NOMAD_TOOL_FILE_NOT_FOUND` | файл/папка відсутні |
| `FILE_ALREADY_EXISTS` | `NOMAD_TOOL_FILE_ALREADY_EXISTS` | файл існує без `overwrite=true`; шлях є папкою |
| `RESOURCE_LIMIT_EXCEEDED` | `NOMAD_TOOL_RESOURCE_LIMIT_EXCEEDED` | перевищено розмір файла/вмісту/результату або оцінку RAM |
| `EXECUTION_FAILED` | `NOMAD_TOOL_EXECUTION_FAILED` | помилка інструмента (виняток не валить брокер) |
| `EXECUTION_TIMEOUT` | `NOMAD_TOOL_EXECUTION_TIMEOUT` | перевищено `TimeoutMs` |
| `EXECUTION_CANCELLED` | `NOMAD_TOOL_EXECUTION_CANCELLED` | скасовано користувачем/системою |
| `INTERNAL_ERROR` | `NOMAD_TOOL_INTERNAL_ERROR` | непередбачена внутрішня помилка |
| — | `NOMAD_TOOL_REQUEST_NOT_FOUND` | невідомий `requestId` (approve/reject/cancel/GET) |
| — | `NOMAD_TOOL_BROKER_DISABLED` | `toolBroker.enabled=false` |
| — | `NOMAD_TOOL_DUPLICATE` | повторна реєстрація інструмента/провайдера, зарезервований ID провайдера |

Помилки виконання не є винятками для виклику: `ExecuteAsync` завжди повертає `ToolResult`; виняток `NomadException` кидають лише
реєстрація (дубль/некоректний опис) і `GetRequest`-подібні операції з невідомим ID. HTTP: валідаційні/неіснуючі ресурси → 404/400,
операційні відмови execute/approve → 200 із `success=false` і `errorCode`.

---

## 11. Як додати новий інструмент

**Варіант A — вбудований інструмент у складі NOMAD (провайдер `nomad.builtin`):**

1. Створити клас `MyTool : ITool` (або додати в `SystemTools.cs` / новий файл у `src/Nomad.Chat/Tools/`):
   - `Descriptor` — обов'язкові `ToolId` (формат `namespace.name`), `Name`, `Description`, `Category` (з `ToolCategories` або зареєстрована в каталозі),
     `Capabilities`, `RiskLevel` (A/B/C), `Permission` (`NONE`/`USER_CONFIRMATION`/`SEPARATE_PERMISSION`), `InputSchema`, `OutputSchema`, `TimeoutMs`,
     `ActionDescription`, `ExpectedResult`, `Consequences`, `Limits`, за потреби — поля Perception Readiness (`ProviderId`, `InputDataTypes`, `OutputDataTypes`,
     `SupportedFormats`, `RequiredModels`, `SupportsCpu`, `EstimatedRamMb`, `SupportsStreaming`, `RequiresPhysicalDevice`, `ExecutionMode`, `RequiredPermissions`, `SensitiveResources`);
   - `Validate` — додаткова перевірка поза схемою (за потреби);
   - `Precheck` — перевірка ресурсів/шляху/існування **до** підтвердження (обов'язково для всього, що змінює стан);
   - `ExecuteAsync` — власне дія; повертає `ToolExecutionOutcome.Ok(data, message)` або `.Fail(code, message, details)`;
     поважає `CancellationToken`, не виконує зовнішніх процесів/мережі без окремого етапу.
2. Зареєструвати в `ToolBrokerService.RegisterBuiltIns()` (або в composition root через `RegisterProvider` — варіант B).
3. Якщо потрібна нова категорія — `broker.Registry.RegisterCategory("MyCategory", "Опис")` (латиниця, цифри, `_`, ≤ 40 символів, з літери).
4. Якщо потрібна нова можливість — додати в `Capabilities` опису; за бажанням — у `ToolCapabilityCatalog.All` (каталог лише описує, доступність обчислюється з факту).
5. Додати тексти (за потреби) в `ToolTexts.cs` (uk/ru/en), тести в `tests/Nomad.Tests/ToolBrokerTests.cs`, оновити `docs/TOOL_BROKER.md`.
6. Політика не змінюється: новий інструмент автоматично проходить ту саму перевірку доступності, валідацію, політику, підтвердження, журнал.

**Варіант B — зовнішній/майбутній провайдер (програмно, з composition root):**

```csharp
public sealed class MyProvider : IToolProvider
{
    public ToolProviderDescriptor Descriptor { get; } = new()
    {
        ProviderId = "my.provider", DisplayName = "My Provider", Version = "1.0.0",
        Kind = "local-engine", Status = ToolProviderStatuses.NotInstalled, // або Available / Unavailable / Disabled / Error
        Capabilities = new[] { "audio.capture" }, SupportedFormats = new[] { "wav" },
        ExecutionModes = new[] { ToolExecutionModes.OneShot },
        CpuOnly = true, EstimatedRamMb = 256, ExternalDependencies = new[] { "my-engine" }
    };
    public bool IsAvailable => false; // фактична перевірка наявності рушія/моделі/пристрою
    public IReadOnlyList<ITool> GetTools() => new ITool[] { new MyTool() }; // ProviderId усіх інструментів = "my.provider"
}

// у composition root (NomadApplication / тест):
app.ToolBroker!.RegisterProvider(new MyProvider());
```

`RegisterProvider` атомарно перевіряє: `ProviderId` інструментів збігається з провайдером, немає дублів ToolId/ProviderId, ID не зарезервовано;
потім реєструє провайдера й інструменти та пише подію `TOOL_PROVIDER_REGISTERED`. Провайдер **не отримує** жодних додаткових дозволів:
його інструменти проходять ту саму політику. Якщо провайдер недоступний (`IsAvailable=false` або статус не `AVAILABLE`) — його інструменти
мають доступність `UNAVAILABLE` і виконатися не можуть (`TOOL_UNAVAILABLE`). Підключення провайдера не активує пристрої й не змінює конфігурацію.

---

## 12. Точки розширення: Perception, Audio, Video, Vision

Доповнення «Perception, Audio, Video & Computer Vision Readiness» додає контракти й каталоги, **не встановлюючи** OpenCV, TensorFlow, ONNX Runtime,
FFmpeg, whisper.cpp, Vosk, Piper тощо, не відкриваючи мікрофон/камеру і не запускаючи фонового моніторингу.

**Категорії (`ToolCategories` / `ToolCategoryCatalog`):** базові `System, Filesystem, Archive, Network, Browser, Download, Software, Process, Shell, GUI, Graphics, Document, IoT, Knowledge, Utility`
+ майбутні `Audio, Speech, Camera, Vision, Video, Perception, Media, MachineLearning, Device`. Каталог розширюваний (`RegisterCategory`) без зміни коду брокера.

**Простори імен можливостей (`ToolCapabilityNamespaces`):** `system, filesystem, archive, network, software, process, gui, iot, tools` (реалізовано/задекларовано)
+ `audio, speech, camera, vision, video, perception, ml` (заплановано). Каталог `ToolCapabilityCatalog.All` — 74 можливості, з них 54 позначені `Planned=true`:
`audio.devices.list`, `audio.capture`, `audio.record`, `audio.play`, `audio.stop`, `audio.read`, `audio.analyze`, `audio.convert`, `audio.metadata`;
`speech.recognize`, `speech.transcribe`, `speech.synthesize`, `speech.detect_language`, `speech.detect_activity`, `speech.translate`;
`camera.devices.list`, `camera.info`, `camera.capture`, `camera.stream`, `camera.record`, `camera.stop`;
`vision.image.read`, `vision.image.analyze`, `vision.object.detect`, `vision.object.classify`, `vision.object.track`, `vision.face.detect`,
`vision.face.recognize`, `vision.face.match`, `vision.motion.detect`, `vision.gesture.detect`, `vision.pose.detect`, `vision.ocr`;
`video.read`, `video.metadata`, `video.frame.extract`, `video.frames.analyze`, `video.object.track`, `video.motion.detect`, `video.convert`, `video.play`, `video.record`;
`perception.events.subscribe`, `perception.events.read`, `perception.events.publish`, `perception.session.start`, `perception.session.stop`, `perception.session.status`;
`ml.models.list`, `ml.models.info`, `ml.models.load`, `ml.models.unload`, `ml.inference`, `ml.runtime.info`.

**Статуси можливостей (`ToolCapabilityStatuses`):** `PLANNED` (оголошено, інструмента немає), `REGISTERED` (інструмент є, але вимкнено/недоступний),
`PROVIDER_INSTALLED` (провайдер доступний і оголосив можливість, інструмента ще немає), `AVAILABLE` (інструмент можна викликати), `ACTIVE` (виконується зараз),
`BLOCKED` (інструмент зареєстровано, але політика забороняє). Статус обчислюється з фактичного стану реєстру, провайдерів, політики й активних запитів —
каталог не робить можливість доступною. Заплановані можливості ніколи не відображаються як `AVAILABLE`.

**Типи даних (`ToolDataTypes`):** `Text, JSON, StructuredData, FileReference, AudioFile, AudioStream, Image, ImageFrame, VideoFile, VideoStream,
DeviceReference, ModelReference, DetectionResult, PerceptionEvent`. Великі бінарні дані не копіюються між модулями — передаються контрольовані
посилання `ToolResourceReference` (ResourceId, Kind, MediaType, RelativePath, SizeBytes, Sha256), `ToolStreamDescriptor` (потік: DataType, SampleRateHz, Channels, Width, Height, FPS, IsLive, SessionId),
`ToolDeviceReference` (DeviceId, Kind, DisplayName, IsPhysical, SensitiveResources), `ToolModelReference` (ModelId, Format, RelativePath, RequiredRuntime), `ToolDetectionResult`.

**Режими виконання (`ToolExecutionModes`):** `ONESHOT` (єдиний дозволений на 01E), `BATCH`, `STREAMING`, `SESSION`, `EVENT_DRIVEN` — контракти на майбутнє; політика блокує все, крім `ONESHOT`.

**Події сприйняття (`ToolPerceptionEvent`, `ToolPerceptionEventTypes`):** `SpeechDetected, SpeechRecognized, VoiceCommandRecognized, SoundDetected, MotionDetected,
ObjectDetected, ObjectTracked, FaceDetected, FaceRecognized, GestureDetected, CameraConnected, CameraDisconnected, AudioDeviceConnected, AudioDeviceDisconnected, VideoAnalysisCompleted`.
Подія містить лише метадані/посилання (`EventId`, `EventType`, `OccurredAt`, `Source`, `ProviderId`, `SessionId`, `Confidence`, `Data`, `SourceReference`,
`RequiredPermission`, `RetentionSeconds`), без сирих біометричних шаблонів і медіавмісту; `RetentionSeconds=0` — не зберігати.

**Опис інструмента (доповнення §6):** `ProviderId`, `ProviderVersion`, `InputDataTypes`, `OutputDataTypes`, `SupportedFormats`, `RequiredModels`,
`SupportsCpu`, `EstimatedRamMb`, `SupportsStreaming`, `SupportsCancellation`, `SupportsTimeout`, `RequiresPhysicalDevice`, `ExecutionMode`,
`RequiredPermissions`, `SensitiveResources` (усі необов'язкові з безпечними значеннями за замовчуванням).

---

## 13. Порядок підключення майбутніх модулів

Рекомендована послідовність для наступних етапів (Audio Engine, Speech Engine, Camera/Vision Engine, Video Engine, Perception Event Engine, ML Runtime):

1. **Оголосити провайдера** (клас `IToolProvider`) із чесним `Descriptor.Status` (`NotInstalled`/`Unavailable`/`Disabled`/`Error`/`Available`),
   `IsAvailable` (фактична перевірка рушія/моделі/пристрою без запуску фонового моніторингу) та `ExternalDependencies`. Провайдер живе в окремому
   модулі/пакеті й не змінює ядро Tool Broker.
2. **Реалізувати інструменти `ITool`** з `ProviderId` провайдера: категорія з `ToolCategories` (Audio/Speech/Camera/Vision/Video/Perception/Media/MachineLearning/Device),
   capabilities з каталогу (`audio.capture`, `speech.recognize`, …), типи даних і формати, `SensitiveResources` для кожного чутливого ресурсу,
   `ExecutionMode` (`ONESHOT` для одноразових операцій; `STREAMING`/`SESSION`/`EVENT_DRIVEN` — після появи потокової інфраструктури), `EstimatedRamMb`,
   `SupportsCpu=true` (CPU-only), `Precheck` (наявність пристрою/моделі/файлу) і `ExecuteAsync` із підтримкою `CancellationToken`.
3. **Зареєструвати провайдера** в composition root (`RegisterProvider`) або в окремому composition-модулі; тести — лише з тестовими провайдерами
   (ізольовані тестові застосунки, не production).
4. **Розширити політику й конфігурацію окремим етапом**: на 01E політика блокує категорії/можливості сприйняття, чутливі ресурси, фізичні пристрої,
   не-ONESHOT режими (`allowPerception=false`). Майбутній етап має явно ввести окремі дозволи (мікрофон, камера, запис, фото, розпізнавання облич,
   збереження, зовнішня передача) з окремим підтвердженням користувача для кожного ресурсу, а не загальний прапорець.
5. **Потокові/сесійні/подієві операції**: спершу контракт життєвого циклу сесії (start/stop/status, керування буферами, обмеження частоти,
   відключення пристрою, відсутність фонового запису без явного дозволу), потім увімкнення відповідних `ExecutionMode` у політиці.
6. **Події сприйняття**: єдиний канал публікації/підписки з `ToolPerceptionEvent`, збереження за `RetentionSeconds`, без сирих медіа й біометрії,
   з окремими дозволами на кожен тип події.
7. **Моделі/рушії**: локальні моделі описуються `ToolModelReference`/`RequiredModels`; завантаження — лише на вимогу, з перевіркою RAM
   (`EstimatedRamMb` + резерв NOMAD), CPU-only, без обов'язкових зовнішніх залежностей у базовій поставці.
8. **Тести й документація**: тестовий провайдер (реєстрація, політика, відмова недоступного, чутливі дозволи, відсутність обов'язкових залежностей),
   оновлення `docs/TOOL_BROKER.md`, `docs/REPORT.md`, `BACKLOG.md`.

Жоден майбутній модуль не повинен обходити Tool Broker, політику дозволів або журналювання; Assistant Orchestrator визначає, що зробити,
Task Planner — послідовність, Tool Broker контролює виконання, Perception Engine у майбутньому — отримання й аналіз інформації.

---

## 14. Обмеження етапу ADVANCED-01E

- Виконуються лише інструменти рівня A (автоматично) і B (після підтвердження). Рівень C, shell, мережа, зовнішні програми, GUI, IoT, пристрої не виконуються.
- Реалізовано 11 вбудованих інструментів (System + Filesystem у `workspace/tools`); архіватори, пошук файлів, редагування, копіювання — наступні етапи.
- Сприйняття (аудіо, мовлення, камера, відео, vision, ML, пристрої) — лише контракти, каталоги й політика блокування; жодних рушіїв, моделей, пристроїв і подій не активовано.
- Потокові/сесійні/подієві режими не виконуються (політика DENY); контракти готові.
- Task Planner виконує крок із `ToolId` лише вручну (`/plan exec` або API), автоматичного виконання планів немає; рівень B — після підтвердження.
- Візуальний браузерний прогін WEB-вкладки «Інструменти» не виконувався (перевірено HTML/JS, i18n, API, відсутність `innerHTML`/CDN).
- Реальна БД `data/nomad.db` у цьому етапі не відкривалася (міграція v8 перевірена на ізольованих коренях і копіях).
