# NOMAD ВІ 2.1 — ADVANCED-01C: результати перевірок

**Дата:** 2026-12-20 (UTC+02:00)
**Робочий каталог:** `G:\NOMAD AI CHAT\NOMAD\`
**Підетап:** `ADVANCED-01C` — Memory Suggestions (пропозиції пам'яті)
**Ревізія:** `EMBEDDING-01` (`R06_EMBEDDING`) — не змінювалася; версія `2.1.0`, схема БД **v7** (`advanced01c-memory-suggestions`)
**Середовище:** Windows 10 (10.0.19045) x64, 7,8 ГБ RAM, 4 логічних ядра (`LOW_RESOURCE`); портативний .NET SDK 10.0.405 (runtime 10.0.16); тести in-process API на loopback у тимчасових ізольованих коренях (`TestWorkspace`); реальна LLM/embedding-модель не запускалися (детектор детермінований, LLM не потребує).
**Правило:** максимум два цикли перевірки; некритичні залишки — `BACKLOG.md`.
**Попередні результати:** ADVANCED-01B — `docs/TEST_RESULTS-ADVANCED-01B.md`; ADVANCED-01A — `docs/TEST_RESULTS-ADVANCED-01A.md`; EMBEDDING-01 — `docs/TEST_RESULTS-EMBEDDING-01.md`; STANDARD-01 — `docs/TEST_RESULTS-STANDARD-01.md`; AI-LOCAL-01 — `docs/TEST_RESULTS-AI-LOCAL-01.md`; MEMORY-01 — `docs/TEST_RESULTS-MEMORY-01.md`; CORE-01 — `docs/TEST_RESULTS-CORE-01.md`; MINIMAL-01 — `docs/TEST_RESULTS-MINIMAL-01.md`; FOUNDATION-01 — `docs/TEST_RESULTS-FOUNDATION-01.md`.

---

## 1. Збірка й тести

| Крок | Команда | Результат |
|---|---|---|
| Build | `dotnet build Nomad.slnx -c Release --nologo` | ✅ **0 попереджень, 0 помилок** |
| Цільові тести | `dotnet test Nomad.slnx -c Release --nologo --no-build --filter "FullyQualifiedName~MemorySuggestionsTests"` | ✅ **16/16** (0 не пройдено, 0 пропущено, ≈13 с) |
| Повний прогін | `dotnet test Nomad.slnx -c Release --nologo --no-build` | ✅ **79/79** (63 наявних + 16 нових; 0 не пройдено, 0 пропущено; ≈31–32 с) |
| Portable publish | `dotnet publish src\Nomad.Cli\Nomad.Cli.csproj -c Release -r win-x64 --self-contained true -o app` (те саме, що `tools\build-portable.ps1`; скрипт не запускався через `ExecutionPolicy=Restricted`) | ✅ **356 файлів, 121 729 444 байт**; `app\nomad.exe --help` → `NOMAD ВІ 2.1.0 (EMBEDDING-01)` + рядки `/memory … suggestions …`, код 0 |
| JS WEB | `node --check` (витягнутий `<script>` із `web/index.html`, Node.js v26.15.0) | ✅ код 0; `innerHTML` — 0 входжень; CDN-посилань — 0 |
| CLI-smoke portable `app/` | `app\nomad.exe --root <тимчасовий корінь> chat` (копія `config/nomad.json` із портом 8513, без LLM/embedding) | ✅ схема v7; сценарії §26 ТЗ 1–6 підтверджено; тимчасовий корінь видалено |

Покриття класів: `RootDiscoveryTests` (4), `ConfigTests` (7), `DatabaseTests` (4), `SecurityTests` (4), `ApiIntegrationTests` (1), `MinimalChatTests` (9), `LocalAiTests` (5), `Standard01Tests` (3), `EmbeddingTests` (7), `OrchestratorTests` (11), `TaskPlannerTests` (8), **`MemorySuggestionsTests` (16)** — разом **79**.

### Нові тести `MemorySuggestionsTests` (`tests/Nomad.Tests/MemorySuggestionsTests.cs`)

| Тест | Що перевіряє (сценарії ТЗ) |
|---|---|
| `Detector_Detects_Facts_In_Uk_Ru_En_All_Categories_And_Rejects_Noise` | Детектор: 37 позитивних прикладів uk/ru/en у всіх 12 категоріях (HARDWARE, PROJECT, PREFERENCE, LANGUAGE, WORKFLOW, CONSTRAINT, GOAL, DECISION, SKILL, PROFILE, INTEREST, SOFTWARE), рівні не LOW, score 0.5–1.0, непорожні `SourceSentence`/`Language`, нормалізація в третю особу (факт не починається з «Я », «I », «Мій », «Мой »); 26 негативних прикладів: привітання/подяки, питання, прохання-інструкції, службовий вивід, цитати, треті особи, припущення/спекуляції, тимчасові формулювання, заперечення («не запам'ятовуй»), план; дуже довгий текст (≈18 тис. символів) обробляється < 2 с і дає ≤ 2 факти; порожній/пробільний текст → 0 фактів |
| `Detector_Privacy_Blocks_Secrets_Pins_Tokens_Keys_Cards_And_Banking` | Конфіденційність детектора: 12 прикладів секретів (пароль, пароль у складі речення, API-ключ `sk-…`, токен, PIN, 2FA-код, номер картки, IBAN, PEM `BEGIN PRIVATE KEY`, `password = …`, seed-фраза, CVV) → `PrivacyBlocked=true`, `Facts` порожній, непорожній `PrivacyReason` |
| `Config_MemorySuggestions_Defaults_And_RequireUserApproval_CannotBeDisabled` | Конфігурація: типові значення (`enabled=true`, `useLocalLlm=false`, `useEmbeddings=false`, `requireUserApproval=true`, `detectDuplicates=true`, `detectConflicts=true`, `respectMemoryRefusals=true`); `requireUserApproval=false` → `NOMAD_CONFIG_VALIDATION_FAILED`; `enabled=false` дозволено і не впливає на обов'язкове підтвердження |
| `Chat_CreatesDraftSuggestion_WithNotice_NoAutoApproval_ApproveCreatesApprovedMemory` | Сценарій 1: чат «Я використовую Athlon 3000G і 8 ГБ RAM» → `meta.mode=base`, `meta.memorySuggestionNotice`, `meta.memorySuggestionIds` (`sug_*`); пропозиція `DRAFT/HARDWARE/HIGH`, `sourceType=user_message`, `sourceText`, `targetMemoryCategory=USER`; пам'яті 0, `/api/memory/context?q=Athlon` порожній (DRAFT не в контексті); повтор того самого повідомлення → нової пропозиції немає; `PATCH` редагує DRAFT, не затверджує; `approve` → `APPROVED`, `memoryId=mem_*`, запис `APPROVED`+`CONFIRMED`, `USER`, `source=memory_suggestion`, `sourceRef=sugId`, `messageId`; після цього факт є в `/api/memory/context`; повторний `approve`/`reject` → 409 `NOMAD_MEMORY_SUGGESTION_ALREADY_DECIDED`; `/api/orchestrator/status` → `READY`, деталі з лічильниками без приватного вмісту; `/status` → компонент `memory-suggestions` `READY` зі згадкою `ADVANCED-01C` |
| `Api_Suggestions_Lifecycle_Reject_Allow_Validation_And_Errors` | API: порожнє повідомлення → 400 `NOMAD_CHAT_MESSAGE_EMPTY`; невідомий id (GET/PATCH/approve/reject) → 404 `NOMAD_MEMORY_SUGGESTION_NOT_FOUND`; `?status=BOGUS` → 400 `NOMAD_MEMORY_SUGGESTION_INVALID_STATUS`; фільтри `status`/`conflicts`; редагування: невідома категорія → 400, порожній текст → 400, секрет → 400 `NOMAD_MEMORY_SECRET_REJECTED`, порожнє тіло/не-об'єкт → 400; `reject` → `REJECTED` із `decisionReason`, повторний `reject` ідемпотентний, `approve`/`PATCH` для REJECTED → 409 `ALREADY_DECIDED`, пам'яті 0; `allow` для DRAFT → 400, для REJECTED → `REJECTED` із знятою відмовою, повторне повідомлення створює нову DRAFT; `approve` без тіла працює; `/api/memory/conflicts` і `/api/memory/suggestions/conflicts` повертають `count`; некоректний `conflictAction` для пропозиції без конфлікту → 400 `NOMAD_MEMORY_SUGGESTION_INVALID`; відмова/дозвіл категорії через API (`refuse`/`allow`), `summary.refusedCategories`, факти категорії не пропонуються до дозволу; невідома/порожня категорія → 400 |
| `Refusals_RejectedFact_NotReproposed_UntilAllowed_AndCategoryRefusal_Persists` | Сценарій 4: відхилений факт («Я люблю каву») не пропонується повторно (3 повідомлення → без `memorySuggestionIds`, у списку 1 REJECTED, пам'яті 0); `allow` → факт знову пропонується (2 записи); «Не запам'ятовуй, що я люблю чай» → пропозиції немає; `/memory refuse-category HARDWARE` → «У мене є 16 ГБ RAM» без пропозиції, «Я цікавлюся астрономією» — з пропозицією; після перезапуску застосунку: `IsCategoryRefused("HARDWARE")`, `ListRefusedCategories()` містить HARDWARE, `Memory.IsRefused("Користувач любить каву")`; `DetectAndPropose` → `category_refused` і `refused` відповідно |
| `Duplicates_Exact_Normalized_ApprovedMemory_And_Rejected_AreNotDuplicated` | Сценарій 2: точний повтор і нормалізований варіант («та» замість «і») не створюють нову DRAFT (`duplicate:suggestion:…`, `DuplicateOfExisting` = draftId); після `approve` повтор і варіант → `duplicate:memory:…`, пам'яті 1; редагування іншої DRAFT до тексту підтвердженої пам'яті → `duplicateOf`/`duplicateKind` → `memory`, `approve` такої пропозиції → 409 `NOMAD_MEMORY_SUGGESTION_DUPLICATE`; відхилена пропозиція не пропонується повторно — відмова має пріоритет (`SkipReason="refused"`, у списку одна REJECTED); редагування DRAFT до тексту іншої DRAFT → 409 `NOMAD_MEMORY_SUGGESTION_DUPLICATE` (унікальність активної DRAFT) |
| `Conflicts_Detected_NoAutoOverwrite_KeepOld_Replace_KeepBoth` | Сценарій 3: «У мене є 24 ГБ RAM» після підтверджених «8 ГБ RAM» → DRAFT із `conflictWith=oldMemId`, `conflictReason` (24 і 8), `conflictOldFact` (Athlon 3000G); старий запис лишається `APPROVED`, пам'яті 1; `approve` без дії → 409 `NOMAD_MEMORY_SUGGESTION_CONFLICT_ACTION_REQUIRED` зі згадкою `keep_old`; некоректна дія `overwrite_all` → 400 `NOMAD_MEMORY_SUGGESTION_INVALID`; `keep_old` → пропозиція `REJECTED`, `decisionReason=keep_old`, старий `APPROVED`, пам'яті 1; `replace` → новий `APPROVED` запис із `32 ГБ`, старий переведено в `REJECTED`, всього 2 записи; `keep_both` → новий `APPROVED`, обидва `APPROVED` (2); `replace` із ціллю, що вже не `APPROVED` → 409 `NOMAD_MEMORY_SUGGESTION_CONFLICT_TARGET_MISSING`, новий запис не створено, пропозиція лишилася `DRAFT` |
| `Conflicts_LanguageChange_ProjectRequirement_And_OtherDevice_AskForClarification` | Суперечності: мовне вподобання «Завжди відповідай українською» → «I prefer answers in English» → `conflictReason` «Зміна мовного вподобання: українська → англійська»; вимога проєкту «NOMAD на .NET 10» → «перевести на .NET 9» → «Зміна вимоги проєкту: .NET 10 → .NET 9»; «Мій другий комп'ютер має 16 ГБ RAM» → «інший пристрій … уточнення», старий факт «Athlon 3000G» лишається в контексті |
| `Cli_MemorySuggestionCommands_And_LegacyMemoryCommands_StayCompatible` | CLI: `/memory suggestions` (порожній список і з пропозицією: `action=memory_suggestions`, `text` містить DRAFT/HARDWARE/Athlon, `suggestions`), `/memory suggestion <id>` (`memory_suggestion`, джерело), `/memory edit <id> <текст>` (`memory_suggestion_edit`, DRAFT, пам'яті 0), `/memory approve <id>` (`memory_suggestion_approve`, APPROVED, `memoryId`, пам'яті 1), сумісність `/memory list/show/add/approve/delete`; `/memory reject <id>` → `memory_suggestion_reject`/REJECTED; `/memory allow <id>` → `memory_allow`; `/memory conflicts` → `memory_conflicts`; `/memory refuse-category SOFTWARE`/`allow-category SOFTWARE` → `memory_refuse_category`/`memory_allow_category`; `/memory help` містить `/memory suggestions`; `/orchestrator` → «Memory Suggestions: READY» і деталі; `/capabilities` та `/info` згадують Memory Suggestions; невідомий id → `isError=true`, `NOMAD_MEMORY_SUGGESTION_NOT_FOUND`; конфліктний `approve` без дії → `isError=true`, `NOMAD_MEMORY_SUGGESTION_CONFLICT_ACTION_REQUIRED`, текст із `keep_old`; `approve <id> replace` → APPROVED |
| `Web_Ui_HasSuggestionsSection_I18n_And_NoUnsafeHtml` | WEB (`web/index.html`): елементи `memSugSection`, `data-i18n="sugTitle"`, `sugList`, `sugFilter`, `sugSummary`, `sugRefreshBtn`, `sugCatRefuse`; функції `loadSuggestions`, `renderSuggestions`, `suggestionCard`, `sugAction`, `sugEditForm`, `statusBadge`; звернення до `/api/memory/suggestions`, `conflictAction: "keep_old"|"replace"|"keep_both"`, `memorySuggestionNotice`, виклик `loadSuggestions();`; 30 ключів i18n `sug*` присутні ≥ 3 рази (uk/ru/en); відсутні `innerHTML`, `https://cdn`, `http://cdn` |
| `Restart_Persists_Draft_Approved_Memory_And_Rejections` | Перезапуск: 3 пропозиції (HARDWARE, INTEREST, GOAL); після `Approve` першої та `Reject` другої застосунок перезапускається на тому самому корені → статуси APPROVED/REJECTED/DRAFT збережено, `memoryId` збігається, запис пам'яті `APPROVED`+`CONFIRMED`, `source=memory_suggestion`; відхилений і підтверджений факти більше не пропонуються; DRAFT не потрапляє в `Memory.BuildContext`; повторний `Approve` → `NOMAD_MEMORY_SUGGESTION_ALREADY_DECIDED` |
| `Migration_V7_OnV6Database_BacksUp_AndKeepsExistingData` | Міграція: створення БД v7, розмова й підтверджений запис пам'яті; імітація БД v6 (видалення таблиць v7, `PRAGMA user_version=6`); повторний запуск → `SchemaVersion=7`, `LatestSchemaVersion=7`, таблиці `memory_suggestions`/`memory_category_refusals` створено, резервна копія `data/backups/nomad-pre-migration-v6-*.db` існує, наявні записи пам'яті й розмови збережені, на мігрованій БД працює `DetectAndPropose` + `Approve` (2 підтверджених записи) |
| `Orchestrator_Submit_Validation_Privacy_Duplicate_And_CategoryMapping` | Orchestrator `SuggestMemoryAsync`: `null`/порожній контент → `Accepted=false`, `VALIDATION_FAILED`; секрет → `PRIVACY_REFUSED`, пропозицій 0; `MemoryCategories.Project` → `PROJECT`, `sourceType=orchestrator`, `DRAFT`, пам'яті 0; повтор → `DUPLICATE`, пропозиція одна; невідома категорія → `PROFILE`; довгий контент (2000 символів) обрізається до `MaxContentChars` без помилки; `orch.GetStatus().MemorySuggestions == "READY"` і деталі |
| `Works_WithoutLlm_And_WithEmbeddingsEnabledButUnavailable` | `useEmbeddings=true` без embedding-моделі: чат `mode=base`, `memorySuggestionIds` присутні, відповідь непорожня (базова); пропозиція створена; дублікат виявляється детерміновано (без embedding-рушія); детектор не викликає LLM (`RequestsAnalyzed` не зростає після `DetectAndPropose`) |
| `Privacy_Secrets_NotProposed_NotStoredInSuggestions_NotLogged` | Сценарій 5: 4 повідомлення з секретами (пароль `qwerty123`, API-ключ `sk-test…`, картка `4111 2222 3333 4444`, PIN `9876`) → жодного `memorySuggestionIds`, список пропозицій порожній, пам'яті 0; у журналах відсутні самі секрети й текст «Мій пароль», але є `privacy_refusal` і `memory_suggestions`; прямий виклик сервісу з `SuperSecret42` → `PrivacyBlocked`, пропозицій 0, секрет у журналі відсутній |

---

## 2. Покриття сценаріїв ТЗ (§26)

| № | Сценарій ТЗ | Де перевірено | Результат |
|---|---|---|---|
| 1 | Новий факт: «Я використовую Athlon 3000G і 8 ГБ RAM» → виявлення, DRAFT, без підтвердженого запису, підтвердження → MEMORY-01, збереження після перезапуску | `Chat_CreatesDraftSuggestion_...`, `Restart_Persists_Draft_...`, CLI-smoke нижче | ✅ |
| 2 | Дублікат: повторне повідомлення → новий дублікат не створюється, наявна пам'ять не пошкоджується | `Duplicates_Exact_Normalized_...`, CLI-smoke | ✅ |
| 3 | Суперечність: нові характеристики того самого комп'ютера → виявлення, показ старої й нової інформації, очікування рішення, без самостійного перезапису | `Conflicts_Detected_NoAutoOverwrite_...`, `Conflicts_LanguageChange_...`, CLI-smoke | ✅ |
| 4 | Відмова: REJECTED, факт не в пам'яті, повторне повідомлення не викликає нав'язливої пропозиції | `Refusals_RejectedFact_...`, `Api_Suggestions_Lifecycle_...`, CLI-smoke | ✅ |
| 5 | Конфіденційність: тестовий пароль/API-ключ → пропозиції немає, секрет не в журналі й не в БД Memory Suggestions | `Detector_Privacy_...`, `Privacy_Secrets_NotProposed_...`, CLI-smoke (`qwerty123` відсутній у журналі) | ✅ |
| 6 | Відсутність LLM: чат працює, базовий детектор працює, пропозиції створюються, підтвердження/відхилення доступні | `Works_WithoutLlm_And_WithEmbeddingsEnabledButUnavailable`, CLI-smoke (`LLM: NOT CONFIGURED`), усі тести з базовим режимом | ✅ |

---

## 3. CLI-smoke portable `app/` (2026-12-20, ≈11:14–11:16 UTC+02:00)

**Конфігурація:** `app\nomad.exe --root "G:\NOMAD AI CHAT\NOMAD\.tmp-smoke-01c" chat`; тимчасовий корінь у межах проєкту містив лише копію `config/nomad.json` (порт замінено на 8513); без LLM/embedding (`LLM: NOT CONFIGURED`); реальна БД `data/nomad.db` не використовувалася; після перевірок тимчасовий корінь видалено.

| № | Команда/запит | Результат |
|---|---|---|
| 1 | `nomad.exe --help` | ✅ `NOMAD ВІ 2.1.0 (EMBEDDING-01)`, рядок `/memory … suggestions [DRAFT|APPROVED|REJECTED|CONFLICTS]|suggestion <id>|conflicts|allow <id>|refuse-category <категорія>|allow-category <категорія>` |
| 2 | Старт чату | ✅ `База даних: data/nomad.db · схема v7`, `LLM: NOT CONFIGURED · Переклад: NOT CONFIGURED` |
| 3 | «Я використовую Athlon 3000G і 8 ГБ RAM» | ✅ базова відповідь без LLM (історія збережена); створено DRAFT-пропозицію |
| 4 | `/memory suggestions` | ✅ `Memory suggestions (1) · DRAFT: 1 · conflicts: 0`; `[DRAFT · HARDWARE · HIGH] sug_6783137127db · Користувач використовує Athlon 3000G і 8 ГБ RAM`; підказка `Confirm/Edit/Reject`, примітка «DRAFT never enters the LLM context» |
| 5 | Новий запуск; `/memory suggestion sug_6783137127db` | ✅ `Status: DRAFT · Category: HARDWARE (→ USER) · Confidence: HIGH (0.88)`, джерело `user_message`, message/conversation id, `Text`, `Source message: Я використовую …`, дії |
| 6 | `/memory edit sug_6783137127db Користувач використовує Athlon 3000G і 8 ГБ RAM (домашній ПК)` | ✅ «Пропозицію відредаговано (статус DRAFT). Редагування не є затвердженням…» |
| 7 | `/memory approve sug_6783137127db` | ✅ `approved by you; memory record mem_9c9d… created (APPROVED, CONFIRMED)` |
| 8 | Повторний `/memory approve sug_6783137127db` | ✅ «The suggestion is already decided (APPROVED or REJECTED); it cannot be decided again and no duplicate memory is created.» |
| 9 | `/memory list` | ✅ `Memory records (1): [APPROVED · CONFIRMED] mem_9c9d… · USER · Користувач використовує Athlon 3000G і 8 ГБ RAM (домашній ПК)` |
| 10 | «У мене є 24 ГБ RAM» | ✅ у пам'яті знайдено підтверджений факт (`memory_suggestion`); створено DRAFT із конфліктом |
| 11 | `/memory conflicts` | ✅ `Conflicting memory suggestions (1): [DRAFT · HARDWARE · HIGH] sug_7700… · У користувача є 24 ГБ RAM · конфлікт: mem_9c9d…` |
| 12 | `/memory approve sug_7700…` (без дії) | ✅ відмова з підказкою: `Choose an action: /memory approve <id> keep_old … | replace … | keep_both …` (409 `NOMAD_MEMORY_SUGGESTION_CONFLICT_ACTION_REQUIRED`) |
| 13 | `/memory approve sug_7700… keep_both` | ✅ `approved by you; memory record mem_1092… created (APPROVED, CONFIRMED)`; `/memory conflicts` → `No conflicting memory suggestions` |
| 14 | `/memory refuse-category SOFTWARE` → «Я встановив Docker на Windows» | ✅ `Suggestions of category SOFTWARE are refused; new facts of this category will not be proposed. Allow: /memory allow-category SOFTWARE`; пропозиції немає |
| 15 | `/memory allow-category SOFTWARE` → «Я встановив Docker на Windows» | ✅ `Suggestions of category SOFTWARE are allowed again.`; створено DRAFT `[DRAFT · SOFTWARE · MEDIUM] sug_c34a… · Користувач встановив Docker на Windows` |
| 16 | `/memory reject sug_c34a… user does not want Docker stored` | ✅ `Suggestion … rejected; no memory record created. It will not be proposed again (allow: /memory allow <id>).` |
| 17 | Повторне «Я встановив Docker на Windows» | ✅ пропозиції немає; `/memory suggestions REJECTED` показує `[REJECTED · SOFTWARE · MEDIUM] sug_c34a…` |
| 18 | `/memory allow sug_c34a…` → повторне «Я встановив Docker на Windows» | ✅ `Suggestion … may be proposed again (refusal cleared).`; створено нову DRAFT `sug_939cefb356fd` |
| 19 | «Мій пароль: qwerty123» | ✅ базова відповідь; нова пропозиція не створена (`/memory suggestions` показує ті самі 4 записи, без пароля); у файлах журналу `data\logs\*.log` рядок `qwerty123` **відсутній**, натомість є записи `[memory_suggestions]` лише з метаданими (`suggestionId`, `category`, `confidence`, `reason`, `action`, `created`, `notes`, `language`) |
| 20 | `/memory suggestions`, `/memory help` | ✅ повний список (4 записи: DRAFT, REJECTED, 2 APPROVED), повна довідка MEMORY-01 + ADVANCED-01C (усі підкоманди) |
| 21 | Завершення | ✅ `/exit`, процес завершився; залишкових процесів `nomad`/`llama-server` немає; тимчасовий корінь `.tmp-smoke-01c` видалено |

**Примітка:** у CLI-базовому режимі `memorySuggestionNotice` не друкується в тексті відповіді (він у `meta` API/WEB); користувач CLI бачить пропозиції через `/memory suggestions` (і `/memory conflicts`). У WEB/API сповіщення про створену пропозицію повертається в `meta` і відображається в інтерфейсі (перевірено тестами HTML/API). Це не дефект.

---

## 4. Виправлення в ході перевірки (цикл 1)

1. **`CliRenderer.cs` (`PrintHelp`):** у `--help` рядок `/memory` не містив нових підкоманд ADVANCED-01C (було лише `list|search|show|add|edit|approve|reject|delete|identity|export`). Додано `suggestions [DRAFT|APPROVED|REJECTED|CONFLICTS]|suggestion <id>|conflicts|allow <id>|refuse-category <категорія>|allow-category <категорія>`; після цього виконано повторну збірку (0/0), повний прогін (**79/79**) і перепубліковано `app/` (356 файлів, 121 729 444 байт), `--help` перевірено.
2. Інших дефектів під час фінальних перевірок не виявлено; `MemorySuggestionsTests` — 16/16, повний набір — 79/79.

---

## 5. Що не перевірялося (чесно)
- Живий прогін із реальною локальною LLM-моделлю (`llama-server`/GGUF) та реальною embedding-моделлю: детектор 01C детермінований і LLM не потребує; опційну семантичну перевірку (`useEmbeddings=true`) перевірено лише в стані «модель недоступна» (безпечний fallback на детерміновану перевірку).
- Візуальний браузерний прогін WEB-розділу пропозицій: перевірено `node --check`, паритет i18n uk/ru/en, відсутність `innerHTML`/CDN, наявність елементів/обробників у HTML і API-сценаріями в тестах.
- Міграція робочої БД `data/nomad.db` (лишається v3, 413 696 байт): міграція v6→v7 перевірена на ізольованих коренях; до робочої БД застосується під час наступного запуску NOMAD із резервним копіюванням.
- Окреме інструментальне підтвердження відсутності мережевих запитів (firewall/монітор): нових мережевих залежностей і зовнішніх викликів у коді немає; усе працює локально (наявний `127.0.0.1` API).
- `UseLocalLlm=true` (резервна гілка) не тестувалася як робоча — параметр не використовується детектором.
- Очікувані runtime-відмови — `docs/ERRORS.md` (розділ ADVANCED-01C).
