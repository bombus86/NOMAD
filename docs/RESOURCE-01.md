# NOMAD BI 2.1 — RESOURCE-01: адаптивне керування ресурсами (BL-77)

**Дата:** 2026-12-24 (UTC+02:00) · **Версія:** 2.1.0 (EMBEDDING-01) · **Схема БД:** v9 (не змінювалася)
**ТЗ:** `C:\RESOURCE-01 — Adaptive Resource Management.txt` (RESOURCE-01 / BL-77)
**Статус:** **IMPLEMENTED / READY FOR ACCEPTANCE** (рішення за власником)
**Корінь під час сесії:** `C:\NOMAD` · **Перенесена копія для приймання:** `C:\RESOURCE-01\Перенесений корінь 01\NOMAD`

---

## 1. Мета та результат

NOMAD адаптується до комп'ютера, а не комп'ютер до NOMAD: режим роботи моделей визначається за **фактично доступними ресурсами** (вільна RAM, резерв політики, очікуваний слід моделей), а не за назвою CPU чи загальним обсягом пам'яті. Закрито BL-77 (embedding-сервер залишався активним після пошуку й блокував запуск LLM на машинах з обмеженою RAM).

| Режим | Коли обирається | Що відбувається |
|---|---|---|
| **PARALLEL** | обидві моделі вміщуються з резервом (або LLM уже завантажена) | LLM і embedding працюють одночасно, залишаються в пам'яті, повторно використовуються між запитами (без перезапусків) |
| **SEQUENTIAL** | разом не вміщуються, але LLM окремо вміщується | 1) embedding-модель активна → пошук; 2) результати пошуку збережено; 3) embedding-процес коректно завершено (звільнено ~321 МБ); 4) **повторна перевірка RAM** після завершення процесу (до 4 с); 5) запуск LLM; 6) відповідь за знайденими матеріалами — **без повторного введення запиту**; якщо LLM уже була завантажена, а embedding поруч не вміщується — LLM завершується перед пошуком і запускається знову після звільнення embedding |
| **REFUSED** | критично мало RAM: навіть одна LLM не вміщується з резервом | контрольована відмова з поясненням (числа RAM, резерв, оцінка моделі), відповідь базовим механізмом, результати пошуку збережено; LLM не запускається, embedding після формування відповіді звільняється |
| **DIRECT** | LLM/embedding не задіяні або потребу неможливо оцінити | ресурсне рішення не потрібне (поведінка як раніше) |

Правила виконано: жодних примусових завершень сторонніх процесів; зміни в робочому NOMAD не зачіпають глобальні налаштування ОС і ліміти, задані користувачем (`ResourcesConfig` AUTO/50/20/10 не змінювався); схема БД і функціональність не змінювалися.

---

## 2. Політика розробки (скасування штучних обмежень для AI-розробника)

- Розробка, збірка, тести й публікація виконувалися з використанням усіх доступних ресурсів комп'ютера: без штучних лімітів CPU/RAM, повний прогін тестів (237 тестів), повна компіляція, паралельні процеси, реальні моделі під час E2E. Для тестів CPU-ліміт Job Object вимкнено (`applyCpuLimit: false`), для робочого застосунку — чинні налаштування користувача.
- Обмеження робочого NOMAD (профіль, CPU-ліміт, RAM-резерв) не є обмеженнями розробника й не змінювалися.
- Для збірки/тестів у середовищі встановлено **.NET SDK 10.0.405** у профіль користувача (`C:\Users\bombu\.dotnet\`, zip 303 609 984 Б, sha512 `0f6f74b00a3a6105…`) — це інструмент розробки, не залежність portable-поставки: `Start.bat` → `app\nomad.exe` (self-contained) SDK не потребує. Глобальних інсталяцій/змін системних налаштувань не виконувалося.

---

## 3. Що змінено (мінімальний обсяг, без розширення на побічні покращення)

### Новий код

| Файл | Призначення |
|---|---|
| `src\Nomad.Chat\Resources\AdaptiveResourceManager.cs` | **NEW** — чисті рішення `DecideForLlm` / `DecideForEmbedding` (режим, код причини, пояснення, числа RAM), `PrepareForEmbedding` (фаза 1: за потреби звільняє LLM перед семантичним пошуком), `PrepareForLlmAsync` (фаза 2: PARALLEL → дозвіл; SEQUENTIAL → звільнення embedding → повторна перевірка RAM → дозвіл/відмова; REFUSED → відмова), `ReleaseEmbeddingAfterRefusal`, `RecordRequestResult`, `RefusalExplanation`. Усі події — у наявний журнал (`INomadLog` джерело `resources` + `system_events` kind `resources`/`request`, source `adaptive`) |
| `src\Nomad.Ai\AdaptiveContracts.cs` | **NEW** — `ModelMemoryPlan`, `IAdaptiveLlmControl`, `IAdaptiveEmbeddingControl`, `IResourceReleasableModel`, `AdaptiveMemoryEstimate.EstimateMb` (`ceil(МБ×1.15)+128`) |

### Змінений код

| Файл | Зміна |
|---|---|
| `src\Nomad.Core\Resources\ResourcePolicy.cs` | контрольована імітація ресурсів `ResourceSimulation` (явно або через `NOMAD_RESOURCE_SIM_TOTAL_MB` / `NOMAD_RESOURCE_SIM_AVAIL_MB`), реєстр сліду моделей у пам'яті (`SetModelFootprint` / `ClearModelFootprint` / `ModelsFootprintMb`), `ResourceSnapshot.RamSimulated` і `ModelsFootprintGb`; в імітації доступна RAM = задана − слід активних моделей (як у справжній ОС); реальний режим читає фактичну пам'ять ОС, як і раніше |
| `src\Nomad.Ai\LocalAiService.cs` | реалізує `IAdaptiveLlmControl`: `GetMemoryPlan()` (оцінка МБ, стан, назва моделі), `ReleaseForResources(reason)` (коректна зупинка власного дочірнього процесу, без позначки «зупинено користувачем»), `RecordResourceRefusal(message)`; реєструє/знімає слід `llm` |
| `src\Nomad.Ai\LocalEmbeddingProvider.cs` | реалізує `IResourceReleasableModel`: `ReleaseForResources(reason)` — коректне завершення власного embedding-процесу, скидання прапорця «зупинено користувачем» (наступний пошук автоматично підніме сервер), зняття сліду `embedding` |
| `src\Nomad.Chat\Embedding\EmbeddingService.cs` | реалізує `IAdaptiveEmbeddingControl`: `GetMemoryPlan()` (оцінка за розміром файлу моделі, стан провайдера), `ReleaseForResources(reason)` (спершу зупиняє фонову індексацію, потім звільняє провайдер) |
| `src\Nomad.Chat\ChatService.cs` | `RequestId` у діагностиці запиту; `AdaptiveResources` (проксіда до Orchestrator); `LlmProviderOverride` (internal, для тестів); `TryLlmReplyAsync` формує запит до LLM (разом із пошуком у базі знань) **до** адаптивної підготовки, далі `PrepareForLlmAsync`; відмова → базова відповідь + `LlmNotice` з поясненням + `ReleaseEmbeddingAfterRefusal`; результат запиту фіксується `RecordRequestResult` |
| `src\Nomad.Chat\Orchestrator.cs` | властивість `Adaptive`; перед кроком 4 (пошук у базі знань) — `PrepareForEmbedding()`, якщо семантичний канал задіяний |
| `src\Nomad.Api\NomadApplication.cs` | створює `AdaptiveResourceManager`, підключає до `ChatService`; `Create(root, applyCpuLimit, resourceSimulation)`; на старті пише в журнал виявлені ресурси (`resources`/`adaptive`, phase `startup`, `simulated`) |

### Тести

| Файл | Зміна |
|---|---|
| `tests\Nomad.Tests\ResourceAdaptiveTests.cs` | **NEW** — 8 тестів: рішення `DecideForLlm` (PARALLEL/SEQUENTIAL/REFUSED за фактично вільною RAM), `DecideForEmbedding` (звільнення LLM лише за потреби), імітація ресурсів і слід моделей, **TEST-01** паралельний режим (обидві моделі активні, повторне використання без перезапусків), **TEST-02** послідовний режим (порядок `embed.query… → embed.stop → llm.start → llm.complete`, джерела збережено, повторна перевірка RAM, другий запит звільняє LLM перед пошуком), контрольована відмова, відмова з активним embedding (embedding звільняється після базової відповіді, слід 0), **TEST-03** портативність (перенесений корінь із пробілами й кирилицею, відносний локальний конфіг без змін) |

### Документація та постачання

`docs\RESOURCE-01.md` (цей звіт), `STATUS.md`, `BACKLOG.md`, `docs\NOMAD_DEV_LOG.md`, `docs\MODIFIED_FILES.md`, `docs\TEST_RESULTS.md`; `app\` перепубліковано (356 файлів, 122 787 928 Б).

**Не змінювалися:** схема БД (v9), `config\nomad.json` (`4ff31a70…`), `config\nomad.local.json` (`fbfeb2b7…`), `web\`, робоча `data\nomad.db` (`9672fadf…`, 54 події), вихідні `C:\AI MODEL\`.

---

## 4. PRE-копія (контрольний бекап)

`C:\BACKUPS\RESOURCE-01-PRE-20261224-125113\` — 17 файлів (усі файли, що змінювалися: `ResourcePolicy.cs`, `AiContracts.cs`, `LocalAiService.cs`, `LocalEmbeddingProvider.cs`, `EmbeddingService.cs`, `ChatService.cs`, `Orchestrator.cs`, `NomadApplication.cs`, `LocalAiTests.cs`, `EmbeddingTests.cs`, `STATUS.md`, `BACKLOG.md`, `docs\NOMAD_DEV_LOG.md`, `MODIFIED_FILES.md`, `TEST_RESULTS.md`, `config\nomad.json`, `config\nomad.local.json`), `backup-meta.json` (хеші), архів `RESOURCE-01-PRE-20261224-125113.zip` — 242 452 Б, SHA-256 `c2283d6d0a4586cdb301450d4d827d8b5193f8082b4ddede1f467c1728801287`.

---

## 5. Перевірки

### 5.1 Модульні/інтеграційні тести (xUnit)

`dotnet test tests\Nomad.Tests\Nomad.Tests.csproj -c Release` → **237/237 PASS** (0 failed, 0 skipped, 7 м 11 с): 229 наявних без змін + 8 нових `ResourceAdaptiveTests`. Регресій немає.

### 5.2 Цільові перевірки ТЗ на перенесеній копії (реальні llama.cpp + моделі, контрольована імітація ресурсів)

Копія: `C:\RESOURCE-01\Перенесений корінь 01\NOMAD` (поза робочим коренем, пробіли + кирилиця; `app\` 356 файлів, ідентичні `C:\NOMAD\app`; `config\nomad.local.json` без змін — відносні шляхи). Запуск — штатний `Start.bat`; перевірки — через WEB/API (`http://127.0.0.1:8420`, `X-Nomad-Token`, `source=web`), фактичні процеси `llama-server.exe` (exe + командний рядок) і журнал `system_events`. Імітація доступних ресурсів — змінні середовища процесу `NOMAD_RESOURCE_SIM_TOTAL_MB` / `NOMAD_RESOURCE_SIM_AVAIL_MB` (файли й БД не редагуються). Скрипт — `.tmp-res01\verify_resource01.py`, докази — `.tmp-res01\res01-*.json`.

| Сценарій (імітація) | Що перевірено | Результат | Доказ |
|---|---|---|---|
| **TEST-01 PARALLEL** — 8192 МБ total, 5000 МБ вільно | індекс: 22 документи / 39 фрагментів / 8 записів пам'яті, `HYBRID`; запит 1 «Яка столиця Франції?…» → `mode=llm`, 109 238,2 мс (перше завантаження на CPU), обидві моделі активні (embedding pid 5632 + LLM pid 8188), процеси й моделі — з перенесеного кореня; запит 2 → `mode=llm`, 37 741,4 мс, **ті самі PID** (повторне використання без перезапусків); подій звільнення немає; журнал: `fits_with_active_embedding`, `llm_already_loaded`, `adaptiveMode=PARALLEL`, `llm=yes`; `/exit` rc 0, порт вільний, процесів 0 | **PASS 17/17** | `res01-parallel.json` |
| **TEST-02 SEQUENTIAL** — 8192 МБ total, 2500 МБ вільно | запит 1: спостереження процесів `[] → [embedding] → [llm]`; відповідь `mode=llm` (128 521,0 мс), `contextSources=[CURRENT_MESSAGE, KNOWLEDGE]`, 3 джерела; журнал: `Режим SEQUENTIAL …` → `Звільнення ресурсів: embedding-модель коректно завершено (звільнено ~321 МБ); результати пошуку збережено.` → `Повторна перевірка RAM: вільно 2499 МБ … ресурсів достатньо` → запуск LLM → `adaptiveMode=SEQUENTIAL, llm=yes`; після запиту активна лише LLM, embedding `READY` (процесу немає); запит 2: LLM звільнено перед пошуком (`LLM-процес завершено для embedding-пошуку`), пошук, звільнення embedding, повторна перевірка, нова LLM (інший PID), відповідь із джерелами (115 337,6 мс), фінальний стан — лише LLM | **PASS 22/22** | `res01-sequential.json` |
| **REFUSED** — 8192 МБ total, 2000 МБ вільно | відповідь `mode=base` з поясненням: «Контрольована відмова: недостатньо вільної RAM для запуску локальної LLM навіть після звільнення embedding-моделі (потрібно ~713 МБ, вільно 1997 МБ із 8192 МБ, резерв 20% = 1638 МБ, після запуску залишилося б ~1284 МБ). Відповідь сформовано базовим механізмом; результати пошуку збережено.»; LLM не запускалася (`runtimeRunning=false`, `lastError=NOMAD_AI_INSUFFICIENT_RAM`); журнал: `llm_prepare` → `release_embedding` → `recheck_low` → `refusal_after_release` → `release_after_refusal` (embedding завершено після формування базової відповіді) → `request … adaptiveMode=REFUSED, llm=no, llmNotice=так`; процесів `llama-server` 0, embedding `READY` | **PASS 12/12** | `res01-refusal.json` |
| **Реальний режим** — без імітації (ця машина: 7,89 ГБ total, вільно 3,16 ГБ) | старт: `Ресурси на старті: вільно 3,16 GB із 7,89 GB, резерв 20%, профіль LOW_RESOURCE.` (без позначки імітації); запит → рішення `PARALLEL: embedding-модель активна, але ресурсів достатньо… (вільно 2908 МБ із 8079 МБ; LLM ~713 МБ + резерв 1616 МБ…)`; відповідь `mode=llm` 101 850,4 мс; обидві моделі залишилися активними (embedding pid 5016, LLM pid 7608); `adaptiveMode=PARALLEL, llm=yes`; `/exit` rc 0, порт вільний, процесів 0 | **PASS 12/12** | `res01-real.json` |

Усі прогони: `/exit` → rc 0, порт 8420 вільний, залишкових `nomad.exe`/`llama-server.exe` — 0. Разом E2E: **63/63 PASS**.

### 5.3 Журналювання (у наявному журналі, без нової системи)

- Текстовий журнал `data\logs\nomad-YYYYMMDD.log` (джерела `resources`, `request`, `chat`) і таблиця `system_events` (kind `resources` / `request`, source `adaptive`).
- Події: `startup` (виявлені ресурси, профіль, чи імітація), `llm_prepare` (рішення: режим, причина, числа), `release_llm_for_embedding`, `release_llm_recheck_ok`, `release_embedding`, `recheck_ok`/`recheck_low`, `refusal`/`refusal_after_release`, `release_after_refusal`, `request` (route, adaptiveMode, llm, warning, llmNotice). Meta: `requestId`, `phase`, `mode`, `reason`, `totalRamGb`, `availableRamGb`, `reserveMb`, `embeddingMb`, `llmMb`, `embeddingActive`, `llmActive`, `projectedFreeMb`, `simulated`.

### 5.4 Портативність нових компонентів (TEST-03)

- Новий код не містить абсолютних шляхів і не додає зовнішніх залежностей: використано наявні `NomadPaths`/`INomadLog`/`NomadDatabase`, шляхи до моделей і runtime — як і раніше відносні з конфіга.
- Юніт-тест `Test03_Portability_AdaptiveMechanismWorksAfterMovingRoot_WithoutEditingAbsolutePaths`: корінь із відносним `nomad.local.json` → запит → копіювання кореня в `…\Перенесений корінь <id>\NOMAD копія` → конфіг без змін → новий застосунок працює з перенесеного кореня, події адаптивного механізму в журналі. **PASS**.
- E2E: усі 4 прогони виконано саме на перенесеній копії `C:\RESOURCE-01\Перенесений корінь 01\NOMAD` (пробіли + кирилиця), без редагування конфігурації; `Корінь: C:\RESOURCE-01\Перенесений корінь 01\NOMAD (Marker)`, процеси й моделі — з копії.
- Тимчасові файли/логи — всередині кореня (`data\logs`, `data\nomad.db`); глобальних інсталяцій не виконувалося.

---

## 6. Виправлено в ході роботи

1. **Відмова з активним embedding (знайдено E2E-прогоном `refusal`, 1 виправлення).** Після контрольної відмови базовий механізм формує відповідь із пошуком у базі знань і знову піднімав embedding-сервер, який залишався активним (321 МБ) при критично малій RAM. Додано `AdaptiveResourceManager.ReleaseEmbeddingAfterRefusal` + виклик у `ChatService.GenerateReplyAsync` після базової відповіді; додано юніт-тест `Refusal_WithEmbedding_ReleasesEmbeddingAfterBaseReply_NoModelsLeftRunning`. Повторний прогін: 12/12 PASS, процесів 0.
2. **Порядок підготовки (знайдено юніт-тестом TEST-02, 1 виправлення).** `PrepareForLlmAsync` спочатку виконувався до формування запиту, і пошук у базі знань усередині формування знову піднімав embedding. Перенесено після формування запиту — embedding звільняється безпосередньо перед стартом LLM.
3. **Фаза 1 для бази знань (1 виправлення).** `PrepareForEmbedding` перенесено перед кроком 4 Orchestrator, щоб звільнення LLM перед пошуком відбувалося до семантичного пошуку бази знань, а не лише перед Unified-пошуком.
4. **Помилки тестових скриптів (не дефекти продукту):** читання stdout `Start.bat` (`iter(readline, b"")`), очікування 3 embedding-запити на запит (KB-пошук етапу контексту, Unified-пошук, KB-пошук у запиті до LLM), очікування стану в реальному режимі (у PARALLEL обидві моделі залишаються активними), імпорт тестового документа в копію через API.

---

## 7. Залишкові питання та обмеження

1. **Час відповіді на CPU** у послідовному режимі включає повторний старт embedding-сервера після звільнення LLM (≈4–6 с) — це властивість режиму, а не дефект; у паралельному режимі моделі повторно використовуються.
2. **Якість малої LLM** (`Qwen3.5-0.8B`): відповіді короткі, інколи з помилками («Параж») — BL-76, до керування ресурсами не належить; модель у коді не зашита.
3. **Імітація ресурсів** — контрольований тестовий механізм (явний `ResourceSimulation` або змінні `NOMAD_RESOURCE_SIM_*`); у робочому режимі використовується фактична пам'ять ОС. Змінні не задані у `Start.bat`/конфізі; якщо задані зовні — події журналу позначені `simulated=yes` і `[імітація ресурсів]`.
4. **Тестові копії** `C:\RESOURCE-01\Перенесений корінь 01\NOMAD` (≈907 МБ) і `C:\PORTABILITY-01\…` (≈910 МБ) залишені для приймання — BL-78 (видалення за рішенням власника); `C:\NOMAD\.tmp-res01\` — скрипт і докази (не входить до поставки).
5. **Наступний етап** ADVANCED-01F FILESYSTEM & ARCHIVES ENGINE (BL-72) не розпочинався — очікує приймання RESOURCE-01.

---

## 8. Підсумок

- Реалізовано адаптивне керування ресурсами (PARALLEL / SEQUENTIAL / REFUSED за фактичними ресурсами), керування життєвим циклом моделей, повторну перевірку RAM після завершення процесу, автоматичне продовження запиту без повторного вводу, збереження результатів пошуку й джерел, відсутність залишкових процесів, журналювання в наявний журнал.
- Тести: **237/237**; E2E на перенесеній копії: TEST-01 **17/17**, TEST-02 **22/22**, REFUSED **12/12**, реальний режим **12/12**.
- Робочий корінь `C:\NOMAD`: конфіг і робоча БД не змінювалися; `app\` перепубліковано; схема БД v9 без змін.
- Закрито BL-77. **Статус:** IMPLEMENTED / READY FOR ACCEPTANCE (рішення за власником).
