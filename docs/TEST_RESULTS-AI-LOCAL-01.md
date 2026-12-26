# NOMAD ВІ 2.1 — AI-LOCAL-01: результати перевірок

**Дата:** 2026-12-18 (UTC+02:00)
**Робочий каталог:** `D:\NOMAD AI CHAT\NOMAD\`
**Ревізія:** `AI-LOCAL-01` (`R04_AI_LOCAL`), етап `AI-LOCAL`, версія `2.1.0`
**Середовище:** Windows 10 (10.0.26300) x64, 7,68 ГБ RAM, 4 логічних ядра; портативний .NET SDK 10.0.405 (runtime 10.0.16) зі старого проєкту (read-only). Python на хості відсутній (заглушка WindowsApps), `sqlite3` відсутній, Node.js відсутній; живий dev-прогін виконувався PowerShell 5.1 + `curl.exe` тимчасовими скриптами в `%TEMP%\opencode` (поза проєктом), прибирання/перевірка БД — тимчасовим C#-інструментом у `%TEMP%\opencode\dbtool`.
**Правило:** максимум два цикли перевірки; некритичні залишки — в `BACKLOG.md`.
**Попередні результати:** MEMORY-01 — `docs/TEST_RESULTS-MEMORY-01.md`; CORE-01 — `docs/TEST_RESULTS-CORE-01.md`; MINIMAL-01 — `docs/TEST_RESULTS-MINIMAL-01.md`; FOUNDATION-01 — `docs/TEST_RESULTS-FOUNDATION-01.md`.

---

## Цикл 1 — реалізація, збірка, xUnit, живий dev-прогін

### 1. Збірка, тести, portable

| Крок | Команда | Результат |
|---|---|---|
| Build | `dotnet build Nomad.slnx -c Release` | ✅ 0 попереджень, 0 помилок |
| Tests | `dotnet test tests/Nomad.Tests -c Release --no-build` | ✅ **34/34** (0 не пройдено, 0 пропущено; ≈8 с) |
| Publish | `tools\build-portable.ps1 -Runtime win-x64` (`NOMAD_DOTNET` = портативний SDK) | ✅ `app/` оновлено: **348 файлів, 113 643 765 байт**; `Nomad.Ai.dll` = 104 960 байт, `nomad.dll`/`nomad.exe` збігаються з Release-збіркою |

Покриття класів: `RootDiscoveryTests` (4), `ConfigTests` (7), `DatabaseTests` (4), `SecurityTests` (4), `ApiIntegrationTests` (1), `MinimalChatTests` (9), `LocalAiTests` (5) — разом 34.

Нові тести `LocalAiTests`:

| Тест | Що перевіряє |
|---|---|
| `GgufInspector_ReadsMetadata_AndClassifiesUnreadableOrUnknown` | Синтетичні GGUF v1/v2/v3: architecture/name/file_type/context/block/embedding, квантизація з metadata та назви; нечитабельний, закороткий, не-GGUF і v4+ → `INCOMPATIBLE` із причиною |
| `LocalAi_Discovery_Modes_Persistence_And_RuntimeFailureFallback` | Внутрішній `models/` + явний зовнішній каталог, детерміновані id, AUTO/BASIC/MANUAL, збереження режиму/вибору, несправний runtime → зрозуміла помилка й базова відповідь чату, історія зберігається |
| `LocalAi_ManualWithoutSelection_FallsBackWithNotice_NoSilentSubstitution` | MANUAL без вибраної моделі: `meta.llmNotice`, базова відповідь, жодної тихої підміни іншою моделлю |
| `Ai_Api_Auth_Status_Models_Control_And_RuntimeAbsentFallback` | `/api/ai/*` без токена → 401; з токеном → 200; статус/каталог/керування; без runtime — `NOT CONFIGURED`/`LIMITED`, `/api/ai/start` → 404 `NOMAD_AI_RUNTIME_NOT_FOUND`, чат і історія працюють |
| `Chat_LlmPrompt_UsesIdentityMemoryKnowledge_AndSanitizesUntrustedData` | Промпт містить системну ідентичність, Memory Context (`APPROVED`/`CONFIRMED`) і KB; секрети (`password=`, `Bearer`, hex) і керівні токени (`<|im_start|>`) маскуються/видаляються; `MaxOutputTokens=512`; два окремі запити (KB і профіль) |

Додатково `SecurityTests` перевіряє, що `Authorization: Bearer <токен>` повністю маскується (DEV-125). Оновлені очікування наявних тестів: ревізія `AI-LOCAL-01`, етап `AI-LOCAL`, 28 можливостей (`llm-provider` = `NOT CONFIGURED`, `ai-module` = `IMPLEMENTED`, `ai-control` = `TESTED`), у середовищі без runtime `ai` = `LIMITED`, `llm` = `NOT CONFIGURED`; у `Nomad.Chat.csproj` — `InternalsVisibleTo Nomad.Tests` для перевірки `BuildLlmRequest`.

### 2. Живий dev-прогін із реальним `llama.cpp`

**Умови:** `dotnet nomad.dll serve` (dev-режим, порт 8420, лише loopback), `NOMAD_NO_BROWSER=1`, `NOMAD_ROOT=D:\NOMAD AI CHAT\NOMAD`; dev-only `config/nomad.local.json` (gitignored, не постачається): токен API, `ai.modelsDirectories: ["D:\\AI MODEL"]`, `ai.runtimePath: "D:\\NOMAD AI CHAT\\NOMAD AI\\engines\\llama.cpp\\b11081-vulkan"`. Використовувалася реальна БД; тестові артефакти після прогону прибрано (DEV-127).

**Початкові перевірки (13:16–13:20):**

- `GET /api/ai/status` і `GET /api/ai/models` без токена → **401**; з токеном → **200**.
- Runtime `FOUND`: `llama-server.exe`, версія `version: 0.4.1-dev (build 11081, commit 161755f29)`, джерело `ai.runtimePath`; каталог: 10 GGUF (внутрішній `models/` + зовнішній `D:\AI MODEL`).
- Перший знімок каталогу показав **10/10 сумісних** — це виявило дефект DEV-123 (MTP/assistant-чернетки `gemma4-assistant` помилково вважалися чат-моделями). Після виправлення — **10 моделей, 8 сумісних**, обидві MTP-чернетки `INCOMPATIBLE`.
- AUTO-чат (запит «Як мене звати? Дай коротку відповідь одним реченням.»): `mode=llm`, `llmStatus=LOADED`, відповідь асистента збережена; `meta.memoryUsed` порожній (довший запит не збігся з тестовим записом пам'яті).
- Повторний AUTO-чат («Як мене звати?») після створення затвердженого тестового запису «Ім'я користувача»: `mode=llm`, `meta.memoryUsed=mem_584dd351ee994de4817c45f2daf63e21:Ім'я користувача:CONFIRMED`, відповідь починається з «Олександр…» — Memory Context реально передано моделі.
- Обидві розмови збережено в SQLite (по 2 повідомлення: user + assistant), `context.maxHistoryTokens=2048`.

**Крок 1 (13:24):**

| Перевірка | Результат |
|---|---|
| `POST /api/ai/mode` `{"mode":"BASIC"}` | 200, `mode=BASIC` |
| `POST /api/chat` у BASIC («Назви одну планету Сонячної системи.») | 200 за 14,2 с; `mode=llm`, `llmStatus=LOADED`; відповідь про Марс; `meta.llmNotice` порожній |
| `GET /api/ai/status` після BASIC | `LOADED`, `mode=BASIC`, current Qwen3.5-0.8B, PID 1940 |
| `POST /api/ai/mode` `{"mode":"TURBO"}` | 400 `NOMAD_AI_INVALID_MODE` |
| `POST /api/ai/mode` `{"mode":"MANUAL"}` (поки 0.8B завантажена) | 200, `mode=MANUAL`, selected Qwen3.5-0.8B (`mdl_d2d69cba38`), running=true |
| `/api/chat` `/ai status` | 200, `handled=true`, `action=ai_status`; статус `LOADED`, MANUAL, runtime/версія, endpoint `http://127.0.0.1:49359` лише loopback, контекст 4096, потоки 2 |
| `/api/chat` `/ai models` | 200, `action=ai_models`: «Моделі GGUF: 10, сумісних із runtime: 8», каталоги `models`, `D:\AI MODEL`; MTP-моделі `INCOMPATIBLE` |
| `/api/chat` `/ai help` | 200, `action=ai_help`, довідка без виклику моделі |
| `/api/chat` `/ai bogus` | 200, `handled=true`, `action=ai_usage`, `isError=true`, `NOMAD_VALIDATION_FAILED` |

**Крок 2 (13:25–13:26):**

| Перевірка | Результат |
|---|---|
| `POST /api/ai/select` MTP `mdl_96312dcb45` | 400 `NOMAD_AI_MODEL_INCOMPATIBLE` («MTP/assistant-чернетка…») |
| `POST /api/ai/select` `mdl_doesnotexist` | 404 `NOMAD_AI_MODEL_NOT_FOUND` |
| `POST /api/ai/select` `{"id":"7"}` | 200, MANUAL, selected Qwen3.5-0.8B, running=true, current Qwen3.5-0.8B |
| `POST /api/ai/stop` | 200, `STOPPED`, running=false, selected Qwen3.5-0.8B, **0 процесів `llama-server`** |
| `POST /api/ai/start` у MANUAL | 200 за 3,1 с, `LOADED`, current Qwen3.5-0.8B, PID 1492, endpoint `http://127.0.0.1:49578`, ctx 4096, threads 2, mode MANUAL |
| `POST /api/ai/stop` повторно | 200, `STOPPED` |
| `POST /api/chat` у MANUAL після зупинки | 200 за 44,5 с; модель автоматично піднято (саме вибрана Qwen3.5-0.8B), `mode=llm`, `llmStatus=LOADED`, `llmNotice` порожній; відповідь збережена |
| `GET /api/ai/status` після чату | `LOADED`, MANUAL, current=selected=Qwen3.5-0.8B, PID 5784 |
| Примусове завершення NOMAD | **0 процесів `llama-server`** (Job Object `KillOnJobClose`) |
| Рестарт NOMAD | збережено `mode=MANUAL` і вибір Qwen3.5-0.8B |

**CLI (`/ai` через stdin, той самий API):** банер `NOMAD ВІ 2.1.0 (AI-LOCAL-01) — NOMAD CHAT (LLM: READY)`; `/ai help` — довідка; `/ai mode AUTO` → «Режим AI змінено: AUTO»; `/ai status` → `READY`, runtime/версія, 10/8 моделей, вибрана Qwen3.5-0.8B, ресурси `RAM вільно 3.98 / 7.68 ГБ`, CPU ≤50 % (`WindowsJobObject`), `LOW_RESOURCE`, 2 потоки; `/ai models` → 10 моделей, 8 сумісних, MTP `INCOMPATIBLE`, пам'ять-оцінки (`~741 МБ` для 0.8B тощо).

**WEB:** `GET /` → 200, сторінка 116 247 байт; присутні елементи вкладки «AI» (`aiStatusBox`, `aiModeSelect`, `aiModelsBody`, `aiRefresh`, `aiStartBtn`, `aiStopBtn`), 7 звернень `/api/ai/`; `innerHTML` — 0 входжень, зовнішніх `http(s)://` — 0. Окремого `node --check` не виконувалося (Node.js на хості відсутній); візуальний браузерний прогін — BL-32.

---

## Цикл 2 — фінальні виправлення, повторна збірка, тести, portable

Після живих перевірок внесено точкові виправлення безпеки/тестів: `ChatService` — `SafeData` для даних пам'яті/KB/історії; `SecretRedactor` — порядок `Bearer` перед `Assignment` (DEV-125); додано/оновлено xUnit-покриття (`LocalAiTests`, `SecurityTests`). Повторний живий прогін не запускався (ліміт двох циклів); зміни цього циклу не змінюють функціональний контракт основного сценарію й покриті тестами.

| Перевірка | Результат |
|---|---|
| `dotnet build Nomad.slnx -c Release` | ✅ 0 попереджень, 0 помилок |
| `dotnet test tests/Nomad.Tests -c Release --no-build` | ✅ **34/34** (0 не пройдено, 0 пропущено) |
| Portable publish → `app/` | ✅ 348 файлів, 113 643 765 байт; `Nomad.Ai.dll` (104 960 байт), `nomad.dll`/`nomad.exe` збігаються з Release-збіркою |
| Статична перевірка WEB | ✅ `innerHTML` = 0, зовнішніх URL = 0, елементи AI та 7 звернень `/api/ai/` присутні; `node --check` недоступний (Node.js відсутній) |

---

## Очищення реальної БД, цілісність

Після живого прогону (13:27) тестові артефакти прибрано з реальної БД `data/nomad.db`; перед прибиранням — бекап поза проєктом (`%TEMP%\opencode\nomad.db.before-cleanup.bak`, 413 696 байт).

| Дія | Результат |
|---|---|
| Видалено 4 тестові розмови | 4 рядки `conversations`, 8 рядків `messages` (каскадно) |
| Видалено тестовий запис пам'яті | `mem_584dd351ee994de4817c45f2daf63e21` + рядок `memory_fts` |
| Видалено 3 ключі `ai.*` | `ai.mode`, `ai.selectedModel`, `ai.selectedModelName` |
| Перевірка після | `integrity_check=ok`, `user_version=3`, 0 розмов/повідомлень, 8 захищених записів ідентичності (+8 `memory_fts`), 21 документ KB (26 чанків), 0 `ai.*`; `chat_settings`: `responseLanguage=auto`, `uiLanguage=uk`, `updatedAt` |

Тимчасові скрипти/файли перевірок (`%TEMP%\opencode`) і тимчасовий C#-інструмент не входять у проєкт; старий проєкт `D:\NOMAD AI CHAT\NOMAD AI\` не змінювався (використовувався лише як SDK і dev-runtime).

---

## Обмеження перевірок

- Живий прогін виконано до фінальних виправлень безпеки (`SafeData`, `Bearer`); повторний живий цикл не запускався — виправлення покриті xUnit і фінальною збіркою.
- Візуальний браузерний прогін вкладки «AI» не виконувався; перевірено серверну віддачу HTML, наявність елементів і звернень `/api/ai/`, відсутність `innerHTML`/зовнішніх URL і API-сценарії.
- `node --check` не виконувався: Node.js на хості відсутній.
- Живий прогін завантажував лише Qwen3.5-0.8B; інші 7 сумісних моделей перевірені каталогом/оцінкою RAM, не чатом.
- Аварія саме `llama-server` під час генерації не відтворювалася; сценарій несправного/відсутнього runtime покрито xUnit. Перевірено зупинку моделі, зупинку NOMAD і примусове завершення NOMAD (0 процесів `llama-server`).
- Python і `sqlite3` на хості відсутні, тому живий прогін і прибирання БД виконувалися PowerShell/`curl.exe` і тимчасовим C#-інструментом, а не Python-скриптом, як у MEMORY-01 (BL-27).

---

## Помилки

- Помилки розробки AI-LOCAL-01 (DEV-123…DEV-127) — `docs/ERRORS-DEV.md`.
- Очікувані runtime-помилки негативних сценаріїв — `docs/ERRORS.md` (розділ AI-LOCAL-01).
