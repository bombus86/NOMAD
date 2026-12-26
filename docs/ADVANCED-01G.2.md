# NOMAD BI 2.1 — ADVANCED-01G.2: REAL HTTP TRANSPORT (реальний HTTP-транспорт за `IWebTransport`, DNS pinning BL-83)

**Дата:** 2026-12-25 (UTC+02:00)
**ТЗ:** `D:\NOMAD AI CHAT\ADVANCED-01G.2_HTTP_TRANSPORT_UA.txt` (підзавдання 01G.2, 35 рядків)
**Корінь проєкту:** `D:\NOMAD AI CHAT\NOMAD` (визначено за `nomad.root`; шлях із пробілами)
**Версія:** `2.1.0` (EMBEDDING-01) · схема БД **v9** (без змін)
**Статус:** **IMPLEMENTED / READY FOR ACCEPTANCE** — рішення за власником; етап не оголошується прийнятим самостійно.
**Обсяг:** лише підзавдання **01G.2** — реальний HTTP-транспорт `BclHttpWebTransport` (лише GET, http/https:80/443, потоковий ліміт байтів, тайм-аут/скасування, без cookies/облікових даних/proxy) і захист **BL-83** (DNS pinning, перевірка фактичної адреси з'єднання, заборона автоматичних перенаправлень, штатна TLS-перевірка). Реальний пошуковий провайдер, браузер, JS-рушій, авторизація на сайтах, автоматичні дії та CAPTCHA **НЕ реалізовано** й не вважаються готовими (BL-82 лишається відкритим частково). Підзавдання 01G.3+ визначаються окремо.

---

## 1. Мета та результат

Реалізувати реальний безпечний HTTP-транспорт за наявним контрактом `IWebTransport` для `GuardedWebFetcher` засобами .NET BCL без нових важких залежностей; закрити BL-83 (DNS rebinding / TOCTOU): транспорт підключається **лише** до перевіреного `WebUrlGuard` набору IP без повторного DNS-резолву, перевіряє фактичну віддалену адресу з'єднання, зберігає оригінальний hostname для HTTP `Host`, TLS/SNI та перевірки сертифіката, не вимикає TLS-перевірку, не виконує автоматичних перенаправлень (кожен redirect обробляє `GuardedWebFetcher` із новою перевіркою URL/DNS/IP), дозволяє лише HTTP:80 і HTTPS:443; типово лишити `provider=mock` і не вмикати мережу автоматично; реальний fetch — лише за явного `provider=http` + `enabled=true` + `toolBroker.allowNetwork=true`; `web.status` правдиво показує доступність транспорту/пошуку та причини блокування; журнали не містять URL query, секретів і тексту сторінок; вміст сторінки — недовірливі дані, не команди.

**Результат:** створено `src\Nomad.Chat\Web\WebHttpTransport.cs` (`BclHttpWebTransport`); розширено контракти (`ResolvedAddresses`, `WebTransportStates`, 3 нові коди `WEB_*`, нові поля `WebModuleStatus`, нові попередження), `WebUrlGuard` (порти 80/443, `ValidateAndResolveAsync` → перевірений набір IP), `WebTransport.cs` (`GuardedWebFetcher` передає перевірені IP, `WebContentDecoder` — BOM/заголовок/meta/CodePages), `WebModule` (чесний статус, `allowNetwork`-захист у глибину), `WebTools` (описи/поля статусу), `ToolPermissionPolicy` (`web.fetch` при `provider=http` і `allowNetwork=false` → DENY навіть попри рівень A), `ToolContracts` (мапінг 3 нових кодів), `NomadConfig` (нормалізація `web.provider`/`userAgent`; `allowNetwork=true` дозволено лише за `web.provider=http`); додано `tests\Nomad.Tests\WebHttpTransportTests.cs` — **33 випадки** (21 `[Fact]` + 1 `[Theory]` із 12 `InlineData`); `WebTests.cs` оновлено під нову семантику статусу (113 випадків збережено, один тест переписано й перейменовано); повна регресія **398/398 PASS**; Release build 0/0; явний live smoke публічного HTTPS (`https://example.com/`, системний DNS + production-конструктори) — **SMOKE_OK**, 200, `realFetch=True`, `isMock=False`; `app\` перепубліковано.

**Принципове маркування:** типовий конфіг лишається `provider="mock"`, `enabled=true`, `toolBroker.allowNetwork=false` — мережа не вмикається автоматично. `web.status` для `provider=mock` повертає `isMock=true`, `realSearchAvailable=false`, `realTransportImplemented=false`, `transportStatus="NOT_SELECTED"`. Для `provider=http` статус чесно розрізняє `AVAILABLE` / `DISABLED` / `BLOCKED_BY_POLICY` / `NOT_CONFIGURED`; `realSearchAvailable` завжди `false` (реального пошуку немає), `web.search` при `provider=http` → `WEB_PROVIDER_UNAVAILABLE`. `IsMock=true` / `RealFetch=false` для реального транспорту неможливі: `GuardedWebFetcher` завжди `IsMock=false`, `RealFetch=true` лише для реальної відповіді.

---

## 2. Аналіз наявного стану (01G.2 §1)

Прочитано `STATUS.md`, `BACKLOG.md`, `docs\ADVANCED-01G.1.md`, актуальні `WebContracts.cs`, `WebUrlGuard.cs`, `WebTransport.cs`, `WebModule.cs`, `WebProviders.cs`, `WebTools.cs`, `ToolPermissionPolicy.cs`, `NomadConfig.cs` і конфіг. Повний повторний аудит проєкту не проводився (ТЗ §1). Стан до сесії 01G.2 — каркас 01G.1: `IWebTransport` був лише контрактом, `provider=http` → `WEB_TRANSPORT_NOT_IMPLEMENTED`, порти не обмежувалися, pinning був відсутній (BL-83).

| Компонент | Стан до 01G.2 | Дія 01G.2 |
|---|---|---|
| `IWebTransport` / транспорт | Лише контракт; `GuardedWebFetcher` без транспорту → `WEB_TRANSPORT_NOT_IMPLEMENTED` | **Створено** `BclHttpWebTransport` (SocketsHttpHandler/HttpClient, BCL) |
| `WebTransportRequest` | URL, Method, Headers, MaxResponseBytes | **Додано** `ResolvedAddresses` (перевірений набір IP для pinning) |
| `WebUrlGuard` | Лише схема/хост/адреси; порти не обмежувалися; `ValidateAsync` повертав лише `Uri` | **Додано** порти HTTP:80/HTTPS:443; `ValidateAndResolveAsync` повертає `WebUrlValidationResult(Url, Addresses)`; `ValidateAsync` — сумісна обгортка |
| `GuardedWebFetcher` | Викликав транспорт без IP; без декодера кодувань | **Змінено**: передає `check.Addresses` у транспорт; `WebContentDecoder` (BOM/Content-Type/meta/CodePages/UTF-8 fallback); обробка винятків TLS/мережі |
| `WebModule` | `provider=http` → `GuardedWebFetcher` без транспорту; статус `NOT_IMPLEMENTED` | **Змінено**: для `provider=http` створює `BclHttpWebTransport` + `SystemWebDnsResolver`; `allowNetwork=false` → `WEB_NETWORK_NOT_ALLOWED` (захист у глибину); статус із `TransportStatus`/`TransportAvailable`/`NetworkAllowed` |
| `ToolPermissionPolicy` | `web.network*` → DENY при `allowNetwork=false` | **Додано**: `web.fetch` при `provider=http` і `allowNetwork=false` → DENY (ризик A не обходить мережевий дозвіл) |
| `NomadConfig` | `web.provider` не нормалізувався; `allowNetwork=true` заборонявся завжди | **Змінено**: нормалізація `web.provider`/`web.userAgent`; `allowNetwork=true` дозволено лише за `web.provider=http` (типово — заборонено) |
| `WebTools` | Статус без полів транспорту | **Розширено** `web.status` (`realTransportImplemented`, `transportStatus`, `transportAvailable`, `networkAllowed`), описи `web.fetch`/`web.status`/`web.search` |
| Тести | `WebTests` 113 випадків (01G.1) | **Додано** `WebHttpTransportTests` 33 випадки; `WebTests` оновлено під нову семантику (113 збережено) |

---

## 3. Що створено та змінено

### 3.1 Новий файл транспорту

| Файл | Рядків | Зміст |
|---|---|---|
| `src\Nomad.Chat\Web\WebHttpTransport.cs` | 252 | `BclHttpWebTransport : IWebTransport` (production-конструктор без параметрів; internal-конструктор із test-конектором — лише для тестів, production-guard не послаблюється). Лише `GET`; лише `http`/`https`; порти 80/443 (захист у глибину); URL без `user:pass@`; **без DNS-резолву**: без `ResolvedAddresses` → `WEB_ADDRESS_BLOCKED` без мережевого запиту; заблоковані адреси в наборі → `WEB_ADDRESS_BLOCKED`; `SocketsHttpHandler`: `AllowAutoRedirect=false`, `UseCookies=false`, `UseProxy=false`, `Proxy=null`, `Credentials=null`, `DefaultProxyCredentials=null`, `PreAuthenticate=false`, `AutomaticDecompression=GZip|Deflate|Brotli`, `MaxConnectionsPerServer=1`, `ConnectCallback` → TCP лише до pinned IP (`Socket.ConnectAsync` до кожної адреси по черзі) і перевірка `socket.RemoteEndPoint` на належність перевіреному набору; hostname URL лишається для `Host`, TLS/SNI і штатної перевірки сертифіката; заголовки — whitelist лише `User-Agent` (без `Authorization`/`Cookie`); не-2xx → `WebTransportResponse` без тіла (redirect/HTTP-помилки обробляє `GuardedWebFetcher`); для 2xx перевірка `Content-Type` до читання тіла (`text/html`, `text/plain`, `application/xhtml+xml`; інакше `WEB_CONTENT_TYPE_NOT_ALLOWED`); потокове читання `ResponseHeadersRead` із лімітом `MaxResponseBytes` на **фактичних** (у т.ч. декомпресованих) байтах: читається не більше `limit + 1` байт, `Truncated=true` замість повного завантаження; `Content-Length` не є джерелом довіри; `CancellationToken` і `HttpClient.Timeout=Infinite` (тайм-аут — через `CancellationToken` модуля); усі ресурси — `using`; TLS-помилка → `WEB_FETCH_FAILED` з поясненням про сертифікат; мережеві/потокові помилки → `WEB_FETCH_FAILED`; скасування → `OperationCanceledException` (модуль мапить на `WEB_CANCELLED`/`WEB_TIMEOUT`) |

### 3.2 Зміни в наявному коді

| Файл | Зміна |
|---|---|
| `src\Nomad.Chat\Web\WebContracts.cs` | `WebErrorCodes`: +`PortNotAllowed` (`WEB_PORT_NOT_ALLOWED`), +`ContentTypeNotAllowed` (`WEB_CONTENT_TYPE_NOT_ALLOWED`), +`NetworkNotAllowed` (`WEB_NETWORK_NOT_ALLOWED`) → 17 кодів; `WebTransportStates` (`AVAILABLE`, `DISABLED`, `BLOCKED_BY_POLICY`, `NOT_CONFIGURED`, `NOT_SELECTED`); `WebWarnings`: +`RealTransportNotSelected`, `TransportNotConfigured`, `NetworkNotAllowed`; `WebModuleStatus`: +`TransportAvailable`, `NetworkAllowed`, `RealTransportImplemented` (оновлено семантику), `TransportStatus` (типово `NOT_SELECTED`); `WebTransportRequest`: +`ResolvedAddresses` (перевірений набір IP, порожній → відмова без мережі) |
| `src\Nomad.Chat\Web\WebUrlGuard.cs` | `WebUrlValidationResult(Uri Url, IReadOnlyList<IPAddress> Addresses)`; `ParseAndCheckStatic`: порти лише 80/443 (включно з неявними; `http://host:443/`, `https://host:80/`, 8080/8443/22/21 тощо → `WEB_PORT_NOT_ALLOWED`); `ValidateAndResolveAsync` повертає нормалізований URL і перевірений набір IP (усі адреси публічні; IP-літерали — сам літерал); `ValidateAsync` — сумісна обгортка |
| `src\Nomad.Chat\Web\WebTransport.cs` | `WebContentDecoder.Decode`: BOM (UTF-8/UTF-16LE/BE/UTF-32LE/BE) → `charset` із `Content-Type` → `<meta charset>` у перших 2048 байтах → UTF-8; підтримка `windows-1252` та інших кодувань через `CodePagesEncodingProvider.Instance` (у складі framework, без нових залежностей); невідоме кодування → UTF-8. `GuardedWebFetcher.FetchAsync`: передає `ResolvedAddresses = check.Addresses` у `WebTransportRequest`; після відповіді — `WebContentDecoder` + `WebTextExtractor`; `WEB_TRANSPORT_NOT_IMPLEMENTED` лишається лише для випадку «транспорт не передано» (напр., кастомний `IWebPageFetcher` без транспорту) |
| `src\Nomad.Chat\Web\WebModule.cs` | Конструктор: для `provider=http` — `_resolver = resolver ?? new SystemWebDnsResolver()`, `_transport = transport ?? new BclHttpWebTransport()`, `_fetch = pageFetcher ?? new GuardedWebFetcher(_transport, _resolver, _clock)`, `_search = searchProvider` (null → `WEB_PROVIDER_UNAVAILABLE`). `GetStatus`: `transportStatus` = `NOT_CONFIGURED` / `DISABLED` (`enabled=false`) / `BLOCKED_BY_POLICY` (`allowNetwork=false`) / `AVAILABLE`; `transportAvailable = transportStatus == AVAILABLE`; `fetchProviderAvailable` для `http` — лише за `enabled && allowNetwork`; `realSearchAvailable` — лише для не-mock пошукового провайдера (у 01G.2 завжди `false`); попередження `real_search_not_implemented`, `network_not_allowed` тощо. `FetchAsync`: при `provider=http` і `!allowNetwork` → `WEB_NETWORK_NOT_ALLOWED` до будь-яких мережевих дій (захист у глибину, журнал `fetch_blocked`) |
| `src\Nomad.Chat\Tools\WebTools.cs` | `web.status`: нові поля JSON (`realTransportImplemented`, `transportStatus`, `transportAvailable`, `networkAllowed`) і повідомлення, що чесно розрізняють mock / disabled / blocked_by_policy / available; `web.fetch`/`web.search`: оновлені описи (лише 80/443, текстові HTML/plain text, реальний доступ — лише `provider=http` + `allowNetwork=true`) |
| `src\Nomad.Chat\Tools\ToolPermissionPolicy.cs` | При `!AllowNetwork` і `provider=http` інструмент із можливістю `web.fetch` → `DENY` (`separate_permission_required`), навіть попри рівень ризику A; mock-каркас і `web.status` лишаються локально дозволеними |
| `src\Nomad.Chat\Tools\ToolContracts.cs` | `ToolErrorCodes.ToNomadCode`: `WEB_PORT_NOT_ALLOWED` → `ToolPathNotAllowed`, `WEB_CONTENT_TYPE_NOT_ALLOWED` → `ToolExecutionFailed`, `WEB_NETWORK_NOT_ALLOWED` → `ToolPermissionDenied` |
| `src\Nomad.Core\Configuration\NomadConfig.cs` | `Normalize`: `config.Web.Provider` → trim+lower, `config.Web.UserAgent` → trim; `ValidateToolBroker`: `allowNetwork=true` дозволено **лише** за `web.provider=http` (інакше — помилка валідації); типовий конфіг (`provider=mock`, `allowNetwork=false`) без змін |

Нові залежності не додавалися; використано лише BCL (`System.Net.Http`, `System.Net.Sockets`, `System.Net.Security`, `System.Text`, `System.IO.Compression`) і наявні механізми NOMAD. Абсолютних шляхів у новому коді немає.

### 3.3 Міні-завдання (ТЗ §2)

| Поле | Зміст |
|---|---|
| Кандидати з журналу/backlog | **BL-79** (резерв місця 16 МБ vs 10 GiB) і **BL-81** (параметри кроків 4–6 шаблону «files») — прямо виключені ТЗ §2 як не малі виправлення, не бралися. **BL-83** — реалізовано в основному завданні (§4). **BL-82** — інформаційний (реальний пошук/браузер — 01G.3+). **BL-70** і **BL-73** вже закриті в STABILIZATION-01.1 (тести `Stabilization011Tests.ExplicitEmptyConversation_AutoTitleAfterFirstMessage_ManualTitlesNeverOverwritten`, `WebUi_EmptyInput_ShowsLocalizedFeedbackBeforeAnyNetworkOrMessageWork`; у BACKLOG мають статус «Закрито перевіркою»). **BL-25** (шумність очікуваних відмов у журналі), **BL-67** (візуальний браузерний прогін), **BL-78** (тестові копії) — не є підтвердженими малими дефектами коду. |
| Рішення | **Підтверджених некритичних малих дефектів попередніх завдань, придатних для міні-завдання, не знайдено** — згідно з ТЗ §2 це зафіксовано прямо, дефекти не вигадувалися; змін коду за §2 немає. BL-79/BL-81 лишаються відкладеними (без змін). |

### 3.4 Нові та оновлені тести

| Файл | Обсяг | Покриття |
|---|---|---|
| `tests\Nomad.Tests\WebHttpTransportTests.cs` | 1196 рядків; **33 випадки** (21 `[Fact]` + 1 `[Theory]` із 12 `InlineData`) | **Транспорт/ліміти:** відмови без pinned IP / із заблокованими IP (loopback, private, IPv6 loopback) без мережі; порти (80/443 дозволено, 443 на http, 80 на https, 8080, 8443, 22, 21 — заборонено); лише GET, лише http/https, без `user:pass@`, без відносних URL; потоковий ліміт на фактичних байтах (ігнорує занижений/завищений `Content-Length`, `Truncated`); gzip-бомба — ліміт на **декомпресованих** байтах; відсутність автоматичних redirects (3xx повертається без тіла) і HTTP-помилки (404/500) без тіла; непідтримувані `Content-Type` (image/png, application/json, octet-stream, відсутній) відхиляються до читання тіла, `text/html`/`text/plain` приймаються; whitelist заголовків — передається лише `User-Agent`, `Authorization`/`Cookie`/`X-Api-Key` не передаються, `Host` і шлях збережені; штатна TLS-перевірка — самопідписаний сертифікат відхилено; скасування під час очікування заголовків/тіла і придатність транспорту після скасування; підключення лише до pinned IP у заданому порядку; `WebContentDecoder` (BOM, charset заголовка, meta charset, CodePages, UTF-8 fallback). **Pinning/redirect/дозволи:** `GuardedWebFetcher` передає резолвнуті IP і **повторно резолвить DNS на кожному redirect-кроці**; змішаний публічний/приватний DNS, DNS-rebinding (другий резолв дає приватну адресу → блок), redirect на приватну адресу, redirect на нестандартний порт, зміна схеми — блокуються; `WebUrlGuard` лише HTTP:80/HTTPS:443 (12 випадків); `Config_AllowNetwork_IsValidOnlyWithExplicitWebProviderHttp`; `Policy_RealWebFetch_IsDeniedWithoutAllowNetwork_EvenThoughRiskLevelIsA`; брокер: `provider=http` + `allowNetwork=false` → `web.fetch` DENY, `web.status` → `BLOCKED_BY_POLICY`/`transportAvailable=false`/`networkAllowed=false`/`fetchProviderAvailable=false`, `web.search` → `WEB_PROVIDER_UNAVAILABLE` без даних; `provider=http` + `allowNetwork=true` → статус `AVAILABLE`, небезпечний fetch усе ще блокується без мережі. **Інтеграція:** `WebModule` + реальний транспорт із локальним loopback-сервером (через internal test-конектор) — pinned IP, збережений `Host`, журнал без query/тексту сторінки; redirect-ланцюжок через `GuardedWebFetcher` із блокуванням приватних/нестандартних хопів; HTTP-помилки, `Content-Type`, oversize, тайм-аут, скасування → стабільні коди; недовірливий вміст сторінки (`UntrustedPageContent_IsReturnedAsData_NotExecuted_CreatesNoToolsOrApprovals_AndIsNotLogged`) — інструкції зі сторінки не створюють інструментів/заявок/підтверджень і не виконуються |
| `tests\Nomad.Tests\WebTests.cs` | 1706 рядків; 113 випадків (без зміни кількості) | Оновлено 6 тестів під нову семантику: `ErrorCodes_AreUniqueComplete_AndMappedToStableNomadCodes` (17 кодів `WEB_*` і мапінг 3 нових); `WebModule_Status_Mock_...` (mock → `NOT_SELECTED`/`realTransportImplemented=false`/`transportAvailable=false`/`networkAllowed=false`, попередження `real_transport_not_selected` замість `real_transport_not_implemented`); `WebModule_Status_AndBehavior_Disabled_None_AndHttpTransport` (перейменовано з `..._AndHttpWithoutTransport` і розширено: `provider=http` + `allowNetwork=false` → `BLOCKED_BY_POLICY`, `WEB_NETWORK_NOT_ALLOWED`; `provider=http` + `allowNetwork=true` (fake-транспорт) → `AVAILABLE`, `RealFetch=true`, `ResolvedAddresses` передані; `enabled=false` + `allowNetwork=true` → `DISABLED`); `WebFetch_DisabledUnavailableNullResultAndUnsafeUrl_ThrowStableCodes` (`WEB_NETWORK_NOT_ALLOWED` замість `WEB_TRANSPORT_NOT_IMPLEMENTED`; порти 8080/8443/443 → `WEB_PORT_NOT_ALLOWED`); `Broker_WebTools_ReturnExplicitMockLabelledData_AndRejectUnsafeInput` і `ApiAndCli_WebTools_EndToEnd_MockLabels_AndMappedErrors` (`NOT_SELECTED`, `transportAvailable=false`, `networkAllowed=false`); решта тестів без змін очікувань |

Усі дані синтетичні; автоматичні тести детерміновані, без зовнішнього інтернету: мережа — лише локальний loopback-сервер (`LocalHttpServer` на `127.0.0.1:0`) або fake-транспорт/резолвер; production-guard (`WebUrlGuard`, production-конструктор `BclHttpWebTransport`) не послаблювався — loopback доступний лише через `internal` test-конектор у тестовому контексті. Наявні тести не вимикалися.

### 3.5 Документація та постачання

| Файл / шлях | Зміна |
|---|---|
| `docs\ADVANCED-01G.2.md` | **NEW** — цей звіт |
| `STATUS.md` | блок ADVANCED-01G.2 (актуальний статус), оновлено шапку |
| `BACKLOG.md` | розділ ADVANCED-01G.2: BL-83 закрито; BL-82 відкрито частково (транспорт реалізовано; пошук/браузер відсутні); BL-79/BL-81/BL-67/BL-78 без змін |
| `docs\MODIFIED_FILES.md` | розділ ADVANCED-01G.2 |
| `docs\TEST_RESULTS.md` | розділ ADVANCED-01G.2 |
| `docs\NOMAD_DEV_LOG.md` | запис 2026-12-25 ADVANCED-01G.2 |
| `app\` | перепубліковано попередньою сесією 01G.2 (`dotnet publish src\Nomad.Cli -c Release -r win-x64 --self-contained true -o app`, 12:15) — 356 файлів, 122 919 260 Б; `app\Nomad.Chat.dll` SHA-256 `f7ab1add062a9ac5979edef78327eea92d5259bdfe3cf4d1622428ebb639f31b` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` (перевірено після повторної збірки 13:02) |
| `.tmp-01g2\` | службові логи/докази (не входить до поставки); `.tmp-01g2\dotnet\` — тимчасово завантажений SDK 10.0.405 для повторної перевірки (див. §7) |

---

## 4. Контракти та політика безпеки (зведення)

| Аспект | Реалізація 01G.2 |
|---|---|
| Транспорт | `BclHttpWebTransport : IWebTransport`; лише `GET`; лише `http`/`https`; порти 80/443; BCL `SocketsHttpHandler`/`HttpClient`; без нових залежностей |
| Pinning (BL-83) | `WebUrlGuard.ValidateAndResolveAsync` → `WebUrlValidationResult.Addresses` → `WebTransportRequest.ResolvedAddresses` → `ConnectCallback` відкриває TCP лише до цих IP (`Socket.ConnectAsync`), без DNS у транспорті; після з'єднання перевіряється `RemoteEndPoint` ∈ перевірений набір; порожній набір → `WEB_ADDRESS_BLOCKED` без мережевого запиту; заблоковані адреси в наборі → `WEB_ADDRESS_BLOCKED` (захист у глибину) |
| Host / TLS | Оригінальний hostname URL лишається в `HttpRequestMessage` → `SocketsHttpHandler` формує `Host`, TLS SNI та перевіряє сертифікат за цим ім'ям; `ServerCertificateCustomValidationCallback` не перевизначався; самопідписаний сертифікат → `WEB_FETCH_FAILED` (перевірено тестом) |
| Перенаправлення | `AllowAutoRedirect=false`; 3xx повертається `GuardedWebFetcher` без тіла; кожен хоп — новий `ValidateAndResolveAsync` (URL/порт/хост/DNS/IP) + новий pinned-набір; ліміт `maxRedirects` → `WEB_TOO_MANY_REDIRECTS`; redirect на приватну адресу/нестандартний порт/іншу схему блокується до другого запиту |
| Порти | Лише HTTP:80 і HTTPS:443 (включно з неявними); `http://host:443/`, `https://host:80/`, 8080, 8443, 22, 21 тощо → `WEB_PORT_NOT_ALLOWED` (і в `WebUrlGuard`, і в транспорті — захист у глибину) |
| Заголовки / облікові дані | Whitelist: лише `User-Agent` (без CR/LF); `Authorization`, `Cookie`, `X-Api-Key` та інші не передаються; `UseCookies=false`, `Credentials=null`, `DefaultProxyCredentials=null`, `PreAuthenticate=false` |
| Proxy | `UseProxy=false`, `Proxy=null` — системний proxy не використовується (не може обійти перевірку адрес) |
| Тіло / ліміти | `ResponseHeadersRead`; потокове читання `limit + 1` байт; `Content-Length` не є джерелом довіри; ліміт діє на фактичні **декомпресовані** байти (`GZip`/`Deflate`/`Brotli`); перевищення → `Truncated=true` → `GuardedWebFetcher` → `WEB_RESPONSE_TOO_LARGE`; тіло не завантажується в пам'ять понад ліміт |
| Типи вмісту | `text/html`, `text/plain`, `application/xhtml+xml` (регістронезалежно, без параметрів); відсутній або інший `Content-Type` → `WEB_CONTENT_TYPE_NOT_ALLOWED` до читання тіла; для не-2xx тіло не читається |
| Кодування | BOM → `charset` із `Content-Type` → `<meta charset>` (перші 2048 байт) → UTF-8; `windows-1252`/CodePages через `CodePagesEncodingProvider.Instance`; невідоме → UTF-8; некоректні байти не кидають винятку |
| HTTP-помилки | не-2xx (крім 3xx-redirect) → `WEB_FETCH_FAILED` («Сервер повернув HTTP N»); відсутній `Location` у 3xx → `WEB_FETCH_FAILED`; TLS-помилка → `WEB_FETCH_FAILED`; скасування → `WEB_CANCELLED`; тайм-аут → `WEB_TIMEOUT` |
| Тайм-аут / скасування | `HttpClient.Timeout=InfiniteTimeSpan`; тайм-аут і скасування — через `CancellationToken` (`WebModule` лімітує `timeoutSeconds` на весь fetch, включно з DNS); ресурси звільняються `using` після успіху, помилки й скасування; транспорт лишається придатним після скасування |
| Конфігурація | Типово `web.provider="mock"`, `web.enabled=true`, `toolBroker.allowNetwork=false` — без змін; `allowNetwork=true` валідний лише за `web.provider="http"`; `provider` нормалізується (trim+lower) |
| Дозволи | Реальний fetch — лише `provider=http` + `enabled=true` + `allowNetwork=true`; при `allowNetwork=false` `web.fetch` → DENY у політиці Tool Broker (навіть попри рівень A) і `WEB_NETWORK_NOT_ALLOWED` у `WebModule` (захист у глибину); `web.status` — локальна діагностика без мережі, при `enabled=false` успішно повертає `DISABLED`; `web.search` при `provider=http` → `WEB_PROVIDER_UNAVAILABLE` |
| Статус (`web.status`) | `state`, `enabled`, `providerId`, `providerName`, `isMock`, `realSearchAvailable` (завжди `false` у 01G.2), `realTransportImplemented`, `transportStatus` (`AVAILABLE`/`DISABLED`/`BLOCKED_BY_POLICY`/`NOT_CONFIGURED`/`NOT_SELECTED`), `transportAvailable`, `networkAllowed`, `searchProviderAvailable`, `fetchProviderAvailable`, `maxResults`, `maxQueryChars`, `maxTextChars`, `safety`, `warnings` |
| Недовірливий вміст | Вміст сторінки — дані, не команди; `WebTextExtractor` вирізає `<script>/<style>/<noscript>/<template>`/коментарі; тест `UntrustedPageContent_...` підтверджує: інструкції зі сторінки не створюють інструментів, заявок, підтверджень і не виконуються; сторінка не потрапляє в журнал |
| Журналювання | `[web]` у кореневому журналі та `system_events` (kind/source `web`): `fetch_start` (host, path без query), `fetch_done`, `fetch_failed`, `fetch_blocked` (errorCode, host, durationMs); URL query, `Authorization`/секрети й текст сторінки не пишуться (перевірено тестом `WebModule_RealTransport_FetchesFromLocalServer_WithPinnedIp_HostPreserved_AndLogsWithoutQueryOrText`) |

---

## 5. PRE-копія (ТЗ §Загальні обмеження)

| Поле | Значення |
|---|---|
| Шлях | `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01G.2-PRE-20261225-1203\` |
| Дата | 2026-12-25 12:03:21 +02:00 |
| Архів | `NOMAD_ADVANCED-01G.2-PRE-20261225-1203.zip` — 342 737 Б |
| SHA-256 архіву | `da8ad46a04039d9f48b5ccad3acf559f456752b90a0b8cbfe952f3dd1bff911d` |
| Файлів / розпаковано | 20 файлів / 749 683 Б (8 цільових файлів коду + 2 тестові + 5 документів + `config\nomad.json` + копії робочої БД `nomad.db`/`-wal`/`-shm` і `config\nomad.local.json`) |
| Робоча БД | `nomad.db` 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f` (v9) — копія в PRE, **не змінювалася** |
| Конфіг | `config\nomad.local.json` SHA-256 `fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f` — копія в PRE, **не змінювався**; `config\nomad.json` SHA-256 `4ebeb59faeb0363802b1bee0aed3c24e55c9a6884d289cd03b33bcf21cddccc5` (2994 Б) — копія в PRE, **не змінювався** |
| Доказ | `.tmp-01g2\pre-backup.json`, `.tmp-01g2\backup_pre.py` |

Одна цільова PRE-копія (зроблена до змін 01G.2); повторно не створювалася; попередні копії (01F, 01G.1, RESOURCE-01, PORTABILITY-01, STABILIZATION-01.1, FIX) не видалялися.

---

## 6. Перевірки (ТЗ §7)

### 6.1 Збірка

| Прогін | Команда | Результат |
|---|---|---|
| Первинна (сесія 01G.2, 12:15:18) | `dotnet build Nomad.slnx -c Release --nologo` (SDK 10.0.405) | **0 попереджень, 0 помилок**; `Nomad.Chat.dll` SHA-256 `f7ab1add…` |
| Повторна (продовження, 13:02:48) | те саме, SDK 10.0.405 у `.tmp-01g2\dotnet` | **0 попереджень, 0 помилок**, 1 хв 29 с; `Nomad.Chat.dll` SHA-256 `f7ab1add…` (ідентичний — детермінована збірка) |

### 6.2 Цільові прогони (ліміт 300 с на прогін)

| Прогін | Фільтр / обсяг | Результат | Лог |
|---|---|---|---|
| Новий набір, перший прогін (12:15:59) | `WebHttpTransportTests` — 33 | 31/33, **2 падіння** (див. §7) | `.tmp-01g2\test_transport.log` |
| Цільовий веб-прогін (12:17:15) | `WebTests` + нові суміжні — 164 | **164/164 PASS**, 41 с | `.tmp-01g2\test_web_targeted.log` |
| Цільовий 1 — транспорт/ліміти (12:18:03) | `BclTransport_` + `WebContentDecoder` — 10 | **10/10 PASS**, 1 с | `.tmp-01g2\t1_transport_limits.log` |
| Цільовий 2 — pinning/redirect/дозволи (12:18:06) | `GuardedWebFetcher_` + `WebUrlGuard_AllowsOnlyHttp80AndHttps443` + `Config_AllowNetwork` + `Policy_RealWebFetch` + `Broker_ProviderHttp_` — 25 | **25/25 PASS**, 7 с | `.tmp-01g2\t2_pinning_redirect_permissions.log` |
| Цільовий 3 — інтеграція `web.fetch`/статусу (12:18:19) | `WebModule_RealTransport_` + `UntrustedPageContent` + `WebModule_Status` + `WebTools_DisabledByConfig` — 10 | **10/10 PASS**, 4 с | `.tmp-01g2\t3_fetch_status_integration.log` |
| Повна регресія (12:21:51) | усі тести — 398 (365 наявних + 33 нових) | **398/398 PASS**, 0 failed, 0 skipped, **3 хв 26 с** (206 с < 300 с) | `.tmp-01g2\test_full.log` |
| Повторна перевірка (продовження, 13:04–13:10) | цільові 1–3 (аналогічні фільтри; 2 — 19 випадків) | **10/10, 19/19, 7/7 PASS** | `.tmp-01g2\verify_t1_transport_limits.log`, `verify_t2_pinning_redirect_permissions.log`, `verify_t3_fetch_status_integration.log` |
| Повторна повна регресія (13:04–13:10) | усі — 398 | **398/398 PASS**, 0 failed, 0 skipped, 5 хв 59 с | `.tmp-01g2\verify_full_regression.log` |
| Повторний прогін повної регресії (один повтор, 13:10–13:16) | усі — 398 | **398/398 PASS**, 0 failed, 0 skipped, 5 хв 47 с | `.tmp-01g2\verify_full_regression_retry.log` |

Базова лінія до 01G.2 — 365/365 (ADVANCED-01G.1). Функціональний результат обох повних прогонів — 398/398 без падінь. **Обмеження:** у поточному середовищі продовження (13:04–13:16) повний прогін тривав 347–359 с — більше за ліміт 300 с (у первинному прогоні 01G.2 — 206 с < 300 с); за ТЗ §7 зроблено один повтор (той самий результат), зафіксовано як уповільнення середовища (повторне завантаження SDK 10.0.405 у `.tmp-01g2\dotnet`, фонова робота диска/антивірусу), а не дефект продукту; далі перейдено до наступних кроків. Причина: у поточному середовищі теки `D:\NOMAD AI CHAT\NOMAD-DEV-RUNTIME\dotnet` (яку використовувала сесія 01G.2) не виявлено, тому для незалежної повторної перевірки SDK 10.0.405 тимчасово завантажено в `.tmp-01g2\dotnet` (поза продуктом; не є постачанням).

### 6.3 Live smoke (окремо від автоматичної регресії, ТЗ §7)

| Прогін | Умови | Результат | Лог |
|---|---|---|---|
| Live smoke 1 (12:17:53) | `https://example.com/`, production-конструктори: `SystemWebDnsResolver` (системний DNS) + `BclHttpWebTransport`; `provider=http`, `enabled=true`, `allowNetwork=true`, тайм-аут 20 с; одноразовий консольний проєкт `.tmp-01g2\live-smoke` (поза тестовим набором) | `status=AVAILABLE available=True networkAllowed=True realTransportImplemented=True realSearchAvailable=False`; `SMOKE_OK httpStatus=200 realFetch=True isMock=False titleChars=14 textChars=171 bytes=577 truncated=False ms=439` | `.tmp-01g2\live_smoke.log` |
| Live smoke 2 (13:16:57, повторна перевірка після збірки 13:02) | те саме | `status=AVAILABLE …`; `SMOKE_OK httpStatus=200 realFetch=True isMock=False titleChars=14 textChars=171 bytes=577 truncated=False ms=867` | `.tmp-01g2\verify_live_smoke.log` |

Живий smoke підтверджує: системний DNS (`SystemWebDnsResolver`) і реальний транспорт працюють із публічним HTTPS, сертифікат перевірено штатно, `IsMock=false`, `RealFetch=true`, тіло обмежено лімітом, статус `AVAILABLE`. Це єдиний живий мережевий прогін; автоматичні тести мережі не потребують.

Покриття критеріїв приймання (ТЗ §8):

| Критерій | Підтвердження |
|---|---|
| Release build без помилок | 0 попереджень / 0 помилок (12:15 і 13:02; ідентичний `Nomad.Chat.dll` `f7ab1add…`) |
| Цільові тести пройдено | 33/33 нових випадків (10/10, 25/25, 10/10; повторно 10/10, 19/19, 7/7); `WebTests` 164/164 у цільовому прогоні; повна регресія 398/398 двічі |
| Реальний fetch працює лише за дозволом | `provider=http` + `enabled=true` + `allowNetwork=true`; інакше DENY у політиці / `WEB_NETWORK_NOT_ALLOWED`; типовий конфіг — mock, `allowNetwork=false`; `allowNetwork=true` валідний лише з `provider=http` |
| Pinning і redirect захищені | `ResolvedAddresses` обов'язковий (порожній → відмова без мережі); TCP лише до pinned IP + перевірка `RemoteEndPoint`; без DNS у транспорті; `AllowAutoRedirect=false`; кожен redirect — новий `ValidateAndResolveAsync`; тести rebinding/змішаного DNS/приватного redirect/нестандартного порту/зміни схеми |
| Статус не видає mock за реальність | `isMock`, `realSearchAvailable=false`, `realTransportImplemented`, `transportStatus` (`AVAILABLE`/`DISABLED`/`BLOCKED_BY_POLICY`/`NOT_CONFIGURED`/`NOT_SELECTED`), `transportAvailable`, `networkAllowed`, `fetchProviderAvailable`; mock → `NOT_SELECTED` + `real_transport_not_selected` |
| Старі тести не вимкнено | 365 наявних випадків усі виконані; у `WebTests` оновлено 6 тестів, чиї очікування залежали від старої семантики «транспорту немає» (17 кодів, `NOT_SELECTED`, `BLOCKED_BY_POLICY`/`AVAILABLE`/`DISABLED`, порти; 1 тест перейменовано/розширено), 113 випадків збережено; решта тестів без змін |
| Живий smoke | Виконано двічі (12:17:53, 13:16:57) — `SMOKE_OK`, 200, `realFetch=True`, `isMock=False` |
| Робоча БД/локальний конфіг не змінювалися | `data\nomad.db` `9672fadf…` (v9), `config\nomad.local.json` `fbfeb2b7…`, `config\nomad.json` `4ebeb59f…` — без змін; схема v9 без міграції |
| Реальний пошук/браузер не оголошені готовими | `realSearchAvailable=false`; `web.search` при `provider=http` → `WEB_PROVIDER_UNAVAILABLE`; BL-82 відкрито частково |

### 6.4 Робочий корінь і постачання

| Об'єкт | Стан |
|---|---|
| `data\nomad.db` | 729 088 Б, SHA-256 `9672fadfb5d672e48c5a3b1723e124e376e5656dbc7f12cd02ea3a58bef1b02f` (v9) — **без змін** |
| `config\nomad.local.json` | 362 Б, SHA-256 `fbfeb2b78298fc34ceef43d772a1ceb26d3564648b3cf35e1c52a9c50065cd5f` — **без змін** |
| `config\nomad.json` | 2994 Б, SHA-256 `4ebeb59faeb0363802b1bee0aed3c24e55c9a6884d289cd03b33bcf21cddccc5` — **без змін** (типово `provider=mock`, `allowNetwork=false`) |
| `workspace\` | відсутній (не створювався) |
| `app\` | 356 файлів, 122 919 260 Б; `app\Nomad.Chat.dll` SHA-256 `f7ab1add062a9ac5979edef78327eea92d5259bdfe3cf4d1622428ebb639f31b` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` (збіг підтверджено після повторної збірки) |
| Схема БД | v9 — не змінювалася, міграція не потрібна |
| Попередні копії в `BACKUPS\` | не видалялися; PRE-копія 01G.2 — одна |

---

## 7. Дефекти, падіння та спостереження ходу роботи

| № | Прояв | Причина | Виправлення / статус |
|---|---|---|---|
| 1 | Перший прогін `WebHttpTransportTests` (12:15:59): 31/33; `BclTransport_RefusesWithoutPinnedAddresses_BlockedIps_AndInvalidRequests_WithoutNetwork` — очікувався `WEB_ADDRESS_BLOCKED`, отримано `WEB_FETCH_FAILED` (21 с) | Дефект тестового helper `Get(...)`: порожній масив pinned IP трактувався як «не задано» й підмінявся `PublicIp` (203.0.113.10), тому транспорт не отримував порожній набір і намагався підключитися до TEST-NET | Виправлено в тестовому helper (`pinned ?? new[] { PublicIp }`) у `WebHttpTransportTests.cs` (12:16:22); продукт не змінювався |
| 2 | Той самий прогін: `Broker_ProviderHttp_WithoutAllowNetwork_DeniesFetch_AndStatusReportsBlockedByPolicy` — `Assert.False` Failure (Expected False, Actual True) | Дефект очікування/налаштування нового тесту (перевірка статусу/пошуку при `provider=http`, `allowNetwork=false`) | Виправлено в `WebHttpTransportTests.cs` (12:16:22); продукт після збірки 12:15:18 не змінювався; після виправлення — 33/33 |
| 3 | Повторна повна регресія в сесії продовження: 398/398 PASS, але 359 с і після одного повтору 347 с (> 300 с) | Уповільнення середовища (SDK 10.0.405 завантажено/розпаковано в `.tmp-01g2\dotnet`; первинний прогін 01G.2 — 206 с) | Не дефект продукту; за ТЗ §7 зафіксовано, зроблено один повтор, перейдено далі (§6.2) |
| 4 | У поточному середовищі відсутня тека `D:\NOMAD AI CHAT\NOMAD-DEV-RUNTIME\dotnet` (SDK 10.0.405), якою користувалася сесія 01G.2; у `C:\Program Files\dotnet` — лише runtime 6.0 | Зміна стану середовища між сесіями | Для незалежної повторної перевірки тимчасово завантажено SDK 10.0.405 у `.tmp-01g2\dotnet` (поза продуктом); системні налаштування не змінювалися |

Цикл фінальної перевірки/виправлення — 1 (у межах ТЗ §7: один повтор, далі фіксація й перехід далі).

---

## 8. Відомі проблеми, відкриті питання та BACKLOG

| ID | Пріоритет | Опис | Пропозиція / коли |
|---|---|---|---|
| BL-83 | — | **Закрито в ADVANCED-01G.2:** DNS pinning (підключення лише до перевіреного набору IP, перевірка фактичної адреси з'єднання, без DNS у транспорті), заборона автоматичних перенаправлень із повторною перевіркою, штатна TLS-перевірка, політика портів 80/443, семантика `web.status` при `enabled=false` (`DISABLED`) і назви для `provider=http` (`AVAILABLE`/`DISABLED`/`BLOCKED_BY_POLICY`/`NOT_CONFIGURED`/`NOT_SELECTED`); `SystemWebDnsResolver` перевірено живим smoke | — |
| BL-82 | Інформаційно (відкрито частково) | **Реалізовано:** реальний HTTP-транспорт за `IWebTransport` (лише GET, http/https:80/443, текстові HTML/plain text). **Не реалізовано:** реальний вебпошук (пошуковий провайдер), браузер/JS-рушій, авторизація на сайтах, автоматичні дії, CAPTCHA; `web.search` при `provider=http` → `WEB_PROVIDER_UNAVAILABLE` | 01G.3 — реальний пошуковий провайдер; далі окремі підзавдання; не вважати 01G.2 готовим пошуком/браузером |
| BL-79 | Низький (відкладено, без змін) | `FsOps.DiskReserveBytes` 16 МБ vs `resources.diskReserveGb` (10 GiB) | Окремим рішенням узгодити операційний резерв із `ResourcePolicy` |
| BL-81 | Низький (відкладено, без змін) | Шаблон «files»: кроки 4–6 без попередньо заповнених параметрів | Виводити параметри з цілі/діалогу |
| BL-67 | Низький (без змін) | Візуальний браузерний прогін вкладки «Інструменти» (у т.ч. `web.*`) не виконувався; перевірено API/CLI-тестами | Пройти вкладку в реальному браузері |
| BL-78 | Низький (без змін) | Тестові копії для приймання (`C:\RESOURCE-01\…`, `C:\PORTABILITY-01\…`, `D:\ADVANCED-01F-PORT\…`) — видалити після приймання власником; 01G.2 нових копій не створював | Видалення за рішенням власника |

**Залишкові обмеження 01G.2 (свідомі, не дефекти):**

1. Лише `GET`; лише `http`/`https`; лише порти 80/443; лише `text/html`, `text/plain`, `application/xhtml+xml`.
2. Без cookies, облікових даних, `Authorization`, системного proxy; без авторизації на сайтах, без JS/браузера, без CAPTCHA, без автоматичних дій.
3. Тіло понад `maxResponseBytes` обрізається (`Truncated=true`) і відхиляється як `WEB_RESPONSE_TOO_LARGE`; повного завантаження необмеженого тіла немає.
4. Визначення кодування — евристичне (BOM → `Content-Type` → `<meta charset>` → UTF-8; CodePages через framework); екзотичні кодування без оголошення можуть декодуватися як UTF-8.
5. `SystemWebDnsResolver` перевірено живим smoke на `example.com`; інші хости/мережі — за наявності доступу.
6. Живий smoke — єдиний реальний мережевий прогін; автоматична регресія мережі не потребує.
7. `WebProviders.cs` у 01G.2 не змінювався (mock-провайдери й `SystemWebDnsResolver` — з 01G.1).

Поза обсягом 01G.2 (не реалізовувалося): пошуковий провайдер, браузер, JS-рушій, авторизація, автоматичні дії, CAPTCHA, важкі залежності, GPU.

**Рекомендація щодо 01G.3:** реалізувати реальний пошуковий провайдер (окреме ТЗ): без вбудованих ключів/секретів, із тим самим `WebUrlGuard`/`GuardedWebFetcher`/`BclHttpWebTransport` для завантаження сторінок результатів, явним opt-in (`provider`), лімітами й журналюванням без секретів; `web.search` при `provider=http` має або отримати провайдера, або й далі чесно повертати `WEB_PROVIDER_UNAVAILABLE`. Браузер/JS — окремі підзавдання.

---

## 9. Підсумковий звіт (ТЗ §9)

- **Stage:** ADVANCED-01G.2 (підзавдання ADVANCED-01G)
- **Name:** Real HTTP Transport — реальний HTTP-транспорт за `IWebTransport` + DNS pinning (BL-83)
- **Status:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником)
- **Build:** Release, `Nomad.slnx` — 0 попереджень, 0 помилок (12:15 і 13:02; `Nomad.Chat.dll` `f7ab1add…`); portable `app\` перепубліковано (356 файлів, 122 919 260 Б; `app\Nomad.Chat.dll` = Release-збірка)
- **Tests:** xUnit **398/398 PASS** (0 failed, 0 skipped; 3 хв 26 с у сесії 01G.2; повторно 398/398 — 5 хв 59 с і 5 хв 47 с, див. §6.2); нові `WebHttpTransportTests` — **33/33 PASS**; `WebTests` — 113 випадків (цільовий прогін 164/164)
- **New Tests:** 33 випадки (21 `[Fact]` + 1 `[Theory]` із 12 `InlineData`) у `tests\Nomad.Tests\WebHttpTransportTests.cs`
- **Regression Tests:** 365 наявних — усі виконані; у `WebTests` оновлено 6 тестів під нову семантику статусу/кодів/портів (1 перейменовано/розширено), 113 випадків збережено; старі тести не вимкнено
- **Mini-task (ТЗ §2):** підтверджених некритичних малих дефектів попередніх завдань не знайдено; BL-79/BL-81 виключені ТЗ і не бралися; BL-83 реалізовано в основному завданні; BL-70/BL-73 вже закриті раніше (§3.3)
- **Created:** `src\Nomad.Chat\Web\WebHttpTransport.cs`, `tests\Nomad.Tests\WebHttpTransportTests.cs`, `docs\ADVANCED-01G.2.md`
- **Modified:** `WebContracts.cs`, `WebUrlGuard.cs`, `WebTransport.cs`, `WebModule.cs`, `WebTools.cs`, `ToolPermissionPolicy.cs`, `ToolContracts.cs`, `NomadConfig.cs`, `tests\Nomad.Tests\WebTests.cs`, `STATUS.md`, `BACKLOG.md`, `docs\NOMAD_DEV_LOG.md`, `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md`
- **Contracts:** `IWebTransport.SendAsync(WebTransportRequest{Url, Method, Headers, ResolvedAddresses, MaxResponseBytes}, ct)` → `WebTransportResponse{StatusCode, Location, ContentType, Body, Truncated}`; `WebUrlValidationResult(Url, Addresses)`; `WebModuleStatus{…, RealTransportImplemented, TransportStatus, TransportAvailable, NetworkAllowed, …}`
- **Error Codes:** 17 `WEB_*` (+`WEB_PORT_NOT_ALLOWED`, `WEB_CONTENT_TYPE_NOT_ALLOWED`, `WEB_NETWORK_NOT_ALLOWED`); мапінг у `NOMAD_TOOL_*` (PathNotAllowed / ExecutionFailed / PermissionDenied)
- **Security (BL-83):** DNS pinning (лише перевірений набір IP, без DNS у транспорті, перевірка `RemoteEndPoint`); порожній набір → відмова без мережевого запиту; лише HTTP:80/HTTPS:443; `AllowAutoRedirect=false`; штатна TLS-перевірка (без `ServerCertificateCustomValidationCallback`); без cookies/облікових даних/`Authorization`/proxy; whitelist лише `User-Agent`; потоковий ліміт фактичних (декомпресованих) байтів; `Content-Length` не довіряється; `CancellationToken` + тайм-аут
- **Permissions:** реальний fetch — лише `provider=http` + `enabled=true` + `allowNetwork=true`; `allowNetwork=false` → DENY (`web.fetch`, рівень A не обходить) і `WEB_NETWORK_NOT_ALLOWED`; `web.status` — локальна діагностика (`DISABLED` при `enabled=false`); `web.search` при `provider=http` → `WEB_PROVIDER_UNAVAILABLE`; типовий конфіг — `provider=mock`, `allowNetwork=false` (без змін)
- **Logging:** `[web]` і `system_events` (kind/source `web`); URL query, секрети, `Authorization`, текст сторінки не журналюються (тест)
- **Real transport/search:** транспорт **реалізовано** (`BclHttpWebTransport`); реальний пошук і браузер **не реалізовано** (BL-82 відкрито частково)
- **Live smoke:** `https://example.com/` — `SMOKE_OK`, HTTP 200, `realFetch=True`, `isMock=False`, 577 Б, 171 символ, 439 мс (12:17:53) і 867 мс (13:16:57); `status=AVAILABLE`
- **Database Migration:** не потрібна; схема v9 не змінювалася
- **Working root:** `data\nomad.db` `9672fadf…`, `config\nomad.local.json` `fbfeb2b7…`, `config\nomad.json` `4ebeb59f…` — без змін; `workspace\` не створювався
- **Backup:** `D:\NOMAD AI CHAT\BACKUPS\ADVANCED-01G.2-PRE-20261225-1203\` — `NOMAD_ADVANCED-01G.2-PRE-20261225-1203.zip` (342 737 Б, SHA-256 `da8ad46a…`; 20 файлів, 749 683 Б)
- **Known Issues / Backlog:** BL-83 закрито; BL-82 відкрито частково (пошук/браузер відсутні); BL-79, BL-81, BL-67, BL-78 без змін
- **Recommended Next Stage:** ADVANCED-01G.3 — реальний пошуковий провайдер за окремим ТЗ (після приймання 01G.2 власником); браузер/JS — окремі підзавдання

---

## 10. Ручна перевірка (рекомендація власнику)

1. Типовий запуск (`Start.bat` → WEB → «Інструменти»): `web.status` → `isMock=true`, `realSearchAvailable=false`, `realTransportImplemented=false`, `transportStatus="NOT_SELECTED"`, `networkAllowed=false`; `web.search` → mock `[MOCK]`; `web.fetch` → mock-сторінка `isMock=true`, `realFetch=false`.
2. Реальний fetch (за явного opt-in): у `config\nomad.local.json` додати `"web": { "provider": "http", "enabled": true }` і `"toolBroker": { "allowNetwork": true }` → перезапуск → `web.status`: `providerId="http"`, `isMock=false`, `realTransportImplemented=true`, `transportStatus="AVAILABLE"`, `transportAvailable=true`, `networkAllowed=true`, `fetchProviderAvailable=true`, `searchProviderAvailable=false`, `realSearchAvailable=false`; `web.fetch` з `url=https://example.com/` → 200, `realFetch=true`, `isMock=false`, заголовок `Example Domain`; `web.search` → `WEB_PROVIDER_UNAVAILABLE`. Повернути конфіг назад (типово — mock, `allowNetwork=false`).
3. Відмови: `web.fetch` з `url=http://127.0.0.1/` → `WEB_ADDRESS_BLOCKED`; `url=http://localhost/` → `WEB_HOST_BLOCKED`; `url=http://example.com:8080/` → `WEB_PORT_NOT_ALLOWED`; `url=ftp://example.com/` → `WEB_SCHEME_NOT_ALLOWED`; `url=https://example.com/a?token=secret` — у журналі `[web]` лише host/path без query.
4. Без `allowNetwork`: `provider=http`, `allowNetwork=false` → `web.status` `transportStatus="BLOCKED_BY_POLICY"`, `web.fetch` → `NOMAD_TOOL_PERMISSION_DENIED` / `PERMISSION_DENIED`; `allowNetwork=true` при `provider=mock` → конфіг відхиляється валідацією.
5. `web.enabled=false` → `web.status` успішно повертає `state="DISABLED"`, `transportStatus="DISABLED"` (для `provider=http`), а `web.fetch`/`web.search` → `WEB_DISABLED`.
6. Тести: `dotnet test tests\Nomad.Tests\Nomad.Tests.csproj -c Release --filter "FullyQualifiedName~WebHttpTransportTests"` (33 випадки), `--filter "FullyQualifiedName~WebTests"` (113 випадків), повний прогін (398).
7. Переконатися, що `data\logs\nomad-YYYYMMDD.log` містить `[web]` події `fetch_start/done/blocked/failed` без query-токенів, `Authorization` і тексту сторінки.

**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE. Реальний вебпошук і браузер **не** вважаються готовими. Рішення про приймання — за власником.
