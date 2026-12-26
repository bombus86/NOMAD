# NOMAD ВІ 2.1 — MINIMAL-01: результати перевірок

**Дата:** 2026-12-18 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Середовище:** Windows 10 (10.0.19045) x64, 4 логічних ядра, 7,8 ГБ RAM, том `D:\` 26,45 ГБ вільно.
**Інструменти:** портативний .NET SDK 10.0.405 (runtime 10.0.16) зі старого проєкту (лише читання/запуск, у старий проєкт нічого не записувалося);
NuGet-кеш `C:\Users\bombu\.nuget\packages` (офлайн); Python 3.13 для перевірочних скриптів поза проєктом (видалені після перевірок).
**Правило:** максимум два цикли перевірки; виправляти або переносити в `BACKLOG.md`.
**Попередні результати:** FOUNDATION-01 — `docs/TEST_RESULTS-FOUNDATION-01.md`.

---

## Цикл 1 (розробка й перший прогін)

### 1. Збірка

| Крок | Команда | Результат |
|---|---|---|
| Спроба 1 | `dotnet build Nomad.slnx -c Release` | ❌ CS8076/CS8361/CS1003 у `ChatTexts.cs` (тернарний оператор безпосередньо в інтерполяції) → виправлено (DEV-101) |
| Спроба 2 | `dotnet build Nomad.slnx -c Release` | ❌ CS0234 `Nomad.Ai` не знайдено в `Nomad.Chat` → додано `ProjectReference` (DEV-102) |
| Спроба 3 | `dotnet build Nomad.slnx -c Release` | ❌ CS1061 `AiComponentInfo` не має `Translator` → `_app.Ai.Translator` (DEV-103) |
| Спроба 4 | `dotnet build Nomad.slnx -c Release` | ❌ відсутній `NomadErrorCodes.ChatUnknownCommand`; `CommandOutcome` — клас, а не запис (`with`); приватний `ReplyDraft` повертався з публічного методу → виправлено (DEV-104) |
| Спроба 5 | `dotnet build Nomad.slnx -c Release` | ❌ помилки компіляції тестів (`using` на `IAsyncDisposable`, `SameSite`, індекс з кінця) → виправлено (DEV-105) |
| Спроба 6 | `dotnet build Nomad.slnx -c Release` | ✅ 0 попереджень, 0 помилок |
| Portable | `dotnet publish src/Nomad.Cli -c Release -r win-x64 --self-contained true -o app` | ✅ офлайн, `app/` ≈ 109 МБ, `app/nomad.exe` |

### 2. Тести

| Крок | Команда | Результат |
|---|---|---|
| Спроба 1 | `dotnet test tests/Nomad.Tests -c Release` | ⚠️ 22/28; 6 FAIL: `/search NOMAD` → 0 результатів (вбудовані документи без чанків); сторінка WEB відсутня в тимчасовому корені тестів; задовге повідомлення → 413 замість 400; тестові фрази хибно класифіковані (greeting/стем «кактус») → виправлено (DEV-106…DEV-109) |
| Спроба 2 | `dotnet test tests/Nomad.Tests -c Release` | ✅ 28/28 (0 пропущено, 0 не пройдено) |

Покриті класи: `RootDiscoveryTests` (4), `ConfigTests` (7), `DatabaseTests` (4 — оновлено під схему v2 і таблиці чату), `SecurityTests` (4), `ApiIntegrationTests` (1 — оновлено: `/health` відкритий, `/status` 401 без токена, 200 з токеном, схема v2, стани компонентів, 404 з токеном), `MinimalChatTests` (8 — авторизація/сесія/CSRF; чат, ідемпотентність, рестарт; команди; мови; контекст 2048; база знань; чернетки пам'яті; каталог можливостей і статуси).

### 3. CLI CHAT (перший прогін)

| Перевірка | Результат | Доказ |
|---|---|---|
| `Start.bat < файл` (pipe) | ⚠️ обмеження середовища | `cmd /c Start.bat` не передає перенаправлений stdin у дочірній `app/nomad.exe`; сценарій виконано прямим запуском `./app/nomad.exe < файл` (той самий бінарник, який викликає `Start.bat`) |
| Перший прогін `./app/nomad.exe < файл` | ❌ кодування | Кирилиця з pipe відображалася як `╨Я╤А╨╕╨▓╤Ц╤В` (DEV-110) → у `Program.Main` для перенаправленого stdin встановлено `Console.InputEncoding = UTF8`; `app/` перепубліковано |
| Повторний прогін після виправлення | ✅ | exit 0, 243 рядки; нові введення й відповіді коректні |

### 4. WEB CHAT / API (перший прогін)

Перевірочний скрипт (Python stdlib, поза проєктом) проти живого `http://127.0.0.1:8420`:
- Перша редакція скрипта мала власні помилки (відсутній імпорт, некоректний булевий вираз) — виправлено без змін продукту (DEV-111).
- Після виправлення: **44/44 PASS** (див. таблицю нижче).

**Підсумок Циклу 1:** продукт виправлено (DEV-101…DEV-110), `app/` перепубліковано; усі 28 тестів і 44 перевірки WEB/API пройдено; виявлено обмеження середовища з `cmd` pipe (не дефект продукту).

---

## Цикл 2 (фінальна перевірка після виправлень)

### 1. Збірка й тести

| Перевірка | Результат |
|---|---|
| `dotnet build Nomad.slnx -c Release` (актуальні джерела) | ✅ 0 попереджень, 0 помилок |
| `dotnet test tests/Nomad.Tests -c Release --no-build` | ✅ **28/28** (0 не пройдено, 0 пропущено, 8 с) |
| Актуальність `app/`: файли `src/` і `web/` новіші за `app/nomad.exe` | ✅ немає (лише службовий `obj/.../PublishOutputs*.txt`) |

### 2. CLI CHAT сценарій (portable `app/nomad.exe`, `NOMAD_NO_BROWSER=1`)

Вхід: `/new`, `Привіт`, `Що таке NOMAD?`, `Яка погода на Марсі?`, `/history`, `/open 1`, `/search NOMAD`, `/lang en`, `What is NOMAD?`, `/lang uk`, `/status`, `/memory add USER Тестова чернетка з CLI`, `/memory list`, `/docs`, `/translate привіт`, `/foobar`, `/exit`.

| Перевірка | Результат |
|---|---|
| exit code 0, 243 рядки виводу | ✅ |
| Шапка: `MINIMAL-01`, `WEB CHAT: http://127.0.0.1:8420/`, схема v2 | ✅ |
| Нова розмова (`/new`) | ✅ |
| Привітання → «Вітаю! Я NOMAD…» | ✅ |
| Невідоме питання → чесна відповідь без вигадування | ✅ |
| `/history` і `/open 1` → список і вміст розмови (`Розмова:`, `── Ви`, `── NOMAD`) | ✅ |
| `/search NOMAD` → результати з вбудованих SYSTEM-документів | ✅ |
| `/lang en` → «Response language set: English»; відповідь англійською («Available now»); `/lang uk` → назад | ✅ |
| `/status` → компоненти, `NOT CONFIGURED` для LLM і перекладу | ✅ |
| `/memory add` + `/memory list` | ✅ |
| `/docs` → 21 документ | ✅ |
| `/translate привіт` → `NOT CONFIGURED` з поясненням | ✅ |
| `/foobar` → невідома команда з підказкою | ✅ |
| `kb_answer` (харнес очікував відповідь із бази знань на «Що таке NOMAD?») | ⚠️ хибне очікування харнесу: питання класифікується як намір `capabilities` і дає структуровану відповідь про можливості — це коректна поведінка |
| `no_mojibake` | ⚠️ харнес знайшов 2 рядки з першого (до виправлення) прогону в реальній БД; нові введення коректні; артефакти прибрано під час фінального прибирання |

### 3. Спільна історія WEB ↔ CLI

| Крок | Результат |
|---|---|
| Розмова «WEB-розмова для CLI» створена через API (як WEB), 2 повідомлення «Привіт з WEB» + відповіді | ✅ |
| Окремий запуск CLI (`/history`, `/open c_21fea808…`, `/exit`) | ✅ exit 0; `/history` показує `WEB-розмова для CLI · uk · 4 повід.`; `/open` друкує `Розмова: WEB-розмова для CLI (…) · 4 повідомлень` і всі 4 повідомлення з ролями й часом |

### 4. WEB CHAT / API — 44/44 PASS

| Група | Перевірки (усі PASS) |
|---|---|
| Авторизація | `health_open_200`; `status_401_without_token`; `status_query_token_rejected`; `status_with_token_200`; `conversation_requires_auth`; `info_requires_auth`; `info_with_token` |
| Статус і компоненти | `components_real_states`; `components_have_dependencies`; `no_llm_does_not_block`; `capabilities_statuses` |
| WEB і сесія | `web_page_200`; `token_not_in_static_page`; `session_cookie_httponly_samesite`; `session_cookie_not_auth_token`; `settings_via_cookie`; `csrf_cross_origin_rejected` |
| Налаштування | `settings_put_ok`; `settings_invalid_language_400` |
| Чат | `conversation_created`; `web_send_greeting`; `web_unknown_honest`; `web_idempotent_resend` |
| База знань | `web_upload_md_user`; `web_search_finds_user_doc`; `web_chat_answers_with_source`; `web_import_unverified`; `web_unverified_marked`; `web_upload_pdf_rejected_415`; `web_upload_empty_rejected_400`; `web_upload_bad_encoding_rejected` |
| Пам'ять | `memory_created_draft`; `memory_approved`; `memory_list_filter`; `memory_rejected`; `memory_deleted`; `memory_delete_missing_404` |
| Команди | `web_cmd_new`; `web_cmd_history`; `web_cmd_open`; `web_cmd_translate_not_configured`; `web_cmd_docs`; `web_cmd_clear`; `web_cmd_unknown` |

### 5. Стоп / рестарт (персистентність) — 18/18 PASS

| Крок | Результат |
|---|---|
| Сервер зупинено (порт закрито) | ✅ `curl /health` → `000` |
| Повторний запуск `./app/nomad.exe serve` | ✅ `/health` 200 |
| Стан | ✅ `status=ok`, `schemaVersion=2`, `chat=READY`, `llm`/`translation=NOT CONFIGURED` |
| Розмови й повідомлення | ✅ обидві перевірочні розмови на місці; повідомлення мають `id`, `conversationId`, `role`, `content`, `createdAt`, `language`; id унікальні; ролі user/assistant |
| Документи | ✅ `userDoc` і `unvDoc` збереглися; `UNVERIFIED` збережено; пошук «фотосинтетичний кактус» знаходить імпортований документ; «квазарний флукс» → 0 результатів + повідомлення «нічого не знайдено» |
| Пам'ять | ✅ список чернеток працює; автоматично схвалених немає |
| Історія | ✅ сумарна кількість повідомлень не зменшилася |

Примітка: перший прогін скрипта рестарту дав 16/18 через хибні припущення скрипта (ключ компонента `id` замість `name`, поле повідомлення `text` замість `content`, запит не з того документа) — виправлено скрипт, продукт не змінювався (DEV-111).

### 6. Лаунчер і portable-режим

| Перевірка | Результат |
|---|---|
| `cmd /c "Start.bat help"` | ✅ exit 0, українська довідка NOMAD CHAT, `MINIMAL-01` |
| `cmd /c "Start.bat status"` | ✅ exit 0, `статус: OK`, `MINIMAL-01`, компоненти з описами й залежностями, `LLM: NOT CONFIGURED`, `Переклад: NOT CONFIGURED` |
| `app/nomad.exe serve` | ✅ `WEB CHAT: http://127.0.0.1:8420/`, лише `127.0.0.1`, «Закриття сторінки браузера не зупиняє сервер» |
| Автовідкриття браузера | реалізовано; у перевірках вимкнено `NOMAD_NO_BROWSER=1` (візуально не підтверджено) |

### 7. Офлайн / без LLM

| Перевірка | Результат |
|---|---|
| Запуск без моделей (`D:\AI Model` не використовується) | ✅ не блокується |
| `llm` / `translation` | ✅ `NOT CONFIGURED` (у `/status`, `/api/info`, `/api/capabilities`, CLI) |
| Чат | ✅ `chat=READY`, базові відповіді працюють |
| Мережа | ✅ сервер слухає лише loopback; зовнішніх HTTP-клієнтів у коді немає; жодних завантажень/автопідключень |

### 8. Міграція БД і цілісність

| Перевірка | Результат |
|---|---|
| Реальна БД до MINIMAL-01 | v1, 28 672 Б |
| Після першого запуску | v2; резервна копія `data/backups/nomad-pre-migration-v1-20261218-003806.db` (28 672 Б) |
| `PRAGMA integrity_check` (після перевірок і прибирання) | `ok` |
| Файли БД/WAL/SHM | не видалялися |

### 9. Безпека

| Перевірка | Результат |
|---|---|
| `/health` без авторизації | 200 |
| `/status`, `/api/*` без токена | 401 `NOMAD_API_UNAUTHORIZED` |
| Токен у query-string | відхилено (401) |
| Cookie сесії | `HttpOnly; SameSite=Strict`; значення ≠ `api.authToken` |
| CSRF: cookie + чужий `Origin` | 401 |
| Токен у статичних файлах | відсутній |
| Сканування `data/logs`, `web`, `app`, `docs` на токен | 0 збігів (409 файлів) |
| Імпорт: `.pdf` → 415, порожній → 400, не-UTF-8 → 400, >1 МіБ → 413, `origin=SYSTEM` від користувача → 400 | ✅ |
| PromptGuard на повідомленнях і документах | ✅ (тест із підозрілим текстом; сигнали в `meta.promptSignals`, текст не виконується) |

### 10. Старий проєкт і прибирання

| Перевірка | Результат |
|---|---|
| `D:\NOMAD AI CHAT\NOMAD AI\` | 22 165 файлів; 0 змін; найновіший mtime 2026-12-17 14:46:06 (до початку MINIMAL-01) |
| Перевірочні артефакти в реальній БД | видалено (розмови, повідомлення, 4 тестові документи з чанками/FTS, 2 чернетки, пошкоджені до виправлення рядки) |
| Стан реальної БД після прибирання | 0 розмов, 0 повідомлень, 21 SYSTEM-документ, 21 чанк, 21 рядок FTS, 0 чернеток; налаштування `uiLanguage=uk`, `responseLanguage=auto`; `integrity_check=ok` |
| Фінальний smoke після прибирання | `/health` ok; `status` ok, `MINIMAL-01`, схема 2; компоненти `READY`/`READY (DRAFTS)`/`FOUNDATION ONLY`/`NOT CONFIGURED`; 0 розмов, 21 документ (лише `SYSTEM`), 0 чернеток |
| Тимчасові файли | перевірочні скрипти, стан, виводи й каталоги тестів у `%TEMP%` видалено |

---

## Помилки часу виконання

Під час перевірок у журналі `data/logs/nomad-20261218.log` зафіксовано лише очікувані `[ERROR]` для негативних сценаріїв (усі `recoverable=true`, `severity=Low` або `Medium`):
`NOMAD_VALIDATION_FAILED` (мова `de`), `NOMAD_KB_UNSUPPORTED_FORMAT` (`.pdf`), `NOMAD_KB_EMPTY_DOCUMENT`, `NOMAD_KB_INVALID_ENCODING`, `NOMAD_MEMORY_NOT_FOUND`.
Неочікуваних помилок, втрати чи пошкодження даних немає. Деталі — `docs/ERRORS.md`, помилки розробки — `docs/ERRORS-DEV.md`.

**Залишкові некритичні питання** — у `BACKLOG.md`.
