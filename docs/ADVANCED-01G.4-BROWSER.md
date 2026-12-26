# ADVANCED-01G.4 — Browser Engine Foundation

## Стан

**PARTIAL — 01G.4.4 IMPLEMENTED / READY FOR ACCEPTANCE.** Наступний етап 01G.5 не розпочато. Приймання залишається за власником.

Номер 01G.4 уже використано для FAQ/WIKI. Його звіт `docs/ADVANCED-01G.4.md` і матеріали знань збережено. Цей звіт стосується браузера.

## Огляд і зміни (історія попередніх підетапів)

У проєкті вже є `WebModule`, `WebUrlGuard`, `GuardedWebFetcher`, `BclHttpWebTransport` та підмінні DNS і транспорт. Реальний HTTP-транспорт підтримує GET, TLS за системними правилами, IP pinning і ручну перевірку перенаправлень. Зовнішній доступ залишається вимкненим за замовчуванням.

- У `WebContracts.cs` розширено наявні `WebFetchResult` і `WebFetchOptions` полями посилань, метаданих, кешу та контексту дозволу. URL передається чинним параметром `FetchAsync`.
- `WebModule` передає чинний мережевий дозвіл у контексті запиту. `GuardedWebFetcher` відхиляє запит без дозволу до DNS. Політики кешу, крім `Bypass`, поки відхиляються до DNS.
- `WebUrlGuard` додатково блокує документаційні IPv4-діапазони, застарілий 6to4 relay та спеціальні IPv6-діапазони. Для IPv6 дозволено глобальний unicast 2000::/3 з винятками для спеціальних діапазонів. IPv4-mapped адреси перевіряються як IPv4.
- Оновлено тестові адреси mock DNS і вебтестів. Додано `WebBrowserPolicyTests.cs` для спеціальних адрес, змішаних DNS-відповідей, URL і відмови до DNS.

## 01G.4.2 — HTTP/HTTPS Transport

- Розширено чинний `BclHttpWebTransport` підтримкою HEAD. Заголовки Content-Type, Content-Length, Last-Modified та ETag повертаються без читання тіла. Після перенаправлення результат містить кінцевий URL.
- `WebModule.HeadAsync` використовує той самий шлях перевірки дозволу, DNS, тайм-ауту й URL, що й GET. HEAD зберігається на кожному перенаправленні. Автоматичного переходу на GET після 405 немає.
- HTTP-помилки повертають `WebException` з полем `HttpStatusCode`. Для помилки TLS додано код `WEB_TLS_FAILED`. Відповідь 204 обробляється без вимоги Content-Type.
- З журналу читання прибрано шлях URL. Query-параметри та заголовки авторизації до журналу не додаються.
- Збережено DNS pinning, системну перевірку TLS, перевірки адрес на кожному перенаправленні та потоковий ліміт розпакованого тіла. Brave продовжує використовувати чинний транспорт.

## 01G.4.4 — WEB NAVIGATION & CACHE

| NEQCS | Результат |
| --- | --- |
| IMPLEMENTED | Навігація за індексом і URL, історія з поверненням без мережі, дисковий кеш із TTL, LRU, лімітом запису та перевіркою резерву диска. Дії доступні через web.fetch і контракти WebModule. |
| TESTED | Release build 0/0. Цільовий прогін 5/5 PASS. Вебпрогін 235/239 PASS, 4 FAIL. Після виправлень повторно перевірено 4 невдалі тести та 5 тестів навігації, 9/9 PASS. |
| TEST RUNS | 3 запуски тестів. Журнали focused.log, web.log, recheck.log у .tmp-01g4-browser-4/. |
| TIMEOUTS | 0. Кожен процес мав межу 300 секунд. |
| FIXED | Перевірка початкового URL до нормалізації, скасування перед чергою, журнал блокувань та відсутній URL у web.fetch. Дві помилки компіляції в коді й тесті виправлено перед тестуванням. |
| DEFERRED | Повний вебпрогін після точкового виправлення не повторювався. Live HTTPS не перевірявся. Нові дії Tool Broker перевірено компіляцією та тестами контрактів модуля, їхній окремий наскрізний сценарій залишається UNVERIFIED. |
| BLOCKERS | Не виявлено блокуючих перешкод для перевірених контрактів. |
| MINI-TASK | FIXED P3: оновлено застарілі коментарі про кеш і навігацію у вебмодулі та контрактах. |
| RESOURCE STATUS | CPU-only, нових обмежень CPU/RAM немає. На диску кореня приблизно 18,1 GiB вільно. |
| FINAL STATUS | PARTIAL — 01G.4.4 IMPLEMENTED / READY FOR ACCEPTANCE. Приймання за власником. |

Команди та параметри наведено в [WEB_NAVIGATION_CACHE.md](WEB_NAVIGATION_CACHE.md). Кеш розміщується в cache/browser від кореня NOMAD. URL із query не зберігаються. Для відповіді no-store, private, no-cache, Set-Cookie або Vary запис не створюється. Недостатній простір не перешкоджає поверненню отриманої сторінки.

Змінено NomadConfig.cs, WebContracts.cs, WebHttpTransport.cs, WebTransport.cs, WebModule.cs, ToolBrokerService.cs, WebTools.cs, ToolPermissionPolicy.cs, ToolContracts.cs і WebTests.cs. Додано WebPageCache.cs, WebNavigation.cs та WebNavigationCacheTests.cs. Копії попередніх файлів лежать у .tmp-01g4-browser-4/pre/. Робочу БД, знання, моделі та файли конфігурації не змінено.

## 01G.4.3 — HTML Extraction Engine

- Чинний `WebTextExtractor` розширено статичним аналізом тегів та атрибутів. Код відокремлено в `WebTextExtractor.cs` і підключено до `GuardedWebFetcher`.
- Вилучаються видимий текст, заголовки h1–h6, абзаци, списки, базові рядки таблиць і HTML entities. Script, style, noscript, template, коментарі та вміст head виключаються з основного тексту.
- Метадані містять назву, опис, мову, автора, дату публікації, canonical URL та Open Graph за наявності. Відносні посилання розв’язуються від кінцевого URL. Дублікати й непідтримувані схеми відкидаються.
- Межі включають 100 000 символів тексту, 200 посилань, 200 заголовків та обмеження глибини. Обрізання позначається в результаті. HEAD обходить екстрактор. Запити до ресурсів сторінки не виконуються.
- Ознака потреби JavaScript є евристичною. Аналізатор підтримує поширений пошкоджений HTML, без повної реалізації алгоритму HTML5 або обчислення CSS. Видимість за класами зовнішніх стилів визначити неможливо.
- Змінено `WebContracts.cs` та `WebTransport.cs`. Додано `WebTextExtractor.cs` і `WebHtmlExtractionTests.cs`. Залежностей не додано.

## Перевірки 01G.4.3

```powershell
& '.\.tmp-01g2\dotnet\dotnet.exe' build '.\Nomad.slnx' -c Release --no-restore
& '.\.tmp-01g2\dotnet\dotnet.exe' test '.\tests\Nomad.Tests\Nomad.Tests.csproj' -c Release --no-build --no-restore --filter 'FullyQualifiedName~Web'
```

Release build успішний, 0 попереджень і 0 помилок, 4,97 с. Вебтести 234/234 PASS, 0 FAIL, 0 SKIP, 1 хв 12 с. Нові тести екстрактора 10/10. Журнали — `.tmp-01g4-browser-3/build-final.log`, `web-tests.log` і `extraction-tests.log` у тому ж каталозі.

Перевірено перенаправлення, відносні та небезпечні URL, метадані, пошкоджений HTML, ліміти, HEAD і Brave. Зовнішня мережа не використовувалася. Live HTTPS залишається NOT VERIFIED. Робочу БД, базу знань, моделі, конфігурацію та portable-збірку не змінено.

Копії змінених наявних файлів — `.tmp-01g4-browser-3/pre/`. Нові файли — `src/Nomad.Chat/Web/WebTextExtractor.cs` та `tests/Nomad.Tests/WebHtmlExtractionTests.cs`.

## Перевірки 01G.4.2

```powershell
& '.\.tmp-01g2\dotnet\dotnet.exe' build '.\Nomad.slnx' -c Release --no-restore
& '.\.tmp-01g2\dotnet\dotnet.exe' test '.\tests\Nomad.Tests\Nomad.Tests.csproj' -c Release --no-restore --filter 'FullyQualifiedName~Web'
```

Release build успішний, 0 попереджень і 0 помилок, 8,31 с. Вебтести **224/224**, 0 пропущених, 1 хв 14 с. Журнали — `.tmp-01g4-browser-2/build-final.log` і `.tmp-01g4-browser-2/web-tests-final.log`.

Перевірено локальний HTTP-сервер, HEAD без тіла, перенаправлення, статуси помилок, блокування адрес, дозвіл до DNS, тайм-аут, скасування, ліміти й тести Brave. Зовнішні запити не виконувалися. **Live HTTPS — NOT VERIFIED.**

Копії змінених файлів — `.tmp-01g4-browser-2/pre/`. Новий тестовий файл — `tests/Nomad.Tests/WebHeadTransportTests.cs`. Робочу БД, знання, конфігурацію та моделі не змінено.

## Перевірки 01G.4.1

Команда з кореня NOMAD

```powershell
& '.\.tmp-01g2\dotnet\dotnet.exe' test '.\tests\Nomad.Tests\Nomad.Tests.csproj' -c Release --no-restore --filter 'FullyQualifiedName~Web'
```

Результат **208/208**, 0 пропущених. Журнал — `.tmp-01g4-browser-1/web-tests.log`. Тести використовують підмінні DNS/транспорт та локальні loopback fixtures наявного HTTP-тесту. Зовнішні сайти не перевірялися. **Live HTTPS — NOT VERIFIED.**

## Наступний етап

ADVANCED-01G.5 — браузерні сесії та розширена навігація. Етап не розпочато. Portable-збірку, конфігурацію, моделі та робочу БД не змінено.

## Відкат

Для відкату 01G.4.2 копії наявних файлів лежать у `.tmp-01g4-browser-2/pre/` зі збереженням відносних шляхів. Новий тестовий файл — `tests/Nomad.Tests/WebHeadTransportTests.cs`. Копії 01G.4.1 залишаються в `.tmp-01g4-browser-1/pre/`. Зупиніть NOMAD і збережіть пізніші власні зміни перед відновленням.

Для відкату 01G.4.3 використайте `.tmp-01g4-browser-3/pre/` та врахуйте нові файли цього підетапу.
