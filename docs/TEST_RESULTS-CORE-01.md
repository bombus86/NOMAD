# NOMAD ВІ 2.1 — CORE-01: результати перевірок

**Дата:** 2026-12-18 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Ревізія:** `CORE-01` (`R02_CORE`), етап `CORE`, версія `2.1.0`
**Середовище:** Windows 10 (10.0.19045) x64, 4 логічних ядра, 7,8 ГБ RAM, том `D:\` 26,45 ГБ вільно.
**Інструменти:** портативний .NET SDK 10.0.405 (runtime 10.0.16) зі старого проєкту (read-only, у старий проєкт нічого не записувалося); Python 3.11 (stdlib) для тимчасового перевірочного скрипта в `_verify_core01\` (видалений після перевірок); вбудований Chromium OpenCode для ручного smoke WEB CHAT.
**Правило:** максимум два цикли перевірки; некритичні залишки — в `BACKLOG.md`.
**Попередні результати:** MINIMAL-01 — `docs/TEST_RESULTS-MINIMAL-01.md`; FOUNDATION-01 — `docs/TEST_RESULTS-FOUNDATION-01.md`.

---

## Цикл 1 (09:50–09:52) — перший живий прогін

### 1. Збірка, тести, portable

| Крок | Команда | Результат |
|---|---|---|
| Build | `dotnet build Nomad.slnx -c Release --nologo` | ✅ 0 попереджень, 0 помилок |
| Tests | `dotnet test tests\Nomad.Tests -c Release --no-build --nologo` | ✅ **28/28** |
| Publish | `tools\build-portable.ps1 -Runtime win-x64 -Output app` | ✅ `app/` оновлено |

Під час підготовки CORE-01 виправлено залишки ревізії MINIMAL-01 у контрактах/коментарях/тестах (етап `CORE`, `CORE-01`) — див. `docs/ERRORS-DEV.md` DEV-113.

### 2. Живий прогін `app\nomad.exe`

Скрипт `_verify_core01\verify.py` (Python stdlib) запускав реальний `app\nomad.exe serve` з робочим каталогом `C:\Windows` (`NOMAD_NO_BROWSER=1`), працював через `http://127.0.0.1:8420`, виконував CLI через pipe, перевіряв рестарт, спільну історію, прибирання й цілісність БД. Токен читався з `config/nomad.local.json` і ніде не друкувався.

**Результат першого прогону: 9 розбіжностей.**

| Тип | Кількість | Суть | Дія |
|---|---|---|---|
| Реальна слабкість продукту | 3 | У російській розмові в режимі `auto` неоднозначні кириличні слова «Список команд», «Статус», «Повтори» визначалися як українська → відповідь українською | Виправлено `LanguageSupport.Detect(text, ambiguousFallback)` + `ChatService` (мова поточної розмови як fallback у `auto`); DEV-114 |
| Помилки очікувань скрипта (не продукту) | 6 | Застарілі очікування: селектор `id="tabChat"` замість `data-tab="chat"`, регістр `HttpOnly` у cookie-jar, код `NOMAD_CONVERSATION_NOT_FOUND` замість `NOMAD_CHAT_CONVERSATION_NOT_FOUND`, кількість активних повідомлень у контексті (23 до збереження відповіді), 24 можливості замість 25, перевірка mtime старого проєкту без урахування зовнішніх артефактів активності | Скрипт виправлено/доповнено (додано окремі перевірки повної історії та продукт-каталогів старого проєкту); DEV-115 |

Після виправлення продукту: `dotnet build` → 0/0, `dotnet test` → **28/28**, `app/` перепубліковано (09:54:54), усі джерела старіші за `app/nomad.exe`.

---

## Цикл 2 (09:55) — фінальний приймальний прогін

### 1. Збірка й тести

| Перевірка | Результат |
|---|---|
| `dotnet build Nomad.slnx -c Release --nologo` | ✅ 0 попереджень, 0 помилок |
| `dotnet test tests\Nomad.Tests -c Release --no-build --nologo` | ✅ **28/28** (0 не пройдено, 0 пропущено) |

Покриття класів: `RootDiscoveryTests` (4), `ConfigTests` (7), `DatabaseTests` (4), `SecurityTests` (4), `ApiIntegrationTests` (1), `MinimalChatTests` (8 — розширені під CORE-01: авторизація/сесія/CSRF; чат/наміри/ідемпотентність/рестарт; команди; мови й перемикання; контекст 2048; KB/пошук/походження/відмови; чернетки пам'яті; каталог можливостей/статуси).

### 2. Живий приймальний прогін `_verify_core01\verify.py` — **141/141 PASS**

Запуск: `$env:PYTHONIOENCODING='utf-8'; python -X utf8 _verify_core01\verify.py` з кореня проєкту; сервер — `app\nomad.exe serve`, CWD `C:\Windows`, `NOMAD_NO_BROWSER=1`, лише `127.0.0.1:8420`. Результат збережено в `_verify_core01\result.json` (тимчасовий, видалено після фіксації тут).

| Група | Перевірок | Ключові перевірки (усі PASS) |
|---|---|---|
| База до старту | 2 | `base-db-schema` (схема 2, `integrity_check=ok`, 0 розмов/повідомлень/чернеток, 21 SYSTEM-документ/21 чанк/21 FTS, `uk/auto`), `base-port-free` |
| Портативний старт і корінь | 6 | `srv-start`, `srv-root-cwd` (корінь знайдено через маркер із CWD `C:\Windows`), `srv-token-not-stdout`, `srv-loopback-only` (лише 127.0.0.1) |
| Health / авторизація / статус | 7 | `health-open`, `health-revision` (`CORE-01`, `2.1.0`), `auth-401` (усі захищені маршрути → 401 `NOMAD_API_UNAUTHORIZED`), `auth-query-token-ignored`, `status-token`, `status-identity`, `status-components` (реальні стани) |
| WEB і CSRF | 8 | `web-open` (200, 67 464 Б), `web-ui-features` (вкладки, rename/delete, i18n, viewport, Shift+Enter, `textContent`, без `innerHTML`), `web-no-cdn`, `web-cookie` (HttpOnly, SameSite=Strict, cookie ≠ токен), `web-cookie-api`, `csrf-evil-origin` (401), `csrf-same-origin` (200), `csrf-cleanup-delete` |
| Налаштування | 3 | `settings-default` (`uk/auto/2048`, `contextUnitNote`), `settings-invalid-ui` (`de` → 400), `settings-invalid-resp` (`xx` → 400) |
| Українські наміри | 13 | `uk-greeting` («Привіт» → greeting, title «Привіт», `base`, LLM `NOT CONFIGURED`), `conv-shape`, «Добрий день», `uk-farewell`, `uk-thanks`, `uk-confirm`, `uk-negate`, `uk-help`, `uk-repeat`, `uk-capabilities`, `uk-status-intent`, `uk-clarify`, `uk-unknown` (без вигадок) |
| Російські наміри | 11 | `ru-greeting` (`Привет` → `ru`), `ru-farewell`, `ru-thanks`, `ru-confirm`, `ru-negate`, `ru-help` («Список команд» → російською), `ru-capabilities`, `ru-status` («Статус» → російською), `ru-clarify`, `ru-repeat` («Повтори» → російською), `ru-unknown` |
| Англійські наміри | 11 | `en-greeting` (`Hello` → `en`), `en-farewell`, `en-thanks`, `en-confirm`, `en-negate`, `en-help`, `en-capabilities`, `en-status`, `en-clarify`, `en-repeat`, `en-unknown` |
| Мовні перемикання | 6 | `lang-command` (`/lang en`), `lang-command-persist`, `lang-manual-priority` (ручна `en` переважає текст), `lang-natural-switch` («говори українською» → `language_switch`), `lang-manual-ru` (`PUT responseLanguage=ru`), `lang-auto` (`/lang auto`) |
| Розмови й історія | 9 | `conv-rename` (trim, 200), `conv-open` (24 повідомлення), `conv-rename-empty` (400), `conv-rename-long` (120), `conv-list`, `conv-empty-create` («Нова розмова»), `conv-delete` (DELETE → 404 `NOMAD_CHAT_CONVERSATION_NOT_FOUND`), `idempotency` (дубль не додає повідомлень), `conv-title-truncate` (60 + `…`) |
| Контекст | 2 | `context-limit` (`maxHistoryTokens=2048`, estimated 2025 ≤ 2048, 18 із 23 активних, умовні токени задокументовано), `context-history-stored` (повна історія 24 повідомлення) |
| База знань і походження | 16 | `kb-seed` (21), `kb-import-user` (`.md` → USER, title з імені файлу, чанки/checksum/розмір), `kb-import-second`, `kb-import-unverified` (`.txt` → UNVERIFIED), `kb-search-system` («NOMAD» → SYSTEM), `kb-search-relevant` (USER-документ за словами), `kb-search-phrase` (фраза в лапках), `kb-search-ranking` (фразовий документ перший), `kb-search-none` (0 + «нічого не знайдено»), `kb-search-command` (`/search NOMAD`), `kb-chat-user`, `kb-chat-query-field` (query у `meta`), `kb-followup-context` («А детальніше?» → той самий запит), `kb-unverified` (`unverified_sources`, UNVERIFIED), `kb-unverified-not-system` (без SYSTEM), `kb-system-chat` (SYSTEM-джерела) |
| `/clear` | 4 | `clear-keeps-history` (10 → 10 повідомлень, `contextClearedAt`), `clear-no-old-context` (cue-only follow-up → clarify, 1 активне), `clear-history-still-intact` (12 повідомлень), `clear-chat-continues` (greeting) |
| Валідація KB | 5 | `kb-reject-pdf` (415 `NOMAD_KB_UNSUPPORTED_FORMAT`), `kb-reject-empty` (400 `NOMAD_KB_EMPTY_DOCUMENT`), `kb-reject-encoding` (400 `NOMAD_KB_INVALID_ENCODING`), `kb-reject-system` (400 `NOMAD_VALIDATION_FAILED`), `kb-reject-large` (413 `NOMAD_KB_DOCUMENT_TOO_LARGE`) |
| Пам'ять | 5 | `memory-create` (DRAFT), `memory-approve`, `memory-reject`, `memory-command` (`/memory add`), `memory-list` |
| Переклад | 1 | `translate-not-configured` (`available=false`, статус `NOT CONFIGURED`) |
| Info / каталог | 4 | `info-api` (revision `CORE-01`, stage `CORE`, 25 можливостей, команди), `cap-statuses` (TESTED/NOT CONFIGURED/FOUNDATION ONLY/PLANNED/DEFERRED тощо), `cap-locale` (`?lang=en`), `chat-info-status` (`/info`, `/status` у чаті) |
| Ресурси | 2 | `resources-preserved` (CPU 50%, RAM 20%, диск 10 GiB, `LOW_RESOURCE`), `resources-enforced` (Job Object активний) |
| CLI одноразові | 2 | `cli-oneshot-status`, `cli-oneshot-info` (з `C:\Windows`, exit 0, `CORE-01`/`CORE`/`2.1.0`/`NOT CONFIGURED`) |
| Рестарт і персистентність | 8 | `settings-set-en` (en/en), `srv1-stopped`, `settings-persist`, `settings-persist-behavior` (відповідь англійською після рестарту), `history-persist` (24 повідомлення, перейменована назва), `history-persist-content`, `settings-restored` (uk/auto), `srv2-stopped` |
| CLI-сесія й спільна історія | 7 | `cli-session` (pipe з `C:\Windows`, exit 0), `cli-no-error`, `cli-shared-list`, `cli-shared-messages` (CLI-розмова видима через API), `api-into-cli-conv` (API додає «Дякую»), `srv3-stopped`, `cli-opens-shared` (`/open <id>` показує оновлені 4 повідомлення) |
| Прибирання | 6 | `cleanup-conversations` (10 видалено, 0 лишилось), `delete-gone` (404), `cleanup-docs` (3 тестові видалено, 21 SYSTEM лишилось), `cleanup-memory` (0), `final-settings` (uk/auto), `srv4-stopped` |
| Цілісність, безпека, старий проєкт | 5 | `db-integrity` (`integrity_check=ok`, schema 2, без сиріт/FK-порушень), `db-clean-baseline` (0/0/0, 21 SYSTEM/21/21, uk/auto), `token-no-leak` (0 збігів у `data/logs`, `web`, `app`), `old-project-untouched` (22 171 файл до/після, 0 змінених під час прогону), `old-project-product-dirs` (остання зміна продукт-каталогів старого проєкту 2026-12-17 13:56:34) |
| **Разом** | **141** | **141 PASS, 0 FAIL** |

### 3. Реальний браузер (Chromium, ручний smoke на тому ж `app/`)

| Крок | Результат |
|---|---|
| Відкрити `http://127.0.0.1:8420/` | ✅ title `NOMAD CHAT`, 0 помилок консолі, стан «Система онлайн», порожній список розмов, селектори «Українська» / «Авто» |
| Надіслати «Привіт» (Enter) | ✅ відповідь-вітання українською, назва розмови «Привіт», 2 повідомлення, бейджі `UK` / `базовий режим` / `greeting`, мета «2 повідомлень · Мова відповідей: Авто» |
| Вкладки Знання / Пам'ять / Система / Чат | ✅ перемикаються; «Система» показує `FOUNDATION ONLY` і `NOT CONFIGURED`; повернення в Чат зберігає 2 повідомлення; 0 помилок консолі |
| Перемикання мови інтерфейсу en → uk | ✅ підписи змінилися («Chat» / «2 messages · Response language: Auto»), після повернення — українською; налаштування збереглися на сервері |
| Прибирання після smoke | ✅ розмову `c_06eade5bdeca43a8ad363828ed49c64f` видалено через API; `uiLanguage=uk`, `responseLanguage=auto`; БД повернуто до базового стану (0/0/0, 21 SYSTEM) |

Примітка: автовідкриття браузера лаунчером не перевірялося візуально (`NOMAD_NO_BROWSER=1`); WEB CHAT перевірено у відкритому вручну браузері.

### 4. Фінальний стан після прибирання

| Перевірка | Результат |
|---|---|
| `data/nomad.db` | схема 2; `PRAGMA integrity_check = ok`; `PRAGMA foreign_key_check` порожній; 0 розмов, 0 повідомлень, 0 чернеток; 21 `SYSTEM`-документ, 21 чанк, 21 рядок FTS; `chat_settings`: `uiLanguage=uk`, `responseLanguage=auto` |
| Процеси/порт | процесів `nomad` немає, порт 8420 вільний |
| Runtime-журнал `data/logs/nomad-20261218.log` | лише очікувані `[ERROR]` негативних сценаріїв (усі `recoverable=true`, `severity=Low`): `NOMAD_VALIDATION_FAILED` (мова `de`/`xx`, порожня назва, `origin=SYSTEM`), `NOMAD_KB_UNSUPPORTED_FORMAT` (`.pdf`), `NOMAD_KB_EMPTY_DOCUMENT`, `NOMAD_KB_INVALID_ENCODING`, `NOMAD_KB_DOCUMENT_TOO_LARGE`, `NOMAD_CHAT_CONVERSATION_NOT_FOUND` (GET видаленої розмови). Неочікуваних помилок немає |
| Токен | 0 збігів у `data/logs`, `web`, `app`, `docs` (сам токен не виводився) |
| Тимчасові артефакти | `_verify_core01\` (скрипт, `result.json`, логи сервера, CLI-сесії, pid) видалено після фіксації результатів; тестові дані в БД прибрано |
| Старий проєкт | під час прогону 0 змінених файлів; продукт-каталоги не змінювалися з 2026-12-17 13:56:34 (найновіший — `docs/development-governance/OVERVIEW.md`). Виявлені зовнішні артефакти активності (`NOMAD_ACTIVITY_LOG.jsonl`, `data/profiles/*`) мають mtime 2026-12-18 08:52–08:55, не створені CORE-01 і не змінювалися під час перевірок |

**Підсумок:** CORE-01 — 28/28 unit/integration тестів, 141/141 живих приймальних перевірок, реальний браузерний smoke без помилок, БД цілісна й повернута до чистого базового стану, `app/` актуальна. Некритичні залишкові питання — у `BACKLOG.md`; помилки розробки — `docs/ERRORS-DEV.md`; runtime-помилки — `docs/ERRORS.md`.

---

## Продовження CORE-01 (11:20–11:30) — завершення оформлення й контрольний smoke

Сеанс після Циклу 2 перервався до оновлення журналів і прибирання; код і `app/` не змінювалися (повторна збірка
й повторний аудит не виконувалися — правило двох циклів).

| Крок | Результат |
|---|---|
| Доступ до проєкту й стан | `D:\NOMAD AI CHAT\NOMAD\` доступний; `VERSION.txt` = `2.1.0`, `Directory.Build.props` `CORE-01`; `app/nomad.exe` (09:54:54) новіший за всі джерела; БД: схема 2, `integrity_check=ok`, 0 розмов/повідомлень/чернеток, 21 `SYSTEM`-документ, `uk/auto` |
| Контрольний запуск | `app/nomad.exe serve` із temp-каталогу (не з кореня проєкту), `NOMAD_NO_BROWSER=1`, loopback 8420 → `/health` 200 `{"status":"ok","version":"2.1.0","revision":"CORE-01"}` |
| API-smoke | `/api/info` 200 (25 можливостей, 14 компонентів, `CORE-01`/`CORE`), `/api/settings` (`uk`/`auto`/2048), `/api/chat`: «Привіт» → вітання uk, «Hello» → вітання en, «Статус» → статус мовою розмови, «Спасибі/Дякую» → подяка, невідомий запит → чесна відповідь без фактів; `/api/knowledge/search` «NOMAD» → 5 `SYSTEM`-результатів; `PATCH` перейменування 200; `GET` розмови 200 (8 повідомлень); `DELETE` 200; повторний `GET` → 404; `/status` 200 (`CORE-01`, `CORE`). Тестову розмову видалено, розмов у БД — 0 |
| Прибирання | `_verify_core01/` (тимчасові скрипти, `result.json`, логи, pid) видалено; тимчасові smoke-скрипти поза проєктом видалено; процес `nomad` зупинено, порт 8420 вільний |
| Журнали | Оновлено `docs/NOMAD_DEV_LOG.md` (запис CORE-01), `docs/ERRORS-DEV.md` (DEV-113…DEV-116), `docs/ERRORS.md` (CORE-01), `BACKLOG.md` (прогрес CORE-01, BL-27…BL-28) |
| Старий проєкт | Не змінювався; SDK `tools/prerequisites/dotnet` лише читався (у продовженні не запускався) |

**Підсумок продовження:** усі результати CORE-01 з §12 наявні; `VERSION.txt` свідомо `2.1.0` (ревізія `CORE-01` — у
`Directory.Build.props`/`NomadInfo.cs`/`/health`/`/status`); критичних блокерів немає.
