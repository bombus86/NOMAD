# NOMAD ВІ 2.1 — STABILIZATION-01: маршрутизація відповідей і діагностика

**Дата:** 2026-12-22 (UTC+02:00)
**Етап:** `STABILIZATION-01`
**Головний звіт:** `docs/STABILIZATION-01.md`; браузерна перевірка — `docs/WEB_BROWSER_TEST.md`; результати — `docs/TEST_RESULTS.md`

---

## 1. Принцип

WEB, CLI та API використовують **одну бізнес-логіку**:

```
WEB (web/index.html) ─┐
CLI (CliApiClient)  ─┼─► NomadApiHost ─► ChatService.SendAsync (RequestDiagnostics)
API (зовнішній)     ─┘                        │
                                              ▼
                         валідація входу → нормалізація → команда?
                                              │
                         мова → безпека → швидкий детермінований інтент (без LLM)
                                              │
                         Orchestrator (наявний) → спеціалізований маршрут
                                              │
                         LLM лише за потребою (ліниве завантаження) → відповідь → історія
```

- Окремого паралельного координатора немає: використано наявний `Orchestrator` і `ChatService`.
- Джерело запиту передається заголовком `X-Nomad-Source`:
  - WEB (`api()` у `web/index.html`) → `web`;
  - CLI (`CliApiClient`) → `cli`;
  - інші клієнти → `api` (або будь-яке значення до 16 символів; порожнє → `api`).

---

## 2. Порядок обробки

1. **Перевірка входу** (`ChatService.SendAsyncCore`): порожнє/пробільне повідомлення → `NOMAD_CHAT_MESSAGE_EMPTY` (HTTP 400); довше за `chat.maxMessageChars` (8000) → `NOMAD_CHAT_MESSAGE_TOO_LONG` (HTTP 400).
2. **Команда**: рядок, що починається з `/`, → `SendCommand` (маршрут `COMMAND`).
3. **Безпека** (`_guard.Inspect`), **визначення мови** (`LanguageDetector` + мова розмови для `auto` + явний `languageHint`), **мова відповіді** (`ResolveReplyLanguage`).
4. **Ідемпотентність**: повторний `clientMessageId` → `duplicate: true`, без нових повідомлень (маршрут у діагностиці `IDEMPOTENT`).
5. **Запис user-повідомлення** й історії; побудова контексту (`ContextBuilder`, ліміт `maxHistoryTokens`).
6. **Оркестратор**: `Analyze` → `TryEarlyReplyAsync` (наявний Orchestrator; йому передається лінивий провайдер знімка стану `RequestSnapshot`).
7. **Швидкі/спеціалізовані маршрути** (див. §3) → **LLM** лише якщо запит не кваліфікований як швидкий/спеціалізований і LLM налаштована; інакше — чесна базова відповідь.
8. **Збереження** assistant-повідомлення, метаданих (режим, інтент, маршрут Orchestrator, мова, діагностика) і повернення результату.

---

## 3. Фактичні маршрути, інтенти та приклади

| Запит / приклад | Інтент | Маршрут (`orchestratorRoute` / mode) | LLM | Джерело даних |
|---|---|---|---|---|
| `Привіт`, `Привет`, `Hello` | `greeting` | `BASE_REPLY` / `base` | ні | `ChatTexts` (локальні шаблони мовою запиту) |
| `Ти хто?`, `Привіт! Ти хто?`, `Як тебе звати?`, `Who are you?`, `Кто ты?` | `identity` | `SYSTEM_INFO` / `base` | ні | `ChatTexts.Identity` (коротко: `NOMAD AI`, версія, призначення; без каталогу модулів) |
| `Що ти вмієш?`, `What can you do?`, `Что ты умеешь?` | `capabilities` | `SYSTEM_INFO` / `base` | ні | `InfoCatalog` + реальний знімок системи (`Доступно зараз:` + `Help`) |
| `Допоможи мені`, `Помоги мне`, `Help me` | `help_offer` | `BASE_REPLY` / `base` | ні | `ChatTexts.HelpOffer` |
| `Вибач`, `Извини`, `Sorry` | `apology` | `BASE_REPLY` / `base` | ні | `ChatTexts.Apology` |
| `/help` | `help` | `COMMAND` / `command` | ні | довідка команд із реального стану |
| `/info` | `info` | `COMMAND` / `command` | ні | `InfoCatalog`, версія/схема/шляхи з реального стану |
| `версія`, `Какая версия NOMAD?`, `What version is NOMAD?` | `version` | `BASE_REPLY` / `base` | ні | `ChatTexts.VersionInfo(SystemSnapshot)` / `ChatStore.SchemaVersion` |
| `яка модель?` | `model` | `BASE_REPLY` / `base` | ні | `ChatTexts.ModelInfo` + стан AI (`llmStatus`, `llmDetail`, поточна модель) |
| `які інструменти доступні?` | `tool_list` | `TOOL_BROKER` / `base` | ні | реєстр Tool Broker (32 інструменти) |
| `Дякую`, `Thanks` | `thanks` | `BASE_REPLY` / `base` | ні | `ChatTexts` |
| `Статус` | `status` | `SYSTEM_INFO` / `base` | ні | `SystemStatusService` (одноразовий знімок) |
| `Повтори` | `repeat` | `BASE_REPLY` / `base` | ні | попередня відповідь із історії |
| `Створи папку Привіт` | `fs_mkdir` (підтвердження) | `TOOL_BROKER` / `base` | ні | Tool Broker: заявка `WAITING_APPROVAL`, виконання лише після `так`/approve |
| `Переклади слово Привіт` (та сама мова) | `translation_same_language` | `TRANSLATION` / `base` | ні | Translation Engine (наявний) |
| Запит про вміст KB (`Що таке квантовий банан…?`) | `knowledge_search` | `KNOWLEDGE` / `base` (або з LLM за потреби) | ні/за потреби | Knowledge Base, джерела |
| Запит про пам'ять (`Що ти знаєш про мене?` тощо) | `memory_recall` | `MEMORY` / `base` | ні | Memory Engine (лише APPROVED/CONFIRMED) |
| Складне запитання (`Explain … photosynthesis …`) | `llm` | `LLM` / `llm` | **так** | Local LLM (llama.cpp), один сервер за потребою |
| Складне запитання без LLM (`Розкажи цікавий факт про космос`) | `unknown` | `BASE_REPLY` / `base` | ні | чесна відповідь «не знаю… LLM: NOT CONFIGURED», без вигадок |
| `/status`, `/new`, `/history`, `/open`, `/search`, `/lang`, `/tools`, `/orchestrator`, `/memory`, `/exit`, невідома `/…` | за командою | `COMMAND` / `command` | ні | відповідні сервіси |

**Важливі розмежування:**
- «Створи папку Привіт» і «Переклади слово Привіт» **не** є привітанням, хоча містять «Привіт»: спрацьовує спеціалізований маршрут (`TOOL_BROKER` / `TRANSLATION`), а не `greeting`.
- Привітання розпізнається як самостійний короткий вираз, а не за входженням ключового слова.
- З `CHAT-DIAG-01` локальні наміри визначає єдиний `ChatIntentClassifier` (поділ на речення, явні пріоритети, uk/ru/en); `ChatService.IsDeterministicIntent` і `BaseReply` використовують один результат `Classify`. `Привіт!` ≠ `help`, `Ти хто?` ≠ `capabilities`, `Що ти вмієш?` = короткий перелік можливостей, `/help` = повна довідка. Повідомлення зі змістовним питанням поруч із привітанням (`Привіт! Розкажи цікавий факт…`) не перехоплюється локальним інтентом.
- Складне запитання не підміняється шаблоном: якщо LLM доступна — `LLM`, якщо ні — чесна базова відповідь із поясненням.

---

## 4. Швидкі відповіді без LLM

- Гарантовано без LLM/GGUF/llama-server/мережі: `greeting`, `identity`, `capabilities`, `help_offer`, `apology`, `thanks`, `farewell`, `confirm`, `negate`, `version`, `model`, `tool_list`, `status`, `repeat`, `time`, `arithmetic`, `memory_recall`, `memory_refusal`, `clarify`, команди `COMMAND`, а також `TRANSLATION` для збігу мов, `KNOWLEDGE`, `MEMORY` (наявні сервіси).
- Джерела даних — **реальні реєстри/стан**, а не зашиті рядки:
  - версія/редакція/ревізія/етап — `NomadInfo` + `SystemSnapshot`;
  - версія схеми БД — `ChatStore.SchemaVersion` (`_db.SchemaVersion`);
  - модель/LLM-статус — `AiService`/`AiCurrentModelResponse` + `llmStatus`, `llmDetail`;
  - статуси Tool Broker / Memory Suggestions / Task Planner в `InfoCatalog` — з реального знімка (`$"…{s.ToolBrokerStatus}…"`);
  - перелік інструментів — реєстр Tool Broker.
- Мова відповіді — мова запиту (uk за замовчуванням, ru, en), без змішування; перевірено серії UA/RU/EN.

---

## 5. LLM: ліниве завантаження, один сервер

- За замовчуванням LLM не завантажується до першого запиту, який її потребує. До першого складного запиту: `runtimeRunning=false`, процесів `llama-server` — 0.
- Явного налаштування `preload` у репозиторії не знайдено (пошук по `src`, `config`, `web`, `tests`, `docs`) — **NOT APPLICABLE**; лінива поведінка збережена.
- Перший складний запит піднімає рівно один `llama-server` (перевірено: PID 1724, endpoint `http://127.0.0.1:52593`, лише loopback, CPU-only); наступні LLM-запити використовують той самий процес.
- Швидка відповідь після LLM не запускає новий сервер і не звертається до нього.
- `/exit` зупиняє llama-server і NOMAD; залишкових процесів немає.
- Без моделі/без runtime застосунок працює: WEB, CLI, довідка, статус, пам'ять, KB, Tool Broker доступні; LLM-статус `NOT CONFIGURED`, переклад `LIMITED`.
- Обробка помилок/тайм-аутів/скасування/порожньої генерації забезпечується наявним AI-шаром; у цьому етапі перевірено штатні сценарії (успіх, відсутність runtime, ліниве завантаження, повторне використання, завершення). Стрес-тест тайм-аутів/скасувань не проводився.

---

## 6. Діагностика запиту

Кожен виклик `ChatService.SendAsync` пише **один рядок** журналу (`[request]`) незалежно від результату:

```
2026-12-22T19:52:03.714+02:00 [INFO ] [request] Запит 22933c6e: source=acceptance route=LLM reason=assist llm=yes ms=11068 status=ok
2026-12-22T19:52:06.423+02:00 [INFO ] [request] Запит d344ab9f: source=acceptance route=BASE_REPLY reason=thanks llm=no ms=40 status=ok
2026-12-22T19:52:07.346+02:00 [INFO ] [request] Запит 3fb55594: source=cli route=COMMAND reason=/exit llm=no ms=3 status=ok
```

| Поле | Приклад | Примітка |
|---|---|---|
| Request ID | `22933c6e` | 8 hex-символів, унікальний на запит |
| Джерело | `cli`, `web`, `api`, `acceptance` | із `X-Nomad-Source`, до 16 символів, нижній регістр |
| Маршрут | `BASE_REPLY`, `SYSTEM_INFO`, `COMMAND`, `TOOL_BROKER`, `TRANSLATION`, `KNOWLEDGE`, `MEMORY`, `LLM`, `IDEMPOTENT` | фактичний маршрут |
| Причина | `greeting`, `thanks`, `/exit`, `fs_mkdir`, `assist`, `answer`… | короткий код причини |
| LLM | `llm=yes` / `llm=no` | чи використано LLM |
| Час | `ms=11068` | тривалість запиту, мс |
| Статус/помилка | `ok`, `ok(confirmation_required)`, `error:NOMAD_…`, `error:<Type>`, `cancelled` | без тексту винятку |

**Чого немає в журналі `[request]`:** повного тексту повідомлення/відповіді, токенів, паролів, секретів, параметрів інструментів. Перевірено на 27 рядках API-прогону та 5 рядках LLM-прогону (рядки з конфіденційним текстом відсутні). У разі винятку діагностика не ламає відповідь (запис у `try/catch`).

---

## 7. Заміри (ізольована копія, без LLM; деталі — `docs/STABILIZATION-01.md` §7.2)

| Запит | Маршрут | Час |
|---|---|---:|
| `Привіт` (перший після старту) | `BASE_REPLY` | 686,6 мс |
| `Хто ти?` | `SYSTEM_INFO` | 546,1 мс |
| `Що ти вмієш?` | `SYSTEM_INFO` | 738,9 мс |
| `/help` | `COMMAND` | 8,2 мс |
| `/info` | `COMMAND` | 37,2 мс |
| `версія` | `BASE_REPLY` | 119,6 мс |
| `яка модель?` | `BASE_REPLY` | 126,6 мс |
| `які інструменти доступні?` | `TOOL_BROKER` | 140,0 мс |
| `Дякую` | `BASE_REPLY` | 37,1 мс |
| `Статус` | `SYSTEM_INFO` | 68,8 мс |
| `Переклади слово Привіт` | `TRANSLATION` | 109,9 мс |
| KB-запит | `KNOWLEDGE` | 63,3 мс |
| Пам'ять (`memory_recall`) | `MEMORY` | 78,3 мс |
| `Повтори` | `BASE_REPLY` / `repeat` | 37,9 мс |
| Складний запит без LLM | `BASE_REPLY` | 91,6 мс |
| LLM-запит №1 (холодний старт llama-server) | `LLM` | 11 071,8 мс |
| LLM-запит №2 (той самий сервер) | `LLM` | 564,8 мс |

Цільові орієнтири: маршрутизація/статична відповідь ≤100 мс, CLI ≤500 мс, WEB ≤1 с за нормального навантаження. Перевищення на перших холодних запитах (546–739 мс API; 0,86–1,06 с CLI одразу після старту) пояснюється прогрівом JIT/SQLite і побудовою великого довідкового знімка; теплі прості інтенти вкладаються в цілі (API 8–140 мс, CLI 0,065–0,163 с, WEB-запити 3–108 мс).

---

## 8. Пов'язані файли

| Файл | Роль у маршрутизації/діагностиці |
|---|---|
| `src\Nomad.Chat\ChatService.cs` | валідація, мова, детерміновані інтенти, `RequestDiagnostics`, лінивий знімок, виклик Orchestrator/LLM |
| `src\Nomad.Chat\Orchestrator.cs` | наявний координатор; `TryEarlyReplyAsync` приймає провайдер знімка |
| `src\Nomad.Chat\ChatTexts.cs` | `VersionInfo`, `ModelInfo`, шаблони швидких відповідей |
| `src\Nomad.Chat\InfoCatalog.cs` | довідкові можливості/статуси з інтерполяцією реального стану |
| `src\Nomad.Chat\ChatStore.cs` | `SchemaVersion` |
| `src\Nomad.Api\SystemStatusService.cs` | одноразовий знімок `ComponentInputs.Collect` |
| `src\Nomad.Api\NomadApiHost.cs` | передача `X-Nomad-Source` у `ChatService` |
| `src\Nomad.Cli\CliApiClient.cs`, `CliRenderer.cs`, `Program.cs` | джерело `cli`, текст адреси, відсутність автовідкриття браузера |
| `web\index.html` | джерело `web`, виправлений i18n (JS ініціалізація) |
| `tests\Nomad.Tests\Stabilization01Tests.cs` | регресійні тести маршрутизації, діагностики, i18n, LLM-фолбеку |
