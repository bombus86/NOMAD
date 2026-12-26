# ADVANCED-01G.7 — WEB SEARCH & BROWSER ENGINE — STABILIZATION

> **Примітка від 2026-12-26 (після ТЗ «усунення застарілих ресурсних обмежень»).** Згадки про профіль `LOW_RESOURCE` у §3.3, §3.4, §5 та перелік змінених файлів відображають стан на момент завершення 01G.7 (12:48). Після цього профіль за замовчуванням — `STANDARD` (`LOW_RESOURCE` лише як явний вибір власника в `resources.profile`), обов'язковий резерв 20 % RAM і ліміт CPU 50 % скасовано, адаптивні резерви — 3 % RAM і 1–2 GiB диска; BL-79 закрито. Актуальний стан: [RESOURCE-LEGACY-LIMITS.md](RESOURCE-LEGACY-LIMITS.md).

**PARTIAL / READY FOR ACCEPTANCE.** Реальне відкриття HTTPS-сторінок, обробка мережевих помилок, тайм-аутів, лімітів розміру, скасування (Browser Engine stop, обрив клієнта під час fetch і під час очікування LLM), реальний локальний висновок LLM (CPU-only, llama.cpp) і портативний запуск перевірено наживо. Реальний пошук Brave і, отже, повний наскрізний ланцюжок «пошук → відкриття → LLM → відповідь із джерелами» **не перевірено** через відсутність ключа `NOMAD_SEARCH_API_KEY`. Приймання виконує власник.

## 1. Що реалізовано та виправлено

Код вебмодуля, пошуку, браузера й інтеграції `/web` у цьому підетапі не переписувався: спершу перевірено наявний стан на ізольованих коренях, потім — на реальних мережевих перевірках. Реальних дефектів продукту в обсязі 01G.7 не підтверджено (усі розбіжності першого прогону були помилками очікувань тестових перевірок, а не коду).

За змінами власника (адаптивна політика ресурсів, §8 ТЗ у редакції власника) виконано:

- `resources.cpuLimitPercent` типово `100` — адаптивний режим: штучне обмеження CPU не застосовується (повне використання); явні 5–99 зберігають жорсткий ліміт через Job Object; на Windows Job Object створюється лише для гарантованого завершення дочірніх процесів.
- `resources.ramReservePercent` типово `0` — адаптивний резерв 3 % від загальної RAM (`ResourcePolicy.AdaptiveRamReservePercent`); явні 1–60 — як задано.
- `resources.diskReserveGb` типово `0` — адаптивний захист від переповнення: 0,5 % обсягу тому, затиснуто в 1–2 GiB; фіксованого порога 10 ГБ більше немає; явне значення > 0 — як задано.
- Узгоджено всі споживачі резервів: `ResourcePolicy`, `AdaptiveResourceManager`, `LocalAiService`, `LocalEmbeddingProvider`, `ToolBrokerService`, `WebModule` (кеш сторінок), `SystemStatusService`.
- `config/nomad.json`: `resources` = `AUTO / 100 / 0 / 0`. Робочий `config/nomad.local.json` і `data/nomad.db` не змінювалися.

## 2. Змінені файли

- `src/Nomad.Core/Configuration/NomadConfig.cs` — типові значення та діапазони валідації `ResourcesConfig`.
- `src/Nomad.Core/Resources/ResourcePolicy.cs` — ефективні (адаптивні) резерви RAM/диска, адаптивний режим CPU.
- `src/Nomad.Chat/Resources/AdaptiveResourceManager.cs` — ефективний резерв у розрахунках і поясненнях.
- `src/Nomad.Ai/LocalAiService.cs` — бюджет RAM, перевірка ресурсів, потоки, тексти пояснень.
- `src/Nomad.Ai/LocalEmbeddingProvider.cs` — резерв RAM і потоки за адаптивною політикою.
- `src/Nomad.Chat/Tools/ToolBrokerService.cs` — резерв у перевірці ресурсних вимог інструментів.
- `src/Nomad.Chat/Web/WebModule.cs` — адаптивний резерв диска для кешу сторінок.
- `src/Nomad.Api/SystemStatusService.cs` — критерій `resourceOk` і тексти статусу для адаптивного режиму.
- `config/nomad.json` — `resources: 100 / 0 / 0`.
- `app/` — перепубліковано (`tools/build-portable.ps1`, self-contained win-x64 Release; 356 файлів, 119 МБ; конфіг/БД/логи всередині відсутні, тестових токенів немає).
- `docs/ADVANCED-01G.7.md` (новий), `STATUS.md`, `EVENT_LOG.md`, `docs/MODIFIED_FILES.md`, `BACKLOG.md`.

## 3. Перевірки

### 3.1. Збірка й автоматичні тести (моки / in-process)

- Release build після змін: **PASS**, 0 попереджень, 0 помилок.
- Цільовий запуск xUnit (фільтр `Web|Browser`): **252/252 PASS** (2 хв 19 с).
- Цільовий запуск xUnit (фільтр `ResourceAdaptive|Config|LocalAi`): **39/39 PASS** (1 хв 49 с).
- Запуски через обгортку `.tmp-01g7/test.ps1`: тайм-аут 300 с, перевірка вільної RAM і місця на диску; перевищень не було. Повна регресія не запускалася (NEQCS: 2–3 цільові запуски на підетап).
- Ці тести використовують тестову (mock) LLM, mock-пошук і mock-сторінки; вони не замінюють реальну інтеграційну перевірку.

### 3.2. Реальні мережеві перевірки (ізольований корінь `.tmp-01g7/real`, порт 8431, `web.provider=http`, `toolBroker.allowNetwork=true`, тайм-аут 8 с, embedding вимкнено, моделі з `D:\AI Model` без копіювання)

Скрипт `.tmp-01g7/real_checks.py`, результат **31/31 PASS** на фінальній збірці (`.tmp-01g7/real-checks-adaptive.log`):

- `web.status`: READY, провайдер `http`, транспорт AVAILABLE, `realSearchAvailable=false`, `searchApiKeyConfigured=false`, попередження `search_api_key_missing`.
- `web.search` без ключа → `WEB_PROVIDER_KEY_MISSING`; результати не вигадуються, тихого переходу на mock немає.
- `/web status|search|research|open|ask|cancel` через API: очікувані відповіді; `/api/web-research/cancel` без активної операції → `{"cancelled": false}`.
- Реальні HTTPS-сторінки: example.com (200, 577 Б, 156 символів, «Example Domain»), Wikipedia «Example Domain» (7237 символів), iana.org (2993 символи).
- Переадресації: `http://github.com/` → `https://github.com/` (200, 3853 символи); httpbingo redirect-to → example.com; переадресація на JSON відхилена політикою (`WEB_CONTENT_TYPE_NOT_ALLOWED`).
- Помилки: HTTP 404, 403, 429, 503 → `WEB_FETCH_FAILED` з кодом у тексті; тайм-аут 8 с на `httpbin.org/delay/10` → `WEB_TIMEOUT` за 8,07 с; сторінка w3.org ~16 МБ → `WEB_RESPONSE_TOO_LARGE` (ліміт 2 МБ); після помилок наступний fetch працює.
- Захист мережі не ослаблено: `http://127.0.0.1:8431/` → `WEB_PORT_NOT_ALLOWED`, `http://127.0.0.1/` → `WEB_ADDRESS_BLOCKED`.
- Browser Engine: create-session → open-tab → реальна навігація example.com (OK, 200) → stop під час отримання `httpbin.org/delay/10` (`STOPPED` за 1,52 с) → новий перехід після stop (OK, 200) → close-session.
- Обрив клієнтом `web.fetch` на повільній сторінці (2,56 с) → наступний fetch 200.

### 3.3. Реальна локальна LLM (той самий ізольований корінь, CPU-only)

- Модель: `qwen2.5-0.5b-instruct`, файл `D:\AI Model\qwen2.5-0.5b-instruct-q4_k_m.gguf` (468,6 МБ, GGUF v3, архітектура qwen2, квантування **Q4_K_M** за метаданими, оцінка пам’яті ~667 МБ, контекст 32768 → робочий 4096).
- Runtime: `engines/llama.cpp/b13368-cpu-x64/llama-server.exe` (b13368), лише 127.0.0.1, прапорці `-ngl 0 -t 4 -np 1 --no-webui --reasoning-budget 0`, `--api-key` випадковий; завантаження моделі не копіюється, автоматичного завантаження немає.
- Реальна відповідь на питання «Що таке DNS? Дай коротку відповідь одним-двома реченнями.»: **52,92 с**, статус LLM `LOADED`, відповідь отримано (якість 0.5B-моделі низька, але це справжня генерація). Ресурси на момент запуску: вільно 2,2 ГБ RAM, адаптивний резерв 3 % (0,23 ГБ), `cpuLimitPercent=100`, `cpuLimitEnforced=false`, профіль `LOW_RESOURCE`.
- Обрив клієнтом під час генерації (`.tmp-01g7/cancel_llm.py`): запит на довгий твір обірвано на 4,06 с → runtime живий (той самий PID), наступний короткий запит «Скажи одне слово: так» → 200 за **0,77 с**, відповідь «Так»; у розмові залишилося лише повідомлення користувача (відповідь не записана). Зависання немає.

### 3.4. CLI

- Ізольований корінь `.tmp-01g7/cli` (порт 8432), `nomad.exe chat` з перенаправленим stdin: `/web status` → «Вебмодуль: READY; провайдер: http; мережа: дозволена; реальний пошук: ні.»; `/web search` і `/web research` → `WEB_PROVIDER_KEY_MISSING`; `/web open 1` → «Немає такого результату…»; `/web ask` → «Немає прочитаних джерел…»; `/web cancel` → «Активної операції немає.»; `/exit` → код 0.
- `Start-Dev.bat status` (корінь через `NOMAD_ROOT`): код 0, корінь визначено з Environment, адаптивні ресурси в статусі.
- `Start.bat status` на робочому корені `D:\NOMAD AI CHAT\NOMAD`: код 0, корінь Marker, API 8420, CPU-ліміт 100 % (не активний), резерв RAM 3 %, резерв тому 2 GiB, профіль `LOW_RESOURCE`.

### 3.5. Портативна збірка

- Пакет: `D:\NOMAD AI CHAT\NOMAD\app` (оновлений 2026-12-26 12:41) + `Start.bat` / `Start.ps1` у корені; `web/index.html` береться з кореня.
- Перенесений тестовий корінь із кирилицею та пробілами в шляху `.tmp-01g7/Портативний корінь 01/NOMAD` (свіжа копія `app/`, `engines/`, `web/`, конфіг без шляхів розробника, `ai.runtimePath="engines/llama.cpp/b13368-cpu-x64"`):
  - `Start.bat status` → код 0, корінь Marker, БД v9, API 8433, CPU-ліміт 100 % (не активний), резерв RAM 3 %, том D: резерв 2 GiB;
  - `Start.bat serve` → `/health` 200, `GET /` 200 (317 912 Б), `web.status` provider `http` READY, реальний `web.fetch` `https://example.com/` → 200, `realFetch=true`, `isMock=false`, 156 символів; `cache/`, `data/logs/`, `data/nomad.db` створено всередині кореня;
  - CLI у перенесеному корені (`app\nomad.exe chat < файл`): `/web status`, `/web search`, `/web open 1`, `/web cancel` — очікувані відповіді, код 0.
- `Start.bat chat` із перенаправленим stdin через `cmd /c` із Git Bash у шляху з кирилицею не передав ввід (процес завершився після запрошення); те саме з `app\nomad.exe chat` працює. Це особливість тестової обгортки, а не продукту; інтерактивний `Start.bat chat` раніше перевірено вручну.
- У `app/Nomad.Ai.dll` (та інших DLL/PDB) є лише вбудований шлях PDB часу складання (`D:\NOMAD AI CHAT\NOMAD\src\...\obj\Release\net10.0\*.pdb`); функціональної залежності від шляху розробника немає — пакет працює в перенесеному корені.
- Синтаксис вбудованого JS у `web/index.html` (290 696 Б, 1 inline-скрипт) перевірено `node --check`-еквівалентом: OK; токенів/секретів у `web/index.html` немає.

## 4. Що не перевірено і чому

- **Реальний пошук Brave** — BLOCKED: змінна `NOMAD_SEARCH_API_KEY` відсутня в оточенні (User/Machine/Process), ключ не знайдено й на диску. `api.search.brave.com` без ключа відповідає 422. Результати пошуку не вигадувалися, mock не підставлявся.
- **Повний наскрізний цикл `/web research` із реальними джерелами** (пошук → відкриття → локальна LLM → відповідь із джерелами) — NOT VERIFIED: блокується відсутністю ключа пошуку. Окремі ланки перевірено наживо (реальний fetch, реальна LLM, передавання вебтексту як недовірених даних і джерела `web-read` — in-process тестами).
- **`/web cancel` під час активного очікування LLM у вебоперації** — перевірено лише in-process тестом із mock-LLM (`OneShotAndCancellationWorkWithoutExternalNetwork`, у складі 252/252) і реальним обривом клієнта під час генерації; у реальній інтеграції активна `/web`-операція до LLM не доходить без пошуку. Mock-провайдер не можна поєднати з `allowNetwork=true` (валідація конфігурації), тому окремий реальний корінь із mock + LLM не створювався.
- **Візуальний прогін WEB-інтерфейсу** (вкладки «Вебдослідження», кнопка скасування) вручну в браузері не виконувався; перевірено віддачу `GET /`, синтаксис JS і API-паритет.
- **Повна регресія** не запускалася (NEQCS); перевірено цільові набори.

## 5. Відомі обмеження

- Типова конфігурація лишається безпечною: `web.provider=mock`, `toolBroker.allowNetwork=false`; реальний пошук потребує явного ввімкнення й ключа.
- Реальний пошук підтримує лише Brave Search API; ключ — лише зі змінної середовища.
- `/web cancel` скасовує операцію в межах діалогу; для скасування запиту в CLI також працює Ctrl+C (обрив HTTP-виклику).
- Адаптивна політика: на слабких машинах (2 ядра / 4 потоки, 7,8 ГБ) профіль `LOW_RESOURCE`, але штучних лімітів немає; за нестачі RAM NOMAD відмовить із поясненням і альтернативами, а не зависне.
- Вбудований шлях PDB у DLL — косметична особливість складання.

## 6. Портативна збірка

- Робочий пакет: `D:\NOMAD AI CHAT\NOMAD\app` (Release, self-contained win-x64, 356 файлів, 119 МБ), запуск — `Start.bat` (портативний) або `Start-Dev.bat` (режим розробки).
- Перевірений перенесений корінь: `D:\NOMAD AI CHAT\NOMAD\.tmp-01g7\Портативний корінь 01\NOMAD` (тимчасова копія для перевірки; після перевірки видалена).

## 7. Залишок завдань для власника

1. Задати ключ Brave Search у змінній середовища `NOMAD_SEARCH_API_KEY` (не в конфігах/репозиторії) і перезапустити NOMAD.
2. У своєму `config/nomad.local.json` (або в конфігурації) явно ввімкнути `web.enabled=true`, `web.provider=http`, `toolBroker.allowNetwork=true` і виконати `/web research <запит>` — це закриє єдиний непідтверджений блокер (реальний пошук + наскрізний цикл).
3. Вирішити, чи залишати адаптивні типові значення `resources` (100/0/0); за потреби явно задати `cpuLimitPercent` 5–99, `ramReservePercent` 1–60, `diskReserveGb` > 0.
4. Ухвалити рішення про приймання підетапу. Наступний підетап не розпочинати без рішення власника.
