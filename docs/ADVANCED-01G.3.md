# NOMAD BI 2.1 — ADVANCED-01G.3: REAL WEB SEARCH PROVIDER (реальний пошуковий провайдер Brave Search API)

**Дата:** 2026-12-25 (UTC+02:00)
**ТЗ:** `D:\NOMAD AI CHAT\ADVANCED-01G.3_TZ.txt` (69 рядків)
**Корінь проєкту:** `D:\NOMAD AI CHAT\NOMAD` (визначено за `nomad.root`; шлях із пробілами)
**Версія:** `2.1.0` (EMBEDDING-01) · схема БД **v9** (без змін)
**Статус:** **IMPLEMENTED / READY FOR ACCEPTANCE** — рішення за власником; етап не оголошується прийнятим самостійно. **Живий smoke реального пошуку — NOT VERIFIED** (ключ `NOMAD_SEARCH_API_KEY` у середовищі відсутній, явного дозволу на живий мережевий виклик не було; див. §6.3).
**Обсяг:** лише підзавдання **01G.3** — один реальний пошуковий провайдер (Brave Search API) за наявними контрактами `WebContracts`/`IWebSearchProvider`/`IWebTransport` і через наявний захищений транспорт 01G.2 (`BclHttpWebTransport` + `WebUrlGuard` + DNS pinning), із ключем лише зі змінної середовища, явним opt-in і контрольованими відмовами. Браузер, JS-рушій, CAPTCHA, обхід anti-bot, авторизація на сайтах, автоматичне завантаження сторінок результатів **НЕ реалізовано** (BL-82 лишається відкритим частково).

---

## 1. Мета та результат

Додати реальний вебпошук без зміни типової поведінки (mock лишається типовим, мережа не вмикається автоматично), без платних залежностей, без обов'язкової реєстрації для запуску NOMAD і без вбудованих ключів; використати документований API (перевірено документацію Brave Search API); ключ — лише зі змінної середовища `NOMAD_SEARCH_API_KEY`; реальний пошук — лише за явного `web.provider=http` + `web.enabled=true` + `toolBroker.allowNetwork=true` + налаштованого ключа; усі запити — через наявний захищений транспорт і `WebUrlGuard` (без обходу перевірок, без розширення мережевих прав); результати нормалізовані (title, url, snippet, position, source) і є недовірливими даними; помилки — стабільні контрольовані коди; журнали — без ключа, заголовків авторизації й тексту запиту.

**Результат:** створено `src\Nomad.Chat\Web\WebSearchProvider.cs` (`BraveWebSearchProvider : IWebSearchProvider`); розширено контракти (`WebSearchProviderIds`, `WebSearchApi`, `AllowJsonResponse`, `Position` у `WebSearchHit`, `SearchProviderName`/`SearchApiKeyConfigured` у `WebModuleStatus`, 5 нових кодів `WEB_*` → 22, попередження `search_api_key_missing`); `BclHttpWebTransport` — JSON і рівно два додаткових заголовки (`Accept`, `X-Subscription-Token`) лише для фіксованого хоста `api.search.brave.com` і лише за `AllowJsonResponse=true`; `WebModule` — підключення `BraveWebSearchProvider` для `provider=http`, перевірка дозволу/ключа до DNS/мережі, чесний статус; `ToolPermissionPolicy` — DENY для `web.search` при `provider=http` і `allowNetwork=false`; `ToolContracts` — мапінг 5 нових кодів; `WebTools` — нові поля статусу, `position` у результатах, оновлені описи/повідомлення. Новий `tests\Nomad.Tests\WebSearchProviderTests.cs` — **27 випадків**; `WebHttpTransportTests` +1 (34); `WebTests` оновлено (113 випадків збережено). Release build 0/0; цільові веб-тести **174/174 PASS**; повна регресія **426/426 PASS** (двічі).

**Принципове маркування:** типовий конфіг — `web.provider="mock"`, `web.enabled=true`, `toolBroker.allowNetwork=false` — без змін; mock працює без ключа й без мережі, результати явно позначені (`isMock=true`, `realSearch=false`, `source="mock"`, `[MOCK]`, warning `mock_provider`). Реальний пошук можливий лише за `provider=http` + `enabled=true` + `allowNetwork=true` + ключа; без дозволу — `WEB_NETWORK_NOT_ALLOWED` / DENY політики (жодного DNS/мережевого запиту), без ключа — `WEB_PROVIDER_KEY_MISSING` (жодного DNS/мережевого запиту); тихого переходу на інший сервіс чи на mock немає. `web.status`: `realSearchAvailable=true` лише коли провайдер реальний, ключ налаштовано й доступ дозволено.

---

## 2. Аналіз наявного стану та вибір провайдера (ТЗ §1–2)

Прочитано `STATUS.md`, `BACKLOG.md`, `docs\ADVANCED-01G.2.md`, `WebContracts.cs`, `WebHttpTransport.cs`, `WebModule.cs`, `WebProviders.cs`, `WebTools.cs`, `ToolPermissionPolicy.cs`, `ToolContracts.cs`, `NomadConfig.cs` і `config\nomad.json`. Стан до сесії: реальний транспорт 01G.2 працює (BL-83 закрито), реального пошукового провайдера немає (`provider=http` → `WEB_PROVIDER_UNAVAILABLE`, `realSearchAvailable=false`).

**Перевірка доступності API:** документація Brave Search API (`api-dashboard.search.brave.com/app/documentation/web-search/get-started` і `.../querying`) — документований публічний API `GET https://api.search.brave.com/res/v1/web/search` із заголовком `X-Subscription-Token`, параметрами `q`, `count` (1–20), `offset` (0–9), `text_decorations`; відповідь `web.results[]` з `title`, `url`, `description`. Ключ видається після безкоштовної реєстрації в Brave; для запуску NOMAD реєстрація не потрібна (типово mock). Інші кандидати не обиралися: потрібен один документований API з простим ключем; платні залежності/вбудовані ключі/неофіційний scraping заборонені ТЗ. Документація не описує точних кодів помилок — тому мапінг узагальнений за HTTP-семантикою (401/403 → auth, 429 → rate limit, 3xx → error без переходу, 5xx/інші не-200 → error).

| Компонент | Стан до 01G.3 | Дія 01G.3 |
|---|---|---|
| Пошуковий провайдер | Лише `MockWebSearchProvider` | **Створено** `BraveWebSearchProvider` (фіксований endpoint, ключ зі змінної середовища, нормалізація, контрольовані помилки) |
| `WebTransportRequest` / `BclHttpWebTransport` | Лише `User-Agent`; лише HTML/plain text | **Додано** `AllowJsonResponse`; для `api.search.brave.com` + `AllowJsonResponse=true` — `Accept`, `X-Subscription-Token` і `application/json`; для решти — без змін |
| `WebModule` | `provider=http` → `_search = searchProvider` (null → `WEB_PROVIDER_UNAVAILABLE`) | **Змінено**: для `provider=http` створює `BraveWebSearchProvider`; `SearchAsync` перевіряє дозвіл і ключ до DNS/мережі; чесний статус пошуку |
| `ToolPermissionPolicy` | `web.fetch` DENY при `provider=http` і `allowNetwork=false` | **Додано**: `web.search` також DENY при `provider=http` і `allowNetwork=false` |
| `WebTools` | `web.search` лише mock; статус без полів пошуку | **Розширено**: `searchProviderName`, `searchApiKeyConfigured`, `position` у результатах, оновлені описи/повідомлення |
| `ToolContracts` | 17 кодів `WEB_*` | **Додано** мапінг 5 нових кодів (`WEB_PROVIDER_*`) |
| Тести | `WebTests` 113 + `WebHttpTransportTests` 33 | **Додано** `WebSearchProviderTests` 27; `WebHttpTransportTests` +1 (34); `WebTests` оновлено під нову семантику (113 збережено) |

---

## 3. Що створено та змінено

### 3.1 Новий файл провайдера

| Файл | Рядків | Зміст |
|---|---|---|
| `src\Nomad.Chat\Web\WebSearchProvider.cs` | 231 | `BraveWebSearchProvider : IWebSearchProvider`. `ProviderId="brave"`, `IsMock=false`, `IsAvailable` = непорожній ключ із `Func<string?>` (типово `Environment.GetEnvironmentVariable("NOMAD_SEARCH_API_KEY")`). `SearchAsync`: валідація запиту (непорожній, ≤600 символів, ліміт ≥1) → **перевірка ключа ДО DNS** (`WEB_PROVIDER_KEY_MISSING`) → `count = min(limit, 20)`, `Uri.EscapeDataString(query)`, перевірка довжини закодованого запиту (≤1900) → фіксований URL `https://api.search.brave.com/res/v1/web/search?q=…&count=…&text_decorations=false` → `WebUrlGuard.ValidateAndResolveAsync` (та сама перевірка URL/порту/DNS/IP, що й `web.fetch`) → `IWebTransport.SendAsync` із `ResolvedAddresses=check.Addresses`, `AllowJsonResponse=true`, заголовками `Accept: application/json`, `X-Subscription-Token: <ключ>`, `User-Agent` (з конфіга, якщо заданий) → мапінг помилок транспорту (`FetchFailed` → `WEB_PROVIDER_ERROR`, `ContentTypeNotAllowed` → `WEB_PROVIDER_BAD_RESPONSE`, інші `WebException` — без маскування, `OperationCanceledException` — нагору) → мапінг HTTP-статусів: 401/403 → `WEB_PROVIDER_AUTH_FAILED`, 429 → `WEB_PROVIDER_RATE_LIMITED` (без повторів), 3xx → `WEB_PROVIDER_ERROR` (перенаправлення заборонені), 5xx → `WEB_PROVIDER_ERROR`, інші не-200 → `WEB_PROVIDER_ERROR`, `Truncated` → `WEB_RESPONSE_TOO_LARGE` → `ParseHits`: JSON `MaxDepth=16`; некоректний/порожній JSON, не-об'єкт корінь, неочікувана структура `web`/`web.results` → `WEB_PROVIDER_BAD_RESPONSE`; відсутні `web`/`results`/`null` → порожній список (валідно); записи без коректного http/https URL пропускаються (нічого не вигадується); `title`/`description` → `Title`/`Snippet` (trim + згортання пробілів/контрольних символів, відсутні/нестрокові → `""`); `Source="brave"`, `Position` 1-based за порядком прийнятих результатів; `Truncated = limit > count || rawCount > hits.Count` + `results_truncated`. Рівно один мережевий запит на один пошук; сторінки результатів не завантажуються |

### 3.2 Зміни в наявному коді

| Файл | Зміна |
|---|---|
| `src\Nomad.Chat\Web\WebContracts.cs` | `WebErrorCodes`: +`ProviderKeyMissing` (`WEB_PROVIDER_KEY_MISSING`), +`ProviderAuthFailed` (`WEB_PROVIDER_AUTH_FAILED`), +`ProviderRateLimited` (`WEB_PROVIDER_RATE_LIMITED`), +`ProviderError` (`WEB_PROVIDER_ERROR`), +`ProviderBadResponse` (`WEB_PROVIDER_BAD_RESPONSE`) → **22** коди; `WebSearchProviderIds.Brave="brave"`; `WebSearchApi` (`NOMAD_SEARCH_API_KEY`, `api.search.brave.com`, endpoint, max 20 результатів, max 600 символів запиту); `WebWarnings.SearchApiKeyMissing="search_api_key_missing"`; `WebSearchHit.Position` (1-based); `WebModuleStatus.SearchProviderName`, `SearchApiKeyConfigured`; `WebTransportRequest.AllowJsonResponse` (типово `false`) |
| `src\Nomad.Chat\Web\WebHttpTransport.cs` | Обчислення `isSearchApiHost = host == api.search.brave.com && (isHttps || testMode)`. Whitelist заголовків: `User-Agent` — як і раніше; додатково `Accept` і `X-Subscription-Token` — **лише** коли `isSearchApiHost && AllowJsonResponse` (без CR/LF, порожні ігноруються); `Authorization`/`Cookie`/інші — ніколи. Тип вмісту: `application/json` приймається лише коли `AllowJsonResponse && isSearchApiHost`; для решти запитів (`web.fetch`) набір типів і заголовки **не змінилися** (`GuardedWebFetcher` ніколи не ставить `AllowJsonResponse`) |
| `src\Nomad.Chat\Web\WebModule.cs` | Конструктор: новий необов'язковий параметр `Func<string?>? searchApiKeyProvider = null`; для `provider=http` — `_search = searchProvider ?? new BraveWebSearchProvider(_transport, _resolver, searchApiKeyProvider, config.Web.MaxResponseBytes, config.Web.UserAgent)`. `GetStatus`: `searchIsReal`, `searchKeyConfigured`, `searchAllowed = !isHttp || (enabled && allowNetwork)`, `realSearchAvailable = searchIsReal && searchKeyConfigured && searchAllowed`, `SearchProviderAvailable = provider != null && provider.IsAvailable && searchAllowed`, поля `SearchProviderName`/`SearchApiKeyConfigured`; попередження для `http`: `network_not_allowed` (якщо транспорт є, але мережу заборонено) і `search_api_key_missing` (якщо ключа немає); `real_search_not_implemented` для `http` більше не додається (лишається для mock/none). `SearchAsync`: після валідації — для `provider=http` і не-mock провайдера при `!allowNetwork` → журнал `search_blocked` + `WEB_NETWORK_NOT_ALLOWED` (захист у глибину до політики Tool Broker); якщо реальний провайдер недоступний (`!IsAvailable`) → журнал `search_blocked` + `WEB_PROVIDER_KEY_MISSING` (без DNS/мережі); далі — наявний тайм-аут/скасування/обрізання/журналювання без тексту запиту й ключа |
| `src\Nomad.Chat\Web\WebProviders.cs` | Mock-результати отримали `Position` (1..n); тексти mock-сторінки/фрагмента оновлено (без застарілого «01G.1 не реалізовано»); `MockWebDnsResolver`/`SystemWebDnsResolver` — без змін логіки |
| `src\Nomad.Chat\Tools\WebTools.cs` | `web.status`: поля `searchProviderName`, `searchApiKeyConfigured`; повідомлення чесно розрізняють mock / disabled / blocked / реальний пошук доступний / ключ відсутній. `web.search`: у кожному результаті `position`; повідомлення для реального пошуку («провайдер 'brave', реальний») і mock («не реальний вебпошук»); оновлені назва/опис/ліміти/очікуваний результат. `web.fetch`: mock-повідомлення без застарілого «не реалізовано» |
| `src\Nomad.Chat\Tools\ToolPermissionPolicy.cs` | При `!AllowNetwork` і `provider=http` інструмент із можливістю `web.search` → `DENY` (`separate_permission_required`), як і `web.fetch`; mock лишається локально дозволеним |
| `src\Nomad.Chat\Tools\ToolContracts.cs` | `ToolErrorCodes.ToNomadCode`: `WEB_PROVIDER_KEY_MISSING` → `ToolProviderUnavailable`, `WEB_PROVIDER_AUTH_FAILED` → `ToolProviderUnavailable`, `WEB_PROVIDER_RATE_LIMITED` → `ToolResourceLimitExceeded`, `WEB_PROVIDER_ERROR` → `ToolExecutionFailed`, `WEB_PROVIDER_BAD_RESPONSE` → `ToolExecutionFailed`; оновлені описи категорії/можливостей Web |
| `tests\Nomad.Tests\WebTests.cs` | 113 випадків збережено; оновлено під нову семантику: 22 коди `WEB_*` і мапінг 5 нових; статус `provider=http` без ключа (`search_api_key_missing`, без `real_search_not_implemented`, `WEB_NETWORK_NOT_ALLOWED`/`WEB_PROVIDER_KEY_MISSING` замість `WEB_PROVIDER_UNAVAILABLE`); helper `NewModule` отримав детермінований `searchKey` (типово порожній — не залежить від змінних середовища машини) |
| `tests\Nomad.Tests\WebHttpTransportTests.cs` | +1 тест (34 разом): заголовки/JSON лише для `api.search.brave.com` + `AllowJsonResponse=true`, для інших хостів і для `web.fetch` — ні; helper `NewModule` — детермінований `searchKey`; оновлено очікування для `provider=http`: `web.search` при `allowNetwork=false` → DENY політики, при `allowNetwork=true` без ключа → `WEB_PROVIDER_KEY_MISSING`, статус — `search_api_key_missing` замість `real_search_not_implemented` |

Нові залежності не додавалися (лише BCL `System.Text.Json` та наявні механізми). Абсолютних шляхів у коді немає; секретів у коді/тестах немає (тестові ключі — синтетичні, лише в пам'яті). Конфігурація (`NomadConfig`, `config\nomad.json`, `config\nomad.local.json`) не змінювалася — нових обов'язкових параметрів немає; `web.provider` лишається `mock`/`http`/`none`.

### 3.3 Міні-завдання (ТЗ §1: 1–3 підтверджені некритичні дефекти в межах роботи)

| Поле | Зміст |
|---|---|
| Кандидати | BL-79 (резерв місця), BL-81 (шаблон «files»), BL-67 (візуальний прогін), BL-78 (тестові копії) — поза межами 01G.3 і не є підтвердженими малими дефектами коду; BL-82 — інформаційний (браузер/JS/CAPTCHA — наступні етапи). |
| Рішення | **Підтверджених некритичних дефектів у межах роботи 01G.3 не знайдено** — зафіксовано прямо, дефекти не вигадувалися; змін коду за міні-завданням немає. Дефекти, знайдені під час роботи (тестові очікування, див. §7), виправлені в межах основного завдання. |

### 3.4 Нові та оновлені тести

| Файл | Обсяг | Покриття |
|---|---|---|
| `tests\Nomad.Tests\WebSearchProviderTests.cs` | 678 рядків; **27 випадків** (10 `[Fact]` + 4 `[Theory]`: 3+6+8+1 `InlineData` = 18) | **Ключ/дозвіл:** без ключа (`null`/`""`/пробіли) → `WEB_PROVIDER_KEY_MISSING`, 0 DNS, 0 транспорт; валідація запиту/ліміту до DNS (порожній, >600, >1900 після кодування, limit 0). **Запит:** фіксований endpoint `https://api.search.brave.com/res/v1/web/search`, `q` percent-кодований, `count=3`, `text_decorations=false`, `GET`, `AllowJsonResponse=true`, `ResolvedAddresses=[203.0.113.10]`, заголовки `Accept`/`X-Subscription-Token`/`User-Agent`, без `Authorization`/`Cookie`; рівно 1 запит; нормалізація title/url/snippet/position/source, `IsMock=false`, `RealSearch=true`. **Стійкість:** відсутні/нестрокові поля → `""`; записи без URL/з `ftp://`/відносним URL пропускаються; `Truncated`/`results_truncated`; порожні результати (`[]`, `{}`, `web:{}`, `results:null`, `web:null`) — валідні. **Погані відповіді:** `""`, не-JSON, `[]`, `null`, `web:[]`, `results:{}` → `WEB_PROVIDER_BAD_RESPONSE`. **Ліміти:** limit 50 → `count=20`, 20 результатів, `Truncated`; limit 3 при 5 у відповіді → 3. **HTTP-статуси (без повторів, 1 запит):** 401/403 → `AUTH_FAILED`; 429 → `RATE_LIMITED`; 500/503/302/400/404 → `PROVIDER_ERROR`. **Транспорт/мережа:** `FetchFailed` → `PROVIDER_ERROR`; `ContentTypeNotAllowed` → `BAD_RESPONSE`; `Truncated` → `RESPONSE_TOO_LARGE`; `null`-відповідь → `PROVIDER_ERROR`; `AddressBlocked` не маскується; тайм-аут/скасування → `OperationCanceledException` (0 запитів при попередньо скасованому токені). **WebUrlGuard:** резолв у loopback/10.0.0.5/169.254.169.254/::1 → `WEB_ADDRESS_BLOCKED` без транспорту; DNS-помилка/порожній резолв → `WEB_DNS_RESOLUTION_FAILED`. **Модуль:** `provider=http` + `allowNetwork=true` + ключ → статус `realSearchAvailable=true`, `searchProviderAvailable=true`, `searchApiKeyConfigured=true`, `transportStatus=AVAILABLE`, без попереджень про mock/ключ/мережу; пошук обрізається до `web.maxResults`, `position` 1..n, журнал без тексту запиту/ключа/заголовка; `allowNetwork=false` (ключ є) → `WEB_NETWORK_NOT_ALLOWED` (0 DNS/запитів); без ключа → `WEB_PROVIDER_KEY_MISSING` (0 DNS/запитів); `enabled=false` → `WEB_DISABLED`; типовий mock без ключа й мережі — `isMock=true`, `position` 1..n, `searchApiKeyConfigured=false`; 429/401/500 → стабільні коди, 1 запит, журнал `search_failed` без секретів; тайм-аут модуля (1 с) → `WEB_TIMEOUT`; скасування → `WEB_CANCELLED`. **Інструменти:** `WebSearchTool` для реального результату — `isMock=false`, `realSearch=true`, `providerId=brave`, `position` 1/2, `source=brave`, повідомлення без `MOCK`; `WebStatusTool` — нові поля й повідомлення про Brave; без ключа — `Fail(WEB_PROVIDER_KEY_MISSING)`, `Data=null` |
| `tests\Nomad.Tests\WebHttpTransportTests.cs` | 1280 рядків; **34 випадки** (+1) | `BclTransport_SearchApiHeadersAndJson_AreAllowedOnlyForBraveHostWithAllowJson`: для `api.search.brave.com` + `AllowJsonResponse=true` — `Accept`, `X-Subscription-Token`, `User-Agent`, без `Authorization`/`Cookie`, JSON приймається; інший хост навіть із `AllowJsonResponse=true` — ключ/`Accept` не передаються, JSON → `WEB_CONTENT_TYPE_NOT_ALLOWED`; `api.search.brave.com` із `AllowJsonResponse=false` — ключ/`Accept` не передаються, JSON відхиляється; `web.fetch` через модуль на адресу пошукового API — `WEB_CONTENT_TYPE_NOT_ALLOWED`, ключ не передається. Оновлені тести `provider=http`: політика (`web.search` DENY при `allowNetwork=false`, ALLOW при `true`/mock), брокер (DENY для `web.search` без мережі; `WEB_PROVIDER_KEY_MISSING` без ключа), статус (`search_api_key_missing`, `searchApiKeyConfigured=false`, `searchProviderName`) |

Усі дані синтетичні; автоматичні тести детерміновані, без зовнішнього інтернету (fake-транспорт, fake-DNS, локальний loopback-сервер із internal test-конектором); ключ у тестах — фіктивний рядок у пам'яті, змінні середовища не змінювалися; production-guard (`WebUrlGuard`, production-конструктори) не послаблювався. Наявні тести не вимикалися.

### 3.5 Документація та постачання

| Файл / шлях | Зміна |
|---|---|
| `docs\ADVANCED-01G.3.md` | **NEW** — цей звіт |
| `STATUS.md` | блок ADVANCED-01G.3 (актуальний статус), оновлено шапку |
| `BACKLOG.md` | розділ ADVANCED-01G.3: BL-82 — реальний пошук реалізовано, браузер/JS/CAPTCHA лишаються відкритими; BL-79/BL-81/BL-67/BL-78 без змін |
| `docs\MODIFIED_FILES.md` | розділ ADVANCED-01G.3 |
| `docs\TEST_RESULTS.md` | розділ ADVANCED-01G.3 |
| `docs\NOMAD_DEV_LOG.md` | запис 2026-12-25 ADVANCED-01G.3 |
| `app\` | перепубліковано цією сесією 13:53 (`dotnet publish src\Nomad.Cli -c Release -r win-x64 --self-contained true -o app`) — 356 файлів, 122 935 524 Б; `app\Nomad.Chat.dll` `cce6a8a8…` = Release-збірка |
| `.tmp-01g3\` | службові докази (`pre-backup.json`, `pre-backup\`, `ops.log`, `test_web_targeted.log`, `test_full.log`, `test_full_verify.log`, `build.log`); не входить до поставки |

---

## 4. Контракти, безпека, дозволи (зведення)

| Аспект | Реалізація 01G.3 |
|---|---|
| Провайдер | `BraveWebSearchProvider : IWebSearchProvider`; `ProviderId="brave"`, `IsMock=false`; документований API `GET https://api.search.brave.com/res/v1/web/search`; без платних залежностей; типово не використовується |
| Ключ | Лише зі змінної середовища `NOMAD_SEARCH_API_KEY` (ім'я задокументовано); не в коді, не в конфігу, не в журналах, не в звітах, не в репозиторії; `web.status` показує лише факт `searchApiKeyConfigured` (булеве), не значення |
| Конфігурація | `web.provider="mock"` — типово, без змін; `provider=http` вмикає реальний транспорт **і** реальний пошук; `enabled=true` і `toolBroker.allowNetwork=true` — обов'язкові; без ключа/дозволу — контрольована відмова без мережевого запиту; тихого fallback на інший сервіс/mock немає |
| Транспорт | Той самий `BclHttpWebTransport` 01G.2: лише `GET`, HTTPS:443, DNS pinning (`ResolvedAddresses`), штатна TLS-перевірка, `AllowAutoRedirect=false` (3xx → `WEB_PROVIDER_ERROR`), без cookies/proxy/`Authorization`; `AllowJsonResponse=true` і заголовки `Accept`/`X-Subscription-Token` — лише для `api.search.brave.com`; `web.fetch` їх не отримує |
| WebUrlGuard | Фіксований endpoint проходить `ValidateAndResolveAsync` (схема/порт/хост/DNS/IP) перед кожним запитом; резолв у приватну/loopback/link-local адресу → `WEB_ADDRESS_BLOCKED` без транспорту; обхід guard відсутній |
| Вхід | `query` (trim, непорожній, ≤600 символів для API, закодований ≤1900) і `limit` (≥1; `count = min(limit, 20)`); текст запиту — лише як percent-кодований параметр `q`, не як частина шляху/заголовка |
| Вихід | Нормалізовані `title`, `url`, `snippet`, `position` (1-based), `source="brave"`; відсутні поля → `""`; некоректні/не-http(s) URL пропускаються; порожні результати валідні; нічого не вигадується; `IsMock=false`, `RealSearch=true`; результати — недовірливі дані; сторінки результатів автоматично не завантажуються (1 запит на пошук) |
| Помилки | `WEB_PROVIDER_KEY_MISSING`, `WEB_PROVIDER_AUTH_FAILED` (401/403), `WEB_PROVIDER_RATE_LIMITED` (429), `WEB_PROVIDER_ERROR` (5xx, інші не-200, 3xx, мережа/TLS, null-відповідь), `WEB_PROVIDER_BAD_RESPONSE` (порожній/некоректний JSON, неочікувана структура, непідтримуваний тип вмісту), `WEB_RESPONSE_TOO_LARGE`, `WEB_TIMEOUT`, `WEB_CANCELLED`, `WEB_NETWORK_NOT_ALLOWED`, `WEB_DISABLED`, `WEB_ADDRESS_BLOCKED`, `WEB_DNS_RESOLUTION_FAILED`, `WEB_INVALID_QUERY`; мапінг у `NOMAD_TOOL_*` стабільний |
| Повтори | Автоматичних повторів немає: 401/403/429 → відразу відмова, рівно один запит на пошук; нескінченних циклів немає |
| Дозволи | Реальний пошук — лише `provider=http` + `enabled=true` + `allowNetwork=true` + ключ; `allowNetwork=false` → `web.search` DENY політики Tool Broker (попри рівень A) і `WEB_NETWORK_NOT_ALLOWED` у `WebModule` (захист у глибину); без ключа → `WEB_PROVIDER_KEY_MISSING` до DNS; mock працює локально без ключа й мережі |
| Статус (`web.status`) | +`searchProviderName`, `searchApiKeyConfigured`; `realSearchAvailable=true` лише за реального провайдера + ключа + дозволу; `searchProviderAvailable` — провайдер існує, доступний і дозволений; попередження `search_api_key_missing` (для `provider=http` без ключа); `real_search_not_implemented` — лише mock/none; `transportStatus` без змін |
| Журналювання | `[web]` і `system_events` (kind/source `web`): `search_start`/`search_done` (провайдер, mock yes/no, довжина запиту, ліміт, кількість результатів, тривалість), `search_failed` (код, провайдер, тривалість), `search_blocked` (код, провайдер, довжина запиту); текст запиту, закодований запит, ключ, заголовки авторизації не журналюються (перевірено тестами) |

---

## 5. PRE-копія (ТЗ: загальні обмеження)

| Поле | Значення |
|---|---|
| Шлях | `D:\NOMAD AI CHAT\NOMAD\.tmp-01g3\pre-backup\` (розпаковані копії) + `D:\NOMAD AI CHAT\NOMAD\.tmp-01g3\pre-backup\NOMAD_ADVANCED-01G.3-PRE-20261225-1330.zip` (архів) |
| Дата | 2026-12-25 13:31:36 +02:00 (до першої зміни коду) |
| Архів | `NOMAD_ADVANCED-01G.3-PRE-20261225-1330.zip` — 359 129 Б |
| SHA-256 архіву | `7da4a7c35e3098acbddd5b70fb59f3eb0a2036aed454cedd2094199ea732b1b7` |
| Файлів / розпаковано | 19 файлів / 1 581 924 Б (9 цільових файлів коду + 2 тестові + 5 документів + `config\nomad.json`, `config\nomad.local.json` + копії робочої БД `nomad.db`/`-wal`/`-shm`) |
| Робоча БД | `nomad.db` — копія в PRE; **не змінювалася** (SHA-256 після роботи = PRE) |
| Конфіг | `config\nomad.local.json`, `config\nomad.json` — копії в PRE; **не змінювалися** |
| Доказ | `.tmp-01g3\pre-backup.json`, `.tmp-01g3\pre-backup\`, `.tmp-01g3\ops.log` |

Одна цільова PRE-копія (до змін); повторно не створювалася; попередні копії в `BACKUPS\` не видалялися.

---

## 6. Перевірки (ТЗ §5)

### 6.1 Збірка

| Прогін | Команда | Результат |
|---|---|---|
| Первинна (13:38) | `dotnet build Nomad.slnx -c Release --no-restore` (SDK 10.0.405 із `.tmp-01g2\dotnet`) | 4 помилки компіляції в новому тесті (лямбда з 1 параметром замість 2 — дефект тесту, §7), виправлено; продукт компілювався без помилок |
| Фінальна (13:41) | те саме після виправлення тестів | **0 попереджень, 0 помилок** (22,8 с / 10,7 с після правки тесту); `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` SHA-256 `cce6a8a80f2e488931374ca89fb7f2af47b68ea1e9dd417ecbee97c29920eeee` |
| Повторна (13:44) | те саме, для узгодження з тестами | **0 попереджень, 0 помилок**; той самий `Nomad.Chat.dll` `cce6a8a8…` |

### 6.2 Цільові та регресивні прогони (ліміт 300 с на прогін)

| Прогін | Фільтр / обсяг | Результат | Лог |
|---|---|---|---|
| Новий набір | `WebSearchProviderTests` — 27 | **27/27 PASS**, 4 с | (вивід консолі; входить у `test_web_targeted.log`) |
| Цільовий веб-прогін | `WebTests` + `WebHttpTransportTests` + `WebSearchProviderTests` — 174 | **174/174 PASS**, 33 с | `.tmp-01g3\test_web_targeted.log` |
| Повна регресія 1 | усі — 426 (398 наявних + 28 нових) | **426/426 PASS**, 0 failed, 0 skipped, 5 хв 38 с (343 с) | (вивід консолі; див. §7 щодо тривалості) |
| Повна регресія 2 (фінальна, з логом) | усі — 426 | див. §6.2.1 нижче | `.tmp-01g3\test_full.log` |

Базова лінія до 01G.3 — 398/398 (ADVANCED-01G.2). Нових випадків — 28 (27 у `WebSearchProviderTests` + 1 у `WebHttpTransportTests`); разом 426. Функціональних падінь у фінальних прогонах немає.

**Обмеження середовища:** повний прогін тривав 343 с (> 300 с), як і в сесії продовження 01G.2 (347–359 с; первинний прогін 01G.2 — 206 с). Причина — уповільнення середовища (SDK у `.tmp-01g2\dotnet`, фонова робота диска/антивірусу), не зависання тесту: усі 426 виконані, 0 failed, 0 skipped; окремі цільові прогони — 4 с і 33 с. ТЗ §5: ліміт 300 с стосується завислого тесту; завислих тестів немає, повторних спроб для зависання не робилося; повна регресія виконана двічі з однаковим результатом.

#### 6.2.1 Повна регресія 2

| Прогін | Обсяг | Результат | Лог |
|---|---|---|---|
| Повна регресія 2 (фінальна, 13:47–13:53) | усі — 426 | **426/426 PASS**, 0 failed, 0 skipped, 6 хв 09 с (369 с) | `.tmp-01g3\test_full.log` |

Обидві повні регресії: 426/426 PASS (343 с і 369 с); завислих тестів і падінь немає.

### 6.3 Live smoke реального пошуку (ТЗ §5)

| Прогін | Умови | Результат |
|---|---|---|
| Живий запит до Brave Search API | `NOMAD_SEARCH_API_KEY` у середовищі — **не задано** (`NOT SET`, перевірено перед прогоном); явного дозволу власника на живий мережевий виклик у цій сесії не було | **NOT VERIFIED** — живий smoke не виконувався (ні ключа, ні дозволу); не позначено як PASS |

Що підтверджено натомість автоматично (без зовнішньої мережі): фіксований endpoint, заголовки, JSON-відповідь і pinning — на fake-транспорті та локальному loopback-сервері (`WebSearchProviderTests`, `BclTransport_SearchApiHeadersAndJson_AreAllowedOnlyForBraveHostWithAllowJson`); відсутність ключа/дозволу — 0 DNS/мережевих запитів; нормалізація успішної відповіді; усі контрольовані помилки. Живий виклик Brave (реальний ключ, реальний DNS/TLS) лишається не перевіреним цим прогоном — рекомендовано власнику після задання `NOMAD_SEARCH_API_KEY` (див. §10).

### 6.4 Робочий корінь і постачання

| Об'єкт | Стан |
|---|---|
| `data\nomad.db` | **без змін** (SHA-256 = PRE; v9) |
| `config\nomad.local.json` | **без змін** (SHA-256 = PRE) |
| `config\nomad.json` | **без змін** (SHA-256 = PRE; типово `provider=mock`, `allowNetwork=false`) |
| `workspace\` | відсутній (не створювався) |
| `app\` | перепубліковано 13:53: `dotnet publish src\Nomad.Cli -c Release -r win-x64 --self-contained true -o app` — 356 файлів, 122 935 524 Б; `app\Nomad.Chat.dll` SHA-256 `cce6a8a80f2e488931374ca89fb7f2af47b68ea1e9dd417ecbee97c29920eeee` = `src\Nomad.Chat\bin\Release\net10.0\Nomad.Chat.dll` (збіг підтверджено); лог — `.tmp-01g3\publish.log` |
| Схема БД | v9 — без змін, міграція не потрібна |
| Попередні копії в `BACKUPS\` | не видалялися |

---

## 7. Дефекти та спостереження ходу роботи

| № | Прояв | Причина | Виправлення / статус |
|---|---|---|---|
| 1 | Перша збірка: 4 помилки CS1660 у `WebSearchProviderTests.cs` (рядки 362, 367, 375, 379) | Дефект нового тесту: лямбда з одним параметром замість `(request, ct)` | Виправлено в тесті; продукт не змінювався; збірка 0/0 |
| 2 | Перший прогін веб-тестів: 1 падіння з 147 — `BclTransport_SearchApiHeadersAndJson_AreAllowedOnlyForBraveHostWithAllowJson` (очікувався `User-Agent: NOMAD-Test/1.0`, отримано типовий `NOMAD-BI/2.1 (web-foundation; local)`) | Дефект очікування тесту: `web.fetch` через модуль використовує `web.userAgent` з конфіга (типовий), а не константу тесту | Виправлено очікування на `module.Config.UserAgent`; продукт не змінювався; після цього 174/174 |
| 3 | Повна регресія 343 с (> 300 с) | Уповільнення середовища (аналогічно 01G.2); завислих тестів немає | Не дефект продукту; виконано двічі з результатом 426/426 |
| 4 | `NOMAD_SEARCH_API_KEY` відсутній у середовищі | Ключ не надавався; реєстрація в Brave не виконувалася (ТЗ: без обов'язкової реєстрації) | Живий smoke — **NOT VERIFIED** (не PASS); автоматичні тести ключа зовнішнього API не потребують |

---

## 8. Відомі обмеження та BACKLOG

| ID | Пріоритет | Опис | Пропозиція / коли |
|---|---|---|---|
| BL-82 | Інформаційно (відкрито частково) | **Реалізовано:** реальний HTTP-транспорт (01G.2) і реальний вебпошук (01G.3, Brave Search API, один провайдер). **Не реалізовано:** браузер/JS-рушій, авторизація на сайтах, автоматичні дії, CAPTCHA/anti-bot, кілька пошукових провайдерів/вибір провайдера в конфізі, `offset`/пагінація, автоматичне завантаження сторінок результатів | Окремі підзавдання 01G.4+ за окремими ТЗ; не вважати 01G.3 браузером |
| BL-79 | Низький (відкладено, без змін) | `FsOps.DiskReserveBytes` vs `resources.diskReserveGb` | Окремим рішенням |
| BL-81 | Низький (відкладено, без змін) | Шаблон «files»: кроки 4–6 без попередніх параметрів | Окремим рішенням |
| BL-67 | Низький (без змін) | Візуальний браузерний прогін вкладки «Інструменти» (`web.*`) не виконувався; перевірено API/CLI-тестами | Пройти вкладку в реальному браузері |
| BL-78 | Низький (без змін) | Тестові копії для приймання | Видалення за рішенням власника |

**Залишкові обмеження 01G.3 (свідомі, не дефекти):**

1. Один реальний провайдер — Brave Search API; інші сервіси не підключалися (ТЗ: один провайдер). Ключ — лише зі змінної середовища `NOMAD_SEARCH_API_KEY`; конфіг-файл для ключа не передбачено (секрети не зберігаються в репозиторії).
2. `web.provider=http` вмикає одночасно реальний транспорт і реальний пошук; окремого перемикача пошуку немає (мінімальна сумісна зміна контракту).
3. Ліміт запиту для API — 600 символів (менше за максимальний `web.maxQueryChars=2000`); запит 601–2000 символів при `provider=http` → `WEB_INVALID_QUERY` з поясненням (контрольовано). `count` обмежено 20 на запит; `offset` не використовується (пагінації немає); `limit > 20` обрізається до 20 із попередженням `results_truncated`.
4. Точні коди помилок Brave не документовані в перевірених джерелах — мапінг узагальнений за HTTP-статусом; тіло помилки API не розбирається й не журналюється.
5. Живий виклик Brave із реальним ключем не виконувався (**NOT VERIFIED**); автоматичні тести мережі не потребують.
6. Браузер, JS, CAPTCHA, anti-bot, проксі, авторизація на сайтах, автоматичні дії — не реалізовано й не обходиться.
7. `WebProviders.cs` змінювався лише в mock-частині (`Position`, тексти); логіка `SystemWebDnsResolver`/`MockWebDnsResolver` — без змін.

---

## 9. Підсумковий звіт (ТЗ: формат звіту)

- **Stage:** ADVANCED-01G.3 (підзавдання ADVANCED-01G)
- **Name:** Real Web Search Provider — реальний пошуковий провайдер (Brave Search API) через захищений транспорт
- **Status:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником); живий smoke реального пошуку — NOT VERIFIED (немає ключа/дозволу)
- **Files (created):** `src\Nomad.Chat\Web\WebSearchProvider.cs`, `tests\Nomad.Tests\WebSearchProviderTests.cs`, `docs\ADVANCED-01G.3.md`
- **Files (modified):** `src\Nomad.Chat\Web\WebContracts.cs`, `src\Nomad.Chat\Web\WebHttpTransport.cs`, `src\Nomad.Chat\Web\WebModule.cs`, `src\Nomad.Chat\Web\WebProviders.cs`, `src\Nomad.Chat\Tools\WebTools.cs`, `src\Nomad.Chat\Tools\ToolPermissionPolicy.cs`, `src\Nomad.Chat\Tools\ToolContracts.cs`, `tests\Nomad.Tests\WebTests.cs`, `tests\Nomad.Tests\WebHttpTransportTests.cs`, `STATUS.md`, `BACKLOG.md`, `docs\NOMAD_DEV_LOG.md`, `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md`; перепубліковано `app\`
- **Команди (фактичні):**
  - `./.tmp-01g2/dotnet/dotnet.exe build Nomad.slnx -c Release --no-restore`
  - `./.tmp-01g2/dotnet/dotnet.exe test tests/Nomad.Tests/Nomad.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~WebSearchProviderTests"`
  - `./.tmp-01g2/dotnet/dotnet.exe test tests/Nomad.Tests/Nomad.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~WebTests|FullyQualifiedName~WebHttpTransportTests|FullyQualifiedName~WebSearchProviderTests"`
  - `./.tmp-01g2/dotnet/dotnet.exe test tests/Nomad.Tests/Nomad.Tests.csproj -c Release --no-build` (повна регресія)
  - `./.tmp-01g2/dotnet/dotnet.exe publish src/Nomad.Cli -c Release -r win-x64 --self-contained true -o app`
- **Build:** Release 0 попереджень / 0 помилок; `Nomad.Chat.dll` `cce6a8a8…`
- **Tests:** нові `WebSearchProviderTests` — 27/27; `WebHttpTransportTests` — 34/34 (+1); `WebTests` — 113 випадків (оновлено очікування, кількість збережено); цільовий веб-прогін 174/174; повна регресія **426/426 PASS** двічі (0 failed, 0 skipped)
- **Live smoke:** **NOT VERIFIED** (ключ `NOMAD_SEARCH_API_KEY` не задано, явного дозволу не було); автоматичні тести без зовнішньої мережі — PASS
- **Mini-task:** підтверджених некритичних дефектів у межах роботи не знайдено; виявлені дефекти тестів виправлено в межах основного завдання
- **Contracts:** `IWebSearchProvider` (без зміни сигнатур) + `BraveWebSearchProvider`; `WebSearchHit.Position`; `WebTransportRequest.AllowJsonResponse`; `WebModuleStatus.SearchProviderName`/`SearchApiKeyConfigured`; `WebModule(..., Func<string?>? searchApiKeyProvider = null)`
- **Error Codes:** 22 `WEB_*` (+`WEB_PROVIDER_KEY_MISSING`, `WEB_PROVIDER_AUTH_FAILED`, `WEB_PROVIDER_RATE_LIMITED`, `WEB_PROVIDER_ERROR`, `WEB_PROVIDER_BAD_RESPONSE`); мапінг у `NOMAD_TOOL_*` (ProviderUnavailable / ResourceLimitExceeded / ExecutionFailed)
- **Security:** фіксований endpoint через `WebUrlGuard.ValidateAndResolveAsync` + `BclHttpWebTransport` (pinning, TLS, без redirects/cookies/proxy); JSON і `Accept`/`X-Subscription-Token` — лише для `api.search.brave.com` + `AllowJsonResponse=true`; ключ лише зі змінної середовища, ніколи не журналюється; без повторів для 401/403/429; без обходу guard і без scraping
- **Permissions:** реальний пошук — лише `provider=http` + `enabled=true` + `allowNetwork=true` + ключ; інакше DENY політики / `WEB_NETWORK_NOT_ALLOWED` / `WEB_PROVIDER_KEY_MISSING` без DNS/мережі; типовий конфіг — mock, `allowNetwork=false` (без змін)
- **Logging:** `[web]`/`system_events`: `search_start`/`search_done`/`search_failed`/`search_blocked` без тексту запиту, ключа й заголовків авторизації
- **Database Migration:** не потрібна; схема v9 без змін
- **Working root:** `data\nomad.db`, `config\nomad.local.json`, `config\nomad.json` — без змін (SHA-256 = PRE); `workspace\` не створювався
- **Backup:** `.tmp-01g3\pre-backup\NOMAD_ADVANCED-01G.3-PRE-20261225-1330.zip` (359 129 Б, SHA-256 `7da4a7c3…`; 19 файлів, 1 581 924 Б) + розпаковані копії в `.tmp-01g3\pre-backup\`
- **Known Issues / Backlog:** BL-82 відкрито частково (браузер/JS/CAPTCHA/autoriaції тощо — ні); BL-79/BL-81/BL-67/BL-78 без змін
- **Recommended Next Stage:** 01G.4+ (браузер/JS-рушій або інші можливості) — окремим ТЗ після приймання 01G.3 власником; живий smoke Brave — після задання ключа власником

---

## 10. Ручна перевірка (рекомендація власнику)

1. Типовий запуск (`Start.bat` → WEB → «Інструменти»): `web.status` → `providerId="mock"`, `isMock=true`, `realSearchAvailable=false`, `searchApiKeyConfigured=false`, `transportStatus="NOT_SELECTED"`; `web.search` → mock `[MOCK]`, `position` 1..n, `source="mock"`.
2. Реальний пошук (явний opt-in): задати змінну середовища `NOMAD_SEARCH_API_KEY=<ключ Brave>` (не зберігати в репозиторії/конфізі); у `config\nomad.local.json` додати `"web": { "provider": "http", "enabled": true }` і `"toolBroker": { "allowNetwork": true }`; перезапустити. `web.status` → `providerId="http"`, `isMock=false`, `transportStatus="AVAILABLE"`, `searchProviderName` містить Brave, `searchApiKeyConfigured=true`, `searchProviderAvailable=true`, `realSearchAvailable=true`; `web.search` з `query="NOMAD"` → `providerId="brave"`, `isMock=false`, `realSearch=true`, результати з `title/url/snippet/position/source="brave"`; `web.fetch` з `url=https://example.com/` → як у 01G.2. Повернути конфіг назад (типово — mock, `allowNetwork=false`).
3. Відмови: без ключа (але `provider=http` + `allowNetwork=true`) → `web.search` → `WEB_PROVIDER_KEY_MISSING` (жодного запиту в журналі); `provider=http` + `allowNetwork=false` → `PERMISSION_DENIED` / `WEB_NETWORK_NOT_ALLOWED`; невірний ключ → `WEB_PROVIDER_AUTH_FAILED`; перевищення ліміту → `WEB_PROVIDER_RATE_LIMITED` (без повторів).
4. Журнал `data\logs\nomad-YYYYMMDD.log`: `[web]` події `search_start`/`search_done`/`search_failed`/`search_blocked` без тексту запиту, ключа й заголовків; `web.status` показує лише `searchApiKeyConfigured` (булеве).
5. Тести: `dotnet test tests\Nomad.Tests\Nomad.Tests.csproj -c Release --filter "FullyQualifiedName~WebSearchProviderTests"` (27), `--filter "FullyQualifiedName~WebHttpTransportTests"` (34), `--filter "FullyQualifiedName~WebTests"` (113), повний прогін (426).
6. Повторна перевірка живого пошуку — лише за бажанням власника й з його ключем (цією сесією не виконувалася — NOT VERIFIED).

**Статус:** IMPLEMENTED / READY FOR ACCEPTANCE. Реальний пошук реалізовано (Brave Search API, явний opt-in); браузер/JS/CAPTCHA **не** реалізовано; живий smoke реального пошуку — NOT VERIFIED. Рішення про приймання — за власником.
