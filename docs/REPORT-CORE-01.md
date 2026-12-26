# NOMAD ВІ 2.1 — CORE-01: звіт про виконання

**Ревізія:** `CORE-01` (`R02_CORE`), етап `CORE` · версія `2.1.0`
**Дата:** 2026-12-18 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Старий проєкт:** `D:\NOMAD AI CHAT\NOMAD AI\` — read-only, CORE-01 його не змінював (0 змін під час перевірочного прогону; див. §3, сценарій 20).
**Попередні звіти:** MINIMAL-01 — `docs/REPORT-MINIMAL-01.md`, `docs/TEST_RESULTS-MINIMAL-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`; FOUNDATION-01 — `docs/REPORT-FOUNDATION-01.md`, `docs/TEST_RESULTS-FOUNDATION-01.md`.

---

## 1. IMPLEMENTED — що реалізовано

CORE-01 розвинув наявний Chat Core NOMAD (MINIMAL-01), не переписуючи FOUNDATION і не змінюючи схему БД (**v2**). Нових залежностей, фреймворків, зовнішніх бібліотек або CDN немає.

### C1. Chat Core і базові наміри
- `ChatService` — єдина логіка обробки повідомлень для WEB, CLI й API: визначення мови, команди, наміри, пошук у базі знань, формування контексту, межа виклику LLM, формування та збереження відповіді (`SendAsync`, `BuildResult`).
- Базові наміри без LLM для **uk / ru / en**: `greeting`, `farewell`, `thanks`, `confirm`, `negate`, `help`, `capabilities`, `status`, `clarify`, `repeat`, `language_switch`, `knowledge_search`, `unknown`. Відповіді короткі й природні, локалізовані (`ChatTexts`).
- Невідоме питання → чесна відповідь «не знаю» без вигадування фактів (у трьох мовах); `repeat` повторює попередню відповідь асистента в межах розмови.
- Команди: `/help`, `/info`, `/status`, `/capabilities`, `/new`, `/history`, `/open <id|№>`, `/search <текст>`, `/lang`, `/clear`, `/docs`, `/translate`, `/memory`, `/import` (CLI), `/exit`.
- Метадані відповіді (`meta`): `mode` (`base`/`command`/`llm`), `intent`, `query`, `llmStatus`, `contextEstimatedTokens`, `contextMessages`, `sources`, `warning`; джерела відокремлені від власної базової відповіді.

### C2. Контекст розмови
- `ContextBuilder` формує активний контекст із повної історії з урахуванням `context_cleared_at`; повна історія завжди зберігається в БД.
- Ліміт `maxHistoryTokens = 2048` збережено. Одиниця — **умовні токени** `(chars + 3) / 4 + 4` на повідомлення; це не точний підрахунок, що прямо задокументовано в `ContextBuilder.UnitNote` (`contextUnitNote` в API/налаштуваннях).
- Короткі уточнення та повторні запитання (`А детальніше?`, `Повтори`) спираються на попередній запит/контекст поточної розмови; після `/clear` активний контекст починається заново, і чат не вдає, що пам'ятає старі деталі.
- `/clear` не видаляє повну історію: встановлюється лише `contextClearedAt`.

### C3. Історія та розмови
- Автоматична назва з першого змістовного повідомлення (до 60 символів, довші — з `…`); порожня розмова отримує локалізовану назву «Нова розмова».
- Перейменування `PATCH /api/conversations/{id}`: обрізання пробілів, відмова на порожній назві (400 `NOMAD_VALIDATION_FAILED`), обмеження 120 символів.
- Відкриття розмови повертає повну історію повідомлень; видалення каскадно прибирає повідомлення; після видалення `GET` → 404 `NOMAD_CHAT_CONVERSATION_NOT_FOUND`.
- Захист від дублювання повторної відправки (`clientMessageId`, `duplicate=true`, однаковий id повідомлення, кількість не змінюється).
- Історія не видаляється автоматично за віком чи кількістю; WEB, CLI й API працюють зі спільним сховищем SQLite.

### C4. Локальна база знань
- Пошук FTS5 (`unicode61 remove_diacritics 2`): слова, фрази в лапках, каскад `AND → OR → LIKE`, повторне ранжування (покриття термінів, бонус за фразу, `bm25()`), відсікання випадкових однослівних збігів, сніпети з підсвіткою термінів.
- Результат містить назву документа, сніпет, мову й **походження** (`SYSTEM` / `USER` / `UNVERIFIED`); якщо нічого не знайдено — чесне повідомлення «нічого не знайдено».
- 21 вбудований `SYSTEM`-документ (7 тем × uk/ru/en) засівається ідемпотентно; імпорт `.txt`/`.md` (USER/UNVERIFIED) з перевіркою типу, порожнечі, UTF-8, розміру (≤ 1 МіБ), забороненим `origin=SYSTEM` для користувача; чанки, SHA-256, розмір, мова; видалення прибирає чанки й FTS.
- `UNVERIFIED` ніколи не подається як `SYSTEM`: у відповіді чату є явне маркування «неперевірений матеріал (UNVERIFIED)» і `meta.warning = "unverified_sources"`; у WEB — окремий бейдж/попередження.
- Текст документів проходить `PromptGuard`, не стає системною інструкцією й не виконується.

### C5. WEB CHAT
- `web/index.html` — автономний SPA без зовнішніх запитів/CDN; рендеринг лише через `textContent` (без `innerHTML`).
- Вкладки **Чат / Знання / Пам'ять / Система**; сайдбар розмов з активною розмовою, створенням, перейменуванням (✎) і видаленням (× із підтвердженням); відкриття попередніх розмов.
- Повідомлення з роллю, часом, мовою, режимом/наміром; джерела з бейджем походження й сніпетом; попередження для `UNVERIFIED`; банер помилок.
- Окремі селектори «Мова інтерфейсу» (`uiLanguage`) і «Мова відповідей» (`responseLanguage`); індикатор стану (опитування `/health`); пошук/імпорт/перегляд/видалення документів; чернетки пам'яті; таблиця стану компонентів і каталог можливостей із `/api/info`.
- Enter — надіслати, Shift+Enter — новий рядок; адаптивні `@media` для мобільних розмірів; довгі повідомлення переносяться.
- Авторизація без змін: `GET /` видає HttpOnly-cookie `nomad_session` (`SameSite=Strict`, не дорівнює `api.authToken`); змінювальні cookie-запити перевіряються на `Origin`/`Sec-Fetch-Site`.

### C6. Мовна система
- `uiLanguage` (`uk`/`ru`/`en`, типово `uk`) та `responseLanguage` (`auto`/`uk`/`ru`/`en`) — окремі параметри, що зберігаються в `chat_settings` і переживають перезапуск.
- Автовизначення мови повідомлення (`LanguageDetector`): uk/ru/en, обробка змішаних текстів; для неоднозначних кириличних слів у режимі `auto` перевага надається мові поточної розмови (напр., «Статус», «Повтори» в російській розмові → російська).
- Природне прохання змінити мову («говори українською», «переключись на русский», «switch to english») → намір `language_switch`, збереження `responseLanguage` і підтвердження новою мовою.
- Ручна мова відповіді має приоритет над автовизначенням; `/lang` працює як раніше.
- `/translate` залишається чесним `NOT CONFIGURED` (`available=false`, без словникової підміни).

### C7. INFO та STATUS
- Каталог можливостей: **25** записів із групами, локалізованими назвами/описами (uk/ru/en, `GET /api/capabilities?lang=`), статусами `TESTED`, `IMPLEMENTED`, `FOUNDATION ONLY`, `PLANNED`, `DEFERRED`, `NOT CONFIGURED`, `NOT IMPLEMENTED`; заплановане не показується як готове.
- `/status` і `/api/info` — **14** компонентів із реальними станами (`core/config/logging/sqlite/resources/api/chat/web/cli/knowledge = READY`, `memory = READY (DRAFTS)`, `ai = FOUNDATION ONLY`, `translation = NOT CONFIGURED`, `llm = NOT CONFIGURED`), описами й залежностями; без фіктивних метрик.
- `/info`, `/status`, `/capabilities` у чаті, WEB-вкладка «Система» й API узгоджені між собою.

### C8. Підготовка до майбутніх LLM
- `Nomad.Ai`: `AiMode` (`AUTO`/`BASIC`/`MANUAL`), `AiComponentInfo`, `IAiOrchestrator`, `LlmMessage`, `LlmRequest`, `LlmResponse`, `ILlmProvider` (`Id`, `IsConfigured`, `Status`, `StatusDetail`, `CompleteAsync`), `NullLlmProvider`.
- `ITranslator`, `TranslationRequest`, `TranslationResult`, `NotConfiguredTranslator` — переклад без налаштованого провайдера повертає `NOT CONFIGURED`.
- `AiModule`: `LlmProviders` — список провайдерів (точка розширення для кількох), активний провайдер — перший налаштований, інакше перший (`NullLlmProvider`); `Translator`; статус `FOUNDATION ONLY`.
- `ChatService` розділяє обробку повідомлення, формування контексту, вибір режиму, виклик провайдера, обробку результату й збереження відповіді; залежить лише від інтерфейсів. Без LLM працює базовий режим; жодних моделей, менеджера моделей чи AI Router не додано.

### Збереження фундаменту
- Схема БД — **v2**, без нових міграцій; файли БД/WAL/SHM не видалялися. Міграція v1→v2 і бекап `data/backups/nomad-pre-migration-v1-20261218-003806.db` з MINIMAL-01 збережені.
- API-авторизацію, CSRF, `PathGuard`, `PromptGuard`, `SecretRedactor`, loopback-only (`127.0.0.1:8420`) і ресурсні ліміти (`cpuLimitPercent=50` через Windows Job Object, `ramReservePercent=20`, `diskReserveGb=10`, `LOW_RESOURCE`) збережено.

---

## 2. TESTED — що перевірялося

- **Збірка:** `dotnet build Nomad.slnx -c Release` (портативний .NET SDK 10.0.405, офлайн) → **0 попереджень, 0 помилок**.
- **xUnit:** `dotnet test tests/Nomad.Tests -c Release --no-build` → **28/28** (RootDiscovery 4, Config 7, Database 4, Security 4, ApiIntegration 1, MinimalChat 8; 0 пропущено).
- **Portable publish:** `powershell -File tools\build-portable.ps1 -Runtime win-x64 -Output app` → `app/` з 348 файлів (113 411 309 байт), `app/nomad.exe` від 2026-12-18 09:54:54, новіший за всі змінені джерела (остання зміна коду 09:54:16).
- **Живе приймання (реальний `app/nomad.exe`, CWD `C:\Windows`, `NOMAD_NO_BROWSER=1`, loopback 8420):**
  - **Цикл 1 (09:50–09:52):** виявлено 9 розбіжностей — 3 реальні (неоднозначні російські слова «Список команд», «Статус», «Повтори» в російській розмові в режимі `auto` отримували українську відповідь) і 6 помилок очікувань перевірочного скрипта (не продукту). Реальну слабкість виправлено в `LanguageSupport.cs` + `ChatService.cs`, скрипт виправлено/доповнено, `app/` перепубліковано.
  - **Цикл 2 (09:55):** **141/141 PASS** — усі 20 приймальних сценаріїв, API/авторизація/CSRF, мови uk/ru/en, наміри, контекст, `/clear`, KB (імпорт/пошук/ранжування/походження/відмови), пам'ять, `/status` `/info` та каталог, ресурси, CLI, рестарт, спільна історія WEB↔CLI, прибирання, цілісність БД, відсутність витоку токена, незмінність старого проєкту. Деталі — `docs/TEST_RESULTS.md`.
- **Реальний браузер (Chromium у застосунку, той самий portable-білд):** відкрито `http://127.0.0.1:8420/` — 0 помилок консолі; надіслано «Привіт» → відповідь-вітання, розмова «Привіт», 2 повідомлення; вкладки Чат/Знання/Пам'ять/Система перемикаються, «Система» показує `FOUNDATION ONLY` і `NOT CONFIGURED`; перемикання мови інтерфейсу en↔uk працює й зберігається; тестову розмову видалено через API, налаштування повернуто на `uk/auto`.
- **CLI:** інтерактивна сесія через pipe з `C:\Windows` (вітання, `/search NOMAD`, `/status`, `/help`, `/exit`) — exit 0, без помилок; одноразові `status`/`info` з `C:\Windows` показують `CORE-01`/`CORE`/`2.1.0`; спільна історія WEB↔CLI перевірена (`/open <id>` показує дані, доповнені через API).
- **Цілісність і прибирання:** після перевірок і видалення тестових артефактів — схема 2, `PRAGMA integrity_check = ok`, `foreign_key_check` порожній, 0 розмов/повідомлень/чернеток, 21 `SYSTEM`-документ, 21 чанк, 21 рядок FTS, налаштування `uk/auto`; порт 8420 вільний, процесів `nomad` немає.
- **Безпека:** скан на токен у `data/logs`, `web`, `app`, `docs` — 0 збігів (сам токен ніде не друкувався); 401 без токена/сесії, query-токен ігнорується, cookie ≠ токен, чужий `Origin` → 401.
- **Старий проєкт:** під час прогону 0 змінених файлів (22 171 файл до/після; продукт-каталоги `src/tests/web/tools/config/docs/dist/engines` не змінювалися з 2026-12-17 13:56:34). Найновіші зовнішні артефакти (`NOMAD_ACTIVITY_LOG.jsonl`, `data/profiles/*`, 2026-12-18 08:55) створені не CORE-01 і не змінювалися під час перевірки.

---

## 3. PASS — приймальні сценарії (20/20)

| # | Сценарій | Статус | Доказ |
|---|---|---|---|
| 1 | Запуск без LLM та інтернету | **PASS** | `app/nomad.exe serve` з `C:\Windows`; `llm`/`translation` = `NOT CONFIGURED`, `chat` = `READY`, базові відповіді працюють; зовнішніх з'єднань немає |
| 2 | WEB CHAT відкривається | **PASS** | `GET /` 200 (67 464 байти), реальний браузер: 0 помилок консолі, інтерфейс працює |
| 3 | CLI CHAT працює | **PASS** | інтерактивна piper-сесія exit 0; `status`/`info` exit 0; `/open` показує історію |
| 4 | Спільна історія WEB і CLI | **PASS** | розмова CLI видима й доповнювана через API (4 повідомлення), `/open` показує оновлений вміст |
| 5 | Створення, перейменування, відкриття, видалення розмов | **PASS** | API/тести/WEB-хуки: створення, PATCH (trim, 120, відмова на порожню), GET історії, DELETE → 404 `NOMAD_CHAT_CONVERSATION_NOT_FOUND`; браузер: створення й відкриття |
| 6 | Історія зберігається після перезапуску | **PASS** | стоп/рестарт: розмова з 24 повідомленнями й перейменованою назвою збереглася; налаштування en/en збереглися |
| 7 | Базові наміри трьома мовами | **PASS** | uk/ru/en: greeting, farewell, thanks, confirm, negate, help, capabilities, status, clarify, repeat, unknown; `language_switch` |
| 8 | Невідомі питання не вигадують факти | **PASS** | `unknown` → чесна відповідь «не знаю»/«не выдумываю»/«do not invent» у трьох мовах, без фактів |
| 9 | Контекст розмови використовується коректно | **PASS** | follow-up «А детальніше?» успадковує попередній запит; ліміт 2048 (estimated 2025, 18 із 23 активних); після `/clear` старий контекст не підмішується |
| 10 | `/clear` не знищує повну історію | **PASS** | до/після `/clear` 10 повідомлень збережені; `contextClearedAt` встановлено; подальший чат працює (12 повідомлень) |
| 11 | Пошук у базі знань релевантний | **PASS** | SYSTEM-пошук, USER-документ за словами й фразою, ранжування за фразою, порожній результат із повідомленням, `/search NOMAD` |
| 12 | Джерела та походження відображаються правильно | **PASS** | `sources` з title/origin/snippet; WEB-бейджі; SYSTEM/USER/UNVERIFIED розрізняються |
| 13 | UNVERIFIED не подається як SYSTEM | **PASS** | відповідь містить «неперевірений матеріал (UNVERIFIED)», `meta.warning=unverified_sources`, без мітки SYSTEM |
| 14 | Налаштування мов зберігаються | **PASS** | `uiLanguage`/`responseLanguage` окремі; en/en пережили рестарт і вплинули на відповідь; повернуто uk/auto; валідація 400 |
| 15 | `/status` та `/info` показують реальні стани | **PASS** | 14 компонентів, 25 можливостей, `CORE-01`/`CORE`/`2.1.0`/schema 2; `FOUNDATION ONLY`/`NOT CONFIGURED`/`PLANNED` чесно; локалізація `?lang=en`; `/info` і `/status` у чаті |
| 16 | API-авторизація працює | **PASS** | `/health` 200 без авторизації; `/status` і `/api/*` → 401 `NOMAD_API_UNAUTHORIZED`; токен у query ігнорується; cookie+CSRF; чужий Origin → 401 |
| 17 | Перевірка БД без пошкоджень | **PASS** | `integrity_check=ok`, `foreign_key_check` порожній, 0 сиріт, схема 2, чистий базовий стан після прибирання |
| 18 | Портативний запуск не залежить від CWD | **PASS** | запуск `app\nomad.exe` з `C:\Windows`: корінь знайдено через маркер `nomad.root` (`D:\NOMAD AI CHAT\NOMAD`), `WEB CHAT: http://127.0.0.1:8420/` |
| 19 | Ресурсні обмеження збережені | **PASS** | CPU 50% Job Object активний (`enforced=true`), RAM-резерв 20%, диск 10 GiB, `LOW_RESOURCE` |
| 20 | Старий проєкт не змінений | **PASS** | під час прогону 0 змінених файлів; продукт-каталоги старого проєкту не змінювалися з 2026-12-17 13:56:34; зовнішні артефакти активності (`NOMAD_ACTIVITY_LOG.jsonl`, `data/profiles/*`) не створювалися CORE-01 |

---

## 4. PARTIAL

- **Точний підрахунок токенів** — використовуються умовні токени `(chars+3)/4+4`; це дозволено CORE-01 і задокументовано в `UnitNote` (`BACKLOG.md` BL-19).
- **Морфологія/стемінг FTS5** — пошук без стемінгу, частково компенсований `unicode61` і каскадом `OR/LIKE`; векторний/RAG поза обсягом (`BACKLOG.md` BL-20).
- **Автовідкриття браузера лаунчером** — реалізовано, але у перевірках вимкнено `NOMAD_NO_BROWSER=1`; сам WEB CHAT перевірено в реальному браузері вручну (`BACKLOG.md` BL-21).

## 5. NOT IMPLEMENTED (поза обсягом CORE-01)

Довготривала пам'ять і особистість NOMAD, локальні LLM і менеджер моделей, AI Router, голос/STT/TTS, генерація зображень, керування ПК, автономні агенти й виконання команд ОС через LLM, мобільний клієнт, IoT/LoRa, LAN-сервер, хмарна синхронізація, PDF/DOCX/EPUB/FB2, архіви/медіатека, ігровий модуль, автооновлення, векторна БД/RAG. У каталозі можливостей вони позначені `PLANNED`, `DEFERRED` або `NOT IMPLEMENTED` і не подаються як готові.

## 6. NOT CONFIGURED

- **LLM Provider** — `ILlmProvider`/`AiModule` готові, активний провайдер `NullLlmProvider`; статус `NOT CONFIGURED`.
- **Переклад** — `ITranslator`/`NotConfiguredTranslator`; `/translate` і `POST /api/translate` повертають `NOT CONFIGURED`, `available=false`, без словникової підміни.

## 7. BLOCKED

Немає.

---

## 8. Ключові технічні рішення та причини

1. **Схема БД v2 без змін.** У CORE-01 не було практичної потреби змінювати схему; наявні таблиці (`conversations`, `messages`, `chat_settings`, `kb_documents`, `kb_chunks`, `kb_fts`, `memory_drafts`) уже містять потрібні поля, тож збережено сумісність і бекап.
2. **FTS5 замість нової інфраструктури.** Пошук і ранжування розвинуто на наявному `kb_fts` (`unicode61`, `bm25`, AND→OR→LIKE, повторне ранжування) без нових залежностей і без векторної БД.
3. **Мова в режимі `auto`.** Для неоднозначних кириличних слів перевага надається мові поточної розмови; це прибирає змішування uk/ru, не ламаючи українську як типову для нових розмов.
4. **Окремі `uiLanguage` і `responseLanguage`.** Мова інтерфейсу й мова відповідей — різні параметри; ручна мова відповіді має приоритет, `auto` визначає за повідомленням/розмовою.
5. **Чесність замість імітації.** Невідоме питання → «не знаю»; `UNVERIFIED` явно маркується; `PLANNED`/`NOT CONFIGURED`/`FOUNDATION ONLY` не маскуються під готові функції.
6. **Межа LLM.** `ChatService` залежить від `ILlmProvider`/`ITranslator`; `AiModule` містить список провайдерів і активний вибір, тож майбутні моделі підключаються без перебудови Chat Core.
7. **Версія.** `VERSION.txt` залишено `2.1.0` (на нього спираються тести й сумісність); ревізію `CORE-01` та етап `CORE` визначено в `Directory.Build.props` і `NomadInfo.cs`.

---

## 9. Як запускати

```
Start.bat                  # Windows: NOMAD CHAT (CLI + локальний API + WEB CHAT)
Start.bat serve            # лише API + WEB CHAT: http://127.0.0.1:8420/
Start.bat status           # одноразовий статус компонентів
Start.bat help             # довідка
Start-Dev.bat              # dev-режим (потрібен .NET 10 SDK або NOMAD_DOTNET)
./start.sh                 # Linux (потрібен app/nomad, зібраний tools/build-portable.sh)
```

- Дані: `data/nomad.db` (схема v2), `data/logs/`, `data/backups/`; локальний токен — `config/nomad.local.json` (не входить у portable-пакет, у `.gitignore`).
- Вимкнути браузер: `set NOMAD_NO_BROWSER=1`.
- Portable-збірка: `app/` (self-contained win-x64, 348 файлів, ≈108 МіБ).

---

## 10. Змінені файли

Повний перелік — `docs/MODIFIED_FILES.md`. Коротко: змінено 20 файлів коду/тестів/білда/`web/index.html` (зокрема `src/Nomad.Chat/*`, `src/Nomad.Ai/AiContracts.cs`, `src/Nomad.Api/{Contracts,NomadApiHost,NomadApplication}.cs`, `src/Nomad.Cli/Program.cs`, `src/Nomad.Core/NomadInfo.cs`, `Directory.Build.props`, `tests/Nomad.Tests/{ApiIntegrationTests,MinimalChatTests}.cs`) і 7 файлів документації/backlog; створено 3 архівні копії документів MINIMAL-01 (`docs/REPORT-MINIMAL-01.md`, `docs/TEST_RESULTS-MINIMAL-01.md`, `docs/MODIFIED_FILES-MINIMAL-01.md`); тимчасовий каталог `_verify_core01/` видалено. `VERSION.txt`, лаунчери, `tools/*`, `config/nomad.json`, `nomad.root`, `Nomad.slnx` не змінювалися.

**Готовність:** CORE-01 завершено; критичних блокерів немає; некритичні залишкові питання — у `BACKLOG.md`. Наступний етап можна планувати після рішення власника щодо обсягу (LLM-провайдер/переклад або інші напрями з BACKLOG).

---

## 11. Продовження та фіналізація (11:20–11:30)

Сеанс після Циклу 2 перервався до оновлення журналів; у продовженні (DEV-116) виконано без зміни коду:

- перевірено доступ до `D:\NOMAD AI CHAT\NOMAD\` і стан: `app/nomad.exe` (09:54:54) новіший за всі джерела; БД — схема 2, `integrity_check=ok`, чистий базовий стан (0 розмов, 21 `SYSTEM`-документ, `uk/auto`);
- контрольний запуск `app/nomad.exe serve` із temp-каталогу → `/health` 200 (`2.1.0`, `CORE-01`); API-smoke: `/api/info` (25 можливостей, 14 компонентів), `/api/settings`, чат uk/en/ru, пошук KB, невідомий запит, перейменування/видалення розмови (404 після), `/status` — усе коректно, тестову розмову видалено;
- оновлено `docs/NOMAD_DEV_LOG.md`, `docs/ERRORS-DEV.md` (DEV-113…DEV-116), `docs/ERRORS.md`, `BACKLOG.md`, `docs/TEST_RESULTS.md`; видалено `_verify_core01/`;
- повторна збірка/аудит не виконувалися (правило двох циклів; код і `app/` не змінювалися).

**Підсумок:** усі результати §12 наявні; `VERSION.txt` свідомо `2.1.0` (ревізія `CORE-01` — у `Directory.Build.props`, `NomadInfo.cs`, `/health`, `/status`).
