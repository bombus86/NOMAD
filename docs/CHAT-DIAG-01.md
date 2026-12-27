# CHAT-DIAG-01 — Діагностика й виправлення маршрутизації NOMAD CHAT

**Дата:** 2026-12-27  
**ТЗ:** `NOMAD AI — NOMAD CHAT DIAGNOSTICS & REPAIR` (ID `CHAT-DIAG-01`)  
**Статус:** **IMPLEMENTED / READY FOR ACCEPTANCE** (рішення за власником; `ACCEPTED` не оголошено).

## 1. Опис початкової проблеми

У CLI-чаті NOMAD на повідомлення `Привіт! Ти хто?` відповідав:

```
Доступно зараз:
• Веб-чат NOMAD CHAT [TESTED] — …
• CLI-чат [TESTED] — …
… (повний каталог можливостей і довідка)
```

Замість короткого привітання/представлення користувач отримував повний перелік можливостей. Додаткові прояви тієї самої проблеми, виявлені під час аналізу:

- `Ти хто?`, `Хто ти?`, `Who are you?`, `Кто ты?` також потрапляли до каталогу можливостей замість відповіді про ідентичність.
- `Допоможи мені` відкривало повну довідку `/help` замість короткої пропозиції допомоги.
- Не було окремих локальних інтентів для вибачення (`Вибач.`), пропозиції допомоги, а `Ні, не потрібно.` не розпізнавалося як заперечення.
- Розпізнавання подяки залежало від порядку слів, а багатореченнєві повідомлення оброблялися як один рядок без поділу на речення.

## 2. Встановлена першопричина

Першопричина — **дубльована й надто груба евристика визначення наміру** в `ChatService`:

1. `ChatService.BaseReply` перевіряв `IsCapabilitiesIntent(lower)`, який використовував `IdentityIntentRegex`. Цей regex об'єднував **питання про ідентичність** (`Ти хто?`, `Хто ти?`, `Привіт! Ти хто?`, `Who are you?`) і **питання про можливості** (`Що ти вмієш?`) в один інтент `capabilities`. Тому будь-яке питання «хто ти» повертало `ChatTexts.CapabilitiesSummary` (`Доступно зараз:` + повний каталог + `Help`).
2. Перевірка привітання `IsGreeting` спрацьовувала лише тоді, коли **все повідомлення** складалося з привітання й службових слів. Для `Привіт! Ти хто?` вона не спрацьовувала, і керування переходило до гілки `IsCapabilitiesIntent`.
3. `IsDeterministicIntent` містив **власну копію** тих самих перевірок, окрему від `BaseReply`. Будь-яка зміна в одному місці могла розійтися з іншим; пріоритети обробників були неявними (порядок `if`), а не єдиною таблицею.
4. Не існувало окремих інтентів `identity`, `apology`, `help_offer`; шаблони відповідей у `ChatTexts` були підготовлені, але маршрутизацією не використовувалися. `UnknownAnswer` не враховував фактичний стан LLM (налаштована, але недоступна).

Отже, проблема не була «багом Fast Response Engine» як такого — вона була наслідком **відсутності єдиної точки визначення наміру з явними пріоритетами** й змішування ідентичності з можливостями.

## 3. Аналіз проблемних компонентів

| Компонент | Роль | Проблема |
|---|---|---|
| `src/Nomad.Chat/ChatService.cs` | Єдина бізнес-логіка для CLI/WEB/API: `SendAsync` → `GenerateReplyAsync` / `BaseReply` / `IsDeterministicIntent` | Дубльовані regex/таблиці намірів; `IsCapabilitiesIntent` поглинав ідентичність; `IsGreeting` лише для цілого повідомлення; порядок `if` замість пріоритетів; відсутні `identity`, `apology`, `help_offer` |
| `src/Nomad.Chat/ChatTexts.cs` | Локальні тексти відповідей uk/ru/en | `Identity`, `Apology`, `HelpOffer`, `Greeting(lang, llmStatus)` не були підключені; `UnknownAnswer` не розрізняв «LLM не налаштована» і «LLM налаштована, але недоступна» |
| `src/Nomad.Chat/Orchestrator.cs` | `Analyze` → `PrimaryRoute`; `ResolveEffectiveRoute`; `SystemQueryRegex` | Не знав інтенту `identity`; `SystemQueryRegex` не покривав частину формулювань ідентичності; `apology`/`help_offer` не входили до `BaseReply`-маршруту |
| `tests/Nomad.Tests/Fix21Tests.cs` | Регресійні очікування базових відповідей | Очікував `capabilities` для `Привіт! Ти хто?`, `Кто ты?`, `Who are you?` |

Маршрут однаковий для CLI, WEB та API: `NomadApiHost` → `ChatService.SendAsync`; команди `/...` обробляються окремо через `SendCommand`/`ExecuteCommand` і не проходять через класифікатор швидких відповідей.

## 4. Перелік змінених файлів

**Нові:**

- `src/Nomad.Chat/ChatIntentClassifier.cs` — єдиний класифікатор локальних намірів (Intent Router / Fast Response Engine).
- `tests/Nomad.Tests/ChatDiag01Tests.cs` — тести CHAT-DIAG-01 (таблиця ТЗ, мовні варіації, змішані повідомлення, LLM через `FakeLlm`, суміжні базові можливості).
- `docs/CHAT-DIAG-01.md` — цей звіт.

**Змінені:**

- `src/Nomad.Chat/ChatService.cs` — видалено старі таблиці/regex/допоміжні методи намірів; `IsDeterministicIntent` делегує `ChatIntentClassifier.Classify`; `BaseReply` побудовано на `switch (intent.Kind)`; виділено `EvaluateArithmetic`; `TryDetectMemoryRefusal` використовує regex із класифікатора.
- `src/Nomad.Chat/ChatTexts.cs` — підключено/уточнено `Greeting(lang, llmStatus)`, `Identity(lang, greeted)`, `Apology(lang)`, `HelpOffer(lang)`, `UnknownAnswer(query, lang, llmStatus)`.
- `src/Nomad.Chat/Orchestrator.cs` — `identity` → `SystemInfo`; `apology`, `help_offer` → `BaseReply`; розширено `SystemQueryRegex` формулюваннями ідентичності (uk/ru/en).
- `tests/Nomad.Tests/Fix21Tests.cs` — очікування для ідентичності: інтент `identity`, маршрут `SystemInfo`, відповідь містить `NOMAD AI` і не містить `Доступно зараз`.
- `STATUS.md`, `BACKLOG.md`, `EVENT_LOG.md`, `docs/TEST_RESULTS.md`, `docs/RESPONSE_ROUTING.md`, `docs/MODIFIED_FILES.md`, `docs/NOMAD_DEV_LOG.md`.
- `app/` — перепубліковано self-contained win-x64 Release (356 файлів, 123 936 312 Б).

## 5. Опис реалізованого виправлення

### 5.1. Єдиний класифікатор намірів

`ChatIntentClassifier` — єдина точка визначення локального наміру. Обидва споживачі (`IsDeterministicIntent` для вирішення «локальна відповідь чи LLM/база знань» і `BaseReply` для формування відповіді) викликають один метод `Classify(text)`, тому логіка більше не дублюється.

- `ChatIntentKinds`: `greeting`, `identity`, `capabilities`, `help`, `help_offer`, `thanks`, `farewell`, `apology`, `confirm`, `negate`, `repeat`, `version`, `model`, `status`, `arithmetic`, `time`, `memory_refusal`, `memory_recall`, `clarify`.
- `ChatIntentResult(Kind, Greeted, Normalized, Words)`, `IsLocal => Kind.Length > 0`.
- `NormalizePhrase`: нижній регістр, пунктуація → пробіли, `’` → `'`, згортання зайвих пробілів.
- `SplitClauses`: поділ на речення за `. ! ? ; … \n \r :`.
- Один клас → `ClassifyClause`. Кілька класів: кожен класифікується окремо; службові/етикетні фрагменти (`друже`, `nomad`, `будь ласка` тощо) ігноруються; якщо є змістовний клас без локального наміру — результат `None`, щоб змішане повідомлення з реальним питанням (`Привіт! Розкажи цікавий факт…`) не перехоплювалося привітанням; наявність привітання виставляє `Greeted = true`.
- Пріоритети об'єднання намірів (від вищого): `memory_refusal` → `capabilities` → `identity` → `help` → `help_offer` → `apology` → `repeat` → `version` → `model` → `status` → `time` → `memory_recall` → `negate` → `thanks` → `confirm` → `farewell` → `clarify` → `arithmetic` → `greeting`.
  - `capabilities` вище за `identity`: явне питання про можливості (`What is NOMAD? Tell me about your capabilities`) дає відповідь про можливості, тоді як `Привіт! Ти хто?` (ідентичність + привітання) дає відповідь про ідентичність.
  - `greeting` — найнижчий серед змістовних, тому не перекриває конкретний намір; `Greeted` лише додає привітання до відповіді про ідентичність.
- Підтримка uk/ru/en, різного регістру, зайвих пробілів, розділових знаків, розмовних формулювань.

### 5.2. Маршрутизація відповідей

`ChatService.BaseReply` виконує `switch (intent.Kind)`:

| Інтент | Відповідь | LLM |
|---|---|---|
| `identity` | `ChatTexts.Identity(lang, intent.Greeted)` — коротко: `NOMAD AI`, версія, призначення; без каталогу модулів | ні |
| `capabilities` | `CapabilitiesSummary` (короткий перелік можливостей) + `Help` | ні |
| `help_offer` | `ChatTexts.HelpOffer(lang)` | ні |
| `greeting` | `ChatTexts.Greeting(lang, LlmProvider.Status)` | ні |
| `thanks` / `farewell` / `apology` / `confirm` / `negate` / `repeat` | відповідні локальні шаблони | ні |
| `version` / `model` / `status` / `arithmetic` / `time` / `memory_recall` / `memory_refusal` / `clarify` | наявні локальні обробники (без змін у поведінці) | ні |
| `help` (лише як локальний намір; команда `/help` обробляється окремо) | повна довідка | ні |
| `None` | далі: follow-up за контекстом → пошук у базі знань → Memory Context → чесна базова відповідь `UnknownAnswer` (з фактичним `LLM: <status>`) або LLM, якщо налаштована | за потреби |

`Orchestrator.ResolveEffectiveRoute` співвідносить `identity` із `SystemInfo`, а `apology`/`help_offer` — із `BaseReply`; `SystemQueryRegex` доповнено формулюваннями ідентичності.

### 5.3. Відповідність вимогам якості

- Першопричину усунуто: єдина класифікація з явними пріоритетами замість двох копій regex-евристик.
- Немає спеціальної обробки лише для `Привіт! Ти хто?`: працюють загальні правила для привітань, ідентичності, можливостей, допомоги, подяки, прощання, вибачення, підтвердження/заперечення тощо.
- Локальні відповіді не потребують інтернету, GGUF чи llama-server.
- Команди `/help`, `/capabilities`, `/status` та інші не перехоплюються класифікатором (обробляються до `GenerateReplyAsync`).

## 6. Результати тестів

### 6.1. Збірка

`dotnet build Nomad.slnx -c Release --no-restore` (SDK 10.0.405): **PASS**, 0 попереджень, 0 помилок (після фінальної зміни пріоритетів).

### 6.2. Цільові xUnit-прогони (Release, тайм-аут 300 с)

| Прогін | Фільтр / обсяг | Результат | Примітка |
|---|---|---|---|
| run1 | `ChatDiag01Tests` (перша версія з великою кількістю `InlineData`, що створювали новий застосунок на кожен випадок) | **TIMEOUT** (300 с, exit 124) | Не зараховано; тест мовних варіацій перероблено на один `Fact` із циклом в одному застосунку; перезібрано |
| run2 | `ChatDiag01Tests` | **95/95 PASS** (45 с) | До зміни пріоритету `capabilities`/`identity` |
| run3 | `Fix21Tests|HelpTextTests|BuiltInWebChatHelpTests|Stabilization01Tests` | **48/48 PASS** (2 м 35 с) | До зміни пріоритету |
| run4 | `MinimalChatTests` | 8/9 — 1 падіння | `Chat_Languages_Detect_ManualSwitch_AndExplicitRequest`: `What is NOMAD? Tell me about your capabilities` очікував `Available now`; виправлено пріоритетом `capabilities` > `identity` |
| run5 | `MinimalChatTests|ChatDiag01Tests.Classifier` | **99/99 PASS** (56 с) | Після виправлення пріоритету |
| run6 | `ChatDiag01Tests|Fix21Tests|HelpTextTests|Stabilization01Tests` | **140/140 PASS** (3 м 12 с) | Фінальний цільовий прогін |
| run7 | `OrchestratorTests|ApiIntegrationTests|TranslationTests` | **87/87 PASS** (1 м 54 с) | Регресія оркестратора, API/спільного чату, перекладу |

Нові тести `ChatDiag01Tests` покривають:

- розпізнавання локальних інтентів uk/ru/en і те, що звичайні запитання (`Яка погода на Марсі?`, `Розкажи цікавий факт про космос`, `Привіт! Розкажи…`, `Привіт! Ти хто? Що таке квантова фізика?`) не перехоплюються;
- `Greeted` для повідомлень із привітанням;
- таблицю приймання ТЗ без LLM (10 рядків + `/help` + `/capabilities`);
- мовні варіації (регістр, пробіли, пунктуація, кілька речень, розмовні формулювання);
- змішані повідомлення з реальним питанням;
- роботу з LLM через `FakeLlm` (`ILlmProvider`): локальні інтенти лишаються `base` з 0 викликів LLM; складний запит передається до LLM; `/help` не перехоплюється; виняток провайдера → базова відповідь + `LlmNotice` зі згадкою недоступності; привітання під час збою; відновлення після повернення LLM;
- суміжні базові можливості: арифметика, час, версія, повтор, `/search`, `memory_recall`, `language_switch`.

### 6.3. Таблиця приймання ТЗ — реальний `app/nomad.exe` без LLM

Запуск: `app/nomad.exe chat --root .tmp-chat-diag-01/real` (ізольований корінь, порт 8472, `LLM: NOT CONFIGURED`, exit 0; лог `.tmp-chat-diag-01/real-out.log`).

| # | Повідомлення | Очікування | Фактичний результат | Статус |
|---|---|---|---|---|
| 1 | `Привіт! Ти хто?` | Привітання + коротка ідентичність | `Привіт! Я NOMAD AI — локальний інтелектуальний асистент (версія 2.1.0)…` (без каталогу) | **PASS** |
| 2 | `Привіт!` | Привітання | `Вітаю! Я NOMAD — локальний помічник…` | **PASS** |
| 3 | `Як тебе звати?` | `NOMAD AI` | `Я NOMAD AI — локальний інтелектуальний асистент…` | **PASS** |
| 4 | `Що ти вмієш?` | Короткий перелік можливостей | `Доступно зараз:` + перелік можливостей | **PASS** |
| 5 | `Дякую!` | Відповідь на подяку | `Будь ласка! Якщо потрібно щось іще — запитуйте…` | **PASS** |
| 6 | `Бувай!` | Коректне прощання | `До побачення! Якщо знадоблюся — повертайтеся…` | **PASS** |
| 7 | `Допоможи мені` | Пропозиція допомоги | `Радий допомогти! Опишіть, будь ласка, що саме потрібно…` | **PASS** |
| 8 | `/help` | Повна довідка | `NOMAD CHAT — базовий режим (без LLM)` + повний список команд | **PASS** |
| 9 | `/capabilities` | Перелік можливостей | `Каталог можливостей NOMAD (реальні статуси): …` | **PASS** |
| 10 | `Яка погода на Марсі?` | Коректний fallback без LLM | `Я не знаю відповіді на це питання… працює у базовому режимі без LLM (LLM: NOT CONFIGURED), тому я не вигадую відповідь.` | **PASS** |

Додатково в тому ж запуску: `Ти хто?` → ідентичність; `Вибач.` → `Нічого страшного! Я тут, щоб допомогти…`; `Ні, не потрібно.` → `Гаразд, не наполягаю…`; `Так, добре.` → `Добре, прийнято.`; `Розкажи цікавий факт про космос` → чесний fallback; `Hello! Who are you?` → англійська ідентичність; `What can you do?` → `Available now:` + перелік; `Thanks!` → `You're welcome!…`. Старого каталогу у відповіді на `Привіт! Ти хто?` немає.

### 6.4. Мовні тести

Покрито uk/ru/en: різний регістр (`ПРИВІТ!`, `WHO ARE YOU?`), зайві пробіли, пунктуація (`Привіт!!!`, `Ти хто?`), кілька речень (`Привіт! Ти хто?`), розмовні формулювання (`Допоможи мені`, `Помоги мне`, `Вибач.`, `Ні, не потрібно.`, `Так, добре.`, `Привет! Ты кто?`, `Кто ты такой?`). Перевірено юніт-тестами `ChatDiag01Tests` і реальним CLI (`real-out.log`).

### 6.5. Робота з LLM

**LLM вимкнена (реальний CLI, `LLM: NOT CONFIGURED`):** усі 10 рядків таблиці ТЗ, мовні варіанти й `/help`, `/capabilities` — PASS; звернень до LLM немає.

**LLM підключена (юніт-тести з `FakeLlm`):** локальні інтенти лишаються `base`, `llm.Calls == 0`; складний запит передається до LLM; `/help` не перехоплюється; виняток провайдера → базова відповідь + `LlmNotice` (містить «недоступна»), привітання під час збою працює; після відновлення провайдера складний запит знову йде до LLM — PASS.

**LLM підключена (реальний CLI, локальна Qwen3.5-0.8B):** ізольований корінь `.tmp-chat-diag-01/real-llm` (порт 8473; `config/nomad.local.json` — копія робочого, junction `models`/`engines`; `LLM: READY`, `Переклад: AVAILABLE`; `.tmp-chat-diag-01/real-llm-out.log`, exit 0): `Привіт! Ти хто?` → базова ідентичність; `Що ти вмієш?` → базовий перелік можливостей; `/ai start 2` → `Модель запущено: Qwen3.5-0.8B`; складний запит `Напиши одне коротке речення про осінь.` → відповідь локальної LLM (`NOMAD> Осін…`); `Дякую!` → базова подяка (без LLM); `/ai stop` → процес зупинено. Залишкових процесів `nomad`/`llama-server` немає.

### 6.6. Регресійні перевірки

| Область | Перевірка | Результат |
|---|---|---|
| CLI CHAT | Реальний `app/nomad.exe` (без LLM і з LLM), `MinimalChatTests`, `ChatDiag01Tests` | **PASS** |
| WEB CHAT / API | Спільний `ChatService` і `NomadApiHost`; `ApiIntegrationTests`, `BuiltInWebChatHelpTests`, `MinimalChatTests` | **PASS** (окремий браузерний прогін не виконувався; веб-шар не змінювався) |
| Історія розмов | `ApiIntegrationTests`, `MinimalChatTests`, реальний CLI (історія в SQLite ізольованих коренів) | **PASS** |
| Команди чату | `/help`, `/capabilities`, `/status`, `/search`, `/ai start|stop`, `/exit`; `HelpTextTests`, `BuiltInWebChatHelpTests` | **PASS** |
| Базові відповіді без LLM | `ChatDiag01Tests`, `Fix21Tests`, `Stabilization01Tests`, реальний CLI | **PASS** |
| Переклад | `TranslationTests` (у складі run7) | **PASS** |
| Пошук у базі знань | `Stabilization01Tests`, `ChatDiag01Tests.AdjacentBaseFeatures_StillWork_AfterRoutingFix`, `ApiIntegrationTests` | **PASS** |
| Memory Context | `ChatDiag01Tests` (`memory_recall`), `ApiIntegrationTests` | **PASS** |
| Локальна LLM | `FakeLlm`-тести + реальний CLI з Qwen3.5-0.8B | **PASS** |
| Оркестратор | `OrchestratorTests` (у складі run7) | **PASS** |

## 7. Відомі обмеження та невирішені проблеми

- Повний набір тестів не запускався: попередні повні прогони перевищували ліміт 300 с; заміщено цільовими прогонами run2–run7 (разом 374 виконання без урахування невдалого run1/run4).
- Інтерактивний ручний ввід у Windows Terminal/CMD окремо не перевірявся (BL-97, UNVERIFIED); перевірено реальний `app/nomad.exe` із перенаправленим UTF-8 stdin/stdout.
- Окремий браузерний прогін WEB CHAT не виконувався; перевірено спільний `ChatService`/API тестами (веб-шар не змінювався).
- Класифікатор — евристичний (regex/таблиці слів, без ML): покриття обмежене передбаченими формулюваннями; невідомі фрази чесно переходять до бази знань/LLM/fallback. Додавання нових синонімів — у `ChatIntentClassifier`.
- Повідомлення зі змістовним запитанням поруч із привітанням/ідентичністю навмисно не перехоплюються локальним інтентом і обробляються далі (LLM/база знань/fallback).
- Якість відповіді локальної Qwen3.5-0.8B на складний запит (повторюваність) не є предметом цього ТЗ і не впливає на маршрутизацію.
- Тимчасові корені `.tmp-chat-diag-01` залишено (ігноруються git); `real-llm/models` і `real-llm/engines` — junction на робочі каталоги, не видаляти рекурсивно без зняття junction (BL-78).
- Робочі `config/`, `data/`, `models/`, `engines/` не змінювалися; усі реальні запуски — лише з явним `--root`.

## 8. Статус виконання

**IMPLEMENTED / READY FOR ACCEPTANCE.** `ACCEPTED` не оголошено — рішення за власником.

- **IMPLEMENTED:** так — єдиний `ChatIntentClassifier`, перероблений `BaseReply`/`IsDeterministicIntent`, нові локальні інтенти й тексти, оновлений `Orchestrator`, тести, документація, `app/` перепубліковано.
- **TESTED:** Release build 0/0; цільові xUnit run6 140/140, run7 87/87, run5 99/99; реальний CLI без LLM і з локальною LLM.
- **TEST RUNS:** 1 фінальна збірка + 7 xUnit-прогонів (1 TIMEOUT, 1 часткове падіння виправлено) + 2 реальні CLI-запуски (без LLM, з LLM), усі в межах 300 с.
- **TIMEOUTS:** 1 (run1, тестовий прогін; не дефект продукту; виправлено переробкою тесту).
- **FIXED:** 3 (регресія `Кто ты такой?` → `кто` в `IdentityRegex`; `Помоги мне` → `мне` в `HelpOfferRegex`; пріоритет `capabilities` > `identity` для `What is NOMAD? Tell me about your capabilities`).
- **DEFERRED:** повний набір тестів (перевищує 300 с); ручний інтерактивний ввід (BL-97); окремий браузерний прогін WEB CHAT; прибирання `.tmp-chat-diag-01` (BL-78).
- **BLOCKERS:** немає.
- **MINI-TASK:** `NO APPLICABLE DEFECTS` (BL-97, BL-78 — не діючі дефекти поточного модуля; ураховано як обмеження).
- **RESOURCE STATUS:** збірка/тести/CLI використовували доступні CPU/RAM без штучних обмежень; локальна LLM — CPU-only; залишкових процесів `nomad`/`llama-server` немає; робочі дані не змінювалися.
- **FINAL STATUS:** IMPLEMENTED / READY FOR ACCEPTANCE.
