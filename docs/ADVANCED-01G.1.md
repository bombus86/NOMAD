# NOMAD BI 2.1 — ADVANCED-01G.1: WEB SEARCH & BROWSER FOUNDATION (каркас веб-модуля)

**Дата:** 2026-12-25 (UTC+02:00)
**ТЗ:** `D:\NOMAD AI CHAT\ADVANCED-01G.1_WEB_SEARCH_BROWSER_FOUNDATION.txt` (підзавдання 01G.1, 37 рядків)
**Корінь проєкту:** `D:\NOMAD AI CHAT\NOMAD` (визначено за `nomad.root`; шлях із пробілами)
**Версія:** `2.1.0` (EMBEDDING-01) · схема БД **v9** (без змін)
**Статус:** **IMPLEMENTED / READY FOR ACCEPTANCE** — рішення за власником; етап не оголошується прийнятим самостійно.
**Обсяг:** лише підзавдання **01G.1** (фундамент/каркас). Реальний вебпошук, реальний мережевий транспорт, браузер, JS-рушій, авторизація на сайтах, автоматичні дії та обхід CAPTCHA **НЕ реалізовано** й не вважаються готовими. Підзавдання 01G.2–01G.7 визначаються окремо.

---

## 1. Мета та результат

Створити мінімальний каркас веб-модуля NOMAD BI 2.1 у прийнятому стилі проєкту: конфігурація у стандартному механізмі NOMAD, контракти `search(query, limit)` і `fetch(url)`, стабільні коди помилок, базова політика безпеки URL (лише HTTP/HTTPS; блокування localhost/приватних/loopback/link-local; перевірка після DNS і на кожному перенаправленні; альтернативні числові записи IP; тайм-аут, ліміт розміру відповіді, ліміт перенаправлень), інтеграція з наявною системою інструментів (Tool Broker, CLI, API), журналювання в кореневий журнал і `system_events` без секретів, локальні mock-тести без мережі, а також виконати міні-завдання з 1–3 підтверджених некритичних виправлень попередніх завдань.

**Результат:** створено веб-модуль `Nomad.Chat.Web` (6 файлів) і 3 інструменти `web.status` / `web.search` / `web.fetch` у Tool Broker; додано секцію `web` у `NomadConfig` і `config\nomad.json`; підключено до реєстру інструментів, політики дозволів, CLI/API/WEB (через наявний універсальний `/tools` і `/api/tools*`), журналювання подій `search_*`/`fetch_*`; виконано міні-завдання **BL-80** (синхронізація кроку Task Planner `WAITING` після зовнішнього approve/reject/cancel) із тестами; додано 113 тестових випадків (`WebTests`: 34 `[Fact]` + 8 `[Theory]` із 79 `InlineData`); повна регресія **365/365 PASS**; `app\` перепубліковано.

**Принципове маркування:** типовий провайдер — `mock`. Він завжди повертає `IsMock=true`, `RealSearch=false` / `RealFetch=false`, заголовки з префіксом `[MOCK]`, URL у домені `.invalid`, джерело `source="mock"` і попередження `mock_provider`. Модуль примусово перекриває спроби mock-провайдера чи не-mock-провайдера зняти маркування. `RealSearchAvailable` і `RealTransportImplemented` у `web.status` завжди `false`, `TransportStatus="NOT_IMPLEMENTED"`. Провайдер `http` приймається конфігурацією, але реального транспорту не має: `web.search` → `WEB_PROVIDER_UNAVAILABLE`, `web.fetch` → `WEB_TRANSPORT_NOT_IMPLEMENTED` (після перевірки URL і DNS-резолвером).

---

## 2. Аналіз наявного стану (01G.1 §1)

Прочитано `STATUS.md`, `BACKLOG.md`, `docs\NOMAD_DEV_LOG.md`, `docs\ADVANCED-01F.md`, структуру проєкту, наявні інтерфейси інструментів (`ToolContracts.cs`, `ToolPermissionPolicy.cs`, `ToolBrokerService.cs`), конфігурацію (`NomadConfig.cs`), планувальник (`TaskPlannerService.cs`), точки інтеграції CLI/API (`ChatService`, `NomadApiHost`, `NomadApplication`). Повний повторний аудит не проводився (ТЗ §1).

| Компонент | Стан до сесії | Дія 01G.1 |
|---|---|---|
| Веб-модуль (`src\Nomad.Chat\Web\*`) | Був відсутній | **Створено** каркас: контракти, політика URL, транспортна межа, mock-провайдери, оркестрація |
| Інструменти `web.*` | Були відсутні | **Створено** `WebStatusTool`, `WebSearchTool`, `WebFetchTool`; зареєстровано в `ToolBrokerService` (35 інструментів) |
| Конфігурація `web.*` | Була відсутня | **Додано** `WebConfig` + валідація + типовий блок у `config\nomad.json` |
| Коди помилок / політика дозволів | Не знали про `WEB_*` / категорію Web | **Додано** категорію `Web`, можливості `web.status/search/fetch/network`, мапінг `WEB_*` → `NOMAD_TOOL_*`, DENY для `web.network*` при `allowNetwork=false` |
| Mock-провайдери й транспортна межа | Були відсутні | **Створено**: `MockWebSearchProvider`, `MockWebPageFetcher`, `MockWebDnsResolver`, `SystemWebDnsResolver`, `GuardedWebFetcher`, `WebTextExtractor`; реальний `IWebTransport` не реалізовано |
| Task Planner (BL-80) | Крок `WAITING` не оновлювався після зовнішнього рішення брокера (approve через CLI/API) | **Виправлено** (міні-завдання): підписка `ExecutionCompleted` → `OnToolExecutionCompleted` + тести |
| `config\nomad.json` | 2721 Б, без секції `web` | **Додано** секцію `web` з типовими значеннями (2994 Б) |
| Схема БД, `data\nomad.db`, `config\nomad.local.json` | v9, робочі | **Не змінювалися** |

Кандидати з `BACKLOG.md` для міні-завдання (§2 ТЗ):

- **BL-80** — вибрано: підтверджений некритичний дефект, зрозуміла причина, невеликий обсяг (синхронізація кроку плану після рішення брокера).
- **BL-79** — не вибрано: `FsOps.DiskReserveBytes` (16 МБ) vs `resources.diskReserveGb` (10 GiB) — узгодження політики резерву місця не є малою зміною; **залишається відкладеним**, без змін.
- **BL-81** — не вибрано: заповнення параметрів кроків шаблону «files» з цілі/діалогу — окрема функціональність; **залишається відкладеним**, без змін.

Додатково під час роботи виправлено два підтверджені малі дефекти поточного каркаса: падіння завантаження конфігурації на `"web": null` і відсутність мапінгу `WEB_*` у `ToolErrorCodes.ToNomadCode` (див. §7).

---

## 3. Що створено та змінено

### 3.1 Нові файли веб-модуля (`src\Nomad.Chat\Web\`)

| Файл | Рядків | Зміст |
|---|---|---|
| `WebContracts.cs` | 233 | `WebErrorCodes` (14 кодів `WEB_*` + `All`), `WebProviders` (`mock`/`http`/`none`), `WebModuleStates` (`READY`/`DISABLED`), `WebWarnings` (9 стабільних попереджень), `WebException` (`Code`), `WebSearchRequest`/`WebSearchHit` (title, url, snippet, source)/`WebSearchResult` (query, provider, `IsMock`, `RealSearch`, results, totalAvailable, truncated, warnings), `WebFetchResult` (url, finalUrl, title, text, statusCode, contentType, `FetchedAt`, `IsMock`, `RealFetch`, truncated, bytesReceived, warnings), `WebFetchOptions`, `WebSafetyPolicy`, `WebModuleStatus`, інтерфейси `IWebDnsResolver`, `IWebSearchProvider`, `IWebPageFetcher`, `IWebTransport` + `WebTransportRequest`/`WebTransportResponse` |
| `WebModule.cs` | 320 | Точка входу: `GetStatus()`, `SearchAsync(query, limit, ct)`, `FetchAsync(url, ct)`. Конструюється з `NomadConfig`, `INomadLog`, `NomadDatabase`, `Func<DateTimeOffset>`, резолвера, провайдера пошуку, фетчера, транспорту; для `provider="mock"` — mock-реалізації, для `"http"` — `GuardedWebFetcher` (без реального транспорту), для `"none"` — жодного провайдера. Валідація query (trim, непорожній, ≤ `maxQueryChars`), `limit` (nullable; за замовчуванням `maxResults`, обрізається до `maxResults` із `limit_clamped_to_config`), `results_truncated`/`text_truncated`; тайм-аут (`WEB_TIMEOUT`), скасування (`WEB_CANCELLED`); примусове маркування mock; журналювання `search_start`/`search_done`/`search_failed` і `fetch_start`/`fetch_done`/`fetch_failed`/`fetch_blocked` у лог і `system_events` (kind/source `web`) без тексту запиту й query-токенів URL |
| `WebUrlGuard.cs` | 216 | `MaxUrlLength=2048`, `BlockedAddressRanges` (20 діапазонів), `ParseAndCheckStatic(rawUrl)`, `ValidateAsync(rawUrl, resolver, ct)`, `IsBlockedAddress(IPAddress)`. Лише `http`/`https`; заборона пробілів, керуючих символів, зворотних слешів, `user:pass@`; `localhost`, `*.localhost`, `*.local`, `*.internal`, `*.home.arpa`, `metadata.google.internal`; числові хости лише канонічний dotted-quad (альтернативні записи — ціле число, hex, octal, скорочений dotted — `WEB_HOST_BLOCKED`); percent/zone-id у хості; IPv4 0/8, 10/8, 100.64/10, 127/8, 169.254/16, 172.16/12, 192.0.0/24, 192.168/16, 198.18/15, 224/4, 240/4; IPv6 `::`, `::1`, fc00::/7, fe80::/10, fec0::/10, ff00::/8, `100::/64`, 64:ff9b::/96 (NAT64, вбудований IPv4), 2002::/16 (6to4), IPv4-mapped; `ValidateAsync` резолвить хост і перевіряє **кожну** отриману адресу, порожній/помилковий резолв → `WEB_DNS_RESOLUTION_FAILED` |
| `WebTransport.cs` | 144 | `WebTextExtractor.Extract(html, contentType)` — заголовок `<title>` (HTML-декодування) і текст без `<script>`, `<style>`, коментарів, тегів; `GuardedWebFetcher` — реалізація `IWebPageFetcher` для `provider="http"`: без транспорту `IsAvailable=false` і `WEB_TRANSPORT_NOT_IMPLEMENTED`; перед **кожним** запитом `WebUrlGuard.ValidateAsync`; перенаправлення 301/302/303/307/308, відносні `Location` розв'язуються від поточного URL, ліміт `MaxRedirects` → `WEB_TOO_MANY_REDIRECTS`, відсутній `Location` → `WEB_FETCH_FAILED`; не-2xx → `WEB_FETCH_FAILED`; `Truncated`/перевищення `MaxResponseBytes` → `WEB_RESPONSE_TOO_LARGE`; порожня відповідь → `WEB_FETCH_FAILED`; `FetchedAt` з ін'єктованого годинника; `RealFetch=true`, `IsMock=false`; обрізання тексту до `MaxTextChars` (`Truncated=true`) |
| `WebProviders.cs` | 152 | `MockWebSearchProvider` — 10 демонстраційних результатів `[MOCK]` на `.invalid`, `source="mock"`, `IsMock=true`, `RealSearch=false`; `MockWebPageFetcher` — демонстраційна сторінка `[MOCK]`, статус 200, `IsMock=true`, `RealFetch=false`; `MockWebDnsResolver` — повертає публічний `203.0.113.10` без мережі; `SystemWebDnsResolver` — `Dns.GetHostAddressesAsync` (для майбутнього реального транспорту; у тестах не викликається) |
| `src\Nomad.Chat\Tools\WebTools.cs` | 229 | `WebStatusTool` (`web.status`, без параметрів), `WebSearchTool` (`web.search`: `query` обов'язковий, `limit` 1–50 опційний), `WebFetchTool` (`web.fetch`: `url` обов'язковий). Усі — категорія `Web`, рівень ризику `A`, permission `None`, без підтвердження; `Data` — JSON із полями контрактів (camelCase) + `warnings`; `WebException` → `ToolExecutionOutcome.Fail(ex.Code, ex.Message)`; без `Web`-контексту → `TOOL_UNAVAILABLE` |

### 3.2 Зміни в наявному коді

| Файл | Зміна |
|---|---|
| `src\Nomad.Core\Configuration\NomadConfig.cs` | `NomadConfig.Web` (`WebConfig`): `Enabled=true`, `Provider="mock"`, `MaxResults=5`, `MaxQueryChars=400`, `TimeoutSeconds=15`, `MaxResponseBytes=2097152`, `MaxRedirects=5`, `MaxTextChars=20000`, `UserAgent="NOMAD-BI/2.1 (web-foundation; local)"`; `Normalize`: `config.Web ??= new WebConfig()`; `ValidateWeb`: `provider` ∈ {`mock`,`http`,`none`} (без урахування регістру, нормалізується), `maxResults` 1–50, `maxQueryChars` 10–2000, `timeoutSeconds` 1–60, `maxResponseBytes` 65536–16777216, `maxRedirects` 0–10, `maxTextChars` 100–200000, `userAgent` непорожній (після trim), без керуючих символів, ≤200 |
| `src\Nomad.Chat\Tools\ToolContracts.cs` | Категорія `ToolCategories.Web="Web"` (+ опис), можливості `web.status`/`web.search`/`web.fetch`/`web.network`, `ToolExecutionContext.Web` (`WebModule?`); `ToolErrorCodes.ToNomadCode`: `WEB_DISABLED`→`ToolDisabled`, `WEB_INVALID_URL`/`WEB_INVALID_QUERY`→`ToolInvalidArgument`, `WEB_SCHEME_NOT_ALLOWED`/`WEB_HOST_BLOCKED`/`WEB_ADDRESS_BLOCKED`→`ToolPathNotAllowed`, `WEB_DNS_RESOLUTION_FAILED`/`WEB_FETCH_FAILED`/`WEB_TOO_MANY_REDIRECTS`→`ToolExecutionFailed`, `WEB_TIMEOUT`→`ToolOperationTimeout`, `WEB_CANCELLED`→`ToolOperationCancelled`, `WEB_RESPONSE_TOO_LARGE`→`ToolResourceLimitExceeded`, `WEB_PROVIDER_UNAVAILABLE`/`WEB_TRANSPORT_NOT_IMPLEMENTED`→`ToolProviderUnavailable` |
| `src\Nomad.Chat\Tools\ToolPermissionPolicy.cs` | Категорія `Web` із можливістю `web.network*` (або `web.*`-мережеві) при `!AllowNetwork` (типово) → `DENY`, `PermissionScopes.SeparatePermission`, `PERMISSION_DENIED`; локальні `web.status/search/fetch` (mock) лишаються дозволеними як рівень A |
| `src\Nomad.Chat\Tools\ToolBrokerService.cs` | Властивість `Web` (`new WebModule(config, log, database, _clock)`); реєстрація `WebStatusTool`, `WebSearchTool`, `WebFetchTool` у вбудованому реєстрі (35 інструментів) |
| `src\Nomad.Chat\TaskPlannerService.cs` | **BL-80:** `OnToolExecutionCompleted(ToolResult?)` — після події `ExecutionCompleted` брокера оновлює крок плану (`WAITING` → `COMPLETED`/`FAILED`) у межах `_writeLock`/транзакції, з `ResultReference`, `ExecutionStatus`, `CompletedAt`/`ActualResult` або нотаткою `failed`, `RecomputePlanStatus`, журналом `step_tool_completed_externally`; `ApplyToolResultToStep`: при успіху зберігає `ApprovalStatus=APPROVED`, якщо результат підтверджено (раніше ставало `NOT_REQUIRED`); при `Cancelled` → `ApprovalStatus.CANCELLED` |
| `src\Nomad.Api\NomadApplication.cs` | Підписка: `broker.ExecutionCompleted += result => { try { taskPlanner.OnToolExecutionCompleted(result); } catch ... }` (реєстрація після створення планувальника й брокера) |
| `config\nomad.json` | Додано секцію `web` з типовими значеннями (файл 2994 Б, SHA-256 `4ebeb59f…`; PRE-копія містила 2721 Б, `4ff31a70…`) |

Нові залежності не додавалися; використано лише BCL (`System.Net`, `System.Text`, `System.Text.Json`) і наявні механізми NOMAD. Абсолютних шляхів у новому коді немає; логи/БД тестів — у тимчасових коренях `TestWorkspace`.

### 3.3 Міні-завдання: BL-80

| Поле | Зміст |
|---|---|
| ID | **BL-80** (Task Planner / Tool Broker, низький пріоритет; відкрито в ADVANCED-01F) |
| Причина | Крок плану, що очікує підтвердження, виконувався брокером через `ApproveAsync`/`RejectAsync`/`CancelAsync` (CLI/API/web), але `TaskPlannerService` дізнавався про результат лише всередині `ExecuteStepAsync`; зовнішнє рішення не поверталося в план → крок назавжди лишався `WAITING` з нотаткою `tool_waiting_approval`. Додатково при успішному виконанні підтвердженого кроку `ApplyToolResultToStep` виставляв `ApprovalStatus=NOT_REQUIRED`, бо `ToolResult.ApprovalRequired=false` після approve. |
| Зміна | `TaskPlannerService.OnToolExecutionCompleted(ToolResult?)` (оновлює лише крок із тим самим `PlanId`/`StepId` у стані `WAITING`; ігнорує події без прив'язки до плану й не-термінальні статуси; помилки планувальника не ламають брокер); `ApplyToolResultToStep` зберігає `APPROVED` за `result.ApprovalStatus == Approved`, `CANCELLED` при `Cancelled`; `NomadApplication` підписує `broker.ExecutionCompleted` на `taskPlanner.OnToolExecutionCompleted`. |
| Перевірка | `WebTests.TaskPlanner_WaitingStep_IsSyncedAfterExternalApproveRejectAndCancel`: `filesystem.mkdir` як крок плану → `ExecuteStepAsync` → `WAITING`/`PENDING`, заявка брокера з `PlanId`/`StepId`; `ApproveAsync` → крок `COMPLETED`, `ApprovalStatus=APPROVED`, `CompletedAt` і `ActualResult` заповнені, `ResultReference=RequestId`, нотатки без `tool_waiting_approval`, план `COMPLETED`, каталог створено; `RejectAsync` → `FAILED`/`REJECTED`, нотатка `failed`, каталогу немає; `CancelAsync` → `FAILED`/`CANCELLED`, нотатка `failed`; сторонній виклик `web.status` без плану не ламає планувальник. |
| Рішення | **BL-80 закрито** (виправлено й перевірено; є частиною 01G.1 як міні-завдання). |

### 3.4 Нові тести

| Файл | Обсяг | Покриття |
|---|---|---|
| `tests\Nomad.Tests\WebTests.cs` | 1644 рядки; 34 `[Fact]` + 8 `[Theory]` (79 `InlineData`) = **113 випадків** | Коди помилок і мапінг `NOMAD_TOOL_*`; конфіг (типові значення, локальний оверлей, `"web": null`, 17 некоректних значень → `ConfigValidationFailed`, відповідність `config\nomad.json`); `web.status` (mock, disabled, none, http без транспорту, прапорці безпеки); пошук (mock-маркування, `[MOCK]`, `.invalid`, `source=mock`, ліміти/обрізання, валідація query/limit, неможливість зняти mock-прапорець, null-результат → `WEB_PROVIDER_UNAVAILABLE`, тайм-аут 1 с → `WEB_TIMEOUT`, скасування → `WEB_CANCELLED`, журнал без тексту запиту); читання (mock-сторінка, ін'єктований час, обрізання тексту, спроба підробки `RealFetch`, disabled/none/null, тайм-аут/скасування, небезпечні URL до виклику провайдера); URL-політика (дозволені http/https; ftp/file/javascript/data; malformed/керуючі/`user:pass@`/довжина >2048; localhost/`*.local`/`*.internal`/`*.home.arpa`; приватні/loopback/link-local/CGNAT/мультикаст/резерв IPv4 і IPv6; альтернативні записи IP; `IsBlockedAddress`; 20 діапазонів); DNS-межа (усі адреси перевіряються, публічна `203.0.113.10`, змішана з `10.0.0.5`, порожній/виняток/null-резолвер); `GuardedWebFetcher` (без транспорту, перенаправлення на loopback і на хост із приватним DNS — блокування до другого запиту, ліміт перенаправлень, відсутній `Location`, зміна схеми на `file:`/`javascript:`, 404, `Truncated`/перевищення розміру, null-відповідь, успіх із відносним `Location`, витяг `<title>`/тексту без `<script>/<style>/коментарів`, ін'єктований час, обрізання тексту); `WebTextExtractor`; інтеграція з брокером (реєстр 35, рівень A, категорія `Web`, permission `None`; `web.status`/`web.search`/`web.fetch`; небезпечні URL → стабільні коди; відсутній `url` → `INVALID_PARAMETERS`; без `Web`-контексту → `TOOL_UNAVAILABLE`; `enabled=false` → `WEB_DISABLED`, статус `DISABLED`); політика (`web.network` → `DENY`, `PERMISSION_DENIED`; fake-інструмент не виконується); журналювання (кореневий `nomad-*.log` і `system_events` kind/source `web`: `search_start/done`, `fetch_start/done`, `fetch_blocked`; немає `secret-query-123`, `supersecret`, `token=`); API/CLI (`/api/tools/web.*/execute`, `/api/messages` `/tools list` → 35 і `web.*`, `/tools run web.status`, `web.fetch` з небезпечним URL → `isError=true`, `NOMAD_TOOL_PATH_NOT_ALLOWED`, `tool.errorCode=WEB_ADDRESS_BLOCKED`, успішний `web.fetch`); BL-80 (див. §3.3). |

Усі дані синтетичні; тести працюють на ізольованих `TestWorkspace`; зовнішня мережа й реальний DNS не використовуються (DNS/транспорт — локальні fake-реалізації). Наявні тести не вимикалися, їхні очікування не змінювалися.

### 3.5 Документація та постачання

| Файл / шлях | Зміна |
|---|---|
| `docs\ADVANCED-01G.1.md` | **NEW** — цей звіт |
| `STATUS.md` | блок ADVANCED-01G.1 (актуальний статус), оновлено шапку |
| `BACKLOG.md` | розділ ADVANCED-01G.1: BL-80 закрито; BL-79/BL-81 лишаються відкладеними; BL-67/BL-78 без змін; нові BL-82/BL-83 (інформаційно, для 01G.2) |
| `docs\MODIFIED_FILES.md` | розділ ADVANCED-01G.1 |
| `docs\TEST_RESULTS.md` | розділ ADVANCED-01G.1 |
| `docs\NOMAD_DEV_LOG.md` | запис 2026-12-25 ADVANCED-01G.1 |
| `app\` | перепубліковано `dotnet publish src\Nomad.Cli -c Release -r win-x64 --self-contained true -o app` — 356 файлів, 122 891 764 Б; `app\Nomad.Chat.dll` SHA-256 `25aa870629d8ee7ad5444fbc9234101d6748e0b0a68d618aaee7700909a16cf2` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` |
| `.tmp-01g1\` | службові логи/докази (не входить до поставки) |

---

## 4. Контракти та політика безпеки (зведення)

| Аспект | Реалізація 01G.1 |
|---|---|
| Пошук | `WebModule.SearchAsync(query, limit?)` → `WebSearchResult { Query, ProviderId, ProviderName, IsMock, RealSearch, Results[{Title, Url, Snippet, Source}], TotalAvailable, Truncated, Warnings }`; інструмент `web.search` приймає `query` (обов'язково) і `limit` (1–50, опційно) |
| Читання | `WebModule.FetchAsync(url)` → `WebFetchResult { Url, FinalUrl, Title, Text, StatusCode, ContentType, FetchedAt, IsMock, RealFetch, Truncated, BytesReceived, Warnings }`; інструмент `web.fetch` приймає `url` |
| Статус | `WebModule.GetStatus()` → `WebModuleStatus { Component, State, Enabled, ProviderId, ProviderName, IsMock, RealSearchAvailable, RealTransportImplemented, TransportStatus, SearchProviderAvailable, FetchProviderAvailable, MaxResults, MaxQueryChars, MaxTextChars, Safety, Warnings }`; інструмент `web.status` |
| Помилки | 14 кодів `WEB_*`; у брокері/API повертаються як `ErrorCode` інструмента; CLI `/tools run` мапить у `NOMAD_TOOL_*` (`ToolErrorCodes.ToNomadCode`); `INVALID_PARAMETERS` — для відсутніх/невалідних за схемою параметрів |
| Дозволи | `web.*` — категорія `Web`, рівень A, permission `None`, без підтвердження; будь-який інструмент із `web.network*` → `DENY` (`PERMISSION_DENIED`, `separate_permission_required`) при `allowNetwork=false` (типово); жодних виконавців рівня C для вебу немає |
| Схеми | лише `http`, `https` |
| Хости | блокуються `localhost`, `*.localhost`, `*.local`, `*.internal`, `*.home.arpa`, `metadata.google.internal`, zone-id/percent у хості |
| Адреси | IPv4: 0/8, 10/8, 100.64/10, 127/8, 169.254/16, 172.16/12, 192.0.0/24, 192.168/16, 198.18/15, 224/4, 240/4; IPv6: `::`, `::1`, fc00::/7, fe80::/10, fec0::/10, ff00::/8, `100::/64`, 64:ff9b::/96 (вбудований IPv4), 2002::/16 (6to4), IPv4-mapped; невідоме сімейство — блокується |
| Альтернативні записи IP | ціле число, hex (`0x7f000001`), octal (`0177.0.0.1`), скорочений dotted (`127.1`), hex-мітки → `WEB_HOST_BLOCKED` |
| DNS | `WebUrlGuard.ValidateAsync`: після резолву перевіряється **кожна** адреса; порожній результат/виняток/відсутній резолвер → `WEB_DNS_RESOLUTION_FAILED`; IP-літерал уже перевірено статично |
| Перенаправлення | 301/302/303/307/308; перед кожним стрибком повторний `ValidateAsync` (схема/хост/DNS/адреси); відносний `Location` розв'язується; ліміт `maxRedirects` (0–10, типово 5) → `WEB_TOO_MANY_REDIRECTS`; відсутній `Location` → `WEB_FETCH_FAILED`; перехід на `file:`/`javascript:` → `WEB_SCHEME_NOT_ALLOWED` |
| Ліміти | `timeoutSeconds` 1–60 (типово 15) → `WEB_TIMEOUT`; `maxResponseBytes` 65536–16777216 (типово 2 МБ) → `WEB_RESPONSE_TOO_LARGE`; `maxTextChars` 100–200000 (типово 20000) → обрізання з `text_truncated`; `maxResults` 1–50 (типово 5); `maxQueryChars` 10–2000 (типово 400) |
| Транспорт | `IWebTransport` — контракт майбутнього реального HTTP; у 01G.1 **не реалізовано**. `GuardedWebFetcher` виконує всю політику на межі транспорту; без транспорту — `WEB_TRANSPORT_NOT_IMPLEMENTED`. `provider="http"` приймається конфігом, але `web.search` → `WEB_PROVIDER_UNAVAILABLE`, `web.fetch` → `WEB_TRANSPORT_NOT_IMPLEMENTED` |
| Недовірливий вміст | вміст сторінок — дані, не команди; `WebTextExtractor` вирізає `<script>/<style>/коментарі`; інструкції зі сторінок не виконуються й не впливають на політику; `web.fetch` не виконує авторизацію, дії чи обхід CAPTCHA |
| Журналювання | `data\logs\nomad-YYYYMMDD.log` (`[web]`, `event=...`) і `system_events` (kind `web`, source `web`, meta з `event`, provider, host, path, errorCode, durationMs, chars, outcome); не пишуться текст запиту, query-токени URL, облікові дані, секрети; для blocked — `fetch_blocked` без повного URL |

---

## 5. PRE-копія (ТЗ §2, §6)

| Поле | Значення |
|---|---|
| Шлях | `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01G.1-PRE-20261225-1118\` |
| Дата | 2026-12-25 11:18:56 +02:00 |
| Архів | `NOMAD_ADVANCED-01G.1-PRE-20261225-1118.zip` — 367 320 Б |
| SHA-256 архіву | `341cfc863c72c3f7c4ec79decdf23beaf288c04cba7da5c8524c7aa33549216f` |
| Файлів / розпаковано | 18 файлів / 933 297 Б (цільові файли майбутніх змін + копії робочої БД і конфігів) |
| Робоча БД | `nomad.db` 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f` (v9) — копія в PRE, **не змінювалася** |
| Конфіг | `config\nomad.local.json` SHA-256 `fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f` — копія в PRE, **не змінювався**; `config\nomad.json` до змін — `4ff31a7080401f002b39752a273368644980f01aabfedf601fd2a2793dcfa6eb` (2721 Б), копія в PRE |
| Доказ | `.tmp-01g1\pre-backup.json`, `backup_pre.py`, `backup-meta.json` |

Одна PRE-копія (зроблена до змін 01G.1); повторно не створювалася; попередні копії (01F, RESOURCE-01, PORTABILITY-01, STABILIZATION-01.1, FIX) не видалялися.

---

## 6. Перевірки (ТЗ §7)

### 6.1 Збірка

`dotnet build Nomad.slnx -c Release --nologo` (SDK 10.0.405 із `D:\NOMAD AI CHAT\NOMAD-DEV-RUNTIME\dotnet`) → **0 попереджень, 0 помилок**.

### 6.2 Цільові прогони (ліміт 300 с на прогін)

| Прогін | Фільтр / обсяг | Результат | Лог |
|---|---|---|---|
| Наявні цільові (до нових тестів) | `ToolBrokerTests|PerceptionTests|Advanced01FIntegrationTests` — 31 | **31/31 PASS**, ~47 с | `.tmp-01g1\existing-tests-1.log`, `existing-tests-2.log` |
| Цільовий 1 (після додавання `WebTests`) | `WebTests|ToolBrokerTests|PerceptionTests|Advanced01FIntegrationTests` — 144 | 136/144, **8 падінь** (див. §7) | `.tmp-01g1\targeted-1.log` |
| `WebTests` після виправлень | 113 випадків | **113/113 PASS**, 13 с | `.tmp-01g1\web-2.log` |
| Цільовий 2 (фінальний) | ті самі 4 групи — 144 | **144/144 PASS**, 53 с | `.tmp-01g1\targeted-3.log` |
| Повна регресія | усі тести — 365 (252 наявних + 113 нових) | **365/365 PASS**, 0 failed, 0 skipped, 3 хв 32 с (212 с < 300 с) | `.tmp-01g1\full-1.log` |

Базова лінія до 01G.1 — 252/252 (ADVANCED-01F). Усі прогони в межах тайм-ауту 300 с; повторів понад один не знадобилося. Повний аудит репозиторію не запускався.

Покриття критеріїв приймання (ТЗ §8):

| Критерій | Підтвердження |
|---|---|
| Каркас імпортується й підключений до системи інструментів | `WebTests` (реєстр 35 інструментів, `web.status/search/fetch` через брокер, API, CLI); Release build 0/0 |
| Контракти й помилки перевірені | 113 випадків `WebTests`: поля контрактів, 14 кодів, мапінг `NOMAD_TOOL_*`, валідація, тайм-аут/скасування/ліміти, null-результати |
| Небезпечні URL відхиляються | Статична перевірка (схеми, хости, приватні/loopback/link-local, альтернативні записи IP), DNS-перевірка кожної адреси, перенаправлення на loopback/приватний хост/іншу схему, ліміт перенаправлень |
| Mock явно позначений | `IsMock=true`, `RealSearch=false`/`RealFetch=false`, `[MOCK]`, `.invalid`, `source="mock"`, `mock_provider`; неможливість зняти маркування; `web.status` → `RealSearchAvailable=false`, `RealTransportImplemented=false`, `NOT_IMPLEMENTED`; `provider="http"` без транспорту → `WEB_TRANSPORT_NOT_IMPLEMENTED` |
| Переносимість шляхів збережена | Нові файли не містять абсолютних шляхів; `config\nomad.json` — відносних шляхів не додано (секція `web` без шляхів); тести — на `TestWorkspace`; `data\nomad.db` і `config\nomad.local.json` без змін; `workspace\` у робочому корені не створювався |
| Виправлення попередніх помилок задокументовані | §3.3 (BL-80: ID, причина, зміна, перевірка) і §7 (два малі дефекти каркаса + triage тестів) |
| Реальний пошук/браузер не вважаються готовими | Явно зафіксовано в §1, §8, `STATUS.md`, `BACKLOG.md` (BL-82/BL-83), `web.status` |

### 6.3 Робочий корінь і постачання

| Об'єкт | Стан |
|---|---|
| `data\nomad.db` | 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f` (v9, mtime 2026-12-24 12:16) — **без змін** |
| `config\nomad.local.json` | 362 Б, SHA-256 `fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f` — **без змін** |
| `config\nomad.json` | 2994 Б, SHA-256 `4ebeb59faeb0363802b1bee0aed3c24e55c9a6884d289cd03b33bcf21cddccc5` (mtime 2026-12-25 11:20) — **додано лише секцію `web`**, решта без змін; PRE-версія в копії |
| `workspace\` | відсутній (не створювався) |
| `app\` | 356 файлів, 122 891 764 Б; `app\Nomad.Chat.dll` SHA-256 `25aa870629d8ee7ad5444fbc9234101d6748e0b0a68d618aaee7700909a16cf2` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` |
| Схема БД | v9 — не змінювалася |
| Попередні копії в `BACKUPS\` | не видалялися; PRE-копія 01G.1 — одна |

---

## 7. Дефекти й падіння, виявлені та усунені в ході роботи

| № | Прояв | Причина | Виправлення |
|---|---|---|---|
| 1 | `config\nomad.local.json` з `"web": null` → `NullReferenceException` під час завантаження конфігурації | `NomadConfigLoader`/`Normalize` не підставляв типовий `WebConfig` для null-значення | `NomadConfig.Normalize`: `config.Web ??= new WebConfig();`; тест `Config_LocalOverlay_MergesWeb_AndNullWebUsesDefaults` |
| 2 | CLI `/tools run web.fetch url=http://127.0.0.1/` повертав би загальний `NOMAD_TOOL_INTERNAL_ERROR` замість змістовного коду | `ToolErrorCodes.ToNomadCode` не знав кодів `WEB_*` | Додано мапінг 14 `WEB_*` → `NOMAD_TOOL_*`; тести `ErrorCodes_AreUniqueComplete_AndMappedToStableNomadCodes` і CLI-тест (`NOMAD_TOOL_PATH_NOT_ALLOWED`, `tool.errorCode=WEB_ADDRESS_BLOCKED`) |
| 3 | BL-80: після `ApproveAsync` крок плану лишався `WAITING`; після виправлення синхронізації `ApprovalStatus` ставав `NOT_REQUIRED` замість `APPROVED` | Не було підписки на `ExecutionCompleted`; `ApplyToolResultToStep` орієнтувався лише на `result.ApprovalRequired` (після approve він `false`) | `OnToolExecutionCompleted` + підписка в `NomadApplication`; у `ApplyToolResultToStep` враховується `result.ApprovalStatus == Approved` (і `Cancelled`); тест BL-80 |
| 4 | Тестові дублі: 4 тести `GuardedWebFetcher` падали з `WEB_DNS_RESOLUTION_FAILED` замість очікуваних `WEB_ADDRESS_BLOCKED`/`WEB_TOO_MANY_REDIRECTS`/`WEB_SCHEME_NOT_ALLOWED` | Дефект тестового дубля: `new FakeDnsResolver()` (без аргументів) повертав порожній список адрес, а `ValidateAsync` коректно відхиляв хост без адрес | Типовий `FakeDnsResolver()` повертає публічний `203.0.113.10` (як `MockWebDnsResolver`); порожній/помилковий резолв тестується окремо явними лямбдами |
| 5 | Тест `http://ex%61mple.com/` очікував `WEB_HOST_BLOCKED`, отримано `WEB_INVALID_URL`; тест `http://example.com/\n` не кидав винятку | .NET `Uri` відхиляє percent-кодування в хості ще до перевірки гварда (URL усе одно відхилено); `ParseAndCheckStatic` навмисно робить `Trim()` вхідного URL, тому кінцевий `\n` зрізався | Очікування тестів приведено до фактичної безпечної поведінки: percent-хост → `WEB_INVALID_URL`; керуючий символ перевіряється всередині URL (`http://example.com/a\nb`) → `WEB_INVALID_URL`; продукт не змінювався |
| 6 | Тест журналювання падав із `IOException: file is being used by another process` | `NomadLogger` тримає файл відкритим на запис; `File.ReadAllText` не сумісний із відкритим записувачем | Тест читає лог через `FileStream` із `FileShare.ReadWrite | FileShare.Delete` (як зовнішній спостерігач); продукт не змінювався |

Цикл фінальної перевірки/виправлення — 1 (у межах ТЗ §7: один повтор, далі фіксація й перехід далі).

---

## 8. Відомі проблеми, відкриті питання та BACKLOG

| ID | Пріоритет | Опис | Пропозиція / коли |
|---|---|---|---|
| BL-80 | — | **Закрито в ADVANCED-01G.1** (міні-завдання; див. §3.3) | — |
| BL-79 | Низький | `FsOps.DiskReserveBytes` = 16 МБ vs `resources.diskReserveGb` (10 GiB) — політика резерву місця; не є малою зміною, **лишається відкладеним** | Окремим рішенням узгодити операційний резерв із `ResourcePolicy` |
| BL-81 | Низький | Шаблон «files» (кроки 4–6) без попередньо заповнених параметрів — **лишається відкладеним** | Виводити параметри з цілі/діалогу або питати перед запуском кроку |
| BL-67 | Низький (з 01E) | Візуальний браузерний прогін вкладки «Інструменти» не виконувався; нові `web.*` перевірено API/CLI-тестами | Пройти вкладку в реальному браузері |
| BL-78 | Низький | Тестові копії для приймання (`C:\RESOURCE-01\…`, `C:\PORTABILITY-01\…`, `D:\ADVANCED-01F-PORT\…`) — видалити після приймання власником; у 01G.1 нових копій не створювалося | Видалення за рішенням власника |
| BL-82 | Інформаційно (01G.2+) | Реальний вебпошук, реальний HTTP-транспорт (`IWebTransport`), браузер/JS-рушій, авторизація на сайтах і обхід CAPTCHA **не реалізовано** — свідомо за межами 01G.1; `provider="http"` приймається конфігом, але повертає `WEB_TRANSPORT_NOT_IMPLEMENTED`/`WEB_PROVIDER_UNAVAILABLE` | Реалізовувати в окремих підзавданнях 01G.2–01G.7 за окремими ТЗ |
| BL-83 | Низький (для 01G.2) | `GuardedWebFetcher` перевіряє адреси після DNS, але реальний транспорт має підключатися саме до перевіреної IP-адреси (pin) або повторно перевіряти з'єднання, щоб уникнути DNS-rebinding TOCTOU; `SystemWebDnsResolver` у 01G.1 не перевірявся живим DNS (тести — лише локальні fake, ТЗ §7); політика портів (80/443) не обмежувалася | Врахувати в контракті `IWebTransport`/резолвера для 01G.2, додати тести на pinning і явне рішення щодо портів |

**Відкриті питання (для власника / 01G.2):**

1. **DNS-rebinding / TOCTOU:** поточна перевірка (`ValidateAsync`) гарантує, що всі адреси на момент перевірки публічні, але транспорт, що сам повторно резолвить ім'я, теоретично може отримати іншу адресу. Для реального транспорту в 01G.2 потрібно зафіксувати: підключення до перевіреної IP або перевірка фактичної віддаленої адреси після з'єднання (BL-83). У 01G.1 реального транспорту немає, тому ризик не активний.
2. **Семантика `web.status` при `enabled=false`:** статус повертає `State="DISABLED"`, `Enabled=false`, warning `web_disabled` як успішну діагностику, тоді як `web.search`/`web.fetch` → `WEB_DISABLED`. Підтвердити, що це бажана поведінка для діагностики.
3. **`provider="http"` без транспорту:** конфіг приймає значення, але реального провайдера немає; статус чесно повідомляє `NOT_IMPLEMENTED` і `transport_not_configured`. Підтвердити назви/семантику для 01G.2 перед реалізацією транспорту.
4. **Порти:** політика 01G.1 не обмежує номери портів для `http`/`https` (лише схема/хост/адреси). Для 01G.2 вирішити, чи дозволяти лише 80/443 (і, можливо, 8080/8443), чи лишати як є.
5. **`SystemWebDnsResolver`:** реалізовано для майбутнього транспорту, але живий DNS у 01G.1 не перевірявся (ТЗ §7 вимагає локальних mock-тестів). Перевірити в 01G.2 разом із реальним транспортом.
6. **Недовірливий вміст:** поки що є лише mock-сторінки; для 01G.2+ потрібно зберегти правило «вміст сторінки — дані, не команди» на рівні Orchestrator/LLM (сторінка не може ініціювати інструменти/підтвердження) і перевірити це тестом.
7. **BL-79/BL-81** свідомо не входили в міні-завдання й лишаються відкладеними; рішення про їх виконання — за власником.

Поза обсягом 01G.1 (не реалізовувалося): повноцінний браузер, JS-рушій, авторизація на сайтах, автоматичні дії, CAPTCHA, важкі залежності, GPU.

**Рекомендація щодо 01G.2:** реалізувати реальний HTTP-транспорт за `IWebTransport` (лише HTTP/HTTPS, GET, потокове читання з лімітом `MaxResponseBytes`, тайм-аут, скасування, перенаправлення через наявний `GuardedWebFetcher`, DNS-pinning/перевірка віддаленої адреси, заборона облікових даних/куків за замовчуванням, явне opt-in налаштування провайдера `http`), а також один реальний пошуковий провайдер за окремим рішенням (без вбудованих ключів/секретів). Тести — з локальним тестовим HTTP-сервером або fake-транспортом на зразок `ToolBrokerTests.Host` (loopback дозволяти лише тестовому транспорту в тестах, не послаблюючи `WebUrlGuard` для робочого режиму); живі мережеві перевірки — окремим явним smoke-прогоном, не в автоматичній регресії. Перед 01G.2 зафіксувати відповіді на відкриті питання 1–4.

---

## 9. Підсумковий звіт (ТЗ §9)

- **Stage:** ADVANCED-01G.1 (підзавдання ADVANCED-01G)
- **Name:** Web Search & Browser Foundation — каркас веб-модуля
- **Status:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником)
- **Build:** Release, `Nomad.slnx` — 0 попереджень, 0 помилок; portable `app\` перепубліковано (356 файлів, 122 891 764 Б; `Nomad.Chat.dll` `25aa8706…` = фінальна Release-збірка)
- **Tests:** xUnit **365/365 PASS** (0 failed, 0 skipped, 3 хв 32 с); нові `WebTests` — **113/113 PASS**; цільовий фінальний прогін — **144/144 PASS**
- **New Tests:** 113 випадків (34 `[Fact]` + 8 `[Theory]` із 79 `InlineData`) у `tests\Nomad.Tests\WebTests.cs`
- **Regression Tests:** 252 наявних — усі пройдено; очікування наявних тестів не змінювалися
- **Mini-task:** BL-80 — виправлено й перевірено (ID, причина, зміна, перевірка — §3.3); BL-79/BL-81 не вибиралися (не малі), лишаються відкладеними
- **Created:** `src\Nomad.Chat\Web\{WebContracts,WebModule,WebUrlGuard,WebTransport,WebProviders}.cs`, `src\Nomad.Chat\Tools\WebTools.cs`, `tests\Nomad.Tests\WebTests.cs`
- **Modified:** `NomadConfig.cs`, `ToolContracts.cs`, `ToolPermissionPolicy.cs`, `ToolBrokerService.cs`, `TaskPlannerService.cs`, `NomadApplication.cs`, `config\nomad.json`
- **Contracts:** `search(query, limit)` → `WebSearchResult` (title, url, snippet, source + provider/total/truncated/warnings); `fetch(url)` → `WebFetchResult` (url, finalUrl, title, text, statusCode, contentType, fetchedAt + isMock/realFetch/truncated/bytes/warnings); `WebModule.GetStatus()` → `WebModuleStatus`
- **Error Codes:** 14 `WEB_*` (`WEB_DISABLED`, `WEB_INVALID_URL`, `WEB_SCHEME_NOT_ALLOWED`, `WEB_HOST_BLOCKED`, `WEB_ADDRESS_BLOCKED`, `WEB_DNS_RESOLUTION_FAILED`, `WEB_TIMEOUT`, `WEB_CANCELLED`, `WEB_RESPONSE_TOO_LARGE`, `WEB_TOO_MANY_REDIRECTS`, `WEB_INVALID_QUERY`, `WEB_PROVIDER_UNAVAILABLE`, `WEB_TRANSPORT_NOT_IMPLEMENTED`, `WEB_FETCH_FAILED`); мапінг у `NOMAD_TOOL_*` для CLI
- **Mock Marking:** `IsMock=true`, `RealSearch=false`/`RealFetch=false`, `[MOCK]`, `.invalid`, `source="mock"`, `mock_provider`; примусове перекриття; `web.status`: `RealSearchAvailable=false`, `RealTransportImplemented=false`, `TransportStatus="NOT_IMPLEMENTED"`
- **Security:** лише HTTP/HTTPS; блокування localhost/приватних/loopback/link-local/CGNAT/мультикаст/резервних (IPv4+IPv6, NAT64, 6to4, IPv4-mapped); альтернативні записи IP; перевірка всіх адрес після DNS і на кожному перенаправленні; `maxResponseBytes`, `maxRedirects`, `timeoutSeconds`, `maxTextChars`; вміст сторінок — недовірливі дані
- **Real transport/search:** **НЕ реалізовано** (свідомо; BL-82/BL-83); `provider="http"` → `WEB_TRANSPORT_NOT_IMPLEMENTED`/`WEB_PROVIDER_UNAVAILABLE`; `IWebTransport` — лише контракт
- **Built-in Tools:** `web.status`, `web.search`, `web.fetch` — категорія `Web`, рівень A, permission `None`, без підтвердження; разом у реєстрі 35 інструментів
- **Permissions:** `web.network*` → `DENY` (`PERMISSION_DENIED`) при `allowNetwork=false`; виконавців рівня C для вебу немає
- **Configuration:** `NomadConfig.Web` (9 параметрів), валідація, локальний оверлей, `"web": null` → типові значення; `config\nomad.json` доповнено секцією `web` (2994 Б, `4ebeb59f…`)
- **Logging:** кореневий журнал `[web]` і `system_events` (kind/source `web`) — `search_start/done/failed`, `fetch_start/done/failed/blocked`, `step_tool_completed_externally`; без тексту запиту, query-токенів і секретів
- **Database Migration:** не потрібна; схема v9 не змінювалася
- **WEB/CLI/API:** змін коду не потрібно — наявні `/tools` (CLI), `/api/tools*` (API), вкладка «Інструменти» (WEB) універсальні; перевірено наскрізним тестом API+CLI; візуальний браузерний прогін — BL-67
- **Portability:** абсолютних шляхів у новому коді/конфізі немає; робоча БД і `nomad.local.json` без змін; `workspace\` не створювався; повний portability-прогін 01F (25/25) не перезапускався — змін у шляхах/корені не було
- **Backup:** `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01G.1-PRE-20261225-1118\` — `NOMAD_ADVANCED-01G.1-PRE-20261225-1118.zip` (367 320 Б, SHA-256 `341cfc86…`; 18 файлів, 933 297 Б)
- **Modified Files:** див. §3 та `docs\MODIFIED_FILES.md`
- **Known Issues / Backlog:** BL-80 закрито; BL-79, BL-81 лишаються відкладеними; BL-67, BL-78 без змін; нові BL-82 (реальний пошук/транспорт не реалізовано — 01G.2+), BL-83 (DNS pinning/TOCTOU, живий DNS, політика портів — для 01G.2)
- **Recommended Next Stage:** ADVANCED-01G.2 — реальний HTTP-транспорт/пошуковий провайдер за окремим ТЗ, після приймання 01G.1 власником і відповідей на відкриті питання §8

---

## 10. Ручна перевірка (рекомендація власнику)

1. `D:\NOMAD AI CHAT\NOMAD\Start.bat` → WEB `http://127.0.0.1:8420/` → вкладка «Інструменти»: виконати `web.status` (має бути `isMock=true`, `realSearchAvailable=false`, `realTransportImplemented=false`, `transportStatus="NOT_IMPLEMENTED"`, `safety.allowedSchemes=["http","https"]`), `web.search` з `query=NOMAD`, `limit=3` (3 результати з `[MOCK]`, `source="mock"`), `web.fetch` з `url=https://example.com/a` (`[MOCK]`, 200, `isMock=true`).
2. Небезпечні URL: `web.fetch` з `url=http://127.0.0.1/` → `WEB_ADDRESS_BLOCKED`; `url=http://localhost/` → `WEB_HOST_BLOCKED`; `url=file:///C:/Windows/win.ini` → `WEB_SCHEME_NOT_ALLOWED`.
3. CLI: `/tools list` (35 інструментів, є `web.*`), `/tools info web.fetch`, `/tools run web.status`, `/tools run web.fetch url=https://example.com/`, `/tools run web.fetch url=http://127.0.0.1/` (помилка `NOMAD_TOOL_PATH_NOT_ALLOWED`, код інструмента `WEB_ADDRESS_BLOCKED`).
4. Конфіг: `config\nomad.local.json` → `"web": {"enabled": false}` → після перезапуску `web.status` має `state="DISABLED"`, а `web.search`/`web.fetch` → `WEB_DISABLED`; повернути назад.
5. Переконатися, що `data\logs\nomad-YYYYMMDD.log` містить `[web]` події `search_start/done`, `fetch_start/done/blocked` без тексту запиту й токенів.
6. За потреби — журнал `system_events` (kind `web`) або тести: `dotnet test tests\Nomad.Tests\Nomad.Tests.csproj -c Release --filter "FullyQualifiedName~WebTests"` (113 випадків) і повний прогін (365).

**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE. Реальний вебпошук і браузер **не** вважаються готовими. Рішення про приймання — за власником.
